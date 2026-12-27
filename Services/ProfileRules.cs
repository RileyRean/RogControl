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
        public static void Copy(AppSettings profile, AppSettings current)
        {
            foreach (var p in typeof(AppSettings).GetProperties())
            {
                if (!p.CanWrite || !p.CanRead || Kept.Contains(p.Name)) continue;
                p.SetValue(current, p.GetValue(profile));
            }
        }
    }
}
