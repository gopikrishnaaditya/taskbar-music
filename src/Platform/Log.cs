using System;
using System.IO;

namespace NowPlayingWidget
{
    // Where the widget keeps its settings and logs: %LOCALAPPDATA%\NowPlayingWidget.
    // Kept apart from the program folder, so reinstalling or moving the app keeps them.
    static class AppData
    {
        // A second copy for testing keeps its own settings and window: set NOWPLAYING_PROFILE=name.
        public static readonly string Profile = Environment.GetEnvironmentVariable("NOWPLAYING_PROFILE") ?? "";
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NowPlayingWidget" + (Profile.Length > 0 ? "-" + Profile : ""));

        public static string File(string name)
        {
            Directory.CreateDirectory(Folder);
            return Path.Combine(Folder, name);
        }
    }

    static class Log
    {
        const long MaxSize = 256 * 1024;
        static readonly object gate = new object();

        public static void Write(Exception ex) { Info("ERROR " + ex); }

        // A short, time-stamped history of what the widget did and why, for tracking down problems.
        public static void Info(string message)
        {
            try
            {
                lock (gate)
                {
                    string path = AppData.File("diagnostics.log");
                    var file = new FileInfo(path);
                    if (file.Exists && file.Length > MaxSize) System.IO.File.Copy(path, path + ".old", true);
                    using (var w = new StreamWriter(path, !(file.Exists && file.Length > MaxSize)))
                        w.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
