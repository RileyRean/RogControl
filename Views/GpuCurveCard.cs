using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RogControl.Models;
using RogControl.Services;

namespace RogControl
{
    // Tuning, NVIDIA GPU: the core clock. One choice, because the three exclude each other: stock, an offset (a row of
    // PowerLimitsView) or an undervolt curve. The curve is shown as a graph and as text, kept in step like the fan curves
    // (Views/FanCurveEditor.cs). The bar at the bottom applies it; Services/GpuCurveService.cs sends it to the driver.
    public class GpuCurveCard : Border, IPendingSource
    {
        readonly MainWindow _w;
        readonly CheckBox _ack = Ui.Check("I understand that this is experimental and that a too low voltage can crash games, the graphics driver or this PC");
        readonly PowerLimitsView _limits;
        readonly RadioButton _pickStock = Pick("Stock"), _pickOffset = Pick("Clock offset"), _pickCurve = Pick("Undervolt curve");
        readonly StackPanel _curvePanel = new StackPanel();
        // The curve is chosen but may not be used yet.
        readonly TextBlock _needsAck = new TextBlock { Text = "The curve is not used until you tick the box about the risk.", Foreground = Ui.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        readonly TextBox _text = new TextBox { Height = 190, AcceptsReturn = true };
        readonly GpuCurveGraph _graph;
        readonly TextBlock _hint = Ui.Status();
        readonly TextBlock _status = Ui.Status();
        // Where the GPU works now. Empty until the box about the risk is ticked, because nothing is read before.
        readonly TextBlock _clockNow = Ui.HideEmpty(new TextBlock { Foreground = Ui.Text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) });
        readonly Button _now = new Button { Content = "Send now", ToolTip = "Sends the curve or offset in use at once, without waiting for the start delay" };
        readonly Button _start = new Button { Content = "Start from stock", ToolTip = "Fills the graph and the text with the GPU's own clocks; nothing is saved or sent" };
        // Keeps the keyboard focus in the graph, or the chosen point would be forgotten; the key F does the same.
        readonly Button _flat = new Button { Content = "Flat after point (F)", Focusable = false, ToolTip = "Every point after the chosen one gets its clock, so the GPU never uses a higher voltage; nothing is saved or sent" };
        readonly Button[] _suggest =
        {
            Suggested("Careful: up to +100 MHz", GpuCurveRules.Careful), Suggested("Medium: up to +175 MHz", GpuCurveRules.Medium), Suggested("Strong: up to +250 MHz", GpuCurveRules.Strong)
        };
        readonly TextBlock _suggestNote = Ui.Note("");
        // What the suggestion in the graph does, until the curve is changed.
        string _suggested = "";
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        List<GpuCurvePoint> _curve = new List<GpuCurvePoint>();
        // Stock clocks read at rest: only drawn, never used to send anything.
        List<VfPoint> _resting;
        bool _valid = true, _writing, _reading, _liveOn, _loading;

        static RadioButton Pick(string text) { return new RadioButton { Content = text, GroupName = "GpuCoreClock", Margin = new Thickness(0, 0, 20, 4) }; }

        static Button Suggested(string text, int raise) { return new Button { Content = text, Tag = raise, ToolTip = "Fills the graph and the text; nothing is saved or sent" }; }

        // The curve counts only with the box about the risk.
        bool CurveOn { get { return _pickCurve.IsChecked == true && _w.Engine.Settings.GpuCurveAck; } }

        public GpuCurveCard(MainWindow w, PowerLimitsView limits)
        {
            _w = w;
            _limits = limits;
            GeneralExtras.Style(this);
            _graph = new GpuCurveGraph(this);
            _graph.Edited += GraphEdited;
            // No driver yet: nothing to offset.
            if (limits.CoreOffset.Children.Count == 0) _pickOffset.Visibility = Visibility.Collapsed;
            // NvidiaCurve accepts only RTX GPUs. A saved curve stays saved; that service refuses to send it.
            if (!NvCurveOffer.Offered(GpuAdapters.Now.Names)) _pickCurve.Visibility = Visibility.Collapsed;

            var picks = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var p in new[] { _pickStock, _pickOffset, _pickCurve })
            {
                picks.Children.Add(p);
                p.Checked += (s, a) => Picked();
            }

            foreach (var part in new UIElement[]
            {
                Ui.Note("Lets the GPU reach its clocks at a lower voltage: less heat, and more speed from the same watts. No clock ever gets more voltage than from the factory."),
                GeneralExtras.Warning("A too low voltage crashes games or restarts the graphics driver, and rarely freezes the PC. Raise the clocks in small steps (15 MHz) and test each one in a demanding game."),
                _ack,
                _needsAck,
                _suggestNote,
                Ui.Buttons(_suggest),
                Ui.Beside(_graph, Ui.Stack(new TextBlock { Text = "mV,MHz per line", Margin = new Thickness(0, 0, 0, 4) }, _text, Ui.Buttons(_start, _flat))),
                Ui.Note("Drag a point up or down; the points beside it follow, so the curve never falls. Or Tab into the graph: Left and Right choose a point, Up and Down move it by 15 MHz (with Shift 5 points or 75 MHz). The text changes with the graph. A curve of up to 16 points can also be dragged sideways; double-click adds a point there and Delete removes the chosen one."),
                _clockNow,
                _hint,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("The last point is the top: the GPU runs at most that clock and never uses a higher voltage. Example: 875,2600 as the last line means 2600 MHz at 875 mV. Between the points the clock follows the line; before the first one the GPU keeps its own clocks. A point below the dotted stock curve changes nothing, because it would need more voltage than from the factory."),
                    Ui.Note("A suggestion has a point for every voltage step of your GPU, like MSI Afterburner. The raise is full from 150 mV below the highest voltage your GPU used under load up to that voltage, and gets smaller towards both ends. The curve ends at the GPU's own highest clock. The three sizes come from error-checked scans of two other GPUs (GpuCurveLab): an RTX 5080 desktop card held at least 250 MHz above stock from 810 to 910 mV, an RTX 5070 Ti laptop about 300 MHz. Above that nothing was checked."),
                    Ui.Note("RogControl first reads the stock clocks while the GPU works hard, because at rest the driver can report them too low. It does that by itself during a game, once the box above is ticked, and again after a driver update."),
                    Ui.Note(SystemCheck.NoAsus ? "The core clock limit is set to the top of the curve, or to your own limit below when that is lower. Do not use MSI Afterburner or another GPU tuning program at the same time. A restart of the graphics driver and a restart of Windows clear the curve. If it disappears for no known reason, RogControl switches it off."
                        : "The core clock limit is set to the top of the curve, or to your own limit below when that is lower. Do not use MSI Afterburner or another GPU tuning program at the same time. Eco, a restart of the graphics driver and a restart of Windows clear the curve. If it disappears for no known reason, RogControl switches it off."),
                    Ui.Note("NVIDIA does not document these driver functions, so a driver update can stop them from working. RogControl checks every answer and reads the curve back after sending it. GeForce RTX 20 to 50.")),
                    "How it works")
            }) _curvePanel.Children.Add(part);

            Child = Ui.Stack(
                Ui.Title("GPU core clock", true, _now),
                picks,
                limits.CoreOffset,
                _curvePanel,
                limits.ClockLimit,
                _status);


            _ack.Click += (s, a) =>
            {
                var st = _w.Engine.Settings;
                st.GpuCurveAck = _ack.IsChecked == true;
                // Without the box the curve goes off at once.
                if (!st.GpuCurveAck) { st.GpuCurveEnabled = false; PendingBar.Accept(nameof(AppSettings.GpuCurveEnabled)); }
                ConfigService.Save(st);
                Log.Info("GPU undervolt curve: risk box " + (st.GpuCurveAck ? "ticked" : "cleared, curve off"));
                ShowState();
            };
            _text.TextChanged += (s, a) => TextEdited();
            _now.Click += async (s, a) =>
            {
                if (!_w.Engine.Settings.GpuCurveEnabled) { await _limits.SendNow(true); return; }
                if (Unsaved()) { _status.Text = Loc.T("Press Apply at the bottom first; this button sends the curve in use."); return; }
                _status.Text = Loc.T("Sending...");
                await _w.Engine.GpuCurve.SendNow();
                ShowState();
            };
            foreach (var b in _suggest) b.Click += (s, a) => Suggest((int)((Button)s).Tag);
            _flat.Click += (s, a) => Flatten();
            _start.Click += async (s, a) => await FromStock();
            SettingsEvents.Collecting += Collect;
            SettingsEvents.Reloading += Load;
            PendingBar.Register(this);
            // After the limits have taken over the new file (they subscribed first).
            SettingsEvents.Replaced += ShowPick;
            _limits.OffsetsDropped += ShowPick;
            _timer.Tick += async (s, a) => { if (Shell.OnScreen(this)) await Refresh(); };
            _timer.Start();
            Load();
        }

        // ---------- settings ----------

        void Collect(AppSettings s)
        {
            s.GpuCurveEnabled = CurveOn;
            if (_valid) s.GpuCurve = _curve.ToList();
        }

        void Load()
        {
            var s = _w.Engine.Settings;
            _ack.IsChecked = s.GpuCurveAck;
            _liveOn = s.GpuCurveEnabled;
            ShowPick();
            _text.Text = GpuCurveRules.Text(s.GpuCurve);
            ShowState();
        }

        // The choice follows the settings: the curve wins over an offset, as in the driver.
        void ShowPick()
        {
            _loading = true;
            try { (_w.Engine.Settings.GpuCurveEnabled ? _pickCurve : _limits.CoreOffsetUsed ? _pickOffset : _pickStock).IsChecked = true; }
            finally { _loading = false; }
            ShowPanels();
        }

        void Picked()
        {
            if (_loading) return;
            _limits.CoreOffsetUsed = _pickOffset.IsChecked == true;
            ShowPanels();
            ShowHint();
        }

        void ShowPanels()
        {
            _limits.CoreOffset.Visibility = _pickOffset.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            _curvePanel.Visibility = _pickCurve.IsChecked == true && _pickCurve.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        }

        bool Unsaved()
        {
            var s = _w.Engine.Settings;
            return !_valid || CurveOn != s.GpuCurveEnabled || GpuCurveRules.Text(_curve) != GpuCurveRules.Text(s.GpuCurve);
        }

        // Its values are in AppSettings, so the bar finds the changes itself; only the check of the curve comes from here.
        public List<PendingChange> Changes() { return new List<PendingChange>(); }
        public void Apply() { }
        // The limits' own Discard has run before this one (it registered first), so the offset is back as saved.
        public void Discard() { ShowPick(); }

        public string Problem()
        {
            if (!_valid) return Loc.T("The GPU curve needs lines like 850,2400: 400 to 1300 mV and 200 to 3600 MHz.");
            if (!CurveOn) return null;
            if (!GpuCurveRules.Valid(_curve)) return Loc.T("The GPU curve needs at least two points, each voltage once, and clocks that never fall as the voltage rises.");
            var stock = _w.Engine.GpuCurve.Stock;
            var most = stock == null ? null : GpuCurveRules.Highest(_curve, stock.Points);
            return most == null || most.OffsetMhz <= GpuCurveRules.MaxAboveStock ? null : Loc.T("GPU curve:") + " " + GpuCurveService.TooHigh(most) + ".";
        }

        // ---------- graph and text ----------

        internal List<GpuCurvePoint> Curve { get { return _curve; } }
        internal IList<VfPoint> Stock { get { var k = _w.Engine.GpuCurve.Stock; return k != null ? k.Points : _resting; } }
        internal int LiveMv, LiveMhz;

        void TextEdited()
        {
            if (_writing) return;
            var c = GpuCurveRules.Parse(_text.Text);
            _valid = c != null;
            _suggested = "";
            if (c != null) _curve = c;
            _graph.ResetSelection();
            _graph.InvalidateVisual();
            ShowHint();
        }

        void GraphEdited()
        {
            _suggested = "";
            _writing = true;
            try { _text.Text = GpuCurveRules.Text(_curve); }
            finally { _writing = false; }
            _valid = true;
            ShowHint();
        }

        async Task FromStock()
        {
            var st = await _w.Engine.GpuCurve.ReadNow();
            if (st == null) { ShowState(); return; }
            _resting = st;
            _curve = GpuCurveRules.FromStock(st);
            _graph.ResetSelection();
            GraphEdited();
            ShowBend();
            ShowState();
        }

        void Suggest(int raise)
        {
            var stock = _w.Engine.GpuCurve.Stock;
            var c = GpuCurveRules.Suggest(stock, raise);
            if (c == null) { ShowState(); return; }
            _curve = c;
            _graph.ResetSelection();
            GraphEdited();
            ShowBend();
            int load = GpuCurveRules.LoadMhz(stock);
            _suggested = " " + Loc.F("{0} MHz at {1} mV instead of {2} mV.", load, GpuCurveRules.Reaches(c, load), stock.LoadMv);
            ShowState();
        }

        // The first lines all have the idle clock; the text starts where the clocks rise.
        void ShowBend()
        {
            int at = _curve.FindIndex(p => p.Mhz > _curve[0].Mhz);
            if (at < 1) return;
            _text.UpdateLayout();
            _text.ScrollToEnd();
            _text.ScrollToLine(at - 1);
        }

        internal void Flatten()
        {
            int at = _graph.Selected;
            if (at < 0) { _hint.Foreground = Ui.Muted; _hint.Text = Loc.T("Choose a point in the graph first."); return; }
            GpuCurveRules.Flatten(_curve, at);
            GraphEdited();
            _graph.InvalidateVisual();
        }

        void ShowHint()
        {
            string problem = Problem();
            string t = problem ?? "";
            var stock = _w.Engine.GpuCurve.Stock;
            if (problem == null && stock != null && GpuCurveRules.Valid(_curve))
            {
                var most = GpuCurveRules.Highest(_curve, stock.Points);
                t = most == null ? Loc.T("This curve raises no clock above stock; it only limits the top.")
                    : Loc.F("Largest step: {0} MHz above stock at {1} mV.", most.OffsetMhz, most.Mv) + _suggested;
            }
            _hint.Foreground = problem != null ? Ui.Warn : Ui.Muted;
            _hint.Text = t;
        }

        void ShowState()
        {
            var s = _w.Engine.Settings;
            // Switched off by RogControl itself, because the driver had lost the curve.
            if (_liveOn && !s.GpuCurveEnabled && s.GpuCurveAck) { ShowPick(); PendingBar.Accept(nameof(AppSettings.GpuCurveEnabled)); }
            _liveOn = s.GpuCurveEnabled;
            _start.IsEnabled = s.GpuCurveAck;
            bool ready = GpuCurveRules.Suggest(_w.Engine.GpuCurve.Stock, GpuCurveRules.Careful) != null;
            foreach (var b in _suggest) b.IsEnabled = s.GpuCurveAck && ready;
            _suggestNote.Text = Loc.T(ready ? "Suggested curves, built from your GPU's own stock clocks. Every GPU differs, so none of them is tested on yours: apply Careful, play a demanding game for a few hours, then try the next one. After a crash go one back."
                : "Play a demanding game for about a minute with the box above ticked and the curve off. RogControl then knows your GPU's clocks and voltage and can suggest curves.");
            _needsAck.Visibility = s.GpuCurveAck ? Visibility.Collapsed : Visibility.Visible;
            _status.Text = _w.Engine.GpuCurve.Status;
            ShowHint();
            _graph.InvalidateVisual();
        }

        async Task Refresh()
        {
            ShowState();
            var e = _w.Engine;
            // Only while the GPU works anyway: the reading would wake it.
            bool awake = e.Settings.GpuCurveAck && e.GpuOk && e.GpuUtil > 0 && !e.Power.DgpuOff;
            if (_reading) return;
            int mv = 0, mhz = 0;
            if (awake)
            {
                _reading = true;
                try { await Task.Run(() => NvidiaCurve.Now(out mv, out mhz)); }
                finally { _reading = false; }
            }
            LiveMv = mv; LiveMhz = mhz;
            _clockNow.Text = !e.Settings.GpuCurveAck ? "" : Loc.F("Now: {0}", e.Power.DgpuOff ? Loc.T("the GPU is off (Eco)") : !awake ? Loc.T("shown while the GPU works")
                : mv > 0 && mhz > 0 ? Loc.F("{0} MHz at {1} mV", mhz, mv) : Loc.T("not reported"));
            _graph.InvalidateVisual();
        }
    }

    // Voltage against clock. The solid line is what the GPU gets, the dotted one its stock curve.
    internal sealed class GpuCurveGraph : CurveGraph
    {
        static readonly Brush Line = UiExtras.Br("#E76624");
        static readonly Pen StockPen = Freeze(new Pen(UiExtras.Br("#98A2B0"), 1.5) { DashStyle = DashStyles.Dot });

        readonly GpuCurveCard _owner;

        public GpuCurveGraph(GpuCurveCard owner) : base(72, "With up to 16 points, Tab moves between them and the arrow keys move the chosen point by 5 millivolts or 15 megahertz. With more, Left and Right choose a point, Up and Down move it by 15 megahertz. Delete removes it, Insert adds one, F gives every later point its clock.")
        {
            _owner = owner;
            XMin = GpuCurveRules.MvMin; XMax = GpuCurveRules.MvMax; YMin = GpuCurveRules.MhzMin; YMax = GpuCurveRules.MhzMax;
            XGrid = 100; YGrid = 500; XKey = 5; YKey = 15; Round = 5; NewDistance = 50; Gap = 1;
            // The driver's table has at most 255 steps (VfTables).
            MaxPoints = 255;
            Rising = true;
            Name0();
        }

        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.F) { _owner.Flatten(); e.Handled = true; return; }
            base.OnKeyDown(e);
        }

        protected override int Count { get { return _owner.Curve.Count; } }
        protected override Pt this[int i]
        {
            get { return new Pt(_owner.Curve[i].Mv, _owner.Curve[i].Mhz); }
            set { _owner.Curve[i] = new GpuCurvePoint { Mv = value.X, Mhz = value.Y }; }
        }
        protected override void InsertAt(int i, Pt p) { _owner.Curve.Insert(i, new GpuCurvePoint { Mv = p.X, Mhz = p.Y }); }
        protected override void RemoveAt(int i) { _owner.Curve.RemoveAt(i); }
        protected override Brush Color { get { return Line; } }
        protected override string XText(double v) { return v.ToString("0", CultureInfo.CurrentCulture) + " mV"; }
        protected override string YText(double v) { return v.ToString("0", CultureInfo.CurrentCulture) + " MHz"; }
        protected override string CurveName { get { return "GPU undervolt"; } }
        protected override string Spoken(Pt p) { return p.X + " millivolts, " + p.Y + " megahertz"; }

        protected override void Axis()
        {
            var mv = _owner.Curve.Select(p => p.Mv).ToList();
            var mhz = _owner.Curve.Select(p => p.Mhz).ToList();
            var stock = _owner.Stock;
            if (stock != null) { mv.AddRange(stock.Select(p => p.Mv)); mhz.AddRange(stock.Select(p => p.StockMhz)); }
            X0 = Math.Min(700, mv.DefaultIfEmpty(700).Min()); X1 = Math.Max(1100, mv.DefaultIfEmpty(1100).Max());
            X0 = Math.Floor(X0 / 50) * 50; X1 = Math.Ceiling(X1 / 50) * 50;
            Y0 = Math.Floor(Math.Min(1000, mhz.DefaultIfEmpty(1000).Min()) / 500.0) * 500;
            Y1 = Math.Ceiling(Math.Max(3000, mhz.DefaultIfEmpty(3000).Max()) / 500.0) * 500;
        }

        protected override void Under(DrawingContext dc)
        {
            var stock = _owner.Stock;
            if (stock == null) return;
            Path(dc, StockPen, stock.Select(p => new Point(X(p.Mv), Y(p.StockMhz))));
            var t = Text(Loc.T("stock"), Ui.Muted);
            var last = stock[stock.Count - 1];
            dc.DrawText(t, new Point(X(last.Mv) - t.Width - 2, Y(last.StockMhz) - t.Height - 2));
        }

        // With the stock curve known: the clock each step gets. Without it: the points and the flat part after the last.
        protected override void DrawCurve(DrawingContext dc, List<Pt> pts, Pen pen, double opacity)
        {
            if (pts.Count == 0) return;
            var stock = _owner.Stock;
            if (stock != null && GpuCurveRules.Valid(_owner.Curve))
                Path(dc, pen, stock.Select(p => new Point(X(p.Mv), Y(GpuCurveRules.Target(_owner.Curve, p.Mv, p.StockMhz)))));
            else
                Path(dc, pen, pts.Select(p => new Point(X(p.X), Y(p.Y))).Concat(new[] { new Point(Left + PW, Y(pts[pts.Count - 1].Y)) }));
        }

        static void Path(DrawingContext dc, Pen pen, IEnumerable<Point> points)
        {
            var l = points.ToList();
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(l[0], false, false);
                ctx.PolyLineTo(l.Skip(1).ToList(), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }

        protected override void Over(DrawingContext dc)
        {
            if (_owner.LiveMv <= 0) return;
            double x = X(Math.Max(X0, Math.Min(X1, _owner.LiveMv)));
            dc.DrawLine(LivePen, new Point(x, Top), new Point(x, Top + PH));
            string label = Loc.T("now") + " " + XText(_owner.LiveMv);
            if (_owner.LiveMhz > 0)
            {
                dc.DrawEllipse(Ui.Text, new Pen(UiExtras.Br("#2D3137"), 2), new Point(x, Y(Math.Max(Y0, Math.Min(Y1, _owner.LiveMhz)))), 5, 5);
                label += ", " + YText(_owner.LiveMhz);
            }
            var t = Text(label, Ui.Text);
            dc.DrawText(t, new Point(x + 6 + t.Width > Left + PW ? x - 6 - t.Width : x + 6, Top + PH - t.Height - 2));
        }
    }
}
