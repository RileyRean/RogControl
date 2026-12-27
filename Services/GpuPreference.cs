using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;
using RogControl.Models;

namespace RogControl.Services
{
    // Windows per-app graphics preference for the games RogControl detects (setting GameGpuPreference).
    // Windows keeps it in HKCU\Software\Microsoft\DirectX\UserGpuPreferences: value name = full path of the exe, data =
    // options separated by ';', where GpuPreference=0 is 'Let Windows decide', 1 'Power saving' (AMD graphics) and 2
    // 'High performance' (NVIDIA; without one, the faster GPU Windows picks). It is the same value Settings > System > Display > Graphics writes. A game reads it when
    // it starts, so a change counts from the game's next start. Other options in the value (for example
    // SwapEffectUpgradeEnable=1 from 'Optimizations for windowed games') are kept.
    // The app runs elevated with the logged-on user's account, so HKCU is that user's hive (VrrService writes the same key).
    // What RogControl wrote and the value before it are kept in gpu-preference-original.json in the admin-only data folder,
    // so turning the setting off, 'Hand control back to Windows' or the next start after a crash put the old values back.
    // A value the user changed after RogControl wrote it is left as the user set it (no fighting with Windows Settings).
    public static class GpuPreference
    {
        const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        const string Option = "GpuPreference";
        const string HighPerformance = "2";

        public sealed class Entry
        {
            // The data before RogControl's write; null = there was no value.
            public string Previous { get; set; }
            public string Written { get; set; } = "";
        }

        static readonly object Gate = new object();
        // Paths already checked this session (each game is looked at once per session; a later change by the user is kept).
        static readonly HashSet<string> Checked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> DryLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Names what 'High performance' means on this PC.
        static string Gpu { get { return GpuAdapters.Now.Nvidia == Support.No ? "faster" : "NVIDIA"; } }
        static DateTime _retryAt = DateTime.MinValue;
        static bool? _lastDry;
        public static string Status { get; private set; } = "";
        public static event Action Changed;

        static string FilePath { get { return Path.Combine(Log.Dir, "gpu-preference-original.json"); } }

        public static bool HasRecords { get { return File.Exists(FilePath); } }

        // Throws when the file is there but cannot be read now: it holds the user's own values, so it is never taken for empty
        // (which would delete or replace it). A damaged one will never be readable: it is moved aside and the record starts again.
        static Dictionary<string, Entry> Load(out bool damaged)
        {
            damaged = false;
            if (!File.Exists(FilePath)) return new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Entry> d;
            try { d = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)); }
            catch (JsonException ex)
            {
                try { File.Move(FilePath, FilePath + ".unread", true); }
                catch (Exception mv) { throw new IOException("gpu-preference-original.json is damaged and could not be moved aside (" + mv.Message + ")", mv); }
                damaged = true;
                Log.Warn("gpu-preference-original.json is damaged (" + ex.Message + "). It is kept as gpu-preference-original.json.unread; the graphics preferences written so far stay as they are.");
                return new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) { throw new IOException("gpu-preference-original.json is not readable and was kept (" + ex.Message + ")", ex); }
            if (d == null) throw new IOException("gpu-preference-original.json is empty and was kept");
            return new Dictionary<string, Entry>(d, StringComparer.OrdinalIgnoreCase);
        }

        static void Save(Dictionary<string, Entry> d)
        {
            if (d.Count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
            ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
        }

        static void Raise(string status)
        {
            Status = status;
            var h = Changed;
            if (h != null) h();
        }

        static List<string> Parts(string raw)
        {
            return (raw ?? "").Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        static bool IsHigh(string raw)
        {
            return Parts(raw).Any(p => p.StartsWith(Option + "=", StringComparison.OrdinalIgnoreCase) && p.Substring(Option.Length + 1).Trim() == HighPerformance);
        }

        // The data with GpuPreference=2, other options kept in their order.
        public static string Merge(string raw)
        {
            var parts = Parts(raw);
            int i = parts.FindIndex(p => p.StartsWith(Option + "=", StringComparison.OrdinalIgnoreCase));
            string want = Option + "=" + HighPerformance;
            if (i >= 0)
            {
                parts[i] = want;
                // Only one GpuPreference option.
                for (int j = parts.Count - 1; j > i; j--) if (parts[j].StartsWith(Option + "=", StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(j);
            }
            else parts.Insert(0, want);
            return string.Join(";", parts) + ";";
        }

        // A full, local path of an .exe; anything else is skipped.
        static bool Usable(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 1000) return false;
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            try { return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal); }
            catch { return false; }
        }

        // The value name Windows already uses for this path (case may differ), or the path itself.
        static string NameIn(RegistryKey k, string path)
        {
            if (k == null) return path;
            foreach (var n in k.GetValueNames()) if (string.Equals(n, path, StringComparison.OrdinalIgnoreCase)) return n;
            return path;
        }

        // Engine tick (pool thread): with the setting on, each detected game gets 'High performance' once per session;
        // with it off, what RogControl wrote is put back (also in dry run: it undoes RogControl's own write).
        public static void Tick(AppSettings s, IList<string> gamePaths, bool dry)
        {
            if (!s.GameGpuPreference)
            {
                // A failed restore is tried again at most every 10 minutes.
                if (HasRecords && DateTime.UtcNow >= _retryAt)
                {
                    string r = Restore("the setting is off");
                    _retryAt = r.Contains("FAILED") ? DateTime.UtcNow.AddMinutes(10) : DateTime.MinValue;
                }
                lock (Gate) { Checked.Clear(); DryLogged.Clear(); }
                return;
            }
            // Dry run switched: look at every game again (a dry-run look did not write).
            lock (Gate) { if (_lastDry != dry) { _lastDry = dry; Checked.Clear(); } }
            if (gamePaths == null || gamePaths.Count == 0) return;
            foreach (var path in gamePaths)
            {
                if (!Usable(path)) continue;
                lock (Gate)
                {
                    if (Checked.Contains(path)) continue;
                    try { ApplyOne(path, dry); }
                    catch (Exception ex)
                    {
                        Checked.Add(path);
                        Log.Warn("GPU preference for " + path + " not set: " + ex.Message);
                        Raise("Could not set the GPU preference for " + Path.GetFileName(path) + ": " + ex.Message);
                    }
                }
            }
        }

        static void ApplyOne(string path, bool dry)
        {
            string name, cur;
            using (var k = Registry.CurrentUser.OpenSubKey(KeyPath))
            {
                name = NameIn(k, path);
                cur = k != null ? k.GetValue(name) as string : null;
            }
            var rec = Load(out _);
            Entry ours;
            bool had = rec.TryGetValue(name, out ours);
            if (IsHigh(cur))
            {
                Checked.Add(path);
                Raise(Path.GetFileName(path) + " already uses the " + Gpu + " GPU (High performance).");
                return;
            }
            if (had && !string.Equals(cur ?? "", ours.Written, StringComparison.Ordinal))
            {
                // Changed in Windows Settings after RogControl wrote it: the user's choice stays, and it is no longer RogControl's.
                Checked.Add(path);
                rec.Remove(name);
                Save(rec);
                Log.Info("GPU preference for " + name + " was changed outside RogControl (now '" + (cur ?? "not set") + "'); left as it is");
                // The record is gone, so the card's 'Hand control back to Windows' state changes too.
                Raise("The graphics preference of " + Path.GetFileName(path) + " was changed in Windows; your choice is kept and RogControl no longer manages it.");
                return;
            }
            string data = Merge(cur);
            if (dry)
            {
                if (DryLogged.Add(path)) Log.Info("[DRYRUN] Would set the Windows graphics preference of " + name + " to High performance (" + Gpu + "): '" + (cur ?? "not set") + "' -> '" + data + "'");
                Checked.Add(path);
                Raise("Dry run: would set High performance for " + Path.GetFileName(path) + ".");
                return;
            }
            // Record first, so a crash between the two steps can still be undone.
            rec[name] = new Entry { Previous = had ? ours.Previous : cur, Written = data };
            Save(rec);
            using (var k = Registry.CurrentUser.CreateSubKey(KeyPath)) k.SetValue(name, data, RegistryValueKind.String);
            Checked.Add(path);
            Log.Info("Windows graphics preference of " + name + " set to High performance (" + Gpu + "): '" + (cur ?? "not set") + "' -> '" + data + "'. It counts from the game's next start.");
            Raise(Path.GetFileName(path) + " set to High performance (" + Gpu + "); it counts from the game's next start.");
        }

        // Puts back the values from before RogControl's writes. Allowed in dry run (undoes RogControl's own write; logged).
        public static string Restore(string why)
        {
            lock (Gate)
            {
                Dictionary<string, Entry> rec;
                bool damaged;
                try { rec = Load(out damaged); }
                catch (IOException ex)
                {
                    string bad = "GPU preferences for games: FAILED, " + ex.Message;
                    Log.Warn(bad);
                    Raise(bad + ".");
                    return bad;
                }
                if (damaged)
                {
                    const string lost = "GPU preferences for games: FAILED, the record was damaged. Check them in Windows Settings, System, Display, Graphics";
                    Raise(lost + ".");
                    return lost;
                }
                if (rec.Count == 0)
                {
                    try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
                    return "GPU preferences for games: not changed by RogControl";
                }
                int back = 0, kept = 0, failed = 0;
                var left = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in rec)
                {
                    try
                    {
                        using (var k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                        {
                            string cur = k != null ? k.GetValue(kv.Key) as string : null;
                            if (k == null || !string.Equals(cur ?? "", kv.Value.Written, StringComparison.Ordinal)) { kept++; continue; }
                            if (kv.Value.Previous == null) k.DeleteValue(kv.Key, false);
                            else k.SetValue(kv.Key, kv.Value.Previous, RegistryValueKind.String);
                            back++;
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        left[kv.Key] = kv.Value;
                        Log.Warn("GPU preference for " + kv.Key + " not restored: " + ex.Message);
                    }
                }
                try { Save(left); } catch (Exception ex) { Log.Warn("GPU preference record not updated: " + ex.Message); }
                Checked.Clear();
                DryLogged.Clear();
                string text = "GPU preferences for games: " + back + " put back" + (kept > 0 ? ", " + kept + " changed in Windows since and left as they are" : "")
                    + (failed > 0 ? ", " + failed + " FAILED (see the log)" : "");
                Log.Info(text + " (" + why + ")");
                Raise(text + ".");
                return text;
            }
        }
    }
}
