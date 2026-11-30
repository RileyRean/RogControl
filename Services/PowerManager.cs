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
        bool _pending;
        PState _pendingState;
        DateTime _since;
        public string Reason = "";

        public bool Decide(AppSettings s, UserMode mode, bool onAc, bool battPresent, int gpuUtil, string game, out PState target)
        {
            PState want;
            string why;
            double delayMin = 0;
            if (mode == UserMode.ForcePerformance) { want = PState.Performance; why = "manual: performance"; }
            else if (mode == UserMode.ForceSaver) { want = PState.Saver; why = "manual: saver"; }
            else if (s.SaverOnBattery && battPresent && !onAc) { want = PState.Saver; why = "running on battery"; }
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

        public void Apply(PState st, AppSettings s, bool dry, bool recheck = false)
        {
            int boost = st == PState.Saver ? s.SaverBoostMode : s.PerformanceBoostMode;
            string overlay = st == PState.Saver ? s.SaverOverlay : s.PerformanceOverlay;
            int es = st == PState.Saver ? 100 : 0;
            AppliedAt = DateTime.Now;
            if (dry)
            {
                if (!recheck) Log.Info("[DRYRUN] Would switch to " + st + " (boost mode " + boost + (s.UseOverlay ? ", overlay " + overlay : "") + (s.UseEnergySaver ? ", energy saver " + (es == 100 ? "on" : "off") : "") + ") - " + Reason);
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
            if (s.UseEnergySaver)
            {
                Run("powercfg", "/setacvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD " + es);
                Run("powercfg", "/setdcvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD " + es);
            }
            Run("powercfg", "/setactive SCHEME_CURRENT");
            Log.Info((recheck ? "Re-checked and re-applied " : "Switched to ") + st + " (boost mode " + boost + (s.UseEnergySaver ? ", energy saver " + (es == 100 ? "on" : "off") : "") + ") - " + Reason);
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
