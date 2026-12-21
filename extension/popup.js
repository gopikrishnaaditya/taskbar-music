const MUSIC = 'music.youtube.com';
const hostOf = (origin) => origin.replace(/^[^:]+:\/\//, '').replace(/\/.*$/, '');
const plain = (host) => host.replace(/^www\./, '');

function siteRow(host, origin, on) {
  const li = document.createElement('li');
  const mark = document.createElement('span');
  mark.className = 'mark';
  mark.setAttribute('aria-hidden', 'true');
  const name = document.createElement('span');
  name.className = 'name';
  name.textContent = host === MUSIC ? 'YouTube Music' : plain(host);
  mark.textContent = name.textContent[0].toUpperCase();
  li.append(mark, name);

  if (host === MUSIC) {
    const always = document.createElement('span');
    always.className = 'always';
    always.textContent = 'Always on';
    li.append(always);
    return li;
  }
  const toggle = document.createElement('button');
  toggle.className = 'switch';
  toggle.setAttribute('role', 'switch');
  toggle.setAttribute('aria-checked', String(on));
  toggle.setAttribute('aria-label', `Show ${plain(host)} on the taskbar`);
  toggle.onclick = async () => {
    if (on) await chrome.permissions.remove({ origins: [origin] });
    else await chrome.permissions.request({ origins: [origin] });
    render();
  };
  li.append(toggle);
  return li;
}

async function render() {
  const { origins = [] } = await chrome.permissions.getAll();
  const added = origins.filter((o) => hostOf(o) !== MUSIC && hostOf(o) !== '127.0.0.1');
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  const url = tab?.url ? new URL(tab.url) : null;
  const here = url && /^https?:$/.test(url.protocol) ? url.hostname : '';
  const offer = here && here !== MUSIC && !added.some((o) => hostOf(o) === here);

  const rows = [siteRow(MUSIC)];
  if (offer) rows.push(siteRow(here, `*://${here}/*`, false)); // the site you are on now
  rows.push(...added.map((o) => siteRow(hostOf(o), o, true)));
  document.getElementById('sites').replaceChildren(...rows);
  document.getElementById('hint').textContent = offer
    ? `Turn on ${plain(here)} to see and control what it plays.`
    : 'To add a site, open it in a tab and click this button again.';
}

chrome.runtime.sendMessage('status').then((s) => {
  const status = document.getElementById('status');
  status.dataset.state = s?.connected ? 'on' : 'off';
  status.textContent = s?.connected ? 'Connected to your taskbar' : 'The taskbar widget isn’t running';
  document.getElementById('start').hidden = !!s?.connected;
});
render();

// Opening the link asks Windows to start the widget (the browser checks with you the first time).
document.getElementById('start').onclick = (e) => {
  e.preventDefault();
  chrome.tabs.update({ url: 'nowplaying-widget:open' });
  setTimeout(() => window.close(), 300);
};
