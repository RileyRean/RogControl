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
                    Directory.CreateDirectory(Log.Dir);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(_st, new JsonSerializerOptions { WriteIndented = true }));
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

        static (TestStatus, string, string) P(string d) { return (TestStatus.Pass, d, null); }
        static (TestStatus, string, string) W(string d, string h) { return (TestStatus.Warn, d, h); }
        static (TestStatus, string, string) F(string d, string h) { return (TestStatus.Fail, d, h); }
        static (TestStatus, string, string) S(string d) { return (TestStatus.Skip, d, null); }

        static string Short(string o)
        {
            o = (o ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return o.Length > 120 ? o.Substring(0, 120) + "..." : o;
        }

        static string CurveProblem(List<FanPoint> c)
        {
            if (c == null || c.Count < 2) return "needs at least 2 points";
            for (int i = 1; i < c.Count; i++) if (c[i].Temp <= c[i - 1].Temp) return "temperatures must be strictly ascending";
            if (c.Any(p => p.Percent < 0 || p.Percent > 100)) return "percent must be 0-100";
            return null;
        }

        public List<TestResult> RunChecks()
        {
            var s = _e.Settings;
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
            l.Add(Check(ENV, "Settings and log folder writable", () =>
            {
                string p = System.IO.Path.Combine(Log.Dir, "selftest.tmp");
                Directory.CreateDirectory(Log.Dir);
                File.WriteAllText(p, "x");
                File.Delete(p);
                return P(Log.Dir);
            }));

            l.Add(Check(SEN, "PawnIO driver", () => PawnIoCheck.IsInstalled() ? P("Detected") : F("Not detected", "Install PawnIO from pawnio.eu (needed for CPU temperature)")));
            l.Add(Check(SEN, "CPU temperature", () =>
            {
                double t = _e.CpuTemp;
                if (double.IsNaN(t)) return F("No reading", "Install PawnIO, run as admin, then run the test again");
                if (t < 10 || t > 105) return W(t.ToString("0") + " C looks implausible", "Sensor may be wrong");
                return P(t.ToString("0") + " C");
            }));
            l.Add(Check(SEN, "GPU load and temperature (nvidia-smi)", () =>
                _e.GpuOk ? P("Load " + _e.GpuUtil + "%, " + _e.GpuTemp.ToString("0") + " C") : F("nvidia-smi gave no data", "Install the NVIDIA driver / check that nvidia-smi works in a terminal")));

            l.Add(Check(PWR, "powercfg and CPU boost setting", () =>
            {
                string o;
                int c = Proc.Run("powercfg", "/query SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE", out o);
                return c == 0 && o.Length > 0 ? P("Boost mode setting is readable") : F("powercfg exit " + c + ": " + Short(o), "The active power plan may hide the boost setting");
            }));
            l.Add(Check(PWR, "Power mode overlay command", () =>
            {
                string o;
                Proc.Run("powercfg", "/?", out o);
                return o.IndexOf("overlaysetactive", StringComparison.OrdinalIgnoreCase) >= 0
                    ? P("powercfg supports /overlaysetactive (overlay names are checked on the first real switch)")
                    : W("powercfg has no /overlaysetactive", "Turn off the power mode overlay option in Power and games");
            }));

            l.Add(Check(GAM, "Steam folder and libraries", () =>
            {
                if (!Directory.Exists(s.SteamPath)) return W("Steam folder not found: " + s.SteamPath, "Fix the Steam folder on the Power and games tab");
                string vdf = System.IO.Path.Combine(s.SteamPath, "steamapps", "libraryfolders.vdf");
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
                if (!b.Present) return W("No battery detected", "Battery features are not available");
                if (b.DesignMwh <= 0 || b.FullMwh <= 0) return W("Capacity not reported by this battery", "Health % will not be shown");
                return P("Health " + b.HealthPercent.ToString("0.0") + "%, " + b.FullMwh.ToString("0") + " / " + b.DesignMwh.ToString("0") + " mWh, cycles " + (b.CycleCount >= 0 ? b.CycleCount.ToString() : "n/a") + ", " + (b.OnAc ? "on AC" : "on battery"));
            }));

            l.Add(Check(ASU, "ATKACPI driver", () => _e.Acpi.TryOpen() ? P("Opened") : F("Cannot open \\\\.\\ATKACPI", "Run as admin; install MyASUS / ASUS System Control Interface")));
            l.Add(Check(ASU, "Charge limit device readable", () =>
            {
                if (!_e.Acpi.IsOpen) return S("ATKACPI not open");
                uint id = Convert.ToUInt32(s.AsusBatteryLimitDeviceId.Trim(), 16);
                int v = _e.Acpi.DeviceGet(id);
                if (v == int.MinValue) return F("Device " + s.AsusBatteryLimitDeviceId + " did not answer", "The device ID may be wrong for this model");
                return v >= 0 && v <= 100 ? P("Current limit reads " + v + "%") : W("Readback value " + v + " is not a percentage", "Normal on many models - the battery write test checks that the firmware accepts the write instead");
            }));
            l.Add(Check(ASU, "Performance mode device readable", () =>
            {
                if (!_e.Acpi.IsOpen) return S("ATKACPI not open");
                int v = _e.Acpi.DeviceGet(AsusAcpi.DEV_PERF_MODE);
                return v != int.MinValue && v >= 0 ? P("Mode value " + v) : W("No usable answer (" + v + ")", "Restoring fans after the fan test may not work");
            }));
            l.Add(Check(ASU, "Fan curve devices answer", () =>
            {
                if (!_e.Acpi.IsOpen) return S("ATKACPI not open");
                int c = _e.Acpi.DeviceGet(AsusAcpi.DEV_CPU_FAN_CURVE), g = _e.Acpi.DeviceGet(AsusAcpi.DEV_GPU_FAN_CURVE);
                return c != int.MinValue && g != int.MinValue ? P("Both devices answer (" + c + ", " + g + ")") : W("A fan curve device did not answer", "Fan control may not be supported on this model");
            }));

            l.Add(Check(FAN, "CPU fan curve valid", () => { string p = CurveProblem(s.CpuFanCurve); return p == null ? P(s.CpuFanCurve.Count + " points") : F(p, "Fix the curve on the Fans tab"); }));
            l.Add(Check(FAN, "GPU fan curve valid", () => { string p = CurveProblem(s.GpuFanCurve); return p == null ? P(s.GpuFanCurve.Count + " points") : F(p, "Fix the curve on the Fans tab"); }));
            l.Add(Check(FAN, "Both temperatures available", () =>
                !double.IsNaN(_e.CpuTemp) && !double.IsNaN(_e.GpuTemp) ? P("CPU " + _e.CpuTemp.ToString("0") + " C, GPU " + _e.GpuTemp.ToString("0") + " C") : F("CPU or GPU temperature missing", "Linked fans need both")));
            l.Add(Check(FAN, "Safety and ramp settings", () =>
            {
                if (s.FanSafetyTemp < 70 || s.FanSafetyTemp > 100) return W("Safety temperature " + s.FanSafetyTemp + " C is unusual", "Use 80-95 C");
                if (s.FanRampUpSeconds < 0 || s.FanRampDownSeconds < 0) return F("Negative ramp time", "Use 0 or more");
                return P("Safety " + s.FanSafetyTemp + " C, ramp up " + s.FanRampUpSeconds + " s, ramp down " + s.FanRampDownSeconds + " s");
            }));

            l.Add(Check(KB, "Keyboard lighting (USB HID)", () =>
            {
                string result = new KeyboardLightingService().Test(s);
                return result.StartsWith("OK") ? P(result) : W(result, "Close Armoury Crate and try again");
            }));

            l.Add(Check(APP, "Conflicting ASUS or tuning apps", () =>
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
                    }
                }
                return hits.Count == 0 ? P("None running") : W(string.Join(", ", hits) + " running", "They can override charge limit, power plan or fan settings");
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
            var s = _e.Settings;
            var a = _e.Acpi;
            if (!a.TryOpen()) return new TestResult { Area = A, Name = N, Status = TestStatus.Fail, Detail = "ATKACPI not available", Hint = "Run as admin; install MyASUS / ASUS System Control Interface" };
            uint id;
            try { id = Convert.ToUInt32(s.AsusBatteryLimitDeviceId.Trim(), 16); }
            catch { return new TestResult { Area = A, Name = N, Status = TestStatus.Fail, Detail = "Invalid device ID " + s.AsusBatteryLimitDeviceId, Hint = "Fix it on the Battery tab" }; }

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
            var a = _e.Acpi;
            if (!a.TryOpen()) return new TestResult { Area = A, Name = N, Status = TestStatus.Fail, Detail = "ATKACPI not available", Hint = "Run as admin; install MyASUS / ASUS System Control Interface" };
            SelfTestGate.FanTestRunning = true;
            _savedMode = a.DeviceGet(AsusAcpi.DEV_PERF_MODE);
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

        public TestResult FanTestFinish(bool userConfirmed)
        {
            const string A = "Fans", N = "Fan test: user confirmation";
            string restoreNote = "";
            try
            {
                if (_savedMode != int.MinValue && _e.Acpi.TryOpen())
                {
                    int r = _e.Acpi.DeviceSet(AsusAcpi.DEV_PERF_MODE, _savedMode);
                    restoreNote = "; firmware mode " + _savedMode + " restored (result " + r + ")";
                    if (r != 1) restoreNote += " - check the fan mode in Armoury Crate";
                }
                else restoreNote = "; could not restore firmware mode - check the fan mode in Armoury Crate";
            }
            finally { SelfTestGate.FanTestRunning = false; }
            SelfTestGate.SetFan(userConfirmed);
            Log.Info("Fan test: user confirmed = " + userConfirmed + restoreNote);
            return new TestResult
            {
                Area = A, Name = N, Status = userConfirmed ? TestStatus.Pass : TestStatus.Fail,
                Detail = (userConfirmed ? "User saw both fans at full speed" : "User did not see both fans at full speed") + restoreNote,
                Hint = userConfirmed ? null : "Fan writes stay locked"
            };
        }
    }
}
