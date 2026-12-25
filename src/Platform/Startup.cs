using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Microsoft.Win32;

namespace TaskbarMusic
{
    // The same per-user startup list that Task Manager and Settings show.
    static class Startup
    {
        const string Key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", Name = "TaskbarMusic", OldName = "NowPlayingWidget";
        static string Command { get { return "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\""; } }

        public static bool Registered { get { return Registry.GetValue(Key, Name, null) is string; } }

        // Carries the entry over from when the app was called Now Playing Widget, unless you had switched it off in Task Manager.
        public static void Rename()
        {
            if (!(Registry.GetValue(Key, OldName, null) is string)) return;
            var state = Registry.GetValue(Key.Replace(@"\Run", @"\Explorer\StartupApproved\Run"), OldName, null) as byte[];
            if (state == null || state.Length == 0 || state[0] % 2 == 0) Enabled = true;
            Remove(OldName);
        }

        static void Remove(string name)
        {
            using (var run = Registry.CurrentUser.OpenSubKey(Key.Substring(Key.IndexOf('\\') + 1), true))
                if (run != null) run.DeleteValue(name, false);
        }

        public static bool Enabled
        {
            get { return string.Equals(Registry.GetValue(Key, Name, null) as string, Command, StringComparison.OrdinalIgnoreCase); }
            set
            {
                if (value) { Registry.SetValue(Key, Name, Command); return; }
                Remove(Name);
            }
        }
    }

    // Keeps the Start menu icon, and the startup entry
    // pointing at wherever this copy of the app now lives.
    static class Install
    {
        static string Exe { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        public static void Refresh()
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\nowplaying-widget", false); // from the old browser extension
                Startup.Rename();
                if (Startup.Registered && !Startup.Enabled) Startup.Enabled = true; // the folder moved
                string menu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                File.Delete(Path.Combine(menu, "Now Playing Widget.lnk"));
                Shortcut(Path.Combine(menu, "Taskbar Music.lnk"));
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
                t.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { "Show what's playing on the taskbar" });
                t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                Marshal.FinalReleaseComObject(link);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }
}
