using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace NowPlayingWidget
{
    // Key is the program's file name without .exe ("chrome", "ardia"), which stays the same across updates.
    class Browser
    {
        public string Key, Name, Path;
    }

    static class Browsers
    {
        // Browsers registered with Windows.
        public static List<Browser> Installed()
        {
            var found = new Dictionary<string, Browser>();
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                try
                {
                    using (var clients = root.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet"))
                    {
                        if (clients == null) continue;
                        foreach (string id in clients.GetSubKeyNames())
                            using (var client = clients.OpenSubKey(id))
                            using (var command = client.OpenSubKey(@"shell\open\command"))
                            {
                                if (command == null) continue;
                                string path = Program(command.GetValue("") as string ?? "");
                                if (!File.Exists(path)) continue;
                                string key = KeyOf(path);
                                if (key == "iexplore" || found.ContainsKey(key)) continue;
                                string name = client.GetValue("") as string;
                                found[key] = new Browser { Key = key, Name = string.IsNullOrEmpty(name) ? NameOf(path) : name, Path = path };
                            }
                    }
                }
                catch (Exception ex) { Log.Write(ex); }
            // Store apps are not in that list, but Windows keeps a launcher for each.
            foreach (string name in new[] { "Dia", "Arc" })
            {
                string path = Path.Combine(Launchers, name + ".exe"), key = name.ToLowerInvariant();
                if (!found.ContainsKey(key) && Exists(path)) found[key] = new Browser { Key = key, Name = name, Path = path };
            }
            return found.Values.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static string Launchers { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps"); } }

        // Launchers are special links that File.Exists cannot always follow, so look at the folder instead.
        static bool Exists(string path)
        {
            try { return File.Exists(path) || Directory.EnumerateFiles(Path.GetDirectoryName(path), Path.GetFileName(path)).Any(); }
            catch (Exception) { return false; }
        }

        // "C:\...\x.exe" --flag  ->  C:\...\x.exe
        static string Program(string command)
        {
            command = command.Trim();
            if (command.StartsWith("\"")) { int end = command.IndexOf('"', 1); return end > 0 ? command.Substring(1, end - 1) : ""; }
            int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? command.Substring(0, exe + 4) : command;
        }

        public static bool IsBrowser(string key) { return wellKnown.Contains(key) || installedKeys.Value.Contains(key); }

        public static string KeyOf(string path)
        {
            string key = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            return key == "launcher" && path.IndexOf("opera", StringComparison.OrdinalIgnoreCase) >= 0 ? "opera" : key;
        }

        static string NameOf(string path)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
            }
            catch (Exception) { } // some Store apps do not let us look
            string key = KeyOf(path);
            return key.Length == 0 ? "Browser" : char.ToUpperInvariant(key[0]) + key.Substring(1);
        }

        public static string NameFor(string key)
        {
            var b = Installed().FirstOrDefault(x => x.Key == key);
            return b != null ? b.Name : char.ToUpperInvariant(key[0]) + key.Substring(1);
        }

        static readonly string[] wellKnown = { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "dia", "arc", "ardia", "zen", "librewolf", "waterfox", "floorp", "thorium", "chromium", "whale", "browser" };

        // Which browser a Windows media session belongs to; "" if it is not a browser.
        public static string FromApp(string appId)
        {
            // Firefox uses a code made from its folder: up to 16 hex digits, without leading zeros.
            if (appId.Length >= 12 && appId.Length <= 16 && appId.All(Uri.IsHexDigit)) return "firefox";
            var keys = wellKnown.Concat(installedKeys.Value).Distinct();
            string id = appId.ToLowerInvariant();
            if (id.EndsWith(".exe")) { string exe = KeyOf(id); return keys.Contains(exe) ? exe : ""; }
            var words = id.Split('.', '_', '!', '-', ' ', '\\');
            if (words.Contains("microsoftedge")) return "msedge";
            // Whole words, because "ardia" also contains "dia".
            return keys.FirstOrDefault(k => words.Any(w => w.StartsWith(k) && (w.Length == k.Length || editions.Contains(w.Substring(k.Length))))) ?? "";
        }

        static readonly string[] editions = { "stable", "beta", "dev", "developer", "canary", "nightly", "gx", "browser" };
        static readonly Lazy<string[]> installedKeys = new Lazy<string[]>(() => Installed().Select(b => b.Key).ToArray());

    }
}
