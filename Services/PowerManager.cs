using System;
using RogControl.Models;

namespace RogControl.Services
{
    public enum UserMode { Auto, ForcePerformance, ForceSaver }
    public enum PState { Unknown, Saver, Performance }

    public class PowerManager
    {
        public PState Current = PState.Unknown;
        public DateTime AppliedAt = DateTime.MinValue;
        public bool DgpuOff;
        public bool GameRunning;
        bool _pending;
        PState _pendingState;
        DateTime _since;
        public string Reason = "";

        public bool Decide(AppSettings s, UserMode mode, bool onAc, bool battPresent, int gpuUtil, string game, string lowCharger, out PState target)
        {
            PState want;
            string why;
            double delayMin = 0;
            if (mode == UserMode.ForcePerformance) { want = PState.Performance; why = "manual: performance"; }
            else if (mode == UserMode.ForceSaver) { want = PState.Saver; why = "manual: saver"; }
            else if (s.SaverOnBattery && battPresent && !onAc) { want = PState.Saver; why = "running on battery"; }
            else if (lowCharger != null) { want = PState.Saver; why = "low-wattage charger: " + lowCharger; }
            else
            {
                int thr = s.GpuThresholdPercent;
                if (Current == PState.Performance) thr = Math.Max(1, thr - 10);
                bool gpuBusy = s.UseGpuThreshold && gpuUtil > thr;
                bool busy = game != null || gpuBusy;
                want = busy ? PState.Performance : PState.Saver;
                if (game != null) why = "game running: " + game;
                else if (gpuBusy) why = "GPU " + gpuUtil + "% > " + thr + "%";
                else why = "GPU " + gpuUtil + "% and no game";
                delayMin = want == PState.Saver ? s.EnterSaverAfterMinutes : s.EnterPerformanceAfterMinutes;
            }
            target = want;
            Reason = why;
            if (Current == PState.Unknown) return true;
            if (want == Current) { _pending = false; return false; }
            if (!_pending || _pendingState != want) { _pending = true; _pendingState = want; _since = DateTime.UtcNow; }
            double elapsed = (DateTime.UtcNow - _since).TotalMinutes;
            if (elapsed >= delayMin) return true;
            Reason = why + " - switching to " + want + " in " + (delayMin - elapsed).ToString("0.0") + " min";
            return false;
        }

        public void Commit(PState st) { Current = st; _pending = false; }

        public bool RecheckDue(AppSettings s)
        {
            return s.EnforceMinutes > 0 && Current != PState.Unknown && (DateTime.Now - AppliedAt).TotalMinutes >= s.EnforceMinutes;
        }

        void ApplyGpu(PState st, AppSettings s, bool dry, AsusAcpi acpi, bool recheck)
        {
            bool want = s.EcoInSaver && st == PState.Saver;
            if (!s.EcoInSaver && !DgpuOff) return;
            if (want == DgpuOff && !recheck) return;
            if (dry)
            {
                if (!recheck) Log.Info("[DRYRUN] Would switch the NVIDIA GPU " + (want ? "OFF (Eco mode, AMD graphics only)" : "ON (Standard mode)"));
                return;
            }
            if (acpi == null || !acpi.TryOpen()) return;
            bool curOn = acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1;
            if (curOn == want) { DgpuOff = want; return; }
            int r = acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, want ? 1 : 0);
            if (r == 1)
            {
                DgpuOff = want;
                Log.Info("NVIDIA GPU " + (want ? "switched OFF (Eco mode, AMD graphics only)" : "switched ON (Standard mode)"));
            }
            else Log.Warn("BIOS did not accept GPU " + (want ? "Eco" : "Standard") + " mode (result " + r + "). Close apps that use the NVIDIA GPU; will retry at the next re-check.");
        }

        public void Apply(PState st, AppSettings s, bool dry, AsusAcpi acpi, bool recheck = false)
        {
            int boost = st == PState.Saver ? s.SaverBoostMode : s.PerformanceBoostMode;
            string overlay = st == PState.Saver ? s.SaverOverlay : s.PerformanceOverlay;
            int es = st == PState.Saver ? 100 : 0;
            int maxCpu = st == PState.Saver ? s.SaverMaxCpuPercent : s.PerformanceMaxCpuPercent;
            int epp = st == PState.Saver ? s.SaverEpp : s.PerformanceEpp;
            maxCpu = Math.Max(5, Math.Min(100, maxCpu));
            epp = Math.Max(0, Math.Min(100, epp));
            bool guard = st == PState.Saver && s.NoCapInGame && GameRunning;
            if (guard)
            {
                boost = s.PerformanceBoostMode;
                maxCpu = Math.Max(5, Math.Min(100, s.PerformanceMaxCpuPercent));
                epp = Math.Max(0, Math.Min(100, s.PerformanceEpp));
            }
            AppliedAt = DateTime.Now;
            string capText = (s.SaverCpuCap ? ", max CPU state " + maxCpu + "%, efficiency preference " + epp : "") + (guard ? " [game guard: CPU limits not applied]" : "");
            if (dry)
            {
                if (!recheck) Log.Info("[DRYRUN] Would switch to " + st + " (boost mode " + boost + capText + (s.UseOverlay ? ", overlay " + overlay : "") + (s.UseEnergySaver ? ", energy saver " + (es == 100 ? "on" : "off") : "") + ") - " + Reason);
                ApplyGpu(st, s, dry, acpi, recheck);
                return;
            }
            string o;
            if (s.UseOverlay)
            {
                int c = Proc.Run("powercfg", "/overlaysetactive " + overlay, out o);
                if (c != 0) Log.Warn("powercfg overlay failed (" + c + "): " + o);
            }
            Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE " + boost);
            Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE " + boost);
            if (s.SaverCpuCap) SetCpuCap(maxCpu, epp);
            if (s.UseEnergySaver)
            {
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD " + es);
                Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD " + es);
            }
            Run("powercfg", "/setactive SCHEME_CURRENT");
            Log.Info((recheck ? "Re-checked and re-applied " : "Switched to ") + st + " (boost mode " + boost + capText + (s.UseEnergySaver ? ", energy saver " + (es == 100 ? "on" : "off") : "") + ") - " + Reason);
            Verify(s, boost, maxCpu, es, recheck);
            ApplyGpu(st, s, dry, acpi, recheck);
        }

        // Reads the values back from Windows so a setting that did not stick (or was changed by another program) shows up in the log.
        void Verify(AppSettings s, int boost, int maxCpu, int es, bool recheck)
        {
            try
            {
                var b = DiagnosticsService.ReadIndexes("SUB_PROCESSOR", "PERFBOOSTMODE");
                var m = DiagnosticsService.ReadIndexes("SUB_PROCESSOR", "PROCTHROTTLEMAX");
                var p = DiagnosticsService.ReadIndexes("SUB_PROCESSOR", "PERFEPP");
                var e = DiagnosticsService.ReadIndexes("SUB_ENERGYSAVER", "ESBATTTHRESHOLD");
                string text = "Readback (plugged in/battery): boost " + DiagnosticsService.Fmt(b) + ", max CPU state " + DiagnosticsService.Fmt(m) + ", energy preference " + DiagnosticsService.Fmt(p) + ", energy saver threshold " + DiagnosticsService.Fmt(e);
                if (recheck) Log.Debug(text); else Log.Info(text);
                if (b != null && (b[0] != boost || b[1] != boost))
                    Log.Warn("Boost mode readback " + DiagnosticsService.Fmt(b) + " differs from the requested " + boost + " - another program may be changing the power plan.");
                if (s.SaverCpuCap && m != null && (m[0] != maxCpu || m[1] != maxCpu))
                    Log.Warn("Max CPU state readback " + DiagnosticsService.Fmt(m) + " differs from the requested " + maxCpu + " - another program may be changing the power plan.");
                if (s.UseEnergySaver && e != null && (e[0] != es || e[1] != es))
                    Log.Warn("Energy saver threshold readback " + DiagnosticsService.Fmt(e) + " differs from the requested " + es + " - Windows or another program did not accept it.");
                if (s.UseEnergySaver && e == null)
                    Log.Debug("Energy saver threshold could not be read back (setting not exposed by this Windows build?).");
            }
            catch (Exception ex) { Log.Warn("Readback failed: " + ex.Message); }
        }

        static void SetCpuCap(int maxCpu, int epp)
        {
            Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX " + maxCpu);
            Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX " + maxCpu);
            Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFEPP " + epp);
            Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFEPP " + epp);
        }

        public void RestoreCpu(AppSettings s, bool dry)
        {
            if (dry || !s.SaverCpuCap || Current == PState.Unknown) return;
            SetCpuCap(Math.Max(5, Math.Min(100, s.PerformanceMaxCpuPercent)), Math.Max(0, Math.Min(100, s.PerformanceEpp)));
            Run("powercfg", "/setactive SCHEME_CURRENT");
            Log.Info("CPU maximum state and efficiency preference restored to the performance values");
        }

        public void RestoreGpu(bool dry, AsusAcpi acpi)
        {
            if (dry || !DgpuOff || acpi == null || !acpi.TryOpen()) return;
            int r = acpi.DeviceSet(AsusAcpi.DEV_GPU_ECO, 0);
            Log.Info("NVIDIA GPU switched back on at exit (result " + r + ")");
            DgpuOff = false;
        }

        public void RestoreEnergySaver(AppSettings s, bool dry)
        {
            if (dry || !s.UseEnergySaver || Current == PState.Unknown) return;
            Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 0");
            Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 20");
            Run("powercfg", "/setactive SCHEME_CURRENT");
            Log.Info("Energy saver restored to Windows defaults (battery 20%, plugged in never)");
        }

        static void Run(string exe, string args)
        {
            string o;
            int c = Proc.Run(exe, args, out o);
            if (c != 0) Log.Warn(exe + " " + args + " failed (" + c + "): " + o);
        }
    }
}
