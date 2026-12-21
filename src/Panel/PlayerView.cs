using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace NowPlayingWidget
{
    // Colours for text and controls drawn over the blurred cover.
    class PanelColors
    {
        public Brush Ink, Soft, Faint;
        public bool Light;
    }

    // The now-playing controls. The panel shows a big form (large cover, centred) when it opens
    // and a compact one (one row) once you scroll; both are kept up to date.
    class PlayerView
    {
        static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        readonly bool big;
        readonly MediaSource media;
        readonly PanelColors colors;
        readonly Border cover;
        readonly TextBlock title, artist, elapsed, total;
        readonly Grid seek = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        readonly Border seekFill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Border knob = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Button like, play, previous, next, shuffle, repeat;
        BitmapSource shownArt;
        bool artShown, seeking;

        public FrameworkElement Root { get; private set; }

        public PlayerView(bool big, MediaSource media, BrowserLink link, PanelColors colors,
                          Func<string, string, double, Action, Button> iconButton, ControlTemplate solidRound)
        {
            this.big = big;
            this.media = media;
            this.colors = colors;

            double coverSize = big ? 224 : 48;
            cover = new Border { Width = coverSize, Height = coverSize, CornerRadius = new CornerRadius(big ? 8 : 4) };
            RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);
            if (big) cover.Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Direction = 270, Opacity = 0.35 };
            title = new TextBlock { FontSize = big ? 20 : 14, FontWeight = FontWeights.SemiBold, Foreground = colors.Ink, TextTrimming = TextTrimming.CharacterEllipsis };
            artist = new TextBlock { FontSize = big ? 13 : 12, Foreground = colors.Soft, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, big ? 2 : 0, 0, 0) };
            elapsed = new TextBlock { FontSize = 12, Width = 42, Foreground = colors.Soft, VerticalAlignment = VerticalAlignment.Center };
            total = new TextBlock { FontSize = 12, Width = 42, Foreground = colors.Soft, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };

            like = iconButton("\uEB51", "Like", 17, () => link.Command("like"));
            shuffle = iconButton("\uE8B1", "Shuffle", 15, () => link.Command("shuffle"));
            previous = iconButton("\uE892", "Previous song", big ? 19 : 15, media.Previous);
            play = iconButton("\uF5B0", "Play song", big ? 19 : 15, media.Toggle);
            next = iconButton("\uE893", "Next song", big ? 19 : 15, media.Next);
            repeat = iconButton("\uE8EE", "Repeat", 15, () => link.Command("repeat"));
            play.Template = solidRound;
            play.Width = play.Height = big ? 52 : 36;
            play.Background = colors.Ink;
            play.Foreground = colors.Light ? Brushes.White : Brushes.Black;

            BuildSeek();
            Root = big ? BuildBig() : BuildCompact();
        }

        FrameworkElement BuildBig()
        {
            cover.HorizontalAlignment = HorizontalAlignment.Center;
            title.TextAlignment = artist.TextAlignment = TextAlignment.Center;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            words.Children.Add(title);
            words.Children.Add(artist);
            // Like sits beside the title; an empty column on the left keeps the title centred.
            var heading = Row(new UIElement[] { new Border { Width = 34 }, words, like }, 1);
            heading.Margin = new Thickness(0, 20, 0, 0);

            var timeline = Row(new UIElement[] { elapsed, seek, total }, 1);
            timeline.Margin = new Thickness(0, 14, 0, 6);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var b in new[] { shuffle, previous, play, next, repeat }) { b.Margin = new Thickness(10, 0, 10, 0); buttons.Children.Add(b); }

            var all = new StackPanel { Margin = new Thickness(24, 24, 24, 14) };
            all.Children.Add(cover);
            all.Children.Add(heading);
            all.Children.Add(timeline);
            all.Children.Add(buttons);
            return all;
        }

        FrameworkElement BuildCompact()
        {
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
            words.Children.Add(title);
            words.Children.Add(artist);
            foreach (var b in new[] { previous, play, next }) b.Margin = new Thickness(2, 0, 2, 0);
            var row = Row(new UIElement[] { cover, words, like, previous, play, next }, 1);
            var all = new StackPanel { Margin = new Thickness(14, 10, 14, 4) };
            all.Children.Add(row);
            seek.Margin = new Thickness(0, 6, 0, 0);
            all.Children.Add(seek);
            return all;
        }

        void BuildSeek()
        {
            double line = big ? 4 : 3;
            seek.Height = big ? 20 : 12;
            seek.Children.Add(new Border { Height = line, CornerRadius = new CornerRadius(2), Background = colors.Faint });
            seekFill.Height = line;
            seekFill.Background = colors.Ink;
            seek.Children.Add(seekFill);
            if (big)
            {
                knob.Background = colors.Ink;
                seek.Children.Add(knob);
            }
            seek.MouseLeftButtonDown += (s, e) => { if (media.CanSeek && media.Duration > TimeSpan.Zero) { seeking = true; seek.CaptureMouse(); DrawSeek(Share(e)); } };
            seek.MouseMove += (s, e) => { if (seeking) DrawSeek(Share(e)); };
            seek.MouseLeftButtonUp += (s, e) =>
            {
                if (!seeking) return;
                double share = Share(e);
                seeking = false;
                seek.ReleaseMouseCapture();
                media.Seek(media.Duration.TotalSeconds * share);
            };
            seek.LostMouseCapture += (s, e) => seeking = false;
            AutomationProperties.SetName(seek, "Song position");
        }

        double Share(MouseEventArgs e) { return seek.ActualWidth <= 0 ? 0 : Math.Max(0, Math.Min(1, e.GetPosition(seek).X / seek.ActualWidth)); }

        void DrawSeek(double share)
        {
            seekFill.Width = Math.Max(0, seek.ActualWidth * share);
            knob.Margin = new Thickness(Math.Max(0, (seek.ActualWidth - knob.Width) * share), 0, 0, 0);
            if (seeking) elapsed.Text = TaskbarWidget.Clock(TimeSpan.FromSeconds(media.Duration.TotalSeconds * share));
        }

        public void RenderTime()
        {
            if (seeking) return;
            bool known = media.HasMedia && media.Duration > TimeSpan.Zero;
            elapsed.Text = known ? TaskbarWidget.Clock(media.Position) : "";
            total.Text = known ? TaskbarWidget.Clock(media.Duration) : "";
            DrawSeek(known ? media.Position.TotalSeconds / media.Duration.TotalSeconds : 0);
        }

        public void Render()
        {
            title.Text = media.HasMedia ? media.Title : "Nothing playing";
            artist.Text = media.HasMedia ? media.Artist : "Pick a song to start";
            if (!artShown || !ReferenceEquals(shownArt, media.Art))
            {
                artShown = true;
                shownArt = media.Art;
                cover.Background = media.Art == null ? colors.Faint : new ImageBrush(media.Art) { Stretch = Stretch.UniformToFill };
                cover.Child = media.Art == null
                    ? new TextBlock { Text = "\uE8D6", FontFamily = Icons, FontSize = big ? 56 : 18, Foreground = colors.Soft, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : null;
            }
            play.Content = media.IsPlaying ? "\uF8AE" : "\uF5B0";
            AutomationProperties.SetName(play, media.IsPlaying ? "Pause song" : "Play song");
            play.IsEnabled = media.HasMedia;
            previous.IsEnabled = media.CanPrevious;
            next.IsEnabled = media.CanNext;
            like.Visibility = media.CanLike ? Visibility.Visible : big ? Visibility.Hidden : Visibility.Collapsed;
            like.Content = media.Liked ? "\uEB52" : "\uEB51";
            AutomationProperties.SetName(like, media.Liked ? "Remove like" : "Like");
            shuffle.IsEnabled = repeat.IsEnabled = media.CanShuffle;
            shuffle.Foreground = media.Shuffle ? colors.Ink : colors.Soft;
            shuffle.Background = media.Shuffle ? colors.Faint : Brushes.Transparent;
            AutomationProperties.SetName(shuffle, media.Shuffle ? "Turn shuffle off" : "Shuffle");
            bool one = media.Repeat == "ONE", all = media.Repeat == "ALL";
            repeat.Content = one ? "\uE8ED" : "\uE8EE";
            repeat.Foreground = one || all ? colors.Ink : colors.Soft;
            repeat.Background = one || all ? colors.Faint : Brushes.Transparent;
            AutomationProperties.SetName(repeat, one ? "Repeat: this song" : all ? "Repeat: all" : "Repeat: off");
            RenderTime();
        }

        static Grid Row(UIElement[] cells, int wide)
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
    }
}
