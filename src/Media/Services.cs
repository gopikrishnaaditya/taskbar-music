using System.Linq;
using System.Text.RegularExpressions;

namespace NowPlayingWidget
{
    // Recognises music apps by the names Windows gives them.
    static class Services
    {
        public const string YouTubeMusic = "ytmusic", Spotify = "spotify";

        // Players that are certainly for music. Anything else is shown only when none of these plays.
        static readonly string[] players = { "spotify", "applemusic", "itunes", "cider", "youtube-music", "youtubemusic", "youtube music", "pear-desktop", "ytmdesktop", "ytubic", "tidal", "deezer", "amazonmusic", "amazon music", "qobuz", "foobar2000", "musicbee", "aimp", "winamp", "zunemusic", "plexamp", "strawberry", "vlc" };

        // At the start of a word: "AppleMusicWin" is Apple Music, but "decider" is not Cider.
        static bool Names(string id, string app) { return Regex.IsMatch(id, "(^|[^a-z])" + Regex.Escape(app)); }

        public static bool IsMusicApp(string appId)
        {
            string id = appId.ToLowerInvariant();
            return players.Any(a => Names(id, a));
        }

        public static string FromApp(string appId) { return Names(appId.ToLowerInvariant(), Spotify) ? Spotify : ""; }

        // "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App" -> "Apple Music"
        public static string NameOf(string appId)
        {
            string id = appId.ToLowerInvariant();
            if (Names(id, "spotify")) return "Spotify";
            if (Names(id, "applemusic")) return "Apple Music";
            if (Names(id, "zunemusic")) return "Media Player";
            string name = appId;
            int family = name.IndexOf('!');
            if (family > 0)
            {
                string app = name.Substring(family + 1), package = name.Substring(0, family).Split('_')[0];
                name = app.Length > 0 && app != "App" ? app : package.Substring(package.LastIndexOf('.') + 1);
            }
            name = name.Substring(name.LastIndexOf('\\') + 1);
            if (name.ToLowerInvariant().EndsWith(".exe")) name = name.Substring(0, name.Length - 4);
            if (name.Length > 24 && name.Contains(".")) name = name.Substring(name.LastIndexOf('.') + 1);
            return name.Length == 0 ? "An app" : char.ToUpperInvariant(name[0]) + name.Substring(1);
        }
    }
}
