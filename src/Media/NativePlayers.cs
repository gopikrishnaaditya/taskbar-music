using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace NowPlayingWidget
{
    // One app on this PC that tells Windows what it is playing (Spotify, Apple Music and so on).
    class NativePlayer
    {
        public GlobalSystemMediaTransportControlsSession Session;
        public string App, Service, Browser, BrowserName = "", Title = ""; // Browser is "" for ordinary apps
        // What you hide or switch to: a browser counts as one, whichever way it was installed.
        public string Key { get { return Browser.Length > 0 ? Browser : App; } }
        public string Name { get { return Browser.Length > 0 ? BrowserName : Services.NameOf(App); } }
        public bool IsMusicApp, Playing;
        // Music sites offer a Next button and ordinary videos do not, which tells them apart in a browser.
        public bool HasNext;
        public bool Untitled; // it has not said what it is playing
        public DateTime Since;
        public Action StopWatching;

        public async void Run(Func<GlobalSystemMediaTransportControlsSession, Windows.Foundation.IAsyncOperation<bool>> action)
        {
            try { await WinRT.Run(action(Session)); }
            catch (Exception ex) { Log.Write(ex); } // the app closed meanwhile
        }
    }

    // Windows' own list of playing apps. Kept apart so Windows.Media is loaded only when needed.
    class NativePlayers
    {
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        GlobalSystemMediaTransportControlsSessionManager manager;
        List<NativePlayer> players = new List<NativePlayer>();
        bool stopped;

        // Something started, stopped or closed.
        public event Action Changed;
        // The song details (true) or only the position (false) of one app changed.
        public event Action<NativePlayer, bool> Updated;

        public IEnumerable<NativePlayer> All { get { return players; } }

        public async Task StartAsync()
        {
            manager = await WinRT.Run(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            if (stopped) return;
            manager.SessionsChanged += OnSessions;
            Read();
        }

        public void Stop()
        {
            stopped = true;
            if (manager != null) manager.SessionsChanged -= OnSessions;
            foreach (var p in players) p.StopWatching();
            players.Clear();
        }

        void OnSessions(GlobalSystemMediaTransportControlsSessionManager s, SessionsChangedEventArgs e) { Post(Read); }

        void Post(Action a) { ui.BeginInvoke(new Action(() => { if (!stopped) a(); })); }
        void Raise() { var c = Changed; if (c != null) c(); }

        void Tell(NativePlayer p, bool song)
        {
            var u = Updated;
            if (u != null) u(p, song);
        }

        void Watch(NativePlayer p, GlobalSystemMediaTransportControlsSession s)
        {
            if (p.StopWatching != null) p.StopWatching();
            p.Session = s;
            Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> playback = (x, e) => Post(() => { foreach (var each in players) Check(each); Raise(); });
            Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> song = (x, e) => Post(() =>
            {
                ReadTitle(p);
                if (p.Untitled) { p.Untitled = false; Raise(); } else Tell(p, true);
            });
            Windows.Foundation.TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> position = (x, e) => Post(() => Tell(p, false));
            s.PlaybackInfoChanged += playback;
            s.MediaPropertiesChanged += song;
            s.TimelinePropertiesChanged += position;
            p.StopWatching = () => { s.PlaybackInfoChanged -= playback; s.MediaPropertiesChanged -= song; s.TimelinePropertiesChanged -= position; };
        }

        // For the list you switch apps from, which also names what is not on show.
        static async void ReadTitle(NativePlayer p)
        {
            try { p.Title = (await WinRT.Run(p.Session.TryGetMediaPropertiesAsync())).Title ?? ""; }
            catch (Exception) { } // not ready, or closed; the next change tells us
        }

        void Read()
        {
            var old = players;
            var fresh = new List<NativePlayer>();
            IEnumerable<GlobalSystemMediaTransportControlsSession> sessions;
            try { sessions = manager.GetSessions().ToList(); }
            catch (Exception ex) { Log.Write(ex); return; } // Windows' media service restarted; it tells us when it is back
            foreach (var s in sessions)
            {
                string app = s.SourceAppUserModelId ?? "";
                // Windows hands out new objects for the same apps each time, so they are known by name.
                // Forgetting them would also forget which one started last.
                var p = old.FirstOrDefault(x => x.App == app && !fresh.Contains(x));
                if (p == null)
                {
                    bool music = Services.IsMusicApp(app);
                    p = new NativePlayer { App = app, Service = Services.FromApp(app), IsMusicApp = music, Browser = music ? "" : Browsers.FromApp(app) };
                    if (p.Browser.Length > 0) p.BrowserName = Browsers.NameFor(p.Browser);
                }
                Watch(p, s);
                Check(p);
                ReadTitle(p);
                fresh.Add(p);
            }
            foreach (var gone in old.Except(fresh)) gone.StopWatching();
            players = fresh;
            Raise();
        }

        static void Check(NativePlayer p)
        {
            bool playing = false, next = false;
            try
            {
                var info = p.Session.GetPlaybackInfo();
                playing = info != null && info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                next = info != null && info.Controls.IsNextEnabled;
            }
            catch (Exception) { } // the app closed while we were asking
            if (playing && !p.Playing) p.Since = DateTime.UtcNow;
            p.Playing = playing;
            p.HasNext = next;
        }
    }
}
