using System;
using System.Collections.Generic;

namespace StandbyCore
{
    // This folder is the memory cleaner that RogControl and the separate app Memzerro (github.com/RileyRean/Memzerro) share. This
    // copy is the only one: Memzerro compiles it from here. So nothing in it may use anything of RogControl; what the app has to
    // provide is in this file.

    // When memory is cleaned by itself. The app saves these.
    public interface IStandbySettings
    {
        // After a game closes, its files go.
        bool StandbyClosedGame { get; set; }
        int StandbyAfterGameMinutes { get; set; }
        bool StandbyIdle { get; set; }
        int StandbyIdleMinutes { get; set; }
        bool StandbyInGame { get; set; }
        int StandbyLeastMb { get; set; }
        int StandbyFreeBelowMb { get; set; }
        // Off: the app does not know when a game runs, so the two rules for games do nothing.
        bool GameDetectionEnabled { get; }
    }

    // The games that run now. Read from other threads, also while a clean-up works.
    public interface IStandbyGames
    {
        bool Running { get; }
        // Full paths of their programs.
        IList<string> Paths { get; }
        // Windows did not say where one of them is.
        bool PathMissing { get; }
        // The user's own folders with one game per subfolder.
        IEnumerable<string> Folders { get; }
    }

    public static class StandbyLimits
    {
        // Brings the numbers into the ranges the rules were made for.
        public static void Apply(IStandbySettings s)
        {
            s.StandbyAfterGameMinutes = Math.Max(1, Math.Min(60, s.StandbyAfterGameMinutes));
            s.StandbyIdleMinutes = Math.Max(1, Math.Min(240, s.StandbyIdleMinutes));
            s.StandbyLeastMb = Math.Max(256, Math.Min(1048576, s.StandbyLeastMb));
            s.StandbyFreeBelowMb = Math.Max(128, Math.Min(1048576, s.StandbyFreeBelowMb));
        }
    }

    // Set these before the first call; without them the lines are dropped.
    public static class StandbyLog
    {
        public static Action<string> Debug = m => { }, Info = m => { }, Warn = m => { };
    }
}
