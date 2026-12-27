using System;

namespace StandbyCore
{
    public enum StandbyClean { None, All, NotTheGame, ClosedGame, NotWindows }

    // What the rules look at. At is a clock that never jumps (Stopwatch), not the time of day.
    public class StandbyNow
    {
        public TimeSpan At;
        public bool Game;
        // Heavy work, an installation, a core test, a full-screen program or a working GPU: nothing is cleaned now.
        public bool Busy;
        // Another clean-up still works: every rule waits and keeps its turn.
        public bool Cleaning;
        public double IdleSeconds;
        public long StandbyMb, FreeMb;
    }

    // Decides when standby memory is cleaned (StandbyCore/StandbyMemory.cs does it). While a game runs only files
    // of other programs go (StandbyCore/StandbyFiles.cs), never the whole list; after a game only that game's files.
    // Windows' own files can be left out, or go only on a time of their own. Pure, so StandbyCore/Tests/StandbyRulesTests.cs can run it.
    public class StandbyRules
    {
        public static readonly TimeSpan InGameEvery = TimeSpan.FromMinutes(15);
        // A clean-up during a game that freed less than this was not worth the search: the next one waits longer.
        public const int InGameLeastMb = 256;
        public static readonly TimeSpan InGameAfterLittle = TimeSpan.FromMinutes(60);
        // GPU load in percent from which something is taken to be in use, although there is no keyboard or mouse input:
        // Windows does not count a game controller as input.
        public const int BusyGpuPercent = 25;

        bool _hadGame, _idleDone, _windowsDone;
        TimeSpan? _ended, _inGameAt;
        TimeSpan _inGameWait = InGameEvery;

        // Which rule gave the last answer, for the log.
        public string Why = "";

        public static bool AnyOn(IStandbySettings s) { return s.StandbyClosedGame || s.StandbyIdle || s.StandbyInGame || s.StandbyWindows == StandbyWindowsFiles.OwnTime; }

        // What the last clean-up during a game freed.
        public void InGameFreed(long mb) { _inGameWait = mb < InGameLeastMb ? InGameAfterLittle : InGameEvery; }

        // What 'Clean now' does.
        public static StandbyClean Asked(bool game, bool windowsKept) { return game ? StandbyClean.NotTheGame : windowsKept ? StandbyClean.NotWindows : StandbyClean.All; }

        // What follows the clean-up after a game. listRead: Windows said which files are in memory. refused: it kept most of the game's.
        public static StandbyClean AfterClosedGame(bool folderKnown, bool listRead, bool refused, bool busy, bool windowsKept, bool game)
        {
            if (game || busy || (folderKnown && listRead && !refused)) return StandbyClean.None;
            if (!windowsKept) return StandbyClean.All;
            // Without the list there is no telling Windows' files from others, and files Windows kept once it keeps again.
            return folderKnown ? StandbyClean.None : StandbyClean.NotWindows;
        }

        public StandbyClean Decide(IStandbySettings s, StandbyNow n)
        {
            // Without game detection the app cannot tell that a game ended, or that one runs.
            bool detect = s.GameDetectionEnabled;
            if (!detect || !s.StandbyClosedGame) _ended = null;
            if (!detect) _hadGame = false;
            else if (n.Game) { _hadGame = true; _ended = null; }
            else if (_hadGame) { _hadGame = false; if (s.StandbyClosedGame) _ended = n.At; }
            if (n.IdleSeconds < s.StandbyIdleMinutes * 60.0) _idleDone = false;
            if (n.IdleSeconds < s.StandbyWindowsMinutes * 60.0) _windowsDone = false;

            bool enough = n.StandbyMb >= s.StandbyLeastMb, tight = n.FreeMb < s.StandbyFreeBelowMb;
            if (n.Cleaning) return StandbyClean.None;
            if (n.Game)
            {
                if (!detect || !s.StandbyInGame || !enough || !tight) return StandbyClean.None;
                if (_inGameAt.HasValue && n.At - _inGameAt.Value < _inGameWait) return StandbyClean.None;
                _inGameAt = n.At;
                Why = "during a game, files of other programs only";
                return StandbyClean.NotTheGame;
            }

            if (_ended.HasValue && n.At - _ended.Value >= TimeSpan.FromMinutes(s.StandbyAfterGameMinutes))
            {
                // Does not wait for other work: nothing else loses a file by it.
                _ended = null;
                Why = "after a game";
                return StandbyClean.ClosedGame;
            }
            if (n.Busy || !enough || !tight) return StandbyClean.None;
            // Once per break: the list fills again by itself, and cleaning it over and over would only throw useful files away.
            bool ownTime = s.StandbyWindows == StandbyWindowsFiles.OwnTime;
            // Not after the clean-up of everything in the same break.
            bool idle = s.StandbyIdle && !_idleDone && !(ownTime && _windowsDone) && n.IdleSeconds >= s.StandbyIdleMinutes * 60.0;
            // Works also while the switch for the idle rule is off.
            if (ownTime && !_windowsDone && n.IdleSeconds >= s.StandbyWindowsMinutes * 60.0)
            {
                _windowsDone = true;
                // Everything goes, so the idle rule has nothing left to do.
                if (idle) _idleDone = true;
                Why = "PC not in use, Windows' files too";
                return StandbyClean.All;
            }
            if (idle)
            {
                _idleDone = true;
                bool kept = StandbyWindowsFiles.Kept(s);
                Why = kept ? "PC not in use, Windows' files kept" : "PC not in use";
                return kept ? StandbyClean.NotWindows : StandbyClean.All;
            }
            return StandbyClean.None;
        }
    }
}
