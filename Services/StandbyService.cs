using System;
using System.Collections.Generic;
using System.Linq;
using StandbyCore;

namespace RogControl.Services
{
    // Connects the memory cleaner, which the separate app Memzerro shares (StandbyCore/), to the Engine: its settings, games, load
    // and log.
    public static class StandbyService
    {
        // Before the first use of the cleaner, or its log lines are lost.
        public static void Init()
        {
            StandbyLog.Debug = Log.Debug;
            StandbyLog.Info = Log.Info;
            StandbyLog.Warn = Log.Warn;
        }

        class Games : IStandbyGames
        {
            readonly Engine _e;
            public Games(Engine e) { _e = e; }
            public bool Running { get { return _e.Game != null; } }
            public IList<string> Paths { get { return _e.Games.GamePaths; } }
            public bool PathMissing { get { return _e.Games.GamePathMissing; } }
            public IEnumerable<string> Folders { get { return _e.Settings.ExtraGameFolders; } }
            // The ignored programs, installers, and RogControl's own data folder (y-cruncher). A program listed as a game stays one, as in
            // GameDetector.
            public bool Ignored(string exe)
            {
                var s = _e.Settings;
                string name = BusyRules.NameOf(exe);
                Func<List<string>, bool> listed = l => l.Any(x => string.Equals(ProcessPattern.Clean(x), name, StringComparison.OrdinalIgnoreCase));
                return listed(s.IgnoredProcesses) || exe.StartsWith(Log.Dir + "\\", StringComparison.OrdinalIgnoreCase)
                    || (!listed(s.ManualProcesses) && s.InstallProcesses.Any(x => ProcessPattern.Matches(ProcessPattern.Clean(x), name)));
            }
        }

        // Engine tick (pool thread).
        public static void Tick(Engine e, bool dry)
        {
            StandbyMemory.Tick(e.Settings, new Games(e), KeyboardTimeout.IdleSeconds(), () => Busy(e), dry);
        }

        static bool Busy(Engine e)
        {
            double gpu = double.IsNaN(e.Power.GpuAverage) ? e.GpuUtil : e.Power.GpuAverage;
            return e.Heavy != null || e.Installing != null || CoreTuner.Active || gpu >= StandbyRules.BusyGpuPercent || DisplayService.FullScreenBusy() != null;
        }

        // Takes a moment, so not the UI thread.
        public static void CleanNow(Engine e, string why, bool dry) { StandbyMemory.CleanNow(new Games(e), why, dry, e.Settings); }
    }
}
