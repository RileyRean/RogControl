using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Tuning, Fans: a graph editor for the CPU, GPU and mid fan curves, beside the text box of the chosen fan (which stays: it is faster for
    // exact values). The graph and the text are kept in step both ways: text that parses (MainWindow.ParseCurve, the same
    // rules Apply uses) redraws the graph, and a point moved in the graph rewrites the text in the same 'temp,percent' format.
    // The editor never saves or sends anything: the bar at the bottom applies the text boxes, and the fan
    // service keeps its own limits (clamps, 100 % from the safety temperature).
    public class FanCurveEditor : StackPanel
    {
        static readonly string[] Names = { "CPU fan", "GPU fan", "Mid fan" };

        readonly MainWindow _w;
        readonly TextBox[] _boxes;
        readonly List<FanPoint>[] _curves = new List<FanPoint>[3];
        readonly bool[] _valid = { true, true, true };
        readonly RadioButton[] _pick = new RadioButton[3];
        readonly FanCurveGraph _graph;
        readonly TextBlock _status = Ui.Status(), _weak = Ui.Status();
        readonly DispatcherTimer _live = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        readonly AppSettings _probe = new AppSettings();  // only to ask FanLinkService.SafetyTemp about the typed value
        int _cur;
        bool _writing;

        public FanCurveEditor(MainWindow w)
        {
            _w = w;
            _boxes = new[] { w.tbCpuCurve, w.tbGpuCurve, w.tbMidCurve };
            // The curves first: the graph reads them as soon as it is created.
            for (int i = 0; i < 3; i++) _curves[i] = MainWindow.ParseCurve(_boxes[i].Text) ?? new List<FanPoint>();
            Margin = new Thickness(0, 10, 0, 6);

            var pickRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            pickRow.Children.Add(new TextBlock { Text = "Curve in the graph", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                _pick[i] = new RadioButton { Content = Names[i], GroupName = "FanCurveGraphPick", Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = FanCurveGraph.Colors[i] };
                _pick[i].Checked += (s, a) => Show(k);
                pickRow.Children.Add(_pick[i]);
            }

            _graph = new FanCurveGraph(this);
            _graph.Edited += GraphEdited;

            Children.Add(pickRow);
            var texts = Ui.Stack(new TextBlock { Text = "°C,percent per line", Margin = new Thickness(0, 0, 0, 4) });
            for (int i = 0; i < 3; i++)
            {
                ((Panel)_boxes[i].Parent).Children.Remove(_boxes[i]);
                System.Windows.Automation.AutomationProperties.SetName(_boxes[i], Names[i]);
                texts.Children.Add(_boxes[i]);
            }
            Children.Add(Ui.Beside(_graph, texts));
            _weak.Foreground = Ui.Warn;
            Children.Add(_weak);
            Children.Add(Ui.Note("Drag a point, or Tab into the graph and use the arrow keys (1 \u00B0C or 1 %, with Shift 5); Tab moves to the next point. Double-click adds a point, Delete removes the chosen one. The text changes with the graph."));
            Children.Add(_status);

            for (int i = 0; i < 3; i++)
            {
                int k = i;
                _boxes[i].TextChanged += (s, a) => TextEdited(k);
            }
            w.tbSafety.TextChanged += (s, a) => { _graph.InvalidateVisual(); ShowWeak(); };
            // The curves are used only while the fans are linked.
            w.chkFan.Checked += (s, a) => ShowWeak();
            w.chkFan.Unchecked += (s, a) => ShowWeak();
            w.chkMid.Click += (s, a) => _graph.InvalidateVisual();
            _pick[0].IsChecked = true;
            _live.Tick += (s, a) => { if (Shell.OnScreen(this)) { _graph.InvalidateVisual(); ShowWeak(); } };
            _live.Start();
        }

        // ---------- for the graph ----------

        internal int Current { get { return _cur; } }
        internal string CurrentName { get { return Names[_cur]; } }
        internal List<FanPoint> Curve(int k) { return _curves[k]; }
        internal bool MidShown { get { return _midThere && _w.chkMid.IsChecked == true; } }

        // The safety temperature as the fan service uses it (FanLinkService.SafetyTemp): the typed value when it is a number,
        // else the saved one. From there the fans run at 100 % whatever the curve says.
        internal double SafetyTemp
        {
            get
            {
                int v;
                _probe.FanSafetyTemp = int.TryParse((_w.tbSafety.Text ?? "").Trim(), out v) ? Math.Max(60, Math.Min(95, v)) : _w.Engine.Settings.FanSafetyTemp;
                return FanLinkService.SafetyTemp(_probe);
            }
        }

        // The temperature the chosen curve follows right now and the fan speed set from it; NaN when the fans are not
        // controlled by RogControl (linked fans off, or no temperature).
        internal void Live(out double temp, out double pct, out bool preview)
        {
            temp = double.NaN; pct = double.NaN; preview = false;
            var e = _w.Engine;
            if (e == null || !e.Settings.FanLinkEnabled) return;
            preview = !e.Settings.FanWritesEnabled || e.Settings.DryRun || !SelfTestGate.FanOk();
            if (_cur == 2)
            {
                if (!e.Settings.MidFanEnabled || !e.MidSupported) return;
                string src = e.Settings.MidFanSource;
                temp = src == "gpu" ? e.GpuTemp : src == "max" ? e.Fans.EffectiveTemp : e.CpuTemp;
                pct = e.Fans.MidPct > 0 ? e.Fans.MidPct : double.NaN;
            }
            else
            {
                temp = e.Fans.EffectiveTemp;
                pct = _cur == 0 ? e.Fans.CpuPct : e.Fans.GpuPct;
            }
            if (!TempSanity.Plausible(temp)) { temp = double.NaN; pct = double.NaN; }
        }

        // Without a third fan its curve is not offered in the graph either.
        internal void ShowMid(bool there)
        {
            _pick[2].Visibility = there ? Visibility.Visible : Visibility.Collapsed;
            if (!there && _cur == 2) _pick[0].IsChecked = true;
            _midThere = there;
            _graph.InvalidateVisual();
        }
        bool _midThere = true;

        // ---------- syncing ----------

        void Show(int k)
        {
            _cur = k;
            for (int i = 0; i < 3; i++) _boxes[i].Visibility = i == k ? Visibility.Visible : Visibility.Collapsed;
            _graph.ResetSelection();
            _graph.InvalidateVisual();
            ShowStatus();
        }

        void TextEdited(int k)
        {
            if (_writing) return;
            var c = MainWindow.ParseCurve(_boxes[k].Text);
            _valid[k] = c != null;
            if (c != null) _curves[k] = c;
            if (k == _cur) { _graph.ResetSelection(); _graph.InvalidateVisual(); }
            ShowStatus();
        }

        void GraphEdited()
        {
            var pts = _curves[_cur];
            _writing = true;
            try { _boxes[_cur].Text = MainWindow.CurveText(pts); }
            finally { _writing = false; }
            // ParseCurve (Apply) needs two points: a graph started on an empty curve has one after the first click.
            _valid[_cur] = pts.Count >= 2;
            ShowStatus();
        }

        // Only a warning: the curve can still be applied.
        void ShowWeak()
        {
            int safety = (int)SafetyTemp;
            var l = new List<string>();
            for (int i = 0; i < 2 && _w.chkFan.IsChecked == true; i++)
            {
                var c = FanCurveRules.Check(_curves[i], safety);
                string name = Loc.T(Names[i]);
                if (c.StoppedAt70) l.Add(Loc.F("{0}: still stopped at 70 \u00B0C.", name));
                if (c.At80 >= 0) l.Add(Loc.F("{0}: only {1} % at 80 \u00B0C.", name, c.At80));
                if (c.FallsFrom >= 0) l.Add(Loc.F("{0}: slows down above {1} \u00B0C although it gets hotter.", name, c.FallsFrom));
            }
            if (l.Count > 0) l.Add(Loc.F("The fans start fully only at the safety temperature ({0} \u00B0C). Until then the laptop can get hot and slow down. You can still use this curve.", safety));
            _weak.Text = string.Join(" ", l);
        }

        void ShowStatus()
        {
            ShowWeak();
            var bad = Enumerable.Range(0, 3).Where(i => !_valid[i]).Select(i => Names[i]).ToList();
            _status.Foreground = bad.Count > 0 ? Ui.Warn : Ui.Muted;
            _status.Text = bad.Count == 0 ? ""
                : "The " + string.Join(" and ", bad) + " text has fewer than two valid 'temp,percent' lines: the graph shows the last valid curve, and the changes cannot be applied yet.";
        }
    }

    // Temperature against fan speed (0..100 %). Flat at both ends, as FanLinkService.Interp reads the curve.
    internal sealed class FanCurveGraph : CurveGraph
    {
        internal static readonly Brush[] Colors = { UiExtras.Br("#338CED"), UiExtras.Br("#E76624"), UiExtras.Br("#00A888") };
        static readonly Brush SafetyFill = UiExtras.Br("#26F6A599");
        static readonly Pen SafetyPen = Freeze(new Pen(UiExtras.Br("#F6A599"), 1) { DashStyle = DashStyles.Dash });

        readonly FanCurveEditor _owner;

        public FanCurveGraph(FanCurveEditor owner) : base(40, "Tab moves between the points, arrow keys move the chosen point by 1 degree or 1 percent, Delete removes it, Insert adds one.")
        {
            _owner = owner;
            XMax = 110; YMax = 100; XGrid = 10; YGrid = 20;
            Name0();
        }

        List<FanPoint> Pts { get { return _owner.Curve(_owner.Current); } }

        protected override int Count { get { return Pts.Count; } }
        protected override Pt this[int i]
        {
            get { return new Pt(Pts[i].Temp, Pts[i].Percent); }
            set { Pts[i] = new FanPoint { Temp = value.X, Percent = value.Y }; }
        }
        protected override void InsertAt(int i, Pt p) { Pts.Insert(i, new FanPoint { Temp = p.X, Percent = p.Y }); }
        protected override void RemoveAt(int i) { Pts.RemoveAt(i); }
        protected override Brush Color { get { return Colors[_owner.Current]; } }
        protected override string XText(double v) { return v.ToString("0", CultureInfo.CurrentCulture) + " \u00B0C"; }
        protected override string YText(double v) { return v.ToString("0", CultureInfo.CurrentCulture) + " %"; }
        protected override string CurveName { get { return _owner.CurrentName; } }
        protected override string Spoken(Pt p) { return p.X + " degrees, " + p.Y + " percent"; }

        protected override void Axis()
        {
            var p = Pts;
            double lo = p.Count > 0 ? p.Min(x => x.Temp) : 30, hi = p.Count > 0 ? p.Max(x => x.Temp) : 100;
            X0 = Math.Max(XMin, Math.Min(30, Math.Floor(lo / 10) * 10));
            X1 = Math.Min(XMax, Math.Max(100, Math.Ceiling(hi / 10) * 10));
        }

        protected override void Under(DrawingContext dc)
        {
            // Safety: from this temperature the fans run at 100 %, whatever the curve says.
            double safety = _owner.SafetyTemp;
            if (safety < X1)
            {
                double sx = X(Math.Max(X0, safety));
                dc.DrawRectangle(SafetyFill, null, new Rect(sx, Top, Left + PW - sx, PH));
                dc.DrawLine(SafetyPen, new Point(sx, Top), new Point(sx, Top + PH));
                var t = Text("100 % from " + safety.ToString("0", CultureInfo.CurrentCulture) + " \u00B0C", Ui.Bad);
                dc.DrawText(t, new Point(Math.Max(Left, sx - t.Width - 4), Top + 2));
            }

            // The other curves, faint, for comparison (the mid fan only while its box is ticked).
            for (int k = 0; k < 3; k++)
            {
                if (k == _owner.Current || (k == 2 && !_owner.MidShown)) continue;
                var pen = new Pen(Colors[k], 1) { DashStyle = DashStyles.Dot };
                DrawCurve(dc, _owner.Curve(k).Select(p => new Pt(p.Temp, p.Percent)).ToList(), pen, 0.55);
            }
        }

        protected override void Over(DrawingContext dc)
        {
            // Live: the temperature this curve follows now and the speed set from it.
            double lt, lp; bool preview;
            _owner.Live(out lt, out lp, out preview);
            if (!double.IsNaN(lt))
            {
                double lx = X(Math.Max(X0, Math.Min(X1, lt)));
                dc.DrawLine(LivePen, new Point(lx, Top), new Point(lx, Top + PH));
                string label = "now " + lt.ToString("0", CultureInfo.CurrentCulture) + " \u00B0C";
                if (!double.IsNaN(lp))
                {
                    double ly = Y(Math.Max(0, Math.Min(100, lp)));
                    dc.DrawEllipse(Ui.Text, new Pen(UiExtras.Br("#2D3137"), 2), new Point(lx, ly), 5, 5);
                    label += ", fan " + lp.ToString("0", CultureInfo.CurrentCulture) + " %" + (preview ? " (preview)" : "");
                }
                var t = Text(label, Ui.Text);
                double tx = lx + 6 + t.Width > Left + PW ? lx - 6 - t.Width : lx + 6;
                dc.DrawText(t, new Point(tx, Top + PH - t.Height - 2));
            }
        }
    }
}
