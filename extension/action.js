// The control tab owns the audio graph, so service worker suspension is harmless.
const panel = chrome.runtime.getURL("panel.html");

async function openPanel(tab) {
  const isMusic = /^https:\/\/(?:www\.|music\.|m\.)?youtube\.com\//i.test(tab.url || "");
  const open = await chrome.runtime.sendMessage("find-panel").catch(() => null);
  if (open) {
    await chrome.windows.update(open.windowId, { focused: true });
    const change = {active:true};
    if (!open.active && isMusic && open.sourceId !== tab.id) change.url = panel + "?source=" + tab.id;
    await chrome.tabs.update(open.id, change);
    return;
  }
  const created = await chrome.tabs.create({ url: isMusic ? panel + "?source=" + tab.id : panel });
  // Ignore a second click until the first tab can answer find-panel.
  if (created.status !== "complete") await new Promise(resolve => {
    const done = () => {
      clearTimeout(timer);
      chrome.tabs.onUpdated.removeListener(onUpdate);
      chrome.tabs.onRemoved.removeListener(onRemove);
      resolve();
    };
    const onUpdate = (id, change) => { if (id === created.id && change.status === "complete") done(); };
    const onRemove = id => { if (id === created.id) done(); };
    const timer = setTimeout(done, 3000);
    chrome.tabs.onUpdated.addListener(onUpdate);
    chrome.tabs.onRemoved.addListener(onRemove);
    chrome.tabs.get(created.id).then(t => { if (t.status === "complete") done(); }, done);
  });
}

let opening;
function launch(tab) {
  if (!opening) opening = openPanel(tab).finally(() => { opening = null; });
  return opening;
}
chrome.action.onClicked.addListener(launch);
