using System;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // A slow processor is logged once with its likely cause.
    public class SlowClockRulesTests
    {
        static readonly DateTime T = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

        // Fastest core in Riley's recording of 2026-12-27, from 13:59:43: the drop is noticed at the second slow reading.
        [Fact]
        public void The_recorded_drop_is_noticed_at_once()
        {
            var r = new SlowClockRules();
            var seen = new[] { 5216.0, 3065, 1699, 1385, 1806, 1704 }.Select((mhz, i) => r.Next(mhz, true, T.AddSeconds(i * 3))).ToArray();
            Assert.Equal(3, System.Array.IndexOf(seen, SlowClockRules.Change.Started));
            Assert.DoesNotContain(SlowClockRules.Change.Ended, seen);
        }

        [Fact]
        public void One_line_when_it_starts_and_one_when_it_ends()
        {
            var r = new SlowClockRules();
            Assert.Equal(SlowClockRules.Change.None, r.Next(1000, true, T));
            Assert.Equal(SlowClockRules.Change.Started, r.Next(1000, true, T.AddSeconds(3)));
            Assert.Equal(SlowClockRules.Change.None, r.Next(1000, true, T.AddSeconds(6)));
            Assert.Equal(SlowClockRules.Change.None, r.Next(double.NaN, true, T.AddSeconds(9)));
            Assert.Equal(SlowClockRules.Change.Ended, r.Next(4800, true, T.AddSeconds(12)));
            // Again within a minute: not logged, after it: logged.
            r.Next(1000, true, T.AddSeconds(15));
            Assert.Equal(SlowClockRules.Change.None, r.Next(1000, true, T.AddSeconds(18)));
            Assert.Equal(SlowClockRules.Change.Started, r.Next(1000, true, T.AddSeconds(75)));
        }

        [Fact]
        public void Slow_without_work_or_for_one_poll_is_normal()
        {
            var r = new SlowClockRules();
            for (int i = 0; i < 5; i++) Assert.Equal(SlowClockRules.Change.None, r.Next(600, false, T.AddSeconds(i * 3)));
            Assert.Equal(SlowClockRules.Change.None, r.Next(600, true, T.AddSeconds(20)));
            Assert.Equal(SlowClockRules.Change.None, r.Next(4000, true, T.AddSeconds(23)));
            Assert.Equal(SlowClockRules.Change.None, r.Next(600, true, T.AddSeconds(26)));
        }

        [Fact]
        public void The_likely_cause()
        {
            Assert.Contains("energy saver", SlowClockRules.Cause(new SlowClockFacts { EnergySaver = true, MaxMhz = 1000 }));
            Assert.Contains("1000 MHz", SlowClockRules.Cause(new SlowClockFacts { MaxMhz = 1000 }));
            Assert.Contains("60%", SlowClockRules.Cause(new SlowClockFacts { MaxPercent = 60 }));
            Assert.Contains("temperature", SlowClockRules.Cause(new SlowClockFacts { Temp = 97 }));
            Assert.Contains("battery", SlowClockRules.Cause(new SlowClockFacts { OnBattery = true, Temp = 60 }));
            Assert.Contains("firmware", SlowClockRules.Cause(new SlowClockFacts { EnergySaver = false, MaxMhz = 4000, Temp = 80 }));
        }
    }
}
