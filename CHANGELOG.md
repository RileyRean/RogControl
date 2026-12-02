# Changelog

Versions before 10 were not numbered in git, so earlier history is grouped by the commits that exist (newest first). The assistant that wrote this code cannot compile or run it; nothing is marked tested unless you reported it.

## Version 10 (in progress)

### Phase 1b / 2 / 3 - UI extras, dark controls, VRR, undervolt option
- Dashboard: new CPU card with load, average clock, a per-core table (load, MHz, temperature when the CPU reports it), CPU and CCD temperatures, Windows energy saver state and VRR state. Ryzen CPUs usually do not report per-core temperatures.
- New Advanced tab: never limit the CPU in saver while a game is running, GPU sensor interval, verbose log, keep Windows variable refresh rate on, and the undervolt block.
- New Diagnostics tab: run the diagnostics report, copy report or full log, open the log folder, and a live list of warnings and errors.
- VRR option: reads and sets the VRROptimizeEnable flag inside the DirectXUserGlobalSettings registry value and keeps the other flags. Off by default. Only the Windows toggle is managed.
- Undervolt option: runs a tool you choose with {offset} and {hex} placeholders. Needs a risk checkbox, limits default to -40..0 and can be edited, off by default, dry run only logs. There is no built-in SMU writer and the flag and value format of your tool are not verified.
- Dark controls in App.xaml: dark ComboBox and dropdown items, filled checkbox with a white tick (long labels wrap), thin rounded scrollbars, buttons with a 6 px radius and a disabled look. Accent colour is the app blue (#3A5FCD), set once in the DkAccent brush.
- MainWindow.xaml and MainWindow.xaml.cs were not changed; the new pieces are added at startup by UiExtras.

### Phase 1a - stability and diagnostics
- Saver CPU limit (max processor state and efficiency preference) is now OFF by default. Existing installs are switched off once by a settings upgrade.
- New option, on by default: never limit the CPU in saver while a game is running (boost mode and CPU limits follow the performance values). Applied when a game starts or stops while in saver.
- nvidia-smi is polled on its own interval (default 6 s) instead of on every poll.
- Power settings are applied off the UI thread.
- After each apply, the app reads boost mode, max CPU state, energy preference and the energy saver threshold back from Windows and warns when they differ from what was requested.
- Log: debug level (Verbose log setting), repeated identical lines collapsed, file rotation at 5 MB, unhandled and unobserved exceptions logged, nvidia-smi and CPU sensor failures logged once.
- Diagnostics report (tray menu or Diagnostics tab): active power plan, CPU limits for plugged in and battery, Windows energy saver state, ASUS / Armoury Crate / G-Helper / Nahimic programs and services, and a list of findings.

### Not done yet
- Pause/Resume automation, extending the fan self-test to the mid fan, untracking bin/ and obj/, built-in Curve Optimizer writes, per-core undervolt offsets.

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
