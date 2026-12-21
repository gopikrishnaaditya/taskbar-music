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
        const double WidgetWidth = 372, Gap = 8, CoverFadeWidth = 54, ProgressLeft = 58, ProgressRight = 12;
        readonly MediaSource media;
        readonly BrowserLink link;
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
            GC.Collect();
            Log.Info("Released the closed panel's memory");
        }
        bool moved;
        public IntPtr Handle { get; private set; }
        public bool IsHidden { get { return hidden; } }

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
        static readonly Brush LightPlayBg = FrozenColor(18, 0, 0, 0);
        static readonly Brush LightPlayBgHover = FrozenColor(36, 0, 0, 0);
        static readonly Brush DarkTrackBg = FrozenColor(26, 255, 255, 255);
        static readonly Brush LightTrackBg = FrozenColor(18, 0, 0, 0);
        static readonly Brush DarkTrackFill = FrozenColor(165, 255, 255, 255);
        static readonly Brush LightTrackFill = FrozenColor(125, 0, 0, 0);
        static readonly Brush DarkTrackFillHover = FrozenColor(230, 255, 255, 255);
        static readonly Brush LightTrackFillHover = FrozenColor(185, 0, 0, 0);
        static readonly Brush DarkControlsPocket = CreatePocketBrush(true);
        static readonly Brush LightControlsPocket = CreatePocketBrush(false);

        static Brush CreatePocketBrush(bool dark)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            if (dark)
            {
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 22, 20, 32), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(205, 24, 22, 34), 0.22));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(225, 24, 22, 34), 1.0));
            }
            else
            {
                g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 246, 244, 250), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(215, 246, 244, 250), 0.22));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(238, 246, 244, 250), 1.0));
            }
            g.Freeze();
            return g;
        }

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
        readonly Border cover = new Border { Width = CoverFadeWidth, Height = 38, CornerRadius = new CornerRadius(7, 0, 0, 7) };
        readonly Border noteHost = new Border { Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock note = new TextBlock { Text = "\uE8D6", FontFamily = Icons, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 44, 5) };
        readonly TextBlock title = new TextBlock { FontSize = 12.2, FontWeight = FontWeights.SemiBold, LineHeight = 14.5, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock artist = new TextBlock { FontSize = 10.8, LineHeight = 13, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Border progressTrack = new Border { Height = 1.5, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(ProgressLeft, 0, ProgressRight, 2), IsHitTestVisible = false };
        readonly Border progress = new Border { Height = 1.5, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        readonly Border controlsPocket = new Border { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch, Padding = new Thickness(28, 0, 38, 3), Margin = new Thickness(0, 0, 0, 0), Opacity = 0, IsHitTestVisible = false, CornerRadius = new CornerRadius(0, 7, 7, 0) };
        readonly Border pocketRightCap = new Border { Width = 40, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch, Opacity = 0, IsHitTestVisible = false, CornerRadius = new CornerRadius(0, 7, 7, 0) };
        readonly StackPanel secondaryControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly Border playHost = new Border { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 3) };
        readonly Button like, previous, play, next;
        bool hovered;
        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        bool? light;
        BitmapSource tintedFrom;
        double? savedX; // device pixels from the left edge of the taskbar
        bool dragging, hidden;
        int dragCursor, dragStart, currentX = int.MinValue, currentY, currentW, currentH;

        static string SettingsFile { get { return AppData.File("position.txt"); } }

        public TaskbarWidget(MediaSource media, BrowserLink link, IntPtr tray)
        {
            this.media = media;
            this.link = link;
            unusedPanel.Tick += (s, e) => ReleasePanel();
            this.tray = tray;
            Title = "Now Playing";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Width = WidgetWidth;
            Height = 48;
            Left = Top = -10000; // stay off screen until placed on the taskbar
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            UseLayoutRounding = true;

            like = IconButton("\uEB51", "Like", 26, 11.5, () => link.Command("like"));
            previous = IconButton("\uE892", "Previous", 26, 11.5, media.Previous);
            play = SoftPlayButton(28, media.Toggle);
            next = IconButton("\uE893", "Next", 26, 11.5, media.Next);
            like.Margin = previous.Margin = next.Margin = new Thickness(1, 0, 1, 0);

            RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.Linear);
            cover.OpacityMask = CoverFadeMask;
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
            controlsPocket.Child = secondaryControls;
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

            // Solid cap continues the pocket seamlessly behind Play/Pause (no vertical seam on hover).
            controlsPocket.CornerRadius = new CornerRadius(0);
            controlsPocket.Margin = new Thickness(0, 0, 40, 0);
            controlsPocket.Padding = new Thickness(28, 0, 0, 3);
            var layers = new Grid();
            layers.Children.Add(washLayer);
            layers.Children.Add(scrimLayer);
            layers.Children.Add(sheenLayer);
            layers.Children.Add(row);
            layers.Children.Add(pocketRightCap);
            layers.Children.Add(controlsPocket);
            layers.Children.Add(playHost);
            layers.Children.Add(progressTrack);
            pill.Child = layers;
            Content = pill;

            var menu = new ContextMenu();
            var reset = new MenuItem { Header = "Reset position" };
            reset.Click += (s, e) => { savedX = null; File.Delete(SettingsFile); Place(); };
            var startup = new MenuItem { Header = "Start with Windows", IsCheckable = true };
            startup.Click += (s, e) => Startup.Enabled = startup.IsChecked;
            menu.Opened += (s, e) => startup.IsChecked = Startup.Enabled;
            menu.Items.Add(startup);
            var close = new MenuItem { Header = "Close widget" };
            close.Click += (s, e) => Application.Current.Shutdown();
            menu.Items.Add(reset);
            menu.Items.Add(close);
            pill.ContextMenu = menu;

            pill.MouseEnter += (s, e) => { UpdateToolTip(); SetHovered(true); };
            pill.MouseLeave += (s, e) => SetHovered(false);
            pill.MouseLeftButtonDown += (s, e) => { dragging = true; moved = false; dragCursor = CursorX(); dragStart = currentX; pill.CaptureMouse(); };
            pill.MouseMove += (s, e) => { if (dragging && (moved || Math.Abs(CursorX() - dragCursor) > 3)) { moved = true; savedX = dragStart + CursorX() - dragCursor; Place(); } };
            pill.MouseLeftButtonUp += (s, e) => { bool click = dragging && !moved; pill.ReleaseMouseCapture(); if (click) TogglePanel(); };
            pill.LostMouseCapture += (s, e) =>
            {
                if (!dragging) return;
                dragging = false;
                if (moved) { savedX = currentX; File.WriteAllText(SettingsFile, currentX.ToString()); }
            };

            int x;
            if (File.Exists(SettingsFile) && int.TryParse(File.ReadAllText(SettingsFile), out x)) savedX = x;

            media.Changed += Render;
            ApplyTheme();
            Render();
            SystemEvents.UserPreferenceChanged += ThemeChanged;
            // Owned by the taskbar: Windows keeps us above it, and we get no taskbar icon.
            new WindowInteropHelper(this).Owner = tray;
            Show();
            Attach();
        }

        void ThemeChanged(object sender, UserPreferenceChangedEventArgs e) { if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color) ApplyTheme(); }

        public void Detach() { unusedPanel.Stop(); SystemEvents.UserPreferenceChanged -= ThemeChanged; media.Changed -= Render; if (panel != null) panel.CloseForGood(); }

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
            panel.OpenAt(bar.Left + currentX, bar.Top, scale);
        }

        void Attach()
        {
            Handle = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
            Place();
        }

        public void Tick()
        {
            string why;
            bool hide = Native.FullScreenAppOn(out why);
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

        static int CursorX() { Native.POINT p; Native.GetCursorPos(out p); return p.X; }

        void Place()
        {
            if (Handle == IntPtr.Zero) return;
            Native.RECT bar;
            if (!Native.GetWindowRect(tray, out bar)) return;
            double scale = Native.GetDpiForWindow(tray) / 96.0;
            if (scale <= 0) scale = 1;
            int width = (int)Math.Round(WidgetWidth * scale), height = bar.Bottom - bar.Top;
            int x = savedX.HasValue ? (int)savedX.Value : DefaultX(bar, (int)(Gap * scale), currentX);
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
            pill.ToolTip = tip;
        }

        static readonly Brush DarkPocketCap = FrozenColor(225, 24, 22, 34);
        static readonly Brush LightPocketCap = FrozenColor(238, 246, 244, 250);

        void SetHovered(bool on)
        {
            if (hovered == on) return;
            hovered = on;
            controlsPocket.IsHitTestVisible = on;
            bool l = light != false;
            progress.Background = on ? (l ? LightTrackFillHover : DarkTrackFillHover) : (l ? LightTrackFill : DarkTrackFill);
            play.Opacity = on ? 1.0 : (media.IsPlaying ? 0.72 : 0.92);
            if (SystemParameters.ClientAreaAnimation)
            {
                var d = TimeSpan.FromMilliseconds(on ? 150 : 180);
                controlsPocket.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(on ? 1 : 0, d));
                pocketRightCap.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(on ? 1 : 0, d));
            }
            else
            {
                controlsPocket.Opacity = on ? 1 : 0;
                pocketRightCap.Opacity = on ? 1 : 0;
            }
        }

        void Render()
        {
            title.Text = media.HasMedia ? media.Title : "Nothing playing";
            artist.Text = media.Artist;
            artist.Visibility = media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateToolTip();

            bool hasArt = media.Art != null;
            cover.Visibility = hasArt ? Visibility.Visible : Visibility.Collapsed;
            noteHost.Visibility = hasArt ? Visibility.Collapsed : Visibility.Visible;
            words.Margin = hasArt ? new Thickness(4, 0, 44, 5) : new Thickness(2, 0, 44, 5);
            double progLeft = hasArt ? ProgressLeft : 40;
            progressTrack.Margin = new Thickness(progLeft, 0, ProgressRight, 2);

            like.Visibility = media.CanLike ? Visibility.Visible : Visibility.Collapsed;
            like.Content = media.Liked ? "\uEB52" : "\uEB51";
            like.Foreground = media.Liked ? LikedBrush : title.Foreground;
            like.Opacity = media.Liked ? 1.0 : 0.65;
            AutomationProperties.SetName(like, media.Liked ? "Remove like" : "Like");
            previous.IsEnabled = media.CanPrevious;
            next.IsEnabled = media.CanNext;
            play.IsEnabled = media.HasMedia;
            play.Content = media.IsPlaying ? "\uF8AE" : "\uF5B0";
            play.Opacity = hovered ? 1.0 : (media.IsPlaying ? 0.72 : 0.92);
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
            double trackWidth = WidgetWidth - 2 - progressTrack.Margin.Left - progressTrack.Margin.Right;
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
            bool now = !(v is int) || (int)v != 0;
            if (light == now) return;
            light = now;
            Paint();
        }

        Brush LikedBrush { get { return light != false ? LightLikedBrush : DarkLikedBrush; } }
        static Brush FrozenColor(byte a, byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze(); return brush; }
        static SolidColorBrush Solid(byte a, byte rgb) { var brush = new SolidColorBrush(Color.FromArgb(a, rgb, rgb, rgb)); brush.Freeze(); return brush; }

        void Paint()
        {
            bool l = light != false;
            byte ink = l ? (byte)0 : (byte)255;
            title.Foreground = Solid(l ? (byte)222 : (byte)236, ink);
            artist.Foreground = Solid(l ? (byte)150 : (byte)180, ink);
            note.Foreground = artist.Foreground;
            previous.Foreground = next.Foreground = Solid(l ? (byte)200 : (byte)220, ink);
            like.Foreground = media.Liked ? LikedBrush : previous.Foreground;
            like.Opacity = media.Liked ? 1.0 : 0.65;
            play.Background = l ? LightPlayBg : DarkPlayBg;
            play.Foreground = title.Foreground;
            progressTrack.Background = l ? LightTrackBg : DarkTrackBg;
            progress.Background = hovered ? (l ? LightTrackFillHover : DarkTrackFillHover) : (l ? LightTrackFill : DarkTrackFill);
            controlsPocket.Background = l ? LightControlsPocket : DarkControlsPocket;
            pocketRightCap.Background = l ? LightPocketCap : DarkPocketCap;
            pill.BorderBrush = Solid(l ? (byte)20 : (byte)30, ink);
            scrimLayer.Background = l ? LightEdgeScrim : DarkEdgeScrim;
            sheenLayer.Background = l ? LightSheen : DarkSheen;

            // Behind everything: the cover itself, blurred and softened, with a directional scrim so
            // the artwork glows warmly on the left while text and controls stay crisp on the right.
            washLayer.Background = media.Art == null
                ? (l ? LightPillFallback : DarkPillFallback)
                : new ImageBrush(Images.Wash(media.Art, l, 120, 12)) { Stretch = Stretch.Fill, Opacity = l ? 0.94 : 0.96 };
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
