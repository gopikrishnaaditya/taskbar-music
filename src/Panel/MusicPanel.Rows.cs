using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TaskbarMusic
{
    // Virtualized list of song or playlist rows inside the shared page ScrollViewer.
    // Only rows near the viewport (plus first and last for Tab navigation) are built as WPF Buttons.
    partial class MusicPanel
    {
        static readonly Regex SearchLength = new Regex(@"\s*\u2022\s*((\d+:)?\d?\d:\d\d)$", RegexOptions.Compiled);

        double cachedRowHeight;
        string cachedRowMetricKey;

        static void SplitSubtitle(Dictionary<string, object> item, out string sub, out string length)
        {
            sub = Json.Text(item, "subtitle");
            length = Json.Text(item, "length");
            if (length.Length > 0 || sub.IndexOf('\u2022') < 0) return;
            var tail = SearchLength.Match(sub);
            if (tail.Success)
            {
                length = tail.Groups[1].Value;
                sub = sub.Substring(0, tail.Index);
            }
        }

        void ReleaseRowLists()
        {
            for (int i = 0; i < body.Children.Count; i++)
            {
                var list = body.Children[i] as RowListPanel;
                if (list != null) list.Release();
            }
        }

        double GetRowHeight(double width)
        {
            double dpiX = 1.0, dpiY = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source != null && source.CompositionTarget != null)
            {
                dpiX = source.CompositionTarget.TransformToDevice.M11;
                dpiY = source.CompositionTarget.TransformToDevice.M22;
            }
            string key = (FontFamily != null ? FontFamily.Source : "") + "|" + FontSize + "|" + dpiX + "|" + dpiY + "|" + UseLayoutRounding;
            if (key == cachedRowMetricKey && cachedRowHeight > 0) return cachedRowHeight;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
            words.Children.Add(new TextBlock { Text = "Ag", FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text = "Ag", FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
            var picture = new Border { Width = 46, Height = 46 };
            var end = new TextBlock { Text = "0:00", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            var b = new Button { Content = Columns(new UIElement[] { picture, words, end }, 1), Padding = new Thickness(6), FontFamily = FontFamily, FontSize = FontSize, UseLayoutRounding = UseLayoutRounding };
            flat(b);
            TextOptions.SetTextFormattingMode(b, TextOptions.GetTextFormattingMode(this));
            b.Measure(new Size(Math.Max(100, width), double.PositiveInfinity));
            cachedRowHeight = b.DesiredSize.Height;
            cachedRowMetricKey = key;
            return cachedRowHeight;
        }

        sealed class RowListPanel : Panel
        {
            const int OverscanRows = 3;

            sealed class Entry
            {
                public Button Element;
                public List<ScaleTransform> Bars;
                public bool BarsActive;
                public double Width = -1;
            }

            readonly MusicPanel owner;
            readonly ScrollViewer scroll;
            readonly List<Dictionary<string, object>> items;
            readonly Dictionary<int, Entry> realized = new Dictionary<int, Entry>();

            double rowHeight, totalHeight;
            double lastWidth = -1;
            int realizedFirst = -1, realizedLast = -1;
            int pinningIndex = -1;
            bool released, inMeasure, peerResetQueued;
            AutomationPeer[] itemPeers;

            public RowListPanel(MusicPanel owner, List<Dictionary<string, object>> items)
            {
                this.owner = owner;
                this.scroll = owner.scroll;
                this.items = items;
                scroll.ScrollChanged += OnScrollChanged;
                scroll.SizeChanged += OnViewportChanged;
            }

            public void Release()
            {
                if (released) return;
                released = true;
                scroll.ScrollChanged -= OnScrollChanged;
                scroll.SizeChanged -= OnViewportChanged;
                foreach (var kv in realized) StopAndRemoveBars(kv.Value);
                realized.Clear();
                InternalChildren.Clear();
                itemPeers = null;
                ResetPeerChildren();
            }

            void StopAndRemoveBars(Entry entry)
            {
                if (entry.Bars == null) return;
                for (int i = 0; i < entry.Bars.Count; i++)
                {
                    var scale = entry.Bars[i];
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    if (entry.BarsActive) owner.activeBars.Remove(scale);
                }
                entry.BarsActive = false;
                entry.Bars = null;
            }

            void SyncEntryBars(Entry entry, bool inView)
            {
                if (entry.Bars == null || entry.BarsActive == inView) return;
                if (inView)
                {
                    for (int i = 0; i < entry.Bars.Count; i++) owner.activeBars.Add(entry.Bars[i]);
                    entry.BarsActive = true;
                    owner.UpdateBarAnimations();
                }
                else
                {
                    for (int i = 0; i < entry.Bars.Count; i++)
                    {
                        var scale = entry.Bars[i];
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                        owner.activeBars.Remove(scale);
                    }
                    entry.BarsActive = false;
                }
            }

            void ResetPeerChildren()
            {
                var peer = UIElementAutomationPeer.FromElement(this) as RowListPeer;
                if (peer != null) peer.ResetChildrenCache();
            }

            void QueueResetPeerChildren()
            {
                if (released || peerResetQueued) return;
                if (!(UIElementAutomationPeer.FromElement(this) is RowListPeer)) return;
                peerResetQueued = true;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    peerResetQueued = false;
                    if (!released) ResetPeerChildren();
                }), DispatcherPriority.Loaded);
            }

            void EnsureHeight(double width)
            {
                double h = owner.GetRowHeight(width);
                if (h == rowHeight && rowHeight > 0) return;
                rowHeight = h;
                totalHeight = items.Count * rowHeight;
            }

            int IndexAtY(double y)
            {
                int count = items.Count;
                if (count == 0 || y <= 0 || rowHeight <= 0) return 0;
                int i = (int)(y / rowHeight);
                return i >= count ? count - 1 : i;
            }

            double GetWidth()
            {
                if (lastWidth > 0) return lastWidth;
                if (ActualWidth > 0) return ActualWidth;
                return Math.Max(100, PanelWidth - 2 * (Edge - 6));
            }

            double ElementHeightWithMargin(FrameworkElement fe)
            {
                double h = fe.DesiredSize.Height;
                if (h > 0) return h; // DesiredSize already includes Margin.
                if (fe == owner.stickySpacer) h = owner.stickySpacer.Height;
                else if (fe == owner.bigHost && owner.hasBig) h = owner.bigHeight;
                else h = fe.ActualHeight;
                return h > 0 ? h + fe.Margin.Top + fe.Margin.Bottom : 0;
            }

            double GetPanelTop()
            {
                var content = scroll.Content as UIElement;
                if (content == null) return 0;
                if (!inMeasure && IsLoaded && IsArrangeValid)
                {
                    try { return TranslatePoint(new Point(0, 0), content).Y; }
                    catch (InvalidOperationException) { }
                }
                var sc = content as Panel;
                double y = 0;
                if (sc != null)
                {
                    for (int i = 0; i < sc.Children.Count; i++)
                    {
                        var c = sc.Children[i];
                        if (c == owner.body) break;
                        if (c.Visibility == Visibility.Collapsed) continue;
                        var fe = c as FrameworkElement;
                        if (fe != null) y += ElementHeightWithMargin(fe);
                    }
                }
                y += owner.body.Margin.Top;
                for (int i = 0; i < owner.body.Children.Count; i++)
                {
                    var c = owner.body.Children[i];
                    if (c == this) break;
                    if (c.Visibility == Visibility.Collapsed) continue;
                    var fe = c as FrameworkElement;
                    if (fe != null) y += ElementHeightWithMargin(fe);
                }
                return y;
            }

            void ComputeRange(double panelTop, out int first, out int last)
            {
                int count = items.Count;
                if (count == 0) { first = 0; last = -1; return; }
                double viewport = scroll.ViewportHeight > 0 ? scroll.ViewportHeight : owner.panelHeight;
                double pad = OverscanRows * rowHeight;
                double rawTop = scroll.VerticalOffset - panelTop - pad;
                double rawBottom = scroll.VerticalOffset + viewport - panelTop + pad;
                if (rawBottom < 0 || rawTop >= totalHeight)
                {
                    first = 0;
                    last = -1;
                    return;
                }
                first = Math.Max(0, IndexAtY(Math.Max(0, rawTop)));
                last = Math.Min(count - 1, IndexAtY(Math.Min(totalHeight - 0.01, Math.Max(0, rawBottom))));
            }

            void OnScrollChanged(object sender, ScrollChangedEventArgs e)
            {
                if (released || inMeasure) return;
                if (e.VerticalChange == 0 && e.ViewportHeightChange == 0 && e.ExtentHeightChange == 0) return;
                SyncVisible();
            }

            void OnViewportChanged(object sender, SizeChangedEventArgs e)
            {
                if (released || inMeasure || !e.HeightChanged) return;
                SyncVisible();
            }

            void SyncVisible()
            {
                if (released || items.Count == 0) return;
                double width = GetWidth();
                EnsureHeight(width);
                int first, last;
                ComputeRange(GetPanelTop(), out first, out last);
                if (first == realizedFirst && last == realizedLast) return;
                UpdateRange(first, last, width, false);
            }

            Entry EnsureRealized(int index)
            {
                Entry entry;
                if (realized.TryGetValue(index, out entry)) return entry;
                int barsBefore = owner.activeBars.Count;
                var button = owner.Row(items[index]);
                List<ScaleTransform> bars = null;
                if (owner.activeBars.Count > barsBefore)
                {
                    bars = new List<ScaleTransform>(owner.activeBars.Count - barsBefore);
                    for (int i = barsBefore; i < owner.activeBars.Count; i++) bars.Add(owner.activeBars[i]);
                }
                int idx = index;
                button.PreviewKeyDown += (s, e) => OnRowPreviewKeyDown(idx, button, e);
                // Keep InternalChildren sorted by item index so Tab order matches visual order.
                int insertAt = 0;
                foreach (var key in realized.Keys) if (key < index) insertAt++;
                entry = new Entry { Element = button, Bars = bars, BarsActive = bars != null };
                realized[index] = entry;
                InternalChildren.Insert(insertAt, button);
                return entry;
            }

            void UpdateRange(int first, int last, double width, bool measureNow)
            {
                bool changed = false;
                int lastItem = items.Count - 1;
                // Keep first and last rows built so Tab/Shift+Tab never skip an off-screen section,
                // and keep any focused row pinned while it has keyboard focus.
                List<int> remove = null;
                foreach (var kv in realized)
                {
                    int idx = kv.Key;
                    if (idx < first || idx > last)
                    {
                        if (idx == 0 || idx == lastItem || idx == pinningIndex || kv.Value.Element.IsKeyboardFocusWithin) continue;
                        if (remove == null) remove = new List<int>();
                        remove.Add(idx);
                    }
                }
                if (remove != null)
                {
                    for (int i = 0; i < remove.Count; i++)
                    {
                        int idx = remove[i];
                        var entry = realized[idx];
                        StopAndRemoveBars(entry);
                        InternalChildren.Remove(entry.Element);
                        realized.Remove(idx);
                    }
                    changed = true;
                }

                for (int i = first; i <= last; i++)
                {
                    bool existed = realized.ContainsKey(i);
                    var entry = EnsureRealized(i);
                    if (!existed) changed = true;
                    if (measureNow) MeasureEntry(entry, width);
                }

                if (lastItem >= 0)
                {
                    if (!realized.ContainsKey(0)) { EnsureRealized(0); changed = true; }
                    if (!realized.ContainsKey(lastItem)) { EnsureRealized(lastItem); changed = true; }
                    if (measureNow)
                    {
                        MeasureEntry(realized[0], width);
                        if (lastItem > 0) MeasureEntry(realized[lastItem], width);
                    }
                }

                foreach (var kv in realized)
                {
                    if (kv.Value.Bars != null)
                        SyncEntryBars(kv.Value, kv.Key >= first && kv.Key <= last);
                }

                realizedFirst = first;
                realizedLast = last;
                if (changed) QueueResetPeerChildren();
            }

            static void MeasureEntry(Entry entry, double width)
            {
                if (entry.Element.IsMeasureValid && Math.Abs(entry.Width - width) <= 0.1) return;
                entry.Element.Measure(new Size(width, double.PositiveInfinity));
                entry.Width = width;
            }

            protected override Size MeasureOverride(Size availableSize)
            {
                if (released || items.Count == 0) return new Size(0, 0);
                double width = double.IsInfinity(availableSize.Width) ? Math.Max(100, PanelWidth - 2 * (Edge - 6)) : availableSize.Width;
                lastWidth = width;
                inMeasure = true;
                try
                {
                    EnsureHeight(width);
                    int first, last;
                    ComputeRange(GetPanelTop(), out first, out last);
                    UpdateRange(first, last, width, true);
                    foreach (var kv in realized)
                    {
                        if (kv.Key < first || kv.Key > last) MeasureEntry(kv.Value, width);
                    }
                    return new Size(width, totalHeight);
                }
                finally { inMeasure = false; }
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                if (released || items.Count == 0) return new Size(finalSize.Width, 0);
                foreach (var kv in realized)
                {
                    kv.Value.Element.Arrange(new Rect(0, kv.Key * rowHeight, finalSize.Width, rowHeight));
                }
                return new Size(finalSize.Width, totalHeight);
            }

            // Keep Tab, Shift+Tab, Up, and Down moving sequentially through unrealized middle rows.
            void OnRowPreviewKeyDown(int index, Button row, KeyEventArgs e)
            {
                var mods = Keyboard.Modifiers;
                if (e.Key == Key.Tab)
                {
                    if (mods == ModifierKeys.None)
                    {
                        var focused = Keyboard.FocusedElement as DependencyObject;
                        if (focused != null && HasFocusableAfter(row, focused)) return;
                        if (index + 1 < items.Count)
                        {
                            e.Handled = true;
                            FocusRow(index + 1, false);
                        }
                    }
                    else if (mods == ModifierKeys.Shift)
                    {
                        var focused = Keyboard.FocusedElement as DependencyObject;
                        if (focused != null && focused != row) return;
                        if (index - 1 >= 0)
                        {
                            e.Handled = true;
                            FocusRow(index - 1, true);
                        }
                    }
                }
                else if (e.Key == Key.Down && mods == ModifierKeys.None)
                {
                    if (index + 1 < items.Count)
                    {
                        e.Handled = true;
                        FocusRow(index + 1, false);
                    }
                }
                else if (e.Key == Key.Up && mods == ModifierKeys.None)
                {
                    if (index - 1 >= 0)
                    {
                        e.Handled = true;
                        FocusRow(index - 1, false);
                    }
                }
            }

            static bool HasFocusableAfter(DependencyObject root, DependencyObject current)
            {
                bool seen = false;
                return FindNextFocusable(root, current, ref seen);
            }

            static bool FindNextFocusable(DependencyObject node, DependencyObject current, ref bool seen)
            {
                if (node == current) seen = true;
                else if (seen)
                {
                    var b = node as Button;
                    if (b != null && b.Focusable && b.IsEnabled && b.IsVisible) return true;
                }
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++)
                {
                    if (FindNextFocusable(VisualTreeHelper.GetChild(node, i), current, ref seen)) return true;
                }
                return false;
            }

            static UIElement LastFocusable(Button row)
            {
                UIElement last = row;
                FindLastFocusable(row, ref last);
                return last;
            }

            static void FindLastFocusable(DependencyObject node, ref UIElement last)
            {
                var b = node as Button;
                if (b != null && b.Focusable && b.IsEnabled && b.IsVisible) last = b;
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++) FindLastFocusable(VisualTreeHelper.GetChild(node, i), ref last);
            }

            void FocusRow(int index, bool focusEnd)
            {
                if (released || index < 0 || index >= items.Count) return;
                pinningIndex = index;
                try
                {
                    EnsureRealized(index);
                    ScrollRowIntoView(index);
                    UpdateLayout();
                    ResetPeerChildren(); // the row may have been built without the range changing
                    Entry entry;
                    if (!realized.TryGetValue(index, out entry)) entry = EnsureRealized(index);
                    var target = focusEnd ? LastFocusable(entry.Element) : entry.Element;
                    if (target != null) target.Focus();
                }
                finally { pinningIndex = -1; }
            }

            void ScrollRowIntoView(int index)
            {
                if (released || index < 0 || index >= items.Count) return;
                double panelTop = GetPanelTop();
                double rowTop = panelTop + index * rowHeight;
                double rowBottom = rowTop + rowHeight;
                double viewport = scroll.ViewportHeight > 0 ? scroll.ViewportHeight : owner.panelHeight;
                double sticky = owner.IsCompactView ? owner.smallHeight + owner.headerHeight : 0;
                double visibleTop = scroll.VerticalOffset + sticky;
                double visibleBottom = scroll.VerticalOffset + viewport;
                double target = scroll.VerticalOffset;
                if (rowTop < visibleTop) target = Math.Max(0, rowTop - sticky);
                else if (rowBottom > visibleBottom) target = Math.Max(0, rowBottom - viewport);
                if (Math.Abs(target - scroll.VerticalOffset) > 0.5)
                {
                    owner.StopSmoothScroll();
                    scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, target));
                }
            }

            AutomationPeer GetItemPeer(int index)
            {
                if (itemPeers == null) itemPeers = new AutomationPeer[items.Count];
                if (itemPeers[index] == null) itemPeers[index] = new RowItemPeer(this, index);
                return itemPeers[index];
            }

            protected override AutomationPeer OnCreateAutomationPeer()
            {
                return new RowListPeer(this);
            }

            sealed class RowListPeer : FrameworkElementAutomationPeer
            {
                readonly RowListPanel panel;
                public RowListPeer(RowListPanel panel) : base(panel) { this.panel = panel; }
                protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.List; }
                protected override string GetClassNameCore() { return "RowListPanel"; }
                protected override bool IsContentElementCore() { return true; }
                protected override bool IsControlElementCore() { return true; }
                protected override List<AutomationPeer> GetChildrenCore()
                {
                    if (panel.released) return new List<AutomationPeer>();
                    var list = new List<AutomationPeer>(panel.items.Count);
                    for (int i = 0; i < panel.items.Count; i++)
                    {
                        Entry entry;
                        if (panel.realized.TryGetValue(i, out entry))
                            list.Add(UIElementAutomationPeer.CreatePeerForElement(entry.Element));
                        else
                            list.Add(panel.GetItemPeer(i));
                    }
                    return list;
                }
            }

            sealed class RowItemPeer : AutomationPeer, IInvokeProvider, IScrollItemProvider
            {
                readonly RowListPanel panel;
                readonly int index;
                public RowItemPeer(RowListPanel panel, int index) { this.panel = panel; this.index = index; }
                protected override string GetNameCore() { return Json.Text(panel.items[index], "title"); }
                protected override string GetClassNameCore() { return "Button"; }
                protected override string GetAutomationIdCore() { return ""; }
                protected override string GetAcceleratorKeyCore() { return ""; }
                protected override string GetAccessKeyCore() { return ""; }
                protected override string GetHelpTextCore() { return ""; }
                protected override string GetItemStatusCore() { return ""; }
                protected override string GetItemTypeCore() { return ""; }
                protected override AutomationPeer GetLabeledByCore() { return null; }
                protected override AutomationOrientation GetOrientationCore() { return AutomationOrientation.None; }
                protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Button; }
                protected override string GetLocalizedControlTypeCore() { return "button"; }
                protected override bool IsContentElementCore() { return true; }
                protected override bool IsControlElementCore() { return true; }
                protected override bool IsEnabledCore() { return true; }
                protected override bool IsKeyboardFocusableCore() { return true; }
                protected override bool IsPasswordCore() { return false; }
                protected override bool IsRequiredForFormCore() { return false; }
                protected override bool HasKeyboardFocusCore() { return false; }
                protected override bool IsOffscreenCore()
                {
                    if (panel.released || panel.rowHeight <= 0) return true;
                    double panelTop = panel.GetPanelTop();
                    double rowTop = panelTop + index * panel.rowHeight;
                    double rowBottom = rowTop + panel.rowHeight;
                    double viewport = panel.scroll.ViewportHeight > 0 ? panel.scroll.ViewportHeight : panel.owner.panelHeight;
                    double visTop = panel.scroll.VerticalOffset;
                    double visBottom = visTop + viewport;
                    return rowBottom <= visTop || rowTop >= visBottom;
                }
                protected override Rect GetBoundingRectangleCore() { return Rect.Empty; }
                protected override Point GetClickablePointCore() { return new Point(double.NaN, double.NaN); }
                protected override List<AutomationPeer> GetChildrenCore() { return null; }
                protected override void SetFocusCore() { if (!panel.released) panel.FocusRow(index, false); }
                public override object GetPattern(PatternInterface patternInterface)
                {
                    if (patternInterface == PatternInterface.Invoke || patternInterface == PatternInterface.ScrollItem) return this;
                    return null;
                }
                void IInvokeProvider.Invoke() { if (!panel.released) panel.owner.Choose(panel.items[index]); }
                void IScrollItemProvider.ScrollIntoView() { if (!panel.released) panel.ScrollRowIntoView(index); }
            }
        }
    }
}
