using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RogControl.Services
{
    // Decisions that depend on which PC RogControl runs on, without Windows or hardware calls, so the tests can run them for
    // hardware nobody here owns. The values for the ASUS ROG G614PW (Ryzen 9 8940HX) are fixed by Tests/HardwareRulesTests.cs.

    // What kind of core a physical core is. Standard: every core of the processor is the same kind (or it is not known).
    public enum CoreKind { Standard, Performance, Efficient, LowPower }

    public static class CoreKinds
    {
        // AMD: CPUID 0x80000026, subleaf 0: EAX bit 30 = the cores differ, EBX bits 28-31 = the kind of this core
        // (0 performance, 1 efficient, 2 low power), as in Linux arch/x86 (topology_common.c, enum amd_cpu_type).
        public static CoreKind FromAmd(uint eax, uint ebx)
        {
            if ((eax & (1u << 30)) == 0) return CoreKind.Standard;
            switch (ebx >> 28)
            {
                case 0: return CoreKind.Performance;
                case 1: return CoreKind.Efficient;
                case 2: return CoreKind.LowPower;
                default: return CoreKind.Standard;
            }
        }

        // Intel: CPUID 0x1A, EAX bits 24-31: 0x40 = Core (P-core), 0x20 = Atom (E-core). An E-core outside every L3 cache is a
        // low-power one (Core Ultra).
        public static CoreKind FromIntel(uint eax, bool hasL3)
        {
            switch (eax >> 24)
            {
                case 0x40: return CoreKind.Performance;
                case 0x20: return hasL3 ? CoreKind.Efficient : CoreKind.LowPower;
                default: return CoreKind.Standard;
            }
        }

        // A processor whose cores are all of one kind has no kinds worth showing.
        public static List<CoreKind> Clean(IList<CoreKind> kinds)
        {
            return kinds.Distinct().Count() < 2 ? kinds.Select(k => CoreKind.Standard).ToList() : kinds.ToList();
        }

        public static string Name(CoreKind k)
        {
            return k == CoreKind.Performance ? "P-core" : k == CoreKind.Efficient ? "E-core" : k == CoreKind.LowPower ? "low-power E-core" : "";
        }

        // '4 P-cores, 8 E-cores', or empty when all cores are the same.
        public static string Summary(IEnumerable<CoreKind> kinds)
        {
            return string.Join(", ", kinds.Where(k => k != CoreKind.Standard).GroupBy(k => k).OrderBy(g => g.Key)
                .Select(g => g.Count() + " " + Name(g.Key) + (g.Count() == 1 ? "" : "s")));
        }
    }

    // The CPPC performance value that stands for a core's maximum boost clock (clock = nominal clock x this / nominal value).
    // Where the cores report different 'highest' values, those rank the cores and are no clock. As Linux does it
    // (arch/x86/kernel/acpi/cppc.c, amd_get_effective_highest_perf).
    public static class BoostPerf
    {
        const int Ranked = 166, Performance = 196;

        // family, model: from CPUID, with the extended parts. allHighest: the values of every core that answered.
        public static int Of(int family, int model, CoreKind kind, int highest, IEnumerable<int> allHighest)
        {
            if (allHighest.Distinct().Count() < 2) return highest;
            if (family == 0x19 && model >= 0x70 && model <= 0x7F) return Performance; // Phoenix, Hawk Point
            if (kind == CoreKind.Standard) return Ranked;
            bool zen5 = family == 0x1A && (model < 0x30 || (model >= 0x40 && model < 0x50) || (model >= 0x60 && model < 0x80));
            return zen5 && kind == CoreKind.Performance ? Performance : highest;
        }
    }

    // The highest CPU power limits (watts) RogControl offers and sends: Universal x86 Tuning Utility's highest preset
    // ('Extreme', Scripts/PremadePresets.cs) for the kind of processor.
    public struct SmuCeiling
    {
        public int Stapm, Slow, Fast;
        public SmuCeiling(int stapm, int slow, int fast) { Stapm = stapm; Slow = slow; Fast = fast; }

        public int Of(SmuLimit l) { return l == SmuLimit.Stapm ? Stapm : l == SmuLimit.Slow ? Slow : l == SmuLimit.Fast ? Fast : int.MaxValue; }
    }

    public static class SmuCeilings
    {
        // Dragon Range (the G614PW) and Fire Range, and what RogControl offered on every processor before.
        public static readonly SmuCeiling Hx = new SmuCeiling(125, 125, 145);

        // codeName: the PawnIO RyzenSMU module's number (RyzenSmu.CodeNameText). A name that is not recognised gets the lowest
        // values of its group.
        public static SmuCeiling For(uint codeName, string cpuName)
        {
            // Raphael, Granite Ridge / Fire Range, Dragon Range, Strix Halo (UXTU goes higher there; RogControl never above 145 W).
            if (codeName == 16 || codeName == 17 || codeName == 28 || codeName == 32) return Hx;
            if (codeName == 25) return new SmuCeiling(28, 28, 28); // Mendocino
            string n = (cpuName ?? "").ToUpperInvariant();
            if (Regex.IsMatch(n, @"\bHX\b|\d(HX|HX3D)\b")) return new SmuCeiling(85, 90, 95);
            // The Ryzen 200 names have no letters: AMD gives 240, 255, 260 and 270 35 to 54 W like the HS processors before them
            // (its Ryzen 200 quick reference guide); 210 to 230 and 250 are 15 to 30 W and get the lowest values.
            if (Regex.IsMatch(n, @"\dHS\b") || Regex.IsMatch(n, @"\bRYZEN\s+[579]\s+(H\s+)?(240|255|260|270)\b")) return new SmuCeiling(55, 65, 70);
            if (Regex.IsMatch(n, @"\d(H|GE)\b")) return new SmuCeiling(65, 75, 80);
            if (Regex.IsMatch(n, @"\dG\b")) return new SmuCeiling(85, 90, 95);
            return new SmuCeiling(30, 32, 34);
        }

        // The laptop maker may run the processor above UXTU's preset: the limits it works with at the start (PM table) are
        // allowed too, up to twice the preset, so a misread table cannot open the range.
        public static SmuCeiling WithFactory(SmuCeiling c, double stapm, double slow, double fast)
        {
            // The limits have to rise from sustained to slow to fast, so a raised one takes the ones after it along. That stays
            // within twice their preset, because no preset falls from one to the next.
            int s = Raise(c.Stapm, stapm), l = Math.Max(s, Raise(c.Slow, slow));
            return new SmuCeiling(s, l, Math.Max(l, Raise(c.Fast, fast)));
        }

        public static SmuCeiling Higher(SmuCeiling a, SmuCeiling b)
        {
            return new SmuCeiling(Math.Max(a.Stapm, b.Stapm), Math.Max(a.Slow, b.Slow), Math.Max(a.Fast, b.Fast));
        }

        static int Raise(int preset, double now)
        {
            if (double.IsNaN(now) || now <= preset || now > 2.0 * preset || now > SmuLimitRules.MaxPowerW) return preset;
            return (int)Math.Round(now);
        }
    }

    // Desktop Ryzen processors (socket AM4 and AM5): one package power limit (PPT), two current limits (TDC, EDC) and Tctl, up to
    // Universal x86 Tuning Utility's highest desktop preset for the model (Scripts/PremadePresets.cs).
    public struct DesktopCeiling
    {
        public int Ppt, Current, Tctl;
        public DesktopCeiling(int ppt, int current, int tctl) { Ppt = ppt; Current = current; Tctl = tctl; }

        // 0 for a limit desktop processors do not have.
        public int Of(SmuLimit l) { return l == SmuLimit.Ppt ? Ppt : l == SmuLimit.Tdc || l == SmuLimit.Edc ? Current : l == SmuLimit.Tctl ? Tctl : 0; }
    }

    public static class DesktopCeilings
    {
        public const int MinPptW = 45, MinTdcA = 60, MinEdcA = 90;

        // Matisse and Vermeer are only sold for AM4. The AM5 chips are also laptop processors, which have HX in their name, as UXTU
        // tells them apart; without a name it counts as a laptop, with the lower limits.
        public static bool IsDesktop(uint codeName, string cpuName)
        {
            if (codeName == 3 || codeName == 11) return true;
            if (codeName != 16 && codeName != 17) return false;
            string n = (cpuName ?? "").ToUpperInvariant();
            return n.Contains("RYZEN") && !n.Contains("HX");
        }

        // A model that is not recognised gets the lowest values.
        public static DesktopCeiling For(uint codeName, string cpuName)
        {
            var m = Regex.Match((cpuName ?? "").ToUpperInvariant(), @"RYZEN\s+(?<class>[3579])\s+(PRO\s+)?\d{4}(?<kind>[A-Z0-9]*)");
            string kind = m.Groups["kind"].Value;
            if (!m.Success || kind.Contains("E")) return new DesktopCeiling(105, 142, 95);
            if (kind.Contains("X3D")) return new DesktopCeiling(140, 190, 85);
            if (!kind.Contains("X")) return new DesktopCeiling(105, 142, 95);
            if (m.Groups["class"].Value != "9") return new DesktopCeiling(140, 190, 95);
            return codeName == 3 || codeName == 11 ? new DesktopCeiling(170, 230, 95) : new DesktopCeiling(230, 310, 95);
        }

        // The last check before the hardware.
        public static bool Allowed(DesktopCeiling c, SmuLimit l, int value)
        {
            int min = l == SmuLimit.Ppt ? MinPptW : l == SmuLimit.Tdc ? MinTdcA : l == SmuLimit.Edc ? MinEdcA : SmuLimitRules.MinTctlC;
            return value >= min && value <= c.Of(l);
        }
    }

    // The temperature at which the processor tests stop.
    public static class TestHeat
    {
        public const int Stop = 100, Most = 106;

        // tjMax: the temperature at which an Intel processor slows itself down, null when it was not read. Many run at exactly that
        // point under full load by design. The sensor counts down from it and cannot show more, so a stop at 100 would end every
        // test of a processor made for 100. Safe, because the processor lowers its own clocks at TjMax and switches itself off
        // when that is not enough, whatever RogControl does; the tests also have a set length. AMD and unknown ones stay at 100.
        public static int StopAt(bool intel, int? tjMax)
        {
            return intel && tjMax >= Stop && tjMax < Most ? tjMax.Value + 1 : Stop;
        }
    }

    // Whether a per-core Curve Optimizer value can be addressed for certain. The SMU counts the cores of the full chip; on a
    // processor sold with some of them switched off, Windows' core 5 may be the chip's core 6. Then only the value for all
    // cores is sent. (Which cores are off would have to be read from the chip; RogControl does not do that.)
    public static class CurveLayout
    {
        // Cores of the full chip per code name; for the chiplet processors (11, 16, 17, 28) per CCD. 0 = not known.
        public static int FullCores(uint codeName)
        {
            switch (codeName)
            {
                case 1: case 13: case 22: return 8;            // Renoir, Cezanne, Lucienne
                case 10: case 23: case 30: return 8;           // Rembrandt, Phoenix, Hawk Point
                case 11: return 8;                             // Vermeer
                case 12: case 25: return 4;                    // Van Gogh, Mendocino
                case 24: return 6;                             // Phoenix 2
                case 31: return 12;                            // Strix Point
                case 32: return 16;                            // Strix Halo
                case 33: return 8;                             // Krackan Point
                case 16: case 17: case 28: return 8;           // Raphael, Granite Ridge / Fire Range, Dragon Range
                default: return 0;
            }
        }

        public static bool Chiplets(uint codeName) { return codeName == 11 || codeName == 16 || codeName == 17 || codeName == 28; }

        // Null when per-core values are certain, otherwise the reason. ccdCores: the cores Windows reports per L3 group.
        public static string Problem(uint codeName, IList<int> ccdCores)
        {
            int full = FullCores(codeName), n = ccdCores.Sum();
            bool all = full > 0 && ccdCores.Count > 0 && (Chiplets(codeName) ? ccdCores.All(c => c == full) : n == full);
            return all ? null : "this processor has some cores of its chip switched off, or its chip is not known (" + n + " cores), so a per-core value could reach the wrong core";
        }
    }

    // The undervolt curve of NVIDIA GPUs: Services/NvidiaCurve.cs takes only RTX ones. False only for a name that is known, not for the
    // general one Windows gives without a driver.
    public static class NvCurveOffer
    {
        // names: the display adapters as Windows lists them.
        public static bool Offered(IEnumerable<string> names)
        {
            var nv = names.Where(n => n.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            return nv.Count == 0 || nv.Any(n => Regex.IsMatch(n, "RTX|Graphics Device|Adapter", RegexOptions.IgnoreCase));
        }
    }

    // Which temperature stands for the graphics in fan control.
    public static class FanGpu
    {
        // nvidia No and at most one other adapter: the graphics are part of the processor, so its temperature counts for both
        // when they report none. Two adapters without a reading: a separate GPU nobody watches, so no temperature (the firmware
        // keeps the fans). With an NVIDIA GPU, or when it is not known, nothing changes.
        public static double Temp(Support nvidia, bool dgpuOff, double gpu, double cpu, int otherAdapters)
        {
            if (dgpuOff) return cpu;
            if (nvidia != Support.No || !double.IsNaN(gpu)) return gpu;
            return otherAdapters <= 1 ? cpu : double.NaN;
        }
    }

    // Power ranges of the ASUS firmware controls per model: G-Helper's AsusACPI.cs and AppConfig.cs. Only the models it gives
    // LESS than the general values are here. G-Helper raises some others (its 'G614' rule means the Intel models); RogControl
    // never does.
    public static class AsusModelLimits
    {
        public sealed class Limits { public int Total = 150, CrossLoad = 40, GpuBoost = 25; }

        public static Limits For(string model)
        {
            string m = model ?? "";
            Func<string[], bool> any = l => l.Any(x => m.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0);
            var r = new Limits();
            if (any(new[] { "GZ301ZE" })) r.GpuBoost = 5;
            else if (any(new[] { "FX507ZC4", "GA403UM", "GA403UH", "GU605CP", "FX608J", "FX608L", "FA608U", "FA608P", "FA401K", "FA401UM", "FA401UH", "GA403GM", "GU405AM", "GU405AP", "GU606AM", "GU606AP" })) r.GpuBoost = 15;
            else if (any(new[] { "GU605", "GA605", "GU405" })) r.GpuBoost = 20;
            if (any(new[] { "X13" })) r.Total = 75;
            if (any(new[] { "RC7" })) r.Total = 50;
            if (any(new[] { "GA402X", "GA605", "GA403", "FA507N", "FA507X", "FA707N", "FA707X", "GZ302", "GU405", "GX651" })) r.Total = 90;
            if (any(new[] { "GZ302E" })) r.Total = 93;
            if (any(new[] { "H7607" })) r.Total = 95;
            return r;
        }
    }

    // ASUS performance modes on models with the Vivobook device (0x00110019), which counts Turbo and Silent the other way
    // round (G-Helper AsusACPI.SetVivoMode).
    public static class VivoMode
    {
        public static int Swap(int mode) { return mode == 1 ? 2 : mode == 2 ? 1 : mode; }
    }
}
