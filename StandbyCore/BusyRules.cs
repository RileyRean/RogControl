using System;
using System.Collections.Generic;
using System.Linq;

namespace StandbyCore
{
    // One line of Windows' process list. Created tells two programs apart that got the same id one after the other.
    public class BusyProcess { public int Pid; public long Created, CpuTime; }

    // What one process used since the last reading, in percent: of the whole processor, and of the engine it kept busiest on a GPU.
    // Draw: the same without computing, which games use only besides drawing.
    public class BusyUse { public string Path; public int Pid; public double Cpu, Gpu, Draw; }

    // One reading of every process that runs, for an app that decides more than the cleaner does. Never changed after it was made.
    public class BusyReading
    {
        // Span: since the reading before.
        public TimeSpan At, Span;
        // Windows told what the programs use of the GPU.
        public bool GpuKnown;
        public IReadOnlyList<BusyUse> Uses;
    }

    // A program that used the GPU or the processor hard for a minute: a game, a render, a benchmark.
    public class BusyProgram
    {
        public string Path;
        // Found by its GPU use, so it can be a game.
        public bool ByGpu;
        public TimeSpan LastLoad;
        // Since when none of its processes runs any more; null: it runs.
        public TimeSpan? Closed;
        // How often its clean-up could not find out which files are in memory.
        public int Tries;
        public string Name { get { return BusyRules.NameOf(Path); } }
    }

    // Decides which programs are demanding and when their files may go (StandbyCore/BusyPrograms.cs reads the numbers). A program is
    // the full path of its .exe; all its processes count together. Pure, so StandbyCore/Tests/BusyRulesTests.cs can run it.
    public class BusyRules
    {
        // Percent of one GPU: below that are videos, browsers and the desktop.
        public const double GpuPercent = 40;
        // Percent of the whole processor: a quarter of all threads is more than one busy background program takes.
        public const double CpuPercent = 25;
        // The use is averaged over this time, so a program that starts or loads for a moment does not count.
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
        // This much of the window has to be measured first: readings come about every 10 seconds, never exactly.
        static readonly TimeSpan Measured = TimeSpan.FromSeconds(50);
        // After its last load a program counts as at work for this long: menus and pauses are part of it.
        public static readonly TimeSpan HotFor = TimeSpan.FromMinutes(5);

        // A longer time between two readings means that the PC slept: twice the window, because an app may look only once a minute.
        static readonly TimeSpan Gap = TimeSpan.FromSeconds(120);
        // A closed program waits this much longer at most while others are at work: only its own files go, and one that never rests,
        // such as a stream, would block it for ever.
        public const int LongestMinutes = 30;
        // A clean-up that failed is tried again after a minute, this many times in all.
        const int MostTries = 3;

        class Reading { public TimeSpan At, Span; public double Cpu, Gpu; }
        readonly Dictionary<string, List<Reading>> _readings = new Dictionary<string, List<Reading>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, BusyProgram> _programs = new Dictionary<string, BusyProgram>(StringComparer.OrdinalIgnoreCase);

        // One reading of every process that runs. span: since the last one, zero for the first. never: programs that do not count.
        public void Add(TimeSpan at, TimeSpan span, IEnumerable<BusyUse> uses, Func<string, bool> never)
        {
            if (span > Gap)
            {
                // Like a first reading, and no time has passed for the programs.
                _readings.Clear();
                foreach (var p in _programs.Values) { p.LastLoad += span; if (p.Closed != null) p.Closed += span; }
                span = TimeSpan.Zero;
            }
            var now = uses.Where(u => u.Path != null).GroupBy(u => u.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => new Reading { At = at, Span = span, Cpu = g.Sum(u => u.Cpu), Gpu = g.Sum(u => u.Gpu) }, StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _readings.Keys.Where(p => !now.ContainsKey(p)).ToList()) _readings.Remove(gone);
            foreach (var n in now)
            {
                if (span <= TimeSpan.Zero) continue;
                List<Reading> list;
                if (!_readings.TryGetValue(n.Key, out list)) _readings[n.Key] = list = new List<Reading>();
                list.RemoveAll(r => at - r.At >= Window);
                list.Add(n.Value);
                double seconds = list.Sum(r => r.Span.TotalSeconds);
                if (seconds < Measured.TotalSeconds) continue;
                bool gpu = list.Sum(r => r.Gpu * r.Span.TotalSeconds) / seconds >= GpuPercent;
                if (!gpu && list.Sum(r => r.Cpu * r.Span.TotalSeconds) / seconds < CpuPercent) continue;
                BusyProgram p;
                if (!_programs.TryGetValue(n.Key, out p)) _programs[n.Key] = p = new BusyProgram { Path = n.Key };
                p.LastLoad = at;
                p.ByGpu |= gpu;
            }
            foreach (var p in _programs.Values.ToList())
            {
                // Also one the user has just put on a list of the app.
                if (never(p.Path)) _programs.Remove(p.Path);
                else if (now.ContainsKey(p.Path)) { p.Closed = null; p.Tries = 0; }
                else if (p.Closed == null) p.Closed = at;
            }
        }

        public List<BusyProgram> Running() { return _programs.Values.Where(p => p.Closed == null).ToList(); }
        // At work now or a moment ago.
        public List<BusyProgram> Hot(TimeSpan at) { return Running().Where(p => at - p.LastLoad <= HotFor).ToList(); }
        // Closed and not cleaned yet, at least for this long.
        public List<BusyProgram> Closed(TimeSpan at, TimeSpan wait) { return _programs.Values.Where(p => p.Closed != null && at - p.Closed.Value >= wait).ToList(); }
        // The clean-up of closed ones that had waited this long failed: due again in a minute, until it was tried too often.
        public void Again(Func<BusyProgram, bool> which, TimeSpan at, TimeSpan wait)
        {
            foreach (var p in _programs.Values.Where(p => p.Closed != null && which(p)).ToList())
                if (++p.Tries >= MostTries) _programs.Remove(p.Path); else p.Closed = at - wait + TimeSpan.FromMinutes(1);
        }
        public void Clear() { _readings.Clear(); _programs.Clear(); }
        // Cleaned, or not to be cleaned on its own.
        public void Forget(Func<BusyProgram, bool> which) { foreach (var p in _programs.Values.Where(p => p.Closed != null && which(p)).ToList()) _programs.Remove(p.Path); }

        // ---------- what Windows' answers mean ----------

        // The process list (SYSTEM_PROCESS_INFORMATION, 64-bit; layout from phnt, ntexapi.h). Never reads beyond the list. Leaves out
        // the ids 0 and 4: the idle time and Windows itself.
        public static List<BusyProcess> Processes(byte[] list, int length)
        {
            const int least = 88, created = 32, user = 40, kernel = 48, id = 80;
            var found = new List<BusyProcess>();
            if (list == null || length > list.Length) return found;
            for (long at = 0; at + least <= length;)
            {
                int i = (int)at;
                long pid = BitConverter.ToInt64(list, i + id);
                if (pid > 4 && pid <= int.MaxValue) found.Add(new BusyProcess { Pid = (int)pid, Created = BitConverter.ToInt64(list, i + created), CpuTime = BitConverter.ToInt64(list, i + user) + BitConverter.ToInt64(list, i + kernel) });
                uint next = BitConverter.ToUInt32(list, i);
                if (next < least) break;
                at += next;
            }
            return found;
        }

        // The process id in the name of a GPU engine, "pid_1234_luid_0x00000000_0x0000C85A_phys_0_eng_0_engtype_3D", or 0 when the
        // engine does not count: only drawing and computing do, not video, copies and the like.
        public static int EnginePid(string engine)
        {
            const string start = "pid_", type = "engtype_";
            int end = engine == null || !engine.StartsWith(start, StringComparison.Ordinal) ? -1 : engine.IndexOf('_', start.Length), at = end < 0 ? -1 : engine.IndexOf(type, end, StringComparison.OrdinalIgnoreCase), pid;
            if (at < 0 || !int.TryParse(engine.Substring(start.Length, end - start.Length), out pid)) return 0;
            string kind = engine.Substring(at + type.Length);
            return new[] { "3D", "Compute", "Cuda", "Graphics" }.Any(k => kind.Contains(k, StringComparison.OrdinalIgnoreCase)) ? pid : 0;
        }

        // Whether an engine that counts (EnginePid) draws; the others compute.
        public static bool EngineDraws(string engine)
        {
            const string type = "engtype_";
            int at = engine == null ? -1 : engine.IndexOf(type, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            string kind = engine.Substring(at + type.Length);
            return kind.StartsWith("3D", StringComparison.OrdinalIgnoreCase) || kind.StartsWith("Graphics", StringComparison.OrdinalIgnoreCase);
        }

        // C:\Tools\a.exe for \Device\HarddiskVolume3\Tools\a.exe, or null. drive: "C:" for \Device\HarddiskVolume3.
        public static string DrivePath(string path, Func<string, string> drive)
        {
            var p = (path ?? "").Split('\\');
            if (p.Length < 4 || p[0].Length > 0 || !string.Equals(p[1], "Device", StringComparison.OrdinalIgnoreCase)) return null;
            string letter = drive("\\" + p[1] + "\\" + p[2]);
            return letter == null ? null : letter + "\\" + string.Join("\\", p.Skip(3));
        }

        // Never demanding: Windows itself, anti-cheats, unknown places and the app's own programs (ownFolder).
        public static bool Never(string path, string ownFolder)
        {
            return StandbyFiles.WindowsOwn(path) || StandbyFiles.AntiCheat(path) || (!string.IsNullOrEmpty(ownFolder) && path.StartsWith(ownFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        }

        // "blender" for C:\Tools\blender.exe
        public static string NameOf(string path)
        {
            string file = path.Substring(path.LastIndexOf('\\') + 1);
            return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 4) : file;
        }
    }
}
