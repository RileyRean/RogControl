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
                int ok = 0, fail = 0;
                foreach (var kv in snap.Values)
                {
                    if (kv.Value == null || kv.Value.Length < 2) continue;
                    if (Write(kv.Key, kv.Value[0], kv.Value[1])) ok++; else fail++;
                }
                string o;
                Proc.Run("powercfg", "/setactive SCHEME_CURRENT", out o);
                if (fail == 0)
                {
                    if (deleteFile) File.Delete(FilePath);
                    else { snap.Written = false; Save(snap); }
                    _marked = false;
                }
                return ok + " ok, " + fail + " failed";
            }
        }

        public static void RestoreOnExit(bool dry, bool appliedAnything)
        {
            if (dry || !appliedAnything) return;
            try
            {
                string r = RestoreCore(true);
                if (r != null) Log.Info("Original Windows boost values restored at exit (" + r + ")");
            }
            catch (Exception ex) { Log.Warn("Boost restore at exit failed: " + ex.Message); }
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
