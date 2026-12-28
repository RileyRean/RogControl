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

        // Loses one point a minute from the first level to the last.
        static void Drain(DrainWatch d, int from, int to, int limit, DateTime t, bool paused = false)
        {
            for (int s = 0; s <= (from - to) * 60; s += 3) d.Tick(false, paused, true, from - s / 60, limit, t.AddSeconds(s));
        }

        static DrainWatch FoundWeak()
        {
            var d = new DrainWatch();
            Drain(d, 60, 58, 80, T0);
            Assert.False(d.Weak);
            d.Tick(false, false, true, 57, 80, T0.AddSeconds(180));
            Assert.True(d.Weak);
            return d;
        }

        // Riley's 330 W charger, 2026-12-27: the battery was at 98 % and the charger counted as weak.
        [Theory]
        [InlineData(100, 95, 100)]  // full, no limit
        [InlineData(98, 80, 80)]    // charged above the limit before it was set
        [InlineData(80, 76, 80)]    // held at the limit
        [InlineData(60, 56, 60)]
        public void DrainAtTheChargeLimit_IsNotAWeakCharger(int from, int to, int limit)
        {
            var d = new DrainWatch();
            Drain(d, from, to, limit, T0);
            Assert.False(d.Weak);
        }

        [Theory]
        [InlineData(100, 92, 100)]
        [InlineData(80, 72, 80)]
        [InlineData(98, 72, 80)]
        [InlineData(40, 37, 80)]
        public void BatteryThatKeepsFalling_IsAWeakCharger(int from, int to, int limit)
        {
            var d = new DrainWatch();
            Drain(d, from, to + 1, limit, T0);
            Assert.False(d.Weak);
            Drain(d, to, to, limit, T0.AddHours(2));
            d.Tick(false, false, true, to, limit, T0.AddHours(2).AddSeconds(20));
            Assert.True(d.Weak);
        }

        [Fact]
        public void ShortDrains_DoNotCount()
        {
            var d = new DrainWatch();
            d.Tick(false, false, false, 60, 80, T0);
            for (int i = 0; i < 40; i++) d.Tick(false, false, i % 5 != 4, 55, 80, T0.AddSeconds(3 * i));
            Assert.False(d.Weak);
        }

        [Fact]
        public void UnknownLevel_IsNotALoss()
        {
            var d = new DrainWatch();
            d.Tick(false, false, true, 60, 80, T0);
            for (int i = 1; i < 30; i++) d.Tick(false, false, true, 0, 80, T0.AddSeconds(3 * i));
            Assert.False(d.Weak);
        }

        [Fact]
        public void WeakCharger_StaysWeakWhileAnUpdateRuns()
        {
            var d = FoundWeak();
            for (int i = 0; i < 30; i++) { d.Tick(false, true, i % 2 == 0, 57, 80, T0.AddSeconds(183 + 3 * i)); Assert.True(d.Weak); }
            d.Tick(false, false, false, 57, 80, T0.AddSeconds(300));
            Assert.True(d.Weak);
        }

        [Fact]
        public void WeakCharger_EndsWhenTheLossIsChargedBack()
        {
            var d = FoundWeak();
            d.Tick(false, false, false, 59, 80, T0.AddSeconds(600));
            Assert.True(d.Weak);
            d.Tick(false, false, false, 60, 80, T0.AddSeconds(900));
            Assert.False(d.Weak);
            // The next loss counts from here.
            Drain(d, 60, 58, 80, T0.AddSeconds(903));
            Assert.False(d.Weak);
        }

        [Fact]
        public void DrainDuringAnUpdate_IsNotAWeakCharger()
        {
            var d = new DrainWatch();
            Drain(d, 60, 50, 80, T0, true);
            Assert.False(d.Weak);
            // The loss counts from the end of the update.
            Drain(d, 50, 48, 80, T0.AddHours(1));
            Assert.False(d.Weak);
            d.Tick(false, false, true, 47, 80, T0.AddHours(1).AddSeconds(180));
            Assert.True(d.Weak);
        }

        [Fact]
        public void WeakCharger_IsForgottenInAGameAndWhenUnplugged()
        {
            var d = FoundWeak();
            d.Tick(true, false, true, 57, 80, T0.AddSeconds(200));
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
