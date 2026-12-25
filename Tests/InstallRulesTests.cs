using System.Collections.Generic;
using System.Linq;
using RogControl.Models;
using RogControl.Services;
using Xunit;

namespace RogControl.Tests
{
    // Installations and updates do not switch to Turbo; games, heavy work and graphics load still do.
    public class InstallRulesTests
    {
        [Theory]
        // game or heavy, GPU busy, CPU busy, installing, Turbo
        [InlineData(false, false, true, true, false)]
        [InlineData(false, false, false, true, false)]
        [InlineData(true, false, false, true, true)]
        [InlineData(true, false, true, true, true)]
        [InlineData(false, true, true, true, true)]
        [InlineData(false, false, true, false, true)]
        [InlineData(false, true, false, false, true)]
        [InlineData(false, false, false, false, false)]
        public void Turbo(bool app, bool gpu, bool cpu, bool installing, bool expected)
        {
            Assert.Equal(expected, InstallRules.Turbo(app, gpu, cpu, installing));
        }

        [Theory]
        [InlineData("msiexec", 0.05, 0, true)]
        [InlineData("msiexec", 0.04, 1000, false)]
        [InlineData("msiexec", 0, 3e6, true)]
        // An open store window uses processor time without installing anything.
        [InlineData("steam", 0.5, 1000, false)]
        [InlineData("Steam", 0.5, 3e6, true)]
        public void Working(string name, double cpu, double io, bool expected)
        {
            Assert.Equal(expected, InstallRules.Working(name, cpu, io));
        }

        [Fact]
        public void DefaultList_KnowsCommonInstallersAndStores()
        {
            var list = AppSettings.DefaultInstall();
            bool Any(string n) { return list.Any(p => ProcessPattern.Matches(ProcessPattern.Clean(p), n)); }
            foreach (var n in new[] { "Git-2.47.1-64-bit.tmp", "Au_", "vcredist_x64", "UE4PrereqSetup_x64", "DXSETUP", "steam", "EpicGamesLauncher" })
                Assert.True(Any(n), n);
            foreach (var n in new[] { "steamwebhelper", "stellaris", "cs2", "blender", "audiodg" })
                Assert.False(Any(n), n);
        }

        [Fact]
        public void Upgrade_ReplacesOnlyAnUneditedList()
        {
            var now = AppSettings.DefaultInstall();
            var old = now.Take(20).ToList();
            Assert.Equal("EpicInstaller*", old.Last());
            Assert.Same(now, InstallRules.Upgrade(old, now));
            var edited = new List<string>(old) { "MyTool" };
            Assert.Same(edited, InstallRules.Upgrade(edited, now));
            var empty = new List<string>();
            Assert.Same(empty, InstallRules.Upgrade(empty, now));
        }
    }
}
