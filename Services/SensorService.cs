using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace RogControl.Services
{
    public class GpuReading
    {
        public bool Ok;
        public int Util;
        public double Temp = double.NaN;
    }

    public class CoreReading
    {
        public int Index;
        public double Load = double.NaN;
        public double Mhz = double.NaN;
        public double Temp = double.NaN;
        public double LoadSum;
        public int LoadCount;
    }

    public class CpuReading
    {
        public bool Ok;
        public double TotalLoad = double.NaN;
        public double MaxTemp = double.NaN;
        public List<CoreReading> Cores = new List<CoreReading>();
        public List<KeyValuePair<string, double>> Temps = new List<KeyValuePair<string, double>>();
    }

    public class SensorService : IDisposable
    {
        Computer _pc;
        GpuReading _gpuLast = new GpuReading();
        DateTime _gpuAt = DateTime.MinValue;
        bool _gpuWarned;

        public SensorService()
        {
            try { _pc = new Computer { IsCpuEnabled = true }; _pc.Open(); }
            catch (Exception ex) { Log.Error("CPU sensor init failed (run as admin): " + ex.Message); _pc = null; }
        }

        static bool TryCore(string name, out int idx, out bool thread)
        {
            idx = 0; thread = false;
            int c = name.IndexOf("Core #", StringComparison.OrdinalIgnoreCase);
            if (c < 0) return false;
            int i = c + 6, n = 0, digits = 0;
            while (i < name.Length && char.IsDigit(name[i])) { n = n * 10 + (name[i] - '0'); i++; digits++; }
            if (digits == 0) return false;
            idx = n;
            thread = name.IndexOf("Thread", i, StringComparison.OrdinalIgnoreCase) >= 0;
            return true;
        }

        static CoreReading Core(Dictionary<int, CoreReading> map, int idx)
        {
            CoreReading c;
            if (!map.TryGetValue(idx, out c)) { c = new CoreReading { Index = idx }; map[idx] = c; }
            return c;
        }

        public CpuReading ReadCpu()
        {
            var r = new CpuReading();
            if (_pc == null) return r;
            try
            {
                var cores = new Dictionary<int, CoreReading>();
                foreach (var hw in _pc.Hardware)
                {
                    if (hw.HardwareType != HardwareType.Cpu) continue;
                    hw.Update();
                    foreach (var s in hw.Sensors)
                    {
                        if (!s.Value.HasValue) continue;
                        double v = s.Value.Value;
                        string name = s.Name ?? "";
                        int idx; bool thread;
                        if (s.SensorType == SensorType.Temperature)
                        {
                            if (v <= 0 || v > 125 || name.IndexOf("Distance", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (double.IsNaN(r.MaxTemp) || v > r.MaxTemp) r.MaxTemp = v;
                            if (TryCore(name, out idx, out thread)) Core(cores, idx).Temp = v;
                            else r.Temps.Add(new KeyValuePair<string, double>(name, v));
                        }
                        else if (s.SensorType == SensorType.Load)
                        {
                            if (name == "CPU Total") r.TotalLoad = v;
                            else if (TryCore(name, out idx, out thread))
                            {
                                var c = Core(cores, idx);
                                if (thread) { c.LoadSum += v; c.LoadCount++; }
                                else c.Load = v;
                            }
                        }
                        else if (s.SensorType == SensorType.Clock)
                        {
                            if (!TryCore(name, out idx, out thread)) continue;
                            var c = Core(cores, idx);
                            bool eff = name.IndexOf("Effective", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!eff || double.IsNaN(c.Mhz)) c.Mhz = v;
                        }
                    }
                }
                foreach (var c in cores.Values)
                    if (double.IsNaN(c.Load) && c.LoadCount > 0) c.Load = c.LoadSum / c.LoadCount;
                r.Cores = cores.Values.OrderBy(c => c.Index).ToList();
                r.Ok = true;
            }
            catch (Exception ex) { Log.Warn("CPU sensor read failed: " + ex.Message); }
            return r;
        }

        public double ReadCpuTemp() { return ReadCpu().MaxTemp; }

        public GpuReading ReadGpuCached(int seconds)
        {
            if (seconds <= 0 || (DateTime.UtcNow - _gpuAt).TotalSeconds >= seconds)
            {
                _gpuLast = ReadGpu();
                _gpuAt = DateTime.UtcNow;
            }
            return _gpuLast;
        }

        public GpuReading ReadGpu()
        {
            var r = new GpuReading();
            string o;
            int code = Proc.Run("nvidia-smi", "--query-gpu=utilization.gpu,temperature.gpu --format=csv,noheader,nounits", out o, 4000);
            if (code != 0 || string.IsNullOrWhiteSpace(o))
            {
                if (!_gpuWarned) { _gpuWarned = true; Log.Warn("nvidia-smi gave no reading (exit code " + code + "): " + o); }
                return r;
            }
            try
            {
                string first = o.Split('\n')[0];
                var parts = first.Split(',');
                r.Util = int.Parse(parts[0].Trim(), CultureInfo.InvariantCulture);
                r.Temp = double.Parse(parts[1].Trim(), CultureInfo.InvariantCulture);
                r.Ok = true;
                _gpuWarned = false;
            }
            catch (Exception ex)
            {
                if (!_gpuWarned) { _gpuWarned = true; Log.Warn("Could not parse nvidia-smi output '" + o + "': " + ex.Message); }
            }
            return r;
        }

        public void Dispose() { try { if (_pc != null) _pc.Close(); } catch { } }
    }
}
