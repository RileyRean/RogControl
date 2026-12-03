# Changelog

Versions before 10 were not numbered in git, so earlier history is grouped by the commits that exist (newest first). The assistant that wrote this code cannot compile or run it; nothing is marked tested unless you reported it.

## Version 10 (in progress)

### Code review fixes
- Root cause of 'boost and buttons do nothing' found in review: turning DRY RUN off did not re-apply power. The power state stayed on what the dry run had 'applied', so nothing real was written until the 10-minute re-check (old TODO F2 from 2026-11-29, never fixed). The engine now re-applies power, display and VRR whenever dry run changes.
- New BoostGuard: saves the Windows CPU boost values found at start (active plan and every power mode) in boost-original.json and puts them back at exit, so boost cannot stay disabled after the app closes (old TODO S5). If Windows already had boost disabled at start, a warning is logged and Enabled (1) is stored instead. Tray item 'Reset CPU boost to Enabled' fixes it immediately.
- Performance: the battery WMI values (5 queries) are now read every 5 minutes instead of every tick; the display mode list (about 2000 API calls) is rebuilt only when the resolution changes or after 2 minutes; the game process scan runs at most every 6 seconds. These were periodic CPU spikes every few seconds and likely contributed to the stutter.
- Windows logoff and shutdown are no longer blocked by the hide-to-tray close (SessionEnding sets the exit flag, old TODO F3).
- Tick failures now log the full exception text.
- Tray menu: modes renamed Silent / Balanced / Turbo, Balanced added.
- New keyboard colour picker in the Keyboard lighting tab: hue/saturation wheel, brightness slider, 16 presets, recent colours, hex box kept in sync, live sending while dragging (not in dry run, only when lighting controls are ticked).

### Power rework - boost fix, profiles, new Power tab, undervolt protections
- CPU boost and the optional CPU limits are also written into the active Windows power-mode overlay (OVERLAY_SCHEME_*), not only into the active plan. Readback of both is logged and warns when a value did not stick. 'Check boost in Windows' button shows plan and overlay values.
- Silent no longer writes a boost value unless you choose one (default: don't change). Settings upgraded once (version 11).
- Profiles in the G-Helper style: Silent, Balanced and Turbo, each with boost value, Windows power mode and an optional ASUS firmware performance mode (endpoint 0x00120075, off by default, experimental).
- Turbo uses the Best performance power mode (OVERLAY_SCHEME_MAX). CPU load trigger (default 35%, smoothed) so CPU-heavy games switch to Turbo.
- New Power tab built in code: Auto / Silent / Balanced / Turbo buttons, live status, sections with Apply and Reset, Apply all and Revert.
- Undervolt protections: only zero or negative offsets are ever stored or sent; the arguments must contain {offset} or {hex}; the offset is checked again right before the tool runs.

### Phase 1b / 2 / 3 - UI extras, dark controls, VRR, undervolt option
- Dashboard CPU card (load, clocks, per-core table, temperatures, energy saver and VRR state), Advanced tab, Diagnostics tab, VRR option, undervolt option that runs a tool you choose, dark controls in App.xaml.

### Phase 1a - stability and diagnostics
- Saver CPU limit off by default, game guard, nvidia-smi on its own interval, readbacks after each apply, richer log (debug level, repeat collapsing, rotation, unhandled exceptions), diagnostics report.

### Known leftovers (not changed yet)
- The old Power tab is still defined in MainWindow.xaml and its load/save code in MainWindow.xaml.cs, but it is replaced at startup and not shown.
- bin/ and obj/ are still tracked in git although .gitignore lists them (run git rm -r --cached bin obj once).
- AI_ReadMe.md (old, 2026-11-29) clashes with AI_README.md on Windows because the names differ only by case.
- ChargerService keeps its 'battery drains while plugged in' latch while a game runs, so it can flag a weak charger right after the game ends.
- DiagnosticsService and PowerManager each contain their own powercfg query parser.
- SensorService.ReadCpuTemp() is no longer used.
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
