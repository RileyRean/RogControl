using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RogControl.Services
{
    // Remembers the Windows CPU boost values found at start (active plan and every power-mode overlay)
    // and puts them back at exit, so RogControl can never leave boost switched off behind it.
    // The saved file is kept until a restore succeeds, so a crash does not lose the original values. It also says whether
    // RogControl has written boost since the values were saved; when it has not, the next start saves the values again,
    // so a file from a dry-run session cannot restore old values months later.
    public static class BoostGuard
    {
        static readonly string[] Schemes = { "SCHEME_CURRENT", "OVERLAY_SCHEME_MIN", "OVERLAY_SCHEME_NONE", "OVERLAY_SCHEME_HIGH", "OVERLAY_SCHEME_MAX" };
        static readonly object Gate = new object();
        // The file already says Written in this session.
        static bool _marked;
        // Restores that did not finish since RogControl's last write; Undo stops after PowerRules.BoostTries of them.
        static int _tries;

        static string FilePath { get { return System.IO.Path.Combine(Log.Dir, "boost-original.json"); } }

        class Snapshot
        {
            public Dictionary<string, int[]> Values { get; set; }
            public bool Written { get; set; }
        }

        static int[] Read(string scheme) { return PowerNative.Read(scheme, "SUB_PROCESSOR", "PERFBOOSTMODE"); }

        static bool Write(string scheme, int ac, int dc)
        {
            string o;
            int c1 = Proc.Run("powercfg", "/setacvalueindex " + scheme + " SUB_PROCESSOR PERFBOOSTMODE " + ac, out o);
            int c2 = Proc.Run("powercfg", "/setdcvalueindex " + scheme + " SUB_PROCESSOR PERFBOOSTMODE " + dc, out o);
            return c1 == 0 && c2 == 0;
        }

        // null when there is no file. legacy = a file from an older version (values only, no Written flag).
        static Snapshot Load(out bool legacy)
        {
            legacy = false;
            if (!File.Exists(FilePath)) return null;
            string json = File.ReadAllText(FilePath);
            var snap = JsonSerializer.Deserialize<Snapshot>(json);
            if (snap != null && snap.Values != null) return snap;
            var values = JsonSerializer.Deserialize<Dictionary<string, int[]>>(json);
            if (values == null) return null;
            legacy = true;
            return new Snapshot { Values = values, Written = true };
        }

        static void Save(Snapshot snap)
        {
            Directory.CreateDirectory(Log.Dir);
            ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(snap));
        }

        // Reads the current values (boost disabled is stored as Enabled). null when Windows answers nothing.
        static Snapshot Take(List<string> notes)
        {
            var saved = new Dictionary<string, int[]>();
            foreach (var sch in Schemes)
            {
                var v = Read(sch);
                if (v == null) continue;
                if (v[0] == 0 || v[1] == 0)
                {
                    notes.Add(sch + " had boost disabled (" + v[0] + "/" + v[1] + ")");
                    if (v[0] == 0) v[0] = 1;
                    if (v[1] == 0) v[1] = 1;
                }
                saved[sch] = v;
            }
            return saved.Count == 0 ? null : new Snapshot { Values = saved };
        }

        public static void SnapshotIfNeeded()
        {
            lock (Gate)
            {
                try
                {
                    bool legacy;
                    var old = Load(out legacy);
                    if (old != null)
                    {
                        // An old-format file is kept while boost is off somewhere: that may be a Silent value left by a crash.
                        bool keep = legacy ? AnyDisabled() : old.Written;
                        if (keep) { Log.Debug("Original boost values were saved by an earlier run that changed boost; kept for the restore"); return; }
                    }
                    var notes = new List<string>();
                    var snap = Take(notes);
                    if (snap == null) return;
                    Save(snap);
                    _marked = false;
                    if (notes.Count > 0) Log.Warn("Windows had CPU boost disabled at start: " + string.Join("; ", notes) + ". It is stored as Enabled (1) for the restore at exit. Use the tray item 'Reset CPU boost to Enabled' to fix it right now.");
                    else Log.Info(old != null ? "Saved the Windows boost values again (the earlier run changed no boost)" : "Saved the original Windows boost values (restored at exit)");
                }
                catch (Exception ex) { Log.Warn("Could not save the original boost values: " + ex.Message); }
            }
        }

        static bool AnyDisabled()
        {
            foreach (var sch in Schemes)
            {
                var v = Read(sch);
                if (v != null && (v[0] == 0 || v[1] == 0)) return true;
            }
            return false;
        }

        // Called by PowerManager.Apply before it writes boost (not in dry run): the file then says the values must be restored.
        public static void BeforeWrite()
        {
            lock (Gate)
            {
                _tries = 0;
                if (_marked) return;
                try
                {
                    bool legacy;
                    var snap = Load(out legacy) ?? Take(new List<string>());
                    if (snap == null) return;
                    snap.Written = true;
                    Save(snap);
                    _marked = true;
                }
                catch (Exception ex) { Log.Warn("Could not mark the saved boost values: " + ex.Message); }
            }
        }

        // Writes the saved values back. deleteFile: at exit and for 'Hand control back to Windows'; otherwise the file is
        // kept (marked as not written) for a later restore. null when there is nothing saved.
        static string RestoreCore(bool deleteFile)
        {
            lock (Gate)
            {
                bool legacy;
                var snap = Load(out legacy);
                if (snap == null) return null;
                _tries++;
                int ok = 0, fail = 0;
                foreach (var kv in snap.Values)
                {
                    if (kv.Value == null || kv.Value.Length < 2) continue;
                    // Some schemes refuse every write; with the saved value in place nothing is owed.
                    bool written = Write(kv.Key, kv.Value[0], kv.Value[1]);
                    if (PowerRules.BoostBack(written, kv.Value, written ? null : Read(kv.Key))) ok++; else fail++;
                }
                string o;
                Proc.Run("powercfg", "/setactive SCHEME_CURRENT", out o);
                if (fail == 0)
                {
                    if (deleteFile) File.Delete(FilePath);
                    else { snap.Written = false; Save(snap); }
                    _marked = false;
                    _tries = 0;
                }
                return ok + " ok, " + fail + " failed";
            }
        }

        // Also in dry run: appliedAnything is only true when boost may really have been written in this session. _tries: an
        // earlier restore did not finish.
        public static void RestoreOnExit(bool appliedAnything)
        {
            if (!appliedAnything && _tries == 0) return;
            try
            {
                string r = RestoreCore(true);
                if (r != null) Log.Info("Original Windows boost values restored at exit (" + r + ")");
            }
            catch (Exception ex) { Log.Warn("Boost restore at exit failed: " + ex.Message); }
        }

        // The power mode leaves boost alone (or dry run is on) and RogControl wrote it earlier: the saved values go back. Not
        // during the boost comparison, which puts its own values back; the power mode is applied again after it.
        public static void Undo()
        {
            lock (Gate)
            {
                try
                {
                    if (File.Exists(TestPath)) return;
                    bool legacy;
                    var snap = Load(out legacy);
                    if (snap == null || !snap.Written || _tries >= PowerRules.BoostTries) return;
                    Log.Info("CPU boost is not set by this power mode (or dry run is on): your own Windows values are put back (" + RestoreCore(false) + ")");
                    if (_tries >= PowerRules.BoostTries) Log.Warn("Windows does not take all of your boost values back; the next try is when RogControl ends");
                }
                catch (Exception ex) { Log.Warn("Boost values not put back: " + ex.Message); }
            }
        }

        // Used when the power manager is switched off: restores the saved values and keeps them for the exit.
        public static string RestoreKeep()
        {
            try
            {
                string r = RestoreCore(false);
                return r == null ? "CPU boost: no saved values" : "CPU boost: original Windows values restored (" + r + ")";
            }
            catch (Exception ex) { return "CPU boost: restore failed (" + ex.Message + ")"; }
        }

        // Used by 'Hand control back to Windows': restores the saved values when they exist, otherwise sets Enabled (1).
        public static string RestoreNow()
        {
            try
            {
                string r = RestoreCore(true);
                if (r != null) return "CPU boost: original Windows values restored (" + r + ")";
                return "CPU boost: no saved values, " + ResetToEnabled(false);
            }
            catch (Exception ex) { return "CPU boost: failed (" + ex.Message + ")"; }
        }

        // ---------- the boost comparison (Services/BoostTest.cs) ----------
        // The values from right before it, in their own file until they are back: a crash or a killed process during the
        // comparison must not leave boost switched off, and must not end up in the snapshot above.

        static string TestPath { get { return System.IO.Path.Combine(Log.Dir, "boost-test.json"); } }

        // False when Windows gives no values: then nothing may be changed.
        public static bool BeginTest()
        {
            lock (Gate)
            {
                var v = new Dictionary<string, int[]>();
                // Writing the same value back shows which schemes take one (OVERLAY_SCHEME_NONE may not).
                foreach (var sch in Schemes) { var x = Read(sch); if (x != null && Write(sch, x[0], x[1])) v[sch] = x; }
                if (!v.ContainsKey("SCHEME_CURRENT")) return false;
                Directory.CreateDirectory(Log.Dir);
                ConfigService.WriteAtomic(TestPath, JsonSerializer.Serialize(v));
                return true;
            }
        }

        // Writes only where BeginTest could read and write a value, so that everything can be put back.
        public static bool SetTest(int mode)
        {
            lock (Gate)
            {
                var v = LoadTest();
                if (v == null) return false;
                foreach (var sch in v.Keys) Write(sch, mode, mode);
                string o;
                Proc.Run("powercfg", "/setactive SCHEME_CURRENT", out o);
            }
            return TestHolds(mode);
        }

        public static bool TestHolds(int mode)
        {
            lock (Gate)
            {
                var v = LoadTest();
                if (v == null) return false;
                foreach (var sch in v.Keys) { var x = Read(sch); if (x == null || x[0] != mode || x[1] != mode) return false; }
                return true;
            }
        }

        static Dictionary<string, int[]> LoadTest()
        {
            return File.Exists(TestPath) ? JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(TestPath)) : null;
        }

        // Puts the values back; does nothing when that is done already. Also in dry run: it only undoes RogControl's own change
        // (AI_README rule 3). The file stays when a write fails, for another try at the next start.
        public static void EndTest()
        {
            lock (Gate)
            {
                try
                {
                    var v = LoadTest();
                    if (v == null) return;
                    int fail = 0;
                    foreach (var kv in v) if (kv.Value == null || kv.Value.Length < 2 || !Write(kv.Key, kv.Value[0], kv.Value[1])) fail++;
                    string o;
                    Proc.Run("powercfg", "/setactive SCHEME_CURRENT", out o);
                    if (fail == 0) File.Delete(TestPath);
                    if (fail == 0) Log.Info("CPU boost comparison: the boost values from before are back");
                    else Log.Warn("CPU boost comparison: " + fail + " boost value(s) could not be put back. The tray item 'Reset CPU boost to Enabled' sets them to Enabled.");
                }
                catch (Exception ex) { Log.Warn("CPU boost comparison: the boost values could not be put back: " + ex.Message); }
            }
        }

        // At start, before SnapshotIfNeeded: the last session ended during a comparison.
        public static void RecoverTest()
        {
            if (!File.Exists(TestPath)) return;
            Log.Info("RogControl ended during a CPU boost comparison; putting the boost values from before back");
            EndTest();
        }

        // Sets boost to Enabled (1) in the active plan and in every power mode. Used by the tray item.
        public static string ResetToEnabled(bool dry)
        {
            if (dry)
            {
                Log.Info("[DRYRUN] Would set CPU boost to Enabled (1) in the active plan and every power mode");
                return "Dry run: nothing written";
            }
            int ok = 0, fail = 0;
            foreach (var sch in Schemes) { if (Write(sch, 1, 1)) ok++; else fail++; }
            string o;
            Proc.Run("powercfg", "/setactive SCHEME_CURRENT", out o);
            string r = "CPU boost set to Enabled (1) in " + ok + " place(s)" + (fail > 0 ? ", " + fail + " failed" : "");
            Log.Info(r);
            return r;
        }
    }
}
