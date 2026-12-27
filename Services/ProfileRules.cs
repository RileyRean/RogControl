using System;
using System.Collections.Generic;
using RogControl.Models;

namespace RogControl.Services
{
    // Which settings a profile may set. Without files or windows, so the tests can load a hostile profile (ProfileRulesTests).
    public static class ProfileRules
    {
        // Values that belong to this PC or are safety switches: they never come from a profile.
        public static readonly IReadOnlySet<string> Kept = new HashSet<string>(StringComparer.Ordinal)
        {
            "SettingsVersion", "DryRun", "UvAck", "UvExtendedRange", "ChargeBypassTest", "StartWithWindows",
            "UpdateMode", "UpdateEvery", "UpdateUnit", "UpdateAutoInstall", "UpdateRepo", "UpdateToken", "UpdateLastCheck",
            "LastCalibration", "ActiveProfile", "PrereqAutoUpdate",
            // Programs the elevated app starts and the firmware device the charge limit is written to: never from a profile.
            "YCruncherExe", "CpuTuneLoad", "AsusBatteryLimitDeviceId", "SteamPath", "ExtraGameFolders",
            // Start-up safety for undervolt and power limits: a profile can never switch off the crash guard or the delay.
            "UvCrashGuard", "UvStartDelayMinutes", "GpuCurveAck", "GpuClockAck", "GpuPowerAck", "Language", "IgpuMemory",
            // Laptops of other makers: the tick that anything may be sent, and what the battery limit is set to.
            "MakerControl", "MakerBatteryLimit"
        };

        // Copies the values of a profile over the settings in use, except the ones above. The caller normalizes them.
        // other: the profile is from another PC, so what fits only that hardware stays as it is here.
        public static void Copy(AppSettings profile, AppSettings current, bool other)
        {
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanWrite || !p.CanRead || Kept.Contains(p.Name) || (other && OnlyThatPc(p.Name))) continue;
                p.SetValue(current, p.GetValue(profile));
            }
        }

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
