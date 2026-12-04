# AI_README - RogControl

Notes for AI assistants working on this repo. Read before changing anything. This is the only AI notes file; a differently cased duplicate must never exist (it breaks Windows clones).

## What this is
WPF / .NET 10 tray app (RogControl.App.exe) with a .NET Framework 4.8 starter (RogControl.exe) for one laptop, the ASUS ROG Strix G16 G614PW. The owner builds and tests locally. Assistants cannot compile or run it.

## Rules
1. Never push placeholder text. Every push must contain the complete real file, and the user must have seen exactly that content first.
2. Do not claim a build or test passed unless the user reported it or the Actions run is verified.
3. Dry run stays ON by default. Anything that writes to firmware, registry, HID (keyboard lighting included, also the 'Apply lighting' button), powercfg, display, downloads or installs an update, or runs an external tool, only logs while dry run is on. Changing dry run re-applies state (Engine does this).
4. Do not commit bin/ or obj/ (they are in .gitignore).
5. Do not change firmware device IDs or packet formats without a source. G-Helper is the reference.
6. Never cap or throttle the CPU while a game runs (NoCapInGame). Silent never writes a boost value unless the user chose one.
7. Undervolt and SMU limits: only zero or negative Curve Optimizer offsets, never below -50, or -100 with the owner's opt-in UvExtendedRange (confirmation dialog; never taken from a profile). AppSettings clamps to -100, UndervoltService and the UI to AppSettings.UvFloor. SMU writes go through Services/RyzenSmu.cs only; its mailbox addresses and command ids come from G-Helper (app/Pawn/RyzenSmu.cs) and Universal x86 Tuning Utility (RyzenAdj/SMU command tables). Do not add a command or CPU family without such a source. Every SMU write respects dry run, holds the Global\Access_PCI mutex and arms TuningGuard.
8. Docs are README.md (humans) and this file only. There is no CHANGELOG; release notes go on the GitHub release. Update both files whenever behaviour changes.
9. Avoid editing MainWindow.xaml / .xaml.cs (large). Add views in Views/ and install them from App.xaml.cs.
10. Re-read your own code for compile errors before showing it. Each write needs its own confirmation, and parallel commits to main collide (not a fast-forward), so write one at a time.
11. Start-up safety: automatic undervolt and power-limit writes wait UvStartDelayMinutes after start (counted as min(Windows uptime, app runtime) because Fast Startup keeps the tick counter running) and are skipped while TuningGuard suspects a crash. Keep both checks on every new automatic tuning write.

## File map
- App.xaml: dark styles, DkAccent brush, checkbox template (tick path centred in the 16 px inner box). App.xaml.cs: startup, SessionEnding, Self-test tab, then installs UiExtras, DashboardExtras, UiPatches, KeyboardColorHelper, GeneralExtras, FanExtras, DisplayExtras, DisplayColorExtras and LimitsExtras, then starts UpdateService and PrerequisiteService.
- MainWindow.xaml / .xaml.cs: main tabs and old tabs. The old Power tab is replaced at startup by Views/PowerView.cs; MainWindow.Patches.cs keeps its controls in sync.
- Views/ExtraViews.cs: UiExtras (Install, CardStyle), DashboardLayout (regroups the cards into sections, hides the old Fans text line, power row with CPU and GPU watts), FanStateCard, DiagnosticsView, AdvancedView (performance guard, GPU poll, verbose log, CurveOptimizerCard).
- Views/DashboardExtras.cs: ProfileBar inserted at the top, LiveCard (value plus optional sub-line), CoresView (two cards: core tiles, and thread tiles grouped per core or in Windows CPU order (DashThreadsByCore); CCD colour stripes and hover highlighting from CpuTopology).
- Views/PrerequisitesView.cs: PrerequisitesCard (General tab: versions, pending updates, daily check switch, 'Look for updates now', 'Install updates now' restarts through the starter with --prereqs-now --wait-pid=). Services/PrerequisiteService.cs: the app's daily winget check (list --upgrade-available only, never installs) writes pending=<ids> to prerequisites.txt; its Ids must match the starter's list.
- Views/ProfilesView.cs: ProfileData, ProfileStore (%APPDATA%\RogControl\profiles\*.json: settings, power limits, display colour; Kept lists the properties a profile never changes), ProfileCard (top of General), ProfileBar (Dashboard). TrayService has a Profile submenu.
- Services/SettingsEvents.cs: Replaced is raised by MainWindow.ReloadAllSettings (MainWindow.Patches.cs) after a profile load or Reset to defaults; every card that copies settings into controls subscribes and reloads. New cards must subscribe too. PowerLimitStore.Data and DisplayColorService.Values are updated in place because rows and sliders keep references to them.
- Services/VisualEffects.cs: transparency (HKCU Personalize EnableTransparency) and animations (SPI client-area and minimize animation) off with energy saver; the user's values are kept in visual-effects-original.json until restored (also at the next start after a crash).
- Heavy work: GameDetector also matches Settings.HeavyProcesses (trailing * = prefix) and sets HeavyRunning; Engine treats it like a game for Decide (Turbo), GameRunning (no cap, Eco off) and the charger fallback, but not for the display refresh rate. PowerManager.UpdateLoad smooths CPU/GPU load every tick; LoadBusy (EnergySaverOffOnLoad, CPU/GPU %) adds sustained load, with 10 points of hysteresis.
- Energy saver: the Engine tick runs PowerManager.Decide first (no writes), then EnergySaverTick, then Apply, because energy saver locks the Windows power mode and must be off before a switch to Turbo. Engine.Busy = game, heavy work, the Turbo profile (chosen or about to be) or sustained load. If Apply had to skip the power mode while energy saver was on (OverlayPending), it is applied again once energy saver is off. On when nothing busy has run for EnergySaverDelayMinutes (EnergySaverOnlyInSilent limits it to Silent): ESBATTTHRESHOLD 100/100 plus the WNF Quick Settings toggle; off (threshold 0/0) while a game runs. Edge-triggered so manual switching is respected.
- Services/CrashReport.cs: crash-*.txt files (AppDomain and UI exceptions; UI exceptions are handled so the app keeps running), and wevtutil queries for PC crashes (System 41/6008/1001) and RogControl crashes (Application 1000/1026). Shown in Diagnostics and the Self-test.
- Power limits (Views/LimitsExtras.cs): ACPI ranges from G-Helper AsusACPI.cs (general values, not its 'G614 = Intel HX' raise), B1 removed, B0 only without NVIDIA (no C0), row 98 max = nvidia-smi power.max_limit - base (0x00120099) - 25. SMU ranges capped at UXTU's Dragon/Fire Range 'Extreme' preset; SMU rows hidden and not sent while the firmware has A0, unless PlFile.ShowSmu. RyzenSmu.ReadPmLimits reads STAPM/fast/slow/Tctl from the PM table (G-Helper GetPowerLimits indexes: 0, 2, 4, Tctl 10 for 0x54/0x62 tables). Apply refuses sustained > slow > fast inversions. Per-core Curve Optimizer is sent 20-bit (UXTU BuildCoperArg).
- Services/PowerNative.cs: power API reads (works for hidden settings; falls back to powercfg /qh, then /query), Windows power mode in effect, energy saver state and the Quick Settings energy saver toggle (WNF state, from G-Helper).
- Views/CurveOptimizerView.cs: NegativeBox (typed negative-only box) and CurveOptimizerCard (all-core or per-core offsets, presets, read back).
- Views/LimitsExtras.cs: StartupSafetyCard (General tab: delay, crash guard), PowerLimitStore, PowerLimitsView (Power limits tab: ASUS ACPI limits like G-Helper, SMU limits like UXTU).
- Views/DisplayExtras.cs: BacklightCard (Mini-LED local dimming, both firmware variants, and panel overdrive), GpuModeCard (MUX / G-Sync), VrrCard. Views/DisplayColor.cs: gamma-ramp colour with typed values.
- Views/FanExtras.cs: Fan response card in the Fans tab. Views/GeneralExtras.cs: reset and update cards. Views/KeyboardColorHelper.cs: colour picker. Views/PowerView.cs: new Power tab and UiPatches.
- Services/Engine.cs: poll tick, dry-run change detection, settings migration, BoostGuard. PowerManager.cs: Silent/Balanced/Turbo decisions, apply, readbacks. FanLinkService.cs: temperature averaging, ramp, safety, firmware curve writes. SensorService.cs: LibreHardwareMonitor CPU read with per-thread loads, GPU through NVML with nvidia-smi fallback.
- Services/UpdateService.cs: GitHub Releases check, download with token (no token on the redirect), SHA-256 check, cmd-script install with a <folder>.previous backup; per-update work folder under %TEMP%\RogControlUpdate; the app moves its working directory to the program folder first.
- Services/RyzenSmu.cs: PawnIO RyzenSMU module (from the LibreHardwareMonitorLib resources), CPU family detection, Curve Optimizer and power-limit mailbox commands. Services/TuningGuard.cs: start delay and crash marker (%APPDATA%\RogControl\tuning-active.txt; a suspected crash is kept in tuning-crash.txt until the user confirms, so a normal exit in between cannot clear it). Services/CpuTopology.cs: cores, threads and L3 groups from GetLogicalProcessorInformation.
- ChargeManager writes the charge limit to AsusBatteryLimitDeviceId from settings.json (the id the battery self-test checks), G-Helper's 0x00120057 by default.
- Services/DiagnosticsService.cs, ResetService.cs, BoostGuard.cs, VrrService.cs, UndervoltService.cs, BatteryService.cs, ChargerService.cs, ChargeManager.cs, DisplayService.cs, GameDetector.cs, KeyboardLightingService.cs, AsusAcpi.cs, SelfTest.cs, TrayService.cs, ConfigService.cs, Proc.cs, StartupService.cs, PawnIoCheck.cs, Log.cs.
- Models/AppSettings.cs: all settings and defaults (UvExePath and UvArgs were removed; old values in settings.json are ignored) (Reset copies defaults onto every writable property, which also clears the update token). SettingsVersion drives one-time upgrades.
- .github/workflows/release.yml: builds on push (check only) and on release or manual run with a tag; creates the release if missing, attaches RogControl.zip and RogControl.zip.sha256. The tag sets the assembly version.

## Starter and prerequisites
- RogControl.exe is Launcher/ (net48, never needs a newer .NET). It installs missing prerequisites with winget (Microsoft.DotNet.DesktopRuntime.<major>, namazso.PawnIO), installs the updates the app marked as pending (PrereqAutoUpdate), does its own full check only when forced (--prereqs-now) or when the app has not checked for 14 days, writes prerequisites.txt (pending cleared), then starts RogControl.App.exe. Its window is invisible and never takes the focus unless something is installed. Autostart and the updater always start RogControl.exe.
- To move to a newer .NET: change TargetFramework in RogControl.csproj, DotnetMajor and DotnetDownload in Launcher/Program.cs, PrerequisiteService.Ids, and dotnet-version in the workflow, in the same commit. The installed updater starts the new starter, which installs the new runtime first.
- Bridge from v18 and older (.NET 8, no starter): their updater copies the zip over the folder (robocopy /E) and starts <folder>\RogControl.exe, which is now the starter. Keep the starter's file name RogControl.exe for that reason. Newer updaters mirror the folder (/MIR) so old files do not stay.
- Prerequisites are outside dry run (rule 3 exception): they install software and change no laptop setting.

## Release process
Run Actions, Build and release, Run workflow with a tag newer than the latest release (v20.0.0 was the latest at the last review). Check that the run is green and both files are attached before telling the user it is released. Assistants have no release-creation tool.

## Not verified
- The Actions builds of v19.0.0 and v20.0.0 were green. The owner reported crashes after v19 without details; Diagnostics and the Self-test now list PC and app crashes, ask for that report first.
- Firmware performance mode (0x00120075) reads back 3 when 2 is requested on the owner's laptop while Armoury Crate services run; cause not confirmed (Armoury Crate or the fan-curve writes).
- Diagnostics showed powercfg reads for boost mode, energy preference and the energy saver threshold failing (n/a) while maximum processor state worked. Those three are hidden settings, which powercfg /query does not show; reads now go through the power API (PowerNative). Energy saver was never switched directly before; it is now pressed through the WNF toggle G-Helper uses. Both unverified on the laptop.
- HID keyboard packets, mid fan IDs, USB-C charger ID, Eco mode, refresh-rate switching, the VRR registry flag, NVML reading and the install script after the temp-folder fix are unverified.
- Not run on hardware yet: the SMU Curve Optimizer (all-core and per-core, including the CCD/core mask on Fire Range), the per-core read-back format, the SMU power limits, the Mini-LED 0x0005002E variant, overdrive, the MUX switch, NVML power readings, LHM Package power and the crash-guard marker. The code compiles (dotnet build with EnableWindowsTargeting, 0 warnings) but has not been started on Windows.
- Writing PERFBOOSTMODE to the OVERLAY_SCHEME_* aliases is not verified.

## Backlog
- Capability report: probe every ATKACPI id, powercfg setting, sensor, display mode and updater state, and record each failure with its exit code (Diagnostics tab, copy button).
- Fan curve graph editor; pause/resume automation.
- Remove the old Power tab from MainWindow.xaml and its load/save code, then MainWindow.Patches.SyncOldPowerControls.
- Mark a profile as changed when settings differ from the saved file.
- Show the fused (factory) limits through the PSMU get-pbo-fused-* commands UXTU lists (0xD9-0xDE); reply formats not verified.
- Fan curve and SMU limit profiles per power mode (G-Helper stores limits per mode).
- Done: one shared power setting reader (PowerNative.Read); profiles with selectors; bin/ and obj/ untracked; charger drain latch reset while a game pauses the fallback; SelfTest process scan disposes processes; keyboard saved colours.
