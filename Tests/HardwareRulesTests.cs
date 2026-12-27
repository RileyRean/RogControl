using System;
using System.Collections.Generic;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class HardwareRulesTests
    {
        const uint Raphael = 16, FireRange = 17, DragonRange = 28;
        const string RileysCpu = "AMD Ryzen 9 8940HX with Radeon Graphics";

        // ---------- the G614PW: these must never change by accident ----------

        [Fact]
        public void G614PW_KeepsItsPowerLimits()
        {
            var c = SmuCeilings.For(DragonRange, RileysCpu);
            Assert.Equal(new[] { 125, 125, 145 }, new[] { c.Stapm, c.Slow, c.Fast });
            var a = AsusModelLimits.For("ROG Strix G16 G614PW_G614PW");
            Assert.Equal(new[] { 150, 40, 25 }, new[] { a.Total, a.CrossLoad, a.GpuBoost });
        }

        // Fire Range (9955HX) has the same limits and layout; Raphael is the same chip as Dragon Range in the desktop package.
        [Theory]
        [InlineData(DragonRange)]
        [InlineData(FireRange)]
        [InlineData(Raphael)]
        public void G614PW_KeepsPerCoreUndervolt(uint code)
        {
            Assert.Null(CurveLayout.Problem(code, new[] { 8, 8 }));
            Assert.Equal(SmuCeilings.Hx, SmuCeilings.For(code, RileysCpu));
        }

        // 8940HX: family 19h, model 61h. Its cores differ in 'highest', which ranks them and is no clock.
        [Theory]
        [InlineData(0x19, 0x61, CoreKind.Standard, 236, 231, 166)]    // Dragon Range
        [InlineData(0x1A, 0x44, CoreKind.Standard, 236, 231, 166)]    // Fire Range
        [InlineData(0x19, 0x61, CoreKind.Standard, 166, 166, 166)]    // all the same: the value itself
        [InlineData(0x19, 0x50, CoreKind.Standard, 255, 255, 255)]
        [InlineData(0x19, 0x74, CoreKind.Standard, 236, 231, 196)]    // Phoenix
        [InlineData(0x1A, 0x24, CoreKind.Performance, 208, 125, 196)] // Strix Point
        [InlineData(0x1A, 0x24, CoreKind.Efficient, 125, 208, 125)]
        public void MaxClock_DoesNotTakeTheRankingForAClock(int family, int model, CoreKind kind, int highest, int other, int want)
        {
            Assert.Equal(want, BoostPerf.Of(family, model, kind, highest, new[] { highest, other }));
        }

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
        [InlineData(30u, "AMD Ryzen 9 270 w/ Radeon 780M Graphics", 55, 65, 70)]
        [InlineData(30u, "AMD Ryzen 7 260 w/ Radeon 780M Graphics", 55, 65, 70)]
        [InlineData(30u, "AMD Ryzen 7 H 255 w/ Radeon 780M Graphics", 55, 65, 70)]
        [InlineData(30u, "AMD Ryzen 5 240 w/ Radeon 760M Graphics", 55, 65, 70)]
        [InlineData(30u, "AMD Ryzen 7 250 w/ Radeon 780M Graphics", 30, 32, 34)]
        [InlineData(30u, "AMD Ryzen 7 PRO 250 w/ Radeon 780M Graphics", 30, 32, 34)]
        [InlineData(24u, "AMD Ryzen 5 220 w/ Radeon 740M Graphics", 30, 32, 34)]
        [InlineData(1u, "AMD Ryzen 7 4800H with Radeon Graphics", 65, 75, 80)]
        [InlineData(1u, "AMD Ryzen 5 4500U with Radeon Graphics", 30, 32, 34)]
        [InlineData(13u, "AMD Ryzen 9 5900HX with Radeon Graphics", 85, 90, 95)]
        [InlineData(13u, "AMD Ryzen 5 5600G with Radeon Graphics", 85, 90, 95)]
        public void Ceilings_FollowTheProcessor(uint code, string name, int stapm, int slow, int fast)
        {
            var c = SmuCeilings.For(code, name);
            Assert.Equal(new[] { stapm, slow, fast }, new[] { c.Stapm, c.Slow, c.Fast });
        }

        [Fact]
        public void Ceilings_FactoryLimitsRaiseThemWithinReason()
        {
            var c = SmuCeilings.WithFactory(new SmuCeiling(30, 32, 34), 45, double.NaN, 900);
            // 900 is misread; slow and fast follow the raised sustained limit, so the three can still rise.
            Assert.Equal(new[] { 45, 45, 45 }, new[] { c.Stapm, c.Slow, c.Fast });
            Assert.Equal(30, SmuCeilings.WithFactory(new SmuCeiling(30, 32, 34), 10, 10, 10).Stapm);
            Assert.Equal(125, SmuCeilings.WithFactory(SmuCeilings.Hx, 200, 200, 200).Stapm);
        }

        [Fact]
        public void Ceilings_CanAlwaysRise()
        {
            foreach (var p in new[] { new SmuCeiling(28, 28, 28), new SmuCeiling(30, 32, 34), new SmuCeiling(55, 65, 70), new SmuCeiling(65, 75, 80), new SmuCeiling(85, 90, 95) })
                for (int s = 0; s < 400; s += 13) for (int l = 0; l < 400; l += 17) for (int f = 0; f < 400; f += 19)
                {
                    var c = SmuCeilings.WithFactory(p, s, l, f);
                    Assert.True(c.Stapm <= c.Slow && c.Slow <= c.Fast);
                    Assert.True(c.Stapm <= 2 * p.Stapm && c.Slow <= 2 * p.Slow && c.Fast <= 2 * p.Fast && c.Fast <= SmuLimitRules.MaxPowerW);
                }
        }

        // ---------- remembered factory limits ----------

        [Fact]
        public void FactoryLimits_RememberTheMakersOnly()
        {
            string text;
            Assert.Null(FactoryLimits.Merge(null, "a", 3, new double[] { 20, 20, 20 }, true, out text));
            Assert.Null(text);
            Assert.Equal(new[] { 54, 65, 0 }, FactoryLimits.Merge(null, "a", 3, new[] { 54, 65.2, double.NaN }, false, out text));
            string file = text;
            // RogControl's own lower limits after a restart of the app: the maker's stay known and nothing is written.
            Assert.Equal(new[] { 54, 65, 0 }, FactoryLimits.Merge(file, "a", 3, new double[] { 20, 20, 20 }, true, out text));
            Assert.Null(text);
            Assert.Equal(new[] { 54, 65, 0 }, FactoryLimits.Merge(file, "a", 3, null, false, out text));
            // Another processor or BIOS version.
            Assert.Null(FactoryLimits.Merge(file, "b", 3, null, false, out text));
            Assert.Equal(new[] { 54, 65, 80 }, FactoryLimits.Merge(file, "a", 3, new double[] { 30, 60, 80 }, false, out text));
            Assert.NotNull(text);
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("null")]
        [InlineData("{\"a\":null}")]
        [InlineData("{\"a\":[50,60]}")]
        [InlineData("{\"a\":[50,60,99999]}")]
        [InlineData("{\"a\":[-5,60,70]}")]
        [InlineData("{\"a\":\"x\"}")]
        public void FactoryLimits_ABrokenFileCountsForNothing(string file)
        {
            string text;
            Assert.Null(FactoryLimits.Merge(file, "a", 3, new double[] { 20, 20, 20 }, true, out text));
            Assert.Equal(new[] { 40, 41, 42 }, FactoryLimits.Merge(file, "a", 3, new double[] { 40, 41, 42 }, false, out text));
        }

        [Fact]
        public void FactoryLimits_StayUnderTheCap()
        {
            var p = new SmuCeiling(30, 32, 34);
            var c = SmuCeilings.Higher(SmuCeilings.WithFactory(p, 40, 40, 40), SmuCeilings.WithFactory(p, 400, 60, 500));
            Assert.Equal(new[] { 40, 60, 60 }, new[] { c.Stapm, c.Slow, c.Fast });
            var i = IntelRules.Higher(IntelRules.Highest("Intel(R) Core(TM) i7-13700H", new IntelLimits(50, 60)), IntelRules.Highest("Intel(R) Core(TM) i7-13700H", new IntelLimits(400, 200)));
            Assert.Equal(new[] { 50, 200 }, new[] { i.Pl1, i.Pl2 });
        }

        [Theory]
        [InlineData(false, 105, 100)]
        [InlineData(true, null, 100)]
        [InlineData(true, 0, 100)]
        [InlineData(true, 90, 100)]
        [InlineData(true, 100, 101)]
        [InlineData(true, 105, 106)]
        [InlineData(true, 106, 100)]
        [InlineData(true, 255, 100)]
        public void Tests_StopAt(bool intel, int? tjMax, int want) { Assert.Equal(want, TestHeat.StopAt(intel, tjMax)); }

        [Theory]
        [InlineData("NVIDIA GeForce RTX 5070 Ti Laptop GPU", true)]
        [InlineData("NVIDIA GeForce GTX 1660 Ti", false)]
        [InlineData("NVIDIA GeForce MX450", false)]
        [InlineData("NVIDIA Graphics Device", true)]
        [InlineData("3D Video Controller", true)]
        public void UndervoltCurve_OnlyOnRtx(string gpu, bool want) { Assert.Equal(want, NvCurveOffer.Offered(new[] { "AMD Radeon(TM) 610M", gpu })); }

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
