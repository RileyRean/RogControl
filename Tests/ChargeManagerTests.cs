using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // Switching the charge limit off must lift a limit RogControl set, and must leave any other limit alone. Every settings
    // change goes through Engine.SettingsChanged, which calls Reset() before the next Tick: the tests do the same.
    public class ChargeManagerTests
    {
        readonly AsusAcpi _acpi = new AsusAcpi();
        readonly ChargeManager _charge = new ChargeManager { RateWriter = pct => true };
        readonly AppSettings _s = new AppSettings { ChargeLimitEnabled = true, ChargeLimitPercent = 80, PluggedMinutesBeforeLimit = 0 };
        readonly BatteryInfo _b = new BatteryInfo { Present = true, OnAc = true, Percent = 70 };

        [Fact]
        public void OnlyTheBatteryLimitDeviceIsAllowed()
        {
            Assert.True(ChargeManager.IsAllowedDevice("0x00120057"));
            foreach (var id in new[] { "0x00120075", "0x00110024", "0x00090020", "", null, "x" }) Assert.False(ChargeManager.IsAllowedDevice(id));
            Assert.Equal(0x00120057u, ChargeManager.DeviceOf(new AppSettings { AsusBatteryLimitDeviceId = "0x00120075" }));
        }

        string Tick(bool dry = false) { return _charge.Tick(_b, _s, _acpi, dry); }

        void SetLimitThenSwitchOff()
        {
            Tick();
            Assert.Equal(new[] { 80 }, _acpi.Writes);
            _s.ChargeLimitEnabled = false;
            _charge.Reset();
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]    // 'Reset all settings' also turns dry run on; undoing our own write is allowed
        [InlineData(false, true)]
        public void SwitchedOff_LiftsOwnLimitOnce(bool onAc, bool dry)
        {
            SetLimitThenSwitchOff();
            _b.OnAc = onAc;
            Tick(dry); Tick(dry);
            _charge.Reset();
            Tick(dry);
            Assert.Equal(new[] { 80, 100 }, _acpi.Writes);
        }

        [Fact]
        public void SwitchedOff_AlsoEndsApplyLimitNow()
        {
            _charge.ApplyOverride = true;
            SetLimitThenSwitchOff();
            Tick();
            Assert.Equal(new[] { 80, 100 }, _acpi.Writes);
            Assert.False(_charge.ApplyOverride);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SwitchedOff_LeavesALimitOfAnotherProgramAlone(bool onAc)
        {
            _s.ChargeLimitEnabled = false;
            _b.OnAc = onAc;
            Tick(); _charge.Reset(); Tick();
            Assert.Empty(_acpi.Writes);
        }

        [Fact]
        public void DryRun_WritesNothingAndOwnsNothing()
        {
            Tick(true);
            _s.ChargeLimitEnabled = false;
            _charge.Reset();
            Tick(true); Tick(false);
            Assert.Empty(_acpi.Writes);
        }

        [Fact]
        public void FailedLift_IsStillOwed()
        {
            SetLimitThenSwitchOff();
            _acpi.Answer = 0;
            Assert.Contains("FAILED", Tick());
            _acpi.Answer = 1;
            _charge.Reset();   // also clears the 60 s wait
            Tick(); Tick();
            Assert.Equal(new[] { 80, 100, 100 }, _acpi.Writes);
        }
    }
}
