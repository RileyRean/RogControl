using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace RogControl.Services
{
    // The graphics processors of this PC, from the list of PCI devices Windows knows. In Eco mode the NVIDIA GPU is switched off
    // and Windows does not list it as present, but it stays in this list, so Eco never makes it look missing.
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
