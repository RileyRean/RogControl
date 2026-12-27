using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace RogControl.Services
{
    // The only writer of the Windows power mode. Remembers the mode from before RogControl's first change, for plugged in and
    // battery (Windows keeps one for each), in power-mode-original.json, so a crash does not turn RogControl's mode into 'the
    // mode from before'. Which one goes back says ModeMemory (Services/PowerRules.cs). PutBack only undoes RogControl's own
    // change, so it also runs in dry run.
    public static class WindowsMode
    {
        static readonly object Gate = new object();
        static ModeMemory _m;
        // The mode from before is or was known in this session.
        static bool _known;
        // RogControl ends: no more writes, also from a tick that is still running.
        static bool _closed;

        static string FilePath { get { return Path.Combine(Log.Dir, "power-mode-original.json"); } }

        static void Load()
        {
            if (_m != null) return;
            _m = new ModeMemory();
            try
            {
                if (!File.Exists(FilePath)) return;
                var d = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(FilePath));
                foreach (var kv in d.Where(x => x.Value != null && x.Value.Length == 2 && x.Value.All(v => v != null))) _m.Slots[kv.Key] = kv.Value;
                _known = _m.Slots.Count > 0;
            }
            catch (Exception ex) { Log.Warn("The Windows power mode from before RogControl's change is not readable: " + ex.Message); }
        }

        static void Save(string before)
        {
            string now = JsonSerializer.Serialize(_m.Slots);
            if (now == before) return;
            try
            {
                if (_m.Slots.Count > 0) ConfigService.WriteAtomic(FilePath, now);
                else File.Delete(FilePath);
            }
            catch (Exception ex) { Log.Warn("The Windows power mode from before RogControl's change was not saved: " + ex.Message); }
        }

        static string Key(bool pluggedIn) { return pluggedIn ? "plugged in" : "battery"; }

        // The mode chosen for this power source; where Windows does not tell, the one in effect, which belongs to the source in use.
        static string Chosen(bool pluggedIn, bool inUse) { return PowerNative.ChosenMode(pluggedIn) ?? (inUse ? PowerNative.ModeInEffect() : null); }

        // overlay: a powercfg alias (AppSettings.SaverOverlay and so on). Returns powercfg's exit code. The caller checks dry run.
        public static int Set(string overlay, out string output)
        {
            lock (Gate)
            {
                output = "";
                if (_closed) return 0;
                Load();
                string saved = JsonSerializer.Serialize(_m.Slots);
                bool ac = PowerNative.PluggedIn;
                string now = Chosen(ac, true), other = Chosen(!ac, false), target = PowerNative.ModeId(overlay);
                string[] had;
                _m.Slots.TryGetValue(Key(ac), out had);
                // Before the write, so a crash between the two leaves a note.
                if (now != null) { _known = true; _m.Changed(Key(ac), now, target); Save(saved); }
                int c = Proc.Run("powercfg", "/overlaysetactive " + overlay, out output);
                saved = JsonSerializer.Serialize(_m.Slots);
                if (c != 0)
                {
                    if (had != null) _m.Slots[Key(ac)] = had; else _m.Slots.Remove(Key(ac));
                }
                else
                {
                    string after = Chosen(ac, true), otherAfter = Chosen(!ac, false);
                    // Windows may take another mode than the one asked for.
                    if (after != null && after != now && after != target) _m.Took(Key(ac), after);
                    if (other != null && otherAfter != null && otherAfter != other) _m.Changed(Key(!ac), other, otherAfter);
                }
                Save(saved);
                return c;
            }
        }

        // Puts back the mode from before, but only where Windows still has RogControl's. unknownBalanced: Balanced when the mode
        // from before was never known. ending: nothing is written after this. text: what happened, null = nothing to do.
        // locked: Windows did not take it because energy saver is on. False while a mode is still owed.
        public static bool PutBack(bool unknownBalanced, bool ending, out string text, out bool locked)
        {
            lock (Gate)
            {
                text = null; locked = false;
                if (ending) _closed = true;
                Load();
                string saved = JsonSerializer.Serialize(_m.Slots);
                bool ac = PowerNative.PluggedIn, ok = true;
                if (!_known && unknownBalanced)
                {
                    ok = Send(ac, true, ModeMemory.Balanced, out locked);
                    text = "Windows power mode Balanced (the one from before is not known)" + (ok ? "" : locked ? Locked : " FAILED (see the log)");
                    if (ok) _known = true;
                    return ok;
                }
                foreach (bool source in new[] { ac, !ac })
                {
                    if (!_m.Slots.ContainsKey(Key(source))) continue;
                    string back = _m.Back(Key(source), PowerNative.ChosenMode(source), source == ac ? PowerNative.ModeInEffect() : null);
                    string line;
                    if (back == null)
                    {
                        _m.Slots.Remove(Key(source));
                        line = "left as it is, because it was changed after RogControl set it";
                    }
                    else
                    {
                        bool lockedNow, done = Send(source, source == ac, back, out lockedNow);
                        locked |= lockedNow;
                        ok &= done;
                        line = PowerNative.ModeName(back) + (done ? " is back" : lockedNow ? Locked : " NOT put back" + (source == ac ? " (see the log)" : ": this Windows version changes it only while the laptop runs from it"));
                        if (done) _m.Slots.Remove(Key(source));
                    }
                    text = (text == null ? "Windows power mode, " : text + "; ") + Key(source) + ": " + line;
                }
                Save(saved);
                return ok;
            }
        }

        const string Locked = " NOT put back: energy saver is on, and Windows locks the power mode meanwhile";

        static bool Send(bool pluggedIn, bool inUse, string id, out bool locked)
        {
            locked = inUse && PowerNative.EnergySaverOn() == true;
            if (inUse && !locked)
            {
                string o;
                int c = Proc.Run("powercfg", "/overlaysetactive " + PowerNative.ModeAlias(id), out o);
                if (c != 0) Log.Warn("powercfg /overlaysetactive " + PowerNative.ModeAlias(id) + " failed (" + c + "): " + o);
                return c == 0;
            }
            // Windows 11 can store the choice for either source, also while something else decides which mode is in effect.
            if (!PowerNative.SetChosenMode(pluggedIn, id) || PowerNative.ChosenMode(pluggedIn) != id) return false;
            locked = false;
            return true;
        }
    }

    // The writer of the ASUS firmware mode for the power modes (setting FirmwareModeEnabled). Remembers the mode from before the
    // first write in asus-mode-original.json. What the firmware reports is used only when it has followed RogControl's writes
    // (ReadbackRules.ModeBack), because the G614PW reports 3 in every mode; otherwise Balanced goes back.
    public static class AsusMode
    {
        public sealed class Note
        {
            public int Before { get; set; }
            public int Set { get; set; }
            // Whether the reading followed the writes so far; null = no write has shown it yet.
            public bool? Follows { get; set; }
        }

        static readonly object Gate = new object();
        static Note _note;
        static bool _read, _closed;

        static string FilePath { get { return Path.Combine(Log.Dir, "asus-mode-original.json"); } }

        static void Load()
        {
            if (_read) return;
            _read = true;
            if (!File.Exists(FilePath)) return;
            try { _note = JsonSerializer.Deserialize<Note>(File.ReadAllText(FilePath)); }
            catch (Exception ex) { Log.Warn("The ASUS mode from before RogControl's change is not readable: " + ex.Message); }
            // Not readable: RogControl changed it, from an unknown mode.
            if (_note == null) _note = new Note { Before = -1, Set = -1, Follows = false };
        }

        static void Save()
        {
            try
            {
                if (_note != null) ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(_note));
                else File.Delete(FilePath);
            }
            catch (Exception ex) { Log.Warn("The ASUS mode from before RogControl's change was not saved: " + ex.Message); }
        }

        // Returns the firmware's answer (1 = accepted). was, now: what it reported before and after. The caller checks dry run.
        public static int Set(AsusAcpi acpi, int mode, out int was, out int now)
        {
            lock (Gate)
            {
                was = now = acpi.GetMode();
                // Already there, or RogControl ends.
                if (was == mode || _closed) return 1;
                Load();
                var old = _note;
                bool changed = old != null && ReadbackRules.ModeChangedSince(was, old.Set, old.Follows);
                _note = new Note { Before = old == null || changed ? was : old.Before, Set = mode, Follows = old == null ? null : old.Follows };
                Save();
                int r = acpi.SetMode(mode);
                now = acpi.GetMode();
                if (r == 1) _note.Follows = ReadbackRules.Follows(_note.Follows, now, mode);
                else _note = old;
                Save();
                return r;
            }
        }

        // Undoes RogControl's own write, so also in dry run. text: what happened, null = nothing to do. False while it is owed.
        public static bool PutBack(AsusAcpi acpi, bool ending, out string text)
        {
            lock (Gate)
            {
                text = null;
                if (ending) _closed = true;
                Load();
                if (_note == null) return true;
                if (!acpi.TryOpen()) { text = "ASUS firmware mode NOT put back: the ASUS firmware could not be opened"; return false; }
                int now = acpi.GetMode();
                if (ReadbackRules.ModeChangedSince(now, _note.Set, _note.Follows)) text = "ASUS firmware mode left as it is (" + now + "), because it was changed after RogControl set it";
                else
                {
                    int back = ReadbackRules.ModeBack(_note.Before, _note.Follows);
                    int r = acpi.SetMode(back);
                    if (r != 1) r = acpi.SetMode(back);
                    text = "ASUS firmware mode " + (back == 2 ? "Silent" : back == 1 ? "Turbo" : "Balanced") + (r == 1 ? " is back" : " NOT put back (result " + r + ")")
                        + (_note.Follows == true && _note.Before == back ? "" : "; the laptop does not say reliably which mode it had before");
                    if (r != 1) return false;
                }
                _note = null;
                Save();
                return true;
            }
        }
    }
}
