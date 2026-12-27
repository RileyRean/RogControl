using System.Linq;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The hard limits as plain numbers. The other tests use the constants, so they follow a changed constant without a word;
    // these do not. Raising one of these is the owner's decision (AI_README rule 7).
    public class SafetyLimitPinsTests
    {
        [Fact]
        public void CurveOptimizer_IsNeverPositive_AndEndsAtMinus50_OrMinus100WhenOptedIn()
        {
            Assert.Equal(0, CurveCodec.Max);
            Assert.Equal(-100, AppSettings.UvHardFloor);
            Assert.Equal(-50, new AppSettings().UvFloor);
            Assert.Equal(-100, new AppSettings { UvExtendedRange = true }.UvFloor);
            Assert.True(CurveCodec.Allowed(0) && CurveCodec.Allowed(-100));
            Assert.False(CurveCodec.Allowed(1) || CurveCodec.Allowed(-101));
        }

        [Fact]
        public void IntelVoltage_IsNeverPositive_AndEndsAtMinus150()
        {
            Assert.Equal(-150, AppSettings.UvIntelFloor);
            Assert.Equal(-150, IntelRules.MinMv);
            Assert.Equal(0, IntelRules.MaxMv);
        }

        [Fact]
        public void GpuCurve_IsAtMost400MhzAboveStock()
        {
            Assert.Equal(400, GpuCurveRules.MaxAboveStock);
            Assert.Equal(-1000, GpuCurveRules.DriverFloor);
            Assert.Equal(new[] { 400, 1300, 200, 3600 }, new[] { GpuCurveRules.MvMin, GpuCurveRules.MvMax, GpuCurveRules.MhzMin, GpuCurveRules.MhzMax });
        }

        [Fact]
        public void NvidiaClocks_KeepTheirRanges()
        {
            Assert.Equal(new[] { -250, -500, 400, 2995 }, new[] { NvClockRules.CoreMin, NvClockRules.MemoryMin, NvClockRules.LimitMin, NvClockRules.LimitMax });
            var gpus = new[] { "RTX 5060", "RTX 5070", "RTX 5070 Ti", "RTX 5080", "RTX 5090", "RTX 4090" }.Select(x => "NVIDIA GeForce " + x + " Laptop GPU").ToList();
            Assert.Equal(new[] { 250, 250, 300, 400, 400, 300 }, gpus.Select(NvClockRules.CoreMax));
            Assert.Equal(new[] { 500, 500, 500, 1000, 1000, 500 }, gpus.Select(NvClockRules.MemoryMax));
        }

        [Fact]
        public void SmuLimits_KeepTheirRanges()
        {
            Assert.Equal(new[] { 145, 60, 95, 240 }, new[] { SmuLimitRules.MaxPowerW, SmuLimitRules.MinTctlC, SmuLimitRules.MaxTctlC, SmuLimitRules.MaxCurrentA });
        }

        [Theory]
        [InlineData(0, 60)]
        [InlineData(95, 95)]
        [InlineData(96, 95)]
        [InlineData(1000, 95)]
        public void FanSafetyTemperature_Is95AtMost(int asked, int used)
        {
            var s = new AppSettings { FanSafetyTemp = asked };
            Assert.Equal(used, FanLinkService.SafetyTemp(s));
            s.Normalize();
            Assert.Equal(used, s.FanSafetyTemp);
        }

        [Fact]
        public void ChargeLimit_GoesToOneDeviceOnly()
        {
            Assert.Equal(0x00120057u, ChargeManager.BatteryLimitDevice);
        }
    }
}
