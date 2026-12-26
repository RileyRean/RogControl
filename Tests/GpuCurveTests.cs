using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The undervolt curve of the NVIDIA GPU (Services/GpuCurveRules.cs). The owner's rule: no clock ever needs more voltage than
    // from the factory.
    public class GpuCurveTests
    {
        // A stock curve like that of a laptop GPU: idle clock up to 650 mV, then about 6 MHz per mV, flatter at the top.
        static List<VfPoint> Stock(int lower = 0)
        {
            return Enumerable.Range(0, 127).Select(i => new { i, mv = 450 + i * 25 / 4 })
                .Select(x => new VfPoint { Slot = x.i, Mv = x.mv, StockMhz = x.mv <= 650 ? 600 : Math.Min(3090, 600 + (x.mv - 650) * 6 - lower) }).ToList();
        }

        static List<GpuCurvePoint> C(params int[] v) { return Enumerable.Range(0, v.Length / 2).Select(i => new GpuCurvePoint { Mv = v[i * 2], Mhz = v[i * 2 + 1] }).ToList(); }

        // The lowest voltage at which a curve allows a clock.
        static int Needs(IEnumerable<VfPoint> steps, Func<VfPoint, int> clock, int mhz) { return steps.Where(p => clock(p) >= mhz).Select(p => p.Mv).DefaultIfEmpty(int.MaxValue).Min(); }

        [Fact]
        public void NoClockNeedsMoreVoltageThanFromTheFactory()
        {
            var stock = Stock();
            var random = new Random(7);
            for (int n = 0; n < 2000; n++)
            {
                // Any curve the text can hold, sensible or not.
                int count = random.Next(2, 8);
                var mv = Enumerable.Range(GpuCurveRules.MvMin, 900).OrderBy(x => random.Next()).Take(count).OrderBy(x => x).ToList();
                var mhz = Enumerable.Range(0, count).Select(x => random.Next(GpuCurveRules.MhzMin, GpuCurveRules.MhzMax)).OrderBy(x => x).ToList();
                var curve = mv.Zip(mhz, (a, b) => new GpuCurvePoint { Mv = a, Mhz = b }).ToList();
                if (!GpuCurveRules.Valid(curve)) continue;
                var offsets = GpuCurveRules.Offsets(curve, stock);
                int top = GpuCurveRules.Top(curve);
                for (int clock = 600; clock <= top; clock += 45)
                    Assert.True(Needs(stock, p => p.StockMhz + offsets[p.Slot], clock) <= Needs(stock, p => p.StockMhz, clock));
                var most = GpuCurveRules.Highest(curve, stock);
                // The last check agrees with the rules, and refuses what is too far above stock.
                Assert.Equal(most == null || most.OffsetMhz <= GpuCurveRules.MaxAboveStock, GpuCurveRules.Allowed(offsets, stock, top));
            }
        }

        [Fact]
        public void Offsets_FollowTheCurve()
        {
            var stock = Stock();
            var curve = C(800, 1700, 900, 2300);
            var o = GpuCurveRules.Offsets(curve, stock);
            Func<int, int> clock = mv => { var p = stock.Last(x => x.Mv <= mv); return p.StockMhz + o[p.Slot]; };
            Assert.Equal(1700, clock(800));
            Assert.Equal(2300, clock(900));
            Assert.InRange(clock(850), 1980, 2000);
            Assert.All(stock.Where(p => p.Mv >= 900), p => Assert.Equal(2300, p.StockMhz + o[p.Slot]));
            Assert.All(stock.Where(p => p.Mv < 800), p => Assert.Equal(0, o[p.Slot]));
            Assert.False(GpuCurveRules.NeedsLimit(o, stock, 2300));
        }

        [Fact]
        public void LowTop_StopsAtTheDriversFloorAndNeedsTheLimit()
        {
            var o = GpuCurveRules.Offsets(C(700, 900, 750, 1200), Stock());
            Assert.Equal(GpuCurveRules.DriverFloor, o.Values.Min());
            Assert.True(GpuCurveRules.NeedsLimit(o, Stock(), 1200));
            Assert.True(GpuCurveRules.Allowed(o, Stock(), 1200));
        }

        [Fact]
        public void Allowed_RefusesWhatTheRulesNeverMake()
        {
            var stock = Stock();
            Func<int, int, Dictionary<int, int>> with = (slot, off) => { var d = stock.ToDictionary(p => p.Slot, p => 0); d[slot] = off; return d; };
            Assert.True(GpuCurveRules.Allowed(with(60, 100), stock, 3090));
            Assert.False(GpuCurveRules.Allowed(with(60, GpuCurveRules.MaxAboveStock + 1), stock, 3600));
            Assert.False(GpuCurveRules.Allowed(with(60, -15), stock, 3090)); // a clock would need more voltage than stock
            Assert.False(GpuCurveRules.Allowed(with(60, 100), stock, 1000)); // past the top
            Assert.False(GpuCurveRules.Allowed(with(999, 0), stock, 3090)); // a step that does not exist
            Assert.False(GpuCurveRules.Allowed(null, stock, 3090));
            Assert.False(GpuCurveRules.Allowed(new Dictionary<int, int>(), new List<VfPoint>(), 3090));
        }

        [Fact]
        public void Text_ReadsBackAndRefusesBadLines()
        {
            var c = GpuCurveRules.Parse(" 900;2600 \r\n800,2100\n\n850 2400");
            Assert.Equal(new[] { 800, 850, 900 }, c.Select(p => p.Mv));
            Assert.Equal(GpuCurveRules.Text(c), GpuCurveRules.Text(GpuCurveRules.Parse(GpuCurveRules.Text(c))));
            Assert.Empty(GpuCurveRules.Parse(""));
            foreach (var bad in new[] { "900", "900,abc", "900,-2600", "9000,2600", "900,26000", "800,2100\n900,", "0.9,2600", "900,2600,1" }) Assert.Null(GpuCurveRules.Parse(bad));
        }

        [Fact]
        public void Valid_NeedsARisingCurve()
        {
            Assert.True(GpuCurveRules.Valid(C(800, 2000, 900, 2000)));
            Assert.False(GpuCurveRules.Valid(null));
            Assert.False(GpuCurveRules.Valid(C()));
            Assert.False(GpuCurveRules.Valid(C(800, 2000)));
            Assert.False(GpuCurveRules.Valid(C(800, 2000, 800, 2100)));
            Assert.False(GpuCurveRules.Valid(C(800, 2000, 900, 1990)));
            Assert.False(GpuCurveRules.Valid(C(100, 2000, 900, 2100)));
        }

        [Fact]
        public void Learn_KeepsTheHighestClocks()
        {
            int rise;
            var k = GpuCurveRules.Learn(null, "A", "1", Stock(200), out rise);
            Assert.Equal(0, rise);
            // A reading at rest is too low; the one under load counts from then on.
            k = GpuCurveRules.Learn(k, "A", "1", Stock(), out rise);
            Assert.Equal(200, rise);
            k = GpuCurveRules.Learn(k, "A", "1", Stock(200), out rise);
            Assert.Equal(0, rise);
            Assert.Equal(Stock().Select(p => p.StockMhz), k.Points.Select(p => p.StockMhz));
            // Another driver starts again.
            Assert.False(GpuCurveRules.SameGpu(k, "A", "2", Stock()));
            Assert.Equal(Stock(200).Select(p => p.StockMhz), GpuCurveRules.Learn(k, "A", "2", Stock(200), out rise).Points.Select(p => p.StockMhz));
        }

        [Fact]
        public void FromStock_HasEveryStepAndRaisesNothing()
        {
            var c = GpuCurveRules.FromStock(Stock());
            Assert.True(GpuCurveRules.Valid(c));
            Assert.Equal(Stock().Select(p => p.Mv + "," + p.StockMhz), c.Select(p => p.Mv + "," + p.Mhz));
            Assert.Null(GpuCurveRules.Highest(c, Stock()));
        }

        [Fact]
        public void Flatten_CapsTheVoltage()
        {
            var c = GpuCurveRules.Suggest(Real(955), GpuCurveRules.Medium);
            int at = c.FindIndex(p => p.Mv == 860), mhz = c[at].Mhz;
            GpuCurveRules.Flatten(c, at);
            Assert.True(GpuCurveRules.Valid(c));
            Assert.Equal(mhz, GpuCurveRules.Top(c));
            Assert.Equal(860, GpuCurveRules.Reaches(c, mhz));
            Assert.True(GpuCurveRules.Allowed(GpuCurveRules.Offsets(c, Real(955).Points), Real(955).Points, mhz));
        }

        // ---------- the driver's tables ----------

        static void Put(byte[] b, int at, int v) { BitConverter.GetBytes(v).CopyTo(b, at); }

        static void Tables(out byte[] info, out byte[] status, out byte[] control)
        {
            info = VfTables.New(VfTables.InfoSize);
            for (int i = 0; i < 140; i++) info[4 + i / 8] |= (byte)(1 << i % 8);
            // Slots 127 to 139 are other clocks: one kind says so in the info table, the other only in the status table.
            for (int i = 0; i < 140; i++) { info[0x44 + i * 24 + 4] = 1; if (i >= 127 && i < 133) Put(info, 0x44 + i * 24, 3); }
            status = VfTables.New(VfTables.StatusSize, info);
            control = VfTables.New(VfTables.ControlSize, info);
            var stock = Stock();
            for (int i = 0; i < 140; i++)
            {
                if (i >= 133) Put(status, 0x44 + i * 28, 1);
                Put(status, 0x44 + i * 28 + 4, i < 127 ? (stock[i].StockMhz + 100) * 1000 : 9000000);
                Put(status, 0x44 + i * 28 + 8, i < 127 ? stock[i].Mv * 1000 : 0);
                Put(control, 0x44 + i * 36 + 0x14, 100000);
                Put(control, 0x44 + i * 36 + 4, 0x5A5A0000 + i);
            }
        }

        // GpuCurveLab's published scan of an RTX 5080 desktop card (docs/screenshots/auto-tuner.png): mV, stock MHz.
        static readonly int[] Rtx5080 = { 725, 225, 760, 929, 785, 1500, 810, 2057, 835, 2222, 860, 2335, 885, 2432, 910, 2537, 935, 2627, 960, 2710, 1015, 2905, 1240, 3290 };

        static StockCurve Real(int loadMv)
        {
            var points = Enumerable.Range(0, 104).Select(i => 725 + i * 5).Select((mv, i) =>
            {
                int k = 0;
                while (k + 4 < Rtx5080.Length && mv >= Rtx5080[k + 2]) k += 2;
                return new VfPoint { Slot = i, Mv = mv, StockMhz = Rtx5080[k + 1] + (Rtx5080[k + 3] - Rtx5080[k + 1]) * (mv - Rtx5080[k]) / (Rtx5080[k + 2] - Rtx5080[k]) };
            }).ToList();
            return new StockCurve { Gpu = "g", Driver = "d", LoadMv = loadMv, Points = points };
        }

        [Fact]
        public void Suggest_CoversTheWholeCurve()
        {
            foreach (int load in Enumerable.Range(0, 71).Select(i => 850 + i * 5))
            {
                var stock = Real(load);
                int voltage = load;
                foreach (int raise in new[] { GpuCurveRules.Careful, GpuCurveRules.Medium, GpuCurveRules.Strong })
                {
                    string at = load + " mV, +" + raise;
                    var c = GpuCurveRules.Suggest(stock, raise);
                    Assert.True(GpuCurveRules.Valid(c), at);
                    // Every step, and the GPU's own highest clock at the end.
                    Assert.Equal(stock.Points.Select(p => p.Mv), c.Select(p => p.Mv));
                    Assert.Equal(stock.Points.Last().StockMhz, GpuCurveRules.Top(c));
                    var offsets = GpuCurveRules.Offsets(c, stock.Points);
                    Assert.True(GpuCurveRules.Allowed(offsets, stock.Points, GpuCurveRules.Top(c)), at);
                    Assert.All(offsets.Values, o => Assert.InRange(o, 0, raise));
                    // Full where the GPU works, nothing at the ends.
                    Assert.All(stock.Points.Where(p => p.Mv >= Math.Max(760, load - 150) && p.Mv <= load), p => Assert.InRange(offsets[p.Slot], Math.Min(raise - 4, GpuCurveRules.Top(c) - p.StockMhz), raise));
                    Assert.Equal(0, offsets[stock.Points[0].Slot]);
                    Assert.Equal(0, offsets[stock.Points.Last().Slot]);
                    // The clock under load comes at a lower voltage with each size.
                    int now = GpuCurveRules.Reaches(c, GpuCurveRules.LoadMhz(stock));
                    Assert.True(now < voltage, at);
                    voltage = now;
                }
            }
        }

        [Fact]
        public void Suggest_StaysUnderWhatTheScannedCardHeld()
        {
            var c = GpuCurveRules.Suggest(Real(955), GpuCurveRules.Strong);
            foreach (var h in new Dictionary<int, int> { { 810, 2505 }, { 835, 2655 }, { 860, 2655 }, { 885, 2730 }, { 910, 2790 } })
                Assert.True(c.First(p => p.Mv == h.Key).Mhz < h.Value, h.Key + " mV");
        }

        [Fact]
        public void Suggest_NeedsTheVoltageUnderLoad()
        {
            Assert.Null(GpuCurveRules.Suggest(null, 100));
            Assert.Null(GpuCurveRules.Suggest(Real(0), 100));
            Assert.Null(GpuCurveRules.Suggest(Real(725), 100));
            Assert.Null(GpuCurveRules.Suggest(Real(955), 0));
            Assert.Null(GpuCurveRules.Suggest(Real(955), GpuCurveRules.MaxAboveStock + 5));
        }

        [Fact]
        public void VoltageUnderLoad_KeepsTheHighestAndStaysWithTheGpu()
        {
            var k = Real(0);
            Assert.Same(k, GpuCurveRules.SeenLoad(k, 0));
            Assert.Same(k, GpuCurveRules.SeenLoad(k, 5000));
            k = GpuCurveRules.SeenLoad(k, 950);
            Assert.Equal(950, k.LoadMv);
            Assert.Same(k, GpuCurveRules.SeenLoad(k, 900));
            int rise;
            Assert.Equal(950, GpuCurveRules.Learn(k, "g", "d", k.Points, out rise).LoadMv);
            Assert.Equal(0, GpuCurveRules.Learn(k, "g", "new driver", k.Points, out rise).LoadMv);
        }

        [Fact]
        public void Tables_ReadTheCoreSteps()
        {
            byte[] info, status, control;
            Tables(out info, out status, out control);
            Assert.Equal(new[] { 0x0001182C, 0x00011C28, 0x00012420 }, new[] { info, status, control }.Select(b => BitConverter.ToInt32(b, 0)));
            var p = VfTables.Read(info, status, control);
            Assert.Equal(Stock().Select(x => x.StockMhz), p.Select(x => x.StockMhz));
            Assert.Equal(Stock().Select(x => x.Mv), p.Select(x => x.Mv));
            Assert.All(p, x => Assert.Equal(100, x.OffsetMhz));
            Assert.True(GpuCurveRules.Plausible(p));
        }

        [Fact]
        public void Tables_ChangeOnlyTheOffsetsOfTheCoreSteps()
        {
            byte[] info, status, control;
            Tables(out info, out status, out control);
            var before = (byte[])control.Clone();
            var offsets = Enumerable.Range(0, 127).ToDictionary(i => i, i => -i);
            VfTables.SetOffsets(info, status, control, offsets);
            for (int at = 0; at < control.Length; at++)
            {
                int i = (at - 0x44) / 36, field = (at - 0x44) % 36;
                if (at >= 0x44 && i < 127 && field >= 0x14 && field < 0x18) continue;
                Assert.Equal(before[at], control[at]);
            }
            Assert.True(GpuCurveRules.StillThere(offsets, VfTables.Read(info, status, control)));
            Assert.False(GpuCurveRules.StillThere(offsets, VfTables.Read(info, status, before)));
        }

        [Fact]
        public void Plausible_RefusesOtherAnswers()
        {
            Assert.False(GpuCurveRules.Plausible(null));
            Assert.False(GpuCurveRules.Plausible(new List<VfPoint>()));
            var zero = Stock(); foreach (var p in zero) p.StockMhz = 0;
            Assert.False(GpuCurveRules.Plausible(zero));
            var falls = Stock(); falls[100].StockMhz = 700;
            Assert.False(GpuCurveRules.Plausible(falls));
        }

        // ---------- settings and source ----------

        [Fact]
        public void Settings_AreOffAndADamagedCurveIsDropped()
        {
            var s = new AppSettings();
            Assert.False(s.GpuCurveAck || s.GpuCurveEnabled);
            Assert.Empty(s.GpuCurve);
            s.GpuCurve = new List<GpuCurvePoint> { new GpuCurvePoint { Mv = 800, Mhz = 2000 }, null };
            s.Normalize();
            Assert.Empty(s.GpuCurve);
        }

        [Fact]
        public void ChangedCurve_IsAPendingChange()
        {
            var live = new AppSettings { GpuCurve = C(800, 2000, 900, 2500) };
            var same = PendingChanges.Copy(live); same.GpuCurve = C(800, 2000, 900, 2500);
            Assert.Empty(PendingChanges.Diff(live, PendingChanges.Copy(live), same));
            same.GpuCurve = C(800, 2000, 900, 2515);
            Assert.Equal("2 points, up to 2515 MHz at 900 mV", Assert.Single(PendingChanges.Diff(live, PendingChanges.Copy(live), same)).New);
        }

        // One private write, and only after the check; the voltage is only ever read.
        [Fact]
        public void DriverCode_ChecksBeforeItsOnlyWrite()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(d.FullName, "RogControl.csproj"))) d = d.Parent;
            string s = File.ReadAllText(Path.Combine(d.FullName, "Services", "NvidiaCurve.cs"));
            Assert.Single(Regex.Matches(s, @"Call\(SetControl"));
            Assert.Equal(new[] { "GetInfo", "GetStatus", "GetControl", "SetControl", "GetVoltage" }, Regex.Matches(s, @"(\w+) = 0x[0-9A-F]{8}").Select(m => m.Groups[1].Value));
            Assert.Contains("static string Write(", s);
            Assert.DoesNotContain("public static string Write(", s);
            Assert.Equal(new[] { "null", "offsets" }, Regex.Matches(s, @"return Write\((\w+)\)").Select(m => m.Groups[1].Value));
            Assert.Contains("if (!GpuCurveRules.Allowed(offsets, stock, top)) return", s);
        }
    }
}
