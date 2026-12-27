using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;

namespace RogControl.Services
{
    public class TopoCore
    {
        public int Index;                 // physical core number, 0 first, in Windows order
        public int Ccd;                   // which L3 cache group (on Ryzen: CCD) the core is in, 0 first
        public int CoreInCcd;             // position of the core inside its CCD, 0 first
        public CoreKind Kind;             // P-core, E-core, ...; Standard when all cores are the same
        public List<int> Threads = new List<int>(); // Windows logical processor numbers (CPU 0, CPU 1, ...)
    }

    public class TopoCcd
    {
        public int Index;
        public long L3Bytes;
        public int CoreCount;
    }

    // Which Windows logical processors (threads) belong to which physical core, and which cores share an L3 cache (a CCD on Ryzen).
    // Read once from Windows (GetLogicalProcessorInformation); falls back to 'two threads per core, one CCD' if that fails.
    public static class CpuTopology
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Info
        {
            public UIntPtr Mask;
            public int Relationship;
            public int Pad;
            public byte CacheLevel;
            public byte Associativity;
            public ushort LineSize;
            public uint CacheSize;
            public int CacheType;
            public int Reserved;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint length);

        static List<TopoCore> _cores;
        static List<TopoCcd> _ccds;
        static readonly object Gate = new object();
        public static bool FromWindows { get; private set; }
        // True when Windows reported both the cores and the L3 groups (CCDs), and every core sits in exactly one CCD whose
        // core count adds up to the total. False for the estimate below (every core in CCD 0) or a layout that does not fit:
        // per-core Curve Optimizer values are refused then (RyzenSmu.SetCurveCore), because they could reach the wrong core.
        public static bool LayoutKnown { get { Load(); return _layoutKnown; } }
        static bool _layoutKnown;

        public static List<TopoCore> Cores { get { Load(); return _cores; } }
        public static List<TopoCcd> Ccds { get { Load(); return _ccds; } }

        [DllImport("kernel32.dll")]
        static extern uint GetActiveProcessorCount(ushort group);

        // Windows puts more than 64 threads into several groups; Cores holds only the threads of the group RogControl runs in.
        public static bool OtherGroups
        {
            get
            {
                try { int here = Cores.Sum(c => c.Threads.Count); return FromWindows && GetActiveProcessorCount(0xFFFF) > here; }
                catch { return false; }
            }
        }

        static List<int> Bits(ulong mask)
        {
            var l = new List<int>();
            for (int i = 0; i < 64; i++) if ((mask & (1UL << i)) != 0) l.Add(i);
            return l;
        }

        static void Load()
        {
            lock (Gate)
            {
                if (_cores != null) return;
                var cores = new List<TopoCore>();
                var ccds = new List<TopoCcd>();
                try
                {
                    var coreMasks = new List<ulong>();
                    var l3 = new List<KeyValuePair<ulong, long>>();
                    uint len = 0;
                    GetLogicalProcessorInformation(IntPtr.Zero, ref len);
                    if (len > 0)
                    {
                        IntPtr buf = Marshal.AllocHGlobal((int)len);
                        try
                        {
                            if (GetLogicalProcessorInformation(buf, ref len))
                            {
                                int size = Marshal.SizeOf(typeof(Info));
                                for (int off = 0; off + size <= len; off += size)
                                {
                                    var info = (Info)Marshal.PtrToStructure(buf + off, typeof(Info));
                                    ulong mask = info.Mask.ToUInt64();
                                    if (info.Relationship == 0) coreMasks.Add(mask);
                                    else if (info.Relationship == 2 && info.CacheLevel == 3) l3.Add(new KeyValuePair<ulong, long>(mask, info.CacheSize));
                                }
                            }
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                    coreMasks = coreMasks.OrderBy(m => Bits(m).FirstOrDefault()).ToList();
                    l3 = l3.GroupBy(x => x.Key).Select(g => g.First()).OrderBy(x => Bits(x.Key).FirstOrDefault()).ToList();
                    bool l3Known = l3.Count > 0;
                    bool fits = true;
                    if (l3.Count == 0) l3.Add(new KeyValuePair<ulong, long>(ulong.MaxValue, 0));
                    for (int i = 0; i < l3.Count; i++) ccds.Add(new TopoCcd { Index = i, L3Bytes = l3[i].Value });
                    var inL3 = new List<bool>();
                    foreach (var m in coreMasks)
                    {
                        // A core must share its threads with exactly one L3 group, and all of its threads with it.
                        int matches = l3.Count(x => (x.Key & m) != 0);
                        int ccd = l3.FindIndex(x => (x.Key & m) != 0);
                        inL3.Add(l3Known && ccd >= 0);
                        if (ccd < 0) { fits = false; ccd = 0; }
                        else if (matches != 1 || (l3[ccd].Key & m) != m) fits = false;
                        var c = new TopoCore { Index = cores.Count, Ccd = ccd, CoreInCcd = ccds[ccd].CoreCount, Threads = Bits(m) };
                        ccds[ccd].CoreCount++;
                        cores.Add(c);
                    }
                    FromWindows = cores.Count > 0;
                    ReadKinds(cores, inL3);
                    _layoutKnown = FromWindows && l3Known && fits && ccds.All(c => c.CoreCount > 0) && ccds.Sum(c => c.CoreCount) == cores.Count;
                }
                catch (Exception ex) { Log.Debug("CPU topology read failed: " + ex.Message); }

                if (cores.Count == 0)
                {
                    int lps = Environment.ProcessorCount;
                    int n = Math.Max(1, lps / 2);
                    ccds = new List<TopoCcd> { new TopoCcd { Index = 0, CoreCount = n } };
                    for (int i = 0; i < n; i++) cores.Add(new TopoCore { Index = i, Ccd = 0, CoreInCcd = i, Threads = lps >= 2 * n ? new List<int> { 2 * i, 2 * i + 1 } : new List<int> { i } });
                }
                _cores = cores;
                _ccds = ccds;
                Log.Info("CPU topology: " + cores.Count + " cores, " + cores.Sum(c => c.Threads.Count) + " threads, " + ccds.Count + " L3 group(s)"
                    + (KindsText(cores).Length > 0 ? ", " + KindsText(cores) : "")
                    + (ccds.Count > 1 ? " (" + string.Join(", ", ccds.Select(c => "CCD" + c.Index + " " + c.CoreCount + " cores, L3 " + (c.L3Bytes / (1024 * 1024)) + " MB")) + ")" : "")
                    + (FromWindows ? "" : " - estimated, Windows did not report it")
                    + (FromWindows && !_layoutKnown ? " - CCD layout not reported or not consistent, per-core Curve Optimizer values are refused" : ""));
            }
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

        // CPUID answers for the core it runs on, so a thread of its own visits every core. A core that cannot be visited, or a
        // processor that does not say, leaves all cores Standard.
        static void ReadKinds(List<TopoCore> cores, List<bool> inL3)
        {
            if (!X86Base.IsSupported || cores.Count == 0) return;
            bool amd = RyzenSmu.IsAmd();
            uint leaf = amd ? 0x80000026u : 0x1Au;
            if ((uint)X86Base.CpuId(amd ? unchecked((int)0x80000000) : 0, 0).Eax < leaf) return;
            var kinds = new List<CoreKind>();
            var t = new Thread(() =>
            {
                try
                {
                    for (int i = 0; i < cores.Count; i++)
                    {
                        if (SetThreadAffinityMask(GetCurrentThread(), new UIntPtr(1UL << cores[i].Threads[0])) == UIntPtr.Zero) return;
                        var r = X86Base.CpuId(unchecked((int)leaf), 0);
                        kinds.Add(amd ? CoreKinds.FromAmd((uint)r.Eax, (uint)r.Ebx) : CoreKinds.FromIntel((uint)r.Eax, inL3[i]));
                    }
                }
                catch (Exception ex) { Log.Debug("Core kinds: " + ex.Message); }
            }) { IsBackground = true };
            t.Start();
            if (!t.Join(3000) || kinds.Count != cores.Count) return;
            kinds = CoreKinds.Clean(kinds);
            for (int i = 0; i < cores.Count; i++) cores[i].Kind = kinds[i];
        }

        static string KindsText(List<TopoCore> cores) { return CoreKinds.Summary(cores.Select(c => c.Kind)); }

        // '12 cores (4 P-cores, 8 E-cores), 24 threads'.
        public static string Describe()
        {
            var c = Cores;
            string kinds = KindsText(c);
            return c.Count + " cores" + (kinds.Length > 0 ? " (" + kinds + ")" : "") + ", " + c.Sum(x => x.Threads.Count) + " threads";
        }

        // 'Core 5' with its kind where the cores differ: 'Core 5 · E-core'.
        public static string CoreName(int number, CoreKind k) { return "Core " + number + (k == CoreKind.Standard ? "" : " · " + CoreKinds.Name(k)); }

        public static string ThreadsText(TopoCore c) { return string.Join(" + ", c.Threads.Select(t => "CPU " + t)); }

        // The CCD with the most L3 cache when the CCDs differ (the 3D V-Cache die on X3D processors), otherwise -1.
        public static int BigCacheCcd
        {
            get
            {
                var l = Ccds;
                if (l.Count < 2) return -1;
                long max = l.Max(c => c.L3Bytes), min = l.Min(c => c.L3Bytes);
                return max > min ? l.First(c => c.L3Bytes == max).Index : -1;
            }
        }
    }
}
