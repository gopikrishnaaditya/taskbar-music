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
        const double WidgetWidth = 400, Gap = 8;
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

        readonly Border pill = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Height = 40, VerticalAlignment = VerticalAlignment.Center };
        // The cover fills the widget's left edge, top to bottom.
        readonly Border cover = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(5, 0, 0, 5), Margin = new Thickness(0, 0, 10, 0) };
        readonly TextBlock note = new TextBlock { Text = "", FontFamily = Icons, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock title = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock artist = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock time = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0) };
        readonly Border progress = new Border { Height = 2, CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 4, 0) };
        readonly Button like, previous, play, next;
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

            like = IconButton("", "Like", 28, () => link.Command("like"));
            previous = IconButton("", "Previous", 28, media.Previous);
            play = IconButton("", "Play", 30, media.Toggle);
            next = IconButton("", "Next", 28, media.Next);

            cover.Child = note;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(title);
            words.Children.Add(artist);

            var row = new Grid();
            UIElement[] cells = { cover, words, like, previous, play, next, time };
            for (int i = 0; i < cells.Length; i++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 1 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                Grid.SetColumn(cells[i], i);
                row.Children.Add(cells[i]);
            }
            var layers = new Grid();
            layers.Children.Add(row);
            layers.Children.Add(progress);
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

        public void Detach() { SystemEvents.UserPreferenceChanged -= ThemeChanged; media.Changed -= Render; if (panel != null) panel.CloseForGood(); }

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
        // Looking through every running program is the costliest thing the widget does,
        // so the answer is reused for a few seconds.
        static int cachedX = int.MinValue;
        static DateTime cachedAt;

        static int DefaultX(Native.RECT bar, int gap, int last)
        {
            if (cachedX != int.MinValue && DateTime.UtcNow - cachedAt < TimeSpan.FromSeconds(5)) return cachedX;
            cachedAt = DateTime.UtcNow;
            return cachedX = FindDefaultX(bar, gap, last);
        }

        static int FindDefaultX(Native.RECT bar, int gap, int last)
        {
            int x = gap;
            var ids = new HashSet<uint>();
            foreach (var p in Process.GetProcessesByName("TaskbarPlayer")) using (p) ids.Add((uint)p.Id);
            if (ids.Count == 0) return x;
            Native.EnumWindows((h, l) =>
            {
                uint pid; Native.RECT r;
                Native.GetWindowThreadProcessId(h, out pid);
                if (ids.Contains(pid) && Native.IsWindowVisible(h) && Native.GetWindowRect(h, out r)
                    && r.Right > r.Left && r.Bottom > bar.Top && r.Top < bar.Bottom && r.Left < (bar.Left + bar.Right) / 2)
                    x = Math.Max(x, r.Right - bar.Left + gap);
                return true;
            }, IntPtr.Zero);
            // Running but hidden for a moment (e.g. leaving full screen): stay where we were.
            return x == gap && last != int.MinValue ? last : x;
        }

        void Render()
        {
            title.Text = media.HasMedia ? media.Title : "Nothing playing";
            artist.Text = media.Artist;
            artist.Visibility = media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            pill.ToolTip = panel != null && panel.IsVisible ? null : media.HasMedia ? (media.Artist.Length > 0 ? media.Title + "\n" + media.Artist : media.Title) : null;

            like.Visibility = media.CanLike ? Visibility.Visible : Visibility.Collapsed;
            like.Content = media.Liked ? "" : "";
            like.Foreground = media.Liked ? LikedBrush : title.Foreground;
            AutomationProperties.SetName(like, media.Liked ? "Remove like" : "Like");
            previous.IsEnabled = media.CanPrevious;
            next.IsEnabled = media.CanNext;
            play.IsEnabled = media.HasMedia;
            play.Content = media.IsPlaying ? "" : "";
            AutomationProperties.SetName(play, media.IsPlaying ? "Pause" : "Play");

            note.Visibility = media.Art == null ? Visibility.Visible : Visibility.Collapsed;
            if (!ReferenceEquals(tintedFrom, media.Art) || cover.Background == null)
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
            time.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
            progress.Visibility = time.Visibility;
            if (!known) return;
            var at = media.Position;
            // Only touch the window when something visible changed: each change redraws it.
            string text = Clock(at) + " / " + Clock(total);
            if (time.Text != text) time.Text = text;
            double width = Math.Round(Math.Max(0, (WidgetWidth - 10) * at.TotalSeconds / total.TotalSeconds));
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

        Brush LikedBrush { get { return new SolidColorBrush(light != false ? Color.FromRgb(196, 30, 58) : Color.FromRgb(255, 110, 130)); } }
        static SolidColorBrush Solid(byte a, byte rgb) { return new SolidColorBrush(Color.FromArgb(a, rgb, rgb, rgb)); }

        void Paint()
        {
            bool l = light != false;
            byte ink = l ? (byte)0 : (byte)255;
            title.Foreground = Solid(228, ink);
            artist.Foreground = time.Foreground = Solid(l ? (byte)165 : (byte)190, ink);
            note.Foreground = artist.Foreground;
            previous.Foreground = play.Foreground = next.Foreground = title.Foreground;
            like.Foreground = media.Liked ? LikedBrush : title.Foreground;
            progress.Background = Solid(150, ink);
            pill.BorderBrush = Solid(l ? (byte)18 : (byte)24, ink);

            // Behind everything: the cover itself, blurred and softened so the text stays readable.
            pill.Background = media.Art == null
                ? (Brush)new SolidColorBrush(l ? Color.FromArgb(130, 255, 255, 255) : Color.FromArgb(28, 255, 255, 255))
                : new ImageBrush(Images.Wash(media.Art, l, 120, 12)) { Stretch = Stretch.Fill, Opacity = 0.92 };
            cover.Background = media.Art == null
                ? (Brush)Solid(22, ink)
                : new ImageBrush(media.Art) { Stretch = Stretch.UniformToFill };
        }

        static Button IconButton(string glyph, string name, double size, Action click)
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
            over.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(45, 128, 128, 128)), "back"));
            var down = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            down.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(90, 128, 128, 128)), "back"));
            var off = new Trigger { Property = IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(OpacityProperty, 0.35));
            template.Triggers.Add(over);
            template.Triggers.Add(down);
            template.Triggers.Add(off);

            var button = new Button
            {
                Content = glyph, Template = template, Width = size, Height = size, FontFamily = Icons, FontSize = 13,
                Focusable = false, VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, name);
            button.Click += (s, e) => click();
            return button;
        }
    }
}
