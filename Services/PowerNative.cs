using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RogControl.Services
{
    // Direct Windows power API calls (powrprof.dll / ntdll.dll), as G-Helper does them (app/Mode/PowerNative.cs).
    // Reading through the API also works for settings that Windows hides (boost mode, energy preference, energy saver
    // threshold), where "powercfg /query" answers nothing; that was the cause of the n/a values in Diagnostics.
    public static class PowerNative
    {
        [DllImport("powrprof.dll")]
        static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll")]
        static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint value);

        [DllImport("powrprof.dll")]
        static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid settingGuid, out uint value);

        [DllImport("powrprof.dll", EntryPoint = "PowerGetEffectiveOverlayScheme")]
        static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);

        // The mode the user chose for one power source, Windows 11 (Microsoft, powrprof.h). Another signal can override it, for
        // example energy saver, so it is not always the one in effect.
        [DllImport("powrprof.dll")]
        static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
        [DllImport("powrprof.dll")]
        static extern uint PowerGetUserConfiguredDCPowerMode(out Guid mode);
        [DllImport("powrprof.dll")]
        static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);
        [DllImport("powrprof.dll")]
        static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid mode);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr mem);

        [DllImport("ntdll.dll")]
        static extern int RtlPublishWnfStateData(ulong stateName, IntPtr typeId, byte[] buffer, int length, IntPtr explicitScope);

        [StructLayout(LayoutKind.Sequential)]
        struct SystemPowerStatus
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

        // Windows notification state that the Energy saver button in Quick Settings uses (1 = on, 2 = off). Source: G-Helper SetEnergySaver.
        const ulong WNF_ENERGY_SAVER = 0x41C6013DA3BC3075;

        // Power setting GUIDs of the Windows power API (the same values that "powercfg /aliases" lists).
        static readonly Dictionary<string, Guid> Ids = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
        {
            { "SUB_PROCESSOR", new Guid("54533251-82be-4824-96c1-47b60b740d00") },
            { "PERFBOOSTMODE", new Guid("be337238-0d82-4146-a960-4f3749d470c7") },
            { "PERFEPP", new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6863") },
            { "PROCTHROTTLEMAX", new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec") },
            { "PROCFREQMAX", new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e100") },
            { "PROCFREQMAX1", new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e101") },
            { "CPMINCORES", new Guid("0cc5b647-c1df-4637-891a-dec35c318583") },
            { "CPMINCORES1", new Guid("0cc5b647-c1df-4637-891a-dec35c318584") },
            { "CPMAXCORES", new Guid("ea062031-0e34-4ff1-9b6d-eb1059334028") },
            { "CPMAXCORES1", new Guid("ea062031-0e34-4ff1-9b6d-eb1059334029") },
            { "SUB_ENERGYSAVER", new Guid("de830923-a562-41af-a086-e3a2c6bad2da") },
            { "ESBATTTHRESHOLD", new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4") },
            { "SUB_PCIEXPRESS", new Guid("501a4d13-42af-4429-9fd1-a8218c268e20") },
            { "ASPM", new Guid("ee12f906-d277-404b-b6da-e5fa1a576df5") },
            { "SUB_NONE", new Guid("fea3413e-7e05-4911-9a71-700331f1c294") },
            { "CONNECTIVITYINSTANDBY", new Guid("f15576e8-98b7-4186-b944-eafa664402d9") },
            { "SUB_SLEEP", new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20") },
            { "HIBERNATEIDLE", new Guid("9d7815a6-7ee4-497e-8888-515a05f02364") },
            { "SUB_BUTTONS", new Guid("4f971e89-eebd-4455-a8de-9e59040e7347") },
            { "LIDACTION", new Guid("5ca83367-6e45-459f-a27b-476b1d01c936") }
        };

        // Windows power modes (overlays). Source: G-Helper PowerNative (Balanced is the empty GUID).
        static readonly Dictionary<Guid, string> Overlays = new Dictionary<Guid, string>
        {
            { new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"), "Best power efficiency" },
            { Guid.Empty, "Balanced" },
            { new Guid("ded574b5-45a0-4f42-8737-46345c09c238"), "Best performance" }
        };

        // powercfg's names of them, with 'Better performance' of Windows 10 (Microsoft, Customize the Windows performance power slider).
        static readonly Dictionary<string, Guid> Aliases = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
        {
            { "OVERLAY_SCHEME_MIN", new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a") },
            { "OVERLAY_SCHEME_NONE", Guid.Empty },
            { "OVERLAY_SCHEME_HIGH", new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f") },
            { "OVERLAY_SCHEME_MAX", new Guid("ded574b5-45a0-4f42-8737-46345c09c238") }
        };

        static readonly Regex HexValue = new Regex("0x[0-9a-fA-F]{8}");

        static bool ActiveScheme(out Guid g)
        {
            g = Guid.Empty;
            IntPtr p;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return false;
            try { g = Marshal.PtrToStructure<Guid>(p); return true; }
            finally { LocalFree(p); }
        }

        public static string Id(string name) { return Ids[name].ToString(); }

        // The active power plan, or null when Windows does not answer.
        public static string ActivePlan()
        {
            Guid g;
            return ActiveScheme(out g) ? g.ToString() : null;
        }

        // {plugged in, battery} index of a setting. scheme is SCHEME_CURRENT or a powercfg alias such as OVERLAY_SCHEME_MAX.
        // The API is tried first for the active plan; otherwise powercfg "/qh" (shows hidden settings too), then "/query".
        public static int[] Read(string scheme, string sub, string setting)
        {
            if (string.Equals(scheme, "SCHEME_CURRENT", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Guid sch, sg, st;
                    if (ActiveScheme(out sch) && Ids.TryGetValue(sub, out sg) && Ids.TryGetValue(setting, out st))
                    {
                        uint ac, dc;
                        if (PowerReadACValueIndex(IntPtr.Zero, ref sch, ref sg, ref st, out ac) == 0
                            && PowerReadDCValueIndex(IntPtr.Zero, ref sch, ref sg, ref st, out dc) == 0)
                            return new[] { unchecked((int)ac), unchecked((int)dc) };
                    }
                }
                catch (Exception ex) { Log.Debug("Power API read of " + setting + " failed: " + ex.Message); }
            }
            foreach (var verb in new[] { "/qh", "/query" })
            {
                string o;
                int c = Proc.Run("powercfg", verb + " " + scheme + " " + sub + " " + setting, out o, 6000);
                if (c != 0) { Log.Debug("powercfg " + verb + " " + scheme + " " + sub + " " + setting + " failed (" + c + "): " + o); continue; }
                var m = HexValue.Matches(o);
                if (m.Count < 2) continue;
                return new[]
                {
                    unchecked((int)Convert.ToUInt32(m[m.Count - 2].Value.Substring(2), 16)),
                    unchecked((int)Convert.ToUInt32(m[m.Count - 1].Value.Substring(2), 16))
                };
            }
            return null;
        }

        // Name of the Windows power mode in effect, or null if Windows does not answer (Windows 10 before 1709).
        public static string PowerModeName()
        {
            try
            {
                Guid g;
                if (PowerGetEffectiveOverlayScheme(out g) != 0) return null;
                string n;
                return Overlays.TryGetValue(g, out n) ? n : g.ToString();
            }
            catch { return null; }
        }

        // The id of a powercfg alias; another text comes back as it is.
        public static string ModeId(string alias) { Guid g; return Aliases.TryGetValue(alias, out g) ? g.ToString() : alias; }
        public static string ModeAlias(string id) { foreach (var a in Aliases) if (a.Value.ToString() == id) return a.Key; return id; }
        public static string ModeName(string id) { Guid g; string n; return Guid.TryParse(id, out g) && Overlays.TryGetValue(g, out n) ? n : id; }

        // The id of the Windows power mode in effect, or null.
        public static string ModeInEffect()
        {
            try { Guid g; return PowerGetEffectiveOverlayScheme(out g) == 0 ? g.ToString() : null; }
            catch { return null; }
        }

        // The id of the mode chosen for plugged in or battery, or null when Windows does not say. Before Windows 11 only in the
        // registry, and there only once a mode was chosen.
        public static string ChosenMode(bool pluggedIn)
        {
            Guid g;
            try { if ((pluggedIn ? PowerGetUserConfiguredACPowerMode(out g) : PowerGetUserConfiguredDCPowerMode(out g)) == 0) return g.ToString(); }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
            try
            {
                var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\Power\User\PowerSchemes", pluggedIn ? "ActiveOverlayAcPowerScheme" : "ActiveOverlayDcPowerScheme", null) as string;
                return Guid.TryParse(v, out g) ? g.ToString() : null;
            }
            catch { return null; }
        }

        // False when this Windows version cannot do it, or refuses. The caller only puts a mode back.
        public static bool SetChosenMode(bool pluggedIn, string id)
        {
            Guid g;
            if (!Guid.TryParse(id, out g)) return false;
            try { return (pluggedIn ? PowerSetUserConfiguredACPowerMode(ref g) : PowerSetUserConfiguredDCPowerMode(ref g)) == 0; }
            catch (EntryPointNotFoundException) { return false; }
            catch (DllNotFoundException) { return false; }
        }

        // The power source in use; plugged in when Windows does not say.
        public static bool PluggedIn { get { SystemPowerStatus st; return !GetSystemPowerStatus(out st) || st.ACLineStatus != 0; } }

        // Whether Windows energy saver (battery saver) is on right now. Windows 11 24H2 and later keep it in
        // EnergySaverState (also while plugged in); older versions report it in the power status flag. Source: G-Helper.
        public static bool? EnergySaverOn()
        {
            try
            {
                var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\Power", "EnergySaverState", null);
                var on = v is int ? ReadbackRules.EnergySaver((int)v) : null;
                if (on != null) return on;
            }
            catch { }
            try
            {
                SystemPowerStatus st;
                if (!GetSystemPowerStatus(out st)) return null;
                return (st.SystemStatusFlag & 1) != 0;
            }
            catch { return null; }
        }

        // Windows 11 24H2 (build 26100) and later can keep energy saver on while plugged in; older versions only on battery.
        public static bool EnergySaverWorksOnAc { get { return Environment.OSVersion.Version.Build >= 26100; } }

        // Presses the Energy saver button in Quick Settings. Returns the NTSTATUS (0 = accepted).
        public static int SetEnergySaver(bool on)
        {
            return RtlPublishWnfStateData(WNF_ENERGY_SAVER, IntPtr.Zero, BitConverter.GetBytes(on ? 1 : 2), 4, IntPtr.Zero);
        }
    }
}
