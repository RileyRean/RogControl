using System.Collections.Generic;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    public class SupportRulesTests
    {
        static readonly int[] Panel = { 60, 240 };

        [Theory]
        [InlineData(true, 0, Support.Yes)]
        [InlineData(true, 1, Support.Yes)]
        [InlineData(true, -65536, Support.No)]
        [InlineData(true, -2, Support.No)]
        [InlineData(true, int.MinValue, Support.Unknown)]
        [InlineData(false, 0, Support.Unknown)]
        [InlineData(false, -65536, Support.Unknown)]
        public void OnlyAClearFirmwareAnswerCounts(bool open, int value, Support expected)
        {
            Assert.Equal(expected, SupportRules.FromFirmware(open, value));
        }

        [Fact]
        public void AFlagNeedsExactlyOne()
        {
            Assert.Equal(Support.Yes, SupportRules.FromFlag(true, 1));
            Assert.Equal(Support.No, SupportRules.FromFlag(true, 0));
            Assert.Equal(Support.No, SupportRules.FromFlag(true, -65536));
            Assert.Equal(Support.Unknown, SupportRules.FromFlag(true, int.MinValue));
            Assert.Equal(Support.Unknown, SupportRules.FromFlag(false, 1));
        }

        [Fact]
        public void ACardIsMissingOnlyWhenAllItsPartsAre()
        {
            Assert.Equal(Support.Yes, SupportRules.Any(Support.No, Support.Yes));
            Assert.Equal(Support.No, SupportRules.Any(Support.No, Support.No));
            Assert.Equal(Support.Unknown, SupportRules.Any(Support.No, Support.Unknown));
            Assert.Equal(Support.Unknown, SupportRules.Any());
        }

        [Fact]
        public void AKeyboardHeldByAnotherProgramIsNotMissing()
        {
            Assert.Equal(Support.Yes, SupportRules.Lighting(Support.Yes, 3, 1));
            Assert.Equal(Support.No, SupportRules.Lighting(Support.Yes, 0, 0));
            Assert.Equal(Support.Unknown, SupportRules.Lighting(Support.Yes, 3, 0));
            Assert.Equal(Support.No, SupportRules.Lighting(Support.No, 3, 1)); // an ASUS mouse on another PC
        }

        [Fact]
        public void SwitchingNeedsTwoRates()
        {
            Assert.Equal(Support.Yes, SupportRules.Switching(Panel));
            Assert.Equal(Support.No, SupportRules.Switching(new[] { 60 }));
            Assert.Equal(Support.Unknown, SupportRules.Switching(new int[0]));
            Assert.Equal(Support.Unknown, SupportRules.Switching(null));
        }

        [Fact]
        public void OnlyRatesTheScreenOffersCanBeChosen()
        {
            Assert.Equal(new List<int> { 240, 60 }, SupportRules.Choices(Panel, new[] { 165, 60, 0 }));
            // Not known yet: the saved values, without 'highest' and duplicates.
            Assert.Equal(new List<int> { 165, 60 }, SupportRules.Choices(new int[0], new[] { 60, 165, 0, 60 }));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(60, 60)]
        [InlineData(165, 60)]
        [InlineData(300, 240)]
        [InlineData(48, 60)]
        public void AMissingSavedRateShowsTheOneUsedInstead(int saved, int shown)
        {
            Assert.Equal(shown, SupportRules.Shown(Panel, saved));
            // What the table shows is what the display service sets.
            if (saved > 0) Assert.Equal(shown, SupportRules.Resolve(Panel, 60, saved));
            Assert.Contains(shown, new List<int>(Panel) { 0 });
        }

        [Fact]
        public void WithoutAListNothingIsInvented()
        {
            Assert.Equal(165, SupportRules.Shown(new int[0], 165));
            Assert.Equal(144, SupportRules.Resolve(new int[0], 144, 60));
            Assert.Equal(240, SupportRules.Resolve(Panel, 60, 0));
        }
    }
}
