using System;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class PowerRulesTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 28, 2, 54, 0, DateTimeKind.Utc);

        [Fact]
        public void RateHold_FirstSituationAndGamesAtOnce()
        {
            var h = new RateHold();
            Assert.True(h.Ready("normal use", false, T0));
            Assert.True(h.Ready("gaming", true, T0.AddSeconds(3)));
            Assert.False(h.Ready("normal use", false, T0.AddSeconds(6)));
            h.Reset();
            Assert.True(h.Ready("normal use", false, T0.AddSeconds(9)));
        }

        [Fact]
        public void RateHold_ShortSituationChangesNothing()
        {
            var h = new RateHold();
            h.Ready("gaming", true, T0);
            // A launcher ends and the game starts 21 s later.
            for (int s = 3; s < 24; s += 3) Assert.False(h.Ready("normal use", false, T0.AddSeconds(s)));
            Assert.True(h.Ready("gaming", true, T0.AddSeconds(24)));
            // The game ends for good.
            Assert.False(h.Ready("normal use", false, T0.AddSeconds(60)));
            Assert.False(h.Ready("normal use", false, T0.AddSeconds(89)));
            Assert.True(h.Ready("normal use", false, T0.AddSeconds(90)));
        }

        [Fact]
        public void RateHold_AltTabIsTooLateAfterAMinute()
        {
            var h = new RateHold();
            h.Ready("gaming", true, T0);
            Assert.False(h.TooLateForGame(T0.AddSeconds(59)));
            h.Ready("gaming", true, T0.AddSeconds(60));
            Assert.True(h.TooLateForGame(T0.AddSeconds(60)));
            // After a settings change during the game the minute starts again.
            h.Reset();
            h.Ready("gaming", true, T0.AddSeconds(100));
            Assert.False(h.TooLateForGame(T0.AddSeconds(101)));
        }

        [Theory]
        [InlineData(true, 0, false)]            // Ultimate
        [InlineData(true, 1, true)]             // Standard
        [InlineData(true, int.MinValue, true)]  // no answer, or no such switch
        [InlineData(false, 1, false)]
        public void WeakChargerRate_NotInUltimate(bool weak, int mux, bool used) { Assert.Equal(used, PowerRules.WeakChargerRate(weak, mux)); }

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

        [Fact]
        public void PowerMode_TheOneFromBeforeRogControl_GoesBack()
        {
            var m = new ModeMemory();
            m.Changed("ac", "own", "turbo");
            m.Changed("ac", "turbo", "silent");
            Assert.Equal("own", m.Back("ac", "silent", null));
            Assert.Equal("own", m.Back("ac", "other", "silent"));   // one reading is enough
            Assert.Equal("own", m.Back("ac", null, null));
            Assert.Null(m.Back("dc", "silent"));                    // the other power source was never changed
            Assert.Null(m.Back("ac", "chosen", "chosen"));          // chosen by the user since
            m.Changed("ac", "chosen", "turbo");                     // and changed again by RogControl
            Assert.Equal("chosen", m.Back("ac", "turbo"));
            m.Changed("ac", "turbo", "chosen");                     // back by itself: nothing is owed
            Assert.Empty(m.Slots);
            m.Changed("ac", "turbo", "turbo");                      // no change
            Assert.Empty(m.Slots);
        }

        [Fact]
        public void PowerMode_WindowsTookAnotherOne()
        {
            var m = new ModeMemory();
            m.Changed("ac", "own", "high");
            m.Took("ac", "turbo");
            Assert.Equal("own", m.Back("ac", "turbo"));
            m.Took("ac", "own");
            Assert.Empty(m.Slots);
        }

        [Theory]
        [InlineData(0x11, true)]
        [InlineData(0x32, true)]
        [InlineData(0x21, false)]          // in use, but not an output that counts
        [InlineData(0x10, false)]
        [InlineData(0x01, false)]
        [InlineData(0, false)]
        [InlineData(-65536, false)]        // not supported
        [InlineData(-65519, false)]
        [InlineData(int.MinValue, false)]  // no answer
        public void Eco_FirmwareReportsAMonitor(int answer, bool there) { Assert.Equal(there, ScreenHold.Connected(answer)); }

        [Fact]
        public void Eco_ComesOnOnceTheMonitorIsGoneForAMoment()
        {
            var t = new DateTime(2026, 1, 1);
            var h = new ScreenHold();
            Assert.False(h.Waits(false, t));                    // never a monitor: at once
            Assert.True(h.Waits(true, t));
            Assert.True(h.Waits(false, t.AddHours(8)));         // first look after a wake
            Assert.True(h.Waits(false, t.AddHours(8).AddSeconds(5)));
            Assert.True(h.Waits(true, t.AddHours(8).AddSeconds(8)));
            Assert.True(h.Waits(false, t.AddHours(9)));
            Assert.False(h.Waits(false, t.AddHours(9) + ScreenHold.Again));
            Assert.False(h.Waits(false, t.AddHours(10)));
        }
    }
}
