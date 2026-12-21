// Runs only on extra sites you switch on in the extension's popup.
// Reports the audio or video that is playing there and handles play, pause and seek.
(() => {
  if (window.__nowPlayingSite) return;
  window.__nowPlayingSite = true;

  let media = null;
  let port = null;

  function state() {
    const meta = navigator.mediaSession?.metadata;
    const finite = Number.isFinite(media.duration);
    return {
      type: 'state',
      title: meta?.title || document.title,
      artist: meta?.artist || location.hostname.replace(/^www\./, ''),
      art: meta?.artwork?.[meta.artwork.length - 1]?.src ?? '',
      playing: !media.paused && !media.ended,
      position: finite ? media.currentTime : 0,
      duration: finite ? media.duration : 0,
      canPrevious: false,
      canNext: false,
      canSeek: finite,
      liked: false,
      id: '',
    };
  }

  const report = () => {
    if (!media) return;
    if (!media.isConnected && media.paused) { media = null; port?.postMessage({ type: 'state', title: '' }); return; }
    try { port?.postMessage(state()); } catch { /* reconnecting */ }
  };

  function connect() {
    if (port || !chrome.runtime?.id) return;
    port = chrome.runtime.connect({ name: 'site' });
    port.onMessage.addListener((m) => {
      if (m.type !== 'command' || !media) return;
      if (m.name === 'toggle') media.paused ? media.play() : media.pause();
      if (m.name === 'seek') media.currentTime = m.value;
    });
    port.onDisconnect.addListener(() => { port = null; if (media) setTimeout(() => { connect(); report(); }, 1000); });
  }

  // Ignore silent previews and background videos.
  const audible = (m) => !m.muted && m.volume > 0;

  function use(m) {
    if (!(m instanceof HTMLMediaElement) || !audible(m)) return;
    media = m;
    connect();
    report();
    setTimeout(report, 1500); // titles often arrive just after playback starts
  }

  document.addEventListener('playing', (e) => use(e.target), true);
  document.addEventListener('volumechange', (e) => { if (!e.target.paused) use(e.target); }, true);
  for (const e of ['pause', 'ended', 'seeked', 'durationchange']) {
    document.addEventListener(e, (event) => { if (event.target === media) report(); }, true);
  }
  setInterval(() => { if (media && !media.paused) report(); }, 5000);
  for (const m of document.querySelectorAll('video, audio')) if (!m.paused) use(m);
})();
