# AI_ReadMe - navigation map for the AI assistant

Purpose: let an AI assistant find things fast without re-reading the whole repo. Keep this file updated whenever files move or behaviour changes. Last updated: 2026-11-29 (after the self-test commit eb51760 and the repo rename).

## Naming rule
The project and the GitHub repo are named RogControl. That is the only project name to use in files, docs, comments and commit messages. An earlier working name was retired at the user's request and must not be reintroduced anywhere in the repo. (The AI tools cannot rename repos; the user did the rename on GitHub.)

## What the app is
RogControl: WPF tray app (.NET 8, C# 12, WinExe, requires admin) for the ASUS ROG Strix G16 G614PW (Ryzen 9 8940HX, RTX 5080). It does three things: automatic power state (saver / performance), battery charge limit + health, and linked fan control (max of CPU/GPU temp). Everything has a dry-run switch (ON by default). Repo: RileyRean/RogControl (private).

## File map
| Path | What it does | Touch it when |
|---|---|---|
| RogControl.csproj | net8.0-windows, WPF + WinForms, ImplicitUsings DISABLED, Nullable disabled, packages System.Management and LibreHardwareMonitorLib | packages / target changes |
| app.manifest | requireAdministrator | rarely |
| App.xaml | dark styles for TextBlock, CheckBox, RadioButton, TextBox, Button, TabItem | theme changes |
| App.xaml.cs | startup: single-instance mutex, PawnIoCheck.Confirm(), creates MainWindow, adds the Self-test tab from code (AddSelfTestTab), creates tray, OnExit shuts the Engine down | startup flow |
| MainWindow.xaml / .cs | main window: tabs Dashboard, Power and games, Battery, Fans, General, Log (+ Self-test inserted from App.xaml.cs). The .cs holds LoadToUi / BtnSave_Click (settings <-> UI) and Refresh() (dashboard text). BIG file: prefer small edits | new setting fields, dashboard text |
| SelfTestView.xaml / .cs | UserControl for the Self-test tab (buttons, results list, lock status) | self-test UI |
| Models/AppSettings.cs | all settings with defaults + FanPoint class | adding a setting (then also edit LoadToUi and BtnSave_Click) |
| Services/Engine.cs | owns every service; TickAsync() is the main loop body | wiring services together, gating |
| Services/PowerManager.cs | Decide() (hysteresis state machine) and Apply() (powercfg boost mode + overlay) | power logic |
| Services/GameDetector.cs | Steam libraries from libraryfolders.vdf, installed games from appmanifest, running game = process whose exe path is under a watched folder | game detection |
| Services/ChargeManager.cs | plugged-in timer, target limit, lock check via SelfTestGate, writes through AsusAcpi | charge limit logic |
| Services/FanLinkService.cs | max(CPU,GPU) temp, per-fan curve interpolation, ramp up/down, sudden-load jump, failsafe firmware curve, restore | fan logic |
| Services/AsusAcpi.cs | P/Invoke to \\.\ATKACPI (DeviceGet / DeviceSet) and device ID constants | low-level ASUS calls |
| Services/SensorService.cs | LibreHardwareMonitor CPU temp; nvidia-smi GPU load + temp | sensors |
| Services/BatteryService.cs | battery data from WMI root\WMI classes + System Information power status | battery info |
| Services/SelfTest.cs | TestResult, SelfTestGate (persisted lock state in %APPDATA%\RogControl\selftest.json), SelfTest (read-only checks, battery write test, fan test) | adding checks |
| Services/PawnIoCheck.cs | startup check for the PawnIO driver (service key or Program Files folder; unverified detection) | PawnIO handling |
| Services/StartupService.cs | Start-with-Windows via schtasks | autostart |
| Services/TrayService.cs | NotifyIcon and menu | tray |
| Services/ConfigService.cs, Log.cs, Proc.cs | settings.json load/save, log (file + event), process runner with timeout | utilities |

Runtime files: %APPDATA%\RogControl\settings.json, log.txt, selftest.json.

## Data flow (one tick, every PollSeconds)
Engine.TickAsync: read GPU (nvidia-smi) -> CPU temp (LHM) -> battery (WMI) -> running game -> PowerManager.Decide/Apply -> ChargeManager.Tick -> FanLinkService.Tick. MainWindow.Refresh() then paints the Engine's public fields. Status strings for the UI come from ChargeStatus, FanStatus, PowerReason.

## Gating rules (important)
- Charge limit below 100% is locked until the battery write test passed (SelfTestGate.ChargeOk). Raising to 100% is always allowed.
- Fan writes are locked until the fan test passed (SelfTestGate.FanOk); locked = Engine passes dry=true to FanLinkService. Linked fans pause while the fan test runs.
- Dry run overrides everything: nothing is written, [DRYRUN] lines are logged.

## Conventions and gotchas
- ImplicitUsings is disabled: every file needs its own usings.
- Do NOT put `using System.Windows.Forms;` in a file that also uses WPF types (Application, MessageBox, Clipboard clash). WinForms is only used fully qualified (BatteryService, TrayService alias).
- System.Management version must match what LibreHardwareMonitorLib requires (NuGet downgrade warning is treated as an error).
- Never name a property `Path` in a class that uses System.IO.Path.
- Numbers typed in the UI are parsed with invariant culture and ',' replaced by '.' (the user is on a Czech locale).
- Adding a setting = AppSettings.cs + LoadToUi + BtnSave_Click (+ XAML field).
- Large files are re-sent whole with push_files; keep them small where possible and prefer new files.

## Unverified (flag these when relevant)
ASUS device IDs and result codes: battery limit 0x00120057, performance mode 0x00120075, CPU fan curve 0x00110024, GPU fan curve 0x00110025, IOCTL 0x0022240C, success == 1. These come from memory of G-Helper's open-source code, not tested on the user's unit. Also unverified: powercfg overlay names (OVERLAY_SCHEME_MIN / _HIGH), PawnIO detection, whether the firmware obeys flat failsafe curves.

## Known open items (not yet applied)
1. Start-with-Windows task is created with schtasks defaults, so it will not start on battery (fix: Register-ScheduledTask with -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries).
2. Switching dry run off does not re-apply the power state (PowerManager.Current stays set; fix: reset it to PState.Unknown in ChkDry_Click and SettingsChanged).
3. Closing to tray cancels every close, so Windows logoff/shutdown can be blocked (fix: set MainWindow.Exiting = true on SessionEnding).
4. The plugged-in timer restarts with the app (fix: if the app starts on AC with battery >= the limit, treat it as plugged long enough).
5. CPU boost stays disabled if the app exits or crashes in saver mode (fix: restore PerformanceBoostMode in Engine.Shutdown).
6. Ramp settings (FanRampUpSeconds, FanRampDownSeconds, FanSuddenRiseC) exist in AppSettings but have no UI fields yet.
7. White title bar: dark title bar via DwmSetWindowAttribute in MainWindow.OnSourceInitialized not applied.
8. bin/ and obj/ are committed (may contain the flagged WinRing0 driver); needs .gitignore and `git rm -r --cached bin obj`.
9. Planned: crash flag file, watchdog, stale-sensor check, per-component temperature ceilings, fan RPM check.

## Working notes about the user and workflow
- User: Sebastian, M365 admin, direct and informal, wants concise answers and step-by-step edit instructions with exact locations. Not a C# developer: explain where code goes.
- The assistant cannot compile or run code; say so, and ask for the Visual Studio Error List when something fails.
- Repo writes (create_or_update_file / push_files) need a confirm_action first with identical arguments; one confirmation covers one write.
- The assistant cannot read generated images as files, cannot rename or delete repos.
- Safety first: new hardware-writing features go behind dry run and a self-test gate.
- Naming: the project is RogControl only; never reintroduce the retired working name in files, comments or commit messages.
