# Changelog

Versions before 10 were not numbered in git, so earlier history is grouped by the commits that exist (newest first). The assistant that wrote this code cannot compile or run it; nothing is marked tested unless you reported it.

## Version 10 (in progress)

### Reset to Windows values and updater
- General tab, new card 'Hand control back to Windows': one button switches RogControl's automation off (power manager, refresh rate, fan control and writes, charge limit, Eco, CPU limits, VRR, firmware mode, undervolt on start) and puts Windows values back: CPU boost (the values saved at start, otherwise Enabled), Energy saver 0 / 20, maximum processor state 100%, power mode Balanced, refresh rate maximum, charge limit 100%, NVIDIA GPU on, fans to firmware control. A second button runs powercfg /restoredefaultschemes (custom power plans are lost). In dry run both only list what they would do. Not touched: ASUS firmware performance mode, keyboard lighting, an applied undervolt.
- General tab, new card 'Updates': off, or automatic check every N hours, days, weeks or months; Check now; Install update; optional automatic install; repository (owner/name) and an access token field. The updater reads the latest GitHub Release, downloads the RogControl .zip asset, verifies a .sha256 asset when there is one, extracts it, then a cmd script waits for RogControl to exit, copies the current folder to <folder>.previous, copies the new files over it and starts RogControl again. Nothing is downloaded or installed in dry run.
- The project now carries version 10.0.0 (csproj), which the updater compares with the release tag.
- Note: the repository is private and has no published release yet, so there is nothing to update to until a release exists, and downloads need a read-only access token.

### Code review fixes
- Root cause of 'boost and buttons do nothing' found in review: turning DRY RUN off did not re-apply power. The engine now re-applies power, display and VRR whenever dry run changes.
- BoostGuard saves the Windows CPU boost values found at start and restores them at exit; tray item 'Reset CPU boost to Enabled'.
- Performance: battery WMI values read every 5 minutes, display mode list cached, game scan every 6 seconds.
- Logoff and shutdown are no longer blocked by the hide-to-tray close. Tick failures log the full exception. Tray modes renamed Silent / Balanced / Turbo.
- Keyboard colour picker: wheel, brightness slider, 16 presets, recent colours, live sending while dragging (not in dry run).

### Power rework - boost fix, profiles, new Power tab, undervolt protections
- CPU boost and the optional CPU limits are also written into the active Windows power-mode overlay. Silent no longer writes a boost value unless you choose one. Profiles Silent / Balanced / Turbo with boost, Windows power mode and an optional ASUS firmware mode. CPU load trigger. New Power tab. Undervolt: only zero or negative offsets are ever stored or sent.

### Phase 1b / 2 / 3 - UI extras, dark controls, VRR, undervolt option
- Dashboard CPU card, Advanced tab, Diagnostics tab, VRR option, undervolt option that runs a tool you choose, dark controls in App.xaml.

### Phase 1a - stability and diagnostics
- Saver CPU limit off by default, game guard, nvidia-smi on its own interval, readbacks after each apply, richer log, diagnostics report.

### Known leftovers (not changed yet)
- No GitHub release or release workflow exists yet; the updater needs a published release with a RogControl .zip asset.
- The old Power tab is still defined in MainWindow.xaml and its load/save code in MainWindow.xaml.cs, but it is replaced at startup and not shown.
- bin/ and obj/ are still tracked in git although .gitignore lists them (run git rm -r --cached bin obj once).
- AI_ReadMe.md (old, 2026-11-29) clashes with AI_README.md on Windows because the names differ only by case.
- ChargerService keeps its drain latch while a game runs. DiagnosticsService and PowerManager each contain their own powercfg query parser. SensorService.ReadCpuTemp() is unused.
- Pause/Resume automation, extending the fan self-test to the mid fan, per-core undervolt offsets.

## Version 9 and earlier
- 743a0e0 (Dec 2): restored the UI and tray files broken by 83b3a6d, minimize and close go to the tray, README and AI_README added.
- 83b3a6d (Dec 2): G-Helper-style battery limit (device 0x00120057 plus the ASUS ChargingRate registry value, 40-100%). This commit also replaced three files with placeholder text and does not build.
- c275a32 (Dec 2): UI for the Display tab, mid fan, keyboard brightness, USB-C and CPU cap options, fan RPM on the Dashboard, dark palette.
- 30982b0 and c5e75f3 (Dec 2): backend for refresh rate, mid fan, USB-C charger detection, keyboard brightness and saver CPU caps.
- dedff87 (Dec 1): custom title bar, low-charger fallback toggles, per-section Apply buttons.
- 4b32db9 (Dec 1): low-wattage charger detection and optional NVIDIA Eco mode in saver.
- da4f9b4 (Nov 30): re-apply settings at startup, after sleep and periodically.
- 0f3a414 (Nov 30): Apply limit now button and battery write test bypass.
- 518c266 (Nov 30): reset to defaults on the General tab.
- c11061e (Nov 30): Dashboard cards for temperatures and fan percentages, cleaner keyboard tab, Windows Energy saver follows saver mode.
- 16bed7b (Nov 30): keyboard lighting over HID, charge write retry throttle, GPU load hysteresis, async process runner, autostart.
- b288e3c (Nov 30): repaired MainWindow.xaml and keyboard lighting.
