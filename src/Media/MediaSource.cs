using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NowPlayingWidget
{
    // What is playing. Once the browser extension has connected, only it is used, so only the sites
    // you chose appear. Before that, this falls back to Windows' own list of playing media.
    class MediaSource
    {
        readonly BrowserLink link;
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        SmtcFallback fallback;
        int refreshId;
        string artKey, wantedArt;

        bool FromBrowser { get { return link.EverLinked; } }

        public MediaSource(BrowserLink link)
        {
            this.link = link;
            link.StateReceived += ApplyBrowserState;
            link.ConnectionChanged += () =>
            {
                if (FromBrowser && fallback != null)
                {
                    fallback.Dispose();
                    fallback = null;
                    refreshId++;
                    Clear();
                }
                else if (!link.Connected)
                {
                    if (fallback != null) fallback.ResetSession();
                    refreshId++;
                    Clear();
                }
            };
        }

        async void ApplyBrowserState(Dictionary<string, object> m)
        {
            refreshId++;
            string newTitle = Json.Text(m, "title");
            if (newTitle.Length == 0) { Clear(); return; }
            Title = newTitle;
            Artist = Json.Text(m, "artist");
            Id = Json.Text(m, "id");
            HasMedia = true;
            IsPlaying = Json.Flag(m, "playing");
            CanPrevious = Json.Flag(m, "canPrevious");
            CanNext = Json.Flag(m, "canNext");
            CanSeek = Json.Flag(m, "canSeek");
            Liked = Json.Flag(m, "liked");
            CanLike = Json.Flag(m, "canLike");
            CanShuffle = Json.Text(m, "source") == "ytmusic";
            Shuffle = Json.Flag(m, "shuffle");
            Repeat = Json.Text(m, "repeat");
            position = TimeSpan.FromSeconds(Json.Number(m, "position"));
            duration = TimeSpan.FromSeconds(Json.Number(m, "duration"));
            positionAt = DateTimeOffset.Now;
            string url = wantedArt = Json.Text(m, "art");
            if (url != artKey) { Art = null; artKey = null; }
            Raise();
            if (url.Length == 0 || url == artKey) return;
            var image = await Images.Load(url);
            if (wantedArt != url) return; // the song changed while this was loading
            Art = image;
            artKey = url;
            Raise();
        }

        public string Title = "", Artist = "", Id = "", Repeat = "NONE";
        public bool HasMedia, IsPlaying, CanPrevious, CanNext, CanSeek, CanLike, Liked, CanShuffle, Shuffle;
        public BitmapSource Art;
        TimeSpan position, duration;
        DateTimeOffset positionAt;

        public event Action Changed;

        public TimeSpan Duration { get { return duration; } }
        public TimeSpan Position
        {
            get
            {
                var p = IsPlaying ? position + (DateTimeOffset.Now - positionAt) : position;
                if (p < TimeSpan.Zero) return TimeSpan.Zero;
                return p > duration ? duration : p;
            }
        }

        public Task StartAsync()
        {
            // Once the extension has linked, Windows media sessions are never used; skip loading
            // Windows.Media and subscribing to OS session events entirely.
            if (FromBrowser) return Task.FromResult(0);
            fallback = new SmtcFallback(this);
            return fallback.StartAsync();
        }

        void Post(Action a) { ui.BeginInvoke(a); }
        void Raise() { var c = Changed; if (c != null) c(); }

        void Clear()
        {
            if (fallback != null) fallback.ClearShown();
            Title = Artist = Id = "";
            HasMedia = IsPlaying = CanPrevious = CanNext = CanSeek = CanLike = Liked = CanShuffle = Shuffle = false;
            Art = null;
            artKey = wantedArt = null;
            position = duration = TimeSpan.Zero;
            Raise();
        }

        public void Seek(double seconds) { if (FromBrowser) link.Command("seek", seconds); }
        public void Previous() { if (FromBrowser) link.Command("previous"); else if (fallback != null) fallback.Previous(); }
        public void Next() { if (FromBrowser) link.Command("next"); else if (fallback != null) fallback.Next(); }
        public void Toggle() { if (FromBrowser) link.Command("toggle"); else if (fallback != null) fallback.Toggle(); }

        // Isolated in a nested class so the CLR only loads Windows.Media when SMTC fallback is needed.
        class SmtcFallback : IDisposable
        {
            readonly MediaSource owner;
            Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager manager;
            Windows.Media.Control.GlobalSystemMediaTransportControlsSession session;
            Windows.Media.Control.GlobalSystemMediaTransportControlsSession shown;
            readonly List<Windows.Media.Control.GlobalSystemMediaTransportControlsSession> watched = new List<Windows.Media.Control.GlobalSystemMediaTransportControlsSession>();
            bool disposed;

            public SmtcFallback(MediaSource owner) { this.owner = owner; }

            public void ResetSession() { session = null; }
            public void ClearShown() { shown = null; }

            public async Task StartAsync()
            {
                manager = await WinRT.Run(Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
                if (disposed) return;
                manager.SessionsChanged += OnSessionsChanged;
                manager.CurrentSessionChanged += OnCurrentSessionChanged;
                Pick();
            }

            public void Dispose()
            {
                disposed = true;
                if (manager != null)
                {
                    manager.SessionsChanged -= OnSessionsChanged;
                    manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                    manager = null;
                }
                UnsubscribeWatched();
                session = null;
                shown = null;
            }

            void OnSessionsChanged(Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager s, Windows.Media.Control.SessionsChangedEventArgs e) { owner.Post(Pick); }
            void OnCurrentSessionChanged(Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager s, Windows.Media.Control.CurrentSessionChangedEventArgs e) { owner.Post(Pick); }

            void UnsubscribeWatched()
            {
                foreach (var old in watched)
                {
                    old.PlaybackInfoChanged -= OnPlayback;
                    old.MediaPropertiesChanged -= OnProperties;
                    old.TimelinePropertiesChanged -= OnTimeline;
                }
                watched.Clear();
            }

            static bool Playing(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s)
            {
                try
                {
                    var info = s.GetPlaybackInfo();
                    return info != null && info.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                }
                catch (Exception) { return false; } // the app closed while we were asking
            }

            // Whatever is playing wins; otherwise the session Windows considers current.
            void Pick()
            {
                if (disposed || manager == null) return;
                UnsubscribeWatched();
                foreach (var s in manager.GetSessions())
                {
                    s.PlaybackInfoChanged += OnPlayback;
                    s.MediaPropertiesChanged += OnProperties;
                    s.TimelinePropertiesChanged += OnTimeline;
                    watched.Add(s);
                }
                Choose();
            }

            void Choose()
            {
                if (disposed || manager == null || owner.FromBrowser) return;
                var current = manager.GetCurrentSession();
                Windows.Media.Control.GlobalSystemMediaTransportControlsSession best = current;
                if (current == null || !Playing(current))
                {
                    foreach (var s in watched) if (Playing(s)) { best = s; break; }
                }
                if (!ReferenceEquals(session, best)) shown = null;
                session = best;
                var ignored = RefreshAsync();
            }

            void OnPlayback(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s, Windows.Media.Control.PlaybackInfoChangedEventArgs e) { owner.Post(Choose); }
            void OnProperties(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s, Windows.Media.Control.MediaPropertiesChangedEventArgs e) { owner.Post(Choose); }
            void OnTimeline(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s, Windows.Media.Control.TimelinePropertiesChangedEventArgs e)
            {
                owner.Post(() => { if (disposed || owner.FromBrowser) return; ReadTimeline(); owner.Raise(); });
            }

            void ReadTimeline()
            {
                if (session == null) { owner.position = owner.duration = TimeSpan.Zero; return; }
                try
                {
                    var t = session.GetTimelineProperties();
                    owner.duration = t.EndTime - t.StartTime;
                    owner.position = t.Position - t.StartTime;
                    owner.positionAt = t.LastUpdatedTime;
                }
                catch (Exception) { owner.position = owner.duration = TimeSpan.Zero; }
            }

            async Task RefreshAsync()
            {
                int id = ++owner.refreshId;
                var s = session;
                if (s == null) { owner.Clear(); return; }
                try
                {
                    // A session that just started can answer "not ready" for a moment, so retry briefly.
                    Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties p = null;
                    for (int attempt = 0; p == null; attempt++)
                    {
                        try { p = await WinRT.Run(s.TryGetMediaPropertiesAsync()); }
                        catch (Exception) { if (attempt >= 8) throw; }
                        if (disposed || id != owner.refreshId) return;
                        if (p == null)
                        {
                            if (attempt >= 8) throw new InvalidOperationException("No song details available");
                            await Task.Delay(250);
                            if (disposed || id != owner.refreshId) return;
                        }
                    }

                    var info = s.GetPlaybackInfo();
                    owner.IsPlaying = info.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    owner.CanPrevious = info.Controls.IsPreviousEnabled;
                    owner.CanNext = info.Controls.IsNextEnabled;
                    ReadTimeline();

                    owner.Title = p.Title ?? "";
                    owner.Artist = p.Artist ?? "";
                    owner.HasMedia = owner.Title.Length > 0;
                    shown = s;
                    owner.Raise();

                    string key = s.SourceAppUserModelId + "|" + owner.Title + "|" + owner.Artist;
                    if (p.Thumbnail == null)
                    {
                        // Browsers often publish the title first and the cover a moment later.
                        if (key != owner.artKey) { owner.Art = null; owner.artKey = null; owner.Raise(); }
                        return;
                    }
                    BitmapSource image;
                    using (var stream = await WinRT.Run(p.Thumbnail.OpenReadAsync()))
                    using (var reader = new Windows.Storage.Streams.DataReader(stream))
                    {
                        var bytes = new byte[await WinRT.Run(reader.LoadAsync((uint)stream.Size))];
                        reader.ReadBytes(bytes);
                        image = Images.Decode(bytes, 120);
                    }
                    if (disposed || id != owner.refreshId) return;
                    owner.Art = image;
                    owner.artKey = key;
                    owner.Raise();
                }
                catch (Exception ex)
                {
                    // Sessions can vanish mid-read; the next change event refreshes us.
                    Log.Write(ex);
                    if (!disposed && id == owner.refreshId && !HasArtOnlyFailure(s)) owner.Clear();
                }
            }

            // True when the song details loaded and only the cover failed: keep showing the song.
            bool HasArtOnlyFailure(Windows.Media.Control.GlobalSystemMediaTransportControlsSession s) { return ReferenceEquals(shown, s) && owner.HasMedia; }

            public async void Previous() { var s = session; if (s != null) try { await WinRT.Run(s.TrySkipPreviousAsync()); } catch (Exception ex) { Log.Write(ex); } }
            public async void Next() { var s = session; if (s != null) try { await WinRT.Run(s.TrySkipNextAsync()); } catch (Exception ex) { Log.Write(ex); } }
            public async void Toggle() { var s = session; if (s != null) try { await WinRT.Run(s.TryTogglePlayPauseAsync()); } catch (Exception ex) { Log.Write(ex); } }
        }
    }
}
