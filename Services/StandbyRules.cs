using System;
using RogControl.Models;

namespace RogControl.Services
{
    public enum StandbyClean { None, All, NotTheGame }

    // What the rules look at. At is a clock that never jumps (Stopwatch), not the time of day.
    public class StandbyNow
    {
        public TimeSpan At;
        public bool Game;
        // Heavy work, an installation, a core test, a full-screen program or a working GPU: nothing is cleaned now.
        public bool Busy;
        public double IdleSeconds;
        public long StandbyMb, FreeMb;
    }

    // Decides when standby memory is cleaned (Services/StandbyMemory.cs does it). While a game runs only files
    // of other programs go (Services/StandbyFiles.cs), never the whole list. Pure, so Tests/StandbyRulesTests.cs can run it.
    public class StandbyRules
    {
        public static readonly TimeSpan InGameEvery = TimeSpan.FromMinutes(15);
        // A clean-up during a game that freed less than this was not worth the search: the next one waits longer.
        public const int InGameLeastMb = 256;
        public static readonly TimeSpan InGameAfterLittle = TimeSpan.FromMinutes(60);
        // Heavy work or a full-screen program after a game: the clean-up waits for its end, but not longer than this.
        static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(60);
        // GPU load in percent from which something is taken to be in use, although there is no keyboard or mouse input:
        // Windows does not count a game controller as input.
        public const int BusyGpuPercent = 25;

        bool _hadGame, _idleDone;
        TimeSpan? _ended, _inGameAt;
        TimeSpan _inGameWait = InGameEvery;

        // Which rule gave the last answer, for the log.
        public string Why = "";

        public static bool AnyOn(AppSettings s) { return s.StandbyAfterGame || s.StandbyIdle || s.StandbyInGame; }

        // What the last clean-up during a game freed.
        public void InGameFreed(long mb) { _inGameWait = mb < InGameLeastMb ? InGameAfterLittle : InGameEvery; }

        public StandbyClean Decide(AppSettings s, StandbyNow n)
        {
            // Without game detection RogControl cannot tell that a game ended, or that one runs.
            bool detect = s.GameDetectionEnabled;
            if (!detect || !s.StandbyAfterGame) _ended = null;
            if (!detect) _hadGame = false;
            else if (n.Game) { _hadGame = true; _ended = null; }
            else if (_hadGame) { _hadGame = false; if (s.StandbyAfterGame) _ended = n.At; }
            if (n.IdleSeconds < s.StandbyIdleMinutes * 60.0) _idleDone = false;

            bool enough = n.StandbyMb >= s.StandbyLeastMb, tight = n.FreeMb < s.StandbyFreeBelowMb;
            if (n.Game)
            {
                if (!detect || !s.StandbyInGame || !enough || !tight) return StandbyClean.None;
                if (_inGameAt.HasValue && n.At - _inGameAt.Value < _inGameWait) return StandbyClean.None;
                _inGameAt = n.At;
                Why = "during a game, files of other programs only";
                return StandbyClean.NotTheGame;
            }

            if (_ended.HasValue && n.At - _ended.Value > GiveUp + TimeSpan.FromMinutes(s.StandbyAfterGameMinutes)) _ended = null;
            if (n.Busy) return StandbyClean.None;
            if (_ended.HasValue && n.At - _ended.Value >= TimeSpan.FromMinutes(s.StandbyAfterGameMinutes))
            {
                _ended = null;
                if (enough) { Why = "after a game"; return StandbyClean.All; }
            }
            // Once per break: the list fills again by itself, and cleaning it over and over would only throw useful files away.
            if (s.StandbyIdle && !_idleDone && n.IdleSeconds >= s.StandbyIdleMinutes * 60.0 && enough && tight)
            {
                _idleDone = true;
                Why = "PC not in use";
                return StandbyClean.All;
            }
            return StandbyClean.None;
        }
    }
}
