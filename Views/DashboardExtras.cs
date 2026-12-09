using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Second pass over the Dashboard: adds a CPU load card to the first row and replaces the old text table of cores with tiles.
    public static class DashboardExtras
    {
        public static void Install(MainWindow w)
        {
            try
            {
                var tabs = App.FindTabs(w);
                var dash = tabs != null && tabs.Items.Count > 0 ? tabs.Items[0] as TabItem : null;
                var sv = dash != null ? dash.Content as ScrollViewer : null;
                var panel = sv != null ? sv.Content as StackPanel : null;
                if (panel == null) { Log.Warn("Dashboard not recognised: CPU load card and core tiles not added"); return; }

                panel.Children.Insert(0, new ProfileBar(w));
                var top = panel.Children.OfType<UniformGrid>().FirstOrDefault();
                if (top != null)
                {
                    top.Columns = 5;
                    top.Children.Insert(0, new LiveCard("CPU load", () =>
                    {
                        var c = w.Engine.Cpu;
                        return c == null || double.IsNaN(c.TotalLoad) ? "n/a" : c.TotalLoad.ToString("0", CultureInfo.InvariantCulture) + "%";
                    }));
                }
            }
            catch (Exception ex) { Log.Error("Installing the dashboard extras failed: " + ex); }
        }
    }

    // A small card with a label, one big value and an optional small line under it; refreshes every two seconds while it is visible.
    public class LiveCard : Border
    {
        readonly Func<string> _text, _subText;
        readonly TextBlock _value = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = UiExtras.Br("#F0F0F0") };
        readonly TextBlock _sub = new TextBlock { FontSize = 11, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public LiveCard(string label, Func<string> text, Func<string> sub = null)
        {
            _text = text;
            _subText = sub;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 8));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Ui.Muted });
            stack.Children.Add(_value);
            if (sub != null) stack.Children.Add(_sub);
            Child = stack;
            _timer.Tick += (s, a) => Refresh(false);
            _timer.Start();
            Refresh(true);
        }

        void Refresh(bool force)
        {
            if (!force && !Shell.OnScreen(this)) return;
            try
            {
                _value.Text = _text();
                if (_subText != null) _sub.Text = _subText();
            }
            catch (Exception ex) { Log.Debug("Live card update failed: " + ex.Message); }
        }
    }

    // Two separate cards:
    // 1) Physical cores: one tile per core (average load, clock, temperature, CCD and the Windows CPU numbers of its threads).
    // 2) Threads: one small tile per thread (logical processor), either grouped in a box per core or listed by Windows CPU number
    //    with the core written on each tile. Each CCD has its own colour, and pointing at a core lights up its threads (and back).
    public class CoresView : StackPanel
    {
        class Bar
        {
            public ColumnDefinition Fill, Rest;
            public Border FillBox;
            public TextBlock Pct;
        }

        class CoreTile
        {
            public TextBlock Clock, Temp;
            public Bar Bar;
        }

        static readonly Brush Grey = Ui.Muted;
        static readonly Brush Cool = Ui.Good;
        static readonly Brush Warm = Ui.Warn;
        static readonly Brush Hot = Ui.Bad;
        static readonly Brush Edge = UiExtras.Br("#303030");
        static readonly Brush Lit = UiExtras.Br("#F0F0F0");
        static readonly Brush[] CcdColors = { UiExtras.Br("#4F8FE0"), UiExtras.Br("#B07AE0"), UiExtras.Br("#E0A030"), UiExtras.Br("#4FB477") };

        readonly Engine _e;
        readonly Border _coreCard = new Border();
        readonly Border _threadCard = new Border();
        readonly TextBlock _summary = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _extra = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock _coreHead = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _coreHint = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly UniformGrid _coreGrid = new UniformGrid { Margin = new Thickness(-3, 4, -3, 0) };
        readonly TextBlock _threadHead = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _threadHint = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly UniformGrid _threadGrid = new UniformGrid { Margin = new Thickness(-3, 4, -3, 0) };
        readonly RadioButton _byCore = new RadioButton { Content = "Grouped by core", GroupName = "ThreadOrder", Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly RadioButton _byCpu = new RadioButton { Content = "By CPU number (like Task Manager)", GroupName = "ThreadOrder", Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _legend = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly List<CoreTile> _coreTiles = new List<CoreTile>();
        readonly List<Bar> _threadBars = new List<Bar>();
        // Per core: its tile in the core card and the boxes that show its threads, so pointing at one lights up the other.
        readonly List<Border> _coreBoxes = new List<Border>();
        readonly List<List<Border>> _threadBoxes = new List<List<Border>>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        string _sig = "";

        public CoresView(Engine e)
        {
            _e = e;
            UiExtras.CardStyle(_coreCard, new Thickness(0, 0, 8, 8));
            UiExtras.CardStyle(_threadCard, new Thickness(0, 0, 8, 8));

            // Same form as the other cards: title first, the summary values, then the explanation and the tiles.
            var cores = new StackPanel();
            cores.Children.Add(_coreHead);
            cores.Children.Add(_summary);
            cores.Children.Add(_extra);
            cores.Children.Add(_coreHint);
            cores.Children.Add(_coreGrid);
            cores.Children.Add(_legend);
            _coreCard.Child = cores;

            // Title with the order choice on its right, like Ui.Title (whose text is fixed, while this one shows the count).
            var threads = new StackPanel();
            var head = new DockPanel { LastChildFill = true };
            var order = new StackPanel { Orientation = Orientation.Horizontal };
            order.Children.Add(_byCore);
            order.Children.Add(_byCpu);
            DockPanel.SetDock(order, Dock.Right);
            head.Children.Add(order);
            head.Children.Add(_threadHead);
            threads.Children.Add(head);
            threads.Children.Add(_threadHint);
            threads.Children.Add(_threadGrid);
            _threadCard.Child = threads;

            Children.Add(_coreCard);
            Children.Add(_threadCard);

            _byCore.IsChecked = e.Settings.DashThreadsByCore;
            _byCpu.IsChecked = !e.Settings.DashThreadsByCore;
            RoutedEventHandler pick = (s, a) =>
            {
                bool byCore = _byCore.IsChecked == true;
                if (byCore == _e.Settings.DashThreadsByCore) return;
                _e.Settings.DashThreadsByCore = byCore;
                ConfigService.Save(_e.Settings);
                _sig = "";
                UpdateView(true);
            };
            _byCore.Checked += pick;
            _byCpu.Checked += pick;
            SettingsEvents.Replaced += () =>
            {
                _byCore.IsChecked = _e.Settings.DashThreadsByCore;
                _byCpu.IsChecked = !_e.Settings.DashThreadsByCore;
                _sig = "";
                UpdateView(true);
            };

            _timer.Tick += (s, a) => UpdateView(false);
            _timer.Start();
            UpdateView(true);
        }

        static string Pct(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0", CultureInfo.InvariantCulture) + "%"; }
        static string Deg(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0", CultureInfo.InvariantCulture) + " °C"; }

        static Border MakeTrack(Bar bar)
        {
            var track = new Border { Background = UiExtras.Br("#333333"), CornerRadius = new CornerRadius(4), Height = 10, VerticalAlignment = VerticalAlignment.Center };
            var inner = new Grid();
            bar.Fill = new ColumnDefinition { Width = new GridLength(0.001, GridUnitType.Star) };
            bar.Rest = new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) };
            inner.ColumnDefinitions.Add(bar.Fill);
            inner.ColumnDefinitions.Add(bar.Rest);
            bar.FillBox = new Border { CornerRadius = new CornerRadius(4), Background = Cool };
            inner.Children.Add(bar.FillBox);
            track.Child = inner;
            return track;
        }

        static void SetBar(Bar b, double v)
        {
            if (double.IsNaN(v))
            {
                b.Fill.Width = new GridLength(0.001, GridUnitType.Star);
                b.Rest.Width = new GridLength(100, GridUnitType.Star);
                b.Pct.Text = "n/a";
                return;
            }
            v = Math.Max(0, Math.Min(100, v));
            b.Fill.Width = new GridLength(Math.Max(0.001, v), GridUnitType.Star);
            b.Rest.Width = new GridLength(Math.Max(0.001, 100 - v), GridUnitType.Star);
            b.FillBox.Background = v >= 80 ? Hot : v >= 50 ? Warm : Cool;
            b.Pct.Text = v.ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        // A tile with a coloured stripe on the left (the CCD colour).
        static Border Box(UIElement child, double pad, Brush stripe, string bg = "#1E1E1E")
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(stripe != null ? 4 : 0) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            if (stripe != null) grid.Children.Add(new Border { Background = stripe, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 0) });
            var inner = new Border { Padding = new Thickness(pad + 2, pad, pad + 2, pad), Child = child };
            Grid.SetColumn(inner, 1);
            grid.Children.Add(inner);
            return new Border
            {
                Background = UiExtras.Br(bg),
                BorderBrush = Edge,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(3),
                Child = grid
            };
        }

        // Windows logical processors of the n-th core in the sensor list. Taken from the Windows topology when it matches the sensors,
        // otherwise numbered the usual way (core 0 = CPU 0 + 1, core 1 = CPU 2 + 3, ...).
        static List<int> ThreadsOf(int i, int count, int perCore)
        {
            var topo = CpuTopology.Cores;
            if (CpuTopology.FromWindows && topo.Count == count && i < topo.Count) return topo[i].Threads;
            return Enumerable.Range(i * perCore, perCore).ToList();
        }

        // CCD of the n-th core, or -1 when there is only one (or the topology does not match the sensors).
        static int CcdIndex(int i, int count)
        {
            var topo = CpuTopology.Cores;
            if (CpuTopology.Ccds.Count < 2 || topo.Count != count || i >= topo.Count) return -1;
            return topo[i].Ccd;
        }

        static string CcdName(int ccd)
        {
            if (ccd < 0) return "";
            return "CCD " + (ccd + 1) + (ccd == CpuTopology.BigCacheCcd ? " (V-Cache)" : "");
        }

        static Brush CcdBrush(int ccd) { return ccd < 0 ? null : CcdColors[ccd % CcdColors.Length]; }

        void Highlight(int core, bool on)
        {
            if (core < 0) return;
            var brush = on ? Lit : Edge;
            if (core < _coreBoxes.Count) _coreBoxes[core].BorderBrush = brush;
            if (core < _threadBoxes.Count) foreach (var b in _threadBoxes[core]) b.BorderBrush = brush;
        }

        void Hover(Border b, int core)
        {
            b.MouseEnter += (s, a) => Highlight(core, true);
            b.MouseLeave += (s, a) => Highlight(core, false);
        }

        // Tile of one physical core.
        CoreTile MakeCoreTile(CoreReading core, List<int> threads, int ccd, out Border box)
        {
            var t = new CoreTile { Bar = new Bar() };
            var stack = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = "Core " + core.Index, FontWeight = FontWeights.SemiBold };
            t.Clock = new TextBlock { Foreground = Grey };
            Grid.SetColumn(t.Clock, 1);
            head.Children.Add(name);
            head.Children.Add(t.Clock);
            stack.Children.Add(head);

            var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            var track = MakeTrack(t.Bar);
            track.Margin = new Thickness(0, 0, 8, 0);
            t.Bar.Pct = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas") };
            Grid.SetColumn(t.Bar.Pct, 1);
            row.Children.Add(track);
            row.Children.Add(t.Bar.Pct);
            stack.Children.Add(row);

            string cpus = (ccd >= 0 ? CcdName(ccd) + " · " : "") + "Threads: " + string.Join(", ", threads.Select(n => "CPU " + n));
            stack.Children.Add(new TextBlock { Text = cpus, Foreground = Grey, FontSize = 11, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
            t.Temp = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 2, 0, 0) };
            stack.Children.Add(t.Temp);
            box = Box(stack, 8, CcdBrush(ccd));
            return t;
        }

        // Small tile of one thread. With 'core' text it says which core it belongs to (list layout).
        static Border MakeThreadTile(int cpu, string core, Brush stripe, out Bar bar)
        {
            bar = new Bar();
            var stack = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = "CPU " + cpu, FontWeight = FontWeights.SemiBold };
            bar.Pct = new TextBlock { FontFamily = new FontFamily("Consolas") };
            Grid.SetColumn(bar.Pct, 1);
            head.Children.Add(name);
            head.Children.Add(bar.Pct);
            stack.Children.Add(head);
            var track = MakeTrack(bar);
            track.Margin = new Thickness(0, 5, 0, 0);
            stack.Children.Add(track);
            if (core != null) stack.Children.Add(new TextBlock { Text = core, Foreground = Grey, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
            return Box(stack, 5, stripe, "#1A1A1A");
        }

        void Rebuild(CpuReading c, int tc)
        {
            _coreGrid.Children.Clear();
            _threadGrid.Children.Clear();
            _coreTiles.Clear();
            _threadBars.Clear();
            _coreBoxes.Clear();
            _threadBoxes.Clear();
            int perCore = Math.Max(1, tc);
            int n = c.Cores.Count;
            _coreGrid.Columns = n <= 4 ? Math.Max(1, n) : 4;
            for (int i = 0; i < n; i++)
            {
                Border box;
                var threads = ThreadsOf(i, n, tc > 0 ? perCore : 1);
                var t = MakeCoreTile(c.Cores[i], threads, CcdIndex(i, n), out box);
                Hover(box, i);
                _coreGrid.Children.Add(box);
                _coreTiles.Add(t);
                _coreBoxes.Add(box);
                _threadBoxes.Add(new List<Border>());
            }
            if (tc <= 0) return;

            var bars = new Bar[n * perCore];
            bool byCore = _e.Settings.DashThreadsByCore;
            if (byCore)
            {
                // One box per core holding its threads side by side.
                _threadGrid.Columns = n <= 4 ? Math.Max(1, n) : 4;
                for (int i = 0; i < n; i++)
                {
                    var threads = ThreadsOf(i, n, perCore);
                    int ccd = CcdIndex(i, n);
                    var inner = new StackPanel();
                    inner.Children.Add(new TextBlock { Text = "Core " + c.Cores[i].Index + (ccd >= 0 ? "  ·  " + CcdName(ccd) : ""), FontWeight = FontWeights.SemiBold, Margin = new Thickness(3, 0, 0, 2) });
                    var row = new UniformGrid { Columns = perCore, Margin = new Thickness(-3, 0, -3, 0) };
                    for (int k = 0; k < perCore; k++)
                    {
                        Bar bar;
                        int cpu = k < threads.Count ? threads[k] : i * perCore + k;
                        row.Children.Add(MakeThreadTile(cpu, null, null, out bar));
                        bars[i * perCore + k] = bar;
                    }
                    inner.Children.Add(row);
                    var group = Box(inner, 5, CcdBrush(ccd));
                    Hover(group, i);
                    _threadBoxes[i].Add(group);
                    _threadGrid.Children.Add(group);
                }
            }
            else
            {
                // Ordered by Windows CPU number, so the grid reads CPU 0, 1, 2, ... like Task Manager; each tile names its core.
                int total = n * perCore;
                _threadGrid.Columns = total <= 8 ? Math.Max(1, total) : 8;
                var tiles = new List<KeyValuePair<int, Border>>();
                for (int i = 0; i < n; i++)
                {
                    var threads = ThreadsOf(i, n, perCore);
                    int ccd = CcdIndex(i, n);
                    for (int k = 0; k < perCore; k++)
                    {
                        Bar bar;
                        int cpu = k < threads.Count ? threads[k] : i * perCore + k;
                        var tile = MakeThreadTile(cpu, "Core " + c.Cores[i].Index + (perCore > 1 ? " · thread " + (k + 1) : ""), CcdBrush(ccd), out bar);
                        Hover(tile, i);
                        _threadBoxes[i].Add(tile);
                        tiles.Add(new KeyValuePair<int, Border>(cpu, tile));
                        bars[i * perCore + k] = bar;
                    }
                }
                foreach (var t in tiles.OrderBy(x => x.Key)) _threadGrid.Children.Add(t.Value);
            }
            _threadBars.AddRange(bars);
        }

        void UpdateView(bool force)
        {
            try
            {
                if (!force && !Shell.OnScreen(this)) return;
                var c = _e.Cpu;
                if (c == null) return;
                var clocks = c.Cores.Where(x => !double.IsNaN(x.Mhz)).Select(x => x.Mhz).ToList();
                string avg = clocks.Count == 0 ? "n/a" : (clocks.Average() / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
                string es = _e.EnergySaverOn == null ? "unknown" : _e.EnergySaverOn.Value ? "on" : "off";
                var topoNow = CpuTopology.Cores;
                _summary.Text = topoNow.Count + " cores / " + topoNow.Sum(x => x.Threads.Count) + " threads      Load " + Pct(c.TotalLoad) + "      Average clock " + avg + "      Hottest sensor " + Deg(c.MaxTemp);
                string others = string.Join("   ", c.Temps.Select(t => t.Key + " " + t.Value.ToString("0", CultureInfo.InvariantCulture) + " °C"));
                _extra.Text = "Windows energy saver: " + es + (_e.Settings.UseEnergySaver && _e.Power.EnergySaverStatus.Length > 0 ? " (RogControl: " + _e.Power.EnergySaverStatus + ")" : "") + "      VRR: " + _e.Vrr.Status + (others.Length > 0 ? "      " + others : "")
                    + (c.Temps.Count == 0 && double.IsNaN(c.MaxTemp) ? "      No CPU temperature sensors reported (PawnIO missing or not running as administrator?)" : "");

                if (c.Cores.Count == 0)
                {
                    _coreGrid.Children.Clear();
                    _threadGrid.Children.Clear();
                    _coreTiles.Clear();
                    _threadBars.Clear();
                    _coreBoxes.Clear();
                    _threadBoxes.Clear();
                    _sig = "";
                    _coreHead.Text = "Physical cores";
                    _coreHint.Text = "No per-core sensors reported.";
                    _legend.Text = "";
                    _threadCard.Visibility = Visibility.Collapsed;
                    return;
                }
                int tc = c.Cores.Max(x => x.ThreadLoads.Count);
                string sig = c.Cores.Count + ":" + tc + ":" + c.Cores[0].Index + ":" + _e.Settings.DashThreadsByCore;
                if (sig != _sig) { Rebuild(c, tc); _sig = sig; }

                int n = c.Cores.Count;
                bool threads = tc > 0;
                _threadCard.Visibility = threads ? Visibility.Visible : Visibility.Collapsed;
                int winCores = CpuTopology.Cores.Count;
                _coreHead.Text = !CpuTopology.FromWindows || n == winCores
                    ? "Physical cores (" + n + ")"
                    : "Core sensors (" + n + ") - Windows reports " + winCores + " physical cores";
                _threadHead.Text = "Threads (" + (n * Math.Max(1, tc)) + ")";
                _coreHint.Text = tc > 1
                    ? "One tile per physical core with the average load of its " + tc + " threads; 'Threads' lists the Windows CPU numbers that run on it."
                    : "One tile per core.";
                _threadHint.Text = _e.Settings.DashThreadsByCore
                    ? "One tile per thread (the CPU numbers Windows and Task Manager use), in a box per physical core. Point at a core or a box to see which belong together."
                    : "One tile per thread in Windows CPU order, like Task Manager; each tile names its physical core. Point at a tile to light up its core.";
                var ccds = CpuTopology.Ccds;
                _legend.Text = ccds.Count >= 2 && CpuTopology.Cores.Count == n
                    ? "Colour stripe = CCD (core chiplet): " + string.Join(", ", ccds.Select(x => (x.Index == 0 ? "blue" : x.Index == 1 ? "purple" : "colour " + (x.Index + 1)) + " " + CcdName(x.Index) + " with " + x.CoreCount + " cores"))
                        + (CpuTopology.BigCacheCcd >= 0 ? ". Games usually run best on the V-Cache CCD." : ".")
                    : "";
                _legend.Visibility = _legend.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

                for (int i = 0; i < n && i < _coreTiles.Count; i++)
                {
                    var core = c.Cores[i];
                    var t = _coreTiles[i];
                    t.Clock.Text = double.IsNaN(core.Mhz) ? "" : (core.Mhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
                    string temp = double.IsNaN(core.Temp) ? "" : core.Temp.ToString("0", CultureInfo.InvariantCulture) + " °C";
                    t.Temp.Text = temp;
                    t.Temp.Visibility = temp.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                    SetBar(t.Bar, core.Load);
                }
                if (threads)
                {
                    int perCore = Math.Max(1, tc);
                    for (int i = 0; i < n; i++)
                    {
                        for (int k = 0; k < perCore; k++)
                        {
                            int at = i * perCore + k;
                            if (at >= _threadBars.Count) break;
                            double v;
                            SetBar(_threadBars[at], c.Cores[i].ThreadLoads.TryGetValue(k + 1, out v) ? v : double.NaN);
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Cores view update failed: " + ex.Message); }
        }
    }
}
