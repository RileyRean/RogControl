using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The GPU test (Services/GpuTestRules.cs).
    public class GpuTestTests
    {
        static uint[] Output()
        {
            var o = new uint[GpuTestRules.Threads * GpuTestRules.Blocks];
            for (int i = 0; i < o.Length; i++) o[i] = (uint)(i % GpuTestRules.Threads) * 2654435761u;
            return o;
        }

        [Fact]
        public void OneWrongNumberIsFound()
        {
            var good = Output();
            var agreed = GpuTestRules.Agreed(good);
            Assert.True(GpuTestRules.Right(good, agreed));
            foreach (int at in new[] { 0, 255, 256, 300000, good.Length - 1 })
                foreach (int bit in new[] { 0, 31 })
                {
                    var bad = Output();
                    bad[at] ^= 1u << bit;
                    Assert.False(GpuTestRules.Right(bad, agreed), at + " bit " + bit);
                    // Also when the very first run has it: the other blocks outvote it.
                    Assert.Equal(agreed, GpuTestRules.Agreed(bad));
                }
        }

        [Fact]
        public void NoAnswerWithoutAMajority()
        {
            var o = Output();
            for (int b = 0; b < GpuTestRules.Blocks; b++) o[b * GpuTestRules.Threads + 7] = (uint)b;
            Assert.Null(GpuTestRules.Agreed(o));
        }

        [Fact]
        public void Share_CoversAllLoadsAndStaysInRange()
        {
            var all = Enumerable.Range(0, 180).Select(GpuTestRules.Share).ToList();
            Assert.All(all, x => Assert.InRange(x, 0.01, 1));
            // The stock clocks are read after 20 s of full load, which a restless start would never give.
            Assert.All(all.Take(40), x => Assert.Equal(1, x));
            Assert.Contains(0.15, all);
            Assert.All(Enumerable.Range(0, 180).Where(GpuTestRules.Settled), s => Assert.Equal(1, GpuTestRules.Share(s)));
        }

        [Theory]
        [InlineData(25, 0.15)]
        [InlineData(25, 0.05)]
        [InlineData(75, 0.6)]
        public void Rest_GivesTheAskedShareWhateverAPieceTakes(double worked, double share)
        {
            Assert.Equal(share, worked / (worked + GpuTestRules.Rest(worked, share)), 6);
            Assert.Equal(0, GpuTestRules.Rest(worked, 1));
        }

        [Fact]
        public void Program_RoundsTheSameWayOnEveryGpu()
        {
            string p = GpuTestRules.Program();
            Assert.DoesNotMatch(new Regex(@"\b(add|mul|mad|fma)\.f32"), p);
            Assert.Equal(48, Regex.Matches(p, @"fma\.rn\.f32").Count);
            // The task must not depend on the block, or the blocks could not be compared.
            Assert.Equal(8, Regex.Matches(p, @"mad\.lo\.u32 %s\d, %r1, ").Count);
            Assert.DoesNotMatch(new Regex(@"mad\.lo\.u32 %s\d, %r[^1]"), p);
        }

        [Fact]
        public void Lines_AreReadStrictly()
        {
            long n;
            Assert.True(GpuTestRules.Checks("at 12", "at", out n)); Assert.Equal(12, n);
            Assert.False(GpuTestRules.Checks("at", "at", out n));
            Assert.False(GpuTestRules.Checks("at -1", "at", out n));
            Assert.False(GpuTestRules.Checks("wrong 3", "at", out n));
            Assert.False(GpuTestRules.Checks(null, "at", out n));
        }

        [Fact]
        public void Compare_UsesTheLatestGoodStockResult()
        {
            var curve = new GpuTestResult { Tuning = "curve", FullMhz = 2310, Outcome = GpuTestRules.Passed };
            var bad = new GpuTestResult { FullMhz = 1000, Outcome = GpuTestRules.Wrong };
            var stock = new GpuTestResult { FullMhz = 2200, Outcome = GpuTestRules.Passed };
            var l = new List<GpuTestResult> { curve, bad, stock };
            Assert.Same(stock, GpuTestRules.Stock(l));
            Assert.Equal(5, GpuTestRules.Faster(curve, stock));
            Assert.Null(GpuTestRules.Faster(stock, stock));
            Assert.Equal(3, GpuTestRules.Clean(l.Concat(new GpuTestResult[] { null })).Count);
        }
    }
}
