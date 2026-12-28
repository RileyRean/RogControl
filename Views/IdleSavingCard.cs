using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // History, Power saved: what Turbo, Balanced and Silent need while the PC has little to do, and what Silent has saved since
    // (Services/IdleSaving.cs). The bars have the colours of the power modes, because that is what they stand for.
    public class IdleSavingCard : Border
    {
        readonly Engine _e;
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly Button _start = Ui.Primary(new Button { Content = "Compare now" }), _stop = new Button { Content = "Stop" };
        readonly TextBlock _status = Ui.Status();
        readonly TextBlock _head = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        readonly TextBlock _text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };
        readonly TextBlock _what = Ui.Note(""), _battery = Ui.HideEmpty(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        readonly TextBlock _total = new TextBlock { TextWrapping = TextWrapping.Wrap };
        readonly StackPanel _results;
        readonly ModeBar[] _bars = IdleRules.Order.Select(m => new ModeBar(m)).ToArray();
        readonly TextTable _table = new TextTable("Power mode", "Processor", "NVIDIA GPU", "Whole laptop", "CPU temp", "CPU fan", "");

        public IdleSavingCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(this);
            _start.Click += (s, a) =>
            {
                if (IdleSaving.Blocked(_e) == null && MessageBox.Show(Loc.T("Compare Turbo, Balanced and Silent? It takes about 5 to 10 minutes. RogControl switches to each mode with your own settings, and back afterwards. Close games and other programs and leave the PC alone meanwhile."),
                    Loc.T("Power saved"), MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
                IdleSaving.Start(_e);
                // At once, not at the next poll.
                if (IdleSaving.Active) w.SetMode(_e.Mode);
                Update();
            };
            _stop.Click += (s, a) => { IdleSaving.Stop(_e); w.SetMode(_e.Mode); Update(); };

            _results = Ui.Stack(_head, _text, Ui.Stack(_bars), _battery, _what, _table, Ui.Section("Since the first comparison"), _total);
            Child = Ui.Stack(
                Ui.Title("Power saved in light use", true),
                Ui.Note("Measures how much power the PC needs in Turbo, Balanced and Silent while it has little to do. Games and heavy work are not part of it."),
                PcInfo.Desktop ? null : Ui.Note("Unplug the charger first to measure the whole laptop, with its screen. Plugged in, only the processor and the NVIDIA GPU can be measured."),
                Ui.Buttons(_start, _stop),
                _status,
                _results,
                Ui.Advanced(Ui.Note("Each mode runs with your settings for it: CPU boost, Windows power mode, energy saver and the NVIDIA GPU. RogControl waits a minute or more until these are in effect, then takes the middle value of another minute. Before means Turbo or Balanced, not a PC without RogControl. The running total counts only light use in Silent (processor and GPU load up to 10 %) with the same power supply as in the last comparison. It is an estimate; compare again after you change the modes."),
                    "How it is measured"));

            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Update(); };
            _timer.Start();
            Shell.WhenShown(this, Update);
            Update();
        }

        static string N(double v, string format, string unit = "") { return double.IsNaN(v) ? "–" : v.ToString(format, CultureInfo.CurrentCulture) + unit; }
        static string W(double v) { return N(v, "0.0", " W"); }

        void Update()
        {
            var run = IdleSaving.Run;
            _start.IsEnabled = run == null;
            _stop.IsEnabled = run != null;
            _status.Text = run != null && !run.Done
                ? Loc.F(run.Measuring ? "Mode {0} of {1}, {2}: measuring" : "Mode {0} of {1}, {2}: waiting until it has settled", run.Step + 1, IdleRules.Order.Length, Loc.T(run.Mode))
                : Loc.T(IdleSaving.Problem.Length > 0 ? IdleSaving.Problem : IdleSaving.Blocked(_e) ?? "");

            var c = IdleSaving.Last;
            _results.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible;
            if (c == null) return;
            double turbo = IdleRules.Watts(c, IdleRules.Turbo), balanced = IdleRules.Watts(c, IdleRules.Balanced), silent = IdleRules.Watts(c, IdleRules.Silent);
            double less = turbo - silent;
            bool same = Math.Abs(less) < 0.5;
            _head.Text = same ? Loc.T("No measurable difference") : Loc.F(less > 0 ? "{0} W less in Silent" : "{0} W more in Silent", N(Math.Abs(less), "0.0"));
            _text.Text = Loc.F("Before, in Turbo: {0}. After, in Silent: {1} ({2} %). Balanced: {3}.", W(turbo), W(silent), turbo > 0 ? ((silent / turbo - 1) * 100).ToString("+0;-0;0", CultureInfo.CurrentCulture) : "–", W(balanced));
            double most = Math.Max(turbo, Math.Max(balanced, silent));
            foreach (var b in _bars) b.Show(IdleRules.Watts(c, b.Mode), most);
            bool whole = IdleRules.WholeKnown(c);
            _what.Text = Loc.F(whole ? "The whole laptop on battery, measured on {0}." : IdleRules.GpuKnown(c) ? "Processor and NVIDIA GPU together, without screen, memory and fans. Measured on {0}." : "The processor alone, without screen, memory and graphics card. Measured on {0}.", c.At.ToString("yyyy-MM-dd HH:mm"));
            double full = _e.Battery.FullMwh;
            _battery.Text = whole && full > 0 ? Loc.F("A full battery would last about {0} h in Silent instead of {1} h in Turbo.", N(IdleRules.BatteryHours(full, silent), "0.0"), N(IdleRules.BatteryHours(full, turbo), "0.0")) : "";
            _table.SetRows(IdleRules.Order.Select(name =>
            {
                var m = c.Of(name);
                return new[] { Loc.T(name), W(m.CpuW), m.GpuOff ? Loc.T("Off") : W(m.GpuW), W(m.WholeW), N(m.CpuTemp, "0", " °C"), N(m.CpuFan, "0", " rpm"), m.EnergySaver ? Loc.T("Energy saver on") : "" };
            }).ToList());

            var t = IdleSaving.Total;
            _total.Text = t == null || t.Hours < 0.1 ? Loc.T("Nothing to add up yet. RogControl counts the time in light use in Silent from now on.")
                : Loc.F("{0} h of light use in Silent since {1}. That took about {2} less than Turbo and {3} less than Balanced would have.", N(t.Hours, "0.0"), t.Since.ToString("yyyy-MM-dd"), Energy(t.WhAgainstTurbo), Energy(t.WhAgainstBalanced));
        }

        static string Energy(double wh) { return Math.Abs(wh) >= 1000 ? N(wh / 1000, "0.00", " kWh") : N(wh, "0", " Wh"); }

        // One power mode: its name, a bar and the watts. All bars start at 0.
        sealed class ModeBar : Grid
        {
            public readonly string Mode;
            readonly TextBlock _value = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            readonly ColumnDefinition _bar = new ColumnDefinition(), _rest = new ColumnDefinition();

            public ModeBar(string mode)
            {
                Mode = mode;
                Margin = new Thickness(0, 3, 0, 3);
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 560 });
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
                Children.Add(new TextBlock { Text = mode, VerticalAlignment = VerticalAlignment.Center });
                var track = new Grid();
                track.ColumnDefinitions.Add(_bar);
                track.ColumnDefinitions.Add(_rest);
                track.Children.Add(new Border { Height = 18, CornerRadius = new CornerRadius(0, 4, 4, 0), Background = Ui.ModeFill(mode == IdleRules.Turbo ? PState.Performance : mode == IdleRules.Balanced ? PState.Balanced : PState.Saver) });
                SetColumn(track, 1);
                SetColumn(_value, 2);
                Children.Add(track);
                Children.Add(_value);
            }

            public void Show(double watts, double most)
            {
                double share = most > 0 && watts > 0 ? Math.Min(1, watts / most) : 0;
                _bar.Width = new GridLength(share, GridUnitType.Star);
                _rest.Width = new GridLength(1 - share, GridUnitType.Star);
                _value.Text = W(watts);
                AutomationProperties.SetName(this, Loc.T(Mode) + " " + _value.Text);
            }
        }
    }
}
