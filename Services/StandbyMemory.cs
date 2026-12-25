using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RogControl.Services
{
    // How the PC's memory is used now, in MB.
    public class MemoryNow
    {
        public bool Ok;
        public long TotalMb, StandbyMb, FreeMb, ModifiedMb, LowMb;
        public long InUseMb { get { return Math.Max(0, TotalMb - StandbyMb - FreeMb - ModifiedMb); } }
    }

    // Reads and cleans Windows' standby list: files and data that are no longer in use, kept in memory in case they are needed
    // again. The calls are those of System Informer's native headers (phnt, ntexapi.h) and Sysinternals RAMMap's 'Empty Standby
    // List'. Cleaning only drops copies: the data is still on the drive, and no program loses memory it uses.
    // When it happens is decided in Services/StandbyRules.cs.
    public static class StandbyMemory
    {
        const int SystemMemoryListInformation = 80, PurgeStandbyList = 4, PurgeLowPriorityStandbyList = 5;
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

        // The last clean-up, in the window's language; "" before the first one.
        public static string Last { get { lock (Gate) return _last.Length == 0 ? "" : Loc.F(_last, _lastValues); } }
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
                    if (!_readFailed) { _readFailed = true; Log.Warn("Standby memory: Windows did not report its memory lists (0x" + status.ToString("X8") + ")"); }
                    return r;
                }
                long page = Environment.SystemPageSize, standby = 0;
                for (int i = 0; i < 8; i++) standby += v[StandbyAt + i];
                r.TotalMb = (long)(m.TotalPhys >> 20);
                r.StandbyMb = standby * page >> 20;
                r.LowMb = v[StandbyAt] * page >> 20;
                r.FreeMb = (v[0] + v[1]) * page >> 20;
                r.ModifiedMb = (v[2] + v[3]) * page >> 20;
                r.Ok = true;
            }
            catch (Exception ex) { if (!_readFailed) { _readFailed = true; Log.Warn("Standby memory: " + ex.Message); } }
            return r;
        }

        // Engine tick (pool thread).
        public static void Tick(Engine e, bool dry)
        {
            var s = e.Settings;
            // Decide also runs while every rule is off, so one that is switched on during a game knows about that game.
            var m = StandbyRules.AnyOn(s) ? Read() : new MemoryNow();
            double gpu = double.IsNaN(e.Power.GpuAverage) ? e.GpuUtil : e.Power.GpuAverage;
            var now = new StandbyNow
            {
                At = Clock.Elapsed, Game = e.Game != null, IdleSeconds = KeyboardTimeout.IdleSeconds(),
                Busy = e.Heavy != null || e.Installing != null || CoreTuner.Active || gpu >= StandbyRules.BusyGpuPercent || DisplayService.FullScreenBusy() != null,
                StandbyMb = m.StandbyMb, FreeMb = m.FreeMb, LowMb = m.LowMb
            };
            StandbyClean what;
            string why;
            lock (Gate) { what = Rules.Decide(s, now); why = Rules.Why; }
            if (what == StandbyClean.None || !m.Ok) return;
            Clean(what, why, dry);
        }

        // Cleans now. In dry run it only logs. Any thread; a big list takes a moment, so not the UI thread.
        public static void Clean(StandbyClean what, string why, bool dry)
        {
            if (what == StandbyClean.None) return;
            var before = Read();
            string time = DateTime.Now.ToString("HH:mm");
            if (dry)
            {
                Log.Info("[DRYRUN] Would clean standby memory (" + why + "): " + before.StandbyMb + " MB standby, " + before.FreeMb + " MB free");
                Say("{0}: dry run is on, so nothing was cleaned.", time);
                return;
            }
            Allow();
            int command = what == StandbyClean.All ? PurgeStandbyList : PurgeLowPriorityStandbyList;
            int status;
            try { status = NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int)); }
            catch (Exception ex) { Log.Warn("Cleaning standby memory: " + ex.Message); Say("{0}: Windows refused to clean standby memory.", time); return; }
            if (status < 0)
            {
                Log.Warn("Cleaning standby memory (" + why + ") was refused: 0x" + status.ToString("X8"));
                Say("{0}: Windows refused to clean standby memory.", time);
                return;
            }
            var after = Read();
            long freed = Math.Max(0, before.StandbyMb - after.StandbyMb);
            Log.Info("Standby memory cleaned (" + why + "): " + freed + " MB; standby " + before.StandbyMb + " -> " + after.StandbyMb + " MB, free " + before.FreeMb + " -> " + after.FreeMb + " MB");
            Say("Last cleaned at {0}: {1} freed.", time, MemoryMapRules.Size(freed << 20));
        }

        static void Say(string text, params object[] values) { lock (Gate) { _last = text; _lastValues = values; } }
    }
}
