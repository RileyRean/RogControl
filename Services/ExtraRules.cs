using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RogControl.Services
{
    // Decisions of the ROG extras and the NVIDIA clock controls, without Windows or hardware calls, so the tests can run them.

    // NVIDIA clock ranges as in G-Helper (Gpu/NVidia/NvidiaGpuControl.cs). These are clock speeds in MHz; RogControl never sends
    // a voltage to the GPU.
    public static class NvClockRules
    {
        public const int CoreMin = -250, MemoryMin = -500, LimitMin = 400, LimitMax = 2995;

        // The GeForce cards these ranges are meant for: GTX 10 and 16, RTX 20 to 50. For any other name the clocks can only be
        // lowered. An empty name is not known yet, and is refused by Allowed.
        static readonly Regex Known = new Regex(@"\bGeForce\s+(GTX\s+1[06]\d0|RTX\s+[2-5]0\d0)(?!\d)", RegexOptions.IgnoreCase);
        public static bool KnownGpu(string gpu) { return Known.IsMatch(gpu ?? ""); }

        static bool Refused(string gpu) { return !string.IsNullOrEmpty(gpu) && !KnownGpu(gpu); }

        public static int CoreMax(string gpu)
        {
            if (Refused(gpu)) return 0;
            return Has(gpu, "5080", "5090") ? 400 : Has(gpu, "5070 Ti", "4080", "4090") ? 300 : 250;
        }

        public static int MemoryMax(string gpu) { return Refused(gpu) ? 0 : Has(gpu, "5080", "5090") ? 1000 : 500; }

        static bool Has(string gpu, params string[] parts) { return parts.Any(p => (gpu ?? "").IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0); }

        // The last check before the driver: a value outside the range of this GPU is refused, never clamped.
        public static bool Allowed(string gpu, int? core, int? memory)
        {
            if (!KnownGpu(gpu) && (core > 0 || memory > 0)) return false;
            return (!core.HasValue || (core >= CoreMin && core <= CoreMax(gpu))) && (!memory.HasValue || (memory >= MemoryMin && memory <= MemoryMax(gpu)));
        }

        public static bool LimitAllowed(int mhz) { return mhz >= LimitMin && mhz <= LimitMax; }
    }

    // Watts, from the driver.
    public struct NvPowerRange { public int Min, Max, Default; }

    public static class NvPowerRules
    {
        // Whole watts inside the driver's range (milliwatts). Null when there is nothing to choose or the answer makes no sense.
        public static NvPowerRange? Fit(uint minMw, uint maxMw, uint defaultMw)
        {
            int min = (int)Math.Ceiling(minMw / 1000.0), max = (int)(maxMw / 1000), def = (int)(defaultMw / 1000);
            if (min < 1 || max > 1000 || min >= max || def < min || def > max) return null;
            return new NvPowerRange { Min = min, Max = max, Default = def };
        }
    }

    // Memory reserved for the AMD graphics: the firmware's answer to 0x000600C4 (G-Helper AsusACPI.GetVramOptions).
    public sealed class VramOptions
    {
        public int[] Values = new int[0];   // what is written; the first one, 0, is Auto
        public int UnitMb;
        public int Current;

        public static VramOptions Parse(byte[] answer)
        {
            var r = new VramOptions();
            if (answer == null || answer.Length < 10) return r;
            int status = BitConverter.ToInt32(answer, 0);
            if ((status & 0x10000) == 0 || (status & 0x80000) != 0) return r;
            int count = Math.Min(status & 0xFFFF, (answer.Length - 6) / 2);
            if (count < 2) return r;
            r.UnitMb = (status & 0x20000) != 0 ? 512 : 1;
            r.Current = BitConverter.ToInt32(answer, 4);
            r.Values = new int[count];
            for (int i = 1; i < count; i++) r.Values[i] = BitConverter.ToUInt16(answer, 6 + i * 2);
            return r;
        }

        public string Label(int value)
        {
            return value == 0 ? "Auto" : (value * (double)UnitMb / 1024).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB";
        }
    }

    // Which programs may be closed before the NVIDIA GPU is switched off.
    public static class GpuAppRules
    {
        // Windows' and NVIDIA's own processes, the list of G-Helper (NvidiaGpuControl.cs).
        static readonly HashSet<string> System = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dwm", "csrss", "winlogon", "services", "lsass", "smss", "wininit", "svchost", "fontdrvhost", "igfxem", "igfxhk", "igfxext",
            "nvcontainer", "nvdisplay.container", "nvsettings", "nvspcaps64", "nvsphelper64", "nvwmi64", "nvcplui", "atieclxx", "atiesrxx",
            "explorer", "taskhostw", "sihost", "runtimebroker", "shellexperiencehost", "searchhost", "startmenuexperiencehost",
            "textinputhost", "applicationframehost", "systemsettings", "dllhost", "conhost", "audiodg", "ctfloader", "spoolsv", "wlanext", "msdtc"
        };

        // path: null when Windows does not tell it; such a program is left alone, and so is everything in the Windows folder.
        public static bool MayClose(string name, int session, string path, string windowsFolder)
        {
            if (session == 0 || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(path)) return false;
            if (System.Contains(name) || name.StartsWith("RogControl", StringComparison.OrdinalIgnoreCase)) return false;
            return !path.StartsWith(windowsFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }

    // The setting 'Games run on' (Services/GameCcd.cs): 0 leave alone, 1 the first CCD, 2 the second one, ...
    public static class CcdRules
    {
        public static bool Valid(int choice, int ccds) { return ccds > 1 && choice >= 0 && choice <= ccds; }

        // The CCD whose cores Windows ranks highest, or -1 when they do not differ. ranks: one list of core ranks per CCD.
        public static int Preferred(IList<List<int>> ranks)
        {
            if (ranks == null || ranks.Count < 2 || ranks.Any(r => r.Count == 0)) return -1;
            var avg = ranks.Select(r => r.Average()).ToList();
            double best = avg.Max();
            return avg.Count(a => a == best) == 1 ? avg.IndexOf(best) : -1;
        }
    }

    // Processor limits of the Windows power plan per power mode. 0 = leave Windows' value alone.
    public static class PlanLimitRules
    {
        public const int MinMhz = 1000, MaxMhz = 6000;

        public static int Mhz(int v) { return v <= 0 ? 0 : Math.Max(MinMhz, Math.Min(MaxMhz, v)); }

        // Shares of the cores: 25, 50, 75 or 100 %. Never fewer than a quarter, so the laptop stays usable.
        public static int Cores(int percent) { return percent <= 0 ? 0 : Math.Max(25, Math.Min(100, (percent + 12) / 25 * 25)); }

        // 'At least' may not ask for more cores than 'at most' allows.
        public static int AtLeast(int min, int max) { return min > 0 && max > 0 ? Math.Min(min, max) : min; }
    }

    // Keyboard light per situation of the table in Automation, in its column order: on battery, weak charger, everyday, gaming,
    // heavy work. -1 leaves the light alone, 0 is off, 3 is full.
    public static class KeyboardLevels
    {
        public static readonly string[] Names = { "Don't change", "Off", "Low", "Medium", "Full" };

        public static int Fit(int level) { return Math.Max(-1, Math.Min(3, level)); }
        public static string Name(int level) { return Names[Fit(level) + 1]; }

        public static int[] Of(RogControl.Models.AppSettings s) { return new[] { s.KbLevelBattery, s.KbLevelWeakCharger, s.KbLevelEveryday, s.KbLevelGaming, s.KbLevelHeavy }; }
        public static int For(RogControl.Models.AppSettings s, int situation) { return Fit(Of(s)[situation]); }

        // Automation switched the light off and now stops: the level that comes back, or -1 when there is nothing to undo.
        // last: the level the keyboard has as far as known; saved: the slider in Laptop, Keyboard.
        public static int Back(bool switchedOff, int last, int saved) { return !switchedOff || last != 0 ? -1 : saved >= 1 && saved <= 3 ? saved : 3; }
    }

    public static class ExtraRules
    {
        // Keyboard backlight: whether it should be dark now. timeout 0 = never switched off.
        public static bool BacklightDark(double idleSeconds, int timeoutSeconds) { return timeoutSeconds > 0 && idleSeconds >= timeoutSeconds; }

        // Win key: the choice (0 works normally, 1 locked while a game runs, 2 always locked).
        public static bool WinKeyLocked(int choice, bool gaming) { return choice == 2 || (choice == 1 && gaming); }

        // Event numbers of the ROG key (G-Helper InputDispatcher.HandleEvent, 'm4'): 56 most laptops, 95 Z13, 134 and 139 the
        // Armoury Crate key (F12) of older and ProArt ones.
        public static bool IsRogKey(int id) { return id == 56 || id == 95 || id == 134 || id == 139; }

        // Optimal brightness: the choice (-1 leave alone, 0 off, 1 on, 2 on battery only) as the value the firmware gets, or -1.
        public static int OptimalBrightness(int choice, bool onBattery) { return choice == 2 ? (onBattery ? 1 : 0) : choice == 0 || choice == 1 ? choice : -1; }

        // Whether the values in words of the crash guard hold a raised GPU clock. The names are those of the rows in Views/LimitsExtras.cs.
        public const string CoreOffsetName = "NVIDIA core clock offset", MemoryOffsetName = "NVIDIA memory clock offset";
        static readonly Regex Raised = new Regex("(" + CoreOffsetName + "|" + MemoryOffsetName + ") [1-9]");
        public static bool GpuClockRaised(string values) { return Raised.IsMatch(values ?? ""); }

        // The same for the undervolt curve, which GpuCurveService names like this.
        public const string GpuCurveName = "NVIDIA GPU curve";
        public static bool HasGpuCurve(string values) { return (values ?? "").Contains(GpuCurveName); }

        // The same for the raised power limit (Services/GpuPowerService.cs).
        public const string GpuPowerName = "NVIDIA GPU power limit raised";
        public static bool HasGpuPower(string values) { return (values ?? "").Contains(GpuPowerName); }

        // Only the raised offsets of the values in words, "" when there are none.
        static readonly Regex Offset = new Regex("(" + CoreOffsetName + "|" + MemoryOffsetName + ") -?[0-9]+ MHz");
        public static string RaisedClocks(string values) { return string.Join(", ", Offset.Matches(values ?? "").Cast<Match>().Select(m => m.Value).Where(GpuClockRaised)); }
        // The values in words after the offsets went back to 0.
        public static string WithoutClocks(string values) { return string.Join(", ", (values ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Where(v => !Offset.IsMatch(v))); }

        // A raised offset runs the GPU faster than the factory tested at every voltage, so it needs the box about the risk and the
        // crash guard. A lowered one is always allowed.
        public static bool ClockHeld(string key, int mhz, bool ack, bool crashGuard) { return (key == "NV_Core" || key == "NV_Mem") && mhz > 0 && !(ack && crashGuard); }

        // Whether a power plan was deleted. list: the answer of 'powercfg /list', which holds every plan's number.
        public static bool PlanGone(string list, string plan)
        {
            return Regex.IsMatch(list ?? "", "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-") && list.IndexOf(plan, StringComparison.OrdinalIgnoreCase) < 0;
        }
    }
}
