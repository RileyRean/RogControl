using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using RogControl.Models;

namespace RogControl.Services
{
    public class GameDetector
    {
        List<string> _roots = new List<string>();
        HashSet<string> _manual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> _ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> _heavy = new List<string>();
        bool _games = true, _heavyOn = true;
        // Heavy work found by the last scan ("a, b"), or null.
        public string HeavyRunning;
        // Process paths by pid; only FindRunning (pool thread) touches it. Configure (UI thread) asks for a clear through _clearCache.
        readonly Dictionary<int, string> _cache = new Dictionary<int, string>();
        readonly object _gate = new object();
        bool _clearCache;
        public List<string> Installed = new List<string>();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        public int RootCount { get { return _roots.Count; } }

        public void Configure(AppSettings s)
        {
            var roots = new List<string>();
            var installed = new List<string>();
            try
            {
                string steam = s.SteamPath ?? "";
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
            foreach (var f in s.ExtraGameFolders) if (!string.IsNullOrWhiteSpace(f)) AddRoot(roots, f.Trim());
            var manual = new HashSet<string>(s.ManualProcesses.Select(Clean).Where(x => x.Length > 0), StringComparer.OrdinalIgnoreCase);
            var ignore = new HashSet<string>(s.IgnoredProcesses.Select(Clean).Where(x => x.Length > 0), StringComparer.OrdinalIgnoreCase);
            var heavy = (s.HeavyProcesses ?? new List<string>()).Select(Clean).Where(x => x.Length > 0).ToList();
            lock (_gate)
            {
                _roots = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Installed = installed.Distinct().OrderBy(x => x).ToList();
                _manual = manual;
                _ignore = ignore;
                _heavy = heavy;
                _games = s.GameDetectionEnabled;
                _heavyOn = s.HeavyAppDetection;
                _clearCache = true;
            }
            Log.Info("Game folders watched: " + (_roots.Count == 0 ? "none" : string.Join(" | ", _roots)) + "; Steam games installed: " + Installed.Count);
        }

        static string Clean(string x)
        {
            x = (x ?? "").Trim();
            if (x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) x = x.Substring(0, x.Length - 4);
            return x;
        }

        static void AddRoot(List<string> list, string p)
        {
            if (!p.EndsWith("\\")) p += "\\";
            list.Add(p);
        }

        static bool Matches(string pattern, string name)
        {
            return pattern.EndsWith("*")
                ? name.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase)
                : string.Equals(pattern, name, StringComparison.OrdinalIgnoreCase);
        }

        // Returns all running detected games as "a, b", or null if none. Heavy work is put in HeavyRunning by the same scan.
        public string FindRunning()
        {
            // The lists are replaced (never changed) by Configure, so the scan works on the ones taken here.
            List<string> roots, heavyList;
            HashSet<string> manual, ignore;
            bool games, heavyOn;
            lock (_gate)
            {
                roots = _roots; heavyList = _heavy; manual = _manual; ignore = _ignore; games = _games; heavyOn = _heavyOn;
                if (_clearCache) { _cache.Clear(); _clearCache = false; }
            }
            var found = new List<string>();
            var heavy = new List<string>();
            var seen = new HashSet<int>();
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
                    if (!games) continue;
                    if (manual.Contains(name)) { if (!found.Contains(name)) found.Add(name); continue; }
                    string path;
                    if (!_cache.TryGetValue(pid, out path)) { path = GetPath(pid); _cache[pid] = path; }
                    if (path.Length == 0) continue;
                    foreach (var r in roots)
                        if (path.StartsWith(r, StringComparison.OrdinalIgnoreCase)) { if (!found.Contains(name)) found.Add(name); break; }
                }
            }
            foreach (var k in _cache.Keys.Where(k => !seen.Contains(k)).ToList()) _cache.Remove(k);
            HeavyRunning = heavy.Count == 0 ? null : string.Join(", ", heavy);
            return found.Count == 0 ? null : string.Join(", ", found);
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