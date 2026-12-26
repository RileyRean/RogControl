using System;
using Xunit;

namespace StandbyCore.Tests
{
    // When standby memory is cleaned (Core/StandbyRules.cs): never the whole list during a game.
    public class StandbyRulesTests
    {
        static StandbyNow At(double minutes, bool game = false, bool busy = false, double idle = 0, long standby = 8000, long free = 300)
        {
            return new StandbyNow { At = TimeSpan.FromMinutes(minutes), Game = game, Busy = busy, IdleSeconds = idle * 60, StandbyMb = standby, FreeMb = free };
        }

        static TestSettings All() { return new TestSettings { StandbyAfterGame = true, StandbyIdle = true, StandbyInGame = true }; }

        [Fact]
        public void EverythingIsOffByDefault()
        {
            var s = new TestSettings();
            Assert.False(StandbyRules.AnyOn(s));
            var r = new StandbyRules();
            Assert.Equal(StandbyClean.None, r.Decide(s, At(0, game: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(1)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(100, idle: 90)));
        }

        [Fact]
        public void AfterAGame_CleansOnceAfterTheWait()
        {
            var s = new TestSettings { StandbyAfterGame = true };
            var r = new StandbyRules();
            r.Decide(s, At(0, game: true));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(10)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(11.9)));
            // Free memory does not matter here.
            Assert.Equal(StandbyClean.All, r.Decide(s, At(12, free: 20000)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(13)));
        }

        [Fact]
        public void AfterAGame_AnotherGameStartsTheWaitAgain()
        {
            var s = new TestSettings { StandbyAfterGame = true };
            var r = new StandbyRules();
            r.Decide(s, At(0, game: true));
            r.Decide(s, At(1));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(2, game: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(30, game: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(31)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(33)));
        }

        [Fact]
        public void AfterAGame_WaitsForOtherWork_ButNotForever()
        {
            var s = new TestSettings { StandbyAfterGame = true };
            var r = new StandbyRules();
            r.Decide(s, At(0, game: true));
            r.Decide(s, At(1));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(20, busy: true)));
            Assert.Equal(StandbyClean.All, r.Decide(s, At(21)));

            r.Decide(s, At(30, game: true));
            r.Decide(s, At(31));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(95, busy: true)));
            Assert.Equal(StandbyClean.None, r.Decide(s, At(96)));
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
            Assert.Equal(StandbyClean.None, r.Decide(new TestSettings { StandbyAfterGame = true, StandbyIdle = true }, At(0, game: true)));
        }

        [Fact]
        public void Idle_CleansOncePerBreak()
        {
            var s = new TestSettings { StandbyIdle = true };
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
            // Switched off while the game still runs: the app no longer sees it.
            s.GameDetectionEnabled = false;
            for (double m = 1; m < 90; m++) Assert.Equal(StandbyClean.None, r.Decide(s, At(m)));
        }

        [Fact]
        public void Settings_StayInRange()
        {
            var s = new TestSettings { StandbyAfterGameMinutes = -1, StandbyIdleMinutes = 0, StandbyLeastMb = 0, StandbyFreeBelowMb = int.MaxValue };
            StandbyLimits.Apply(s);
            Assert.Equal(1, s.StandbyAfterGameMinutes);
            Assert.Equal(1, s.StandbyIdleMinutes);
            Assert.Equal(256, s.StandbyLeastMb);
            Assert.Equal(1048576, s.StandbyFreeBelowMb);
        }
    }

    class TestSettings : IStandbySettings
    {
        public bool StandbyAfterGame { get; set; }
        public int StandbyAfterGameMinutes { get; set; } = 2;
        public bool StandbyIdle { get; set; }
        public int StandbyIdleMinutes { get; set; } = 10;
        public bool StandbyInGame { get; set; }
        public int StandbyLeastMb { get; set; } = 1024;
        public int StandbyFreeBelowMb { get; set; } = 1024;
        public bool GameDetectionEnabled { get; set; } = true;
    }
}
