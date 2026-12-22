using System;
using System.Collections.Generic;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class HardwareRulesTests
    {
        const uint FireRange = 17;
        const string RileysCpu = "AMD Ryzen 9 9955HX 16-Core Processor";

        // ---------- the G614PW: these must never change by accident ----------

        [Fact]
        public void G614PW_KeepsItsPowerLimits()
        {
            var c = SmuCeilings.For(FireRange, RileysCpu);
            Assert.Equal(new[] { 125, 125, 145 }, new[] { c.Stapm, c.Slow, c.Fast });
            var a = AsusModelLimits.For("ROG Strix G16 G614PW_G614PW");
            Assert.Equal(new[] { 150, 40, 25 }, new[] { a.Total, a.CrossLoad, a.GpuBoost });
        }

        [Fact]
        public void G614PW_KeepsPerCoreUndervolt() { Assert.Null(CurveLayout.Problem(FireRange, new[] { 8, 8 })); }

        [Theory]
        [InlineData(false, 71, 60, 71)]          // NVIDIA GPU on: its own temperature
        [InlineData(true, double.NaN, 60, 60)]   // Eco: the CPU's
        [InlineData(false, double.NaN, 60, double.NaN)] // no reading: the firmware takes over
        public void G614PW_KeepsItsFanTemperature(bool eco, double gpu, double cpu, double want)
        {
            Assert.Equal(want, FanGpu.Temp(Support.Yes, eco, gpu, cpu, 1));
        }

        [Fact]
        public void G614PW_AsusPartsAreNeverHiddenByTheMaker()
        {
            Assert.Equal(Support.Yes, SupportRules.Asus("ASUSTeK COMPUTER INC.", true));
            Assert.Equal(Support.Unknown, SupportRules.Asus("ASUSTeK COMPUTER INC.", false));
        }

        // ---------- other PCs ----------

        [Fact]
        public void Asus_OtherMakersHaveNoAsusParts()
        {
            Assert.Equal(Support.No, SupportRules.Asus("LENOVO", false));
            Assert.Equal(Support.Unknown, SupportRules.Asus("", false));
            Assert.Equal(Support.No, SupportRules.WithAsus(Support.No, Support.Unknown));
            Assert.Equal(Support.Unknown, SupportRules.WithAsus(Support.Unknown, Support.Unknown));
        }

        [Fact]
        public void Smu_OnlyAClearNoHides()
        {
            Assert.Equal(Support.No, SupportRules.Smu(false, false, false));
            Assert.Equal(Support.Unknown, SupportRules.Smu(true, false, false));
            Assert.Equal(Support.No, SupportRules.Smu(true, true, false));
            Assert.Equal(Support.Yes, SupportRules.Smu(true, true, true));
        }

        [Theory]
        [InlineData(23u, "AMD Ryzen 7 7840U w/ Radeon 780M Graphics", 30, 32, 34)]
        [InlineData(23u, "AMD Ryzen 9 7940HS w/ Radeon 780M Graphics", 55, 65, 70)]
        [InlineData(10u, "AMD Ryzen 7 6800H with Radeon Graphics", 65, 75, 80)]
        [InlineData(10u, "AMD Ryzen 9 6980HX with Radeon Graphics", 85, 90, 95)]
        [InlineData(31u, "AMD Ryzen AI 9 HX 370 w/ Radeon 890M", 85, 90, 95)]
        [InlineData(33u, "AMD Ryzen AI 7 350 w/ Radeon 860M", 30, 32, 34)]
        [InlineData(25u, "AMD Ryzen 5 7520U with Radeon Graphics", 28, 28, 28)]
        [InlineData(28u, "AMD Ryzen 9 7945HX with Radeon Graphics", 125, 125, 145)]
        [InlineData(12u, "", 30, 32, 34)]
        public void Ceilings_FollowTheProcessor(uint code, string name, int stapm, int slow, int fast)
        {
            var c = SmuCeilings.For(code, name);
            Assert.Equal(new[] { stapm, slow, fast }, new[] { c.Stapm, c.Slow, c.Fast });
        }

        [Fact]
        public void Ceilings_FactoryLimitsRaiseThemWithinReason()
        {
            var c = SmuCeilings.WithFactory(new SmuCeiling(30, 32, 34), 45, double.NaN, 900);
            Assert.Equal(new[] { 45, 32, 34 }, new[] { c.Stapm, c.Slow, c.Fast });
            Assert.Equal(30, SmuCeilings.WithFactory(new SmuCeiling(30, 32, 34), 10, 10, 10).Stapm);
            Assert.Equal(125, SmuCeilings.WithFactory(SmuCeilings.Hx, 200, 200, 200).Stapm);
        }

        [Fact]
        public void PerCore_OnlyOnFullChips()
        {
            Assert.NotNull(CurveLayout.Problem(FireRange, new[] { 6, 6 }));
            Assert.NotNull(CurveLayout.Problem(FireRange, new[] { 8, 6 }));
            Assert.Null(CurveLayout.Problem(16, new[] { 8 }));
            Assert.Null(CurveLayout.Problem(31, new[] { 4, 8 }));
            Assert.NotNull(CurveLayout.Problem(31, new[] { 4, 6 }));
            Assert.NotNull(CurveLayout.Problem(23, new[] { 6 }));
            Assert.NotNull(CurveLayout.Problem(999, new[] { 8 }));
            Assert.NotNull(CurveLayout.Problem(FireRange, new int[0]));
        }

        [Fact]
        public void Fans_WithoutNvidia()
        {
            Assert.Equal(60, FanGpu.Temp(Support.No, false, double.NaN, 60, 1));
            Assert.Equal(75, FanGpu.Temp(Support.No, false, 75, 60, 2));
            // A separate AMD GPU that gives no reading: never guess.
            Assert.True(double.IsNaN(FanGpu.Temp(Support.No, false, double.NaN, 60, 2)));
            Assert.True(double.IsNaN(FanGpu.Temp(Support.Unknown, false, double.NaN, 60, 1)));
            Assert.True(double.IsNaN(FanGpu.Temp(Support.No, false, double.NaN, double.NaN, 1)));
        }

        [Fact]
        public void CoreKinds_AreRead()
        {
            const uint differ = 1u << 30;
            Assert.Equal(CoreKind.Standard, CoreKinds.FromAmd(0, 1u << 28));
            Assert.Equal(CoreKind.Performance, CoreKinds.FromAmd(differ, 0x0FFFFFFF));
            Assert.Equal(CoreKind.Efficient, CoreKinds.FromAmd(differ, 1u << 28));
            Assert.Equal(CoreKind.LowPower, CoreKinds.FromAmd(differ, 2u << 28));
            Assert.Equal(CoreKind.Performance, CoreKinds.FromIntel(0x40000001, true));
            Assert.Equal(CoreKind.Efficient, CoreKinds.FromIntel(0x20000001, true));
            Assert.Equal(CoreKind.LowPower, CoreKinds.FromIntel(0x20000001, false));
            Assert.Equal(CoreKind.Standard, CoreKinds.FromIntel(0, true));
        }

        [Fact]
        public void CoreKinds_ShowOnlyWhenTheyDiffer()
        {
            Assert.All(CoreKinds.Clean(new[] { CoreKind.Performance, CoreKind.Performance }), k => Assert.Equal(CoreKind.Standard, k));
            var mixed = Enumerable.Repeat(CoreKind.Efficient, 8).Concat(Enumerable.Repeat(CoreKind.Performance, 4)).Append(CoreKind.LowPower).ToList();
            Assert.Equal("4 P-cores, 8 E-cores, 1 low-power E-core", CoreKinds.Summary(CoreKinds.Clean(mixed)));
            Assert.Equal("", CoreKinds.Summary(new List<CoreKind> { CoreKind.Standard }));
        }

        [Theory]
        [InlineData("ROG Zephyrus G14 GA403UV_GA403UV", 90, 25)]
        [InlineData("ROG Zephyrus G14 GA403UM_GA403UM", 90, 15)]
        [InlineData("ROG Ally RC71L_RC71L", 50, 25)]
        [InlineData("ROG Flow Z13 GZ302EA_GZ302EA", 93, 25)]
        [InlineData(null, 150, 25)]
        public void AsusModels_WithLowerRanges(string model, int total, int boost)
        {
            var l = AsusModelLimits.For(model);
            Assert.Equal(new[] { total, boost }, new[] { l.Total, l.GpuBoost });
        }

        [Fact]
        public void VivobookModes_SwapTurboAndSilent()
        {
            Assert.Equal(new[] { 0, 2, 1, 3, int.MinValue }, new[] { 0, 1, 2, 3, int.MinValue }.Select(VivoMode.Swap));
        }
    }
}
