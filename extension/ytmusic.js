// Runs inside the YouTube Music page. Reads what is playing and answers the widget's requests
// through the page's own request function, so it never touches cookies or sign-in details.
(() => {
  window.__nowPlayingWidget?.stop();

  let cachedApp = null, cachedPlayer = null, cachedVideo = null, cachedQueue = null, cachedLike = null;
  const cached = (el, selector) => (el && el.isConnected ? el : document.querySelector(selector));
  const app = () => (cachedApp = cached(cachedApp, 'ytmusic-app'));
  const player = () => (cachedPlayer = cached(cachedPlayer, '#movie_player'));
  const video = () => (cachedVideo = cached(cachedVideo, '#movie_player video'));
  const store = () => (cachedQueue = cached(cachedQueue, '#queue'))?.queue?.store?.store;
  const likeElement = () => (cachedLike = cached(cachedLike, 'ytmusic-player-bar ytmusic-like-button-renderer'));
  const text = (t) => (t?.runs ?? []).map((r) => r.text).join('') || t?.simpleText || '';

  function find(node, key, out = []) {
    if (node && typeof node === 'object') {
      for (const k in node) {
        if (k === key) out.push(node[k]);
        else find(node[k], key, out);
      }
    }
    return out;
  }

  // Smallest image that is still sharp in the panel.
  function art(node) {
    const all = find(node, 'thumbnails')[0] ?? [];
    return (all.find((t) => t.width >= 110) ?? all[all.length - 1])?.url ?? '';
  }

  // ---- Turning YouTube Music's data into simple items -------------------------------------

  const playOf = (node) => {
    const e = find(node, 'playNavigationEndpoint')[0] ?? {};
    const own = node?.navigationEndpoint ?? {};
    const pick = e.watchEndpoint || e.watchPlaylistEndpoint ? e : own;
    if (pick.watchEndpoint) return JSON.stringify({ watchEndpoint: pick.watchEndpoint });
    if (pick.watchPlaylistEndpoint) return JSON.stringify({ watchPlaylistEndpoint: pick.watchPlaylistEndpoint });
    return '';
  };

  function row(r) {
    const cols = (r.flexColumns ?? []).map((c) => text(c.musicResponsiveListItemFlexColumnRenderer?.text));
    const browseId = r.navigationEndpoint?.browseEndpoint?.browseId ?? '';
    return {
      title: cols[0] ?? '',
      subtitle: cols.slice(1).filter(Boolean).join(' • '),
      length: text(r.fixedColumns?.[0]?.musicResponsiveListItemFixedColumnRenderer?.text),
      art: art(r.thumbnail),
      play: playOf({ overlay: r.overlay, navigationEndpoint: r.navigationEndpoint }),
      browseId,
    };
  }

  function card(r) {
    return {
      title: text(r.title),
      subtitle: text(r.subtitle),
      length: '',
      art: art(r.thumbnailRenderer),
      play: playOf({ overlay: r.thumbnailOverlay, navigationEndpoint: r.navigationEndpoint }),
      browseId: r.navigationEndpoint?.browseEndpoint?.browseId ?? '',
    };
  }

  function items(contents) {
    return (contents ?? [])
      .map((c) =>
        c.musicResponsiveListItemRenderer ? row(c.musicResponsiveListItemRenderer)
        : c.musicTwoRowItemRenderer ? card(c.musicTwoRowItemRenderer)
        : null)
      .filter((i) => i && i.title && (i.play || i.browseId));
  }

  // Every page (home, library, playlist, album, artist, search) becomes a list of titled sections.
  function sections(node, out = []) {
    if (!node || typeof node !== 'object') return out;
    for (const k in node) {
      const v = node[k];
      let title, list;
      if (k === 'musicCarouselShelfRenderer') {
        title = text(v.header?.musicCarouselShelfBasicHeaderRenderer?.title);
        list = items(v.contents);
      } else if (k === 'musicShelfRenderer' || k === 'musicPlaylistShelfRenderer') {
        title = text(v.title);
        list = items(v.contents);
      } else if (k === 'gridRenderer') {
        title = text(v.header?.gridHeaderRenderer?.title);
        list = items(v.items);
      } else if (k === 'musicCardShelfRenderer') {
        title = 'Top result';
        const first = {
          title: text(v.title), subtitle: text(v.subtitle), length: '', art: art(v.thumbnail),
          play: playOf({ overlay: v.thumbnailOverlay, navigationEndpoint: v.title?.runs?.[0]?.navigationEndpoint }),
          browseId: v.title?.runs?.[0]?.navigationEndpoint?.browseEndpoint?.browseId ?? '',
        };
        list = [first, ...items(v.contents)].filter((i) => i.title && (i.play || i.browseId));
      } else if (k === 'itemSectionRenderer') {
        // Search sometimes wraps every single result in its own section; merge those.
        const loose = items(v.contents);
        if (loose.length) {
          const last = out[out.length - 1];
          if (last?.loose) last.items.push(...loose);
          else out.push({ title: 'Results', items: loose, loose: true });
        } else sections(v, out);
        continue;
      } else {
        sections(v, out);
        continue;
      }
      if (list.length) out.push({ title, items: list });
    }
    return out;
  }

  const page = (title, data, extra = {}) => ({
    title,
    ...extra,
    sections: sections(data.contents).map(({ title: t, items: i }) => ({ title: t, items: i })),
  });

  // ---- Requests from the widget -----------------------------------------------------------

  const fetchYt = async (path, body) => {
    const r = await app().networkManager.fetch(path, body);
    if (!r || r.error) throw new Error(r?.error?.message || 'YouTube Music did not answer');
    return r;
  };

  // Just the playing song, cached while the track and queue shape stay the same so the 1-second
  // poll doesn't rebuild and search the whole queue every tick.
  let cachedItemKey = '';
  let cachedItem = null;

  function currentQueueItem(videoId) {
    const q = store()?.getState()?.queue;
    const itemsLen = q?.items?.length ?? 0;
    const autoLen = q?.automixItems?.length ?? 0;
    const sel = q?.selectedItemIndex ?? -1;
    const key = `${videoId}|${itemsLen}|${autoLen}|${sel}`;
    if (key === cachedItemKey) return cachedItem;
    const unwrap = (raw) => raw?.playlistPanelVideoRenderer ?? raw?.playlistPanelVideoWrapperRenderer?.primaryRenderer?.playlistPanelVideoRenderer;
    let found = null;
    const selected = unwrap((sel >= 0 && sel < itemsLen ? q.items[sel] : q?.automixItems?.[sel - itemsLen]));
    if (selected?.videoId === videoId) found = selected;
    else {
      for (const list of [q?.items, q?.automixItems]) {
        if (!list) continue;
        for (let idx = 0; idx < list.length; idx++) {
          const x = unwrap(list[idx]);
          if (x?.videoId === videoId) { found = x; break; }
        }
        if (found) break;
      }
    }
    const i = found ?? selected;
    cachedItemKey = key;
    cachedItem = i ? { title: text(i.title), subtitle: text(i.longBylineText).split(' • ')[0], art: art(i.thumbnail) } : null;
    return cachedItem;
  }

  function queueItems() {
    const q = store()?.getState()?.queue;
    const list = [...(q?.items ?? []), ...(q?.automixItems ?? [])].map((raw) => raw.playlistPanelVideoRenderer
      ?? raw.playlistPanelVideoWrapperRenderer?.primaryRenderer?.playlistPanelVideoRenderer);
    // The page's own position can lag behind, so trust the song that is really playing.
    const playing = player()?.getVideoData?.()?.video_id;
    const at = q?.selectedItemIndex ?? -1;
    let now = list[at]?.videoId === playing ? at : list.findIndex((i) => i && i.videoId === playing);
    if (now < 0) now = list.findIndex((i) => i?.selected);
    if (now < 0) now = at;
    return list.map((i, index) => i && {
      title: text(i.title), subtitle: text(i.longBylineText).split(' • ')[0], length: text(i.lengthText),
      art: art(i.thumbnail), index, current: index === now, play: 'queue', browseId: '',
    }).filter(Boolean);
  }

  const requests = {
    home: async () => {
      // Home arrives in pages; the personal shelves are often past the first one.
      const first = await fetchYt('/browse', { browseId: 'FEmusic_home' });
      const all = page('Home', first).sections;
      let next = find(first, 'nextContinuationData')[0]?.continuation;
      for (let n = 0; next && n < 6; n++) {
        const more = await fetchYt('/browse', { continuation: next });
        const part = more.continuationContents?.sectionListContinuation;
        if (!part) break;
        all.push(...sections(part.contents).map(({ title, items }) => ({ title, items })));
        next = part.continuations?.[0]?.nextContinuationData?.continuation;
      }
      if (window.ytcfg?.get('LOGGED_IN')) {
        try {
          const mine = page('', await fetchYt('/browse', { browseId: 'FEmusic_liked_playlists' })).sections.flatMap((s) => s.items);
          if (mine.length) all.push({ title: 'Your playlists', items: mine });
        } catch { /* Home still works without them */ }
      }
      // Your picks first: mixes made for you, then quick picks, then your playlists.
      const kinds = [
        ['mixes', /mixed for you|made for you|supermix|your mix|daily mix/i],
        ['quickpicks', /quick picks/i],
        ['playlists', /^your playlists$/i],
      ];
      for (const s of all) s.kind = kinds.find(([, test]) => test.test(s.title))?.[0] ?? '';
      const rank = (s) => { const i = kinds.findIndex(([k]) => k === s.kind); return i < 0 ? kinds.length : i; };
      return { title: 'Home', sections: all.map((s, i) => [s, i]).sort((a, b) => rank(a[0]) - rank(b[0]) || a[1] - b[1]).map(([s]) => s) };
    },
    playlists: async () => {
      if (!window.ytcfg?.get('LOGGED_IN')) throw new Error('Sign in to YouTube Music in your browser to see your playlists.');
      return page('Playlists', await fetchYt('/browse', { browseId: 'FEmusic_liked_playlists' }));
    },
    browse: async ({ browseId, title }) => {
      const data = await fetchYt('/browse', { browseId });
      const header = find(data, 'musicResponsiveHeaderRenderer')[0] ?? {};
      const playlistId = browseId.startsWith('VL') ? browseId.slice(2) : find(data, 'musicPlaylistShelfRenderer')[0]?.playlistId;
      const play = playlistId
        ? JSON.stringify({ watchPlaylistEndpoint: { playlistId } })
        : playOf({ overlay: header.buttons });
      return page(text(header.title) || title || '', data, { play });
    },
    search: async ({ query }) => page('Search', await fetchYt('/search', { query })),
    lyrics: async () => {
      const { video_id: videoId, title } = player()?.getVideoData?.() ?? {};
      if (!videoId) return { title: '', text: '' };
      const next = await fetchYt('/next', { videoId });
      const browseId = find(next, 'browseId').find((id) => String(id).startsWith('MPLY'));
      if (!browseId) return { title, text: '' };
      const shelf = find(await fetchYt('/browse', { browseId }), 'musicDescriptionShelfRenderer')[0];
      return { title, text: text(shelf?.description), source: text(shelf?.footer) };
    },
    queue: async () => ({ title: 'Queue', sections: [{ title: '', items: queueItems() }] }),
    play: async ({ play, index }) => {
      if (play === 'queue') store().dispatch({ type: 'SET_INDEX', payload: index });
      else {
        app().dispatchEvent(new CustomEvent('yt-navigate', {
          bubbles: true, composed: true, detail: { endpoint: JSON.parse(play) },
        }));
      }
      return {};
    },
  };

  const commands = {
    toggle: () => (video()?.paused ? player().playVideo() : player().pauseVideo()),
    next: () => player().nextVideo(),
    previous: () => player().previousVideo(),
    seek: (seconds) => player().seekTo(seconds, true),
    shuffle: () => document.querySelector('ytmusic-player-bar .shuffle button')?.click(),
    repeat: () => document.querySelector('ytmusic-player-bar .repeat button')?.click(),
    // The page's own Like button, so the song lands in your Liked Music.
    like: () => document.querySelector('ytmusic-player-bar ytmusic-like-button-renderer #button-shape-like button')?.click(),
  };

  // ---- Telling the widget what is playing ---------------------------------------------------

  const send = (message) => document.dispatchEvent(new CustomEvent('npw-from-page', { detail: JSON.stringify(message) }));
  let last = null;
  let sent = { position: 0, playing: false, at: 0 };

  function sameState(a, b) {
    return !!b
      && a.title === b.title
      && a.artist === b.artist
      && a.art === b.art
      && a.playing === b.playing
      && a.duration === b.duration
      && a.canSeek === b.canSeek
      && a.shuffle === b.shuffle
      && a.repeat === b.repeat
      && a.canLike === b.canLike
      && a.liked === b.liked
      && a.id === b.id;
  }

  function report(force) {
    const p = player();
    const data = p?.getVideoData?.();
    const v = video();
    let state = { type: 'state', title: '', artist: '', art: '', playing: false, position: 0, duration: 0, canSeek: false, shuffle: false, repeat: 'NONE', canLike: false, liked: false, id: '' };
    if (data?.video_id && data.title) {
      const now = currentQueueItem(data.video_id);
      const meta = navigator.mediaSession.metadata;
      const ad = p.classList.contains('ad-showing');
      const qState = store()?.getState()?.queue;
      state = {
        type: 'state',
        title: data.title,
        artist: now && now.title === data.title ? now.subtitle : (data.author ?? ''),
        art: (now && now.title === data.title && now.art) || (!ad && meta?.artwork?.[0]?.src) || '',
        playing: !!v && !v.paused && !v.ended,
        position: ad ? 0 : p.getCurrentTime() || 0,
        duration: ad ? 0 : p.getDuration() || 0,
        canPrevious: true,
        canNext: true,
        canSeek: !ad,
        shuffle: !!qState?.shuffleEnabled,
        repeat: qState?.repeatMode ?? 'NONE',
        canLike: !!window.ytcfg?.get('LOGGED_IN'),
        liked: likeElement()?.getAttribute('like-status') === 'LIKE',
        id: data.video_id,
      };
    }
    // The widget counts along by itself, so only send the position when it has drifted (e.g. buffering).
    const expected = sent.position + (sent.playing ? (Date.now() - sent.at) / 1000 : 0);
    if (force || !sameState(state, last) || (state.title && Math.abs(state.position - expected) > 1.2)) {
      last = state;
      sent = { position: state.position ?? 0, playing: state.playing, at: Date.now() };
      send(state);
    }
  }

  const stopper = new AbortController();
  const on = { capture: true, signal: stopper.signal };
  for (const e of ['play', 'playing', 'pause', 'ended', 'seeked', 'ratechange']) document.addEventListener(e, () => report(true), on);
  // No 'timeupdate' here: it fires several times a second, and the 1-second check below
  // already notices when the position drifts.
  for (const e of ['durationchange', 'loadeddata']) document.addEventListener(e, () => report(false), on);
  const timer = setInterval(() => report(false), 1000);

  document.addEventListener('npw-to-page', async (event) => {
    const m = JSON.parse(event.detail);
    if (m.type === 'hello') return report(true);
    if (m.type === 'command') {
      try { commands[m.name]?.(m.value); } catch (e) { console.warn('Now Playing Widget:', e); }
      setTimeout(() => report(true), 300);
      return;
    }
    if (m.type === 'request') {
      try {
        send({ type: 'result', id: m.id, data: await requests[m.name](m.args ?? {}) });
      } catch (e) {
        send({ type: 'result', id: m.id, error: String(e?.message ?? e) });
      }
    }
  }, { signal: stopper.signal });

  window.__nowPlayingWidget = { stop: () => { stopper.abort(); clearInterval(timer); } };
  report(true);
})();
