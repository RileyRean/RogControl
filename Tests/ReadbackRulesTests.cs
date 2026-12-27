using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class ReadbackRulesTests
    {
        [Theory]
        [InlineData(1, true)]
        [InlineData(2, false)]  // counted as on up to v35.0.0
        [InlineData(0, false)]
        [InlineData(7, null)]
        public void Energy_saver_state(int state, bool? expected)
        {
            Assert.Equal(expected, ReadbackRules.EnergySaver(state));
        }

        [Theory]
        [InlineData(3, 1, 3, 1)]    // G614PW: Turbo asked, 3 reported
        [InlineData(3, 2, 3, 2)]
        [InlineData(3, -1, 0, 0)]   // nothing asked: Balanced, never 3
        [InlineData(2, 1, 1, 2)]    // a firmware that reports its mode: a later change by the user is kept
        [InlineData(4, -1, 0, 4)]
        [InlineData(-65536, -1, 0, 0)]
        [InlineData(-65536, 1, 1, 1)]
        public void Mode_written_when_the_fans_go_back(int read, int asked, int readAfterAsk, int expected)
        {
            Assert.Equal(expected, ReadbackRules.ModeToKeep(read, asked, readAfterAsk));
        }

        [Fact]
        public void Asus_mode_goes_back_only_when_the_readings_follow_the_writes()
        {
            // G614PW: 3 in every mode.
            var follows = ReadbackRules.Follows(null, 3, 1);
            Assert.False(follows);
            Assert.False(ReadbackRules.ModeChangedSince(3, 1, follows));
            Assert.Equal(0, ReadbackRules.ModeBack(3, follows));
            Assert.Equal(0, ReadbackRules.ModeBack(2, follows));
            // One miss is enough, also when later readings fit.
            Assert.False(ReadbackRules.Follows(follows, 2, 2));
            // A firmware that reports its mode.
            follows = ReadbackRules.Follows(null, 1, 1);
            Assert.True(follows);
            Assert.Equal(2, ReadbackRules.ModeBack(2, follows));
            Assert.Equal(0, ReadbackRules.ModeBack(4, follows));
            Assert.Equal(0, ReadbackRules.ModeBack(int.MinValue, follows));
            Assert.True(ReadbackRules.ModeChangedSince(2, 1, follows));
            Assert.False(ReadbackRules.ModeChangedSince(1, 1, follows));
            Assert.False(ReadbackRules.ModeChangedSince(-65536, 1, follows));
            Assert.False(ReadbackRules.ModeChangedSince(2, 1, null));
            Assert.Equal(0, ReadbackRules.ModeBack(2, null));   // a crash right after the write
        }

        // Mode 3 slowed the G614PW down to 1 GHz. RogControl asks only for 0 to 2, so no way back may end in 3 either.
        [Fact]
        public void Mode_3_is_never_written_back()
        {
            foreach (int read in new[] { int.MinValue, -1, 0, 1, 2, 3, 4, 5 })
            {
                foreach (int after in new[] { int.MinValue, -1, 0, 1, 2, 3, 4 })
                    for (int asked = -1; asked <= 2; asked++) Assert.NotEqual(3, ReadbackRules.ModeToKeep(read, asked, after));
                foreach (bool? follows in new bool?[] { null, false, true }) Assert.InRange(ReadbackRules.ModeBack(read, follows), 0, 2);
            }
        }
    }
}
