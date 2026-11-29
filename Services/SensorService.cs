using System;
using System.Globalization;
using LibreHardwareMonitor.Hardware;

namespace RogControl.Services
{
    public class GpuReading
    {
        public bool Ok;
        public int Util;
        public double Temp = double.NaN;
    }

    public class SensorService : IDisposable
    {
        Computer _pc;

        public SensorService()
        {
            try { _pc = new Computer { IsCpuEnabled = true }; _pc.Open(); }
            catch (Exception ex) { Log.Error("CPU sensor init failed (run as admin): " + ex.Message); _pc = null; }
        }

        public double ReadCpuTemp()
        {
            if (_pc == null) return double.NaN;
            double best = double.NaN;
            try
            {
                foreach (var hw in _pc.Hardware)
                {
                    if (hw.HardwareType != HardwareType.Cpu) continue;
                    hw.Update();
                    foreach (var s in hw.Sensors)
                    {
                        if (s.SensorType != SensorType.Temperature || !s.Value.HasValue) continue;
                        double v = s.Value.Value;
                        if (v <= 0 || v > 125) continue;
                        if (double.IsNaN(best) || v > best) best = v;
                    }
                }
            }
            catch (Exception ex) { Log.Warn("CPU temp read failed: " + ex.Message); }
            return best;
        }

        public GpuReading ReadGpu()
        {
            var r = new GpuReading();
            string o;
            int code = Proc.Run("nvidia-smi", "--query-gpu=utilization.gpu,temperature.gpu --format=csv,noheader,nounits", out o, 4000);
            if (code != 0 || string.IsNullOrWhiteSpace(o)) return r;
            try
            {
                string first = o.Split('\n')[0];
                var parts = first.Split(',');
                r.Util = int.Parse(parts[0].Trim(), CultureInfo.InvariantCulture);
                r.Temp = double.Parse(parts[1].Trim(), CultureInfo.InvariantCulture);
                r.Ok = true;
            }
            catch { }
            return r;
        }

        public void Dispose() { try { if (_pc != null) _pc.Close(); } catch { } }
    }
}