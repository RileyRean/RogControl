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
