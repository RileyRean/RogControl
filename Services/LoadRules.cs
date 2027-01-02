using System;
using System.Collections.Generic;
using System.Linq;
using StandbyCore;

namespace RogControl.Services
{
    // What a program's own load says: nothing, hard work on the processor, or (also) on the GPU.
    public enum LoadKind { None, Cpu, Gpu }

    // Recognises programs by what they use when no list knows them (GameDetector). StandbyCore/BusyPrograms.cs reads the numbers
    // about every 10 seconds without opening a process. The idea of three steps (name, folder, load) and the lists come from
    // MetricLens; what is different here, because a wrong game changes the power mode and the refresh rate: a game also has to be
    // the window in front, and one that hardly draws needs more than processor load. Pure, so Tests/LoadRulesTests.cs covers it.
    public sealed class LoadRules
    {
        // Percent of a GPU engine from which on a program draws, and from which on processor load can be a game's: programs with
        // a window draw a little all the time.
        public const double Draws = 0.5, GameDraws = 5;
        // The load has to be there for three quarters of the window, so neither a start nor one short peak counts.
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
        static readonly TimeSpan Measured = TimeSpan.FromSeconds(50), Gap = TimeSpan.FromSeconds(120);
        const double Share = 0.75, FrontShare = 0.5;
        // Heavy work counts this long after its last load, so a pause between two files does not end it.
        public static readonly TimeSpan WorkHold = TimeSpan.FromSeconds(60);
        // A remembered program counts after this many readings in a row at the limit (about 20 seconds): one alone can be its start.
        const int SoonReadings = 2;
        // A program from a game folder that has not drawn anything for this long since it was first seen is a service or a server.
        public static readonly TimeSpan Silent = TimeSpan.FromMinutes(2);

        sealed class Slice { public TimeSpan At; public double Seconds; public bool Game, Cpu, Gpu, Front; }
        sealed class Program
        {
            public readonly List<Slice> Slices = new List<Slice>();
            public bool Drew, Game;
            public double Undrawn;
            // Kind: after a minute of load. Soon: after two readings, for a program that is known to work hard.
            public LoadKind Kind, Soon;
            public TimeSpan Worked, SoonAt;
        }
        readonly Dictionary<string, Program> _programs = new Dictionary<string, Program>(StringComparer.OrdinalIgnoreCase);
        TimeSpan _at;

        public void Clear() { _programs.Clear(); }

        // One reading of all programs; the processes of one program count together. front: the program of the window in front.
        public void Add(BusyReading r, string front, double gpuLimit, double cpuLimit)
        {
            _at = r.At;
            var now = r.Uses.Where(u => u.Path != null).GroupBy(u => u.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var running = new HashSet<string>(now.Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _programs.Keys.Where(p => !running.Contains(p)).ToList()) _programs.Remove(gone);
            // The PC slept, or nobody read for a while.
            bool fresh = r.Span <= TimeSpan.Zero || r.Span > Gap;
            foreach (var g in now)
            {
                Program p;
                if (!_programs.TryGetValue(g.Key, out p)) _programs[g.Key] = p = new Program();
                if (fresh) { p.Slices.Clear(); p.Game = false; p.Kind = p.Soon = LoadKind.None; continue; }
                double cpu = g.Sum(u => u.Cpu), gpu = g.Sum(u => u.Gpu), draw = g.Sum(u => u.Draw), seconds = r.Span.TotalSeconds;
                if (draw >= Draws) p.Drew = true;
                else if (r.GpuKnown) p.Undrawn += seconds;
                bool cpuHard = cpu >= cpuLimit;
                p.Slices.RemoveAll(s => r.At - s.At >= Window);
                p.Slices.Add(new Slice
                {
                    At = r.At, Seconds = seconds, Cpu = cpuHard, Gpu = gpu >= gpuLimit,
                    Game = draw >= gpuLimit || (cpuHard && draw >= GameDraws),
                    Front = string.Equals(g.Key, front, StringComparison.OrdinalIgnoreCase)
                });
                double all = p.Slices.Sum(s => s.Seconds);
                bool enough = all >= Measured.TotalSeconds;
                p.Game = enough && Part(p, all, s => s.Game) >= Share && Part(p, all, s => s.Front) >= FrontShare;
                var kind = !enough ? LoadKind.None : Part(p, all, s => s.Gpu) >= Share ? LoadKind.Gpu : Part(p, all, s => s.Cpu) >= Share ? LoadKind.Cpu : LoadKind.None;
                if (kind != LoadKind.None) { p.Kind = kind; p.Worked = r.At; }
                else if (r.At - p.Worked > WorkHold) p.Kind = LoadKind.None;
                var last = p.Slices.Skip(p.Slices.Count - SoonReadings).ToList();
                var soon = last.Count < SoonReadings ? LoadKind.None : last.All(s => s.Gpu) ? LoadKind.Gpu : last.All(s => s.Cpu) ? LoadKind.Cpu : LoadKind.None;
                if (soon != LoadKind.None) { p.Soon = soon; p.SoonAt = r.At; }
                else if (r.At - p.SoonAt > WorkHold) p.Soon = LoadKind.None;
            }
        }

        static double Part(Program p, double all, Func<Slice, bool> which) { return p.Slices.Where(which).Sum(s => s.Seconds) / all; }

        Program Of(string path) { Program p; return path != null && _programs.TryGetValue(path, out p) ? p : null; }

        // It plays like a game now.
        public bool Game(string path) { var p = Of(path); return p != null && p.Game; }
        // It works hard now or did a moment ago. known: it did before (FoundGames), so it does not need the whole minute.
        public LoadKind Work(string path, bool known = false) { var p = Of(path); return p == null ? LoadKind.None : p.Kind != LoadKind.None || !known ? p.Kind : p.Soon; }
        // Seen long enough and never drew. One that drew once stays a game while it is minimised, or the screen would blink at Alt+Tab.
        public bool NeverDrew(string path) { var p = Of(path); return p != null && !p.Drew && p.Undrawn >= Silent.TotalSeconds; }

        // Whether hard work means Turbo: processor load not during an installation, and neither kind when the owner switched Turbo
        // from that load off.
        public static bool Counts(LoadKind kind, bool installing, bool cpuTurbo, bool gpuTurbo)
        {
            return kind == LoadKind.Gpu ? gpuTurbo : kind == LoadKind.Cpu && cpuTurbo && !installing;
        }

        // Whether noticed heavy work is worth remembering: a program in a folder for temporary files is mostly an installer or gone tomorrow.
        public static bool Lasts(string path)
        {
            return !path.Split('\\').SkipLast(1).Any(f => string.Equals(f, "Temp", StringComparison.OrdinalIgnoreCase) || string.Equals(f, "Tmp", StringComparison.OrdinalIgnoreCase));
        }

        // ---------- places and names ----------

        const string Epic = @"\Epic Games\";
        // Folders of stores that lie on any drive.
        static readonly string[] Stores =
        {
            @"\steamapps\common\", Epic, @"\GOG Galaxy\Games\", @"\GOG Games\", @"\XboxGames\", @"\Riot Games\",
            @"\Ubisoft Game Launcher\games\", @"\Ubisoft Games\", @"\EA Games\", @"\Origin Games\", @"\Rockstar Games\", @"\Battlestate Games\"
        };
        // Games that are installed straight into Program Files (Battle.net), and Tarkov in a folder of the user's choice.
        static readonly string[] Games =
        {
            "Escape from Tarkov", "Diablo II Resurrected", "Diablo III", "Diablo IV", "Overwatch", "World of Warcraft", "Hearthstone",
            "StarCraft", "StarCraft II", "Heroes of the Storm", "Warcraft III", "Call of Duty"
        };

        public static bool InGameFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return Stores.Any(s => path.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0 && !Engine(path, s))
                || path.Split('\\').SkipLast(1).Any(f => Games.Contains(f, StringComparer.OrdinalIgnoreCase));
        }

        // Epic also puts the Unreal Engine next to its games (Epic Games\UE_5.4): its editor is work, not a game.
        static bool Engine(string path, string store)
        {
            return store == Epic && path.IndexOf(Epic + "UE_", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Launchers, crash reporters, anti-cheats and tools that lie in game folders too. Not '*crash*' or '*report*': games are called so.
        static readonly string[] Launchers =
        {
            "*launcher", "*launcher32", "*launcher64", "*crashhandler*", "*crashreport*", "*crashpad*", "*crashsender*", "*bugreport*", "*errorreport*",
            "*setup", "*installer", "*redist*", "dxsetup", "*updater", "EasyAntiCheat*", "start_protected_game", "BEService*", "*anticheat*", "vgc", "vgtray",
            "steam", "steamwebhelper", "EpicWebHelper", "*WebHelper", "CefSharp*", "QtWebEngineProcess", "GalaxyClient*", "GalaxyCommunication*",
            "GalaxyPeer*", "Battle.net*", "BlizzardBrowser*", "Agent", "Riot Client*", "RiotClient*", "LeagueClient*", "EADesktop*", "EABackground*",
            "EAConnect*", "EACefSubProcess*", "EALocalHost*", "Link2EA*", "Origin", "OriginWebHelper*", "upc", "Uplay*", "UbisoftConnect*",
            "UbisoftExtension*", "UbisoftGameLauncher*", "SocialClub*", "RockstarService*", "RockstarErrorHandler*", "RockstarSteamHelper*", "EOSOverlay*",
            "EpicOnlineServices*", "GameBar*", "XboxPcApp*", "gamingservices*",
            "wallpaper32", "wallpaper64", "webwallpaper*", "wallpaperservice*", "ui32", "vrserver", "vrmonitor", "vrcompositor", "vrdashboard",
            "vrwebhelper", "steamtours", "LosslessScaling", "Soundpad", "Rainmeter"
        };

        // Never a game and never heavy work by their load: watching, talking, streaming, unpacking, measuring.
        static readonly string[] Neither =
        {
            "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera", "vivaldi", "arc", "librewolf", "waterfox", "thorium", "zen",
            "discord*", "spotify", "vlc", "mpv*", "mpc-hc*", "mpc-be*", "PotPlayer*", "plex*", "Streamlabs*", "MedalEncoder", "Medal", "parsecd",
            "sunshine", "moonlight", "TeamViewer*", "AnyDesk", "NVIDIA*", "nvcontainer", "RadeonSoftware", "ShareX", "Zoom", "ms-teams", "Teams",
            "slack", "Telegram", "WhatsApp*", "Signal", "Webex*", "CiscoCollab*", "Skype", "7z*", "WinRAR", "MsMpEng", "Wireshark", "HWiNFO*",
            "GPU-Z*", "cpuz*", "MSIAfterburner", "RTSS*", "MetricLens*", "RogControl*", "Memzerro*"
        };

        // Work, never a game: video, pictures, 3D, developer tools, virtual machines and AI, and what programs of any kind run with.
        static readonly string[] NotGames =
        {
            "obs64", "obs32", "HandBrake*", "ffmpeg", "StaxRip", "Resolve", "fuscript", "Adobe*", "AfterFX", "Photoshop", "Illustrator", "Lightroom*",
            "Media Encoder", "Topaz*", "blender*", "3dsmax", "maya", "Cinema 4D", "Houdini*", "KeyShot*", "acad", "Revit", "SLDWORKS", "Fusion360",
            "FreeCAD", "PrusaSlicer", "prusa-slicer", "OrcaSlicer", "orca-slicer", "bambu-studio", "Cura", "UltiMaker-Cura",
            "devenv", "Code", "Cursor", "rider64", "idea64", "pycharm64", "studio64", "UnrealEditor*", "UE4Editor*", "Unity", "Unity Hub", "godot*",
            "msbuild", "cl", "clang*", "rustc", "gcc", "link", "vmware*", "VirtualBox*", "ollama*", "LM Studio", "claude",
            "java", "python*", "node", "dotnet"
        };

        static bool Any(string[] patterns, string name) { return patterns.Any(p => ProcessPattern.Matches(p, name)); }

        public static bool Launcher(string name) { return Any(Launchers, name); }
        // By load only; a program the user listed or one in a game folder is not asked.
        public static bool MayBeGame(string name, string path) { return MayBeWork(name, path) && !Any(NotGames, name); }
        // Also nothing of Windows itself, and no anti-cheat.
        public static bool MayBeWork(string name, string path) { return !Launcher(name) && !Any(Neither, name) && !BusyRules.Never(path, null); }
    }
}
