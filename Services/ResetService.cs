using System;
using System.Collections.Generic;

namespace RogControl.Services
{
    // 'Hand control back to Windows': undoes what RogControl changed and stops it from changing it again.
    // The caller switches the automation settings off first (see ResetCard), so the engine does not re-apply anything.
    public static class ResetService
    {
        static bool Pc(string args)
        {
            string o;
            int c = Proc.Run("powercfg", args, out o);
            if (c != 0) Log.Warn("powercfg " + args + " failed (" + c + "): " + o);
            return c == 0;
        }

        static string Mark(bool ok) { return ok ? "done" : "FAILED (see the log)"; }

        public static string RestoreWindowsValues(Engine e)
        {
            var s = e.Settings;
            // Every step runs, but one for a part this PC does not have is only reported when it failed.
            var c = SystemCheck.Now;
            bool asus = c.Asus != Support.No, nvidia = c.Nvidia != Support.No;
            bool saver = !EnergySaverRules.CannotWork(PowerNative.EnergySaverWorksOnAc, c.Battery, PcInfo.Desktop);
            // Switched off first so the engine does not set the preference again (the Reset card switches the other automation
            // off). Undoing RogControl's own registry write is allowed in dry run (AI_README rule 3), so the restore runs first.
            if (!s.DryRun && s.GameGpuPreference) { s.GameGpuPreference = false; ConfigService.Save(s); }
            string gpuPref;
            try { gpuPref = GpuPreference.Restore("hand control back to Windows"); }
            catch (Exception ex) { gpuPref = "GPU preferences for games: FAILED (" + ex.Message + ")"; }
            // The same for a raised GPU power limit: deleting its records is always allowed.
            string gpuPower = "";
            // Always called: a raise may be in preparation.
            bool raised = e.GpuPower.Active, gone = e.GpuPower.TakeBackNow(null);
            if (raised || !gone) gpuPower = "Raised NVIDIA GPU power limit taken back: " + Mark(gone);
            if (gpuPower.Length > 0 && TuningGuard.GpuPowerActive) gpuPower += ". The driver keeps it until you restart Windows (Restart, not Shut down)";
            if (s.DryRun)
            {
                Log.Info("[DRYRUN] Would hand control back to Windows: boost restored, " + (saver ? "energy saver off if RogControl turned it on, energy saver threshold 0/20, " : "") + "max CPU state your own or 100%, power mode from before RogControl changed it, refresh rate from before RogControl changed it"
                    + (asus ? ", charge limit 100%" : "") + (nvidia ? ", NVIDIA GPU on" : "") + (asus ? ", fans to firmware" : ""));
                return "Dry run is ON: nothing else was changed. Turn dry run off to do this for real." + Environment.NewLine + gpuPref + (gpuPower.Length > 0 ? Environment.NewLine + gpuPower : "");
            }
            var lines = new List<string>();
            // Every step below must succeed before the crash-guard marker may go.
            bool allOk = true;
            lines.Add(gpuPref);
            allOk &= !gpuPref.Contains("FAILED");
            if (gpuPower.Length > 0) { lines.Add(gpuPower); allOk &= !gpuPower.Contains("FAILED"); }
            string off = e.Power.EnergySaverOffIfOurs();
            if (saver || !off.EndsWith("left as it is", StringComparison.Ordinal)) lines.Add(off);
            lines.Add(e.Power.VisualEffectsRestore());
            lines.Add(BoostGuard.RestoreNow());

            bool es = Pc("/setacvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 0");
            es &= Pc("/setdcvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 20");
            if (saver || !es) lines.Add("Energy saver (battery 20%, plugged in never): " + Mark(es));
            allOk &= es;

            // The user's own values when RogControl changed them; otherwise 100%, in case an old version left a limit behind.
            bool ownCap = WindowsPower.CapKnown, cap;
            if (ownCap) cap = WindowsPower.RestoreCap();
            else
            {
                cap = Pc("/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100");
                cap &= Pc("/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100");
            }
            cap &= Pc("/setactive SCHEME_CURRENT");
            lines.Add((ownCap ? "Your own maximum processor state and energy preference: " : "Maximum processor state 100%: ") + Mark(cap));
            allOk &= cap;

            string mode;
            bool overlay = e.Power.WindowsModeBack(true, false, out mode);
            lines.Add(mode ?? "Windows power mode: already the one from before RogControl changed it");
            allOk &= overlay;

            try { bool hz = e.Display.PutBack(true, "Hand control back to Windows"); allOk &= hz; lines.Add("Refresh rate from before RogControl changed it: " + Mark(hz)); }
            catch (Exception ex) { allOk = false; lines.Add("Refresh rate: FAILED (" + ex.Message + ")"); }

            if (asus)
                try { bool charge = e.Charge.ForceLimit(100, s, e.Acpi, false); allOk &= charge; lines.Add("Charge limit 100%: " + Mark(charge)); }
            catch (Exception ex) { allOk = false; lines.Add("Charge limit: FAILED (" + ex.Message + ")"); }

            try
            {
                bool ours = e.Power.DgpuOff, on = e.Power.RestoreGpu(false, e.Acpi);
                // Also off when somebody else used Eco.
                bool eco = asus && !ours && e.Acpi.IsOpen && e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_ECO) == 1;
                allOk &= on;
                if (nvidia || !on) lines.Add(eco ? "NVIDIA GPU: off (Eco), but not switched off by RogControl; left as it is" : "NVIDIA GPU left on: " + Mark(on));
            }
            catch (Exception ex) { allOk = false; lines.Add("NVIDIA GPU: FAILED (" + ex.Message + ")"); }

            try { bool fans = e.Fans.Restore(e.Acpi, false); allOk &= fans; if (asus || !fans) lines.Add("Fans returned to firmware control: " + Mark(fans)); }
            catch (Exception ex) { allOk = false; lines.Add("Fans: FAILED (" + ex.Message + ")"); }

            // After the fans, whose way back writes a mode too.
            try { bool fw = AsusMode.PutBack(e.Acpi, false, out mode); allOk &= fw; if (mode != null) lines.Add(mode); }
            catch (Exception ex) { allOk = false; lines.Add("ASUS firmware mode: FAILED (" + ex.Message + ")"); }

            if (e.Maker.Laptop != null)
            {
                try
                {
                    bool own = e.Maker.Undo() & e.Maker.NoBatteryLimit();
                    allOk &= own;
                    lines.Add("Laptop's own power mode, fans and battery limit put back: " + Mark(own));
                }
                catch (Exception ex) { allOk = false; lines.Add("Laptop's own power mode and fans: FAILED (" + ex.Message + ")"); }
            }

            bool plan = WindowsPower.RestoreAll();
            GameCcd.Release();
            lines.Add(PcInfo.Words("Sleep, lid and processor settings of the power plan: ", "Sleep and processor settings of the power plan: ") + Mark(plan));
            allOk &= plan;

            // Also when the risk box was unticked after values were sent: setting RogControl's own values back to 0 is always allowed.
            if (s.UvAck || TuningGuard.CurveActive)
            {
                try { lines.Add((IntelCpu.IsIntel() ? "Undervolt taken back: " : "Curve Optimizer back to 0: ") + e.Undervolt.Reset(s, false)); }
                catch (Exception ex) { allOk = false; lines.Add("Curve Optimizer: FAILED (" + ex.Message + ")"); }
                // Reset reports refusals and SMU errors as text: the crash guard's record of active values tells whether 0 arrived.
                if (TuningGuard.CurveActive) allOk = false;
            }
            if (TuningGuard.GpuCurveActive)
            {
                bool gpu = e.GpuCurve.TakeBackNow();
                lines.Add("NVIDIA GPU undervolt curve back to stock: " + Mark(gpu));
                allOk &= gpu;
            }
            // The crash-guard marker goes only when every step above worked and nothing RogControl sent is still active
            // (power limits stay until the next restart, so after limits were sent it stays until then).
            if (allOk && TuningGuard.DisarmIfIdle()) lines.Add("Crash guard marker: removed (nothing RogControl sent is active any more).");
            else lines.Add("Crash guard marker: kept, because " + (!allOk ? "not every step above worked" : "power limits sent since this Windows start stay active until the next restart") + ".");

            lines.Add(ResetRules.NotTouched(c.Asus, c.IgpuMemory, c.CpuLimits) + " " + ResetRules.StillWorking(c.Asus, c.Nvidia));
            string text = string.Join(Environment.NewLine, lines);
            Log.Info("Hand control back to Windows:" + Environment.NewLine + text);
            return text;
        }

        // Windows' own reset of all power plans. Custom plans are lost.
        public static string FactoryPowerPlans()
        {
            bool ok = Pc("/restoredefaultschemes");
            string r = "Windows power plans reset to factory defaults: " + Mark(ok);
            Log.Info(r);
            return r;
        }
    }
}
