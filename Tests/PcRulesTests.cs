using System;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class PcRulesTests
    {
        const Support Yes = Support.Yes, No = Support.No, Unknown = Support.Unknown;
        const string G614PW = "ROG Strix G16 G614PW_G614PW";

        // ---------- the G614PW ----------

        [Fact]
        public void G614PW_StaysAsItWas()
        {
            bool slim = ChargerRules.Slim(false, Yes, 1);
            Assert.False(slim);
            Assert.Equal(120, ChargerRules.Limit(120, slim));
            Assert.True(ChargerRules.UsbCountsAsLow(true, true, slim));
            Assert.False(EnergySaverRules.CannotWork(true, Yes, false));
            Assert.False(EnergySaverRules.CannotWork(false, Yes, false));
            Assert.False(EnergySaverRules.CannotWork(false, Unknown, false));
            Assert.False(FnLockRules.Inverted(G614PW));
            Assert.Equal(0, FnLockRules.Value(true, G614PW));
            Assert.Equal(1, FnLockRules.Value(false, G614PW));
            Assert.True(GpuRules.CanChoose(false, Yes, 1));
            Assert.False(GpuRules.NoTemperature(Yes, false));
            Assert.False(FanRules.NoReadings(Yes, No));
            Assert.Equal("Not touched: ASUS services, boot sound, status LEDs, memory for the AMD graphics, optimal display brightness, keyboard lighting, VRR flag, power limits already sent (they reset at the next restart).",
                ResetRules.NotTouched(Yes, Yes, Yes));
        }

        // ---------- other PCs ----------

        [Theory]
        [InlineData(false, No, 1, true)]
        [InlineData(false, No, 2, false)]
        [InlineData(false, Unknown, 1, false)]
        [InlineData(true, No, 1, false)]
        public void Slim(bool desktop, Support nvidia, int others, bool slim) { Assert.Equal(slim, ChargerRules.Slim(desktop, nvidia, others)); }

        [Theory]
        [InlineData(120, 45)]
        [InlineData(65, 65)]
        [InlineData(121, 121)]
        public void SlimLimit(int saved, int used) { Assert.Equal(used, ChargerRules.Limit(saved, true)); }

        [Fact]
        public void SlimLaptop_UsbChargerIsNormal() { Assert.False(ChargerRules.UsbCountsAsLow(true, true, true)); }

        [Theory]
        [InlineData(false, No, true, true)]
        [InlineData(false, Unknown, true, true)]
        [InlineData(false, Yes, true, false)]   // a UPS
        [InlineData(true, No, true, false)]
        public void EnergySaverCannotWork(bool onAc, Support battery, bool desktop, bool cannot) { Assert.Equal(cannot, EnergySaverRules.CannotWork(onAc, battery, desktop)); }

        [Theory]
        [InlineData("ASUS TUF Gaming A15 FA507NV_FA507NV")]
        [InlineData("ASUS TX Air FA401WV")]
        [InlineData("Vivobook_ASUSLaptop K6502VU")]
        [InlineData("vivobook s550")]
        public void FnLock_Inverted(string model)
        {
            Assert.Equal(1, FnLockRules.Value(true, model));
            Assert.Equal(0, FnLockRules.Value(false, model));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("ROG Zephyrus G16 GU605MI")]
        public void FnLock_NotInverted(string model) { Assert.False(FnLockRules.Inverted(model)); }

        [Theory]
        [InlineData(true, Yes, 0, false)]
        [InlineData(true, Yes, 1, true)]
        [InlineData(true, No, 1, false)]
        [InlineData(true, No, 2, true)]
        [InlineData(false, No, 1, false)]
        [InlineData(false, No, 2, true)]
        [InlineData(false, Yes, 0, true)]
        [InlineData(true, Unknown, 0, true)]
        public void GpuChoice(bool desktop, Support nvidia, int others, bool shown) { Assert.Equal(shown, GpuRules.CanChoose(desktop, nvidia, others)); }

        [Fact]
        public void GpuTemperature()
        {
            Assert.True(GpuRules.NoTemperature(No, false));
            Assert.False(GpuRules.NoTemperature(No, true));
            Assert.False(GpuRules.NoTemperature(Unknown, false));
        }

        static readonly DateTime T0 = new DateTime(2026, 12, 28, 2, 54, 0);

        static DrainWatch FoundWeak()
        {
            var d = new DrainWatch();
            d.Tick(false, false, true, T0);
            d.Tick(false, false, true, T0.AddSeconds(19));
            Assert.False(d.Weak);
            d.Tick(false, false, true, T0.AddSeconds(20));
            Assert.True(d.Weak);
            return d;
        }

        [Fact]
        public void WeakCharger_StaysWeakWhileAnUpdateRuns()
        {
            var d = FoundWeak();
            for (int i = 0; i < 30; i++) { d.Tick(false, true, i % 2 == 0, T0.AddSeconds(23 + 3 * i)); Assert.True(d.Weak); }
            d.Tick(false, false, false, T0.AddSeconds(120));
            Assert.True(d.Weak);
        }

        [Fact]
        public void DrainDuringAnUpdate_IsNotAWeakCharger()
        {
            var d = new DrainWatch();
            for (int i = 0; i < 30; i++) d.Tick(false, true, true, T0.AddSeconds(3 * i));
            Assert.False(d.Weak);
            // The 20 seconds start after the update.
            d.Tick(false, false, true, T0.AddSeconds(90));
            d.Tick(false, false, true, T0.AddSeconds(100));
            Assert.False(d.Weak);
            d.Tick(false, false, true, T0.AddSeconds(110));
            Assert.True(d.Weak);
        }

        [Fact]
        public void WeakCharger_IsForgottenInAGameAndWhenUnplugged()
        {
            var d = FoundWeak();
            d.Tick(true, false, true, T0.AddSeconds(23));
            Assert.False(d.Weak);
            d = FoundWeak();
            d.Reset();
            Assert.False(d.Weak);
        }

        [Theory]
        [InlineData(No, No, true)]
        [InlineData(No, Yes, false)]
        [InlineData(No, Unknown, false)]
        [InlineData(Unknown, No, false)]
        public void FanReadings(Support asus, Support maker, bool none) { Assert.Equal(none, FanRules.NoReadings(asus, maker)); }

        [Theory]
        [InlineData(@"C:\Steam", @"D:\Steam", @"C:\Steam")]          // exists
        [InlineData(@"C:\Gone", @"D:\Steam\", @"D:\Steam")]
        [InlineData(@"C:\Gone", @"E:\Empty", @"C:\Gone")]             // no library there
        [InlineData(@"C:\Gone", @"\\server\Steam", @"C:\Gone")]
        [InlineData(@"C:\Gone", @"..\Steam", @"C:\Gone")]
        [InlineData(@"C:\Gone", null, @"C:\Gone")]
        [InlineData("", @"D:\Steam", "")]
        [InlineData(null, @"D:\Steam", "")]
        public void SteamFolder(string saved, string installed, string used)
        {
            Assert.Equal(used, SteamRules.Folder(saved, installed, p => p == @"C:\Steam" || p == @"D:\Steam\steamapps" || p == @"\\server\Steam\steamapps" || p == @"..\Steam\steamapps"));
        }

        [Fact]
        public void Reset_NamesOnlyWhatIsThere()
        {
            Assert.Equal("Not touched: VRR flag.", ResetRules.NotTouched(No, No, No));
            Assert.Equal("Not touched: VRR flag, power limits already sent (they reset at the next restart).", ResetRules.NotTouched(No, No, Yes));
        }
    }
}
