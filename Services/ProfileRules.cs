using System;

namespace RogControl.Services
{
    // Profiles from another PC: which values belong to the hardware they were saved on. Pure, so the tests cover it.
    public static class ProfileRules
    {
        // Another PC when maker, model or processor differ. A value the file or this PC does not have proves nothing, so a file
        // without them (every profile before they were stored) counts as this PC's.
        public static bool OtherPc(string maker, string model, string cpu, string myMaker, string myModel, string myCpu)
        {
            return Differ(maker, myMaker) || Differ(model, myModel) || Differ(cpu, myCpu);
        }

        static bool Differ(string a, string b)
        {
            a = (a ?? "").Trim();
            b = (b ?? "").Trim();
            return a.Length > 0 && b.Length > 0 && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // Settings that fit only the PC they were found on: fans, undervolt of processor and GPU, highest CPU clocks and the
        // charge limit. The power limits and GPU clocks are a part of their own in the profile (PlFile) and left out as a whole.
        public static bool OnlyThatPc(string setting)
        {
            return setting.StartsWith("Uv", StringComparison.Ordinal) || setting.StartsWith("GpuCurve", StringComparison.Ordinal)
                || setting.StartsWith("Fan", StringComparison.Ordinal) || setting.StartsWith("MidFan", StringComparison.Ordinal) || setting.EndsWith("FanCurve", StringComparison.Ordinal)
                || setting.EndsWith("MaxMhz", StringComparison.Ordinal) || setting.StartsWith("ChargeLimit", StringComparison.Ordinal);
        }
    }
}
