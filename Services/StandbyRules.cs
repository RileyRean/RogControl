using System;
using RogControl.Models;

namespace RogControl.Services
{
    public enum StandbyClean { None, All, LowPriority }

    // What the rules look at. At is a clock that never jumps (Stopwatch), not the time of day.
    public class StandbyNow
    {
        public TimeSpan At;
        public bool Game;
        // Heavy work, an installation, a core test, a full-screen program or a working GPU: nothing is cleaned now.
        public bool Busy;
        public double IdleSeconds;
        // LowMb: the part of the standby memory with the lowest priority, which Windows gives up first.
        public long StandbyMb, FreeMb, LowMb;
    }

    // Decides when standby memory is cleaned (Services/StandbyMemory.cs does it). The whole list is never cleaned while a game
    // runs. Pure, so Tests/StandbyRulesTests.cs can run it.
    public class StandbyRules
    {
        public static readonly TimeSpan InGameEvery = TimeSpan.FromMinutes(15);
        // Below this the low-priority part is not worth a call during a game.
        public const int InGameLeastMb = 256;
        // Heavy work or a full-screen program after a game: the clean-up waits for its end, but not longer than this.
        static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(60);
        // GPU load in percent from which something is taken to be in use, although there is no keyboard or mouse input:
        // Windows does not count a game controller as input.
        public const int BusyGpuPercent = 25;

        bool _hadGame, _idleDone;
        TimeSpan? _ended, _inGameAt;

        // Which rule gave the last answer, for the log.
        public string Why = "";

        public static bool AnyOn(AppSettings s) { return s.StandbyAfterGame || s.StandbyIdle || s.StandbyInGame; }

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
                if (!detect || !s.StandbyInGame || !enough || !tight || n.LowMb < InGameLeastMb) return StandbyClean.None;
                if (_inGameAt.HasValue && n.At - _inGameAt.Value < InGameEvery) return StandbyClean.None;
                _inGameAt = n.At;
                Why = "during a game, low priority only";
                return StandbyClean.LowPriority;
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
