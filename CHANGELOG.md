# Changelog

Versions before 10 were not numbered in git, so earlier history is grouped by the commits that exist (newest first). The assistant that wrote this code cannot compile or run it; nothing is marked tested unless you reported it.

## Version 10 (in progress)

### Phase 1a - stability and diagnostics
- Saver CPU limit (max processor state and efficiency preference) is now OFF by default. Existing installs are switched off once by a settings upgrade.
- New option, on by default: never limit the CPU in saver while a game is running (boost mode and CPU limits follow the performance values). Applied when a game starts or stops while in saver.
- nvidia-smi is polled on its own interval (default 6 s) instead of on every poll.
- Power settings are applied off the UI thread.
- After each apply, the app reads boost mode, max CPU state, energy preference and the energy saver threshold back from Windows and warns when they differ from what was requested.
- Log: debug level (Verbose log setting), repeated identical lines collapsed, file rotation at 5 MB, unhandled and unobserved exceptions logged, nvidia-smi and CPU sensor failures logged once.
- Diagnostics report (tray menu, written to the Log): active power plan, CPU limits for plugged in and battery, Windows energy saver state, ASUS / Armoury Crate / G-Helper / Nahimic programs and services, and a list of findings.
- Per-core load, MHz and temperature readings are collected by the sensor service (shown on the Dashboard in Phase 1b).

### Planned
- Phase 1b: Dashboard cards for CPU load, clocks, per-core table and temperatures, energy saver card, Diagnostics tab, log filter and copy buttons.
- Phase 2: VRR option, dark dropdowns, checkboxes, scrollbars and rounded buttons.
- Phase 3: CPU undervolt (Curve Optimizer) option, off by default.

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
