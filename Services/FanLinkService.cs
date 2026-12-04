using System;
using System.Collections.Generic;
using System.Linq;
using RogControl.Models;

namespace RogControl.Services
{
    // CPU and GPU fans follow max(CPU temp, GPU temp); each fan keeps its own curve.
    // An optional third (mid) fan has its own curve and follows CPU, GPU or the higher of both.
    // Temperatures are averaged over FanTempAvgSeconds (G-Helper uses 6) before the curve is read;
    // the safety temperature and the sudden-rise jump use the raw values.
    // Firmware curves are rewritten as flat curves at the computed percentage,
    // with a failsafe ramp above the current temperature in case the app dies.
    public class FanLinkService
    {
        static readonly byte[] TempPoints = { 30, 40, 50, 60, 70, 80, 90, 100 };
        double _curCpu = -1, _curGpu = -1, _curMid = -1;
        double _lastT = double.NaN, _lastWriteT = double.NaN;
        double _smCpu = double.NaN, _smGpu = double.NaN;
        DateTime _lastTick = DateTime.MinValue;
        int _lastCpu = -100, _lastGpu = -100, _lastMid = -100;
        DateTime _lastWrite = DateTime.MinValue;
        bool _tookOver;
        int _savedMode = int.MinValue;
        int _failures, _midFailures;
        public double EffectiveTemp = double.NaN;
        public int CpuPct, GpuPct, MidPct;
        public bool MidSupported;

        public static int Interp(List<FanPoint> curve, double t)
        {
            var c = curve.OrderBy(p => p.Temp).ToList();
            if (c.Count == 0) return 50;
            if (t <= c[0].Temp) return c[0].Percent;
            if (t >= c[c.Count - 1].Temp) return c[c.Count - 1].Percent;
            for (int i = 0; i < c.Count - 1; i++)
            {
                if (t >= c[i].Temp && t <= c[i + 1].Temp)
                {
                    double span = c[i + 1].Temp - c[i].Temp;
                    if (span <= 0) return c[i + 1].Percent;
                    double f = (t - c[i].Temp) / span;
                    return (int)Math.Round(c[i].Percent + f * (c[i + 1].Percent - c[i].Percent));
                }
            }
            return 50;
        }

        // Moves the applied percentage toward the target at the configured speed.
        static double Step(double cur, int target, double dt, bool instantUp, AppSettings s)
        {
            if (cur < 0) return target;
            if (target > cur)
            {
                if (instantUp || s.FanRampUpSeconds <= 0) return target;
                return Math.Min(target, cur + 100.0 * dt / s.FanRampUpSeconds);
            }
            if (target < cur)
            {
                if (s.FanRampDownSeconds <= 0) return target;
                return Math.Max(target, cur - 100.0 * dt / s.FanRampDownSeconds);
            }
            return cur;
        }

        static double Smooth(double prev, double x, double dt, double avgSeconds)
        {
            if (double.IsNaN(prev) || avgSeconds <= 0 || dt <= 0) return x;
            return prev + (x - prev) * Math.Min(1.0, dt / avgSeconds);
        }

        public string Tick(double cpuT, double gpuT, AppSettings s, AsusAcpi acpi, bool dry)
        {
            if (!s.FanLinkEnabled) { Reset(acpi, dry); return "Linked fans disabled (firmware control)"; }
            if (double.IsNaN(cpuT) || double.IsNaN(gpuT))
            {
                Reset(acpi, dry);
                return "CPU or GPU temperature missing - firmware control (both are required; is PawnIO installed?)";
            }

            DateTime now = DateTime.Now;
            double dt = _lastTick == DateTime.MinValue ? 0 : Math.Min(10, Math.Max(0.1, (now - _lastTick).TotalSeconds));
            double avg = Math.Max(0, s.FanTempAvgSeconds);
            _smCpu = Smooth(_smCpu, cpuT, dt, avg);
            _smGpu = Smooth(_smGpu, gpuT, dt, avg);
            double raw = Math.Max(cpuT, gpuT);
            double t = Math.Max(_smCpu, _smGpu);
            EffectiveTemp = t;
            bool midOn = s.MidFanEnabled && MidSupported;
            double tMid = s.MidFanSource == "gpu" ? _smGpu : s.MidFanSource == "max" ? t : _smCpu;
            int tgtC = Interp(s.CpuFanCurve, t);
            int tgtG = Interp(s.GpuFanCurve, t);
            int tgtM = midOn ? Interp(s.MidFanCurve, tMid) : 0;
            bool safety = raw >= s.FanSafetyTemp;
            if (safety) { tgtC = 100; tgtG = 100; if (midOn) tgtM = 100; }

            bool sudden = s.FanSuddenRiseC > 0 && !double.IsNaN(_lastT) && (raw - _lastT) >= s.FanSuddenRiseC;
            _lastT = raw;
            _lastTick = now;
            bool instantUp = safety || sudden;
            _curCpu = Step(_curCpu, tgtC, dt, instantUp, s);
            _curGpu = Step(_curGpu, tgtG, dt, instantUp, s);
            CpuPct = (int)Math.Round(_curCpu);
            GpuPct = (int)Math.Round(_curGpu);
            if (midOn) { _curMid = Step(_curMid, tgtM, dt, instantUp, s); MidPct = (int)Math.Round(_curMid); }
            else { _curMid = -1; MidPct = 0; }

            string head = "Effective temp " + t.ToString("0") + "C -> CPU fan " + CpuPct + "% (target " + tgtC + "%), GPU fan " + GpuPct + "% (target " + tgtG + "%)"
                + (midOn ? ", mid fan " + MidPct + "% (target " + tgtM + "%)" : "")
                + (sudden ? " [sudden load]" : "") + (safety ? " [SAFETY]" : "");
            if (!s.FanWritesEnabled) return head + " (preview only - writes off)";

            bool changed = Math.Abs(CpuPct - _lastCpu) >= 3 || Math.Abs(GpuPct - _lastGpu) >= 3
                || (midOn && Math.Abs(MidPct - _lastMid) >= 3)
                || (CpuPct == 100) != (_lastCpu == 100) || (GpuPct == 100) != (_lastGpu == 100)
                || double.IsNaN(_lastWriteT) || Math.Abs(t - _lastWriteT) >= 4;
            bool stale = (now - _lastWrite).TotalSeconds > 20;
            if (!changed && !stale) return head + " (holding)";

            if (dry)
            {
                if (changed) Log.Info("[DRYRUN] Would write fan curves: CPU " + CpuPct + "%, GPU " + GpuPct + "%" + (midOn ? ", mid " + MidPct + "%" : "") + " at " + t.ToString("0") + "C");
                _lastCpu = CpuPct; _lastGpu = GpuPct; _lastMid = MidPct; _lastWrite = now; _lastWriteT = t;
                return head + " (dry run)";
            }
            if (!acpi.TryOpen()) return head + " (ATKACPI unavailable)";
            if (!_tookOver)
            {
                _savedMode = acpi.DeviceGet(AsusAcpi.DEV_PERF_MODE);
                Log.Info("Fan takeover; saved performance mode " + _savedMode);
            }
            int r1 = acpi.DeviceSet(AsusAcpi.DEV_CPU_FAN_CURVE, Failsafe(CpuPct, t));
            int r2 = acpi.DeviceSet(AsusAcpi.DEV_GPU_FAN_CURVE, Failsafe(GpuPct, t));
            if (r1 == 1 && r2 == 1)
            {
                _tookOver = true;
                _failures = 0;
                string midNote = "";
                if (midOn)
                {
                    int r3 = acpi.DeviceSet(AsusAcpi.DEV_MID_FAN_CURVE, Failsafe(MidPct, tMid));
                    if (r3 == 1) { _midFailures = 0; _lastMid = MidPct; }
                    else
                    {
                        _midFailures++;
                        midNote = " (mid fan write failed)";
                        Log.Warn("Mid fan write failed (result " + r3 + ") attempt " + _midFailures);
                        if (_midFailures >= 3) { Log.Error("Disabling mid fan writes after 3 failures"); s.MidFanEnabled = false; }
                    }
                }
                _lastCpu = CpuPct; _lastGpu = GpuPct; _lastWrite = now; _lastWriteT = t;
                if (changed) Log.Info("Fan curves written: CPU " + CpuPct + "%, GPU " + GpuPct + "%" + (midOn ? ", mid " + MidPct + "%" : "") + " at " + t.ToString("0") + "C");
                return head + " (applied)" + midNote;
            }
            _failures++;
            Log.Error("Fan write failed (cpu=" + r1 + ", gpu=" + r2 + ") attempt " + _failures);
            if (_failures >= 3)
            {
                Log.Error("Disabling fan writes after 3 failures; restoring firmware control");
                s.FanWritesEnabled = false;
                Restore(acpi, false);
            }
            return head + " (write failed)";
        }

        // Flat at the applied percentage up to 8C above the current temperature,
        // then rising steeply. If the app dies, the firmware still ramps the fans up.
        static byte[] Failsafe(int pct, double effTemp)
        {
            var d = new byte[16];
            double knee = effTemp + 8;
            for (int i = 0; i < 8; i++)
            {
                d[i] = TempPoints[i];
                double p = TempPoints[i] <= knee ? pct : pct + (TempPoints[i] - knee) * 6;
                d[8 + i] = (byte)Math.Max(0, Math.Min(100, (int)p));
            }
            return d;
        }

        void Reset(AsusAcpi acpi, bool dry)
        {
            _curCpu = -1; _curGpu = -1; _curMid = -1;
            _lastT = double.NaN; _lastWriteT = double.NaN;
            _smCpu = double.NaN; _smGpu = double.NaN;
            _lastTick = DateTime.MinValue;
            Restore(acpi, dry);
        }

        public void Restore(AsusAcpi acpi, bool dry)
        {
            if (!_tookOver) return;
            _tookOver = false;
            _lastCpu = -100; _lastGpu = -100; _lastMid = -100;
            if (dry || _savedMode == int.MinValue || !acpi.TryOpen()) return;
            // Valid modes are 0..4 (G-Helper AsusACPI); an odd readback is not written back, Balanced is used instead.
            int mode = _savedMode >= 0 && _savedMode <= 4 ? _savedMode : 0;
            int r = acpi.DeviceSet(AsusAcpi.DEV_PERF_MODE, mode);
            Log.Info("Fans returned to firmware curves (mode " + mode + (mode != _savedMode ? ", read " + _savedMode : "") + ", result " + r + ")");
        }
    }
}
