using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RogControl.Services
{
    // The graphics processors of this PC, from the list of PCI devices Windows knows. In Eco mode the NVIDIA GPU is switched off
    // and Windows does not list it as present, but it stays in this list, so Eco never makes it look missing. A desktop has no Eco;
    // there a card that was taken out would stay in the list too, so only cards that are present count.
    public sealed class GpuAdapters
    {
        const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";

        public Support Nvidia = Support.Unknown;
        // Adapters of AMD and Intel, in the processor or separate.
        public int Others;
        public List<string> Names = new List<string>();

        static volatile GpuAdapters _now;
        public static GpuAdapters Now { get { return _now ?? Refresh(); } }

        public static GpuAdapters Refresh()
        {
            var g = new GpuAdapters();
            try { g.Read(); }
            catch (Exception ex) { g.Nvidia = Support.Unknown; Log.Debug("Graphics adapters: " + ex.Message); }
            return _now = g;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);

        // The memory the AMD graphics have to themselves since the last start, in MB, as their driver wrote it into the registry.
        // Null: not reported, or two AMD adapters with different sizes. Does not wake the NVIDIA GPU.
        public static long? AmdMemoryMb()
        {
            const string Machine = @"\Registry\Machine\";
            long? found = null;
            for (uint i = 0; i < 32; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.DeviceID ?? "").IndexOf("VEN_1002", StringComparison.OrdinalIgnoreCase) < 0 || !(dd.DeviceKey ?? "").StartsWith(Machine, StringComparison.OrdinalIgnoreCase)) continue;
                using (var k = Registry.LocalMachine.OpenSubKey(dd.DeviceKey.Substring(Machine.Length)))
                {
                    object v = k == null ? null : k.GetValue("HardwareInformation.qwMemorySize");
                    long bytes = v is long ? (long)v : v is byte[] && ((byte[])v).Length >= 8 ? BitConverter.ToInt64((byte[])v, 0) : 0;
                    if (bytes <= 0) continue;
                    long mb = bytes / (1024 * 1024);
                    if (found.HasValue && found != mb) return null;
                    found = mb;
                }
            }
            return found;
        }

        // Which adapters drive a screen now: the NVIDIA GPU, another one. Does not wake the GPU.
        public static void Screens(out bool nvidia, out bool other)
        {
            const int AttachedToDesktop = 1;
            nvidia = other = false;
            for (uint i = 0; i < 32; i++)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                if ((dd.StateFlags & AttachedToDesktop) == 0) continue;
                string id = dd.DeviceID ?? "";
                if (id.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0) nvidia = true;
                else if (id.IndexOf("VEN_1002", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("VEN_8086", StringComparison.OrdinalIgnoreCase) >= 0) other = true;
            }
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
        static extern int CM_Locate_DevNode(out uint inst, string id, uint flags);

        static bool Present(string id)
        {
            uint inst;
            // CR_NO_SUCH_DEVNODE (13): known to Windows, but not in the PC now. Any other error proves nothing.
            try { return CM_Locate_DevNode(out inst, id, 0) != 13; }
            catch { return true; }
        }

        void Read()
        {
            using (var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI"))
            {
                if (pci == null) return;
                bool nvidia = false;
                foreach (var id in pci.GetSubKeyNames())
                {
                    bool nv = id.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase);
                    if (!nv && !id.StartsWith("VEN_1002", StringComparison.OrdinalIgnoreCase) && !id.StartsWith("VEN_8086", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var dev = pci.OpenSubKey(id))
                        foreach (var inst in dev == null ? new string[0] : dev.GetSubKeyNames())
                            using (var k = dev.OpenSubKey(inst))
                            {
                                if (k == null || !string.Equals(k.GetValue("ClassGUID") as string, DisplayClass, StringComparison.OrdinalIgnoreCase)) continue;
                                if (PcInfo.Desktop && !Present("PCI\\" + id + "\\" + inst)) continue;
                                if (nv) nvidia = true; else Others++;
                                // '@oem12.inf,%name%;NVIDIA GeForce ...': the name is the last part.
                                string name = ((k.GetValue("DeviceDesc") as string) ?? "").Split(';').Last().Trim();
                                if (name.Length > 0 && !Names.Contains(name)) Names.Add(name);
                            }
                }
                Nvidia = nvidia ? Support.Yes : Support.No;
            }
        }
    }
}
