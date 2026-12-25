using System;
using System.IO;

namespace TaskbarMusic
{
    // Where the widget keeps its settings and logs: %LOCALAPPDATA%\TaskbarMusic.
    // Kept apart from the program folder, so reinstalling or moving the app keeps them.
    static class AppData
    {
        // A second copy for testing keeps its own settings and window: set TASKBARMUSIC_PROFILE=name.
        public static readonly string Profile = Environment.GetEnvironmentVariable("TASKBARMUSIC_PROFILE") ?? "";
        public static string Folder = Named("TaskbarMusic");

        static string Named(string app) { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), app + (Profile.Length > 0 ? "-" + Profile : "")); }

        // Until 1.11 the app was called Now Playing Widget. Takes its settings and sign-in along, once, before anything uses them.
        public static void MoveFromOldName()
        {
            string old = Named("NowPlayingWidget");
            if (Directory.Exists(Folder) || !Directory.Exists(old)) return;
            for (int i = 0; ; i++)
                try { Directory.Move(old, Folder); Log.Info("Moved the settings from " + old); return; }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                    if (i < 40) { System.Threading.Thread.Sleep(250); continue; } // the old player may still be closing
                    Folder = old; // use them where they are, and try again next time
                    Log.Info("Could not move the settings yet: " + ex.Message);
                    return;
                }
        }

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
