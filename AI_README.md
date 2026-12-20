# AI_README - RogControl

Notes for AI assistants working on this repo. Read before changing anything. This is the only AI notes file; a differently cased duplicate must never exist (it breaks Windows clones).

## What this is
WPF / .NET 10 tray app (RogControl.App.exe) with a .NET Framework 4.8 starter (RogControl.exe) for one laptop, the ASUS ROG Strix G16 G614PW (AMD Ryzen 9 9955HX, Fire Range, Zen 5). The app is AMD-only: do not add Intel code paths; CPU features check RyzenSmu.IsAmd() and show a note instead. The owner builds and tests locally. Assistants cannot compile or run it.

## Rules
1. Never push placeholder text. Every push must contain the complete real file, and the user must have seen exactly that content first.
2. Do not claim a build or test passed unless the user reported it or the Actions run is verified.
3. Dry run stays ON by default. Anything that writes to firmware, registry, HID (keyboard lighting included, also the 'Apply lighting' button), powercfg, display, downloads or installs an update, or runs an external tool, only logs while dry run is on. Changing dry run re-applies state (Engine does this). One exception: undoing RogControl's own earlier write is allowed in dry run and is logged (handing fans back to the firmware, also while the fan self-test lock is on; resetting a gamma ramp RogControl applied; CoreTuner.ResetAfterAbort setting every core to 0 after an interrupted test step; Reset to defaults sending Curve Optimizer 0 when RogControl sent offsets this session or TuningGuard.CurveActive), so dry run never freezes the laptop in RogControl's state. A second, older exception: the Self-test's battery and fan write tests write to the firmware in dry run, after a confirmation dialog. Do not add more without the owner's agreement.
4. Do not commit bin/ or obj/ (they are in .gitignore).
5. Do not change firmware device IDs or packet formats without a source. G-Helper is the reference.
6. Never cap or throttle the CPU while a game runs (NoCapInGame). Silent never writes a boost value unless the user chose one.
7. Undervolt and SMU limits: only zero or negative Curve Optimizer offsets, never below -50, or -100 with the owner's opt-in UvExtendedRange (confirmation dialog; never taken from a profile). AppSettings clamps to -100, UndervoltService and the UI to AppSettings.UvFloor, and RyzenSmu.SetCurveAll/SetCurveCore refuse (SmuResult.Refused) any value above 0 or below -100 and check the encoded field once more, as the last guard before the hardware. SetCurveCore also refuses (SmuResult.Refused) unless CpuTopology.LayoutKnown (Windows reported cores and L3 groups consistently) and the core fits that layout, so a per-core value never reaches the wrong core; the first refusal is logged as a warning. Never weaken these checks: the owner's rule is that no positive voltage offset is ever applied to the CPU or any other component. SMU writes go through Services/RyzenSmu.cs only; its mailbox addresses and command ids come from G-Helper (app/Pawn/RyzenSmu.cs) and Universal x86 Tuning Utility (RyzenAdj/SMU command tables). Do not add a command or CPU family without such a source. Every SMU write respects dry run, holds the Global\Access_PCI mutex and tells TuningGuard before it is sent (CurveSending/CurveSent, LimitsSending), which arms the crash marker.
8. Docs are README.md (humans), this file (agents) and CHANGES.md (change notes per version, newest first; the GitHub release text can be copied from it). Update all three whenever behaviour changes. The project is GPL-3.0-or-later (LICENSE); never copy code from a source whose license is not compatible with it (CoreCycler is CC BY-NC-SA 4.0: use its methods, not its files). CREDITS.md lists every project the code takes ids, formats, methods or files from, with its license: add a row when you use a new source, and name the source in a code comment as well. Keep the mermaid diagrams below true to the code.
9. Avoid editing MainWindow.xaml / .xaml.cs (large). Add views in Views/ and install them from App.xaml.cs, as a TabItem before Shell.Install runs. Views/ShellLayout.cs (Shell.Install, last at startup) turns every TabItem into a section of one scrolling page with a left menu and the title-bar search, so never test IsVisible to find out whether a view is being looked at (every section is visible): use Shell.OnScreen(this) in timers and Shell.WhenShown(this, reload) instead of IsVisibleChanged. Do not put a vertical ScrollViewer or a fill-the-height layout in a view: Shell removes vertical ScrollViewers from the sections and gives read-only or multi-line text boxes without a Height a fixed height (320, the Log 460).
10. Re-read your own code for compile errors before showing it. Each write needs its own confirmation, and parallel commits to main collide (not a fast-forward), so write one at a time.
11. Start-up safety: automatic undervolt and power-limit writes wait UvStartDelayMinutes after start (counted as min(Windows uptime, app runtime) because Fast Startup keeps the tick counter running) and are skipped while TuningGuard suspects a crash. Keep both checks on every new automatic tuning write.
12. Cards: build them from the Ui kit (Views/UiKit.cs), in this order: Ui.Title (actions on the right), one short Ui.Note, the main controls, Ui.Advanced fold-outs (closed by default) for rarely changed settings, the Ui.Status line last. Safety warnings (dry run, restart, data loss, crash risk) stay outside fold-outs (GeneralExtras.Warning). A card that is a Border subclass copies the look with UiExtras.CardStyle plus Padding 14,10,14,12, or GeneralExtras.Style. A setting lives on one tab only; elsewhere add a note that points to it. A clickable Border or panel (not a Button) must go through Ui.Clickable (focusable, Tab stop, Enter/Space, screen-reader name, FocusRing), never a bare MouseLeftButtonUp handler. PowerView cards are the exception to the plain layout: Apply and Revert in the title (PowerView.Card) and their own status line.

## File map
- App.xaml: dark styles, DkAccent brush, DkControlBorder (#707070, borders of text boxes, password boxes, combo boxes and checkboxes, for contrast), FocusRing (2 px light rectangle, keyboard focus only; set as FocusVisualStyle on Button, CheckBox, RadioButton, ComboBox, PasswordBox, NavItem and the Expander header), Button style that honours Padding (default 14,7), PasswordBox style (update token), ComboBox at 50 % opacity when disabled, checkbox template (tick path centred in the 16 px inner box), Expander style for Ui.Advanced (flat header that is a Tab stop and takes the Expander's AutomationProperties.Name, chevron turns 90 degrees when open, body indented 18 px). App.xaml.cs: single-instance mutex, PawnIoCheck.Confirm, MainWindow with the window icon, UpdateService, Self-test tab, then installs UiExtras, DashboardExtras, UiPatches, KeyboardColorHelper, FnKeysCard, GeneralExtras, FanExtras, DisplayExtras, DisplayColorExtras, LimitsExtras and CpuTestExtras, then starts UpdateService, PrerequisiteService and CoreTuner.Init, hooks SessionEnding (shut down or restart: TuningGuard.WindowsShutdown and CoreTuner.SessionEnding; log off: CoreTuner.Stop and TuningGuard.AppExit, because Windows keeps running with the values sent, so an interrupted step is set back to 0 at the next start) and creates the TrayService. OnExit: updater, PrerequisiteService.Stop, CoreTuner.Shutdown, Recorder.Shutdown, tray, Engine.Shutdown (which calls TuningGuard.AppExit).
- Section order at runtime (one page; the left menu shows group headings Overview, Performance, Hardware, App, Help): Dashboard, Statistics | Power, Power limits, CPU and undervolt, Graphics | Display, Battery, Fans, Keyboard lighting | General, Updates | Self-test and diagnostics, Log, Reset. Views/SectionPlan.cs (SectionPlan.Apply, after every installer and before Shell.Install) owns this: Order and GroupStart, renames CPU to 'CPU and undervolt' and puts CurveOptimizerCard and StartupSafetyCard into it (before the Curve Optimizer test; Core tests last), builds Graphics (GpuModeCard, EcoCard, GpuSensorCard), Updates (UpdateCard, PrerequisitesCard) and Reset (ResetCard, ResetAllCard), adds LoggingCard (verbose log) to General and ModeBar (Auto/Silent/Balanced/Turbo) under the Dashboard profile bar, then reorders the TabItems (sections not in the plan go before Help, with a warning). There is no Advanced section any more; the Dashboard's old XAML mode radios are hidden (MainWindow.SetMode still updates them); the keyboard re-apply option is in Keyboard lighting (LoadKb/SaveKb). New cards go into the section where the task belongs (add it to SectionPlan), never into a catch-all. Views/ShellLayout.cs: Shell (Install: moves each TabItem's content into a section with a heading, flattens nested ScrollViewers, removes the TabControl; left menu of NavItem RadioButtons (App.xaml) that jump to a section and follow the scroll; the page takes the mouse wheel unless a text box under the mouse can still scroll; search box in the title bar (Ctrl+F, 150 ms delay) that searches the TextBlocks, buttons, checkboxes and Expander headers of all sections, ranks titles and controls before notes, opens the Expanders around a result, scrolls to it and marks it with an adorner; window at least 900 px wide). Before Shell.Install, App.FindTabs finds the TabControl; after it there is none. The XAML parts of the Dashboard, Display, Battery, Fans, Keyboard and General sections keep their own layout; the cards added to them use the Ui kit.
- Assets/RogControl.ico (9 sizes, 16 to 256 px) is the only logo the code uses: ApplicationIcon of RogControl.csproj and Launcher/RogControl.Launcher.csproj (exe icons in Explorer and the taskbar), a WPF Resource for the window icon (App.xaml.cs) and the tray icon (TrayService.AppIcon, small icon size, SystemIcons.Application if loading fails). The starter's window takes its exe icon (Icon.ExtractAssociatedIcon). Assets/logo-256.png is for the README only.
- Services/GpuWakeGuard.cs (NVIDIA wake fallback, Graphics section's GPU mode card; settings GpuWakeGuard default on, GpuWakeGuardRestart default off): only in Ultimate (MUX 0). After Engine.Resumed it watches for 90 s: healthy = NVML answers (5 s timeout per probe) and the primary display adapter (EnumDisplayDevices) is NVIDIA; not healthy after 60 s, or Microsoft Basic Display on the main screen after 20 s, sets MUX 1 (Standard) for the next start and optionally restarts Windows (shutdown /r /t 15). 10 s after start it checks the System log once per Windows start (gpu-wake.json keeps the boot time): Kernel-Power 41 or EventLog 6008 around this start, a wake (Power-Troubleshooter 1, Kernel-Power 107/507) before it, and nvlddmkm errors, Display 4101 or a display bugcheck (0x116, 0x117, 0x119, 0x10E, 0x141) → MUX 1 for the next start. Dry run only logs. TrayService.Notify shows a balloon.
- Security model (the app and the starter run as administrator; the autostart task runs at logon without a prompt): everything the app trusts lives in %ProgramData%\RogControl (Services/SecureFolder.cs: Administrators+SYSTEM only; Users may list the folder itself (not inherited), read recordings\ (ReadableFolder) and log.txt (ReadableFile), never write; owner and link check at every start, a bad folder is renamed .untrusted-<time>; one-time Migrate from %APPDATA%\RogControl copies only settings.json and profiles\*.json, each to a .migrating name, Sanitize sets ResetOnMigrate (DryRun=true; UvAck, UvExtendedRange, UvApplyOnStart, UvCrashGuard, ChargeBypassTest, StartWithWindows, UpdateMode, UpdateAutoInstall, UpdateRepo, UpdateToken, PrereqAutoUpdate, YCruncherExe, CpuTuneLoad, AsusBatteryLimitDeviceId to their defaults, each reset logged; a file that is not a JSON object is dropped) and only then renames it). Never read settings, profiles or files that steer hardware or programs from a user-writable place. Start programs only through Proc.Run / Proc.SystemExe (System32 path, never a bare name); winget only through PrerequisiteService.WingetPath (App Installer package folder from HKLM; the starter never uses the PATH or %LOCALAPPDATA% winget while elevated or with --unattended, which in practice is always, because its manifest is requireAdministrator; it takes Program Files from the 64-bit shell folder or HKLM ProgramFilesDir, never %ProgramW6432%, quotes arguments by the CommandLineToArgvW rules, and still installs prerequisites when the data folder is not trusted); links through OpenLink (explorer.exe, un-elevated browser). Profiles never set paths, device ids or the start-up safety (ProfileStore.Kept: also UvCrashGuard, UvStartDelayMinutes, SteamPath, ExtraGameFolders). Values sent to hardware are range-checked at the point of sending (RyzenSmu curve and limit caps, fan clamps and 100% failsafe from 90 C, charge limit only to 0x00120057). SMU commands are refused without the Global\Access_PCI lock. y-cruncher starts only from the data folder or Program Files; a release tag must match [A-Za-z0-9._-], at most 64 characters and not dots only (else the pinned release is used), and unpacked paths are asserted inside the y-cruncher folder. The starter locks its program folder when it holds only RogControl, else warns. StartupHookSupport is off; the starter clears DOTNET_/CORECLR_/COR_/COMPlus_ variables for its children. Updates: repository name validated, https-only redirects, token sent only to https api.github.com and github.com, pre-release tags (-label) and releases marked prerelease never offered, program folder refused when a non-admin can change or rename it or a parent, when its path has a link (PathProblem, copied from the starter) or contains %, " or !, staging in <data>\update; the script runs cmd /d /v:off and re-checks %DST% for a link before every robocopy and before starting the starter (on a link it stops, starts nothing and writes %DST%.update-failed.txt). release.yml pins every action to a commit SHA. Single-instance mutex Local\RogControl_SingleInstance_<user SID>.
- Temperatures: Services/SensorService.cs TempSanity (1..125 °C, else NaN; applied to NVML, nvidia-smi and LibreHardwareMonitor CPU readings) and TempFilter (Engine keeps one for CPU and one for GPU: impossible values become NaN, a jump over 25 °C is held back for up to two polls; after a gap of max(15 s, 3 x PollSeconds) since the last reading the last value is forgotten, and a held reading counts as a reading). After an NVML failure SensorService calls nvmlShutdown and waits 30 s (NvmlRetrySeconds) before it tries NVML again, without nvidia-smi meanwhile: the GPU reads as missing and the fans go to the firmware. GpuWakeGuard runs only one NVML probe at a time. Every rejection is logged through RejectLog (TempSanity.Check at the sources: GPU (NVML), GPU (nvidia-smi), each CPU sensor; TempFilter for spikes): one line each, after 20 per source in 10 minutes a summary line. FanLinkService checks TempSanity again at the point of use; NaN hands the fans to the firmware. Never feed a raw sensor value to fans, Auto or statistics.
- Views/Backdrop.cs: the window background (Shell.Install puts it behind the root grid; the title bar and left menu are translucent): halftone dots on a 5 DIP grid, value-noise clouds (seeded, so always the same pattern), greys with a slight red tint in places, darker towards the lower corners; drawn per device pixel into a WriteableBitmap on a pool thread 150 ms after a size or DPI change. Cards stay opaque for readability.
- Views/UiKit.cs: Ui (colours Text, Muted, Good, Warn, Bad, Accent; Card, Title, Section, Note, Status, Check, Number, Row, Buttons, Advanced, Stack). See rule 12.
- MainWindow.xaml / .xaml.cs: main tabs. The Power section is an empty TabItem that UiPatches fills with Views/PowerView.cs; the old XAML power controls and their load/save code are gone. 'Save all' reads only the XAML tabs (Display, Battery, Fans, Keyboard, General); its tooltip lists them and it shows 'Saved ✓' and the status lines. MainWindow.Patches.cs: ReloadXamlControls (call it after code changes settings shown in those XAML tabs, so Save all never writes stale values back) and ReloadAllSettings.
- Views/ExtraViews.cs: UiExtras (Install, Br brush cache, CardStyle), DashboardLayout (regroups the cards into sections, hides the old Fans text line, power row with CPU and GPU watts), FanStateCard, DiagnosticsView (one card: Run diagnostics and Copy report, 'More log tools' fold-out; report and live warnings below), (AdvancedView was removed: GPU poll is GpuSensorCard in Graphics, verbose log is LoggingCard in General, CurveOptimizerCard is in CPU and undervolt.)
- Views/DashboardExtras.cs: ProfileBar inserted at the top, LiveCard (value plus optional sub-line), CoresView (two cards: core tiles, and thread tiles grouped per core or in Windows CPU order (DashThreadsByCore); CCD colour stripes and hover highlighting from CpuTopology).
- Views/PrerequisitesView.cs: PrerequisitesCard (Updates section: versions, pending updates, daily check switch, 'Look for updates now', 'Install updates now' restarts through the starter with --prereqs-now --wait-pid=). Services/PrerequisiteService.cs: the app's daily winget check (list --upgrade-available only, never installs) writes pending=<ids> to prerequisites.txt; its Ids must match the starter's list.
- Views/ProfilesView.cs: ProfileData, ProfileStore (%ProgramData%\RogControl\profiles\*.json: settings, power limits, display colour; Kept lists the properties a profile never changes), ProfileCard (top of General), ProfileBar (Dashboard). TrayService has a Profile submenu. ProfileStore.ChangedAreas compares the current settings, power limits and display colour with the active profile's file (cached by write time, normalised like Load) and returns the changed areas; the CPU tab's test choices, DashThreadsByCore, YCruncherExe and the Kept values are not compared. ProfileWatch re-checks every 2 s while the card or bar is visible; both show 'changed since saved' and a 'Save changes' button (ProfileStore.SaveActive, with a confirmation), and the tray marks the active profile '(changed, not saved)'.
- Services/SettingsEvents.cs: Replaced is raised by MainWindow.ReloadAllSettings (MainWindow.Patches.cs) after a profile load or Reset to defaults; every card that copies settings into controls subscribes and reloads. New cards must subscribe too. PowerLimitStore.Data and DisplayColorService.Values are updated in place because rows and sliders keep references to them.
- Services/VisualEffects.cs: transparency (HKCU Personalize EnableTransparency) and animations (SPI client-area and minimize animation) off with energy saver; the user's values are kept in visual-effects-original.json until restored (also at the next start after a crash).
- Installations: GameDetector also matches Settings.InstallProcesses (InstallDetection, default on; DefaultInstall) and, per pid, compares CPU time (GetProcessTimes) and I/O bytes (GetProcessIoCounters) between scans; >= 5 % of one core or >= 2 MB/s marks the name working for 60 s (InstallRunning). Engine.ScanGames appends 'Installing: <names>' to Heavy, so installs get everything heavy work gets; Recorder.AutoRecord ignores a Busy that starts with 'Installing:'. Patterns everywhere (heavy, install): x* prefix, *x suffix, *x* contains.
- Heavy work: GameDetector also matches Settings.HeavyProcesses (trailing * = prefix) and sets HeavyRunning; Engine treats it like a game for Decide (Turbo), GameRunning (no cap, Eco off) and the charger fallback, but not for the display refresh rate. PowerManager.UpdateLoad smooths CPU/GPU load every tick; LoadBusy (EnergySaverOffOnLoad, CPU/GPU %) adds sustained load, with 10 points of hysteresis.
- Energy saver: the Engine tick runs PowerManager.Decide first (no writes), then EnergySaverTick, then Apply, because energy saver locks the Windows power mode and must be off before a switch to Turbo. Engine.Busy = game, heavy work, the Turbo profile (chosen or about to be) or sustained load. If Apply had to skip the power mode while energy saver was on (OverlayPending), it is applied again once energy saver is off. On when nothing busy has run for EnergySaverDelayMinutes (EnergySaverOnlyInSilent limits it to Silent): ESBATTTHRESHOLD 100/100 plus the WNF Quick Settings toggle; off (threshold 0/0) while a game runs. Edge-triggered so manual switching is respected.
- Services/CrashReport.cs: crash-*.txt files (AppDomain and UI exceptions; UI exceptions are handled so the app keeps running), and wevtutil queries for PC crashes (System 41/6008/1001) and RogControl crashes (Application 1000/1026). Shown in Diagnostics and the Self-test.
- Power limits (Views/LimitsExtras.cs): ACPI ranges from G-Helper AsusACPI.cs (general values, not its 'G614 = Intel HX' raise), B1 removed, B0 only without NVIDIA (no C0), row 98 max = nvidia-smi power.max_limit - base (0x00120099) - 25. SMU ranges capped at UXTU's Dragon/Fire Range 'Extreme' preset; SMU rows hidden and not sent while the firmware has A0, unless PlFile.ShowSmu. RyzenSmu.ReadPmLimits reads STAPM/fast/slow/Tctl from the PM table (G-Helper GetPowerLimits indexes: 0, 2, 4, Tctl 10 for 0x54/0x62 tables). Apply refuses sustained > slow > fast inversions. Per-core Curve Optimizer is sent 20-bit (UXTU BuildCoperArg).
- Statistics: Services/Recorder.cs (Engine.TickAsync calls Recorder.Add at the end of every poll: one Sample with mode, game or heavy work, CPU/GPU/fan-control temperature, CPU/GPU load, average and fastest core clock, CPU package and GPU power, the three fan speeds, battery and per-core clock, temperature and load; the last 60 minutes stay in memory; Start/Stop write every sample at once (AutoFlush) to %ProgramData%\RogControl\recordings\<date time>.csv; SaveRecent writes the memory; StatsAutoRecord starts a recording 20 s into a game or heavy work and stops it 1 min after; a manual Stop blocks auto-start until that busy period ends, unticking StatsAutoRecord stops an auto recording, a file name that exists gets -2, -3 (never overwritten), per-core columns come from CpuTopology; CSV: 'sep=,' line for Excel, then a header, invariant culture, empty cell = not measured; Load reads it with FileShare.ReadWrite, so the file being recorded can be opened; Shutdown on exit). Views/StatsView.cs (StatsExtras puts the Statistics section after CPU; one card with Start/Stop recording, Save the last 30 minutes, Show (live or a recording), range (StatsRangeMinutes, 0 = everything), playback row (Play/Pause, 1/5/20/60×, slider), auto record, a 'Recordings folder' fold-out; a Graphs card with five Chart controls (one unit each, never two y axes: temperatures, CPU clock, load, power, fan speed) with legends that show the value at the cursor; a card with every value and a per-core table at the cursor. Chart is a FrameworkElement drawn in OnRender (hover redraws limited to about 30 Hz): 2 px lines in the fixed categorical order #338CED, #E76624, #00A888, #D28E05 (checked for colour-blind separation on the #242424 card), lines break at gaps over 20 s, more samples than pixels keep each column's lowest and highest value, a shared cursor line with dots, pointer = cursor, click = seek in a recording). Stats* settings are not compared for profile changes.
- CPU tab: Views/CpuTestView.cs (CpuTestExtras installs it after Power limits; TextTable helper; cards Core statistics with a Preferred column and a Threads fold-out, Chip quality, Core tests, Curve Optimizer test per core with Start, Stop, Continue, Use these results, Clear, and 'Test these cores further' for cores that reached the floor; all choices are saved in AppSettings.Cpu*), Services/CpuStats.cs (per-core and per-thread stats fed by Engine.TickCore via CpuStats.Add; PreferredCores from GetSystemCpuSetInformation SchedulingClass, else Kernel-Processor-Power event 55), Services/CoreLoad.cs (BuiltinLoad: pinned thread, integer/FMA/cache phases plus idle, results checked against references made with CO 0; YCruncherLoad: CoreCycler-style StressTest config, process pinned, error = process ends or stops using the CPU), Services/YCruncherDownload.cs (button 'Download y-cruncher', refused in dry run: GitHub API releases/latest of Mysticial/y-cruncher, the y-cruncher*.zip asset and its 'digest' sha256; without API or digest the pinned v0.8.7.9547b URL and SHA-256; download to %ProgramData%\RogControl\y-cruncher, hash checked before unpacking, zip deleted; Pick chooses Binaries\24-ZN5 / 22-ZN4 (AVX-512) / 20-ZN3 / 19-ZN2 / 17-ZN1 by CPUID family; never runs anything), Services/CoreTuner.cs (single-core boost test, all-core test, Curve Optimizer tester; state in cpu-tests.json; RunningCore is saved before each step's value is sent, so a value that was running when the PC went down (step started before this boot) is marked failed at the next start and the test waits for Continue, which also clears TuningGuard; if only the app ended (also a log off), every core is set back to 0 at the next start (ResetAfterAbort, also in dry run, rule 3); SessionEnding (shut down or restart only) clears RunningCore so a Windows shut down is not a crash; a start is refused while TuningGuard.SuspectedCrash, except Continue of a session WaitingAfterCrash; a sleep gap over 30 s, 100 °C, an error, or dry run, UvAck or UvCrashGuard switched off stop the test; the PC is kept awake while a job runs). While CoreTuner.Active, UndervoltService.Send refuses other Curve Optimizer writes, the Engine skips the undervolt at start and treats the test as heavy work (Turbo, no energy saver). The tester only writes through UndervoltService.SendVector (never positive, never below UvFloor) and puts the user's values (or 0) back when it ends. Sources: CoreCycler (github.com/sp00n/corecycler) for the method and y-cruncher config, Hydra (1usmus) for the idea.
- Services/ChipQuality.cs: CPPC_CAP1 (MSR 0xC00102B0) per core through PawnIO's AMDFamily17 module (from the LibreHardwareMonitorLib resources; on its read allowlist in PawnIO.Modules), read on a thread pinned to the core (a core whose thread could not be pinned shows 'MSR not readable'); max clock = registry ~MHz x highest / nominal; rank by highest value. Fused SMU limits through RyzenSmu.ReadFused (UXTU AM5 get-pbo-fused-* 0xD9, 0xDA, 0xDB, 0xDC, 0xDE; read-only allowlist FusedQueries; Raphael family only), shown as raw values.
- Curve Optimizer tester details (Services/CoreTuner.cs): it restores UndervoltService.UserVector (what the user's settings last sent; 0 when there is none or UvAck is off), up to 4 tries 500 ms apart; marks cores that reached the floor (ReachedFloor, ExtendBelow); counts only WHEA 18/19; UseResults gives unfinished cores Stable + margin. Mode 'verify' tests the start values once. SendVector does not check dry run itself: CannotTune refuses dry run before every step, but RestoreUserValues still writes when dry run was switched on during a test.
- Services/PowerNative.cs: power API reads (works for hidden settings; falls back to powercfg /qh, then /query), Windows power mode in effect, energy saver state and the Quick Settings energy saver toggle (WNF state, from G-Helper).
- Views/CurveOptimizerView.cs: NegativeBox (typed negative-only box) and CurveOptimizerCard (Border subclass; Save, Save and apply now, Read from CPU in the title; the crash warning stays visible; all-core or per-core offsets, presets, 'Send 0 to all cores now' (writes 0 to the CPU, settings unchanged) and 'Fill every box with 0' (fills the per-core boxes only); fold-outs 'Lowest offset and extended range', which opens by itself while UvExtendedRange is on, and 'How it works').
- Views/LimitsExtras.cs: StartupSafetyCard (CPU and undervolt section, placed by SectionPlan: delay, crash guard; the crash alert and its clear button stay visible), PowerLimitStore, PowerLimitsView (Power limits tab: ASUS ACPI limits like G-Helper, SMU limits like UXTU; its own 30 s timer re-applies every 5 minutes when switched on, not in dry run, and only when TuningGuard.AutoAllowed; TuningGuard.LimitsSending runs before the first write, the snapshot of the values is taken on the UI thread, 'Apply now' waits for a running apply, slider saves are debounced 400 ms and a pending save is written at shutdown).
- Views/DisplayExtras.cs: BacklightCard (Mini-LED local dimming, both firmware variants, and panel overdrive), GpuModeCard (MUX / G-Sync), VrrCard. Views/DisplayColor.cs: gamma-ramp colour with typed values.
- Views/FanExtras.cs: Fan response card in the Fans tab ('Fine tuning' fold-out). Views/GeneralExtras.cs: installs ProfileCard (top of General) and defines ResetCard (Reset section) and UpdateCard (Updates section; repository, token and check interval in the 'Update settings' fold-out), both placed by SectionPlan; helpers Style (Ui.Card look for Border subclasses) and Warning (visible warning line). Views/KeyboardColorHelper.cs: colour picker. Views/FnKeysCard.cs: Function keys card (first in Keyboard lighting; Apply in the title; setting FnKeysMode unchanged/fkeys/system, default unchanged = never sent). Services/FnKeyService.cs: Fn lock from G-Helper (InputDispatcher.HardwareFnLock): ATKACPI 0x00100023 = 0 for plain F keys, 1 for functions without Fn (not inverted on Strix), plus input report 5A D0 4E 01/00 through KeyboardLightingService.SendInputReport; sent only when the firmware answers 0x00100023, never in dry run; Engine start and Engine.ReapplyAll (wake, dry run change, profile load, Apply buttons) call ApplyLater.
- Views/PowerView.cs: UiPatches (puts PowerView into the empty Power section) and PowerView. Cards: Mode (Auto, Silent, Balanced, Turbo, live state), Power profiles, Energy saver (own card; delay, 'only in Silent', heavy-work load thresholds and visual effects), Automatic switching (idle profile, battery, charger, games, load triggers, NoCapInGame; fold-outs for thresholds and charger detection), Windows CPU limits, Games and heavy work (fold-outs for extra folders, the heavy-work list and the Steam games found). Each card has Apply and Revert in its title and its own status line (PowerView.Card); the bar at the bottom has 'Apply all power settings' and 'Revert unsaved changes'. Minutes fields reject NaN and take 0..240; 'Rescan Steam games' scans the typed folder without saving it, reports the count and opens the list.
- Services/Engine.cs: poll tick, dry-run change detection, settings migration, BoostGuard. Each tick stage has its own try/catch (StageFailed logs a repeated fault once per 10 minutes per stage); Decide, EnergySaverTick and Apply stay in one stage; display, VRR, charge, fans and statistics always run; a failed sensor read gives NaN temperatures, so the fans go to the firmware. A tick requested while one runs (mode change, Apply) runs right after it; poll timer ticks are still skipped. PowerManager.cs: Silent/Balanced/Turbo decisions, apply, readbacks. FanLinkService.cs: temperature averaging, ramp, safety, firmware curve writes. SensorService.cs: LibreHardwareMonitor CPU read with per-thread loads and per-core power ('Core #n (SMU)'), GPU through NVML with nvidia-smi fallback.
- Services/UpdateService.cs: GitHub Releases check, download with token (no token on the redirect), SHA-256 check (a release without RogControl.zip.sha256 is refused), cmd-script install with a <folder>.previous backup (robocopy /R:3 /W:2, restores .previous if the copy fails); refuses a program folder that is a drive root, a Windows or user folder, or holds programs, folders or more than 3 other files the release lacks (InstallFolderProblem); per-update work folder %ProgramData%\RogControl\update\<time> with an Administrators/SYSTEM-only ACL (SecureDir); the app moves its working directory to the program folder first.
- Services/RyzenSmu.cs: PawnIO RyzenSMU module (from the LibreHardwareMonitorLib resources), CPU family detection, Curve Optimizer and power-limit mailbox commands. Services/TuningGuard.cs: start delay and crash marker. It tracks what RogControl sent this Windows start: negative Curve Optimizer all-core or per core (by SMU core mask; RyzenSmu calls CurveSending before and CurveSent after a write, LimitsSending before power limits, which count as active until restart); CurveActive, LimitsActive, ValuesActive. The marker %ProgramData%\RogControl\tuning-active.txt has lines: time, 'boot <time>', 'active [curve] [limits]', optionally 'exited <time>'; it is rewritten when the active state changes and deleted when nothing is active (DisarmIfIdle). AppExit with values active keeps the marker and adds 'exited'; WindowsShutdown deletes it and no marker writes follow. A marker of the same boot is never a crash. A marker of an earlier boot with 'exited': the System log is read (wevtutil, 10 s timeout) for Kernel-Power 41 or EventLog 6008 after the exit time; none means no crash and the marker is removed, found or unreadable means a suspected crash. Old markers without an 'active' line count as curve and limits active. A suspected crash is kept in tuning-crash.txt until the user confirms; Clear ('I checked my settings') clears only that record and keeps the live marker while values are active. There is no Disarm any more. RyzenSmu checks _disposed inside its lock and Shared does not reopen the driver after Close. Services/CpuTopology.cs: cores, threads and L3 groups from GetLogicalProcessorInformation.
- Services/ResetService.cs ('Hand control back to Windows'): sets the Curve Optimizer to 0 when UvAck is on or TuningGuard.CurveActive; removes the marker only if every step worked and nothing is active, and the report says why it was kept.
- Models/AppSettings.cs Normalize clamps values from settings.json to the UI ranges (keyboard RGB 0..255, UvStartDelayMinutes 0..240, ChargeLimitPercent 60..80, Enter*AfterMinutes 0..240, EnergySaverDelayMinutes 0..120, fan seconds 0..600, FanSuddenRiseC 0..100, CpuScanSecondsPerCore 10..300, CpuAllCoreSeconds 20..1800, CpuTuneMinutes 0.5..240, PluggedMinutesBeforeLimit 0..100000); NaN and Infinity become the default.
- Services/KeyboardLightingService.cs: one static lock over Apply and SetBrightness, colour bytes clamped; lighting apply, the re-apply after wake and the read-only self-test run on a background thread, and the test does not change settings. Services/GameDetector.cs: the Steam library is rescanned only when SteamPath changes or on Rescan; the watched-folders line is logged only when it changes; the PID cache also checks the process name. TrayService: notifications through BeginInvoke, the tray icon is disposed. Views/DisplayColor.cs: slider saves debounced, NaN rejected.
- ChargeManager writes the charge limit to AsusBatteryLimitDeviceId from settings.json (the id the battery self-test checks), G-Helper's 0x00120057 by default.
- Services/DiagnosticsService.cs, ResetService.cs, BoostGuard.cs, VrrService.cs, UndervoltService.cs, BatteryService.cs, ChargerService.cs, ChargeManager.cs, DisplayService.cs, GameDetector.cs, KeyboardLightingService.cs, AsusAcpi.cs, SelfTest.cs, TrayService.cs, ConfigService.cs, Proc.cs, StartupService.cs, PawnIoCheck.cs, Log.cs.
- Models/AppSettings.cs: all settings and defaults (UvExePath and UvArgs were removed; old values in settings.json are ignored) (Reset copies defaults onto every writable property, which also clears the update token). SettingsVersion drives one-time upgrades.
- .github/workflows/release.yml: builds on push (check only) and on release or manual run with a tag; creates the release if missing, attaches RogControl.zip and RogControl.zip.sha256. The tag sets the assembly version.

## Starter and prerequisites
- RogControl.exe is Launcher/ (net48, never needs a newer .NET). It installs missing prerequisites with winget (Microsoft.DotNet.DesktopRuntime.<major>, namazso.PawnIO), installs the updates the app marked as pending (PrereqAutoUpdate), does its own full check only when forced (--prereqs-now) or when the app has not checked for 14 days, writes prerequisites.txt (pending cleared), then starts RogControl.App.exe. Its window is invisible and never takes the focus unless something is installed. Autostart and the updater always start RogControl.exe.
- To move to a newer .NET: change TargetFramework in RogControl.csproj, DotnetMajor and DotnetDownload in Launcher/Program.cs, PrerequisiteService.Ids, and dotnet-version in the workflow, in the same commit. The installed updater starts the new starter, which installs the new runtime first.
- Bridge from v18 and older (.NET 8, no starter): their updater copies the zip over the folder (robocopy /E) and starts <folder>\RogControl.exe, which is now the starter. Keep the starter's file name RogControl.exe for that reason. Newer updaters mirror the folder (/MIR) so old files do not stay.
- Prerequisites are outside dry run (rule 3 exception): they install software and change no laptop setting.

## Diagrams
Checked against the code at 22.0.0. Change them with the code. Quote every node label.

Architecture: the starter, App.xaml.cs wiring, the Engine, services and what they reach.

```mermaid
flowchart LR
    starter["RogControl.exe<br/>starter, .NET Framework 4.8"]
    winget["winget<br/>.NET 10 Desktop Runtime, PawnIO"]
    app["RogControl.App.exe<br/>App.xaml.cs"]
    starter -- "missing or pending" --> winget
    starter -- "then starts" --> app

    subgraph ui["Window"]
        mw["MainWindow<br/>one page, left menu, search, poll timer"]
        views["Views installed at start, arranged by SectionPlan<br/>Power, Power limits, CPU and undervolt, Graphics,<br/>Statistics, Updates, Reset, Self-test and diagnostics,<br/>cards on Dashboard, Display, Fans,<br/>Keyboard and General"]
    end
    app --> mw
    app --> views
    app --> bg["UpdateService, PrerequisiteService,<br/>CoreTuner, TrayService"]

    mw -- "every PollSeconds" --> engine["Engine tick"]
    engine --> svc["SensorService, GameDetector,<br/>PowerManager, ChargeManager,<br/>FanLinkService, DisplayService,<br/>VrrService"]
    views --> engine
    bg -- "Curve Optimizer test" --> uv["UndervoltService"]
    engine -- "undervolt at start" --> uv
    uv --> smu["RyzenSmu"]
    views -- "SMU limits, PM table" --> smu
    views -- "Chip quality" --> cq["ChipQuality"]

    subgraph hw["Drivers and firmware"]
        pio1["PawnIO RyzenSMU module"]
        pio2["PawnIO AMDFamily17 module"]
        lhm["LibreHardwareMonitor<br/>on PawnIO"]
        acpi["ASUS ATKACPI driver<br/>AsusAcpi"]
        hid["Keyboard HID"]
        win["Windows<br/>powercfg, power API, display, registry"]
    end
    smu --> pio1
    cq --> pio2
    cq -- "fused limits" --> smu
    svc -- "CPU sensors" --> lhm
    svc -- "fans, charge limit, firmware mode, Eco" --> acpi
    views -- "ACPI limits, Mini-LED, MUX" --> acpi
    svc --> win
    mw -- "keyboard lighting" --> hid

    cfg[("%ProgramData%/RogControl<br/>admin-only:<br/>settings.json, profiles, cpu-tests.json,<br/>recordings,<br/>prerequisites.txt, log.txt")]
    engine <--> cfg
    bg <--> cfg
    starter <--> cfg
```

Engine tick (Engine.TickCore). Each stage has its own try/catch, so a fault in one does not skip the rest; a tick asked for while one runs follows right after it. Decide writes nothing; energy saver is set before any power mode write because Windows locks the power mode while energy saver is on.

```mermaid
flowchart TD
    tick["Engine tick, every PollSeconds"] --> dry{"Dry run changed?"}
    dry -- "yes" --> again["Set energy saver, charge,<br/>display, VRR and power again"]
    dry -- "no" --> read
    again --> read["Read GPU, CPU and battery"]
    read --> scan["Scan games and heavy work,<br/>at most every 6 s"]
    scan --> tuner{"CPU test running?"}
    tuner -- "yes" --> heavy["Count the test as heavy work"]
    tuner -- "no" --> more
    heavy --> more["Read charger, fans, energy saver;<br/>CpuStats.Add"]
    more --> uvq{"Undervolt at start still due<br/>and no CPU test running?"}
    uvq -- "yes" --> uvs["Apply it once the start delay passed<br/>and the crash guard has no suspected crash"]
    uvq -- "no" --> load
    uvs --> load["Smooth CPU and GPU load"]
    load --> pm1{"Power manager on,<br/>or a mode picked by hand?"}
    pm1 -- "yes" --> decide["Decide the target profile,<br/>nothing written yet"]
    pm1 -- "no" --> busy
    decide --> busy["Busy = game, heavy work,<br/>Turbo next, or sustained load"]
    busy --> es["EnergySaverTick<br/>before any power mode write"]
    es --> gr{"Game or heavy work started or ended<br/>in Silent, NoCapInGame or Eco on?"}
    gr -- "yes" --> silent["Apply Silent again"]
    gr -- "no" --> pm2
    silent --> pm2{"Power manager on,<br/>or a mode picked by hand?"}
    pm2 -- "no" --> rest
    pm2 -- "yes" --> sw{"Switch now?"}
    sw -- "yes" --> apply["Apply the target profile and commit"]
    sw -- "no" --> re{"Re-check due, or power mode skipped<br/>while energy saver was on?"}
    re -- "yes" --> reapply["Apply the current profile again"]
    re -- "no" --> rest
    apply --> rest["Display refresh rate, VRR,<br/>charge limit, fans, statistics"]
    reapply --> rest
```

Auto switching and energy saver (PowerManager). Load thresholds are 10 points lower while in Turbo; LoadBusy thresholds are 10 points lower while RogControl has energy saver off.

```mermaid
flowchart TD
    subgraph auto["PowerManager.Decide"]
        mode{"Mode button"} -- "Silent, Balanced or Turbo" --> fixed["That profile, at once"]
        mode -- "Auto" --> bat{"On battery, option ticked?"}
        bat -- "yes" --> sil["Silent, at once"]
        bat -- "no" --> chg{"Low-wattage charger, option ticked?"}
        chg -- "yes" --> sil
        chg -- "no" --> load{"Game or heavy work,<br/>or GPU or CPU load over threshold?"}
        load -- "yes" --> turbo["Turbo after EnterPerformanceAfterMinutes"]
        load -- "no" --> idle["Idle profile, Silent or Balanced,<br/>after EnterSaverAfterMinutes"]
    end
    subgraph saver["PowerManager.EnergySaverTick"]
        use{"Energy saver managed?"} -- "no" --> none["Leave it; put visual effects back"]
        use -- "yes" --> bz{"Busy?"}
        bz -- "yes" --> off["Wanted off"]
        bz -- "no" --> only{"Only in Silent<br/>and profile is not Silent?"}
        only -- "yes" --> off
        only -- "no" --> delay{"Nothing busy for<br/>EnergySaverDelayMinutes?"}
        delay -- "no" --> wait["No change yet"]
        delay -- "yes" --> on["Wanted on"]
        on --> edge{"Wanted state changed<br/>since the last tick?"}
        off --> edge
        edge -- "no" --> keep["Nothing written,<br/>a manual switch is kept"]
        edge -- "yes" --> write["Threshold 100 or 0, Quick Settings toggle,<br/>visual effects if chosen; dry run only logs"]
    end
```

Starter, prerequisites and updater (Launcher/Program.cs, PrerequisiteService, UpdateService).

```mermaid
flowchart TD
    subgraph starter["RogControl.exe starter"]
        begin["Started by the user, autostart or the updater"] --> waitq{"--wait-pid given?"}
        waitq -- "yes" --> waitp["Wait until that process ended"]
        waitq -- "no" --> running
        waitp --> running{"App already running?"}
        running -- "yes" --> hand["Start the app; the new copy ends<br/>as a second instance"]
        running -- "no" --> need{"Missing prerequisite, pending update,<br/>or full check due?"}
        need -- "yes" --> wg["winget: install missing, upgrade pending;<br/>full check with --prereqs-now or after 14 days"]
        wg --> txt["Write prerequisites.txt, pending cleared"]
        txt --> net
        need -- "no" --> net{".NET Desktop Runtime present?"}
        net -- "no" --> msg["Message with the winget command, exit"]
        net -- "yes" --> start["Start RogControl.App.exe"]
    end
    start --> daily["PrerequisiteService: winget list once a day,<br/>writes pending, installs nothing"]
    daily -. "next start" .-> begin
    start --> now["Install updates now:<br/>starter with --prereqs-now --unattended --wait-pid, app exits"]
    now --> begin
    start --> upd["UpdateService: latest GitHub release"]
    upd -- "Install update or auto install,<br/>not in dry run" --> dl["Download zip, check SHA-256"]
    dl --> cmd["cmd script: wait for the app to exit,<br/>folder to .previous, mirror new files"]
    cmd -- "program folder became a link" --> stop["Stop, start nothing,<br/>write .update-failed.txt"]
    cmd --> begin
```

Curve Optimizer tester (CoreTuner, state in cpu-tests.json).

```mermaid
stateDiagram-v2
    state "No test" as NoTest
    state "Testing a step" as Step
    state "Stopped, can continue" as Stopped
    state "Waiting for Continue after a crash" as Crash
    state "Interrupted, cores set to 0" as Interrupted
    state "Finished" as Finished

    [*] --> NoTest
    NoTest --> Step: Start
    Step --> Step: passed or failed, next core or value
    Step --> Finished: every core done
    Step --> Stopped: Stop, error, CPU at 100 °C, sleep, safety setting off, Windows shut down
    Step --> Crash: PC went down, found at the next start
    Step --> Interrupted: app closed or logged off while Windows kept running
    Stopped --> Step: Continue
    Crash --> Step: Continue, clears the crash guard
    Interrupted --> Step: Continue
    Finished --> Step: Test these cores further, cores at the lowest value
    Finished --> Finished: Use these results
    Finished --> NoTest: Clear
    Stopped --> NoTest: Clear

    note right of Step
        The step is saved before the value is sent.
        Other cores stay at values that passed.
        Fails on a wrong result, WHEA 18 or 19,
        a stalled load, or the PC going down.
        Start always begins a new session.
    end note
    note left of Finished
        Stopped and Finished put the user's
        values back, or 0.
    end note
```

## Release process
Run Actions, Build and release, Run workflow with a tag newer than the latest release (v21.0.0 was the latest at the last review). Copy the version's text from CHANGES.md into the release. Check that the run is green and both files are attached before telling the user it is released. Assistants have no release-creation tool.

## Not verified
- The Actions builds of v19.0.0 and v20.0.0 were green. The owner reported crashes after v19 without details; Diagnostics and the Self-test now list PC and app crashes, ask for that report first.
- Firmware performance mode (0x00120075) reads back 3 when 2 is requested on the owner's laptop while Armoury Crate services run; cause not confirmed (Armoury Crate or the fan-curve writes).
- Diagnostics showed powercfg reads for boost mode, energy preference and the energy saver threshold failing (n/a) while maximum processor state worked. Those three are hidden settings, which powercfg /query does not show; reads now go through the power API (PowerNative). Energy saver was never switched directly before; it is now pressed through the WNF toggle G-Helper uses. Both unverified on the laptop.
- HID keyboard packets, mid fan IDs, USB-C charger ID, Eco mode, refresh-rate switching, the VRR registry flag, NVML reading and the install script after the temp-folder fix are unverified.
- Not run on hardware yet: the SMU Curve Optimizer (all-core and per-core, including the CCD/core mask on Fire Range), the per-core read-back format, the SMU power limits, the Mini-LED 0x0005002E variant, overdrive, the MUX switch, NVML power readings, LHM Package power and the crash-guard marker. The code compiles (dotnet build with EnableWindowsTargeting, 0 warnings) but has not been started on Windows.
- Writing PERFBOOSTMODE to the OVERLAY_SCHEME_* aliases is not verified.
- Nothing of 22.0.0 (CHANGES.md) has run on hardware: the CPU tab, the CPPC MSR read through AMDFamily17, the fused SMU reply format, the Curve Optimizer tester and its crash and sleep handling, the y-cruncher load, the logo in the tray and the Expander style.

## Backlog
- Capability report: probe every ATKACPI id, powercfg setting, sensor, display mode and updater state, and record each failure with its exit code (Self-test and diagnostics section, copy button).
- Fan curve graph editor; pause/resume automation.
- Fan curve and SMU limit profiles per power mode (G-Helper stores limits per mode).
- Decode the fused SMU limits once the reply format is known (now raw values).
- Done: one shared power setting reader (PowerNative.Read); profiles with selectors; bin/ and obj/ untracked; charger drain latch reset while a game pauses the fallback; SelfTest process scan disposes processes; keyboard saved colours; fused limits shown (raw); old Power section XAML and its sync code removed; profiles marked as changed.
