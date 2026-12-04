# AI_README - RogControl

Notes for AI assistants working on this repo. Read before changing anything. This is the only AI notes file; a differently cased duplicate must never exist (it breaks Windows clones).

## What this is
WPF / .NET 8 tray app for one laptop, the ASUS ROG Strix G16 G614PW. The owner builds and tests locally. Assistants cannot compile or run it.

## Rules
1. Never push placeholder text. Every push must contain the complete real file, and the user must have seen exactly that content first.
2. Do not claim a build or test passed unless the user reported it or the Actions run is verified.
3. Dry run stays ON by default. Anything that writes to firmware, registry, HID, powercfg, display, downloads or installs an update, or runs an external tool, only logs while dry run is on. Changing dry run re-applies state (Engine does this).
4. Do not commit bin/ or obj/ (they are in .gitignore).
5. Do not change firmware device IDs or packet formats without a source. G-Helper is the reference.
6. Never cap or throttle the CPU while a game runs (NoCapInGame). Silent never writes a boost value unless the user chose one.
7. Undervolt: only zero or negative offsets; arguments must contain {offset} or {hex}; no built-in SMU writes without a verified source. The UI and AppSettings both enforce this.
8. Docs are README.md (humans) and this file only. There is no CHANGELOG; release notes go on the GitHub release. Update both files whenever behaviour changes.
9. Avoid editing MainWindow.xaml / .xaml.cs (large). Add views in Views/ and install them from App.xaml.cs.
10. Re-read your own code for compile errors before showing it. Each write needs its own confirmation, and parallel commits to main collide (not a fast-forward), so write one at a time.

## File map
- App.xaml: dark styles, DkAccent brush, checkbox template (tick path centred in the 16 px inner box). App.xaml.cs: startup, SessionEnding, Self-test tab, then installs UiExtras, UiPatches, KeyboardColorHelper, GeneralExtras and FanExtras, then starts UpdateService.
- MainWindow.xaml / .xaml.cs: main tabs and old tabs. The old Power tab is replaced at startup by Views/PowerView.cs; MainWindow.Patches.cs keeps its controls in sync.
- Views/ExtraViews.cs: UiExtras (Install, CardStyle), DashboardLayout (regroups the twelve cards into sections, hides the old Fans text line), FanStateCard, CpuCard (cores as rows, threads as columns), DiagnosticsView, AdvancedView (negative-only offset boxes).
- Views/FanExtras.cs: Fan response card in the Fans tab. Views/GeneralExtras.cs: reset and update cards. Views/KeyboardColorHelper.cs: colour picker. Views/PowerView.cs: new Power tab and UiPatches.
- Services/Engine.cs: poll tick, dry-run change detection, settings migration, BoostGuard. PowerManager.cs: Silent/Balanced/Turbo decisions, apply, readbacks. FanLinkService.cs: temperature averaging, ramp, safety, firmware curve writes. SensorService.cs: LibreHardwareMonitor CPU read with per-thread loads, GPU through NVML with nvidia-smi fallback.
- Services/UpdateService.cs: GitHub Releases check, download with token (no token on the redirect), SHA-256 check, cmd-script install with a <folder>.previous backup; per-update work folder under %TEMP%\RogControlUpdate; the app moves its working directory to the program folder first.
- Services/DiagnosticsService.cs, ResetService.cs, BoostGuard.cs, VrrService.cs, UndervoltService.cs, BatteryService.cs, ChargerService.cs, ChargeManager.cs, DisplayService.cs, GameDetector.cs, KeyboardLightingService.cs, AsusAcpi.cs, SelfTest.cs, TrayService.cs, ConfigService.cs, Proc.cs, StartupService.cs, PawnIoCheck.cs, Log.cs.
- Models/AppSettings.cs: all settings and defaults (Reset copies defaults onto every writable property, which also clears the update token). SettingsVersion drives one-time upgrades.
- .github/workflows/release.yml: builds on push (check only) and on release or manual run with a tag; creates the release if missing, attaches RogControl.zip and RogControl.zip.sha256. The tag sets the assembly version.

## Release process
Run Actions, Build and release, Run workflow with a tag newer than the installed version (for example v15.0.0). Check that the run is green and both files are attached before telling the user it is released. Assistants have no release-creation tool.

## Not verified
- No build result is known for commits after v14.0.0 unless the user reports it.
- Firmware performance mode (0x00120075) reads back 3 when 2 is requested on the owner's laptop while Armoury Crate services run; cause not confirmed (Armoury Crate or the fan-curve writes).
- Diagnostics show powercfg reads for boost mode, energy preference and the energy saver threshold failing (n/a) while maximum processor state works; cause unknown. Energy saver therefore may never turn on. Needs the exact powercfg output and a verbose log.
- HID keyboard packets, mid fan IDs, USB-C charger ID, Eco mode, refresh-rate switching, the VRR registry flag, NVML reading, the undervolt tool flags and the install script after the temp-folder fix are unverified.
- Writing PERFBOOSTMODE to the OVERLAY_SCHEME_* aliases is not verified.

## Backlog
- Capability report: probe every ATKACPI id, powercfg setting, sensor, display mode and updater state, and record each failure with its exit code (Diagnostics tab, copy button).
- Batch 2: save up to 10 keyboard colours (AppSettings.SavedColors exists), settings profiles with a selector, per-channel display colour through the Windows gamma ramp (gamut is not possible this way).
- Fan curve graph editor; pause/resume automation.
- Remove the old Power tab from MainWindow.xaml and its load/save code, then MainWindow.Patches.SyncOldPowerControls.
- git rm -r --cached bin obj (about 55 tracked build files; deleting one at a time through the connector is impractical, so the owner runs it locally).
- ChargerService: reset the drain latch while a game pauses the fallback. One shared powercfg query parser. SelfTest 'Process scan' does not dispose processes.
