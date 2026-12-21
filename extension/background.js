// Links browser tabs to the taskbar widget over a connection that stays on this PC.
const WIDGET = '127.0.0.1:47615/';
const YTM = 'https://music.youtube.com/';

const sources = new Map(); // port -> { kind, state, since }
let active = null;         // the source the widget is showing
let socket = null;
const waiting = [];          // requests held until a YouTube Music tab is ready
let opening = false;

// ---- Widget connection ---------------------------------------------------------------------

let checking = false;
let retryDelay = 3000;
let retryTimer = null;
const retry = () => {
  if (!sources.size || retryTimer) return;
  const delay = retryDelay;
  retryDelay = Math.min(15000, Math.round(retryDelay * 1.6));
  retryTimer = setTimeout(() => { retryTimer = null; connectWidget(); }, delay);
};

async function connectWidget() {
  if (socket || checking) return;
  // The widget may simply be closed. Ask first, because a refused WebSocket is logged as an error.
  checking = true;
  const running = await fetch(`http://${WIDGET}`, { cache: 'no-store' }).then(() => true, () => false);
  checking = false;
  if (!running) {
    updateBadge();
    return retry();
  }
  retryDelay = 3000;
  if (retryTimer) { clearTimeout(retryTimer); retryTimer = null; }
  const ws = new WebSocket(`ws://${WIDGET}`);
  socket = ws;
  ws.onopen = () => { retryDelay = 3000; show(); updateBadge(); };
  ws.onmessage = (e) => fromWidget(JSON.parse(e.data));
  ws.onclose = () => {
    if (socket === ws) socket = null;
    updateBadge();
    retry();
  };
}

const connected = () => socket?.readyState === WebSocket.OPEN;
const toWidget = (message) => { if (connected()) socket.send(JSON.stringify(message)); };

function updateBadge() {
  chrome.action.setBadgeText({ text: connected() ? '' : '!' });
  chrome.action.setTitle({ title: connected() ? 'Now Playing Widget: connected' : 'Now Playing Widget: the taskbar widget is not running' });
}

function fromWidget(m) {
  if (m.type === 'command') active?.postMessage(m);
  if (m.type === 'request') {
    const port = musicPort();
    if (port && m.name === 'open') toWidget({ type: 'result', id: m.id, data: {} });
    else if (port) port.postMessage(m);
    else withoutMusic(m);
  }
}

// No YouTube Music tab is answering. Wake one that is already open, but never open a new one unasked.
async function withoutMusic(m) {
  const [tab] = await chrome.tabs.query({ url: YTM + '*' });
  if (!tab && m.name !== 'open') return toWidget({ type: 'result', id: m.id, error: 'no-tab' });
  waiting.push(m);
  if (opening) return;
  opening = true;
  setTimeout(() => {
    opening = false;
    waiting.splice(0).forEach((w) => toWidget({ type: 'result', id: w.id, error: 'YouTube Music took too long to open.' }));
  }, 30000);
  if (!tab) await chrome.tabs.create({ url: YTM, active: false });
  else if (tab.discarded) await chrome.tabs.reload(tab.id);
  else setTimeout(() => { if (!musicPort()) chrome.tabs.reload(tab.id); }, 4000); // usually it just reconnects
}

function musicReady(port) {
  opening = false;
  for (const m of waiting.splice(0)) {
    if (m.name === 'open') toWidget({ type: 'result', id: m.id, data: {} });
    else port.postMessage(m);
  }
}

// ---- Choosing what to show -------------------------------------------------------------------

function musicPort() {
  if (active && sources.get(active)?.kind === 'ytmusic') return active;
  for (const [port, s] of sources) if (s.kind === 'ytmusic' && s.ready) return port;
  return null;
}

// Whatever started playing last wins; when nothing plays, keep showing the last one.
function choose() {
  let best = null;
  for (const [port, s] of sources) {
    if (s.state?.playing && (!best || s.since > sources.get(best).since)) best = port;
  }
  if (!best && sources.get(active)?.state?.title) best = active;
  if (!best) for (const [port, s] of sources) if (s.state?.title) { best = port; break; }
  active = best;
}

function show() {
  choose();
  const s = sources.get(active);
  toWidget(s ? { ...s.state, source: s.kind } : { type: 'state', title: '' });
}

chrome.runtime.onConnect.addListener((port) => {
  if (port.name !== 'ytmusic' && port.name !== 'site') return;
  const source = { kind: port.name, state: null, since: 0, ready: false };
  sources.set(port, source);
  retryDelay = 3000;
  connectWidget();
  port.onMessage.addListener((m) => {
    if (m.type === 'result') return toWidget(m);
    if (m.type !== 'state') return;
    if (m.playing && !source.state?.playing) source.since = Date.now();
    source.state = m;
    if (!source.ready) {
      source.ready = true;
      if (source.kind === 'ytmusic') musicReady(port);
    }
    const before = active;
    choose();
    if (active === port || active !== before) show();
  });
  port.onDisconnect.addListener(() => { sources.delete(port); if (active === port) active = null; show(); });
});


// ---- Sites you switched on ---------------------------------------------------------------------
// The browser's own site permissions are the list, so there is nothing else to keep in step.

async function syncSites() {
  const { origins = [] } = await chrome.permissions.getAll();
  const wanted = origins.filter((o) => !o.startsWith(YTM) && !o.includes('127.0.0.1'));
  const existing = await chrome.scripting.getRegisteredContentScripts({ ids: ['sites'] });
  if (existing.length) await chrome.scripting.unregisterContentScripts({ ids: ['sites'] });
  if (wanted.length) {
    await chrome.scripting.registerContentScripts([{
      id: 'sites', js: ['site.js'], matches: wanted, excludeMatches: [YTM + '*'], allFrames: true, runAt: 'document_idle',
    }]);
  }
  return wanted;
}

async function inject(matches, files, world = 'ISOLATED') {
  for (const tab of await chrome.tabs.query({ url: matches })) {
    if (tab.discarded) continue;
    try {
      await chrome.scripting.executeScript({ target: { tabId: tab.id, allFrames: files[0] === 'site.js' }, files, world });
    } catch { /* tabs the browser protects */ }
  }
}

chrome.permissions.onAdded.addListener(async ({ origins = [] }) => {
  await syncSites();
  if (origins.length) await inject(origins, ['site.js']);
});

chrome.permissions.onRemoved.addListener(async () => {
  await syncSites();
  for (const [port, s] of sources) if (s.kind === 'site') { port.disconnect(); sources.delete(port); if (active === port) active = null; }
  show();
});

chrome.runtime.onInstalled.addListener(async () => {
  const sites = await syncSites();
  // Pick up tabs that were already open.
  await inject([YTM + '*'], ['bridge.js']);
  await inject([YTM + '*'], ['ytmusic.js'], 'MAIN');
  if (sites.length) await inject(sites, ['site.js']);
});

chrome.runtime.onMessage.addListener((m, sender, reply) => {
  if (m === 'status') reply({ connected: connected() });
});

// The browser puts idle extensions to sleep; this wakes us to find the widget again.
chrome.alarms.create('connect', { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(connectWidget);
chrome.runtime.onStartup.addListener(connectWidget);
connectWidget();
