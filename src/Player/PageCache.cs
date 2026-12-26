using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TaskbarMusic
{
    // Pages of YouTube Music seen before, so they are there at once while a fresh copy loads.
    // Home, Playlists and the last playlists and albums you opened are also kept on disk, for after a restart.
    static class PageCache
    {
        public class Page { public Dictionary<string, object> Data; public string Text; public DateTime At; public TimeSpan Lasts; public bool Fresh { get { return DateTime.UtcNow - At < Lasts; } } }

        static readonly Dictionary<string, Page> pages = new Dictionary<string, Page>();
        static readonly string[] OnDisk = { "home", "playlists" };

        // Opened playlists and albums: only so many, none too large (100 songs are about 80,000 letters), and not for long.
        const int MostOpened = 30, LargestOpened = 256 * 1024;
        const string OpenedName = "page-opened-";

        static bool Opened(string key) { return key.StartsWith("browse VL", StringComparison.Ordinal) || key.StartsWith("browse MPRE", StringComparison.Ordinal); } // not artists
        static bool Kept(string key) { return OnDisk.Contains(key) || Opened(key); }
        static bool Outdated(DateTime at) { var age = DateTime.UtcNow - at; return age > TimeSpan.FromDays(1) || age < TimeSpan.FromMinutes(-1); } // or the clock was set back

        static string FileOf(string key)
        {
            if (!Opened(key)) return AppData.File("page-" + key + ".json");
            // The name says nothing about what you opened.
            using (var sha = SHA256.Create()) return AppData.File(OpenedName + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 16).Replace("-", "") + ".json");
        }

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
                if (!Kept(key)) return null;
                try
                {
                    var file = new FileInfo(FileOf(key));
                    if (!file.Exists || Opened(key) && (Outdated(file.LastWriteTimeUtc) || file.Length > 4 * LargestOpened)) return null;
                    string text = File.ReadAllText(file.FullName);
                    var data = Json.Read(text);
                    if (data == null || Opened(key) && !data.ContainsKey("sections")) return null;
                    page = pages[key] = new Page { Data = data, Text = text, At = file.LastWriteTimeUtc, Lasts = LastsFor(key, data) };
                }
                catch (Exception ex) { Log.Write(ex); return null; } // damaged: load it as if it were new
            }
            if (Opened(key) && Outdated(page.At)) return null;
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
            if (Kept(key)) Save(key, text);
            return changed;
        }

        static void Save(string key, string text)
        {
            string file = null;
            try
            {
                file = FileOf(key);
                if (Opened(key) && text.Length > LargestOpened) { File.Delete(file); return; } // or an older copy would stay
                File.WriteAllText(file, text, new UTF8Encoding(false));
                if (Opened(key)) DeleteOpened(MostOpened);
            }
            catch (IOException ex) { Log.Write(ex); if (file != null && Opened(key)) Delete(file); } // it may be half written
            catch (UnauthorizedAccessException ex) { Log.Write(ex); }
        }

        // All but the newest few, and those too old to be shown.
        static void DeleteOpened(int keep)
        {
            try
            {
                foreach (var file in new DirectoryInfo(AppData.Folder).GetFiles(OpenedName + "*.json").OrderByDescending(f => f.LastWriteTimeUtc).Where((f, i) => i >= keep || Outdated(f.LastWriteTimeUtc)))
                    Delete(file.FullName);
            }
            catch (IOException ex) { Log.Write(ex); }
            catch (UnauthorizedAccessException ex) { Log.Write(ex); }
        }

        static void Delete(string file)
        {
            try { File.Delete(file); }
            catch (IOException ex) { Log.Write(ex); }
            catch (UnauthorizedAccessException ex) { Log.Write(ex); }
        }

        static TimeSpan LastsFor(string key, Dictionary<string, object> data)
        {
            // Lyrics without timing may only mean the timing did not arrive.
            return key.StartsWith("lyrics ") ? data.ContainsKey("lines") ? TimeSpan.FromDays(1) : TimeSpan.FromMinutes(3) : key.StartsWith("browse ") ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(10);
        }

        // The panel was closed a while ago; what is kept on disk stays.
        public static void Forget() { pages.Clear(); }

        public static void Clear()
        {
            pages.Clear();
            foreach (string key in OnDisk)
                try { File.Delete(FileOf(key)); }
                catch (IOException ex) { Log.Write(ex); }
                catch (UnauthorizedAccessException ex) { Log.Write(ex); }
            DeleteOpened(0);
        }
    }
}
