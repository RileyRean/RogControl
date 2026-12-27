using System.Collections.Generic;
using System.Linq;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class FanCurveRulesTests
    {
        static List<FanPoint> C(params int[] v) { return Enumerable.Range(0, v.Length / 2).Select(i => new FanPoint { Temp = v[2 * i], Percent = v[2 * i + 1] }).ToList(); }

        // G-Helper's text form: eight temperatures, then eight percentages, in hex (AppConfig.GetDefaultCurve).
        [Theory]
        [InlineData("1E-3F-44-48-4C-50-54-62-16-1F-26-2D-39-47-55-5F")]
        [InlineData("1E-3F-44-48-4C-50-54-62-11-1A-22-29-34-43-51-5A")]
        [InlineData("1E-31-3B-42-47-50-5A-64-00-00-04-11-1B-23-28-2D")]
        [InlineData("1E-31-3B-42-47-50-5A-64-00-00-03-0C-14-1C-22-29")]
        [InlineData("3A-3D-40-44-48-4D-51-62-0C-16-1D-1F-26-2D-34-4A")]
        [InlineData("3A-3D-40-44-48-4D-51-62-08-11-16-1A-22-29-30-45")]
        public void GHelpersOwnCurves_DoNotWarn(string hex)
        {
            var b = hex.Split('-').Select(x => System.Convert.ToInt32(x, 16)).ToArray();
            var curve = Enumerable.Range(0, 8).Select(i => new FanPoint { Temp = b[i], Percent = b[8 + i] }).ToList();
            Assert.False(FanCurveRules.Check(curve, 95).Any);
        }

        [Fact]
        public void TheDefaultCurve_DoesNotWarn()
        {
            for (int safety = 60; safety <= 95; safety++) Assert.False(FanCurveRules.Check(AppSettings.DefaultCurve(), safety).Any);
        }

        [Fact]
        public void WeakAt80()
        {
            Assert.Equal(24, FanCurveRules.Check(C(40, 10, 80, 24), 88).At80);
            Assert.Equal(-1, FanCurveRules.Check(C(40, 10, 80, 25), 88).At80);
            // The points count as the fan service uses them: in order, and in between.
            Assert.Equal(20, FanCurveRules.Check(C(90, 30, 70, 10), 88).At80);
            // From the safety temperature on the fans run at 100 % anyway.
            Assert.False(FanCurveRules.Check(C(40, 10, 80, 24), 80).Any);
        }

        [Fact]
        public void StoppedAt70()
        {
            Assert.True(FanCurveRules.Check(C(70, 0, 80, 60), 88).StoppedAt70);
            Assert.False(FanCurveRules.Check(C(60, 0, 80, 60), 88).Any);
            Assert.False(FanCurveRules.Check(C(70, 0, 80, 60), 70).Any);
        }

        [Fact]
        public void FallsWhileItGetsHotter()
        {
            Assert.Equal(75, FanCurveRules.Check(C(40, 20, 75, 80, 85, 60), 88).FallsFrom);
            Assert.False(FanCurveRules.Check(C(40, 60, 60, 40, 90, 90), 88).Any);     // only below 60 °C
            Assert.False(FanCurveRules.Check(C(40, 20, 88, 80, 95, 60), 88).Any);     // only above the safety temperature
        }
    }
}
