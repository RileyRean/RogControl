using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RogControl.Models;

namespace RogControl.Services
{
    // Per-core result of the single-core boost test and of the all-core test.
    public class CoreScanResult
    {
        public int Core { get; set; }
        public double AvgMhz { get; set; } = double.NaN;
        public double MaxMhz { get; set; } = double.NaN;
        public double MaxTemp { get; set; } = double.NaN;
        public double MaxWatts { get; set; } = double.NaN;
        public string Error { get; set; }
    }

    public class TestResults
    {
        public DateTime ScanAt { get; set; }
        public List<CoreScanResult> Scan { get; set; } = new List<CoreScanResult>();
        public DateTime AllCoreAt { get; set; }
        public List<CoreScanResult> AllCore { get; set; } = new List<CoreScanResult>();
        public double AllCorePackageW { get; set; } = double.NaN;
        public DateTime BoostAt { get; set; }
        public List<BoostResult> Boost { get; set; } = new List<BoostResult>();
        public TuneSession Tune { get; set; }
    }

    // The tests of Tuning, Core tests: a single-core boost test (each core in turn), an all-core test, and the Curve Optimizer tester,
    // which finds the lowest stable value per core like CoreCycler's automatic mode and 1usmus' Hydra do it: one core at a
    // time under a single-thread load with the other cores at values that already passed, so a failure points at that core.
    public static partial class CoreTuner
    {
        static Engine _e;
        static CancellationTokenSource _cts;
        static Task _job;
        public static volatile bool Active;
        public static string Status = "";
        public static string JobName = "";
        // The job the Status belongs to (kept after the job ended), so each card shows only its own messages.
        public static string LastJob = "";
        // The Curve Optimizer test or its comparison runs: they send the values and put the user's back.
        public static bool TuneRunning { get { return Active && JobName.StartsWith("Curve"); } }
        public static bool LastJobIsTune { get { return LastJob.StartsWith("Curve"); } }
        public static TestResults Results = new TestResults();
        public static event Action Changed;

        static string FilePath { get { return Path.Combine(Log.Dir, "cpu-tests.json"); } }

        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

        static void Save()
        {
            try { lock (Results) ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(Results, Json)); }
            catch (Exception ex) { Log.Warn("CPU test results not saved: " + ex.Message); }
        }

        static void Say(string m, bool log = true)
        {
            Status = m;
            if (log) Log.Info("CPU test: " + m);
            var t = Results.Tune;
            if (log && t != null && JobName.StartsWith("Curve")) { lock (Results) { t.History.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + m); if (t.History.Count > 400) t.History.RemoveAt(0); } }
            var h = Changed;
            if (h != null) h();
        }

        // At start: load the results and find out whether the PC went down during a Curve Optimizer step.
        public static void Init(Engine e)
        {
            _e = e;
            TuningGuard.GuardOn = () => e.Settings.UvCrashGuard;
            string yc = YCruncherDownload.Repoint(e.Settings.YCruncherExe);
            if (yc != e.Settings.YCruncherExe) { e.Settings.YCruncherExe = yc; ConfigService.Save(e.Settings); }
            try { if (File.Exists(FilePath)) Results = JsonSerializer.Deserialize<TestResults>(File.ReadAllText(FilePath), Json) ?? new TestResults(); }
            catch (Exception ex) { Log.Warn("CPU test results could not be read: " + ex.Message); Results = new TestResults(); }
            if (Results != null && Results.Tune != null) Results.Tune.YCruncherExe = YCruncherDownload.Repoint(Results.Tune.YCruncherExe);
            // A damaged file must not stop the app from starting (Init runs in App.OnStartup).
            try
            {
                var t = Results.Tune;
                if (t != null && (t.Cores == null || t.History == null)) { Log.Warn("CPU test: the saved Curve Optimizer test is incomplete and was dropped."); Results.Tune = t = null; }
                if (t != null && t.Comparing)
                {
                    bool down = t.RunningBootUtc.HasValue && TuningGuard.OtherBoot(t.RunningBootUtc.Value, t.RunningSince);
                    // Values may still be on the CPU.
                    if (!down) ResetAfterAbort();
                    LastJob = CompareJob;
                    if (down && t.ComparingResults && TuningGuard.LastStop != CrashCause.None)
                    {
                        TuneRules.FailTogether(t);
                        t.WaitingAfterCrash = true;
                        Status = "The PC went down while all results were active together. Every result is now " + TuneRules.CheckBackOff + " points less negative. Press Continue when you are ready" + (t.FinalCheck && t.Mode != "verify" ? " to check them again." : ".");
                    }
                    else Status = "The comparison with 0 was interrupted.";
                    t.Comparing = t.ComparingResults = false;
                    lock (Results) t.History.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + Status);
                    Log.Warn("CPU test: " + Status);
                    Save();
                }
                if (t != null && t.RunningCore.HasValue)
                {
                    var c = t.Cores.FirstOrDefault(x => x.Core == t.RunningCore.Value);
                    bool pcDown = t.RunningBootUtc.HasValue ? TuningGuard.OtherBoot(t.RunningBootUtc.Value, t.RunningSince) : t.RunningSince.ToUniversalTime() < TuningGuard.BootUtc.AddMinutes(-1);
                    // Every crash during a step counts against the value under test, whatever Windows recorded. Only when Windows
                    // shut down normally (RogControl had been ended during the step) is the value tested again.
                    bool normal = pcDown && TuningGuard.LastStop == CrashCause.None;
                    if (c != null && pcDown && !normal)
                    {
                        TuneRules.Fail(t, c, t.RunningValue, "the PC crashed, froze or restarted");
                        t.WaitingAfterCrash = true;
                        LastJob = "Curve Optimizer test";
                        Status = "The PC went down while core " + (c.Core + 1) + " was tested at " + t.RunningValue + ". That value is marked as failed. Press Continue when you are ready.";
                        lock (Results) t.History.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + Status);
                        Log.Warn("CPU test: " + Status);
                    }
                    else
                    {
                        LastJob = "Curve Optimizer test"; Status = "The last Curve Optimizer test was interrupted (RogControl closed). Press Continue to go on.";
                        // Windows kept running, so the SMU may still hold the test values (one core at an untested value).
                        if (!pcDown) ResetAfterAbort();
                    }
                    t.RunningCore = null;
                    Save();
                }
            }
            catch (Exception ex) { Log.Warn("CPU test state could not be checked: " + ex.Message); }
        }

        static Task _reset;

        // RogControl ended during a step without a Windows restart: sets every core back to 0 (off the UI thread, like every
        // other SMU call). A test started later waits for it, so this cannot overwrite the values of a new step.
        // Also in dry run: this only undoes RogControl's own test values (AI_README rule 3), and 0 is never more voltage.
        static void ResetAfterAbort()
        {
            var s = _e.Settings;
            bool dry = s.DryRun;
            if (dry) Log.Info("[DRYRUN] CPU test: RogControl ended during a Curve Optimizer step; setting every core back to 0 anyway, because it undoes RogControl's own test values.");
            _reset = Task.Run(() =>
            {
                try
                {
                    string r = SendRetrying(CpuTopology.Cores.Select(c => 0).ToList(), s);
                    if (r == null) Log.Info((dry ? "[DRYRUN] " : "") + "CPU test: RogControl ended during a Curve Optimizer step; every core was set back to 0" + (dry ? " (undoing RogControl's own write, allowed in dry run)." : "."));
                    else Log.Warn("CPU test: the Curve Optimizer could not be set back to 0 after the interrupted step (" + r + "). Restart the PC to clear the test values.");
                }
                catch (Exception ex) { Log.Warn("CPU test: setting the Curve Optimizer back to 0 failed: " + ex.Message); }
            });
        }

        // A sensor tool holding the PCI bus makes a write fail as busy; the values under test must not stay active.
        static string SendRetrying(List<int> vals, AppSettings s)
        {
            for (int i = 1; ; i++)
            {
                string r = UndervoltService.SendVector(vals, s);
                if (r == null || i == 4) return r;
                Thread.Sleep(500);
            }
        }

        static void Run(string name, Action<CancellationToken> body)
        {
            if (Active) return;
            JobName = name;
            LastJob = name;
            Active = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _job = Task.Run(() =>
            {
                // Keep the PC awake (no sleep in the middle of a test); released when the job ends.
                Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED);
                try { body(token); }
                catch (OperationCanceledException) { Say(name + " stopped."); }
                catch (Exception ex) { Say(name + " failed: " + ex.Message); Log.Error("CPU test failed: " + ex); }
                finally
                {
                    Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
                    Save();
                    // Active last: a new job may start as soon as it is false, and must not get its JobName cleared here.
                    JobName = "";
                    Active = false;
                    var h = Changed;
                    if (h != null) h();
                }
            });
        }

        public static void Stop()
        {
            if (_cts != null) _cts.Cancel();
        }

        // Windows is shutting down: stop, and clear the step record at once (Windows may end the app before the job does),
        // so a normal shut down during a step is not taken for a crash at the next start.
        public static void SessionEnding()
        {
            Stop();
            var t = Results.Tune;
            if (t != null && (t.RunningCore.HasValue || t.Comparing)) { t.RunningCore = null; t.Comparing = t.ComparingResults = false; Save(); }
        }

        // Called at exit: stops a running job and waits a little for it to put the values back.
        public static void Shutdown()
        {
            Stop();
            bool ended = true;
            try { if (_job != null) ended = _job.Wait(8000); } catch { }
            if (!ended) BoostGuard.EndTest();
            // The Curve Optimizer test did not finish in time (a slow WHEA query or load): put the values back from here, so
            // the app does not exit with a value under test still active. The SMU is closed right after this (Engine.Shutdown).
            if (!ended && Active && JobName.StartsWith("Curve"))
            {
                try { RestoreUserValues(); } catch (Exception ex) { Log.Warn("CPU test: values not set back at exit: " + ex.Message); }
            }
        }

        static void Wait(double seconds, CancellationToken token, Func<string> check = null, Action<CpuReading> sample = null)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            CpuReading last = _e.Cpu;
            while (DateTime.UtcNow < end)
            {
                token.ThrowIfCancellationRequested();
                var before = DateTime.UtcNow;
                Thread.Sleep(250);
                // A 250 ms pause that took far longer means the PC was asleep (sleep is only blocked for idle timeouts, not for
                // the lid or the power button) or stood still: the step did not run its full time, so it must not count as passed.
                double gap = (DateTime.UtcNow - before).TotalSeconds;
                if (gap > 30) throw new Exception("the PC was asleep or stood still for " + gap.ToString("0") + " s, so the test did not run its full time");
                // A shorter pause is made up for.
                if (gap > 1) end = end.AddSeconds(gap);
                if (check != null)
                {
                    string err = check();
                    if (err != null) throw new LoadError(err);
                }
                var r = _e.Cpu;
                if (sample != null && r != null && !ReferenceEquals(r, last)) { sample(r); last = r; }
            }
        }

        class LoadError : Exception { public LoadError(string m) : base(m) { } }

        // ---------- single-core boost test ----------

        public static string StartScan(double secondsPerCore)
        {
            if (Active || GpuTest.Active) return "A test is already running.";
            secondsPerCore = Math.Max(10, Math.Min(300, secondsPerCore));
            Run("Single-core boost test", token =>
            {
                var cores = CpuTopology.Cores;
                var list = new List<CoreScanResult>();
                foreach (var c in cores)
                {
                    token.ThrowIfCancellationRequested();
                    Say("Single-core boost test: core " + (c.Index + 1) + " of " + cores.Count + " (CPU " + c.Threads[0] + ")", false);
                    var res = new CoreScanResult { Core = c.Index };
                    double sum = 0; int n = 0;
                    using (var load = new BuiltinLoad(true))
                    {
                        load.Start(c.Threads[0]);
                        try
                        {
                            Wait(3, token, load.Check);
                            Wait(secondsPerCore - 3, token, load.Check, r =>
                            {
                                if (c.Index >= r.Cores.Count) return;
                                var cr = r.Cores[c.Index];
                                if (!double.IsNaN(cr.Mhz)) { sum += cr.Mhz; n++; res.MaxMhz = double.IsNaN(res.MaxMhz) ? cr.Mhz : Math.Max(res.MaxMhz, cr.Mhz); }
                                double t = !double.IsNaN(cr.Temp) ? cr.Temp : r.MaxTemp;
                                if (!double.IsNaN(t)) res.MaxTemp = double.IsNaN(res.MaxTemp) ? t : Math.Max(res.MaxTemp, t);
                                if (!double.IsNaN(cr.Watts)) res.MaxWatts = double.IsNaN(res.MaxWatts) ? cr.Watts : Math.Max(res.MaxWatts, cr.Watts);
                            });
                        }
                        catch (LoadError le) { res.Error = le.Message; }
                    }
                    res.AvgMhz = n > 0 ? sum / n : double.NaN;
                    list.Add(res);
                }
                lock (Results) { Results.Scan = list; Results.ScanAt = DateTime.Now; }
                var best = list.Where(x => !double.IsNaN(x.AvgMhz)).OrderByDescending(x => x.AvgMhz).Take(3).Select(x => "core " + (x.Core + 1) + " " + (x.AvgMhz / 1000).ToString("0.00") + " GHz");
                Say("Single-core boost test done. Fastest: " + string.Join(", ", best) + (list.Any(x => x.Error != null) ? ". ERRORS on " + string.Join(", ", list.Where(x => x.Error != null).Select(x => "core " + (x.Core + 1))) : "") + ".");
            });
            return null;
        }

        // ---------- all-core test ----------

        public static string StartAllCore(double seconds)
        {
            if (Active || GpuTest.Active) return "A test is already running.";
            seconds = Math.Max(20, Math.Min(1800, seconds));
            Run("All-core test", token =>
            {
                var cores = CpuTopology.Cores;
                var loads = new List<KeyValuePair<int, BuiltinLoad>>();
                var res = cores.Select(c => new CoreScanResult { Core = c.Index }).ToList();
                var sums = new double[cores.Count];
                var counts = new int[cores.Count];
                double pkg = double.NaN;
                string early = null;
                int stopAt = StopAt();
                try
                {
                    foreach (var c in cores)
                        foreach (var cpu in c.Threads)
                        {
                            var l = new BuiltinLoad();
                            l.Start(cpu);
                            loads.Add(new KeyValuePair<int, BuiltinLoad>(c.Index, l));
                        }
                    Say("All-core test: " + loads.Count + " threads busy for " + seconds.ToString("0") + " s", false);
                    Func<string> check = () =>
                    {
                        foreach (var kv in loads)
                        {
                            string err = kv.Value.Check();
                            if (err != null && res[kv.Key].Error == null) res[kv.Key].Error = err;
                        }
                        // Keep going and report every core that went wrong; stop only when it gets too hot.
                        var r = _e.Cpu;
                        if (r != null && !double.IsNaN(r.MaxTemp) && r.MaxTemp >= stopAt) return "the CPU reached " + r.MaxTemp.ToString("0") + " °C";
                        return null;
                    };
                    try
                    {
                        Wait(seconds, token, check, r =>
                        {
                            if (!double.IsNaN(r.PackageW)) pkg = double.IsNaN(pkg) ? r.PackageW : Math.Max(pkg, r.PackageW);
                            for (int i = 0; i < cores.Count && i < r.Cores.Count; i++)
                            {
                                var cr = r.Cores[i];
                                if (!double.IsNaN(cr.Mhz)) { sums[i] += cr.Mhz; counts[i]++; res[i].MaxMhz = double.IsNaN(res[i].MaxMhz) ? cr.Mhz : Math.Max(res[i].MaxMhz, cr.Mhz); }
                                double t = !double.IsNaN(cr.Temp) ? cr.Temp : r.MaxTemp;
                                if (!double.IsNaN(t)) res[i].MaxTemp = double.IsNaN(res[i].MaxTemp) ? t : Math.Max(res[i].MaxTemp, t);
                                if (!double.IsNaN(cr.Watts)) res[i].MaxWatts = double.IsNaN(res[i].MaxWatts) ? cr.Watts : Math.Max(res[i].MaxWatts, cr.Watts);
                            }
                        });
                    }
                    catch (LoadError le) { early = le.Message; }
                }
                finally { foreach (var kv in loads) kv.Value.Dispose(); }
                for (int i = 0; i < res.Count; i++) res[i].AvgMhz = counts[i] > 0 ? sums[i] / counts[i] : double.NaN;
                lock (Results) { Results.AllCore = res; Results.AllCoreAt = DateTime.Now; Results.AllCorePackageW = pkg; }
                var ok = res.Where(x => !double.IsNaN(x.AvgMhz)).ToList();
                Say((early == null ? "All-core test done: " : "All-core test stopped early because " + early + ". Until then: ") + (ok.Count > 0 ? "average " + (ok.Average(x => x.AvgMhz) / 1000).ToString("0.00") + " GHz, " : "")
                    + (double.IsNaN(pkg) ? "" : "up to " + pkg.ToString("0") + " W package, ")
                    + "hottest " + (res.Where(x => !double.IsNaN(x.MaxTemp)).Select(x => x.MaxTemp).DefaultIfEmpty(double.NaN).Max()).ToString("0") + " °C"
                    + (res.Any(x => x.Error != null) ? ". ERRORS on " + string.Join(", ", res.Where(x => x.Error != null).Select(x => "core " + (x.Core + 1))) : ", no calculation errors") + ".");
            });
            return null;
        }

        // ---------- Curve Optimizer tester ----------

        // The switches a Curve Optimizer test needs, also during a step.
        static string SwitchedOff(AppSettings s)
        {
            if (s.DryRun) return "Dry run is on: the test has to send Curve Optimizer values. Turn dry run off first.";
            if (!s.UvAck) return "Tick the undervolt risk box in Tuning, Processor first.";
            if (!s.UvCrashGuard) return "Turn the crash guard on (Tuning, Safety) first: it keeps a crashing value from being applied again at the next start.";
            return null;
        }

        // What blocks a Curve Optimizer test, or null. With a session, also checks that its lowest value is still allowed.
        public static string CannotTune(AppSettings s, TuneSession t = null)
        {
            string off = SwitchedOff(s);
            if (off != null) return off;
            // A crash the test itself caused is confirmed by Continue (which clears the crash guard); any other suspected crash
            // must be checked and confirmed by the user first.
            if (TuningGuard.SuspectedCrash && !(t != null && t.WaitingAfterCrash))
                return "The crash guard suspects that the PC went down while undervolt or power limits were active (" + TuningGuard.SuspectedAt.ToString("yyyy-MM-dd HH:mm") + "). Check your settings and confirm in Tuning, Safety before testing.";
            var smu = RyzenSmu.Shared;
            if (!smu.CanCurve) return "The Curve Optimizer is not available: " + (smu.Error.Length > 0 ? smu.Error : "the SMU did not answer") + ".";
            // The test sends one value per core; RyzenSmu refuses those on such a chip.
            if (smu.PerCoreProblem != null) return "The test needs one offset per core: " + smu.PerCoreProblem + ".";
            if (t != null && t.Load == "ycruncher")
            {
                string bad = YCruncherLoad.PathProblem(t.YCruncherExe);
                if (bad != null) return "y-cruncher cannot be used: " + bad + ". Start a new test with another binary or the built-in load.";
            }
            if (t != null && t.Floor < s.UvFloor) return "This test goes down to " + t.Floor + ", but the lowest allowed value is now " + s.UvFloor + " ('Allow offsets below -50' in Tuning, Processor was switched off). Switch it on again, or start a new test.";
            return null;
        }

        public static string StartTune(TuneSession setup, bool fromSettings)
        {
            if (Active || GpuTest.Active) return "A test is already running.";
            var s = _e.Settings;
            string why = CannotTune(s);
            if (why != null) return why;
            if (setup.Load == "ycruncher")
            {
                string bad = YCruncherLoad.PathProblem(setup.YCruncherExe);
                if (bad != null) return "y-cruncher cannot be used: " + bad + ".";
            }
            var cores = CpuTopology.Cores;
            var start = fromSettings ? UndervoltService.Planned(s) : cores.Select(c => 0).ToList();
            setup.Floor = Math.Max(s.UvFloor, Math.Min(0, setup.Floor));
            if (setup.Mode == "verify")
            {
                // Checking the start values must test exactly those values: refuse instead of testing a clamped one.
                var asked = fromSettings ? UndervoltService.Requested(s) : start;
                for (int i = 0; i < cores.Count; i++)
                {
                    int v = i < asked.Count ? asked[i] : 0;
                    if (v < s.UvFloor)
                        return "Core " + (i + 1) + " is set to " + v + ", below the lowest allowed value (" + s.UvFloor + "). Change the Curve Optimizer settings, or allow offsets below -50 in Tuning, Processor, first.";
                    if (start[i] < setup.Floor)
                        return "Core " + (i + 1) + " starts at " + start[i] + ", below the lowest value to try (" + setup.Floor + "). Lower the lowest value to try, or change the Curve Optimizer settings first.";
                }
            }
            // A negative margin would put the result below the value that passed; a step of almost no time would pass anything.
            setup.Margin = Math.Max(0, setup.Margin);
            setup.MinutesPerStep = Math.Max(0.5, setup.MinutesPerStep);
            setup.Started = DateTime.Now;
            setup.Cores = cores.Select(c => new CoreTune { Core = c.Index, Stable = Math.Max(setup.Floor, start[c.Index]), Step = Math.Max(1, setup.StepSize) }).ToList();
            setup.History = new List<string>();
            lock (Results) Results.Tune = setup;
            Save();
            RunTune();
            return null;
        }

        public static string Continue()
        {
            if (Active || GpuTest.Active) return "A test is already running.";
            var t = Results.Tune;
            if (t == null || t.Finished) return "There is no unfinished Curve Optimizer test.";
            string why = CannotTune(_e.Settings, t);
            if (why != null) return why;
            if (t.WaitingAfterCrash)
            {
                // The crash is explained by the test; the crash guard may let other tuning run again.
                TuningGuard.Clear("test");
                t.WaitingAfterCrash = false;
            }
            RunTune();
            return null;
        }

        static List<int> Vector(TuneSession t, int testCore, int testValue)
        {
            return t.Cores.OrderBy(c => c.Core).Select(c => c.Core == testCore ? testValue : TuneRules.Resting(t, c)).ToList();
        }

        // Puts the values back when a session stops: the user's own settings if they were applied in this session, otherwise 0.
        // Always 0 in dry run, where only undoing RogControl's own writes is allowed.
        static void RestoreUserValues()
        {
            var s = _e.Settings;
            var user = UndervoltService.UserVector;
            bool dry = s.DryRun;
            var vals = user != null && user.Count == CpuTopology.Cores.Count && s.UvAck && !dry ? user.ToList() : CpuTopology.Cores.Select(c => 0).ToList();
            // SendVector refuses values outside the allowed range (the extended range may have been switched off): 0 then.
            if (vals.Any(v => v > 0 || v < s.UvFloor)) vals = CpuTopology.Cores.Select(c => 0).ToList();
            string r = SendRetrying(vals, s);
            if (r != null && vals.Any(v => v != 0))
            {
                Log.Warn("CPU test: your Curve Optimizer values could not be put back (" + r + "); every core goes to 0 instead.");
                vals = vals.Select(v => 0).ToList();
                r = SendRetrying(vals, s);
            }
            // So the window and the next test do not take the older values for the ones in use.
            if (r == null && user != null) UndervoltService.UserVector = vals;
            if (r == null) Log.Info((dry ? "[DRYRUN] " : "") + "CPU test: Curve Optimizer set back to " + string.Join(" ", vals));
            // While test values may still be on the CPU, a crash keeps counting as one of the test.
            if (r == null) TuningGuard.Testing("");
            else Log.Warn("CPU test: Curve Optimizer NOT fully set back to " + string.Join(" ", vals) + " (" + r + "). The test values stay active until the PC restarts or the undervolt is applied again.");
        }

        static void RunTune()
        {
            var t = Results.Tune;
            lock (Results) t.Compare = null;
            Run("Curve Optimizer test", token =>
            {
                var cpuOf = CpuTopology.Cores.ToDictionary(c => c.Index, c => c.Threads[0]);
                // The reset after an interrupted step (Init) must not land after this test's first values.
                var reset = _reset;
                if (reset != null) reset.Wait(token);
                // Results to compare against, worked out with the Curve Optimizer at 0 on every core.
                string r0 = UndervoltService.SendVector(CpuTopology.Cores.Select(c => 0).ToList(), _e.Settings);
                if (r0 != null) throw new Exception("the Curve Optimizer could not be set: " + r0);
                BuiltinLoad.Prepare(true);
                if (t.UseQuality) MarkBestCores(t);
                Say("Curve Optimizer test " + (t.Mode == "verify" ? "(checking the start values) " : "") + "started: " + t.MinutesPerStep + " min per core and step, load " + (t.Load == "ycruncher" ? "y-cruncher" : "built-in") + ", lowest value " + t.Floor + ", safety margin " + t.Margin + (t.FinalCheck && t.Mode != "verify" ? ", with a final check" : "") + ".");
                try
                {
                    while (true)
                    {
                        // One step per unfinished core per round, alternating between the CCDs so heat spreads.
                        var round = t.Cores.Where(c => !c.Done)
                            .OrderBy(c => CpuTopology.Cores[c.Core].CoreInCcd).ThenBy(c => CpuTopology.Cores[c.Core].Ccd).ToList();
                        if (round.Count == 0) break;
                        foreach (var c in round)
                        {
                            token.ThrowIfCancellationRequested();
                            // Dry run, the risk box or the crash guard may have been switched off meanwhile: no more test values then.
                            string block = CannotTune(_e.Settings, t);
                            if (block != null) throw new Exception("stopped before the next step: " + block);
                            int value;
                            if (t.Mode == "verify") value = c.Stable;
                            else
                            {
                                // At the lowest value: done once a test passed there; a start value at the floor is tested first.
                                if (c.Stable <= t.Floor && c.PassedAt == c.Stable) { c.Done = true; c.Final = c.Stable; c.ReachedFloor = true; c.Last = "reached the lowest value to try (" + t.Floor + ") without an error - can be tested lower"; Save(); continue; }
                                value = TuneRules.NextValue(t, c);
                                // Never test a value that failed (or a lower one) again: the refinement ends below the last passed value.
                                if (c.FailedAt.HasValue && value <= c.FailedAt.Value)
                                {
                                    TuneRules.Finish(t, c);
                                    c.Last = "passed at " + c.Stable + ", failed at " + c.FailedAt.Value + " -> result " + c.Final;
                                    Say("Core " + (c.Core + 1) + " done: " + c.Last + ".");
                                    Save();
                                    continue;
                                }
                            }
                            double gain;
                            string err = TestOne(t, c, value, cpuOf[c.Core], token, false, out gain);
                            c.Tests++;
                            if (err == null)
                            {
                                c.PassedAt = value;
                                if (t.Mode == "verify") { c.Done = true; c.Final = value; c.Last = "passed at " + value; }
                                else { c.Stable = value; c.Last = "passed at " + value; }
                                Say("Core " + (c.Core + 1) + " passed at " + value + ".");
                            }
                            else
                            {
                                TuneRules.Fail(t, c, value, err);
                                Say("Core " + (c.Core + 1) + " FAILED at " + value + ": " + err + (c.Done ? (c.Final.HasValue ? " -> result " + c.Final : "") : " -> going on in single steps from " + c.Stable) + ".");
                            }
                            t.RunningCore = null;
                            Save();
                        }
                    }
                    if (t.FinalCheck && t.Mode != "verify") CheckResults(t, cpuOf, token);
                    t.Finished = true;
                    Say("Curve Optimizer test finished. Results: " + string.Join("  ", t.Cores.Select(c => (c.Core + 1) + ":" + (c.Final.HasValue ? c.Final.ToString() : "fail"))) + "." + TuneRules.Compare(t.Cores) + " Press 'Use these results' to put them into the Curve Optimizer settings.");
                    Save();
                    if (t.FinalCheck && t.Mode != "verify") CompareAfterTest(t, token);
                }
                finally
                {
                    t.RunningCore = null;
                    Save();
                    RestoreUserValues();
                    EndCompare(t);
                }
            });
        }

        // Marks the cores the factory ranked highest (CPPC). Only a hint for the step size and the length of the final check:
        // which value a core gets is always decided by its own tests.
        static void MarkBestCores(TuneSession t)
        {
            if (ChipQuality.Cores.Count == 0) ChipQuality.Read();
            var marks = TuneRules.BestCores(t.Cores.Select(c => ChipQuality.Cores.Where(q => q.Core == c.Core).Select(q => q.Highest).DefaultIfEmpty(-1).First()).ToList());
            // The ranking could not be read this time: keep what the test started with.
            if (!marks.Contains(true) && t.Cores.Any(c => c.Best)) return;
            for (int i = 0; i < t.Cores.Count; i++)
            {
                var c = t.Cores[i];
                if (c.Best == marks[i]) continue;
                c.Best = marks[i];
                // Not after a failure: that core already goes on in single steps.
                if (!c.FailedAt.HasValue) c.Step = TuneRules.StepFor(t.StepSize, c.Best);
            }
            Say(marks.Contains(true) ? "Highest ranked cores (CPPC): " + string.Join(", ", t.Cores.Where(c => c.Best).Select(c => c.Core + 1)) + ". They go down in smaller steps and get a longer final check."
                : "The processor does not rank its cores (CPPC), so every core is tested the same way.");
        }

        // The last part of a search: every core once more at its result, with all other cores at theirs and a load of short bursts
        // from idle, where a too low value often fails although it passed a steady load. A core that fails gets a less negative value
        // and is checked again.
        static void CheckResults(TuneSession t, Dictionary<int, int> cpuOf, CancellationToken token)
        {
            while (true)
            {
                var round = t.Cores.Where(TuneRules.NeedsCheck).OrderBy(c => CpuTopology.Cores[c.Core].CoreInCcd).ThenBy(c => CpuTopology.Cores[c.Core].Ccd).ToList();
                if (round.Count == 0) return;
                foreach (var c in round)
                {
                    token.ThrowIfCancellationRequested();
                    string block = CannotTune(_e.Settings, t);
                    if (block != null) throw new Exception("stopped before the next step: " + block);
                    int value = c.Final.Value;
                    double gain;
                    c.Checking = true;
                    string err = TestOne(t, c, value, cpuOf[c.Core], token, true, out gain) ?? TuneRules.TooSlow(gain);
                    c.Tests++;
                    if (err == null)
                    {
                        c.Checking = false;
                        c.Checked = true;
                        c.SpeedGain = gain;
                        c.Last = "passed the final check" + TuneRules.SpeedText(gain);
                        Say("Core " + (c.Core + 1) + ": " + c.Last + ".");
                    }
                    else
                    {
                        TuneRules.Fail(t, c, value, err);
                        Say("Core " + (c.Core + 1) + " FAILED the final check at " + value + ": " + err + (c.Final.HasValue ? " -> now " + c.Final : "") + ".");
                    }
                    t.RunningCore = null;
                    Save();
                }
            }
        }

        // Typical time of one piece of light work on this core: a value that makes the core skip clocks shows as more time, although
        // the clock reading stays high.
        static double WorkMs(int cpu, Func<string> also, CancellationToken token)
        {
            using (var load = new BuiltinLoad(true))
            {
                load.Start(cpu);
                Func<string> check = () => load.Check() ?? also();
                Wait(2, token, check);
                load.ResetTiming();
                Wait(10, token, check);
                return load.TypicalMs;
            }
        }

        // Tests one core at one value: the other cores stay at values that passed. Returns null when it passed.
        // final: the check of a result, with the burst load; gain is then the speed against 0, in percent.
        static string TestOne(TuneSession t, CoreTune c, int value, int cpu, CancellationToken token, bool final, out double gain)
        {
            gain = double.NaN;
            double minutes = final ? TuneRules.CheckMinutes(t.MinutesPerStep, c.Best) : t.MinutesPerStep;
            var vec = Vector(t, c.Core, value);
            // Saved before the value is sent: a crash right at the switch to the new value must also be put down to it.
            t.RunningCore = c.Core;
            t.RunningValue = value;
            t.RunningMinutes = minutes;
            t.RunningSince = DateTime.Now;
            t.RunningBootUtc = TuningGuard.BootUtc;
            TuningGuard.Testing("core " + (c.Core + 1) + " at " + value);
            Save();
            var since = DateTime.UtcNow;
            string sent = UndervoltService.SendVector(vec, _e.Settings);
            if (sent != null) throw new Exception("the Curve Optimizer could not be set: " + sent);
            Say("Testing core " + (c.Core + 1) + " (CPU " + cpu + ") at " + value + " for " + minutes + " min" + (final ? " (final check)" : "") + ".", false);
            // CannotTune checked the y-cruncher path before this step; YCruncherLoad.Start checks it again.
            ICoreLoad load = final ? new BuiltinLoad(false, true) : t.Load == "ycruncher" ? (ICoreLoad)new YCruncherLoad(t.YCruncherExe) : new BuiltinLoad();
            try
            {
                load.Start(cpu);
                var lastWhea = DateTime.UtcNow;
                Func<string> check = () =>
                {
                    string e = load.Check();
                    if (e != null) return e;
                    MustStop();
                    if ((DateTime.UtcNow - lastWhea).TotalSeconds >= 20)
                    {
                        lastWhea = DateTime.UtcNow;
                        string w = WheaSince(since);
                        if (w != null) return w;
                    }
                    return null;
                };
                double at = double.NaN;
                try
                {
                    Wait(minutes * 60, token, check);
                    if (final)
                    {
                        load.Dispose();
                        at = WorkMs(cpu, MustStop, token);
                    }
                }
                catch (LoadError le) { return le.Message; }
                string whea = WheaSince(since);
                if (whea != null || !final) return whea;
                // The same work at 0 right after it, while the core is just as warm.
                string r0 = UndervoltService.SendVector(CpuTopology.Cores.Select(x => 0).ToList(), _e.Settings);
                if (r0 != null) throw new Exception("the Curve Optimizer could not be set: " + r0);
                try { gain = TuneRules.Gain(WorkMs(cpu, MustStop, token), at); }
                catch (LoadError le) { throw new Exception("the core failed at 0, its factory setting: " + le.Message); }
                return null;
            }
            finally { load.Dispose(); }
        }

        // Off the UI thread: the first call may open the driver.
        static int StopAt() { return IntelCpu.IsIntel() ? TestHeat.StopAt(true, IntelCpu.Shared.TjMax) : TestHeat.Stop; }

        // During a step: a switch the test needs was turned off, or it got too hot. Continue tests this value again.
        static string MustStop()
        {
            string off = SwitchedOff(_e.Settings);
            if (off != null) throw new Exception("stopped during the step: " + off);
            return TooHot();
        }

        // Too hot is not an error of the value under test: stops the whole test (Continue tests this value again).
        static string TooHot()
        {
            var r = _e.Cpu;
            if (r != null && !double.IsNaN(r.MaxTemp) && r.MaxTemp >= StopAt()) throw new Exception("the CPU reached " + r.MaxTemp.ToString("0") + " °C (stopped for safety)");
            return null;
        }

        // WHEA processor errors logged since the step started: 18 (fatal machine check) and 19 (corrected machine check, which
        // CoreCycler also counts). Other WHEA events, such as 17 for corrected PCI Express errors of the GPU or SSD, say
        // nothing about the core under test.
        // Only events from the exact step start on, so an error of the previous core is not put down to this one. A query
        // that fails twice stops the test: the step counts neither as passed nor as failed (Continue tests it again).
        static string WheaSince(DateTime sinceUtc)
        {
            string from = sinceUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
            string o = "";
            int c = -1;
            for (int i = 0; i < 2 && c != 0; i++)
            {
                if (i > 0) Thread.Sleep(1000);
                c = Proc.Run("wevtutil", "qe System /q:\"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=18 or EventID=19) and TimeCreated[@SystemTime >= '" + from + "']]]\" /c:5 /rd:true /f:xml", out o, 15000);
            }
            if (c != 0) throw new Exception("the Windows event log could not be checked for WHEA errors (" + (string.IsNullOrWhiteSpace(o) ? "code " + c : o.Trim()) + "), so this step counts neither as passed nor as failed. Press Continue to test it again");
            if (string.IsNullOrWhiteSpace(o) || o.IndexOf("<Event", StringComparison.Ordinal) < 0) return null;
            var m = System.Text.RegularExpressions.Regex.Match(o, @"<EventID[^>]*>(\d+)</EventID>");
            return "Windows logged a WHEA hardware error" + (m.Success ? " (event " + m.Groups[1].Value + ")" : "");
        }

        // Puts the results into the Curve Optimizer settings (per core). A core that failed even at its start value gets 0.
        public static string UseResults()
        {
            var t = Results.Tune;
            if (t == null) return "There are no results yet.";
            var s = _e.Settings;
            var vals = UndervoltService.Planned(s);
            foreach (var c in t.Cores)
            {
                int? v = TuneRules.Usable(t, c);
                if (v.HasValue && c.Core < vals.Count) vals[c.Core] = v.Value;
            }
            var failed = t.Cores.Where(c => c.Done && !c.Final.HasValue).OrderBy(c => c.Core).Select(c => c.Core + 1).ToList();
            s.UvPerCore = true;
            s.UvCoreOffsets = vals;
            if (vals.Min() < s.UvMin) s.UvMin = vals.Min();
            _e.SettingsChanged();
            Log.Info("CPU test results used as the per-core Curve Optimizer settings: " + string.Join(" ", vals));
            return "Per-core values " + string.Join(" ", vals) + " are now the Curve Optimizer settings (Tuning, Processor). " + (failed.Count > 0 ? "Failed even at the start value and therefore set to 0: core " + string.Join(", ", failed) + ". " : "") + "They are not sent yet: press 'Send now' there. Leave 'Apply automatically at start' off until they have run stable for a while.";
        }

        // Cores that reached the lowest value without an error: test them further, down to a new lowest value.
        public static List<int> CoresAtFloor()
        {
            var t = Results.Tune;
            return t == null ? new List<int>() : t.Cores.Where(c => c.ReachedFloor).Select(c => c.Core).ToList();
        }

        public static string ExtendBelow(int newFloor)
        {
            if (Active || GpuTest.Active) return "A test is already running.";
            var t = Results.Tune;
            if (t == null) return "There is no Curve Optimizer test to go on with.";
            if (t.WaitingAfterCrash) return "The test is waiting after a crash: press Continue first.";
            var s = _e.Settings;
            string why = CannotTune(s, t);
            if (why != null) return why;
            newFloor = Math.Max(s.UvFloor, Math.Min(0, newFloor));
            var cores = t.Cores.Where(c => c.ReachedFloor).ToList();
            if (cores.Count == 0) return "No core reached the lowest value; there is nothing to test further.";
            if (newFloor >= t.Floor) return "Choose a value below the last lowest value (" + t.Floor + "). Values below -50 need 'Allow offsets below -50' in Tuning, Processor.";
            foreach (var c in cores)
            {
                c.Done = false;
                c.Final = null;
                c.ReachedFloor = false;
                c.Checked = false;
                c.Checking = false;
                c.Step = TuneRules.StepFor(t.StepSize, c.Best);
                c.Last = "testing further below " + t.Floor;
            }
            lock (Results) t.History.Add(DateTime.Now.ToString("HH:mm:ss") + "  Going further below " + t.Floor + " down to " + newFloor + " for cores " + string.Join(", ", cores.Select(c => c.Core + 1)) + ".");
            t.Floor = newFloor;
            t.Finished = false;
            t.Mode = "tune";
            Save();
            RunTune();
            return null;
        }

        public static void ClearTune()
        {
            if (Active) return;
            lock (Results) Results.Tune = null;
            Save();
            Status = "";
            var h = Changed;
            if (h != null) h();
        }
    }
}
