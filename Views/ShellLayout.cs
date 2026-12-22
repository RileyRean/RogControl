using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // One-page layout. Installed last at startup (App.xaml.cs): every tab the window and the installers built becomes a
    // section of one continuous scrolling page, the tab headers become a vertical menu on the left (the section in view is
    // marked), and a search box in the title bar finds any setting by its text and scrolls to it.
    public static class Shell
    {
        sealed class Section
        {
            public string Name;
            public FrameworkElement Root;
            public RadioButton Nav;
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
            public string Section;
            public FrameworkElement Element;
            public int Rank;
            public int Pos;
        }

        static ScrollViewer _scroll;
        static StackPanel _pages;
        static readonly List<Section> Sections = new List<Section>();
        static readonly List<Watch> Watches = new List<Watch>();
        static TextBox _query;
        static TextBlock _placeholder;
        static Popup _popup;
        static ListBox _results;
        static readonly DispatcherTimer SearchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        const double NavWidth = 180;

        // ---------- for the views ----------

        // True while the element is shown and at least partly inside the visible part of the page. Views use it instead of
        // IsVisible, which stays true for every section of the page (and while the window is minimised). Before the layout
        // is installed it is IsVisible.
        public static bool OnScreen(FrameworkElement el)
        {
            if (el == null || !el.IsVisible) return false;
            var win = Window.GetWindow(el);
            if (win != null && win.WindowState == WindowState.Minimized) return false;
            if (_scroll == null || !_scroll.IsAncestorOf(el)) return true;
            try
            {
                var r = el.TransformToAncestor(_scroll).TransformBounds(new Rect(el.RenderSize));
                return r.Bottom > 0 && r.Top < _scroll.ViewportHeight;
            }
            catch { return true; }
        }

        // Runs 'shown' each time the element comes into view: when its window is shown or restored, or when the page is scrolled to it.
        // Replaces "IsVisibleChanged and IsVisible" for views that reload their values when the user looks at them.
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
                catch (Exception ex) { Log.Warn("Refreshing a section failed: " + ex.Message); }
            }
            w.On = on;
        }

        // ---------- install ----------

        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                var root = tabs != null ? tabs.Parent as Grid : null;
                if (root == null) { Log.Warn("One-page layout not installed: tab control not found"); return; }

                _pages = new StackPanel { Margin = new Thickness(0, 0, 6, 24) };
                foreach (var ti in tabs.Items.OfType<TabItem>().ToList())
                {
                    string name = ti.Header as string ?? "";
                    var content = ti.Content as UIElement;
                    ti.Content = null;
                    if (content == null) continue;
                    AddSection(name, content);
                }
                int row = Grid.GetRow(tabs);
                root.Children.Remove(tabs);

                _scroll = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = _pages,
                    Focusable = false
                };
                // ScrollChanged bubbles: text boxes inside the page (the log on every line) raise it too.
                _scroll.ScrollChanged += (s, a) => { if (a.OriginalSource == _scroll) OnScrolled(); };
                _scroll.PreviewMouseWheel += OnWheel;

                var body = new Grid();
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(NavWidth) });
                body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var nav = BuildNav();
                Grid.SetColumn(nav, 0);
                Grid.SetColumn(_scroll, 1);
                body.Children.Add(nav);
                body.Children.Add(_scroll);
                Grid.SetRow(body, row);
                root.Children.Add(body);

                // The menu takes 180 px, so the window starts wider and cannot get as narrow as with tabs.
                w.MinWidth = Math.Max(w.MinWidth, 900);
                // Halftone background behind everything; the title bar and the menu let it show through.
                var backdrop = new Backdrop();
                Grid.SetRowSpan(backdrop, Math.Max(1, root.RowDefinitions.Count));
                root.Children.Insert(0, backdrop);
                w.Background = new SolidColorBrush(Backdrop.BaseColor);
                var titleBar = root.Children.OfType<Grid>().FirstOrDefault(g => Grid.GetRow(g) == 0);
                if (titleBar != null) titleBar.Background = UiExtras.Br("#B30E0E10");
                if (w.Width < 1100) w.Width = 1100;
                AddSearch(root, w);
                if (Sections.Count > 0) Sections[0].Nav.IsChecked = true;
                // Minimise and restore do not change IsVisible: check the watches again so WhenShown runs on restore.
                w.StateChanged += (s, a) => { foreach (var x in Watches.ToList()) Evaluate(x); };
            }
            catch (Exception ex) { Log.Error("Installing the one-page layout failed: " + ex); }
        }

        static void AddSection(string name, UIElement content)
        {
            content = Flatten(content);
            Fit(content, content is TextBox);
            HideDuplicateTitle(content, name);

            var box = new StackPanel();
            if (Sections.Count > 0)
                box.Children.Add(new Border { Height = 1, Background = UiExtras.Br("#2E2F36"), Margin = new Thickness(18, 22, 18, 0) });
            box.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Text,
                Margin = new Thickness(18, Sections.Count > 0 ? 18 : 12, 18, content is TextBox ? 10 : 0)
            });
            var fe = content as FrameworkElement;
            if (content is TextBox && fe != null) fe.Margin = new Thickness(18, 0, 18, 0);
            box.Children.Add(content);
            _pages.Children.Add(box);
            Sections.Add(new Section { Name = name, Root = box });
        }

        // The tabs were built to fill a fixed height and scroll on their own. On one page they must not: every vertical
        // ScrollViewer in the section is replaced by its content, so the page is the only thing that scrolls.
        static UIElement Flatten(UIElement content)
        {
            var sv = content as ScrollViewer;
            while (sv != null && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
            {
                var inner = sv.Content as UIElement;
                sv.Content = null;
                if (inner == null) return content;
                content = inner;
                sv = content as ScrollViewer;
            }
            Strip(content, 0);
            return content;
        }

        static void Strip(DependencyObject node, int depth)
        {
            if (depth > 8 || node is TextBoxBase || node is ItemsControl) return;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>().ToList())
            {
                var sv = child as ScrollViewer;
                if (sv != null && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && sv.Content is UIElement)
                {
                    var inner = (UIElement)sv.Content;
                    sv.Content = null;
                    if (Replace(node, sv, inner)) { Strip(inner, depth + 1); continue; }
                    sv.Content = inner;
                }
                Strip(child, depth + 1);
            }
        }

        static bool Replace(DependencyObject parent, UIElement old, UIElement now)
        {
            var panel = parent as Panel;
            if (panel != null)
            {
                int i = panel.Children.IndexOf(old);
                if (i < 0) return false;
                DockPanel.SetDock(now, DockPanel.GetDock(old));
                Grid.SetRow(now, Grid.GetRow(old)); Grid.SetColumn(now, Grid.GetColumn(old));
                Grid.SetRowSpan(now, Grid.GetRowSpan(old)); Grid.SetColumnSpan(now, Grid.GetColumnSpan(old));
                panel.Children.RemoveAt(i);
                panel.Children.Insert(i, now);
                return true;
            }
            var dec = parent as Decorator;
            if (dec != null && dec.Child == old) { dec.Child = now; return true; }
            var cc = parent as ContentControl;
            if (cc != null && cc.Content == old) { cc.Content = now; return true; }
            return false;
        }

        // Text boxes that filled the rest of a tab (log, reports) get a fixed height, or they would grow with their text.
        static void Fit(DependencyObject node, bool whole)
        {
            var tb = node as TextBox;
            if (tb != null)
            {
                if ((tb.IsReadOnly || tb.AcceptsReturn) && double.IsNaN(tb.Height)
                    && (tb.VerticalScrollBarVisibility == ScrollBarVisibility.Auto || tb.VerticalScrollBarVisibility == ScrollBarVisibility.Visible))
                    tb.Height = whole ? 460 : 320;
                return;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Fit(child, false);
        }

        // A view that starts with its own big title (Self-test) would repeat the section name.
        static void HideDuplicateTitle(UIElement content, string name)
        {
            var first = Descendants(content).OfType<TextBlock>().FirstOrDefault();
            if (first != null && first.FontSize >= 18 && string.Equals(first.Text, name, StringComparison.OrdinalIgnoreCase))
                first.Visibility = Visibility.Collapsed;
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject node)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var d in Descendants(child)) yield return d;
            }
        }

        // ---------- left menu ----------

        static FrameworkElement BuildNav()
        {
            var list = new StackPanel { Margin = new Thickness(10, 10, 10, 10) };
            var style = Application.Current.TryFindResource("NavItem") as Style;
            foreach (var s in Sections)
            {
                var sec = s;
                string group;
                if (SectionPlan.GroupStart.TryGetValue(sec.Name, out group)) list.Children.Add(GroupHeading(group, list.Children.Count == 0));
                // Sections are indented under their group and a little smaller and softer, so the groups stand out.
                var rb = new RadioButton { Content = sec.Name, GroupName = "ShellNav", Style = style, FontSize = 13, Foreground = UiExtras.Br("#C4C4CA"), Margin = new Thickness(10, 0, 0, 0) };
                rb.Click += (o, a) => ScrollTo(sec.Root, 0);
                sec.Nav = rb;
                list.Children.Add(rb);
            }
            return new Border
            {
                Background = UiExtras.Br("#A6121214"),
                BorderBrush = UiExtras.Br("#2E2F36"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Focusable = false }
            };
        }

        // A group heading in the left menu: bold white capitals with a red mark in front and a line after, clearly above the
        // sections listed under it.
        static FrameworkElement GroupHeading(string group, bool first)
        {
            var row = new DockPanel { Margin = new Thickness(4, first ? 4 : 20, 4, 6), LastChildFill = true };
            var mark = new Border { Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5), Background = UiExtras.Br("#E22E3A"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var text = new TextBlock { Text = group.ToUpperInvariant(), FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiExtras.Br("#F4F4F6"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var line = new Border { Height = 1, Background = UiExtras.Br("#3A3B42"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(mark, Dock.Left);
            DockPanel.SetDock(text, Dock.Left);
            row.Children.Add(mark);
            row.Children.Add(text);
            row.Children.Add(line);
            return row;
        }

        static void ScrollTo(FrameworkElement el, double above)
        {
            if (_scroll == null || el == null) return;
            _scroll.UpdateLayout();
            try
            {
                double y = el.TransformToAncestor(_pages).Transform(new Point(0, 0)).Y;
                _scroll.ScrollToVerticalOffset(Math.Max(0, y - above));
            }
            catch { el.BringIntoView(); }
        }

        static void OnScrolled()
        {
            Section current = null;
            try
            {
                if (_scroll.ScrollableHeight > 0 && _scroll.VerticalOffset >= _scroll.ScrollableHeight - 1) current = Sections.LastOrDefault();
                else
                    foreach (var s in Sections)
                    {
                        double top = s.Root.TransformToAncestor(_pages).Transform(new Point(0, 0)).Y;
                        if (top <= _scroll.VerticalOffset + 60) current = s;
                        else break;
                    }
            }
            catch { }
            if (current != null && current.Nav != null && current.Nav.IsChecked != true)
            {
                current.Nav.IsChecked = true;
                // In a low window the menu scrolls too: keep the marked section in view.
                current.Nav.BringIntoView();
            }
            foreach (var w in Watches.ToList()) Evaluate(w);
        }

        // The page scrolls with the wheel everywhere, also over a text box or list, unless that box can still scroll itself
        // in that direction.
        static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            var inner = InnerScroller(e.OriginalSource as DependencyObject);
            if (inner != null && inner.ScrollableHeight > 0
                && ((e.Delta > 0 && inner.VerticalOffset > 0) || (e.Delta < 0 && inner.VerticalOffset < inner.ScrollableHeight))) return;
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - e.Delta);
            e.Handled = true;
        }

        static ScrollViewer InnerScroller(DependencyObject d)
        {
            while (d != null && d != _scroll)
            {
                var sv = d as ScrollViewer;
                if (sv != null) return sv;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        // ---------- search ----------

        static void AddSearch(Grid root, MainWindow w)
        {
            var bar = root.Children.OfType<Grid>().FirstOrDefault(g => Grid.GetRow(g) == 0);
            if (bar == null) return;

            _query = new TextBox { Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(26, 2, 6, 2) };
            System.Windows.Automation.AutomationProperties.SetName(_query, "Search settings");
            var icon = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Foreground = Ui.Muted,
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _placeholder = new TextBlock
            {
                Text = "Search settings (Ctrl+F)",
                Foreground = Ui.Muted,
                Margin = new Thickness(28, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var box = new Grid { Margin = new Thickness(140, 0, 12, 0), MaxWidth = 360, VerticalAlignment = VerticalAlignment.Center };
            box.Children.Add(_query);
            box.Children.Add(icon);
            box.Children.Add(_placeholder);
            WindowChrome.SetIsHitTestVisibleInChrome(box, true);
            Grid.SetColumn(box, 0);
            bar.Children.Add(box);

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
                    Background = UiExtras.Br("#1F1F23"),
                    BorderBrush = UiExtras.Br("#3A3D48"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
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
            foreach (var sec in Sections)
            {
                Consider(hits, seen, words, sec.Name, sec.Name, sec.Root, 0);
                Collect(sec.Root, sec.Name, words, hits, seen);
            }
            foreach (var h in hits.OrderBy(h => h.Rank).ThenBy(h => h.Pos).ThenBy(h => h.Text.Length).Take(40))
            {
                var row = new StackPanel { Tag = h };
                row.Children.Add(new TextBlock { Text = Snippet(h.Text, words[0]), Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = h.Rank == 0 ? FontWeights.SemiBold : FontWeights.Normal });
                row.Children.Add(new TextBlock { Text = h.Section, Foreground = Ui.Muted, FontSize = 11 });
                _results.Items.Add(row);
            }
            if (_results.Items.Count == 0)
                _results.Items.Add(new TextBlock { Text = "Nothing found for '" + q + "'.", Foreground = Ui.Muted, IsHitTestVisible = false });
            else _results.SelectedIndex = 0;
            _popup.IsOpen = true;
        }

        static void Collect(DependencyObject node, string section, string[] words, List<Hit> hits, HashSet<string> seen)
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

        static void Consider(List<Hit> hits, HashSet<string> seen, string[] words, string text, string section, FrameworkElement el, int rank)
        {
            string flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            string low = flat.ToLowerInvariant();
            if (!words.All(w => low.Contains(w))) return;
            if (!seen.Add(section + "\u0001" + flat)) return;
            hits.Add(new Hit { Text = flat, Section = section, Element = el, Rank = rank, Pos = low.IndexOf(words[0], StringComparison.Ordinal) });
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
            if (h == null || h.Element == null) return;
            _popup.IsOpen = false;
            for (var p = LogicalTreeHelper.GetParent(h.Element); p != null; p = LogicalTreeHelper.GetParent(p))
            {
                var ex = p as Expander;
                if (ex != null) ex.IsExpanded = true;
            }
            _scroll.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!h.Element.IsVisible) return;
                ScrollTo(h.Element, 90);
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
            static readonly Pen Edge = new Pen(UiExtras.Br("#E22E3A"), 2);
            static readonly Brush Fill = new SolidColorBrush(Color.FromArgb(40, 0xE2, 0x2E, 0x3A));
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
