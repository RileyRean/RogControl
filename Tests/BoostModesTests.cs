using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class BoostModesTests
    {
        static BoostResult R(int mode, double speed, double watts = 100, double temp = 90) { return new BoostResult { Mode = mode, Speed = speed, AllWatts = watts, AllTemp = temp }; }

        // The values are what powercfg gets, in the order of the boxes in Automation.
        [Fact]
        public void EveryChoice_IsExplainedAndMeasured()
        {
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, BoostModes.All.Select(x => x.Value));
            Assert.Equal(new[] { "Disabled", "Enabled", "Aggressive", "Efficient enabled", "Efficient aggressive" }, BoostModes.All.Select(x => x.Name));
            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, BoostModes.Published.Select(x => x.Mode));
            Assert.All(BoostModes.All, m => Assert.All(new[] { m.Does, m.Notice, m.Good }, t => Assert.False(string.IsNullOrWhiteSpace(t))));
        }

        [Fact]
        public void Disabled_IsComparedWithEnabled()
        {
            var list = new[] { R(0, 60, 50, 65), R(1, 100, 110, 92), R(2, 102) };
            double slower, watts, degrees;
            Assert.True(BoostModes.WithoutBoost(list, out slower, out watts, out degrees));
            Assert.Equal(new[] { 40.0, 60.0, 27.0 }, new[] { slower, watts, degrees });
            Assert.Equal(102, BoostModes.SpeedPercent(list, list[2]), 6);
        }

        [Fact]
        public void Spread_LeavesDisabledOut()
        {
            Assert.Equal(5, BoostModes.SpreadPercent(new[] { R(0, 50), R(1, 95), R(2, 100) }), 6);
        }

        [Fact]
        public void MissingReadings_GiveNoStatement()
        {
            double a, b, c;
            Assert.False(BoostModes.WithoutBoost(null, out a, out b, out c));
            Assert.False(BoostModes.WithoutBoost(new[] { R(0, 60), R(1, 0) }, out a, out b, out c));
            Assert.False(BoostModes.WithoutBoost(new[] { R(0, 60, double.NaN), R(1, 100) }, out a, out b, out c));
            Assert.True(double.IsNaN(BoostModes.SpreadPercent(new[] { R(0, 60), R(1, 100) })));
        }
    }
}
