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
            { "SUB_ENERGYSAVER", new Guid("de830923-a562-41af-a086-e3a2c6bad2da") },
            { "ESBATTTHRESHOLD", new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4") }
        };

        // Windows power modes (overlays). Source: G-Helper PowerNative (Balanced is the empty GUID).
        static readonly Dictionary<Guid, string> Overlays = new Dictionary<Guid, string>
        {
            { new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"), "Best power efficiency" },
            { Guid.Empty, "Balanced" },
            { new Guid("ded574b5-45a0-4f42-8737-46345c09c238"), "Best performance" }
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

        // Whether Windows energy saver (battery saver) is on right now. Windows 11 24H2 and later keep it in
        // EnergySaverState (also while plugged in); older versions report it in the power status flag. Source: G-Helper.
        public static bool? EnergySaverOn()
        {
            try
            {
                var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\System\CurrentControlSet\Control\Power", "EnergySaverState", null);
                if (v is int) return (int)v != 0;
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
