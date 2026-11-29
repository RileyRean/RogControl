using System;
using System.Collections.Generic;

namespace RogControl.Models
{
    public class FanPoint
    {
        public int Temp { get; set; }
        public int Percent { get; set; }
    }

    public class AppSettings
    {
        public bool DryRun { get; set; } = true;
        public int PollSeconds { get; set; } = 3;

        // Power manager
        public bool PowerManagerEnabled { get; set; } = true;
        public bool SaverOnBattery { get; set; } = true;
        public bool UseGpuThreshold { get; set; } = true;
        public bool GameDetectionEnabled { get; set; } = true;
        public int GpuThresholdPercent { get; set; } = 45;
        public double EnterSaverAfterMinutes { get; set; } = 3;
        public double EnterPerformanceAfterMinutes { get; set; } = 0.2;
        // powercfg PERFBOOSTMODE: 0 disabled, 1 enabled, 2 aggressive, 3 efficient enabled, 4 efficient aggressive
        public int SaverBoostMode { get; set; } = 0;
        public int PerformanceBoostMode { get; set; } = 2;
        public bool UseOverlay { get; set; } = true;
        public string SaverOverlay { get; set; } = "OVERLAY_SCHEME_MIN";
        public string PerformanceOverlay { get; set; } = "OVERLAY_SCHEME_HIGH";

        // Game detection
        public string SteamPath { get; set; } = @"C:\Program Files (x86)\Steam";
        public List<string> ExtraGameFolders { get; set; } = new List<string>
        {
            @"C:\Program Files\Epic Games", @"C:\GOG Games", @"C:\XboxGames"
        };
        public List<string> ManualProcesses { get; set; } = new List<string>();
        public List<string> IgnoredProcesses { get; set; } = new List<string>
        {
            "wallpaper32", "wallpaper64", "webwallpaper32", "wallpaperservice32", "ui32",
            "UnityCrashHandler64", "UnityCrashHandler32", "CrashReportClient"
        };

        // Charge limit
        public bool ChargeLimitEnabled { get; set; } = true;
        public int ChargeLimitPercent { get; set; } = 80;
        public int PluggedMinutesBeforeLimit { get; set; } = 60;
        public string AsusBatteryLimitDeviceId { get; set; } = "0x00120057";
        public int CalibrationReminderDays { get; set; } = 90;
        public DateTime LastCalibration { get; set; } = DateTime.MinValue;

        // Fans
        public bool FanLinkEnabled { get; set; } = false;
        public bool FanWritesEnabled { get; set; } = false;
        public int FanSafetyTemp { get; set; } = 88;
        // Seconds for the fans to go 0 -> 100% when the target rises (0 = instant)
        public double FanRampUpSeconds { get; set; } = 4;
        // Seconds for the fans to go 100 -> 0% when the target falls (0 = instant)
        public double FanRampDownSeconds { get; set; } = 20;
        // If temperature rises by this many C between two polls, skip the ramp-up and jump to target (0 = off)
        public double FanSuddenRiseC { get; set; } = 4;
        public List<FanPoint> CpuFanCurve { get; set; } = DefaultCurve();
        public List<FanPoint> GpuFanCurve { get; set; } = DefaultCurve();

        // App
        public bool StartWithWindows { get; set; } = false;
        public bool StartMinimized { get; set; } = false;

        public static List<FanPoint> DefaultCurve()
        {
            return new List<FanPoint>
            {
                new FanPoint { Temp = 40, Percent = 20 }, new FanPoint { Temp = 50, Percent = 30 },
                new FanPoint { Temp = 60, Percent = 40 }, new FanPoint { Temp = 70, Percent = 55 },
                new FanPoint { Temp = 80, Percent = 75 }, new FanPoint { Temp = 90, Percent = 100 }
            };
        }
    }
}
