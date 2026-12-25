using System.Collections.Generic;
using System.Linq;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // The decisions of the Curve Optimizer test: which cores count as the best ones, and what a failure does to a value.
    public class TuneRulesTests
    {
        static int[] BestIndexes(params int[] highest)
        {
            return TuneRules.BestCores(highest).Select((b, i) => b ? i : -1).Where(i => i >= 0).ToArray();
        }

        [Fact]
        public void BestCores_are_the_top_quarter_with_ties()
        {
            Assert.Equal(new[] { 1, 3 }, BestIndexes(201, 236, 211, 231, 196, 191, 186, 181));
            Assert.Equal(new[] { 0, 1, 2 }, BestIndexes(236, 236, 236, 231, 226, 221, 216, 211));
        }

        [Fact]
        public void A_crash_with_all_results_active_makes_every_result_less_negative()
        {
            var t = new TuneSession { Finished = true, Compare = new TuneCompare() };
            foreach (int? final in new int?[] { -30, -1, 0, null }) t.Cores.Add(new CoreTune { Done = true, Final = final, Checked = true, ReachedFloor = true });
            TuneRules.FailTogether(t);
            Assert.Equal(new int?[] { -28, 0, 0, null }, t.Cores.Select(c => c.Final));
            Assert.False(t.Finished);
            Assert.Null(t.Compare);
            Assert.True(TuneRules.NeedsCheck(t.Cores[0]));
            Assert.False(t.Cores[0].ReachedFloor);
            // At 0, the factory setting, there is nothing left to check.
            Assert.DoesNotContain(t.Cores.Skip(1), TuneRules.NeedsCheck);
        }

        [Fact]
        public void BestCores_are_none_without_a_ranking()
        {
            Assert.Empty(BestIndexes());
            Assert.Empty(BestIndexes(-1, -1, -1, -1));
            Assert.Empty(BestIndexes(166, 166, 166, 166));
            Assert.Empty(BestIndexes(236, 236, 236, 231));
        }

        [Fact]
        public void BestCores_never_include_a_core_that_was_not_read()
        {
            Assert.Equal(new[] { 1 }, BestIndexes(-1, 236, 231, 226, 221));
        }

        [Theory]
        [InlineData(5, true, 3)]
        [InlineData(5, false, 5)]
        [InlineData(1, true, 1)]
        [InlineData(0, true, 1)]
        public void StepFor_halves_but_never_stands_still(int step, bool best, int expected)
        {
            Assert.Equal(expected, TuneRules.StepFor(step, best));
        }

        [Fact]
        public void A_failure_refines_first_and_then_ends_with_the_margin()
        {
            var t = new TuneSession { Margin = 3 };
            var c = new CoreTune { Stable = -20, Step = 5 };
            TuneRules.Fail(t, c, -25, "x");
            Assert.False(c.Done);
            Assert.Equal(1, c.Step);
            TuneRules.Fail(t, c, -21, "x");
            Assert.Equal(-17, c.Final);
        }

        [Fact]
        public void A_failed_start_value_has_no_result()
        {
            var c = new CoreTune { Stable = -20, Step = 5 };
            TuneRules.Fail(new TuneSession(), c, -20, "x");
            Assert.True(c.Done);
            Assert.Null(c.Final);
        }

        [Fact]
        public void A_failed_final_check_backs_off_until_0_and_never_above()
        {
            var t = new TuneSession { FinalCheck = true };
            var c = new CoreTune { Stable = -5, Done = true, Final = -5, ReachedFloor = true };
            var seen = new List<int>();
            while (TuneRules.NeedsCheck(c))
            {
                c.Checking = true;
                TuneRules.Fail(t, c, c.Final.Value, "x");
                seen.Add(c.Final.Value);
            }
            Assert.Equal(new[] { -3, -1, 0 }, seen);
            Assert.True(c.Done);
            Assert.False(c.ReachedFloor);
        }

        [Fact]
        public void At_a_power_limit_the_saving_shows_as_power_for_the_same_work()
        {
            var zero = new LoadSample { Watts = 100, Speed = 200, Temp = 90 };
            var set = new LoadSample { Watts = 100, Speed = 220, Temp = 88 };
            Assert.Equal(90.9, TuneRules.SameWorkWatts(zero, set), 1);
            Assert.Equal("the same work takes 91 W instead of 100 W, -9 W (-9.1%); measured power 0 W; temperature -2 °C; speed +10.0%.", TuneRules.CompareText(zero, set));
        }

        [Fact]
        public void Missing_readings_are_never_a_saving()
        {
            var none = new LoadSample();
            Assert.True(double.IsNaN(TuneRules.SameWorkWatts(none, none)));
            Assert.Equal("no readings.", TuneRules.CompareText(none, none));
            Assert.Equal("-", TuneRules.Change(double.NaN, 5, "0", " W", true));
        }

        [Fact]
        public void The_two_runs_at_0_are_averaged_and_a_missing_one_is_left_out()
        {
            var m = TuneRules.Middle(new LoadSample { Watts = 100, Temp = 80 }, new LoadSample { Watts = 104 });
            Assert.Equal(102, m.Watts);
            Assert.Equal(80, m.Temp);
        }

        [Fact]
        public void Only_a_clearly_slower_core_is_refused()
        {
            Assert.Null(TuneRules.TooSlow(double.NaN));
            Assert.Null(TuneRules.TooSlow(3));
            Assert.Null(TuneRules.TooSlow(-1.5));
            Assert.NotNull(TuneRules.TooSlow(TuneRules.Gain(100, 105)));
            Assert.True(double.IsNaN(TuneRules.Gain(double.NaN, 100)));
        }
    }
}
