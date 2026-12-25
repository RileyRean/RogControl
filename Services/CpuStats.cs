using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RogControl.Services
{
    // Running statistics per physical core and per thread, collected from every Engine tick (one sample per poll, 3 s by default).
    public class CoreStat
    {
        public int Index;                  // 0-based core number, as CpuTopology
        public double MinMhz = double.NaN, MaxMhz = double.NaN, SumMhz;
        public int MhzSamples;
        public double MaxTemp = double.NaN;
        public double MaxWatts = double.NaN;
        public double SumLoad, MaxLoad = double.NaN;
        public int LoadSamples;
        public double NowMhz = double.NaN, NowLoad = double.NaN, NowTemp = double.NaN, NowWatts = double.NaN;
        public double AvgMhz { get { return MhzSamples > 0 ? SumMhz / MhzSamples : double.NaN; } }
        public double AvgLoad { get { return LoadSamples > 0 ? SumLoad / LoadSamples : double.NaN; } }
    }

    public class ThreadStat
    {
        public int Cpu;                    // Windows logical processor number
        public int Core;                   // 0-based core number
        public double SumLoad, MaxLoad = double.NaN, NowLoad = double.NaN;
        public int Samples;
        public double AvgLoad { get { return Samples > 0 ? SumLoad / Samples : double.NaN; } }
    }

    public static class CpuStats
    {
        static readonly object Gate = new object();
        static List<CoreStat> _cores = new List<CoreStat>();
        static List<ThreadStat> _threads = new List<ThreadStat>();
        public static DateTime Since = DateTime.Now;
        public static double MaxPackageW = double.NaN, MaxCpuTemp = double.NaN;

        public static void Reset()
        {
            lock (Gate)
            {
                _cores = new List<CoreStat>();
                _threads = new List<ThreadStat>();
                Since = DateTime.Now;
                MaxPackageW = double.NaN;
                MaxCpuTemp = double.NaN;
            }
        }

        static double Max(double a, double b) { return double.IsNaN(a) ? b : double.IsNaN(b) ? a : Math.Max(a, b); }

        // CCD temperature for a core when the sensors give no per-core temperature ('CCD1 (Tdie)' and similar).
        static double CcdTemp(CpuReading r, int ccd)
        {
            foreach (var t in r.Temps)
            {
                var m = Regex.Match(t.Key, @"CCD\s*#?(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && int.Parse(m.Groups[1].Value) == ccd + 1) return t.Value;
            }
            return double.NaN;
        }

        // Called once per tick with the mapped readings (one entry per physical core, in Windows core order).
        public static void Add(CpuReading r)
        {
            if (r == null || r.Cores.Count == 0) return;
            var topo = CpuTopology.Cores;
            lock (Gate)
            {
                MaxPackageW = Max(MaxPackageW, r.PackageW);
                MaxCpuTemp = Max(MaxCpuTemp, r.MaxTemp);
                for (int i = 0; i < r.Cores.Count; i++)
                {
                    var c = r.Cores[i];
                    while (_cores.Count <= i) _cores.Add(new CoreStat { Index = _cores.Count });
                    var st = _cores[i];
                    double temp = !double.IsNaN(c.Temp) ? c.Temp : (i < topo.Count ? CcdTemp(r, topo[i].Ccd) : double.NaN);
                    st.NowMhz = c.Mhz; st.NowLoad = c.Load; st.NowTemp = temp; st.NowWatts = c.Watts;
                    if (!double.IsNaN(c.Mhz) && c.Mhz > 0)
                    {
                        st.MinMhz = double.IsNaN(st.MinMhz) ? c.Mhz : Math.Min(st.MinMhz, c.Mhz);
                        st.MaxMhz = Max(st.MaxMhz, c.Mhz);
                        st.SumMhz += c.Mhz;
                        st.MhzSamples++;
                    }
                    if (!double.IsNaN(c.Load)) { st.SumLoad += c.Load; st.LoadSamples++; st.MaxLoad = Max(st.MaxLoad, c.Load); }
                    st.MaxTemp = Max(st.MaxTemp, temp);
                    st.MaxWatts = Max(st.MaxWatts, c.Watts);

                    var cpus = i < topo.Count ? topo[i].Threads : new List<int>();
                    for (int k = 0; k < cpus.Count; k++)
                    {
                        double v;
                        if (!c.ThreadLoads.TryGetValue(k + 1, out v)) continue;
                        var ts = _threads.FirstOrDefault(x => x.Cpu == cpus[k]);
                        if (ts == null) { ts = new ThreadStat { Cpu = cpus[k], Core = i }; _threads.Add(ts); }
                        ts.NowLoad = v;
                        if (!double.IsNaN(v)) { ts.SumLoad += v; ts.Samples++; ts.MaxLoad = Max(ts.MaxLoad, v); }
                    }
                }
            }
        }

        public static List<CoreStat> Cores { get { lock (Gate) return _cores.Select(x => (CoreStat)x.MemberwiseCloneCore()).ToList(); } }
        public static List<ThreadStat> Threads { get { lock (Gate) return _threads.OrderBy(t => t.Cpu).Select(x => new ThreadStat { Cpu = x.Cpu, Core = x.Core, SumLoad = x.SumLoad, MaxLoad = x.MaxLoad, NowLoad = x.NowLoad, Samples = x.Samples }).ToList(); } }

        static CoreStat MemberwiseCloneCore(this CoreStat s)
        {
            return new CoreStat
            {
                Index = s.Index, MinMhz = s.MinMhz, MaxMhz = s.MaxMhz, SumMhz = s.SumMhz, MhzSamples = s.MhzSamples, MaxTemp = s.MaxTemp,
                MaxWatts = s.MaxWatts, SumLoad = s.SumLoad, MaxLoad = s.MaxLoad, LoadSamples = s.LoadSamples,
                NowMhz = s.NowMhz, NowLoad = s.NowLoad, NowTemp = s.NowTemp, NowWatts = s.NowWatts
            };
        }
    }

    // Which cores Windows prefers. AMD's CPPC2 'preferred cores' ranking comes from the firmware; Windows hands it to the
    // scheduler as each CPU set's SchedulingClass (higher = preferred) and logs the CPPC values at start in the System log
    // (Kernel-Processor-Power event 55: maximum performance percentage per processor). Ryzen Master's 'best core' stars are a
    // different, electrical ranking (AMD), so the two can disagree.
    public static class PreferredCores
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemCpuSetInformation(IntPtr information, uint length, out uint returned, IntPtr process, uint flags);

        // Windows logical processor -> SchedulingClass. Empty when Windows does not report it.
        public static Dictionary<int, int> SchedulingClass() { return CpuSets().ToDictionary(x => x.Key, x => x.Value.Value); }

        // Windows logical processor -> CPU set id (Services/GameCcd.cs).
        public static Dictionary<int, uint> CpuSetIds() { return CpuSets().ToDictionary(x => x.Key, x => x.Value.Key); }

        // Windows logical processor -> CPU set id and SchedulingClass.
        static Dictionary<int, KeyValuePair<uint, int>> CpuSets()
        {
            var d = new Dictionary<int, KeyValuePair<uint, int>>();
            try
            {
                uint len;
                GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
                if (len == 0) return d;
                IntPtr buf = Marshal.AllocHGlobal((int)len);
                try
                {
                    if (!GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return d;
                    int off = 0;
                    while (off + 24 <= len)
                    {
                        int size = Marshal.ReadInt32(buf, off);
                        int type = Marshal.ReadInt32(buf, off + 4);
                        if (size <= 0) break;
                        // SYSTEM_CPU_SET_INFORMATION.CpuSet: Id @8, Group @12, LogicalProcessorIndex @14, CoreIndex @15,
                        // LastLevelCacheIndex @16, NumaNodeIndex @17, EfficiencyClass @18, flags @19, SchedulingClass @20.
                        if (type == 0)
                        {
                            int group = (ushort)Marshal.ReadInt16(buf, off + 12);
                            int lp = Marshal.ReadByte(buf, off + 14);
                            int sc = Marshal.ReadByte(buf, off + 20);
                            d[group * 64 + lp] = new KeyValuePair<uint, int>((uint)Marshal.ReadInt32(buf, off + 8), sc);
                        }
                        off += size;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception ex) { Log.Debug("CPU set information not read: " + ex.Message); }
            return d;
        }

        // Windows logical processor -> CPPC maximum performance percentage from the last start (event 55), or empty.
        public static Dictionary<int, int> CppcMaxPercent()
        {
            var d = new Dictionary<int, int>();
            try
            {
                string o;
                int c = Proc.Run("wevtutil", "qe System /q:\"*[System[Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and EventID=55]]\" /c:256 /rd:true /f:xml", out o, 15000);
                if (c != 0 || string.IsNullOrWhiteSpace(o)) return d;
                var doc = XDocument.Parse("<Events>" + o + "</Events>");
                foreach (var ev in doc.Root.Elements().Where(x => x.Name.LocalName == "Event"))
                {
                    var data = ev.Descendants().Where(x => x.Name.LocalName == "Data").ToList();
                    Func<string, string> val = n => data.Where(x => (string)x.Attribute("Name") == n).Select(x => x.Value).FirstOrDefault();
                    int number, group, max;
                    if (!int.TryParse(val("Number"), out number)) continue;
                    int.TryParse(val("Group"), out group);
                    string maxText = data.Where(x => ((string)x.Attribute("Name") ?? "").IndexOf("MaximumPerformance", StringComparison.OrdinalIgnoreCase) >= 0).Select(x => x.Value).FirstOrDefault();
                    if (!int.TryParse(maxText, out max)) continue;
                    int cpu = group * 64 + number;
                    // Newest first: keep the values from the last start only.
                    if (!d.ContainsKey(cpu)) d[cpu] = max;
                }
            }
            catch (Exception ex) { Log.Debug("CPPC event read failed: " + ex.Message); }
            return d;
        }

        // Rank per physical core (1 = most preferred), with the raw values, from SchedulingClass, else from the CPPC event.
        public class Rank
        {
            public int Core;
            public int Position;
            public int Value;
        }

        public static List<Rank> Ranking(out string source)
        {
            var topo = CpuTopology.Cores;
            source = "";
            foreach (var pass in new[] { "sched", "cppc" })
            {
                var map = pass == "sched" ? SchedulingClass() : CppcMaxPercent();
                if (map.Count == 0) continue;
                // Cores without a value (-1) are left out, so they neither count as a difference nor get a rank.
                var vals = topo.Select(t => new Rank { Core = t.Index, Value = t.Threads.Select(cpu => map.ContainsKey(cpu) ? map[cpu] : -1).DefaultIfEmpty(-1).Max() })
                    .Where(v => v.Value >= 0).ToList();
                if (vals.Select(v => v.Value).Distinct().Count() < 2) continue;
                int pos = 0, last = int.MinValue, shown = 0;
                foreach (var r in vals.OrderByDescending(v => v.Value).ThenBy(v => v.Core))
                {
                    shown++;
                    if (r.Value != last) { pos = shown; last = r.Value; }
                    r.Position = pos;
                }
                source = pass == "sched" ? "Windows scheduling class (CPPC preferred cores)" : "CPPC maximum performance (System log, event 55)";
                return vals;
            }
            source = "Windows reports no preferred-core order (all cores equal or not reported)";
            return new List<Rank>();
        }
    }
}
