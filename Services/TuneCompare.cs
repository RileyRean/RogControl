using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace RogControl.Services
{
    // What the results of the Curve Optimizer test bring: the same load at 0, at the results and at 0 again, with power,
    // temperature, clock, speed and fan. The two runs at 0 are averaged, so a laptop that slowly heats up does not count.
    public static partial class CoreTuner
    {
        // Starts with 'Curve', so the status, the log and putting the values back at exit work as for the test itself.
        const string CompareJob = "Curve Optimizer comparison";
        // A few busy cores, about what a game keeps busy.
        const int CompareFewCores = 4;
        const int CompareSettleSeconds = 10, CompareSeconds = 40;

        // What blocks the comparison, or null.
        public static string CannotCompare()
        {
            if (_e == null) return "RogControl is still starting.";
            var t = Results.Tune;
            if (t == null || !t.Finished || !t.Cores.Any(c => c.Final < 0)) return "Finish the Curve Optimizer test first.";
            return CannotTune(_e.Settings, t) ?? BoostStop();
        }

        public static string StartCompare()
        {
            if (Active || GpuTest.Active) return "A test is already running.";
            string why = CannotCompare();
            if (why != null) return why;
            var t = Results.Tune;
            Run(CompareJob, token =>
            {
                var reset = _reset;
                if (reset != null) reset.Wait(token);
                try { Compare(t, token); }
                finally { RestoreUserValues(); EndCompare(t); }
            });
            return null;
        }

        // After the test itself: its results stay finished when the comparison is not possible.
        static void CompareAfterTest(TuneSession t, CancellationToken token)
        {
            string why = CannotCompare();
            if (why != null) { if (t.Cores.Any(c => c.Final < 0)) Say("Power and heat were not compared with 0: " + why); return; }
            try { Compare(t, token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Say("Power and heat were not compared with 0: " + ex.Message + "."); }
        }

        // The caller puts the user's values back first, so a crash until then still counts as one with the results active.
        static void EndCompare(TuneSession t)
        {
            if (!t.Comparing) return;
            t.Comparing = t.ComparingResults = false;
            Save();
        }

        static void Compare(TuneSession t, CancellationToken token)
        {
            Say(CompareJob + ": waiting for the power mode", false);
            WaitForPowerMode(token);
            var mode = _e.Power.Current;
            Func<string> check = () =>
            {
                TooHot();
                return CannotTune(_e.Settings, t) ?? BoostStop() ?? (_e.Power.Current != mode ? "the power mode changed" : null);
            };
            var results = t.Cores.OrderBy(c => c.Core).Select(c => c.Final ?? 0).ToList();
            var zeros = results.Select(v => 0).ToList();
            var all = CpuTopology.Cores.SelectMany(c => c.Threads.Select(cpu => new KeyValuePair<int, int>(c.Index, cpu))).ToList();
            var few = t.Cores.OrderByDescending(c => c.Best).ThenBy(c => c.Core).Take(CompareFewCores)
                .Select(c => new KeyValuePair<int, int>(c.Core, CpuTopology.Cores[c.Core].Threads[0])).ToList();
            double cool = _e.Cpu == null ? double.NaN : _e.Cpu.MaxTemp;
            var allRuns = new List<LoadSample>();
            var fewRuns = new List<LoadSample>();
            try
            {
                for (int run = 0; run < 3; run++)
                {
                    bool atResults = run == 1;
                    string head = CompareJob + ", run " + (run + 1) + " of 3 (" + (atResults ? "undervolted" : "at 0") + "): ";
                    // Saved before the values are sent, like a test step (Init).
                    token.ThrowIfCancellationRequested();
                    t.Comparing = true;
                    t.ComparingResults = atResults;
                    t.RunningSince = DateTime.Now;
                    t.RunningBootUtc = TuningGuard.BootUtc;
                    if (atResults) TuningGuard.Testing("all results together");
                    Save();
                    var since = DateTime.UtcNow;
                    string sent = UndervoltService.SendVector(atResults ? results : zeros, _e.Settings);
                    if (sent != null) throw new Exception("the Curve Optimizer could not be set: " + sent);
                    fewRuns.Add(MeasureLoad(t, few, atResults, head + few.Count + " cores busy", cool, check, token));
                    allRuns.Add(MeasureLoad(t, all, atResults, head + "every core busy", cool, check, token));
                    string whea = WheaSince(since);
                    if (whea != null) throw new Exception(whea + (atResults ? " with all results active together. Use less negative values" : " at 0, the factory setting"));
                }
            }
            catch (LoadError le) { throw new Exception(le.Message); }
            var done = new TuneCompare
            {
                At = DateTime.Now,
                FewCores = few.Count,
                AllZero = TuneRules.Middle(allRuns[0], allRuns[2]), AllSet = allRuns[1],
                FewZero = TuneRules.Middle(fewRuns[0], fewRuns[2]), FewSet = fewRuns[1]
            };
            lock (Results) t.Compare = done;
            Say("Undervolted against 0, every core busy: " + TuneRules.CompareText(done.AllZero, done.AllSet));
        }

        static LoadSample MeasureLoad(TuneSession t, List<KeyValuePair<int, int>> on, bool atResults, string say, double cool, Func<string> check, CancellationToken token)
        {
            // Every run starts from about the same temperature.
            Say(say + ", cooling down first", false);
            Wait(10, token, check);
            var until = DateTime.UtcNow.AddSeconds(50);
            while (DateTime.UtcNow < until && _e.Cpu != null && _e.Cpu.MaxTemp > cool + 5) Wait(1, token, check);

            Say(say, false);
            var busy = new HashSet<int>(on.Select(x => x.Key));
            Mean watts = new Mean(), temp = new Mean(), mhz = new Mean(), fan = new Mean();
            var res = new LoadSample();
            var loads = new List<KeyValuePair<int, BuiltinLoad>>();
            try
            {
                foreach (var x in on)
                {
                    var l = new BuiltinLoad(true);
                    loads.Add(new KeyValuePair<int, BuiltinLoad>(x.Key, l));
                    l.Start(x.Value);
                }
                Func<string> both = () =>
                {
                    foreach (var kv in loads)
                    {
                        string err = kv.Value.Check();
                        if (err == null) continue;
                        int value = atResults ? t.Cores.First(x => x.Core == kv.Key).Final ?? 0 : 0;
                        if (value == 0) return "core " + (kv.Key + 1) + " failed at 0, its factory setting: " + err;
                        // The result of this core does not hold with all cores busy: like a failed final check.
                        var c = t.Cores.First(x => x.Core == kv.Key);
                        c.Checking = true;
                        TuneRules.Fail(t, c, value, err + " with every result active");
                        t.Finished = false;
                        // An older comparison was made with the value that has just failed.
                        t.Compare = null;
                        return "core " + (c.Core + 1) + " failed at " + value + " (" + err + ") and now gets " + c.Final + ". Press Continue to check it again";
                    }
                    return check();
                };
                Wait(CompareSettleSeconds, token, both);
                long before = loads.Sum(l => l.Value.Rounds);
                var sw = Stopwatch.StartNew();
                Wait(CompareSeconds, token, both, r =>
                {
                    watts.Add(r.PackageW);
                    temp.Add(r.MaxTemp);
                    fan.Add(_e.CpuFanRpm);
                    for (int i = 0; i < r.Cores.Count; i++) if (busy.Contains(i)) mhz.Add(r.Cores[i].Mhz);
                });
                res.Speed = (loads.Sum(l => l.Value.Rounds) - before) / sw.Elapsed.TotalSeconds;
            }
            finally { foreach (var l in loads) l.Value.Dispose(); }
            res.Watts = watts.Value; res.Temp = temp.Value; res.Mhz = mhz.Value; res.Fan = fan.Value;
            return res;
        }
    }
}
