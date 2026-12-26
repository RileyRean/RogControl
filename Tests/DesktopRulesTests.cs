using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class DesktopRulesTests
    {
        const uint Matisse = 3, Vermeer = 11, Raphael = 16, GraniteRidge = 17, DragonRange = 28;

        // ---------- the G614PW ----------

        [Theory]
        [InlineData(DragonRange, "AMD Ryzen 9 8940HX with Radeon Graphics")]
        [InlineData(DragonRange, "")]
        [InlineData(GraniteRidge, "AMD Ryzen 9 9955HX with Radeon Graphics")]
        [InlineData(GraniteRidge, "AMD Ryzen 9 9955HX3D")]
        [InlineData(Raphael, "AMD Ryzen 9 7945HX with Radeon Graphics")]
        [InlineData(Raphael, "")]
        public void LaptopProcessorsKeepTheirOwnLimits(uint code, string name) { Assert.False(DesktopCeilings.IsDesktop(code, name)); }

        [Fact]
        public void G614PW_IsALaptop()
        {
            Assert.False(SupportRules.Desktop(2));
            Assert.Equal(Support.Yes, SupportRules.Asus("ASUSTeK COMPUTER INC.", true, false));
            Assert.Equal(Support.Unknown, SupportRules.Asus("ASUSTeK COMPUTER INC.", false, false));
        }

        // ---------- desktops ----------

        [Theory]
        [InlineData(0, false)]
        [InlineData(1, true)]
        [InlineData(2, false)]
        [InlineData(3, true)]
        [InlineData(6, false)]
        [InlineData(8, false)]
        public void Role(int role, bool desktop) { Assert.Equal(desktop, SupportRules.Desktop(role)); }

        [Theory]
        [InlineData(2, true, true, false)]   // laptop, the G614PW too
        [InlineData(2, true, false, false)]  // laptop with its battery taken out
        [InlineData(2, false, true, false)]  // lid not reported
        [InlineData(8, false, true, false)]  // handheld or tablet
        [InlineData(2, false, false, true)]  // mini PC that calls itself mobile
        [InlineData(1, false, false, true)]
        [InlineData(1, false, true, true)]
        [InlineData(1, true, true, false)]   // laptop with the role of a desktop
        public void RoleLidAndBattery(int role, bool lid, bool battery, bool desktop) { Assert.Equal(desktop, SupportRules.Desktop(role, lid, battery)); }

        [Fact]
        public void AnAsusBoardMakesNoAsusLaptop()
        {
            Assert.Equal(Support.No, SupportRules.Asus("ASUS", false, true));
            Assert.Equal(Support.No, SupportRules.Asus("ASUS", true, true, Support.No));
            Assert.Equal(Support.No, SupportRules.Asus("ASUS", true, true, Support.Unknown));
            Assert.Equal(Support.Yes, SupportRules.Asus("ASUSTeK COMPUTER INC.", true, true, Support.Yes));
            Assert.Equal(Support.No, SupportRules.Asus("", false, true));
        }

        [Theory]
        [InlineData(Matisse, "AMD Ryzen 5 3600 6-Core Processor", 105, 142, 95)]
        [InlineData(Matisse, "AMD Ryzen 9 3950X 16-Core Processor", 170, 230, 95)]
        [InlineData(Vermeer, "AMD Ryzen 7 5800X 8-Core Processor", 140, 190, 95)]
        [InlineData(Vermeer, "AMD Ryzen 7 5800X3D 8-Core Processor", 140, 190, 85)]
        [InlineData(Vermeer, "AMD Ryzen 9 5950X 16-Core Processor", 170, 230, 95)]
        [InlineData(Raphael, "AMD Ryzen 9 7950X 16-Core Processor", 230, 310, 95)]
        [InlineData(Raphael, "AMD Ryzen 9 7950X3D 16-Core Processor", 140, 190, 85)]
        [InlineData(Raphael, "AMD Ryzen 5 7600 6-Core Processor", 105, 142, 95)]
        [InlineData(GraniteRidge, "AMD Ryzen 7 9700X 8-Core Processor", 140, 190, 95)]
        [InlineData(Raphael, "AMD Ryzen 9 PRO 7945 12-Core Processor", 105, 142, 95)]
        [InlineData(Vermeer, "AMD Eng Sample", 105, 142, 95)]
        public void Ceilings(uint code, string name, int ppt, int current, int tctl)
        {
            Assert.True(name.Contains("Eng") || DesktopCeilings.IsDesktop(code, name));
            var c = DesktopCeilings.For(code, name);
            Assert.Equal(new[] { ppt, current, tctl }, new[] { c.Ppt, c.Current, c.Tctl });
        }

        [Fact]
        public void OnlyDesktopLimitsInsideTheRangePass()
        {
            var c = new DesktopCeiling(140, 190, 85);
            Assert.True(DesktopCeilings.Allowed(c, SmuLimit.Ppt, 140));
            Assert.False(DesktopCeilings.Allowed(c, SmuLimit.Ppt, 141));
            Assert.False(DesktopCeilings.Allowed(c, SmuLimit.Ppt, 44));
            Assert.True(DesktopCeilings.Allowed(c, SmuLimit.Edc, 190));
            Assert.False(DesktopCeilings.Allowed(c, SmuLimit.Tdc, 191));
            Assert.False(DesktopCeilings.Allowed(c, SmuLimit.Tctl, 86));
            foreach (var l in new[] { SmuLimit.Stapm, SmuLimit.Slow, SmuLimit.Fast }) Assert.False(DesktopCeilings.Allowed(c, l, 65));
            // The laptop's check does not know the desktop limit.
            Assert.False(SmuLimitRules.Allowed(SmuLimit.Ppt, 65));
        }

        [Fact]
        public void Vermeer_PerCoreOnlyWithEveryCoreActive()
        {
            Assert.Null(CurveLayout.Problem(Vermeer, new[] { 8, 8 }));
            Assert.Null(CurveLayout.Problem(Vermeer, new[] { 8 }));
            Assert.NotNull(CurveLayout.Problem(Vermeer, new[] { 6, 6 }));
            Assert.NotNull(CurveLayout.Problem(Vermeer, new[] { 6 }));
        }

        // ---------- graphics cards ----------

        [Theory]
        [InlineData("NVIDIA GeForce RTX 6090")]
        [InlineData("NVIDIA T1000")]
        [InlineData("NVIDIA RTX A2000")]
        [InlineData("NVIDIA GeForce GT 710")]
        [InlineData("")]
        [InlineData(null)]
        public void UnknownNvidiaGpusAreNeverRaised(string gpu)
        {
            Assert.False(NvClockRules.Allowed(gpu, 5, null));
            Assert.False(NvClockRules.Allowed(gpu, null, 5));
            Assert.True(NvClockRules.Allowed(gpu, 0, 0));
            Assert.True(NvClockRules.Allowed(gpu, -100, -100));
        }

        [Fact]
        public void CardPower_FollowsTheDriver()
        {
            var r = NvPowerRules.Fit(150000, 385500, 320000).Value;
            Assert.Equal(new[] { 150, 385, 320 }, new[] { r.Min, r.Max, r.Default });
            Assert.Null(NvPowerRules.Fit(0, 0, 0));
            Assert.Null(NvPowerRules.Fit(150000, 150000, 150000));
            Assert.Null(NvPowerRules.Fit(100000, 300000, 400000));
            Assert.Null(NvPowerRules.Fit(100000, uint.MaxValue, 200000));
        }
    }
}
