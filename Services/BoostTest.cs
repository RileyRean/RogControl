using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using RogControl.Models;

namespace RogControl.Services
{
    // Measures every CPU boost mode on this PC, one after the other: short tasks that start from idle, one busy core, all
    // cores busy. Same load, same core and the same power mode for each, after the processor has cooled down.
    public static partial class CoreTuner
    {
        const string BoostJob = "CPU boost comparison";
        const int BoostTaskSeconds = 15, BoostCoreSeconds = 18, BoostAllSeconds = 35;
        // Readings of the first seconds of a load still show the pause before it.
        const int BoostSettleSeconds = 5;

        // The boost mode being measured, -1 = none. PowerManager uses it instead of the power mode's own value meanwhile.
        public static volatile int BoostUnderTest = -1;

        public static bool BoostRunning { get { return Active && JobName == BoostJob; } }
        public static bool LastJobIsBoost { get { return LastJob == BoostJob; } }

        // What blocks the comparison, or null.
        public static string CannotCompareBoost()
        {
            // The cards are built before CoreTuner.Init.
            if (_e == null) return "RogControl is still starting.";
            if (_e.Settings.DryRun) return "Dry run is on: the comparison has to change the Windows boost setting. Turn dry run off first.";
            return BoostStop();
        }

        // Also checked while it runs. The processor is never slowed down in a game (Disabled is one of the modes).
        static string BoostStop()
        {
            if (_e.Settings.DryRun) return "Dry run was switched on.";
            if (_e.Battery.Present && !_e.Battery.OnAc) return PcInfo.Words("The laptop runs on battery. Plug in the charger first.", "The PC runs on battery. Wait until it has mains power again.");
            if (_e.Game != null) return "A game is running. Close it first.";
            return null;
        }

        public static string StartBoostTest()
        {
            if (Active || GpuTest.Active) return "A test is already running.";
            string why = CannotCompareBoost();
            if (why != null) return why;
            Run(BoostJob, token =>
            {
                var list = new List<BoostResult>();
                try
                {
                    Say(BoostJob + ": waiting for the power mode", false);
                    WaitForPowerMode(token);
                    var mode = _e.Power.Current;
                    int stopAt = StopAt();
                    Func<string> check = () =>
                    {
                        var r = _e.Cpu;
                        if (r != null && !double.IsNaN(r.MaxTemp) && r.MaxTemp >= stopAt) return "the CPU reached " + r.MaxTemp.ToString("0") + " °C";
                        return BoostStop() ?? (_e.Power.Current != mode ? "the power mode changed, so the results could not be compared" : null);
                    };
                    if (!BoostGuard.BeginTest()) throw new Exception("Windows did not give its boost values, so they could not be put back afterwards");
                    double cool = _e.Cpu == null ? double.NaN : _e.Cpu.MaxTemp;
                    int step = 0;
                    foreach (var m in BoostModes.All)
                    {
                        BoostUnderTest = m.Value;
                        if (!BoostGuard.SetTest(m.Value)) throw new Exception("Windows did not take the boost mode " + m.Name);
                        list.Add(MeasureBoost(m, ++step, cool, check, token));
                        // The power mode or another program may have written its own value meanwhile.
                        if (!BoostGuard.TestHolds(m.Value)) throw new Exception("another program changed the boost mode while " + m.Name + " was measured");
                    }
                }
                catch (LoadError le) { throw new Exception(le.Message); }
                finally
                {
                    BoostGuard.EndTest();
                    BoostUnderTest = -1;
                }
                lock (Results) { Results.Boost = list; Results.BoostAt = DateTime.Now; }
                Say(BoostJob + " done. Your own boost settings are active again.");
            });
            return null;
        }

        // Auto goes to Turbo for a test after a short delay (EnterPerformanceAfterMinutes); the first mode must not be measured
        // before that. Elsewhere (a mode picked by hand, a weak charger, power manager off) the current mode simply stays.
        static void WaitForPowerMode(CancellationToken token)
        {
            var s = _e.Settings;
            double poll = Math.Max(1, s.PollSeconds);
            Wait(2 * poll + 2, token, BoostStop);
            if (_e.Mode != UserMode.Auto || !s.PowerManagerEnabled) return;
            var until = DateTime.UtcNow.AddSeconds(Math.Min(300, s.EnterPerformanceAfterMinutes * 60 + 2 * poll));
            while (_e.Power.Current != PState.Performance && DateTime.UtcNow < until) Wait(1, token, BoostStop);
        }

        static BoostResult MeasureBoost(BoostMode m, int step, double cool, Func<string> check, CancellationToken token)
        {
            var res = new BoostResult { Mode = m.Value };
            string head = BoostJob + ": " + m.Name + " (" + step + " of " + BoostModes.All.Length + "), ";
            var cores = CpuTopology.Cores;

            // Everyone starts from about the temperature the first mode started from.
            Say(head + "cooling down", false);
            Wait(10, token, check);
            var until = DateTime.UtcNow.AddSeconds(50);
            while (DateTime.UtcNow < until && _e.Cpu != null && _e.Cpu.MaxTemp > cool + 5) Wait(1, token, check);

            // The fastest core of the single-core test when there is one: the same for every mode.
            var best = Results.Scan == null ? null : Results.Scan.Where(x => !double.IsNaN(x.AvgMhz) && x.Core < cores.Count).OrderByDescending(x => x.AvgMhz).FirstOrDefault();
            int core = best == null ? 0 : best.Core;
            int cpu = cores[core].Threads[0];

            Say(head + "short tasks", false);
            var taskW = new Mean();
            using (var tasks = new ShortTasks(cpu))
            {
                Wait(BoostSettleSeconds, token, check);
                tasks.Reset();
                Wait(BoostTaskSeconds - BoostSettleSeconds, token, check, r => taskW.Add(r.PackageW));
                res.TaskMs = tasks.AverageMs;
            }
            res.TaskWatts = taskW.Value;

            Say(head + "one core", false);
            var one = new Mean();
            using (var load = new BuiltinLoad(true))
            {
                load.Start(cpu);
                Func<string> both = () => load.Check() ?? check();
                Wait(BoostSettleSeconds, token, both);
                Wait(BoostCoreSeconds - BoostSettleSeconds, token, both, r => { if (core < r.Cores.Count) one.Add(r.Cores[core].Mhz); });
            }
            res.OneCoreMhz = one.Value;

            Say(head + "all cores", false);
            Mean mhz = new Mean(), watts = new Mean();
            var loads = new List<BuiltinLoad>();
            try
            {
                foreach (var c in cores)
                    foreach (var t in c.Threads)
                    {
                        var l = new BuiltinLoad(true);
                        loads.Add(l);
                        l.Start(t);
                    }
                Func<string> all = () => loads.Select(l => l.Check()).FirstOrDefault(x => x != null) ?? check();
                Wait(BoostSettleSeconds, token, all);
                long before = loads.Sum(l => l.Rounds);
                var sw = Stopwatch.StartNew();
                Wait(BoostAllSeconds - BoostSettleSeconds, token, all, r =>
                {
                    foreach (var c in r.Cores) mhz.Add(c.Mhz);
                    watts.Add(r.PackageW);
                    if (!double.IsNaN(r.MaxTemp)) res.AllTemp = double.IsNaN(res.AllTemp) ? r.MaxTemp : Math.Max(res.AllTemp, r.MaxTemp);
                    res.FanRpm = Math.Max(res.FanRpm, _e.CpuFanRpm);
                });
                res.Speed = (loads.Sum(l => l.Rounds) - before) / sw.Elapsed.TotalSeconds;
            }
            finally { foreach (var l in loads) l.Dispose(); }
            res.AllMhz = mhz.Value;
            res.AllWatts = watts.Value;
            return res;
        }

        // The average of the readings; a sensor without a value gives NaN or 0, which does not count.
        sealed class Mean
        {
            double _sum; int _n;
            public void Add(double v) { if (v > 0) { _sum += v; _n++; } }
            public double Value { get { return _n == 0 ? double.NaN : _sum / _n; } }
        }

        // Small pieces of work with a pause in between, like a click or an opening page: each one starts from a core at rest, so
        // the time shows how fast the clock comes up.
        sealed class ShortTasks : IDisposable
        {
            readonly Thread _thread;
            readonly object _gate = new object();
            volatile bool _stop;
            double _sum; int _n;

            public ShortTasks(int cpu)
            {
                _thread = new Thread(() =>
                {
                    if (!BuiltinLoad.Pin(cpu)) return;
                    while (!_stop)
                    {
                        Thread.Sleep(100);
                        var sw = Stopwatch.StartNew();
                        BuiltinLoad.SmallTask();
                        double ms = sw.Elapsed.TotalMilliseconds;
                        lock (_gate) { _sum += ms; _n++; }
                    }
                }) { IsBackground = true, Name = "RogControl short tasks" };
                _thread.Start();
            }

            public void Reset() { lock (_gate) { _sum = 0; _n = 0; } }
            public double AverageMs { get { lock (_gate) return _n == 0 ? double.NaN : _sum / _n; } }
            public void Dispose() { _stop = true; _thread.Join(2000); }
        }
    }
}
