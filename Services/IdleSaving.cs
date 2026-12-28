using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace RogControl.Services
{
    // History, Power saved: measures Turbo, Balanced and Silent while the PC does nothing, and adds up what Silent saves in
    // light use afterwards. It sends nothing of its own: it picks the modes like the buttons on Home, with the user's settings
    // for each, and goes back to the mode from before. Everything here runs on the UI thread, in the Engine's tick.
    public static class IdleSaving
    {
        public sealed class Kept
        {
            public IdleComparison Last { get; set; }
            public IdleTotal Total { get; set; }
        }

        const uint DisplayRequired = 0x00000002;
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        static Kept _f = new Kept();
        static IdleRun _run;
        static UserMode _before;
        static bool _onBattery, _unsaved;
        static DateTime _lastTick = DateTime.MinValue, _savedAt = DateTime.UtcNow;

        // Why the last comparison ended early, an English text for Loc ("" = it did not).
        public static string Problem = "";
        public static bool Active { get { return _run != null; } }
        public static IdleRun Run { get { return _run; } }
        public static IdleComparison Last { get { return IdleRules.Complete(_f.Last) ? _f.Last : null; } }
        public static IdleTotal Total { get { return _f.Total; } }

        static string FilePath { get { return Path.Combine(Log.Dir, "power-saved.json"); } }

        public static void Init()
        {
            try { if (File.Exists(FilePath)) _f = JsonSerializer.Deserialize<Kept>(File.ReadAllText(FilePath), Json) ?? new Kept(); }
            catch (Exception ex) { Log.Warn("Power saved: the results could not be read: " + ex.Message); _f = new Kept(); }
        }

        static void Save()
        {
            _unsaved = false;
            _savedAt = DateTime.UtcNow;
            try { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_f, Json)); }
            catch (Exception ex) { Log.Warn("Power saved: not written to the disk: " + ex.Message); }
        }

        public static void Shutdown() { if (_unsaved) Save(); }

        static bool OnBattery(Engine e) { return e.Battery.Present && !e.Battery.OnAc; }

        // What keeps a comparison from starting or going on, or null.
        public static string Blocked(Engine e)
        {
            if (e.Settings.DryRun) return "Dry run is on, so the power modes change nothing. Turn dry run off first.";
            if (CoreTuner.Active || GpuTest.Active) return "Another test is running. Stop it first.";
            if (e.Game != null) return "A game is running. Close it first.";
            if (e.Heavy != null) return "Heavy work is running. Wait until it has finished.";
            if (e.Installing != null) return "An installation or update is running. Wait until it has finished.";
            if (e.Cpu == null || double.IsNaN(e.Cpu.PackageW)) return "The processor does not report its power, so there is nothing to compare.";
            return null;
        }

        public static void Start(Engine e)
        {
            if (Active) return;
            Problem = Blocked(e) ?? "";
            if (Problem.Length > 0) return;
            var s = e.Settings;
            // Energy saver comes on some minutes after Turbo; with a long delay the comparison goes on without it.
            _run = new IdleRun(DateTime.UtcNow, s.PollSeconds, s.UseEnergySaver ? Math.Min(10, s.EnergySaverDelayMinutes) * 60 + 30 : 30);
            _before = e.Mode;
            _onBattery = OnBattery(e);
            // The PC stays awake and the screen on, or the modes would not be measured alike.
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED | DisplayRequired);
            Log.Info("Power saved: comparison started, " + (_onBattery ? "on battery" : "plugged in"));
            e.Mode = ModeOf(_run.Mode);
        }

        public static void Stop(Engine e) { if (Active) End(e, "Stopped."); }

        static void End(Engine e, string problem)
        {
            var asked = _run.Mode == null ? UserMode.ForceSaver : ModeOf(_run.Mode);
            _run = null;
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            // A mode the user picked meanwhile stays.
            if (e.Mode == asked) e.Mode = _before;
            Problem = problem ?? "";
            Log.Info("Power saved: comparison " + (problem == null ? "finished" : "ended early: " + problem) + " Mode: " + e.Mode);
        }

        static UserMode ModeOf(string mode) { return mode == IdleRules.Turbo ? UserMode.ForcePerformance : mode == IdleRules.Balanced ? UserMode.ForceBalanced : UserMode.ForceSaver; }
        static PState StateOf(string mode) { return mode == IdleRules.Turbo ? PState.Performance : mode == IdleRules.Balanced ? PState.Balanced : PState.Saver; }

        static IdleReading Read(Engine e)
        {
            bool off = e.Power.DgpuOff;
            // Other graphics are often part of the processor and counted in its power.
            bool gpu = !off && e.GpuOk && GpuAdapters.Now.Nvidia == Support.Yes;
            return new IdleReading
            {
                CpuW = e.Cpu.PackageW > 0 ? e.Cpu.PackageW : double.NaN, CpuTemp = e.CpuTemp, CpuLoad = e.Cpu.TotalLoad, CpuFan = e.CpuFanRpm >= 0 ? e.CpuFanRpm : double.NaN,
                GpuOff = off, GpuW = off ? 0 : gpu ? e.GpuPowerW : double.NaN, GpuLoad = off ? 0 : e.GpuOk ? e.GpuUtil : double.NaN,
                EnergySaver = e.EnergySaverOn == true, OnBattery = OnBattery(e)
            };
        }

        // What follows a mode has happened: energy saver as the settings want it, the NVIDIA GPU off in Silent if it can be.
        static bool Settled(Engine e, string mode)
        {
            var s = e.Settings;
            bool cannot = EnergySaverRules.CannotWork(PowerNative.EnergySaverWorksOnAc, SystemCheck.Now.Battery, PcInfo.Desktop);
            if (s.UseEnergySaver && !cannot && (e.EnergySaverOn == true) != (mode == IdleRules.Silent || mode == IdleRules.Balanced && !s.EnergySaverOnlyInSilent)) return false;
            return mode != IdleRules.Silent || !s.EcoInSaver || e.Power.DgpuOff || e.Power.EcoBlocked != null;
        }

        // Once per poll, after everything was read.
        public static async Task Tick(Engine e)
        {
            var now = DateTime.UtcNow;
            double seconds = _lastTick == DateTime.MinValue ? 0 : (now - _lastTick).TotalSeconds;
            _lastTick = now;
            var r = Read(e);
            if (Active) { await Go(e, r); return; }
            if (_f.Total == null || e.Settings.DryRun || e.Power.Current != PState.Saver || e.Game != null || e.Heavy != null || e.Installing != null) return;
            if (IdleRules.Add(_f.Total, _f.Last, r, seconds, 3 * e.Settings.PollSeconds + 15)) _unsaved = true;
            if (_unsaved && (now - _savedAt).TotalMinutes >= 5) Save();
        }

        static async Task Go(Engine e, IdleReading r)
        {
            var run = _run;
            if (_onBattery) r.WholeW = await Task.Run(() => BatteryService.DischargeWatts());
            // Stopped while the battery was read.
            if (_run != run) return;
            string stop = Blocked(e) ?? (e.Mode != ModeOf(run.Mode) ? "You picked another power mode." : r.OnBattery != _onBattery ? "The charger was plugged in or unplugged." : null);
            string mode = run.Mode;
            stop = stop ?? run.Next(r, e.Power.Current == StateOf(mode), Settled(e, mode), DateTime.UtcNow);
            if (stop != null) { End(e, stop); return; }
            if (run.Mode == mode) return;
            var m = run.Results[run.Results.Count - 1];
            Log.Info("Power saved: " + mode + ": CPU " + m.CpuW.ToString("0.0") + " W, GPU " + (m.GpuOff ? "off" : m.GpuW.ToString("0.0") + " W") + ", whole laptop " + m.WholeW.ToString("0.0") + " W" + (m.EnergySaver ? ", energy saver on" : ""));
            if (!run.Done) { e.Mode = ModeOf(run.Mode); return; }
            _f.Last = new IdleComparison { At = DateTime.Now, OnBattery = _onBattery, Modes = run.Results };
            if (_f.Total == null) _f.Total = new IdleTotal { Since = DateTime.Now };
            End(e, null);
            Save();
        }
    }
}
