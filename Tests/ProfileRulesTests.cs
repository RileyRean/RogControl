using System.Linq;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class ProfileRulesTests
    {
        const string Asus = "ASUSTeK COMPUTER INC.", G614 = "ROG Strix G614PW", R9 = "AMD Ryzen 9 8940HX with Radeon Graphics";

        [Fact]
        public void AFileWithoutThePcCountsAsThisPcs()
        {
            Assert.False(ProfileRules.OtherPc(null, null, null, Asus, G614, R9));
            Assert.False(ProfileRules.OtherPc("", " ", "", Asus, G614, R9));
        }

        [Fact]
        public void OnlyAClearDifferenceMakesAnotherPc()
        {
            Assert.False(ProfileRules.OtherPc(Asus, G614, R9, Asus, G614, R9));
            Assert.False(ProfileRules.OtherPc("asustek computer inc. ", G614, R9, Asus, G614, R9));
            Assert.False(ProfileRules.OtherPc(Asus, G614, R9, Asus, "", ""));
            Assert.True(ProfileRules.OtherPc("LENOVO", "82XV", "Intel(R) Core(TM) i5", Asus, G614, R9));
            // The same main board with another processor.
            Assert.True(ProfileRules.OtherPc(Asus, G614, "AMD Ryzen 7 7800X3D", Asus, G614, R9));
        }

        // By name, so a new setting that belongs to the hardware has to be looked at here.
        [Fact]
        public void WhatIsLeftOut()
        {
            var left = typeof(AppSettings).GetProperties().Where(p => p.CanWrite && ProfileRules.OnlyThatPc(p.Name)).Select(p => p.Name).OrderBy(n => n, System.StringComparer.Ordinal).ToList();
            foreach (var n in new[] { "UvOffset", "UvMin", "UvPerCore", "UvCoreOffsets", "UvIntelCoreMv", "UvIntelCacheMv", "UvApplyOnStart", "GpuCurve", "GpuCurveEnabled", "CpuFanCurve", "GpuFanCurve", "MidFanCurve",
                "FanLinkEnabled", "FanWritesEnabled", "SaverMaxMhz", "BalancedMaxMhz", "PerformanceMaxMhz", "ChargeLimitEnabled", "ChargeLimitPercent" })
                Assert.Contains(n, left);
            foreach (var n in new[] { "PollSeconds", "SaverBoostMode", "GpuPollSeconds", "KeyboardR", "HzGaming", "UseEnergySaver", "PerformanceMaxCores", "StandbyClosedGame", "GameGpuPreference" })
                Assert.DoesNotContain(n, left);
        }

        [Theory]
        [InlineData("LENOVO", "LenovoVantageService", "Lenovo Vantage")]
        [InlineData("LENOVO", "Lenovo Legion Toolkit", "Lenovo Legion Toolkit")]
        [InlineData("Micro-Star International Co., Ltd.", "MSI Center", "MSI Center")]
        [InlineData("HP", "OmenCommandCenterBackground", "OMEN Gaming Hub")]
        [InlineData("Alienware", "AWCC.Service", "Alienware Command Center")]
        [InlineData("GIGABYTE", "GCC", "Gigabyte Control Center")]
        [InlineData("GIGABYTE", "gcc", null)]
        [InlineData("Acer", "PredatorSense", "PredatorSense")]
        [InlineData("Acer", "NitroSense", "NitroSense")]
        [InlineData("Razer", "RazerAppEngine", "Razer Synapse")]
        [InlineData("LENOVO", "MSI Center", null)]
        [InlineData("ASUSTeK COMPUTER INC.", "MSI Center", null)]
        [InlineData("", "LenovoVantageService", null)]
        [InlineData("LENOVO", "steam", null)]
        public void TheMakersOwnApp(string maker, string process, string app) { Assert.Equal(app, MakerApps.Find(maker, process)); }

        [Fact]
        public void NahimicIsNoAsusSoftware()
        {
            Assert.False(MakerApps.CanBeAsus("NahimicService"));
            Assert.True(MakerApps.CanBeAsus("ArmouryCrate.Service"));
            Assert.False(MakerApps.CanBeAsus(""));
        }
    }
}
