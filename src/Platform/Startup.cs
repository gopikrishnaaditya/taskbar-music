using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Microsoft.Win32;

namespace NowPlayingWidget
{
    // The same per-user startup list that Task Manager and Settings show.
    static class Startup
    {
        const string Key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", Name = "NowPlayingWidget";
        static string Command { get { return "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\""; } }

        public static bool Registered { get { return Registry.GetValue(Key, Name, null) is string; } }

        public static bool Enabled
        {
            get { return string.Equals(Registry.GetValue(Key, Name, null) as string, Command, StringComparison.OrdinalIgnoreCase); }
            set
            {
                if (value) { Registry.SetValue(Key, Name, Command); return; }
                using (var run = Registry.CurrentUser.OpenSubKey(Key.Substring(Key.IndexOf('\\') + 1), true))
                    if (run != null) run.DeleteValue(Name, false);
            }
        }
    }

    // Keeps the Start menu icon, the browser's "Start widget" link and the startup entry
    // pointing at wherever this copy of the app now lives.
    static class Install
    {
        public const string Protocol = "nowplaying-widget";
        static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        public static void Refresh()
        {
            try
            {
                string classes = @"HKEY_CURRENT_USER\Software\Classes\" + Protocol;
                Registry.SetValue(classes, "", "URL:Now Playing Widget");
                Registry.SetValue(classes, "URL Protocol", "");
                Registry.SetValue(classes + @"\DefaultIcon", "", "\"" + Exe + "\",0");
                Registry.SetValue(classes + @"\shell\open\command", "", "\"" + Exe + "\"");
                if (Startup.Registered && !Startup.Enabled) Startup.Enabled = true; // the folder moved
                Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Now Playing Widget.lnk"));
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        static void Shortcut(string file)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            try
            {
                object link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { file });
                var t = link.GetType();
                t.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { Exe });
                t.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(Exe) });
                t.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { "Show what's playing in YouTube Music on the taskbar" });
                t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                Marshal.FinalReleaseComObject(link);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }
}
