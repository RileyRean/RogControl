# RogControl

<img src="Assets/logo-256.png" alt="RogControl logo" width="96">

RogControl is a small Windows tray app for the **ASUS ROG Strix G16 (G614PW)**. It puts power profiles, battery charging, fans, refresh rate and keyboard lighting into one dark window, and hands control back to Windows whenever you ask. It is written in C# with WPF on .NET 10.

> This is a personal project. Features that talk to firmware, the CPU's SMU, the keyboard, fans or the network are verified only on the author's laptop, and recent changes have not all been compiled or tested yet. **Dry run is on by default**: nothing is written until you switch it off.

What changed in each version is in [CHANGES.md](CHANGES.md). The projects RogControl builds on, and their licenses, are in [CREDITS.md](CREDITS.md).

## Requirements
- An **AMD Ryzen** processor. RogControl is built for AMD only (made on the Ryzen 9 9955HX of the G614PW): the CPU section, Curve Optimizer, SMU power limits, chip quality and the y-cruncher download use AMD's SMU, CPPC registers and Zen builds. There is no Intel support.
- Windows 10 or 11 with **winget** (the 'App Installer' from the Microsoft Store, built into Windows 11). The app asks for administrator rights.
- The **.NET 10 Desktop Runtime** and the **PawnIO driver** are installed for you: `RogControl.exe` is a small starter (on .NET Framework 4.8, which every Windows already has) that installs what is missing with winget before it starts the app. While RogControl runs it asks winget once a day whether there are updates; the starter installs them at the next start, so no start is held up. To install them yourself: `winget install Microsoft.DotNet.DesktopRuntime.10` and `winget install namazso.PawnIO`. Building needs the .NET 10 SDK.
- Without **PawnIO** (https://pawnio.eu) there is no CPU temperature (so linked fans stay off), no Curve Optimizer and no SMU power limits.
- An NVIDIA driver for GPU load and temperature.
- MyASUS / ASUS System Control Interface for charge limit and fan features. Armoury Crate can fight RogControl over power mode, fans and charge limit, so close it or turn off its charge control while you test.

## Install and update
1. Download `RogControl-Setup.exe` from the Releases page and run it. It installs RogControl to `C:\Program Files\RogControl` (always there, because only administrators can change files in it), adds a Start menu entry and, if you want, a desktop icon. The setup is in English or Slovak, like Windows. It is not signed with a paid certificate, so Windows SmartScreen may warn: choose **More info**, **Run anyway**.
   - **Moving from an unzipped copy:** close it first (right-click the tray icon, **Exit**), then run the setup. Settings and profiles are kept, because they are in `%ProgramData%\RogControl`. If you use Start with Windows, start the installed RogControl once with dry run off, so that it points to the new folder; then the old folder can go.
   - **Uninstall** in Windows Settings, Apps, Installed apps. It removes the program, the shortcuts and the autostart task, and asks whether to delete the settings too (No by default). Use **Hand control back to Windows** (Reset section) before you uninstall.
   - **Without the setup:** download `RogControl.zip`, unzip it to `C:\Program Files\RogControl` (recommended: only administrators can change files there), or at least to a folder of its own; not straight into Downloads or a folder with other programs, because an update replaces the folder's contents. RogControl runs as administrator, so the starter locks a folder of its own that other programs could change (only administrators may write) and warns when it cannot. Start `RogControl.exe` (not `RogControl.App.exe`). The first start installs the .NET 10 Desktop Runtime and PawnIO with winget if they are missing; a small window shows what is being installed.
2. In the Updates section, open **Update settings** in the Updates card, enter the repository (`RileyRean/RogControl`) and a read-only access token (the repository is private), choose how often to check, and press **Save update settings**. The token box hides what you type.
3. **Check now** looks at the latest release. **Install update** downloads it, checks the checksum (and the signature, once the version carries a release key; see Publishing a release), closes RogControl, keeps your old version in `<folder>.previous`, copies the new files and starts it again through `RogControl.exe`, which first installs anything the new version needs (for example a newer .NET). Nothing is downloaded or installed while dry run is on. Pre-release versions are never offered.
4. **Prerequisites** (Updates section) shows the .NET and PawnIO versions, the last winget check and updates waiting for the next start. **Look for updates now** asks winget at once; **Install updates now** restarts RogControl through the starter and installs them. Dry run does not apply to prerequisites, because they change no laptop setting.

**Updating from version 18 or older (.NET 8):** use Install update as usual. The old updater starts `RogControl.exe`, which is now the starter, so the .NET 10 Desktop Runtime is installed with winget before the new version starts. If winget cannot install it, the starter says so and shows the command to run; the previous version stays in `<folder>.previous`.

The token is stored as plain text in `settings.json`, so use a token that can only read.

## What it does

RogControl has its own logo, used for the program files, the window, the taskbar, the tray icon and the starter.

Everything is on one page that scrolls. The menu on the left lists the sections in four groups: **Overview** (Dashboard, Profiles, Statistics), **Performance** (Power modes, Games, Power limits, CPU and undervolt, Graphics), **Hardware** (Fans, Display, Keyboard, Battery) and **App** (General, Updates, Diagnostics and log, Reset). Each setting is in one place only. Click a section to jump there; the section you are looking at is marked. Everything also works with the keyboard: Tab moves between controls (a light ring shows where you are), Enter or Space presses buttons, mode buttons, fan presets and colour swatches, and opens fold-outs. The **search box** at the top (Ctrl+F) finds any setting, button or fold-out by its text. Pick a result with the mouse or the arrow keys and Enter: RogControl opens the fold-outs around it, scrolls to it and marks it for a moment. Esc clears the search. 

Most cards are laid out the same way: a title with the card's buttons on the right, a short note, the main settings, then fold-out sections (click the header with the arrow) for settings most people never change, and a status line at the bottom. Fold-outs usually start closed. Safety warnings are never folded away. Typed values are saved with the Apply button in their own card: the own settings of Display, Battery, Fans, Keyboard and General are one card each, with the section's Apply button at the bottom of it (**Save all** in the title bar saves these five and the Power modes, Games, Windows CPU limits, Eco mode and GPU sensors cards; the Curve Optimizer, function keys and update settings keep their own buttons). Apply buttons are blue; buttons that reset or delete have a red outline. Switches, mode and preset buttons save at once.

### Dashboard
Sections for temperatures and load, fans, power/battery/screen, and CPU cores. CPU package power and GPU power (with the GPU's power limit) are shown live. Physical cores and threads are two separate cards. Each core tile shows load, clock, temperature, its CCD and the Windows CPU numbers of its threads. The thread card shows every thread either grouped in a box per core or in Windows order (CPU 0, 1, 2, ... like Task Manager) with the core written on each tile. A colour stripe marks the CCD (the V-Cache CCD is named), and pointing at a core lights up its threads. A profile list and the **Auto / Silent / Balanced / Turbo** buttons sit at the top; they work the same as in Profiles and Power modes. A card right under them says which mode runs and why, the detected game, the charger and the charge limit. A fan card shows the effective temperature and what the fan control is doing.

### Profiles
Save all settings (power, fans, battery, display, keyboard, undervolt, power limits, display colour) as a named profile in the Profiles section, and switch profiles there, at the top of the Dashboard or in the tray menu. The profile list in Profiles and on the Dashboard is the same: a profile is loaded (after a confirmation) only when you close the list on another profile, or press Enter; moving through it with the arrow keys loads nothing. **Delete a profile** lists every saved profile. When the current settings differ from the active profile, the Dashboard, the Profiles section and the tray menu say so and name what changed (for example fans or power limits); **Save changes** writes them into the profile. Dry run, the undervolt risk box, the crash guard and its start-up delay, start with Windows, the Steam folder, the extra game folders, the language and the update settings are never changed by a profile, and the update token is not stored in profile files.

### Power modes
Cards: Mode, Power profiles, Energy saver, Automatic switching. Each settings card has its own **Apply** and **Revert** and its own status line; the bar at the bottom applies or reverts all cards of this section. The game and heavy-work lists are in **Games**, the Windows CPU limits in **Power limits**; both have their own **Apply** and are not covered by that bar.

Four buttons: **Auto, Silent, Balanced, Turbo**, the same buttons as on the Dashboard (the chosen mode is filled, the profile running now has a light outline). Silent, Balanced and Turbo picked by hand always apply; the automatic power manager setting only controls Auto. Switching the manager off returns to Auto and puts back the Windows values (boost, CPU limits, Balanced power mode, NVIDIA GPU) once. Auto switches by itself: battery or a weak charger means Silent, a detected game or sustained load means Turbo, otherwise your idle profile. A profile sets CPU boost, the Windows power mode and optionally the ASUS firmware mode (experimental, off by default). With **Windows energy saver** ticked (Energy saver card), energy saver is on whenever nothing heavy runs: a few minutes (default 2) after a game or heavy work ends, and after RogControl starts. It goes off as soon as a game starts, a benchmark, rendering, encoding or stress-test app from the heavy-work list runs (Cinebench, 3DMark, Blender, HandBrake, DaVinci Resolve, Premiere, OCCT, Prime95 and more; editable, `*` matches the start of a name), or the smoothed CPU or GPU load stays above 50% (adjustable). It is also off whenever Auto (or you) chose Turbo, because energy saver would hold the power mode at Best power efficiency. Heavy work also makes Auto use Turbo, like a game, but keeps the normal refresh rate. **Installations and updates** count the same way so they do not lag (Games and heavy work card, on by default): installers (`setup`, `*installer*`, `msiexec`, `unins*` and more), Windows Update (`TiWorker`, `TrustedInstaller`, `MoUsoCoreWorker`), winget and updaters. Because installer services stay loaded long after they finish, one counts only while it works (5% of one CPU core or 2 MB/s of disk I/O) and for one minute after. They do not start a statistics recording. The list is editable (`x*` starts with, `*x` ends with, `*x*` contains). RogControl sets the power plan's energy saver threshold to 100% (Windows then keeps energy saver on all the time, plugged in and on battery; 0% while gaming) and turns on the Energy saver switch in Quick Settings at once. Optionally it also turns off transparency and animation effects and gives your own values back afterwards. 'Only in Silent' restricts it to the Silent profile. Switching energy saver by hand is respected until the next game starts or ends. Plugged in this needs Windows 11 24H2 or later. While a game runs, Silent uses the Turbo settings (unless you turn that off in the Automatic switching card), and Eco mode keeps the NVIDIA GPU on. RogControl remembers your original boost values and restores them when it exits.

### Games
The Games and heavy work card: the Steam folder, extra game folders, the manual game list, ignored processes, and the heavy-work and installation lists described above. The lists drive Auto mode, energy saver, the gaming refresh rate, automatic recording and the NVIDIA preference for games.

### Battery
Health, capacity and cycle count, plus a charge limit written the same way G-Helper does it. With the limit switched off, RogControl leaves the firmware value alone (a limit set in MyASUS stays), except that it lifts a limit it set itself earlier in the session (also while dry run is on). A battery write self-test must pass first unless you bypass it. A low-wattage charger is detected from the battery driver, the ASUS USB-C flag, or battery drain while plugged in.

### Fans (experimental)
CPU, GPU and optional mid fan follow max(CPU, GPU temperature) with curves you edit. Writing to firmware is off by default and gated behind a self-test. The Fan curves card has a graph of each curve: drag a point, or Tab into the graph and use the arrow keys; double-click adds a point and Delete removes one. It shows the safety temperature and the temperature the curve follows now. The text boxes under it stay, because they are faster for exact values (one `temp,percent` per line); the graph and the text follow each other. **Apply fan settings** saves the curves; the graph saves nothing by itself. The **Fan response** card sets how many seconds the temperature is averaged (default 6, like G-Helper), how fast fans spin up and down, and the jump when temperature rises quickly. The safety temperature always forces 100%.

### Power limits
- **ASUS limits** (written through the ASUS ACPI interface, like G-Helper, with G-Helper's ranges): CPU sustained, slow-boost and fast-boost power (5–150 W), CPU temperature target (75–97 °C), GPU Dynamic Boost (5–25 W), the GPU's extra TGP (the range is worked out like G-Helper: the NVIDIA maximum minus the base TGP minus 25 W), GPU temperature target (75–87 °C) and the CPU/GPU power sharing values. Limits must rise from sustained to slow to fast, otherwise nothing is sent.
- **CPU SMU limits** (like Universal x86 Tuning Utility): STAPM, slow and fast power, Tctl temperature, TDC and EDC current, capped at UXTU's highest preset for Fire Range (125 W sustained and slow, 145 W fast, 95 °C, 150–240 A). The card shows the limits the CPU works with right now, read from its PM table like G-Helper does. Because this laptop's firmware already controls the CPU power, the SMU limits are hidden and not sent unless you tick 'show anyway' (G-Helper also uses only one of the two).
- **Windows CPU limits** (optional, off by default): caps the maximum processor state and sets the energy preference per profile. It does not touch the CPU power limits above.
- Limits can be re-applied automatically; that waits for the start-up delay and stops after a suspected crash.

### CPU and undervolt
Chip quality, the **Curve Optimizer** settings, **start-up safety**, the **Curve Optimizer test** and the core tests, in that order.

- **Curve Optimizer settings:** the **Curve Optimizer** undervolt (PBO), sent directly to the CPU's SMU through PawnIO; no external tool is needed. Use one value for all cores or a value per core (cores are labelled with their CCD and threads). Only zero or negative offsets are accepted, down to -50 (where UXTU stops), or down to -100 after you tick 'Allow offsets below -50' and confirm a warning: digits get a minus sign automatically and positive values are blocked. Values below -50 are sent as typed; the CPU may limit them itself, which 'Read values from the CPU' shows. The CPU forgets the values at every restart. **Send 0 to all cores now** undoes it immediately; **Fill every box with 0** only fills the per-core boxes. Per-core values are refused when Windows did not report the core layout clearly, so a value cannot reach the wrong core.
- **Start-up safety**: how many minutes after the PC starts the undervolt and power limits are applied (default 5). If the PC went down while they were active, the **crash guard** stops applying them automatically until you clear the warning, so a bad value cannot cause a crash loop. It watches what RogControl really sent since Windows started (negative Curve Optimizer values, and power limits, which stay until Windows restarts). Closing RogControl does not end the watch while values are active; at the next Windows start it checks the System log for an unexpected shut down after RogControl closed. A normal Windows shut down or restart is never taken for a crash.

- **Core statistics** (in the Statistics section): per physical core the clock now, minimum, average and maximum, the hottest temperature (per CCD when there is no per-core sensor), average load and highest power. Every thread's load now, on average and at its highest is in the **Threads** fold-out. Collected from each sensor reading since RogControl started or since **Reset statistics**.
- **Chip quality**: read straight from the processor: each core's factory-fused 'highest performance' value (CPPC, MSR 0xC00102B0, the value AMD's preferred-core order and Linux's amd-pstate use), the chip rank and maximum boost clock it means, side by side with Windows' preferred order, the single-core test clock and the Curve Optimizer result. The SMU's fused factory limits are shown as raw values (format not verified).
- **Preferred cores**: a column in Core statistics and Chip quality. It is the order Windows uses to put work on the fastest cores (CPPC preferred cores from the firmware, read from Windows' CPU sets or the System log). Ryzen Master's 'best core' stars are a different ranking.
- **Single-core boost test**: a light load on one core at a time records the clock each core holds and ranks them. **All-core test**: every thread runs checked calculations, which shows the all-core clock, temperatures and power and finds cores that calculate wrongly. Neither writes anything to the CPU.
- **Curve Optimizer test** (experimental, needs dry run off, the undervolt risk box and the crash guard): finds the lowest stable Curve Optimizer value per core the way CoreCycler's automatic mode and 1usmus' Hydra do it. One core at a time runs a single-thread load at a more negative value while the others stay at values that passed. A step fails on a wrong result, a WHEA hardware error, a stalled core or a freeze/restart; the core then gets its last passed value plus a safety margin. You choose the minutes per core and step, the step size, the margin, the lowest value to try, whether to start at 0 or at your settings, and the load: RogControl's built-in load (light, AVX-512/AVX2 and cache phases with idle pauses, every result checked) or y-cruncher's stress test (**Download y-cruncher** in the 'Test load' fold-out gets the latest release from its author's GitHub page, checks its SHA-256, unpacks it to `%ProgramData%\RogControl\y-cruncher` and picks the binary for this processor; or pick a binary you already have). You can also only check the start values once (pass or fail per core). The value under test is saved before it is sent, so after a crash RogControl marks it as failed and waits for **Continue**. If only RogControl closed during a step (or you logged off), every core is set back to 0 at the next start, also in dry run, because that undoes the test's own values. The test does not start while a crash is suspected, except **Continue** after its own crash. Sleep, a CPU at 100 °C, or switching dry run, the risk box or the crash guard off stops the test; **Continue** goes on. When the test ends or stops, your own values (or 0) are put back. Cores that reach the lowest value to try without any error are marked; **Test these cores further** goes on with just those cores down to a lower value (below -50 only with 'Allow offsets below -50'). Only processor WHEA errors (18, 19) count, not PCI Express ones from the GPU or SSD. **Use these results** puts the values into the per-core Curve Optimizer settings; they are sent only when you apply them in the Curve Optimizer card above the test.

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

### Statistics
Graphs of what RogControl measures at every poll: temperatures (CPU, GPU, the fan control temperature), CPU clock (average and fastest core), load (CPU, GPU), power (CPU package, GPU) and fan speeds. The last hour is always kept in memory; choose how much to show (5 minutes to everything). Point at a graph to see its values in a small box beside the pointer, and every value at that moment, including each core's clock, temperature and load, the power mode and the game or heavy work that ran.

**Start recording** writes every sample to a CSV file until you stop it (a new file never overwrites an older one); **Save the last 30 minutes** saves what is in memory, handy right after a stutter or a crash of a game. You can also let RogControl record by itself while a game or heavy work runs; if you stop such a recording, it does not start again until the game or heavy work ends. Pick a recording under **Show** to see it again: **Play** replays it (1×, 5×, 20× or 60×), the slider or a click on a graph jumps to a moment. Recordings are in `%ProgramData%\RogControl\recordings` and open in Excel (numbers use a decimal point).

### Graphics
The **GPU mode** (MUX: Ultimate or Standard) with the **NVIDIA wake fallback**, **Eco mode** (NVIDIA GPU off in Silent) and how often the GPU sensors are read.

- **Games use the NVIDIA GPU** (GPU mode card, off by default): each game RogControl detects gets 'High performance' in Settings > System > Display > Graphics, the same per-app setting Windows writes. A game picks its GPU when it starts, so this counts from the game's next start. Other options in that Windows value are kept. If you change a game's setting in Windows afterwards, your choice stays. Unticking it, or **Hand control back to Windows**, puts back the values from before. Nothing is written while dry run is on.
- In **Standard** mode the laptop screen is always connected to the AMD GPU: the NVIDIA GPU renders the game and its frames are copied over. For a laptop screen driven only by the NVIDIA GPU (G-Sync, no copy), use **Ultimate** mode (restart needed).
- **Eco** waits 3 minutes after a game, heavy work or an installation ends before it switches the NVIDIA GPU off, so a game that restarts or a launcher that starts the next program does not switch it off and on. RogControl does not switch Eco or the MUX while a game runs. If a game started while the NVIDIA GPU was off, a notice says it uses the AMD graphics until it is restarted.
- The NVIDIA wake fallback counts any screen the NVIDIA GPU drives as healthy (for example when the main screen is a USB-C monitor on the AMD graphics).

### Display and keyboard
Refresh rate per situation (normal, gaming, battery, weak charger). RogControl sets it once when the situation changes; if a game, the graphics software or you change it afterwards, it is left alone until the situation changes again (or after sleep, a settings change or a dry run change). It is never changed while a full-screen game uses its own display mode, so the game is not pulled out of full screen. Colour values can be typed in. **Local dimming** (Mini-LED) appears when the panel reports it, with panel overdrive. **Variable refresh rate** keeps the Windows switch on, and **G-Sync / GPU mode** switches the MUX between Ultimate (G-Sync on the built-in screen) and Standard; it needs a restart. The **NVIDIA wake fallback** (on by default) handles the black screen after sleep in Ultimate mode: when the NVIDIA driver does not come back within about a minute after a wake, or the Windows log shows that this caused the last restart, RogControl sets Standard mode so the AMD graphics drive the screen from the next start (optionally it restarts Windows at once). Games still run on the NVIDIA GPU in Standard; switch back to Ultimate with the button. **Function keys (F1-F12)** (first card in Keyboard): choose plain F keys for games (hold Fn for volume, brightness and the other functions), the laptop functions without Fn, or leave it to the keyboard (Fn+Esc). RogControl sets the choice again at start, after sleep, after a profile load and when dry run is turned off; nothing is sent while dry run is on or when the choice is 'leave as it is' (the default). If the firmware has no Fn lock setting, the keyboard already sends plain F keys, so 'plain F keys' needs nothing, and 'laptop functions' is done in software like G-Helper does it: F1-F11 pressed without Ctrl, Alt, Shift or Win run F1 mute, F2/F3 keyboard backlight, F5 next power mode, F6 Print Screen, F7/F8 screen brightness, F9 display switch (Win+P) and F10 touchpad on or off; F4, F11 and F12 stay F keys. The software remapping never runs in dry run. The card's status line says which way is used (firmware, software or not available). Keyboard lighting has a colour wheel (in the Keyboard section's Lighting card, under the colour box it fills), typed values, brightness, presets, recent colours and saved favourites. Nothing is sent to the keyboard while dry run is on; the saved colour is sent when you turn dry run off.

### General
- Profiles, **Language / Jazyk**, start with Windows, hide to tray, polling interval, re-check interval, verbose log.
- **Language / Jazyk**: English or Slovak (Slovenčina). It applies at once and is saved; profiles do not change it. The log, the Diagnostics report, values you typed and a few status lines and messages stay English (some until their next update or a restart of RogControl).
- **Start with Windows** creates a logon task that runs as administrator without a prompt. It starts `RogControl.Autostart.exe`, a small native program that removes .NET variables a normal user could set (`COR_`, `COMPlus_`, `DOTNET_`, `CORECLR_`) and then starts `RogControl.exe` from its own folder. An older task is created again at the next start. A local build without that file starts `RogControl.exe` directly, and the log warns about it.
- **Tray menu**: Open, the four modes, Profile, **Function keys** (leave as it is, plain F keys, laptop functions), **Energy saver** and **Dry run** with a tick for the current state (turning dry run off asks first, also in the title bar), **Tools** (Re-apply settings, Reset CPU boost, Run diagnostics) and Exit. The chosen mode is ticked.

### Updates
- RogControl's own updates and the prerequisites (.NET, PawnIO) installed with winget.

### Reset
- **Hand control back to Windows** (Restore Windows values and stop automation) gives control back to Windows and turns off automatic power limits; a Curve Optimizer undervolt is set back to 0. It also turns off **Games use the NVIDIA GPU** and puts back the Windows graphics preferences RogControl wrote for games (this undo runs in dry run too, because it only undoes RogControl's own write). The crash guard's marker is kept when something RogControl sent is still active, and the report says why. **Reset Windows power plans** runs `powercfg /restoredefaultschemes`, which deletes custom plans.
- **Reset all settings** puts every setting back to its default (profiles and self-test results are kept). Curve Optimizer values RogControl sent are set back to 0 first; power limits already sent stay until Windows restarts.

### Self-test
The **Diagnostics and log** section has the self-test, the diagnostics and the log. The Self-test card checks administrator rights, sensors (CPU, GPU, package power, core and thread layout), CPU power settings, the Windows power mode, energy saver, the AMD SMU, the undervolt safety settings, games, battery, ASUS endpoints, fan curves, keyboard, the settings file, profiles and conflicting apps. The battery and fan write tests write to the firmware even in dry run, after asking.

### Diagnostics
The Diagnostics card below it and the tray menu produce a report: version and .NET, crashes of the last 14 days, power plan, CPU limits, energy saver, power limits, SMU and undervolt state, ASUS programs and services, and findings. There is also a live list of warnings and errors, and at the end of the section the log itself with the **Verbose log** switch (also saved in `%ProgramData%\RogControl\log.txt`).

## First run
1. Start `RogControl.exe` (it installs PawnIO and .NET if needed), keep DRY RUN on, and watch the Log tab for `[DRYRUN]` lines.
2. Turn DRY RUN off, press **Check boost in Windows** in the Power modes section, and read the values.
3. Test the charge limit. Test fan writes last, with a stress test running and temperatures in view.
4. Undervolt: start with -5 to -10 all cores, run a stress test and normal use for a day, then go lower in small steps. Only turn on **Apply at start** once a value has been stable.

## Troubleshooting
- **No CPU temperature:** PawnIO is missing or the app is not running as administrator.
- **Crashes:** run the Self-test or the Diagnostics report. Both list the PC's unexpected shut downs and blue screens (Windows System log) and RogControl's own crashes (Windows Application log and `crash-*.txt` next to the settings) of the last 14 days. An error in one part of the window no longer closes RogControl; it is logged and a crash file is written.
- **Crash after an undervolt:** after the restart the crash guard shows a warning in the CPU and undervolt section and nothing is applied. Make the offsets less negative, then clear the warning.
- **Firmware mode reads back a different number than requested:** Armoury Crate or another ASUS service is changing it. Close those programs and look at the log.
- **Some powercfg values show n/a in Diagnostics:** turn on Verbose log, re-apply, and send the log lines that mention powercfg.
- **Update failed, folder in use:** close RogControl completely, start it again from its folder, then press Install update. Versions after 14.0.0 no longer lock the update folder.
- **Update failed, copy error:** look for `<folder>.update-failed.txt`; the updater copies `<folder>.previous` back when the copy fails.
- **Update refused, folder not RogControl's own:** move RogControl into a folder of its own and install the update again.
- **Update refused, folder not safe:** the program folder, or a folder above it, can be changed or renamed without administrator rights, the path contains a link, or it contains `%`, `"` or `!`. Close RogControl and run `RogControl-Setup.exe`, which installs it to `C:\Program Files\RogControl`.
- **Update stopped, folder became a link:** the update script found a link where the program folder should be. It copies nothing more and starts nothing; `<folder>.update-failed.txt` says so.

## How it fits together
`RogControl.exe` (the starter) installs what is missing and starts `RogControl.App.exe`. The app's Engine reads the sensors every few seconds, picks the power profile, switches energy saver and drives fans, charging and the display. Writes go to Windows, to the ASUS firmware (ATKACPI driver) and to the CPU's SMU through PawnIO. More diagrams are in [AI_README.md](AI_README.md).

```mermaid
flowchart LR
    starter["RogControl.exe<br/>starter, .NET Framework 4.8"]
    winget["winget<br/>.NET 10 Desktop Runtime, PawnIO"]
    app["RogControl.App.exe<br/>App.xaml.cs"]
    starter -- "missing or pending" --> winget
    starter -- "then starts" --> app

    subgraph ui["Window"]
        mw["MainWindow<br/>one page, left menu, search, poll timer"]
        views["Views installed at start, arranged by SectionPlan<br/>Power modes, Games, Power limits, CPU and undervolt, Graphics,<br/>Profiles, Statistics, Updates, Reset, Diagnostics and log,<br/>cards on Dashboard, Display, Fans,<br/>Keyboard and General"]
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

## Build
Install the .NET 10 SDK. Open `RogControl.csproj` (the app) in Visual Studio 2026 or later as Administrator and press F5, or run `dotnet run --project RogControl.csproj` in an elevated terminal. The starter is `Launcher/RogControl.Launcher.csproj` (.NET Framework 4.8); for a full folder like a release, publish both into the same folder (see the workflow).

## Development
- Tests: `dotnet test Tests/RogControl.Tests.csproj`. They cover the Curve Optimizer encoding and refusals, settings clean-up, SMU limit ranges, process name patterns and the temperature filter, and check that the safety checks in the CPU code still run in order. They run on any OS (plain .NET 10, no WPF).
- The app also compiles on Linux (it does not run there): `dotnet build RogControl.csproj -p:EnableWindowsTargeting=true`.
- `RogControl.Autostart.exe` (`Autostart/autostart.c`) is built by the release workflow with the Visual C++ compiler; a local build works without it.

## Publishing a release
The GitHub Actions workflow **Build and release** runs the tests, builds the framework-dependent x64 app (.NET 10), the starter and the native autostart program into one zip, makes `RogControl-Setup.exe` from the same files with Inno Setup, installs and uninstalls it once on the build machine, writes SHA-256 checksums, signs the zip when the signing key is set, and attaches the files to a release. A failing test stops the release. The in-app updater uses the zip; the setup is for the first installation.
- Open **Actions, Build and release, Run workflow** and type a tag newer than the latest release, such as `v22.0.0`. The release is created if it does not exist.
- Or publish a release by hand on GitHub; the workflow then attaches the files.
- Copy the version's notes from [CHANGES.md](CHANGES.md) into the release text.
The tag becomes the app version, and the updater only installs a tag newer than the installed version.

**Signed updates.** The workflow signs `RogControl.zip` into `RogControl.zip.sig` (ECDSA P-256) when the repository secret `RELEASE_SIGNING_KEY` is set. A version that carries the public key checks the signature before it unpacks an update and refuses a missing or wrong one. One-time setup:
1. Run `pwsh -File tools\new-signing-key.ps1` on your own PC. It writes `release-signing-private.pem` and `release-signing-public.pem` (default folder `%USERPROFILE%\RogControl-signing-key`) and prints the next steps. Keep the private key secret and backed up offline.
2. Add the repository secret `RELEASE_SIGNING_KEY` with the content of the private key file.
3. Paste the public key into `Services/ReleaseKey.cs` (`PublicKeyPem`) and release a new version.
From the first version with a key, every later release must be signed: unsigned releases are refused. While the key is empty, updates are checked with SHA-256 only and the log says so once. To replace the key later, first ship one release that carries the new key but is still signed with the old one.

## Where things live
- All data (settings, profiles, recordings, logs, test results, y-cruncher) is in `%ProgramData%\RogControl`, which only administrators can change (recordings and the log can be read without administrator rights, for Excel and Explorer), so no other program can alter what the administrator-run RogControl does. Versions before 22 kept it in `%APPDATA%\RogControl`; `settings.json` and the profiles are copied over once at the first start (the old folder gets `moved-to-ProgramData.txt`). In the copies, dry run is switched on and the safety, start, update and path settings go back to their defaults (each one is logged), so set them again after that start.
- Settings: `%ProgramData%\RogControl\settings.json`
- Log: `%ProgramData%\RogControl\log.txt` (rotates at 5 MB)
- Saved boost values: `boost-original.json` next to the settings
- Crash guard: `tuning-active.txt` next to the settings while values RogControl sent are active (also after RogControl closed, until Windows shuts down normally), and `tuning-crash.txt` after a suspected crash until you confirm in the CPU and undervolt section
- Profiles: `profiles\*.json` next to the settings
- RogControl crash details: `crash-*.txt` next to the settings (the last 10)
- CPU and undervolt section test results and the Curve Optimizer test progress: `cpu-tests.json` next to the settings
- Statistics recordings: `recordings\*.csv` next to the settings
- Your own transparency and animation settings while energy saver has them off: `visual-effects-original.json` next to the settings
- Windows graphics preferences RogControl wrote for games, with the values from before: `gpu-preference-original.json` next to the settings (removed once they are put back)
- Last prerequisite check and updates waiting for the next start: `prerequisites.txt` next to the settings; the starter writes its lines into `log.txt` as `Starter:`
- Previous version after an update: `<program folder>.previous`

Build output (`bin/`, `obj/`) must not be committed.

## License

Copyright (C) 2026 RogControl contributors.

RogControl is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. It is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See [LICENSE](LICENSE) for the full text.

GPL-3.0 matches G-Helper, Universal x86 Tuning Utility and ZenStates-Core, whose work much of the hardware code follows. The projects RogControl builds on and their own licenses are listed in [CREDITS.md](CREDITS.md).
