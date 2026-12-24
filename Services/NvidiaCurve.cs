using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using NvAPIWrapper;
using NvAPIWrapper.GPU;

namespace RogControl.Services
{
    // What the driver answers about the voltage/clock table of the NVIDIA GPU.
    public sealed class CurveReading
    {
        public string Gpu = "", Driver = "";
        public List<VfPoint> Points;
        public string Error;    // null when Points can be used
    }

    // Reads and writes the clock offsets of the GPU's voltage/clock table through private NVAPI calls, the ones curve editors such
    // as MSI Afterburner use. NVIDIA does not document them, so a driver update can break them; every answer is checked before it
    // is used. Function ids from GpuCurveLab (src/NvCurve.cs) and nvtune (src/win/nvapi_private.h), table layout in VfTables.
    // There is no call here that writes a voltage. The driver forgets the offsets when it restarts. Every call wakes a sleeping GPU.
    public static class NvidiaCurve
    {
        const uint GetInfo = 0x507B4B59, GetStatus = 0x21537AD4, GetControl = 0x23F1B133, SetControl = 0x0733E009, GetVoltage = 0x465F9BCF;

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int TableCall(IntPtr gpu, [In, Out] byte[] table);

        static void Call(uint id, IntPtr gpu, byte[] table, string what)
        {
            var p = QueryInterface(id);
            if (p == IntPtr.Zero) throw new InvalidOperationException("this driver has no call to " + what);
            int r = Marshal.GetDelegateForFunctionPointer<TableCall>(p)(gpu, table);
            if (r != 0) throw new InvalidOperationException("the driver refused to " + what + " (" + r + (r == -9 ? ", another table layout" : r == -137 ? ", needs administrator rights" : "") + ")");
        }

        // The laptop's own GPU first, so an external one never gets its curve.
        static PhysicalGPU Gpu()
        {
            NVIDIA.Initialize();
            var all = PhysicalGPU.GetPhysicalGPUs();
            return all.FirstOrDefault(g => g.SystemType == NvAPIWrapper.Native.GPU.SystemType.Laptop) ?? all.FirstOrDefault();
        }

        static void Tables(IntPtr gpu, out byte[] info, out byte[] status, out byte[] control)
        {
            info = VfTables.New(VfTables.InfoSize);
            Call(GetInfo, gpu, info, "list the curve");
            status = VfTables.New(VfTables.StatusSize, info);
            Call(GetStatus, gpu, status, "read the curve");
            control = VfTables.New(VfTables.ControlSize, info);
            Call(GetControl, gpu, control, "read the clock offsets");
        }

        public static CurveReading Read()
        {
            var r = new CurveReading();
            try
            {
                lock (NvidiaClocks.Gate)
                {
                    var gpu = Gpu();
                    if (gpu == null) { r.Error = "no NVIDIA GPU answered"; return r; }
                    r.Gpu = gpu.FullName;
                    r.Driver = NVIDIA.DriverVersion.ToString();
                    // The generations the table layout is known for. Older ones count the offsets in other units.
                    if (r.Gpu.IndexOf("RTX", StringComparison.OrdinalIgnoreCase) < 0) { r.Error = "only GeForce RTX GPUs are supported, this is " + r.Gpu; return r; }
                    byte[] info, status, control;
                    Tables(gpu.Handle.MemoryAddress, out info, out status, out control);
                    r.Points = VfTables.Read(info, status, control);
                }
                if (!GpuCurveRules.Plausible(r.Points)) r.Error = "the driver's answer does not look like a curve; a driver update may have changed it";
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        // Writes the offset of every step (slot -> MHz) and reads them back. The caller has checked them with GpuCurveRules.Allowed;
        // null sets every step back to stock. Returns null, or why it did not work.
        static string Write(IDictionary<int, int> offsets)
        {
            try
            {
                lock (NvidiaClocks.Gate)
                {
                    var gpu = Gpu();
                    if (gpu == null) return "no NVIDIA GPU answered";
                    byte[] info, status, control;
                    Tables(gpu.Handle.MemoryAddress, out info, out status, out control);
                    var steps = VfTables.Read(info, status, control);
                    if (!GpuCurveRules.Plausible(steps)) return "the driver's answer does not look like a curve";
                    var send = offsets ?? steps.ToDictionary(p => p.Slot, p => 0);
                    if (steps.Count != send.Count || steps.Any(p => !send.ContainsKey(p.Slot))) return "the steps of the curve have changed";
                    VfTables.SetOffsets(info, status, control, send);
                    Call(SetControl, gpu.Handle.MemoryAddress, control, "write the clock offsets");
                    System.Threading.Thread.Sleep(200);
                    Tables(gpu.Handle.MemoryAddress, out info, out status, out control);
                    return GpuCurveRules.StillThere(send, VfTables.Read(info, status, control)) ? null : "the driver did not keep the values";
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static string Reset() { return Write(null); }

        // stock: the clocks the offsets were worked out from, top: the highest clock of the curve.
        public static string Send(IDictionary<int, int> offsets, IList<VfPoint> stock, int top)
        {
            if (!GpuCurveRules.Allowed(offsets, stock, top)) return "refused: a step is outside the allowed range";
            return Write(offsets);
        }

        // The core voltage and clock now, 0 when not known. Only reads.
        public static void Now(out int mv, out int mhz)
        {
            mv = mhz = 0;
            try
            {
                lock (NvidiaClocks.Gate)
                {
                    var gpu = Gpu();
                    if (gpu == null) return;
                    var volt = VfTables.New(VfTables.VoltSize);
                    Call(GetVoltage, gpu.Handle.MemoryAddress, volt, "read the voltage");
                    mhz = (int)(gpu.CurrentClockFrequencies.GraphicsClock.Frequency / 1000);
                    mv = VfTables.VoltageMv(volt);
                }
            }
            catch (Exception ex) { Log.Debug("GPU voltage not read: " + ex.Message); }
        }
    }
}
