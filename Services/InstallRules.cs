using System;
using System.Collections.Generic;
using System.Linq;

namespace RogControl.Services
{
    // Installations and updates (GameDetector, PowerManager.Decide): when a listed program counts as working, and what that
    // means for Auto. Pure, so the automated tests (Tests/) cover it.
    public static class InstallRules
    {
        // An installer counts as working at 5 % of one core or 2 MB/s of disk and network I/O.
        public const double CpuShare = 0.05, IoBytesPerSec = 2 * 1024 * 1024;

        // Store programs that download, unpack and update games themselves. They stay open all day and use some processor
        // time for their own window, so only disk and network I/O counts for them.
        static readonly string[] Stores = { "steam", "EpicGamesLauncher", "Battle.net", "GalaxyClient" };

        public static bool Working(string name, double cpuShare, double ioPerSec)
        {
            if (ioPerSec >= IoBytesPerSec) return true;
            return cpuShare >= CpuShare && !Stores.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        // Whether Auto wants Turbo. A game or heavy work always does. Processor load does not while an installation works,
        // because the load is most likely its own; graphics load still does, because installers do not use the GPU.
        public static bool Turbo(bool gameOrHeavy, bool gpuBusy, bool cpuBusy, bool installing)
        {
            return gameOrHeavy || gpuBusy || (cpuBusy && !installing);
        }

        // Settings before version 12: a list nobody edited gets the new default, an edited one stays as it is.
        static readonly string[] DefaultBefore12 =
        {
            "msiexec", "TiWorker", "TrustedInstaller", "MoUsoCoreWorker", "DismHost", "winget", "WindowsPackageManagerServer",
            "setup", "setup*", "*setup", "*-setup*", "*_setup*", "*installer*", "install", "unins*", "vc_redist*", "dotnet-*",
            "*updater*", "SteamService", "EpicInstaller*"
        };

        public static List<string> Upgrade(List<string> saved, List<string> newDefault)
        {
            return saved != null && new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase).SetEquals(DefaultBefore12) ? newDefault : saved;
        }
    }
}
