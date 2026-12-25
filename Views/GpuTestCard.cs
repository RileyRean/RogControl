using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RogControl.Services;

namespace RogControl
{
    // Tuning, NVIDIA GPU: a load that checks every result of the GPU, on its own or beside a game or benchmark (Services/GpuTest.cs).
    public class GpuTestCard : Border
    {
        readonly Engine _e;
        readonly Button _quick = new Button { Content = "Quick test (3 min)" }, _long = new Button { Content = "Long test (20 min)" };
        readonly Button _beside = new Button { Content = "Check beside a game or benchmark", ToolTip = "Takes about 15 % of the GPU and runs until you press Stop, at most 3 hours" };
        readonly Button _stop = new Button { Content = "Stop" };
        readonly TextBlock _status = Ui.Status();
        readonly TextTable _table = new TextTable("When", "Active", "Result", "Time", "Flat out", "Seen under load");
        readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        string _message = "";

        public GpuTestCard(MainWindow w)
        {
            _e = w.Engine;
            GeneralExtras.Style(this);
            _quick.Click += (s, a) => Start(3, false);
            _long.Click += (s, a) => Start(20, false);
            _beside.Click += (s, a) => Start(0, true);
            _stop.Click += (s, a) => GpuTest.Stop();

            Child = Ui.Stack(
                Ui.Title("GPU test", true),
                Ui.Note("Loads the NVIDIA GPU and checks every number it calculates. A too low voltage often gives wrong numbers before it crashes anything. Tests what is active now: stock, a clock offset or the undervolt curve."),
                GeneralExtras.Warning("Save your work first: with a too low voltage the screen can go black for a moment, and rarely the PC freezes. The fans get loud. After an error RogControl switches the curve and raised offsets off."),
                Ui.Buttons(_quick, _long, _beside, _stop),
                _status,
                _table,
                Ui.Advanced(Ui.Stack(
                    Ui.Note("Run the quick test at stock once, then apply a suggested curve and run it again: the table shows clock, voltage and power flat out for both. When the quick test passes, run the long one, then check beside a benchmark or your game."),
                    Ui.Note("The test on its own only calculates. It does not use the parts of the GPU that draw, so no error does not prove that every game is stable. That is what the check beside a game or benchmark is for: the game draws, RogControl checks."),
                    Ui.Note("Good loads for that, all free for private use and not part of RogControl: Unigine Superposition (newer than Heaven), 3DMark with Steel Nomad (the newest and closest to current games), and FurMark 2 (the most heat, but its high power keeps the clocks low, so it hardly tests the upper points of a curve)."),
                    Ui.Buttons(Link("Superposition", "https://benchmark.unigine.com/superposition"), Link("3DMark", "https://benchmarks.ul.com/3dmark"), Link("FurMark 2", "https://www.geeks3d.com/furmark/"))),
                    "How to use it, and which benchmark"));

            _timer.Tick += (s, a) => { if (Shell.OnScreen(this)) Update(); };
            _timer.Start();
            Shell.WhenShown(this, Update);
            Update();
        }

        static Button Link(string name, string url)
        {
            var b = new Button { Content = name, ToolTip = url };
            b.Click += (s, a) => OpenLink.Open(url);
            return b;
        }

        void Start(int minutes, bool beside)
        {
            _message = GpuTest.Start(minutes, beside) ?? "";
            Update();
        }

        static string Time(int seconds) { return seconds / 60 + ":" + (seconds % 60).ToString("00"); }

        void Update()
        {
            bool active = GpuTest.Active;
            _quick.IsEnabled = _long.IsEnabled = _beside.IsEnabled = !active;
            _stop.IsEnabled = active;
            var results = GpuTest.Results;
            var last = results.FirstOrDefault();
            if (active) _message = "";
            _status.Text = _message.Length > 0 ? _message
                : active && GpuTest.Seconds == 0 ? Loc.T("Starting...")
                : active && GpuTest.Beside ? Loc.F("No errors so far, {0}. Start your game or benchmark now; press Stop when you are done.", Time(GpuTest.Seconds))
                : active ? Loc.F("No errors so far, {0} of {1}.", Time(GpuTest.Seconds), Time(GpuTest.Length))
                : GpuTest.Problem.Length > 0 && (last == null || last.Outcome != GpuTestRules.DriverStopped) ? Loc.T("The test could not run:") + " " + GpuTest.Problem + "."
                : last == null ? "" : Verdict(last);
            _status.Foreground = !active && last != null && GpuTestRules.Unstable(last.Outcome) ? Ui.Bad : Ui.Muted;

            _table.Visibility = results.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var stock = GpuTestRules.Stock(results);
            var rows = new List<string[]>();
            foreach (var r in results)
            {
                int? faster = GpuTestRules.Faster(r, stock);
                rows.Add(new[]
                {
                    r.AtUtc.ToLocalTime().ToString("g"),
                    Active(r.Tuning),
                    Word(r, active && r == last),
                    Time(r.Seconds),
                    r.FullMhz == 0 ? "" : r.FullMhz + " MHz" + (faster.HasValue ? " (" + faster.Value.ToString("+0;-0;0") + " %)" : "") + ", " + r.FullMv + " mV" + (r.FullWatts > 0 ? ", " + r.FullWatts + " W" : "") + (r.FullTemp > 0 ? ", " + r.FullTemp + " °C" : ""),
                    r.MaxMhz == 0 ? "" : r.MinMv + "-" + r.MaxMv + " mV, " + r.MaxMhz + " MHz"
                });
            }
            _table.SetRows(rows);
        }

        // The crash guard's words for a curve are too long for the table.
        static string Active(string tuning)
        {
            var m = Regex.Match(tuning, @"up to (\d+) MHz at (\d+) mV[^;]*$");
            return tuning.Length == 0 ? Loc.T("Stock") : m.Success ? Loc.F("Curve, {0} MHz at {1} mV", m.Groups[1].Value, m.Groups[2].Value) : tuning;
        }

        static string Word(GpuTestResult r, bool now)
        {
            switch (r.Outcome)
            {
                case GpuTestRules.Passed: return Loc.T("No errors");
                case GpuTestRules.Wrong: return Loc.T("Wrong result");
                case GpuTestRules.DriverStopped: return Loc.T("Driver stopped");
                case GpuTestRules.Hot: return Loc.T("Too hot");
                case GpuTestRules.Running: return Loc.T(now ? "Running" : "PC or RogControl went down");
                default: return Loc.T("Stopped, no errors");
            }
        }

        string Verdict(GpuTestResult r)
        {
            bool stock = r.Tuning.Length == 0;
            switch (r.Outcome)
            {
                case GpuTestRules.Wrong:
                case GpuTestRules.DriverStopped:
                    return Loc.T(r.Outcome == GpuTestRules.Wrong ? "The GPU calculated a wrong number." : "The graphics driver stopped during the test.") + " "
                        + Loc.T(stock ? "Nothing raised by RogControl was active, so look for another program that changes the GPU clocks." : "What was active is not stable: go one suggestion back or lower the clocks a little.");
                case GpuTestRules.Hot: return Loc.F("Stopped at {0} °C. No errors until then.", GpuTestRules.MaxTemp);
                case GpuTestRules.Changed: return Loc.T("Stopped, because the GPU settings changed during the test. No errors until then.");
                case GpuTestRules.Battery: return Loc.T("Stopped, because the charger was unplugged. No errors until then.");
                case GpuTestRules.Running: return Loc.T("The PC or RogControl went down during the last test. If the PC froze or restarted, what was active is not stable.");
                case GpuTestRules.Stopped: return r.Beside ? Loc.F("No errors in {0}.", Time(r.Seconds)) : Loc.T("Stopped. No errors until then.");
            }
            var c = _e.Settings.GpuCurve;
            bool belowTop = !stock && _e.Settings.GpuCurveEnabled && c.Count > 0 && r.MaxMhz > 0 && r.MaxMhz < GpuCurveRules.Top(c) - 45;
            return Loc.F("No errors in {0}.", Time(r.Seconds)) + " " + (belowTop
                ? Loc.F("The GPU only got to {0} MHz, so the upper points of the curve are not tested. Check beside a lighter game too.", r.MaxMhz)
                : Loc.T(r.Beside ? "" : "Next: check beside a benchmark or your game."));
        }
    }
}
