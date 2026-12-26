using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TaskbarMusic
{
    // Lyrics. With line timings they follow the song, and clicking a line jumps to it.
    partial class MusicPanel
    {
        class Line
        {
            public TimeSpan At;
            public string Text;
            public Button Button; // only with timing
            public readonly TextBlock Words = new TextBlock { FontSize = 18.5, FontWeight = FontWeights.SemiBold, LineHeight = 28, TextWrapping = TextWrapping.Wrap };
            public readonly TextBlock Original = new TextBlock { FontSize = 13, Opacity = 0.9, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed };
            public StackPanel Both { get { var both = new StackPanel(); both.Children.Add(Words); both.Children.Add(Original); return both; } }
        }

        double Quiet { get { return Light ? 0.62 : 0.5; } } // how strongly the other lines show
        readonly List<Line> lines = new List<Line>();
        // Runs out exactly when the next line starts, so nothing happens in between.
        readonly DispatcherTimer lineTimer = new DispatcherTimer();
        int lineNow = -1;
        Button lettersButton; // shown while the lyrics are in letters the widget can write in English
        readonly List<Line> untimed = new List<Line>();
        EnglishLetters letters;
        DateTime readingUntil; // you scrolled, so the page waits before it follows again
        static readonly TimeSpan Early = TimeSpan.FromSeconds(20);
        string readiedFor; // the song during which the next one's words were asked for

        void ShowLyrics(Dictionary<string, object> data)
        {
            var timed = Json.List(data, "lines").ToList();
            string words = Json.Text(data, "text"), source = Json.Text(data, "source");
            if (words.Length == 0 && timed.Count == 0)
            {
                Message(media.HasMedia ? "YouTube Music has no lyrics for this song." : "Play a song to see its lyrics.");
                return;
            }
            Clear("lyrics");
            if (timed.Count == 0)
                foreach (string text in words.Replace("\r", "").Trim('\n').Split('\n'))
                {
                    var line = new Line { Text = text.Trim() };
                    var both = line.Both;
                    both.Margin = new Thickness(6, untimed.Count == 0 ? 12 : 0, 6, 10);
                    untimed.Add(line);
                    body.Children.Add(both);
                }
            foreach (var l in timed)
            {
                string text = Json.Text(l, "text").Trim();
                var at = TimeSpan.FromMilliseconds(Json.Number(l, "at"));
                var line = new Line { At = at, Text = text };
                var b = line.Button = new Button { Content = line.Both, Padding = new Thickness(6, 7, 6, 7), Opacity = Quiet };
                flat(b);
                b.Click += (s, e) => { readingUntil = DateTime.MinValue; media.Seek(at.TotalSeconds); };
                lines.Add(line);
                body.Children.Add(b);
            }
            // Room below, so the last line can rise as high as the others.
            if (source.Length > 0 || timed.Count > 0) body.Children.Add(new TextBlock { Text = source, FontSize = 11.5, Foreground = soft, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 12, 6, timed.Count > 0 ? 260 : 12) });
            string song = words + string.Join("\n", lines.Select(l => l.Text));
            letters = EnglishLetters.Useful(song) ? new EnglishLetters(song) : null;
            lettersButton.Visibility = letters != null ? Visibility.Visible : Visibility.Collapsed;
            WriteLyrics();
        }

        // Puts the words on the page: as they are, or in English letters with the original small underneath.
        void WriteLyrics()
        {
            bool english = letters != null && Settings.EnglishLyrics;
            foreach (var l in lines.Concat(untimed))
            {
                bool written = english && EnglishLetters.Useful(l.Text);
                string text = written ? letters.Write(l.Text) : l.Text;
                l.Words.Text = text.Length > 0 || l.Button == null ? text : "\u266A";
                l.Original.Text = written ? l.Text : "";
                l.Original.Visibility = written ? Visibility.Visible : Visibility.Collapsed;
                if (l.Button != null) AutomationProperties.SetName(l.Button, text.Length > 0 ? text : "Music");
            }
            lettersButton.Foreground = english ? accent : soft;
            lettersButton.Background = english ? (Light ? control : Frozen(34, 255)) : Brushes.Transparent;
            string does = english ? "Show only the original letters" : "Show in English letters";
            lettersButton.ToolTip = does;
            AutomationProperties.SetName(lettersButton, does);
            readingUntil = DateTime.MinValue;
            if (lines.Count > 0 && lines[0].Button.IsLoaded) body.UpdateLayout(); // lines may wrap differently now
            SyncLyrics();
        }

        void ForgetLines() { lineTimer.Stop(); lines.Clear(); lineNow = -1; untimed.Clear(); letters = null; lettersButton.Visibility = Visibility.Collapsed; }

        void SyncLyrics()
        {
            lineTimer.Stop();
            if (lines.Count == 0 || !IsVisible || !media.FromPlayer || media.Id != pageSong) return;
            var at = media.Position;
            int now = lines.FindLastIndex(l => l.At <= at);
            if (now != lineNow)
            {
                if (lineNow >= 0) Fade(lines[lineNow].Button, Quiet);
                if (now >= 0) Fade(lines[now].Button, 1);
                lineNow = now;
            }
            var wait = readingUntil - DateTime.UtcNow;
            bool reading = wait > TimeSpan.Zero;
            if (!reading) Follow();
            if (!media.IsPlaying) return;
            TimeSpan? next = now + 1 < lines.Count ? lines[now + 1].At - at : (TimeSpan?)null;
            if (reading && (next == null || wait < next)) next = wait;
            if (next == null) return;
            lineTimer.Interval = next.Value < TimeSpan.FromMilliseconds(15) ? TimeSpan.FromMilliseconds(15) : next.Value;
            lineTimer.Start();
        }

        static void Fade(Button line, double to)
        {
            if (SystemParameters.ClientAreaAnimation) line.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)));
            else line.Opacity = to;
        }

        // Keeps the current line a third of the way down the part of the page you can see.
        void Follow()
        {
            var content = (UIElement)scroll.Content;
            if (body.ActualHeight == 0 || !lines[0].Button.IsLoaded) { Dispatcher.BeginInvoke(new Action(() => { if (body.ActualHeight > 0 && lines.Count > 0 && lines[0].Button.IsLoaded) Follow(); }), DispatcherPriority.Loaded); return; }
            double top = smallHeight + headerHeight, target = hasBig ? Travel : 0;
            if (lineNow >= 0) target = Math.Max(target, lines[lineNow].Button.TranslatePoint(new Point(0, 0), content).Y - top - (scroll.ViewportHeight - top) * 0.3);
            // Stop where a line starts, so none is cut in half under the tabs.
            var first = lines.FirstOrDefault(l => l.Button.TranslatePoint(new Point(0, 0), content).Y - top >= target - 8);
            if (lineNow > 0 && first != null) target = Math.Max(hasBig ? Travel : 0, first.Button.TranslatePoint(new Point(0, 0), content).Y - top - 4);
            if (Math.Abs(target - (smoothScrolling ? scrollTarget : scroll.VerticalOffset)) > 1) ScrollVerticalTo(target, false);
        }

        // Near the end of a song whose words are on screen, those of the next one are fetched, so they are there at once.
        async void ReadyNextLyrics()
        {
            if (currentTab != "Lyrics" || back.Count > 0 || link.Player == null || !media.FromPlayer || !media.IsPlaying) return;
            if (media.Id != pageSong || media.Id == readiedFor || media.Duration <= TimeSpan.Zero || media.Duration - media.Position > Early) return;
            readiedFor = media.Id;
            try
            {
                string next = Json.Text(await link.Request("upNext"), "id");
                if (next.Length == 0 || link.Player == null) return;
                var kept = PageCache.Get("lyrics " + next, link.Player);
                if (kept != null && kept.Fresh) return;
                var data = await link.Request("lyrics", new Dictionary<string, object> { { "videoId", next } });
                if (!data.ContainsKey("lines") && Json.Text(data, "text").Length == 0) return; // ask again when it plays
                kept = PageCache.Get("lyrics " + next, link.Player);
                if (kept != null && kept.Fresh) return; // you skipped to it, and its own load was quicker
                PageCache.Put("lyrics " + next, data, link.Player);
            }
            catch (Exception ex) { Log.Info("Could not fetch the next lyrics early: " + ex.Message); }
        }

        void Reading() { if (lines.Count > 0) { readingUntil = DateTime.UtcNow.AddSeconds(4); SyncLyrics(); } }
    }
}
