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

                var old = panel.Children.OfType<CpuCard>().FirstOrDefault();
                if (old != null)
                {
                    int at = panel.Children.IndexOf(old);
                    panel.Children.RemoveAt(at);
                    panel.Children.Insert(at, new CoresView(w.Engine));
                    var head = at > 0 ? panel.Children[at - 1] as TextBlock : null;
                    if (head != null) head.Text = "CPU cores and threads";
                }
            }
            catch (Exception ex) { Log.Error("Installing the dashboard extras failed: " + ex); }
        }
    }

    // A small card with a label and one big value that refreshes every two seconds while it is visible.
    public class LiveCard : Border
    {
        readonly Func<string> _text;
        readonly TextBlock _value = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = UiExtras.Br("#F0F0F0") };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public LiveCard(string label, Func<string> text)
        {
            _text = text;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 8));
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = UiExtras.Br("#A8A8A8") });
            stack.Children.Add(_value);
            Child = stack;
            _timer.Tick += (s, a) => Refresh(false);
            _timer.Start();
            Refresh(true);
        }

        void Refresh(bool force)
        {
            if (!force && !IsVisible) return;
            try { _value.Text = _text(); }
            catch (Exception ex) { Log.Debug("Live card update failed: " + ex.Message); }
        }
    }

    // Two sections: one tile per physical core (average load, clock, temperature, which CPU numbers belong to it)
    // and one tile per thread (logical processor) that says which core it belongs to.
    public class CoresView : Border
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

        static readonly Brush Grey = UiExtras.Br("#A8A8A8");
        static readonly Brush Cool = UiExtras.Br("#4FB477");
        static readonly Brush Warm = UiExtras.Br("#E0A030");
        static readonly Brush Hot = UiExtras.Br("#E05555");

        readonly Engine _e;
        readonly TextBlock _summary = new TextBlock { FontSize = 15, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _extra = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock _coreHead = new TextBlock { Text = "Physical cores", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) };
        readonly TextBlock _coreHint = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly UniformGrid _coreGrid = new UniformGrid { Margin = new Thickness(-3, 4, -3, 0) };
        readonly TextBlock _threadHead = new TextBlock { Text = "Threads (logical processors)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) };
        readonly TextBlock _threadHint = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        readonly UniformGrid _threadGrid = new UniformGrid { Margin = new Thickness(-3, 4, -3, 0) };
        readonly List<CoreTile> _coreTiles = new List<CoreTile>();
        readonly List<Bar> _threadBars = new List<Bar>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        string _sig = "";

        public CoresView(Engine e)
        {
            _e = e;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 8));
            var stack = new StackPanel();
            stack.Children.Add(_summary);
            stack.Children.Add(_extra);
            stack.Children.Add(_coreHead);
            stack.Children.Add(_coreHint);
            stack.Children.Add(_coreGrid);
            stack.Children.Add(_threadHead);
            stack.Children.Add(_threadHint);
            stack.Children.Add(_threadGrid);
            Child = stack;
            _timer.Tick += (s, a) => UpdateView(false);
            _timer.Start();
            UpdateView(true);
        }

        static string Pct(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0", CultureInfo.InvariantCulture) + "%"; }
        static string Deg(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0", CultureInfo.InvariantCulture) + " \u00B0C"; }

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

        static Border Box(UIElement child, double pad)
        {
            return new Border
            {
                Background = UiExtras.Br("#1E1E1E"),
                BorderBrush = UiExtras.Br("#303030"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(pad + 2, pad, pad + 2, pad),
                Margin = new Thickness(3),
                Child = child
            };
        }

        // Tile of one physical core.
        CoreTile MakeCoreTile(CoreReading core, int firstCpu, int perCore, out Border box)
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

            string cpus = string.Join(" + ", Enumerable.Range(firstCpu, perCore).Select(n => "CPU " + n));
            stack.Children.Add(new TextBlock { Text = cpus, Foreground = Grey, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
            t.Temp = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 2, 0, 0) };
            stack.Children.Add(t.Temp);
            box = Box(stack, 8);
            return t;
        }

        // Tile of one thread; says which core it belongs to.
        Border MakeThreadTile(int cpu, int coreIndex, int thread, out Bar bar)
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
            stack.Children.Add(new TextBlock { Text = "Core " + coreIndex + " \u00B7 T" + thread, Foreground = Grey, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
            return Box(stack, 6);
        }

        void Rebuild(CpuReading c, int tc)
        {
            _coreGrid.Children.Clear();
            _threadGrid.Children.Clear();
            _coreTiles.Clear();
            _threadBars.Clear();
            int perCore = Math.Max(1, tc);
            _coreGrid.Columns = c.Cores.Count <= 4 ? Math.Max(1, c.Cores.Count) : 4;
            for (int i = 0; i < c.Cores.Count; i++)
            {
                Border box;
                var t = MakeCoreTile(c.Cores[i], i * perCore, tc > 0 ? perCore : 1, out box);
                _coreGrid.Children.Add(box);
                _coreTiles.Add(t);
            }
            if (tc > 0)
            {
                int total = c.Cores.Count * perCore;
                _threadGrid.Columns = total <= 8 ? Math.Max(1, total) : 8;
                for (int i = 0; i < c.Cores.Count; i++)
                {
                    for (int k = 0; k < perCore; k++)
                    {
                        Bar bar;
                        _threadGrid.Children.Add(MakeThreadTile(i * perCore + k, c.Cores[i].Index, k + 1, out bar));
                        _threadBars.Add(bar);
                    }
                }
            }
        }

        void UpdateView(bool force)
        {
            try
            {
                if (!force && !IsVisible) return;
                var c = _e.Cpu;
                if (c == null) return;
                var clocks = c.Cores.Where(x => !double.IsNaN(x.Mhz)).Select(x => x.Mhz).ToList();
                string avg = clocks.Count == 0 ? "n/a" : (clocks.Average() / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
                string es = _e.EnergySaverOn == null ? "unknown" : _e.EnergySaverOn.Value ? "on" : "off";
                _summary.Text = "Load " + Pct(c.TotalLoad) + "      Average clock " + avg + "      Hottest sensor " + Deg(c.MaxTemp);
                string others = string.Join("   ", c.Temps.Select(t => t.Key + " " + t.Value.ToString("0", CultureInfo.InvariantCulture) + " \u00B0C"));
                _extra.Text = "Windows energy saver: " + es + "      VRR: " + _e.Vrr.Status + (others.Length > 0 ? "      " + others : "")
                    + (c.Temps.Count == 0 && double.IsNaN(c.MaxTemp) ? "      No CPU temperature sensors reported (PawnIO missing or not running as administrator?)" : "");

                if (c.Cores.Count == 0)
                {
                    _coreGrid.Children.Clear();
                    _threadGrid.Children.Clear();
                    _coreTiles.Clear();
                    _threadBars.Clear();
                    _sig = "";
                    _coreHint.Text = "No per-core sensors reported.";
                    _threadHead.Visibility = Visibility.Collapsed;
                    _threadHint.Visibility = Visibility.Collapsed;
                    return;
                }
                int tc = c.Cores.Max(x => x.ThreadLoads.Count);
                string sig = c.Cores.Count + ":" + tc + ":" + c.Cores[0].Index;
                if (sig != _sig) { Rebuild(c, tc); _sig = sig; }

                bool threads = tc > 0;
                _threadHead.Visibility = threads ? Visibility.Visible : Visibility.Collapsed;
                _threadHint.Visibility = threads ? Visibility.Visible : Visibility.Collapsed;
                _coreHint.Text = tc > 1 ? "Each tile is one physical core with the average of its " + tc + " threads. The CPU numbers under the bar are its threads." : "Each tile is one core.";
                _threadHint.Text = "Each tile is one thread (logical processor), numbered like Windows does. The small text says which core it belongs to.";

                for (int i = 0; i < c.Cores.Count && i < _coreTiles.Count; i++)
                {
                    var core = c.Cores[i];
                    var t = _coreTiles[i];
                    t.Clock.Text = double.IsNaN(core.Mhz) ? "" : (core.Mhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
                    string temp = double.IsNaN(core.Temp) ? "" : core.Temp.ToString("0", CultureInfo.InvariantCulture) + " \u00B0C";
                    t.Temp.Text = temp;
                    t.Temp.Visibility = temp.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                    SetBar(t.Bar, core.Load);
                }
                if (threads)
                {
                    int perCore = Math.Max(1, tc);
                    for (int i = 0; i < c.Cores.Count; i++)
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
