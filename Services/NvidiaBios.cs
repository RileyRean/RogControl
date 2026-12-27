using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NvAPIWrapper;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;

// Ported from Druta (src/druta/registry_overrides.py: read_vbios, driver_key_for_instance, bind_target, WindowsRegistry),
// Copyright (C) 2026 Thermetery Technology Co Limited, GPL-3.0-or-later, as is this file.
namespace RogControl.Services
{
    // The graphics BIOS the NVIDIA driver works with, and whose it is.
    public sealed class BiosReading
    {
        public byte[] Image;
        public uint Version;        // 0x98031234 for 98.03.12.34.xx
        public byte Oem;            // the xx
        public string Instance, Key;
        public string Error;        // null when everything above can be used
        public bool Never;          // Error is about the PC, so trying again does not help
    }

    // Reads the BIOS image out of the NVIDIA driver (a private NVAPI call that only reads) and keeps the override records of the
    // raised power limit in the driver's registry key. The driver uses them when it starts; nothing is written to the BIOS chip.
    // What to write and when is decided in GpuPowerRules and GpuPowerService. Reading wakes a sleeping GPU, the registry does not.
    public static class NvidiaBios
    {
        const uint GetImage = 0xFC13EE11, ImageVersion = 0x20010;
        const int Capacity = 0xFA000;
        const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}", Class = @"SYSTEM\CurrentControlSet\Control\Class\", Pci = @"SYSTEM\CurrentControlSet\Enum\PCI";
        static readonly Regex DriverKey = new Regex(@"\A" + Regex.Escape(DisplayClass) + @"\\[0-9]{4}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        [StructLayout(LayoutKind.Sequential)]
        struct ImageCall { public uint Version, Size; public IntPtr Buffer; }

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern IntPtr QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int GetImageCall(IntPtr gpu, ref ImageCall call);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int LocateDevice(out uint device, string instance, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_Status")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int DeviceStatus(out uint status, out uint problem, uint device, uint flags);

        static RegistryKey Machine() { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); }

        // ---------- the device ----------

        // The NVIDIA display devices that are there now; empty in Eco.
        public static List<string> Present()
        {
            var r = new List<string>();
            using (var m = Machine())
            using (var pci = m.OpenSubKey(Pci))
                foreach (var id in pci == null ? new string[0] : pci.GetSubKeyNames())
                {
                    if (!id.StartsWith("VEN_10DE&", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var dev = pci.OpenSubKey(id))
                        foreach (var inst in dev == null ? new string[0] : dev.GetSubKeyNames())
                            using (var k = dev.OpenSubKey(inst))
                            {
                                if (k == null || !string.Equals(k.GetValue("ClassGUID") as string, DisplayClass, StringComparison.OrdinalIgnoreCase)) continue;
                                string name = @"PCI\" + id + @"\" + inst;
                                uint node;
                                if (LocateDevice(out node, name, 0) == 0) r.Add(name);
                            }
                }
            return r;
        }

        // The number Windows shows as 'Code 43' in the Device Manager, 0 = the driver runs, -1 = the device is not there, -2 = it is
        // not started and Windows gives no reason.
        public static int Problem(string instance)
        {
            uint node, status, problem;
            if (string.IsNullOrEmpty(instance) || LocateDevice(out node, instance, 0) != 0 || DeviceStatus(out status, out problem, node, 0) != 0) return -1;
            const uint Started = 0x8, HasProblem = 0x400;
            return (status & HasProblem) != 0 ? (int)problem : (status & Started) != 0 ? 0 : -2;
        }

        // Codes that say the driver could not start. Switched off (22), gone (24, 45, 47) or waiting for a restart (14, 21) are not.
        public static bool DriverFailed(int problem) { return problem > 0 && !new[] { 14, 21, 22, 24, 45, 46, 47 }.Contains(problem); }

        // Not there (Eco, or unplugged) or switched off: nothing can be said about its driver.
        public static bool SwitchedOff(int problem) { return problem == -1 || problem == 22 || problem == 24 || problem == 45; }

        // The driver's registry key of this device, below HKLM. Null when Windows names none that can be trusted.
        public static string KeyOf(string instance)
        {
            if (instance == null || !instance.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase)) return null;
            using (var m = Machine())
            using (var k = m.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + instance))
            {
                string driver = k == null ? null : k.GetValue("Driver", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                return driver != null && ValidKey(Class + driver) ? Class + driver : null;
            }
        }

        // Also for a key that comes back from the state file.
        public static bool ValidKey(string key) { return key != null && key.StartsWith(Class, StringComparison.OrdinalIgnoreCase) && DriverKey.IsMatch(key.Substring(Class.Length)); }

        // ---------- the BIOS ----------

        public static BiosReading Read()
        {
            var r = new BiosReading();
            try
            {
                var present = Present();
                if (present.Count == 0) { r.Error = "no NVIDIA GPU answered"; return r; }
                lock (NvidiaClocks.Gate)
                {
                    NVIDIA.Initialize();
                    var all = PhysicalGPU.GetPhysicalGPUs();
                    if (all.Length == 0) { r.Error = "no NVIDIA GPU answered"; return r; }
                    if (all.Length > 1 || present.Count > 1) { r.Error = "there is more than one NVIDIA GPU"; return r; }
                    var gpu = all[0];
                    // Not every driver names the kind of PC; the power table decides then.
                    if (gpu.SystemType == NvAPIWrapper.Native.GPU.SystemType.Desktop) { r.Error = "the NVIDIA GPU is not a laptop GPU"; r.Never = true; return r; }
                    uint device, subsystem, revision, external;
                    GPUApi.GetPCIIdentifiers(gpu.Handle, out device, out subsystem, out revision, out external);
                    // The driver and Windows must mean the same GPU, or the records could go to another one.
                    if (present[0].IndexOf("DEV_" + (device >> 16).ToString("X4"), StringComparison.OrdinalIgnoreCase) < 0
                        || present[0].IndexOf("SUBSYS_" + subsystem.ToString("X8"), StringComparison.OrdinalIgnoreCase) < 0) { r.Error = "Windows and the NVIDIA driver name different GPUs"; return r; }
                    r.Instance = present[0];
                    r.Key = KeyOf(r.Instance);
                    if (r.Key == null) { r.Error = "Windows does not name the driver's registry key"; return r; }

                    uint oem = GPUApi.GetVBIOSOEMRevision(gpu.Handle);
                    r.Version = GPUApi.GetVBIOSRevision(gpu.Handle);
                    if (oem > 255) { r.Error = "the driver names no BIOS version RogControl understands"; return r; }
                    // The driver takes 0 in a record for 'any revision', and records are only made for exactly one BIOS.
                    if (oem == 0) { r.Error = "the graphics BIOS has no revision number, so the values could not be bound to exactly this BIOS"; r.Never = true; return r; }
                    r.Oem = (byte)oem;
                    // Only for the log: SameBios compares the numbers with the image.
                    string words = string.Join(".", new[] { r.Version >> 24, r.Version >> 16 & 255, r.Version >> 8 & 255, r.Version & 255, oem }.Select(x => x.ToString("X2")));
                    string named = GPUApi.GetVBIOSVersionString(gpu.Handle);
                    if (!string.Equals(named, words, StringComparison.OrdinalIgnoreCase)) Log.Debug("GPU power limit: the driver calls the BIOS " + named + ", its numbers say " + words);

                    r.Image = Image(gpu.Handle.MemoryAddress);
                }
                // Druta takes the version out of the image; both must agree.
                if (!GpuPowerRules.SameBios(r.Image, r.Version, r.Oem))
                {
                    // Not an RTX 50 laptop BIOS: say that, and not something about versions.
                    string why;
                    r.Never = GpuPowerRules.Find(r.Image, out why) == null && why != null;
                    r.Error = r.Never ? why : "the driver and the BIOS image name different versions";
                }
            }
            catch (Exception ex) { r.Error = ex.Message; }
            return r;
        }

        // Two equal readings, as in Druta: the driver may be changing the image while it is copied.
        static byte[] Image(IntPtr gpu)
        {
            var p = QueryInterface(GetImage);
            if (p == IntPtr.Zero) throw new InvalidOperationException("this driver has no call to read the graphics BIOS");
            var call = Marshal.GetDelegateForFunctionPointer<GetImageCall>(p);
            if (Marshal.SizeOf<ImageCall>() != 16) throw new InvalidOperationException("only 64-bit Windows is supported");
            for (int i = 0; i < 3; i++)
            {
                byte[] a = Once(call, gpu), b = Once(call, gpu);
                if (a.AsSpan().SequenceEqual(b)) return a;
            }
            throw new InvalidOperationException("the graphics BIOS changed while it was read");
        }

        static byte[] Once(GetImageCall call, IntPtr gpu)
        {
            IntPtr to = Marshal.AllocHGlobal(Capacity);
            try
            {
                Marshal.Copy(new byte[Capacity], 0, to, Capacity);
                var c = new ImageCall { Version = ImageVersion, Size = Capacity, Buffer = to };
                int r = call(gpu, ref c);
                if (r != 0) throw new InvalidOperationException("the driver refused to read the graphics BIOS (" + r + (r == -137 ? ", needs administrator rights" : "") + ")");
                if (c.Version != ImageVersion || c.Buffer != to || c.Size < 32 || c.Size > Capacity) throw new InvalidOperationException("the driver's answer does not look like a graphics BIOS");
                var b = new byte[c.Size];
                Marshal.Copy(to, b, 0, b.Length);
                return b;
            }
            finally { Marshal.FreeHGlobal(to); }
        }

        // ---------- the records in the registry ----------

        // Every value in the key that changes the BIOS the driver uses, whoever wrote it. Data null: not REG_BINARY.
        public static List<KeyValuePair<string, byte[]>> Overrides(string key)
        {
            if (!ValidKey(key)) throw new InvalidOperationException("not a display driver's registry key");
            using (var m = Machine())
            using (var k = m.OpenSubKey(key)) return Overrides(k);
        }

        static List<KeyValuePair<string, byte[]>> Overrides(RegistryKey k)
        {
            if (k == null) return new List<KeyValuePair<string, byte[]>>();
            return k.GetValueNames().Where(GpuPowerRules.IsOverrideName).Select(n => new KeyValuePair<string, byte[]>(n, Data(k, n))).ToList();
        }

        static byte[] Data(RegistryKey k, string name) { return k.GetValueKind(name) == RegistryValueKind.Binary ? k.GetValue(name) as byte[] : null; }

        // Only into a key without any override. Returns null, or why it did not work; the caller then deletes what is ours.
        public static string Write(string key, IList<byte[]> records)
        {
            try
            {
                if (!ValidKey(key) || records == null || records.Count == 0) return "refused";
                using (var m = Machine())
                using (var k = m.OpenSubKey(key, true))
                {
                    if (k == null) return "the driver's registry key is gone";
                    if (Overrides(k).Count > 0) return "BIOS overrides of another program are there";
                    for (int i = 0; i < records.Count; i++) k.SetValue(GpuPowerRules.Name(i), records[i], RegistryValueKind.Binary);
                    // On the disk before anybody restarts.
                    k.Flush();
                    return GpuPowerRules.AllThere(Overrides(k), records) ? null : "the values read back differently";
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Deletes the values that are byte for byte ours, last one first, and leaves everything else alone. found: whether there
        // were any. Returns null, or why some are still there.
        public static string Delete(string key, IList<byte[]> records, out bool found)
        {
            found = false;
            try
            {
                if (!ValidKey(key) || records == null || records.Count == 0) return null;
                var ours = GpuPowerRules.Ours(Overrides(key), records);
                if (ours.Count == 0) return null;
                found = true;
                using (var m = Machine())
                using (var k = m.OpenSubKey(key, true))
                {
                    if (k == null) return null;
                    foreach (var n in ours)
                        // Looked at again right before: another program may have changed it.
                        if (GpuPowerRules.Ours(Overrides(k), records).Contains(n)) k.DeleteValue(n, false);
                    k.Flush();
                    return GpuPowerRules.Ours(Overrides(k), records).Count == 0 ? null : "the values are still there";
                }
            }
            catch (Exception ex) { return ex.Message; }
        }
    }
}
