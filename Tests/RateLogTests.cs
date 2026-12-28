using System;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class RateLogTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 28, 15, 4, 0, DateTimeKind.Utc);

        static RateLog Started(int hz)
        {
            var l = new RateLog();
            Assert.Equal("Refresh rate now: " + hz + " Hz, 2560x1600 (first look after the start)", l.Seen(hz, 2560, 1600, false, null, T0));
            return l;
        }

        [Fact]
        public void OwnChange_IsNotBlamedOnOthers()
        {
            var l = Started(48);
            l.Expect(120, T0.AddSeconds(60));
            Assert.Null(l.Seen(120, 2560, 1600, true, null, T0.AddSeconds(60)));
            Assert.Null(l.Seen(120, 2560, 1600, true, null, T0.AddSeconds(62)));
            Assert.Null(l.Seen(120, 2560, 1600, false, null, T0.AddSeconds(63)));
            // Something else changes it right after.
            Assert.StartsWith("Refresh rate 120 -> 300 Hz, not by RogControl", l.Seen(300, 2560, 1600, false, null, T0.AddSeconds(66)));
        }

        [Fact]
        public void ChangeByOthers_SaysWhatRan()
        {
            var l = Started(120);
            Assert.Equal("Refresh rate 120 -> 60 Hz, not by RogControl: Windows, a game, the graphics driver or you changed it (2560x1600 -> 1920x1080; game: X)",
                l.Seen(60, 1920, 1080, true, "game: X", T0.AddSeconds(60)));
            // The end of the same burst.
            Assert.Null(l.Seen(60, 1920, 1080, true, "game: X", T0.AddSeconds(61.5)));
            Assert.StartsWith("Screen resolution changed, not by RogControl (1920x1080 -> 2560x1600, still 60 Hz", l.Seen(60, 2560, 1600, false, null, T0.AddSeconds(90)));
        }

        [Fact]
        public void DisplayEventWithTheSameRate_IsLoggedOnlyWhenWindowsReportsIt()
        {
            var l = Started(120);
            Assert.Null(l.Seen(120, 2560, 1600, false, null, T0.AddSeconds(3)));
            Assert.StartsWith("Windows reported a display change, not by RogControl; the main screen still has 120 Hz", l.Seen(120, 2560, 1600, true, null, T0.AddSeconds(60)));
        }

        [Fact]
        public void RefusedChange_LeavesNoMark()
        {
            var l = Started(48);
            l.Expect(120, T0.AddSeconds(10));
            l.Refused();
            Assert.NotNull(l.Seen(120, 2560, 1600, false, null, T0.AddSeconds(12)));
        }

        [Fact]
        public void ManyChangesByOthers_DoNotFillTheLog()
        {
            var l = Started(120);
            int lines = 0;
            for (int i = 1; i <= 100; i++) if (l.Seen(i % 2 == 0 ? 120 : 60, 2560, 1600, false, null, T0.AddSeconds(3 * i)) != null) lines++;
            Assert.Equal(RateLog.MostLines, lines);
            Assert.NotNull(l.Seen(300, 2560, 1600, false, null, T0.AddMinutes(20)));
            Assert.Null(l.Seen(-1, 0, 0, true, null, T0.AddMinutes(21)));
        }

        [Fact]
        public void Reasons()
        {
            string weak = RateLog.Situation(true, "battery drains while plugged in", true, "X", false);
            Assert.Equal("weak charger: battery drains while plugged in", weak);
            Assert.Equal("game: X", RateLog.Situation(false, null, true, "X", true));
            Assert.Equal("on battery", RateLog.Situation(false, null, false, null, true));
            Assert.Equal("everyday use, because this game was noticed only now: X", RateLog.Situation(false, null, false, "X", false));
            string day = RateLog.Situation(false, null, false, null, false);
            Assert.Equal("everyday use, no game; before: " + weak, RateLog.Reason(day, weak, null));
            Assert.Equal("everyday use, no game; checked again after a wake from sleep", RateLog.Reason(day, day, "a wake from sleep"));
        }
    }
}
