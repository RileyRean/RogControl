using System;
using System.Diagnostics;
using System.Linq;
using NvAPIWrapper;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;

namespace RogControl.Services
{
    // Clock offsets and the core clock limit of the NVIDIA GPU, the way G-Helper sets them (Gpu/NVidia/NvidiaGpuControl.cs):
    // offsets through NVAPI (NvAPIWrapper.Net), the limit with 'nvidia-smi -lgc'. The driver keeps them until Windows or the
    // driver restarts, or the GPU is switched off (Eco). Every call wakes a sleeping GPU, so nothing here runs on a timer.
    public static class NvidiaClocks
    {
        // The name of the NVIDIA GPU as Windows lists it ("" when there is none). Does not wake the GPU.
        public static string Name { get { return GpuAdapters.Now.Names.FirstOrDefault(n => n.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) ?? ""; } }

        // One NVIDIA write at a time: the clocks and the undervolt curve (NvidiaCurve) change the same table in the driver.
        internal static readonly object Gate = new object();
        // Set by GpuCurveService while its curve is in the driver. A core offset would replace it, so none is sent meanwhile.
        public static volatile bool CurveInUse;
        // Every P-state write clears the curve, also one that only sets the memory (GpuCurveLab, nvtune).
        public static event Action CurveCleared;
        // The clock limit of the user and the one at the top of the curve: the lower one counts.
        // 0 = none.
        static volatile int _limit, _curveLimit;

        // Eco has switched the GPU off and the limits with it. Without this an old one would come back with the next limit sent.
        public static void ForgetLimit() { _limit = 0; }
        public static void ForgetCurveLimit() { _curveLimit = 0; }

        // The GPU of the laptop, or the card of a desktop (the same choice as NvidiaCurve).
        static PhysicalGPU Gpu()
        {
            NVIDIA.Initialize();
            var all = PhysicalGPU.GetPhysicalGPUs();
            return all.FirstOrDefault(g => g.SystemType == SystemType.Laptop) ?? all.FirstOrDefault();
        }

        // null = leave that clock as it is. Returns "accepted" or why not.
        public static string SetOffsets(int? core, int? memory)
        {
            if (CurveInUse) core = null;
            if (!core.HasValue && !memory.HasValue) return "nothing to set";
            try
            {
                lock (Gate)
                {
                    var gpu = Gpu();
                    if (gpu == null) return "no NVIDIA GPU answered";
                    if (!NvClockRules.Allowed(gpu.FullName, core, memory)) return "refused: outside the range for " + gpu.FullName;
                    var clocks = new[] { Entry(PublicClockDomain.Graphics, core), Entry(PublicClockDomain.Memory, memory) }.Where(c => c.HasValue).Select(c => c.Value).ToArray();
                    // No voltage entry, on purpose: only clock speeds are ever sent.
                    var state = new PerformanceStates20InfoV1.PerformanceState20(PerformanceStateId.P0_3DPerformance, clocks, new PerformanceStates20BaseVoltageEntryV1[0]);
                    GPUApi.SetPerformanceStates20(gpu.Handle, new PerformanceStates20InfoV1(new[] { state }, (uint)clocks.Length, 0));
                    if (CurveInUse) CurveCleared?.Invoke();
                }
                return "accepted";
            }
            catch (Exception ex) { return "failed: " + ex.Message; }
        }

        // The offsets {core, memory} in MHz the driver has now, null when it does not say. Wakes a sleeping GPU: ask only while it works.
        public static int[] OffsetsNow()
        {
            try
            {
                lock (Gate)
                {
                    var gpu = Gpu();
                    if (gpu == null) return null;
                    NvAPIWrapper.Native.Interfaces.GPU.IPerformanceStates20ClockEntry[] clocks;
                    if (!GPUApi.GetPerformanceStates20(gpu.Handle).Clocks.TryGetValue(PerformanceStateId.P0_3DPerformance, out clocks)) return null;
                    Func<PublicClockDomain, int> of = d => clocks.Where(c => c.DomainId == d).Select(c => c.FrequencyDeltaInkHz.DeltaValue / 1000).FirstOrDefault();
                    return new[] { of(PublicClockDomain.Graphics), of(PublicClockDomain.Memory) };
                }
            }
            catch (Exception ex) { Log.Debug("NVIDIA clock offsets not read: " + ex.Message); return null; }
        }

        static PerformanceStates20ClockEntryV1? Entry(PublicClockDomain domain, int? mhz)
        {
            return mhz.HasValue ? new PerformanceStates20ClockEntryV1(domain, new PerformanceStates20ParameterDelta(mhz.Value * 1000)) : (PerformanceStates20ClockEntryV1?)null;
        }

        // null removes the limit.
        public static string SetLimit(int? mhz)
        {
            if (mhz.HasValue && !NvClockRules.LimitAllowed(mhz.Value)) return "refused: outside " + NvClockRules.LimitMin + " to " + NvClockRules.LimitMax + " MHz";
            lock (Gate) { _limit = mhz ?? 0; return SendLimit(); }
        }

        // The limit at the top of the undervolt curve, null when the curve is gone.
        public static string SetCurveLimit(int? mhz)
        {
            if (mhz.HasValue && !NvClockRules.LimitAllowed(mhz.Value)) return "refused: outside " + NvClockRules.LimitMin + " to " + NvClockRules.LimitMax + " MHz";
            lock (Gate) { _curveLimit = mhz ?? 0; return SendLimit(); }
        }

        static string SendLimit()
        {
            int mhz = _limit > 0 && _curveLimit > 0 ? Math.Min(_limit, _curveLimit) : Math.Max(_limit, _curveLimit);
            string o;
            int c = Proc.Run("nvidia-smi", mhz > 0 ? "-lgc 0," + mhz : "-rgc", out o, 15000);
            return c == 0 ? "accepted" : "failed (" + c + "): " + o;
        }

        // Closes the programs that use the NVIDIA GPU (Eco cannot switch it off while they do). A program is asked to close first
        // and ended after 3 seconds. Windows' own processes are left alone (GpuAppRules).
        public static void CloseApps()
        {
            try
            {
                var gpu = Gpu();
                if (gpu == null) return;
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var apps = gpu.GetActiveApplications().Where(p => { try { return GpuAppRules.MayClose(p.ProcessName, p.SessionId, PathOf(p), windows); } catch { return false; } }).ToList();
                foreach (var p in apps) { try { p.CloseMainWindow(); } catch { } }
                var until = DateTime.UtcNow.AddSeconds(3);
                foreach (var p in apps)
                {
                    string name = "?";
                    try
                    {
                        name = p.ProcessName;
                        bool closed = p.WaitForExit((int)Math.Max(1, (until - DateTime.UtcNow).TotalMilliseconds));
                        if (!closed) p.Kill();
                        Log.Info("Eco: " + name + (closed ? " closed" : " ended") + ", because it used the NVIDIA GPU");
                    }
                    catch (Exception ex) { Log.Warn("Eco: " + name + " could not be closed: " + ex.Message); }
                    finally { p.Dispose(); }
                }
            }
            catch (Exception ex) { Log.Warn("Eco: the programs on the NVIDIA GPU could not be listed: " + ex.Message); }
        }

        static string PathOf(Process p) { try { return p.MainModule.FileName; } catch { return null; } }
    }
}
