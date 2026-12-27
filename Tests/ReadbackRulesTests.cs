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
    }
}
