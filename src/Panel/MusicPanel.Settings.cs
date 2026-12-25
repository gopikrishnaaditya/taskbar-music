using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NowPlayingWidget
{
    // Settings, switching between apps, and what the panel shows without the built-in player.
    partial class MusicPanel
    {
        readonly StackPanel musicTabs = new StackPanel { Orientation = Orientation.Horizontal };
        readonly TextBlock sourceName = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 8, 0), Visibility = Visibility.Collapsed };
        readonly Button settingsButton;
        bool tabsShown = true;
        string sourceShown, appsShown;

        string HomeTab { get { return tabsShown ? "Home" : "Source"; } }
        string SourceText { get { return media.HasMedia ? "Playing " + media.Where : "Nothing playing"; } }

        // Home, Playlists and the rest belong to the built-in player.
        void SyncTabs()
        {
            sourceName.Text = SourceText;
            sourceName.Foreground = ink;
            bool want = Settings.Player;
            if (want == tabsShown) return;
            tabsShown = want;
            musicTabs.Visibility = want ? Visibility.Visible : Visibility.Collapsed;
            sourceName.Visibility = want ? Visibility.Collapsed : Visibility.Visible;
            if (currentTab == "Settings") return; // the right page opens when you leave Settings
            if (IsVisible) Open(HomeTab);
            else { currentTab = null; current = null; }
        }

        public void OpenSettings() { if (currentTab != "Settings") Open("Settings"); }

        void ShowSource()
        {
            current = ShowSource;
            sourceShown = SourceText;
            loadId++; // a YouTube Music page may still be loading
            Message((media.HasMedia ? "You can control this from here." : "Play something in any app and it shows up here.") + " For mixes, playlists, search and lyrics, play YouTube Music in the widget itself.", "Use YouTube Music here", () => Settings.UsePlayer(true));
        }

        // ---- Switching between apps ----------------------------------------------------------------

        void ShowSources(FrameworkElement at)
        {
            var list = new StackPanel { Width = 280 };
            var popup = new Popup { PlacementTarget = at, Placement = PlacementMode.Top, VerticalOffset = -6, StaysOpen = false, AllowsTransparency = true };
            foreach (var s in media.Sources)
            {
                string key = s.Key;
                list.Children.Add(Choice(s.Name, (s.Playing ? "Playing" : "Paused") + (s.Title.Length > 0 ? ": " + s.Title : ""), s.Shown, () => { popup.IsOpen = false; media.Pick(key); }));
            }
            popup.Child = new Border
            {
                Child = list, Padding = new Thickness(4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = stroke,
                Background = new SolidColorBrush(Light ? Color.FromRgb(249, 249, 251) : Color.FromRgb(44, 44, 50))
            };
            System.Windows.Documents.TextElement.SetForeground(popup.Child, ink);
            popup.Opened += (s, e) => { if (list.Children.Count > 0) ((UIElement)list.Children[0]).Focus(); };
            popup.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; } };
            popup.IsOpen = true;
        }

        // ---- Settings ------------------------------------------------------------------------------

        static string AppsText(MediaSource media) { return string.Join("|", media.Apps.Select(a => a.Key)); }

        void ShowSettings()
        {
            current = ShowSettings;
            loadId++;
            StopRecording();
            double at = shownPage == "settings" ? scroll.VerticalOffset : -1;
            Clear("settings");

            var music = new List<UIElement> { Switch("Play it in this widget", "Mixes, playlists, search, queue and lyrics", Settings.Player, () => Settings.UsePlayer(!Settings.Player)) };
            if (link.Player != null) music.Add(PlayerRow());
            Section("YouTube Music", music);

            appsShown = AppsText(media);
            var apps = new List<UIElement>();
            foreach (var app in media.Apps)
            {
                string key = app.Key, name = app.Value;
                bool shown = !Settings.IsHidden(key);
                apps.Add(Switch(name, Browsers.IsBrowser(key) ? "Music in all of its tabs" : "", shown, () => Settings.Hide(key, name, shown)));
            }
            if (apps.Count == 0) apps.Add(SettingRow("No other apps yet", "Play music in any app and it shows up in the widget too", null));
            Section("Show music from", apps);

            Section("Taskbar widget", new List<UIElement>
            {
                SizeChoice("full", "Full", "Cover, song and all controls", 84),
                SizeChoice("compact", "Compact", "Cover, song and playback", 56),
                SizeChoice("cover", "Cover only", "Middle-click plays and pauses", 14)
            });

            var bars = Native.Taskbars();
            if (bars.Count > 1)
            {
                var screens = new List<UIElement>();
                bool any = bars.Any(b => !b.Main && b.Screen == Settings.Screen);
                int n = 1;
                foreach (var b in bars)
                {
                    string screen = b.Main ? "" : b.Screen;
                    screens.Add(Choice(b.Main ? "Main screen" : "Screen " + ++n, "", b.Main ? !any : screen == Settings.Screen, () => Settings.ShowOn(screen)));
                }
                Section("Show the widget on", screens);
            }

            Section("General", new List<UIElement> { ShortcutRow(), Switch("Start with Windows", "", Startup.Enabled, () => { Startup.Enabled = !Startup.Enabled; ShowSettings(); }) });

            if (at >= 0) { scroll.UpdateLayout(); scroll.ScrollToVerticalOffset(at); }
        }

        // Like Windows' own Settings: a small heading over one card, with a line between its rows.
        void Section(string name, List<UIElement> rows)
        {
            body.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, body.Children.Count == 0 ? 8 : 18, 6, 6) });
            var all = new StackPanel();
            foreach (var row in rows)
            {
                if (all.Children.Count > 0) all.Children.Add(new Border { Height = 1, Background = stroke });
                all.Children.Add(row);
            }
            body.Children.Add(Card(all));
        }

        StackPanel Words(string name, string about)
        {
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = name, FontSize = 14, Foreground = ink, TextTrimming = TextTrimming.CharacterEllipsis });
            if (about.Length > 0) words.Children.Add(new TextBlock { Text = about, FontSize = 12, Foreground = soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
            return words;
        }

        FrameworkElement SettingRow(string name, string about, FrameworkElement end)
        {
            var words = Words(name, about);
            if (end == null) end = new Border();
            else end.Margin = new Thickness(12, 0, 0, 0);
            var row = Columns(new UIElement[] { words, end }, 0);
            row.Margin = new Thickness(14, 10, 14, 10);
            row.MinHeight = 32;
            return row;
        }

        Button Pressable(FrameworkElement content, string name, Action choose)
        {
            var b = new Button { Content = content, Padding = new Thickness(0) };
            flat(b);
            AutomationProperties.SetName(b, name);
            b.Click += (s, e) => choose();
            return b;
        }

        // A Windows 11 on/off switch; the whole row can be clicked.
        Button Switch(string name, string about, bool on, Action choose)
        {
            var track = new Border
            {
                Width = 40, Height = 20, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
                Background = on ? accent : Brushes.Transparent, BorderBrush = on ? accent : soft,
                Child = new Ellipse { Width = 12, Height = 12, Fill = on ? onAccent : soft, HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(3, 0, 3, 0) }
            };
            return Pressable(SettingRow(name, about, track), name + (on ? ", on" : ", off"), choose);
        }

        // With a small drawing of how wide it is.
        Button SizeChoice(string size, string name, string about, double width)
        {
            var parts = new Grid();
            parts.Children.Add(new Border { Width = 14, CornerRadius = new CornerRadius(3), Background = soft, HorizontalAlignment = HorizontalAlignment.Left });
            if (width > 14)
            {
                var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(19, 0, 16, 0) };
                lines.Children.Add(new Border { Height = 2, Background = soft });
                lines.Children.Add(new Border { Height = 2, Background = colors.Faint, Margin = new Thickness(0, 2, 8, 0) });
                parts.Children.Add(lines);
                parts.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = soft, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 0) });
            }
            var drawing = new Border { Width = width + 2, Height = 16, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = colors.Faint, Child = parts, VerticalAlignment = VerticalAlignment.Center };
            return Choice(name, about, Settings.Size == size, () => Settings.UseSize(size), drawing);
        }

        Button Choice(string name, string about, bool on, Action choose, UIElement end = null)
        {
            var mark = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            mark.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = on ? accent : Brushes.Transparent, BorderBrush = on ? accent : soft, BorderThickness = new Thickness(1) });
            if (on) mark.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = onAccent });
            var row = Columns(new UIElement[] { mark, Words(name, about), end ?? new Border() }, 1);
            row.Margin = new Thickness(12, 8, 12, 8);
            return Pressable(row, name + (on ? ", selected" : ""), choose);
        }

        // Signing in to the built-in player, or looking at it.
        UIElement PlayerRow()
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            bool signedIn = link.Player.SignedIn;
            var open = Push(signedIn ? "Open the player" : "Open", link.Player.Open);
            open.ToolTip = "Show YouTube Music's own page";
            open.Margin = new Thickness(0);
            buttons.Children.Add(open);
            if (!signedIn) { var signIn = Push("Sign in", link.Player.SignIn, true); signIn.Margin = new Thickness(8, 0, 0, 0); buttons.Children.Add(signIn); }
            return SettingRow(signedIn ? "Signed in" : "Not signed in", signedIn ? "" : "On Google's own page", buttons);
        }

        // ---- The keyboard shortcut -----------------------------------------------------------------

        bool recording; // waiting for you to press the new shortcut
        void StopRecording() { if (recording) { recording = false; Hotkey.Stop(); } }

        UIElement ShortcutRow()
        {
            string keys = Settings.Hotkey;
            var about = new TextBlock { FontSize = 12, Foreground = soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            Action<string> say = text => { about.Text = text; about.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; };
            var caps = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            ShowKeys(caps, keys);
            say(keys.Length == 0 ? "Off" : Hotkey.Taken ? "Another program already uses this. Pick a different one." : "");
            var words = Words("Open this panel with", "");
            words.Children.Add(caps);
            TextBlock sign = null;
            if (Hotkey.Taken && keys.Length > 0)
            {
                about.Foreground = new SolidColorBrush(Light ? Color.FromRgb(157, 93, 0) : Color.FromRgb(252, 225, 0)); // Windows' own caution colour
                sign = Glyph("\uE7BA", 12, about.Foreground);
                sign.Margin = new Thickness(0, 7, 6, 0);
                sign.VerticalAlignment = VerticalAlignment.Top;
                words.Children.Add(Columns(new UIElement[] { sign, about }, 1));
            }
            else words.Children.Add(about);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var change = Push("Change", () =>
            {
                recording = true;
                about.Foreground = soft;
                if (sign != null) sign.Visibility = Visibility.Collapsed;
                buttons.Children.Clear();
                buttons.Children.Add(Push("Cancel", ShowSettings));
                ShowKeys(caps, "");
                say("Press the new keys");
                Hotkey.Listen((held, key) =>
                {
                    if (key == Key.Escape && held == ModifierKeys.None) { ShowSettings(); return; }
                    string pressed = Hotkey.Describe(held, key);
                    if (pressed.Length > 0) { StopRecording(); Settings.UseHotkey(pressed); ShowSettings(); return; } // drawn last, when it is known whether the keys were free
                    ShowKeys(caps, Hotkey.Names(held));
                    say(key != Key.None ? "Add Win, Ctrl or Alt to that key" : held == ModifierKeys.None ? "Press the new keys" : "and one more key");
                });
            });
            buttons.Children.Add(change);
            if (keys.Length > 0)
            {
                var off = IconButton("\uE711", "Turn the shortcut off", 11, () => Settings.UseHotkey(""));
                off.ToolTip = "Turn off";
                off.Foreground = soft;
                off.Width = off.Height = 32;
                buttons.Children.Add(off);
            }
            var row = Columns(new UIElement[] { words, buttons }, 0);
            row.Margin = new Thickness(14, 10, 14, 10);
            return row;
        }

        // Keys drawn as key caps.
        void ShowKeys(Panel caps, string keys)
        {
            caps.Children.Clear();
            foreach (string key in keys.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries))
                caps.Children.Add(new Border
                {
                    Height = 26, MinWidth = 28, Padding = new Thickness(8, 0, 8, 1), Margin = new Thickness(0, 0, 4, 0), CornerRadius = new CornerRadius(4),
                    Background = control, BorderBrush = colors.Faint, BorderThickness = new Thickness(1, 1, 1, 2),
                    Child = new TextBlock { Text = key == "Plus" ? "+" : key, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                });
            caps.Visibility = caps.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        Border Card(UIElement content)
        {
            return new Border { Child = content, Background = control, BorderBrush = stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(6, 0, 6, 0) };
        }
    }
}
