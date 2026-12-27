using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Tuning, Core tests: the CPU boost choices compared on this PC (Services/BoostTest.cs). What each choice does is in
    // BoostChoices below.
    public class BoostCard : Border
    {
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        readonly TextTable _own = new TextTable("CPU boost", "Short task", "One core", "All cores", "Speed", "Power draw", "Light use", "CPU temp", "CPU fan", "");
        readonly TextBlock _ownHead = Ui.Note(""), _verdict = Ui.Status(), _status = Ui.Status();
        readonly StackPanel _results;
        readonly Button _start = new Button { Content = "Compare on this PC" }, _stop = new Button { Content = "Stop" };
        string _message = "";

        public BoostCard(MainWindow w)
        {
            _start.Click += (s, a) =>
            {
                if (CoreTuner.CannotCompareBoost() == null && MessageBox.Show(Loc.T("Compare all five CPU boost choices? It takes about 6 to 10 minutes and the fans get loud. Do not use the PC meanwhile. Your own settings come back afterwards."),
                    Loc.T("CPU boost"), MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
                _message = CoreTuner.StartBoostTest() ?? "";
                Update();
            };
            _stop.Click += (s, a) => CoreTuner.Stop();
            _results = Ui.Stack(_ownHead, _own, _verdict);

            Child = Ui.Card(Ui.Stack(
                Ui.Title("CPU boost comparison"),
                Ui.Note("Runs the same load with every choice, one after the other, and shows what your processor really does."),
                PcInfo.Desktop ? null : Ui.Note("The charger must be plugged in."),
                Ui.Buttons(_start, _stop),
                _status,
                _results,
                Ui.Advanced(Ui.Note("Short task: how long a small piece of work takes that starts from rest, lower is quicker. Light use: power during those short tasks. Speed: work done with all cores, Enabled = 100 %. Power, temperature and fan are with all cores busy."),
                    "How to read this table")));

            CoreTuner.Changed += () => Dispatcher.BeginInvoke(new Action(Update));
            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Update(); };
            _timer.Start();
            Shell.WhenShown(this, Update);
            Update();
        }

        void Update()
        {
            bool running = CoreTuner.BoostRunning;
            _start.IsEnabled = !CoreTuner.Active;
            _stop.IsEnabled = running;
            string why = running ? null : CoreTuner.CannotCompareBoost();
            if (running || CoreTuner.LastJobIsBoost) _message = "";
            _status.Text = running || (CoreTuner.LastJobIsBoost && why == null) ? CoreTuner.Status : _message.Length > 0 ? Loc.T(_message) : Loc.T(why ?? "");

            List<BoostResult> list;
            DateTime at;
            lock (CoreTuner.Results) { list = (CoreTuner.Results.Boost ?? new List<BoostResult>()).ToList(); at = CoreTuner.Results.BoostAt; }
            _results.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (list.Count == 0) return;
            _ownHead.Text = Loc.F("Measured on this PC on {0}. Clocks in GHz.", at.ToString("yyyy-MM-dd HH:mm"));
            _own.SetRows(list.Select(r => new[]
            {
                Loc.T(BoostModes.Name(r.Mode)), N(r.TaskMs, "0.0", " ms"), N(r.OneCoreMhz / 1000, "0.00"), N(r.AllMhz / 1000, "0.00"),
                N(BoostModes.SpeedPercent(list, r), "0", " %"), N(r.AllWatts, "0", " W"), N(r.TaskWatts, "0", " W"), N(r.AllTemp, "0", " °C"),
                r.FanRpm < 0 ? "-" : r.FanRpm + " rpm", ""
            }).ToList());
            _verdict.Text = Verdict(list);
        }

        static string Verdict(List<BoostResult> list)
        {
            var said = new List<string>();
            double slower, watts, degrees;
            if (BoostModes.WithoutBoost(list, out slower, out watts, out degrees))
                said.Add(Loc.F("With all cores busy, Disabled reaches {0} % of the speed of Enabled, at {1} W instead of {2} W.", N(100 - slower, "0"),
                    N(list.First(x => x.Mode == BoostModes.Disabled).AllWatts, "0"), N(list.First(x => x.Mode == BoostModes.Enabled).AllWatts, "0")));
            double spread = BoostModes.SpreadPercent(list);
            if (!double.IsNaN(spread))
                said.Add(spread <= 3 ? Loc.T("The four choices with boost are equally fast in long work.") : Loc.F("The four choices with boost differ by up to {0} % in long work.", N(spread, "0")));
            return string.Join(" ", said);
        }

        static string N(double v, string format, string unit = "") { return double.IsNaN(v) ? "-" : v.ToString(format, CultureInfo.InvariantCulture) + unit; }
    }

    // Automation, under the table of the modes: what every CPU boost choice does and what it cost on a laptop somebody measured.
    // Texts and numbers are in Services/BoostModes.cs.
    public class BoostChoices : StackPanel
    {
        readonly TextBlock _intro = Ui.Note("");

        public BoostChoices()
        {
            foreach (var part in new UIElement[]
            {
                _intro,
                Explained(),
                Ui.Note(RyzenSmu.IsAmd() ? "In short: Disabled for silence, Enabled for everyday, Aggressive for games. The two efficient choices do the same as Enabled and Aggressive on a current Ryzen."
                    : "In short: Disabled for silence, Enabled for everyday, Aggressive for games. The two efficient choices do the same as Enabled and Aggressive on a current processor."),
                Ui.Note("Compare them on this PC in Tuning, Core tests."),
                Ui.Advanced(Ui.Stack(
                    Measured(),
                    Ui.Note("ROG Zephyrus G16 with a Ryzen AI 9 HX 370, Cinebench 2024 with all cores, in Turbo. The four choices with boost are equal here: their differences are as small as those between two runs. Your processor gives other numbers. Source: techonramen.com, 2026.")),
                    PcInfo.Asus == Support.No ? "Measured on a gaming laptop" : "Measured on another ROG laptop"),
                Ui.Note("What Windows asks for: documented by Microsoft (PERFBOOSTMODE). What you notice: follows from that, not measured. With Aggressive, a processor that picks its clocks by itself behaves like Enabled; the comparison on this PC shows which kind yours is.")
            }) Children.Add(part);
            Loc.Changed += ShowIntro;
            // The base clock is read after the window is built.
            Shell.WhenShown(this, ShowIntro);
            ShowIntro();
        }

        void ShowIntro()
        {
            double mhz = ChipQuality.NominalMhz;
            _intro.Text = (double.IsNaN(mhz) ? Loc.T("Every processor has a base clock that it can always hold.") : Loc.F("Your processor has a base clock of {0} GHz that it can always hold.", (mhz / 1000).ToString("0.0", CultureInfo.InvariantCulture)))
                + " " + Loc.T("Above that it speeds up by itself while heat and power allow: that is boost. The choice tells Windows how much boost to ask for.");
        }

        static Grid Table(double[] stars, string[] heads, IEnumerable<string[]> rows)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            foreach (double s in stars) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(s, GridUnitType.Star) });
            int r = 0;
            foreach (var row in new[] { heads }.Concat(rows))
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (r > 0)
                {
                    var line = new Border { Height = 1, Background = UiExtras.Br("#434953"), VerticalAlignment = VerticalAlignment.Top };
                    Grid.SetRow(line, r);
                    Grid.SetColumnSpan(line, stars.Length);
                    g.Children.Add(line);
                }
                for (int c = 0; c < row.Length; c++)
                {
                    var t = new TextBlock { Text = row[c], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 16, 7) };
                    if (r == 0) t.Foreground = Ui.Muted;
                    if (r == 0 || c == 0) t.FontWeight = FontWeights.SemiBold;
                    Grid.SetRow(t, r);
                    Grid.SetColumn(t, c);
                    g.Children.Add(t);
                }
                r++;
            }
            return g;
        }

        static Grid Explained()
        {
            return Table(new[] { 1.1, 2.4, 2.8, 1.2 }, new[] { "CPU boost", "What Windows asks for", "What you notice", "Good for" },
                BoostModes.All.Select(m => new[] { m.Name, m.Does, m.Notice, m.Good }));
        }

        static Grid Measured()
        {
            var ci = CultureInfo.InvariantCulture;
            return Table(new[] { 1.5, 1.0, 1.0, 1.0, 1.2, 1.0 }, new[] { "CPU boost", "Clock", "Power draw", "CPU temp", "Fan", "Score" },
                BoostModes.Published.Select(p => new[] { BoostModes.Name(p.Mode), p.Clock + " GHz", p.Watts.ToString("0", ci) + " W", p.Temp.ToString("0", ci) + " °C", p.Fan + " rpm", p.Score.ToString(ci) }));
        }
    }
}
