using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RogControl.Services
{
    // One core in a Curve Optimizer test session.
    public class CoreTune
    {
        public int Core { get; set; }
        public int Stable { get; set; }          // the lowest value that passed so far (or the start value)
        public int Step { get; set; }            // the current step size
        public bool Done { get; set; }
        public int? Final { get; set; }          // the value to use: Stable plus the safety margin after a failure
        public int Tests { get; set; }
        public string Last { get; set; } = "";
        public int? FailedAt { get; set; }
        // The last value a test passed at (null = none yet; a start value counts only once a test passed there).
        public int? PassedAt { get; set; }
        // One of the cores the factory ranked highest (CPPC), see TuneRules.BestCores.
        public bool Best { get; set; }
        // The final check of the result is running or was interrupted (Checking), or passed (Checked).
        public bool Checking { get; set; }
        public bool Checked { get; set; }
        // Speed of light work at the result against 0, in percent (NaN = not measured).
        public double SpeedGain { get; set; } = double.NaN;
        // Reached the lowest value to try without any error: this core may go lower (see ExtendBelow).
        public bool ReachedFloor { get; set; }
    }

    // Average readings of one load run. NaN = no reading.
    public class LoadSample
    {
        public double Watts { get; set; } = double.NaN;   // CPU package
        public double Temp { get; set; } = double.NaN;    // hottest CPU sensor
        public double Mhz { get; set; } = double.NaN;     // busy cores
        public double Speed { get; set; } = double.NaN;   // finished work per second
        public double Fan { get; set; } = double.NaN;     // CPU fan, rpm
    }

    // The same load at 0 and at the results (Services/TuneCompare.cs).
    public class TuneCompare
    {
        public DateTime At { get; set; }
        public int FewCores { get; set; }
        public LoadSample AllZero { get; set; } = new LoadSample();
        public LoadSample AllSet { get; set; } = new LoadSample();
        public LoadSample FewZero { get; set; } = new LoadSample();
        public LoadSample FewSet { get; set; } = new LoadSample();
    }

    public class TuneSession
    {
        public string Mode { get; set; } = "tune";              // tune = search downwards, verify = test the start values once
        public DateTime Started { get; set; }
        public double MinutesPerStep { get; set; } = 6;
        public string Load { get; set; } = "builtin";           // builtin or ycruncher
        public string YCruncherExe { get; set; } = "";
        public int StepSize { get; set; } = 5;
        public bool Refine { get; set; } = true;
        public int Margin { get; set; } = 3;
        public int Floor { get; set; } = -30;
        // Both off in files of older versions, so a test started there ends the way it began.
        public bool UseQuality { get; set; }
        public bool FinalCheck { get; set; }
        public List<CoreTune> Cores { get; set; } = new List<CoreTune>();
        // Set while one step runs, cleared after it: still set at the next start means the PC went down during that step.
        public int? RunningCore { get; set; }
        public int RunningValue { get; set; }
        public double RunningMinutes { get; set; }
        public DateTime RunningSince { get; set; }
        // TuningGuard.BootUtc when the step started (null in files of older versions): another value at the next start
        // means Windows started again, so the PC went down during that step.
        public DateTime? RunningBootUtc { get; set; }
        // The comparison with 0 is running: all results may be active together.
        public bool Comparing { get; set; }
        // The part of it with all results active, not one at 0.
        public bool ComparingResults { get; set; }
        public TuneCompare Compare { get; set; }
        public bool WaitingAfterCrash { get; set; }
        public bool Finished { get; set; }
        public List<string> History { get; set; } = new List<string>();
    }

    // The decisions of the Curve Optimizer test that need no hardware (Tests/TuneRulesTests.cs). CoreTuner runs the tests.
    public static class TuneRules
    {
        // How much less negative a result becomes when it fails the final check.
        public const int CheckBackOff = 2;
        // Slower than at 0 by more than this many percent: the core probably skips clocks (clock stretching).
        public const double SlowerPercent = 2;

        // The best quarter of the cores by their CPPC highest performance (-1 = not read), with ties. None when the processor
        // gives every core the same value or ties make up more than half of them. The best cores boost highest at the lowest
        // voltage from the factory, so they often have the least room left.
        public static List<bool> BestCores(IList<int> highest)
        {
            var none = highest.Select(h => false).ToList();
            var read = highest.Where(h => h > 0).OrderByDescending(h => h).ToList();
            if (read.Count < 2 || read.First() == read.Last()) return none;
            int least = read[Math.Max(1, read.Count / 4) - 1];
            var best = highest.Select(h => h > 0 && h >= least).ToList();
            return best.Count(b => b) * 2 > read.Count ? none : best;
        }

        // Half steps for the best cores: they fail earlier, and every failure can restart the PC.
        public static int StepFor(int step, bool best) { step = Math.Max(1, step); return best ? (step + 1) / 2 : step; }

        // Twice as long for the best cores: Windows gives them most of the light work.
        public static double CheckMinutes(double minutes, bool best) { return best ? minutes * 2 : minutes; }

        // At 0 there is nothing to check: that is the factory setting.
        public static bool NeedsCheck(CoreTune c) { return c.Done && c.Final.HasValue && c.Final.Value < 0 && !c.Checked; }

        // The value to test next. A start value from the user's settings has not passed anything yet, so it is tested itself
        // before lower ones are tried or a result is built on it.
        public static int NextValue(TuneSession t, CoreTune c)
        {
            if (c.Stable <= t.Floor) return t.Floor;
            if (!c.PassedAt.HasValue && c.Stable < 0) return c.Stable;
            return Math.Max(t.Floor, c.Stable - Math.Max(1, c.Step));
        }

        // What a core runs at while another one is tested: a value that passed, else 0 (checking the start values: those).
        public static int Resting(TuneSession t, CoreTune c)
        {
            if (c.Done) return c.Final ?? 0;
            return c.PassedAt.HasValue || t.Mode == "verify" ? c.Stable : 0;
        }

        // The value 'Use these results' takes: 0 for a core that failed without a result, the last passed value plus the safety
        // margin for one that is not finished, null (keep the setting) for one that has not been tested yet.
        public static int? Usable(TuneSession t, CoreTune c)
        {
            if (c.Done) return c.Final ?? 0;
            if (!c.PassedAt.HasValue && c.Stable < 0) return null;
            return Math.Min(0, c.Stable + t.Margin);
        }

        // Marks a failed step: refine with single steps, or finish the core with the safety margin.
        public static void Fail(TuneSession t, CoreTune c, int value, string why)
        {
            c.Last = "failed at " + value + ": " + why;
            c.FailedAt = value;
            if (c.Checking)
            {
                c.Checking = false;
                c.Checked = false;
                c.ReachedFloor = false;
                c.Final = Math.Min(0, value + CheckBackOff);
                c.Last = "final check failed at " + value + ": " + why + " -> now " + c.Final;
                return;
            }
            if (t.Mode == "verify") { c.Done = true; c.Final = null; return; }
            // The start value itself failed: no value of this core has passed, so there is no result.
            if (value >= c.Stable) { c.Done = true; c.Final = null; return; }
            if (t.Refine && c.Step > 1) { c.Step = 1; return; }
            Finish(t, c);
        }

        // The PC went down with all results active together. No single core can be blamed, so every result becomes less negative
        // and has to pass the final check again.
        public static void FailTogether(TuneSession t)
        {
            foreach (var c in t.Cores.Where(x => x.Final < 0))
            {
                int was = c.Final.Value;
                c.Final = Math.Min(0, was + CheckBackOff);
                c.Checked = c.Checking = c.ReachedFloor = false;
                c.Last = "the PC went down with all results active (" + was + " here) -> now " + c.Final;
            }
            t.Compare = null;
            t.Finished = false;
        }

        // Ends the search of a core after a failure: the last passed value plus the safety margin.
        public static void Finish(TuneSession t, CoreTune c)
        {
            c.Done = true;
            c.Final = Math.Min(0, c.Stable + t.Margin);
        }

        // Percent more work in the same time at the value than at 0.
        public static double Gain(double msAtZero, double msAtValue)
        {
            return msAtZero > 0 && msAtValue > 0 ? (msAtZero / msAtValue - 1) * 100 : double.NaN;
        }

        // Why a value that calculated correctly is still not good enough (null = it is).
        public static string TooSlow(double gain)
        {
            return gain < -SlowerPercent ? (-gain).ToString("0.0", CultureInfo.InvariantCulture) + "% slower than at 0, so the core probably skips clocks" : null;
        }

        public static string SpeedText(double gain)
        {
            if (double.IsNaN(gain)) return "";
            string g = Math.Abs(gain).ToString("0.0", CultureInfo.InvariantCulture) + "%";
            return ", " + g + (gain < 0 ? " slower" : " faster") + " than at 0";
        }

        static double Average(double a, double b) { return double.IsNaN(a) ? b : double.IsNaN(b) ? a : (a + b) / 2; }

        public static LoadSample Middle(LoadSample a, LoadSample b)
        {
            return new LoadSample { Watts = Average(a.Watts, b.Watts), Temp = Average(a.Temp, b.Temp), Mhz = Average(a.Mhz, b.Mhz), Speed = Average(a.Speed, b.Speed), Fan = Average(a.Fan, b.Fan) };
        }

        // The power the undervolted processor would need for the speed it has at 0, from its power per piece of work. At a power
        // limit the watts stay the same and the clock rises instead, so the watts alone would hide the gain.
        public static double SameWorkWatts(LoadSample zero, LoadSample set)
        {
            return set.Speed > 0 ? set.Watts * zero.Speed / set.Speed : double.NaN;
        }

        static string Num(double v, string format) { return v.ToString(format, CultureInfo.InvariantCulture); }

        // '-12 W (-11%)', '+0.05 GHz'. Empty without both readings.
        public static string Change(double from, double to, string format, string unit, bool percent)
        {
            if (double.IsNaN(from) || double.IsNaN(to)) return "-";
            string d = Num(Math.Abs(to - from), format);
            string sign = d == Num(0, format) ? "" : to > from ? "+" : "-";
            return sign + d + unit + (percent && from > 0 ? " (" + (to / from - 1).ToString("+0.0%;-0.0%;0.0%", CultureInfo.InvariantCulture).Replace(" ", "") + ")" : "");
        }

        // One sentence for the status line and the log.
        public static string CompareText(LoadSample zero, LoadSample set)
        {
            double same = SameWorkWatts(zero, set);
            var parts = new List<string>();
            if (!double.IsNaN(same) && !double.IsNaN(zero.Watts)) parts.Add("the same work takes " + Num(same, "0") + " W instead of " + Num(zero.Watts, "0") + " W, " + Change(zero.Watts, same, "0", " W", true));
            if (!double.IsNaN(zero.Watts) && !double.IsNaN(set.Watts)) parts.Add("measured power " + Change(zero.Watts, set.Watts, "0", " W", false));
            if (!double.IsNaN(zero.Temp) && !double.IsNaN(set.Temp)) parts.Add("temperature " + Change(zero.Temp, set.Temp, "0", " °C", false));
            if (!double.IsNaN(zero.Speed) && !double.IsNaN(set.Speed)) parts.Add("speed " + Num((set.Speed / zero.Speed - 1) * 100, "+0.0;-0.0;0.0") + "%");
            return parts.Count == 0 ? "no readings." : string.Join("; ", parts) + ".";
        }

        // What the ranking said against what the tests found, or nothing without a ranking.
        public static string Compare(IList<CoreTune> cores)
        {
            var best = cores.Where(c => c.Best && c.Final.HasValue).Select(c => c.Final.Value).ToList();
            var rest = cores.Where(c => !c.Best && c.Final.HasValue).Select(c => c.Final.Value).ToList();
            if (best.Count == 0 || rest.Count == 0) return "";
            return " On average the highest ranked cores took " + best.Average().ToString("0", CultureInfo.InvariantCulture) + " and the others " + rest.Average().ToString("0", CultureInfo.InvariantCulture) + ".";
        }
    }
}
