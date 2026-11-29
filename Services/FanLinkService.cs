using System;
using System.Collections.Generic;
using System.Linq;
using RogControl.Models;

namespace RogControl.Services
{
    // Both fans follow max(CPU temp, GPU temp); each fan keeps its own curve.
    // Implementation: the firmware fan curves are rewritten as flat curves at the computed percentage.
    public class FanLinkService
    {
        static readonly byte[] TempPoints = { 30, 40, 50, 60, 70, 80, 90, 100 };
        int _lastCpu = -100, _lastGpu = -100;
        DateTime _lastWrite = DateTime.MinValue;
        bool _tookOver;
        int _savedMode = int.MinValue;
        int _failures;
        public double EffectiveTemp = double.NaN;
        public int CpuPct, GpuPct;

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
                    double f = (t - c[i].Temp) / (double)(c[i + 1].Temp - c[i].Temp);
                    return (int)Math.Round(c[i].Percent + f * (c[i + 1].Percent - c[i].Percent));
                }
            }
            return 50;
        }

        public string Tick(double cpuT, double gpuT, AppSettings s, AsusAcpi acpi, bool dry)
        {
            if (!s.FanLinkEnabled) { Restore(acpi, dry); return "Linked fans disabled (firmware control)"; }
            bool hasC = !double.IsNaN(cpuT), hasG = !double.IsNaN(gpuT);
            if (!hasC && !hasG) { Restore(acpi, dry); return "No temperature readings - firmware control"; }
            double t = Math.Max(hasC ? cpuT : -1, hasG ? gpuT : -1);
            EffectiveTemp = t;
            CpuPct = Interp(s.CpuFanCurve, t);
            GpuPct = Interp(s.GpuFanCurve, t);
            if (t >= s.FanSafetyTemp) { CpuPct = 100; GpuPct = 100; }

            string head = "Effective temp " + t.ToString("0") + "C -> CPU fan " + CpuPct + "%, GPU fan " + GpuPct + "%";
            if (!s.FanWritesEnabled) return head + " (preview only - writes off)";

            bool changed = Math.Abs(CpuPct - _lastCpu) >= 3 || Math.Abs(GpuPct - _lastGpu) >= 3 || CpuPct == 100 != (_lastCpu == 100);
            bool stale = (DateTime.Now - _lastWrite).TotalSeconds > 20;
            if (!changed && !stale) return head + " (holding)";

            if (dry)
            {
                if (changed) Log.Info("[DRYRUN] Would write fan curves: CPU " + CpuPct + "%, GPU " + GpuPct + "% at " + t.ToString("0") + "C");
                _lastCpu = CpuPct; _lastGpu = GpuPct; _lastWrite = DateTime.Now;
                return head + " (dry run)";
            }
            if (!acpi.TryOpen()) return head + " (ATKACPI unavailable)";
            if (!_tookOver) { _savedMode = acpi.DeviceGet(AsusAcpi.DEV_PERF_MODE); Log.Info("Fan takeover; saved performance mode " + _savedMode); }
            int r1 = acpi.DeviceSet(AsusAcpi.DEV_CPU_FAN_CURVE, Flat(CpuPct));
            int r2 = acpi.DeviceSet(AsusAcpi.DEV_GPU_FAN_CURVE, Flat(GpuPct));
            if (r1 == 1 && r2 == 1)
            {
                _tookOver = true; _failures = 0;
                _lastCpu = CpuPct; _lastGpu = GpuPct; _lastWrite = DateTime.Now;
                if (changed) Log.Info("Fan curves written: CPU " + CpuPct + "%, GPU " + GpuPct + "% at " + t.ToString("0") + "C");
                return head + " (applied)";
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

        static byte[] Flat(int pct)
        {
            var d = new byte[16];
            for (int i = 0; i < 8; i++) { d[i] = TempPoints[i]; d[8 + i] = (byte)Math.Max(0, Math.Min(100, pct)); }
            return d;
        }

        public void Restore(AsusAcpi acpi, bool dry)
        {
            if (!_tookOver) return;
            _tookOver = false; _lastCpu = _lastGpu = -100;
            if (dry || _savedMode == int.MinValue || !acpi.TryOpen()) return;
            int r = acpi.DeviceSet(AsusAcpi.DEV_PERF_MODE, _savedMode);
            Log.Info("Fans returned to firmware curves (mode " + _savedMode + ", result " + r + ")");
        }
    }
}