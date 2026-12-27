using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class ReviewFollowUpTests
    {
        [Fact]
        public void Eco_IsRogControlsOwn_OnlyWithItsNote()
        {
            Assert.True(PowerRules.EcoIsOurs(true, 1));
            Assert.False(PowerRules.EcoIsOurs(false, 1));               // switched off by somebody else
            Assert.False(PowerRules.EcoIsOurs(true, 0));
            Assert.False(PowerRules.EcoIsOurs(true, int.MinValue));     // the firmware does not answer
        }

        [Fact]
        public void EcoNote_GoesOnlyWhenRefusedAndTheGpuIsOn()
        {
            Assert.True(PowerRules.EcoNoteStays(1, 1));
            Assert.True(PowerRules.EcoNoteStays(1, 0));
            Assert.False(PowerRules.EcoNoteStays(0, 0));
            Assert.True(PowerRules.EcoNoteStays(0, 1));                 // off although the answer was bad
            Assert.True(PowerRules.EcoNoteStays(0, int.MinValue));      // unknown: rather keep it
        }

        [Fact]
        public void Boost_ARefusedWriteIsFine_WhenTheSavedValueIsThere()
        {
            var saved = new[] { 2, 1 };
            Assert.True(PowerRules.BoostBack(true, saved, null));
            Assert.True(PowerRules.BoostBack(false, saved, new[] { 2, 1 }));
            Assert.False(PowerRules.BoostBack(false, saved, new[] { 2, 0 }));
            Assert.False(PowerRules.BoostBack(false, saved, new[] { 0, 1 }));
            Assert.False(PowerRules.BoostBack(false, saved, null));
        }

        [Fact]
        public void RefreshRate_ARateChosenByTheUserMeanwhile_IsTheOneToPutBack()
        {
            Assert.Equal(240, PowerRules.RateBefore(0, 0, 240));        // first change
            Assert.Equal(240, PowerRules.RateBefore(240, 60, 60));      // still RogControl's rate
            Assert.Equal(240, PowerRules.RateBefore(240, 60, 59));      // Windows reports 59 for 60
            Assert.Equal(120, PowerRules.RateBefore(240, 60, 120));     // the user chose 120
        }

        [Fact]
        public void WithoutTheMarker_OnlyClockOffsetsOfZeroMayGo()
        {
            Assert.True(PowerRules.WithoutMarker("NV_Core", 0));
            Assert.True(PowerRules.WithoutMarker("NV_Mem", 0));
            foreach (int v in new[] { 1, 200, -1, -250 })
            {
                Assert.False(PowerRules.WithoutMarker("NV_Core", v));
                Assert.False(PowerRules.WithoutMarker("NV_Mem", v));
            }
            foreach (var k in new[] { "NV_Limit", "NV_Power", "98", "A0", "SMU_Fast" }) Assert.False(PowerRules.WithoutMarker(k, 0));
        }
    }
}
