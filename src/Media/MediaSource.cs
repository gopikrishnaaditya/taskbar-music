using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Media;

namespace TaskbarMusic
{
    // What is playing. The built-in player, and browsers and apps on this PC (through Windows),
    // are listened to side by side. The last one started wins, unless you pick another.
    class MediaSource
    {
        readonly PlayerLink link;
        NativePlayers native;
        // Whichever of these is set is on show.
        bool player;
        NativePlayer app;
        int loadId;
        string artKey, wantedArt;
        string readiedId; // the song during which the next cover was, or will be, fetched

        public string Title = "", Artist = "", Id = "", Repeat = "NONE";
        public string Service = "";
        public bool FromPlayer { get { return player; } }
        // Where it plays: "in Ardia", "on this PC", or "" when nothing does.
        public string Where
        {
            get
            {
                if (player) return "in this widget";
                if (app == null) return "";
                return app.BrowserName.Length == 0 ? "on this PC" : "in " + app.BrowserName;
            }
        }
        public bool HasMedia, IsPlaying, CanPrevious, CanNext, CanSeek, CanLike, Liked, CanShuffle, Shuffled;
        public BitmapSource Art;
        TimeSpan position, duration;
        DateTimeOffset positionAt;

        public event Action Changed;

        public MediaSource(PlayerLink link)
        {
            this.link = link;
            link.StateReceived += Choose;
            link.Changed += Choose;
            Settings.Changed += Choose; // an app may be hidden or back
        }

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

        public async void WatchApps()
        {
            var started = native = new NativePlayers();
            started.Changed += Choose;
            started.Updated += (p, song) =>
            {
                if (p != app) return;
                if (song) ShowApp(true);
                else { ReadTimeline(); Raise(); }
            };
            bool failed = false;
            try { await started.StartAsync(); }
            catch (Exception ex)
            {
                Log.Write(ex);
                failed = true;
            }
            if (!failed) return;
            started.Stop();
            native = null;
            await Task.Delay(TimeSpan.FromMinutes(1)); // Windows' media service may still be starting
            WatchApps();
        }

        // ---- Choosing ------------------------------------------------------------------------------

        bool Wanted(NativePlayer p) { return Known(p) && !Settings.IsHidden(p.Key); }

        // Worth showing at all, even if you have hidden it.
        bool Known(NativePlayer p)
        {
            if (p.Untitled) return false;
            if (link.Player != null && p.App.StartsWith("msedgewebview2", StringComparison.OrdinalIgnoreCase)) return false; // our own player, seen twice
            // Windows says what a browser plays but not on which site, so music is told apart from videos.
            if (p.Browser.Length > 0) return p.HasNext;
            // Apps we do not know, such as a chat with an old voice message, count once they play something.
            return p.IsMusicApp || p.Since != default(DateTime);
        }

        // Something you can switch the widget to.
        public class Source { public string Key, Name, Title; public bool Playing, Shown; }

        const string PlayerKey = "player";

        public List<Source> Sources
        {
            get
            {
                var all = new List<Source>();
                if (link.HasTitle) all.Add(new Source { Key = PlayerKey, Name = "YouTube Music", Title = Json.Text(link.State, "title"), Playing = link.Playing, Shown = player });
                if (native != null) foreach (var p in native.All.Where(Wanted)) all.Add(new Source { Key = p.Key, Name = p.Name, Title = p.Title, Playing = p.Playing, Shown = p == app });
                return all;
            }
        }

        public string SourceName { get { return player ? "YouTube Music" : app != null ? app.Name : ""; } }

        // Apps you could hide: those here now, and those you have hidden.
        public List<KeyValuePair<string, string>> Apps
        {
            get
            {
                var all = new Dictionary<string, string>();
                if (native != null) foreach (var p in native.All.Where(Known)) all[p.Key] = p.Name;
                foreach (var h in Settings.Hidden) all[h.Key] = h.Value;
                return all.OrderBy(a => a.Value, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        string picked; // stays on show until something else starts playing
        DateTime pickedAt;
        public void Pick(string key) { picked = key; pickedAt = DateTime.UtcNow; Choose(); }

        // Playing beats paused, and music beats apps we do not know, such as a voice message.
        static int Rank(bool playing, bool music, bool onShow)
        {
            if (playing) return music ? 5 : 4;
            return !music ? 1 : onShow ? 3 : 2;
        }

        void Choose()
        {
            NativePlayer bestApp = null;
            bool bestPlayer = link.HasTitle;
            int rank = bestPlayer ? Rank(link.Playing, true, player) : 0;
            var since = bestPlayer ? link.Since : DateTime.MinValue;
            if (native != null)
                foreach (var p in native.All.Where(Wanted))
                {
                    int r = Rank(p.Playing, p.IsMusicApp || p.HasNext && p.Browser.Length > 0, p == app);
                    if (r < rank || r == rank && p.Since <= since) continue;
                    rank = r; since = p.Since; bestApp = p; bestPlayer = false;
                }

            if (picked != null && (rank == 0 || rank >= 4 && since > pickedAt)) picked = null;
            if (picked != null)
            {
                var other = native == null ? null : native.All.FirstOrDefault(p => p.Key == picked && Wanted(p));
                if (picked == PlayerKey && link.HasTitle) { bestPlayer = true; bestApp = null; }
                else if (other != null) { bestPlayer = false; bestApp = other; }
                else picked = null;
            }

            bool moved = bestPlayer != player || bestApp != app;
            player = bestPlayer;
            app = bestApp;
            if (player) ShowPlayer();
            else if (app != null) { ShowApp(moved); if (moved) ReadVolume(); }
            else Clear();
        }

        void Raise() { var c = Changed; if (c != null) c(); }

        void Clear()
        {
            loadId++;
            if (!HasMedia && Art == null && Title.Length == 0) { Service = ""; Raise(); return; }
            Title = Artist = Id = Service = "";
            HasMedia = IsPlaying = CanPrevious = CanNext = CanSeek = CanLike = Liked = CanShuffle = Shuffled = false;
            Repeat = "NONE";
            Volume = -1;
            Art = null;
            artKey = wantedArt = null;
            position = duration = TimeSpan.Zero;
            Raise();
        }

        // ---- From the built-in player --------------------------------------------------------------

        async void ShowPlayer()
        {
            loadId++;
            var m = link.State;
            Title = Json.Text(m, "title");
            Artist = Json.Text(m, "artist");
            Id = Json.Text(m, "id");
            Service = Services.YouTubeMusic;
            HasMedia = true;
            IsPlaying = link.Playing;
            CanPrevious = Json.Flag(m, "canPrevious");
            CanNext = Json.Flag(m, "canNext");
            CanSeek = Json.Flag(m, "canSeek");
            Liked = Json.Flag(m, "liked");
            CanLike = Json.Flag(m, "canLike");
            CanShuffle = Json.Flag(m, "canShuffle");
            Shuffled = Json.Flag(m, "shuffle");
            Repeat = Json.Text(m, "repeat");
            position = TimeSpan.FromSeconds(Json.Number(m, "position"));
            duration = TimeSpan.FromSeconds(Json.Number(m, "duration"));
            positionAt = link.StateAt;
            if (DateTime.UtcNow - volumeSetAt > TimeSpan.FromSeconds(1.5)) { Volume = m.ContainsKey("volume") ? (int)Json.Number(m, "volume") : -1; Muted = Json.Flag(m, "muted"); }
            string url = wantedArt = Json.Text(m, "art");
            if (url != artKey) { Art = null; artKey = null; }
            Raise();
            if (IsPlaying && Id != readiedId && Json.Text(m, "nextArt").Length > 0) ReadyNextCover(Id);
            if (url.Length == 0 || url == artKey) return;
            var image = await Images.Load(url, 544);
            if (wantedArt != url) return; // the song changed while this was loading
            if (image == null) return; // try again when the player next reports
            Art = image;
            artKey = url;
            Raise();
        }

        // Fetches the next song's cover while this one plays, so a change of song shows no blank. It waits
        // a few seconds, so it never gets in the way of a song that is starting or being skipped past.
        async void ReadyNextCover(string id)
        {
            readiedId = id;
            await Task.Delay(5000);
            if (readiedId != id) return; // another song has its own turn
            var url = Json.Text(link.State, "nextArt");
            if (link.Player == null || !player || !link.Playing || Id != id || url.Length == 0) { readiedId = null; return; } // later, then
            // If it fails just as that song comes on, ask again, as we would have without this.
            if (await Images.Load(url, 544) == null && player && wantedArt == url) ShowPlayer();
        }

        // ---- From an app on this PC ----------------------------------------------------------------

        void ReadTimeline()
        {
            position = duration = TimeSpan.Zero;
            try
            {
                var t = app.Session.GetTimelineProperties();
                duration = t.EndTime - t.StartTime;
                position = t.Position - t.StartTime;
                // Some apps never say when they measured this.
                positionAt = t.LastUpdatedTime.Year < 2000 ? DateTimeOffset.Now : t.LastUpdatedTime;
            }
            catch (Exception) { } // the app closed meanwhile
        }

        // songChanged also reloads the cover; otherwise only the buttons and position are refreshed.
        async void ShowApp(bool songChanged)
        {
            int id = ++loadId;
            var p = app;
            wantedArt = null;
            bool read = false;
            try
            {
                // An app that just started can answer "not ready" for a moment, so retry briefly.
                GlobalSystemMediaTransportControlsSessionMediaProperties song = null;
                for (int attempt = 0; song == null; attempt++)
                {
                    try { song = await WinRT.Run(p.Session.TryGetMediaPropertiesAsync()); }
                    catch (Exception) { if (attempt >= 8) throw; }
                    if (id != loadId) return;
                    if (song != null) break;
                    if (attempt >= 8) throw new InvalidOperationException("No song details available");
                    await Task.Delay(250);
                    if (id != loadId) return;
                }

                var info = p.Session.GetPlaybackInfo();
                var can = info.Controls;
                if (string.IsNullOrWhiteSpace(song.Title)) { p.Untitled = true; Choose(); return; } // nothing to show
                Title = p.Title = song.Title;
                Artist = song.Artist ?? "";
                Service = p.Service;
                HasMedia = Title.Length > 0;
                read = true;
                IsPlaying = p.Playing;
                CanPrevious = can.IsPreviousEnabled;
                CanNext = can.IsNextEnabled;
                CanSeek = can.IsPlaybackPositionEnabled;
                CanShuffle = can.IsShuffleEnabled;
                Shuffled = info.IsShuffleActive ?? false;
                Repeat = info.AutoRepeatMode == MediaPlaybackAutoRepeatMode.Track ? "ONE" : info.AutoRepeatMode == MediaPlaybackAutoRepeatMode.List ? "ALL" : "NONE";
                CanLike = Liked = false; // Windows has no way to like a song
                Id = "";
                ReadTimeline();

                string key = p.App + "|" + Title + "|" + Artist;
                if (key != artKey) { Art = null; artKey = null; }
                Raise();
                if (artKey == key && !songChanged || song.Thumbnail == null) return;

                byte[] bytes;
                using (var stream = await WinRT.Run(song.Thumbnail.OpenReadAsync()))
                using (var reader = new Windows.Storage.Streams.DataReader(stream))
                {
                    bytes = new byte[await WinRT.Run(reader.LoadAsync((uint)stream.Size))];
                    reader.ReadBytes(bytes);
                }
                if (id != loadId) return;
                Art = p.Service == Services.Spotify ? Images.WithoutSpotifyFrame(bytes, 544) : Images.Decode(bytes, 544);
                artKey = key;
                Raise();
            }
            catch (Exception ex)
            {
                // Apps can close mid-read; the next change refreshes us. Keep the song if only its cover failed.
                Log.Write(ex);
                if (id == loadId && !read) Clear();
            }
        }

        // ---- Buttons -------------------------------------------------------------------------------

        public void Toggle() { if (app != null) app.Run(s => s.TryTogglePlayPauseAsync()); else link.Command("toggle"); }
        public void Previous() { if (app != null) app.Run(s => s.TrySkipPreviousAsync()); else link.Command("previous"); }
        public void Next() { if (app != null) app.Run(s => s.TrySkipNextAsync()); else link.Command("next"); }
        public void Seek(double seconds) { if (app != null) app.Run(s => s.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(seconds).Ticks)); else link.Command("seek", seconds); }
        public void Shuffle() { bool on = !Shuffled; if (app != null) app.Run(s => s.TryChangeShuffleActiveAsync(on)); else link.Command("shuffle"); }
        public void Like() { if (app == null) link.Command("like"); }

        // ---- Volume --------------------------------------------------------------------------------
        // The player has its own; an app's is the one in Windows' volume mixer.

        public int Volume = -1; // 0 to 100, or -1 when it cannot be changed
        public bool Muted;
        DateTime volumeSetAt; // what we set beats what a slower report still says
        bool writing, writeAgain;

        public async void ReadVolume()
        {
            var p = app;
            if (p == null || writing) return;
            bool muted = false;
            int now = await Task.Run(() => AppVolume.Read(p, out muted));
            if (p != app || writing || now == Volume && muted == Muted) return;
            Volume = now; Muted = muted;
            Raise();
        }

        public void SetVolume(int volume, bool muted)
        {
            if (Volume < 0) return;
            Volume = Math.Max(0, Math.Min(100, volume));
            Muted = muted;
            volumeSetAt = DateTime.UtcNow;
            if (player) link.Command("volume", new Dictionary<string, object> { { "level", Volume }, { "muted", Muted } });
            else WriteVolume();
            Raise();
        }

        public void ChangeVolume(int by) { SetVolume(Volume + by, false); }

        // Dragging asks many times a second, so only the latest value is written.
        async void WriteVolume()
        {
            writeAgain = true;
            if (writing) return;
            writing = true;
            while (writeAgain && app != null)
            {
                writeAgain = false;
                var p = app;
                int volume = Volume;
                bool muted = Muted;
                await Task.Run(() => AppVolume.Write(p, volume, muted));
            }
            writing = false;
        }

        public void NextRepeat()
        {
            if (app == null) { link.Command("repeat"); return; }
            // Off, then all, then this song: the order music apps use.
            var mode = Repeat == "NONE" ? MediaPlaybackAutoRepeatMode.List : Repeat == "ALL" ? MediaPlaybackAutoRepeatMode.Track : MediaPlaybackAutoRepeatMode.None;
            app.Run(s => s.TryChangeAutoRepeatModeAsync(mode));
        }
    }
}
