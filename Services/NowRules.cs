using System;
using System.Globalization;
using System.Linq;

namespace RogControl.Services
{
    // What the 'Now:' lines say about a value that Windows, the firmware or a driver reported (Views/Now.cs), without calls to
    // any of them, so the tests can run it. Texts are English keys of Services/LocSk.cs. null = nothing usable was reported.
    public static class NowRules
    {
        public static string OnOff(int? v) { return v == null ? null : v == 0 ? "off" : "on"; }

        // PCI Express link state power management (WindowsPower.LinkState).
        public static string LinkState(int v) { return v == 0 ? "No power saving" : v == 1 ? "Moderate power savings" : v == 2 ? "Maximum power savings" : null; }

        // Network connectivity in standby (WindowsPower.StandbyNetwork).
        public static string StandbyNetwork(int v) { return v == 0 ? "No network" : v == 1 ? "Network stays on" : v == 2 ? "Windows decides" : null; }

        // What closing the lid does (WindowsPower.Lid).
        public static string Lid(int v) { return v == 0 ? "Nothing" : v == 1 ? "Sleep" : v == 2 ? "Hibernate" : v == 3 ? "Shut down" : null; }

        // ASUS performance mode, 0 Balanced, 1 Turbo, 2 Silent (AsusAcpi.GetMode).
        public static string FirmwareMode(int v) { return v == 0 ? "Balanced" : v == 1 ? "Turbo" : v == 2 ? "Silent" : null; }

        // The ASUS firmware answers a limit it cannot read back with 0 or with something outside the range, so only a value
        // inside the range counts. zeroCounts: 0 is a real choice of this limit.
        public static int? Limit(int answer, int min, int max, bool zeroCounts)
        {
            if (answer == 0 && !zeroCounts) return null;
            return answer >= min && answer <= max ? answer : (int?)null;
        }

        // The battery charge limit the firmware or its registry copy names.
        public static int? ChargeLimit(int firmware, int? registry)
        {
            if (firmware >= 40 && firmware <= 100) return firmware;
            return registry >= 40 && registry <= 100 ? registry : null;
        }

        public static string Memory(long mb)
        {
            return mb < 1024 ? mb.ToString(CultureInfo.InvariantCulture) + " MB" : (mb / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " GB";
        }

        // Memory reserved for the AMD graphics after the next restart, when the firmware names a size that is not the one in use.
        // Windows can report a little less than what was asked for.
        public static long? MemoryNext(long? inUseMb, int firmware, int unitMb)
        {
            if (inUseMb == null || firmware <= 0 || unitMb <= 0) return null;
            long want = (long)firmware * unitMb;
            return Math.Abs(want - inUseMb.Value) * 10 > want ? want : (long?)null;
        }

        // Whether a gamma ramp is the straight line Windows starts with. Drivers round it a little.
        public static bool NormalRamp(ushort[] ramp)
        {
            return ramp != null && ramp.Length == 256 && ramp.Select((v, i) => Math.Abs(v - i * 257)).Max() <= 512;
        }
    }
}
