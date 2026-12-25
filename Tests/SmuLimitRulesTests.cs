using System;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // RyzenSmu.SetLimit's last guard: power 1..145 W, Tctl 60..95 C, currents 1..240 A.
    public class SmuLimitRulesTests
    {
        [Theory]
        [InlineData(SmuLimit.Stapm, 1, 145)]
        [InlineData(SmuLimit.Fast, 1, 145)]
        [InlineData(SmuLimit.Slow, 1, 145)]
        [InlineData(SmuLimit.Tctl, 60, 95)]
        [InlineData(SmuLimit.Tdc, 1, 240)]
        [InlineData(SmuLimit.Edc, 1, 240)]
        public void AcceptsExactlyTheRange(SmuLimit l, int min, int max)
        {
            for (int v = -300; v <= 600; v++)
                Assert.True((v >= min && v <= max) == SmuLimitRules.Allowed(l, v), l + " = " + v);
            Assert.False(SmuLimitRules.Allowed(l, int.MinValue));
            Assert.False(SmuLimitRules.Allowed(l, int.MaxValue));
        }

        [Fact]
        public void UnknownLimitIsRefused()
        {
            Assert.False(SmuLimitRules.Allowed((SmuLimit)99, 50));
        }

        [Fact]
        public void EveryLimitHasARange()
        {
            foreach (SmuLimit l in Enum.GetValues(typeof(SmuLimit)))
                if (l != SmuLimit.Ppt) // only on desktop processors: DesktopRulesTests
                    Assert.True(SmuLimitRules.Allowed(l, 60), l + " has no accepted value; add it to SmuLimitRules.Allowed");
        }
    }
}
