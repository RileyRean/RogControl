using System;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class TempSanityTests
    {
        [Theory]
        [InlineData(0.0)]
        [InlineData(0.99)]
        [InlineData(-5.0)]
        [InlineData(125.01)]
        [InlineData(126.0)]
        [InlineData(500000.0)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void ImpossibleValuesBecomeNaN(double raw)
        {
            Assert.False(TempSanity.Plausible(raw));
            Assert.True(double.IsNaN(TempSanity.Check("test impossible", raw)));
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(45.5)]
        [InlineData(125.0)]
        public void PossibleValuesPass(double raw)
        {
            Assert.True(TempSanity.Plausible(raw));
            Assert.Equal(raw, TempSanity.Check("test possible", raw));
        }

        [Fact]
        public void NaNStaysNaNAndIsNotLogged()
        {
            string source = "test-nan-" + Guid.NewGuid().ToString("N");
            Assert.True(double.IsNaN(TempSanity.Check(source, double.NaN)));
            Assert.DoesNotContain(Log.Snapshot(), l => l.Contains(source));
        }

        [Fact]
        public void RejectionIsLogged()
        {
            string source = "test-log-" + Guid.NewGuid().ToString("N");
            TempSanity.Check(source, 500000);
            Assert.Contains(Log.Snapshot(), l => l.Contains(source) && l.StartsWith("[WARN]"));
        }
    }

    // TempFilter with a test clock: impossible values -> NaN, a jump over 25 C held back for up to two polls, the gap rule
    // (max(15 s, 3 x poll interval) forgets the last value), a held reading counts as a reading.
    public class TempFilterTests
    {
        sealed class Clock
        {
            public DateTime Now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            public void Advance(double seconds) { Now = Now.AddSeconds(seconds); }
        }

        static TempFilter New(Clock c) { return new TempFilter("Test-" + Guid.NewGuid().ToString("N"), () => c.Now); }

        [Fact]
        public void NormalSeriesPassesUnchanged()
        {
            var c = new Clock();
            var f = New(c);
            foreach (var t in new[] { 40.0, 45, 52, 60, 70, 75, 80, 95, 100, 90 })
            {
                Assert.Equal(t, f.Accept(t));
                c.Advance(3);
            }
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(126.0)]
        [InlineData(500000.0)]
        [InlineData(-1.0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void ImpossibleValuesBecomeNaN(double raw)
        {
            var c = new Clock();
            var f = New(c);
            f.Accept(50);
            c.Advance(3);
            Assert.True(double.IsNaN(f.Accept(raw)));
        }

        [Fact]
        public void ImpossibleValueIsNeverHeldAsLastValue()
        {
            var c = new Clock();
            var f = New(c);
            f.Accept(50);
            c.Advance(3);
            f.Accept(500000);
            c.Advance(3);
            // The last value was forgotten, so a reading far from 50 is taken at once.
            Assert.Equal(90, f.Accept(90));
        }

        [Fact]
        public void JumpOver25IsHeldForTwoPollsThenTaken()
        {
            var c = new Clock();
            var f = New(c);
            Assert.Equal(50, f.Accept(50));
            c.Advance(3);
            Assert.Equal(50, f.Accept(90));
            c.Advance(3);
            Assert.Equal(50, f.Accept(90));
            c.Advance(3);
            Assert.Equal(90, f.Accept(90));
            c.Advance(3);
            Assert.Equal(91, f.Accept(91));
        }

        [Fact]
        public void JumpDownIsHeldToo()
        {
            var c = new Clock();
            var f = New(c);
            f.Accept(90);
            c.Advance(3);
            Assert.Equal(90, f.Accept(40));
        }

        [Fact]
        public void JumpOfExactly25IsTaken()
        {
            var c = new Clock();
            var f = New(c);
            f.Accept(50);
            c.Advance(3);
            Assert.Equal(75, f.Accept(75));
        }

        [Fact]
        public void SingleSpikeIsDropped()
        {
            var c = new Clock();
            var f = New(c);
            f.Accept(50);
            c.Advance(3);
            Assert.Equal(50, f.Accept(110));
            c.Advance(3);
            Assert.Equal(52, f.Accept(52));
            c.Advance(3);
            // The hold counter was reset by the normal reading: a new spike is held again.
            Assert.Equal(52, f.Accept(110));
        }

        [Fact]
        public void GapOver15SecondsForgetsTheLastValue()
        {
            var c = new Clock();
            var f = New(c);
            f.Accept(50);
            c.Advance(3);
            f.Accept(50);
            c.Advance(16);
            Assert.Equal(90, f.Accept(90));
        }

        [Fact]
        public void ShortPauseIsNotAGap()
        {
            var c = new Clock();
            var f = New(c);
            f.Accept(50);
            c.Advance(3);
            f.Accept(50);
            c.Advance(14);
            Assert.Equal(50, f.Accept(90));
        }

        [Fact]
        public void LongPollIntervalStretchesTheGap()
        {
            // Polling every 10 s: the gap is 3 x 10 = 30 s, so 20 s between readings is not a gap.
            var c = new Clock();
            var f = New(c);
            f.Accept(50);
            c.Advance(10);
            f.Accept(50);
            c.Advance(20);
            Assert.Equal(50, f.Accept(90));
        }

        [Fact]
        public void HeldReadingCountsAsAReading()
        {
            // Poll interval 10 s (gap 30 s). The held reading at 20 s moves the 'last reading' time, so 25 s later is no gap.
            var c = new Clock();
            var f = New(c);
            f.Accept(50);            // t = 0
            c.Advance(10);
            f.Accept(50);            // t = 10
            c.Advance(10);
            Assert.Equal(50, f.Accept(90)); // t = 20, held 1 of 2
            c.Advance(25);
            Assert.Equal(50, f.Accept(90)); // t = 45: 25 s after the held reading, still held (2 of 2)
        }

        [Fact]
        public void JumpRejectionIsLogged()
        {
            var c = new Clock();
            string name = "JumpLog-" + Guid.NewGuid().ToString("N");
            var f = new TempFilter(name, () => c.Now);
            f.Accept(50);
            c.Advance(3);
            f.Accept(99);
            Assert.Contains(Log.Snapshot(), l => l.Contains(name) && l.Contains("jump"));
        }

        [Fact]
        public void OutputIsAlwaysPlausibleOrNaN()
        {
            var rnd = new Random(12345);
            var c = new Clock();
            var f = New(c);
            double[] specials = { double.NaN, double.PositiveInfinity, -273, 0, 126, 500000, 1, 125 };
            for (int i = 0; i < 5000; i++)
            {
                double raw = rnd.Next(10) == 0 ? specials[rnd.Next(specials.Length)] : rnd.NextDouble() * 140 - 5;
                c.Advance(rnd.Next(20) == 0 ? 30 : 3);
                double v = f.Accept(raw);
                Assert.True(double.IsNaN(v) || TempSanity.Plausible(v), "output " + v + " for input " + raw);
            }
        }

        [Fact]
        public void DefaultConstructorStillWorks()
        {
            var f = new TempFilter("Default-" + Guid.NewGuid().ToString("N"));
            Assert.Equal(55, f.Accept(55));
            Assert.True(double.IsNaN(f.Accept(500000)));
        }
    }
}
