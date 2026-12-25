using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace RogControl.Services
{
    // Keeps the games RogControl detects on one CCD of a processor that has several (setting GameCcd), so their threads do not
    // wait for data from the other CCD's cache. The idea is Universal x86 Tuning Utility's CCD affinity
    // (Services/CpuAffinityUtility.cs), but only for games and with CPU sets instead of an affinity mask: Windows prefers these
    // cores, the game still sees all of them, and the right it needs (PROCESS_SET_LIMITED_INFORMATION) is a small one.
    // The assignment lives in the process: it ends with the game, and RogControl takes it back when the setting changes.
    public static class GameCcd
    {
        const uint QueryLimited = 0x1000, SetLimited = 0x2000;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetProcessDefaultCpuSets(IntPtr h, uint[] ids, uint count);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessDefaultCpuSets(IntPtr h, uint[] ids, uint count, out uint required);

        // What was done with a process. Created tells a new process with a reused id from the old one.
        sealed class Seen { public long Created; public bool Ours; public int Choice; }

        static readonly object Gate = new object();
        static readonly Dictionary<int, Seen> Games = new Dictionary<int, Seen>();
        static int _choice;
        static bool? _dry;

        // In the window's language; the log gets the English text.
        public static string Status { get { return _status.Length == 0 ? "" : Loc.F(_status, _values); } }
        static string _status = "";
        static object[] _values = new object[0];

        // Returns the English text.
        static string Say(string text, params object[] values)
        {
            _values = values;
            _status = text;
            return string.Format(text, values);
        }

        // The choice exists only where Windows reports several CCDs and which cores are in them.
        public static bool Available { get { return CpuTopology.LayoutKnown && CpuTopology.Ccds.Count > 1; } }

        // Engine tick (pool thread). choice: 0 leave games alone, 1 the first CCD, 2 the second one, ...
        public static void Tick(int choice, IList<int> pids, bool dry)
        {
            lock (Gate)
            {
                if (!Available || !CcdRules.Valid(choice, CpuTopology.Ccds.Count)) choice = 0;
                pids = pids ?? new List<int>();
                // Another choice, or dry run switched: look at the games again. Games that were given a CCD stay listed until it is taken back.
                if (choice != _choice || _dry != dry)
                {
                    foreach (int k in Games.Where(g => !g.Value.Ours).Select(g => g.Key).ToList()) Games.Remove(k);
                    _choice = choice;
                    _dry = dry;
                    Say("");
                }
                // Mostly games that ended; one that only no longer counts as a game may use all cores again. Dry run takes every
                // game back: that only undoes RogControl's own change.
                ReleaseLocked(g => dry || g.Value.Choice != choice || !pids.Contains(g.Key));
                foreach (int k in Games.Where(g => !g.Value.Ours && !pids.Contains(g.Key)).Select(g => g.Key).ToList()) Games.Remove(k);
                if (Games.Count == 0) Say("");
                if (choice == 0) return;
                foreach (int pid in pids) One(pid, choice, dry);
            }
        }

        static string Name(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; } catch { return "process " + pid; }
        }

        static void One(int pid, int choice, bool dry)
        {
            IntPtr h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) return;
            long created, a, b, c;
            bool ok;
            uint has = 0;
            try
            {
                ok = GetProcessTimes(h, out created, out a, out b, out c);
                if (ok) GetProcessDefaultCpuSets(h, null, 0, out has);
            }
            finally { CloseHandle(h); }
            Seen s;
            if (!ok || (Games.TryGetValue(pid, out s) && s.Created == created)) return;
            // One try per game: an anti-cheat that refuses would refuse again.
            Games[pid] = s = new Seen { Created = created, Choice = choice };
            string name = Name(pid), where = "CCD " + (choice - 1);
            if (has > 0) { Log.Info("Games on one CCD: " + Say("{0} already has its own choice of cores, so it is left alone.", name)); return; }
            if (dry) { Say("Dry run: would keep {0} on {1}.", name, where); Log.Info("[DRYRUN] Would keep " + name + " on " + where); return; }
            var cpus = CpuTopology.Cores.Where(x => x.Ccd == choice - 1).SelectMany(x => x.Threads).ToList();
            var ids = PreferredCores.CpuSetIds();
            var want = cpus.Where(ids.ContainsKey).Select(x => ids[x]).ToArray();
            if (want.Length == 0 || want.Length != cpus.Count) { Log.Warn("Games on one CCD: " + Say("Windows did not report its CPU sets, so games are left alone.")); return; }
            string error = Set(pid, created, want);
            s.Ours = error == null;
            if (s.Ours) Log.Info("Games on one CCD: " + Say("{0} runs on {1}.", name, where));
            else Log.Warn("Games on one CCD: " + Say("{0} could not be kept on {1} ({2}). Some anti-cheat programs do not allow it; the game runs as before.", name, where, error));
        }

        // ids null takes the assignment back. Returns why it failed, or null.
        static string Set(int pid, long created, uint[] ids)
        {
            IntPtr h = OpenProcess(QueryLimited | SetLimited, false, pid);
            if (h == IntPtr.Zero) return new Win32Exception(Marshal.GetLastWin32Error()).Message;
            try
            {
                long at, a, b, c;
                if (!GetProcessTimes(h, out at, out a, out b, out c) || at != created) return "it has ended";
                return SetProcessDefaultCpuSets(h, ids, ids == null ? 0 : (uint)ids.Length) ? null : new Win32Exception(Marshal.GetLastWin32Error()).Message;
            }
            finally { CloseHandle(h); }
        }

        static void ReleaseLocked(Func<KeyValuePair<int, Seen>, bool> which)
        {
            foreach (var g in Games.Where(x => x.Value.Ours).Where(which).ToList())
            {
                string error = Set(g.Key, g.Value.Created, null);
                Games.Remove(g.Key);
                if (error == null) Log.Info("Game " + Name(g.Key) + " may use all cores again");
                else Log.Debug("Cores of process " + g.Key + " not given back: " + error);
            }
        }

        // At exit and from 'Hand control back to Windows': running games may use every core again.
        public static void Release() { lock (Gate) { ReleaseLocked(g => true); Games.Clear(); } }
    }
}
