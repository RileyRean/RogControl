using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Home: which mode runs, why and what comes next, the mode buttons, the temperatures of the last half hour and the five
    // readings people look at. Everything else is one click away in the other places.
    public class HomeView : StackPanel
    {
        readonly MainWindow _w;
        readonly Engine _e;
        readonly Border _hero = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(28, 20, 28, 26), Margin = new Thickness(0, 0, 0, 14) };
        readonly TextBlock _lead = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ui.OnMode };
        readonly TextBlock _name = new TextBlock { FontSize = 62, FontWeight = FontWeights.Bold, Foreground = Ui.OnMode, LineHeight = 68, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(-2, 0, 0, 2) };
        readonly TextBlock _why = new TextBlock { FontSize = 18, FontWeight = FontWeights.Medium, Foreground = Ui.OnMode, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _next = new TextBlock { FontSize = 18, Foreground = Ui.OnMode, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 18) };
        readonly Border _notice = new Border { CornerRadius = new CornerRadius(10), Background = UiExtras.Br("#2D3137"), Padding = new Thickness(20, 14, 20, 14), Margin = new Thickness(0, 0, 0, 14), Visibility = Visibility.Collapsed };
        readonly TextBlock _noticeTitle = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _noticeText = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap };
        readonly TempGraph _graph = new TempGraph();
        readonly TextBlock[] _value = new TextBlock[5], _one = new TextBlock[5], _two = new TextBlock[5];
        readonly ColumnDefinition _battery = new ColumnDefinition(), _fans = new ColumnDefinition();
        readonly FrameworkElement _gpuKey = Key("GPU", TempGraph.GpuBrush, new DoubleCollection { 3, 2 });
        readonly Border[] _cell = new Border[5];
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        public HomeView(MainWindow w)
        {
            _w = w;
            _e = w.Engine;

            // The PC went down with an undervolt or power limits on, or Windows logged a processor error.
            var open = Ui.Primary(new Button { Content = "Open Safety" });
            open.Click += (s, a) => Shell.Open("Tuning", "Safety");
            var row = new DockPanel();
            DockPanel.SetDock(open, Dock.Right);
            open.Margin = new Thickness(16, 0, 0, 0);
            open.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(open);
            row.Children.Add(Ui.Stack(
                _noticeTitle,
                _noticeText));
            _notice.Child = row;
            Children.Add(_notice);

            _hero.Child = Ui.Stack(_lead, _name, _why, _next, new ModeSelector(w, Refresh));
            Children.Add(_hero);

            var legend = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            legend.Children.Add(Key("CPU", TempGraph.CpuBrush, null));
            legend.Children.Add(_gpuKey);
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(legend, Dock.Right);
            head.Children.Add(legend);
            head.Children.Add(new TextBlock { Text = "Temperature, last 30 minutes", FontSize = 17, FontWeight = FontWeights.SemiBold });
            Children.Add(Ui.Card(Ui.Stack(head, _graph)));

            var strip = new Grid();
            string[] labels = { "CPU", "GPU", "Fans", PcInfo.Words("Battery", "UPS"), "Screen" };
            for (int i = 0; i < 5; i++)
            {
                strip.ColumnDefinitions.Add(i == 3 ? _battery : i == 2 ? _fans : new ColumnDefinition());
                _value[i] = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
                _one[i] = new TextBlock { Foreground = Ui.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap };
                _two[i] = new TextBlock { Foreground = Ui.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap };
                var cell = _cell[i] = new Border
                {
                    BorderBrush = UiExtras.Br("#434953"), BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0), Padding = new Thickness(i == 0 ? 0 : 18, 0, 8, 0),
                    Child = Ui.Stack(new TextBlock { Text = labels[i], FontWeight = FontWeights.SemiBold }, _value[i], _one[i], _two[i])
                };
                Grid.SetColumn(cell, i);
                strip.Children.Add(cell);
            }
            Children.Add(Ui.Card(strip));

            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Refresh(); };
            _timer.Start();
            Recorder.Added += s => { if (Shell.OnScreen(_graph)) _graph.Load(); };
            Shell.WhenShown(this, () => { Refresh(); _graph.Load(); });
            Refresh();
        }

        void Notice(bool guardOn)
        {
            var crash = guardOn ? TuningGuard.Suspect : null;
            var pass = crash == null ? TuningGuard.PassNotice : null;
            bool whea = crash == null && WheaWatch.Warning;
            _notice.Visibility = crash != null || whea || pass != null ? Visibility.Visible : Visibility.Collapsed;
            _noticeTitle.Foreground = crash != null ? Ui.Bad : Ui.Warn;
            if (crash != null)
            {
                _noticeTitle.Text = Loc.T("The PC went down while an undervolt or power limits were active");
                _noticeText.Text = CrashText.Reason(crash) + " " + Loc.T("Check your values and allow them again there.");
            }
            else if (whea)
            {
                _noticeTitle.Text = Loc.T("The undervolt is probably too low");
                _noticeText.Text = CrashText.Whea;
            }
            else if (pass != null)
            {
                _noticeTitle.Text = Loc.T("The PC crashed, but probably not because of your tuning");
                _noticeText.Text = CrashText.Pass(pass);
            }
        }

        static FrameworkElement Key(string text, Brush b, DoubleCollection dash)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0) };
            p.Children.Add(new System.Windows.Shapes.Line { X1 = 0, X2 = 22, Y1 = 1, Y2 = 1, Stroke = b, StrokeThickness = 2, StrokeDashArray = dash, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
            p.Children.Add(new TextBlock { Text = text, Foreground = Ui.Muted });
            return p;
        }

        void Refresh()
        {
            var e = _e;
            var s = e.Settings;
            _hero.Background = Ui.ModeFill(NowText.Off(e) ? PState.Unknown : e.Power.Current);
            _lead.Text = Loc.T(NowText.ByHand(e) ? "Picked by hand" : NowText.Off(e) ? "Automatic mode is off" : "Chosen by Auto");
            _name.Text = NowText.ModeName(e);
            _why.Text = NowText.Why(e);
            _next.Text = NowText.Next(e);
            Notice(s.UvCrashGuard);

            var cpu = e.Cpu;
            double load = cpu == null ? double.NaN : cpu.TotalLoad;
            Set(0, NowText.Temp(e.CpuTemp), Loc.F("{0} load", Pct(load)), NowText.Watts(cpu == null ? double.NaN : cpu.PackageW));
            if (e.Power.DgpuOff) Set(1, Loc.T("Off"), Loc.T(RyzenSmu.IsAmd() ? "Eco, AMD graphics only" : "Eco, built-in graphics only"), "");
            else
            {
                bool gpuLoad;
                string gpu = NowText.Gpu(e, out gpuLoad);
                Set(1, gpu, gpuLoad ? Loc.T("Load") : Loc.F("{0} load", Pct(e.GpuOk ? e.GpuUtil : double.NaN)), NowText.Watts(e.GpuPowerW));
            }
            var c = SystemCheck.Now;
            _graph.NoGpu = GpuRules.NoTemperature(c.Nvidia, e.GpuTempSeen);
            _gpuKey.Visibility = _graph.NoGpu ? Visibility.Collapsed : Visibility.Visible;
            Tile(2, _fans, !FanRules.NoReadings(c.Asus, c.MakerFans));

            bool live = s.FanLinkEnabled && s.FanWritesEnabled && !s.DryRun && SelfTestGate.FanOk();
            string fans = e.CpuFanRpm < 0 && e.GpuFanRpm < 0 ? "–" : NowText.Rpm(Math.Max(e.CpuFanRpm, e.GpuFanRpm));
            Set(2, fans, e.CpuFanRpm < 0 && e.GpuFanRpm < 0 ? "" : Loc.F("CPU {0}, GPU {1}", NowText.Rpm(e.CpuFanRpm), NowText.Rpm(e.GpuFanRpm)), Loc.T(live ? "Your fan curves" : PcInfo.Words("Controlled by the laptop", "Controlled by the PC")));

            var b = e.Battery;
            // A desktop has no such tile, unless a UPS reports itself as a battery.
            Tile(3, _battery, b.Present || (!PcInfo.Desktop && c.Battery != Support.No));
            if (!b.Present) Set(3, "–", Loc.T("No battery found"), "");
            else
            {
                string source = !e.ChargerNow.OnAc ? Loc.T(PcInfo.Words("On battery", "On UPS")) : e.ChargerNow.IsLow ? Loc.T("Weak charger") : Loc.T("Plugged in");
                Set(3, b.Percent + " %", source, s.ChargeLimitEnabled && SystemCheck.Now.Asus != Support.No ? Loc.F("Charges up to {0} %", s.ChargeLimitPercent) : "");
            }
            Set(4, e.Display.CurrentHz > 0 ? e.Display.CurrentHz + " Hz" : "–", Loc.T(s.DisplayEnabled ? "Follows the situation" : "Not switched by RogControl"), "");
        }

        void Tile(int i, ColumnDefinition column, bool shown)
        {
            column.Width = shown ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            // In a column without width its texts would still wrap, letter by letter, and make the card tall.
            _cell[i].Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        }

        static string Pct(double v) { return double.IsNaN(v) ? "–" : v.ToString("0") + " %"; }

        void Set(int i, string value, string one, string two)
        {
            _value[i].Text = value;
            _one[i].Text = one;
            _two[i].Text = two;
        }
    }

    // The CPU and GPU temperature of the last 30 minutes, with the power mode that ran as a coloured band underneath. Point at it
    // for the values at that moment.
    internal sealed class TempGraph : FrameworkElement
    {
        internal static readonly Brush CpuBrush = UiExtras.Br("#F0F1F3"), GpuBrush = UiExtras.Br("#98A2B0");
        static readonly Pen CpuPen = Freeze(new Pen(CpuBrush, 2) { LineJoin = PenLineJoin.Round });
        static readonly Pen GpuPen = Freeze(new Pen(GpuBrush, 2) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0), LineJoin = PenLineJoin.Round });
        static readonly Pen GridPen = Freeze(new Pen(UiExtras.Br("#434953"), 1));
        static readonly Pen CursorPen = Freeze(new Pen(UiExtras.Br("#98A2B0"), 1));
        const double Left = 48, Top = 8, Bottom = 44, Minutes = 30, Low = 30, High = 100;
        List<Sample> _data = new List<Sample>();
        double _mouse = double.NaN;
        // The graphics report no temperature, so there is no line and nothing to say about it.
        public bool NoGpu;

        public TempGraph()
        {
            Height = 212;
            System.Windows.Automation.AutomationProperties.SetName(this, "Temperature, last 30 minutes");
            MouseMove += (s, a) => { _mouse = a.GetPosition(this).X; InvalidateVisual(); };
            MouseLeave += (s, a) => { _mouse = double.NaN; InvalidateVisual(); };
        }

        static Pen Freeze(Pen p) { p.Freeze(); return p; }

        public void Load()
        {
            var from = DateTime.Now.AddMinutes(-Minutes);
            _data = Recorder.RecentSamples().Where(x => x.Time >= from).ToList();
            InvalidateVisual();
        }

        FormattedText Text(string s, Brush b, double size = 13)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        internal static PState ModeOf(string recorded)
        {
            recorded = recorded ?? "";
            return recorded.EndsWith("Silent", StringComparison.Ordinal) ? PState.Saver : recorded.EndsWith("Balanced", StringComparison.Ordinal) ? PState.Balanced
                : recorded.EndsWith("Turbo", StringComparison.Ordinal) ? PState.Performance : PState.Unknown;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth - Left, h = ActualHeight - Top - Bottom;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            if (w < 60 || h < 40) return;
            var end = DateTime.Now;
            Func<DateTime, double> X = t => Left + (1 - (end - t).TotalMinutes / Minutes) * w;
            Func<double, double> Y = v => Top + h - (Math.Max(Low, Math.Min(High, v)) - Low) / (High - Low) * h;
            foreach (int v in new[] { 40, 60, 80, 100 })
            {
                double y = Math.Round(Y(v)) + 0.5;
                dc.DrawLine(GridPen, new Point(Left, y), new Point(Left + w, y));
                var t = Text(v + " °C", Ui.Muted);
                dc.DrawText(t, new Point(Left - 8 - t.Width, y - t.Height / 2));
            }
            double band = Top + h + 8;
            for (int m = 30; m >= 0; m -= 10)
            {
                var t = Text(m == 0 ? Loc.T("now") : Loc.F("{0} min ago", m), Ui.Muted);
                double x = Left + (1 - m / Minutes) * w;
                dc.DrawText(t, new Point(m == 30 ? x : m == 0 ? x - t.Width : x - t.Width / 2, band + 13));
            }
            if (_data.Count < 2)
            {
                var t = Text(Loc.T("The graph starts with the first readings."), Ui.Muted, 15);
                dc.DrawText(t, new Point(Left + (w - t.Width) / 2, Top + (h - t.Height) / 2));
                return;
            }
            // The mode band: one rectangle for each stretch of the same mode.
            int start = 0;
            for (int i = 1; i <= _data.Count; i++)
            {
                if (i < _data.Count && ModeOf(_data[i].Mode) == ModeOf(_data[start].Mode)) continue;
                double x0 = Math.Max(Left, X(_data[start].Time)), x1 = i < _data.Count ? X(_data[i].Time) : Left + w;
                if (x1 > x0) dc.DrawRectangle(Ui.ModeFill(ModeOf(_data[start].Mode)), null, new Rect(x0, band, x1 - x0, 6));
                start = i;
            }
            Line(dc, GpuPen, s => s.GpuTemp, X, Y);
            Line(dc, CpuPen, s => s.CpuTemp, X, Y);

            if (double.IsNaN(_mouse) || _mouse < Left) return;
            var at = _data.OrderBy(s => Math.Abs(X(s.Time) - _mouse)).First();
            double cx = Math.Max(Left, X(at.Time));
            dc.DrawLine(CursorPen, new Point(cx, Top), new Point(cx, Top + h));
            if (!double.IsNaN(at.CpuTemp)) dc.DrawEllipse(CpuBrush, null, new Point(cx, Y(at.CpuTemp)), 4, 4);
            if (!double.IsNaN(at.GpuTemp)) dc.DrawEllipse(GpuBrush, null, new Point(cx, Y(at.GpuTemp)), 4, 4);
            string mode = Ui.ModeName(ModeOf(at.Mode));
            var tip = Text(at.Time.ToString("HH:mm") + "   CPU " + NowText.Temp(at.CpuTemp) + (NoGpu ? "" : "   GPU " + NowText.Temp(at.GpuTemp)) + (mode.Length > 0 ? "   " + Loc.T(mode) : ""), Ui.Text, 14);
            double tx = Math.Min(Left + w - tip.Width - 16, Math.Max(Left, cx - tip.Width / 2 - 8));
            dc.DrawRoundedRectangle(UiExtras.Br("#16181B"), null, new Rect(tx, Top, tip.Width + 16, tip.Height + 8), 6, 6);
            dc.DrawText(tip, new Point(tx + 8, Top + 4));
        }

        // A line with gaps where nothing was measured or RogControl did not run.
        void Line(DrawingContext dc, Pen pen, Func<Sample, double> get, Func<DateTime, double> x, Func<double, double> y)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                bool open = false;
                DateTime last = DateTime.MinValue;
                foreach (var s in _data)
                {
                    double v = get(s);
                    if (double.IsNaN(v)) { open = false; continue; }
                    var p = new Point(Math.Max(Left, x(s.Time)), y(v));
                    if (!open || (s.Time - last).TotalSeconds > 90) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
                    open = true;
                    last = s.Time;
                }
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
    }

    // The bottom of the left rail: the mode that runs, on every page, keep awake and the dry run switch.
    public class RailStatus : StackPanel
    {
        readonly MainWindow _w;
        readonly Border _mark = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 5, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        readonly TextBlock _name = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 16 };
        readonly TextBlock _sub = new TextBlock { Foreground = Ui.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        readonly CheckBox _dry = new CheckBox { Content = "Dry run", Margin = new Thickness(10, 0, 0, 0), FontWeight = FontWeights.SemiBold };
        readonly KeepAwakeSwitches _awake;
        readonly TextBlock _dryText = new TextBlock { Foreground = Ui.Muted, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4, 0, 0) };
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

        public RailStatus(MainWindow w)
        {
            _w = w;
            var row = new DockPanel { Margin = new Thickness(10, 10, 0, 12) };
            row.Children.Add(_mark);
            row.Children.Add(Ui.Stack(_name, _sub));
            Children.Add(new Border { Height = 1, Background = UiExtras.Br("#434953") });
            Children.Add(row);
            Children.Add(_awake = new KeepAwakeSwitches(w, false) { Margin = new Thickness(10, 0, 0, 14) });
            Children.Add(_dry);
            Children.Add(_dryText);
            _dry.Click += (s, a) => { _w.ToggleDryRun(); Refresh(); };
            _timer.Tick += (s, a) => { if (_w.IsVisible) Refresh(); };
            _timer.Start();
            SettingsEvents.Replaced += Refresh;
            Refresh();
        }

        void Refresh()
        {
            var e = _w.Engine;
            bool dry = e.Settings.DryRun;
            _mark.Background = Ui.ModeFill(NowText.Off(e) ? PState.Unknown : e.Power.Current);
            _name.Text = NowText.ModeName(e);
            _sub.Text = Loc.T(NowText.ByHand(e) ? "By hand" : NowText.Off(e) ? "Auto is off" : "Auto") + (double.IsNaN(e.CpuTemp) ? "" : ", CPU " + NowText.Temp(e.CpuTemp));
            _awake.Refresh();
            _dry.IsChecked = dry;
            _dryText.Text = Loc.T(NowText.DryRun(dry));
            _dryText.Foreground = dry ? Ui.Warn : Ui.Muted;
        }
    }
}
