# Changelog

Versions before 10 were not numbered in git, so earlier history is grouped by the commits that exist (newest first). The assistant that wrote this code cannot compile or run it; nothing is marked tested unless you reported it.

## Version 10 (in progress)

### Power rework - boost fix, profiles, new Power tab, undervolt protections
- Boost fix: CPU boost and the optional CPU limits are now also written into the active Windows power-mode overlay (OVERLAY_SCHEME_*), not only into the active plan. Windows power modes are overlays on the Balanced plan and carry their own processor settings, so a plan-only write could be overridden. Readback of both is logged and warns when a value did not stick.
- Silent no longer writes a boost value unless you choose one (default: don't change), so it cannot switch boost off by itself. Settings are upgraded once (version 11).
- Profiles in the G-Helper style: Silent, Balanced and Turbo, each with its own boost value (don't change, 0-4), Windows power mode (Best power efficiency, Balanced, Higher performance, Best performance) and an optional ASUS firmware performance mode (endpoint 0x00120075, off by default, experimental).
- Turbo now uses the Best performance power mode (OVERLAY_SCHEME_MAX) instead of OVERLAY_SCHEME_HIGH. Existing settings are migrated.
- CPU load trigger: sustained CPU load above a threshold (default 35%, smoothed, with hysteresis) counts as performance needed, so CPU-heavy games that barely use the GPU switch to Turbo. The game guard now uses the full Turbo settings while a game runs in Silent.
- New Power tab, built in code: mode buttons Auto / Silent / Balanced / Turbo with the running profile outlined, live status, 'Re-apply power now' and 'Check boost in Windows' buttons, and sections Profiles, Automatic switching, Windows CPU limits and Eco, and Games, each with Apply and Reset, plus Apply all and Revert in a fixed bar. The old Power tab controls are kept in sync so Save all cannot restore old values.
- Undervolt protections: only zero or negative offsets are ever stored or sent. The saved offset is clamped to 0 or below, the upper limit is fixed at 0 and its input row is removed, the arguments must contain {offset} or {hex} (fixed numbers are refused), and the offset is checked again right before the tool runs.

### Phase 1b / 2 / 3 - UI extras, dark controls, VRR, undervolt option
- Dashboard: new CPU card with load, average clock, a per-core table (load, MHz, temperature when the CPU reports it), CPU and CCD temperatures, Windows energy saver state and VRR state. Ryzen CPUs usually do not report per-core temperatures.
- New Advanced tab: never limit the CPU in saver while a game is running, GPU sensor interval, verbose log, keep Windows variable refresh rate on, and the undervolt block.
- New Diagnostics tab: run the diagnostics report, copy report or full log, open the log folder, and a live list of warnings and errors.
- VRR option: reads and sets the VRROptimizeEnable flag inside the DirectXUserGlobalSettings registry value and keeps the other flags. Off by default. Only the Windows toggle is managed.
- Undervolt option: runs a tool you choose with {offset} and {hex} placeholders. Off by default, dry run only logs. There is no built-in SMU writer and the flag and value format of your tool are not verified.
- Dark controls in App.xaml: dark ComboBox and dropdown items, filled checkbox with a white tick (long labels wrap), thin rounded scrollbars, buttons with a 6 px radius and a disabled look.

### Phase 1a - stability and diagnostics
- Saver CPU limit (max processor state and efficiency preference) is now OFF by default. Existing installs are switched off once by a settings upgrade.
- nvidia-smi is polled on its own interval (default 6 s) instead of on every poll. Power settings are applied off the UI thread.
- After each apply, the app reads values back from Windows and warns when they differ from what was requested.
- Log: debug level, repeated identical lines collapsed, file rotation at 5 MB, unhandled and unobserved exceptions logged.
- Diagnostics report (tray menu or Diagnostics tab).

### Not done yet
- Keyboard colour helper (wheel, presets, heatmap), README and AI_README updates for the power rework, Pause/Resume automation, extending the fan self-test to the mid fan, untracking bin/ and obj/, built-in Curve Optimizer writes.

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
