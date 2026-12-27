using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using StandbyCore;

namespace RogControl.Services
{
    public static class DiagnosticsService
    {
        static readonly string[] Hints = { "armoury", "asus", "ghelper", "nahimic", "myasus", "rogliveservice" };

        // Whether Windows energy saver is on right now (see PowerNative).
        public static bool? EnergySaverOn() { return PowerNative.EnergySaverOn(); }

        // Returns {AC, DC} index values of a power setting in the active plan, or null.
        public static int[] ReadIndexes(string subgroup, string setting) { return PowerNative.Read("SCHEME_CURRENT", subgroup, setting); }

        public static string Fmt(int[] v) { return v == null ? "n/a" : v[0] + "/" + v[1]; }

        // The own control app of this laptop's maker (MakerApps), or null. Never on a desktop or an ASUS laptop.
        public static string MakerApp(string process) { return PcInfo.Desktop ? null : MakerApps.Find(PcInfo.Maker, process); }

        static bool MatchesHint(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            return Hints.Any(h => n.Contains(h));
        }

        public static string BuildReport(Engine e)
        {
            var s = e.Settings;
            // Only then can ASUS software be the reason for something here.
            bool asus = SystemCheck.Now.Asus != Support.No;
            var sb = new StringBuilder();
            var findings = new List<string>();
            sb.AppendLine("=== RogControl diagnostics " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===");
            sb.AppendLine("Dry run: " + (s.DryRun ? "ON (nothing is written)" : "off"));
            sb.AppendLine("Version " + UpdateService.Current + " on .NET " + Environment.Version + ", " + (Environment.Is64BitProcess ? "64-bit" : "32-bit"));
            sb.AppendLine("Hardware check: " + SystemCheck.Now.Summary());
            sb.AppendLine(CrashReport.Summary(14));
            sb.AppendLine("Power mode: " + e.Mode + ", state: " + e.Power.Current + ", reason: " + e.Power.Reason);
            sb.AppendLine("Game: " + (e.Game ?? "none") + ", heavy work: " + (e.Heavy ?? "none") + ", installing: " + (e.Installing ?? "none") + ", charger: " + e.ChargerNow.Text);
            sb.AppendLine("Energy saver automation: " + (s.UseEnergySaver ? e.Power.EnergySaverStatus + (e.Busy != null ? " - held off by " + e.Busy : "") : "off")
                + "; smoothed load CPU " + (double.IsNaN(e.Power.CpuAverage) ? "n/a" : e.Power.CpuAverage.ToString("0") + "%") + ", GPU " + (double.IsNaN(e.Power.GpuAverage) ? "n/a" : e.Power.GpuAverage.ToString("0") + "%"));
            var pl = PowerLimitStore.Data;
            sb.AppendLine("Power limits: " + "processor " + (pl.On(false) ? "on" : "off") + ", GPU " + (pl.On(true) ? "on" : "off") + (pl.ShowSmu ? ", SMU limits shown" : "") + "; ticked: "
                + (pl.Entries.Any(x => x.Value != null && x.Value.Use) ? string.Join(", ", pl.Entries.Where(x => x.Value != null && x.Value.Use).Select(x => x.Key + "=" + x.Value.Value)) : "none"));
            sb.AppendLine("Highest CPU clock (Silent/Balanced/Turbo, 0 = unchanged): " + s.SaverMaxMhz + "/" + s.BalancedMaxMhz + "/" + s.PerformanceMaxMhz + " MHz, cores awake at least "
                + s.SaverMinCores + "/" + s.BalancedMinCores + "/" + s.PerformanceMinCores + "%, used at most " + s.SaverMaxCores + "/" + s.BalancedMaxCores + "/" + s.PerformanceMaxCores + "%");
            sb.AppendLine("Games on one CCD: " + (s.GameCcd == 0 ? "off" : "CCD " + (s.GameCcd - 1) + ". " + GameCcd.Status) + "  FPS counter: " + (!s.FpsCounter ? "off" : FpsMonitor.Running ? "running" : "waiting for a game. " + FpsMonitor.Error));
            var mem = StandbyMemory.Read();
            sb.AppendLine("Memory: " + (mem.Ok ? mem.TotalMb + " MB, in use " + mem.InUseMb + ", standby " + mem.StandbyMb + ", free " + mem.FreeMb + " MB" : "lists not readable") + "; standby cleaning: after a game " + (s.StandbyClosedGame ? "on" : "off") + ", idle " + (s.StandbyIdle ? "on" : "off") + ", during a game " + (s.StandbyInGame ? "on" : "off")
                + ", Windows' own files " + (s.StandbyWindowsToo ? "after " + s.StandbyWindowsMinutes + " min idle" : "never"));
            List<string> demanding = BusyPrograms.HotNames(), closed = BusyPrograms.ClosedNames();
            sb.AppendLine("Demanding programs: " + (!StandbyRules.AnyOn(s) ? "not looked for, every memory rule is off" : (demanding.Count == 0 ? "none" : string.Join(", ", demanding)) + "; closed, files not cleaned yet: " + (closed.Count == 0 ? "none" : string.Join(", ", closed))));
            sb.AppendLine("RogControl saver limits: CPU cap " + (s.SaverCpuCap ? "ON (" + s.SaverMaxCpuPercent + "%)" : "off") + ", saver boost mode " + s.SaverBoostMode + ", never limit in games: " + s.NoCapInGame);
            sb.AppendLine();

            string o;
            int c = Proc.Run("powercfg", "/getactivescheme", out o, 6000);
            sb.AppendLine("Active power plan: " + (c == 0 ? o : "failed (" + c + ") " + o));
            var max = ReadIndexes("SUB_PROCESSOR", "PROCTHROTTLEMAX");
            var boost = ReadIndexes("SUB_PROCESSOR", "PERFBOOSTMODE");
            var epp = ReadIndexes("SUB_PROCESSOR", "PERFEPP");
            var es = ReadIndexes("SUB_ENERGYSAVER", "ESBATTTHRESHOLD");
            sb.AppendLine("Maximum processor state, plugged in/battery: " + Fmt(max) + " %");
            sb.AppendLine("CPU boost mode, plugged in/battery: " + Fmt(boost) + " (0 disabled, 1 enabled, 2 aggressive, 3 efficient enabled, 4 efficient aggressive)");
            sb.AppendLine("Energy preference, plugged in/battery: " + Fmt(epp) + " (0 performance, 100 efficiency)");
            sb.AppendLine("Energy saver threshold, plugged in/battery: " + Fmt(es));
            var esOn = EnergySaverOn();
            sb.AppendLine("Windows reports energy saver: " + (esOn == null ? "unknown" : esOn.Value ? "on" : "off"));
            string pm = PowerNative.PowerModeName();
            sb.AppendLine("Windows power mode in effect: " + (pm ?? "unknown") + ", RogControl energy saver control: " + (s.UseEnergySaver ? "on" : "off") + (PowerNative.EnergySaverWorksOnAc ? "" : " (this Windows version only has energy saver on battery)"));

            var clocks = e.Cpu.Cores.Where(x => !double.IsNaN(x.Mhz)).Select(x => x.Mhz).ToList();
            var topo = CpuTopology.Cores;
            sb.AppendLine("CPU sensors: " + SensorService.Layout);
            sb.AppendLine("CPU topology: " + topo.Count + " cores, " + topo.Sum(x => x.Threads.Count) + " threads, " + CpuTopology.Ccds.Count + " L3 group(s)" + (CpuTopology.FromWindows ? "" : " (estimated)"));
            sb.AppendLine("CPU package power: " + (double.IsNaN(e.Cpu.PackageW) ? "n/a" : e.Cpu.PackageW.ToString("0") + " W") + ", GPU power: " + (double.IsNaN(e.GpuPowerW) ? "n/a" : e.GpuPowerW.ToString("0") + " W") + (double.IsNaN(e.GpuLimitW) ? "" : " (limit " + e.GpuLimitW.ToString("0") + " W)"));
            var smu = RyzenSmu.Shared;
            if (IntelCpu.IsIntel())
            {
                var intel = IntelCpu.Shared;
                sb.AppendLine("Intel processor: " + (intel.Error.Length > 0 ? intel.Error : intel.Name + ", voltage offset " + (intel.CanUndervolt ? "known" : "not offered") + (intel.Firmware.HasValue ? ", PL1 " + intel.Firmware.Value.Pl1 + " W and PL2 " + intel.Firmware.Value.Pl2 + " W at the start" : ""))
                    + "; undervolt cores " + s.UvIntelCoreMv + " mV, cache " + s.UvIntelCacheMv + " mV, last result: " + e.Undervolt.Status);
            }
            if (!IntelCpu.IsIntel()) sb.AppendLine("AMD SMU: " + (smu.Ready ? smu.Describe() : smu.Error));
            if (!IntelCpu.IsIntel()) sb.AppendLine("Curve Optimizer: " + (s.UvAck ? (s.UvPerCore ? "per core " + string.Join(" ", UndervoltService.Planned(s)) : "all cores " + s.UvOffset) + ", apply at start " + s.UvApplyOnStart : "not set up") + "; last result: " + e.Undervolt.Status);
            var gc = e.GpuCurve;
            if (SystemCheck.Now.Nvidia != Support.No) sb.AppendLine("NVIDIA GPU undervolt curve: " + (s.GpuCurveEnabled ? "on" : "off") + ", points " + (s.GpuCurve.Count == 0 ? "none" : string.Join(" ", s.GpuCurve.Select(p => p.Mv + "," + p.Mhz))) + ", in the driver: " + gc.Active
                + "; stock clocks: " + (gc.Stock == null ? "not read yet" : gc.Stock.Gpu + ", driver " + gc.Stock.Driver + ", highest voltage under load " + (gc.Stock.LoadMv > 0 ? gc.Stock.LoadMv + " mV" : "not read yet") + ", " + string.Join(" ", gc.Stock.Points.Select(p => p.Mv + "," + p.StockMhz))) + "; " + gc.Status);
            var gp = e.GpuPower;
            sb.AppendLine("NVIDIA GPU power limit raise: " + gp.State + ", " + gp.RaiseW + " W, last kept " + gp.KeptW + " W, in the driver: " + TuningGuard.GpuPowerActive
                + (gp.Factory == null ? "" : ", factory default " + gp.Factory.DefaultMw / 1000 + ", base " + gp.Factory.BaseMw / 1000 + ", maximum " + gp.Factory.MaxMw / 1000 + " W") + "; " + gp.Status + " " + gp.Reason);
            sb.AppendLine("Safety: start delay " + s.UvStartDelayMinutes + " min (counted " + TuningGuard.MinutesSinceStart.ToString("0") + " min so far), crash guard " + (s.UvCrashGuard ? "on" : "off") + (TuningGuard.SuspectedCrash ? ", CRASH SUSPECTED at " + TuningGuard.SuspectedAt.ToString("yyyy-MM-dd HH:mm") : ""));
            foreach (var h in TuningGuard.History.Take(5))
                sb.AppendLine("  PC crash with values active " + h.AtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ": " + h.Cause + (h.Bugcheck != 0 ? " 0x" + h.Bugcheck.ToString("X") : "") + (h.ProcessorError ? " WHEA" : "") + (h.Test ? " during a test" : "") + (h.Passed ? ", applied again" : "") + (h.Answer.Length > 0 ? ", answer: " + h.Answer : "") + "; " + h.Values);
            sb.AppendLine("CPU load: " + (double.IsNaN(e.Cpu.TotalLoad) ? "n/a" : e.Cpu.TotalLoad.ToString("0") + "%") + ", average core clock: " + (clocks.Count == 0 ? "n/a" : (clocks.Average() / 1000.0).ToString("0.00") + " GHz") + ", hottest sensor: " + (double.IsNaN(e.Cpu.MaxTemp) ? "n/a" : e.Cpu.MaxTemp.ToString("0") + " C"));
            sb.AppendLine();

            var procs = new SortedDictionary<string, int>();
            var makerApps = new SortedSet<string>();
            foreach (var p in Process.GetProcesses())
            {
                string n = null;
                try { n = p.ProcessName; } catch { }
                p.Dispose();
                if (n == null || n.StartsWith("RogControl", StringComparison.OrdinalIgnoreCase)) continue;
                string own = MakerApp(n);
                if (own != null) makerApps.Add(own);
                if (!MatchesHint(n)) continue;
                int cnt;
                procs.TryGetValue(n, out cnt);
                procs[n] = cnt + 1;
            }
            sb.AppendLine("ASUS / related programs running: " + (procs.Count == 0 ? "none" : string.Join(", ", procs.Select(k => k.Key + (k.Value > 1 ? " x" + k.Value : "")))));
            if (makerApps.Count > 0) sb.AppendLine("The laptop maker's own app running: " + string.Join(", ", makerApps));

            var services = new List<string>();
            c = Proc.Run("sc", "query type= service state= all", out o, 15000);
            if (c == 0)
            {
                string name = null, disp = "";
                foreach (var raw in o.Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("SERVICE_NAME:")) { name = line.Substring(13).Trim(); disp = ""; }
                    else if (line.StartsWith("DISPLAY_NAME:")) disp = line.Substring(13).Trim();
                    else if (line.StartsWith("STATE") && name != null)
                    {
                        if (MatchesHint(name) || MatchesHint(disp))
                            services.Add(name + " (" + disp + "): " + (line.Contains("RUNNING") ? "running" : line.Contains("STOPPED") ? "stopped" : line));
                        name = null;
                    }
                }
            }
            else sb.AppendLine("Service list failed (" + c + "): " + o);
            sb.AppendLine("ASUS / related services:" + (services.Count == 0 ? " none found" : ""));
            foreach (var sv in services) sb.AppendLine("  " + sv);
            sb.AppendLine();

            bool saver = e.Power.Current == PState.Saver;
            if (max != null && (max[0] < 100 || max[1] < 100) && !saver)
                findings.Add("Maximum processor state is below 100% (" + Fmt(max) + ") although RogControl is not in saver. Another program or a stale setting is limiting the CPU. Re-apply settings or check " + (asus ? "the ASUS software below." : "the maker's own app."));
            if (max != null && (max[0] < 100 || max[1] < 100) && saver && e.Game != null)
                findings.Add("A game is running while a CPU cap is active (" + Fmt(max) + "). Tick 'In Silent, use Turbo's settings while a game or heavy work is running' in Automation, What each mode does.");
            if (saver && e.Game != null)
                findings.Add("RogControl is in Silent while a game runs. Reason: " + e.Power.Reason + ". A wrongly detected low-wattage or USB-C charger can cause this.");
            if (boost != null && (boost[0] == 0 || boost[1] == 0) && !saver)
                findings.Add("CPU boost mode is disabled (" + Fmt(boost) + ") although RogControl is not in saver.");
            if (asus && procs.Keys.Any(k => k.ToLowerInvariant().Contains("armoury")))
                findings.Add("Armoury Crate is running. It can change power profiles, fan curves and the charge limit behind this app.");
            else if (asus && (procs.Keys.Any(MakerApps.CanBeAsus) || services.Any(x => x.EndsWith("running") && MakerApps.CanBeAsus(x))))
                findings.Add("ASUS software is running and may overwrite power or charge settings.");
            if (makerApps.Count > 0)
                findings.Add(string.Join(", ", makerApps) + (makerApps.Count == 1 ? " is" : " are") + " running and may overwrite power settings.");
            if (e.ChargerNow.IsLow && s.SaverOnLowCharger)
                findings.Add("The charger counts as low-wattage, so saver is forced. If that is wrong, change the wattage or turn off the USB-C rule in Automation, Weak charger.");
            if (e.Power.DgpuOff)
                findings.Add("The NVIDIA GPU is switched off (Eco mode).");
            if (esOn == true && (e.Game != null || e.Heavy != null))
                findings.Add("Windows energy saver is on while " + (e.Game != null ? "a game" : "heavy work") + " runs. It slows the CPU; turn it off in Quick Settings" + (s.UseEnergySaver ? " (RogControl switches it off at the next change)." : " or tick 'Energy saver' in Automation so RogControl manages it."));
            if (TuningGuard.SuspectedCrash)
                findings.Add("The PC went down while undervolt or power limits were active. If it happens again, make the Curve Optimizer values less negative.");
            if (findings.Count == 0)
                findings.Add("No obvious conflicts found. If slowdowns continue, note the time and check the Log for what RogControl did then.");
            sb.AppendLine("Findings:");
            foreach (var f in findings) sb.AppendLine("  - " + f);
            return sb.ToString();
        }
    }
}
