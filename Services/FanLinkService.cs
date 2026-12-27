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
    // Handing the fans back (Restore) undoes RogControl's own curve writes, so it also runs in dry run and while the fan self-test lock is on.
    public class FanLinkService
    {
        // Raised after the service itself switches off FanWritesEnabled or MidFanEnabled (repeated write failures).
        public event Action SafetyDisabled;
        readonly object _sync = new object();
        bool _safetyChanged;
        static readonly byte[] TempPoints = { 30, 40, 50, 60, 70, 80, 90, 100 };
        double _curCpu = -1, _curGpu = -1, _curMid = -1;
        double _lastT = double.NaN, _lastWriteT = double.NaN;
        double _smCpu = double.NaN, _smGpu = double.NaN;
        DateTime _lastTick = DateTime.MinValue;
        int _lastCpu = -100, _lastGpu = -100, _lastMid = -100;
        DateTime _lastWrite = DateTime.MinValue;
        bool _tookOver, _midTouched;
        int _failures, _midFailures, _restoreFailures;
        // Written before the first fan curve and deleted once the firmware has its fans back: the next start hands back what a
        // crash left behind. The mode is only written again, so it does no harm when Windows was restarted in between.
        bool _markRead;
        // Restore gave up: the last curve may still be in use.
        bool _lost;
        static string MarkPath { get { return System.IO.Path.Combine(Log.Dir, "fans-taken.txt"); } }

        void ReadMark()
        {
            if (_markRead) return;
            _markRead = true;
            try
            {
                if (!System.IO.File.Exists(MarkPath)) return;
                _tookOver = true;
                _midTouched = System.IO.File.ReadAllText(MarkPath).Contains("mid");
                Log.Info("RogControl's fan curves from the last session were not handed back to the firmware (it ended unexpectedly)");
            }
            catch (Exception ex) { Log.Warn("Fan takeover note not readable: " + ex.Message); }
        }

        static void Mark(bool mid)
        {
            try { ConfigService.WriteAtomic(MarkPath, mid ? "cpu gpu mid" : "cpu gpu"); }
            catch (Exception ex) { Log.Warn("Fan takeover not noted; after a crash the last fan curve could stay until Windows restarts: " + ex.Message); }
        }

        static void Unmark()
        {
            try { System.IO.File.Delete(MarkPath); }
            catch (Exception ex) { Log.Warn("Fan takeover note not deleted: " + ex.Message); }
        }
        public double EffectiveTemp = double.NaN;
        public int CpuPct, GpuPct, MidPct;
        public bool MidSupported;

        // Limits for values from settings.json or a profile, applied where they are used (AppSettings.Normalize clamps too).
        public static int SafetyTemp(AppSettings s) { return Math.Max(60, Math.Min(95, s.FanSafetyTemp)); }
        public static FanPoint ClampPoint(FanPoint p) { return new FanPoint { Temp = Math.Max(0, Math.Min(110, p.Temp)), Percent = Math.Max(0, Math.Min(100, p.Percent)) }; }

        public static int Interp(List<FanPoint> curve, double t)
        {
            if (curve == null) return 50;
            var c = curve.Where(p => p != null).Select(ClampPoint).OrderBy(p => p.Temp).ToList();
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
            string r;
            bool raise;
            lock (_sync)
            {
                ReadMark();
                r = TickCore(cpuT, gpuT, s, acpi, dry);
                raise = _safetyChanged;
                _safetyChanged = false;
            }
            if (raise) { var h = SafetyDisabled; if (h != null) h(); }
            return r;
        }

        // dry is also true while the fan self-test lock is on.
        string TickCore(double cpuT, double gpuT, AppSettings s, AsusAcpi acpi, bool dry)
        {
            if (!s.FanLinkEnabled) { Reset(acpi, dry); return "Linked fans disabled (firmware control)"; }
            // Checked again where the fans use them: an impossible temperature means "no reading", and the firmware takes over.
            if (!TempSanity.Plausible(cpuT)) cpuT = double.NaN;
            if (!TempSanity.Plausible(gpuT)) gpuT = double.NaN;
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
            bool safety = raw >= SafetyTemp(s);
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
            else { _curMid = -1; MidPct = 0; _midFailures = 0; }

            string head = "Effective temp " + t.ToString("0") + "C -> CPU fan " + CpuPct + "% (target " + tgtC + "%), GPU fan " + GpuPct + "% (target " + tgtG + "%)"
                + (midOn ? ", mid fan " + MidPct + "% (target " + tgtM + "%)" : "")
                + (sudden ? " [sudden load]" : "") + (safety ? " [SAFETY]" : "");
            if (!s.FanWritesEnabled)
            {
                _failures = 0;
                if (_tookOver) { Log.Info("Fan writes switched off"); Restore(acpi, dry); }
                return head + " (preview only - writes off)";
            }
            if (dry && _tookOver) Restore(acpi, true);
            if (!midOn && _midTouched && _tookOver)
            {
                // Mid fan switched off: reload every firmware curve; CPU and GPU are taken over again next tick.
                Log.Info("Mid fan switched off");
                Restore(acpi, dry);
                return head + " (firmware curves restored)";
            }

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
            if (!_tookOver) Mark(false);
            int r1 = acpi.DeviceSet(AsusAcpi.DEV_CPU_FAN_CURVE, Failsafe(CpuPct, t));
            int r2 = acpi.DeviceSet(AsusAcpi.DEV_GPU_FAN_CURVE, Failsafe(GpuPct, t));
            // One accepted curve is enough to need a Restore later.
            if ((r1 == 1 || r2 == 1) && !_tookOver) { _tookOver = true; _restoreFailures = 0; Log.Info("Fan takeover (firmware curves replaced)"); }
            if (!_tookOver) Unmark();
            if (r1 == 1 && r2 == 1)
            {
                _failures = 0;
                string midNote = "";
                if (midOn)
                {
                    if (!_midTouched) Mark(true);
                    int r3 = acpi.DeviceSet(AsusAcpi.DEV_MID_FAN_CURVE, Failsafe(MidPct, tMid));
                    if (r3 == 1) { _midFailures = 0; _lastMid = MidPct; _midTouched = true; }
                    else
                    {
                        _midFailures++;
                        midNote = " (mid fan write failed)";
                        Log.Warn("Mid fan write failed (result " + r3 + ") attempt " + _midFailures);
                        if (_midFailures >= 3)
                        {
                            Log.Error("Disabling mid fan writes after 3 failures; restoring firmware curves");
                            s.MidFanEnabled = false;
                            _midFailures = 0;
                            _safetyChanged = true;
                            Restore(acpi, false);
                            return head + " (mid fan writes disabled after 3 failures)";
                        }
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
                _failures = 0;
                _safetyChanged = true;
                Restore(acpi, false);
            }
            return head + " (write failed)";
        }

        // Flat at the applied percentage up to 8C above the current temperature,
        // then rising steeply. If the app dies, the firmware still ramps the fans up.
        // From 90C up always 100%, whatever the curve or the settings say.
        const int FailsafeFullTemp = 90;
        static byte[] Failsafe(int pct, double effTemp)
        {
            var d = new byte[16];
            pct = Math.Max(0, Math.Min(100, pct));
            double knee = effTemp + 8;
            for (int i = 0; i < 8; i++)
            {
                d[i] = TempPoints[i];
                double p = TempPoints[i] >= FailsafeFullTemp ? 100 : TempPoints[i] <= knee ? pct : pct + (TempPoints[i] - knee) * 6;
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

        // Writing the performance mode again makes the firmware reload all of its fan curves.
        // Runs even when dry is true: it only undoes curves RogControl really wrote (_tookOver is set only by a real write).
        // Returns true when the firmware has the fans; false while they are still RogControl's.
        public bool Restore(AsusAcpi acpi, bool dry)
        {
            lock (_sync)
            {
                ReadMark();
                if (!_tookOver) return !_lost;
                _lastCpu = -100; _lastGpu = -100; _lastMid = -100;
                if (!acpi.TryOpen()) return false; // still taken over; tried again on the next call
                // Read now, not at takeover: the power manager may have changed the mode since.
                int read = acpi.GetMode();
                // Valid modes are 0..4 (G-Helper AsusACPI); an odd readback is not written back, Balanced is used instead.
                int mode = read >= 0 && read <= 4 ? read : 0;
                int r = acpi.SetMode(mode);
                // Tried again at once, because at exit there is no next call.
                if (r != 1) r = acpi.SetMode(mode);
                if (r != 1 && ++_restoreFailures < 5)
                {
                    Log.Warn("Handing the fans back to the firmware failed (mode " + mode + ", result " + r + ") attempt " + _restoreFailures + "; trying again on the next poll");
                    return false; // still taken over
                }
                if (r != 1) Log.Error("The firmware did not take the fans back after 5 attempts. RogControl's last fan curve may stay until Windows restarts.");
                _tookOver = false; _midTouched = false; _restoreFailures = 0;
                _lost = r != 1;
                if (_lost) return false;
                Unmark();
                Log.Info((dry ? "Dry run or fan lock on, but undoing RogControl's own fan curves: " : "")
                    + "Fans returned to firmware curves (mode " + mode + (mode != read ? ", read " + read : "") + ", result " + r + ")");
                return true;
            }
        }
    }
}
