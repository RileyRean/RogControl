using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // Heavy-work and installation lists: x* starts with, *x ends with, *x* contains, else the exact name; case-insensitive.
    public class ProcessPatternTests
    {
        [Theory]
        [InlineData("setup*", "setup", true)]
        [InlineData("setup*", "SetupHost", true)]
        [InlineData("setup*", "mysetup", false)]
        [InlineData("*setup", "MySetup", true)]
        [InlineData("*setup", "setup", true)]
        [InlineData("*setup", "setupx", false)]
        [InlineData("*installer*", "SteamInstaller64", true)]
        [InlineData("*installer*", "INSTALLER", true)]
        [InlineData("*installer*", "instal", false)]
        [InlineData("msiexec", "MSIEXEC", true)]
        [InlineData("msiexec", "msiexec2", false)]
        [InlineData("msiexec", "xmsiexec", false)]
        [InlineData("Cinebench*", "Cinebench2024", true)]
        [InlineData("*-setup*", "game-setup-x64", true)]
        [InlineData("*-setup*", "gamesetup", false)]
        public void Matches(string pattern, string name, bool expected)
        {
            Assert.Equal(expected, ProcessPattern.Matches(pattern, name));
        }

        [Theory]
        [InlineData("*")]
        [InlineData("**")]
        [InlineData("***")]
        public void StarsAloneMatchNothing(string pattern)
        {
            foreach (var name in new[] { "", "a", "explorer", "*", "svchost" })
                Assert.False(ProcessPattern.Matches(pattern, name));
        }

        [Fact]
        public void EmptyNameMatchesOnlyExactEmpty()
        {
            Assert.False(ProcessPattern.Matches("setup*", ""));
            Assert.False(ProcessPattern.Matches("*setup", ""));
            Assert.False(ProcessPattern.Matches("*setup*", ""));
        }

        [Theory]
        [InlineData(null, "")]
        [InlineData("  setup.exe ", "setup")]
        [InlineData("Game.EXE", "Game")]
        [InlineData("winget", "winget")]
        [InlineData(".exe", "")]
        [InlineData("*setup*.exe", "*setup*")]
        public void Clean(string input, string expected)
        {
            Assert.Equal(expected, ProcessPattern.Clean(input));
        }

        [Fact]
        public void DefaultInstallList_CoversCommonInstallersAndNotEverything()
        {
            var list = AppSettings.DefaultInstall();
            bool Any(string n) { foreach (var p in list) if (ProcessPattern.Matches(ProcessPattern.Clean(p), n)) return true; return false; }
            foreach (var n in new[] { "msiexec", "TiWorker", "setup", "Setup64", "GameSetup", "foo-setup-1.2", "vc_redist.x64", "unins000", "EpicInstallerPrereq", "GoogleUpdater" })
                Assert.True(Any(n), n + " should count as an installation");
            foreach (var n in new[] { "explorer", "svchost", "chrome", "RogControl.App", "cs2", "dwm" })
                Assert.False(Any(n), n + " must not count as an installation");
        }

        [Fact]
        public void DefaultLists_HaveNoBareStar()
        {
            foreach (var p in AppSettings.DefaultInstall()) Assert.NotEqual("", p.Trim('*'));
            foreach (var p in AppSettings.DefaultHeavy()) Assert.NotEqual("", p.Trim('*'));
        }
    }
}
