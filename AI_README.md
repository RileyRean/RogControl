# AI_README - RogControl

Notes for AI assistants working on this repo. Read before changing anything. This is the only AI notes file; an old AI_ReadMe.md (different case) must not exist.

## What this is
WPF / .NET 8 tray app for one laptop: ASUS ROG Strix G16 G614PW. The owner builds and tests locally; assistants cannot compile or run it.

## Rules
1. Never push placeholder text. Every push_files call must contain the complete real file contents, and the user must have seen exactly those contents first.
2. Do not claim a build or test passed unless the user reported it.
3. Dry run stays ON by default. Anything that writes to firmware, registry, HID, powercfg, display or runs an external tool must only log when dry run is on. Changing dry run must re-apply state (Engine does this).
4. Do not commit bin/ or obj/.
5. Do not change firmware device IDs or packet formats without a source (G-Helper is the reference).
6. Never cap or throttle the CPU while a game is running (NoCapInGame). Silent never writes a boost value unless the user chose one.
7. Undervolt: only zero or negative offsets, the arguments must contain {offset} or {hex}, no built-in SMU writes without a verified source.
8. Update CHANGELOG.md, README.md and this file with every change.
9. Avoid editing MainWindow.xaml / .xaml.cs (big files); add views in Views/ and install them from App.xaml.cs.

## File map
- App.xaml: global dark styles and the DkAccent brush. App.xaml.cs: startup, SessionEnding, Self-test tab, installs UiExtras, UiPatches and KeyboardColorHelper.
- MainWindow.xaml / .xaml.cs: main tabs and the older tabs. The old Power tab is still defined there but replaced at startup by Views/PowerView.cs; MainWindow.Patches.cs keeps its controls in sync so Save all cannot overwrite new settings.
- Views/ExtraViews.cs: UiExtras.Install, CpuCard, DiagnosticsView, AdvancedView. Views/PowerView.cs: UiPatches and the new Power tab. Views/KeyboardColorHelper.cs: colour picker. All built in code.
- Services/Engine.cs: poll tick (battery, game scan every 6 s, charger, fans, power, display, VRR), dry-run change detection, settings migration (version 11), BoostGuard snapshot and restore.
- Services/PowerManager.cs: Silent / Balanced / Turbo (PState.Saver / Balanced / Performance), Decide (battery, charger, game, GPU, CPU load), Apply (firmware mode, energy saver, boost and limits into plan and overlay, overlay), readbacks, BoostReadback.
- Services/BoostGuard.cs: original boost values saved to boost-original.json and restored at exit; ResetToEnabled.
- Services/DiagnosticsService.cs, SensorService.cs, VrrService.cs, UndervoltService.cs, Log.cs.
- Services/BatteryService.cs (WMI values cached 5 min), DisplayService.cs (mode list cached), GameDetector.cs, ChargeManager.cs, ChargerService.cs, FanLinkService.cs, KeyboardLightingService.cs, AsusAcpi.cs, SelfTest.cs, TrayService.cs, ConfigService.cs, Proc.cs, StartupService.cs, PawnIoCheck.cs.
- Models/AppSettings.cs: all settings and defaults.

## Known untested or risky
- Nothing pushed since 2026-12-01 has been compiled or run by the assistant.
- Writing PERFBOOSTMODE with powercfg to the OVERLAY_SCHEME_* aliases and the alias meanings (MIN best efficiency, NONE balanced, HIGH higher, MAX best performance) are not verified on this machine.
- ASUS firmware performance mode (0x00120075), HID keyboard packets, mid fan IDs, USB-C charger mode ID, Eco mode, refresh-rate switching and the VRR registry flag are unverified.
- LibreHardwareMonitor usually has no per-core temperatures on Ryzen.
- Undervolt tool flags and the {hex} encoding are unverified.

## Cleanup backlog (found in the 2026-12-03 review)
- Remove the old Power tab from MainWindow.xaml and its load/save code, then drop MainWindow.Patches.SyncOldPowerControls.
- git rm -r --cached bin obj; delete AI_ReadMe.md.
- ChargerService: reset the drain latch while a game pauses the fallback.
- One shared powercfg query parser instead of two (DiagnosticsService and PowerManager).
- SensorService.ReadCpuTemp is unused. SelfTest 'Process scan' does not dispose processes. FanLinkService mutates settings without saving.
- PowerView and CpuCard timers keep running while hidden (cheap, but unnecessary).

## Settings
Stored at %APPDATA%\RogControl\settings.json via AppSettings. The Reset button copies defaults onto every writable property, so new settings need correct defaults in AppSettings. SettingsVersion drives one-time upgrades in the Engine constructor.
