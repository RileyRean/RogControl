using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace RogControl.Services
{
    public class GpuReading
    {
        public bool Ok;
        public int Util;
        public double Temp = double.NaN;
        // Board power draw and the power limit the driver enforces right now, in watts (NaN when not reported).
        public double PowerW = double.NaN;
        public double LimitW = double.NaN;
    }

    public class CoreReading
    {
        public int Index;
        public double Load = double.NaN;
        public double Mhz = double.NaN;
        public double Temp = double.NaN;
        // Power of this core in watts ('Core #n (SMU)' on AMD), NaN when not reported.
        public double Watts = double.NaN;
        public double LoadSum;
        public int LoadCount;
        // Load of each logical core (thread) of this physical core, keyed by thread number (1, 2, ...).
        public Dictionary<int, double> ThreadLoads = new Dictionary<int, double>();
    }

    public class CpuReading
    {
        public bool Ok;
        public double TotalLoad = double.NaN;
        public double MaxTemp = double.NaN;
        // CPU package power in watts (NaN when not reported).
        public double PackageW = double.NaN;
        public List<CoreReading> Cores = new List<CoreReading>();
        public List<KeyValuePair<string, double>> Temps = new List<KeyValuePair<string, double>>();
    }

    // NVIDIA's own management library: reading it does not start a process, unlike nvidia-smi.
    // Only from System32, where the driver puts it: without a driver Windows would look in the folders of the user's PATH.
    static class Nvml
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Util
        {
            public uint Gpu;
            public uint Memory;
        }

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int Init();
        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int Shutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetHandle(uint index, out IntPtr device);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetUtil(IntPtr device, out Util util);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetTemp(IntPtr device, int sensor, out uint temp);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetPower(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetEnforcedPowerLimit"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetPowerLimit(IntPtr device, out uint milliwatts);
    }

    // TempSanity, RejectLog and TempFilter: Services/TempFilter.cs.

    public class SensorService : IDisposable
    {
        Computer _pc;
        GpuReading _gpuLast = new GpuReading();
        DateTime _gpuAt = DateTime.MinValue;
        bool _gpuWarned;
        bool _nvmlInit, _nvmlBad;
        // After an NVML read failure (GPU asleep or driver busy) NVML is tried again only after NvmlRetrySeconds; meanwhile
        // the GPU reads as 'no reading' instead of starting nvidia-smi (up to 4 s) on every poll.
        const int NvmlRetrySeconds = 30;
        DateTime _nvmlRetryAt = DateTime.MinValue;
        bool _nvmlFailLogged;
        IntPtr _nvmlDev = IntPtr.Zero;

        public SensorService()
        {
            try { _pc = new Computer { IsCpuEnabled = true }; _pc.Open(); }
            catch (Exception ex) { Log.Error("CPU sensor init failed (run as admin): " + ex.Message); _pc = null; }
        }

        // Reads 'CPU Core #3' or 'CPU Core #3 Thread #2'. thr is 0 for the physical core and the thread number for a logical core.
        static bool TryCore(string name, out int idx, out int thr)
        {
            idx = 0; thr = 0;
            int c = name.IndexOf("Core #", StringComparison.OrdinalIgnoreCase);
            if (c < 0) return false;
            int i = c + 6, n = 0, digits = 0;
            while (i < name.Length && char.IsDigit(name[i])) { n = n * 10 + (name[i] - '0'); i++; digits++; }
            if (digits == 0) return false;
            idx = n;
            int t = name.IndexOf("Thread", i, StringComparison.OrdinalIgnoreCase);
            if (t >= 0)
            {
                int j = name.IndexOf('#', t);
                int m = 0, d = 0;
                if (j >= 0)
                {
                    j++;
                    while (j < name.Length && char.IsDigit(name[j])) { m = m * 10 + (name[j] - '0'); j++; d++; }
                }
                thr = d > 0 ? Math.Max(1, m) : 1;
            }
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
                        int idx; int thr;
                        if (s.SensorType == SensorType.Temperature)
                        {
                            if (v <= 0 || name.IndexOf("Distance", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            // Above 125 °C is a broken reading, not heat: logged and skipped.
                            if (double.IsNaN(TempSanity.Check("CPU sensor '" + name + "'", v))) continue;
                            if (double.IsNaN(r.MaxTemp) || v > r.MaxTemp) r.MaxTemp = v;
                            if (TryCore(name, out idx, out thr)) Core(cores, idx).Temp = v;
                            else r.Temps.Add(new KeyValuePair<string, double>(name, v));
                        }
                        else if (s.SensorType == SensorType.Load)
                        {
                            if (name == "CPU Total") r.TotalLoad = v;
                            else if (TryCore(name, out idx, out thr))
                            {
                                var c = Core(cores, idx);
                                if (thr > 0) { c.ThreadLoads[thr] = v; c.LoadSum += v; c.LoadCount++; }
                                else c.Load = v;
                            }
                        }
                        else if (s.SensorType == SensorType.Power)
                        {
                            if (name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0 && v >= 0 && v < 1000) r.PackageW = v;
                            else if (TryCore(name, out idx, out thr) && v >= 0 && v < 200) Core(cores, idx).Watts = v;
                        }
                        else if (s.SensorType == SensorType.Clock)
                        {
                            if (!TryCore(name, out idx, out thr)) continue;
                            var c = Core(cores, idx);
                            bool eff = name.IndexOf("Effective", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!eff || double.IsNaN(c.Mhz)) c.Mhz = v;
                        }
                    }
                }
                foreach (var c in cores.Values)
                    if (double.IsNaN(c.Load) && c.LoadCount > 0) c.Load = c.LoadSum / c.LoadCount;
                r.Cores = MapToTopology(cores);
                r.Ok = true;
            }
            catch (Exception ex) { Log.Warn("CPU sensor read failed: " + ex.Message); }
            return r;
        }

        // How the sensor entries were matched to the cores Windows reports (for Diagnostics and the Self-test).
        public static string Layout = "not read yet";
        static string _layoutLogged = "";

        // LibreHardwareMonitor sometimes lists every thread as its own "CPU Core #n" (32 "cores" on a 16-core, 32-thread CPU)
        // when it cannot pair the threads of a core. Windows always knows the real layout, so the sensors are mapped onto it:
        // the result has one entry per physical core, with the loads of its threads.
        static List<CoreReading> MapToTopology(Dictionary<int, CoreReading> raw)
        {
            var list = raw.Values.OrderBy(c => c.Index).ToList();
            var topo = CpuTopology.Cores;
            int lps = topo.Sum(t => t.Threads.Count);
            string layout;
            List<CoreReading> result = list;
            if (!CpuTopology.FromWindows || list.Count == 0)
                layout = list.Count + " core entries from the sensors (Windows topology not available)";
            else if (list.Count == topo.Count)
                layout = list.Count + " cores from the sensors, matching Windows";
            else if (list.Count == lps && lps > topo.Count && list.All(c => c.ThreadLoads.Count == 0))
            {
                // Entry k (in sensor order) is Windows CPU k. Clocks may still come per physical core (fewer entries).
                int withClock = list.Count(c => !double.IsNaN(c.Mhz));
                bool clockPerCore = withClock == topo.Count;
                result = new List<CoreReading>();
                foreach (var t in topo)
                {
                    var c = new CoreReading { Index = t.Index + 1 };
                    double loadSum = 0; int loads = 0;
                    for (int j = 0; j < t.Threads.Count; j++)
                    {
                        int cpu = t.Threads[j];
                        if (cpu < 0 || cpu >= list.Count) continue;
                        var src = list[cpu];
                        c.ThreadLoads[j + 1] = src.Load;
                        if (!double.IsNaN(src.Load)) { loadSum += src.Load; loads++; }
                        if (!clockPerCore && !double.IsNaN(src.Mhz) && (double.IsNaN(c.Mhz) || src.Mhz > c.Mhz)) c.Mhz = src.Mhz;
                        if (!clockPerCore && !double.IsNaN(src.Watts)) c.Watts = (double.IsNaN(c.Watts) ? 0 : c.Watts) + src.Watts;
                        if (!double.IsNaN(src.Temp) && (double.IsNaN(c.Temp) || src.Temp > c.Temp)) c.Temp = src.Temp;
                    }
                    if (clockPerCore && t.Index < list.Count) { c.Mhz = list[t.Index].Mhz; c.Watts = list[t.Index].Watts; }
                    c.Load = loads > 0 ? loadSum / loads : double.NaN;
                    c.LoadSum = loadSum; c.LoadCount = loads;
                    result.Add(c);
                }
                layout = "the sensors list " + list.Count + " threads as cores; mapped onto the " + topo.Count + " cores and " + lps + " threads Windows reports";
            }
            else if (list.Count(c => c.ThreadLoads.Count > 0) == topo.Count)
            {
                // Loads are per core with threads, but some other sensor (clock, temperature) is numbered per thread: keep the cores.
                result = list.Where(c => c.ThreadLoads.Count > 0).ToList();
                layout = topo.Count + " cores with threads from the sensors (" + (list.Count - topo.Count) + " extra clock or temperature entries ignored)";
            }
            else
                layout = list.Count + " core entries from the sensors, but Windows reports " + topo.Count + " cores and " + lps + " threads (shown as the sensors report them)";
            Layout = layout;
            if (layout != _layoutLogged) { _layoutLogged = layout; Log.Info("CPU sensors: " + layout); }
            return result;
        }

        public double ReadCpuTemp() { return ReadCpu().MaxTemp; }

        // Set by FanExtras: true while linked fans are on. Fan control then never uses a GPU temperature older than FanGpuMaxAge seconds.
        public Func<bool> FansLinked;
        public const int FanGpuMaxAge = 5;

        public GpuReading ReadGpuCached(int seconds)
        {
            var linked = FansLinked;
            if (seconds > FanGpuMaxAge && linked != null && linked()) seconds = FanGpuMaxAge;
            if (seconds <= 0 || (DateTime.UtcNow - _gpuAt).TotalSeconds >= seconds)
            {
                _gpuLast = ReadGpu();
                _gpuAt = DateTime.UtcNow;
            }
            return _gpuLast;
        }

        // NVML is there but does not answer (GPU off in Eco at the start, asleep, or the driver is busy): try it again later. The
        // poll that got here still tries nvidia-smi once. _nvmlBad (for good) is only for a missing or unusable nvml.dll.
        bool NvmlBackOff()
        {
            _nvmlRetryAt = DateTime.UtcNow.AddSeconds(NvmlRetrySeconds);
            if (!_nvmlFailLogged) { _nvmlFailLogged = true; Log.Info("GPU sensor: NVML does not answer; trying it again every " + NvmlRetrySeconds + " s (no nvidia-smi in between)"); }
            return false;
        }

        // waiting = NVML failed a moment ago and is in its back-off: the caller returns no reading.
        bool TryNvml(GpuReading r, out bool waiting)
        {
            waiting = false;
            if (_nvmlBad) return false;
            if (DateTime.UtcNow < _nvmlRetryAt) { waiting = true; return false; }
            try
            {
                if (!_nvmlInit)
                {
                    if (Nvml.Init() != 0) return NvmlBackOff();
                    if (Nvml.GetHandle(0, out _nvmlDev) != 0) { try { Nvml.Shutdown(); } catch { } return NvmlBackOff(); }
                    _nvmlInit = true;
                    Log.Info("GPU sensor: using NVML (no nvidia-smi process on every read)");
                }
                Nvml.Util u;
                uint t;
                if (Nvml.GetUtil(_nvmlDev, out u) != 0 || Nvml.GetTemp(_nvmlDev, 0, out t) != 0)
                {
                    // Start again from Init after the back-off (Shutdown keeps NVML's init count balanced).
                    _nvmlInit = false;
                    try { Nvml.Shutdown(); } catch { }
                    return NvmlBackOff();
                }
                r.Util = (int)u.Gpu;
                r.Temp = TempSanity.Check("GPU (NVML)", t);
                uint mw;
                // Power is optional: some drivers do not report it while the GPU sleeps.
                try
                {
                    if (Nvml.GetPower(_nvmlDev, out mw) == 0) r.PowerW = mw / 1000.0;
                    if (Nvml.GetPowerLimit(_nvmlDev, out mw) == 0 && mw > 0) r.LimitW = mw / 1000.0;
                }
                catch (EntryPointNotFoundException) { }
                r.Ok = true;
                _gpuWarned = false;
                if (_nvmlFailLogged) { _nvmlFailLogged = false; Log.Info("GPU sensor: NVML answers again"); }
                return true;
            }
            catch (Exception ex)
            {
                _nvmlBad = true;
                Log.Info("GPU sensor: NVML failed (" + ex.GetType().Name + "), using nvidia-smi");
                return false;
            }
        }

        bool _otherGpuOn;

        // Graphics of AMD or Intel through LibreHardwareMonitor. Only on a PC without an NVIDIA GPU: switching this on makes the
        // library look at every GPU, which could wake an NVIDIA one. With several, the hottest and the busiest count.
        GpuReading ReadOtherGpu()
        {
            var r = new GpuReading();
            if (_pc == null) return r;
            try
            {
                if (!_otherGpuOn) { _otherGpuOn = true; _pc.IsGpuEnabled = true; Log.Info("GPU sensor: no NVIDIA GPU, using LibreHardwareMonitor"); }
                double load = double.NaN;
                foreach (var hw in _pc.Hardware)
                {
                    if (hw.HardwareType != HardwareType.GpuAmd && hw.HardwareType != HardwareType.GpuIntel) continue;
                    hw.Update();
                    foreach (var s in hw.Sensors)
                    {
                        if (!s.Value.HasValue) continue;
                        double v = s.Value.Value;
                        string name = s.Name ?? "";
                        if (s.SensorType == SensorType.Temperature && name == "GPU Core")
                        {
                            v = TempSanity.Check("GPU '" + hw.Name + "'", v);
                            if (!double.IsNaN(v) && (double.IsNaN(r.Temp) || v > r.Temp)) r.Temp = v;
                        }
                        else if (s.SensorType == SensorType.Load && (name == "GPU Core" || name == "D3D 3D")) { if (double.IsNaN(load) || v > load) load = v; }
                        else if (s.SensorType == SensorType.Power && (name == "GPU Package" || name == "GPU Core") && v >= 0 && v < 1000) { if (double.IsNaN(r.PowerW) || v > r.PowerW) r.PowerW = v; }
                    }
                }
                r.Util = double.IsNaN(load) ? 0 : (int)Math.Round(Math.Max(0, Math.Min(100, load)));
                r.Ok = !double.IsNaN(load) || !double.IsNaN(r.Temp);
            }
            catch (Exception ex) { if (!_gpuWarned) { _gpuWarned = true; Log.Warn("GPU sensor read failed: " + ex.Message); } }
            return r;
        }

        public GpuReading ReadGpu()
        {
            if (GpuAdapters.Now.Nvidia == Support.No) return ReadOtherGpu();
            var r = new GpuReading();
            bool waiting;
            if (TryNvml(r, out waiting) || waiting) return r;
            string o;
            int code = Proc.Run("nvidia-smi", "--query-gpu=utilization.gpu,temperature.gpu,power.draw,enforced.power.limit --format=csv,noheader,nounits", out o, 4000);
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
                double gt;
                r.Temp = double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gt) ? TempSanity.Check("GPU (nvidia-smi)", gt) : double.NaN;
                double w;
                if (parts.Length > 2 && double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out w)) r.PowerW = w;
                if (parts.Length > 3 && double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out w)) r.LimitW = w;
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
