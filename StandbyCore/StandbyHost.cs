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
        // Off: the app does not know when a game runs, so the two rules for games know only demanding programs (StandbyDemanding).
        bool GameDetectionEnabled { get; }
        // Notice by themselves the programs that use the GPU or the processor hard for a minute (StandbyCore/BusyRules.cs), and treat them
        // like games: their files go after they close and stay while they run. An app that does not know this works as before.
        bool StandbyDemanding { get { return false; } }
        // What happens to Windows' own files (StandbyFiles.WindowsOwn): one of StandbyWindowsFiles, and the minutes without input for
        // OwnTime. An app without this choice does not need these two: then they are cleaned with everything else.
        int StandbyWindows { get { return StandbyWindowsFiles.WithTheRest; } set { } }
        int StandbyWindowsMinutes { get { return 60; } set { } }
    }

    // The values of IStandbySettings.StandbyWindows.
    public static class StandbyWindowsFiles
    {
        // OwnTime: only when no game runs, after a time of their own.
        public const int WithTheRest = 0, OwnTime = 1, Never = 2;

        // Every other clean-up leaves them.
        public static bool Kept(IStandbySettings s) { return s != null && (s.StandbyWindows == OwnTime || s.StandbyWindows == Never); }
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
        // Programs (full path of the .exe) that never count as demanding, for example installers. Asked in the background.
        bool Ignored(string exe) { return false; }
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
            if (!StandbyWindowsFiles.Kept(s)) s.StandbyWindows = StandbyWindowsFiles.WithTheRest;
            s.StandbyWindowsMinutes = Math.Max(1, Math.Min(480, s.StandbyWindowsMinutes));
        }
    }

    // Set these before the first call; without them the lines are dropped.
    public static class StandbyLog
    {
        public static Action<string> Debug = m => { }, Info = m => { }, Warn = m => { };
    }
}
