using System;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class PowerRulesTests
    {
        static readonly DateTime Boot = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc);
        static readonly DateTime Changed = Boot.AddHours(2);

        static bool Waits(DateTime boot, double uptimeMinutes, bool poweredOff, bool switched, DateTime? changed = null)
        {
            return PowerRules.MuxWaits(Boot, changed ?? Changed, boot, TimeSpan.FromMinutes(uptimeMinutes), poweredOff, switched);
        }

        [Fact]
        public void MuxChange_WaitsInTheSameWindowsStart_AlsoAfterAnAppRestartAndAClockCorrection()
        {
            Assert.True(Waits(Boot, 121, false, false));
            Assert.True(Waits(Boot.AddSeconds(40), 600, false, false));
            // The firmware reports the new mode at once, before the switch really happened.
            Assert.True(Waits(Boot, 121, false, true));
            // The clock was set forward by hours, but Windows logged no start.
            Assert.True(Waits(Boot.AddHours(5), 200, false, true));
        }

        [Fact]
        public void MuxChange_IsOverAfterARestart()
        {
            Assert.False(Waits(Changed.AddMinutes(1), 5, true, false));
            // The shorter uptime is proof enough without the Windows log.
            Assert.False(Waits(Changed.AddMinutes(1), 5, false, false));
            // Looked at much later than the uptime at the change.
            Assert.False(Waits(Changed.AddMinutes(1), 500, true, false));
        }

        [Fact]
        public void MuxChange_AfterFastStartup_CountsOnlyWhenTheScreensAgree()
        {
            Assert.True(Waits(Boot, 700, true, false));
            Assert.False(Waits(Boot, 700, true, true));
        }

        [Fact]
        public void MuxChange_RightAfterTheStart_IsNotLiftedByASmallClockCorrection()
        {
            var early = Boot.AddSeconds(20);
            Assert.True(Waits(Boot.AddSeconds(45), 30, true, false, early));
            Assert.False(Waits(Boot.AddMinutes(3), 30, true, false, early));
        }

        [Fact]
        public void RefreshRate_IsPutBackOnlyFromRogControlsOwnRate()
        {
            var rates = new[] { 60, 120, 240 };
            Assert.Equal(240, PowerRules.RateBack(240, 60, 60, rates));
            Assert.Equal(240, PowerRules.RateBack(240, 60, 59, rates));   // Windows reports 59 for 60
            Assert.Equal(120, PowerRules.RateBack(120, 60, 60, rates));   // not the maximum
            Assert.Equal(0, PowerRules.RateBack(240, 60, 120, rates));    // chosen by the user since
            Assert.Equal(0, PowerRules.RateBack(0, 0, 60, rates));        // never changed
            Assert.Equal(144, PowerRules.RateBack(240, 60, 60, new[] { 60, 144 }));   // another screen
        }

        [Fact]
        public void WakeWatch_TwoGoodProbesAreHealthy()
        {
            var w = new WakeWatch();
            Assert.Equal(WakeState.Watching, w.Next(3, "does not answer"));
            Assert.Equal(WakeState.Watching, w.Next(6, null));
            Assert.Equal(WakeState.Healthy, w.Next(9, null));
        }

        [Fact]
        public void WakeWatch_FailsOnlyOnAProbeThatFailedAfterTheLimit()
        {
            var w = new WakeWatch();
            Assert.Equal(WakeState.Watching, w.Next(57, "does not answer"));
            Assert.Equal(WakeState.Watching, w.Next(61, null));
            Assert.Equal(WakeState.Failed, w.Next(64, "does not answer"));
            Assert.Equal(WakeState.Watching, new WakeWatch().Next(19, "Microsoft basic display driver"));
            Assert.Equal(WakeState.Failed, new WakeWatch().Next(20, "Microsoft basic display driver"));
        }
    }
}
