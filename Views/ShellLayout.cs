using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // The window's places: the list on the left, a page (with tabs where a place has more than one part) on the right, and the
    // search that finds any setting on any page. Views/Places.cs says which card is where.
    // Only the page in view is visible; the others are collapsed, so their timers can skip their work (OnScreen).
    public static class Shell
    {
        sealed class Place
        {
            // Name is the key used in the code, Title what the window shows ('Laptop' is 'This PC' on a desktop).
            public string Name, Title;
            public Grid Root;
            public RadioButton Nav;
            public readonly List<Tab> Tabs = new List<Tab>();
            public Tab Current;
        }

        sealed class Tab
        {
            public Place Place;
            public string Name = "";
            public ScrollViewer Scroll;
            public FrameworkElement Content;
            public RadioButton Pick;
            // False for a tab whose settings are all for parts this PC does not have.
            public bool Shown = true;
            public string Where { get { return Loc.T(Place.Title) + (Name.Length > 0 ? ", " + Loc.T(Name) : ""); } }
        }

        sealed class Watch
        {
            public FrameworkElement Element;
            public Action Shown;
            public bool On;
        }

        sealed class Hit
        {
            public string Text;
            public Tab Tab;
            // null: the page itself.
            public FrameworkElement Element;
            public int Rank;
            public int Pos;
        }

        static readonly List<Place> Places = new List<Place>();
        static readonly List<Watch> Watches = new List<Watch>();
        static TextBox _query;
        static TextBlock _placeholder;
        static Popup _popup;
        static ListBox _results;
        static readonly DispatcherTimer SearchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        // Pages do not get wider than this; the text would be hard to read on a maximised window.
        const double MaxPage = 1240;

        // ---------- for the views ----------

        // True while the element is shown and at least partly inside the visible part of its page. Views use it instead of
        // IsVisible, which stays true for the parts scrolled out of view and while the window is minimised.
        public static bool OnScreen(FrameworkElement el)
        {
            if (el == null || !el.IsVisible) return false;
            var win = Window.GetWindow(el);
            if (win != null && win.WindowState == WindowState.Minimized) return false;
            var tab = Places.SelectMany(p => p.Tabs).FirstOrDefault(t => t.Scroll.IsVisible && t.Scroll.IsAncestorOf(el));
            if (tab == null) return true;
            try
            {
                var r = el.TransformToAncestor(tab.Scroll).TransformBounds(new Rect(el.RenderSize));
                return r.Bottom > 0 && r.Top < tab.Scroll.ViewportHeight;
            }
            catch { return true; }
        }

        // Runs 'shown' each time the element comes into view: when its page or window is shown, or when the page is scrolled to it.
        public static void WhenShown(FrameworkElement el, Action shown)
        {
            var w = new Watch { Element = el, Shown = shown };
            Watches.Add(w);
            el.IsVisibleChanged += (s, a) => Evaluate(w);
        }

        static void Evaluate(Watch w)
        {
            bool on = OnScreen(w.Element);
            if (on && !w.On)
            {
                try { w.Shown(); }
                catch (Exception ex) { Log.Warn("Refreshing a card failed: " + ex.Message); }
            }
            w.On = on;
        }

        // Opens a place (and one of its tabs), by the English names used in Views/Places.cs.
        public static void Open(string place, string tab = null)
        {
            var p = Places.FirstOrDefault(x => x.Name == place);
            if (p == null) return;
            var t = tab == null ? p.Current ?? First(p) : p.Tabs.FirstOrDefault(x => x.Name == tab && x.Shown) ?? First(p);
            Select(t);
        }

        // Shows or hides a tab, by the English names used in Views/Places.cs. At least one tab of a place has
        // to stay.
        public static void ShowTab(string place, string tab, bool shown)
        {
            var p = Places.FirstOrDefault(x => x.Name == place);
            var t = p == null ? null : p.Tabs.FirstOrDefault(x => x.Name == tab);
            if (t == null || t.Shown == shown) return;
            t.Shown = shown;
            t.Pick.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown || p.Current != t) return;
            // It was open: its place goes to the first tab that is left, at once when the place is in view.
            if (p.Root.Visibility == Visibility.Visible) Select(First(p));
            else p.Current = First(p);
        }

        static Tab First(Place p) { return p.Tabs.FirstOrDefault(t => t.Shown) ?? p.Tabs[0]; }

        // ---------- building ----------

        // Adds a place. title and intro are shown above the page (null: none); pages are its tabs, one unnamed page has no tab row.
        public static void AddPlace(MainWindow w, string name, string icon, string title, string intro, params KeyValuePair<string, FrameworkElement>[] pages)
        {
            var place = new Place { Name = name, Title = title ?? name };
            var nav = new RadioButton { Content = title ?? name, GroupName = "ShellNav", Tag = Geometry.Parse(icon), Style = Application.Current.TryFindResource("NavItem") as Style };
            nav.Checked += (s, a) => Select(place.Current ?? First(place));
            place.Nav = nav;

            place.Root = new Grid { Visibility = Visibility.Collapsed };
            place.Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            place.Root.RowDefinitions.Add(new RowDefinition());
            var head = new StackPanel { Margin = new Thickness(28, 6, 28, 12), MaxWidth = MaxPage, HorizontalAlignment = HorizontalAlignment.Left };
            if (title != null) head.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeights.SemiBold });
            if (intro != null) head.Children.Add(new TextBlock { Text = intro, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            if (pages.Length > 1)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var p in pages)
                {
                    var tab = new Tab { Place = place, Name = p.Key, Content = p.Value };
                    tab.Pick = new RadioButton { Content = p.Key, GroupName = "Tabs " + name, Style = Application.Current.TryFindResource("Segment") as Style };
                    tab.Pick.Checked += (s, a) => Select(tab);
                    row.Children.Add(tab.Pick);
                    place.Tabs.Add(tab);
                }
                head.Children.Add(new Border { Child = row, Background = UiExtras.Br("#1D2024"), CornerRadius = new CornerRadius(8), Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 2) });
            }
            else place.Tabs.Add(new Tab { Place = place, Content = pages[0].Value });
            if (head.Children.Count > 0) place.Root.Children.Add(head);

            foreach (var tab in place.Tabs)
            {
                // One column with a maximum width keeps the page at the left edge, in line with its title.
                var grid = new Grid { Margin = new Thickness(28, head.Children.Count > 0 ? 4 : 6, 22, 14) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = MaxPage });
                grid.Children.Add(tab.Content);
                tab.Scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid, Focusable = false, Visibility = Visibility.Collapsed };
                // ScrollChanged bubbles: text boxes inside the page (the log on every line) raise it too.
                var scroll = tab.Scroll;
                scroll.ScrollChanged += (s, a) => { if (a.OriginalSource == scroll) foreach (var x in Watches.ToList()) Evaluate(x); };
                scroll.PreviewMouseWheel += OnWheel;
                Grid.SetRow(scroll, 1);
                place.Root.Children.Add(scroll);
            }
            Places.Add(place);
            w.NavHost.Children.Add(nav);
            w.PagesHost.Children.Add(place.Root);
        }

        public static void Finish(MainWindow w)
        {
            AddSearch(w);
            if (Places.Count > 0) Select(Places[0].Tabs[0]);
            // Minimise and restore do not change IsVisible: check the watches again so WhenShown runs on restore.
            w.StateChanged += (s, a) => { foreach (var x in Watches.ToList()) Evaluate(x); };
        }

        static void Select(Tab tab)
        {
            var place = tab.Place;
            place.Current = tab;
            foreach (var t in place.Tabs) t.Scroll.Visibility = t == tab ? Visibility.Visible : Visibility.Collapsed;
            foreach (var p in Places) p.Root.Visibility = p == place ? Visibility.Visible : Visibility.Collapsed;
            // Setting these raises Checked, which comes back here with the same tab and changes nothing more.
            if (tab.Pick != null && tab.Pick.IsChecked != true) tab.Pick.IsChecked = true;
            if (place.Nav.IsChecked != true) place.Nav.IsChecked = true;
        }

        // The page scrolls with the wheel everywhere, also over a text box or list, unless that box can still scroll itself
        // in that direction.
        static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            var page = (ScrollViewer)sender;
            var inner = InnerScroller(e.OriginalSource as DependencyObject, page);
            if (inner != null && inner.ScrollableHeight > 0
                && ((e.Delta > 0 && inner.VerticalOffset > 0) || (e.Delta < 0 && inner.VerticalOffset < inner.ScrollableHeight))) return;
            page.ScrollToVerticalOffset(page.VerticalOffset - e.Delta);
            e.Handled = true;
        }

        static ScrollViewer InnerScroller(DependencyObject d, ScrollViewer page)
        {
            while (d != null && d != page)
            {
                var sv = d as ScrollViewer;
                if (sv != null) return sv;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        // ---------- search ----------

        static void AddSearch(MainWindow w)
        {
            _query = new TextBox { Height = 36, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(34, 2, 8, 2) };
            AutomationProperties.SetName(_query, "Find a setting");
            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M6,0.8 A5.2,5.2 0 1 1 5.99,0.8 M9.8,9.8 L14,14"), Stroke = Ui.Muted, StrokeThickness = 1.6, Width = 15, Height = 15,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
            };
            _placeholder = new TextBlock { Text = "Find a setting (Ctrl+F)", Foreground = Ui.Muted, Margin = new Thickness(36, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            w.SearchHost.Children.Add(_query);
            w.SearchHost.Children.Add(icon);
            w.SearchHost.Children.Add(_placeholder);

            _results = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = Ui.Text,
                ItemContainerStyle = Application.Current.TryFindResource("SearchItem") as Style,
                Focusable = false
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_results, ScrollBarVisibility.Disabled);
            _popup = new Popup
            {
                PlacementTarget = _query,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                VerticalOffset = 4,
                Child = new Border
                {
                    Background = UiExtras.Br("#1D2024"),
                    BorderBrush = UiExtras.Br("#808895"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(4),
                    MaxHeight = 440,
                    Child = _results
                }
            };
            _popup.Opened += (s, a) => ((Border)_popup.Child).Width = Math.Max(380, _query.ActualWidth);

            SearchDelay.Tick += (s, a) => { SearchDelay.Stop(); Search(); };
            _query.TextChanged += (s, a) =>
            {
                _placeholder.Visibility = _query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                SearchDelay.Stop();
                SearchDelay.Start();
            };
            _query.GotKeyboardFocus += (s, a) => { if (_results.Items.Count > 0 && _query.Text.Trim().Length >= 2) _popup.IsOpen = true; };
            _query.PreviewKeyDown += OnSearchKey;
            _results.PreviewMouseLeftButtonUp += (s, a) =>
            {
                var item = ItemsControl.ContainerFromElement(_results, a.OriginalSource as DependencyObject) as ListBoxItem;
                if (item != null) Go(((FrameworkElement)item.Content).Tag as Hit);
            };
            w.PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { _query.Focus(); _query.SelectAll(); a.Handled = true; }
            };
        }

        static void OnSearchKey(object sender, KeyEventArgs e)
        {
            int n = _results.Items.Count;
            switch (e.Key)
            {
                case Key.Down:
                    if (n > 0) { _popup.IsOpen = true; _results.SelectedIndex = Math.Min(n - 1, _results.SelectedIndex + 1); _results.ScrollIntoView(_results.SelectedItem); }
                    e.Handled = true;
                    break;
                case Key.Up:
                    if (n > 0) { _results.SelectedIndex = Math.Max(0, _results.SelectedIndex - 1); _results.ScrollIntoView(_results.SelectedItem); }
                    e.Handled = true;
                    break;
                case Key.Enter:
                    SearchDelay.Stop();
                    if (_results.Items.Count == 0) Search();
                    if (_results.Items.Count > 0)
                    {
                        var sel = (_results.SelectedItem ?? _results.Items[0]) as FrameworkElement;
                        if (sel != null) Go(sel.Tag as Hit);
                    }
                    e.Handled = true;
                    break;
                case Key.Escape:
                    _popup.IsOpen = false;
                    _query.Clear();
                    e.Handled = true;
                    break;
            }
        }

        static void Search()
        {
            _results.Items.Clear();
            string q = _query.Text.Trim();
            if (q.Length < 2) { _popup.IsOpen = false; return; }
            var words = q.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var hits = new List<Hit>();
            var seen = new HashSet<string>();
            foreach (var place in Places)
            {
                Consider(hits, seen, words, Loc.T(place.Title), First(place), null, 0);
                foreach (var tab in place.Tabs.Where(t => t.Shown))
                {
                    if (tab.Name.Length > 0) Consider(hits, seen, words, Loc.T(tab.Name), tab, null, 0);
                    Collect(tab.Content, tab, words, hits, seen);
                }
            }
            foreach (var h in hits.OrderBy(h => h.Rank).ThenBy(h => h.Pos).ThenBy(h => h.Text.Length).Take(40))
            {
                var row = new StackPanel { Tag = h };
                row.Children.Add(new TextBlock { Text = Snippet(h.Text, words[0]), Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = h.Rank == 0 ? FontWeights.SemiBold : FontWeights.Normal });
                row.Children.Add(new TextBlock { Text = h.Tab.Where, Foreground = Ui.Muted, FontSize = 13 });
                _results.Items.Add(row);
            }
            if (_results.Items.Count == 0)
                _results.Items.Add(new TextBlock { Text = Loc.F("Nothing found for '{0}'.", q), Foreground = Ui.Muted, IsHitTestVisible = false });
            else _results.SelectedIndex = 0;
            _popup.IsOpen = true;
        }

        static void Collect(DependencyObject node, Tab section, string[] words, List<Hit> hits, HashSet<string> seen)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                var fe = child as FrameworkElement;
                if (fe != null && fe.Visibility != Visibility.Visible) continue;
                var tb = child as TextBlock;
                if (tb != null)
                {
                    string t = tb.Text;
                    if (!string.IsNullOrWhiteSpace(t) && t.Length <= 600)
                        Consider(hits, seen, words, t, section, tb, tb.FontWeight >= FontWeights.SemiBold || tb.FontSize >= 15 ? 0 : 1);
                    continue;
                }
                var cc = child as ContentControl;
                if (cc != null && cc.Content is string && (child is ButtonBase))
                    Consider(hits, seen, words, (string)cc.Content, section, cc, 0);
                var hc = child as HeaderedContentControl;
                if (hc != null && hc.Header is string) Consider(hits, seen, words, (string)hc.Header, section, hc, 0);
                Collect(child, section, words, hits, seen);
            }
        }

        static void Consider(List<Hit> hits, HashSet<string> seen, string[] words, string text, Tab section, FrameworkElement el, int rank)
        {
            string flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            string low = flat.ToLowerInvariant();
            if (!words.All(w => low.Contains(w))) return;
            if (!seen.Add(section.Where + "\u0001" + flat)) return;
            hits.Add(new Hit { Text = flat, Tab = section, Element = el, Rank = rank, Pos = low.IndexOf(words[0], StringComparison.Ordinal) });
        }

        static string Snippet(string text, string word)
        {
            if (text.Length <= 90) return text;
            int i = Math.Max(0, text.ToLowerInvariant().IndexOf(word, StringComparison.Ordinal) - 30);
            string s = text.Substring(i, Math.Min(90, text.Length - i));
            return (i > 0 ? "…" : "") + s + (i + s.Length < text.Length ? "…" : "");
        }

        // Opens the fold-outs around the setting, scrolls to it and marks it for a moment.
        static void Go(Hit h)
        {
            if (h == null) return;
            _popup.IsOpen = false;
            _query.Clear();
            Select(h.Tab);
            if (h.Element == null) { h.Tab.Scroll.ScrollToTop(); return; }
            for (var p = LogicalTreeHelper.GetParent(h.Element); p != null; p = LogicalTreeHelper.GetParent(p))
            {
                var ex = p as Expander;
                if (ex != null) ex.IsExpanded = true;
            }
            h.Tab.Scroll.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!h.Element.IsVisible) return;
                h.Tab.Scroll.UpdateLayout();
                try
                {
                    double y = h.Element.TransformToAncestor(h.Tab.Content).Transform(new Point(0, 0)).Y;
                    h.Tab.Scroll.ScrollToVerticalOffset(Math.Max(0, y - 90));
                }
                catch { h.Element.BringIntoView(); }
                Flash(h.Element);
            }));
        }

        static void Flash(FrameworkElement el)
        {
            var layer = AdornerLayer.GetAdornerLayer(el);
            if (layer == null) return;
            var mark = new Mark(el);
            layer.Add(mark);
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
            t.Tick += (s, a) => { t.Stop(); layer.Remove(mark); };
            t.Start();
        }

        sealed class Mark : Adorner
        {
            static readonly Pen Edge = new Pen(UiExtras.Br("#F0F1F3"), 2);
            static readonly Brush Fill = new SolidColorBrush(Color.FromArgb(28, 0xF0, 0xF1, 0xF3));
            public Mark(UIElement el) : base(el) { IsHitTestVisible = false; }
            protected override void OnRender(DrawingContext dc)
            {
                var r = new Rect(AdornedElement.RenderSize);
                r.Inflate(4, 3);
                dc.DrawRoundedRectangle(Fill, Edge, r, 5, 5);
            }
        }
    }
}
