using System;
using System.Linq;

namespace RogControl.Services
{
    // Writes to the log when the processor stays below 1.5 GHz during a game or other work, with everything that could limit it.
    // Only reads.
    public static class SlowClock
    {
        static readonly SlowClockRules Rules = new SlowClockRules();

        // Engine tick, on a pool thread.
        public static void Tick(Engine e, bool working)
        {
            double fastest = e.Cpu.Cores.Select(c => c.Mhz).Where(m => !double.IsNaN(m)).DefaultIfEmpty(double.NaN).Max();
            var change = Rules.Next(fastest, working, DateTime.UtcNow);
            if (change == SlowClockRules.Change.Started) Log.Warn(Describe(e, fastest));
            else if (change == SlowClockRules.Change.Ended)
                Log.Info("Processor clock no longer low (" + (working ? "fastest core " + fastest.ToString("0") + " MHz" : "the game or work ended") + ", after " + (DateTime.UtcNow - Rules.Since).TotalSeconds.ToString("0") + " s)");
        }

        static string Describe(Engine e, double fastest)
        {
            var mhz = WindowsPower.Read(WindowsPower.MaxClock[0]);
            var percent = PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PROCTHROTTLEMAX");
            var boost = PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PERFBOOSTMODE");
            bool battery = e.Battery.Present && !e.Battery.OnAc;
            int half = battery ? 1 : 0;
            var f = new SlowClockFacts
            {
                EnergySaver = PowerNative.EnergySaverOn(), OnBattery = battery, Temp = e.CpuTemp,
                MaxMhz = mhz == null ? 0 : mhz[half], MaxPercent = percent == null ? 100 : percent[half]
            };
            // The core tests own the SMU.
            var pm = !CoreTuner.Active && RyzenSmu.Shared.CanLimits ? RyzenSmu.Shared.ReadPmLimits() : null;
            Func<double, string> n = v => double.IsNaN(v) ? "n/a" : v.ToString("0");
            return "Processor clock is low: fastest core " + n(fastest) + " MHz at " + n(e.Cpu.TotalLoad) + "% load. Likely: " + SlowClockRules.Cause(f)
                + ". Mode " + PowerManager.Label(e.Power.Current) + " (" + e.Power.Reason + "), game " + (e.Game ?? "none detected")
                + ", charger: " + e.ChargerNow.Text
                + ", energy saver " + (f.EnergySaver == null ? "n/a" : f.EnergySaver.Value ? "on" : "off") + " (RogControl: " + e.Power.EnergySaverStatus + ")"
                + ", Windows power mode " + (PowerNative.PowerModeName() ?? "n/a")
                + ", plan (plugged in/battery): clock limit " + DiagnosticsService.Fmt(mhz) + " MHz, max CPU " + DiagnosticsService.Fmt(percent) + ", boost " + DiagnosticsService.Fmt(boost)
                + ", ASUS mode " + (e.Acpi.IsOpen ? e.Acpi.GetMode().ToString() : "n/a")
                + ", CPU " + n(e.CpuTemp) + " C, " + n(e.Cpu.PackageW) + " W"
                + (pm == null ? "" : ", processor limits " + n(pm.Stapm) + "/" + n(pm.Slow) + "/" + n(pm.Fast) + " W, " + n(pm.Tctl) + " C")
                + ", GPU " + (e.GpuOk ? e.GpuUtil + "%, " + n(e.GpuPowerW) + " W" : "n/a");
        }
    }
}
