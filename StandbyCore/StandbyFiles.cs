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
        // Under Program Files: folders with one app per subfolder, or with programs of one maker that have nothing else in common.
        static readonly string[] ManyPrograms = { "WindowsApps", "ModifiableWindowsApps", "Microsoft", "Adobe", "Autodesk" };
        // Places for many things. A program that lies directly in one does not own it.
        static readonly string[] Places = { "Users", "Local", "Roaming", "LocalLow", "Temp", "Packages", "Programs", "Program Files", "Program Files (x86)", "Windows", "steamapps", "common" };
        // Folders people and launchers collect games and programs in, also under Program Files: one level deeper is one of them.
        static readonly string[] Collections = { "Games", "Hry", "Tools", "Apps", "Portable", "PortableApps", "Programy", "Software", "Utilities", "Benchmarks", "Emulators", "Projects", "Projekty", "Epic Games", "Riot Games", "EA Games", "Origin Games", "Ubisoft Games", "Rockstar Games" };
        // Inside a program's folder, not its name: Unreal games lie in Game\Binaries\Win64.
        static readonly string[] Technical = { "Binaries", "Win64", "Win32", "WinGDK", "x64", "x86", "amd64", "arm64", "64bit", "32bit", "bin", "bin64", "bin32", "Release", "Retail", "Shipping", "Debug" };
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

        // The folder that is a demanding program's own, with a backslash at the end. Unlike Root it takes the narrower one, because its
        // files go although nobody said that it is a game: its folder in a known game place or under Program Files, else the one the .exe
        // is in, above technical ones such as bin. When that is a place for many things, only the .exe itself. null: not a full path.
        public static string Own(string exe, IEnumerable<string> gameFolders)
        {
            if (!Full(exe)) return null;
            var p = exe.Split('\\');
            Func<int, string> first = n => string.Join("\\", p.Take(Math.Min(n, p.Length - 1))) + "\\";
            string own = GamePlace(exe, gameFolders);
            if (own == null && ProgramFiles(p[1])) own = first(Any(ManyPrograms, p[2]) || Any(Collections, p[2]) ? 4 : Any(SharedPrograms, p[2]) ? p.Length : 3);
            if (own != null && !ForMany(own)) return own;
            int parts = p.Length - 1;
            while (Any(Technical, p[parts - 1]) && !ForMany(first(parts - 1))) parts--;
            own = first(parts);
            return ForMany(own) ? exe : own;
        }

        static bool ForMany(string folder)
        {
            var p = folder.TrimEnd('\\').Split('\\');
            string name = p[p.Length - 1];
            return p.Length < 2 || (p.Length == 3 && Is(p[1], "Users")) || new[] { Places, Stores, Personal, MediaFolders, SharedPrograms, ManyPrograms, Collections }.Any(l => Any(l, name));
        }

        // Below one of these folders, but not a game that only has its place there: Steam's folder holds a whole library.
        static bool Below(string path, IEnumerable<string> roots, IEnumerable<string> gameFolders)
        {
            var near = roots.Where(r => r != null && path.StartsWith(r, StringComparison.OrdinalIgnoreCase)).ToList();
            if (near.Count == 0) return false;
            string place = GamePlace(path, gameFolders);
            return near.Any(r => place == null || r.Length >= place.Length);
        }

        // Demanding programs that were closed: the files in their own folders, but never Windows' or an anti-cheat's, down to 1 MB.
        public static List<MapFile> OfPrograms(IEnumerable<MapFile> files, ICollection<string> exes, IEnumerable<string> gameFolders)
        {
            var folders = (gameFolders ?? new string[0]).ToList();
            var roots = exes.Select(e => Own(e, folders)).ToList();
            return files.Where(f => f.Bytes >= LeastClosedBytes && Below(f.Path, roots, folders) && !AntiCheat(f.Path) && !WindowsOwn(f.Path)).OrderByDescending(f => f.Bytes).Take(Most).ToList();
        }

        // Leaves out the files of programs that still run: the whole folder Root finds. After something was closed (closed: its
        // folders) that would keep too much, because both can lie side by side. Then it is Own, and of a closed folder they are in the
        // part below it that is theirs.
        public static List<MapFile> Without(IEnumerable<MapFile> files, ICollection<string> exes, IEnumerable<string> gameFolders, ICollection<string> closed = null)
        {
            var folders = (gameFolders ?? new string[0]).ToList();
            var roots = closed == null ? exes.Select(e => Root(e, folders)).ToList()
                : exes.Select(e => Own(e, folders)).Concat(exes.SelectMany(e => closed.Where(c => c != null && e.StartsWith(c, StringComparison.OrdinalIgnoreCase)).Select(c => Part(e, c)))).ToList();
            return files.Where(f => !Below(f.Path, roots, folders)).ToList();
        }

        // D:\Stuff\B\ for D:\Stuff\B\sub\b.exe in D:\Stuff\, and deeper when that is a place for many things. null: no folder of its own there.
        static string Part(string exe, string root)
        {
            for (int cut = exe.IndexOf('\\', root.Length); cut > 0; cut = exe.IndexOf('\\', cut + 1))
                if (!ForMany(exe.Substring(0, cut + 1))) return exe.Substring(0, cut + 1);
            return null;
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

        // The folder of one game in one of the user's game folders or in a store's, or null.
        static string GamePlace(string path, IEnumerable<string> gameFolders)
        {
            string own = InGameFolders(path, gameFolders);
            if (own != null) return own;
            var p = path.Split('\\');
            int store = Store(p);
            return store > 0 ? string.Join("\\", p.Take(store + 1)) + "\\" : null;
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
