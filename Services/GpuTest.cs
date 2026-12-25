using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RogControl.Services
{
    // Tuning, NVIDIA GPU: runs the checked load (Services/GpuLoad.cs) and watches the GPU meanwhile. Writes nothing to the hardware,
    // so it also runs in dry run. On a wrong result or a stopped driver the curve and raised offsets are switched off through
    // GpuDriverWatch. The result is saved before the test starts: after a PC crash the list then says what was running.
    public static class GpuTest
    {
        static readonly object Gate = new object();
        static Engine _e;
        static volatile bool _stop, _active;
        static volatile string _why = "";
        static List<GpuTestResult> _results = new List<GpuTestResult>();

        public static bool Active { get { return _active; } }
        public static int Seconds { get; private set; }
        public static int Length { get; private set; }
        public static bool Beside { get; private set; }
        // Why the last test could not run or go on, in the window's language ("" = no problem).
        public static string Problem { get { return _why; } }
        public static List<GpuTestResult> Results { get { lock (Gate) return _results.ToList(); } }

        static string FilePath { get { return Path.Combine(Log.Dir, "gpu-tests.json"); } }

        public static void Init(Engine e)
        {
            _e = e;
            try { if (File.Exists(FilePath)) lock (Gate) _results = GpuTestRules.Clean(JsonSerializer.Deserialize<List<GpuTestResult>>(File.ReadAllText(FilePath))); }
            catch (Exception ex) { Log.Warn("GPU test results not read: " + ex.Message); }
            e.Resumed += () => { if (_active) Stop(); };
        }

        static void Save()
        {
            try { lock (Gate) ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_results)); }
            catch (Exception ex) { Log.Warn("GPU test results not saved: " + ex.Message); }
        }

        // The firmware is asked too: DgpuOff follows only after the switch, when the test has already lost the GPU.
        static bool GpuOff() { return _e.Power.DgpuOff || (_e.Acpi.IsOpen && _e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1); }

        static bool OnBattery() { return _e.Battery.Present && !_e.Battery.OnAc; }

        // Null = a test can start.
        public static string CannotStart()
        {
            if (_e == null || _active) return Loc.T("A GPU test is already running.");
            if (CoreTuner.Active) return Loc.T("A processor test is running. Stop it first.");
            if (GpuOff()) return Loc.T("The GPU is off (Eco).");
            if (OnBattery()) return Loc.T("Plug in the charger first: on battery the GPU does not reach its clocks.");
            return null;
        }

        // Returns why not, or null once it runs.
        public static string Start(int minutes, bool beside)
        {
            string no = CannotStart();
            if (no != null) return no;
            _stop = false; _why = "";
            Beside = beside;
            Seconds = 0;
            Length = 60 * (beside ? GpuTestRules.BesideMinutes : Math.Max(1, Math.Min(60, minutes)));
            _active = true;
            var r = new GpuTestResult { AtUtc = DateTime.UtcNow, Outcome = GpuTestRules.Running, Tuning = TuningGuard.GpuTuning, Beside = beside };
            lock (Gate) { _results.Insert(0, r); if (_results.Count > GpuTestRules.Keep) _results.RemoveRange(GpuTestRules.Keep, _results.Count - GpuTestRules.Keep); }
            Save();
            Log.Info("GPU test started" + (beside ? " beside another program" : ", " + minutes + " min") + ", tuning: " + (r.Tuning.Length > 0 ? r.Tuning : "stock"));
            new Thread(() => Work(r)) { IsBackground = true, Name = "GPU test" }.Start();
            return null;
        }

        public static void Stop() { _stop = true; }

        // Before RogControl ends: the result must not look like a crash.
        public static void Shutdown()
        {
            Stop();
            for (int i = 0; i < 50 && _active; i++) Thread.Sleep(50);
        }

        static void Work(GpuTestResult r)
        {
            string outcome = GpuTestRules.Failed;
            try
            {
                Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED);
                outcome = Watch(r);
            }
            catch (Exception ex) { _why = ex.Message; Log.Error("GPU test: " + ex); }
            finally
            {
                Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
                lock (Gate)
                {
                    r.Outcome = outcome;
                    // Nothing was tested.
                    if (outcome == GpuTestRules.Failed) _results.Remove(r);
                }
                Save();
                if (GpuTestRules.Unstable(outcome) && r.Tuning.Length > 0) GpuDriverWatch.TestFailed();
                Log.Info("GPU test: " + outcome + " after " + r.Seconds + " s, " + r.Checks + " checks, " + r.MinMv + " to " + r.MaxMv + " mV, up to " + r.MaxMhz + " MHz, flat out " + r.FullMhz + " MHz at " + r.FullMv + " mV, " + r.FullWatts + " W" + (_why.Length > 0 ? "; " + _why : ""));
                _active = false;
            }
        }

        static string Watch(GpuTestResult r)
        {
            string line = null, error = null;
            long checks = 0;
            bool ready = false, wrong = false;
            var heard = Stopwatch.StartNew();
            var info = new ProcessStartInfo(Environment.ProcessPath, GpuLoad.Argument)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = new UTF8Encoding(false)
            };
            using (var p = new Process { StartInfo = info })
            {
                p.OutputDataReceived += (s, a) =>
                {
                    if (a.Data == null) return;
                    lock (info)
                    {
                        line = a.Data;
                        long n;
                        if (line == "ok") ready = true;
                        else if (GpuTestRules.Checks(line, "at", out n)) checks = n;
                        else if (GpuTestRules.Checks(line, "wrong", out n)) { checks = n; wrong = true; }
                        else if (line.StartsWith("error ", StringComparison.Ordinal)) error = line.Substring(6);
                        heard.Restart();
                    }
                };
                p.Start();
                p.BeginOutputReadLine();
                var seen = new List<int[]>();
                try
                {
                    var time = new Stopwatch();
                    double share = 0;
                    while (true)
                    {
                        // Ended by itself: the last lines have been read after WaitForExit.
                        bool ended = p.WaitForExit(1000);
                        if (ended) p.WaitForExit();
                        lock (info)
                        {
                            r.Checks = checks;
                            if (wrong) return GpuTestRules.Wrong;
                            bool silent = heard.Elapsed > TimeSpan.FromSeconds(ready ? 15 : 60);
                            if (error != null || ended || silent)
                            {
                                error = error ?? (ended ? "the test program ended" : "the GPU does not answer");
                                if (_stop) return GpuTestRules.Stopped;
                                _why = error;
                                // Before the first result it is no verdict about the voltage.
                                return !ready || GpuOff() ? GpuTestRules.Failed : GpuTestRules.DriverStopped;
                            }
                        }
                        if (_stop) return GpuTestRules.Stopped;
                        if (!ready) continue;
                        if (!time.IsRunning) time.Start();
                        int second = (int)time.Elapsed.TotalSeconds;
                        r.Seconds = Seconds = second;
                        if (second >= Length) return GpuTestRules.Passed;
                        if (TuningGuard.GpuTuning != r.Tuning) return GpuTestRules.Changed;
                        if (OnBattery()) return GpuTestRules.Battery;
                        if (_e.GpuTemp >= GpuTestRules.MaxTemp) return GpuTestRules.Hot;
                        double now = Beside ? GpuTestRules.BesideShare : GpuTestRules.Share(second);
                        if (now != share) { p.StandardInput.WriteLine("share " + now.ToString(CultureInfo.InvariantCulture)); p.StandardInput.Flush(); share = now; }
                        Look(r, second, seen);
                    }
                }
                catch (IOException) { _why = "the test program ended"; return ready && !GpuOff() ? GpuTestRules.DriverStopped : GpuTestRules.Failed; }
                finally
                {
                    try { p.StandardInput.Close(); } catch (IOException) { }
                    try { if (!p.WaitForExit(4000)) p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                }
            }
        }

        static void Look(GpuTestResult r, int second, List<int[]> seen)
        {
            int mv, mhz;
            NvidiaCurve.Now(out mv, out mhz);
            if (mv <= 0 || mhz <= 0 || second < 3) return;
            r.MinMv = r.MinMv == 0 ? mv : Math.Min(r.MinMv, mv);
            r.MaxMv = Math.Max(r.MaxMv, mv);
            r.MaxMhz = Math.Max(r.MaxMhz, mhz);
            if (Beside || !GpuTestRules.Settled(second)) return;
            seen.Add(new[] { mhz, mv, double.IsNaN(_e.GpuPowerW) ? 0 : (int)_e.GpuPowerW, double.IsNaN(_e.GpuTemp) ? 0 : (int)_e.GpuTemp });
            r.FullMhz = (int)seen.Average(x => x[0]);
            r.FullMv = (int)seen.Average(x => x[1]);
            r.FullWatts = (int)seen.Average(x => x[2]);
            r.FullTemp = (int)seen.Average(x => x[3]);
        }
    }
}
