using System;
using System.Collections.Generic;
using System.Linq;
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

namespace NowPlayingWidget
{
    class MusicPanel : Window
    {
        const double PanelWidth = 400, PanelHeight = 680, Gap = 12;
        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        readonly MediaSource media;
        readonly BrowserLink link;
        readonly Brush ink, soft, faint, hover, stroke, control, accent, onAccent;

        readonly Dictionary<string, Button> tabs = new Dictionary<string, Button>();
        readonly StackPanel body = new StackPanel { Margin = new Thickness(12, 4, 12, 12) };
        readonly ScrollViewer scroll;
        readonly TextBox query = new TextBox();
        readonly Border searchBox;
        readonly Stack<Action> back = new Stack<Action>();
        readonly Action<Button> flat;
        readonly ControlTemplate flatTemplate, roundTemplate, pillTemplate;
        readonly Dictionary<string, Border> tabMarks = new Dictionary<string, Border>();
        // Album art first: the playing cover, blurred, fills the panel. The big player scrolls
        // natively with the page (zero layout resize or scroll-offset clamping); the compact player,
        // tabs and search bar pin cleanly at the top using GPU-only TranslateTransform + Opacity.
        readonly PanelColors colors;
        readonly PlayerView bigPlayer, smallPlayer;
        readonly Grid backdrop = new Grid();
        readonly Border stickyBackdrop = new Border { VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true, Opacity = 0, IsHitTestVisible = false };
        readonly Border stickyWash = new Border { Height = PanelHeight, VerticalAlignment = VerticalAlignment.Top };
        readonly Border stickyTint = new Border { VerticalAlignment = VerticalAlignment.Top };
        readonly Border stickyDivider = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        readonly Border bigHost = new Border();
        readonly Border smallHost = new Border { VerticalAlignment = VerticalAlignment.Top, Opacity = 0, IsHitTestVisible = false, Margin = new Thickness(0, 0, 8, 0) };
        readonly Border stickySpacer = new Border();
        readonly StackPanel headerHost = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 8, 0) };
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

        public MusicPanel(MediaSource media, BrowserLink link, bool light)
        {
            this.media = media;
            this.link = link;
            Light = light;
            // Windows 11's own colour values (WinUI "Fluent" theme resources).
            byte i = light ? (byte)0 : (byte)255;
            ink = Frozen(light ? (byte)228 : (byte)255, i);
            soft = Frozen(light ? (byte)185 : (byte)215, i); // stronger than usual: it sits on the cover
            faint = Frozen(light ? (byte)15 : (byte)21, i);
            hover = Frozen(light ? (byte)9 : (byte)15, i);
            stroke = Frozen(light ? (byte)15 : (byte)18, i);
            control = Frozen(light ? (byte)179 : (byte)15, 255);
            var accentBrush = new SolidColorBrush(SystemAccent(light));
            accentBrush.Freeze();
            accent = accentBrush;
            onAccent = light ? Brushes.White : Brushes.Black;

            Title = "YouTube Music panel";
            Background = Brushes.Transparent;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false });
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = PanelWidth;
            Height = PanelHeight;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            Foreground = ink;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(ScrollStyle));

            flatTemplate = FlatTemplate(6, i);
            roundTemplate = FlatTemplate(20, (byte)(light ? 255 : 0));
            pillTemplate = FlatTemplate(17, i);
            flat = b => { b.Template = flatTemplate; b.Background = Brushes.Transparent; b.Foreground = ink; b.Cursor = Cursors.Hand; b.HorizontalContentAlignment = HorizontalAlignment.Stretch; };

            // Header tabs evenly distributed across the panel width.
            var header = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 5, Margin = new Thickness(8, 2, 8, 6) };
            AddTab(header, "Home", () => ShowRequest("Home", "home", null));
            AddTab(header, "Playlists", () => ShowRequest("Playlists", "playlists", null));
            AddTab(header, "Search", ShowSearch);
            AddTab(header, "Queue", () => { pageSong = media.Id; ShowRequest("Queue", "queue", null); });
            AddTab(header, "Lyrics", () => { pageSong = media.Id; ShowRequest("Lyrics", "lyrics", null); });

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
            searchBox = new Border { Background = control, BorderBrush = stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Height = 36, Padding = new Thickness(11, 0, 6, 0), Margin = new Thickness(12, 2, 12, 8), Child = searchRow, Visibility = Visibility.Collapsed };
            // Windows text boxes get an accent line underneath while you type.
            query.GotKeyboardFocus += (s, e) => { searchBox.BorderBrush = accent; searchBox.BorderThickness = new Thickness(1, 1, 1, 2); };
            query.LostKeyboardFocus += (s, e) => { searchBox.BorderBrush = stroke; searchBox.BorderThickness = new Thickness(1); };

            colors = new PanelColors { Ink = ink, Soft = soft, Faint = Frozen(light ? (byte)38 : (byte)52, i), Light = light };
            var solidRound = FlatTemplate(26, (byte)(255 - i));
            bigPlayer = new PlayerView(true, media, link, colors, IconButton, solidRound);
            smallPlayer = new PlayerView(false, media, link, colors, IconButton, solidRound, ExpandPlayer);
            bigHost.Child = bigPlayer.Root;
            smallHost.Child = smallPlayer.Root;

            headerHost.RenderTransform = headerSlide;
            headerHost.Children.Add(header);
            headerHost.Children.Add(searchBox);

            bigHeight = Measure(bigPlayer.Root);
            smallHeight = Measure(smallPlayer.Root);
            headerHeight = Measure(headerHost);
            stickySpacer.Height = headerHeight;

            var scrollContent = new StackPanel();
            scrollContent.Children.Add(bigHost);
            scrollContent.Children.Add(stickySpacer);
            scrollContent.Children.Add(body);
            scroll = new ScrollViewer { Content = scrollContent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

            // Clicking something half off-screen shouldn't jolt the page;
            // keyboard users still get scrolled to what they move to.
            body.RequestBringIntoView += (s, e) => { if (Mouse.LeftButton == MouseButtonState.Pressed || !body.IsKeyboardFocusWithin) e.Handled = true; };

            // Smooth wheel scrolling (discrete notches ease smoothly; precision touchpads stay 1:1).
            scroll.PreviewMouseWheel += (s, e) =>
            {
                if (e.Delta == 0 || Keyboard.Modifiers == ModifierKeys.Shift) return;
                e.Handled = true;
                ScrollVerticalBy(e.Delta);
            };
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

            // Frosted wash aligned pixel-for-pixel behind the pinned compact player + tabs.
            var stickyClip = new Grid { Height = PanelHeight, VerticalAlignment = VerticalAlignment.Top };
            stickyTint.Background = Frozen(light ? (byte)85 : (byte)65, light ? (byte)255 : (byte)0);
            stickyTint.Height = PanelHeight;
            stickyClip.Children.Add(stickyWash);
            stickyClip.Children.Add(stickyTint);
            stickyDivider.Background = Frozen(light ? (byte)24 : (byte)28, light ? (byte)0 : (byte)255);
            var stickyBackHost = new Grid();
            stickyBackHost.Children.Add(stickyClip);
            stickyBackHost.Children.Add(stickyDivider);
            stickyBackdrop.Child = stickyBackHost;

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

            Deactivated += (s, e) => { Log.Info("Panel closed: another window became active"); Hide(); };
            KeyDown += (s, e) =>
            {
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
                }
                else
                {
                    tick.Stop();
                    StopSmoothScroll();
                    StopAnimations();
                }
            };
            Action changed = () => { if (IsVisible) RenderPlayer(); };
            media.Changed += changed;
            link.ConnectionChanged += LinkChanged;
            Closed += (s, e) => { tick.Stop(); StopSmoothScroll(); StopAnimations(); media.Changed -= changed; link.ConnectionChanged -= LinkChanged; };
        }

        bool closingForGood;
        public void CloseForGood() { closingForGood = true; Close(); }

        void LinkChanged() { if (current != null) current(); }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var source = (HwndSource)PresentationSource.FromVisual(this);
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

        // left and bottom are in device pixels, directly above the widget.
        public void OpenAt(double left, double bottom, double scale)
        {
            var screen = SystemParameters.WorkArea;
            Left = Math.Max(screen.Left + Gap, Math.Min(left / scale, screen.Right - Width - Gap));
            Top = Math.Max(screen.Top, bottom / scale - Height - Gap);
            // Fresh open starts expanded (unless the user left Search open).
            if (!IsVisible)
            {
                compactMode = false;
                forceCompactTab = currentTab == "Search";
                SyncSpacer();
                ApplyScrollMode();
            }
            Show();
            bool front = Activate();
            Log.Info("Panel opened" + (front ? "" : " (Windows kept another window in front)"));
            if (SystemParameters.ClientAreaAnimation)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }
            RenderPlayer();
            UpdateStickyHeader();
            // Keep the page you left, unless it has gone stale. The queue changes most, so always refresh that.
            bool stale = shownPage == null || DateTime.Now - loadedAt > TimeSpan.FromMinutes(10);
            if (currentTab == null) Open("Home");
            else if (back.Count == 0 && (currentTab == "Queue" || currentTab != "Search" && stale)) Open(currentTab);
        }

        // ---- Pages ---------------------------------------------------------------------------------

        readonly Dictionary<string, Action> tabActions = new Dictionary<string, Action>();
        readonly Dictionary<string, TextBlock> tabLabels = new Dictionary<string, TextBlock>();

        void AddTab(Panel header, string name, Action open)
        {
            var mark = new Border { Width = 18, Height = 3, CornerRadius = new CornerRadius(1.5), Background = accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            var label = new TextBlock { Text = name, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var face = new Grid { Height = 36 };
            face.Children.Add(label);
            face.Children.Add(mark);
            var b = new Button { Content = face, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(1, 0, 1, 0) };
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
            currentTab = tab;
            forceCompactTab = tab == "Search";
            back.Clear();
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
            current = () => ShowRequest(heading, name, args);
            int id = ++loadId;
            if (!link.Connected)
            {
                Message(link.EverLinked ? "Your browser isn't connected." : "Add the extension to your browser to see your music here.", "Open YouTube Music", BrowserLink.OpenYouTubeMusic);
                return;
            }
            // Refreshing a page that is already on screen should not flash.
            if (shownPage != name || name == "browse" || name == "search") Skeleton(name);
            try
            {
                var data = await link.Request(name, args);
                if (id != loadId) return;
                loadedAt = DateTime.Now;
                if (name == "lyrics") ShowLyrics(data);
                else ShowPage(data, name);
            }
            catch (Exception ex)
            {
                if (id == loadId) Failed(ex, "Try again");
            }
        }

        void Failed(Exception ex, string button)
        {
            if (ex.Message == "no-tab") Message("YouTube Music isn't open in your browser.", "Open YouTube Music", OpenTab);
            else Message(ex.Message, button, () => { if (current != null) current(); });
        }

        async void OpenTab()
        {
            var page = current;
            Message("Opening YouTube Music\u2026");
            try { await link.Request("open"); }
            catch (Exception) { } // reloading the page below explains what went wrong
            if (current == page && page != null) page();
        }

        void ShowLyrics(Dictionary<string, object> data)
        {
            string words = Json.Text(data, "text"), source = Json.Text(data, "source");
            if (words.Length == 0)
            {
                Message(media.HasMedia ? "YouTube Music has no lyrics for this song." : "Play a song to see its lyrics.");
                return;
            }
            Clear("lyrics");
            body.Children.Add(new TextBlock { Text = words, FontSize = 18.5, FontWeight = FontWeights.SemiBold, LineHeight = 29, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 12, 12, 16) });
            if (source.Length > 0) body.Children.Add(new TextBlock { Text = source, FontSize = 11.5, Foreground = soft, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 12) });
        }

        string shownPage;

        void Clear(string page)
        {
            StopAnimations();
            activeBars.Clear();
            skeletonElement = null;
            body.Children.Clear();
            if (page != shownPage || page != "queue")
            {
                ApplyScrollMode();
            }
            shownPage = page;
        }

        void ApplyScrollMode()
        {
            StopSmoothScroll();
            bool wantCompact = EffectiveCompact;
            body.MinHeight = wantCompact && hasBig ? Math.Max(0, PanelHeight - smallHeight - headerHeight) : 0;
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

        void Message(string text, string button = null, Action action = null)
        {
            Clear(null);
            if (back.Count > 0) body.Children.Add(BackButton());
            body.Children.Add(new TextBlock { Text = text, Foreground = soft, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(24, 60, 24, 12) });
            if (button != null) body.Children.Add(Pill(button, action));
        }

        void ShowPage(Dictionary<string, object> data, string name)
        {
            Clear(name);
            if (name == "browse") AddHero(data);

            bool any = false;
            foreach (var section in Json.List(data, "sections"))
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
            if (!any) body.Children.Add(new TextBlock { Text = name == "queue" ? "The queue is empty. Play something first." : "Nothing to show here.", Foreground = soft, TextAlignment = TextAlignment.Center, Margin = new Thickness(24, 60, 24, 0) });
        }

        async void Play(string endpoint, int index)
        {
            try
            {
                await link.Request("play", new Dictionary<string, object> { { "play", endpoint }, { "index", index } });
            }
            catch (Exception ex) { Failed(ex, "Back"); }
        }

        void Choose(Dictionary<string, object> item)
        {
            if (Json.Text(item, "browseId").Length > 0) Browse(item);
            else Play(Json.Text(item, "play"), (int)Json.Number(item, "index"));
        }

        // ---- Building blocks -------------------------------------------------------------------------

        TextBlock Heading(string text)
        {
            return new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 14, 4, 8) };
        }

        Button Row(Dictionary<string, object> item)
        {
            bool list = Json.Text(item, "browseId").Length > 0, now = Json.Flag(item, "current");
            string name = Json.Text(item, "title"), sub = Json.Text(item, "subtitle");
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
            else end = new TextBlock { Text = Json.Text(item, "length"), FontSize = 11.5, Foreground = soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            var b = new Button { Content = Columns(new[] { picture, words, end }, 1), Padding = new Thickness(6) };
            flat(b);
            if (now)
            {
                b.Background = hover;
                picture.Children.Add(new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(1.5), Background = accent, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 0, 0, 0) });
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
                var b = new Button { Content = stack, Padding = new Thickness(5), VerticalAlignment = VerticalAlignment.Top };
                flat(b);
                AutomationProperties.SetName(b, name);
                if (quick != null) ShowOnHover(b, quick);
                b.Click += (s, e) => Choose(it);
                row.Children.Add(b);
            }
            var strip = new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            // The wheel should move the page smoothly, not get stuck on a row of cards.
            strip.PreviewMouseWheel += (s, e) =>
            {
                e.Handled = true;
                if (Keyboard.Modifiers == ModifierKeys.Shift) strip.ScrollToHorizontalOffset(strip.HorizontalOffset - e.Delta);
                else ScrollVerticalBy(e.Delta);
            };
            const double step = (CardSize + 10) * 2;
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
                CornerRadius = new CornerRadius(size > 60 ? 8 : 5),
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
            var image = await Images.Load(url, pixels);
            if (image == null) return;
            b.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            b.Child = null;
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

        // Grey shapes where content is about to appear.
        void Skeleton(string page)
        {
            Clear(null);
            var all = new StackPanel();
            AutomationProperties.SetName(all, "Loading");
            if (page == "browse") body.Children.Add(BackButton());
            for (int n = 0; n < 7; n++)
            {
                var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                lines.Children.Add(new Border { Height = 11, Width = 190 - n % 3 * 35, CornerRadius = new CornerRadius(5), Background = faint, HorizontalAlignment = HorizontalAlignment.Left });
                lines.Children.Add(new Border { Height = 9, Width = 120 + n % 2 * 30, CornerRadius = new CornerRadius(4), Background = faint, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) });
                var row = Columns(new UIElement[] { new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(4), Background = faint }, lines }, 1);
                row.Margin = new Thickness(5);
                all.Children.Add(row);
            }
            skeletonElement = all;
            if (IsVisible && SystemParameters.ClientAreaAnimation)
                all.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.45, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            body.Children.Add(all);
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
                var b = new Button { Content = playContent, Padding = new Thickness(16, 0, 18, 0), Height = 34, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Template = pillTemplate };
                b.Background = accent;
                b.Foreground = onAccent;
                b.Cursor = Cursors.Hand;
                b.Click += (s, e) => Play(all, 0);
                words.Children.Add(b);
            }
            var hero = Columns(new UIElement[] { Cover(art, 112, "\uE8FD"), words }, 1);
            hero.Margin = new Thickness(5, 6, 5, 12);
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

        Button Pill(string text, Action click)
        {
            var b = new Button { Content = text, Padding = new Thickness(18, 0, 18, 0), Height = 34, Margin = new Thickness(4, 0, 4, 6), HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold, Template = pillTemplate, Cursor = Cursors.Hand };
            b.Background = accent;
            b.Foreground = onAccent;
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
            bigPlayer.Render();
            smallPlayer.Render();
            ShowBackdrop(media.Art);
            // Nothing playing: collapse the empty big cover cleanly.
            if (hasBig != media.HasMedia)
            {
                hasBig = media.HasMedia;
                bigHost.Visibility = hasBig ? Visibility.Visible : Visibility.Collapsed;
                SyncSpacer();
                UpdateStickyHeader();
            }
            // The moving bars in the queue stop and start with the music.
            if (wasPlaying != media.IsPlaying)
            {
                wasPlaying = media.IsPlaying;
                UpdateBarAnimations();
            }
            // Follow along when the song changes.
            if ((currentTab == "Queue" || currentTab == "Lyrics") && back.Count == 0 && media.Id.Length > 0 && media.Id != pageSong) { pageSong = media.Id; if (current != null) current(); }
        }

        bool wasPlaying;

        // The playing cover, blurred over the whole panel. A new song's colours fade in.
        void ShowBackdrop(BitmapSource art)
        {
            if (backdropShown && ReferenceEquals(art, backdropArt)) return;
            backdropShown = true;
            backdropArt = art;
            Brush wash = art == null ? (Brush)Brushes.Transparent : new ImageBrush(Images.Wash(art, Light, 40, 68)) { Stretch = Stretch.Fill };
            stickyWash.Background = wash;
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
            double offset = scroll.VerticalOffset;
            if (!hasBig)
            {
                headerSlide.Y = smallHeight;
                smallHost.Opacity = 1;
                smallHost.IsHitTestVisible = true;
                stickyBackdrop.Height = smallHeight + headerHeight;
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

            stickyBackdrop.Height = smallHeight + headerHeight;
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

        // ---- Styles --------------------------------------------------------------------------------------

        // level: how light the hover tint is (0 darkens, 255 lightens).
        static ControlTemplate FlatTemplate(int radius, byte i)
        {
            string over = Color.FromArgb(18, i, i, i).ToString(), down = Color.FromArgb(40, i, i, i).ToString();
            return (ControlTemplate)XamlReader.Parse(
@"<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Border CornerRadius='" + radius + @"' Background='{TemplateBinding Background}'>
    <Border x:Name='over' CornerRadius='" + radius + @"' Background='Transparent' Padding='{TemplateBinding Padding}'>
      <ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
    </Border>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='over' Property='Background' Value='" + over + @"'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='over' Property='Background' Value='" + over + @"'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='over' Property='Background' Value='" + down + @"'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.35'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
        }

        const string ScrollStyle =
@"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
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
                  <ControlTemplate TargetType='Thumb'><Border Background='#70808080' CornerRadius='2' Margin='2,0'/></ControlTemplate>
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
