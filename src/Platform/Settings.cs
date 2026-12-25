using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NowPlayingWidget
{
    // What you chose, kept in settings.json.
    static class Settings
    {
        public const string DefaultHotkey = "Win+`";

        // YouTube Music plays inside the widget.
        public static bool Player { get; private set; }
        // Which taskbar the widget sits on: a screen's name, or "" for the main one.
        public static string Screen { get; private set; }
        // How much of the taskbar the widget takes: "full", "compact" or "cover".
        public static string Size { get; private set; }
        // Opens the panel from anywhere; "" for none.
        public static string Hotkey { get; private set; }
        // Lyrics in other scripts are written in English letters.
        public static bool EnglishLyrics { get; private set; }
        // Which YouTube Music account the player was last signed in to: a short code that tells accounts apart and says nothing
        // else, or "" when signed out. Not a choice, so it changes nothing by itself.
        public static string Account { get; private set; }
        public static void RememberAccount(string code) { Account = code; Save(); }
        // Apps you do not want to see here, by key (see NativePlayer.Key), with their names.
        static readonly Dictionary<string, string> hidden = new Dictionary<string, string>();
        public static IEnumerable<KeyValuePair<string, string>> Hidden { get { return hidden; } }
        public static bool IsHidden(string app) { return hidden.ContainsKey(app); }

        public static event Action Changed;

        static string File { get { return AppData.File("settings.json"); } }

        static Settings() { Screen = ""; Size = "full"; Hotkey = AppData.Profile.Length > 0 ? "" : DefaultHotkey; }

        public static void Load()
        {
            try
            {
                if (!System.IO.File.Exists(File)) return;
                var saved = Json.Read(System.IO.File.ReadAllText(File));
                if (saved == null) return;
                // Before 1.9 the player was one of the browsers you could choose.
                Player = saved.ContainsKey("player") ? Json.Flag(saved, "player") : Json.Text(saved, "browser") == "builtin";
                Screen = Json.Text(saved, "screen");
                string size = Json.Text(saved, "size");
                if (size == "compact" || size == "cover") Size = size;
                if (saved.ContainsKey("hotkey")) Hotkey = Json.Text(saved, "hotkey");
                Account = Json.Text(saved, "account");
                EnglishLyrics = Json.Flag(saved, "englishLyrics");
                foreach (var app in Json.List(saved, "hidden"))
                    if (Json.Text(app, "key").Length > 0) hidden[Json.Text(app, "key")] = Json.Text(app, "name");
            }
            catch (Exception ex) { Log.Write(ex); } // damaged file: start with the defaults
        }

        static void Save()
        {
            var all = new Dictionary<string, object>
            {
                { "player", Player },
                { "screen", Screen },
                { "size", Size },
                { "hotkey", Hotkey },
                { "englishLyrics", EnglishLyrics },
                { "account", Account },
                { "hidden", hidden.Select(a => new Dictionary<string, object> { { "key", a.Key }, { "name", a.Value } }).ToArray() }
            };
            try
            {
                // Written beside the old file and swapped in, so a crash cannot leave half a file.
                string fresh = File + ".new";
                System.IO.File.WriteAllText(fresh, Json.Write(all), new UTF8Encoding(false));
                if (System.IO.File.Exists(File)) System.IO.File.Replace(fresh, File, null);
                else System.IO.File.Move(fresh, File);
            }
            catch (IOException ex) { Log.Write(ex); }
            catch (UnauthorizedAccessException ex) { Log.Write(ex); }
        }

        static void Set(string what, Action change)
        {
            change();
            Log.Info("Setting changed: " + what);
            Save();
            var c = Changed;
            if (c != null) c();
        }

        public static void UsePlayer(bool on) { if (on != Player) Set("built-in player " + (on ? "on" : "off"), () => Player = on); }
        public static void ShowOn(string screen) { if (screen != Screen) Set("screen " + screen, () => Screen = screen); }
        public static void UseSize(string size) { if (size != Size) Set("size " + size, () => Size = size); }
        public static void UseHotkey(string keys) { if (keys != Hotkey) Set("shortcut " + keys, () => Hotkey = keys); }
        public static void UseEnglishLyrics(bool on) { if (on != EnglishLyrics) Set("lyrics in " + (on ? "English" : "their own") + " letters", () => EnglishLyrics = on); }
        public static void Hide(string app, string name, bool hide)
        {
            if (hide != hidden.ContainsKey(app)) Set((hide ? "hide " : "show ") + app, () => { if (hide) hidden[app] = name; else hidden.Remove(app); });
        }
    }
}
