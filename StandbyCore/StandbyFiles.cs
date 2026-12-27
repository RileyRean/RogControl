using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StandbyCore
{
    // Which cached files are a closed game's, which are Windows' own, and which may be dropped while a game runs: big ones that belong to something else. What the game could want
    // stays: its own folder, Windows, drivers, the data and settings of programs (games keep saves, shaders and mods there) and
    // Steam's workshop and shader folders. A wrong guess costs one more read from the drive, nothing else. Pure, so StandbyCore/Tests/StandbyFilesTests.cs can run it.
    public static class StandbyFiles
    {
        // Smaller files are not worth opening one by one.
        public const long LeastBytes = 4 * 1024 * 1024;
        public const int Most = 3000;

        // Folders with one game per subfolder.
        static readonly string[] Stores = { "XboxGames", "Epic Games", "GOG Games" };
        // Saves, settings and mods, wherever the user moved them.
        static readonly string[] Personal = { "Documents", "My Documents", "My Games", "Saved Games", "AppData", "ProgramData", "OneDrive" };
        static readonly string[] MediaFolders = { "Downloads", "Videos", "Music", "Pictures", "Desktop" };
        // Shared parts, drivers and Store apps, whose folders do not say which one is the game.
        static readonly string[] SharedPrograms = { "Common Files", "WindowsApps", "ModifiableWindowsApps", "NVIDIA Corporation", "NVIDIA", "AMD", "Intel" };
        // Parts of the folder and file names of anti-cheat programs, without spaces, - and _. Too many matches only keep more.
        static readonly string[] AntiCheats = { "anticheat", "battleye", "beservice", "beclient", "bedaisy", "punkbuster", "gameguard", "nprotect", "xigncode", "riotvanguard", "faceit", "equ8", "blackcipher", "hoyokprotect", "mhyprot" };
        // In the top folder of a drive.
        static readonly string[] WindowsFolders = { "Windows", "Windows.old", "System Volume Information", "Recovery" };
        // How the names of Windows' and Microsoft's Store apps start.
        static readonly string[] WindowsPackages = { "Microsoft.", "MicrosoftWindows.", "windows." };
        static readonly string[] Code = { ".exe", ".dll", ".sys" };

        // The folder of a game, with a backslash at the end. For a place it does not know it takes the wider folder, which keeps
        // more. null: not a full path.
        public static string Root(string exe, IEnumerable<string> gameFolders)
        {
            if (!Full(exe)) return null;
            string own = InGameFolders(exe, gameFolders);
            if (own != null) return own;
            var p = exe.Split('\\');
            int parts = 2;
            int store = Store(p);
            if (store > 0) parts = store + 1;
            else if (ProgramFiles(p[1])) parts = 3;
            else if (Is(p[1], "Users")) parts = 4;
            // The last part is the program itself.
            return string.Join("\\", p.Take(Math.Min(parts, p.Length - 1))) + "\\";
        }

        // The files to drop, the biggest first. Nothing at all when the folder of any running game is not known.
        public static List<MapFile> Pick(IEnumerable<MapFile> files, ICollection<string> games, IEnumerable<string> gameFolders)
        {
            var folders = (gameFolders ?? new string[0]).ToList();
            var roots = (games ?? new string[0]).Select(g => Root(g, folders)).ToList();
            if (roots.Count == 0 || roots.Contains(null)) return new List<MapFile>();
            return files.Where(f => f.Bytes >= LeastBytes && MayGo(f.Path, roots, folders)).OrderByDescending(f => f.Bytes).Take(Most).ToList();
        }

        // A game that was closed: every file below its folder except its anti-cheat's, down to 1 MB. roots come from Root and can be
        // wide (all Store apps, all of a user's AppData), so keepWindows leaves Windows' own files out.
        public const long LeastClosedBytes = 1024 * 1024;
        public static List<MapFile> OfGames(IEnumerable<MapFile> files, ICollection<string> roots, bool keepWindows = false)
        {
            // A program of Windows that the user listed as a game does not take Windows along.
            var own = roots.Where(r => !Is(NameOf(r), "Windows")).ToList();
            return files.Where(f => f.Bytes >= LeastClosedBytes && own.Any(r => f.Path.StartsWith(r, StringComparison.OrdinalIgnoreCase)) && !AntiCheat(f.Path) && !(keepWindows && WindowsOwn(f.Path))).OrderByDescending(f => f.Bytes).Take(Most).ToList();
        }

        // Everything but Windows' own files, down to 1 MB. Program code stays too: opening the file does not drop it.
        public static List<MapFile> NotWindows(IEnumerable<MapFile> files)
        {
            return files.Where(f => f.Bytes >= LeastClosedBytes && Full(f.Path) && !WindowsOwn(f.Path) && !AntiCheat(f.Path) && !Any(Code, Path.GetExtension(f.Path))).OrderByDescending(f => f.Bytes).Take(Most).ToList();
        }

        // A file of Windows itself. A path that is not a full one counts as one, so it stays.
        public static bool WindowsOwn(string path)
        {
            if (!Full(path)) return true;
            var p = path.Split('\\');
            // In the top folder of a drive: the page file, for one. $ folders are the file system's and the recycle bin.
            if (p.Length < 3 || p[1].StartsWith("$", StringComparison.Ordinal) || Any(WindowsFolders, p[1])) return true;
            // From here on only folders count, never the file itself.
            if (Is(p[1], "ProgramData")) return p.Length > 3 && Is(p[2], "Microsoft");
            if (ProgramFiles(p[1]))
            {
                // Store apps: only Microsoft's, because games are there too.
                if (Is(p[2], "WindowsApps")) return p.Length > 4 && WindowsPackages.Any(x => Starts(p[3], x));
                return p.Length > 3 && Starts(p[2], "Windows");
            }
            if (!Is(p[1], "Users")) return false;
            if (p.Length == 4) return Starts(p[3], "ntuser");
            if (p.Length < 8 || !Is(p[3], "AppData") || !Is(p[4], "Local")) return false;
            return Is(p[5], "Packages") ? WindowsPackages.Any(x => Starts(p[6], x)) : Is(p[5], "Microsoft") && Is(p[6], "Windows");
        }

        // "ELDEN RING" for D:\SteamLibrary\steamapps\common\ELDEN RING\
        public static string NameOf(string root) { string r = root.TrimEnd('\\'); return r.Substring(r.LastIndexOf('\\') + 1); }

        // Files of anti-cheat programs are never touched one by one, wherever they are, also inside other games' folders: the game
        // that runs may use the same one, and an anti-cheat may watch who opens its files.
        public static bool AntiCheat(string path)
        {
            string plain = path.Replace(" ", "").Replace("-", "").Replace("_", "");
            return AntiCheats.Any(a => plain.Contains(a, StringComparison.OrdinalIgnoreCase)) || path.Contains(@"\EA\AC\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool MayGo(string path, ICollection<string> roots, IEnumerable<string> gameFolders)
        {
            if (!Full(path) || roots.Any(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase))) return false;
            if (AntiCheat(path) || WindowsOwn(path)) return false;
            var p = path.Split('\\');
            // The same game can have a folder in a second library.
            var names = roots.Select(NameOf).ToList();
            if (p.Skip(1).Take(p.Length - 2).Any(x => Any(names, x) || Any(Personal, x))) return false;
            // Program code in use is not dropped this way, and code of closed programs is small.
            if (Any(Code, Path.GetExtension(p[p.Length - 1]))) return false;

            if (InGameFolders(path, gameFolders) != null) return true;
            if (p.Any(x => Is(x, "steamapps"))) { int i = Store(p); return i > 0 && i < p.Length - 1 && !Is(p[i], "Steamworks Shared"); }
            if (ProgramFiles(p[1])) return p.Length > 3 && !Any(SharedPrograms, p[2]);
            if (Is(p[1], "Users")) return p.Length > 4 && Any(MediaFolders, p[3]);
            return !Any(SharedPrograms, p[1]);
        }

        // Where in the path the name of a store's game is, or 0.
        static int Store(string[] p)
        {
            for (int i = 1; i < p.Length - 2; i++)
            {
                if (Is(p[i], "steamapps")) return Is(p[i + 1], "common") && i + 2 < p.Length - 1 ? i + 2 : 0;
                if (Any(Stores, p[i])) return i + 1;
            }
            return 0;
        }

        // The game's subfolder of one of the user's own game folders, or null.
        static string InGameFolders(string path, IEnumerable<string> gameFolders)
        {
            foreach (var g in gameFolders ?? new string[0])
            {
                string root = (g ?? "").Trim().TrimEnd('\\') + "\\";
                if (root.Length < 4 || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                int cut = path.IndexOf('\\', root.Length);
                return cut > 0 ? path.Substring(0, cut + 1) : root;
            }
            return null;
        }

        static bool Full(string path) { return path != null && path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'; }
        static bool ProgramFiles(string name) { return Is(name, "Program Files") || Is(name, "Program Files (x86)"); }
        static bool Any(IEnumerable<string> list, string name) { return list.Any(x => Is(x, name)); }
        static bool Starts(string name, string with) { return name.StartsWith(with, StringComparison.OrdinalIgnoreCase); }
        static bool Is(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}
