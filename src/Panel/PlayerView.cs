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

        const double BigCover = 232;
        readonly bool big;
        readonly MediaSource media;
        readonly PanelColors colors;
        readonly Action onExpand;
        readonly Border cover;
        readonly TextBlock title, artist, elapsed, total;
        readonly Grid seek = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        readonly Border seekFill = new Border { CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Border knob = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(0.5, 0.5) };
        readonly ScaleTransform knobScale = new ScaleTransform(1, 1);
        readonly Button like, play, previous, next, shuffle, repeat;
        readonly Button sources, mute;
        readonly TextBlock sourceName;
        readonly FrameworkElement sourceMore;
        readonly Slider volume;
        readonly StackPanel volumeRow;
        bool showingVolume;
        BitmapSource shownArt;
        bool artShown, seeking;

        public FrameworkElement Root { get; private set; }

        public PlayerView(bool big, MediaSource media, PanelColors colors,
                          Func<string, string, double, Action, Button> iconButton, ControlTemplate solidRound,
                          Action onExpand = null, Action<FrameworkElement> onSources = null)
        {
            this.big = big;
            this.media = media;
            this.colors = colors;
            this.onExpand = onExpand;

            double coverSize = big ? BigCover : 46;
            cover = new Border
            {
                Width = coverSize,
                Height = coverSize,
                CornerRadius = new CornerRadius(big ? 10 : 6),
                BorderThickness = new Thickness(1),
                BorderBrush = Frozen(colors.Light ? (byte)28 : (byte)42, colors.Light ? (byte)0 : (byte)255)
            };
            RenderOptions.SetBitmapScalingMode(cover, big ? BitmapScalingMode.HighQuality : BitmapScalingMode.Linear);
            title = new TextBlock { FontSize = big ? 20 : 14, FontWeight = FontWeights.SemiBold, Foreground = colors.Ink, TextTrimming = TextTrimming.CharacterEllipsis };
            artist = new TextBlock { FontSize = big ? 14 : 12, Foreground = colors.Soft, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, big ? 2 : 1, 0, 0) };
            elapsed = new TextBlock { FontSize = 12, Foreground = colors.Soft, VerticalAlignment = VerticalAlignment.Center };
            total = new TextBlock { FontSize = 12, Foreground = colors.Soft, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
            elapsed.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
            total.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;

            like = iconButton("\uEB51", "Like", big ? 16 : 15, media.Like);
            shuffle = iconButton("\uE8B1", "Shuffle", 15, media.Shuffle);
            previous = iconButton("\uE892", "Previous song", big ? 18 : 14, media.Previous);
            play = iconButton("\uF5B0", "Play song", big ? 19 : 14, media.Toggle);
            next = iconButton("\uE893", "Next song", big ? 18 : 14, media.Next);
            repeat = iconButton("\uE8EE", "Repeat", 15, media.NextRepeat);
            like.ToolTip = "Like";
            shuffle.ToolTip = "Shuffle";
            previous.ToolTip = "Previous";
            play.ToolTip = "Play / Pause";
            next.ToolTip = "Next";
            repeat.ToolTip = "Repeat";
            play.Template = solidRound;
            play.Width = play.Height = big ? 52 : 34;
            play.Background = colors.Ink;
            play.Foreground = colors.Light ? Brushes.White : Brushes.Black;

            if (big)
            {
                // Where it plays, and its volume.
                sourceName = new TextBlock { FontSize = 12, Foreground = colors.Soft, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 130 };
                sourceMore = new TextBlock { Text = "\uE70D", FontFamily = Icons, FontSize = 9, Foreground = colors.Soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 1, 0, 0) };
                var where = new StackPanel { Orientation = Orientation.Horizontal };
                where.Children.Add(sourceName);
                where.Children.Add(sourceMore);
                sources = iconButton("", "Switch app", 12, () => onSources(sources));
                sources.Content = where;
                sources.FontFamily = SystemFonts.MessageFontFamily;
                sources.Width = double.NaN;
                sources.Padding = new Thickness(8, 0, 8, 0);

                mute = iconButton("\uE767", "Mute", 14, () => media.SetVolume(media.Volume, !media.Muted));
                volume = new Slider { Minimum = 0, Maximum = 100, Width = 92, SmallChange = 5, LargeChange = 10, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Template = VolumeTemplate(), Foreground = colors.Ink, Background = colors.Faint, Cursor = Cursors.Hand };
                AutomationProperties.SetName(volume, "Volume");
                volume.ValueChanged += (s, e) => { if (!showingVolume) media.SetVolume((int)Math.Round(volume.Value), false); };
                volumeRow = new StackPanel { Orientation = Orientation.Horizontal };
                volumeRow.Children.Add(mute);
                volumeRow.Children.Add(volume);
            }
            BuildSeek();
            Root = big ? BuildBig() : BuildCompact();
        }

        FrameworkElement BuildBig()
        {
            cover.HorizontalAlignment = HorizontalAlignment.Center;
            // Cache the drop shadow separately so scrolling never re-blurs the big cover each frame.
            var shadow = new Border
            {
                Width = BigCover, Height = BigCover, CornerRadius = new CornerRadius(10), Background = Brushes.Black, Opacity = colors.Light ? 0.28 : 0.44,
                Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 7, Direction = 270, Opacity = 1 }
            };
            var coverHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, Width = BigCover, Height = BigCover };
            coverHost.Children.Add(shadow);
            coverHost.Children.Add(cover);
            title.TextAlignment = artist.TextAlignment = TextAlignment.Center;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            words.Children.Add(title);
            words.Children.Add(artist);
            // Like sits beside the title; an empty column on the left keeps the title centred.
            var heading = Row(new UIElement[] { new Border { Width = 34 }, words, like }, 1);
            heading.Margin = new Thickness(0, 18, 0, 0);

            // The line runs edge to edge, with the times tucked under its ends.
            var timeline = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            timeline.Children.Add(seek);
            timeline.Children.Add(Row(new UIElement[] { elapsed, new Border(), total }, 1));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var b in new[] { shuffle, previous, play, next, repeat }) { b.Margin = new Thickness(10, 0, 10, 0); buttons.Children.Add(b); }

            var all = new StackPanel { Margin = new Thickness(24, 22, 24, 12) };
            all.Children.Add(coverHost);
            all.Children.Add(heading);
            all.Children.Add(timeline);
            all.Children.Add(buttons);
            var last = Row(new UIElement[] { sources, new Border(), volumeRow }, 1);
            last.Margin = new Thickness(-8, 8, 0, 0);
            all.Children.Add(last);
            return all;
        }

        // A thin line like the song's, with a knob; WPF's own slider brings the keyboard and screen readers along.
        static ControlTemplate VolumeTemplate()
        {
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
@"<ControlTemplate TargetType='Slider' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Grid Background='Transparent' Height='24'>
    <Border Height='4' CornerRadius='2' Background='{TemplateBinding Background}'/>
    <Track x:Name='PART_Track'>
      <Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'>
        <Grid Background='Transparent'><Border Height='4' CornerRadius='2' Background='{Binding Foreground, RelativeSource={RelativeSource AncestorType=Slider}}'/></Grid></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>
      <Track.Thumb><Thumb Width='12' Height='12' Focusable='False'><Thumb.Template><ControlTemplate TargetType='Thumb'>
        <Ellipse Fill='{Binding Foreground, RelativeSource={RelativeSource AncestorType=Slider}}'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
    </Track>
  </Grid>
</ControlTemplate>");
        }

        FrameworkElement BuildCompact()
        {
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 8, 0) };
            words.Children.Add(title);
            words.Children.Add(artist);

            // Clicking the cover or title/artist smoothly expands the full player.
            var infoHit = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Padding = new Thickness(3),
                Margin = new Thickness(-3, -3, 2, -3),
                Cursor = onExpand != null ? Cursors.Hand : Cursors.Arrow,
                ToolTip = onExpand != null ? "Show full player" : null,
                Child = Row(new UIElement[] { cover, words }, 1)
            };
            if (onExpand != null)
            {
                Brush hoverBg = Frozen(colors.Light ? (byte)16 : (byte)24, colors.Light ? (byte)0 : (byte)255);
                infoHit.MouseEnter += (s, e) => infoHit.Background = hoverBg;
                infoHit.MouseLeave += (s, e) => infoHit.Background = Brushes.Transparent;
                infoHit.MouseLeftButtonUp += (s, e) => { e.Handled = true; onExpand(); };
                AutomationProperties.SetName(infoHit, "Expand player");
            }

            foreach (var b in new[] { previous, play, next }) b.Margin = new Thickness(1, 0, 1, 0);
            var row = Row(new UIElement[] { infoHit, like, previous, play, next }, 0);
            var all = new StackPanel { Margin = new Thickness(16, 12, 16, 2) };
            all.Children.Add(row);
            seek.Margin = new Thickness(0, 6, 0, 0);
            all.Children.Add(seek);
            return all;
        }

        void BuildSeek()
        {
            double line = big ? 4 : 3;
            seek.Height = big ? 20 : 10;
            seek.Children.Add(new Border { Height = line, CornerRadius = new CornerRadius(2), Background = colors.Faint });
            seekFill.Height = line;
            seekFill.Background = colors.Ink;
            seek.Children.Add(seekFill);
            if (big)
            {
                knob.Background = colors.Ink;
                knob.RenderTransform = knobScale;
                seek.Children.Add(knob);
                seek.MouseEnter += (s, e) => { knobScale.ScaleX = knobScale.ScaleY = 1.18; };
                seek.MouseLeave += (s, e) => { if (!seeking) knobScale.ScaleX = knobScale.ScaleY = 1.0; };
            }
            seek.MouseLeftButtonDown += (s, e) =>
            {
                if (media.CanSeek && media.Duration > TimeSpan.Zero)
                {
                    seeking = true;
                    if (big) knobScale.ScaleX = knobScale.ScaleY = 1.25;
                    seek.CaptureMouse();
                    DrawSeek(Share(e));
                }
            };
            seek.MouseMove += (s, e) => { if (seeking) DrawSeek(Share(e)); };
            seek.MouseLeftButtonUp += (s, e) =>
            {
                if (!seeking) return;
                double share = Share(e);
                seeking = false;
                if (big) knobScale.ScaleX = knobScale.ScaleY = seek.IsMouseOver ? 1.18 : 1.0;
                seek.ReleaseMouseCapture();
                media.Seek(media.Duration.TotalSeconds * share);
            };
            seek.LostMouseCapture += (s, e) => { seeking = false; if (big) knobScale.ScaleX = knobScale.ScaleY = 1.0; };
            AutomationProperties.SetName(seek, "Song position");
        }

        double Share(MouseEventArgs e) { return seek.ActualWidth <= 0 ? 0 : Math.Max(0, Math.Min(1, e.GetPosition(seek).X / seek.ActualWidth)); }

        double lastSeekWidth = -1, lastKnobLeft = -1;

        void DrawSeek(double share)
        {
            double w = seek.ActualWidth;
            double fillWidth = Math.Round(Math.Max(0, w * share), 1);
            if (fillWidth != lastSeekWidth) { lastSeekWidth = fillWidth; seekFill.Width = fillWidth; }
            if (big)
            {
                double knobLeft = Math.Round(Math.Max(0, (w - knob.Width) * share), 1);
                if (knobLeft != lastKnobLeft) { lastKnobLeft = knobLeft; knob.Margin = new Thickness(knobLeft, 0, 0, 0); }
            }
            if (seeking)
            {
                string t = TaskbarWidget.Clock(TimeSpan.FromSeconds(media.Duration.TotalSeconds * share));
                if (elapsed.Text != t) elapsed.Text = t;
            }
        }

        public void RenderTime()
        {
            if (seeking) return;
            bool known = media.HasMedia && media.Duration > TimeSpan.Zero;
            string e = known ? TaskbarWidget.Clock(media.Position) : "";
            string tot = known ? TaskbarWidget.Clock(media.Duration) : "";
            if (elapsed.Text != e) elapsed.Text = e;
            if (total.Text != tot) total.Text = tot;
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
                cover.Background = media.Art == null ? big ? NoCover(colors.Light) : colors.Faint : new ImageBrush(media.Art) { Stretch = Stretch.UniformToFill };
                cover.Child = media.Art == null
                    ? new TextBlock { Text = "\uE8D6", FontFamily = Icons, FontSize = big ? 56 : 18, Foreground = colors.Soft, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : null;
            }
            play.Content = media.IsPlaying ? "\uF8AE" : "\uF5B0";
            play.ToolTip = media.IsPlaying ? "Pause" : "Play";
            AutomationProperties.SetName(play, media.IsPlaying ? "Pause song" : "Play song");
            play.IsEnabled = media.HasMedia;
            previous.IsEnabled = media.CanPrevious;
            next.IsEnabled = media.CanNext;
            like.Visibility = media.CanLike ? Visibility.Visible : big ? Visibility.Hidden : Visibility.Collapsed;
            like.Content = media.Liked ? "\uEB52" : "\uEB51";
            like.ToolTip = media.Liked ? "Remove like" : "Like";
            AutomationProperties.SetName(like, media.Liked ? "Remove like" : "Like");
            shuffle.IsEnabled = repeat.IsEnabled = media.CanShuffle;
            shuffle.Visibility = repeat.Visibility = media.CanShuffle ? Visibility.Visible : Visibility.Collapsed;
            shuffle.Foreground = media.Shuffled ? colors.Ink : colors.Soft;
            shuffle.Background = media.Shuffled ? colors.Faint : Brushes.Transparent;
            shuffle.ToolTip = media.Shuffled ? "Shuffle: on" : "Shuffle: off";
            AutomationProperties.SetName(shuffle, media.Shuffled ? "Turn shuffle off" : "Shuffle");
            bool one = media.Repeat == "ONE", all = media.Repeat == "ALL";
            repeat.Content = one ? "\uE8ED" : "\uE8EE";
            repeat.Foreground = one || all ? colors.Ink : colors.Soft;
            repeat.Background = one || all ? colors.Faint : Brushes.Transparent;
            repeat.ToolTip = one ? "Repeat: this song" : all ? "Repeat: all" : "Repeat: off";
            AutomationProperties.SetName(repeat, one ? "Repeat: this song" : all ? "Repeat: all" : "Repeat: off");
            if (big)
            {
                sourceName.Text = media.SourceName;
                bool several = media.HasMedia && media.Sources.Count > 1;
                sources.Visibility = media.HasMedia ? Visibility.Visible : Visibility.Hidden;
                sources.IsHitTestVisible = sources.Focusable = several;
                sourceMore.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetName(sources, several ? "Playing in " + media.SourceName + ". Switch app" : "Playing in " + media.SourceName);
                volumeRow.Visibility = media.Volume >= 0 ? Visibility.Visible : Visibility.Hidden;
                bool off = media.Muted || media.Volume == 0;
                mute.Content = off ? "\uE74F" : media.Volume < 50 ? "\uE993" : "\uE767";
                mute.ToolTip = media.Muted ? "Unmute" : "Mute";
                AutomationProperties.SetName(mute, media.Muted ? "Unmute" : "Mute");
                showingVolume = true;
                volume.Value = Math.Max(0, media.Volume);
                volume.Opacity = media.Muted ? 0.4 : 1;
                showingVolume = false;
            }
            else seek.Visibility = media.HasMedia ? Visibility.Visible : Visibility.Hidden;
            RenderTime();
        }

        // Solid, because the cover's shadow lies right behind it.
        static Brush NoCover(bool light) { byte c = light ? (byte)226 : (byte)52; return Frozen(255, c); }

        static Brush Frozen(byte a, byte rgb) { var b = new SolidColorBrush(Color.FromArgb(a, rgb, rgb, rgb)); b.Freeze(); return b; }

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
