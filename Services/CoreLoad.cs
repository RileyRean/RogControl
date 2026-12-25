using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Threading;

namespace RogControl.Services
{
    // A stress load on one logical processor. Returns null while it runs fine; Error holds what went wrong.
    public interface ICoreLoad : IDisposable
    {
        void Start(int cpu);
        // Checked about once a second by the tester: null = fine, otherwise the error text.
        string Check();
        string Name { get; }
    }

    static class Native
    {
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] public static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);
        [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);
        public const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;
    }

    // A Windows job object with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE: the processes in it end when the handle closes, also when
    // RogControl itself crashes or is ended (Windows closes its handles), so a stress test never keeps running on its own.
    sealed class KillOnCloseJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        const int JobObjectExtendedLimitInformation = 9;
        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern Microsoft.Win32.SafeHandles.SafeWaitHandle CreateJobObjectW(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(Microsoft.Win32.SafeHandles.SafeWaitHandle job, int infoClass, ref ExtendedLimits info, uint length);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(Microsoft.Win32.SafeHandles.SafeWaitHandle job, IntPtr process);

        Microsoft.Win32.SafeHandles.SafeWaitHandle _h;

        // Null when the job could not be set up (the reason is logged); the caller then still stops the process itself.
        public static KillOnCloseJob For(Process p)
        {
            var h = CreateJobObjectW(IntPtr.Zero, null);
            if (h == null || h.IsInvalid) { Log.Warn("y-cruncher: job object not created (error " + Marshal.GetLastWin32Error() + ")."); return null; }
            var info = new ExtendedLimits();
            info.Basic.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(h, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<ExtendedLimits>())
                || !AssignProcessToJobObject(h, p.Handle))
            {
                Log.Warn("y-cruncher: not tied to RogControl's lifetime (job object error " + Marshal.GetLastWin32Error() + ").");
                h.Dispose();
                return null;
            }
            return new KillOnCloseJob { _h = h };
        }

        public void Dispose()
        {
            try { if (_h != null) _h.Dispose(); } catch { }
            _h = null;
        }
    }

    // RogControl's own load, in the spirit of CoreCycler's single-thread tests: one thread pinned to the core, cycling
    // through a heavy vector phase (FMA on 256 or 512-bit registers), a light integer phase that lets the core boost highest,
    // a cache/memory phase, short bursts from idle, and an idle pause (boost and idle transitions are where a too-low Curve Optimizer value
    // usually fails). Every chunk of work is checked against results computed at the start with the Curve Optimizer at 0;
    // a different result means the core calculated wrongly.
    public sealed class BuiltinLoad : ICoreLoad
    {
        public static bool UseAvx512 = Avx512F.IsSupported;
        public string Name { get { return _lightOnly ? "built-in (light integer load)" : "built-in (light + " + (UseAvx512 && Avx512F.IsSupported ? "AVX-512" : Fma.IsSupported ? "AVX2/FMA" : "SSE") + " + cache + bursts + idle)"; } }

        // Reference results, worked out once per session on core 0 with the Curve Optimizer at 0 (Prepare).
        static ulong _refInt, _refSmall, _refFp, _refMem;
        static bool _prepared;
        static readonly double[] FpA = new double[2048], FpB = new double[2048];
        static readonly uint[] Mem = new uint[2 * 1024 * 1024]; // 8 MB: past L2, into L3

        // lightOnly: just the integer phase without pauses, for measuring the highest single-core boost clock.
        readonly bool _lightOnly;
        // burstsOnly: only short pieces of work with idle in between, for the final check of the Curve Optimizer tester.
        readonly bool _burstsOnly;
        public BuiltinLoad(bool lightOnly = false, bool burstsOnly = false) { _lightOnly = lightOnly; _burstsOnly = burstsOnly; }

        Thread _thread;
        volatile bool _stop;
        volatile string _error;
        long _beat;
        long _rounds;
        // Finished pieces of work since Start; with lightOnly every piece is the same size.
        public long Rounds { get { return Interlocked.Read(ref _rounds); } }

        // How long the pieces of light work took since ResetTiming (lightOnly only). The middle value, so other programs that
        // interrupt some of them do not count.
        readonly System.Collections.Generic.List<double> _times = new System.Collections.Generic.List<double>();
        public void ResetTiming() { lock (_times) _times.Clear(); }
        public double TypicalMs
        {
            get { lock (_times) return _times.Count == 0 ? double.NaN : _times.OrderBy(x => x).ElementAt(_times.Count / 2); }
        }

        // force: work the references out again (the Curve Optimizer tester does it right after setting every core to 0).
        public static void Prepare(bool force = false)
        {
            if (_prepared && !force) return;
            var r = new Random(12345);
            for (int i = 0; i < FpA.Length; i++) { FpA[i] = r.NextDouble() + 0.5; FpB[i] = r.NextDouble() * 1e-3; }
            uint x = 2463534242;
            for (int i = 0; i < Mem.Length; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; Mem[i] = x; }
            ulong a = 0, b = 0, c = 0, d = 0;
            var t = new Thread(() =>
            {
                Pin(0);
                a = IntChunk(7);
                b = FpChunk();
                c = MemChunk(11);
                d = IntWork(7, SmallRounds);
            });
            t.Start();
            t.Join();
            _refInt = a; _refFp = b; _refMem = c; _refSmall = d;
            _prepared = true;
        }

        // False when Windows refused the mask (then the thread would run on any core and test the wrong one).
        internal static bool Pin(int cpu)
        {
            Thread.BeginThreadAffinity();
            return Native.SetThreadAffinityMask(Native.GetCurrentThread(), new UIntPtr(1UL << cpu)) != UIntPtr.Zero;
        }

        // Integer: multiply, rotate and xor in registers; about 100 ms on a fast core.
        static ulong IntChunk(ulong seed) { return IntWork(seed, 40_000_000); }

        // A few milliseconds of the same integer work, for timing how fast a core gets going (CoreTuner.ShortTasks).
        const int SmallRounds = 4_000_000;
        static ulong _sink;
        internal static void SmallTask() { _sink = IntWork(7, SmallRounds); }

        static ulong IntWork(ulong seed, int rounds)
        {
            ulong h = seed * 0x9E3779B97F4A7C15UL, k = 0xC2B2AE3D27D4EB4FUL;
            for (int i = 0; i < rounds; i++)
            {
                h ^= k; h *= 0xFF51AFD7ED558CCDUL; h = (h << 31) | (h >> 33); k += h ^ (ulong)i;
            }
            return h ^ k;
        }

        // Floating point: four independent fused multiply-add chains over 16 KB (keeps the vector units full); bit-exact because
        // the same instructions run in the same order every time. About 100-200 ms on a fast core.
        static ulong FpChunk()
        {
            ulong sum = 0;
            if (UseAvx512 && Avx512F.IsSupported)
            {
                var k = Vector512.Create(0.999999);
                Vector512<double> a0 = default, a1 = default, a2 = default, a3 = default;
                for (int rep = 0; rep < 120_000; rep++)
                    for (int i = 0; i < FpA.Length; i += 32)
                    {
                        a0 = Avx512F.Multiply(Avx512F.FusedMultiplyAdd(Vector512.LoadUnsafe(ref FpA[i]), Vector512.LoadUnsafe(ref FpB[i]), a0), k);
                        a1 = Avx512F.Multiply(Avx512F.FusedMultiplyAdd(Vector512.LoadUnsafe(ref FpA[i + 8]), Vector512.LoadUnsafe(ref FpB[i + 8]), a1), k);
                        a2 = Avx512F.Multiply(Avx512F.FusedMultiplyAdd(Vector512.LoadUnsafe(ref FpA[i + 16]), Vector512.LoadUnsafe(ref FpB[i + 16]), a2), k);
                        a3 = Avx512F.Multiply(Avx512F.FusedMultiplyAdd(Vector512.LoadUnsafe(ref FpA[i + 24]), Vector512.LoadUnsafe(ref FpB[i + 24]), a3), k);
                    }
                var t = Avx512F.Add(Avx512F.Add(a0, a1), Avx512F.Add(a2, a3));
                for (int j = 0; j < 8; j++) sum = sum * 31 + (ulong)BitConverter.DoubleToInt64Bits(t.GetElement(j));
            }
            else if (Fma.IsSupported)
            {
                var k = Vector256.Create(0.999999);
                Vector256<double> a0 = default, a1 = default, a2 = default, a3 = default;
                for (int rep = 0; rep < 60_000; rep++)
                    for (int i = 0; i < FpA.Length; i += 16)
                    {
                        a0 = Avx.Multiply(Fma.MultiplyAdd(Vector256.LoadUnsafe(ref FpA[i]), Vector256.LoadUnsafe(ref FpB[i]), a0), k);
                        a1 = Avx.Multiply(Fma.MultiplyAdd(Vector256.LoadUnsafe(ref FpA[i + 4]), Vector256.LoadUnsafe(ref FpB[i + 4]), a1), k);
                        a2 = Avx.Multiply(Fma.MultiplyAdd(Vector256.LoadUnsafe(ref FpA[i + 8]), Vector256.LoadUnsafe(ref FpB[i + 8]), a2), k);
                        a3 = Avx.Multiply(Fma.MultiplyAdd(Vector256.LoadUnsafe(ref FpA[i + 12]), Vector256.LoadUnsafe(ref FpB[i + 12]), a3), k);
                    }
                var t = Avx.Add(Avx.Add(a0, a1), Avx.Add(a2, a3));
                for (int j = 0; j < 4; j++) sum = sum * 31 + (ulong)BitConverter.DoubleToInt64Bits(t.GetElement(j));
            }
            else
            {
                double acc = 0;
                for (int rep = 0; rep < 5000; rep++)
                    for (int i = 0; i < FpA.Length; i++) acc = (acc + FpA[i] * FpB[i]) * 0.999999;
                sum = (ulong)BitConverter.DoubleToInt64Bits(acc);
            }
            return sum;
        }

        // Cache and memory: a dependent random walk through 8 MB, so loads, stores and the cache hierarchy all take part.
        static ulong MemChunk(uint seed)
        {
            uint idx = seed, h = 0;
            int mask = Mem.Length - 1;
            for (int i = 0; i < 6_000_000; i++)
            {
                uint v = Mem[idx & mask];
                h = (h ^ v) * 0x01000193u;
                idx = v ^ (uint)i;
            }
            return h;
        }

        // One burst: one to eight small pieces of work (now and then a heavy vector piece) right out of idle, then 5 to 120 ms of
        // idle, so the core keeps jumping between rest and its highest clock. Returns the error, or null.
        static string Burst(Random r)
        {
            if (r.Next(16) == 0) { if (FpChunk() != _refFp) return "wrong result in the vector (FMA) test after idle"; }
            else
                for (int n = r.Next(1, 9); n > 0; n--)
                    if (IntWork(7, SmallRounds) != _refSmall) return "wrong result in the burst test";
            Thread.Sleep(r.Next(5, 121));
            return null;
        }

        public void Start(int cpu)
        {
            Prepare();
            _stop = false;
            _error = null;
            _beat = Stopwatch.GetTimestamp();
            _thread = new Thread(() => Run(cpu)) { IsBackground = true, Name = "RogControl core load", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        void Run(int cpu)
        {
            try
            {
                if (!Pin(cpu)) { _error = "the test thread could not be pinned to CPU " + cpu; return; }
                var phase = Stopwatch.StartNew();
                var rnd = new Random(cpu + 1);
                int step = 0;
                while (!_stop)
                {
                    // About 20 s per phase: heavy vector work, light integer work (highest boost), cache walk, bursts from idle, then a 2 s pause.
                    long ms = phase.ElapsedMilliseconds;
                    int p = _lightOnly ? 1 : _burstsOnly ? 3 : (int)(ms / 20000 % 5);
                    if (p == 0) { if (FpChunk() != _refFp) { _error = "wrong result in the vector (FMA) test"; return; } }
                    else if (p == 1)
                    {
                        long from = Stopwatch.GetTimestamp();
                        if (IntChunk(7) != _refInt) { _error = "wrong result in the integer test"; return; }
                        if (_lightOnly) lock (_times) _times.Add((Stopwatch.GetTimestamp() - from) * 1000.0 / Stopwatch.Frequency);
                    }
                    else if (p == 2) { if (MemChunk(11) != _refMem) { _error = "wrong result in the cache test"; return; } }
                    else if (p == 3) { string bad = Burst(rnd); if (bad != null) { _error = bad; return; } }
                    else
                    {
                        for (int i = 0; i < 20 && !_stop; i++) Thread.Sleep(100);
                        phase.Restart();
                    }
                    Interlocked.Exchange(ref _beat, Stopwatch.GetTimestamp());
                    Interlocked.Increment(ref _rounds);
                    step++;
                }
            }
            catch (Exception ex) { _error = "the test thread failed: " + ex.GetType().Name; }
        }

        public string Check()
        {
            if (_error != null) return _error;
            double idle = (Stopwatch.GetTimestamp() - Interlocked.Read(ref _beat)) / (double)Stopwatch.Frequency;
            if (idle > 30) return "the core stopped making progress for " + idle.ToString("0") + " s";
            return null;
        }

        public void Dispose()
        {
            _stop = true;
            if (_thread != null) _thread.Join(5000);
        }
    }

    // y-cruncher's stress test (downloaded by the user), run like CoreCycler does it: a config file with Action "StressTest",
    // one logical core in LogicalCores, and the process pinned to that core. RogControl cannot read y-cruncher's console, so an
    // error shows as the process ending, or as it stopping to use the CPU (it stops on the first error with StopOnError).
    public sealed class YCruncherLoad : ICoreLoad
    {
        readonly string _exe;
        Process _p;
        KillOnCloseJob _job;
        TimeSpan _lastCpu;
        DateTime _lastCpuAt, _started;
        int _idleChecks;

        public YCruncherLoad(string exe) { _exe = (exe ?? "").Trim().Trim('"'); }

        // Why this path is not started (null = fine). It comes from settings.json or cpu-tests.json and is started by the
        // elevated app, so only an existing .exe on a local drive: no network share (\\server\, \\?\UNC\), device path or link.
        public static string PathProblem(string exe)
        {
            exe = (exe ?? "").Trim().Trim('"');
            if (exe.Length == 0) return "no y-cruncher binary chosen";
            try
            {
                if (exe.StartsWith(@"\\", StringComparison.Ordinal) || exe.StartsWith("//", StringComparison.Ordinal) || !Path.IsPathFullyQualified(exe))
                    return "only a full path on a local drive is accepted (" + exe + ")";
                string full = Path.GetFullPath(exe);
                if (full.StartsWith(@"\\", StringComparison.Ordinal)) return "only a full path on a local drive is accepted (" + exe + ")";
                if (!string.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase)) return "not an .exe file (" + exe + ")";
                var drive = new DriveInfo(Path.GetPathRoot(full));
                if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return "not on a local drive (" + exe + ")";
                var fi = new FileInfo(full);
                if (!fi.Exists) return "file not found (" + exe + ")";
                if (fi.LinkTarget != null) return "a link, not the binary itself (" + exe + ")";
                // Only from a folder ordinary programs cannot change: RogControl's own data folder (Download y-cruncher) or
                // Program Files. A copy in Downloads or %LOCALAPPDATA% could be swapped and would then run as administrator.
                if (!Inside(full, Log.Dir) && !Inside(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))
                    && !Inside(full, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)))
                    return "only a y-cruncher from 'Download y-cruncher' (RogControl's data folder) or from Program Files is started, because RogControl runs as administrator (" + exe + ")";
                return null;
            }
            catch (Exception ex) { return "path not usable (" + exe + "): " + ex.Message; }
        }
        static bool Inside(string path, string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            string f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            return path.StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }

        public string Name { get { return "y-cruncher (" + Path.GetFileNameWithoutExtension(_exe) + ")"; } }

        // The y-cruncher binaries for this folder (y-cruncher.exe's folder, or its Binaries subfolder).
        public static string[] Binaries(string folder)
        {
            try
            {
                string bin = Path.Combine(folder ?? "", "Binaries");
                if (!Directory.Exists(bin)) return new string[0];
                return Directory.GetFiles(bin, "*.exe").OrderBy(x => x).ToArray();
            }
            catch { return new string[0]; }
        }

        public void Start(int cpu)
        {
            string bad = PathProblem(_exe);
            if (bad != null) throw new InvalidOperationException("y-cruncher not started: " + bad);
            string dir = Path.GetDirectoryName(_exe);
            string cfg = Path.Combine(Log.Dir, "ycruncher-stress.cfg");
            File.WriteAllLines(cfg, new[]
            {
                "{",
                "    Action : \"StressTest\"",
                "    StressTest : {",
                "        AllocateLocally : \"true\"",
                "        LogicalCores : [" + cpu + "]",
                "        TotalMemory : 13418572",
                "        SecondsPerTest : 60",
                "        SecondsTotal : 0",
                "        StopOnError : \"true\"",
                "        Tests : [",
                "            \"BKT\"", "            \"BBP\"", "            \"SFTv4\"", "            \"SNT\"",
                "            \"SVT\"", "            \"FFTv4\"", "            \"N63\"", "            \"VT3\"",
                "        ]",
                "    }",
                "}"
            });
            // Started directly (no shell, so no file association or verb), in its own minimised console window.
            var psi = new ProcessStartInfo(_exe, "priority:-1 config \"" + cfg + "\"") { UseShellExecute = false, CreateNoWindow = false, WindowStyle = ProcessWindowStyle.Minimized, WorkingDirectory = dir };
            _p = Process.Start(psi);
            if (_p == null) return;
            // Ends y-cruncher with RogControl, even if RogControl crashes or this load is never disposed.
            try { _job = KillOnCloseJob.For(_p); } catch (Exception ex) { Log.Warn("y-cruncher: job object not set up: " + ex.Message); }
            try { _p.ProcessorAffinity = new IntPtr(1L << cpu); } catch (Exception ex) { Log.Warn("y-cruncher could not be pinned to CPU " + cpu + ": " + ex.Message); }
            _started = DateTime.UtcNow;
            _lastCpuAt = DateTime.UtcNow;
            _lastCpu = TimeSpan.Zero;
        }

        public string Check()
        {
            if (_p == null) return "y-cruncher did not start";
            try
            {
                _p.Refresh();
                if (_p.HasExited) return "y-cruncher ended by itself (exit code " + _p.ExitCode + ") - an error or a crash of the test";
                var now = _p.TotalProcessorTime;
                if ((DateTime.UtcNow - _lastCpuAt).TotalSeconds >= 5)
                {
                    double used = (now - _lastCpu).TotalSeconds / (DateTime.UtcNow - _lastCpuAt).TotalSeconds;
                    _lastCpu = now;
                    _lastCpuAt = DateTime.UtcNow;
                    // y-cruncher prepares for some seconds at the start; after that one core should stay busy.
                    if ((DateTime.UtcNow - _started).TotalSeconds > 30 && used < 0.3) _idleChecks++; else _idleChecks = 0;
                    if (_idleChecks >= 3) return "y-cruncher stopped using the CPU (it stops at the first error found)";
                }
            }
            catch (Exception ex) { return "y-cruncher could not be checked: " + ex.Message; }
            return null;
        }

        public void Dispose()
        {
            // Waits for the end, so the next step does not start while this one still runs on the old core.
            try { if (_p != null && !_p.HasExited) { _p.Kill(true); _p.WaitForExit(5000); } } catch { }
            try { if (_p != null) _p.Dispose(); } catch { }
            _p = null;
            // Closing the job ends anything still in it.
            if (_job != null) _job.Dispose();
            _job = null;
        }
    }
}
