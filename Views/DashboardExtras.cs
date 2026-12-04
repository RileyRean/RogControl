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
                    if (head != null) head.Text = "CPU cores";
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

    // One tile per physical core: a coloured bar for every logical core (thread), the clock and the temperature.
    public class CoresView : Border
    {
        class Bar
        {
            public ColumnDefinition Fill, Rest;
            public Border FillBox;
            public TextBlock Pct;
        }

        class Tile
        {
            public TextBlock Clock, Temp;
            public List<Bar> Bars = new List<Bar>();
        }

        static readonly Brush Grey = UiExtras.Br("#A8A8A8");
        static readonly Brush Cool = UiExtras.Br("#4FB477");
        static readonly Brush Warm = UiExtras.Br("#E0A030");
        static readonly Brush Hot = UiExtras.Br("#E05555");

        readonly Engine _e;
        readonly TextBlock _summary = new TextBlock { FontSize = 15, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _extra = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBlock _hint = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 8, 0, 0) };
        readonly UniformGrid _grid = new UniformGrid { Margin = new Thickness(-3, 4, -3, 0) };
        readonly List<Tile> _tiles = new List<Tile>();
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        string _sig = "";

        public CoresView(Engine e)
        {
            _e = e;
            UiExtras.CardStyle(this, new Thickness(0, 0, 8, 8));
            var stack = new StackPanel();
            stack.Children.Add(_summary);
            stack.Children.Add(_extra);
            stack.Children.Add(_hint);
            stack.Children.Add(_grid);
            Child = stack;
            _timer.Tick += (s, a) => UpdateView(false);
            _timer.Start();
            UpdateView(true);
        }

        static string Pct(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0", CultureInfo.InvariantCulture) + "%"; }
        static string Deg(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0", CultureInfo.InvariantCulture) + " \u00B0C"; }

        static Grid MakeBar(string label, out Bar bar)
        {
            bar = new Bar();
            var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            var lab = new TextBlock { Text = label, Foreground = Grey, VerticalAlignment = VerticalAlignment.Center };
            var track = new Border { Background = UiExtras.Br("#333333"), CornerRadius = new CornerRadius(4), Height = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var inner = new Grid();
            bar.Fill = new ColumnDefinition { Width = new GridLength(0.001, GridUnitType.Star) };
            bar.Rest = new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) };
            inner.ColumnDefinitions.Add(bar.Fill);
            inner.ColumnDefinitions.Add(bar.Rest);
            bar.FillBox = new Border { CornerRadius = new CornerRadius(4), Background = Cool };
            inner.Children.Add(bar.FillBox);
            track.Child = inner;
            bar.Pct = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Consolas") };
            Grid.SetColumn(track, 1);
            Grid.SetColumn(bar.Pct, 2);
            row.Children.Add(lab);
            row.Children.Add(track);
            row.Children.Add(bar.Pct);
            return row;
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

        void Rebuild(CpuReading c, int tc)
        {
            _grid.Children.Clear();
            _tiles.Clear();
            _grid.Columns = c.Cores.Count <= 4 ? Math.Max(1, c.Cores.Count) : 4;
            foreach (var core in c.Cores)
            {
                var t = new Tile();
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
                int bars = Math.Max(1, tc);
                for (int i = 1; i <= bars; i++)
                {
                    Bar bar;
                    var row = MakeBar(tc == 0 ? "Load" : "T" + i, out bar);
                    t.Bars.Add(bar);
                    stack.Children.Add(row);
                }
                t.Temp = new TextBlock { Foreground = Grey, Margin = new Thickness(0, 4, 0, 0) };
                stack.Children.Add(t.Temp);
                var box = new Border
                {
                    Background = UiExtras.Br("#1E1E1E"),
                    BorderBrush = UiExtras.Br("#303030"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(3),
                    Child = stack
                };
                _grid.Children.Add(box);
                _tiles.Add(t);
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
                    _grid.Children.Clear();
                    _tiles.Clear();
                    _sig = "";
                    _hint.Text = "No per-core sensors reported.";
                    return;
                }
                int tc = c.Cores.Max(x => x.ThreadLoads.Count);
                string sig = c.Cores.Count + ":" + tc + ":" + c.Cores[0].Index;
                if (sig != _sig) { Rebuild(c, tc); _sig = sig; }
                _hint.Text = tc > 1 ? "Each tile is one physical core. Its bars are the logical cores (threads) T1, T2 and so on." : "Each tile is one core.";

                for (int i = 0; i < c.Cores.Count && i < _tiles.Count; i++)
                {
                    var core = c.Cores[i];
                    var t = _tiles[i];
                    t.Clock.Text = double.IsNaN(core.Mhz) ? "" : (core.Mhz / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
                    string temp = double.IsNaN(core.Temp) ? "" : core.Temp.ToString("0", CultureInfo.InvariantCulture) + " \u00B0C";
                    t.Temp.Text = temp;
                    t.Temp.Visibility = temp.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                    if (tc == 0) SetBar(t.Bars[0], core.Load);
                    else
                    {
                        for (int k = 0; k < t.Bars.Count; k++)
                        {
                            double v;
                            SetBar(t.Bars[k], core.ThreadLoads.TryGetValue(k + 1, out v) ? v : double.NaN);
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Debug("Cores view update failed: " + ex.Message); }
        }
    }
}
