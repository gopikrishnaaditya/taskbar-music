using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NowPlayingWidget
{
    // Owns the media data and makes sure a widget exists, including after Explorer restarts.
    class Host
    {
        readonly PlayerLink link = new PlayerLink();
        readonly MediaSource media;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        TaskbarWidget widget;
        Hotkey hotkey; // kept for as long as the app runs

        public Host() { media = new MediaSource(link); }

        public void Start()
        {
            Log.Info("Started (version " + typeof(Host).Assembly.GetName().Version + ")");
            Settings.Load();
            link.Start();
            // Windows events after which see-through windows may need a fresh start.
            SystemEvents.SessionSwitch += (s, e) => { if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect) Refresh("unlocked"); };
            SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Resume) Refresh("woke from sleep"); };
            SystemEvents.DisplaySettingsChanged += (s, e) => Refresh("display settings changed");
            WatchScreen();
            hotkey = new Hotkey(() => { if (widget != null) widget.SwitchPanel(); });
            Settings.Changed += Tick; // the widget may move to another screen
            // Safety net: whatever blanked it, the widget can't stay blank for long.
            redraw.Tick += (s, e) => { if (widget != null && !widget.IsHidden) widget.Redraw(); };
            redraw.Start();
            timer.Tick += (s, e) => Tick();
            timer.Start();
            Tick();
            media.WatchApps();
            if (AppData.Profile.Length == 0) Task.Run(() => Install.Refresh());
        }

        // The screen switching off and on (after a few idle minutes) can leave see-through
        // windows blank. Windows tells a window when the display changes state.
        void WatchScreen()
        {
            var listener = new HwndSource(new HwndSourceParameters("NowPlayingWidget power") { Width = 0, Height = 0, WindowStyle = 0 });
            var displayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47"); // GUID_CONSOLE_DISPLAY_STATE
            if (Native.RegisterPowerSettingNotification(listener.Handle, ref displayState, 0) == IntPtr.Zero)
            {
                Log.Info("Could not watch the screen's power state");
                return;
            }
            bool wasOff = false;
            listener.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                const int WM_POWERBROADCAST = 0x218, PBT_POWERSETTINGCHANGE = 0x8013;
                if (msg == WM_POWERBROADCAST && wParam.ToInt64() == PBT_POWERSETTINGCHANGE)
                {
                    // POWERBROADCAST_SETTING: a 16-byte GUID, a 4-byte length, then the value (0 off, 1 on, 2 dimmed).
                    int state = Marshal.ReadInt32(lParam, 20);
                    // Nothing to show on a dark screen, so do no work at all until it comes back.
                    if (state == 0) { wasOff = true; timer.Stop(); redraw.Stop(); Log.Info("Screen turned off; pausing"); }
                    else if (state == 1 && wasOff) { wasOff = false; timer.Start(); redraw.Start(); Refresh("screen turned on"); }
                }
                return IntPtr.Zero;
            });
            screenListener = listener;
        }

        HwndSource screenListener; // kept alive for as long as the app runs
        readonly DispatcherTimer redraw = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };

        void Refresh(string why)
        {
            Log.Info("Refreshing the widget: " + why);
            // Give Windows a moment to finish its own changes first.
            var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            later.Tick += (s, e) => { later.Stop(); if (widget != null) widget.OnDisplayReset(); };
            later.Start();
        }

        public void Stop() { link.Stop(); }

        public void OpenPanel() { if (widget != null) widget.OpenPanel(); }

        // The taskbar on the screen you chose, or the main one while that screen is away.
        static IntPtr Taskbar()
        {
            if (Settings.Screen.Length > 0)
                foreach (var bar in Native.Taskbars()) if (!bar.Main && bar.Screen == Settings.Screen) return bar.Handle;
            return Native.FindWindow("Shell_TrayWnd", null);
        }

        void Tick()
        {
            IntPtr tray = Taskbar();
            if (widget != null && tray != IntPtr.Zero && tray != widget.Taskbar && Native.IsWindow(widget.Handle))
            {
                Log.Info("Moving the widget to another taskbar");
                widget.Detach();
                widget.Close();
                widget = null;
            }
            if (widget != null && !Native.IsWindow(widget.Handle))
            {
                widget.Detach();
                widget = null;
            }
            if (widget == null && tray != IntPtr.Zero)
            {
                Log.Info("Placing the widget on the taskbar");
                widget = new TaskbarWidget(media, link, tray);
            }
            if (widget != null) widget.Tick();
        }
    }
}
