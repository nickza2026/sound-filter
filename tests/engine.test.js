import { test } from 'node:test';
import assert from 'node:assert/strict';
import { Engine } from '../extension/engine.js';

const db = amplitude => 20 * Math.log10(amplitude);
const sine = (hz, amount) => t => amount * Math.sin(2*Math.PI*hz*t);

function play(e, seconds, signal, right = signal) {
  const stereo = () => [new Float32Array(128),new Float32Array(128)];
  const input = stereo(), output = stereo();
  const blocks = Math.ceil(seconds * e.rate / 128);
  let sum = 0, peak = 0, count = 0, difference = 0;
  for (let block = 0; block < blocks; ++block) {
    for (let i=0; i<128; ++i) {
      const t = (block*128+i) / e.rate;
      input[0][i] = signal(t);
      input[1][i] = right(t);
    }
    e.process(input, output);
    for (let i=0; i<128; ++i) {
      const l = output[0][i], r = output[1][i];
      peak = Math.max(peak,Math.abs(l),Math.abs(r));
      difference = Math.max(difference,Math.abs(l-r));
      if (block >= 0.8*blocks) { sum+=l*l; count++; }
    }
  }
  assert.ok(Number.isFinite(peak));
  return {peak, rms:Math.sqrt(sum/count), difference, ...e.read()};
}

for (const rate of [44100,48000]) {
  test('40 Hz lower edge and roll-off at '+rate, () => {
    for (const [hz, target] of [[20,-12.3],[40,-3.01],[85,-0.21],[1000,0]]) {
      const e = new Engine(rate);
      Object.assign(e.settings, {balance:0,level:0,trim:0});
      const {rms}=play(e,1,sine(hz,0.1));
      assert.ok(Math.abs(db(rms*Math.SQRT2/0.1)-target)<0.2);
    }
  });

  test('quiet to loud and back, level gap narrows at '+rate, () => {
    const e = new Engine(rate);
    const soft = play(e,6,sine(1000,0.07));
    const loud = play(e,5,sine(1000,0.44));
    const returnSoft = play(e,7,sine(1000,0.07));
    const gap = db(loud.rms/soft.rms);
    console.log(rate+' Hz: '+db(0.44/0.07).toFixed(1)+' dB input gap, '+gap.toFixed(1)+' dB output gap');
    assert.ok(gap > 0 && gap < 8);
    assert.ok(Math.abs(db(soft.rms/returnSoft.rms))<0.6);
  });

  test('linked limiter catches a transient on either channel at '+rate, () => {
    const e = new Engine(rate);
    Object.assign(e.settings,{trim:0,bass:3});
    const result = play(e,1, sine(500,0.2), t=> t>0.3 && t<0.301 ? 3 : 0);
    assert.ok(result.peak<=10**(-2/20)+1e-6 && result.peak>0.75);
    assert.ok(result.reduction < -7);
  });
}

test('boosts a thin mix, reins in strong bass and preserves stereo', () => {
  const e = new Engine(48000);
  const mix = amount => t => sine(850,0.17)(t)+sine(85,amount)(t);
  const thin = play(e,5,mix(0.043));
  const thick = play(e,5,mix(0.48));
  assert.ok(thin.db[2]>0.5 && thick.db[2]<-1);
  assert.equal(thin.difference,0);
  assert.ok(thick.correlation>0.99);
  const opposite = play(e,6,sine(85,0.2),sine(85,-0.2));
  assert.ok(opposite.correlation < -0.99);
});

test('soft and punch change the bass weighting', () => {
  const e = new Engine(48000);
  const mix = t=>sine(750,0.2)(t)+sine(65,0.15)(t);
  e.settings.mode='soft';
  const soft=play(e,5,mix);
  e.settings.mode='punch';
  const punch=play(e,5,mix);
  assert.ok(soft.db[1]>punch.db[1]+0.5 && punch.db[2]>soft.db[2]+0.5);
});

test('no input, mono input, silence reset, dry and trim', () => {
  const e = new Engine(44100);
  const out=[new Float32Array(128),new Float32Array(128)];
  e.process([],out);
  e.process([new Float32Array(128).fill(0.1)],out);
  e.process([],out);
  assert.deepEqual(out[0],out[1]);
  assert.ok(out[0][0]>0);
  play(e,3,sine(440,0.06));
  const silence=play(e,3,()=>0);
  assert.ok(silence.rms<1e-9 && Math.abs(silence.db[0])<0.01);
  Object.assign(e.settings,{dry:true,trim:-6,cutOn:false});
  const dry=play(e,2,sine(20,0.1));
  assert.ok(Math.abs(db(dry.rms*Math.SQRT2/0.1)+6)<0.1);
});

test('adjustable cutoff, comparison retains low cut, switch off restores bass', () => {
  for (const cut of [20,40,80,113,150]) {
    const e = new Engine(48000);
    Object.assign(e.settings,{cut,dry:true,trim:0});
    const tone=sine(cut,0.1);
    const filtered=play(e,2,tone);
    e.settings.cutOn=false;
    const unfiltered=play(e,2,tone);
    assert.ok(Math.abs(db(filtered.rms/unfiltered.rms)+3.01)<0.15);
    e.settings.cutOn=true;
    e.settings.cut=150;
    const changed=play(e,2,tone);
    assert.ok(changed.rms<=filtered.rms*1.01);
  }
});
