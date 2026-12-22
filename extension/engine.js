// Stereo-linked control. No FFT, per-sample allocation or network I/O.
const clamp = (x, lo, hi) => Math.max(lo, Math.min(x, hi));
const gain = db => 10 ** (db / 20);
const dbPower = power => 10 * Math.log10(Math.max(1e-12, power));
const ceiling = gain(-2);

// RBJ constant-peak bandpass. Adding its scaled output to the dry signal
// makes a bell with unity gain at both DC and Nyquist.
class Band {
  constructor(rate, freq, q) {
    const w = 2 * Math.PI * freq / rate;
    const alpha = Math.sin(w) / (2 * q);
    this.b = alpha / (1 + alpha);
    this.a1 = -2 * Math.cos(w) / (1 + alpha);
    this.a2 = (1 - alpha) / (1 + alpha);
    this.z1 = this.z2 = 0;
  }
  tick(x) {
    const y = this.b * x + this.z1;
    this.z1 = this.z2 - this.a1 * y;
    this.z2 = -this.b * x - this.a2 * y;
    return y;
  }
}

// Second-order Butterworth high-pass. Keep state warm while bypassed.
class LowCut {
  constructor(rate) {
    this.rate = rate;
    this.z1 = this.z2 = 0;
    this.tune(40);
  }
  tune(hz) {
    if (this.hz === hz) return;
    this.hz = hz;
    const k = Math.tan(Math.PI * hz / this.rate);
    this.b = 1 / (1 + Math.SQRT2 * k + k*k);
    this.a1 = 2 * (k*k - 1) * this.b;
    this.a2 = (1 - Math.SQRT2*k + k*k) * this.b;
  }
  tick(x) {
    const v = this.b * x;
    const y = v + this.z1;
    this.z1 = this.z2 - 2*v - this.a1*y;
    this.z2 = v - this.a2*y;
    return y;
  }
}

class Channel {
  constructor(rate) {
    this.cut = new LowCut(rate);
    this.deep = new Band(rate, 55, 1.15);
    this.kick = new Band(rate, 85, 1.25);
    this.body = new Band(rate, 175, 1.35);
    this.edge = new Band(rate, 4300, 0.85);
    this.low = 0;
    this.lp = 1 - Math.exp(-2 * Math.PI * 145 / rate);
    this.delay = new Float32Array(128);
  }
}

export class Engine {
  constructor(rate) {
    this.rate = rate;
    this.channels = [new Channel(rate), new Channel(rate)];
    this.settings = { mode: "auto", level: 75, bass: 0, warmth: 0, balance: 65, trim: -3, dry: false, cut:40, cutOn:true };
    this.sum = new Float64Array(9);
    this.avg = new Float64Array(9);
    this.leftBass = new Float32Array(128);
    this.adjust = new Float64Array(5);
    this.mix = new Float64Array(4);
    this.step = new Float64Array(4);
    this.gain = gain(-3);
    this.wet = 1;
    this.hz = 40;
    this.started = false;
    this.lastLimit = this.limit = 1;
    this.quiet = this.fast = this.slow = this.held = 0;
    this.peakIn = this.peakOut = 0;
    this.reduction = 0;
  }

  update(dt) {
    const s = this.settings, a = this.avg, b = this.adjust;
    const energy = this.sum[0];
    const nearSilence = energy < 1e-6;
    this.quiet = nearSilence ? this.quiet + dt : 0;
    // Freeze during pauses. Forget old gain after a sustained gap.
    const reset = this.quiet > 0.8;
    const speed = reset ? 1 : 1 - Math.exp(-dt / 0.55);
    for (let i = 0; i < a.length; ++i) {
      a[i] += ((reset ? 0 : this.sum[i]) - a[i]) * speed;
    }
    this.fast += (this.sum[3] - this.fast) * (1 - Math.exp(-dt / 0.035));
    this.slow += (this.sum[3] - this.slow) * (1 - Math.exp(-dt / 0.55));
    this.held = Math.max(this.held * Math.exp(-dt / 0.6),
      clamp((this.fast / (this.slow + 0.00001) - 1.7) / 2.8, 0, 1));
    const impact = s.mode === "soft" ? 0 : s.mode === "punch" ? 1 : this.held;
    const strength = s.balance / 100;
    const active = !nearSilence && a[0] > 0.000032;
    const ref = dbPower(a[0]);
    // Weighted RMS for level riding, not a LUFS meter. Never raise a silent intro.
    // Avoid turning up subsonic-dominated material rejected by the low cut.
    const target = clamp((-18 - ref) * 0.85, -10, a[0] > 0.08 * a[1] ? 6 : 0) * s.level / 100;
    const newLevel = reset || !s.level ? 0 : active ? target : b[0];
    b[0] += (newLevel - b[0]) * (1 - Math.exp(-dt / (reset ? 0.15 : newLevel < b[0] ? 0.28 : 1.65)));
    for (let i = 1; i <= 4; ++i) {
      const relative = dbPower(a[i + 1]) - ref;
      const low = i <= 2;
      const ideal = i === 1 ? -5 - 3 * impact : i === 2 ? -6 + 3 * impact : i === 3 ? -5 : -8;
      const presence = clamp((relative + 24) / 10, 0, 1);
      // Dynamic EQ only boosts existing bass. Upper bands are cut-only.
      let dest = clamp((ideal - relative) * 0.62, -5, low ? 2.5 * presence : 0) * strength;
      if (low) dest = clamp(dest + s.bass * (s.bass > 0 ? presence : 1), -6, 3);
      if (low && s.cutOn && s.cut > (i === 1 ? 55 : 85)) dest = Math.min(0, dest);
      if (i === 3) dest = clamp(dest + s.warmth, -5, 2);
      if (reset || !active) dest = reset ? 0 : b[i];
      b[i] += (dest - b[i]) * (1 - Math.exp(-dt / (reset ? 0.15 : dest < b[i] ? 0.16 : 0.85)));
    }
  }

  process(input, output) {
    const n = output[0].length, dt = n / this.rate;
    const s = this.settings, sums = this.sum;
    const cutoff = clamp(s.cut,20,150);
    // Comparison bypasses the tone and level rider, but keeps the low cut.
    const cutMix = s.cutOn ? 1 : 0;
    if (!this.started) {
      this.hz = cutoff;
      this.gain = gain(s.trim);
      this.wet = cutMix;
      this.started = true;
    }
    this.hz += (cutoff - this.hz) * (1 - Math.exp(-dt / 0.04));
    if (Math.abs(this.hz - cutoff) < 0.01) this.hz = cutoff;
    const nextGain = gain(s.trim + (s.dry ? 0 : this.adjust[0]));
    const transition = nextGain > this.gain ? 0.25 : 0.018;
    const endGain = this.gain + (nextGain - this.gain) * (1 - Math.exp(-dt / transition));
    const gainStep = (endGain - this.gain) / n;
    const wetStep = (cutMix - this.wet) * (1 - Math.exp(-dt / 0.018)) / n;
    const mix = this.mix, step = this.step;
    for (let k = 0; k < 4; k++) {
      const to = s.dry ? 0 : gain(this.adjust[k + 1]) - 1;
      step[k] = (to - mix[k]) * (1 - Math.exp(-dt / 0.018)) / n;
    }
    sums.fill(0);
    if (this.leftBass.length !== n) this.leftBass = new Float32Array(n);
    let peak = 0, inPeak = 0;
    for (let ch = 0; ch < 2; ++ch) {
      const src = input[ch] || input[0], out = output[ch], c = this.channels[ch];
      c.cut.tune(this.hz);
      if (c.delay.length !== n) c.delay = new Float32Array(n);
      for (let j = 0; j < n; ++j) {
        const raw = src ? src[j] : 0;
        const x = raw + (c.cut.tick(raw) - raw) * (this.wet + wetStep * j);
        const d = c.deep.tick(x), k = c.kick.tick(x), m = c.body.tick(x), h = c.edge.tick(x);
        c.low += (x - c.low) * c.lp;
        const weighted = x - 0.65 * c.low;
        sums[0] += weighted * weighted;
        const bass = d + k;
        if (!ch) this.leftBass[j] = bass;
        else sums[8] += this.leftBass[j] * bass;
        sums[6 + ch] += bass * bass;
        sums[1] += raw * raw;
        sums[2] += d * d;
        sums[3] += k * k;
        sums[4] += m * m;
        sums[5] += h * h;
        const y = (x + d * (mix[0] + step[0] * j) + k * (mix[1] + step[1] * j)
          + m * (mix[2] + step[2] * j) + h * (mix[3] + step[3] * j)) * (this.gain + gainStep * j);
        inPeak = Math.max(inPeak, Math.abs(raw));
        peak = Math.max(peak, Math.abs(y));
        out[j] = c.delay[j];
        c.delay[j] = y;
      }
    }
    this.gain = endGain;
    this.wet += wetStep * n;
    for (let i = 0; i < 4; i++) mix[i] += n * step[i];
    for (let i = 0; i < sums.length; i++) sums[i] /= 2 * n;
    this.update(dt);
    // One render quantum of lookahead. Both ends of the ramp are safe for
    // the delayed block. Same gain on L and R preserves the stereo image.
    const required = peak > ceiling ? ceiling / peak : 1;
    const end = Math.min(this.lastLimit, required, 1 - (1 - this.limit) * Math.exp(-dt / 0.15));
    let outPeak = 0;
    for (let i = 0; i < n; ++i) {
      const g = this.limit + (end - this.limit) * i / n;
      output[0][i] *= g;
      output[1][i] *= g;
      outPeak = Math.max(outPeak, Math.abs(output[0][i]), Math.abs(output[1][i]));
    }
    this.lastLimit = required;
    this.limit = end;
    this.peakIn = Math.max(this.peakIn, inPeak);
    this.peakOut = Math.max(this.peakOut, outPeak);
    this.reduction = Math.min(this.reduction, 20 * Math.log10(end));
  }
  read() {
    const a = this.avg;
    const correlation = Math.min(a[6], a[7]) > 1e-7 ? clamp(a[8] / Math.sqrt(a[6] * a[7]), -1, 1) : null;
    const data = { db: Array.from(this.adjust), peakIn: this.peakIn, peakOut: this.peakOut, reduction: this.reduction, correlation };
    this.peakIn = this.peakOut = this.reduction = 0;
    return data;
  }
}

if (typeof registerProcessor === "function") {
  registerProcessor("sound-filter", class extends AudioWorkletProcessor {
    constructor() {
      super();
      this.engine = new Engine(sampleRate);
      this.elapsed = 0;
      this.port.onmessage = e => Object.assign(this.engine.settings, e.data);
    }
    process(inputs, outputs) {
      this.engine.process(inputs[0], outputs[0]);
      this.elapsed += outputs[0][0].length;
      if (this.elapsed >= sampleRate / 10) {
        this.port.postMessage(this.engine.read());
        this.elapsed = 0;
      }
      return true;
    }
  });
}
