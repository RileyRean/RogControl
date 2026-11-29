# AI_ReadMe (AI reference, terse)

Name: RogControl only. Never use the retired earlier name in files, comments or commits. Repo: RileyRean/RogControl (private), branch main. Updated 2026-11-29 (review after commit ad6b077).
Stack: WPF, .NET 8, C#, WinExe, admin manifest, ImplicitUsings off, Nullable off. Packages: System.Management, LibreHardwareMonitorLib. Target HW: ASUS ROG Strix G16 G614PW.
Function: power state (saver/performance), battery limit + health, linked fans max(CPU,GPU). Dry run default ON.

## Map (path: role)
- App.xaml.cs: startup, mutex, PawnIoCheck, MainWindow, AddSelfTestTab (inserts tab by code), tray, OnExit
- App.xaml: dark styles
- MainWindow.xaml/.cs: tabs + LoadToUi / BtnSave_Click / Refresh (BIG, edit in small pieces)
- SelfTestView.xaml/.cs: Self-test tab UI
- Models/AppSettings.cs: all settings + FanPoint
- Services/Engine.cs: owns services, TickAsync (main loop), gating, Shutdown
- Services/PowerManager.cs: Decide (hysteresis), Apply (powercfg boost + overlay)
- Services/GameDetector.cs: Steam vdf + appmanifest, running game by exe path under watched folders
- Services/ChargeManager.cs: plugged timer, target limit, gate check, SetLimit
- Services/FanLinkService.cs: max temp, curves, ramp, sudden jump, failsafe curve, Restore
- Services/AsusAcpi.cs: ATKACPI IOCTL, DeviceGet/DeviceSet, device IDs
- Services/SensorService.cs: LHM CPU temp, nvidia-smi GPU
- Services/BatteryService.cs: WMI root\WMI battery data
- Services/SelfTest.cs: TestResult, SelfTestGate (state file), SelfTest checks/tests
- Services/PawnIoCheck.cs, StartupService.cs (schtasks), TrayService.cs, ConfigService.cs, Log.cs, Proc.cs
- Runtime: %APPDATA%\RogControl\settings.json, log.txt, selftest.json

## Flow
Engine.TickAsync: GPU -> CPU temp -> battery -> game -> PowerManager -> ChargeManager.Tick -> FanLinkService.Tick. MainWindow.Refresh paints Engine fields.

## Locks
- Charge limit < 100 needs SelfTestGate.ChargeOk (battery write test). 100 always allowed.
- Fan writes need SelfTestGate.FanOk (user-confirmed fan test); locked = Engine passes dry=true. Fans paused while FanTestRunning.
- DryRun blocks all writes.

## Code rules
- Every file needs own usings.
- No `using System.Windows.Forms` in files using WPF types; WinForms fully qualified or aliased.
- System.Management version must satisfy LibreHardwareMonitorLib (downgrade warning = error).
- No property named Path where System.IO.Path is used.
- UI number parsing: invariant culture, ',' -> '.' (Czech locale).
- New setting = AppSettings.cs + LoadToUi + BtnSave_Click + XAML field.
- Prefer new files over editing big ones; push_files resends whole files.

## Unverified (flag when relevant)
ASUS IDs: battery limit 0x00120057, perf mode 0x00120075, CPU fan 0x00110024, GPU fan 0x00110025, IOCTL 0x0022240C, success==1 (from memory of G-Helper). Also: overlay names OVERLAY_SCHEME_MIN/HIGH, PawnIO detection, firmware obeying failsafe curves, README mermaid.ink image rendering. Nothing has been compiled or run by the AI.

## TODO (review 2026-11-29, priority order)
P0 build
- Whole project never compiled. First action when the user reports errors: fix from the Visual Studio Error List. Likely spots: SelfTest.cs tuple lambdas, LibreHardwareMonitorLib 0.9.6 API in SensorService (Computer, HardwareType, SensorType), System.Management 10.0.2 on net8.

P1 safety (before enabling any hardware write)
- S1 Fan test restore relies on writing the saved perf mode to reset curves (unverified). If curves stay at 100% after the test, add an explicit default-curve write or tell the user to cycle the Armoury Crate mode.
- S2 If the app dies mid charge test, limit stays at 98. If it dies mid fan test, fans stay 100 (safe direction).
- S3 Fan failsafe curve behaviour in firmware unverified; add crash flag file (restore on next start), watchdog, stale-sensor check, per-component temp ceilings, fan RPM check.
- S4 Fan gate (FanPassed) is not tied to app version or device; only the charge gate is tied to the device ID. Consider storing app version and invalidating on change.
- S5 CPU boost stays disabled after exit/crash in saver -> restore PerformanceBoostMode in Engine.Shutdown.

P2 behaviour fixes
- F1 StartupService: schtasks default blocks start on battery -> Register-ScheduledTask -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
- F2 Dry run off does not re-apply power state -> set Power.Current = PState.Unknown in ChkDry_Click and Engine.SettingsChanged
- F3 OnClosing blocks logoff -> set MainWindow.Exiting = true on SessionEnding
- F4 Plugged timer restarts with app -> on first tick, if OnAc and Percent >= limit, backdate _pluggedSince
- F5 Locked fan writes log '[DRYRUN] Would write fan curves' while dry run is off (Engine passes dry=true). Add a clear 'locked' log or a separate flag.
- F6 GPU poll via nvidia-smi can keep the dGPU awake; consider Windows GPU counters.
- F7 PawnIO detection (service key / Program Files folder) unverified; wrong result nags or lets the user continue silently.
- F8 SelfTest 'Process scan' does not dispose Process objects.

P3 UI and repo
- U1 No UI fields for FanRampUpSeconds / FanRampDownSeconds / FanSuddenRiseC (only in settings.json).
- U2 Dark title bar: DwmSetWindowAttribute (attr 20, 35, 36, 34) in MainWindow.OnSourceInitialized.
- U3 Self-test tab is inserted from App.xaml.cs by code; move into MainWindow.xaml if preferred.
- R1 bin/ and obj/ are committed (user re-uploaded them); add .gitignore (bin/ obj/ .vs/ *.user) and git rm -r --cached. They may contain the flagged WinRing0 driver.
- R2 README mermaid.ink image not render-checked; the Mermaid source block is the fallback.
- R3 zips/ folder never created (user dropped the idea; ignore unless asked).

## Workflow
- Writes: confirm_action first with identical args; updates need current sha; push_files for multi-file.
- Cannot compile/run, cannot read generated images as files, cannot rename/delete repos. Ask for the Visual Studio Error List on failures.
- User: Sebastian, direct, informal, wants concise answers and exact edit locations (step by step), not a C# developer. New hardware-writing features go behind dry run + self-test gate.
- Other AIs (the user may hand this file to one): same rules; do not claim anything is verified without a build or test result from the user.
