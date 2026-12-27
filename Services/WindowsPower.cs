using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace RogControl.Services
{
    // Settings of the active Windows power plan that the card 'Sleep and lid' switches (as in G-Helper, Mode/PowerNative.cs)
    // and the processor limits of the power modes.
    // Windows keeps them; RogControl only stores the values it found before its first write (windows-power-original.json), so
    // switching off or 'Hand control back to Windows' brings the user's own values back.
    public static class WindowsPower
    {
        // Names of PowerNative.Read, which are powercfg aliases too.
        public sealed class Item
        {
            public readonly string Sub, Setting;
            // Only for settings PowerNative does not know by name.
            public readonly string Id;
            public Item(string sub, string setting, string id = null) { Sub = sub; Setting = setting; Id = id; }
        }

        public static readonly Item LinkState = new Item("SUB_PCIEXPRESS", "ASPM");                 // 0 off, 1 moderate, 2 maximum savings
        public static readonly Item StandbyNetwork = new Item("SUB_NONE", "CONNECTIVITYINSTANDBY"); // 0 off, 1 on, 2 managed by Windows
        public static readonly Item HibernateAfter = new Item("SUB_SLEEP", "HIBERNATEIDLE");        // seconds, 0 never
        public static readonly Item Lid = new Item("SUB_BUTTONS", "LIDACTION");                     // 0 nothing, 1 sleep, 2 hibernate, 3 shut down

        // Processor limits per power mode (PowerManager), as in Universal x86 Tuning Utility (Scripts/WindowsProcessorPower.cs).
        // The second one of each pair is for the faster kind of cores on processors that have two kinds.
        public static readonly Item[] MaxClock = { new Item("SUB_PROCESSOR", "PROCFREQMAX"), new Item("SUB_PROCESSOR", "PROCFREQMAX1") }; // MHz, 0 no limit
        public static readonly Item[] MinCores = { new Item("SUB_PROCESSOR", "CPMINCORES"), new Item("SUB_PROCESSOR", "CPMINCORES1") };   // % never parked
        public static readonly Item[] MaxCores = { new Item("SUB_PROCESSOR", "CPMAXCORES"), new Item("SUB_PROCESSOR", "CPMAXCORES1") };   // % used at most
        // The CPU cap of PowerManager for the faster kind of cores (processor power efficiency class 1); the first kind has
        // PROCTHROTTLEMAX and PERFEPP. Ids: Microsoft, 'Processor power management options'.
        public static readonly Item MaxState1 = new Item("SUB_PROCESSOR", "PROCTHROTTLEMAX1", "bc5038f7-23e0-4960-96da-33abaf5935ed"); // %
        public static readonly Item Epp1 = new Item("SUB_PROCESSOR", "PERFEPP1", "36687f9e-e3a5-4dbf-b1dc-15eb381c6864");              // 0 performance .. 100 efficiency
        static Item[] CpuItems { get { return MaxClock.Concat(MinCores).Concat(MaxCores).Concat(new[] { MaxState1, Epp1 }).ToArray(); } }

        // Performance and efficiency cores in one processor.
        public static bool TwoKinds { get { return CpuTopology.Cores.Select(c => c.Kind).Distinct().Count() > 1; } }

        static readonly object Gate = new object();
        static string FilePath { get { return Path.Combine(Log.Dir, "windows-power-original.json"); } }

        // {plugged in, battery} or null.
        public static int[] Read(Item i) { return PowerNative.Read("SCHEME_CURRENT", i.Sub, i.Id ?? i.Setting); }

        // Key: "<plan> <setting>", value {plugged in, battery}.
        static Dictionary<string, int[]> Load()
        {
            if (!File.Exists(FilePath)) return new Dictionary<string, int[]>();
            return JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, int[]>();
        }

        static void Save(Dictionary<string, int[]> d) { ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(d)); }

        public static bool Changed(Item i)
        {
            lock (Gate) { try { return Load().Keys.Any(k => k.EndsWith(" " + i.Setting, StringComparison.Ordinal)); } catch { return false; } }
        }

        static bool Send(string plan, Item i, int? ac, int? dc)
        {
            bool ok = true;
            foreach (var x in new[] { new { verb = "/setacvalueindex", v = ac }, new { verb = "/setdcvalueindex", v = dc } })
            {
                if (!x.v.HasValue) continue;
                string o;
                int c = Proc.Run("powercfg", x.verb + " " + plan + " " + PowerNative.Id(i.Sub) + " " + (i.Id ?? PowerNative.Id(i.Setting)) + " " + x.v.Value, out o);
                if (c != 0) { ok = false; Log.Warn("powercfg " + x.verb + " " + i.Setting + " failed (" + c + "): " + o); }
            }
            string a;
            return Proc.Run("powercfg", "/setactive SCHEME_CURRENT", out a) == 0 && ok;
        }

        // null = leave that half alone. The caller checks dry run.
        public static bool Write(Item i, int? ac, int? dc)
        {
            lock (Gate)
            {
                try
                {
                    string plan = PowerNative.ActivePlan();
                    var now = Read(i);
                    if (plan == null || now == null) { Log.Warn("Windows does not report " + i.Setting + ", so it is not changed"); return false; }
                    var d = Load();
                    string key = plan + " " + i.Setting;
                    if (!d.ContainsKey(key)) { d[key] = now; Save(d); }
                    bool ok = Send(plan, i, ac, dc);
                    Log.Info("Windows power plan, " + i.Setting + ": " + now[0] + "/" + now[1] + " -> " + (ac ?? now[0]) + "/" + (dc ?? now[1]) + " (plugged in/battery)" + (ok ? "" : " FAILED"));
                    return ok;
                }
                catch (Exception ex) { Log.Warn("Windows power plan, " + i.Setting + ": " + ex.Message); return false; }
            }
        }

        // Sets a limit of a power mode for plugged in and battery; 0 puts the user's own value back if RogControl changed it.
        public static void Keep(Item[] pair, int value)
        {
            foreach (var i in pair.Take(TwoKinds ? 2 : 1)) Keep(i, value <= 0 ? (int?)null : value);
        }

        // The same for a setting only processors with two kinds of cores have.
        public static void KeepFast(Item i, int? value) { Keep(i, TwoKinds ? value : null); }

        static void Keep(Item i, int? value)
        {
            if (!value.HasValue) { if (Changed(i)) Restore(i); return; }
            var now = Read(i);
            if (now == null) { Log.Debug("Windows does not report " + i.Setting + ", so it is not changed"); return; }
            if (now[0] != value || now[1] != value) Write(i, value, value);
        }

        public static bool CpuChanged { get { return CpuItems.Any(Changed); } }

        public static void RestoreCpu() { foreach (var i in CpuItems) if (Changed(i)) Restore(i); }

        // Puts the user's own values back in every plan RogControl changed. Undoing its own write, so also in dry run.
        public static bool Restore(Item i)
        {
            lock (Gate)
            {
                try
                {
                    var d = Load();
                    bool ok = true;
                    string plans = null;
                    foreach (var kv in d.Where(x => x.Key.EndsWith(" " + i.Setting, StringComparison.Ordinal)).ToList())
                    {
                        string plan = kv.Key.Split(' ')[0];
                        if (!Send(plan, i, kv.Value[0], kv.Value[1]))
                        {
                            // A plan deleted since then has nothing to put back.
                            if (plans == null && Proc.Run("powercfg", "/list", out plans) != 0) plans = "";
                            if (!ExtraRules.PlanGone(plans, plan)) { ok = false; continue; }
                            d.Remove(kv.Key);
                            Log.Info("Windows power plan " + plan + " does not exist any more, so nothing is put back there");
                            continue;
                        }
                        d.Remove(kv.Key);
                        Log.Info("Windows power plan, " + i.Setting + ": your values " + kv.Value[0] + "/" + kv.Value[1] + " are back");
                    }
                    Save(d);
                    return ok;
                }
                catch (Exception ex) { Log.Warn("Windows power plan, " + i.Setting + " not restored: " + ex.Message); return false; }
            }
        }

        public static bool RestoreAll() { return new[] { LinkState, StandbyNetwork, HibernateAfter, Lid }.Concat(CpuItems).Select(Restore).ToList().All(x => x); }
    }

    // Closing the lid does nothing while the laptop is plugged in and an external screen is connected; otherwise the user's own
    // lid action applies (setting ClamshellMode, G-Helper Helpers/ClamshellModeControl.cs). Only the plugged-in half is written.
    public static class Clamshell
    {
        [DllImport("user32.dll")]
        static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")]
        static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] pathArray, ref uint modes, byte[] modeArray, IntPtr topology);
        const uint QDC_ONLY_ACTIVE_PATHS = 2;
        // DISPLAYCONFIG_PATH_INFO: 72 bytes, targetInfo.outputTechnology at 36. DISPLAYCONFIG_MODE_INFO: 64 bytes.
        const int PathSize = 72, TechnologyAt = 36, ModeSize = 64;

        static bool? _engaged, _seen;

        public static bool ExternalScreen()
        {
            uint p, m;
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out p, out m) != 0) return false;
            var paths = new byte[p * PathSize];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref p, paths, ref m, new byte[m * ModeSize], IntPtr.Zero) != 0) return false;
            for (int i = 0; i < p; i++) if (!Internal(BitConverter.ToUInt32(paths, i * PathSize + TechnologyAt))) return true;
            return false;
        }

        // LVDS, embedded DisplayPort, embedded UDI and 'internal'.
        static bool Internal(uint technology) { return technology == 6 || technology == 11 || technology == 13 || technology == 0x80000000; }

        public static void Tick(bool enabled, bool plugged, bool dry)
        {
            bool want = enabled && plugged && ExternalScreen();
            // Screens come and go for a moment while Windows switches modes: only a state seen twice counts.
            bool stable = _seen == want;
            _seen = want;
            if (!stable || _engaged == want) return;
            _engaged = want;
            if (!want) { if (WindowsPower.Changed(WindowsPower.Lid)) WindowsPower.Restore(WindowsPower.Lid); return; }
            if (dry) Log.Info("[DRYRUN] Would keep the laptop running with the lid closed (plugged in, external screen connected)");
            else WindowsPower.Write(WindowsPower.Lid, 0, null);
        }

        // Settings or dry run changed.
        public static void Again() { _engaged = null; }

        public static void Restore() { _engaged = null; if (WindowsPower.Changed(WindowsPower.Lid)) WindowsPower.Restore(WindowsPower.Lid); }
    }
}
