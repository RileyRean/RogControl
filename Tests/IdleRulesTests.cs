using System;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class IdleRulesTests
    {
        static readonly DateTime T0 = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

        static IdleReading R(double cpu, double gpu, double load = 2) { return new IdleReading { CpuW = cpu, GpuW = gpu, CpuLoad = load, GpuLoad = 0 }; }

        static IdleComparison C(double wholeSilent = double.NaN, double gpuTurbo = 12)
        {
            var c = new IdleComparison();
            c.Modes.Add(new IdleModeResult { Mode = "Turbo", CpuW = 28, GpuW = gpuTurbo, WholeW = 60 });
            c.Modes.Add(new IdleModeResult { Mode = "Balanced", CpuW = 18, GpuW = 12, WholeW = 48 });
            c.Modes.Add(new IdleModeResult { Mode = "Silent", CpuW = 10, GpuW = 0, GpuOff = true, WholeW = wholeSilent });
            return c;
        }

        // Runs until the run ends or stops; returns why it stopped. now moves on with every poll.
        static string Drive(IdleRun run, Func<IdleRun, double, IdleReading> read, Func<IdleRun, double, bool> settled, ref DateTime now, double limit = 3600)
        {
            var start = now;
            int step = 0;
            var stepAt = now;
            while (!run.Done && (now - start).TotalSeconds < limit)
            {
                now = now.AddSeconds(3);
                double t = (now - stepAt).TotalSeconds;
                string stop = run.Next(read(run, t), t > 3, settled(run, t), now);
                if (stop != null) return stop;
                if (run.Step != step) { step = run.Step; stepAt = now; }
            }
            return null;
        }

        [Fact]
        public void EveryMode_IsMeasuredInTurn_AfterItHasSettled()
        {
            var run = new IdleRun(T0, 3, 150);
            var now = T0;
            // The first minute of every mode still shows the one before.
            string stop = Drive(run, (r, t) => t < 55 ? R(99, 99) : R(r.Mode == "Turbo" ? 28 : r.Mode == "Balanced" ? 18 : 10, 5), (r, t) => true, ref now);
            Assert.Null(stop);
            Assert.True(run.Done);
            Assert.Equal(new[] { "Turbo", "Balanced", "Silent" }, run.Results.Select(x => x.Mode));
            Assert.Equal(new[] { 28.0, 18.0, 10.0 }, run.Results.Select(x => x.CpuW));
        }

        [Fact]
        public void WaitsForEnergySaver_ButNotForever()
        {
            var now = T0;
            var run = new IdleRun(T0, 3, 150);
            Assert.Null(Drive(run, (r, t) => R(t < 120 ? 50 : 10, 0), (r, t) => t >= 120, ref now));
            Assert.All(run.Results, r => Assert.Equal(10, r.CpuW));

            now = T0;
            run = new IdleRun(T0, 3, 150);
            Assert.Null(Drive(run, (r, t) => R(10, 0), (r, t) => false, ref now));
            Assert.True(run.Done);
        }

        [Fact]
        public void Stops_WhenThePcIsBusy_Asleep_OrTheModeChanges()
        {
            var now = T0;
            Assert.Contains("too busy", Drive(new IdleRun(T0, 3, 0), (r, t) => R(40, 20, 35), (r, t) => true, ref now));

            var run = new IdleRun(T0, 3, 0);
            Assert.Null(run.Next(R(10, 0), true, true, T0.AddSeconds(3)));
            Assert.Contains("mode changed", run.Next(R(10, 0), false, true, T0.AddSeconds(6)));

            run = new IdleRun(T0, 3, 0);
            Assert.Contains("asleep", run.Next(R(10, 0), true, true, T0.AddMinutes(5)));

            // The mode never comes.
            run = new IdleRun(T0, 3, 0);
            string stop = null;
            for (int i = 1; i < 60 && stop == null; i++) stop = run.Next(R(10, 0), false, true, T0.AddSeconds(3 * i));
            Assert.Contains("did not change", stop);
        }

        [Fact]
        public void AShortBurst_DoesNotCount()
        {
            var r = Enumerable.Range(0, 20).Select(i => R(i % 7 == 0 ? 60 : 12, 4)).ToList();
            Assert.Equal(12, IdleRules.Result("Silent", r).CpuW);
            Assert.True(double.IsNaN(IdleRules.Middle(new[] { 1.0, double.NaN, 2.0 })));
        }

        [Fact]
        public void WholeLaptop_CountsOnlyWhenEveryModeHasIt()
        {
            Assert.Equal(40, IdleRules.Watts(C(), "Turbo"));
            Assert.Equal(10, IdleRules.Watts(C(), "Silent"));
            Assert.Equal(60, IdleRules.Watts(C(22), "Turbo"));
            Assert.Equal(22, IdleRules.Watts(C(22), "Silent"));
        }

        [Fact]
        public void AGpuWithoutAReading_IsLeftOutOfEveryMode()
        {
            var c = C(gpuTurbo: double.NaN);
            Assert.Equal(28, IdleRules.Watts(c, "Turbo"));
            Assert.Equal(18, IdleRules.Watts(c, "Balanced"));
            Assert.Equal(10, IdleRules.Watts(c, "Silent"));
        }

        [Fact]
        public void Total_AddsWhatTheOtherModesWouldHaveTaken()
        {
            var t = new IdleTotal();
            var r = R(10, 0);
            r.GpuOff = true;
            for (int i = 0; i < 1200; i++) Assert.True(IdleRules.Add(t, C(), r, 3, 24));
            Assert.Equal(1, t.Hours, 6);
            Assert.Equal(30, t.WhAgainstTurbo, 6);
            Assert.Equal(20, t.WhAgainstBalanced, 6);
        }

        [Fact]
        public void Total_LeavesOutWhatCannotBeCompared()
        {
            var t = new IdleTotal();
            Assert.False(IdleRules.Add(t, null, R(10, 0), 3, 24));
            Assert.False(IdleRules.Add(t, C(), R(10, 0, 30), 3, 24));                // not light use
            Assert.False(IdleRules.Add(t, C(), R(10, 0), 3000, 24));                 // slept
            Assert.False(IdleRules.Add(t, C(), R(double.NaN, 0), 3, 24));
            Assert.False(IdleRules.Add(t, C(), R(10, double.NaN), 3, 24));           // GPU on, power unknown
            var battery = R(10, 0);
            battery.OnBattery = true;
            Assert.False(IdleRules.Add(t, C(), battery, 3, 24));
            Assert.Equal(0, t.Hours);
        }

        [Fact]
        public void Total_GoesDownWhenSilentNeedsMore()
        {
            var t = new IdleTotal();
            IdleRules.Add(t, C(), R(50, 0), 3600, 3600);
            Assert.Equal(-10, t.WhAgainstTurbo, 6);
        }

        [Fact]
        public void BatteryHours()
        {
            Assert.Equal(4.5, IdleRules.BatteryHours(90000, 20), 6);
            Assert.True(double.IsNaN(IdleRules.BatteryHours(0, 20)));
        }
    }
}
