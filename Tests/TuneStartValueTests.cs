using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The Curve Optimizer test started at the user's settings: a result must always rest on a value that passed.
    public class TuneStartValueTests
    {
        // The loop of CoreTuner.RunTune for one core that holds down to 'survives'.
        static int? Search(TuneSession t, CoreTune c, int survives)
        {
            for (int i = 0; i < 200 && !c.Done; i++)
            {
                if (c.Stable <= t.Floor && c.PassedAt == c.Stable) { c.Done = true; c.Final = c.Stable; break; }
                int v = TuneRules.NextValue(t, c);
                if (c.FailedAt.HasValue && v <= c.FailedAt.Value) { TuneRules.Finish(t, c); break; }
                if (v >= survives) c.PassedAt = c.Stable = v;
                else TuneRules.Fail(t, c, v, "x");
            }
            Assert.True(c.Done);
            return c.Final;
        }

        [Theory]
        [InlineData(-20, -10, null)]   // the start value is too low: no result, not -17
        [InlineData(-20, -20, -17)]
        [InlineData(-20, -23, -20)]
        [InlineData(0, -12, -9)]
        [InlineData(0, -50, -30)]
        [InlineData(-30, -50, -30)]
        [InlineData(-30, -10, null)]
        public void A_result_rests_on_a_value_that_passed(int start, int survives, int? expected)
        {
            Assert.Equal(expected, Search(new TuneSession(), new CoreTune { Stable = start, Step = 5 }, survives));
        }

        [Fact]
        public void From_0_the_first_value_is_one_step_down()
        {
            Assert.Equal(-5, TuneRules.NextValue(new TuneSession(), new CoreTune { Step = 5 }));
        }

        // Saved by an older version, which went below the start value without testing it.
        [Fact]
        public void A_saved_test_goes_back_to_its_untested_start_value()
        {
            var t = new TuneSession();
            var c = new CoreTune { Stable = -20, Step = 1, FailedAt = -25 };
            Assert.Equal(-20, TuneRules.NextValue(t, c));
            c.PassedAt = -20;
            Assert.Equal(-21, TuneRules.NextValue(t, c));
        }

        [Fact]
        public void The_other_cores_rest_at_values_that_passed()
        {
            var t = new TuneSession();
            Assert.Equal(0, TuneRules.Resting(t, new CoreTune { Stable = -20 }));
            Assert.Equal(-20, TuneRules.Resting(t, new CoreTune { Stable = -20, PassedAt = -20 }));
            Assert.Equal(-17, TuneRules.Resting(t, new CoreTune { Stable = -20, Done = true, Final = -17 }));
            Assert.Equal(0, TuneRules.Resting(t, new CoreTune { Stable = -20, Done = true }));
            Assert.Equal(-20, TuneRules.Resting(new TuneSession { Mode = "verify" }, new CoreTune { Stable = -20 }));
        }

        [Fact]
        public void A_core_that_failed_without_a_result_gets_0()
        {
            var t = new TuneSession { Margin = 3 };
            Assert.Equal(0, TuneRules.Usable(t, new CoreTune { Stable = -20, Done = true, FailedAt = -20 }));
            Assert.Equal(-17, TuneRules.Usable(t, new CoreTune { Stable = -20, Done = true, Final = -17 }));
            Assert.Equal(-12, TuneRules.Usable(t, new CoreTune { Stable = -15, PassedAt = -15 }));
            Assert.Equal(0, TuneRules.Usable(t, new CoreTune()));
            Assert.Null(TuneRules.Usable(t, new CoreTune { Stable = -20 }));
        }
    }
}
