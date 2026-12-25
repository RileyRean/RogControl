using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RogControl.Models;

namespace RogControl.Services
{
    // One step of the GPU's own voltage/clock table: at Mv the GPU runs at most StockMhz + OffsetMhz.
    public sealed class VfPoint
    {
        public int Slot { get; set; }
        public int Mv { get; set; }
        public int StockMhz { get; set; }
        public int OffsetMhz { get; set; }
    }

    // The stock clocks of this GPU as read while it worked (Services/GpuCurveService.cs keeps them in gpu-stock-curve.json).
    public sealed class StockCurve
    {
        public string Gpu { get; set; } = "";
        public string Driver { get; set; } = "";
        // The highest core voltage seen while the GPU worked without a curve, 0 = not read yet. The suggested curves are built from it.
        public int LoadMv { get; set; }
        public List<VfPoint> Points { get; set; } = new List<VfPoint>();
    }

    // The GPU undervolt curve without driver calls, so the tests can run it.
    //
    // The voltages in the table are fixed by NVIDIA and are never written: RogControl only moves the clock of each step. So the
    // GPU reaches a clock at a lower voltage than from the factory, and the rule 'never a positive voltage' becomes: no clock may
    // need more voltage than it does from the factory. Target() keeps it: a step is never slower than stock, except where stock is
    // above the top of the curve.
    public static class GpuCurveRules
    {
        public const int MvMin = 400, MvMax = 1300, MhzMin = 200, MhzMax = 3600;
        // Highest raise above the stock clock of a step: G-Helper's highest core clock offset (NvidiaGpuControl.cs).
        public const int MaxAboveStock = 400;
        // The driver stops at -1000 MHz (GpuCurveLab, nvtune). Steps it leaves above the top are cut off by the clock limit.
        public const int DriverFloor = -1000;
        // Below this load the clocks the driver reports as stock can be some 200 MHz too low (GpuCurveLab, RTX 5070 Ti laptop).
        public const int LoadedPercent = 80;

        // One 'mV,MHz' per line (',', ';' or a space between), as in the fan curves, sorted by voltage. Null when a line is not
        // valid: a skipped line would send another curve than the one typed. Empty text is an empty curve.
        public static List<GpuCurvePoint> Parse(string text)
        {
            var list = new List<GpuCurvePoint>();
            foreach (var l in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                var p = l.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                int mv, mhz;
                if (p.Length != 2 || !int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out mv) || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out mhz)) return null;
                if (!InRange(mv, mhz)) return null;
                list.Add(new GpuCurvePoint { Mv = mv, Mhz = mhz });
            }
            return list.OrderBy(x => x.Mv).ToList();
        }

        static bool InRange(int mv, int mhz) { return mv >= MvMin && mv <= MvMax && mhz >= MhzMin && mhz <= MhzMax; }

        public static string Text(IEnumerable<GpuCurvePoint> curve) { return string.Join(Environment.NewLine, curve.Select(p => p.Mv + "," + p.Mhz)); }

        // A curve that can be sent: two points or more, inside the range, each voltage once, clocks that never fall.
        public static bool Valid(IList<GpuCurvePoint> c)
        {
            if (c == null || c.Count < 2) return false;
            for (int i = 0; i < c.Count; i++)
            {
                if (c[i] == null || !InRange(c[i].Mv, c[i].Mhz)) return false;
                if (i > 0 && (c[i].Mv <= c[i - 1].Mv || c[i].Mhz < c[i - 1].Mhz)) return false;
            }
            return true;
        }

        public static int Top(IList<GpuCurvePoint> c) { return c[c.Count - 1].Mhz; }

        // The clock drawn at a voltage: straight lines between the points, flat after the last one, 0 before the first.
        public static int Drawn(IList<GpuCurvePoint> c, int mv)
        {
            if (mv < c[0].Mv) return 0;
            for (int i = 1; i < c.Count; i++)
                if (mv < c[i].Mv) return c[i - 1].Mhz + (int)((long)(c[i].Mhz - c[i - 1].Mhz) * (mv - c[i - 1].Mv) / (c[i].Mv - c[i - 1].Mv));
            return Top(c);
        }

        // The clock a step gets: the drawn one, but never below stock, and never above the top of the curve.
        public static int Target(IList<GpuCurvePoint> c, int mv, int stockMhz) { return Math.Min(Top(c), Math.Max(stockMhz, Drawn(c, mv))); }

        // Slot -> offset in MHz for every step. 'stock' holds the clocks read under load.
        public static Dictionary<int, int> Offsets(IList<GpuCurvePoint> c, IEnumerable<VfPoint> stock)
        {
            return stock.ToDictionary(p => p.Slot, p => Math.Max(DriverFloor, Target(c, p.Mv, p.StockMhz) - p.StockMhz));
        }

        // The step with the largest raise, or null when nothing is raised.
        public static VfPoint Highest(IList<GpuCurvePoint> c, IEnumerable<VfPoint> stock)
        {
            var p = stock.OrderByDescending(x => Target(c, x.Mv, x.StockMhz) - x.StockMhz).FirstOrDefault();
            return p == null || Target(c, p.Mv, p.StockMhz) <= p.StockMhz ? null
                : new VfPoint { Slot = p.Slot, Mv = p.Mv, StockMhz = p.StockMhz, OffsetMhz = Target(c, p.Mv, p.StockMhz) - p.StockMhz };
        }

        // The last check before the driver, on the numbers that are sent: a set that breaks a limit is refused, never corrected.
        public static bool Allowed(IDictionary<int, int> offsets, IList<VfPoint> stock, int top)
        {
            if (offsets == null || stock == null || stock.Count == 0 || offsets.Count != stock.Count) return false;
            foreach (var p in stock)
            {
                int o;
                if (!offsets.TryGetValue(p.Slot, out o) || o > MaxAboveStock || o < DriverFloor) return false;
                // Raised: not past the top. Lowered: only down to the top, or the clocks in between would need more voltage than stock.
                if (o > 0 ? p.StockMhz + o > top : o < 0 && p.StockMhz + o < top) return false;
            }
            return true;
        }

        // The driver cannot lower the last steps far enough, so only the clock limit keeps the GPU from using them.
        public static bool NeedsLimit(IDictionary<int, int> offsets, IEnumerable<VfPoint> stock, int top) { return stock.Any(p => p.StockMhz + offsets[p.Slot] > top); }

        // Whether an answer of the driver looks like a voltage/clock table at all: a driver update can change its layout.
        public static bool Plausible(IList<VfPoint> p)
        {
            if (p == null || p.Count < 16) return false;
            for (int i = 0; i < p.Count; i++)
            {
                if (p[i].Mv < 300 || p[i].Mv > 1500 || p[i].StockMhz < 50 || p[i].StockMhz > 5000 || Math.Abs(p[i].OffsetMhz) > 2000) return false;
                if (i > 0 && (p[i].Mv < p[i - 1].Mv || p[i].StockMhz < p[i - 1].StockMhz - 60)) return false;
            }
            return p[p.Count - 1].StockMhz > p[0].StockMhz && p[p.Count - 1].Mv > p[0].Mv;
        }

        public static bool SameGpu(StockCurve known, string gpu, string driver, IList<VfPoint> read)
        {
            return known != null && known.Points != null && known.Gpu == gpu && known.Driver == driver && known.Points.Count == read.Count
                && known.Points.Zip(read, (a, b) => a.Slot == b.Slot && Math.Abs(a.Mv - b.Mv) <= 1).All(x => x);
        }

        // Keeps the highest stock clock ever read at each step. The reading moves with temperature and is too low at rest, and an
        // offset worked out from a too low one would run the GPU too fast. rise: the largest step up since 'known' (0 for a new one).
        public static StockCurve Learn(StockCurve known, string gpu, string driver, IList<VfPoint> read, out int rise)
        {
            rise = 0;
            var r = new StockCurve { Gpu = gpu, Driver = driver };
            bool same = SameGpu(known, gpu, driver, read);
            if (same) r.LoadMv = known.LoadMv;
            for (int i = 0; i < read.Count; i++)
            {
                int old = same ? known.Points[i].StockMhz : 0;
                r.Points.Add(new VfPoint { Slot = read[i].Slot, Mv = read[i].Mv, StockMhz = Math.Max(old, read[i].StockMhz) });
                if (same) rise = Math.Max(rise, read[i].StockMhz - old);
            }
            return r;
        }

        // The same stock curve with a voltage read under load, or 'known' itself when that is no news.
        public static StockCurve SeenLoad(StockCurve known, int mv)
        {
            var p = known.Points;
            if (mv <= known.LoadMv || mv <= p[0].Mv || mv > p[p.Count - 1].Mv) return known;
            return new StockCurve { Gpu = known.Gpu, Driver = known.Driver, LoadMv = mv, Points = p };
        }

        // Whether the offsets sent are still in the driver; it forgets them when it restarts, for example after a crash.
        public static bool StillThere(IDictionary<int, int> sent, IEnumerable<VfPoint> read)
        {
            int off;
            return read.All(p => sent.TryGetValue(p.Slot, out off) && Math.Abs(off - p.OffsetMhz) <= 1);
        }

        // A curve to start from: the stock clocks at up to eight voltages, so no step is raised until a point is. It leaves out
        // the highest quarter of the voltages, because an undervolt gives those up.
        public static List<GpuCurvePoint> FromStock(IList<VfPoint> stock)
        {
            // Below the bend every voltage has the same idle clock.
            int idle = stock[0].StockMhz;
            var use = stock.Where(p => p.StockMhz > idle + 30 && InRange(p.Mv, p.StockMhz)).ToList();
            use = use.Take(Math.Max(2, use.Count * 3 / 4)).ToList();
            var r = new List<GpuCurvePoint>();
            int n = Math.Min(8, use.Count);
            for (int i = 0; i < n; i++)
            {
                var p = use[n == 1 ? 0 : i * (use.Count - 1) / (n - 1)];
                if (r.Count == 0 || (p.Mv > r[r.Count - 1].Mv && p.StockMhz >= r[r.Count - 1].Mhz)) r.Add(new GpuCurvePoint { Mv = p.Mv, Mhz = p.StockMhz });
            }
            return r;
        }

        // The suggested curves, in MHz above stock. Every GPU differs, so they are only places to start from. The error-checked
        // scans GpuCurveLab publishes held at least 250 MHz above stock from 810 to 910 mV on an RTX 5080 desktop card, and about 300
        // on an RTX 5070 Ti laptop; there is no such scan of an RTX 5080 laptop.
        public const int Careful = 100, Medium = 175, Strong = 250;
        // How far below the voltage under load the clocks are raised: what those scans covered on both GPUs. Lower steps stay stock.
        const int SuggestBelowMv = 150;

        // A curve that raises every step by at most 'raise' MHz up to the clock the GPU has at its highest voltage under load. So it
        // keeps its speed at a lower voltage. Null when there is nothing to build it from.
        public static List<GpuCurvePoint> Suggest(StockCurve stock, int raise)
        {
            if (stock == null || stock.LoadMv <= 0 || raise <= 0 || raise > MaxAboveStock) return null;
            var load = stock.Points.LastOrDefault(p => p.Mv <= stock.LoadMv);
            if (load == null) return null;
            int top = Math.Min(MhzMax, load.StockMhz) / 5 * 5;
            // Straight lines between a few points can run above the curved stock line plus the raise; then all points go down a little.
            for (int r = raise; r > 0; r -= 5)
            {
                var c = Raised(stock.Points, stock.LoadMv - SuggestBelowMv, top, r);
                if (!Valid(c)) return null;
                var most = Highest(c, stock.Points);
                if (most == null) return null;
                if (most.OffsetMhz <= raise) return c;
            }
            return null;
        }

        static List<GpuCurvePoint> Raised(List<VfPoint> stock, int fromMv, int top, int raise)
        {
            var end = stock.FirstOrDefault(p => p.Mv >= fromMv && p.StockMhz + raise >= top);
            if (end == null) return null;
            // Not right beside the last point, or the two cannot be told apart in the graph.
            var use = stock.Where(p => p.Mv >= fromMv && p.Mv <= end.Mv - 10).ToList();
            var c = new List<GpuCurvePoint>();
            int n = Math.Min(6, use.Count);
            for (int i = 0; i < n; i++)
            {
                var p = use[n == 1 ? 0 : i * (use.Count - 1) / (n - 1)];
                int mhz = (p.StockMhz + raise) / 5 * 5;
                if (c.Count == 0 || (p.Mv > c[c.Count - 1].Mv && mhz >= c[c.Count - 1].Mhz)) c.Add(new GpuCurvePoint { Mv = p.Mv, Mhz = mhz });
            }
            c.Add(new GpuCurvePoint { Mv = end.Mv, Mhz = top });
            return c;
        }
    }

    // The driver's tables behind NVIDIA's private calls, as byte arrays. Layout from GpuCurveLab (src/NvCurve.cs, run on an RTX
    // 5070 Ti laptop) and nvtune (src/win/nvapi_private.h), which agree: a version, a mask of 8 x 32 bits, and from 0x44 one entry
    // for each of 255 slots. Clocks in kHz, voltages in microvolts.
    public static class VfTables
    {
        public const int InfoSize = 0x182C, StatusSize = 0x1C28, ControlSize = 0x2420, VoltSize = 0x4C;
        const int First = 0x44, Slots = 255, InfoStride = 24, StatusStride = 28, ControlStride = 36, ControlOffset = 0x14;

        public static byte[] New(int size)
        {
            var b = new byte[size];
            Put(b, 0, size | 1 << 16);
            return b;
        }

        // The mask of the info table says which slots exist; the other calls need it.
        public static byte[] New(int size, byte[] info)
        {
            var b = New(size);
            Array.Copy(info, 4, b, 4, 32);
            return b;
        }

        static int Get(byte[] b, int at) { return BitConverter.ToInt32(b, at); }
        static void Put(byte[] b, int at, int v) { BitConverter.GetBytes(v).CopyTo(b, at); }

        // Core clock steps that follow the voltage. Everything else (the memory clock) is never touched.
        static IEnumerable<int> CoreSlots(byte[] info, byte[] status)
        {
            for (int i = 0; i < Slots; i++)
                if ((info[4 + i / 8] >> (i % 8) & 1) != 0 && Get(info, First + i * InfoStride) == 0 && info[First + i * InfoStride + 4] == 1 && Get(status, First + i * StatusStride) == 0)
                    yield return i;
        }

        public static List<VfPoint> Read(byte[] info, byte[] status, byte[] control)
        {
            return CoreSlots(info, status).Select(i =>
            {
                int khz = Get(status, First + i * StatusStride + 4), offset = Get(control, First + i * ControlStride + ControlOffset);
                return new VfPoint { Slot = i, Mv = Get(status, First + i * StatusStride + 8) / 1000, StockMhz = (khz - offset) / 1000, OffsetMhz = offset / 1000 };
            }).OrderBy(p => p.Mv).ThenBy(p => p.Slot).ToList();
        }

        // Changes only the clock offsets in a table just read from the driver; every other byte goes back as it came.
        public static void SetOffsets(byte[] info, byte[] status, byte[] control, IDictionary<int, int> mhz)
        {
            foreach (int i in CoreSlots(info, status)) Put(control, First + i * ControlStride + ControlOffset, mhz[i] * 1000);
        }

        public static int VoltageMv(byte[] volt) { return Get(volt, 0x28) / 1000; }
    }
}
