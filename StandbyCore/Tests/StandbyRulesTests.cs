using System;
using Xunit;

namespace StandbyCore.Tests
{
    // When standby memory is cleaned (StandbyCore/StandbyRules.cs): never the whole list during a game.
    public class StandbyRulesTests
    {
        // Any app's settings; the ranges are those of StandbyLimits.
        class Settings : IStandbySettings
        {
            public bool StandbyClosedGame { get; set; }
            public int StandbyAfterGameMinutes { get; set; } = 2;
            public bool StandbyIdle { get; set; }
            public int StandbyIdleMinutes { get; set; } = 10;
            public bool StandbyInGame { get; set; }
            public int StandbyLeastMb { get; set; } = 1024;
            public int StandbyFreeBelowMb { get; set; } = 1024;
            public bool GameDetectionEnabled { get; set; } = true;
        }

        // An app that offers the choice for Windows' own files. Settings above stands for one that does not (Memzerro).
        class WindowsSettings : Settings, IStandbySettings
        {
            public int StandbyWindows { get; set; }
            public int StandbyWindowsMinutes { get; set; } = 60;
        }

        static StandbyNow At(double minutes, bool game = false, bool busy = false, double idle = 0, long standby = 8000, long free = 300, bool cleaning = false)
        {
            return new StandbyNow { At = TimeSpan.FromMinutes(minutes), Game = game, Busy = busy, IdleSeconds = idle * 60, StandbyMb = standby, FreeMb = free, Cleaning = cleaning };
        }

        static Settings All() { return new Settings { StandbyClosedGame = true, StandbyIdle = true, StandbyInGame = true }; }

        [Fact]
        public void EverythingOff_CleansNothing()
        {
            var s = new Settings();
            Assert.False(StandbyRules.AnyOn(s));
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, At(0, game: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(1)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(100, idle: 90)));
        }

        [Fact]
        public void AfterAGame_CleansOnceAfterTheWait()
        {
            var s = new Settings { StandbyClosedGame = true };
            var r = new StandbyRules();
            r.Decide(s, At(0, game: true));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(10)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(11.9)));
            // How much memory is free or can be cleaned does not matter here.
            Assert.Equal(StandbyClean.ClosedGame, r.Decide(s, At(12, standby: 100, free: 20000)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(13)));
        }

        [Fact]
        public void AfterAGame_AnotherGameStartsTheWaitAgain()
        {
            var s = new Settings { StandbyClosedGame = true };
            var r = new StandbyRules();
            r.Decide(s, At(0, game: true));
            r.Decide(s, At(1));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(2, game: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(30, game: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(31)));
            Assert.Equal(StandbyClean.ClosedGame, r.Decide(s, At(33)));
        }

        [Fact]
        public void AfterAGame_DoesNotWaitForOtherWork_AndLeavesTheRestAlone()
        {
            var s = new Settings { StandbyClosedGame = true, StandbyIdle = true };
            var r = new StandbyRules();
            r.Decide(s, At(0, game: true));
            r.Decide(s, At(1));
            Assert.Equal(StandbyClean.ClosedGame, r.Decide(s, At(3, busy: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(4, busy: true, idle: 30)));
        }

        [Fact]
        public void DuringAGame_NeverTheWholeList_AndLessOftenWhenItFreesLittle()
        {
            var r = new StandbyRules();
            // Idle for hours (a game controller is no input for Windows): still never the whole list.
            for (double m = 0; m < 120; m += 0.05)
                Assert.NotEqual(StandbyClean.All, r.Decide(All(), At(m, game: true, idle: 200)));
            r = new StandbyRules();
            Assert.Equal(StandbyClean.NotTheGame, r.Decide(All(), At(0, game: true)));
            r.InGameFreed(3000);
            Assert.Equal(StandbyClean.None, r.Decide(All(), At(14.9, game: true)));
            Assert.Equal(StandbyClean.NotTheGame, r.Decide(All(), At(15, game: true)));
            r.InGameFreed(40);
            Assert.Equal(StandbyClean.None, r.Decide(All(), At(74, game: true)));
            Assert.Equal(StandbyClean.NotTheGame, r.Decide(All(), At(75, game: true)));
        }

        [Fact]
        public void DuringAGame_NeedsLittleFreeMemoryAndEnoughStandby()
        {
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(All(), At(0, game: true, free: 4000)));
            Assert.Equal(StandbyClean.None, r.Decide(All(), At(0, game: true, standby: 500)));
            Assert.Equal(StandbyClean.None, r.Decide(new Settings { StandbyClosedGame = true, StandbyIdle = true }, At(0, game: true)));
        }

        [Fact]
        public void Idle_CleansOncePerBreak()
        {
            var s = new Settings { StandbyClosedGame = false, StandbyIdle = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, At(0, idle: 9)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(1, idle: 10, busy: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(2, idle: 11, free: 4000)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(3, idle: 12)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(60, idle: 69)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(61, idle: 0)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(72, idle: 11)));
        }

        [Fact]
        public void GameDetectionOff_DoesNotLookLikeAGameThatEnded()
        {
            var s = All();
            s.StandbyIdle = false;
            var r = new StandbyRules();
            r.Decide(s, At(0, game: true));
            // Switched off while the game still runs: RogControl no longer sees it.
            s.GameDetectionEnabled = false;
            for (double m = 1; m < 90; m++) Assert.Equal(StandbyClean.None, r.Decide(s, At(m)));
        }

        [Fact]
        public void WindowsFiles_WithTheRest_IsAsBefore()
        {
            var s = new WindowsSettings { StandbyIdle = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.All, r.Decide(s, At(0, idle: 10)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(60, idle: 70)));
            Assert.False(StandbyRules.AnyOn(new WindowsSettings()));
        }

        [Fact]
        public void WindowsFiles_Never_StayOutOfTheIdleRule()
        {
            var s = new WindowsSettings { StandbyWindows = StandbyWindowsFiles.Never, StandbyIdle = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.NotWindows, r.Decide(s, At(0, idle: 10)));
            for (double m = 1; m < 600; m++) Assert.Equal(StandbyClean.None, r.Decide(s, At(m, idle: 10 + m)));
            Assert.False(StandbyRules.AnyOn(new WindowsSettings { StandbyWindows = StandbyWindowsFiles.Never }));
        }

        [Fact]
        public void WindowsFiles_OwnTime_OncePerBreak_AlsoWithoutTheIdleRule()
        {
            var s = new WindowsSettings { StandbyWindows = StandbyWindowsFiles.OwnTime };
            Assert.True(StandbyRules.AnyOn(s));
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, At(0, idle: 59)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(1, idle: 60, busy: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(2, idle: 61, free: 4000)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(3, idle: 62, standby: 500)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(4, idle: 63)));
            Assert.Equal("PC not in use, Windows' files too", r.Why);
            Assert.Equal(StandbyClean.None, r.Decide(s, At(100, idle: 159)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(101, idle: 0)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(161, idle: 60)));
        }

        [Fact]
        public void WindowsFiles_OwnTime_BothRulesInOneBreak()
        {
            var s = new WindowsSettings { StandbyWindows = StandbyWindowsFiles.OwnTime, StandbyIdle = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.NotWindows, r.Decide(s, At(10, idle: 10)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(11, idle: 11)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(60, idle: 60)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(61, idle: 61)));
            // Both held back by other work and due together: one clean-up, of everything.
            r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, At(70, idle: 70, busy: true)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(71, idle: 71)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(72, idle: 72)));
        }

        [Fact]
        public void WindowsFiles_OwnTimeShorterThanTheIdleRule_OneCleanUpPerBreak()
        {
            var s = new WindowsSettings { StandbyWindows = StandbyWindowsFiles.OwnTime, StandbyWindowsMinutes = 5, StandbyIdle = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.All, r.Decide(s, At(5, idle: 5)));
            for (double m = 6; m < 100; m++) Assert.Equal(StandbyClean.None, r.Decide(s, At(m, idle: m)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(100, idle: 0)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(105, idle: 5)));
        }

        [Fact]
        public void WhileAnotherCleanUpWorks_EveryRuleKeepsItsTurn()
        {
            var s = new WindowsSettings { StandbyWindows = StandbyWindowsFiles.OwnTime, StandbyClosedGame = true, StandbyIdle = true, StandbyInGame = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, At(0, game: true, cleaning: true)));
            Assert.Equal(StandbyClean.NotTheGame, r.Decide(s, At(1, game: true)));
            // The game ends while the clean-up works, and that is not missed.
            Assert.Equal(StandbyClean.None, r.Decide(s, At(2, cleaning: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(5, cleaning: true)));
            Assert.Equal(StandbyClean.ClosedGame, r.Decide(s, At(6)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(20, idle: 10, cleaning: true)));
            Assert.Equal(StandbyClean.NotWindows, r.Decide(s, At(21, idle: 11)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(70, idle: 60, cleaning: true)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(71, idle: 61)));
        }

        [Fact]
        public void CleanNow_KeepsTheGameFirst_ThenWindows()
        {
            Assert.Equal(StandbyClean.NotTheGame, StandbyRules.Asked(true, true));
            Assert.Equal(StandbyClean.NotTheGame, StandbyRules.Asked(true, false));
            Assert.Equal(StandbyClean.NotWindows, StandbyRules.Asked(false, true));
            Assert.Equal(StandbyClean.All, StandbyRules.Asked(false, false));
        }

        [Theory]
        // It worked: nothing more.
        [InlineData(true, true, false, false, StandbyClean.None)]
        [InlineData(true, true, false, true, StandbyClean.None)]
        // Windows kept most of the files, or did not list them.
        [InlineData(true, true, true, false, StandbyClean.All)]
        [InlineData(true, true, true, true, StandbyClean.None)]
        [InlineData(true, false, false, false, StandbyClean.All)]
        [InlineData(true, false, false, true, StandbyClean.None)]
        // The game's folder is not known.
        [InlineData(false, false, false, false, StandbyClean.All)]
        [InlineData(false, false, false, true, StandbyClean.NotWindows)]
        public void AfterAClosedGame_WhatFollows(bool folderKnown, bool listRead, bool refused, bool windowsKept, StandbyClean next)
        {
            Assert.Equal(next, StandbyRules.AfterClosedGame(folderKnown, listRead, refused, false, windowsKept, false));
            // Never while something else works or a game runs.
            Assert.Equal(StandbyClean.None, StandbyRules.AfterClosedGame(folderKnown, listRead, refused, true, windowsKept, false));
            Assert.Equal(StandbyClean.None, StandbyRules.AfterClosedGame(folderKnown, listRead, refused, false, windowsKept, true));
        }

        [Fact]
        public void WindowsFiles_AreNeverCleanedDuringAGame()
        {
            foreach (int mode in new[] { StandbyWindowsFiles.OwnTime, StandbyWindowsFiles.Never })
            {
                var s = new WindowsSettings { StandbyWindows = mode, StandbyClosedGame = true, StandbyIdle = true, StandbyInGame = true };
                var r = new StandbyRules();
                for (double m = 0; m < 120; m++)
                    Assert.Contains(r.Decide(s, At(m, game: true, idle: 600)), new[] { StandbyClean.None, StandbyClean.NotTheGame });
            }
        }

        [Fact]
        public void WindowsFiles_GameDetectionOff_StillWaitsForOtherWork()
        {
            var s = new WindowsSettings { StandbyWindows = StandbyWindowsFiles.OwnTime, GameDetectionEnabled = false };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, At(0, idle: 90, busy: true)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(1, idle: 91)));
        }

        [Fact]
        public void WindowsFiles_SettingsWithoutTheChoice_WorkAsBefore()
        {
            IStandbySettings s = new Settings { StandbyIdle = true };
            StandbyLimits.Apply(s);
            Assert.Equal(StandbyWindowsFiles.WithTheRest, s.StandbyWindows);
            Assert.Equal(60, s.StandbyWindowsMinutes);
            Assert.False(StandbyWindowsFiles.Kept(s));
            Assert.False(StandbyWindowsFiles.Kept(null));
            Assert.Equal(StandbyClean.All, new StandbyRules().Decide(s, At(0, idle: 10)));
        }

        [Theory]
        [InlineData(-1, 0, 0, 1)]
        [InlineData(0, 1, 0, 1)]
        [InlineData(1, 480, 1, 480)]
        [InlineData(2, 481, 2, 480)]
        [InlineData(3, 60, 0, 60)]
        public void WindowsFiles_SettingsStayInRange(int mode, int minutes, int modeAfter, int minutesAfter)
        {
            var s = new WindowsSettings { StandbyWindows = mode, StandbyWindowsMinutes = minutes };
            StandbyLimits.Apply(s);
            Assert.Equal(modeAfter, s.StandbyWindows);
            Assert.Equal(minutesAfter, s.StandbyWindowsMinutes);
        }

        [Fact]
        public void Settings_StayInRange()
        {
            var s = new Settings { StandbyAfterGameMinutes = -1, StandbyIdleMinutes = 0, StandbyLeastMb = 0, StandbyFreeBelowMb = int.MaxValue };
            StandbyLimits.Apply(s);
            Assert.Equal(1, s.StandbyAfterGameMinutes);
            Assert.Equal(1, s.StandbyIdleMinutes);
            Assert.Equal(256, s.StandbyLeastMb);
            Assert.Equal(1048576, s.StandbyFreeBelowMb);
        }

        static StandbyNow With(StandbyNow n, bool demanding = false, bool gpu = false, bool closed = false) { n.Demanding = demanding; n.DemandingByGpu = gpu; n.ProgramClosed = closed; return n; }

        [Fact]
        public void AnAppThatDoesNotKnowDemandingPrograms_WorksAsBefore()
        {
            Assert.False(((IStandbySettings)new Settings()).StandbyDemanding);
        }

        [Fact]
        public void AClosedDemandingProgram_IsCleaned_AlsoWithoutGameDetectionOrLittleMemory()
        {
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.ClosedProgram, r.Decide(new Settings { StandbyClosedGame = true, GameDetectionEnabled = false }, With(At(0, standby: 100, free: 20000), closed: true)));
            Assert.Equal(StandbyClean.None, r.Decide(new Settings { StandbyIdle = true }, With(At(0), closed: true)));
        }

        [Fact]
        public void AClosedDemandingProgram_WaitsForGamesOthersAndCleanUps()
        {
            var s = new Settings { StandbyClosedGame = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, With(At(0, game: true), closed: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, With(At(1), demanding: true, closed: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, With(At(2, cleaning: true), closed: true)));
            // The game's own turn comes first.
            Assert.Equal(StandbyClean.ClosedGame, r.Decide(s, With(At(4), closed: true)));
            Assert.Equal(StandbyClean.ClosedProgram, r.Decide(s, With(At(5), closed: true)));
        }

        [Fact]
        public void WhileADemandingProgramWorks_NothingIsCleanedForABreak()
        {
            IStandbySettings s = new WindowsSettings { StandbyIdle = true, StandbyWindows = StandbyWindowsFiles.OwnTime };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, With(At(0, idle: 90), demanding: true)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(1, idle: 91)));
        }

        [Fact]
        public void AProgramFoundByItsGpuUse_IsAGameForWhileIPlay()
        {
            var s = new Settings { StandbyInGame = true, GameDetectionEnabled = false };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, With(At(0), demanding: true)));
            Assert.Equal(StandbyClean.NotTheGame, r.Decide(s, With(At(1), demanding: true, gpu: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, With(At(2), demanding: true, gpu: true)));
            Assert.Equal(StandbyClean.NotTheGame, r.Decide(s, With(At(16), demanding: true, gpu: true)));
        }

        [Fact]
        public void WhileADemandingProgramRuns_EvenAQuietOne_TheWholeListIsNeverCleaned()
        {
            // Windows' files wait and keep their turn; the idle rule goes on file by file.
            IStandbySettings s = new WindowsSettings { StandbyIdle = true, StandbyWindows = StandbyWindowsFiles.OwnTime };
            var r = new StandbyRules();
            var n = At(0, idle: 90);
            n.DemandingRuns = true;
            Assert.Equal(StandbyClean.NotWindows, r.Decide(s, n));
            n = At(1, idle: 91);
            n.DemandingRuns = true;
            Assert.Equal(StandbyClean.None, r.Decide(s, n));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(2, idle: 92)));

            // An app that cleans Windows' files with the rest.
            n = At(0, idle: 90);
            n.DemandingRuns = true;
            Assert.Equal(StandbyClean.NotWindows, new StandbyRules().Decide(new Settings { StandbyIdle = true }, n));
            Assert.Equal(StandbyClean.NotWindows, StandbyRules.Asked(false, false, true));
            foreach (bool folder in new[] { false, true })
                foreach (bool list in new[] { false, true })
                    foreach (bool refused in new[] { false, true })
                        Assert.NotEqual(StandbyClean.All, StandbyRules.AfterClosedGame(folder, list, refused, false, false, false, true));
        }

        [Fact]
        public void AProgramThatNeverRests_DoesNotBlockTheCleanUpOfAClosedOneForEver()
        {
            var s = new Settings { StandbyClosedGame = true };
            var r = new StandbyRules();
            var n = With(At(0), demanding: true, gpu: true, closed: true);
            Assert.Equal(StandbyClean.None, r.Decide(s, n));
            n.ProgramWaited = true;
            Assert.Equal(StandbyClean.ClosedProgram, r.Decide(s, n));
            n.Game = true;
            Assert.Equal(StandbyClean.None, r.Decide(s, n));
        }

        [Fact]
        public void ABreakWhoseCleanUpWasStopped_IsNotUsedUp()
        {
            var s = new Settings { StandbyIdle = true };
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.All, r.Decide(s, At(0, idle: 20)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(1, idle: 21)));
            r.BreakStopped();
            Assert.Equal(StandbyClean.All, r.Decide(s, At(2, idle: 22)));
        }

        [Fact]
        public void PlayedGames_CoverProgramsInTheirFolders_UntilTheyAreCleanedOrNotDetected()
        {
            const string game = @"D:\SteamLibrary\steamapps\common\Doom\doom.exe", launcher = @"d:\steamlibrary\steamapps\common\Doom\tool\l.exe";
            var s = new Settings { StandbyClosedGame = true };
            var p = new PlayedGames();
            p.See(s, true, new[] { game, "" }, null);
            p.See(s, false, new string[0], null);
            Assert.True(p.Covers(launcher));
            Assert.False(p.Covers(@"D:\Tools\a.exe"));
            Assert.Equal(new[] { @"D:\SteamLibrary\steamapps\common\Doom\" }, p.Take());
            Assert.False(p.Covers(launcher));

            p.See(s, true, new[] { game }, null);
            s.GameDetectionEnabled = false;
            p.See(s, false, new string[0], null);
            Assert.False(p.Covers(launcher));
            s = new Settings { StandbyClosedGame = true };
            p.See(s, true, new[] { game }, null);
            s.StandbyClosedGame = false;
            p.See(s, true, new[] { game }, null);
            Assert.Empty(p.Take());
        }
    }
}
