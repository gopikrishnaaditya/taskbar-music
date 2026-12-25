using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NowPlayingWidget
{
    class TaskbarWidget : Window
    {
        const double Gap = 8, ProgressRight = 46;

        // The three sizes. Compact drops Like and gives the words less room; Cover is only the picture.
        string size;
        double shownWidth, coverWidth;
        bool OnlyCover { get { return size == "cover"; } }

        void ApplySize()
        {
            if (size == Settings.Size) return;
            size = Settings.Size;
            shownWidth = OnlyCover ? 40 : size == "compact" ? 248 : 372;
            coverWidth = OnlyCover ? 38 : size == "compact" ? 44 : 54;
            cover.Width = coverWidth;
            cover.CornerRadius = OnlyCover ? new CornerRadius(7) : new CornerRadius(7, 0, 0, 7);
            cover.OpacityMask = OnlyCover ? null : CoverFadeMask;
            sheenLayer.Visibility = OnlyCover ? Visibility.Collapsed : Visibility.Visible; // it would stick out past the round corners
            var rest = OnlyCover ? Visibility.Collapsed : Visibility.Visible;
            words.Visibility = playHost.Visibility = buttons.Visibility = rest;
            progressTrack.Height = progress.Height = OnlyCover ? 2 : 1.5;
            Width = shownWidth;
            currentX = int.MinValue;
            Paint();
            Render();
            Place();
        }

        readonly MediaSource media;
        readonly PlayerLink link;
        readonly IntPtr tray;
        MusicPanel panel;
        // A closed panel still holds its pages and covers; give that memory back after a while.
        readonly DispatcherTimer unusedPanel = CreateUnusedTimer();

        static DispatcherTimer CreateUnusedTimer() { return new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) }; }

        void ReleasePanel()
        {
            unusedPanel.Stop();
            if (panel == null || panel.IsVisible) return;
            panel.CloseForGood();
            panel = null;
            Images.Forget();
            PageCache.Forget();
            GC.Collect();
            Log.Info("Released the closed panel's memory");
        }
        bool moved;
        public IntPtr Handle { get; private set; }
        public bool IsHidden { get { return hidden; } }
        public IntPtr Taskbar { get { return tray; } }

        // Frozen fade mask so album art melts smoothly into the ambient wash (no hard seam).
        static readonly Brush CoverFadeMask = CreateCoverFadeMask();
        static readonly Brush DarkEdgeScrim = CreateScrim(true);
        static readonly Brush LightEdgeScrim = CreateScrim(false);
        static readonly Brush DarkSheen = CreateSheen(true);
        static readonly Brush LightSheen = CreateSheen(false);
        static readonly Brush LightLikedBrush = FrozenColor(235, 190, 42, 66);
        static readonly Brush DarkLikedBrush = FrozenColor(235, 255, 118, 136);
        static readonly Brush LightPillFallback = FrozenColor(210, 248, 246, 252);
        static readonly Brush DarkPillFallback = FrozenColor(220, 28, 28, 36);
        static readonly Brush DarkPlayBg = FrozenColor(26, 255, 255, 255);
        static readonly Brush DarkPlayBgHover = FrozenColor(48, 255, 255, 255);
        static readonly Brush LightPlayBg = FrozenColor(23, 0, 0, 0);
        static readonly Brush LightPlayBgHover = FrozenColor(36, 0, 0, 0);
        static readonly Brush DarkTrackBg = FrozenColor(26, 255, 255, 255);
        static readonly Brush LightTrackBg = FrozenColor(30, 0, 0, 0);
        static readonly Brush DarkTrackFill = FrozenColor(165, 255, 255, 255);
        static readonly Brush LightTrackFill = FrozenColor(125, 0, 0, 0);
        static readonly Brush DarkTrackFillHover = FrozenColor(230, 255, 255, 255);
        static readonly Brush LightTrackFillHover = FrozenColor(185, 0, 0, 0);
        static Brush CreateCoverFadeMask()
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.28));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(120, 0, 0, 0), 0.65));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
            g.Freeze();
            return g;
        }

        static Brush CreateScrim(bool dark)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            if (dark)
            {
                g.GradientStops.Add(new GradientStop(Color.FromArgb(40, 18, 16, 26), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(120, 20, 18, 30), 0.48));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(175, 22, 20, 32), 1.0));
            }
            else
            {
                g.GradientStops.Add(new GradientStop(Color.FromArgb(45, 255, 255, 255), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(115, 248, 246, 252), 0.48));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(165, 244, 242, 248), 1.0));
            }
            g.Freeze();
            return g;
        }

        static Brush CreateSheen(bool dark)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)32 : (byte)160, 255, 255, 255), 0.0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0));
            g.Freeze();
            return g;
        }

        readonly Border pill = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Height = 40, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true, Cursor = System.Windows.Input.Cursors.Hand };
        readonly Border washLayer = new Border { CornerRadius = new CornerRadius(7) };
        readonly Border scrimLayer = new Border { CornerRadius = new CornerRadius(7), IsHitTestVisible = false };
        readonly Border sheenLayer = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(1, 0, 1, 0), IsHitTestVisible = false };
        // Seamless cover-edge chroma: Background clips natively to rounded left corners while OpacityMask fades into the wash.
        readonly Border cover = new Border { Width = 54, Height = 38, CornerRadius = new CornerRadius(7, 0, 0, 7) };
        readonly Border noteHost = new Border { Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock note = new TextBlock { Text = "\uE8D6", FontFamily = Icons, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, ProgressRight, 6) };
        readonly TextBlock title = new TextBlock { FontSize = 12.2, FontWeight = FontWeights.SemiBold, LineHeight = 14.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock artist = new TextBlock { FontSize = 10.8, LineHeight = 13, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Border progressTrack = new Border { Height = 1.5, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        readonly Border progress = new Border { Height = 1.5, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        readonly Border buttons = new Border { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 40, 0), Opacity = 0, IsHitTestVisible = false };
        readonly StackPanel secondaryControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly Border playHost = new Border { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        // On the bare cover: the volume while it changes, or a play sign while paused.
        readonly TextBlock coverText = new TextBlock { Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Border coverShade = new Border { CornerRadius = new CornerRadius(7), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        readonly Button like, previous, play, next;
        bool hovered;
        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        bool? light;
        BitmapSource tintedFrom;
        // Where you dropped it, in device pixels: from the left edge of the taskbar or, in its right half, from the
        // clock and icons there. So it stays put beside them when they, or its own size, change.
        int? saved; // from the left edge or the clock, at 100% scaling
        bool fromRight;
        int dragX;
        bool dragging, hidden;
        int dragCursor, dragStart, currentX = int.MinValue, currentY, currentW, currentH;

        // Each taskbar remembers its own position.
        readonly string SettingsFile;

        public TaskbarWidget(MediaSource media, PlayerLink link, IntPtr tray)
        {
            this.media = media;
            this.link = link;
            unusedPanel.Tick += (s, e) => ReleasePanel();
            this.tray = tray;
            var screen = Native.ScreenOf(tray).Name ?? "";
            SettingsFile = AppData.File(tray == Native.FindWindow("Shell_TrayWnd", null) ? "position.txt" : "position-" + screen.Replace("\\", "").Replace(".", "") + ".txt");
            Title = "Now Playing";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Width = 372;
            Height = 48;
            Left = Top = -10000; // stay off screen until placed on the taskbar
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            UseLayoutRounding = true;

            like = IconButton("\uEB51", "Like", 26, 11.5, media.Like);
            previous = IconButton("\uE892", "Previous", 26, 11.5, media.Previous);
            play = SoftPlayButton(28, media.Toggle);
            next = IconButton("\uE893", "Next", 26, 11.5, media.Next);
            like.Margin = previous.Margin = next.Margin = new Thickness(1, 0, 1, 0);

            RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);
            coverShade.Child = coverText;
            noteHost.Child = note;

            var artCell = new Grid { VerticalAlignment = VerticalAlignment.Center };
            artCell.Children.Add(cover);
            artCell.Children.Add(noteHost);

            words.Children.Add(title);
            words.Children.Add(artist);

            // Secondary controls stay hidden when idle and fade smoothly in on hover;
            // Play/Pause stays calmly anchored at the right edge with no loud black disc.
            secondaryControls.Children.Add(like);
            secondaryControls.Children.Add(previous);
            secondaryControls.Children.Add(next);
            buttons.Child = secondaryControls;
            playHost.Child = play;

            var row = new Grid();
            UIElement[] cells = { artCell, words };
            for (int i = 0; i < cells.Length; i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                Grid.SetColumn(cells[i], i);
                row.Children.Add(cells[i]);
            }

            progressTrack.Child = progress;

            var layers = new Grid();
            layers.Children.Add(washLayer);
            layers.Children.Add(scrimLayer);
            layers.Children.Add(sheenLayer);
            layers.Children.Add(row);
            layers.Children.Add(buttons);
            layers.Children.Add(playHost);
            layers.Children.Add(coverShade);
            layers.Children.Add(progressTrack);
            pill.Child = layers;
            Content = pill;

            var menu = new ContextMenu();
            var reset = new MenuItem { Header = "Reset position" };
            reset.Click += (s, e) => { saved = null; try { File.Delete(SettingsFile); } catch (IOException ex) { Log.Write(ex); } catch (UnauthorizedAccessException ex) { Log.Write(ex); } Place(); };
            var sizes = new MenuItem { Header = "Size" };
            // The bare cover has no buttons, so its menu has them.
            var playback = new[] { new MenuItem(), new MenuItem { Header = "Next" }, new MenuItem { Header = "Previous" } };
            playback[0].Click += (s, e) => media.Toggle();
            playback[1].Click += (s, e) => media.Next();
            playback[2].Click += (s, e) => media.Previous();
            var afterPlayback = new Separator();
            var player = new MenuItem { Header = "Play YouTube Music here", IsCheckable = true };
            player.Click += (s, e) => Settings.UsePlayer(player.IsChecked);
            var sources = new MenuItem { Header = "Switch to" };
            var settings = new MenuItem { Header = "Settings\u2026" };
            settings.Click += (s, e) => OpenSettings();
            var startup = new MenuItem { Header = "Start with Windows", IsCheckable = true };
            startup.Click += (s, e) => Startup.Enabled = startup.IsChecked;
            menu.Opened += (s, e) =>
            {
                startup.IsChecked = Startup.Enabled;
                player.IsChecked = Settings.Player;
                playback[0].Header = media.IsPlaying ? "Pause" : "Play";
                playback[1].IsEnabled = media.CanNext;
                playback[2].IsEnabled = media.CanPrevious;
                afterPlayback.Visibility = OnlyCover && media.HasMedia ? Visibility.Visible : Visibility.Collapsed;
                foreach (var one in playback) one.Visibility = afterPlayback.Visibility;
                sizes.Items.Clear();
                AddChoice(sizes, "Full", size == "full", () => Settings.UseSize("full"));
                AddChoice(sizes, "Compact", size == "compact", () => Settings.UseSize("compact"));
                AddChoice(sizes, "Cover only", size == "cover", () => Settings.UseSize("cover"));
                sources.Items.Clear();
                var all = media.Sources;
                sources.Visibility = all.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                foreach (var one in all) AddChoice(sources, one.Name, one.Shown, () => media.Pick(one.Key));
            };
            foreach (var one in playback) menu.Items.Add(one);
            menu.Items.Add(afterPlayback);
            menu.Items.Add(player);
            menu.Items.Add(sources);
            menu.Items.Add(sizes);
            menu.Items.Add(settings);
            menu.Items.Add(new Separator());
            menu.Items.Add(startup);
            var close = new MenuItem { Header = "Close widget" };
            close.Click += (s, e) => Application.Current.Shutdown();
            menu.Items.Add(reset);
            menu.Items.Add(close);
            pill.ContextMenu = menu;

            pill.MouseDown += (s, e) => { if (e.ChangedButton == System.Windows.Input.MouseButton.Middle && media.HasMedia) { e.Handled = true; media.Toggle(); } };
            pill.MouseWheel += (s, e) => { e.Handled = true; Scroll(e.Delta); };
            volumeShown.Tick += (s, e) => { volumeShown.Stop(); Render(); };
            pill.MouseEnter += (s, e) => { UpdateToolTip(); SetHovered(true); };
            pill.MouseLeave += (s, e) => SetHovered(false);
            pill.MouseLeftButtonDown += (s, e) => { dragging = true; moved = false; dragCursor = CursorX(); dragStart = currentX; pill.CaptureMouse(); };
            pill.MouseMove += (s, e) => { if (dragging && (moved || Math.Abs(CursorX() - dragCursor) > 3)) { moved = true; dragX = dragStart + CursorX() - dragCursor; Place(); } };
            pill.MouseLeftButtonUp += (s, e) => { bool click = dragging && !moved; pill.ReleaseMouseCapture(); if (click) TogglePanel(); };
            pill.LostMouseCapture += (s, e) =>
            {
                if (!dragging) return;
                dragging = false;
                if (moved) Remember();
            };

            if (File.Exists(SettingsFile))
            {
                string at = "";
                try { at = File.ReadAllText(SettingsFile).Trim(); }
                catch (IOException ex) { Log.Write(ex); }
                catch (UnauthorizedAccessException ex) { Log.Write(ex); }
                int x;
                fromRight = at.StartsWith("r");
                if (int.TryParse(fromRight ? at.Substring(1) : at, out x)) saved = x;
            }

            ApplySize();
            media.Changed += Render;
            Settings.Changed += ApplySize;
            ApplyTheme();
            Render();
            SystemEvents.UserPreferenceChanged += ThemeChanged;
            // Owned by the taskbar: Windows keeps us above it, and we get no taskbar icon.
            new WindowInteropHelper(this).Owner = tray;
            Show();
            Attach();
        }

        void ThemeChanged(object sender, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color) ApplyTheme(); }

        public void Detach() { unusedPanel.Stop(); volumeShown.Stop(); if (moveHook != IntPtr.Zero) Native.UnhookWinEvent(moveHook); moveHook = IntPtr.Zero; SystemEvents.UserPreferenceChanged -= ThemeChanged; media.Changed -= Render; Settings.Changed -= ApplySize; if (panel != null) panel.CloseForGood(); }

        static void AddChoice(MenuItem menu, string name, bool chosen, Action choose)
        {
            var item = new MenuItem { Header = name.Replace("_", "__"), IsChecked = chosen };
            item.Click += (s, e) => choose();
            menu.Items.Add(item);
        }

        // Opens the panel, or closes it if it is open.
        public void SwitchPanel() { if (!hidden) TogglePanel(); }

        void OpenSettings() { OpenPanel(); if (panel != null) panel.OpenSettings(); }

        public void OpenPanel() { if (panel == null || !panel.IsVisible) TogglePanel(); else panel.Activate(); }

        void TogglePanel()
        {
            if (panel != null && panel.IsVisible) { panel.Hide(); return; }
            bool l = light != false;
            if (panel != null && panel.Light != l) { panel.CloseForGood(); panel = null; }
            if (panel == null)
            {
                panel = new MusicPanel(media, link, l);
                panel.IsVisibleChanged += (s, e) => { if (panel != null && panel.IsVisible) unusedPanel.Stop(); else unusedPanel.Start(); };
            }
            Native.RECT bar;
            Native.GetWindowRect(tray, out bar);
            double scale = Math.Max(1, Native.GetDpiForWindow(tray) / 96.0);
            panel.OpenAt(bar.Left + currentX, bar.Top, scale, Native.ScreenOf(tray).Work);
        }

        void Attach()
        {
            Handle = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            Place();
            // A taskbar that hides itself slides in and out, and we go along.
            onMove = (hook, what, window, obj, child, thread, time) => { if (window == tray && obj == 0 && !dragging) Place(); };
            moveHook = Native.WatchMoves(tray, onMove);
        }

        IntPtr moveHook;
        Native.WinEventProc onMove; // kept, because Windows holds on to it

        public void Tick()
        {
            string why;
            bool hide = Native.FullScreenAppOn(tray, out why);
            if (hide != hidden)
            {
                hidden = hide;
                Log.Info(hide ? "Hidden: full screen in front (" + why + ")" : "Shown again");
                Native.ShowWindow(Handle, hide ? Native.SW_HIDE : Native.SW_SHOWNOACTIVATE);
            }
            else if (!hidden && !Native.IsWindowVisible(Handle))
            {
                // Something else hid us (the shell, a display change). Come back.
                Log.Info("Window was hidden unexpectedly; showing it again");
                Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                Redraw();
            }
            if (!hidden)
            {
                RenderTime();
                if (!dragging) Place();
            }
        }

        // See-through windows can come back blank after sleep, lock or a display change,
        // and stay blank until something changes on them. Force a fresh frame.
        public void Redraw()
        {
            currentX = int.MinValue;
            // A tiny opacity change makes WPF send the window a whole new image.
            Opacity = 0.99;
            Dispatcher.BeginInvoke(new Action(() => Opacity = 1), DispatcherPriority.Render);
        }

        // After display power-off, unlock, sleep, or monitor changes, also reset any hidden
        // panel so its Mica/WPF surface is recreated fresh instead of reopening blank.
        public void OnDisplayReset()
        {
            Redraw();
            if (panel == null) return;
            if (panel.IsVisible) panel.Redraw();
            else
            {
                unusedPanel.Stop();
                panel.CloseForGood();
                panel = null;
            }
        }

        static int CursorX() { Native.POINT p; Native.GetCursorPos(out p); return p.X; }

        void Place()
        {
            if (Handle == IntPtr.Zero) return;
            Native.RECT bar;
            if (!Native.GetWindowRect(tray, out bar)) return;
            double scale = Native.GetDpiForWindow(tray) / 96.0;
            if (scale <= 0) scale = 1;
            int width = (int)Math.Round(shownWidth * scale), height = bar.Bottom - bar.Top;
            int x = dragging && moved ? dragX : saved.HasValue ? (fromRight ? ClockEdge(bar, scale) - (int)Math.Round(saved.Value * scale) - width : (int)Math.Round(saved.Value * scale)) : LeftIsBusy ? ClockEdge(bar, scale) - width - (int)(Gap * scale) : DefaultX(bar, (int)(Gap * scale), currentX);
            x = Math.Max(0, Math.Min(x, bar.Right - bar.Left - width));
            if (x == currentX && bar.Top == currentY && width == currentW && height == currentH) return;
            currentX = x; currentY = bar.Top; currentW = width; currentH = height;
            Native.SetWindowPos(Handle, IntPtr.Zero, bar.Left + x, bar.Top, width, height, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
        }

        // Sit just right of the existing TaskbarPlayer if it is on the taskbar, else at the left edge.
        // Uses EnumWindows + rect filtering + QueryFullProcessImageName instead of snapshotting every
        // running process, so checking costs tens of microseconds and allocates zero managed memory.
        static IntPtr taskbarPlayerHwnd;
        static int cachedX = int.MinValue;
        static DateTime cachedAt;

        static int DefaultX(Native.RECT bar, int gap, int last)
        {
            if (cachedX != int.MinValue && DateTime.UtcNow - cachedAt < TimeSpan.FromSeconds(5)) return cachedX;
            cachedAt = DateTime.UtcNow;
            return cachedX = FindDefaultX(bar, gap, last);
        }

        // Start and the apps, or the weather, may already be at the left edge. Then sit beside the clock.
        static bool LeftIsBusy
        {
            get
            {
                const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
                return (Registry.GetValue(key, "TaskbarAl", 1) as int? ?? 1) == 0 || (Registry.GetValue(key, "TaskbarDa", 0) as int? ?? 0) == 1;
            }
        }

        void Remember()
        {
            Native.RECT bar;
            if (!Native.GetWindowRect(tray, out bar)) return;
            double scale = Math.Max(1, Native.GetDpiForWindow(tray) / 96.0);
            fromRight = currentX + currentW / 2 > (bar.Right - bar.Left) / 2;
            saved = (int)Math.Round((fromRight ? ClockEdge(bar, scale) - currentX - currentW : currentX) / scale);
            try { File.WriteAllText(SettingsFile, (fromRight ? "r" : "") + saved); }
            catch (IOException ex) { Log.Write(ex); }
            catch (UnauthorizedAccessException ex) { Log.Write(ex); }
        }

        // Where the clock and the icons beside it begin.
        int ClockEdge(Native.RECT bar, double scale)
        {
            Native.RECT clock;
            IntPtr corner = Native.FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            return corner != IntPtr.Zero && Native.GetWindowRect(corner, out clock) && clock.Left > bar.Left ? clock.Left - bar.Left : bar.Right - bar.Left - (int)(150 * scale);
        }

        static bool OverlapsLeftTaskbar(IntPtr h, Native.RECT bar, out Native.RECT r)
        {
            r = default(Native.RECT);
            if (!Native.IsWindowVisible(h) || !Native.GetWindowRect(h, out r)) return false;
            return r.Right > r.Left && r.Bottom > bar.Top && r.Top < bar.Bottom && r.Left < (bar.Left + bar.Right) / 2;
        }

        static int FindDefaultX(Native.RECT bar, int gap, int last)
        {
            Native.RECT r;
            if (taskbarPlayerHwnd != IntPtr.Zero && Native.IsWindow(taskbarPlayerHwnd))
            {
                return OverlapsLeftTaskbar(taskbarPlayerHwnd, bar, out r)
                    ? Math.Max(gap, r.Right - bar.Left + gap)
                    : (last != int.MinValue ? last : gap);
            }
            taskbarPlayerHwnd = IntPtr.Zero;
            int x = gap;
            Native.EnumWindows((h, l) =>
            {
                Native.RECT wr;
                if (!OverlapsLeftTaskbar(h, bar, out wr)) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == 0 || !Native.ProcessNameEquals(pid, "TaskbarPlayer.exe")) return true;
                taskbarPlayerHwnd = h;
                x = Math.Max(x, wr.Right - bar.Left + gap);
                return false;
            }, IntPtr.Zero);
            // Running but hidden for a moment (e.g. leaving full screen): stay where we were.
            return x == gap && last != int.MinValue ? last : x;
        }

        void UpdateToolTip()
        {
            if (panel != null && panel.IsVisible || !media.HasMedia) { pill.ToolTip = null; return; }
            string tip = media.Artist.Length > 0 ? media.Title + "\n" + media.Artist : media.Title;
            if (media.Duration > TimeSpan.Zero) tip += "\n" + Clock(media.Position) + " / " + Clock(media.Duration);
            if (OnlyCover) tip += "\nMiddle-click to " + (media.IsPlaying ? "pause" : "play");
            pill.ToolTip = tip;
        }

        void SetHovered(bool on)
        {
            if (hovered == on) return;
            hovered = on;
            FitWords();
            buttons.IsHitTestVisible = on;
            bool l = light != false;
            if (!OnlyCover) progress.Background = on ? (l ? LightTrackFillHover : DarkTrackFillHover) : (l ? LightTrackFill : DarkTrackFill);
            if (SystemParameters.ClientAreaAnimation)
            {
                var d = TimeSpan.FromMilliseconds(on ? 150 : 180);
                buttons.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(on ? 1 : 0, d));
            }
            else
            {
                buttons.Opacity = on ? 1 : 0;
            }
        }

        // Scrolling over the widget changes the volume, and says so for a moment.
        readonly DispatcherTimer volumeShown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        int scrolled;

        void Scroll(int delta)
        {
            if (media.Volume < 0) return;
            scrolled += delta; // touchpads send many small steps
            int steps = scrolled / 24;
            if (steps == 0) return;
            scrolled -= steps * 24;
            volumeShown.Stop();
            volumeShown.Start();
            media.ChangeVolume(steps);
        }

        // On hover the words get shorter to make room for the buttons, so nothing overlaps.
        void FitWords()
        {
            int shown = !hovered ? 0 : like.Visibility == Visibility.Visible ? 3 : 2;
            words.Margin = new Thickness(media.Art != null ? 4 : 2, 0, ProgressRight + 28 * shown, 6);
        }

        void Render()
        {
            if (size == null) return;
            title.Text = media.HasMedia ? media.Title : "Nothing playing";
            artist.Text = volumeShown.IsEnabled ? "Volume " + media.Volume + "%" : media.Artist;
            artist.Visibility = artist.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateToolTip();

            bool hasArt = media.Art != null;
            cover.Visibility = hasArt ? Visibility.Visible : Visibility.Collapsed;
            noteHost.Visibility = hasArt ? Visibility.Collapsed : Visibility.Visible;
            progressTrack.Margin = OnlyCover ? new Thickness(5, 0, 5, 3) : new Thickness(hasArt ? coverWidth + 4 : 40, 0, ProgressRight, 2);

            bool paused = media.HasMedia && !media.IsPlaying;
            coverShade.Visibility = OnlyCover && (volumeShown.IsEnabled || paused && hasArt) ? Visibility.Visible : Visibility.Collapsed;
            coverShade.Background = volumeShown.IsEnabled ? VolumeShade : PausedShade;
            coverText.Text = volumeShown.IsEnabled ? media.Volume.ToString() : "\uF5B0";
            coverText.FontFamily = volumeShown.IsEnabled ? FontFamily : Icons;
            coverText.FontSize = volumeShown.IsEnabled ? 13 : 14;
            coverText.FontWeight = volumeShown.IsEnabled ? FontWeights.SemiBold : FontWeights.Normal;

            like.Visibility = media.CanLike && size == "full" ? Visibility.Visible : Visibility.Collapsed;
            FitWords();
            like.Content = media.Liked ? "\uEB52" : "\uEB51";
            like.Foreground = media.Liked ? LikedBrush : title.Foreground;
            like.Opacity = media.Liked ? 1.0 : 0.65;
            AutomationProperties.SetName(like, media.Liked ? "Remove like" : "Like");
            previous.IsEnabled = media.CanPrevious;
            next.IsEnabled = media.CanNext;
            play.IsEnabled = media.HasMedia;
            play.Content = media.IsPlaying ? "\uF8AE" : "\uF5B0";
            AutomationProperties.SetName(play, media.IsPlaying ? "Pause" : "Play");

            if (!ReferenceEquals(tintedFrom, media.Art) || washLayer.Background == null)
            {
                tintedFrom = media.Art;
                Paint();
            }
            RenderTime();
        }

        void RenderTime()
        {
            var total = media.Duration;
            bool known = media.HasMedia && total > TimeSpan.Zero;
            progressTrack.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
            if (!known) return;
            var at = media.Position;
            double trackWidth = shownWidth - 2 - progressTrack.Margin.Left - progressTrack.Margin.Right;
            double width = Math.Round(Math.Max(0, Math.Min(trackWidth, trackWidth * at.TotalSeconds / total.TotalSeconds)));
            // Only touch the window when something visible changed: each change redraws it.
            if (progress.Width != width) progress.Width = width;
        }

        public static string Clock(TimeSpan t)
        {
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        void ApplyTheme()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1);
            string forced = AppData.Profile.Length > 0 ? Environment.GetEnvironmentVariable("NOWPLAYING_LIGHT") : null; // to look at both themes
            if (!string.IsNullOrEmpty(forced)) v = forced == "1" ? 1 : 0;
            bool now = !(v is int) || (int)v != 0;
            if (light == now) return;
            light = now;
            Paint();
        }

        Brush LikedBrush { get { return light != false ? LightLikedBrush : DarkLikedBrush; } }
        static Brush FrozenColor(byte a, byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze(); return brush; }
        static SolidColorBrush Solid(byte a, byte rgb) { var brush = new SolidColorBrush(Color.FromArgb(a, rgb, rgb, rgb)); brush.Freeze(); return brush; }

        static readonly Brush VolumeShade = FrozenColor(153, 0, 0, 0), PausedShade = FrozenColor(102, 0, 0, 0), CoverTrack = FrozenColor(120, 0, 0, 0), CoverFill = FrozenColor(240, 255, 255, 255);

        void Paint()
        {
            bool l = light != false;
            byte ink = l ? (byte)0 : (byte)255;
            title.Foreground = Solid(l ? (byte)222 : (byte)236, ink);
            artist.Foreground = Solid(l ? (byte)175 : (byte)195, ink);
            note.Foreground = artist.Foreground;
            previous.Foreground = next.Foreground = Solid(l ? (byte)200 : (byte)220, ink);
            like.Foreground = media.Liked ? LikedBrush : previous.Foreground;
            like.Opacity = media.Liked ? 1.0 : 0.65;
            play.Background = l ? LightPlayBg : DarkPlayBg;
            play.Foreground = title.Foreground;
            progressTrack.Background = l ? LightTrackBg : DarkTrackBg;
            progress.Background = hovered ? (l ? LightTrackFillHover : DarkTrackFillHover) : (l ? LightTrackFill : DarkTrackFill);
            if (OnlyCover && media.Art != null) { progressTrack.Background = CoverTrack; progress.Background = CoverFill; }
            pill.BorderBrush = Solid(l ? (byte)20 : (byte)30, ink);
            scrimLayer.Background = l ? LightEdgeScrim : DarkEdgeScrim;
            sheenLayer.Background = l ? LightSheen : DarkSheen;

            // Behind everything: the cover itself, blurred and softened, with a directional scrim so
            // the artwork glows warmly on the left while text and controls stay crisp on the right.
            washLayer.Background = media.Art == null
                ? (l ? LightPillFallback : DarkPillFallback)
                : new ImageBrush(Images.Wash(media.Art, l, 120, 12)) { Stretch = Stretch.Fill, Opacity = l ? 0.65 : 0.75 };
            cover.Background = media.Art == null
                ? null
                : new ImageBrush(media.Art) { Stretch = Stretch.UniformToFill };
        }

        static Button IconButton(string glyph, string name, double size, double fontSize, Action click)
        {
            var back = new FrameworkElementFactory(typeof(Border), "back");
            back.SetValue(Border.CornerRadiusProperty, new CornerRadius(size / 2));
            back.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            back.AppendChild(content);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = back };
            var over = new Trigger { Property = IsMouseOverProperty, Value = true };
            over.Setters.Add(new Setter(Border.BackgroundProperty, FrozenColor(46, 128, 128, 128), "back"));
            var down = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            down.Setters.Add(new Setter(Border.BackgroundProperty, FrozenColor(88, 128, 128, 128), "back"));
            var off = new Trigger { Property = IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(OpacityProperty, 0.35));
            template.Triggers.Add(over);
            template.Triggers.Add(down);
            template.Triggers.Add(off);

            var button = new Button
            {
                Content = glyph, Template = template, Width = size, Height = size, FontFamily = Icons, FontSize = fontSize,
                Focusable = false, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand
            };
            AutomationProperties.SetName(button, name);
            button.Click += (s, e) => click();
            return button;
        }

        static Button SoftPlayButton(double size, Action click)
        {
            var back = new FrameworkElementFactory(typeof(Border), "disc");
            back.SetValue(Border.CornerRadiusProperty, new CornerRadius(size / 2));
            back.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var hover = new FrameworkElementFactory(typeof(Border), "hover");
            hover.SetValue(Border.CornerRadiusProperty, new CornerRadius(size / 2));
            hover.SetValue(Border.BackgroundProperty, FrozenColor(30, 128, 128, 128));
            hover.SetValue(OpacityProperty, 0.0);
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var inner = new FrameworkElementFactory(typeof(Grid));
            inner.AppendChild(hover);
            inner.AppendChild(content);
            back.AppendChild(inner);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = back };
            var over = new Trigger { Property = IsMouseOverProperty, Value = true };
            over.Setters.Add(new Setter(OpacityProperty, 1.0, "hover"));
            var down = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            down.Setters.Add(new Setter(Border.BackgroundProperty, FrozenColor(64, 128, 128, 128), "hover"));
            down.Setters.Add(new Setter(OpacityProperty, 1.0, "hover"));
            var off = new Trigger { Property = IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(OpacityProperty, 0.35));
            template.Triggers.Add(over);
            template.Triggers.Add(down);
            template.Triggers.Add(off);

            var button = new Button
            {
                Content = "\uF5B0", Template = template, Width = size, Height = size, FontFamily = Icons, FontSize = 11.5,
                Focusable = false, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand
            };
            AutomationProperties.SetName(button, "Play");
            button.Click += (s, e) => click();
            return button;
        }
    }
}
