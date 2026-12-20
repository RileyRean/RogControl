using RogControl.Models;

namespace RogControl.Services
{
    // The pure arithmetic of the Curve Optimizer commands (RyzenSmu sends them). Kept free of hardware access so the
    // safety rules can be checked by the automated tests (Tests/): no positive value, nothing below AppSettings.UvHardFloor,
    // and an encoded field that is 0 or a 20-bit negative number (bit 19 set).
    // Encodings: RyzenAdj (all cores: 0x100000 minus the amount), UXTU BuildCoperArg (per core: 20-bit two's complement,
    // core mask from bit 20), ZenStates-Core / UXTU core mask.
    public static class CurveCodec
    {
        // A Curve Optimizer value above 0 means more voltage than stock, and is never sent.
        public const int Max = 0;
        public const uint FieldMask = 0xFFFFF;
        public const uint SignBit = 0x80000;

        public static bool Allowed(int counts) { return counts <= Max && counts >= AppSettings.UvHardFloor; }

        // Negative counts as the SMU expects them in the 'all cores' command (RyzenAdj: 0x100000 minus the amount).
        public static uint EncodeAll(int counts) { return counts >= 0 ? (uint)counts : (uint)(0x100000 + counts); }

        // The 20-bit per-core field (two's complement); its low 16 bits are G-Helper's 16-bit form.
        public static uint EncodeCoreField(int counts) { return (uint)counts & FieldMask; }

        // The last check of an encoded value: 0, or a 20-bit negative number (bit 19 set).
        public static bool FieldSafe(uint field) { return field == 0 || (field <= FieldMask && (field & SignBit) != 0); }

        // ZenStates-Core / UXTU core mask. Raphael: CCD in bits 28-31, core inside the CCD in bits 20-23. Other families
        // number the cores straight through from bit 20.
        public static uint CoreMask(bool raphael, int ccd, int core)
        {
            if (raphael) return ((uint)ccd << 28) | ((uint)(core & 0xF) << 20);
            return (uint)(ccd * 8 + core) << 20;
        }

        // Decodes a 'get-coper-options' reply: 16-bit and 20-bit two's complement answers are both decoded.
        public static int Decode(uint r)
        {
            if (r <= 0xFFFF) return (short)(ushort)r;
            if (r <= FieldMask) return r >= SignBit ? (int)r - 0x100000 : (int)r;
            return unchecked((int)r);
        }
    }
}
