using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace NowPlayingWidget
{
    // One app's own volume, the same one Windows' volume mixer shows. Call it off the UI thread.
    static class AppVolume
    {
        // 0 to 100, or -1 if the app is making no sound Windows can adjust.
        public static int Read(NativePlayer app, out bool muted)
        {
            int volume = -1;
            bool quiet = false;
            Each(app, s =>
            {
                float level; bool off;
                s.GetMasterVolume(out level); s.GetMute(out off);
                int now = (int)Math.Round(level * 100);
                if (now <= volume) return;
                volume = now; quiet = off;
            });
            muted = quiet;
            return volume;
        }

        public static void Write(NativePlayer app, int volume, bool muted)
        {
            var none = Guid.Empty;
            Each(app, s => { s.SetMasterVolume(volume / 100f, ref none); s.SetMute(muted, ref none); });
        }

        static void Each(NativePlayer app, Action<ISimpleAudioVolume> use)
        {
            var held = new List<object>();
            try
            {
                var all = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                held.Add(all);
                IMMDeviceCollection devices;
                if (all.EnumAudioEndpoints(0, 1, out devices) != 0) return; // everything that plays sound and is plugged in
                held.Add(devices);
                int count;
                devices.GetCount(out count);
                for (int d = 0; d < count; d++)
                {
                    IMMDevice device;
                    if (devices.Item(d, out device) != 0) continue;
                    held.Add(device);
                    object made;
                    var id = typeof(IAudioSessionManager2).GUID;
                    if (device.Activate(ref id, 23, IntPtr.Zero, out made) != 0) continue;
                    held.Add(made);
                    IAudioSessionEnumerator sessions;
                    if (((IAudioSessionManager2)made).GetSessionEnumerator(out sessions) != 0) continue;
                    held.Add(sessions);
                    int n;
                    sessions.GetCount(out n);
                    for (int i = 0; i < n; i++)
                    {
                        IAudioSessionControl2 session;
                        if (sessions.GetSession(i, out session) != 0) continue;
                        held.Add(session);
                        uint pid;
                        session.GetProcessId(out pid);
                        var volume = session as ISimpleAudioVolume;
                        if (pid != 0 && volume != null && Belongs(pid, app)) use(volume);
                    }
                }
            }
            catch (COMException ex) { Log.Write(ex); } // the device was unplugged meanwhile
            finally { foreach (var o in held) Marshal.ReleaseComObject(o); }
        }

        static bool Belongs(uint pid, NativePlayer app)
        {
            string path = Native.ProcessPath(pid);
            if (path.Length == 0) return false;
            if (app.Browser.Length > 0) return Browsers.KeyOf(path) == app.Browser;
            string id = Native.AppId(pid);
            if (id.Length > 0) return string.Equals(id, app.App, StringComparison.OrdinalIgnoreCase);
            string exe = System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            foreach (string word in app.App.ToLowerInvariant().Split('.', '_', '!', '\\', ' ')) if (word == exe) return true;
            return false;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int state, out IMMDeviceCollection devices); }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection { [PreserveSig] int GetCount(out int count); [PreserveSig] int Item(int n, out IMMDevice device); }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice { [PreserveSig] int Activate(ref Guid id, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object made); }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2 { void Skip1(); void Skip2(); [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions); }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int count); [PreserveSig] int GetSession(int n, out IAudioSessionControl2 session); }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            void S1(); void S2(); void S3(); void S4(); void S5(); void S6(); void S7(); void S8(); void S9(); void S10(); void S11();
            [PreserveSig] int GetProcessId(out uint pid);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid context);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
