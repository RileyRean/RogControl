using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace RogControl
{
    // A curve whose points can be dragged, drawn like the graphs in History. The subclasses say what the axes mean and where the
    // points are kept: FanCurveGraph (temperature and fan speed) and GpuCurveGraph (voltage and clock).
    internal abstract class CurveGraph : FrameworkElement
    {
        static readonly Pen GridPen = Freeze(new Pen(UiExtras.Br("#434953"), 1));
        protected static readonly Pen LivePen = Freeze(new Pen(UiExtras.Br("#98A2B0"), 1) { DashStyle = DashStyles.Dash });
        static readonly Typeface Face = new Typeface(Ui.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        protected const double Right = 12, Top = 10, Bottom = 22;
        protected readonly double Left;
        const double HitRadius = 10;
        // Up to this many points they are moved one by one in both directions. A curve with more has one for each step of the
        // hardware: its points only move up and down and take their neighbours along.
        const int FewPoints = 16;
        protected int MaxPoints = FewPoints;
        bool Dense { get { return Count > FewPoints; } }
        // The curve when the drag began, so that neighbours go back when the point does.
        List<Pt> _before;

        int _sel = -1, _hover = -1;
        bool _drag;
        protected double X0, X1 = 1, Y0, Y1 = 100;

        public event Action Edited;

        // ---------- what the axes mean ----------

        // One point: x, y.
        protected struct Pt
        {
            public int X, Y;
            public Pt(int x, int y) { X = x; Y = y; }
        }

        protected abstract int Count { get; }
        protected abstract Pt this[int i] { get; set; }
        protected abstract void InsertAt(int i, Pt p);
        protected abstract void RemoveAt(int i);
        // The visible part of the axes: sets X0, X1, Y0 and Y1.
        protected abstract void Axis();
        protected abstract Brush Color { get; }
        protected abstract string XText(double v);
        protected abstract string YText(double v);
        // For the screen reader: the name of the curve, and a point in words.
        protected abstract string CurveName { get; }
        protected abstract string Spoken(Pt p);
        // Drawn below and above the curve.
        protected virtual void Under(DrawingContext dc) { }
        protected virtual void Over(DrawingContext dc) { }

        // What a point may be, the distance of the grid lines, one press of an arrow key (five with Shift), what the mouse rounds
        // to, the least distance between two points, and whether the curve may fall.
        protected int XMin, XMax, YMin, YMax, XGrid, YGrid, XKey = 1, YKey = 1, Round = 1, NewDistance = 10, Gap;
        protected bool Rising;

        protected CurveGraph(double left, string help)
        {
            Left = left;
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
            AutomationProperties.SetHelpText(this, help);
        }

        // The chosen point, -1 = none.
        internal int Selected { get { return _sel < Count ? _sel : -1; } }

        protected static Pen Freeze(Pen p) { p.Freeze(); return p; }

        internal void ResetSelection()
        {
            if (_drag) { _drag = false; ReleaseMouseCapture(); }
            var n = Count;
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

        protected double PW { get { return Math.Max(1, ActualWidth - Left - Right); } }
        protected double PH { get { return Math.Max(1, ActualHeight - Top - Bottom); } }
        protected double X(double v) { return Left + (v - X0) / (X1 - X0) * PW; }
        protected double Y(double v) { return Top + PH - (v - Y0) / (Y1 - Y0) * PH; }
        // The value under the mouse, inside the graph.
        Pt At(Point m)
        {
            double x = X0 + (Math.Max(Left, Math.Min(Left + PW, m.X)) - Left) / PW * (X1 - X0), y = Y0 + (Top + PH - Math.Max(Top, Math.Min(Top + PH, m.Y))) / PH * (Y1 - Y0);
            return new Pt((int)Math.Round(x / Round) * Round, (int)Math.Round(y / Round) * Round);
        }

        protected FormattedText Text(string s, Brush b)
        {
            return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 13, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        // ---------- drawing ----------

        protected override void OnRender(DrawingContext dc)
        {
            if (!_drag) Axis();  // frozen while dragging, so the point does not run away under the mouse
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            if (w - Left - Right < 40 || h - Top - Bottom < 40) return;

            for (double v = Math.Ceiling(Y0 / YGrid) * YGrid; v <= Y1 + 0.01; v += YGrid)
            {
                double y = Math.Round(Y(v)) + 0.5;
                dc.DrawLine(GridPen, new Point(Left, y), new Point(Left + PW, y));
                var t = Text(YText(v), Ui.Muted);
                dc.DrawText(t, new Point(Left - 6 - t.Width, y - t.Height / 2));
            }
            for (double v = Math.Ceiling(X0 / XGrid) * XGrid; v <= X1 + 0.01; v += XGrid)
            {
                double x = Math.Round(X(v)) + 0.5;
                dc.DrawLine(GridPen, new Point(x, Top), new Point(x, Top + PH));
                var t = Text(XText(v), Ui.Muted);
                dc.DrawText(t, new Point(Math.Min(w - t.Width, Math.Max(0, x - t.Width / 2)), Top + PH + 4));
            }

            Under(dc);

            var cur = Enumerable.Range(0, Count).Select(i => this[i]).ToList();
            var color = Color;
            DrawCurve(dc, cur, new Pen(color, 2), 1);

            Over(dc);

            // Points; the chosen one larger with a ring, its value next to it.
            foreach (int i in Enumerable.Range(0, cur.Count).OrderBy(i => i == _hover ? 2 : i == _sel ? 1 : 0))
            {
                var c = new Point(X(cur[i].X), Y(cur[i].Y));
                bool sel = i == _sel && (IsKeyboardFocused || _drag);
                bool hov = i == _hover || (i == _sel && _drag);
                double size = sel || hov ? 6.5 : Dense ? 2.5 : 5;
                dc.DrawEllipse(color, sel || hov || !Dense ? new Pen(sel || hov ? Ui.Text : UiExtras.Br("#2D3137"), sel ? 2 : 1.5) : null, c, size, size);
                if (sel || hov)
                {
                    var t = Text(XText(cur[i].X) + ", " + YText(cur[i].Y), Ui.Text);
                    double tx = c.X + 10 + t.Width > Left + PW ? c.X - 10 - t.Width : c.X + 10;
                    double ty = c.Y - t.Height - 8 < Top ? c.Y + 8 : c.Y - t.Height - 8;
                    dc.DrawRectangle(UiExtras.Br("#E016181B"), null, new Rect(tx - 3, ty - 1, t.Width + 6, t.Height + 2));
                    dc.DrawText(t, new Point(tx, ty));
                }
            }
        }

        // Flat before the first point and after the last.
        protected virtual void DrawCurve(DrawingContext dc, List<Pt> pts, Pen pen, double opacity)
        {
            if (pts == null || pts.Count == 0) return;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(Left, Y(pts[0].Y)), false, false);
                foreach (var p in pts) ctx.LineTo(new Point(X(Math.Max(X0, Math.Min(X1, p.X))), Y(p.Y)), true, true);
                ctx.LineTo(new Point(Left + PW, Y(pts[pts.Count - 1].Y)), true, true);
            }
            g.Freeze();
            if (opacity < 1) dc.PushOpacity(opacity);
            dc.DrawGeometry(null, pen, g);
            if (opacity < 1) dc.Pop();
        }

        // ---------- editing ----------

        int HitPoint(Point m)
        {
            int best = -1; double bd = HitRadius;
            for (int i = 0; i < Count; i++)
            {
                double d = (new Point(X(this[i].X), Y(this[i].Y)) - m).Length;
                if (d <= bd) { bd = d; best = i; }
            }
            return best;
        }

        // Moves point i, kept between its neighbours (the order never changes) and inside the limits the text parser enforces.
        // Returns true when it changed.
        bool MoveTo(int i, Pt to)
        {
            if (i < 0 || i >= Count) return false;
            if (Dense) return MoveUpDown(i, to.Y);
            bool first = i == 0, last = i == Count - 1;
            to = new Pt(Clamp(to.X, first ? XMin : this[i - 1].X + Gap, last ? XMax : this[i + 1].X - Gap),
                Clamp(to.Y, first || !Rising ? YMin : this[i - 1].Y, last || !Rising ? YMax : this[i + 1].Y));
            if (this[i].X == to.X && this[i].Y == to.Y) return false;
            this[i] = to;
            return true;
        }

        bool MoveUpDown(int i, int y)
        {
            y = Clamp(y, YMin, YMax);
            bool changed = false;
            for (int k = 0; k < Count; k++)
            {
                var p = _drag && _before != null && _before.Count == Count ? _before[k] : this[k];
                int to = k == i ? y : !Rising ? p.Y : k < i ? Math.Min(p.Y, y) : Math.Max(p.Y, y);
                if (this[k].Y == to) continue;
                this[k] = new Pt(this[k].X, to);
                changed = true;
            }
            return changed;
        }

        static int Clamp(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }

        void Changed()
        {
            Name0();
            InvalidateVisual();
            var h = Edited;
            if (h != null) h();
        }

        void Add(Pt n)
        {
            if (Count >= MaxPoints) return;
            int x = Clamp(n.X, XMin, XMax);
            int at = Enumerable.Range(0, Count).Count(i => this[i].X <= x);
            if (Gap > 0 && at > 0 && this[at - 1].X == x) return;
            InsertAt(at, new Pt(x, Clamp(n.Y, at == 0 || !Rising ? YMin : this[at - 1].Y, at == Count || !Rising ? YMax : this[at].Y)));
            _sel = at;
            Changed();
        }

        void RemoveSelected()
        {
            if (_sel < 0 || _sel >= Count || Count <= 2) return;
            RemoveAt(_sel);
            if (_sel >= Count) _sel = Count - 1;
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
                _before = Enumerable.Range(0, Count).Select(i => this[i]).ToList();
                _drag = CaptureMouse();
                InvalidateVisual();
            }
            else if (e.ClickCount == 2 && m.X >= Left && m.X <= Left + PW && m.Y >= Top && m.Y <= Top + PH)
                Add(At(m));
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var m = e.GetPosition(this);
            if (_drag && e.LeftButton == MouseButtonState.Pressed)
            {
                if (MoveTo(_sel, At(m))) Changed();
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
            if (_sel < 0 || _sel >= Count)
                _sel = Count == 0 ? -1 : (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? Count - 1 : 0;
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
            if (Count == 0) return;
            if (_sel < 0 || _sel >= Count) _sel = 0;
            var p = this[_sel];
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            int dx = XKey * (shift ? 5 : 1), dy = YKey * (shift ? 5 : 1);
            switch (e.Key)
            {
                case Key.Tab:
                    // Tab walks through the points; past the last (or before the first) it leaves the graph as usual. With a point
                    // for every step it leaves at once, and the arrow keys walk.
                    if (Dense) return;
                    if (!shift && _sel < Count - 1) { _sel++; Name0(); InvalidateVisual(); e.Handled = true; }
                    else if (shift && _sel > 0) { _sel--; Name0(); InvalidateVisual(); e.Handled = true; }
                    return;
                case Key.Left: case Key.Right:
                    if (Dense) { _sel = Clamp(_sel + (e.Key == Key.Left ? -1 : 1) * (shift ? 5 : 1), 0, Count - 1); Name0(); InvalidateVisual(); }
                    else if (MoveTo(_sel, new Pt(p.X + (e.Key == Key.Left ? -dx : dx), p.Y))) Changed();
                    break;
                case Key.Up: if (MoveTo(_sel, new Pt(p.X, p.Y + dy))) Changed(); break;
                case Key.Down: if (MoveTo(_sel, new Pt(p.X, p.Y - dy))) Changed(); break;
                case Key.Home: _sel = 0; Name0(); InvalidateVisual(); break;
                case Key.End: _sel = Count - 1; Name0(); InvalidateVisual(); break;
                case Key.Delete: case Key.Back: RemoveSelected(); break;
                case Key.Insert: case Key.Add: case Key.OemPlus:
                    {
                        // A new point halfway to the next one (or a little after the last).
                        var b = _sel < Count - 1 ? this[_sel + 1] : new Pt(Math.Min(XMax, p.X + NewDistance), p.Y);
                        Add(new Pt((p.X + b.X) / 2, (p.Y + b.Y) / 2));
                        break;
                    }
                default: return;
            }
            e.Handled = true;
        }

        // Screen-reader name: the curve and the chosen point.
        protected void Name0()
        {
            string n = CurveName + " curve graph";
            if (_sel >= 0 && _sel < Count) n += ", point " + (_sel + 1) + " of " + Count + ": " + Spoken(this[_sel]);
            AutomationProperties.SetName(this, n);
        }
    }
}
