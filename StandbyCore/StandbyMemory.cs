using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace StandbyCore
{
    // How the PC's memory is used now, in MB.
    public class MemoryNow
    {
        public bool Ok;
        public long TotalMb, StandbyMb, FreeMb, ModifiedMb;
        public long InUseMb { get { return Math.Max(0, TotalMb - StandbyMb - FreeMb - ModifiedMb); } }
    }

    // Reads and cleans Windows' standby list: files and data that are no longer in use, kept in memory in case they are needed
    // again. The calls are those of System Informer's native headers (phnt, ntexapi.h) and Sysinternals RAMMap's 'Empty Standby
    // List'. Cleaning only drops copies: the data is still on the drive, and no program loses memory it uses.
    // When it happens is decided in StandbyCore/StandbyRules.cs.
    public static class StandbyMemory
    {
        const int SystemMemoryListInformation = 80, PurgeStandbyList = 4;
        const int ProfileSingleProcessPrivilege = 13;
        // SYSTEM_MEMORY_LIST_INFORMATION: zeroed, free, modified, modified no-write, bad, standby by priority [8], repurposed [8], modified page file.
        const int ListFields = 22, StandbyAt = 5;

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, [Out] long[] info, int length, out int needed);
        [DllImport("ntdll.dll")]
        static extern int NtSetSystemInformation(int cls, ref int info, int length);
        [DllImport("ntdll.dll")]
        internal static extern int RtlAdjustPrivilege(int privilege, [MarshalAs(UnmanagedType.U1)] bool enable, [MarshalAs(UnmanagedType.U1)] bool thread, [MarshalAs(UnmanagedType.U1)] out bool was);
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended; }
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        static readonly object Gate = new object();
        static readonly StandbyRules Rules = new StandbyRules();
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static bool _readFailed;

        // The last clean-up as a text with {0}, {1} and its values, so that the app can translate it; "" before the first one.
        public static string Last(Func<string, object[], string> format) { lock (Gate) return _last.Length == 0 ? "" : format(_last, _lastValues); }
        static string _last = "";
        static object[] _lastValues = new object[0];

        internal static bool Allow()
        {
            bool was;
            return RtlAdjustPrivilege(ProfileSingleProcessPrivilege, true, false, out was) >= 0;
        }

        // Only reads, so it also works in dry run.
        public static MemoryNow Read()
        {
            var r = new MemoryNow();
            try
            {
                Allow();
                var v = new long[ListFields];
                int needed, status = NtQuerySystemInformation(SystemMemoryListInformation, v, v.Length * 8, out needed);
                var m = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (status < 0 || !GlobalMemoryStatusEx(ref m))
                {
                    if (!_readFailed) { _readFailed = true; StandbyLog.Warn("Standby memory: Windows did not report its memory lists (0x" + status.ToString("X8") + ")"); }
                    return r;
                }
                long page = Environment.SystemPageSize, standby = 0;
                for (int i = 0; i < 8; i++) standby += v[StandbyAt + i];
                r.TotalMb = (long)(m.TotalPhys >> 20);
                r.StandbyMb = standby * page >> 20;
                r.FreeMb = (v[0] + v[1]) * page >> 20;
                r.ModifiedMb = (v[2] + v[3]) * page >> 20;
                r.Ok = true;
            }
            catch (Exception ex) { if (!_readFailed) { _readFailed = true; StandbyLog.Warn("Standby memory: " + ex.Message); } }
            return r;
        }

        // Every few seconds, not on the UI thread. busy is only asked when a rule is on.
        public static void Tick(IStandbySettings s, IStandbyGames games, double idleSeconds, Func<bool> busy, bool dry)
        {
            // Decide also runs while every rule is off, so one that is switched on during a game knows about that game.
            bool any = StandbyRules.AnyOn(s);
            var m = any ? Read() : new MemoryNow();
            var now = new StandbyNow
            {
                At = Clock.Elapsed, Game = games.Running, IdleSeconds = idleSeconds, Busy = any && busy(),
                StandbyMb = m.StandbyMb, FreeMb = m.FreeMb
            };
            Remember(games, s);
            StandbyClean what;
            string why;
            lock (Gate)
            {
                now.Cleaning = _cleaning;
                what = Rules.Decide(s, now);
                why = Rules.Why;
                if (what == StandbyClean.None || !m.Ok) return;
                // Taken together with the decision: no other clean-up can come between and cost the rule its turn.
                _cleaning = true;
            }
            if (what == StandbyClean.ClosedGame)
            {
                var closed = Played.ToList();
                Played.Clear();
                Task.Run(() => Work(why, () => CleanClosedGame(s, games, closed, now.Busy, why, dry)));
                return;
            }
            if (what == StandbyClean.All) { Work(why, () => CleanAll(why, dry)); return; }
            // The search takes seconds: the app does not wait for it.
            if (what == StandbyClean.NotWindows) { Task.Run(() => Work(why, () => CleanNotWindows(games, why, dry))); return; }
            Task.Run(() => Work(why, () =>
            {
                long freed = 0;
                try { freed = CleanNotTheGame(games, why, dry); }
                finally { lock (Gate) Rules.InGameFreed(freed); }
            }));
        }

        // One clean-up works at a time, whoever started it. Only changed inside Gate.
        static bool _cleaning;

        // The caller has set _cleaning.
        static void Work(string why, Action clean)
        {
            try { clean(); }
            catch (Exception ex) { StandbyLog.Warn("Cleaning standby memory (" + why + "): " + ex); }
            finally { lock (Gate) _cleaning = false; }
        }

        // The folders of the games seen since the last clean-up after a game. Only Tick touches it.
        static readonly HashSet<string> Played = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static void Remember(IStandbyGames games, IStandbySettings s)
        {
            if (!s.StandbyClosedGame) Played.Clear();
            else if (games.Running)
                foreach (var p in games.Paths) { string root = StandbyFiles.Root(p, games.Folders); if (root != null) Played.Add(root); }
        }

        // 'Clean now': everything, or while a game runs only what is not the game's. With settings that keep Windows' own
        // files, those stay (StandbyWindows). Takes a moment, so not the UI thread.
        public static void CleanNow(IStandbyGames games, string why, bool dry, IStandbySettings s = null)
        {
            lock (Gate)
            {
                if (_cleaning)
                {
                    StandbyLog.Info("Standby memory (" + why + "): another clean-up is still running");
                    Say("{0}: another clean-up is still running.", DateTime.Now.ToString("HH:mm"));
                    return;
                }
                _cleaning = true;
            }
            Work(why, () =>
            {
                switch (StandbyRules.Asked(games.Running, StandbyWindowsFiles.Kept(s)))
                {
                    case StandbyClean.NotTheGame: CleanNotTheGame(games, why, dry); break;
                    case StandbyClean.NotWindows: CleanNotWindows(games, why, dry); break;
                    default: CleanAll(why, dry); break;
                }
            });
        }

        // In dry run it only logs.
        static void CleanAll(string why, bool dry)
        {
            var before = Read();
            string time = DateTime.Now.ToString("HH:mm");
            if (dry)
            {
                StandbyLog.Info("[DRYRUN] Would clean standby memory (" + why + "): " + before.StandbyMb + " MB standby, " + before.FreeMb + " MB free");
                Say("{0}: dry run is on, so nothing was cleaned.", time);
                return;
            }
            Allow();
            int command = PurgeStandbyList, status;
            try { status = NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int)); }
            catch (Exception ex) { StandbyLog.Warn("Cleaning standby memory: " + ex.Message); Say("{0}: Windows refused to clean standby memory.", time); return; }
            if (status < 0)
            {
                StandbyLog.Warn("Cleaning standby memory (" + why + ") was refused: 0x" + status.ToString("X8"));
                Say("{0}: Windows refused to clean standby memory.", time);
                return;
            }
            var after = Read();
            long freed = Math.Max(0, before.StandbyMb - after.StandbyMb);
            StandbyLog.Info("Standby memory cleaned (" + why + "): " + freed + " MB; standby " + before.StandbyMb + " -> " + after.StandbyMb + " MB, free " + before.FreeMb + " -> " + after.FreeMb + " MB");
            Say("Last cleaned at {0}: {1} freed.", time, MemoryMapRules.Size(freed << 20));
        }

        // ---------- single files: of a closed game, all but Windows' own, or during a game those of other programs ----------

        const uint ReadData = 0x1, Synchronize = 0x100000, ShareAll = 7, OpenExisting = 3, NoBuffering = 0x20000000, NoRecall = 0x00100000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        // Finds the big cached files that are not the game's (StandbyCore/StandbyFiles.cs) and drops them one by one. Works on files
        // only and never opens the game's process. Returns the MB freed.
        static long CleanNotTheGame(IStandbyGames games, string why, bool dry)
        {
            var folders = games.Folders.ToList();
            string time = DateTime.Now.ToString("HH:mm");
            if (!GameKnown(games)) { Unknown(time, why); return 0; }
            var cached = Cached(folders, why, time);
            if (cached == null) return 0;
            // Asked again, because another game may have started during the search.
            if (!GameKnown(games)) { Unknown(time, why); return 0; }
            bool stopped;
            long freed = DropAll(StandbyFiles.Pick(cached, games.Paths, folders), why, time, dry, () => false, out stopped);
            if (!dry) Say("Last cleaned at {0}: {1} freed, the game's files kept.", time, MemoryMapRules.Size(freed << 20));
            return freed;
        }

        // Below this a closed game left nothing worth a word, and a poor result proves nothing.
        const long WorthMb = 256;

        const string KeptByWindows = "{0}: only {1} freed, because Windows did not let go of most files. Its own files were kept.";

        static bool Refused(long held, long freed) { return held >= WorthMb && freed < held / 2; }

        // Everything but Windows' own files. Never the whole list, also when little is freed. A game's files would go too, so it stops
        // when one starts.
        static void CleanNotWindows(IStandbyGames games, string why, bool dry)
        {
            string time = DateTime.Now.ToString("HH:mm");
            var cached = Cached(games.Folders.ToList(), why, time);
            if (cached == null) return;
            var files = StandbyFiles.NotWindows(cached);
            bool stopped;
            long held = files.Sum(f => f.Bytes) >> 20, freed = DropAll(files, why, time, dry, () => games.Running, out stopped);
            if (!dry && !stopped) Say(Refused(held, freed) ? KeptByWindows : "Last cleaned at {0}: {1} freed, Windows' own files kept.", time, MemoryMapRules.Size(freed << 20));
        }

        // Drops the files of the game that was closed. What follows when that did not work is in StandbyRules.AfterClosedGame.
        static void CleanClosedGame(IStandbySettings s, IStandbyGames games, List<string> roots, bool busy, string why, bool dry)
        {
            string time = DateTime.Now.ToString("HH:mm"), name = string.Join(", ", roots.Select(StandbyFiles.NameOf));
            bool kept = StandbyWindowsFiles.Kept(s), known = roots.Count > 0;
            if (!known) StandbyLog.Info("Standby memory (" + why + "): the folder of the closed game is not known");
            var cached = known ? Cached(games.Folders.ToList(), why, time) : null;
            var files = cached == null ? new List<MapFile>() : StandbyFiles.OfGames(cached, roots, kept);
            long held = files.Sum(f => f.Bytes) >> 20, freed = 0;
            if (cached != null)
            {
                bool stopped;
                // The folder can be a wide one that the next game shares.
                freed = DropAll(files, why + ", " + name, time, dry, () => games.Running, out stopped);
                if (stopped) return;
            }
            if (dry) return;
            bool refused = Refused(held, freed);
            var next = StandbyRules.AfterClosedGame(known, cached != null, refused, busy, kept, games.Running);
            if (refused) StandbyLog.Info("Standby memory (" + why + "): Windows kept most of the files" + (next == StandbyClean.All ? ", so everything is cleaned" : ""));
            if (next == StandbyClean.All) CleanAll(why + ", everything", dry);
            else if (next == StandbyClean.NotWindows) CleanNotWindows(games, why + ", all but Windows' files", dry);
            else if (cached == null) return;
            else if (files.Count == 0) Say("{0}: {1} was closed and had left nothing in memory.", time, name);
            else if (refused && kept) Say(KeptByWindows, time, MemoryMapRules.Size(freed << 20));
            else Say("Last cleaned at {0}: {1} freed after {2} was closed.", time, MemoryMapRules.Size(freed << 20), name);
        }

        // The cached files, or null when Windows does not list them.
        static List<MapFile> Cached(List<string> folders, string why, string time)
        {
            var map = MemoryMap.Scan(folders, true).GetAwaiter().GetResult();
            if (map.Error == null && !map.NoNames) return map.Files;
            StandbyLog.Warn("Standby memory (" + why + "): the cached files could not be listed");
            Say("{0}: Windows did not say which files are in memory, so nothing was cleaned.", time);
            return null;
        }

        // Drops the files one by one and returns the MB freed. Asks before every file whether to stop, because a game runs now, and
        // then says so. In dry run it only logs.
        static long DropAll(List<MapFile> files, string why, string time, bool dry, Func<bool> stop, out bool stopped)
        {
            stopped = false;
            string list = files.Count + " files, " + (files.Sum(f => f.Bytes) >> 20) + " MB" + (files.Count == 0 ? "" : ", the biggest: " + string.Join(" | ", files.Take(5).Select(f => f.Path)));
            if (dry)
            {
                StandbyLog.Info("[DRYRUN] Would drop files from standby memory (" + why + "): " + list);
                Say("{0}: dry run is on, so nothing was cleaned.", time);
                return 0;
            }
            var before = Read();
            int refused = 0, done = 0;
            foreach (var f in files)
            {
                if (stop()) { stopped = true; break; }
                if (!Drop(f.Path)) refused++;
                done++;
            }
            var after = Read();
            long freed = files.Count == 0 ? 0 : Math.Max(0, before.StandbyMb - after.StandbyMb);
            StandbyLog.Info("Standby memory cleaned (" + why + "): " + freed + " MB; " + list + (stopped ? "; stopped after " + done + " because a game started" : "") + "; " + refused + " could not be opened; standby " + before.StandbyMb + " -> " + after.StandbyMb + " MB, free " + before.FreeMb + " -> " + after.FreeMb + " MB");
            if (stopped) Say("{0}: stopped because a game started, {1} freed.", time, MemoryMapRules.Size(freed << 20));
            return freed;
        }

        static bool GameKnown(IStandbyGames games) { return games.Paths.Count > 0 && !games.PathMissing; }

        static void Unknown(string time, string why)
        {
            StandbyLog.Info("Standby memory (" + why + "): the folder of the running game is not known, nothing cleaned");
            Say("{0}: the folder of the running game is not known, so nothing was cleaned.", time);
        }

        // Opening a file without buffering makes the file system throw away its cached copy, unless a program has the file open;
        // changes not yet on the drive are written first. Microsoft shows it in its FAT driver ("attempt a flush and purge
        // operation", Windows-driver-samples, filesys/fastfat/create.c); NTFS is expected to do the same. Nothing is read.
        static bool Drop(string path)
        {
            try
            {
                if (new DriveInfo(path.Substring(0, 1)).DriveType != DriveType.Fixed) return false;
                using (var h = CreateFileW("\\\\?\\" + path, ReadData | Synchronize, ShareAll, IntPtr.Zero, OpenExisting, NoBuffering | NoRecall, IntPtr.Zero)) return !h.IsInvalid;
            }
            catch { return false; }
        }

        static void Say(string text, params object[] values) { lock (Gate) { _last = text; _lastValues = values; } }
    }
}
