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
    static class Nvml
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Util
        {
            public uint Gpu;
            public uint Memory;
        }

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
        public static extern int Init();
        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")]
        public static extern int Shutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
        public static extern int GetHandle(uint index, out IntPtr device);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")]
        public static extern int GetUtil(IntPtr device, out Util util);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
        public static extern int GetTemp(IntPtr device, int sensor, out uint temp);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage")]
        public static extern int GetPower(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetEnforcedPowerLimit")]
        public static extern int GetPowerLimit(IntPtr device, out uint milliwatts);
    }

    // Temperatures a sensor can really report. Anything outside (NVML or nvidia-smi have reported values like 500000 °C
    // right after a wake or while the driver resets) is treated as "no reading", never as heat.
    public static class TempSanity
    {
        public const double Min = 1, Max = 125;
        public static bool Plausible(double t) { return !double.IsNaN(t) && !double.IsInfinity(t) && t >= Min && t <= Max; }

        static readonly System.Collections.Generic.Dictionary<string, RejectLog> Logs = new System.Collections.Generic.Dictionary<string, RejectLog>();

        // The reading if it is possible, otherwise NaN; a rejected reading is written to the log (see RejectLog).
        public static double Check(string source, double raw)
        {
            if (Plausible(raw) || double.IsNaN(raw)) return raw;
            For(source).Write("rejected " + source + " reading " + raw.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)
                + " °C (outside " + Min + "-" + Max + " °C); used as no reading");
            return double.NaN;
        }

        internal static RejectLog For(string source)
        {
            lock (Logs)
            {
                RejectLog l;
                if (!Logs.TryGetValue(source, out l)) Logs[source] = l = new RejectLog(source);
                return l;
            }
        }
    }

    // Writes rejected sensor readings to the log one by one. After 20 in 10 minutes from one source, further ones are only
    // counted and summed up in one line when the 10 minutes are over, so a sensor stuck on nonsense cannot flood the log.
    public sealed class RejectLog
    {
        const int Limit = 20;
        readonly string _source;
        readonly object _gate = new object();
        DateTime _windowStart = DateTime.MinValue;
        int _logged, _suppressed;
        string _last = "";

        public RejectLog(string source) { _source = source; }

        public void Write(string text)
        {
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                if (now - _windowStart >= TimeSpan.FromMinutes(10))
                {
                    if (_suppressed > 0) Log.Warn("Sensors: " + _suppressed + " more " + _source + " readings were rejected in 10 minutes; the last: " + _last);
                    _suppressed = 0;
                    _windowStart = now;
                    _logged = 0;
                }
                if (_logged < Limit)
                {
                    _logged++;
                    Log.Warn("Sensors: " + text + (_logged == Limit ? " (" + Limit + " in 10 minutes: further " + _source + " rejections are counted and summed up)" : ""));
                    return;
                }
                _suppressed++;
                _last = text;
            }
        }
    }

    // Removes single glitches from a temperature series: a value outside TempSanity is dropped (NaN), and a jump of more
    // than MaxJump degrees from the last accepted value is held back for up to two polls. If the new level stays, it is
    // taken (a real fast rise is only delayed by two polls; the fan failsafe in the firmware covers that time).
    public sealed class TempFilter
    {
        const double MaxJump = 25;
        readonly string _name;
        double _last = double.NaN;
        int _held;
        readonly RejectLog _log;

        public TempFilter(string name) { _name = name; _log = TempSanity.For(name + " (filter)"); }

        DateTime _lastAt = DateTime.MinValue, _callAt = DateTime.MinValue;
        // Seconds between the last two calls (about the poll interval), 0 before the second call.
        double _pollSeconds;

        public double Accept(double raw)
        {
            var now = DateTime.UtcNow;
            // After a gap (sleep, the NVIDIA GPU off in Eco, a missing reading) the old value says nothing about now. A gap is
            // over 15 s or over three polls, so a long polling interval (up to 60 s) does not count every poll as a gap.
            double gap = Math.Max(15, 3 * _pollSeconds);
            if (_callAt != DateTime.MinValue)
            {
                double d = (now - _callAt).TotalSeconds;
                if (d > 0 && d <= 180) _pollSeconds = d;
            }
            _callAt = now;
            if ((now - _lastAt).TotalSeconds > gap) { _last = double.NaN; _held = 0; }
            if (!TempSanity.Plausible(raw))
            {
                if (!double.IsNaN(raw)) Warn("rejected " + _name + " reading " + raw.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C (outside " + TempSanity.Min + "-" + TempSanity.Max + " °C); used as no reading");
                _last = double.NaN;
                _held = 0;
                return double.NaN;
            }
            if (!double.IsNaN(_last) && Math.Abs(raw - _last) > MaxJump && _held < 2)
            {
                _held++;
                // A held reading is still a reading: the series has no gap.
                _lastAt = now;
                Warn("rejected " + _name + " reading " + raw.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C (jump from " + _last.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C, held back " + _held + " of 2); kept " + _last.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " °C");
                return _last;
            }
            _held = 0;
            _last = raw;
            _lastAt = now;
            return raw;
        }

        void Warn(string text) { _log.Write(text); }
    }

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
                    if (Nvml.Init() != 0) { _nvmlBad = true; Log.Info("GPU sensor: NVML is not available, using nvidia-smi"); return false; }
                    if (Nvml.GetHandle(0, out _nvmlDev) != 0) { _nvmlBad = true; Log.Info("GPU sensor: NVML found no GPU, using nvidia-smi"); return false; }
                    _nvmlInit = true;
                    Log.Info("GPU sensor: using NVML (no nvidia-smi process on every read)");
                }
                Nvml.Util u;
                uint t;
                if (Nvml.GetUtil(_nvmlDev, out u) != 0 || Nvml.GetTemp(_nvmlDev, 0, out t) != 0)
                {
                    // Start again from Init after the back-off (Shutdown keeps NVML's init count balanced). This poll still
                    // tries nvidia-smi once.
                    _nvmlInit = false;
                    try { Nvml.Shutdown(); } catch { }
                    _nvmlRetryAt = DateTime.UtcNow.AddSeconds(NvmlRetrySeconds);
                    if (!_nvmlFailLogged) { _nvmlFailLogged = true; Log.Info("GPU sensor: NVML read failed; trying it again every " + NvmlRetrySeconds + " s (no nvidia-smi in between)"); }
                    return false;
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

        public GpuReading ReadGpu()
        {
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
