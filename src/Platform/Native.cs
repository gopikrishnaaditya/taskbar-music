using System;
using System.Runtime.InteropServices;
using System.Text;

namespace NowPlayingWidget
{
    static class Native
    {
        public const int GWL_EXSTYLE = -20;

        public const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        public const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);

        // Windows 11's Mica material, rounded corners and shadow. False if this Windows cannot do it.
        public static bool UseMica(IntPtr h, bool dark)
        {
            // No title bar buttons: this is a flyout, not a document window.
            SetWindowLong(h, -16, GetWindowLong(h, -16) & ~(0x00080000 | 0x00020000 | 0x00010000));
            int darkMode = dark ? 1 : 0, round = 2, mica = 2;
            DwmSetWindowAttribute(h, 20, ref darkMode, 4);
            DwmSetWindowAttribute(h, 33, ref round, 4);
            return DwmSetWindowAttribute(h, 38, ref mica, 4) == 0;
        }

        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

        // Is a full-screen app, game or presentation in front? Windows' own "busy" signal is the
        // starting point, but it can also fire for ordinary pop-ups (including our own panel),
        // so the window in front must really cover its whole screen too.
        static readonly uint OwnProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        public static bool FullScreenAppOn(out string why)
        {
            why = "";
            int state;
            if (SHQueryUserNotificationState(out state) != 0) return false;
            if (state == 4) { why = "presentation mode"; return true; }
            if (state != 2 && state != 3) return false;

            IntPtr front = GetForegroundWindow();
            uint pid;
            GetWindowThreadProcessId(front, out pid);
            if (front == IntPtr.Zero || pid == OwnProcess) return false;
            RECT r;
            var m = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!IsWindowVisible(front) || !GetWindowRect(front, out r) || !GetMonitorInfo(MonitorFromWindow(front, 2), ref m)) return false;
            if (r.Left > m.Monitor.Left || r.Top > m.Monitor.Top || r.Right < m.Monitor.Right || r.Bottom < m.Monitor.Bottom) return false;

            var name = new StringBuilder(64);
            GetClassName(front, name, name.Capacity);
            why = "state " + state + ", window " + name + " (process " + pid + ")";
            return true;
        }

        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        [ThreadStatic] static StringBuilder exePathBuffer;

        // Cheaply checks a single PID's executable filename without snapshotting all running processes.
        public static bool ProcessNameEquals(uint pid, string exeName)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                var sb = exePathBuffer ?? (exePathBuffer = new StringBuilder(260));
                sb.Clear();
                int len = sb.Capacity;
                if (!QueryFullProcessImageName(h, 0, sb, ref len)) return false;
                int slash = -1;
                for (int i = len - 1; i >= 0; i--)
                {
                    if (sb[i] == '\\' || sb[i] == '/') { slash = i; break; }
                }
                int start = slash + 1;
                if (len - start != exeName.Length) return false;
                for (int i = 0; i < exeName.Length; i++)
                {
                    if (char.ToUpperInvariant(sb[start + i]) != char.ToUpperInvariant(exeName[i])) return false;
                }
                return true;
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] public static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);

        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    }
}
