using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The delay before the charge limit counts from plugging in, not from the start of RogControl.
    public class ChargeDelayTests
    {
        readonly AsusAcpi _acpi = new AsusAcpi();
        readonly ChargeManager _charge = new ChargeManager { RateWriter = pct => true };
        readonly AppSettings _s = new AppSettings { ChargeLimitEnabled = true, ChargeLimitPercent = 80, PluggedMinutesBeforeLimit = 30 };
        readonly BatteryInfo _b = new BatteryInfo { Present = true, OnAc = true, Percent = 80 };

        string Tick() { return _charge.Tick(_b, _s, _acpi, false); }

        [Fact]
        public void StartedOnMains_KeepsTheLimit()
        {
            Assert.Contains("80%", Tick());
            Tick();
            Assert.Equal(new[] { 80 }, _acpi.Writes);
        }

        [Fact]
        public void PluggedInLater_WaitsForTheDelay()
        {
            _b.OnAc = false;
            Tick();
            _b.OnAc = true;
            Assert.Contains("limit 80% in", Tick());
            Assert.Equal(new[] { 100 }, _acpi.Writes);
        }

        [Fact]
        public void PluggedInAgainAfterAStartOnMains_WaitsForTheDelay()
        {
            Tick();
            _b.OnAc = false; Tick();
            _b.OnAc = true;
            Assert.Contains("limit 80% in", Tick());
            Assert.Equal(new[] { 80, 100 }, _acpi.Writes);
        }

        [Fact]
        public void FullChargeStillWinsAfterAStartOnMains()
        {
            Tick();
            _charge.FullOverride = true;
            Tick();
            Assert.Equal(new[] { 80, 100 }, _acpi.Writes);
        }
    }
}
