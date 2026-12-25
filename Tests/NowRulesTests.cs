using System;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class NowRulesTests
    {
        [Theory]
        [InlineData(80, false, 80)]
        [InlineData(5, false, 5)]
        [InlineData(151, false, null)]
        [InlineData(-1, false, null)]
        [InlineData(int.MinValue, false, null)]
        [InlineData(0, false, null)]
        [InlineData(0, true, 0)]
        public void A_firmware_answer_counts_only_inside_the_range(int answer, bool zeroCounts, int? expected)
        {
            Assert.Equal(expected, NowRules.Limit(answer, zeroCounts ? 0 : 5, 150, zeroCounts));
        }

        [Theory]
        [InlineData(80, 60, 80)]
        [InlineData(-1, 60, 60)]
        [InlineData(0, null, null)]
        [InlineData(255, 0, null)]
        public void Charge_limit_prefers_the_firmware(int firmware, int? registry, int? expected)
        {
            Assert.Equal(expected, NowRules.ChargeLimit(firmware, registry));
        }

        [Theory]
        [InlineData(512, "512 MB")]
        [InlineData(1536, "1.5 GB")]
        [InlineData(4096, "4 GB")]
        public void Memory_sizes(long mb, string expected) { Assert.Equal(expected, NowRules.Memory(mb)); }

        [Theory]
        [InlineData(512L, 4, 1024, 4096L)]   // another size waits for the restart
        [InlineData(4096L, 4, 1024, null)]   // already in use
        [InlineData(4000L, 4, 1024, null)]   // Windows reports a little less
        [InlineData(512L, 0, 1024, null)]    // Auto: the firmware names no size
        [InlineData(null, 4, 1024, null)]
        public void Memory_after_the_next_restart(long? inUse, int firmware, int unit, long? expected)
        {
            Assert.Equal(expected, NowRules.MemoryNext(inUse, firmware, unit));
        }

        [Fact]
        public void Only_a_straight_ramp_is_normal()
        {
            var straight = Enumerable.Range(0, 256).Select(i => (ushort)(i * 257)).ToArray();
            Assert.True(NowRules.NormalRamp(straight));
            Assert.True(NowRules.NormalRamp(straight.Select(v => (ushort)(v & 0xFF00)).ToArray()));
            Assert.False(NowRules.NormalRamp(straight.Select(v => (ushort)(v * 0.9)).ToArray()));
            Assert.False(NowRules.NormalRamp(null));
        }

        [Fact]
        public void Unknown_codes_are_not_reported()
        {
            foreach (var f in new Func<int, string>[] { NowRules.LinkState, NowRules.StandbyNetwork, NowRules.Lid, NowRules.FirmwareMode })
            {
                Assert.NotNull(f(0));
                Assert.Null(f(-1));
                Assert.Null(f(9));
            }
            Assert.Null(NowRules.OnOff(null));
            Assert.Equal("off", NowRules.OnOff(0));
        }
    }
}
