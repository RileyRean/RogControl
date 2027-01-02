using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Media;
using RogControl.Models;

namespace RogControl.Services
{
    public enum TestStatus { Pass, Warn, Fail, Skip }

    public class TestResult
    {
        static Brush B(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }
        static readonly Brush PassB = B(110, 231, 160), WarnB = B(255, 190, 80), FailB = B(255, 90, 90), SkipB = B(150, 155, 170);

        public string Area { get; set; }
        public string Name { get; set; }
        public TestStatus Status { get; set; }
        public string Detail { get; set; }
        public string Hint { get; set; }
        public string Icon { get { return Status.ToString().ToUpperInvariant(); } }
        public Brush Tint { get { return Status == TestStatus.Pass ? PassB : Status == TestStatus.Warn ? WarnB : Status == TestStatus.Fail ? FailB : SkipB; } }
        public string Message { get { return string.IsNullOrEmpty(Hint) || Status == TestStatus.Pass ? Detail : Detail + "  ->  " + Hint; } }
    }

    public class GateState
    {
        public string ChargeDeviceId { get; set; } = "";
        public DateTime ChargePassedAt { get; set; } = DateTime.MinValue;
        public bool FanPassed { get; set; }
        public DateTime FanPassedAt { get; set; } = DateTime.MinValue;
    }

    public static class SelfTestGate
    {
        public static volatile bool FanTestRunning;
        static readonly object Gate = new object();
        static GateState _st;
        static string FilePath { get { return System.IO.Path.Combine(Log.Dir, "selftest.json"); } }

        static GateState State()
        {
            lock (Gate)
            {
                if (_st != null) return _st;
                try { if (File.Exists(FilePath)) _st = JsonSerializer.Deserialize<GateState>(File.ReadAllText(FilePath)); } catch { }
                if (_st == null) _st = new GateState();
                return _st;
            }
        }

        static void Save()
        {
            lock (Gate)
            {
                try
                {
                    ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_st, new JsonSerializerOptions { WriteIndented = true }));
                }
                catch (Exception ex) { Log.Warn("Could not save self-test state: " + ex.Message); }
            }
        }

        public static bool ChargeOk(AppSettings s)
        {
            var st = State();
            return !string.IsNullOrEmpty(st.ChargeDeviceId) && string.Equals(st.ChargeDeviceId, s.AsusBatteryLimitDeviceId, StringComparison.OrdinalIgnoreCase);
        }

        public static bool FanOk() { return State().FanPassed; }

        public static string ChargeInfo(AppSettings s)
        {
            return ChargeOk(s) ? "UNLOCKED (passed " + State().ChargePassedAt.ToString("yyyy-MM-dd HH:mm") + ")" : "LOCKED - run the battery write test";
        }

        public static string FanInfo()
        {
            return FanOk() ? "UNLOCKED (passed " + State().FanPassedAt.ToString("yyyy-MM-dd HH:mm") + ")" : "LOCKED - run the fan test";
        }

        public static void SetCharge(string deviceId, bool pass)
        {
            var st = State();
            lock (Gate) { st.ChargeDeviceId = pass ? deviceId : ""; st.ChargePassedAt = pass ? DateTime.Now : DateTime.MinValue; }
            Save();
        }

        public static void SetFan(bool pass)
        {
            var st = State();
            lock (Gate) { st.FanPassed = pass; st.FanPassedAt = pass ? DateTime.Now : DateTime.MinValue; }
            Save();
        }

        public static void Reset()
        {
            lock (Gate) { _st = new GateState(); }
            Save();
        }
    }

    public class SelfTest
    {
        readonly Engine _e;
        int _savedMode = int.MinValue;
        // The fan test whose question is still open.
        static volatile SelfTest _fanTest;
        public SelfTest(Engine e) { _e = e; }

        static TestResult Check(string area, string name, Func<(TestStatus st, string detail, string hint)> f)
        {
            try
            {
                var r = f();
                return new TestResult { Area = area, Name = name, Status = r.st, Detail = r.detail, Hint = r.hint };
            }
            catch (Exception ex)
            {
                return new TestResult { Area = area, Name = name, Status = TestStatus.Fail, Detail = "Exception: " + ex.Message };
            }
        }

        static string CurveProblem(List<FanPoint> c)
        {
            if (c == null || c.Count < 2) return "needs at least 2 points";
            for (int i = 1; i < c.Count; i++) if (c[i].Temp < c[i - 1].Temp) return "temperatures must be in ascending order";
            if (c.Any(p => p.Percent < 0 || p.Percent > 100)) return "percent must be 0-100";
            return null;
        }

        static (TestStatus, string, string) P(string d) { return (TestStatus.Pass, d, null); }
        static (TestStatus, string, string) W(string d, string h) { return (TestStatus.Warn, d, h); }
        static (TestStatus, string, string) F(string d, string h) { return (TestStatus.Fail, d, h); }
        static (TestStatus, string, string) S(string d) { return (TestStatus.Skip, d, null); }

        // For checks of a part this PC certainly does not have.
        const string NotHere = "Not on this PC";

        public List<TestResult> RunChecks()
        {
            var s = _e.Settings;
            var now = SystemCheck.Now;
            bool noAsus = now.Asus == Support.No;
            var l = new List<TestResult>();
            const string ENV = "Environment", SEN = "Sensors", PWR = "Power", GAM = "Games", BAT = "Battery", ASU = "ASUS", FAN = "Fans", APP = "App", KB = "Keyboard";

            l.Add(Check(ENV, "Administrator rights", () =>
            {
                bool admin;
                using (var id = WindowsIdentity.GetCurrent()) admin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                return admin ? P("Running elevated") : F("Not elevated", "Start RogControl as Administrator");
            }));
            l.Add(Check(ENV, "Windows version", () =>
            {
                var v = Environment.OSVersion.Version;
                return v.Build >= 22000 ? P("Windows build " + v.Build) : W("Windows build " + v.Build + " (older than Windows 11)", "The power mode overlay may not work");
            }));
            l.Add(Check(ENV, "Prerequisites (.NET, winget, starter)", () =>
            {
                string starter = System.IO.Path.Combine(AppContext.BaseDirectory, "RogControl.exe");
                // Only the winget of the App Installer package folder; the one on the user's PATH is never run elevated.
                string o = "";
                string winget = PrerequisiteService.WingetPath();
                int c = winget == null ? -4 : Proc.Run(winget, "--version", out o, 15000);
                string t = ".NET " + Environment.Version + ", winget " + (c == 0 ? o.Trim() : "not found") + ", starter " + (File.Exists(starter) ? "present" : "missing");
                if (!File.Exists(starter)) return W(t, "Start RogControl through RogControl.exe so prerequisites are installed and updated");
                if (c != 0) return W(t, "Install 'App Installer' from the Microsoft Store; without winget prerequisites are not installed or updated");
                return P(t + (s.PrereqAutoUpdate ? ", daily update check on" : ", daily update check off"));
            }));
            l.Add(Check(ENV, "Settings and log folder writable", () =>
            {
                string p = System.IO.Path.Combine(Log.Dir, "selftest.tmp");
                Directory.CreateDirectory(Log.Dir);
                File.WriteAllText(p, "x");
                File.Delete(p);
                if (SecureFolder.Problem != null) return W(Log.Dir + ": " + SecureFolder.Problem, "Delete the renamed or untrusted folder once you no longer need it");
                return P(Log.Dir + " (Administrators and SYSTEM only)");
            }));

            l.Add(Check(SEN, "PawnIO driver", () => PawnIoCheck.IsInstalled() ? P("Detected") : F("Not detected", "Install PawnIO from pawnio.eu (needed for CPU temperature)")));
            l.Add(Check(SEN, "CPU temperature", () =>
            {
                double t = _e.CpuTemp;
                if (double.IsNaN(t)) return F("No reading", "Install PawnIO, run as admin, then run the test again");
                if (t < 10 || t > 105) return W(t.ToString("0") + " C looks implausible", "Sensor may be wrong");
                return P(t.ToString("0") + " C");
            }));
            l.Add(Check(SEN, "GPU load, temperature and power", () =>
            {
                if (GpuAdapters.Now.Nvidia == Support.No)
                    return _e.GpuOk ? P("Load " + _e.GpuUtil + "%, " + (double.IsNaN(_e.GpuTemp) ? "temperature not reported" : _e.GpuTemp.ToString("0") + " C") + " (no NVIDIA GPU)")
                        : S("The graphics gave no reading (no NVIDIA GPU in this PC); the driver of the PC or GPU maker may add one");
                if (_e.Power.DgpuOff) return S("The NVIDIA GPU is switched off (Eco mode), so it cannot be read");
                if (!_e.GpuOk) return F("The NVIDIA driver gave no data (NVML and nvidia-smi)", "Install the NVIDIA driver / check that nvidia-smi works in a terminal");
                string pw = double.IsNaN(_e.GpuPowerW) ? "power n/a" : _e.GpuPowerW.ToString("0") + " W" + (double.IsNaN(_e.GpuLimitW) ? "" : " of " + _e.GpuLimitW.ToString("0") + " W");
                return P("Load " + _e.GpuUtil + "%, " + _e.GpuTemp.ToString("0") + " C, " + pw);
            }));
            l.Add(Check(SEN, "CPU cores and threads", () =>
            {
                var topo = CpuTopology.Cores;
                int threads = topo.Sum(x => x.Threads.Count);
                string t = topo.Count + " cores, " + threads + " threads, " + CpuTopology.Ccds.Count + " CCD(s)" + (CpuTopology.BigCacheCcd >= 0 ? ", V-Cache on CCD " + (CpuTopology.BigCacheCcd + 1) : "");
                if (threads != Environment.ProcessorCount) return W(t + ", but Windows reports " + Environment.ProcessorCount + " logical processors", "The thread-to-core labels in History, CPU cores may be off");
                if (!CpuTopology.FromWindows) return W(t + " (estimated: Windows did not report the topology)", "The thread-to-core labels in History, CPU cores are a guess");
                int sensors = _e.Cpu.Cores.Count;
                if (sensors > 0 && sensors != topo.Count) return W(t + "; sensors: " + SensorService.Layout, "History shows the cores as the sensors report them");
                return P(t + "; sensors: " + SensorService.Layout);
            }));
            l.Add(Check(SEN, "CPU package power", () =>
                double.IsNaN(_e.Cpu.PackageW) ? W("No package power sensor", "Home shows no CPU power; PawnIO may be missing") : P(_e.Cpu.PackageW.ToString("0") + " W")));

            l.Add(Check(PWR, "CPU power settings readable", () =>
            {
                var b = PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PERFBOOSTMODE");
                var m = PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PROCTHROTTLEMAX");
                var e = PowerNative.Read("SCHEME_CURRENT", "SUB_PROCESSOR", "PERFEPP");
                string t = "boost " + DiagnosticsService.Fmt(b) + ", max CPU " + DiagnosticsService.Fmt(m) + ", energy preference " + DiagnosticsService.Fmt(e) + " (plugged in/battery)";
                if (b == null) return F(t, "Windows did not answer for the boost setting; RogControl cannot check what it writes");
                return e == null ? W(t, "The energy preference could not be read; the CPU cap readback will show n/a") : P(t);
            }));
            l.Add(Check(PWR, "Windows power mode", () =>
            {
                string pm = PowerNative.PowerModeName();
                return pm != null ? P("In effect: " + pm) : W("Windows did not report the power mode", "Turn off 'Windows power mode' in Automation, What each mode does");
            }));
            l.Add(Check(PWR, "Energy saver control", () =>
            {
                bool? on = PowerNative.EnergySaverOn();
                var th = PowerNative.Read("SCHEME_CURRENT", "SUB_ENERGYSAVER", "ESBATTTHRESHOLD");
                string t = "Energy saver is " + (on == null ? "unknown" : on.Value ? "on" : "off") + ", threshold " + DiagnosticsService.Fmt(th) + " (plugged in/battery)"
                    + (s.UseEnergySaver ? ", RogControl: " + _e.Power.EnergySaverStatus : ", RogControl leaves it alone");
                if (on == null) return W(t, "Windows does not report the energy saver state");
                if (s.UseEnergySaver && !PowerNative.EnergySaverWorksOnAc && now.Battery == Support.No) return S(t + "; before Windows 11 24H2 energy saver only works on battery, and this PC has none");
                if (s.UseEnergySaver && !PowerNative.EnergySaverWorksOnAc) return W(t, "Before Windows 11 24H2 energy saver only works on battery");
                return P(t);
            }));

            if (IntelCpu.IsIntel()) l.Add(Check(PWR, "Intel undervolt and power limits", () =>
            {
                var cpu = IntelCpu.Shared;
                if (!cpu.Ready || cpu.Error.Length > 0) return (s.UvAck || s.UvApplyOnStart) ? F(cpu.Error, "Install PawnIO and run as administrator") : S(cpu.Error);
                return P(cpu.Name + "; voltage offset " + (cpu.CanUndervolt ? "yes" : "no") + ", power limits " + (cpu.CanLimits ? "yes, up to " + cpu.Highest.Pl1 + " and " + cpu.Highest.Pl2 + " W" : "no"));
            }));
            else l.Add(Check(PWR, "AMD SMU (undervolt and CPU power limits)", () =>
            {
                var smu = RyzenSmu.Shared;
                if (!smu.Ready) return (s.UvAck || s.UvApplyOnStart) ? F(smu.Error, "Install PawnIO and run as administrator") : S(smu.Error);
                string t = smu.Describe() + "; Curve Optimizer " + (smu.CanCurve ? "yes" : "no") + ", read back " + (smu.CanReadCurve ? "yes" : "no") + ", power limits " + (smu.CanLimits ? "yes" : "no");
                return smu.CanCurve ? P(t) : now.Undervolt == Support.No ? S(t) : W(t, "This CPU family has no verified Curve Optimizer command");
            }));
            l.Add(Check(PWR, "Undervolt and limits safety", () =>
            {
                string t = "Start delay " + s.UvStartDelayMinutes + " min, crash guard " + (s.UvCrashGuard ? "on" : "off") + ", undervolt at start " + (s.UvApplyOnStart && s.UvAck ? "on" : "off") + ", power limits " + (PowerLimitStore.Data.AnyOn ? "on" : "off");
                if (TuningGuard.SuspectedCrash) return W(t + "; the PC went down while tuning was active (" + TuningGuard.SuspectedAt.ToString("yyyy-MM-dd HH:mm") + ")", "Check the values, then confirm in Tuning, Safety");
                if (!s.UvCrashGuard && (s.UvApplyOnStart || PowerLimitStore.Data.AnyOn)) return W(t, "Turn the crash guard on so a bad value cannot cause a crash loop");
                if (s.UvStartDelayMinutes < 1 && s.UvApplyOnStart) return W(t, "With no start delay a crashing value is applied right after every boot");
                return P(t);
            }));

            l.Add(Check(APP, "Crashes in the last 14 days", () =>
            {
                var pc = CrashReport.PcCrashes(14);
                var app = CrashReport.AppCrashes(14);
                var own = CrashReport.OwnCrashFiles(14);
                string t = pc.Count + " PC crash or unexpected shut down, " + (app.Count + own.Count) + " RogControl crash record(s)" + (pc.Count > 0 ? "; last: " + pc[0] : app.Count > 0 ? "; last: " + app[0] : "");
                if (pc.Count == 0 && app.Count == 0 && own.Count == 0) return P("None found");
                string tuning = (s.UvAck && (s.UvApplyOnStart || _e.Undervolt.AppliedAt != DateTime.MinValue) ? "undervolt " + (s.UvPerCore ? "per core" : s.UvOffset.ToString()) + "; " : "")
                    + (PowerLimitStore.Data.AnyOn ? "power limits on" + (PowerLimitStore.Data.ShowSmu ? " incl. SMU limits" : "") : "")
                    + (_e.GpuCurve.Active ? "; GPU undervolt curve" : "");
                return W(t, pc.Count > 0
                    ? "If these came after tuning (" + (tuning.Length > 0 ? tuning : "nothing active now") + "), set the Curve Optimizer to 0 and switch power limits off, then turn them on one at a time. The full list is in the Diagnostics report."
                    : "Run diagnostics and send the report; the crash files next to the settings hold the details");
            }));

            l.Add(Check(GAM, "Steam folder and libraries", () =>
            {
                string steam = GameDetector.SteamFolder(s.SteamPath);
                if (!Directory.Exists(steam)) return S("No Steam folder at " + s.SteamPath + ". If Steam is installed elsewhere, set the folder in Automation");
                string vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) return W("libraryfolders.vdf not found", "Check the Steam folder path");
                return P(_e.Games.RootCount + " folders watched, " + _e.Games.Installed.Count + " Steam games installed");
            }));
            l.Add(Check(GAM, "Process scan", () =>
            {
                var ps = Process.GetProcesses();
                foreach (var p in ps) p.Dispose();
                return P(ps.Length + " processes visible");
            }));

            l.Add(Check(BAT, "Battery data", () =>
            {
                var b = _e.Batt.Read();
                if (!b.Present && PcInfo.Desktop) return S(NotHere);
                if (!b.Present) return W("No battery detected", "Battery features are not available");
                if (b.DesignMwh <= 0 || b.FullMwh <= 0) return W("Capacity not reported by this battery", "Health % will not be shown");
                return P("Health " + b.HealthPercent.ToString("0.0") + "%, " + b.FullMwh.ToString("0") + " / " + b.DesignMwh.ToString("0") + " mWh, cycles " + (b.CycleCount >= 0 ? b.CycleCount.ToString() : "n/a") + ", " + (b.OnAc ? "on AC" : "on battery"));
            }));

            l.Add(Check(ASU, "ATKACPI driver", () => noAsus ? S(PcInfo.Asus == Support.No ? "Not an ASUS laptop" : NotHere) : _e.Acpi.TryOpen() ? P("Opened") : F("Cannot open \\\\.\\ATKACPI", "Run as admin; install MyASUS / ASUS System Control Interface")));
            l.Add(Check(ASU, "Charge limit device readable", () =>
            {
                if (noAsus || now.Battery == Support.No) return S(NotHere);
                if (!_e.Acpi.IsOpen) return S("ATKACPI not open");
                uint id = Convert.ToUInt32(s.AsusBatteryLimitDeviceId.Trim(), 16);
                int v = _e.Acpi.DeviceGet(id);
                if (v == int.MinValue) return F("Device " + s.AsusBatteryLimitDeviceId + " did not answer", "The device ID may be wrong for this model");
                return v >= 0 && v <= 100 ? P("Current limit reads " + v + "%") : W("Readback value " + v + " is not a percentage", "Normal on many models - the battery write test checks that the firmware accepts the write instead");
            }));
            l.Add(Check(ASU, "Performance mode device readable", () =>
            {
                if (noAsus) return S(NotHere);
                if (!_e.Acpi.IsOpen) return S("ATKACPI not open");
                int v = _e.Acpi.GetMode();
                return v != int.MinValue && v >= 0 ? P("Mode value " + v) : W("No usable answer (" + v + ")", "Restoring fans after the fan test may not work");
            }));
            l.Add(Check(ASU, "Fan curve devices answer", () =>
            {
                if (noAsus) return S(NotHere);
                if (!_e.Acpi.IsOpen) return S("ATKACPI not open");
                int c = _e.Acpi.DeviceGet(AsusAcpi.DEV_CPU_FAN_CURVE), g = _e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_FAN_CURVE);
                return c != int.MinValue && g != int.MinValue ? P("Both devices answer (" + c + ", " + g + ")") : W("A fan curve device did not answer", "Fan control may not be supported on this model");
            }));

            l.Add(Check(FAN, "CPU fan curve valid", () => { if (noAsus) return S(NotHere); string p = CurveProblem(s.CpuFanCurve); return p == null ? P(s.CpuFanCurve.Count + " points") : F(p, "Fix the curve in Tuning, Fans"); }));
            l.Add(Check(FAN, "GPU fan curve valid", () => { if (noAsus) return S(NotHere); string p = CurveProblem(s.GpuFanCurve); return p == null ? P(s.GpuFanCurve.Count + " points") : F(p, "Fix the curve in Tuning, Fans"); }));
            l.Add(Check(FAN, "Temperatures for linked fans", () =>
            {
                if (noAsus) return S(NotHere);
                if (double.IsNaN(_e.CpuTemp)) return F("CPU temperature missing", "Linked fans need it; install PawnIO and run as administrator");
                if (_e.Power.DgpuOff) return P("CPU " + _e.CpuTemp.ToString("0") + " C; the NVIDIA GPU is off (Eco), so the CPU temperature is used for both fans");
                if (double.IsNaN(_e.GpuTemp) && !double.IsNaN(FanGpu.Temp(GpuAdapters.Now.Nvidia, false, double.NaN, _e.CpuTemp, GpuAdapters.Now.Others)))
                    return P("CPU " + _e.CpuTemp.ToString("0") + " C; the graphics are part of the processor, so its temperature is used for both fans");
                return !double.IsNaN(_e.GpuTemp) ? P("CPU " + _e.CpuTemp.ToString("0") + " C, GPU " + _e.GpuTemp.ToString("0") + " C") : F("GPU temperature missing", "Linked fans need both");
            }));
            l.Add(Check(FAN, "Safety and ramp settings", () =>
            {
                if (noAsus) return S(NotHere);
                if (s.FanSafetyTemp < 70 || s.FanSafetyTemp > 100) return W("Safety temperature " + s.FanSafetyTemp + " C is unusual", "Use 80-95 C");
                if (s.FanRampUpSeconds < 0 || s.FanRampDownSeconds < 0) return F("Negative ramp time", "Use 0 or more");
                return P("Safety " + s.FanSafetyTemp + " C, ramp up " + s.FanRampUpSeconds + " s, ramp down " + s.FanRampDownSeconds + " s");
            }));

            l.Add(Check(KB, "Keyboard lighting (USB HID)", () =>
            {
                if (now.Lighting == Support.No) return S(NotHere);
                string result = new KeyboardLightingService().Test();
                return result.StartsWith("OK") ? P(result) : W(result, "Close Armoury Crate and try again");
            }));

            l.Add(Check(APP, noAsus ? "Conflicting maker or tuning apps" : "Conflicting ASUS or tuning apps", () =>
            {
                var hits = new List<string>();
                foreach (var p in Process.GetProcesses())
                {
                    using (p)
                    {
                        string n;
                        try { n = p.ProcessName; } catch { continue; }
                        if (n.IndexOf("ArmouryCrate", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("MyASUS", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Tuning Utility", StringComparison.OrdinalIgnoreCase) >= 0)
                            if (!hits.Contains(n)) hits.Add(n);
                        string own = DiagnosticsService.MakerApp(n);
                        if (own != null && !hits.Contains(own)) hits.Add(own);
                    }
                }
                return hits.Count == 0 ? P("None running") : W(string.Join(", ", hits) + " running", "They can override " + (noAsus ? "power settings and limits" : "charge limit, power plan or fan settings"));
            }));
            l.Add(Check(APP, "Settings file", () =>
            {
                string f = System.IO.Path.Combine(Log.Dir, "settings.json");
                if (!File.Exists(f)) return W("settings.json does not exist yet", "Press Save once");
                JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(f));
                var broken = Directory.GetFiles(Log.Dir, "settings.json.broken-*");
                return broken.Length > 0 ? W("Readable; " + broken.Length + " damaged older copy(s) kept next to it", "Delete the .broken files once you no longer need them") : P("Readable, " + new FileInfo(f).Length + " bytes");
            }));
            l.Add(Check(APP, "Saved profiles", () =>
            {
                var names = RogControl.ProfileStore.Names();
                return names.Count == 0 ? S("No profiles saved yet") : P(names.Count + ": " + string.Join(", ", names));
            }));
            l.Add(Check(APP, "Start-with-Windows task", () =>
            {
                string o;
                int c = Proc.Run("schtasks", "/Query /TN RogControl /XML", out o);
                if (c != 0) return S("Task not created (Start with Windows is off)");
                return o.IndexOf("<DisallowStartIfOnBatteries>true", StringComparison.OrdinalIgnoreCase) >= 0
                    ? W("Task will not start on battery", "Turn Start with Windows off and on again, or change the task conditions")
                    : P("Task exists and may start on battery");
            }));
            return l;
        }

        public TestResult ChargeWriteTest()
        {
            const string A = "Battery", N = "Charge limit write test (98%)";
            // Never write to the firmware of a PC that is certainly no ASUS laptop, whatever button or view asked for it.
            if (SystemCheck.NoAsus) return new TestResult { Area = A, Name = N, Status = TestStatus.Skip, Detail = NotHere + ", nothing was written" };
            var s = _e.Settings;
            var a = _e.Acpi;
            if (!a.TryOpen()) return new TestResult { Area = A, Name = N, Status = TestStatus.Fail, Detail = "ATKACPI not available", Hint = "Run as admin; install MyASUS / ASUS System Control Interface" };
            uint id;
            try { id = Convert.ToUInt32(s.AsusBatteryLimitDeviceId.Trim(), 16); }
            catch { return new TestResult { Area = A, Name = N, Status = TestStatus.Fail, Detail = "Invalid device ID " + s.AsusBatteryLimitDeviceId, Hint = "Fix AsusBatteryLimitDeviceId in settings.json (G-Helper uses 0x00120057)" }; }

            int before = a.DeviceGet(id);
            bool readable = before >= 0 && before <= 100;
            int target = readable && before == 98 ? 97 : 98;
            int restoreTo = readable ? before : 100;
            int w1 = a.DeviceSet(id, target);
            int back = a.DeviceGet(id);
            int w2 = a.DeviceSet(id, restoreTo);
            int restored = a.DeviceGet(id);
            if (w2 != 1) { w2 = a.DeviceSet(id, restoreTo); restored = a.DeviceGet(id); }
            bool pass = w1 == 1 && w2 == 1 && (!readable || (back == target && restored == restoreTo));
            SelfTestGate.SetCharge(s.AsusBatteryLimitDeviceId, pass);
            _e.Charge.Reset();
            string detail = readable
                ? "Previous " + before + "% -> set " + target + "% (result " + w1 + ", readback " + back + ") -> restored " + restoreTo + "% (result " + w2 + ", readback " + restored + ")"
                : "Firmware accepted the write: set " + target + "% (result " + w1 + ") then " + restoreTo + "% (result " + w2 + "). This model does not report the limit back, so the limit is re-applied by the app within a few seconds.";
            Log.Info("Charge write test: " + detail + " -> " + (pass ? "PASS" : "FAIL"));
            return new TestResult
            {
                Area = A, Name = N, Status = pass ? TestStatus.Pass : TestStatus.Fail, Detail = detail,
                Hint = pass ? null : "Write was rejected or did not read back; the charge limit stays locked. Check the limit in MyASUS now."
            };
        }

        public TestResult FanTestStart()
        {
            const string A = "Fans", N = "Fan test: ramp to 100%";
            if (SystemCheck.NoAsus) return new TestResult { Area = A, Name = N, Status = TestStatus.Skip, Detail = NotHere + ", nothing was written" };
            var a = _e.Acpi;
            if (!a.TryOpen()) return new TestResult { Area = A, Name = N, Status = TestStatus.Fail, Detail = "ATKACPI not available", Hint = "Run as admin; install MyASUS / ASUS System Control Interface" };
            SelfTestGate.FanTestRunning = true;
            _savedMode = a.GetMode();
            _fanTest = this;
            var d = new byte[16];
            byte[] temps = { 30, 40, 50, 60, 70, 80, 90, 100 };
            for (int i = 0; i < 8; i++) { d[i] = temps[i]; d[8 + i] = 100; }
            int r1 = a.DeviceSet(AsusAcpi.DEV_CPU_FAN_CURVE, d);
            int r2 = a.DeviceSet(AsusAcpi.DEV_GPU_FAN_CURVE, d);
            if (r1 == 1 && r2 == 1)
                return new TestResult { Area = A, Name = N, Status = TestStatus.Pass, Detail = "Both fan curves set to 100% (saved performance mode " + _savedMode + ")" };
            FanTestFinish(false);
            return new TestResult { Area = A, Name = N, Status = TestStatus.Fail, Detail = "Write rejected (cpu=" + r1 + ", gpu=" + r2 + ")", Hint = "Fan writes stay locked" };
        }

        bool FansBack(out string note)
        {
            if (!_e.Acpi.TryOpen()) { note = "; could not restore firmware mode - check the fan mode in Armoury Crate"; return false; }
            // A mode that could not be read becomes the last one set, or Balanced: the fans must not stay at the test's 100%.
            int mode = _e.Acpi.ModeToKeep(_savedMode);
            int r = _e.Acpi.SetMode(mode);
            if (r != 1) r = _e.Acpi.SetMode(mode);
            note = "; firmware mode " + mode + (mode != _savedMode ? " (read " + _savedMode + ")" : "") + " restored (result " + r + ")";
            if (r != 1) note += " - check the fan mode in Armoury Crate";
            return r == 1;
        }

        // RogControl closes while the question of the fan test is open: nobody would answer it, and the fans would stay at 100%.
        // The result of an earlier test stays as it is.
        public static void EndFanTest()
        {
            var t = _fanTest;
            if (t == null) return;
            _fanTest = null;
            string note;
            bool back = t.FansBack(out note);
            SelfTestGate.FanTestRunning = false;
            if (back) Log.Info("Fan test stopped, because RogControl closes" + note); else Log.Warn("Fan test stopped, because RogControl closes" + note);
        }

        public TestResult FanTestFinish(bool userConfirmed)
        {
            const string A = "Fans", N = "Fan test: user confirmation";
            string restoreNote = "";
            bool back = false;
            try { back = FansBack(out restoreNote); }
            finally { _fanTest = null; SelfTestGate.FanTestRunning = false; }
            // RogControl may only take over fans it can also hand back.
            bool pass = userConfirmed && back;
            SelfTestGate.SetFan(pass);
            Log.Info("Fan test: user confirmed = " + userConfirmed + restoreNote);
            return new TestResult
            {
                Area = A, Name = N, Status = pass ? TestStatus.Pass : TestStatus.Fail,
                Detail = (userConfirmed ? "User saw both fans at full speed" : "User did not see both fans at full speed") + restoreNote,
                Hint = pass ? null : back ? "Fan writes stay locked" : "Fan writes stay locked, because the firmware did not take the fans back. Run the test again; restarting Windows also ends it"
            };
        }
    }
}
