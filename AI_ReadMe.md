# AI_ReadMe (AI reference, terse)

Name: RogControl only. Never use the retired earlier name in files, comments or commits. Repo: RileyRean/RogControl (private), branch main. Updated 2026-11-29.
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
ASUS IDs: battery limit 0x00120057, perf mode 0x00120075, CPU fan 0x00110024, GPU fan 0x00110025, IOCTL 0x0022240C, success==1 (from memory of G-Helper). Also: overlay names OVERLAY_SCHEME_MIN/HIGH, PawnIO detection, firmware obeying failsafe curves. Nothing has been compiled or run by the AI.

## TODO (not applied)
1. StartupService: schtasks default blocks start on battery -> use Register-ScheduledTask -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
2. Dry run off does not re-apply power state -> set Power.Current = PState.Unknown in ChkDry_Click and Engine.SettingsChanged
3. OnClosing blocks logoff -> set MainWindow.Exiting = true on SessionEnding
4. Plugged timer restarts with app -> on first tick, if OnAc and Percent >= limit, backdate _pluggedSince
5. Boost stays off after exit/crash in saver -> restore PerformanceBoostMode in Engine.Shutdown
6. No UI fields for FanRampUpSeconds / FanRampDownSeconds / FanSuddenRiseC
7. Dark title bar: DwmSetWindowAttribute (attr 20, 35, 36, 34) in MainWindow.OnSourceInitialized
8. bin/ obj/ committed -> .gitignore + git rm -r --cached
9. Planned: crash flag file, watchdog, stale-sensor check, per-component temp ceilings, fan RPM check

## Workflow
- Writes: confirm_action first with identical args; updates need current sha; push_files for multi-file.
- Cannot compile/run, cannot read generated images as files, cannot rename/delete repos. Ask for the Visual Studio Error List on failures.
- User: Sebastian, direct, informal, wants concise answers and exact edit locations (step by step), not a C# developer. New hardware-writing features go behind dry run + self-test gate.
