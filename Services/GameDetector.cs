using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using RogControl.Models;
using StandbyCore;

namespace RogControl.Services
{
    public class GameDetector
    {
        List<string> _roots = new List<string>();
        HashSet<string> _manual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> _ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> _heavy = new List<string>();
        bool _games = true, _heavyOn = true;
        bool _gameByLoad, _heavyByLoad, _cpuTurbo, _gpuTurbo;
        double _gpuLimit = 40, _cpuLimit = 25;
        // Heavy work found by the last scan ("a, b"), or null.
        public string HeavyRunning;
        // Programs on no list that work hard right now (LoadRules), or null.
        public string HeavyByLoad;
        // Every running game was noticed by its load since it started: a refresh rate change now would blink in the middle of it.
        public bool OnlyNewGames;
        // What the programs use; only FindRunning (pool thread) touches these three.
        readonly LoadRules _load = new LoadRules();
        BusyReading _lastReading;
        readonly HashSet<string> _newGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Full exe paths of the games found by the last scan (empty when none or not readable); replaced, never changed, so
        // other threads can read it (GpuPreference).
        public IList<string> GamePaths = new List<string>();
        // Windows did not say where one of the running games is.
        public bool GamePathMissing;
        // Process ids of the same games (GameCcd, FpsMonitor); replaced, never changed.
        public IList<int> GamePids = new List<int>();
        // Installations or updates that worked in the last minute ("a, b"), or null.
        public string InstallRunning;
        List<string> _install = new List<string>();
        bool _installOn = true;
        // Per pid: name, CPU time (100 ns), I/O bytes and when they were read; only FindRunning (pool thread) touches these.
        readonly Dictionary<int, InstallSample> _installSeen = new Dictionary<int, InstallSample>();
        readonly Dictionary<string, DateTime> _installActiveUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        class InstallSample { public string Name; public long Cpu; public ulong Io; public DateTime At; }
        // An installer counts as working (InstallRules.Working) for a minute after it last did, so its load does not switch
        // Turbo on in the pauses between steps (downloads, waiting for a service).
        static readonly TimeSpan InstallHold = TimeSpan.FromSeconds(60);
        // Process name and path by pid; only FindRunning (pool thread) touches it. Configure (UI thread) asks for a clear through
        // _clearCache. A path Windows did not give is asked for again at the next scan. The name is kept so a pid that Windows reused for another program is looked up again.
        readonly Dictionary<int, KeyValuePair<string, string>> _cache = new Dictionary<int, KeyValuePair<string, string>>();
        readonly object _gate = new object();
        bool _clearCache;
        public List<string> Installed = new List<string>();
        // The Steam folder the last scan used and what it found, so Configure (called on every settings change) only reads
        // the Steam library files again when the folder changed or a rescan is asked for.
        string _steamScanned;
        List<string> _steamRoots = new List<string>(), _steamGames = new List<string>();
        string _lastLog;

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessIoCounters(IntPtr h, out IoCounters c);

        public int RootCount { get { return _roots.Count; } }

        // The folder that is scanned for a saved one. The setting itself is never changed.
        public static string SteamFolder(string saved)
        {
            string found = null;
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")) found = k == null ? null : k.GetValue("InstallPath") as string;
            }
            catch (Exception ex) { Log.Debug("Steam folder in the registry: " + ex.Message); }
            return SteamRules.Folder(saved, found, Directory.Exists);
        }

        // rescanSteam reads the Steam library files even when the Steam folder is unchanged ('Rescan Steam games').
        public void Configure(AppSettings s, bool rescanSteam = false)
        {
            string steam = SteamFolder(s.SteamPath);
            List<string> steamRoots, steamGames;
            lock (_gate)
            {
                steamRoots = _steamRoots; steamGames = _steamGames;
                if (!rescanSteam && string.Equals(_steamScanned, steam, StringComparison.OrdinalIgnoreCase)) steam = null;
            }
            if (steam != null)
            {
                ScanSteam(steam, out steamRoots, out steamGames);
                lock (_gate) { _steamScanned = steam; _steamRoots = steamRoots; _steamGames = steamGames; }
            }
            var roots = new List<string>(steamRoots);
            var installed = new List<string>(steamGames);
            foreach (var f in s.ExtraGameFolders) if (!string.IsNullOrWhiteSpace(f)) AddRoot(roots, f.Trim());
            var manual = new HashSet<string>(s.ManualProcesses.Select(Clean).Where(x => x.Length > 0), StringComparer.OrdinalIgnoreCase);
            var ignore = new HashSet<string>(s.IgnoredProcesses.Select(Clean).Where(x => x.Length > 0), StringComparer.OrdinalIgnoreCase);
            var heavy = (s.HeavyProcesses ?? new List<string>()).Select(Clean).Where(x => x.Length > 0).ToList();
            var install = (s.InstallProcesses ?? new List<string>()).Select(Clean).Where(x => x.Length > 0).ToList();
            lock (_gate)
            {
                _roots = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Installed = installed.Distinct().OrderBy(x => x).ToList();
                _manual = manual;
                _ignore = ignore;
                _heavy = heavy;
                _games = s.GameDetectionEnabled;
                _heavyOn = s.HeavyAppDetection;
                _install = install;
                _installOn = s.InstallDetection;
                _gameByLoad = s.GameByLoad;
                _heavyByLoad = s.HeavyByLoad;
                // Who switched Turbo from load off does not get it from a program's load either.
                _cpuTurbo = s.UseCpuThreshold;
                _gpuTurbo = s.UseGpuThreshold;
                _gpuLimit = s.LoadGpuPercent;
                _cpuLimit = s.LoadCpuPercent;
                _clearCache = true;
            }
            BusyPrograms.AlsoNeeded = s.GameDetectionEnabled || (s.HeavyAppDetection && s.HeavyByLoad);
            string line = "Game folders watched: " + (_roots.Count == 0 ? "none" : string.Join(" | ", _roots)) + "; Steam games installed: " + Installed.Count;
            if (line != _lastLog) { _lastLog = line; Log.Info(line); }
        }

        // Reads the Steam libraries under steam (libraryfolders.vdf) and the installed games (appmanifest_*.acf). No settings
        // are read or changed, so Automation can also scan a folder that is typed but not applied yet.
        public static void ScanSteam(string steam, out List<string> roots, out List<string> installed)
        {
            roots = new List<string>();
            installed = new List<string>();
            try
            {
                steam = (steam ?? "").Trim();
                if (steam.Length > 0)
                {
                    var libs = new List<string> { steam };
                    string vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                    if (File.Exists(vdf))
                    {
                        foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                            libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
                    }
                    foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        string apps = System.IO.Path.Combine(lib, "steamapps");
                        AddRoot(roots, System.IO.Path.Combine(apps, "common"));
                        if (!Directory.Exists(apps)) continue;
                        foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                        {
                            var m = Regex.Match(File.ReadAllText(acf), "\"name\"\\s+\"([^\"]+)\"");
                            if (m.Success) installed.Add(m.Groups[1].Value);
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Error("Steam library scan failed: " + ex.Message); }
            installed = installed.Distinct().OrderBy(x => x).ToList();
        }

        static string Clean(string x) { return ProcessPattern.Clean(x); }

        static void AddRoot(List<string> list, string p)
        {
            if (!p.EndsWith("\\")) p += "\\";
            list.Add(p);
        }

        // x* starts with, *x ends with, *x* contains, else the whole name (Services/ProcessPattern.cs).
        static bool Matches(string pattern, string name) { return ProcessPattern.Matches(pattern, name); }

        // Pool thread (FindRunning). True when this installer process used enough CPU or I/O since the last scan.
        bool InstallWorking(int pid, string name, DateTime now)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                long c, x, k, u;
                IoCounters io;
                long cpu = GetProcessTimes(h, out c, out x, out k, out u) ? k + u : -1;
                ulong bytes = GetProcessIoCounters(h, out io) ? io.ReadBytes + io.WriteBytes + io.OtherBytes : 0;
                InstallSample prev;
                bool had = _installSeen.TryGetValue(pid, out prev) && string.Equals(prev.Name, name, StringComparison.OrdinalIgnoreCase);
                _installSeen[pid] = new InstallSample { Name = name, Cpu = cpu, Io = bytes, At = now };
                if (cpu < 0) return false;
                if (!had)
                {
                    // A process that just started is measured from its start: waiting for a second scan would let its load
                    // reach Turbo first. An older one (a service that is loaded all day) needs two scans.
                    var born = DateTime.FromFileTimeUtc(c);
                    if ((now - born).TotalSeconds > 60) return false;
                    prev = new InstallSample { Name = name, Cpu = 0, Io = 0, At = born };
                }
                double secs = (now - prev.At).TotalSeconds;
                if (secs < 0.5) return false;
                double share = (cpu - prev.Cpu) / 1e7 / secs;
                double ioRate = bytes >= prev.Io ? (bytes - prev.Io) / secs : 0;
                return InstallRules.Working(name, share, ioRate);
            }
            catch { return false; }
            finally { CloseHandle(h); }
        }

        // Hands a new reading of the programs' use (StandbyCore/BusyPrograms.cs, about every 10 seconds) to the rules.
        void ReadLoad(double gpuLimit, double cpuLimit)
        {
            var r = BusyPrograms.Latest;
            if (ReferenceEquals(r, _lastReading)) return;
            _lastReading = r;
            if (r == null) { _load.Clear(); return; }
            int front;
            GetWindowThreadProcessId(GetForegroundWindow(), out front);
            var f = r.Uses.FirstOrDefault(u => u.Pid == front);
            _load.Add(r, f == null ? null : f.Path, gpuLimit, cpuLimit);
        }

        // Returns all running detected games as "a, b", or null if none. Heavy work is put in HeavyRunning by the same scan.
        public string FindRunning()
        {
            // The lists are replaced (never changed) by Configure, so the scan works on the ones taken here.
            List<string> roots, heavyList, installList;
            HashSet<string> manual, ignore;
            bool games, heavyOn, installOn, gameByLoad, heavyByLoad, cpuTurbo, gpuTurbo;
            double gpuLimit, cpuLimit;
            lock (_gate)
            {
                roots = _roots; heavyList = _heavy; manual = _manual; ignore = _ignore; games = _games; heavyOn = _heavyOn;
                installList = _install; installOn = _installOn;
                gameByLoad = _games && _gameByLoad; heavyByLoad = _heavyOn && _heavyByLoad; cpuTurbo = _cpuTurbo; gpuTurbo = _gpuTurbo;
                gpuLimit = _gpuLimit; cpuLimit = _cpuLimit;
                if (_clearCache) { _cache.Clear(); _clearCache = false; }
            }
            ReadLoad(gpuLimit, cpuLimit);
            // Path and name of the hard working programs that are no games; whether they count is known after the loop.
            var working = new List<KeyValuePair<string, string>>();
            var gamePathsNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool old = false;
            var found = new List<string>();
            var heavy = new List<string>();
            var paths = new List<string>();
            var pids = new List<int>();
            bool missing = false;
            var seen = new HashSet<int>();
            var now = DateTime.UtcNow;
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    int pid = p.Id;
                    seen.Add(pid);
                    string name;
                    try { name = p.ProcessName; } catch { continue; }
                    if (ignore.Contains(name)) continue;
                    if (heavyOn && heavyList.Any(h => Matches(h, name))) { if (!heavy.Contains(name)) heavy.Add(name); continue; }
                    // A program the user listed as a game stays a game, whatever its name looks like.
                    if (installOn && !(games && manual.Contains(name)) && installList.Any(h => Matches(h, name)))
                    {
                        if (InstallWorking(pid, name, now)) _installActiveUntil[name] = now + InstallHold;
                        continue;
                    }
                    if (!games && !heavyByLoad) continue;
                    string path;
                    KeyValuePair<string, string> hit;
                    if (_cache.TryGetValue(pid, out hit) && string.Equals(hit.Key, name, StringComparison.OrdinalIgnoreCase)) path = hit.Value;
                    else { path = GetPath(pid); if (path.Length > 0) _cache[pid] = new KeyValuePair<string, string>(name, path); }
                    if (games && manual.Contains(name))
                    {
                        old = true;
                        if (!found.Contains(name)) found.Add(name);
                        pids.Add(pid);
                        if (path.Length == 0) missing = true;
                        else if (!paths.Contains(path)) paths.Add(path);
                        continue;
                    }
                    if (path.Length == 0) continue;
                    bool game = games && IsGame(name, path, roots, gameByLoad);
                    if (game)
                    {
                        if (!found.Contains(name)) found.Add(name);
                        pids.Add(pid);
                        if (!paths.Contains(path)) paths.Add(path);
                        gamePathsNow.Add(path);
                        if (!_newGames.Contains(path)) old = true;
                    }
                    else if (heavyByLoad && _load.Work(path, true) != LoadKind.None && _load.Work(path, FoundGames.Has(path, true)) != LoadKind.None && !working.Any(w => string.Equals(w.Key, path, StringComparison.OrdinalIgnoreCase)) && LoadRules.MayBeWork(name, path) && !Own(path))
                        working.Add(new KeyValuePair<string, string>(path, name));
                }
            }
            foreach (var k in _cache.Keys.Where(k => !seen.Contains(k)).ToList()) _cache.Remove(k);
            HeavyRunning = heavy.Count == 0 ? null : string.Join(", ", heavy);
            foreach (var k in _installSeen.Keys.Where(k => !seen.Contains(k)).ToList()) _installSeen.Remove(k);
            // An installer that ended (or stopped working) still counts until its minute is over.
            foreach (var k in _installActiveUntil.Where(kv => kv.Value <= now || !installOn).Select(kv => kv.Key).ToList()) _installActiveUntil.Remove(k);
            InstallRunning = _installActiveUntil.Count == 0 ? null : string.Join(", ", _installActiveUntil.Keys.OrderBy(x => x));
            // Processor load during an installation is most likely its own (InstallRules.Turbo).
            var counting = working.Where(w => LoadRules.Counts(_load.Work(w.Key, true), InstallRunning != null, cpuTurbo, gpuTurbo)).ToList();
            // Only what counts now is remembered, so nothing that worked during an installation. While games are not noticed by
            // their load, a remembered game comes here too: it stays a game for when that is switched on again.
            foreach (var w in counting.Where(w => LoadRules.Lasts(w.Key) && !FoundGames.Has(w.Key, true) && (gameByLoad || !FoundGames.Has(w.Key))))
            {
                FoundGames.Add(w.Value, w.Key, true);
                Log.Info("Heavy work noticed by its load and remembered: " + w.Value + " (" + w.Key + ")");
            }
            var hard = counting.Select(w => w.Value).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            string byLoad = hard.Count == 0 ? null : string.Join(", ", hard);
            if (byLoad != HeavyByLoad) Log.Info(byLoad == null ? "Heavy work noticed by its load ended" : "Heavy work noticed by its load: " + byLoad);
            HeavyByLoad = byLoad;
            // The next start of a new game is an ordinary one.
            _newGames.RemoveWhere(p => !gamePathsNow.Contains(p));
            OnlyNewGames = found.Count > 0 && !old;
            GamePathMissing = missing;
            GamePaths = paths;
            GamePids = pids;
            return found.Count == 0 ? null : string.Join(", ", found);
        }

        // A program that is not on a list: from a game folder, noticed by its load before, or noticed now.
        bool IsGame(string name, string path, List<string> roots, bool byLoad)
        {
            if (LoadRules.Launcher(name) || StandbyFiles.AntiCheat(path)) return false;
            if (roots.Any(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase)) || LoadRules.InGameFolder(path)) return !_load.NeverDrew(path);
            if (!byLoad) return false;
            if (FoundGames.Has(path)) return !_load.NeverDrew(path);
            if (!_load.Game(path) || !LoadRules.MayBeGame(name, path) || Own(path)) return false;
            FoundGames.Add(name, path);
            _newGames.Add(path);
            Log.Info("Game noticed by its load and remembered: " + name + " (" + path + "). The refresh rate changes from its next start on");
            return true;
        }

        // RogControl's own programs, also those in its data folder (y-cruncher).
        static bool Own(string path)
        {
            return BusyRules.Never(path, AppContext.BaseDirectory) || path.StartsWith(Log.Dir + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static string GetPath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally { CloseHandle(h); }
        }
    }
}