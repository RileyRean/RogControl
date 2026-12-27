using System;
using System.Runtime.InteropServices;

namespace RogControl.Services
{
    // The power limit of a desktop NVIDIA card through NVIDIA's own management library, as Universal x86 Tuning Utility sets it
    // (Scripts/GPUs/NVIDIA/NvTuning.cs, SetPowerLimit). Only inside the range the card's driver reports. The driver forgets it at a
    // restart. Laptops are left out: there the firmware's limits count, and the drivers refuse this call.
    public static class NvidiaPower
    {
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerManagementLimitConstraints"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int GetRange(IntPtr device, out uint minMw, out uint maxMw);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerManagementDefaultLimit"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int GetDefault(IntPtr device, out uint mw);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceSetPowerManagementLimit"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int Set(IntPtr device, uint mw);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerManagementLimit"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int GetNow(IntPtr device, out uint mw);

        // The limit the card has now in watts, null when the driver does not say.
        public static int? LimitNow()
        {
            try
            {
                uint mw = 0;
                return With(d => GetNow(d, out mw)) == 0 && mw > 0 ? (int)(mw / 1000) : (int?)null;
            }
            catch (Exception ex) { Log.Debug("NVIDIA power limit not read: " + ex.Message); return null; }
        }

        // Null when the driver offers no range to choose from.
        public static NvPowerRange? Read()
        {
            try
            {
                NvPowerRange? r = null;
                With(d =>
                {
                    uint min, max, def;
                    if (GetRange(d, out min, out max) == 0 && GetDefault(d, out def) == 0) r = NvPowerRules.Fit(min, max, def);
                    return 0;
                });
                return r;
            }
            catch (Exception ex) { Log.Debug("NVIDIA power limit: " + ex.Message); return null; }
        }

        // The highest limit the driver allows, in mW; laptops answer too. Null when it does not say. For the check of a raised limit
        // (GpuPowerService).
        public static uint? MaxMw()
        {
            try
            {
                uint min = 0, max = 0;
                return With(d => GetRange(d, out min, out max)) == 0 && max > 0 ? max : (uint?)null;
            }
            catch (Exception ex) { Log.Debug("NVIDIA power limits not read: " + ex.Message); return null; }
        }

        // null = back to the card's own limit. Returns "accepted" or why not.
        public static string SetLimit(int? watts)
        {
            if (!PcInfo.Desktop) return "refused: only for desktop cards";
            var r = Read();
            if (r == null) return "the driver offers no power limit";
            int w = watts ?? r.Value.Default;
            if (w < r.Value.Min || w > r.Value.Max) return "refused: outside " + r.Value.Min + " to " + r.Value.Max + " W";
            try
            {
                int code;
                lock (NvidiaClocks.Gate) code = With(d => Set(d, (uint)w * 1000));
                return code == 0 ? "accepted" : code == 3 ? "the driver does not offer it for this card" : code == 4 ? "no permission (run as administrator)" : "failed (NVML " + code + ")";
            }
            catch (Exception ex) { return "failed: " + ex.Message; }
        }

        static int With(Func<IntPtr, int> work)
        {
            int code = Nvml.Init();
            if (code != 0) return code;
            try
            {
                IntPtr d;
                code = Nvml.GetHandle(0, out d);
                return code != 0 ? code : work(d);
            }
            finally { Nvml.Shutdown(); }
        }
    }
}
