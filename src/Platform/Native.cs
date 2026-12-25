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

        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        // The inside of a window, in device pixels.
        public static System.Windows.Size ClientSize(IntPtr h)
        {
            RECT r;
            return GetClientRect(h, out r) ? new System.Windows.Size(r.Right - r.Left, r.Bottom - r.Top) : new System.Windows.Size();
        }

        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

        // Is a full-screen app, game or presentation in front? Windows' own "busy" signal is the
        // starting point, but it can also fire for ordinary pop-ups (including our own panel),
        // so the window in front must really cover its whole screen too.
        static readonly uint OwnProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        // Only counts on the screen that taskbar is on.
        public static bool FullScreenAppOn(IntPtr taskbar, out string why)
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
            if (MonitorFromWindow(front, 2) != MonitorFromWindow(taskbar, 2)) return false;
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

        public static string ProcessPath(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return QueryFullProcessImageName(h, 0, path, ref length) ? path.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        // The Store identity of a program, or "" for ordinary ones.
        public static string AppId(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var id = new StringBuilder(256);
                int length = id.Capacity;
                return GetApplicationUserModelId(h, ref length, id) == 0 ? id.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);

        // One taskbar, and the screen it is on.
        public class Taskbar { public IntPtr Handle; public string Screen; public bool Main; }

        public static System.Collections.Generic.List<Taskbar> Taskbars()
        {
            var all = new System.Collections.Generic.List<Taskbar>();
            IntPtr bar = FindWindow("Shell_TrayWnd", null);
            if (bar != IntPtr.Zero) all.Add(new Taskbar { Handle = bar, Screen = ScreenOf(bar).Name, Main = true });
            for (bar = IntPtr.Zero; (bar = FindWindowEx(IntPtr.Zero, bar, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero; )
                all.Add(new Taskbar { Handle = bar, Screen = ScreenOf(bar).Name });
            return all;
        }

        public static MONITORINFOEX ScreenOf(IntPtr h)
        {
            var info = new MONITORINFOEX { Size = Marshal.SizeOf(typeof(MONITORINFOEX)) };
            GetMonitorInfo(MonitorFromWindow(h, 2), ref info);
            return info;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX { public int Size; public RECT Monitor, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFOEX info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);

        public delegate void WinEventProc(IntPtr hook, uint what, IntPtr window, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, WinEventProc call, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        // Calls back whenever windows of that window's thread move, such as a taskbar sliding away.
        public static IntPtr WatchMoves(IntPtr window, WinEventProc call)
        {
            uint pid, thread = GetWindowThreadProcessId(window, out pid);
            const uint LocationChange = 0x800B;
            return SetWinEventHook(LocationChange, LocationChange, IntPtr.Zero, call, pid, thread, 0);
        }

        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr h, int id, int modifiers, int key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h, IntPtr area, IntPtr region, int flags);
        public delegate IntPtr KeyboardProc(int code, IntPtr message, IntPtr info);
        [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int kind, KeyboardProc proc, IntPtr module, int thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern short VkKeyScan(char c);
        [DllImport("user32.dll")] public static extern int MapVirtualKey(int code, int kind);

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
