using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace RogControl.Services
{
    // What the processor itself says about the quality of its cores.
    // 1) CPPC capabilities per core (MSR 0xC00102B0, AMD_CPPC_CAP1: lowest, lowest non-linear, nominal and highest
    //    performance). The highest performance is fused at the factory per core from how well that core runs; it is the
    //    value AMD's preferred-core ranking and Linux's amd-pstate driver use, and the estimated
    //    maximum boost clock comes from BoostPerf (HardwareRules.cs). Read through PawnIO's AMDFamily17 module, the one LibreHardwareMonitor uses.
    // 2) The fused (factory) limits the SMU reports (see RyzenSmu.ReadFused); format not verified.
    public class CoreQuality
    {
        public int Core;
        public int Highest = -1, Nominal = -1, LowestNonlinear = -1, Lowest = -1;
        public double EstMaxMhz = double.NaN;
        public int Rank;
        public string Error;
    }

    public static class ChipQuality
    {
        const string Module = "LibreHardwareMonitor.Resources.PawnIo.AMDFamily17.bin";
        const uint IoctlLoad = 0xA1B22084, IoctlExecute = 0xA1B22104;
        const uint MsrCppcCap1 = 0xC00102B0;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr ov);

        public static List<CoreQuality> Cores = new List<CoreQuality>();
        public static List<string> Fused = new List<string>();
        public static string Note = "Not read yet.";
        public static DateTime ReadAt;
        // The processor has no such register (Ryzen 1000 and 2000 for example), as it says itself. Not after any other failure.
        public static bool NotOffered;
        public static double NominalMhz = double.NaN;

        static bool Execute(SafeFileHandle h, string fn, ulong[] input, ulong[] output)
        {
            int inCount = input == null ? 0 : input.Length;
            var buf = new byte[32 + inCount * 8];
            byte[] name = Encoding.ASCII.GetBytes(fn);
            Array.Copy(name, buf, Math.Min(name.Length, 31));
            for (int i = 0; i < inCount; i++) BitConverter.GetBytes(input[i]).CopyTo(buf, 32 + i * 8);
            var ob = new byte[(output == null ? 0 : output.Length) * 8];
            uint ret;
            bool ok = DeviceIoControl(h, IoctlExecute, buf, (uint)buf.Length, ob.Length > 0 ? ob : null, (uint)ob.Length, out ret, IntPtr.Zero);
            if (ok && output != null) for (int i = 0; i < output.Length && (i + 1) * 8 <= ret; i++) output[i] = BitConverter.ToUInt64(ob, i * 8);
            return ok;
        }

        // Reads one MSR on one logical processor: the thread is pinned there, because an MSR belongs to the core it is read on.
        // The worker holds its own reference to the handle and releases it when it ends, so the caller's Dispose cannot close
        // the handle under a read that did not finish within 3 s (the handle is then closed by the worker).
        static bool ReadMsrOn(SafeFileHandle h, int cpu, uint msr, out ulong value)
        {
            ulong v = 0;
            bool ok = false;
            bool added = false;
            h.DangerousAddRef(ref added);
            var t = new Thread(() =>
            {
                try
                {
                    // Not pinned = the value would belong to whatever core the thread ran on: the core counts as unreadable.
                    if (cpu < 0 || cpu > 63 || Native.SetThreadAffinityMask(Native.GetCurrentThread(), new UIntPtr(1UL << cpu)) == UIntPtr.Zero)
                    {
                        Log.Debug("Chip quality: the read thread could not be pinned to CPU " + cpu + "; core marked as not readable.");
                        return;
                    }
                    Thread.Sleep(1);
                    var o = new ulong[1];
                    bool r = Execute(h, "ioctl_read_msr", new ulong[] { msr }, o);
                    v = o[0];
                    ok = r;
                }
                catch (Exception ex) { Log.Debug("MSR read on CPU " + cpu + " failed: " + ex.Message); }
                finally { if (added) h.DangerousRelease(); }
            }) { IsBackground = true };
            try { t.Start(); }
            catch { if (added) h.DangerousRelease(); throw; }
            if (!t.Join(3000)) { Log.Warn("Chip quality: the MSR read on CPU " + cpu + " did not finish within 3 s."); value = 0; return false; }
            value = v;
            return ok;
        }

        static double ReadNominalMhz()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    object v = k != null ? k.GetValue("~MHz") : null;
                    if (v is int && (int)v > 500) return (int)v;
                }
            }
            catch { }
            return double.NaN;
        }

        // After every core was read: whether the highest values are a clock or only a ranking shows when they are compared.
        static void EstimateMaxClocks(List<CoreQuality> list)
        {
            var read = list.Where(x => x.Highest > 0 && x.Nominal > 0).ToList();
            if (read.Count == 0 || double.IsNaN(NominalMhz) || !X86Base.IsSupported) return;
            int eax = X86Base.CpuId(1, 0).Eax;
            int family = ((eax >> 8) & 0xF) + ((eax >> 20) & 0xFF), model = ((eax >> 4) & 0xF) | ((eax >> 12) & 0xF0);
            var all = read.Select(x => x.Highest).ToList();
            foreach (var q in read) q.EstMaxMhz = NominalMhz * BoostPerf.Of(family, model, CpuTopology.Cores[q.Core].Kind, q.Highest, all) / q.Nominal;
        }

        // CPUID 0x80000008, EBX bit 27: the CPPC registers are there (Linux X86_FEATURE_CPPC).
        static bool HasRegister()
        {
            if (!X86Base.IsSupported || (uint)X86Base.CpuId(unchecked((int)0x80000000), 0).Eax < 0x80000008) return true;
            return (X86Base.CpuId(unchecked((int)0x80000008), 0).Ebx & (1 << 27)) != 0;
        }

        // Reads everything; runs off the UI thread (it starts one short thread per core).
        public static void Read()
        {
            var list = new List<CoreQuality>();
            var fused = new List<string>();
            string note = "";
            NominalMhz = ReadNominalMhz();
            try
            {
                if (!RyzenSmu.IsAmd()) { note = "Not an AMD processor."; }
                else
                {
                    byte[] module;
                    using (var s = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly.GetManifestResourceStream(Module))
                    {
                        if (s == null) module = null;
                        else using (var ms = new MemoryStream()) { s.CopyTo(ms); module = ms.ToArray(); }
                    }
                    if (module == null) note = "The PawnIO AMDFamily17 module was not found in LibreHardwareMonitorLib.";
                    else
                    {
                        using (var h = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                        {
                            uint ret;
                            if (h.IsInvalid) note = "PawnIO could not be opened (error " + Marshal.GetLastWin32Error() + ").";
                            else if (!DeviceIoControl(h, IoctlLoad, module, (uint)module.Length, null, 0, out ret, IntPtr.Zero)) note = "PawnIO refused the AMDFamily17 module (error " + Marshal.GetLastWin32Error() + ").";
                            else
                            {
                                foreach (var c in CpuTopology.Cores)
                                {
                                    var q = new CoreQuality { Core = c.Index };
                                    ulong v;
                                    if (ReadMsrOn(h, c.Threads[0], MsrCppcCap1, out v) && v != 0)
                                    {
                                        q.Lowest = (int)(v & 0xFF);
                                        q.LowestNonlinear = (int)((v >> 8) & 0xFF);
                                        q.Nominal = (int)((v >> 16) & 0xFF);
                                        q.Highest = (int)((v >> 24) & 0xFF);
                                    }
                                    else q.Error = "MSR not readable";
                                    list.Add(q);
                                }
                                NotOffered = list.All(x => x.Error != null) && !HasRegister();
                                if (list.All(x => x.Error != null)) note = "The CPPC capability register could not be read (the PawnIO module may not allow it).";
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { note = "Reading the CPU failed: " + ex.Message; }

            EstimateMaxClocks(list);

            int pos = 0, shown = 0, last = -1;
            foreach (var q in list.Where(x => x.Highest >= 0).OrderByDescending(x => x.Highest).ThenBy(x => x.Core))
            {
                shown++;
                if (q.Highest != last) { pos = shown; last = q.Highest; }
                q.Rank = pos;
            }

            try
            {
                var smu = RyzenSmu.Shared;
                if (smu.Ready && smu.Family == SmuFamily.Raphael)
                {
                    string[] names = { "SoC VRM current", "APU slow limit", "VRM TDC limit", "slow (PPT) limit", "", "Tctl limit" };
                    foreach (uint cmd in RyzenSmu.FusedQueries)
                    {
                        uint reply;
                        var r = smu.ReadFused(cmd, out reply);
                        string label = names[cmd - 0xD9];
                        if (label.Length == 0) continue;
                        fused.Add(label + ": " + (r == SmuResult.Ok ? reply + (reply >= 1000 ? " (" + (reply / 1000.0).ToString("0.#") + " if in milli-units)" : "") : RyzenSmu.Text(r)));
                    }
                }
                else fused.Add("Fused limits: only on Ryzen 7000/9000 desktop and HX processors (" + (smu.Ready ? RyzenSmu.CodeNameText(smu.CodeName) : smu.Error) + ").");
            }
            catch (Exception ex) { fused.Add("Fused limits could not be read: " + ex.Message); }

            Cores = list;
            Fused = fused;
            ReadAt = DateTime.Now;
            var ok = list.Where(x => x.Highest >= 0).ToList();
            Note = note.Length > 0 ? note : ok.Count == 0 ? "No core answered." : "Read from " + ok.Count + " cores. Highest performance " + ok.Min(x => x.Highest) + " to " + ok.Max(x => x.Highest) + (double.IsNaN(NominalMhz) ? "" : ", nominal clock " + NominalMhz.ToString("0") + " MHz") + ".";
            Log.Info("Chip quality: " + Note + " " + string.Join(", ", list.Select(x => "core " + (x.Core + 1) + "=" + (x.Highest >= 0 ? x.Highest.ToString() : "?"))) + "; " + string.Join("; ", fused));
        }
    }
}
