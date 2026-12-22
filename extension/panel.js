"use strict";
const el = id => document.getElementById(id);
const sourceId = Number(new URL(location.href).searchParams.get("source"));
const valid = url => /^https:\/\/(?:www\.|music\.|m\.)?youtube\.com\//i.test(url || "");
const defaults = { mode:"auto", level:75, bass:0, warmth:0, balance:65, trim:-3, cut:40, cutOn:true };
const profiles = {
  pa: defaults,
  desk: { ...defaults, cut:80, bass:-1, warmth:0.5, trim:-6, balance:45 }
};
const hints = {
  auto: "ปรับระหว่าง 55 และ 85 Hz ตามจังหวะของเพลง",
  soft: "เน้นน้ำหนักช่วง 55 Hz สำหรับเพลงช้า",
  punch: "เน้นแรงกระแทกช่วง 85 Hz สำหรับเพลงจังหวะชัด"
};
const specs = [
  ["level", "ปรับความดังข้ามเพลง", 0, 100, 1, "%"],
  ["bass", "น้ำหนักเบส · 55 / 85 Hz", -5, 3, 0.5, " dB"],
  ["warmth", "ความอิ่ม · 175 Hz", -3, 2, 0.5, " dB"],
  ["balance", "ปรับสมดุลอัตโนมัติ", 0, 100, 1, "%"],
  ["trim", "ระดับส่งออก", -18, 0, 0.5, " dB"]
];
let settings, session = null, dry = false;
function readProfile(id) {
  const saved = { ...profiles[id] };
  try {
    const stored = JSON.parse(localStorage.getItem(id) || "{}");
    for (const [key,,min,max] of specs) {
      if (Number.isFinite(stored[key]) && stored[key] >= min && stored[key] <= max) saved[key] = stored[key];
    }
    if (Object.hasOwn(hints, stored.mode)) saved.mode = stored.mode;
    if (Number.isInteger(stored.cut) && stored.cut >= 20 && stored.cut <= 150) saved.cut = stored.cut;
    if (typeof stored.cutOn === "boolean") saved.cutOn = stored.cutOn;
  } catch {}
  return saved;
}
try {
  if (localStorage.getItem("profile") === "desk") el("profile").value = "desk";
} catch {}
let profile = el("profile").value;
settings = readProfile(profile);
function acceptLevel(next) {
  const rise = next.trim - settings.trim;
  return !session || rise <= 3 || confirm("ระดับส่งออกจะเพิ่ม "+rise+" dB ควรลดเสียงที่ลำโพงหรือมิกเซอร์ก่อน ยืนยันการเปลี่ยนระดับเสียงไหม");
}
el("profile").onchange = () => {
  const next = readProfile(el("profile").value);
  if (!acceptLevel(next)) { el("profile").value = profile; return; }
  profile = el("profile").value;
  settings = next;
  dry = false;
  saveChanges();
};
el("cutOn").onchange = () => { settings.cutOn = el("cutOn").checked; saveChanges(); };
el("cut").oninput = () => { settings.cut = el("cut").valueAsNumber; saveChanges(); };

for (const [key,label,min,max,step] of specs) {
  const row = document.createElement("div");
  row.innerHTML = '<label for="'+key+'">'+label+'<output id="'+key+'Value"></output></label>' +
    '<input type="range" id="'+key+'" min="'+min+'" max="'+max+'" step="'+step+'">';
  el("sliders").append(row);
  el(key).oninput = () => { settings[key] = el(key).valueAsNumber; saveChanges(); };
}
const modes = document.querySelectorAll("[data-mode]");
for (const button of modes) button.onclick = () => { settings.mode = button.dataset.mode; saveChanges(); };
el("reset").onclick = () => {
  if (!acceptLevel(profiles[profile])) return;
  settings = { ...profiles[profile] };
  dry = false;
  saveChanges();
};
el("compare").onclick = () => { dry = !dry; sync(); };

function sync() {
  el("cutOn").checked = settings.cutOn;
  el("cut").disabled = !settings.cutOn;
  el("cut").value = settings.cut;
  el("cutValue").textContent = settings.cutOn ? settings.cut+" Hz" : "ปิด";
  for (const [key,,,,,unit] of specs) {
    el(key).value = settings[key];
    el(key+"Value").textContent = (key === "bass" && settings[key] > 0 ? "+" : "") + settings[key] + unit;
  }
  for (const button of modes) button.setAttribute("aria-pressed", button.dataset.mode === settings.mode);
  el("hint").textContent = hints[settings.mode];
  el("compare").textContent = dry ? "กลับไปเสียงปรับ" : "เทียบก่อนปรับ";
  el("compare").setAttribute("aria-pressed", dry);
  if (session?.node) {
    session.node.port.postMessage({ ...settings, dry });
    el("state").textContent = dry ? "ปิด EQ และปรับดังอัตโนมัติ" : "กำลังกรองเสียง";
    el("notice").textContent = dry ? "คงค่า Low Cut ระดับส่งออก และลิมิตเตอร์ไว้" :
      "คงเสียงใน YouTube ไว้ระดับเดิม • ลดมิกเซอร์ก่อนหยุด เพราะเสียงอาจดังขึ้น";
  }
}

function saveChanges() {
  sync();
  try {
    localStorage.setItem("profile", profile);
    localStorage.setItem(profile, JSON.stringify(settings));
  } catch {}
}

function meter(parent, name) {
  const split = parent === "bands";
  const row = document.createElement("div");
  row.className = "meter";
  row.innerHTML = '<span>'+name+'</span><div class="track"><i></i></div><output>—</output>';
  el(parent).append(row);
  if (split) row.children[1].classList.add("split");
  const bar = row.querySelector("i"), value = row.querySelector("output");
  return db => {
    const width = Math.min(50, Math.abs(db || 0) * 5);
    bar.style.left = (split ? db < 0 ? 50-width : 50 : 0) + "%";
    bar.style.width = (split ? width : db == null ? 0 : Math.max(0, Math.min(100, (60+db)*100/60))) + "%";
    bar.style.background = (split ? db < -0.05 : db > -3) ? "var(--gold)" : "var(--mint)";
    value.textContent = db == null ? "—" : !split && db < -60 ? "<−60" : (db >= 0.05 ? "+" : "")+db.toFixed(1);
  };
}
const peaks = ["เข้า", "ออก"].map(name => meter("peaks", name));
const bands = ["ความดังรวม","ลึก · 55 Hz","เตะ · 85 Hz","อิ่ม · 175 Hz","ใส · 4.3 kHz","ลิมิตเตอร์"].map(name => meter("bands", name));
function draw(data) {
  if (document.hidden && data) return;
  peaks[0](data && 20 * Math.log10(data.peakIn));
  peaks[1](data && 20 * Math.log10(data.peakOut));
  for (let i = 0; i < 5; i++) bands[i](data && (dry ? 0 : data.db[i]));
  bands[5](data?.reduction);
  const r = data?.correlation, warning = r != null && r < -0.35;
  el("phase").textContent = r == null ? "—" : r.toFixed(2);
  el("phaseHint").textContent = warning ? "ถ้าติดลบต่อเนื่อง เบสอาจหายเมื่อรวมเป็นโมโน" : "ตรวจจากเสียงในแท็บ ก่อนออกช่องหูฟัง";
  el("phaseHint").classList.toggle("warning", warning);
}

function stop(message) {
  const prev = session;
  session = null;
  clearTimeout(prev?.timer);
  prev?.node?.port.close();
  prev?.stream?.getTracks().forEach(t => t.stop());
  prev?.ctx.close().catch(() => {});
  dry = false;
  el("run").disabled = !sourceId;
  el("run").classList.remove("stop");
  el("compare").disabled = true;
  el("run").textContent = "เริ่มกรองเสียง";
  el("state").textContent = "ปิดการกรอง";
  el("state").classList.remove("live");
  el("rate").textContent = "dBFS";
  el("notice").textContent = message || "คืนเสียงให้ Chrome แล้ว • ระบบไม่แตะเสียงจาก SONAR";
  draw(null);
  sync();
}

function getStreamId() {
  return new Promise((resolve,reject) => {
    chrome.tabCapture.getMediaStreamId({targetTabId:sourceId}, id => {
      const err = chrome.runtime.lastError;
      if (err || !id) reject(new Error(err?.message || "ไม่พบสัญญาณจากแท็บ"));
      else resolve(id);
    });
  });
}
async function start() {
  const current = {ctx:new AudioContext({latencyHint:"interactive"})};
  session = current;
  const ctx = current.ctx;
  el("run").textContent = "ยกเลิก";
  el("run").classList.add("stop");
  el("state").textContent = "กำลังเชื่อมต่อ";
  current.timer = setTimeout(() => {
    if (session === current) stop("เชื่อมต่อไม่สำเร็จภายใน 12 วินาที • ลองเปิดแผงจาก YouTube ใหม่");
  }, 12000);
  try {
    await Promise.all([ctx.resume(),ctx.audioWorklet.addModule("engine.js")]);
    if (current !== session) return;
    const tab = await chrome.tabs.get(sourceId);
    if (current !== session) return;
    if (!valid(tab.url)) throw new Error("กรุณาเปิดจากแท็บ YouTube อีกครั้ง");
    const node = new AudioWorkletNode(ctx, "sound-filter", {numberOfInputs:1,numberOfOutputs:1,outputChannelCount:[2]});
    node.addEventListener("processorerror", () => {
      if (session === current) stop("ตัวประมวลผลหยุดทำงาน • คืนเสียงให้ Chrome แล้ว");
    });
    node.port.onmessage = e => { if (session === current) draw(e.data); };
    if (current !== session) return;
    const id = await getStreamId();
    if (current !== session) return;
    const stream = await navigator.mediaDevices.getUserMedia({
      audio:{mandatory:{chromeMediaSource:"tab",chromeMediaSourceId:id}}, video:false
    });
    if (current !== session) { stream.getTracks().forEach(t=>t.stop()); return; }
    current.stream = stream;
    current.node = node;
    clearTimeout(current.timer);
    stream.getAudioTracks()[0].onended = () => { if (session === current) stop("การส่งเสียงจาก YouTube สิ้นสุดแล้ว"); };
    sync();
    ctx.createMediaStreamSource(stream).connect(node).connect(ctx.destination);
    el("rate").textContent = ctx.sampleRate / 1000 + " kHz · dBFS";
    el("run").textContent = "หยุดและคืนเสียง";
    el("run").classList.add("stop");
    el("run").disabled = el("compare").disabled = false;
    el("state").classList.add("live");
  } catch (err) {
    if (session === current) stop("เริ่มไม่ได้ • ปิดแผงแล้วคลิกไอคอนบน YouTube ใหม่ ("+err.message+")");
  }
}
el("run").onclick = () => session ? stop() : start().catch(err => stop(err.message));
window.addEventListener("pagehide", () => stop());
function detach() {
  stop("ปิดแผงนี้ แล้วคลิกไอคอน Sound Filter ที่แท็บ YouTube ที่ต้องการ");
  el("run").disabled = true;
}
chrome.tabs.onRemoved.addListener(id => { if (id === sourceId) detach(); });
chrome.tabs.onUpdated.addListener((id, change, tab) => {
  if (id === sourceId && (change.url || change.status === "complete") && !valid(tab.url)) detach();
});
chrome.runtime.onMessage.addListener((message, sender, reply) => {
  if (message !== "find-panel") return;
  chrome.tabs.getCurrent(tab => reply({active:!!session, sourceId, id:tab.id, windowId:tab.windowId}));
  return true;
});
if (!sourceId) detach();
else { sync(); draw(null); }
