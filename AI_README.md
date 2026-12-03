# AI_README - RogControl

Notes for AI assistants working on this repo. Read before changing anything. This is the only AI notes file; an old AI_ReadMe.md (different case) must not exist.

## What this is
WPF / .NET 8 tray app for one laptop: ASUS ROG Strix G16 G614PW. The owner builds and tests locally; assistants cannot compile or run it.

## Rules
1. Never push placeholder text. Every push_files call must contain the complete real file contents, and the user must have seen exactly those contents first.
2. Do not claim a build or test passed unless the user reported it.
3. Dry run stays ON by default. Anything that writes to firmware, registry, HID, powercfg, display, downloads or installs an update, or runs an external tool must only log when dry run is on. Changing dry run must re-apply state (Engine does this).
4. Do not commit bin/ or obj/.
5. Do not change firmware device IDs or packet formats without a source (G-Helper is the reference).
6. Never cap or throttle the CPU while a game is running (NoCapInGame). Silent never writes a boost value unless the user chose one.
7. Undervolt: only zero or negative offsets, the arguments must contain {offset} or {hex}, no built-in SMU writes without a verified source.
8. Update CHANGELOG.md, README.md and this file with every change.
9. Avoid editing MainWindow.xaml / .xaml.cs (big files); add views in Views/ and install them from App.xaml.cs.
10. Compile-check your own code by reading it again before showing it (a nonexistent return type was caught once at the last moment).

## File map
- App.xaml: global dark styles and the DkAccent brush. App.xaml.cs: startup, SessionEnding, Self-test tab, installs UiExtras, UiPatches, KeyboardColorHelper and GeneralExtras, starts the UpdateService (App.Updater).
- MainWindow.xaml / .xaml.cs: main tabs and the older tabs. The old Power tab is still defined there but replaced at startup by Views/PowerView.cs; MainWindow.Patches.cs keeps its controls in sync so Save all cannot overwrite new settings.
- Views/ExtraViews.cs: UiExtras.Install, CpuCard, DiagnosticsView, AdvancedView. Views/PowerView.cs: UiPatches and the new Power tab. Views/KeyboardColorHelper.cs: colour picker. Views/GeneralExtras.cs: ResetCard and UpdateCard appended to the General tab (found through MainWindow.chkStartWin). All built in code.
- Services/Engine.cs: poll tick, dry-run change detection, settings migration (version 11), BoostGuard snapshot and restore.
- Services/PowerManager.cs: Silent / Balanced / Turbo, Decide, Apply, readbacks, BoostReadback.
- Services/BoostGuard.cs: original boost values saved to boost-original.json and restored at exit, RestoreNow, ResetToEnabled.
- Services/ResetService.cs: 'Hand control back to Windows' steps and the factory power plan reset.
- Services/UpdateService.cs: GitHub Releases check (timer in hours/days/weeks/months), download with token (no token on the redirect), sha256 check, cmd-script install with <folder>.previous backup.
- Services/DiagnosticsService.cs, SensorService.cs, VrrService.cs, UndervoltService.cs, Log.cs.
- Services/BatteryService.cs, DisplayService.cs, GameDetector.cs, ChargeManager.cs, ChargerService.cs, FanLinkService.cs, KeyboardLightingService.cs, AsusAcpi.cs, SelfTest.cs, TrayService.cs, ConfigService.cs, Proc.cs, StartupService.cs, PawnIoCheck.cs.
- Models/AppSettings.cs: all settings and defaults. RogControl.csproj carries the version (10.0.0) that the updater compares with the release tag.

## Known untested or risky
- Nothing pushed since 2026-12-01 has been compiled or run by the assistant.
- Writing PERFBOOSTMODE with powercfg to the OVERLAY_SCHEME_* aliases and the alias meanings are not verified on this machine.
- ASUS firmware performance mode (0x00120075), HID keyboard packets, mid fan IDs, USB-C charger mode ID, Eco mode, refresh-rate switching and the VRR registry flag are unverified.
- Updater: never run against a real release; the repository is private (token needed) and has no release yet; the cmd install script and robocopy flags are untested.
- ResetService: powercfg /restoredefaultschemes behaviour on this machine is unverified.
- LibreHardwareMonitor usually has no per-core temperatures on Ryzen. Undervolt tool flags and the {hex} encoding are unverified.

## Cleanup backlog
- Remove the old Power tab from MainWindow.xaml and its load/save code, then drop MainWindow.Patches.SyncOldPowerControls.
- git rm -r --cached bin obj; delete AI_ReadMe.md.
- A GitHub Actions workflow that builds and publishes a release zip on a tag (also gives a compile check).
- ChargerService: reset the drain latch while a game pauses the fallback.
- One shared powercfg query parser. SensorService.ReadCpuTemp is unused. SelfTest 'Process scan' does not dispose processes.

## Settings
Stored at %APPDATA%\RogControl\settings.json via AppSettings. The Reset button copies defaults onto every writable property (this also clears the update token), so new settings need correct defaults in AppSettings. SettingsVersion drives one-time upgrades in the Engine constructor.
