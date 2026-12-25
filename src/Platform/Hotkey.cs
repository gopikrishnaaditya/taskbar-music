using System;
using System.Collections.Generic;
using System.Windows.Input;
using System.Windows.Interop;

namespace NowPlayingWidget
{
    // The keyboard shortcut that opens the panel from anywhere, written like "Win+`".
    class Hotkey
    {
        const int WM_HOTKEY = 0x312, Id = 1, NoRepeat = 0x4000;
        readonly HwndSource window;
        string registered = "";

        // True when another program already owns the chosen shortcut.
        public static bool Taken { get; private set; }
        // While you press a new one in Settings, the old one must not fire.
        public static bool Paused { get { return paused; } set { paused = value; if (current != null) current.Sync(); } }
        static bool paused;
        static Hotkey current;

        public Hotkey(Action pressed)
        {
            current = this;
            window = new HwndSource(new HwndSourceParameters("NowPlayingWidget shortcut") { Width = 0, Height = 0, WindowStyle = 0 });
            window.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == WM_HOTKEY && w.ToInt64() == Id) { handled = true; pressed(); }
                return IntPtr.Zero;
            });
            Settings.Changed += Sync;
            // Keys let go on the lock screen never reach us, so nothing may count as held afterwards.
            Microsoft.Win32.SystemEvents.SessionSwitch += (s, e) => window.Dispatcher.BeginInvoke(new Action(() =>
            {
                held.Clear();
                down = ModifierKeys.None;
                if (onKeys == null) Unhook();
            }));
            Sync();
        }

        void Sync()
        {
            string want = paused ? "" : Settings.Hotkey;
            if (want == registered) return;
            Native.UnregisterHotKey(window.Handle, Id);
            registered = want;
            if (paused) return;
            Taken = false;
            ModifierKeys modifiers; Key key;
            if (!Parse(want, out modifiers, out key)) return;
            Taken = !Native.RegisterHotKey(window.Handle, Id, (int)modifiers | NoRepeat, KeyInterop.VirtualKeyFromKey(key));
            Log.Info(Taken ? "Another program already uses the shortcut " + want : "Shortcut ready: " + want);
        }

        static bool Parse(string text, out ModifierKeys modifiers, out Key key)
        {
            modifiers = ModifierKeys.None; key = Key.None;
            foreach (string part in text.Split('+'))
                switch (part)
                {
                    case "Win": modifiers |= ModifierKeys.Windows; break;
                    case "Ctrl": modifiers |= ModifierKeys.Control; break;
                    case "Alt": modifiers |= ModifierKeys.Alt; break;
                    case "Shift": modifiers |= ModifierKeys.Shift; break;
                    default:
                        if (part == "Plus") key = Key.OemPlus;
                        else if (part.Length == 1)
                        {
                            // A letter, digit or sign, wherever this keyboard has it.
                            int code = Native.VkKeyScan(char.ToLowerInvariant(part[0]));
                            if (code == -1) return false;
                            key = KeyInterop.KeyFromVirtualKey(code & 0xFF);
                        }
                        else if (!Enum.TryParse(part, out key)) return false;
                        break;
                }
            return key != Key.None && modifiers != ModifierKeys.None;
        }

        public static string Names(ModifierKeys modifiers)
        {
            var parts = new List<string>();
            if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
            if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
            return string.Join("+", parts);
        }

        // What was just pressed, or "" if it cannot be a shortcut: it needs Win, Ctrl or Alt and one other key.
        public static string Describe(ModifierKeys modifiers, Key key)
        {
            if ((modifiers & ~ModifierKeys.Shift) == 0) return "";
            if (key == Key.None || key >= Key.LeftShift && key <= Key.RightAlt || key == Key.LWin || key == Key.RWin || key == Key.DeadCharProcessed || key == Key.ImeProcessed) return "";
            var parts = new List<string> { Names(modifiers) };
            // What the key says on this keyboard, or its name (F5, Space) if it types nothing visible.
            int typed = Native.MapVirtualKey(KeyInterop.VirtualKeyFromKey(key), 2) & 0x7FFF;
            bool pad = key >= Key.NumPad0 && key <= Key.Divide;
            parts.Add(typed == '+' && !pad ? "Plus" : typed > ' ' && !pad ? ((char)typed).ToString().ToUpperInvariant() : key.ToString());
            return string.Join("+", parts);
        }

        // ---- Pressing a new one ------------------------------------------------------------------------

        static Native.KeyboardProc hook; // kept, because Windows holds on to it
        static IntPtr hookHandle;
        static readonly HashSet<int> held = new HashSet<int>();
        static ModifierKeys down;
        static Action<ModifierKeys, Key> onKeys;

        // Reports every change in what is held (key None) and every other key, until Stop. Windows' own shortcuts,
        // and other programs', do not react meanwhile: the panel would never see Win combinations otherwise.
        public static void Listen(Action<ModifierKeys, Key> keys)
        {
            onKeys = keys;
            if (limit != null) limit.Stop(); // left from the last time
            down = ModifierKeys.None;
            held.Clear();
            Paused = true;
            if (hookHandle != IntPtr.Zero) return;
            hook = OnKey;
            hookHandle = Native.SetWindowsHookEx(13, hook, Native.GetModuleHandle(null), 0);
            if (hookHandle == IntPtr.Zero) { Log.Info("Could not listen for a new shortcut"); Stop(); }
        }

        public static void Stop()
        {
            onKeys = null;
            Paused = false;
            if (held.Count == 0) { Unhook(); return; }
            // Otherwise once the keys are let go, so no program sees half a press. Windows may never tell us
            // (a password prompt took the keyboard), so not for longer than this.
            if (limit != null) limit.Stop();
            limit = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            limit.Tick += (s, e) => { held.Clear(); Unhook(); };
            limit.Start();
        }

        static System.Windows.Threading.DispatcherTimer limit;

        static void Unhook()
        {
            if (limit != null) limit.Stop();
            if (hookHandle != IntPtr.Zero) Native.UnhookWindowsHookEx(hookHandle);
            hookHandle = IntPtr.Zero;
        }

        static IntPtr OnKey(int code, IntPtr message, IntPtr info)
        {
            if (code < 0) return Native.CallNextHookEx(IntPtr.Zero, code, message, info);
            int vk = System.Runtime.InteropServices.Marshal.ReadInt32(info);
            bool press = (int)message == 0x100 || (int)message == 0x104;
            // A key that went down before we listened comes up as usual.
            if (onKeys == null && press && !held.Contains(vk) || !press && !held.Contains(vk)) return Native.CallNextHookEx(IntPtr.Zero, code, message, info);
            bool repeat = press && !held.Add(vk);
            if (!press) held.Remove(vk);
            var m = ModifierOf(vk);
            // Counted from the keys, since there are two of each: letting go of one Ctrl may leave the other.
            down = ModifierKeys.None;
            foreach (int k in held) down |= ModifierOf(k);
            if (onKeys != null && !repeat && (press || m != ModifierKeys.None))
            {
                var keys = onKeys; var now = down; var key = m != ModifierKeys.None ? Key.None : KeyInterop.KeyFromVirtualKey(vk);
                current.window.Dispatcher.BeginInvoke(new Action(() => { if (onKeys == keys) keys(now, key); }));
            }
            if (onKeys == null && held.Count == 0) Unhook();
            return (IntPtr)1;
        }

        static ModifierKeys ModifierOf(int vk)
        {
            switch (vk)
            {
                case 0x5B: case 0x5C: return ModifierKeys.Windows;
                case 0x11: case 0xA2: case 0xA3: return ModifierKeys.Control;
                case 0x12: case 0xA4: case 0xA5: return ModifierKeys.Alt;
                case 0x10: case 0xA0: case 0xA1: return ModifierKeys.Shift;
                default: return ModifierKeys.None;
            }
        }
    }
}
