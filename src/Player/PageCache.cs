using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TaskbarMusic
{
    // Pages of YouTube Music seen before, so they are there at once while a fresh copy loads.
    // Home and Playlists are also kept on disk, for the first time you open the panel after a restart.
    static class PageCache
    {
        public class Page { public Dictionary<string, object> Data; public string Text; public DateTime At; public TimeSpan Lasts; public bool Fresh { get { return DateTime.UtcNow - At < Lasts; } } }

        static readonly Dictionary<string, Page> pages = new Dictionary<string, Page>();
        static readonly string[] OnDisk = { "home", "playlists" };

        static string FileOf(string key) { return AppData.File("page-" + key + ".json"); }

        // "" for what is never kept: the queue is always at hand.
        public static string Key(string name, Dictionary<string, object> args, string song)
        {
            if (OnDisk.Contains(name)) return name;
            if (name == "lyrics") return song.Length > 0 ? "lyrics " + song : "";
            if (name == "browse") return "browse " + Json.Text(args, "browseId");
            if (name == "search") return "search " + Json.Text(args, "query").ToLowerInvariant();
            return "";
        }

        public static Page Get(string key, BuiltInPlayer player)
        {
            Page page;
            if (key.Length == 0) return null;
            if (!pages.TryGetValue(key, out page))
            {
                if (!OnDisk.Contains(key)) return null;
                try
                {
                    if (!File.Exists(FileOf(key))) return null;
                    string text = File.ReadAllText(FileOf(key));
                    var data = Json.Read(text);
                    if (data == null) return null;
                    page = pages[key] = new Page { Data = data, Text = text, At = File.GetLastWriteTimeUtc(FileOf(key)), Lasts = LastsFor(key, data) };
                }
                catch (Exception ex) { Log.Write(ex); return null; } // damaged: load it as if it were new
            }
            return Json.Text(page.Data, "account") == player.Account ? page : null;
        }

        // Returns whether it differs from the copy there was. An answer from before you switched accounts or turned the player off is not kept.
        public static bool Put(string key, Dictionary<string, object> data, BuiltInPlayer player)
        {
            if (key.Length == 0 || player == null || Json.Text(data, "account") != player.Account) return true;
            string text = Json.Write(data);
            Page old;
            bool changed = !pages.TryGetValue(key, out old) || old.Text != text;
            if (pages.Count > 40) foreach (var k in pages.Where(p => !OnDisk.Contains(p.Key)).OrderBy(p => p.Value.At).Take(20).Select(p => p.Key).ToList()) pages.Remove(k);
            pages[key] = new Page { Data = data, Text = text, At = DateTime.UtcNow, Lasts = LastsFor(key, data) };
            if (OnDisk.Contains(key))
                try { File.WriteAllText(FileOf(key), text, new UTF8Encoding(false)); }
                catch (IOException ex) { Log.Write(ex); }
                catch (UnauthorizedAccessException ex) { Log.Write(ex); }
            return changed;
        }

        static TimeSpan LastsFor(string key, Dictionary<string, object> data)
        {
            // Lyrics without timing may only mean the timing did not arrive.
            return key.StartsWith("lyrics ") ? data.ContainsKey("lines") ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(3) : key.StartsWith("browse ") ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(10);
        }

        // The panel was closed a while ago; Home and Playlists are still on disk.
        public static void Forget() { pages.Clear(); }

        public static void Clear()
        {
            pages.Clear();
            CoverCache.Clear();
            foreach (string key in OnDisk)
                try { File.Delete(FileOf(key)); }
                catch (IOException ex) { Log.Write(ex); }
                catch (UnauthorizedAccessException ex) { Log.Write(ex); }
        }
    }
}
