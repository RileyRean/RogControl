using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RogControl.Services
{
    // Remembers the Windows CPU boost values found at start (active plan and every power-mode overlay)
    // and puts them back at exit, so RogControl can never leave boost switched off behind it.
    // The saved file is kept until a restore succeeds, so a crash does not lose the original values.
    public static class BoostGuard
    {
        static readonly string[] Schemes = { "SCHEME_CURRENT", "OVERLAY_SCHEME_MIN", "OVERLAY_SCHEME_NONE", "OVERLAY_SCHEME_HIGH", "OVERLAY_SCHEME_MAX" };
        static readonly Regex HexValue = new Regex("0x[0-9a-fA-F]{8}");

        static string FilePath { get { return System.IO.Path.Combine(Log.Dir, "boost-original.json"); } }

        static int ToInt(string hex) { return unchecked((int)Convert.ToUInt32(hex.Substring(2), 16)); }

        static int[] Read(string scheme)
        {
            string o;
            int c = Proc.Run("powercfg", "/query " + scheme + " SUB_PROCESSOR PERFBOOSTMODE", out o, 6000);
            if (c != 0) return null;
            var m = HexValue.Matches(o);
            if (m.Count < 2) return null;
            return new[] { ToInt(m[m.Count - 2].Value), ToInt(m[m.Count - 1].Value) };
        }

        static bool Write(string scheme, int ac, int dc)
        {
            string o;
            int c1 = Proc.Run("powercfg", "/setacvalueindex " + scheme + " SUB_PROCESSOR PERFBOOSTMODE " + ac, out o);
            int c2 = Proc.Run("powercfg", "/setdcvalueindex " + scheme + " SUB_PROCESSOR PERFBOOSTMODE " + dc, out o);
            return c1 == 0 && c2 == 0;
        }

        public static void SnapshotIfNeeded()
        {
            try
            {
                if (File.Exists(FilePath)) { Log.Debug("Original boost values were already saved by an earlier run"); return; }
                var saved = new Dictionary<string, int[]>();
                var notes = new List<string>();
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
                if (saved.Count == 0) return;
                Directory.CreateDirectory(Log.Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(saved));
                if (notes.Count > 0) Log.Warn("Windows had CPU boost disabled at start: " + string.Join("; ", notes) + ". It is stored as Enabled (1) for the restore at exit. Use the tray item 'Reset CPU boost to Enabled' to fix it right now.");
                else Log.Info("Saved the original Windows boost values (restored at exit)");
            }
            catch (Exception ex) { Log.Warn("Could not save the original boost values: " + ex.Message); }
        }

        public static void RestoreOnExit(bool dry, bool appliedAnything)
        {
            if (dry || !appliedAnything) return;
            try
            {
                if (!File.Exists(FilePath)) return;
                var saved = JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(FilePath));
                if (saved == null) return;
                int ok = 0, fail = 0;
                foreach (var kv in saved)
                {
                    if (kv.Value == null || kv.Value.Length < 2) continue;
                    if (Write(kv.Key, kv.Value[0], kv.Value[1])) ok++; else fail++;
                }
                string o;
                Proc.Run("powercfg", "/setactive SCHEME_CURRENT", out o);
                if (fail == 0) File.Delete(FilePath);
                Log.Info("Original Windows boost values restored at exit (" + ok + " ok, " + fail + " failed)");
            }
            catch (Exception ex) { Log.Warn("Boost restore at exit failed: " + ex.Message); }
        }

        // Used by 'Hand control back to Windows': restores the saved values when they exist, otherwise sets Enabled (1).
        public static string RestoreNow()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    RestoreOnExit(false, true);
                    return "CPU boost: original Windows values restored";
                }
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
