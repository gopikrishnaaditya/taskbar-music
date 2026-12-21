// Passes messages between the YouTube Music page (ytmusic.js) and the extension.
(() => {
  let port;

  function toPage(message) {
    document.dispatchEvent(new CustomEvent('npw-to-page', { detail: JSON.stringify(message) }));
  }

  function connect() {
    if (!chrome.runtime?.id) return; // the extension was reloaded; a fresh copy takes over
    port = chrome.runtime.connect({ name: 'ytmusic' });
    port.onMessage.addListener(toPage);
    port.onDisconnect.addListener(() => { port = null; setTimeout(connect, 1000); });
    toPage({ type: 'hello' });
  }

  document.addEventListener('npw-from-page', (event) => {
    try { port?.postMessage(JSON.parse(event.detail)); } catch { /* reconnecting */ }
  });

  connect();
})();
