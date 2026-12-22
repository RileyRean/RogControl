using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Tuning, Fans: a graph editor for the CPU, GPU and mid fan curves, above the text boxes (which stay: they are faster for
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
        readonly TextBlock _status = Ui.Status();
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
            Children.Add(_graph);
            Children.Add(Ui.Note("Drag a point, or Tab into the graph and use the arrow keys (1 \u00B0C or 1 %, with Shift 5); Tab moves to the next point. Double-click adds a point, Delete removes the chosen one. The text below changes with the graph."));
            Children.Add(_status);

            for (int i = 0; i < 3; i++)
            {
                int k = i;
                _boxes[i].TextChanged += (s, a) => TextEdited(k);
                // Working in a text box shows its curve in the graph.
                _boxes[i].GotKeyboardFocus += (s, a) => { if (_cur != k) _pick[k].IsChecked = true; };
            }
            w.tbSafety.TextChanged += (s, a) => _graph.InvalidateVisual();
            w.chkMid.Click += (s, a) => _graph.InvalidateVisual();
            _pick[0].IsChecked = true;
            _live.Tick += (s, a) => { if (Shell.OnScreen(this)) _graph.InvalidateVisual(); };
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
                _probe.FanSafetyTemp = int.TryParse((_w.tbSafety.Text ?? "").Trim(), out v) ? Math.Max(60, Math.Min(105, v)) : _w.Engine.Settings.FanSafetyTemp;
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

        void ShowStatus()
        {
            var bad = Enumerable.Range(0, 3).Where(i => !_valid[i]).Select(i => Names[i]).ToList();
            _status.Foreground = bad.Count > 0 ? Ui.Warn : Ui.Muted;
            _status.Text = bad.Count == 0 ? ""
                : "The " + string.Join(" and ", bad) + " text has fewer than two valid 'temp,percent' lines: the graph shows the last valid curve, and the changes cannot be applied yet.";
        }
    }

    // The graph itself: temperature (x) against fan speed (y, 0..100 %), drawn like the graphs in History.
    internal sealed class FanCurveGraph : FrameworkElement
    {
        internal static readonly Brush[] Colors = { UiExtras.Br("#338CED"), UiExtras.Br("#E76624"), UiExtras.Br("#00A888") };
        static readonly Pen GridPen = Freeze(new Pen(UiExtras.Br("#434953"), 1));
        static readonly Pen LivePen = Freeze(new Pen(UiExtras.Br("#98A2B0"), 1) { DashStyle = DashStyles.Dash });
        static readonly Brush SafetyFill = UiExtras.Br("#26F6A599");
        static readonly Pen SafetyPen = Freeze(new Pen(UiExtras.Br("#F6A599"), 1) { DashStyle = DashStyles.Dash });
        static readonly Typeface Face = new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        const double Left = 40, Right = 12, Top = 10, Bottom = 22;
        const double HitRadius = 10;
        const int MaxPoints = 16;
        const int TempMin = 0, TempMax = 110;

        readonly FanCurveEditor _owner;
        int _sel = -1, _hover = -1;
        bool _drag;
        double _x0 = 30, _x1 = 100;

        public event Action Edited;

        public FanCurveGraph(FanCurveEditor owner)
        {
            _owner = owner;
            Height = 230;
            MaxWidth = 760;
            HorizontalAlignment = HorizontalAlignment.Left;
            Width = double.NaN;
            MinWidth = 300;
            ClipToBounds = true;
            Focusable = true;
            KeyboardNavigation.SetIsTabStop(this, true);
            FocusVisualStyle = Application.Current == null ? null : Application.Current.TryFindResource("FocusRing") as Style;
            Cursor = Cursors.Cross;
            AutomationProperties.SetHelpText(this, "Tab moves between the points, arrow keys move the chosen point by 1 degree or 1 percent, Delete removes it, Insert adds one.");
            Name0();
        }

        static Pen Freeze(Pen p) { p.Freeze(); return p; }

        List<FanPoint> Pts { get { return _owner.Curve(_owner.Current); } }

        internal void ResetSelection()
        {
            if (_drag) { _drag = false; ReleaseMouseCapture(); }
            var n = Pts.Count;
            if (_sel >= n) _sel = n - 1;
            if (!IsKeyboardFocused) _sel = -1;
            _hover = -1;
            Name0();
        }

        // ---------- geometry ----------

        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? 600 : Math.Min(available.Width, MaxWidth);
            return new Size(Math.Max(MinWidth, w), Height);
        }

        void Axis()
        {
            if (_drag) return;  // frozen while dragging, so the point does not run away under the mouse
            var p = Pts;
            double lo = p.Count > 0 ? p.Min(x => x.Temp) : 30, hi = p.Count > 0 ? p.Max(x => x.Temp) : 100;
            _x0 = Math.Max(TempMin, Math.Min(30, Math.Floor(lo / 10) * 10));
            _x1 = Math.Min(TempMax, Math.Max(100, Math.Ceiling(hi / 10) * 10));
            if (_x1 - _x0 < 20) _x1 = Math.Min(TempMax, _x0 + 20);
        }

        double PW { get { return Math.Max(1, ActualWidth - Left - Right); } }
        double PH { get { return Math.Max(1, ActualHeight - Top - Bottom); } }
        double X(double t) { return Left + (t - _x0) / (_x1 - _x0) * PW; }
        double Y(double pct) { return Top + PH - pct / 100.0 * PH; }
        double T(double x) { return _x0 + (x - Left) / PW * (_x1 - _x0); }
        double P(double y) { return (Top + PH - y) / PH * 100.0; }

        FormattedText Text(string s, Brush b)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 13, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        // ---------- drawing ----------

        protected override void OnRender(DrawingContext dc)
        {
            Axis();
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (w - Left - Right < 40 || h - Top - Bottom < 40) return;

            // Grid: every 10 °C and every 20 %.
            for (int pct = 0; pct <= 100; pct += 20)
            {
                double y = Math.Round(Y(pct)) + 0.5;
                dc.DrawLine(GridPen, new Point(Left, y), new Point(Left + PW, y));
                var t = Text(pct + " %", Ui.Muted);
                dc.DrawText(t, new Point(Left - 6 - t.Width, y - t.Height / 2));
            }
            for (double tc = Math.Ceiling(_x0 / 10) * 10; tc <= _x1 + 0.01; tc += 10)
            {
                double x = Math.Round(X(tc)) + 0.5;
                dc.DrawLine(GridPen, new Point(x, Top), new Point(x, Top + PH));
                var t = Text(tc.ToString("0", CultureInfo.CurrentCulture) + " \u00B0C", Ui.Muted);
                dc.DrawText(t, new Point(Math.Min(w - t.Width, Math.Max(0, x - t.Width / 2)), Top + PH + 4));
            }

            // Safety: from this temperature the fans run at 100 %, whatever the curve says.
            double safety = _owner.SafetyTemp;
            if (safety < _x1)
            {
                double sx = X(Math.Max(_x0, safety));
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
                DrawCurve(dc, _owner.Curve(k), pen, 0.55);
            }

            var cur = Pts;
            var color = Colors[_owner.Current];
            DrawCurve(dc, cur, new Pen(color, 2), 1);

            // Live: the temperature this curve follows now and the speed set from it.
            double lt, lp; bool preview;
            _owner.Live(out lt, out lp, out preview);
            if (!double.IsNaN(lt))
            {
                double lx = X(Math.Max(_x0, Math.Min(_x1, lt)));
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

            // Points; the chosen one larger with a ring, its value next to it.
            for (int i = 0; i < cur.Count; i++)
            {
                var c = new Point(X(cur[i].Temp), Y(cur[i].Percent));
                bool sel = i == _sel && (IsKeyboardFocused || _drag);
                bool hov = i == _hover || (i == _sel && _drag);
                dc.DrawEllipse(color, new Pen(sel || hov ? Ui.Text : UiExtras.Br("#2D3137"), sel ? 2 : 1.5), c, sel || hov ? 6.5 : 5, sel || hov ? 6.5 : 5);
                if (sel || hov)
                {
                    var t = Text(cur[i].Temp + " \u00B0C, " + cur[i].Percent + " %", Ui.Text);
                    double tx = c.X + 10 + t.Width > Left + PW ? c.X - 10 - t.Width : c.X + 10;
                    double ty = c.Y - t.Height - 8 < Top ? c.Y + 8 : c.Y - t.Height - 8;
                    dc.DrawRectangle(UiExtras.Br("#E016181B"), null, new Rect(tx - 3, ty - 1, t.Width + 6, t.Height + 2));
                    dc.DrawText(t, new Point(tx, ty));
                }
            }
        }

        // Flat before the first point and after the last, as FanLinkService.Interp reads the curve.
        void DrawCurve(DrawingContext dc, List<FanPoint> pts, Pen pen, double opacity)
        {
            if (pts == null || pts.Count == 0) return;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(Left, Y(pts[0].Percent)), false, false);
                foreach (var p in pts) ctx.LineTo(new Point(X(Math.Max(_x0, Math.Min(_x1, p.Temp))), Y(p.Percent)), true, true);
                ctx.LineTo(new Point(Left + PW, Y(pts[pts.Count - 1].Percent)), true, true);
            }
            g.Freeze();
            if (opacity < 1) dc.PushOpacity(opacity);
            dc.DrawGeometry(null, pen, g);
            if (opacity < 1) dc.Pop();
        }

        // ---------- editing ----------

        int HitPoint(Point m)
        {
            var p = Pts;
            int best = -1; double bd = HitRadius;
            for (int i = 0; i < p.Count; i++)
            {
                double d = (new Point(X(p[i].Temp), Y(p[i].Percent)) - m).Length;
                if (d <= bd) { bd = d; best = i; }
            }
            return best;
        }

        // Moves point i to (temp, pct), kept between its neighbours' temperatures (the order never changes) and inside the
        // limits the text parser enforces (0..110 °C, 0..100 %). Returns true when it changed.
        bool MoveTo(int i, int temp, int pct)
        {
            var p = Pts;
            if (i < 0 || i >= p.Count) return false;
            int lo = i > 0 ? p[i - 1].Temp : TempMin, hi = i < p.Count - 1 ? p[i + 1].Temp : TempMax;
            temp = Math.Max(lo, Math.Min(hi, Math.Max(TempMin, Math.Min(TempMax, temp))));
            pct = Math.Max(0, Math.Min(100, pct));
            if (p[i].Temp == temp && p[i].Percent == pct) return false;
            p[i] = new FanPoint { Temp = temp, Percent = pct };
            return true;
        }

        void Changed()
        {
            Name0();
            InvalidateVisual();
            var h = Edited;
            if (h != null) h();
        }

        void Add(int temp, int pct)
        {
            var p = Pts;
            if (p.Count >= MaxPoints) return;
            temp = Math.Max(TempMin, Math.Min(TempMax, temp));
            pct = Math.Max(0, Math.Min(100, pct));
            int at = p.Count(x => x.Temp <= temp);
            p.Insert(at, new FanPoint { Temp = temp, Percent = pct });
            _sel = at;
            Changed();
        }

        void RemoveSelected()
        {
            var p = Pts;
            if (_sel < 0 || _sel >= p.Count || p.Count <= 2) return;
            p.RemoveAt(_sel);
            if (_sel >= p.Count) _sel = p.Count - 1;
            Changed();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            var m = e.GetPosition(this);
            int hit = HitPoint(m);
            if (hit >= 0)
            {
                _sel = hit;
                _drag = CaptureMouse();
                InvalidateVisual();
            }
            else if (e.ClickCount == 2 && m.X >= Left && m.X <= Left + PW && m.Y >= Top && m.Y <= Top + PH)
                Add((int)Math.Round(T(m.X)), (int)Math.Round(P(m.Y)));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var m = e.GetPosition(this);
            if (_drag && e.LeftButton == MouseButtonState.Pressed)
            {
                if (MoveTo(_sel, (int)Math.Round(T(Math.Max(Left, Math.Min(Left + PW, m.X)))), (int)Math.Round(P(Math.Max(Top, Math.Min(Top + PH, m.Y)))))) Changed();
                return;
            }
            int h = HitPoint(m);
            Cursor = h >= 0 ? Cursors.SizeAll : Cursors.Cross;
            if (h != _hover) { _hover = h; InvalidateVisual(); }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_drag) { _drag = false; ReleaseMouseCapture(); InvalidateVisual(); }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_drag) { _drag = false; InvalidateVisual(); }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover >= 0) { _hover = -1; InvalidateVisual(); }
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            int hit = HitPoint(e.GetPosition(this));
            if (hit >= 0) { _sel = hit; RemoveSelected(); e.Handled = true; }
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            var p = Pts;
            if (_sel < 0 || _sel >= p.Count)
                _sel = p.Count == 0 ? -1 : (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? p.Count - 1 : 0;
            Name0();
            InvalidateVisual();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            if (!_drag) _sel = -1;
            InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var p = Pts;
            if (p.Count == 0) return;
            if (_sel < 0 || _sel >= p.Count) _sel = 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            int step = shift ? 5 : 1;
            switch (e.Key)
            {
                case Key.Tab:
                    // Tab walks through the points; past the last (or before the first) it leaves the graph as usual.
                    if (!shift && _sel < p.Count - 1) { _sel++; Name0(); InvalidateVisual(); e.Handled = true; }
                    else if (shift && _sel > 0) { _sel--; Name0(); InvalidateVisual(); e.Handled = true; }
                    return;
                case Key.Left: if (MoveTo(_sel, p[_sel].Temp - step, p[_sel].Percent)) Changed(); break;
                case Key.Right: if (MoveTo(_sel, p[_sel].Temp + step, p[_sel].Percent)) Changed(); break;
                case Key.Up: if (MoveTo(_sel, p[_sel].Temp, p[_sel].Percent + step)) Changed(); break;
                case Key.Down: if (MoveTo(_sel, p[_sel].Temp, p[_sel].Percent - step)) Changed(); break;
                case Key.Home: _sel = 0; Name0(); InvalidateVisual(); break;
                case Key.End: _sel = p.Count - 1; Name0(); InvalidateVisual(); break;
                case Key.Delete: case Key.Back: RemoveSelected(); break;
                case Key.Insert: case Key.Add: case Key.OemPlus:
                    {
                        // A new point halfway to the next one (or 5 °C after the last).
                        var a = p[_sel];
                        var b = _sel < p.Count - 1 ? p[_sel + 1] : new FanPoint { Temp = Math.Min(TempMax, a.Temp + 10), Percent = a.Percent };
                        Add((a.Temp + b.Temp) / 2, (a.Percent + b.Percent) / 2);
                        break;
                    }
                default: return;
            }
            e.Handled = true;
        }

        // Screen-reader name: the curve and the chosen point.
        void Name0()
        {
            var p = Pts;
            string n = _owner.CurrentName + " curve graph";
            if (_sel >= 0 && _sel < p.Count) n += ", point " + (_sel + 1) + " of " + p.Count + ": " + p[_sel].Temp + " degrees, " + p[_sel].Percent + " percent";
            AutomationProperties.SetName(this, n);
        }
    }
}
