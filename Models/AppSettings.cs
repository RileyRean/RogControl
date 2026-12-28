using System;
using System.Collections.Generic;

namespace RogControl.Models
{
    public class FanPoint
    {
        public int Temp { get; set; }
        public int Percent { get; set; }
    }

    // One point of the GPU undervolt curve: at Mv the GPU may run Mhz.
    public class GpuCurvePoint
    {
        public int Mv { get; set; }
        public int Mhz { get; set; }
    }

    public class AppSettings : StandbyCore.IStandbySettings
    {
        public int SettingsVersion { get; set; } = 0;
        public bool DryRun { get; set; } = true;
        public int PollSeconds { get; set; } = 3;
        public int GpuPollSeconds { get; set; } = 6;
        public bool VerboseLog { get; set; } = false;
        public int EnforceMinutes { get; set; } = 10;
        public bool CloseToTray { get; set; } = true;

        public bool PowerManagerEnabled { get; set; } = true;
        public bool SaverOnBattery { get; set; } = true;
        public bool SaverOnLowCharger { get; set; } = true;
        public int LowChargerWatts { get; set; } = 120;
        public bool LowChargerFallback { get; set; } = true;
        public bool FallbackNotInGame { get; set; } = true;
        public bool UsbCCountsAsLow { get; set; } = true;
        public bool EcoInSaver { get; set; } = false;
        public bool UseGpuThreshold { get; set; } = true;
        public bool GameDetectionEnabled { get; set; } = true;
        public int GpuThresholdPercent { get; set; } = 38;
        public bool UseCpuThreshold { get; set; } = true;
        public int CpuThresholdPercent { get; set; } = 35;
        public string AutoIdleProfile { get; set; } = "silent";
        public double EnterSaverAfterMinutes { get; set; } = 2;
        public double EnterPerformanceAfterMinutes { get; set; } = 0.2;

        public bool SaverBoostWrite { get; set; } = false;
        public int SaverBoostMode { get; set; } = 0;
        public bool BalancedBoostWrite { get; set; } = true;
        public int BalancedBoostMode { get; set; } = 1;
        public bool PerformanceBoostWrite { get; set; } = true;
        public int PerformanceBoostMode { get; set; } = 2;
        public bool UseOverlay { get; set; } = true;
        public bool WriteBoostToOverlay { get; set; } = true;
        public bool FirmwareModeEnabled { get; set; } = false;
        public string SaverOverlay { get; set; } = "OVERLAY_SCHEME_MIN";
        public string BalancedOverlay { get; set; } = "OVERLAY_SCHEME_NONE";
        public string PerformanceOverlay { get; set; } = "OVERLAY_SCHEME_MAX";
        public bool UseEnergySaver { get; set; } = true;
        // Windows energy saver: on when no game has run for EnergySaverDelayMinutes, off while a game runs.
        // EnergySaverOnlyInSilent limits it to the Silent profile (the behaviour of version 18).
        public bool EnergySaverOnlyInSilent { get; set; } = false;
        public double EnergySaverDelayMinutes { get; set; } = 2;
        // Together with energy saver: also turn off transparency and animation effects; the user's own values come back afterwards.
        public bool SaverVisualEffects { get; set; } = true;

        public bool SaverCpuCap { get; set; } = false;
        public bool NoCapInGame { get; set; } = true;
        public int SaverMaxCpuPercent { get; set; } = 60;
        public int SaverEpp { get; set; } = 100;
        public int PerformanceMaxCpuPercent { get; set; } = 100;
        public int PerformanceEpp { get; set; } = 33;

        // Limits written to the Windows power plan with each power mode, 0 = leave Windows' value alone (PlanLimitRules):
        // the highest CPU clock in MHz, and the share of the cores that stays awake at least and is used at most.
        public int SaverMaxMhz { get; set; } = 0;
        public int BalancedMaxMhz { get; set; } = 0;
        public int PerformanceMaxMhz { get; set; } = 0;
        public int SaverMinCores { get; set; } = 0;
        public int BalancedMinCores { get; set; } = 0;
        public int PerformanceMinCores { get; set; } = 0;
        public int SaverMaxCores { get; set; } = 0;
        public int BalancedMaxCores { get; set; } = 0;
        public int PerformanceMaxCores { get; set; } = 0;

        public bool DisplayEnabled { get; set; } = false;
        public int HzNormal { get; set; } = 0;
        public int HzGaming { get; set; } = 0;
        public int HzOnBattery { get; set; } = 60;
        public int HzLowCharger { get; set; } = 60;
        // Keyboard light per situation (Services/RogExtras.cs, KeyboardAuto): -1 = don't change, 0 = off .. 3 = full. The names
        // do not start with Keyboard, because a change of those sends the colour (MainWindow.ApplySettings).
        public bool KbLevelAuto { get; set; } = false;
        public int KbLevelBattery { get; set; } = 1;
        public int KbLevelWeakCharger { get; set; } = 1;
        public int KbLevelEveryday { get; set; } = 2;
        public int KbLevelGaming { get; set; } = 3;
        public int KbLevelHeavy { get; set; } = 2;
        public bool VrrEnsure { get; set; } = false;

        // Curve Optimizer undervolt through the AMD SMU (built in, see Services/RyzenSmu.cs).
        // Only zero or negative offsets are ever stored or sent; the upper limit is fixed at 0. The lowest is -50 (the usual Curve
        // Optimizer range on Ryzen 7000, 8000HX and 9000, where UXTU stops), or -100 when the user opts in with UvExtendedRange.
        public const int UvHardFloor = -100;
        public int UvFloor { get { return UvExtendedRange ? UvHardFloor : -50; } }
        // Allows offsets below -50. A safety switch like UvAck: never taken from a profile.
        public bool UvExtendedRange { get; set; } = false;
        int _uvOffset;
        int _uvMin = -30;
        List<int> _uvCores = new List<int>();
        public bool UvAck { get; set; } = false;
        public int UvOffset { get { return _uvOffset; } set { _uvOffset = Math.Max(UvHardFloor, Math.Min(0, value)); } }
        public int UvMin { get { return _uvMin; } set { _uvMin = Math.Max(UvHardFloor, Math.Min(0, value)); } }
        // false: one offset for all cores (UvOffset). true: one offset per physical core (UvCoreOffsets, core 0 first).
        public bool UvPerCore { get; set; } = false;
        public List<int> UvCoreOffsets { get { return _uvCores; } set { _uvCores = value ?? new List<int>(); for (int i = 0; i < _uvCores.Count; i++) _uvCores[i] = Math.Max(UvHardFloor, Math.Min(0, _uvCores[i])); } }
        // Intel processors: voltage offsets in millivolts for the cores and the cache (Services/IntelCpu.cs), never above 0.
        int _uvCoreMv, _uvCacheMv;
        public int UvIntelCoreMv { get { return _uvCoreMv; } set { _uvCoreMv = Math.Max(UvIntelFloor, Math.Min(0, value)); } }
        public int UvIntelCacheMv { get { return _uvCacheMv; } set { _uvCacheMv = Math.Max(UvIntelFloor, Math.Min(0, value)); } }
        public const int UvIntelFloor = -150;
        public bool UvApplyOnStart { get; set; } = false;
        // Safety: minutes after Windows (or RogControl, whichever is later) has started before the undervolt and the power limits are applied
        // automatically. If a setting ever crashes the PC, it then crashes later than the boot, which leaves time to turn it off. 0 = at once.
        public int UvStartDelayMinutes { get; set; } = 5;
        // Safety: after the PC went down while undervolt or limits were active, apply nothing automatically until the user confirms.
        public bool UvCrashGuard { get; set; } = true;

        // Undervolt curve of the NVIDIA GPU (Services/GpuCurveService.cs). GpuCurveAck is the risk box, never taken from a profile.
        public bool GpuCurveAck { get; set; } = false;
        public bool GpuCurveEnabled { get; set; } = false;
        public List<GpuCurvePoint> GpuCurve { get; set; } = new List<GpuCurvePoint>();

        // The risk box for raised NVIDIA clock offsets (Tuning, NVIDIA GPU). Never taken from a profile.
        public bool GpuClockAck { get; set; } = false;

        // The risk box for the raised power limit of an RTX 50 laptop GPU (Services/GpuPowerService.cs). Never taken from a profile;
        // the watts are kept in gpu-power-override.json and not here.
        public bool GpuPowerAck { get; set; } = false;

        // Updates from GitHub Releases. UpdateMode is "off" or "timer"; UpdateUnit is hours, days, weeks or months.
        public string UpdateMode { get; set; } = "off";
        public int UpdateEvery { get; set; } = 1;
        public string UpdateUnit { get; set; } = "days";
        public bool UpdateAutoInstall { get; set; } = false;
        public string UpdateRepo { get; set; } = "RileyRean/RogControl";
        public string UpdateToken { get; set; } = "";
        public DateTime UpdateLastCheck { get; set; } = DateTime.MinValue;

        public string SteamPath { get; set; } = @"C:\Program Files (x86)\Steam";
        public List<string> ExtraGameFolders { get; set; } = new List<string> { @"C:\Program Files\Epic Games", @"C:\GOG Games", @"C:\XboxGames" };
        public List<string> ManualProcesses { get; set; } = new List<string>();
        // Heavy work: benchmarks, rendering, encoding and stress tests. While one runs it counts like a game for the power
        // profile and energy saver (not for the gaming refresh rate). A name ending in * matches every process starting with it.
        public bool HeavyAppDetection { get; set; } = true;
        public List<string> HeavyProcesses { get; set; } = DefaultHeavy();
        // Programs no list knows are noticed by their own load for a minute (Services/LoadRules.cs): one that draws in front of the
        // others is a game, any other one is heavy work while it works. Both are remembered (Services/FoundGames.cs).
        public bool GameByLoad { get; set; } = true;
        public bool HeavyByLoad { get; set; } = true;
        public int LoadGpuPercent { get; set; } = 40;
        public int LoadCpuPercent { get; set; } = 25;
        // Installations and updates (installers, Windows Update, winget, game stores): no reason for Turbo, so while one works
        // the CPU load rule is paused. Energy saver stays off, so they do not lag. One counts only while the process actually
        // works (InstallRules), because installer services stay loaded long after they finish. Patterns: x* starts with,
        // *x ends with, *x* contains.
        public bool InstallDetection { get; set; } = true;
        public List<string> InstallProcesses { get; set; } = DefaultInstall();
        // Energy saver also goes off during sustained load (smoothed over about half a minute), for work no list knows.
        public bool EnergySaverOffOnLoad { get; set; } = true;
        public int EnergySaverCpuLoad { get; set; } = 50;
        public int EnergySaverGpuLoad { get; set; } = 50;
        public List<string> IgnoredProcesses { get; set; } = new List<string> { "wallpaper32", "wallpaper64", "webwallpaper32", "wallpaperservice32", "ui32", "UnityCrashHandler64", "UnityCrashHandler32", "CrashReportClient" };

        public bool ChargeLimitEnabled { get; set; } = true;
        public int ChargeLimitPercent { get; set; } = 80;
        public int PluggedMinutesBeforeLimit { get; set; } = 30;
        public string AsusBatteryLimitDeviceId { get; set; } = "0x00120057";
        public bool ChargeBypassTest { get; set; } = false;
        public int CalibrationReminderDays { get; set; } = 90;
        public DateTime LastCalibration { get; set; } = DateTime.MinValue;

        public bool FanLinkEnabled { get; set; } = false;
        public bool FanWritesEnabled { get; set; } = false;
        public int FanSafetyTemp { get; set; } = 88;
        public double FanRampUpSeconds { get; set; } = 4;
        public double FanRampDownSeconds { get; set; } = 20;
        public double FanSuddenRiseC { get; set; } = 4;
        // Temperatures are averaged over this many seconds before the fan curve is read (G-Helper uses 6). 0 = no averaging.
        public double FanTempAvgSeconds { get; set; } = 6;
        public List<FanPoint> CpuFanCurve { get; set; } = DefaultCurve();
        public List<FanPoint> GpuFanCurve { get; set; } = DefaultCurve();
        public bool MidFanEnabled { get; set; } = false;
        public string MidFanSource { get; set; } = "cpu";
        public List<FanPoint> MidFanCurve { get; set; } = DefaultCurve();

        public bool KeyboardLightingEnabled { get; set; } = false;
        public bool KeyboardApplyOnStart { get; set; } = true;
        public string KeyboardLightingMode { get; set; } = "static";
        public int KeyboardR { get; set; } = 255;
        public int KeyboardG { get; set; } = 0;
        public int KeyboardB { get; set; } = 0;
        public int KeyboardSpeed { get; set; } = 1;
        public bool KeyboardSetBrightness { get; set; } = false;
        public int KeyboardBrightness { get; set; } = 3;
        // F1-F12: "unchanged" (never sent), "fkeys" (plain F keys, laptop functions with Fn) or "system" (functions without Fn).
        public string FnKeysMode { get; set; } = "unchanged";
        // Interface language: "en" (default) or "sk" (Services/Loc.cs).
        public string Language { get; set; } = "en";
        // Games RogControl detects get the Windows 'High performance' GPU preference (NVIDIA), Services/GpuPreference.cs.
        public bool GameGpuPreference { get; set; } = false;
        // Games run on one CCD: 0 leave them alone, 1 the first CCD, 2 the second one (Services/GameCcd.cs).
        public int GameCcd { get; set; } = 0;
        // FPS counter while a game runs, and its display over the game (Services/FpsMonitor.cs, Views/FpsOverlay.cs).
        public bool FpsCounter { get; set; } = false;
        public bool FpsOverlay { get; set; } = false;
        public bool FpsOverlaySensors { get; set; } = true;
        // 0 top left, 1 top right, 2 bottom left, 3 bottom right.
        public int FpsOverlayCorner { get; set; } = 0;
        // Favourite colours saved in the colour picker (hex RRGGBB, at most 10).
        public List<string> SavedColors { get; set; } = new List<string>();

        // Tuning, Core tests: the last choices for the tests.
        public double CpuScanSecondsPerCore { get; set; } = 30;
        public double CpuAllCoreSeconds { get; set; } = 120;
        public double CpuTuneMinutes { get; set; } = 6;
        public int CpuTuneStep { get; set; } = 5;
        public bool CpuTuneRefine { get; set; } = true;
        public int CpuTuneMargin { get; set; } = 3;
        public int CpuTuneFloor { get; set; } = -50;
        // Smaller steps and a longer final check for the cores the factory ranked highest (CPPC); a final check of every result.
        public bool CpuTuneUseQuality { get; set; } = true;
        public bool CpuTuneFinalCheck { get; set; } = true;
        public bool CpuTuneFromSettings { get; set; } = false;
        public bool CpuTuneVerifyOnly { get; set; } = false;
        public string CpuTuneLoad { get; set; } = "builtin";
        public string YCruncherExe { get; set; } = "";

        public bool StartWithWindows { get; set; } = false;
        // The starter (RogControl.exe) checks the prerequisites (.NET Desktop Runtime, PawnIO) for updates with winget once a day.
        // Missing prerequisites are always installed, because the app cannot run without them.
        public bool PrereqAutoUpdate { get; set; } = true;
        // Name of the profile loaded or saved last (shown in the profile selectors). Never copied from a profile.
        public string ActiveProfile { get; set; } = "";
        // History, CPU cores: threads grouped under their core (true) or listed by Windows CPU number (false).
        public bool DashThreadsByCore { get; set; } = true;
        // History, Graphs: record automatically while a game or heavy work runs; minutes shown in the charts (0 = all).
        public bool StatsAutoRecord { get; set; } = false;
        // Ultimate mode: when the NVIDIA GPU does not wake up from sleep, set the GPU mode to Standard so the AMD graphics drive
        // the screen from the next start (GpuWakeGuard); optionally restart Windows at once.
        public bool GpuWakeGuard { get; set; } = true;
        public bool GpuWakeGuardRestart { get; set; } = false;
        public int StatsRangeMinutes { get; set; } = 15;
        public bool StartMinimized { get; set; } = false;
        public bool AlwaysOnTop { get; set; } = false;

        // Laptop extras, as in G-Helper. All off or 'leave alone' by default.
        // Seconds without input until the keyboard backlight goes off, 0 = never (Services/RogExtras.cs).
        public int BacklightOffPluggedSeconds { get; set; } = 0;
        public int BacklightOffBatterySeconds { get; set; } = 0;
        // Win key: 0 works normally, 1 locked while a game runs, 2 always locked (Services/SpecialKeys.cs).
        public int WinKeyLock { get; set; } = 0;
        // What the ROG key does: "" leave it alone, "open", "mode", "screenshot", "play", "mute".
        public string RogKeyAction { get; set; } = "";
        // The panel's optimal brightness: -1 leave alone, 0 off, 1 on, 2 on battery only.
        public int OptimalBrightness { get; set; } = -1;
        // Last value sent for the memory of the AMD graphics; the firmware does not always report it. Never from a profile.
        public int IgpuMemory { get; set; } = 0;
        // Lid closed does nothing while plugged in with an external screen (Services/WindowsPower.cs).
        public bool ClamshellMode { get; set; } = false;
        // When Eco switches the NVIDIA GPU off: stop NVIDIA's services, close the programs that use the GPU.
        public bool EcoStopNvServices { get; set; } = false;
        public bool EcoCloseGpuApps { get; set; } = false;

        // Cleaning standby memory by itself (StandbyCore/StandbyRules.cs): after a game, when the PC is not in use, and during a
        // game (only files of other programs, StandbyCore/StandbyFiles.cs). The last two are off by default and need little free memory.
        // On by default, as the owner asked: it only drops cached copies of the game that was closed.
        public bool StandbyClosedGame { get; set; } = true;
        public int StandbyAfterGameMinutes { get; set; } = 2;
        public bool StandbyIdle { get; set; } = false;
        public int StandbyIdleMinutes { get; set; } = 10;
        public bool StandbyInGame { get; set; } = false;
        public int StandbyLeastMb { get; set; } = 1024;
        public int StandbyFreeBelowMb { get; set; } = 1024;
        // Windows' own files are left alone, unless the owner of the PC wants them cleaned too: then only while no game runs, after
        // these minutes without input.
        public bool StandbyWindowsToo { get; set; } = false;
        public int StandbyWindowsMinutes { get; set; } = 60;
        // Demanding programs count as well (StandbyCore/BusyRules.cs). No choice of its own, so not a public property either.
        bool StandbyCore.IStandbySettings.StandbyDemanding { get { return true; } }
        // The cleaner's third choice, 'with everything else', does not exist here. Not a public property, so it is not saved.
        int StandbyCore.IStandbySettings.StandbyWindows
        {
            get { return StandbyWindowsToo ? StandbyCore.StandbyWindowsFiles.OwnTime : StandbyCore.StandbyWindowsFiles.Never; }
            set { }
        }

        // Laptops of other makers (Services/MakerControl.cs). MakerControl is the owner's tick that RogControl may send anything
        // to them at all; no model is confirmed yet. Never taken from a profile.
        public bool MakerControl { get; set; } = false;
        // The maker's power mode follows Silent, Balanced and Turbo.
        public bool MakerModeFollow { get; set; } = false;
        // Battery limit in percent, 100 = none, 0 = leave it as the laptop has it.
        public int MakerBatteryLimit { get; set; } = 0;

        // Repairs values a hand-edited or old settings file (or profile) may hold: missing lists and broken fan curves.
        public void Normalize()
        {
            if (ExtraGameFolders == null) ExtraGameFolders = new List<string>();
            if (ManualProcesses == null) ManualProcesses = new List<string>();
            if (IgnoredProcesses == null) IgnoredProcesses = new List<string>();
            if (HeavyProcesses == null) HeavyProcesses = new List<string>();
            if (InstallProcesses == null) InstallProcesses = new List<string>();
            if (SavedColors == null) SavedColors = new List<string>();
            // A damaged GPU curve is not repaired: guessed points could be too fast.
            if (GpuCurve == null || GpuCurve.Contains(null)) GpuCurve = new List<GpuCurvePoint>();
            if (CpuFanCurve == null || CpuFanCurve.Count < 2) CpuFanCurve = DefaultCurve();
            if (GpuFanCurve == null || GpuFanCurve.Count < 2) GpuFanCurve = DefaultCurve();
            if (MidFanCurve == null || MidFanCurve.Count < 2) MidFanCurve = DefaultCurve();
            // Values from a hand-edited settings.json or a profile: fan curves 0..110 C and 0..100 %, safety temperature 60..95 C.
            foreach (var curve in new[] { CpuFanCurve, GpuFanCurve, MidFanCurve })
            {
                curve.RemoveAll(p => p == null);
                foreach (var p in curve) { p.Temp = Math.Max(0, Math.Min(110, p.Temp)); p.Percent = Math.Max(0, Math.Min(100, p.Percent)); }
            }
            if (CpuFanCurve.Count < 2) CpuFanCurve = DefaultCurve();
            if (GpuFanCurve.Count < 2) GpuFanCurve = DefaultCurve();
            if (MidFanCurve.Count < 2) MidFanCurve = DefaultCurve();
            // Poll times as their boxes allow; a huge value would be refused by the timer at start.
            PollSeconds = Math.Max(1, Math.Min(60, PollSeconds));
            GpuPollSeconds = Math.Max(0, Math.Min(120, GpuPollSeconds));
            FanSafetyTemp = Math.Max(60, Math.Min(95, FanSafetyTemp));
            // The charge limit goes only to a known battery device (ChargeManager.AllowedDevices).
            if (!RogControl.Services.ChargeManager.IsAllowedDevice(AsusBatteryLimitDeviceId)) AsusBatteryLimitDeviceId = "0x00120057";
            if (SteamPath == null) SteamPath = "";
            if (ActiveProfile == null) ActiveProfile = "";
            // Keyboard colour bytes, the start delay (0..240 like its card), the charge limit (the Battery slider's 60..80 %).
            FnKeysMode = RogControl.Services.FnKeyService.Normalize(FnKeysMode);
            KeyboardR = Math.Max(0, Math.Min(255, KeyboardR));
            KeyboardG = Math.Max(0, Math.Min(255, KeyboardG));
            KeyboardB = Math.Max(0, Math.Min(255, KeyboardB));
            UvStartDelayMinutes = Math.Max(0, Math.Min(240, UvStartDelayMinutes));
            BacklightOffPluggedSeconds = Math.Max(0, Math.Min(3600, BacklightOffPluggedSeconds));
            BacklightOffBatterySeconds = Math.Max(0, Math.Min(3600, BacklightOffBatterySeconds));
            KbLevelBattery = RogControl.Services.KeyboardLevels.Fit(KbLevelBattery);
            KbLevelWeakCharger = RogControl.Services.KeyboardLevels.Fit(KbLevelWeakCharger);
            KbLevelEveryday = RogControl.Services.KeyboardLevels.Fit(KbLevelEveryday);
            KbLevelGaming = RogControl.Services.KeyboardLevels.Fit(KbLevelGaming);
            KbLevelHeavy = RogControl.Services.KeyboardLevels.Fit(KbLevelHeavy);
            WinKeyLock = Math.Max(0, Math.Min(2, WinKeyLock));
            RogKeyAction = RogKeyAction ?? "";
            SaverMaxMhz = RogControl.Services.PlanLimitRules.Mhz(SaverMaxMhz);
            BalancedMaxMhz = RogControl.Services.PlanLimitRules.Mhz(BalancedMaxMhz);
            PerformanceMaxMhz = RogControl.Services.PlanLimitRules.Mhz(PerformanceMaxMhz);
            SaverMinCores = RogControl.Services.PlanLimitRules.Cores(SaverMinCores);
            BalancedMinCores = RogControl.Services.PlanLimitRules.Cores(BalancedMinCores);
            PerformanceMinCores = RogControl.Services.PlanLimitRules.Cores(PerformanceMinCores);
            SaverMaxCores = RogControl.Services.PlanLimitRules.Cores(SaverMaxCores);
            BalancedMaxCores = RogControl.Services.PlanLimitRules.Cores(BalancedMaxCores);
            PerformanceMaxCores = RogControl.Services.PlanLimitRules.Cores(PerformanceMaxCores);
            if (MakerBatteryLimit != 60 && MakerBatteryLimit != 80 && MakerBatteryLimit != 100) MakerBatteryLimit = 0;
            LoadGpuPercent = Math.Max(10, Math.Min(100, LoadGpuPercent));
            LoadCpuPercent = Math.Max(10, Math.Min(100, LoadCpuPercent));
            GameCcd = Math.Max(0, Math.Min(16, GameCcd));
            StandbyCore.StandbyLimits.Apply(this);
            FpsOverlayCorner = Math.Max(0, Math.Min(3, FpsOverlayCorner));
            OptimalBrightness = Math.Max(-1, Math.Min(2, OptimalBrightness));
            ChargeLimitPercent = Math.Max(60, Math.Min(80, ChargeLimitPercent));
            PluggedMinutesBeforeLimit = Math.Max(0, Math.Min(100000, PluggedMinutesBeforeLimit));
            // Minutes and seconds: NaN or infinity become the default, then the range the cards allow.
            var d = new AppSettings();
            EnterSaverAfterMinutes = Finite(EnterSaverAfterMinutes, d.EnterSaverAfterMinutes, 0, 240);
            EnterPerformanceAfterMinutes = Finite(EnterPerformanceAfterMinutes, d.EnterPerformanceAfterMinutes, 0, 240);
            EnergySaverDelayMinutes = Finite(EnergySaverDelayMinutes, d.EnergySaverDelayMinutes, 0, 120);
            FanRampUpSeconds = Finite(FanRampUpSeconds, d.FanRampUpSeconds, 0, 600);
            FanRampDownSeconds = Finite(FanRampDownSeconds, d.FanRampDownSeconds, 0, 600);
            FanSuddenRiseC = Finite(FanSuddenRiseC, d.FanSuddenRiseC, 0, 100);
            FanTempAvgSeconds = Finite(FanTempAvgSeconds, d.FanTempAvgSeconds, 0, 600);
            CpuScanSecondsPerCore = Finite(CpuScanSecondsPerCore, d.CpuScanSecondsPerCore, 10, 300);
            CpuAllCoreSeconds = Finite(CpuAllCoreSeconds, d.CpuAllCoreSeconds, 20, 1800);
            CpuTuneMinutes = Finite(CpuTuneMinutes, d.CpuTuneMinutes, 0.5, 240);
        }

        static double Finite(double v, double def, double min, double max)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) v = def;
            return Math.Max(min, Math.Min(max, v));
        }

        public static List<string> DefaultHeavy()
        {
            return new List<string>
            {
                "Cinebench*", "3DMark*", "PCMark*", "Geekbench*", "Superposition", "Heaven", "Valley", "FurMark*", "OCCT", "prime95",
                "aida64", "y-cruncher", "CoronaBenchmark", "blender", "HandBrake", "HandBrakeCLI", "ffmpeg", "Resolve",
                "Adobe Premiere Pro", "AfterFX", "Adobe Media Encoder", "Topaz Video AI", "obs64"
            };
        }

        public static List<string> DefaultInstall()
        {
            return new List<string>
            {
                "msiexec", "TiWorker", "TrustedInstaller", "MoUsoCoreWorker", "DismHost", "winget", "WindowsPackageManagerServer",
                "setup", "setup*", "*setup", "*-setup*", "*_setup*", "*installer*", "install", "unins*", "vc_redist*", "dotnet-*",
                "*updater*", "SteamService", "EpicInstaller*",
                // Inno Setup (*.tmp) and NSIS (Au_, Un_A) run under these names; the rest are runtimes that games install.
                "*.tmp", "Au_", "Un_A", "vcredist*", "*prereq*", "dotNetFx*", "oalinst",
                "steam", "EpicGamesLauncher", "Battle.net", "GalaxyClient"
            };
        }

        public static List<FanPoint> DefaultCurve()
        {
            return new List<FanPoint>
            {
                new FanPoint { Temp = 40, Percent = 20 }, new FanPoint { Temp = 50, Percent = 25 },
                new FanPoint { Temp = 60, Percent = 35 }, new FanPoint { Temp = 70, Percent = 50 },
                new FanPoint { Temp = 80, Percent = 70 }, new FanPoint { Temp = 90, Percent = 100 }
            };
        }
    }
}
