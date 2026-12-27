using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace RogControl.Services
{
    // Intel power limits (PL1, PL2) and voltage offsets without hardware access: which processors, which values and how they are
    // written, so the automated tests can run all of it against a simulated processor. Register layouts, mailbox commands and
    // presets follow Universal x86 Tuning Utility (Scripts/Intel Backend/, Scripts/PremadePresets.cs).
    public static class IntelRules
    {
        // Lowest voltage offset. UXTU goes to -250 mV; hardly any processor runs below -150.
        public const int MinMv = Models.AppSettings.UvIntelFloor, MaxMv = 0;
        public const int MinW = 5;

        // Family 6 models. Any other processor gets no tuning.
        static readonly HashSet<int> WithMailbox = new HashSet<int>
        {
            0x3C, 0x45, 0x46,             // Haswell
            0x3D, 0x47,                   // Broadwell
            0x4E, 0x5E, 0x8E, 0x9E,       // Skylake to Coffee Lake
            0xA5, 0xA6,                   // Comet Lake
            0xA7,                         // Rocket Lake
            0x8C, 0x8D,                   // Tiger Lake
            0x97, 0x9A,                   // Alder Lake
            0xB7, 0xBA, 0xBF              // Raptor Lake
        };
        // Meteor Lake and Arrow Lake: power limits only. Their undervolt works differently, and no second source confirms the
        // old way for them.
        static readonly HashSet<int> LimitsOnly = new HashSet<int> { 0xAA, 0xAC, 0xC5, 0xC6 };

        public static bool CanUndervolt(int family, int model) { return family == 6 && WithMailbox.Contains(model); }
        public static bool CanLimits(int family, int model) { return family == 6 && (WithMailbox.Contains(model) || LimitsOnly.Contains(model)); }

        // CPUID leaf 1, EAX, with the extended parts.
        public static void Identify(uint eax, out int family, out int model)
        {
            family = (int)(eax >> 8 & 0xF);
            model = (int)(eax >> 4 & 0xF);
            if (family == 6 || family == 15) model |= (int)(eax >> 16 & 0xF) << 4;
            if (family == 15) family += (int)(eax >> 20 & 0xFF);
        }

        // The highest PL1 and PL2: UXTU's highest preset for the kind of processor (GetIntelPowerLimits), the lowest one for a name
        // that is not recognised.
        public static IntelLimits Preset(string cpuName)
        {
            string name = (cpuName ?? "").ToUpperInvariant();
            // 'Core 7 240H' and 'Core 5 120U': Raptor Lake under a new name (45 W and 15 W, Intel's comparison chart), so they get the
            // values of the 13th generation. Others with such a name stay at the lowest ones.
            var plain = Regex.Match(name, @"CORE(?:\(TM\))?\s+[3579]\s+(?:PROCESSOR\s+)?\d{3}(?<suffix>HX|H|U)\b");
            if (plain.Success) return plain.Groups["suffix"].Value == "HX" ? new IntelLimits(55, 157) : plain.Groups["suffix"].Value == "H" ? new IntelLimits(45, 115) : new IntelLimits(15, 55);
            var m = Regex.Match(name, @"(?:I[3579]-|ULTRA\s+[3579]\s+)(?<model>\d{3,5})(?<suffix>[A-Z0-9]*)");
            if (!m.Success) return new IntelLimits(15, 25);
            string model = m.Groups["model"].Value, suffix = m.Groups["suffix"].Value;
            // i7-14900 and i5-1235U: the first two digits; i7-8750H: the first one.
            int generation = model.Length == 5 || (model.Length == 4 && model[0] == '1') ? int.Parse(model.Substring(0, 2)) : model.Length == 4 ? model[0] - '0' : 0;
            if (name.Contains("ULTRA"))
            {
                // HX and K get UXTU's values for the HX and K processors before them; it does not know them by name.
                if (suffix.Contains("HX")) return new IntelLimits(55, 157);
                if (suffix.StartsWith("H", StringComparison.Ordinal)) return new IntelLimits(28, 115);
                if (suffix.StartsWith("U", StringComparison.Ordinal)) return new IntelLimits(15, 57);
                if (suffix.StartsWith("V", StringComparison.Ordinal)) return new IntelLimits(17, 37);
                if (suffix.StartsWith("K", StringComparison.Ordinal)) return new IntelLimits(125, 241);
                return new IntelLimits(35, 65);
            }
            if (suffix.Contains("HX")) return new IntelLimits(55, 157);
            if (suffix.StartsWith("H", StringComparison.Ordinal)) return generation >= 12 ? new IntelLimits(45, 115) : new IntelLimits(45, 90);
            if (suffix.StartsWith("P", StringComparison.Ordinal)) return new IntelLimits(28, 64);
            if (suffix.StartsWith("Y", StringComparison.Ordinal)) return new IntelLimits(7, 15);
            if (suffix.StartsWith("U", StringComparison.Ordinal) || suffix.Contains("G")) return generation >= 11 ? new IntelLimits(15, 55) : new IntelLimits(15, 25);
            if (suffix.StartsWith("T", StringComparison.Ordinal)) return new IntelLimits(35, 65);
            if (suffix.Contains("K") || suffix.Contains("X")) return generation >= 12 ? new IntelLimits(125, 241) : new IntelLimits(95, 119);
            bool i3 = name.Contains("I3-"), i5 = name.Contains("I5-"), i7 = name.Contains("I7-");
            if (generation >= 12) return i3 ? new IntelLimits(60, 89) : new IntelLimits(65, i5 ? 117 : i7 ? 180 : 219);
            return new IntelLimits(65, i3 ? 75 : i5 ? 95 : i7 ? 125 : 165);
        }

        // The maker may run the processor above the preset: what the firmware had set is allowed too, up to twice the preset's PL2.
        // More than that is a board without limits (4095 W) or a misread value.
        public static IntelLimits Highest(string cpuName, IntelLimits? firmware)
        {
            var p = Preset(cpuName);
            if (firmware == null) return p;
            Func<int, int, int> raise = (preset, now) => now > preset && now <= 2 * p.Pl2 ? now : preset;
            int pl1 = raise(p.Pl1, firmware.Value.Pl1), pl2 = raise(p.Pl2, firmware.Value.Pl2);
            return new IntelLimits(pl1, Math.Max(pl1, pl2));
        }

        public static IntelLimits Higher(IntelLimits a, IntelLimits b) { return new IntelLimits(Math.Max(a.Pl1, b.Pl1), Math.Max(a.Pl2, b.Pl2)); }

        // The hard rule: 0 or less, whatever a setting, a profile or a damaged file asks for.
        public static bool MvAllowed(int mv) { return mv <= MaxMv && mv >= MinMv; }

        public const uint OffsetMask = 0xFFE00000;

        // Bits 21-31, two's complement, steps of 1/1024 V. Throws for a value that is never sent.
        public static uint EncodeMv(int mv)
        {
            if (!MvAllowed(mv)) throw new ArgumentOutOfRangeException(nameof(mv), "Voltage offsets are " + MinMv + " to 0 mV.");
            return unchecked((uint)((int)Math.Round(mv * 1.024, MidpointRounding.AwayFromZero) << 21));
        }

        public static int DecodeMv(uint data) { return (int)Math.Round((unchecked((int)data) >> 21) / 1.024); }

        // The last check of an encoded offset: 0, or negative (bit 31 set) and not below the lowest one.
        public static bool OffsetSafe(uint field)
        {
            field &= OffsetMask;
            return field == 0 || ((field & 0x80000000) != 0 && DecodeMv(field) >= MinMv);
        }
    }

    // Watts: PL1 for the long run, PL2 for boost.
    public struct IntelLimits
    {
        public int Pl1, Pl2;
        public IntelLimits(int pl1, int pl2) { Pl1 = pl1; Pl2 = pl2; }
    }

    // A refusal or a failure of an Intel register, in words for the user.
    public class IntelException : Exception
    {
        // False when it is certain that nothing was changed.
        public readonly bool MaybeChanged;
        public IntelException(string message, bool maybeChanged = false) : base(message) { MaybeChanged = maybeChanged; }
    }

    // The register work itself. read and write reach the processor (Services/IntelCpu.cs) or a simulated one in the tests.
    // The caller holds the register lock for a whole call.
    public sealed class IntelRegisters
    {
        public const uint PowerLimit = 0x610, PowerUnit = 0x606, Mailbox = 0x150, TemperatureTarget = 0x1A2;
        // The voltage planes. Graphics and system agent are left alone.
        public const byte Core = 0, Cache = 2;
        const ulong Busy = 1UL << 63;
        const byte ReadOffset = 0x10, WriteOffset = 0x11;

        readonly Func<uint, ulong> _read;
        readonly Action<uint, ulong> _write;

        public IntelRegisters(Func<uint, ulong> read, Action<uint, ulong> write) { _read = read; _write = write; }

        // TjMax in degrees C, bits 16-23 (LibreHardwareMonitor's Hardware/Cpu/IntelCpu.cs). Only read.
        public int ReadTjMax() { return (int)(_read(TemperatureTarget) >> 16 & 0xFF); }

        int Units() { return 1 << (int)(_read(PowerUnit) & 0xF); }

        public IntelLimits ReadLimits()
        {
            ulong v = _read(PowerLimit);
            int u = Units();
            return new IntelLimits((int)(v & 0x7FFF) / u, (int)(v >> 32 & 0x7FFF) / u);
        }

        // Writes the given limits and keeps everything else in the register.
        public void WriteLimits(int? pl1, int? pl2, IntelLimits highest)
        {
            if (!pl1.HasValue && !pl2.HasValue) return;
            if (pl1 < IntelRules.MinW || pl2 < IntelRules.MinW || pl1 > highest.Pl1 || pl2 > highest.Pl2)
                throw new IntelException("refused by RogControl (outside the range for this processor)");
            ulong now = _read(PowerLimit);
            if ((now & Busy) != 0) throw new IntelException("the firmware has locked the power limits until the next restart");
            ulong units = (ulong)Units(), want = now, mask = 0;
            Action<int?, int> put = (w, shift) =>
            {
                if (!w.HasValue) return;
                ulong raw = (ulong)w.Value * units;
                if (raw > 0x7FFF) throw new IntelException("refused by RogControl (the processor cannot hold this value)");
                want = (want & ~(0xFFFFUL << shift)) | ((raw | 0x8000) << shift);
                mask |= 0xFFFFUL << shift;
            };
            put(pl1, 0);
            put(pl2, 32);
            // Also against the limit that is not changed.
            if ((want >> 32 & 0x7FFF) < (want & 0x7FFF)) throw new IntelException("refused by RogControl (the boost limit PL2 would be below the sustained limit PL1)");
            if (want == now) return;
            _write(PowerLimit, want);
            if ((_read(PowerLimit) & mask) != (want & mask)) throw new IntelException("not kept by the processor (the firmware may set its own)", true);
        }

        public int ReadMv(byte plane) { return IntelRules.DecodeMv(Command(ReadOffset, plane, 0, false)); }

        // Writes one offset and reads it back. Only 0 and negative values ever get past the first two checks.
        public void WriteMv(byte plane, int mv)
        {
            if (!IntelRules.MvAllowed(mv)) throw new IntelException("refused by RogControl (only " + IntelRules.MinMv + " to 0 mV is ever sent)");
            uint field = IntelRules.EncodeMv(mv);
            if (!IntelRules.OffsetSafe(field)) throw new IntelException("refused by RogControl (only " + IntelRules.MinMv + " to 0 mV is ever sent)");
            if (plane != Core && plane != Cache) throw new IntelException("refused by RogControl (this voltage is never changed)");
            uint now = Command(ReadOffset, plane, 0, false);
            if ((now & IntelRules.OffsetMask) == field) return;
            Command(WriteOffset, plane, (now & ~IntelRules.OffsetMask) | field, true);
            if ((Command(ReadOffset, plane, 0, true) & IntelRules.OffsetMask) != field)
                throw new IntelException("not kept by the processor (many BIOS versions lock undervolting)", true);
        }

        uint Command(byte command, byte plane, uint data, bool changed)
        {
            Wait(changed && command == ReadOffset);
            _write(Mailbox, Busy | (ulong)plane << 40 | (ulong)command << 32 | data);
            ulong answer = Wait(changed);
            byte status = (byte)(answer >> 32);
            if (status != 0) throw new IntelException("refused by the processor (status 0x" + status.ToString("X2") + "; many BIOS versions lock undervolting)", changed);
            return (uint)answer;
        }

        ulong Wait(bool changed)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                ulong v = _read(Mailbox);
                if ((v & Busy) == 0) return v;
                if (sw.ElapsedMilliseconds > 75) throw new IntelException("no answer from the processor (timeout)", changed);
                Thread.Sleep(1);
            }
        }
    }
}
