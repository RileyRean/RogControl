using System;
using System.Collections.Generic;
using System.Linq;

namespace StandbyCore
{
    public enum StandbyClean { None, All, NotTheGame, ClosedGame, NotWindows, ClosedProgram }

    // What the rules look at. At is a clock that never jumps (Stopwatch), not the time of day.
    public class StandbyNow
    {
        public TimeSpan At;
        public bool Game;
        // Heavy work, an installation, a core test, a full-screen program or a working GPU: nothing is cleaned now.
        public bool Busy;
        // A demanding program is or was at work in the last minutes (StandbyCore/BusyRules.cs). ByGpu: it can be a game.
        public bool Demanding, DemandingByGpu;
        // One still runs, however long it has been quiet: a paused game, for example. The whole list is never cleaned then.
        public bool DemandingRuns;
        // One that was closed waited long enough; ProgramWaited: also for others that are at work (BusyRules.LongestMinutes).
        public bool ProgramClosed, ProgramWaited;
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
        // game: one runs, or a demanding program is at work. running: a demanding program runs.
        public static StandbyClean Asked(bool game, bool windowsKept, bool running = false) { return game ? StandbyClean.NotTheGame : windowsKept || running ? StandbyClean.NotWindows : StandbyClean.All; }

        // What follows the clean-up after a game. listRead: Windows said which files are in memory. refused: it kept most of the game's.
        public static StandbyClean AfterClosedGame(bool folderKnown, bool listRead, bool refused, bool busy, bool windowsKept, bool game, bool running = false)
        {
            if (game || busy || (folderKnown && listRead && !refused)) return StandbyClean.None;
            if (!windowsKept && !running) return StandbyClean.All;
            // Without the list there is no telling Windows' files from others, and files Windows kept once it keeps again.
            return folderKnown ? StandbyClean.None : StandbyClean.NotWindows;
        }

        // The clean-up of a break stopped because something started: the break is not used up.
        public void BreakStopped() { _idleDone = false; }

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
            if (((n.Game && detect) || n.DemandingByGpu) && s.StandbyInGame && enough && tight && !(_inGameAt.HasValue && n.At - _inGameAt.Value < _inGameWait))
            {
                _inGameAt = n.At;
                Why = "during a game, files of other programs only";
                return StandbyClean.NotTheGame;
            }
            if (n.Game) return StandbyClean.None;

            if (_ended.HasValue && n.At - _ended.Value >= TimeSpan.FromMinutes(s.StandbyAfterGameMinutes))
            {
                // Does not wait for other work: nothing else loses a file by it.
                _ended = null;
                Why = "after a game";
                return StandbyClean.ClosedGame;
            }
            if (s.StandbyClosedGame && (n.ProgramWaited || (n.ProgramClosed && !n.Demanding)))
            {
                Why = "after a demanding program";
                return StandbyClean.ClosedProgram;
            }
            if (n.Busy || n.Demanding || !enough || !tight) return StandbyClean.None;
            // Once per break: the list fills again by itself, and cleaning it over and over would only throw useful files away.
            bool ownTime = s.StandbyWindows == StandbyWindowsFiles.OwnTime;
            // Not after the clean-up of everything in the same break.
            bool idle = s.StandbyIdle && !_idleDone && !(ownTime && _windowsDone) && n.IdleSeconds >= s.StandbyIdleMinutes * 60.0;
            // Works also while the switch for the idle rule is off. Waits for its turn until every demanding program is closed.
            if (ownTime && !n.DemandingRuns && !_windowsDone && n.IdleSeconds >= s.StandbyWindowsMinutes * 60.0)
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
                bool kept = StandbyWindowsFiles.Kept(s) || n.DemandingRuns;
                Why = kept ? "PC not in use, Windows' files kept" : "PC not in use";
                return kept ? StandbyClean.NotWindows : StandbyClean.All;
            }
            return StandbyClean.None;
        }
    }

    // The folders of the detected games seen since the last clean-up after a game.
    public class PlayedGames
    {
        readonly HashSet<string> _roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public void See(IStandbySettings s, bool running, IEnumerable<string> paths, IEnumerable<string> gameFolders)
        {
            // Without game detection the clean-up after a game never comes.
            if (!s.StandbyClosedGame || !s.GameDetectionEnabled) _roots.Clear();
            else if (running)
                foreach (var p in paths) { string root = StandbyFiles.Root(p, gameFolders); if (root != null) _roots.Add(root); }
        }

        // This program's files go together with a game's.
        public bool Covers(string exe) { return _roots.Any(r => exe.StartsWith(r, StringComparison.OrdinalIgnoreCase)); }

        public List<string> Take() { var all = _roots.ToList(); _roots.Clear(); return all; }
    }
}
