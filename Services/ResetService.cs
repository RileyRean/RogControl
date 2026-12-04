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
            if (s.DryRun)
            {
                Log.Info("[DRYRUN] Would hand control back to Windows: boost restored, energy saver off if RogControl turned it on, energy saver threshold 0/20, max CPU state 100%, power mode Balanced, refresh rate maximum, charge limit 100%, NVIDIA GPU on, fans to firmware");
                return "Dry run is ON: nothing was changed. Turn dry run off to do this for real.";
            }
            var lines = new List<string>();
            lines.Add(e.Power.EnergySaverOffIfOurs());
            lines.Add(e.Power.VisualEffectsRestore());
            lines.Add(BoostGuard.RestoreNow());

            bool es = Pc("/setacvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 0");
            es &= Pc("/setdcvalueindex SCHEME_CURRENT SUB_ENERGYSAVER ESBATTTHRESHOLD 20");
            lines.Add("Energy saver (battery 20%, plugged in never): " + Mark(es));

            bool cap = Pc("/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100");
            cap &= Pc("/setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100");
            cap &= Pc("/setactive SCHEME_CURRENT");
            lines.Add("Maximum processor state 100%: " + Mark(cap));

            lines.Add("Windows power mode Balanced: " + Mark(Pc("/overlaysetactive OVERLAY_SCHEME_NONE")));

            try { e.Display.RestoreMax(false); lines.Add("Refresh rate set to the maximum: done"); }
            catch (Exception ex) { lines.Add("Refresh rate: FAILED (" + ex.Message + ")"); }

            try { lines.Add("Charge limit 100%: " + Mark(e.Charge.ForceLimit(100, s, e.Acpi, false))); }
            catch (Exception ex) { lines.Add("Charge limit: FAILED (" + ex.Message + ")"); }

            try { e.Power.RestoreGpu(false, e.Acpi); lines.Add("NVIDIA GPU left on: done"); }
            catch (Exception ex) { lines.Add("NVIDIA GPU: FAILED (" + ex.Message + ")"); }

            try { e.Fans.Restore(e.Acpi, false); lines.Add("Fans returned to firmware control: done"); }
            catch (Exception ex) { lines.Add("Fans: FAILED (" + ex.Message + ")"); }

            if (s.UvAck)
            {
                try { lines.Add("Curve Optimizer back to 0: " + e.Undervolt.Reset(s, false)); }
                catch (Exception ex) { lines.Add("Curve Optimizer: FAILED (" + ex.Message + ")"); }
            }
            TuningGuard.Disarm();

            lines.Add("Not touched: ASUS firmware performance mode, keyboard lighting, VRR flag, power limits already sent (they reset at the next restart).");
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
