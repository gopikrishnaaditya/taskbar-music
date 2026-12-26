using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TaskbarMusic
{
    partial class MusicPanel : Window
    {
        const double PanelWidth = 400, PanelHeight = 680, Gap = 12;
        double panelHeight = PanelHeight; // less on a small screen
        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        const double Edge = 16; // where text and covers start, on every page; rows reach 6 further for their hover
        readonly MediaSource media;
        readonly PlayerLink link;
        readonly Brush ink, soft, faint, bone, hover, stroke, control, accent, onAccent;

        readonly Dictionary<string, Button> tabs = new Dictionary<string, Button>();
        readonly StackPanel body = new StackPanel { Margin = new Thickness(Edge - 6, 4, Edge - 6, 12) };
        readonly ScrollViewer scroll;
        readonly TextBox query = new TextBox();
        readonly Border searchBox;
        readonly Stack<Action> back = new Stack<Action>();
        readonly Action<Button> flat;
        Style focusRing;
        readonly ControlTemplate flatTemplate, roundTemplate, plainTemplate, accentTemplate;
        readonly Dictionary<string, Border> tabMarks = new Dictionary<string, Border>();
        // Album art first: the playing cover, blurred, fills the panel. The big player scrolls
        // natively with the page (zero layout resize or scroll-offset clamping); the compact player,
        // tabs and search bar pin cleanly at the top using GPU-only TranslateTransform + Opacity.
        readonly PanelColors colors;
        readonly PlayerView bigPlayer, smallPlayer;
        readonly Grid backdrop = new Grid();
        readonly Border stickyBackdrop = new Border { VerticalAlignment = VerticalAlignment.Top, Opacity = 0, IsHitTestVisible = false };
        readonly Border bigHost = new Border();
        readonly Border smallHost = new Border { VerticalAlignment = VerticalAlignment.Top, Opacity = 0, IsHitTestVisible = false };
        readonly Border stickySpacer = new Border();
        readonly StackPanel headerHost = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        readonly Grid stickyWash = new Grid();
        readonly TranslateTransform headerSlide = new TranslateTransform();
        readonly List<ScaleTransform> activeBars = new List<ScaleTransform>();
        readonly TextBlock searchHint;
        readonly Button searchClear;
        UIElement skeletonElement;
        double bigHeight, smallHeight, headerHeight;
        bool hasBig = true;
        bool compactMode, forceCompactTab, programmaticScroll;
        BitmapSource backdropArt;
        bool backdropShown;
        readonly TranslateTransform slide = new TranslateTransform();
        DateTime loadedAt;

        // Smooth wheel-scroll state (active only while scrolling, zero idle CPU).
        bool smoothScrolling;
        double scrollTarget;
        TimeSpan lastRenderTime;
        double Travel { get { return Math.Max(0, bigHeight - smallHeight); } }
        bool EffectiveCompact { get { return !hasBig || compactMode || forceCompactTab; } }

        Action current;      // redraws the page on screen
        string currentTab;
        int loadId;
        string pageSong; // the song the Queue or Lyrics page was drawn for

        public bool Light { get; private set; }

        public MusicPanel(MediaSource media, PlayerLink link, bool light)
        {
            this.media = media;
            this.link = link;
            Light = light;
            // Windows 11's own colour values (WinUI "Fluent" theme resources).
            byte i = light ? (byte)0 : (byte)255;
            ink = Frozen(light ? (byte)228 : (byte)255, i);
            soft = Frozen(light ? (byte)185 : (byte)215, i); // stronger than usual: it sits on the cover
            faint = Frozen(light ? (byte)15 : (byte)21, i);
            bone = Frozen(light ? (byte)26 : (byte)21, i);
            hover = Frozen(light ? (byte)9 : (byte)15, i);
            stroke = Frozen(light ? (byte)15 : (byte)18, i);
            control = Frozen(light ? (byte)179 : (byte)15, 255);
            var accentBrush = new SolidColorBrush(SystemAccent(light));
            accentBrush.Freeze();
            accent = accentBrush;
            onAccent = light ? Brushes.White : Brushes.Black;

            Title = "Taskbar Music panel";
            Background = Brushes.Transparent;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false });
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = PanelWidth;
            Height = panelHeight;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            Foreground = ink;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(ScrollStyle));

            flatTemplate = FlatTemplate(6, i);
            roundTemplate = FlatTemplate(20, (byte)(light ? 255 : 0), false, true);
            plainTemplate = FlatTemplate(4, i, true);
            accentTemplate = FlatTemplate(4, (byte)(light ? 255 : 0));
            flat = b => { b.Template = flatTemplate; b.Background = Brushes.Transparent; b.Foreground = ink; b.Cursor = Cursors.Hand; b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.FocusVisualStyle = focusRing; };
            focusRing = FocusRing(ink);

            // Tabs start at the same edge as everything below them.
            var header = musicTabs;
            AddTab(header, "Home", () => ShowRequest("Home", "home", null));
            AddTab(header, "Playlists", () => ShowRequest("Playlists", "playlists", null));
            AddTab(header, "Search", ShowSearch);
            AddTab(header, "Queue", () => { pageSong = media.Id; ShowRequest("Queue", "queue", null); });
            AddTab(header, "Lyrics", () =>
            {
                pageSong = media.Id;
                if (media.HasMedia && !media.FromPlayer) { loadId++; current = () => Open("Lyrics"); Message("Lyrics are for songs played in this widget. This one is playing " + media.Where + "."); }
                else ShowRequest("Lyrics", "lyrics", null);
            });
            lineTimer.Tick += (s, e) => SyncLyrics();

            tabActions["Source"] = ShowSource;
            tabActions["Settings"] = ShowSettings;
            settingsButton = IconButton("\uE713", "Settings", 14, () => { if (currentTab == "Settings") Open(HomeTab); else Open("Settings"); });
            settingsButton.ToolTip = "Settings";
            settingsButton.Foreground = soft;
            settingsButton.Width = settingsButton.Height = 34;
            lettersButton = IconButton("\uE8C1", "Show in English letters", 15, () => { Settings.UseEnglishLyrics(!Settings.EnglishLyrics); WriteLyrics(); });
            lettersButton.Width = lettersButton.Height = 34;
            lettersButton.Visibility = Visibility.Collapsed;
            var headerCell = new Grid();
            headerCell.Children.Add(musicTabs);
            headerCell.Children.Add(sourceName);
            var headerRow = Columns(new UIElement[] { headerCell, lettersButton, settingsButton }, 0);
            headerRow.Margin = new Thickness(Edge - 10, 2, Edge - 10, 6);

            query.BorderThickness = new Thickness(0);
            query.Background = Brushes.Transparent;
            query.Foreground = query.CaretBrush = ink;
            query.VerticalContentAlignment = VerticalAlignment.Center;
            query.FontSize = 13.5;
            AutomationProperties.SetName(query, "Search YouTube Music");
            query.KeyDown += (s, e) => { if (e.Key == Key.Enter) RunSearch(query.Text.Trim()); };

            searchHint = new TextBlock
            {
                Text = "Search songs, albums, artists\u2026",
                Foreground = soft,
                Opacity = 0.75,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Margin = new Thickness(2, 0, 0, 0)
            };
            searchClear = IconButton("\uE711", "Clear search", 10, () => { query.Text = ""; query.Focus(); });
            searchClear.Width = searchClear.Height = 24;
            searchClear.Foreground = soft;
            searchClear.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(searchClear, Dock.Right);

            Action syncSearchUi = () =>
            {
                bool empty = query.Text.Length == 0;
                searchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
                searchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            };
            query.TextChanged += (s, e) => syncSearchUi();

            var inputLayer = new Grid();
            inputLayer.Children.Add(searchHint);
            inputLayer.Children.Add(query);

            var glass = Glyph("\uE721", 13, soft);
            glass.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(glass, Dock.Left);
            var searchRow = new DockPanel();
            searchRow.Children.Add(glass);
            searchRow.Children.Add(searchClear);
            searchRow.Children.Add(inputLayer);
            searchBox = new Border { Background = control, BorderBrush = stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Height = 36, Padding = new Thickness(11, 0, 6, 0), Margin = new Thickness(Edge, 2, Edge, 8), Child = searchRow, Visibility = Visibility.Collapsed };
            // Windows text boxes get an accent line underneath while you type.
            query.GotKeyboardFocus += (s, e) => { searchBox.BorderBrush = accent; searchBox.BorderThickness = new Thickness(1, 1, 1, 2); };
            query.LostKeyboardFocus += (s, e) => { searchBox.BorderBrush = stroke; searchBox.BorderThickness = new Thickness(1); };

            colors = new PanelColors { Ink = ink, Soft = soft, Faint = Frozen(light ? (byte)38 : (byte)52, i), Light = light };
            var solidRound = FlatTemplate(26, (byte)(255 - i), false, true);
            bigPlayer = new PlayerView(true, media, colors, IconButton, solidRound, null, ShowSources);
            smallPlayer = new PlayerView(false, media, colors, IconButton, solidRound, ExpandPlayer);
            bigHost.Child = bigPlayer.Root;
            smallHost.Child = smallPlayer.Root;

            headerHost.RenderTransform = headerSlide;
            headerHost.Children.Add(headerRow);
            headerHost.Children.Add(searchBox);

            bigHeight = Measure(bigPlayer.Root);
            smallHeight = Measure(smallPlayer.Root);
            headerHeight = Measure(headerHost);
            stickySpacer.Height = headerHeight;

            var scrollContent = new StackPanel();
            scrollContent.Children.Add(bigHost);
            scrollContent.Children.Add(stickySpacer);
            scrollContent.Children.Add(body);
            scroll = new ScrollViewer { Content = scrollContent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Template = (ControlTemplate)Resources["ScrollOver"] };

            // Clicking something half off-screen shouldn't jolt the page;
            // keyboard users still get scrolled to what they move to.
            body.RequestBringIntoView += (s, e) => { if (Mouse.LeftButton == MouseButtonState.Pressed || !body.IsKeyboardFocusWithin) e.Handled = true; };

            // Smooth wheel scrolling (discrete notches ease smoothly; precision touchpads stay 1:1).
            scroll.PreviewMouseWheel += (s, e) =>
            {
                if (e.Delta == 0 || Keyboard.Modifiers == ModifierKeys.Shift) return;
                e.Handled = true;
                ScrollVerticalBy(e.Delta);
                Reading();
            };
            scroll.AddHandler(System.Windows.Controls.Primitives.Thumb.DragDeltaEvent, new System.Windows.Controls.Primitives.DragDeltaEventHandler((s, e) => Reading()));
            scroll.ScrollChanged += (s, e) =>
            {
                if (!smoothScrolling && Math.Abs(e.VerticalChange) > 0) scrollTarget = scroll.VerticalOffset;
                if (!programmaticScroll && hasBig && Math.Abs(e.VerticalChange) > 0)
                {
                    if (scroll.VerticalOffset >= Travel - 8) compactMode = true;
                    else if (scroll.VerticalOffset < Travel - 24)
                    {
                        compactMode = false;
                        forceCompactTab = false;
                        if (!smoothScrolling) body.MinHeight = 0;
                    }
                }
                UpdateStickyHeader();
            };

            // Opaque, so scrolled pages never show through behind the compact player or tabs, and
            // coloured like the page itself, so there is no seam.
            stickyBackdrop.Background = new SolidColorBrush(light ? Color.FromRgb(243, 243, 243) : Color.FromRgb(32, 32, 32));
            stickyBackdrop.Background.Freeze();
            stickyBackdrop.BorderThickness = new Thickness(0, 0, 0, 1);
            stickyBackdrop.BorderBrush = stroke;
            stickyBackdrop.Child = stickyWash;

            var stickyChrome = new Grid { VerticalAlignment = VerticalAlignment.Top };
            stickyChrome.Children.Add(stickyBackdrop);
            stickyChrome.Children.Add(smallHost);
            stickyChrome.Children.Add(headerHost);

            var root = new Grid { RenderTransform = slide };
            root.Children.Add(backdrop);
            root.Children.Add(scroll);
            root.Children.Add(stickyChrome);
            Content = root;
            UpdateStickyHeader();

            Deactivated += (s, e) => { if (AppData.Profile.Length > 0) return; Log.Info("Panel closed: another window became active"); Hide(); };
            PreviewKeyDown += (s, e) => Shortcuts(e);
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Space && media.HasMedia && !query.IsKeyboardFocused) { e.Handled = true; media.Toggle(); }
                if (e.Key == Key.Escape) Hide();
                if (e.Key == Key.Back && !query.IsKeyboardFocused) GoBack();
            };
            Closing += (s, e) => { if (!closingForGood) { e.Cancel = true; Hide(); } };

            var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            tick.Tick += (s, e) => { (IsCompactView ? smallPlayer : bigPlayer).RenderTime(); };
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible)
                {
                    tick.Start();
                    UpdateBarAnimations();
                    media.ReadVolume();
                    SyncLyrics();
                    Breathe();
                }
                else
                {
                    lineTimer.Stop();
                    if (repaint != null) repaint.Stop();
                    StopRecording();
                    tick.Stop();
                    StopSmoothScroll();
                    StopAnimations();
                }
            };
            Action changed = () => { if (IsVisible) RenderPlayer(); };
            media.Changed += changed;
            link.Changed += LinkChanged;
            Action settings = () => { if (currentTab == "Settings" && IsVisible) ShowSettings(); };
            Settings.Changed += settings;
            Closed += (s, e) => { if (repaint != null) repaint.Stop(); tick.Stop(); lineTimer.Stop(); StopSmoothScroll(); StopAnimations(); media.Changed -= changed; link.Changed -= LinkChanged; Settings.Changed -= settings; };
        }

        bool closingForGood;
        public void CloseForGood() { closingForGood = true; Close(); }

        void LinkChanged() { SyncTabs(); if (current != null && (IsVisible || currentTab != "Settings")) current(); }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            // By handle: the window is created before it has any content, so FromVisual finds nothing yet.
            var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            if (!Native.UseMica(source.Handle, !Light))
                Background = new SolidColorBrush(Light ? Color.FromRgb(243, 243, 243) : Color.FromRgb(32, 32, 32)); // older Windows
        }

        // The accent shade Windows itself uses for controls in this theme.
        static Color SystemAccent(bool light)
        {
            var shades = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) as byte[];
            int at = light ? 16 : 4;
            if (shades == null || shades.Length < 20) return light ? Color.FromRgb(0, 95, 184) : Color.FromRgb(96, 205, 255);
            return Color.FromRgb(shades[at], shades[at + 1], shades[at + 2]);
        }

        public void Redraw()
        {
            InvalidateVisual();
            UpdateLayout();
        }

        // Everything here is in device pixels: directly above the widget, on the widget's own screen.
        public void OpenAt(int left, int bottom, double scale, Native.RECT screen)
        {
            var handle = new WindowInteropHelper(this).EnsureHandle();
            int gap = (int)(Gap * scale), width = (int)Math.Round(PanelWidth * scale);
            bottom = Math.Min(bottom, screen.Bottom);
            int height = Math.Min((int)Math.Round(PanelHeight * scale), bottom - screen.Top - 2 * gap);
            if (panelHeight != height / scale) stickyBackdrop.Height = 0; // its picture is cut to fit the panel
            panelHeight = height / scale;
            int x = Math.Max(screen.Left + gap, Math.Min(left, screen.Right - width - gap)), y = bottom - height - gap;
            if (AppData.Profile.Length > 0) x = -5000; // a test copy stays out of the way
            // Twice, because Windows resizes the window when it arrives on a screen with another scale.
            for (int n = 0; n < 2; n++) Native.SetWindowPos(handle, IntPtr.Zero, x, y, width, height, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
            // Fresh open starts expanded (unless the user left Search open).
            if (!IsVisible)
            {
                compactMode = false;
                forceCompactTab = currentTab == "Search" || currentTab == "Lyrics";
                SyncSpacer();
            }
            if (!IsVisible && currentTab == "Settings") currentTab = null;
            // Populate player, tab selection, and initial page BEFORE Show() so Frame 1 is never empty
            // or showing uninitialized defaults (all 5 tab bars / blank cover shadow).
            RenderPlayer();
            bool stale = shownPage == null || DateTime.Now - loadedAt > TimeSpan.FromMinutes(10);
            if (currentTab == null) Open(HomeTab);
            else if (back.Count == 0 && (currentTab == "Queue" || currentTab != "Search" && stale)) Open(currentTab);
            else if (!IsVisible) ApplyScrollMode();
            UpdateStickyHeader();

            if (AppData.Profile.Length > 0) ShowActivated = false;
            Show();
            RepaintSoon();
            bool front = AppData.Profile.Length > 0 || Activate();
            Log.Info("Panel opened" + (front ? "" : " (Windows kept another window in front)"));
            if (SystemParameters.ClientAreaAnimation)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(36, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            }
            // Commit a clean layout pass after Show so Mica never shows an empty frame until scroll.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateStickyHeader();
                InvalidateVisual();
            }), DispatcherPriority.Render);
        }

        // Now and then Windows drops the first picture of a window that just opened, and WPF, which only redraws
        // what changes, would leave the panel blank until you touch it. So it is drawn once more in full.
        DispatcherTimer repaint;
        void RepaintSoon()
        {
            if (repaint != null) repaint.Stop();
            int left = 2;
            var again = repaint = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            again.Tick += (s, e) =>
            {
                var source = PresentationSource.FromVisual(this) as HwndSource;
                if (source != null)
                {
                    // Any change to the background marks the whole window for redrawing.
                    source.CompositionTarget.BackgroundColor = left == 2 ? Color.FromArgb(0, 1, 1, 1) : Colors.Transparent;
                    Native.RedrawWindow(source.Handle, IntPtr.Zero, IntPtr.Zero, 1);
                }
                if (--left == 0) again.Stop();
                else again.Interval = TimeSpan.FromMilliseconds(380);
            };
            again.Start();
        }

        // ---- Pages ---------------------------------------------------------------------------------

        readonly Dictionary<string, Action> tabActions = new Dictionary<string, Action>();
        readonly Dictionary<string, TextBlock> tabLabels = new Dictionary<string, TextBlock>();

        void AddTab(Panel header, string name, Action open)
        {
            var mark = new Border { Width = 18, Height = 3, CornerRadius = new CornerRadius(1.5), Background = accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Hidden };
            var label = new TextBlock { Text = name, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var face = new Grid { Height = 36 };
            face.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Visibility = Visibility.Hidden }); // keeps the others still when this one turns bold
            face.Children.Add(label);
            face.Children.Add(mark);
            var b = new Button { Content = face, Padding = new Thickness(10, 0, 10, 0) };
            flat(b);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(b, name);
            tabLabels[name] = label;
            tabMarks[name] = mark;
            b.Click += (s, e) => Open(name);
            tabs[name] = b;
            tabActions[name] = open;
            header.Children.Add(b);
        }

        void Open(string tab)
        {
            loadId++; // the page you are leaving may still be loading
            currentTab = tab;
            forceCompactTab = tab == "Search" || tab == "Settings" || tab == "Lyrics";
            back.Clear();
            settingsButton.Foreground = tab == "Settings" ? ink : soft;
            settingsButton.Background = tab == "Settings" ? hover : Brushes.Transparent;
            foreach (var t in tabs)
            {
                bool active = t.Key == tab;
                t.Value.Foreground = active ? ink : soft;
                tabLabels[t.Key].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                tabMarks[t.Key].Visibility = active ? Visibility.Visible : Visibility.Hidden;
            }
            searchBox.Visibility = tab == "Search" ? Visibility.Visible : Visibility.Collapsed;
            headerHeight = Measure(headerHost);
            SyncSpacer();
            ApplyScrollMode();
            tabActions[tab]();
        }

        void ShowSearch()
        {
            loadId++;
            current = ShowSearch;
            query.Focus();
            query.SelectAll();
            if (query.Text.Trim().Length > 0) RunSearch(query.Text.Trim());
            else Message("Search for songs, albums, artists or playlists.");
        }

        void RunSearch(string words)
        {
            if (words.Length == 0) return;
            back.Clear();
            ShowRequest("Search", "search", new Dictionary<string, object> { { "query", words } });
        }

        void Browse(Dictionary<string, object> item)
        {
            if (current != null) back.Push(current);
            opened = item;
            ShowRequest(Json.Text(item, "title"), "browse", new Dictionary<string, object> { { "browseId", Json.Text(item, "browseId") }, { "title", Json.Text(item, "title") } });
        }

        Dictionary<string, object> opened; // the playlist, album or artist being browsed

        void GoBack() { if (back.Count > 0) back.Pop()(); }

        async void ShowRequest(string heading, string name, Dictionary<string, object> args)
        {
            var item = opened; // Back must bring back this page's own cover too
            current = () => { opened = item; ShowRequest(heading, name, args); };
            int id = ++loadId;
            var player = link.Player;
            if (player == null)
            {
                Message("Your mixes, playlists, search and lyrics can play right here in the widget.", "Use YouTube Music here", () => Settings.UsePlayer(true));
                return;
            }
            string song = media.Id, key = PageCache.Key(name, args, song);
            var kept = PageCache.Get(key, player);
            if (kept != null)
            {
                ShowData(kept.Data, name);
                loadedAt = kept.At.ToLocalTime();
                if (kept.Fresh && !Json.Flag(kept.Data, "stale")) { if (name == "home") Warm(); return; }
            }
            // Refreshing a page that is already on screen should not flash.
            bool empty = kept == null && (shownPage != name || shownAccount != player.Account || name == "browse" || name == "search");
            bool showedPartial = false, finished = false, sawVisible = IsVisible;
            HashSet<string> shownKeys = null;
            string partialText = null;
            DependencyPropertyChangedEventHandler onVisible = (s, e) => { if ((bool)e.NewValue) sawVisible = true; };
            if (name == "home" && kept == null) IsVisibleChanged += onVisible;
            Action<Dictionary<string, object>> onPart = null;
            if (name == "home" && kept == null)
            {
                onPart = part =>
                {
                    if (finished || showedPartial || id != loadId || link.Player != player) return;
                    if (Json.Text(part, "account") != player.Account) return;
                    if (sawVisible && !IsVisible) return;
                    var secs = Json.List(part, "sections").ToList();
                    if (secs.Count == 0) return;
                    ShowData(part, name);
                    showedPartial = true;
                    shownKeys = new HashSet<string>(secs.Select(s => Json.Write(s)));
                    partialText = Json.Write(part);
                };
            }
            try
            {
                var asked = link.Request(name, args, onPart);
                // An answer that is nearly there needs no placeholder.
                if (empty && player.Ready) await Task.WhenAny(asked, Task.Delay(90));
                if (empty && id == loadId && !asked.IsCompleted && !showedPartial) Skeleton(name);
                var data = await asked;
                finished = true;
                var lists = Json.Object(data, "playlists"); // Home brings them along
                data.Remove("playlists");
                if (lists != null)
                {
                    lists["account"] = Json.Text(data, "account");
                    PageCache.Put("playlists", lists, link.Player);
                }
                bool onlyFirst = Json.Flag(data, "partial");
                bool staleSave = Json.Flag(data, "stale");
                bool noSave = onlyFirst || staleSave && kept != null;
                // The player may have moved on to another song meanwhile.
                bool changed = noSave || PageCache.Put(name == "lyrics" ? PageCache.Key(name, args, Json.Text(data, "id")) : key, data, link.Player);
                if (id != loadId) return;
                // Never swap what you are pointing at or have scrolled to; the new version is there next time.
                bool inUse = (kept != null || showedPartial) && (body.IsMouseOver || body.IsKeyboardFocusWithin || smoothScrolling || scroll.VerticalOffset > (EffectiveCompact && hasBig ? Travel : 0) + 4);
                if (showedPartial && inUse)
                {
                    var missing = Json.List(data, "sections").Where(s => !shownKeys.Contains(Json.Write(s))).ToList();
                    if (missing.Count > 0)
                    {
                        AddSections(missing, name);
                        var updateBar = Dispatcher.BeginInvoke(new Action(UpdateStickyHeader), DispatcherPriority.Loaded);
                        if (updateBar != null) { }
                    }
                    if (!onlyFirst && !staleSave && !changed) loadedAt = DateTime.Now;
                }
                else if (onlyFirst || staleSave)
                {
                    if (kept == null && (!showedPartial || Json.List(data, "sections").Count() > shownKeys.Count)) ShowData(data, name);
                }
                else
                {
                    bool samePartial = showedPartial && Json.Write(data) == partialText;
                    if (kept == null && !showedPartial || changed && !inUse && !samePartial) ShowData(data, name);
                    if (kept == null && !showedPartial || !inUse || !changed || samePartial) loadedAt = DateTime.Now;
                }
                if (name == "home" && !onlyFirst && !staleSave) Warm();
            }
            catch (Exception ex)
            {
                finished = true;
                if (id == loadId && kept == null && !showedPartial) Failed(ex, "Try again");
                else if (kept != null || showedPartial) Log.Info("Still showing the last " + name + ": " + ex.Message);
            }
            finally
            {
                if (name == "home" && kept == null) IsVisibleChanged -= onVisible;
            }
        }

        void Failed(Exception ex, string button)
        {
            if (link.Player != null && ex.Message.StartsWith("Sign in")) Message("Sign in to YouTube Music to see your playlists.", "Sign in", link.Player.SignIn);
            else if (link.Player != null && ex is TimeoutException) Message(ex.Message + " Open the player to see what it needs, or start it again.", "Open the player", link.Player.Open, "Start again", () => { link.Player.Restart(); if (current != null) current(); });
            else Message(ex.Message, button, () => { if (current != null) current(); });
        }

        void ShowData(Dictionary<string, object> data, string name)
        {
            bool waited = skeletonElement != null;
            shownAccount = Json.Text(data, "account");
            if (name == "lyrics") ShowLyrics(data);
            else ShowPage(data, name);
            if (waited && IsVisible && SystemParameters.ClientAreaAnimation)
                body.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
        }

        // Gets the player going and your playlists ready while you look at Home, so both are there when you want them.
        async void Warm()
        {
            var player = link.Player;
            try
            {
                await player.WhenReady();
                var lists = PageCache.Get("playlists", player);
                if (link.Player != player || !player.SignedIn || lists != null && lists.Fresh) return;
                var data = await link.Request("playlists");
                PageCache.Put("playlists", data, link.Player);
            }
            catch (Exception ex) { Log.Info("Could not prepare the playlists: " + ex.Message); }
        }

        string shownPage, shownAccount;

        void Clear(string page)
        {
            StopRecording(); // or every key you type on another page would be taken for the shortcut
            StopAnimations();
            ForgetLines();
            activeBars.Clear();
            skeletonElement = null;
            body.Children.Clear();
            if (page != shownPage || page != "queue")
            {
                ApplyScrollMode();
            }
            shownPage = page;
            Dispatcher.BeginInvoke(new Action(UpdateStickyHeader), DispatcherPriority.Loaded); // once the new page is laid out
        }

        void ApplyScrollMode()
        {
            StopSmoothScroll();
            bool wantCompact = EffectiveCompact;
            body.MinHeight = wantCompact && hasBig ? Math.Max(0, panelHeight - smallHeight - headerHeight) : 0;
            double target = wantCompact && hasBig ? Travel : 0;
            programmaticScroll = true;
            try
            {
                scrollTarget = target;
                scroll.UpdateLayout();
                scroll.ScrollToVerticalOffset(target);
            }
            finally { programmaticScroll = false; }
            UpdateStickyHeader();
        }

        void ExpandPlayer()
        {
            if (!hasBig) return;
            compactMode = false;
            forceCompactTab = false;
            ScrollVerticalTo(0, true);
        }

        void Message(string text, string button = null, Action action = null, string other = null, Action otherAction = null)
        {
            Clear(null);
            if (back.Count > 0) body.Children.Add(BackButton());
            var glyph = Glyph(currentTab == "Search" ? "\uE721" : currentTab == "Playlists" || currentTab == "Queue" ? "\uE8FD" : "\uE8D6", 32, soft);
            glyph.Opacity = 0.7;
            glyph.Margin = new Thickness(0, hasBig && !EffectiveCompact ? 28 : 120, 0, 0);
            body.Children.Add(glyph);
            body.Children.Add(new TextBlock { Text = text, Foreground = soft, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(40, 14, 40, 16) });
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            if (button != null) buttons.Children.Add(Push(button, action, true));
            if (other != null) buttons.Children.Add(Push(other, otherAction));
            body.Children.Add(buttons);
        }

        void ShowPage(Dictionary<string, object> data, string name)
        {
            Clear(name);
            if (name == "browse") AddHero(data);
            if (name == "home" && link.Player != null && !link.Player.SignedIn) body.Children.Add(Card(SettingRow("Sign in for your mixes", "On Google's page. Search works without it.", Push("Sign in", link.Player.SignIn, true))));

            if (link.Notice.Length > 0) body.Children.Add(Card(new TextBlock { Text = link.Notice, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 12, 14, 12) }));

            bool any = AddSections(Json.List(data, "sections"), name);
            if (!any) body.Children.Add(new TextBlock { Text = name == "queue" ? "The queue is empty. Play something first." : name == "home" ? "YouTube Music sent nothing this widget understands. It may have changed; playback should still work." : "Nothing to show here.", Foreground = soft, TextAlignment = TextAlignment.Center, Margin = new Thickness(24, 60, 24, 0) });
        }

        bool AddSections(IEnumerable<Dictionary<string, object>> sections, string name)
        {
            bool any = false;
            foreach (var section in sections)
            {
                var items = Json.List(section, "items").ToList();
                if (items.Count == 0) continue;
                any = true;
                string heading = Json.Text(section, "title");
                bool songs = items.Count(x => Json.Text(x, "browseId").Length == 0) > items.Count / 2;
                // Home mixes shelves of albums and playlists: show those as cards, everything else as rows.
                if (!songs && (name == "home" || name == "browse" && !Json.Text(opened, "browseId").StartsWith("VL"))) { AddCards(heading, items); continue; }
                if (heading.Length > 0) body.Children.Add(Heading(heading));
                foreach (var item in name == "home" ? items.Take(5) : items) body.Children.Add(Row(item));
            }
            return any;
        }

        int playId;

        async void Play(string endpoint, int index)
        {
            int id = ++playId, page = loadId;
            try
            {
                await link.Request("play", new Dictionary<string, object> { { "play", endpoint }, { "index", index } });
            }
            catch (Exception ex) { if (id == playId && page == loadId) Failed(ex, "Back"); else Log.Info("Could not play that: " + ex.Message); }
        }

        void Choose(Dictionary<string, object> item)
        {
            if (Json.Text(item, "browseId").Length > 0) Browse(item);
            else Play(Json.Text(item, "play"), (int)Json.Number(item, "index"));
        }

        // ---- Building blocks -------------------------------------------------------------------------

        TextBlock Heading(string text)
        {
            // WPF draws emoji as bare outlines, so headings go without.
            text = System.Text.RegularExpressions.Regex.Replace(text, @"[\uD83C-\uD83E][\uDC00-\uDFFF]|[\u2600-\u27BF\uFE0F\u200D]", "").Trim();
            return new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 16, 4, 6) };
        }

        Button Row(Dictionary<string, object> item)
        {
            bool list = Json.Text(item, "browseId").Length > 0, now = Json.Flag(item, "current");
            string name = Json.Text(item, "title"), sub = Json.Text(item, "subtitle"), length = Json.Text(item, "length");
            // Search puts the length at the end of the subtitle; it belongs in the column on the right.
            var tail = length.Length > 0 ? null : System.Text.RegularExpressions.Regex.Match(sub, @"\s*\u2022\s*((\d+:)?\d?\d:\d\d)$");
            if (tail != null && tail.Success) { length = tail.Groups[1].Value; sub = sub.Substring(0, tail.Index); }
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
            words.Children.Add(new TextBlock { Text = name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = now ? FontWeights.SemiBold : FontWeights.Normal, Foreground = now ? accent : ink });
            if (sub.Length > 0) words.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = soft, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
            var picture = new Grid();
            picture.Children.Add(Cover(Json.Text(item, "art"), 46, list ? "\uE8FD" : "\uE8D6"));
            // Songs show a play mark on hover; the current one shows moving bars.
            UIElement mark = now ? Bars() : list ? null : Glyph("\uF5B0", 15, Brushes.White);
            Border shade = mark == null ? null : new Border { Background = Frozen(140, 0), CornerRadius = new CornerRadius(4), Child = mark, Visibility = now ? Visibility.Visible : Visibility.Hidden };
            if (shade != null) picture.Children.Add(shade);
            UIElement end;
            string playAll = Json.Text(item, "play");
            if (list && playAll.Length > 0) end = IconButton("\uE768", "Play " + name, 13, () => Play(playAll, 0));
            else end = new TextBlock { Text = length, FontSize = 12, Foreground = soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            var b = new Button { Content = Columns(new[] { picture, words, end }, 1), Padding = new Thickness(6) };
            flat(b);
            if (now)
            {
                b.Background = hover;
                picture.Children.Add(new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(1.5), Background = accent, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-5, 0, 0, 0) }); // beside the cover, not on it
            }
            else if (shade != null) ShowOnHover(b, shade);
            AutomationProperties.SetName(b, name);
            b.Click += (s, e) => Choose(item);
            return b;
        }

        void AddCards(string heading, List<Dictionary<string, object>> items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var item in items)
            {
                var it = item;
                string name = Json.Text(it, "title"), playAll = Json.Text(it, "play");
                var picture = new Grid();
                picture.Children.Add(Cover(Json.Text(it, "art"), CardSize, "\uE8FD"));
                Button quick = null;
                if (playAll.Length > 0)
                {
                    quick = IconButton("\uF5B0", "Play " + name, 14, () => Play(playAll, 0));
                    quick.Template = roundTemplate;
                    quick.Width = quick.Height = 36;
                    quick.Foreground = onAccent;
                    quick.Background = accent;
                    quick.HorizontalAlignment = HorizontalAlignment.Right;
                    quick.VerticalAlignment = VerticalAlignment.Bottom;
                    quick.Margin = new Thickness(0, 0, 8, 8);
                    picture.Children.Add(quick);
                }
                var stack = new StackPanel { Width = CardSize };
                stack.Children.Add(picture);
                stack.Children.Add(new TextBlock { Text = name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 1) });
                stack.Children.Add(new TextBlock { Text = Json.Text(it, "subtitle"), FontSize = 12, Foreground = soft, TextTrimming = TextTrimming.CharacterEllipsis });
                var b = new Button { Content = stack, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Top };
                flat(b);
                AutomationProperties.SetName(b, name);
                if (quick != null) ShowOnHover(b, quick);
                b.Click += (s, e) => Choose(it);
                row.Children.Add(b);
            }
            var strip = new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(0, 0, 6 - Edge, 0) }; // runs off the edge, so it is clear there is more
            // The wheel should move the page smoothly, not get stuck on a row of cards.
            strip.PreviewMouseWheel += (s, e) =>
            {
                e.Handled = true;
                if (Keyboard.Modifiers == ModifierKeys.Shift) strip.ScrollToHorizontalOffset(strip.HorizontalOffset - e.Delta);
                else ScrollVerticalBy(e.Delta);
            };
            const double step = (CardSize + 12) * 2;
            var head = Heading(heading);
            var left = IconButton("\uE76B", "Scroll " + heading + " left", 10, () => SmoothScrollHorizontal(strip, -step));
            var right = IconButton("\uE76C", "Scroll " + heading + " right", 10, () => SmoothScrollHorizontal(strip, step));
            left.Width = left.Height = right.Width = right.Height = 26;
            left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Center;
            left.Margin = new Thickness(0, 6, 2, 0);
            right.Margin = new Thickness(0, 6, 2, 0);
            body.Children.Add(Columns(new UIElement[] { head, left, right }, 0));
            body.Children.Add(strip);
        }

        const double CardSize = 138;

        Border Cover(string url, double size, string glyph)
        {
            var b = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size > 60 ? 8 : 4),
                Background = faint,
                BorderThickness = new Thickness(1),
                BorderBrush = Frozen(Light ? (byte)18 : (byte)28, Light ? (byte)0 : (byte)255),
                Child = Glyph(glyph, size / 3, soft)
            };
            // Thumbnails are already decoded to their target size, so Linear avoids extra Fant shader cost during scroll.
            RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.Linear);
            Fill(b, url, size > 60 ? 280 : 120);
            return b;
        }

        static async void Fill(Border b, string url, int pixels)
        {
            var loading = Images.Load(url, pixels);
            bool late = !loading.IsCompleted;
            var image = await loading;
            if (image == null) return;
            var picture = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            if (!late || !SystemParameters.ClientAreaAnimation) { b.Background = picture; b.Child = null; return; }
            // Fades in over the grey placeholder.
            var layer = new Border { Background = picture, CornerRadius = b.CornerRadius };
            b.Child = layer;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
            fade.Completed += (s, e) => { if (b.Child == layer) { b.Background = picture; b.Child = null; } };
            layer.BeginAnimation(OpacityProperty, fade);
        }

        // Hidden until the pointer or keyboard reaches the item, with a subtle fade.
        static void ShowOnHover(Button owner, UIElement extra)
        {
            Action update = () =>
            {
                double target = owner.IsMouseOver || owner.IsKeyboardFocusWithin ? 1 : 0;
                if (SystemParameters.ClientAreaAnimation)
                    extra.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(120)));
                else
                    extra.Opacity = target;
            };
            extra.Visibility = Visibility.Visible;
            extra.Opacity = 0;
            owner.MouseEnter += (s, e) => update();
            owner.MouseLeave += (s, e) => update();
            owner.IsKeyboardFocusWithinChanged += (s, e) => update();
        }

        // Three small bars that move while the song plays.
        UIElement Bars()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            double[] rest = { 0.45, 0.9, 0.6 };
            for (int n = 0; n < 3; n++)
            {
                var scale = new ScaleTransform(1, rest[n]);
                row.Children.Add(new Border { Width = 3, Height = 16, Margin = new Thickness(1.5, 0, 1.5, 0), CornerRadius = new CornerRadius(1.5), Background = Brushes.White, RenderTransform = scale, RenderTransformOrigin = new Point(0.5, 1) });
                activeBars.Add(scale);
            }
            UpdateBarAnimations();
            return row;
        }

        void UpdateBarAnimations()
        {
            bool run = IsVisible && media.IsPlaying && SystemParameters.ClientAreaAnimation;
            for (int n = 0; n < activeBars.Count; n++)
            {
                var scale = activeBars[n];
                if (run)
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(380 + (n % 3) * 110)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
                else
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
        }

        void StopAnimations()
        {
            for (int n = 0; n < activeBars.Count; n++)
                activeBars[n].BeginAnimation(ScaleTransform.ScaleYProperty, null);
            if (skeletonElement != null)
                skeletonElement.BeginAnimation(OpacityProperty, null);
        }

        // Grey shapes where content is about to appear, laid out like the page that is coming.
        void Skeleton(string page)
        {
            Clear(null);
            // The name and cover of what you clicked are known already.
            if (page == "browse") AddHero(new Dictionary<string, object> { { "title", Json.Text(opened, "title") } });
            bool artist = page == "browse" && Json.Text(opened, "browseId").StartsWith("UC"), signedIn = link.Player != null && link.Player.SignedIn;
            var all = new StackPanel();
            AutomationProperties.SetName(all, "Loading");
            if (page == "lyrics")
                for (int n = 0; n < 11; n++) all.Children.Add(Bone(new[] { 230, 290, 180, 260, 210, 300, 160 }[n % 7], 16, new Thickness(6, n == 0 ? 20 : 13, 0, 13)));
            else if (page == "home")
            {
                if (!signedIn) all.Children.Add(new Border { Height = 58, CornerRadius = new CornerRadius(8), Background = bone, Margin = new Thickness(6, 0, 6, 0) }); // "Sign in for your mixes"
                bool cards = signedIn; // your mixes come first then
                for (int part = 0; part < 2; part++, cards = !cards)
                {
                    all.Children.Add(Bone(part == 0 ? 130 : 170, 16, new Thickness(6, 20, 0, 10)));
                    if (cards) all.Children.Add(BoneCards()); else BoneRows(all, 5);
                }
            }
            else
            {
                if (page == "search" || artist) all.Children.Add(Bone(100, 16, new Thickness(6, 20, 0, 10)));
                BoneRows(all, 9);
            }
            skeletonElement = all;
            if (IsVisible) Breathe(); // otherwise once the panel shows
            body.Children.Add(all);
        }

        void Breathe()
        {
            if (skeletonElement != null && SystemParameters.ClientAreaAnimation) skeletonElement.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.5, TimeSpan.FromMilliseconds(850)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        }

        Border Bone(double width, double height, Thickness margin)
        {
            return new Border { Width = width, Height = height, CornerRadius = new CornerRadius(4), Background = bone, HorizontalAlignment = HorizontalAlignment.Left, Margin = margin };
        }

        void BoneRows(Panel all, int count)
        {
            for (int n = 0; n < count; n++)
            {
                var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                lines.Children.Add(Bone(190 - n % 3 * 35, 11, new Thickness()));
                lines.Children.Add(Bone(120 + n % 2 * 30, 9, new Thickness(0, 8, 0, 0)));
                var row = Columns(new UIElement[] { Bone(46, 46, new Thickness()), lines }, 1);
                row.Margin = new Thickness(6);
                all.Children.Add(row);
            }
        }

        UIElement BoneCards()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int n = 0; n < 3; n++)
            {
                var card = new StackPanel { Width = CardSize, Margin = new Thickness(6) };
                var cover = Bone(CardSize, CardSize, new Thickness());
                cover.CornerRadius = new CornerRadius(8);
                card.Children.Add(cover);
                card.Children.Add(Bone(100, 11, new Thickness(0, 12, 0, 0)));
                card.Children.Add(Bone(70, 9, new Thickness(0, 8, 0, 4)));
                row.Children.Add(card);
            }
            // As the real ones, these run off the edge.
            return new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, IsHitTestVisible = false, Margin = new Thickness(0, 0, 6 - Edge, 0) };
        }

        void AddHero(Dictionary<string, object> data)
        {
            body.Children.Add(BackButton());
            string art = Json.Text(opened, "art"), about = Json.Text(opened, "subtitle"), all = Json.Text(data, "play");
            if (all.Length == 0) all = Json.Text(opened, "play");
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            words.Children.Add(new TextBlock { Text = Json.Text(data, "title"), FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 56 });
            if (about.Length > 0) words.Children.Add(new TextBlock { Text = about, FontSize = 12, Foreground = soft, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            if (all.Length > 0)
            {
                var playContent = new StackPanel { Orientation = Orientation.Horizontal };
                playContent.Children.Add(Glyph("\uF5B0", 11, onAccent));
                playContent.Children.Add(new TextBlock { Text = "Play all", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
                var b = new Button { Content = playContent, Padding = new Thickness(14, 0, 16, 0), Height = 32, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Template = accentTemplate, FocusVisualStyle = focusRing };
                b.Background = accent;
                b.Foreground = onAccent;
                b.Cursor = Cursors.Hand;
                b.Click += (s, e) => Play(all, 0);
                words.Children.Add(b);
            }
            var hero = Columns(new UIElement[] { Cover(art, 112, "\uE8FD"), words }, 1);
            hero.Margin = new Thickness(6, 6, 6, 12);
            body.Children.Add(hero);
        }

        UIElement BackButton()
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(Glyph("\uE72B", 11, soft));
            content.Children.Add(new TextBlock { Text = "Back", Foreground = soft, Margin = new Thickness(8, 0, 0, 0) });
            var b = new Button { Content = content, Padding = new Thickness(6, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Left };
            flat(b);
            AutomationProperties.SetName(b, "Back");
            b.Click += (s, e) => GoBack();
            return b;
        }

        // Windows' own buttons: the accent colour is for the one thing you most likely want.
        Button Push(string text, Action click, bool main = false)
        {
            var b = new Button { Content = text, Padding = new Thickness(14, 0, 14, 0), Height = 32, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Template = main ? accentTemplate : plainTemplate, Cursor = Cursors.Hand, FocusVisualStyle = focusRing };
            b.Background = main ? accent : control;
            b.Foreground = main ? onAccent : ink;
            b.BorderBrush = stroke;
            b.Click += (s, e) => click();
            return b;
        }

        Button IconButton(string glyph, string name, double size, Action click)
        {
            var b = new Button { Content = glyph, FontFamily = Icons, FontSize = size, Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Center };
            flat(b);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetName(b, name);
            b.Click += (s, e) => { e.Handled = true; click(); };
            return b;
        }

        static TextBlock Glyph(string glyph, double size, Brush color)
        {
            return new TextBlock { Text = glyph, FontFamily = Icons, FontSize = size, Foreground = color, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }

        static Grid Columns(UIElement[] cells, int wide)
        {
            var g = new Grid();
            for (int i = 0; i < cells.Length; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == wide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                Grid.SetColumn(cells[i], i);
                g.Children.Add(cells[i]);
            }
            return g;
        }

        static Brush Frozen(byte alpha, byte level) { var b = Tone(alpha, level); b.Freeze(); return b; }
        static SolidColorBrush Tone(byte alpha, byte level) { return new SolidColorBrush(Color.FromArgb(alpha, level, level, level)); }

        // ---- The player at the bottom ------------------------------------------------------------------

        void RenderPlayer()
        {
            SyncTabs();
            bigPlayer.Render();
            smallPlayer.Render();
            ShowBackdrop(media.Art);
            // Nothing playing: collapse the empty big cover cleanly.
            if (hasBig != media.HasMedia)
            {
                hasBig = media.HasMedia;
                bigHost.Visibility = hasBig ? Visibility.Visible : Visibility.Collapsed;
                SyncSpacer();
                // A song that starts while you search or change settings must not push the page away.
                if (hasBig && forceCompactTab && IsVisible) ApplyScrollMode();
                UpdateStickyHeader();
            }
            // The moving bars in the queue stop and start with the music.
            if (wasPlaying != media.IsPlaying)
            {
                wasPlaying = media.IsPlaying;
                UpdateBarAnimations();
            }
            // Follow along when the song changes.
            if (currentTab == "Source" && sourceShown != SourceText) ShowSource();
            if ((currentTab == "Queue" || currentTab == "Lyrics") && back.Count == 0 && media.Id != pageSong && (media.Id.Length > 0 || currentTab == "Lyrics" && media.HasMedia))
            {
                if (currentTab == "Lyrics") { shownPage = null; Open("Lyrics"); } // the old words must not follow the new song
                else { pageSong = media.Id; if (current != null) current(); }
            }
            if (currentTab == "Settings" && !recording && appsShown != AppsText(media)) ShowSettings();
            SyncLyrics();
        }

        bool wasPlaying;

        // The playing cover, blurred over the whole panel. A new song's colours fade in.
        void ShowBackdrop(BitmapSource art)
        {
            if (backdropShown && ReferenceEquals(art, backdropArt)) return;
            backdropShown = true;
            backdropArt = art;
            Brush wash = art == null ? (Brush)Brushes.Transparent : new ImageBrush(Images.Wash(art, Light, 40, 68)) { Stretch = Stretch.Fill, Opacity = Light ? 0.45 : 0.5 };
            AddWash(backdrop, wash);
            // The pinned header shows the top of the same picture.
            var top = wash.Clone();
            if (top is ImageBrush) ((ImageBrush)top).Viewbox = new Rect(0, 0, 1, Math.Min(1, stickyBackdrop.Height / panelHeight));
            AddWash(stickyWash, top);
        }

        static void AddWash(Grid backdrop, Brush wash)
        {
            var layer = new Border
            {
                Background = wash,
                Opacity = backdrop.Children.Count == 0 || !SystemParameters.ClientAreaAnimation ? 1 : 0,
            };
            backdrop.Children.Add(layer);
            if (layer.Opacity == 1) { while (backdrop.Children.Count > 1) backdrop.Children.RemoveAt(0); return; }
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450));
            fade.Completed += (s, e) => { while (backdrop.Children.Count > 1 && backdrop.Children[0] != layer) backdrop.Children.RemoveAt(0); };
            layer.BeginAnimation(OpacityProperty, fade);
        }

        // Scroll-linked header: bigPlayer scrolls 1:1 with the content; the tabs glide up and pin
        // beneath the compact player using GPU transforms only (zero layout passes, zero clamping loops).
        bool IsCompactView
        {
            get
            {
                if (!hasBig) return true;
                double travel = Math.Max(0, bigHeight - smallHeight);
                return scroll.VerticalOffset >= travel - 24;
            }
        }

        void SyncSpacer()
        {
            stickySpacer.Height = hasBig ? headerHeight : smallHeight + headerHeight;
        }

        void UpdateStickyHeader()
        {
            double offset = scroll.VerticalOffset, sticky = smallHeight + headerHeight;
            // Once the header is pinned, the scroll bar starts below it.
            var bar = scroll.Template.FindName("PART_VerticalScrollBar", scroll) as FrameworkElement;
            double barTop = IsCompactView ? sticky : 0;
            if (bar != null && bar.Margin.Top != barTop) bar.Margin = new Thickness(0, barTop, 0, 0);
            // A short page only scrolls to bring back the big player, which needs no scroll bar.
            var last = body.Children.Count > 0 ? body.Children[body.Children.Count - 1] as FrameworkElement : null;
            bool fits = skeletonElement != null || IsCompactView && body.MinHeight > 0 && (last == null || last.TranslatePoint(new Point(0, last.ActualHeight), body).Y + last.Margin.Bottom <= body.MinHeight);
            if (bar != null) { bar.Opacity = fits ? 0 : 1; bar.IsHitTestVisible = !fits; }
            if (stickyBackdrop.Height != sticky)
            {
                stickyBackdrop.Height = sticky;
                foreach (Border layer in stickyWash.Children)
                    if (layer.Background is ImageBrush) ((ImageBrush)layer.Background).Viewbox = new Rect(0, 0, 1, Math.Min(1, sticky / panelHeight));
            }
            if (!hasBig)
            {
                headerSlide.Y = smallHeight;
                smallHost.Opacity = 1;
                smallHost.IsHitTestVisible = true;
                stickyBackdrop.Opacity = Math.Max(0, Math.Min(1, offset / 20.0));
                return;
            }
            double travel = Math.Max(0, bigHeight - smallHeight);
            double headerY = Math.Max(smallHeight, bigHeight - offset);
            headerSlide.Y = headerY;

            double fadeStart = Math.Max(0, travel - 64);
            double t = travel <= fadeStart ? (offset >= travel ? 1 : 0) : Math.Max(0, Math.Min(1, (offset - fadeStart) / (travel - fadeStart)));
            double eased = t * t * (3 - 2 * t);
            smallHost.Opacity = eased;
            smallHost.IsHitTestVisible = eased > 0.5;
            bigHost.Opacity = 1 - eased;
            bigHost.IsHitTestVisible = eased <= 0.5;

            double bgStart = Math.Max(0, travel - 48);
            stickyBackdrop.Opacity = travel <= bgStart ? (offset >= travel ? 1 : 0) : Math.Max(0, Math.Min(1, (offset - bgStart) / (travel - bgStart)));
        }

        // Smooth mouse-wheel scrolling: discrete notches ease exponentially per display frame;
        // precision touchpads (|delta| < 120) stay instant 1:1.
        void ScrollVerticalBy(int delta)
        {
            double max = scroll.ScrollableHeight;
            if (max <= 0) return;
            double baseOffset = smoothScrolling ? scrollTarget : scroll.VerticalOffset;
            if (Math.Abs(delta) < 120 || !SystemParameters.ClientAreaAnimation)
            {
                StopSmoothScroll();
                scrollTarget = Math.Max(0, Math.Min(max, scroll.VerticalOffset - delta));
                scroll.ScrollToVerticalOffset(scrollTarget);
                return;
            }
            double scale = Math.Max(0.65, Math.Min(1.5, SystemParameters.WheelScrollLines / 4.0));
            ScrollVerticalTo(baseOffset - delta * scale, false);
        }

        void ScrollVerticalTo(double target, bool clearMinHeightWhenDone)
        {
            double max = scroll.ScrollableHeight;
            double clamped = Math.Max(0, Math.Min(max, target));
            if (!SystemParameters.ClientAreaAnimation)
            {
                StopSmoothScroll();
                scrollTarget = clamped;
                scroll.ScrollToVerticalOffset(clamped);
                if (clearMinHeightWhenDone) body.MinHeight = 0;
                return;
            }
            scrollTarget = clamped;
            clearMinAfterScroll = clearMinHeightWhenDone;
            if (!smoothScrolling)
            {
                smoothScrolling = true;
                lastRenderTime = TimeSpan.Zero;
                CompositionTarget.Rendering += OnSmoothScrollFrame;
            }
        }

        bool clearMinAfterScroll;

        void OnSmoothScrollFrame(object sender, EventArgs e)
        {
            var re = e as RenderingEventArgs;
            if (re == null) return;
            if (lastRenderTime == TimeSpan.Zero) { lastRenderTime = re.RenderingTime; return; }
            double dt = (re.RenderingTime - lastRenderTime).TotalSeconds;
            lastRenderTime = re.RenderingTime;
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            double max = scroll.ScrollableHeight;
            if (scrollTarget > max) scrollTarget = max;
            double current = scroll.VerticalOffset;
            double diff = scrollTarget - current;
            if (Math.Abs(diff) < 0.4)
            {
                scroll.ScrollToVerticalOffset(scrollTarget);
                bool clearMin = clearMinAfterScroll;
                clearMinAfterScroll = false;
                StopSmoothScroll();
                if (clearMin) body.MinHeight = 0;
                return;
            }
            double factor = 1 - Math.Exp(-18 * dt);
            scroll.ScrollToVerticalOffset(current + diff * factor);
        }

        void StopSmoothScroll()
        {
            if (!smoothScrolling) return;
            smoothScrolling = false;
            clearMinAfterScroll = false;
            CompositionTarget.Rendering -= OnSmoothScrollFrame;
        }

        class StripScrollState
        {
            public double Target;
            public TimeSpan Last;
            public EventHandler Handler;
        }

        static void SmoothScrollHorizontal(ScrollViewer strip, double delta)
        {
            var state = strip.Tag as StripScrollState;
            double baseOffset = state != null ? state.Target : strip.HorizontalOffset;
            double target = Math.Max(0, Math.Min(strip.ScrollableWidth, baseOffset + delta));
            if (!SystemParameters.ClientAreaAnimation) { strip.ScrollToHorizontalOffset(target); return; }
            if (state != null) { state.Target = target; return; }
            state = new StripScrollState { Target = target, Last = TimeSpan.Zero };
            state.Handler = (s, e) =>
            {
                var re = e as RenderingEventArgs;
                if (re == null) return;
                if (state.Last == TimeSpan.Zero) { state.Last = re.RenderingTime; return; }
                double dt = Math.Min(0.05, (re.RenderingTime - state.Last).TotalSeconds);
                state.Last = re.RenderingTime;
                double clamped = Math.Max(0, Math.Min(strip.ScrollableWidth, state.Target));
                double diff = clamped - strip.HorizontalOffset;
                if (dt <= 0) return;
                if (Math.Abs(diff) < 0.5 || !strip.IsVisible)
                {
                    strip.ScrollToHorizontalOffset(clamped);
                    CompositionTarget.Rendering -= state.Handler;
                    strip.Tag = null;
                    return;
                }
                strip.ScrollToHorizontalOffset(strip.HorizontalOffset + diff * (1 - Math.Exp(-16 * dt)));
            };
            strip.Tag = state;
            CompositionTarget.Rendering += state.Handler;
        }

        double Measure(FrameworkElement e)
        {
            e.Measure(new Size(PanelWidth, double.PositiveInfinity));
            return e.DesiredSize.Height;
        }

        // Works wherever the focus is, except while typing a search.
        void Shortcuts(KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            int tab = e.Key - Key.D1;
            if (tabsShown && tab >= 0 && tab < 5) { e.Handled = true; Open(new[] { "Home", "Playlists", "Search", "Queue", "Lyrics" }[tab]); return; }
            if (tabsShown && e.Key == Key.F) { e.Handled = true; Open("Search"); return; }
            if (query.IsKeyboardFocused) return;
            Action run = null;
            if (e.Key == Key.Right && media.CanNext) run = media.Next;
            else if (e.Key == Key.Left && media.CanPrevious) run = media.Previous;
            else if (e.Key == Key.Up) run = () => media.ChangeVolume(5);
            else if (e.Key == Key.Down) run = () => media.ChangeVolume(-5);
            if (run != null) { e.Handled = true; run(); }
        }

        // Shown around whatever the Tab key has reached.
        static Style FocusRing(Brush color)
        {
            var ring = new FrameworkElementFactory(typeof(Border));
            ring.SetValue(Border.BorderBrushProperty, color);
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            var style = new Style(typeof(Control));
            style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate { VisualTree = ring }));
            return style;
        }

        // ---- Styles --------------------------------------------------------------------------------------

        // level: how light the hover tint is (0 darkens, 255 lightens).
        static ControlTemplate FlatTemplate(int radius, byte i, bool edge = false, bool sinks = false)
        {
            string over = Color.FromArgb(18, i, i, i).ToString(), down = Color.FromArgb(40, i, i, i).ToString();
            return (ControlTemplate)XamlReader.Parse(
@"<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Border x:Name='all' RenderTransformOrigin='0.5,0.5' CornerRadius='" + radius + "' Background='{TemplateBinding Background}'" + (edge ? " BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'" : "") + @">
    <Border x:Name='over' CornerRadius='" + radius + @"' Background='Transparent' Padding='{TemplateBinding Padding}'>
      <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
    </Border>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='over' Property='Background' Value='" + over + @"'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='over' Property='Background' Value='" + over + @"'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='over' Property='Background' Value='" + down + @"'/>" + (sinks ? "<Setter TargetName='all' Property='RenderTransform'><Setter.Value><ScaleTransform ScaleX='0.95' ScaleY='0.95'/></Setter.Value></Setter>" : "") + @"</Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.35'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
        }

        const string ScrollStyle =
@"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <ControlTemplate x:Key='ScrollOver' TargetType='ScrollViewer'>
    <Grid>
      <ScrollContentPresenter x:Name='PART_ScrollContentPresenter' CanContentScroll='{TemplateBinding CanContentScroll}'/>
      <ScrollBar x:Name='PART_VerticalScrollBar' HorizontalAlignment='Right' Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}' Value='{Binding VerticalOffset, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}' Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'/>
    </Grid>
  </ControlTemplate>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='8'/>
    <Setter Property='MinWidth' Value='8'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Track x:Name='PART_Track' IsDirectionReversed='True'>
            <Track.Thumb>
              <Thumb>
                <Thumb.Template>
                  <ControlTemplate TargetType='Thumb'><Border Background='#58808080' CornerRadius='2' Margin='2,6'/></ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
    }
}
