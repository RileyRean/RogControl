using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace StandbyCore
{
    // Notices demanding programs by what they use, whatever they are called (StandbyCore/BusyRules.cs decides). Reads about every 10
    // seconds in the background, only while a rule needs it, and never opens a process: the processor time comes from Windows' process
    // list, the GPU use from the counters behind the Task Manager (documented, pdh.h), the path from the process id. The two native
    // calls are from System Informer's headers (phnt, ntexapi.h). Any step may fail on a new Windows version; it is then logged once.
    public static class BusyPrograms
    {
        const int SystemProcessInformation = 5, SystemProcessIdInformation = 88;
        const int LengthMismatch = unchecked((int)0xC0000004);
        const uint FormatDouble = 0x200, NoCap100 = 0x8000, MoreData = 0x800007D2;
        const int MostListBytes = 64 * 1024 * 1024, PathBytes = 65534;
        // A little under 10 seconds, because the app's ticks are not exact.
        static readonly TimeSpan Every = TimeSpan.FromSeconds(9.5), DrivesEvery = TimeSpan.FromMinutes(1), GpuAgain = TimeSpan.FromMinutes(5);

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_PROCESS_ID_INFORMATION { public IntPtr ProcessId; public ushort Length, MaximumLength; public IntPtr Buffer; }
        // PDH_FMT_COUNTERVALUE_ITEM_W with a double
        [StructLayout(LayoutKind.Sequential)]
        struct CounterItem { public IntPtr Name; public uint Status; public double Value; }

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, [Out] byte[] info, int length, out int needed);
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, ref SYSTEM_PROCESS_ID_INFORMATION info, int length, IntPtr needed);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")]
        static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr query);

        static readonly object Gate = new object();
        static readonly Stopwatch Clock = Stopwatch.StartNew();
        // Only used inside Gate. _at: the last reading. Time is counted from there, because the clock also runs while the PC sleeps and
        // only the next reading notices that.
        static readonly BusyRules Rules = new BusyRules();
        static TimeSpan _at;
        static readonly HashSet<string> Logged = new HashSet<string>();
        static int _working;

        // ---------- what the cleaner and the app ask ----------

        // The app needs the readings for itself too, also while no rule of the cleaner does.
        public static volatile bool AlsoNeeded;
        static volatile BusyReading _latest;
        // The last reading, or null while there is none.
        public static BusyReading Latest { get { return _latest; } }

        static List<string> Ask(Func<BusyRules, TimeSpan, IEnumerable<BusyProgram>> what) { lock (Gate) return what(Rules, _at).Select(p => p.Path).ToList(); }

        // Under load now or in the last minutes.
        internal static List<string> Hot() { return Ask((r, at) => r.Hot(at)); }
        internal static bool HotByGpu() { return Ask((r, at) => r.Hot(at).Where(p => p.ByGpu)).Count > 0; }
        // Every demanding one that still runs, however long ago it worked hard.
        internal static List<string> Running() { return Ask((r, at) => r.Running()); }
        internal static List<string> Closed(int minutes) { return Ask((r, at) => r.Closed(at, TimeSpan.FromMinutes(minutes))); }
        internal static void Again(ICollection<string> exes, int minutes) { lock (Gate) Rules.Again(p => exes.Contains(p.Path, StringComparer.OrdinalIgnoreCase), _at, TimeSpan.FromMinutes(minutes)); }
        internal static void Forget(Func<string, bool> which) { lock (Gate) Rules.Forget(p => which(p.Path)); }

        static List<string> Names(IEnumerable<string> paths) { return paths.Select(BusyRules.NameOf).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(); }
        // For the app to show.
        public static List<string> HotNames() { return Names(Hot()); }
        // minutes: closed at least this long.
        public static List<string> ClosedNames(int minutes = 0) { return Names(Closed(minutes)); }

        // ---------- reading ----------

        // Only the task that set _working touches these.
        class Seen { public long Created, CpuTime; public string Path; }
        static Dictionary<int, Seen> _seen = new Dictionary<int, Seen>();
        static TimeSpan? _lastRead;
        static TimeSpan _drivesRead;
        static byte[] _list = new byte[512 * 1024];
        static Func<string, uint, string> _drives;
        static IntPtr _query, _counter;
        static TimeSpan? _gpuFailed;

        // Every few seconds; returns at once. The first reading of the counters can take a second.
        internal static void Tick(bool needed, IStandbyGames games)
        {
            needed |= AlsoNeeded;
            if (Interlocked.CompareExchange(ref _working, 1, 0) != 0) return;
            if (needed ? _lastRead.HasValue && Clock.Elapsed - _lastRead.Value < Every : _lastRead == null) { Volatile.Write(ref _working, 0); return; }
            Task.Run(() =>
            {
                try { if (needed) Read(games); else Stop(); }
                catch (Exception ex) { Problem("read", ex.Message); }
                finally { Volatile.Write(ref _working, 0); }
            });
        }

        static void Problem(string step, string text) { if (Logged.Add(step)) StandbyLog.Warn("Demanding programs (" + step + "): " + text); }

        static void Stop()
        {
            CloseGpu();
            _gpuFailed = null;
            _seen = new Dictionary<int, Seen>();
            _drives = null;
            _lastRead = null;
            _latest = null;
            lock (Gate) Rules.Clear();
        }

        static void CloseGpu()
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            _query = _counter = IntPtr.Zero;
        }

        static void Read(IStandbyGames games)
        {
            var at = Clock.Elapsed;
            var span = _lastRead.HasValue ? at - _lastRead.Value : TimeSpan.Zero;
            _lastRead = at;
            var processes = List();
            // Without the list nobody knows what runs or has closed.
            if (processes == null) { _seen.Clear(); _latest = null; lock (Gate) Rules.Clear(); return; }
            Dictionary<int, double> gpu, draw = new Dictionary<int, double>();
            try { gpu = Gpu(at, draw); }
            catch (Exception ex) { CloseGpu(); _gpuFailed = at; gpu = new Dictionary<int, double>(); Problem("GPU", ex.Message); }
            var seen = new Dictionary<int, Seen>();
            var uses = new List<BusyUse>();
            IntPtr text = Marshal.AllocHGlobal(PathBytes);
            try
            {
                foreach (var p in processes)
                {
                    Seen old;
                    // The same id can belong to a new program: the time it started tells.
                    bool same = _seen.TryGetValue(p.Pid, out old) && old.Created == p.Created;
                    string path = same && old.Path != null ? old.Path : PathOf(p.Pid, text, at);
                    seen[p.Pid] = new Seen { Created = p.Created, CpuTime = p.CpuTime, Path = path };
                    double g = 0, d = 0;
                    if (same) { gpu.TryGetValue(p.Pid, out g); draw.TryGetValue(p.Pid, out d); }
                    uses.Add(new BusyUse { Path = path, Pid = p.Pid, Gpu = g, Draw = d, Cpu = same && span > TimeSpan.Zero ? 100.0 * (p.CpuTime - old.CpuTime) / span.Ticks / Environment.ProcessorCount : 0 });
                }
            }
            finally { Marshal.FreeHGlobal(text); }
            _seen = seen;
            lock (Gate) { _at = at; Rules.Add(at, span, uses, p => BusyRules.Never(p, AppContext.BaseDirectory) || games.Ignored(p)); }
            _latest = new BusyReading { At = at, Span = span, GpuKnown = gpu.Count > 0, Uses = uses };
        }

        // null: Windows did not answer.
        static List<BusyProcess> List()
        {
            if (!Environment.Is64BitProcess) { Problem("processes", "only on 64-bit Windows"); return null; }
            int status = 0;
            for (int i = 0; i < 5; i++)
            {
                int needed;
                status = NtQuerySystemInformation(SystemProcessInformation, _list, _list.Length, out needed);
                if (status >= 0) return BusyRules.Processes(_list, Math.Min(needed, _list.Length));
                if (status != LengthMismatch || needed > MostListBytes) break;
                // The list may grow until the next call.
                _list = new byte[Math.Max(needed, _list.Length) + 128 * 1024];
            }
            Problem("processes", "0x" + status.ToString("X8"));
            return null;
        }

        // Asks by the id alone, so no process is opened. null when Windows does not say, or it is not on a drive with a letter.
        static string PathOf(int pid, IntPtr text, TimeSpan at)
        {
            var info = new SYSTEM_PROCESS_ID_INFORMATION { ProcessId = (IntPtr)pid, MaximumLength = PathBytes, Buffer = text };
            if (NtQuerySystemInformation(SystemProcessIdInformation, ref info, Marshal.SizeOf<SYSTEM_PROCESS_ID_INFORMATION>(), IntPtr.Zero) < 0 || info.Length == 0) return null;
            string path = Marshal.PtrToStringUni(text, info.Length / 2);
            string found = _drives == null ? null : BusyRules.DrivePath(path, v => _drives(v, 0));
            if (found != null || (_drives != null && at - _drivesRead < DrivesEvery)) return found;
            // A drive may have been added.
            _drives = MemoryMap.Drives(false);
            _drivesRead = at;
            return BusyRules.DrivePath(path, v => _drives(v, 0));
        }

        // Percent of the busiest engine per process since the last call. draw: of the busiest one that draws.
        static Dictionary<int, double> Gpu(TimeSpan at, Dictionary<int, double> draw)
        {
            var found = new Dictionary<int, double>();
            if (_gpuFailed.HasValue && at - _gpuFailed.Value < GpuAgain) return found;
            _gpuFailed = null;
            uint status;
            bool first = _query == IntPtr.Zero;
            if (first)
            {
                status = PdhOpenQueryW(null, IntPtr.Zero, out _query);
                if (status == 0) status = PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _counter);
                if (status != 0)
                {
                    // Then only the processor counts, until the next try.
                    CloseGpu();
                    _gpuFailed = at;
                    Problem("GPU", "0x" + status.ToString("X8"));
                    return found;
                }
            }
            status = PdhCollectQueryData(_query);
            // The use is the difference between two readings.
            if (first) return found;
            uint size = 0, count = 0;
            if (status == 0) status = PdhGetFormattedCounterArrayW(_counter, FormatDouble | NoCap100, ref size, out count, IntPtr.Zero);
            // No engine is in use, for example.
            if (status != MoreData) { if (status != 0) Problem("GPU use", "0x" + status.ToString("X8")); return found; }
            IntPtr items = Marshal.AllocHGlobal((int)size);
            try
            {
                status = PdhGetFormattedCounterArrayW(_counter, FormatDouble | NoCap100, ref size, out count, items);
                if (status != 0) { Problem("GPU use", "0x" + status.ToString("X8")); return found; }
                int one = Marshal.SizeOf<CounterItem>();
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(items + i * one);
                    // 0 and 1 are the two states of a valid value.
                    if (item.Status > 1) continue;
                    string engine = Marshal.PtrToStringUni(item.Name);
                    int pid = BusyRules.EnginePid(engine);
                    double old;
                    if (pid != 0 && BusyRules.EngineDraws(engine) && (!draw.TryGetValue(pid, out old) || item.Value > old)) draw[pid] = item.Value;
                    if (pid != 0 && (!found.TryGetValue(pid, out old) || item.Value > old)) found[pid] = item.Value;
                }
            }
            finally { Marshal.FreeHGlobal(items); }
            return found;
        }
    }
}
