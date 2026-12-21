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
        readonly ControlTemplate flatTemplate, roundTemplate;
        readonly Dictionary<string, Border> tabMarks = new Dictionary<string, Border>();
        // Album art first: the playing cover, blurred, fills the panel; a big player sits on top
        // and turns into a one-line player once you scroll.
        readonly PanelColors colors;
        readonly PlayerView bigPlayer, smallPlayer;
        readonly Grid backdrop = new Grid();
        readonly Border bigHost = new Border { ClipToBounds = true }, smallHost = new Border { ClipToBounds = true, Height = 0, Opacity = 0 };
        bool compact;
        BitmapSource backdropArt;
        bool backdropShown;
        readonly TranslateTransform slide = new TranslateTransform();
        DateTime loadedAt;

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
            ink = light ? Tone(228, 0) : Tone(255, 255);
            soft = light ? Tone(185, 0) : Tone(215, 255); // stronger than usual: it sits on the cover
            faint = light ? Tone(15, 0) : Tone(21, 255);
            hover = light ? Tone(9, 0) : Tone(15, 255);
            stroke = light ? Tone(15, 0) : Tone(18, 255);
            control = light ? Tone(179, 255) : Tone(15, 255);
            accent = new SolidColorBrush(SystemAccent(light));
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

            flatTemplate = FlatTemplate(4, i);
            roundTemplate = FlatTemplate(20, (byte)(light ? 255 : 0));
            flat = b => { b.Template = flatTemplate; b.Background = Brushes.Transparent; b.Foreground = ink; b.Cursor = Cursors.Hand; b.HorizontalContentAlignment = HorizontalAlignment.Stretch; };

            // Header
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 6) };
            AddTab(header, "Home", () => ShowRequest("Home", "home", null));
            AddTab(header, "Playlists", () => ShowRequest("Playlists", "playlists", null));
            AddTab(header, "Search", ShowSearch);
            AddTab(header, "Queue", () => { pageSong = media.Id; ShowRequest("Queue", "queue", null); });
            AddTab(header, "Lyrics", () => { pageSong = media.Id; ShowRequest("Lyrics", "lyrics", null); });

            query.BorderThickness = new Thickness(0);
            query.Background = Brushes.Transparent;
            query.Foreground = query.CaretBrush = ink;
            query.VerticalContentAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(query, "Search YouTube Music");
            query.KeyDown += (s, e) => { if (e.Key == Key.Enter) RunSearch(query.Text.Trim()); };
            var glass = Glyph("\uE721", 13, soft);
            glass.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(glass, Dock.Left);
            var searchRow = new DockPanel();
            searchRow.Children.Add(glass);
            searchRow.Children.Add(query);
            searchBox = new Border { Background = control, BorderBrush = stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Height = 34, Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(16, 2, 16, 6), Child = searchRow, Visibility = Visibility.Collapsed };
            // Windows text boxes get an accent line underneath while you type.
            query.GotKeyboardFocus += (s, e) => { searchBox.BorderBrush = accent; searchBox.BorderThickness = new Thickness(0, 0, 0, 2); };
            query.LostKeyboardFocus += (s, e) => { searchBox.BorderBrush = stroke; searchBox.BorderThickness = new Thickness(1); };

            scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

            colors = new PanelColors { Ink = ink, Soft = soft, Faint = light ? Tone(38, 0) : Tone(52, 255), Light = light };
            var solidRound = FlatTemplate(26, (byte)(255 - i));
            bigPlayer = new PlayerView(true, media, link, colors, IconButton, solidRound);
            smallPlayer = new PlayerView(false, media, link, colors, IconButton, solidRound);
            bigHost.Child = bigPlayer.Root;
            smallHost.Child = smallPlayer.Root;
            var hero = new StackPanel();
            hero.Children.Add(bigHost);
            hero.Children.Add(smallHost);

            // Clicking something half off-screen shouldn't jolt the page (and shrink the player);
            // keyboard users still get scrolled to what they move to.
            body.RequestBringIntoView += (s, e) => { if (Mouse.LeftButton == MouseButtonState.Pressed || !body.IsKeyboardFocusWithin) e.Handled = true; };

            // Scrolling the page shrinks the big player; scrolling back to the top brings it back.
            scroll.ScrollChanged += (s, e) =>
            {
                if (e.VerticalChange == 0 && e.ExtentHeightChange == 0) return;
                if (!compact && scroll.VerticalOffset > 12) SetCompact(true);
                else if (compact && scroll.VerticalOffset <= 0 && e.VerticalChange < 0) SetCompact(false);
            };

            var dock = new DockPanel();
            DockPanel.SetDock(hero, Dock.Top);
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(searchBox, Dock.Top);
            dock.Children.Add(hero);
            dock.Children.Add(header);
            dock.Children.Add(searchBox);
            dock.Children.Add(scroll);

            var root = new Grid { RenderTransform = slide };
            root.Children.Add(backdrop);
            root.Children.Add(dock);
            Content = root;

            Deactivated += (s, e) => { Log.Info("Panel closed: another window became active"); Hide(); };
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) Hide();
                if (e.Key == Key.Back && !query.IsKeyboardFocused) GoBack();
            };
            Closing += (s, e) => { if (!closingForGood) { e.Cancel = true; Hide(); } };

            var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            tick.Tick += (s, e) => { (compact ? smallPlayer : bigPlayer).RenderTime(); };
            IsVisibleChanged += (s, e) => { if (IsVisible) tick.Start(); else tick.Stop(); };
            Action changed = () => { if (IsVisible) RenderPlayer(); };
            media.Changed += changed;
            link.ConnectionChanged += LinkChanged;
            Closed += (s, e) => { tick.Stop(); media.Changed -= changed; link.ConnectionChanged -= LinkChanged; };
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
            if (compact && scroll.VerticalOffset <= 0) SetCompact(false);
            Show();
            bool front = Activate();
            Log.Info("Panel opened" + (front ? "" : " (Windows kept another window in front)"));
            if (SystemParameters.ClientAreaAnimation)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }
            RenderPlayer();
            // Keep the page you left, unless it has gone stale. The queue changes most, so always refresh that.
            bool stale = shownPage == null || DateTime.Now - loadedAt > TimeSpan.FromMinutes(10);
            if (currentTab == null) Open("Home");
            else if (back.Count == 0 && (currentTab == "Queue" || currentTab != "Search" && stale)) Open(currentTab);
        }

        // ---- Pages ---------------------------------------------------------------------------------

        readonly Dictionary<string, Action> tabActions = new Dictionary<string, Action>();

        void AddTab(Panel header, string name, Action open)
        {
            var mark = new Border { Width = 16, Height = 3, CornerRadius = new CornerRadius(1.5), Background = accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            var face = new Grid { Height = 36 };
            face.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            face.Children.Add(mark);
            var b = new Button { Content = face, Padding = new Thickness(12, 0, 12, 0) };
            flat(b);
            AutomationProperties.SetName(b, name);
            tabMarks[name] = mark;
            b.Click += (s, e) => Open(name);
            tabs[name] = b;
            tabActions[name] = open;
            header.Children.Add(b);
        }

        void Open(string tab)
        {
            currentTab = tab;
            back.Clear();
            foreach (var t in tabs)
            {
                t.Value.Foreground = t.Key == tab ? ink : soft;
                tabMarks[t.Key].Visibility = t.Key == tab ? Visibility.Visible : Visibility.Hidden;
            }
            searchBox.Visibility = tab == "Search" ? Visibility.Visible : Visibility.Collapsed;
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
            body.Children.Add(new TextBlock { Text = words, FontSize = 20, FontWeight = FontWeights.SemiBold, LineHeight = 30, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 10, 8, 16) });
            if (source.Length > 0) body.Children.Add(new TextBlock { Text = source, FontSize = 11.5, Foreground = soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 8) });
        }

        string shownPage;

        void Clear(string page)
        {
            body.Children.Clear();
            if (page != shownPage || page != "queue") scroll.ScrollToTop();
            shownPage = page;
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
            var b = new Button { Content = Columns(new[] { picture, words, end }, 1), Padding = new Thickness(5) };
            flat(b);
            if (now)
            {
                b.Background = hover;
                picture.Children.Add(new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = accent, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-5, 0, 0, 0) });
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
            // The wheel should move the page, not get stuck on a row of cards.
            strip.PreviewMouseWheel += (s, e) =>
            {
                e.Handled = true;
                if (Keyboard.Modifiers == ModifierKeys.Shift) strip.ScrollToHorizontalOffset(strip.HorizontalOffset - e.Delta);
                else scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
            };
            const double step = (CardSize + 10) * 2;
            var head = Heading(heading);
            var left = IconButton("\uE76B", "Scroll " + heading + " left", 10, () => strip.ScrollToHorizontalOffset(strip.HorizontalOffset - step));
            var right = IconButton("\uE76C", "Scroll " + heading + " right", 10, () => strip.ScrollToHorizontalOffset(strip.HorizontalOffset + step));
            left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Bottom;
            body.Children.Add(Columns(new UIElement[] { head, left, right }, 0));
            body.Children.Add(strip);
        }

        const double CardSize = 138;

        Border Cover(string url, double size, string glyph)
        {
            var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size > 60 ? 8 : 4), Background = faint, Child = Glyph(glyph, size / 3, soft) };
            RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.HighQuality);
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

        // Hidden until the pointer or keyboard reaches the item.
        static void ShowOnHover(Button owner, UIElement extra)
        {
            Action update = () => extra.Opacity = owner.IsMouseOver || owner.IsKeyboardFocusWithin ? 1 : 0;
            extra.Visibility = Visibility.Visible;
            owner.MouseEnter += (s, e) => update();
            owner.MouseLeave += (s, e) => update();
            owner.IsKeyboardFocusWithinChanged += (s, e) => update();
            update();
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
                if (media.IsPlaying && SystemParameters.ClientAreaAnimation)
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(380 + n * 110)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            }
            return row;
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
            if (SystemParameters.ClientAreaAnimation)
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
                var b = Pill("Play all", () => Play(all, 0));
                b.HorizontalAlignment = HorizontalAlignment.Left;
                b.Margin = new Thickness(0, 10, 0, 0);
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
            var b = new Button { Content = text, Padding = new Thickness(16, 0, 16, 0), Height = 32, Margin = new Thickness(4, 0, 4, 6), HorizontalAlignment = HorizontalAlignment.Center };
            flat(b);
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
            // Nothing playing: an empty big cover would only waste space.
            if (!media.HasMedia && !compact) SetCompact(true);
            else if (media.HasMedia && compact && scroll.VerticalOffset <= 0) SetCompact(false);
            // The moving bars in the queue stop and start with the music.
            if (currentTab == "Queue" && back.Count == 0 && wasPlaying != media.IsPlaying && media.Id == pageSong && current != null) current();
            wasPlaying = media.IsPlaying;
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
            var layer = new Border
            {
                Background = art == null ? (Brush)Brushes.Transparent : new ImageBrush(Images.Wash(art, Light, 40, 68)) { Stretch = Stretch.Fill },
                Opacity = backdrop.Children.Count == 0 || !SystemParameters.ClientAreaAnimation ? 1 : 0,
            };
            backdrop.Children.Add(layer);
            if (layer.Opacity == 1) { while (backdrop.Children.Count > 1) backdrop.Children.RemoveAt(0); return; }
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450));
            fade.Completed += (s, e) => { while (backdrop.Children.Count > 1 && backdrop.Children[0] != layer) backdrop.Children.RemoveAt(0); };
            layer.BeginAnimation(OpacityProperty, fade);
        }

        // Big player at the top, or the one-line player while you browse.
        void SetCompact(bool on)
        {
            compact = on;
            double bigHeight = Measure(bigPlayer.Root), smallHeight = Measure(smallPlayer.Root);
            var time = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 220 : 0);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            // Start from the size on screen now: the big player begins at its natural height.
            bigHost.BeginAnimation(HeightProperty, new DoubleAnimation(bigHost.ActualHeight, on ? 0 : bigHeight, time) { EasingFunction = ease });
            bigHost.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 0 : 1, time));
            smallHost.BeginAnimation(HeightProperty, new DoubleAnimation(smallHost.ActualHeight, on ? smallHeight : 0, time) { EasingFunction = ease });
            smallHost.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time));
            (on ? smallPlayer : bigPlayer).RenderTime();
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
