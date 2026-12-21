using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace NowPlayingWidget
{
    // What is playing. Once the browser extension has connected, only it is used, so only the sites
    // you chose appear. Before that, this falls back to Windows' own list of playing media.
    class MediaSource
    {
        readonly BrowserLink link;
        bool FromBrowser { get { return link.EverLinked; } }

        public MediaSource(BrowserLink link)
        {
            this.link = link;
            link.StateReceived += ApplyBrowserState;
            link.ConnectionChanged += () => { if (!link.Connected || FromBrowser && session != null) { session = null; refreshId++; Clear(); } };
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

        GlobalSystemMediaTransportControlsSessionManager manager;
        GlobalSystemMediaTransportControlsSession session;
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        int refreshId;
        string artKey, wantedArt;
        GlobalSystemMediaTransportControlsSession shown; // session whose details are on display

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

        public async Task StartAsync()
        {
            manager = await WinRT.Run(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            manager.SessionsChanged += (s, e) => Post(Pick);
            manager.CurrentSessionChanged += (s, e) => Post(Pick);
            Pick();
        }

        void Post(Action a) { ui.BeginInvoke(a); }

        static bool Playing(GlobalSystemMediaTransportControlsSession s)
        {
            try
            {
                var info = s.GetPlaybackInfo();
                return info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            }
            catch (Exception) { return false; } // the app closed while we were asking
        }

        readonly List<GlobalSystemMediaTransportControlsSession> watched = new List<GlobalSystemMediaTransportControlsSession>();

        // Whatever is playing wins; otherwise the session Windows considers current.
        void Pick()
        {
            foreach (var old in watched)
            {
                old.PlaybackInfoChanged -= OnPlayback;
                old.MediaPropertiesChanged -= OnProperties;
                old.TimelinePropertiesChanged -= OnTimeline;
            }
            watched.Clear();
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
            if (FromBrowser) return;
            var current = manager.GetCurrentSession();
            GlobalSystemMediaTransportControlsSession best = current;
            if (current == null || !Playing(current))
            {
                foreach (var s in watched) if (Playing(s)) { best = s; break; }
            }
            if (!ReferenceEquals(session, best)) shown = null;
            session = best;
            var ignored = RefreshAsync();
        }

        void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) { Post(Choose); }
        void OnProperties(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) { Post(Choose); }
        void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e)
        {
            Post(() => { if (FromBrowser) return; ReadTimeline(); Raise(); });
        }

        void Raise() { var c = Changed; if (c != null) c(); }

        void ReadTimeline()
        {
            if (session == null) { position = duration = TimeSpan.Zero; return; }
            try
            {
                var t = session.GetTimelineProperties();
                duration = t.EndTime - t.StartTime;
                position = t.Position - t.StartTime;
                positionAt = t.LastUpdatedTime;
            }
            catch (Exception) { position = duration = TimeSpan.Zero; }
        }

        async Task RefreshAsync()
        {
            int id = ++refreshId;
            var s = session;
            if (s == null) { Clear(); return; }
            try
            {
                // A session that just started can answer "not ready" for a moment, so retry briefly.
                GlobalSystemMediaTransportControlsSessionMediaProperties p = null;
                for (int attempt = 0; p == null; attempt++)
                {
                    try { p = await WinRT.Run(s.TryGetMediaPropertiesAsync()); }
                    catch (Exception) { if (attempt >= 8) throw; }
                    if (id != refreshId) return;
                    if (p == null)
                    {
                        if (attempt >= 8) throw new InvalidOperationException("No song details available");
                        await Task.Delay(250);
                        if (id != refreshId) return;
                    }
                }

                var info = s.GetPlaybackInfo();
                IsPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                CanPrevious = info.Controls.IsPreviousEnabled;
                CanNext = info.Controls.IsNextEnabled;
                ReadTimeline();

                Title = p.Title ?? "";
                Artist = p.Artist ?? "";
                HasMedia = Title.Length > 0;
                shown = s;
                Raise();

                string key = s.SourceAppUserModelId + "|" + Title + "|" + Artist;
                if (p.Thumbnail == null)
                {
                    // Browsers often publish the title first and the cover a moment later.
                    if (key != artKey) { Art = null; artKey = null; Raise(); }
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
                if (id != refreshId) return;
                Art = image;
                artKey = key;
                Raise();
            }
            catch (Exception ex)
            {
                // Sessions can vanish mid-read; the next change event refreshes us.
                Log.Write(ex);
                if (id == refreshId && !HasArtOnlyFailure(s)) Clear();
            }
        }

        // True when the song details loaded and only the cover failed: keep showing the song.
        bool HasArtOnlyFailure(GlobalSystemMediaTransportControlsSession s) { return ReferenceEquals(shown, s) && HasMedia; }

        void Clear()
        {
            shown = null;
            Title = Artist = Id = "";
            HasMedia = IsPlaying = CanPrevious = CanNext = CanSeek = CanLike = Liked = CanShuffle = Shuffle = false;
            Art = null;
            artKey = wantedArt = null;
            position = duration = TimeSpan.Zero;
            Raise();
        }

        public void Seek(double seconds) { if (FromBrowser) link.Command("seek", seconds); }
        public async void Previous() { if (FromBrowser) { link.Command("previous"); return; } var s = session; if (s != null) try { await WinRT.Run(s.TrySkipPreviousAsync()); } catch (Exception ex) { Log.Write(ex); } }
        public async void Next() { if (FromBrowser) { link.Command("next"); return; } var s = session; if (s != null) try { await WinRT.Run(s.TrySkipNextAsync()); } catch (Exception ex) { Log.Write(ex); } }
        public async void Toggle() { if (FromBrowser) { link.Command("toggle"); return; } var s = session; if (s != null) try { await WinRT.Run(s.TryTogglePlayPauseAsync()); } catch (Exception ex) { Log.Write(ex); } }
    }
}
