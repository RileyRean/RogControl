# RogControl

<img src="Assets/logo-256.png" alt="RogControl logo" width="96">

It looks after your PC from the tray. It notices what you're doing and gives the PC the right amount of power: quiet when you read, full power when you play. It always tells you why. You can fine-tune the hardware yourself, and it hands control back to Windows when you ask.

RogControl is a small Windows tray app built for the **ASUS ROG Strix G16 (G614PW)**; on other laptops and on desktops it shows what their hardware supports, with first support for Lenovo, HP, Dell, Alienware, MSI, Gigabyte and Acer laptops and for Intel processors (new, not yet tried on one). It puts power profiles, battery charging, fans, refresh rate and keyboard lighting into one dark window, and hands control back to Windows whenever you ask. It is written in C# with WPF on .NET 10.

> This is a personal project. Features that talk to firmware, the CPU's SMU, the keyboard, fans or the network are verified only on the author's laptop, and recent changes have not all been tried on a real laptop yet. **Dry run is on by default**: nothing is written until you switch it off.

![RogControl's Home page while a game runs: Turbo, chosen by Auto, with temperatures, fans, battery and screen](docs/screenshots/home-turbo.png)

**[Tour](#tour)** · **[Why](#why-it-exists)** · **[How it works](#how-it-works)** · **[FAQ](#faq)** · **[Install](#install-and-update)** · **[All features](#what-it-does)** · **[First run](#first-run)** · **[Troubleshooting](#troubleshooting)** · **[Build](#build)**

What changed in each version is in [CHANGES.md](CHANGES.md). The projects RogControl builds on, and their licenses, are in [CREDITS.md](CREDITS.md).

## Tour

*The pictures show the real window, filled with made-up readings and a pretend game (`SampleGame`). They are not measurements, and the undervolt values are not a recommendation.*

### It picks the mode, and says why
Home always tells you which mode runs, the reason, and what happens next. In the picture at the top a game is running, so Auto chose Turbo. Here the game has ended and the laptop is quiet again. The coloured band under the graph shows which mode ran when.

![Home in Silent: nothing demanding is running, and it goes to Turbo when a game or heavy work starts](docs/screenshots/home-silent.png)

### One table decides what happens
Each column is a situation, each row is something the laptop does in it. The column that applies now is marked. Change a cell, press **Apply**, and that is what happens from then on.

![The Automation page: a table with the situations on battery, weak charger, everyday, gaming and heavy work](docs/screenshots/automation.png)

### Fan curves you can drag or type
The graph and the text box beside it follow each other. The dashed line is the temperature right now, and the red area is where the fans always run at 100%.

![The fan curve editor with the safety temperature marked](docs/screenshots/fans.png)

### Undervolt per core, never above 0
Each core can have its own offset. Positive values are blocked, because they would raise the voltage.

![The Processor page with one box per core, grouped by CCD](docs/screenshots/undervolt.png)

### The NVIDIA GPU on one page
Power, temperature, clocks and an undervolt curve you can drag or type.

![The NVIDIA GPU page with power limits and the undervolt curve](docs/screenshots/nvidia-gpu.png)

<details>
<summary><b>More pictures:</b> history, CPU cores, laptop settings, tray panel</summary>

**History:** temperatures, clocks, load, power and fan speeds of the last hour, or a saved recording, and how much power Silent saves in light use.

![Graphs of temperature, clock, load and power](docs/screenshots/history-graphs.png)

**CPU cores:** every core with its clock, load and temperature.

![A tile for each CPU core](docs/screenshots/history-cores.png)

**Laptop:** screen, graphics, battery, keyboard and system.

![The Laptop page](docs/screenshots/laptop.png)

**Tray panel:** a left click on the tray icon.

<img src="docs/screenshots/tray-panel.png" alt="The tray panel with the mode, temperatures and profile" width="360">

</details>

## Why it exists

A gaming laptop needs opposite things during a day: quiet and cool while you read, everything it has while you play. The switches for that are spread over Windows settings, the maker's app and separate tuning tools. RogControl puts them in one place and changes them for you.

- **One program, because the parts affect each other.** For example, Windows locks the power mode while energy saver is on, so energy saver has to go off *before* the switch to Turbo. Separate tools do not know about each other; two of them that control the same fans or charge limit fight over it.
- **It explains itself.** Automatic switching is only useful when you can see why it happened, so Home, Automation and the tray panel show the reason and what comes next.
- **Trying it is safe.** Dry run is on until you switch it off: you can look at everything, and the log shows what it *would* have done.
- **It gives back what it took.** **Settings, Undo** has one button that hands control back to Windows.

## How it works

Every few seconds (3 by default) RogControl goes through the same round:

```mermaid
flowchart LR
    read["<b>Read</b><br/>temperatures, load,<br/>battery, charger"] --> look["<b>Recognise</b><br/>battery, weak charger,<br/>game, heavy work"]
    look --> decide["<b>Decide</b><br/>your table in Automation,<br/>or the mode you picked"]
    decide --> dry{"Dry run?"}
    dry -- "on" --> log["Only write it<br/>in the log"]
    dry -- "off" --> apply["<b>Apply</b><br/>power mode, energy saver,<br/>refresh rate, keyboard light, fans, charge limit"]
    log --> show["<b>Show</b> the reason<br/>and what comes next"]
    apply --> show
    show --> read
```

1. **What is going on?** On battery or a weak charger comes first. Otherwise it looks for a running game (from your Steam library and the usual game folders, or noticed by its load), heavy work such as rendering, or a high CPU or GPU load.
2. **What should happen?** The table in Automation says. A mode you pick by hand (Silent, Balanced or Turbo) always wins, until you press Auto again.
3. **Not too nervous.** Turbo starts about 12 seconds after a game or load begins; the way back waits 2 minutes, so a loading screen does not switch the laptop back and forth. Both times can be changed. Unplugging the charger or picking a mode by hand counts at once.
4. **How it reaches the hardware.** Windows settings go through Windows. Fans, charge limit and GPU mode go through the ASUS driver that ASUS' own software uses. CPU temperature, undervolt and AMD power limits go through PawnIO, a signed driver.

**Safety, in short:** when RogControl drives the fans, they go to 100% at the safety temperature whatever the curve says; fan writes stay locked until a self-test passes; an undervolt is never positive and waits 5 minutes after a start; the GPU undervolt curve never gives a clock more voltage than from the factory; and if the PC goes down with one active, the crash guard stops applying it until you say so (a graphics driver blue screen gets one free pass, except with raised GPU clocks, a GPU curve or a raised GPU power limit).

The parts of the program and how they connect are under [How it fits together](#how-it-fits-together).

## FAQ

<details>
<summary><b>I installed it and nothing changes. Is it broken?</b></summary>

No, **Dry run** is on. Switch it off at the bottom left of the window. Until then RogControl only writes `[DRYRUN]` lines into the log (Settings, When something is wrong).
</details>

<details>
<summary><b>Does it work on my laptop?</b></summary>

It is made for the ASUS ROG Strix G16 (G614PW) with a Ryzen 9 8940HX. On other laptops it checks at every start what the hardware has and hides the rest, but nobody has tried that on a real one yet. Fan curves and function keys need an ASUS laptop; Lenovo, HP, Dell, Alienware, MSI, Gigabyte and Acer laptops have their own, smaller set ([Other laptop brands](#other-laptop-brands-experimental)). Undervolt and CPU power limits need an AMD Ryzen or an Intel Core processor that RogControl knows. **Settings, App, What this laptop supports** shows what was found.
</details>

<details>
<summary><b>Can I use it on an Intel processor?</b></summary>

Yes, with a smaller set: power limits (PL1 and PL2) for Core processors from the 4th generation to Core Ultra 200, and an undervolt up to the 14th generation. Many laptops lock the undervolt in the BIOS; RogControl then says so. The core tests and chip quality need an AMD processor. Nobody has tried it on a real Intel PC yet.
</details>

<details>
<summary><b>Does it work on a desktop?</b></summary>

Yes. RogControl leaves out what a desktop does not have (battery, charger, lid, ASUS laptop keys and fans) and offers what it has: the modes, sensors, processor tuning, and the power limit and clocks of an NVIDIA card. It recognises a desktop by what Windows reports, by its missing lid and battery; a UPS does not turn it into a laptop. The case and processor fans stay with the main board. Nobody has tried it on a real desktop yet.
</details>

<details>
<summary><b>Do I have to remove Armoury Crate or G-Helper?</b></summary>

You do not have to remove them, but do not let two programs control the same thing. Close the other one, or turn off its power mode, fan and charge limit control. Keep the ASUS System Control Interface installed: RogControl needs its driver.
</details>

<details>
<summary><b>How is it different from G-Helper?</b></summary>

G-Helper supports many more ASUS models and has been used by far more people. If you want something proven, use it. RogControl learned its ASUS commands from it, and adds the situation table, automatic energy saver switching, a per-core Curve Optimizer with an automatic stability test, and recordings. See [CREDITS.md](CREDITS.md).
</details>

<details>
<summary><b>Why does it need administrator rights and a driver?</b></summary>

Windows allows changes to power plans, firmware settings and the processor only to administrators. PawnIO is the signed driver that reads the CPU temperature and talks to the processor. Without it RogControl still starts, but has no CPU temperature, no linked fans, no undervolt and no AMD power limits.
</details>

<details>
<summary><b>Can undervolting damage my laptop?</b></summary>

RogControl only lowers the voltage, it never raises it. The real risk is a crash or freeze, which can cost you unsaved work. Start with -5 to -10, test for a day, and go down in small steps. The CPU forgets the values at every restart. There is no warranty, see [License](#license).
</details>

<details>
<summary><b>Why did it switch to Turbo when I was not playing?</b></summary>

Home says why. Usually it is heavy work or a load above the limit. Installations and updates do not cause it; if one does, add its program to the installation list. The lists and limits are in **Automation, How a situation is recognised**. To stop it for now, pick Silent or Balanced by hand.
</details>

<details>
<summary><b>My game was not recognised.</b></summary>

Games are found in your Steam library and the usual store folders. Any other game is noticed after about a minute when it uses 40 % of the GPU, or 25 % of the processor while it draws, and is remembered from then on. A light game in a folder of its own needs a hand: add its folder or program name in **Automation, How a situation is recognised, Which programs are games**.

**Something that is not a game counts as one?** Press **Not a game** in **Programs noticed by their load**, or add its name to the ignored programs.
</details>

<details>
<summary><b>What happens when I close it?</b></summary>

The X hides it in the tray and it keeps working. **Exit** in the tray menu ends it and puts back what RogControl changed for as long as it runs: your own CPU boost and CPU limits in Windows, the refresh rate from before its first change (unless you chose another one since), normal display colours, energy saver, the NVIDIA GPU on after Eco (not in dry run), the fans to the laptop's own control, the Windows power mode from before its first change (unless you chose another one since), and the ASUS firmware mode if RogControl set it (Balanced when the laptop does not say reliably which one it had, as on the G614PW). Windows can refuse the power mode while energy saver is on; the log says so, and RogControl tries again the next time it ends. The charge limit stays as it is. An undervolt or power limits already sent stay until Windows restarts, so use **Settings, Undo** first if you want those gone as well (power limits need the restart).
</details>

<details>
<summary><b>Windows SmartScreen warns about the setup.</b></summary>

The setup is not signed with a paid certificate. Choose **More info**, **Run anyway**. Each release also has a `.sha256` file, so you can check that the download is complete and unchanged.
</details>

<details>
<summary><b>Does it send data anywhere?</b></summary>

There is no account and no telemetry. It goes online for updates: winget looks for .NET and PawnIO updates once a day (can be switched off), and GitHub is asked for a new RogControl only if you turn that on or press **Check now**. y-cruncher is downloaded only when you ask for it. Settings, logs and recordings stay in `%ProgramData%\RogControl`.
</details>

<details>
<summary><b>How do I remove it cleanly?</b></summary>

Press **Hand control back to Windows** (Settings, Undo), then uninstall it in Windows Settings, Apps, Installed apps.
</details>

## Requirements
- An **AMD Ryzen** processor for everything (made for the Ryzen 9 8940HX of the G614PW): Curve Optimizer and its test, power limits, chip quality and the y-cruncher download. Tuning is offered for Ryzen 3000 to 9000; first and second generation Ryzen and Threadripper get none.
- On an **Intel Core** processor: power limits (4th generation to Core Ultra 200) and an undervolt (4th to 14th generation).
- Any other processor works too, with modes and sensors only. RogControl never sends tuning to a processor it does not know.
- Windows 10 or 11 with **winget** (the 'App Installer' from the Microsoft Store, built into Windows 11). The app asks for administrator rights.
- The **.NET 10 Desktop Runtime** and the **PawnIO driver** are installed for you: `RogControl.exe` is a small starter (on .NET Framework 4.8, which every Windows already has) that installs what is missing with winget before it starts the app. While RogControl runs it asks winget once a day whether there are updates; the starter installs them at the next start, so no start is held up. To install them yourself: `winget install Microsoft.DotNet.DesktopRuntime.10` and `winget install namazso.PawnIO`. Building needs the .NET 10 SDK.
- Without **PawnIO** (https://pawnio.eu) there is no CPU temperature (so linked fans stay off), no undervolt and no processor power limits.
- An NVIDIA driver for GPU load and temperature.
- MyASUS / ASUS System Control Interface for charge limit and fan features. Armoury Crate can fight RogControl over power mode, fans and charge limit, so close it or turn off its charge control while you test.

## Install and update
1. Download `RogControl-Setup.exe` from the Releases page and run it. It installs RogControl to `C:\Program Files\RogControl` (always there, because only administrators can change files in it), adds a Start menu entry and, if you want, a desktop icon. The setup is in English or Slovak, like Windows. It is not signed with a paid certificate, so Windows SmartScreen may warn: choose **More info**, **Run anyway**.
   - **Moving from an unzipped copy:** close it first (right-click the tray icon, **Exit**), then run the setup. Settings and profiles are kept, because they are in `%ProgramData%\RogControl`. If you use Start with Windows, start the installed RogControl once with dry run off, so that it points to the new folder; then the old folder can go.
   - **Uninstall** in Windows Settings, Apps, Installed apps. It removes the program, the shortcuts and the autostart task, and asks whether to delete the settings too (No by default). Use **Hand control back to Windows** (Settings, Undo) before you uninstall.
   - **Without the setup:** download `RogControl.zip`, unzip it to `C:\Program Files\RogControl` (recommended: only administrators can change files there), or at least to a folder of its own; not straight into Downloads or a folder with other programs, because an update replaces the folder's contents. RogControl runs as administrator, so the starter locks a folder of its own that other programs could change (only administrators may write) and warns when it cannot. Start `RogControl.exe` (not `RogControl.App.exe`). The first start installs the .NET 10 Desktop Runtime and PawnIO with winget if they are missing; a small window shows what is being installed.
2. Updates: **Settings, Updates, Check now** works right after the install. To check by itself, open **Update settings**, choose how often, and press **Save update settings**. The access token can stay empty; it is only needed if you point RogControl at a private repository. The token box hides what you type.
3. **Check now** looks at the latest release. **Install update** downloads it, checks the checksum (and the signature, once the version carries a release key; see Publishing a release), closes RogControl, keeps your old version in `<folder>.previous`, copies the new files and starts it again through `RogControl.exe`, which first installs anything the new version needs (for example a newer .NET). Nothing is downloaded or installed while dry run is on; switching it on during a download stops the update. An automatic install waits while a game, heavy work, an installation, a core or GPU test or a full-screen program runs, and is tried again after 15 minutes; **Install update** does not wait. Pre-release versions are never offered.
4. **Prerequisites** (Settings, Updates) shows the .NET and PawnIO versions, the last winget check and updates waiting for the next start. **Look for updates now** asks winget at once; **Install updates now** restarts RogControl through the starter and installs them. Dry run does not apply to prerequisites, because they change no laptop setting.

**Updating from version 18 or older (.NET 8):** use Install update as usual. The old updater starts `RogControl.exe`, which is now the starter, so the .NET 10 Desktop Runtime is installed with winget before the new version starts. If winget cannot install it, the starter says so and shows the command to run; the previous version stays in `<folder>.previous`.

If you use a token, it is stored as plain text in `settings.json`, so use one that can only read.

## What it does

The logo is a dial in the colours of the three modes: Silent blue, Balanced green, Turbo orange. It is used for the program files, the setup, the window, the taskbar, the tray icon and the starter.

The menu on the left has six places. Each setting is in one place only.

| Place | What is there |
|---|---|
| **Home** | The running mode, why it runs and what comes next, the mode buttons, temperatures of the last 30 minutes, CPU, GPU, fans, battery and screen |
| **Automation** | What the laptop does in each situation, what each mode does, how a situation is recognised, what games get |
| **Tuning** | Fans, Processor (undervolt and power limits), NVIDIA GPU (power, clocks, undervolt curve and, on RTX 50 laptops, a raised power limit), Core tests, Safety (start delay and crash guard) |
| **Laptop** | Screen and graphics, Battery and sleep, Keyboard, Memory (cleaning), System (lights and sound, ASUS services). On a desktop it is called **This PC** and has one tab, Sleep and keyboard, instead of two |
| **History** | Graphs and recordings, power saved, CPU cores |
| **Settings** | App, Profiles, Updates, When something is wrong, Undo |

The bottom of the menu always shows the running mode, **Keep awake** and the **Dry run** switch (switching it off asks first). The **search box** at the top (Ctrl+F) finds any setting, button or fold-out by its text: pick a result with the mouse or the arrow keys and Enter, and RogControl opens its page and the fold-outs around it and marks it for a moment. Everything works with the keyboard; a light ring shows where you are.

**Changes and Apply:** most settings wait until you apply them. A bar at the bottom lists each change with the old and the new value; **Apply** writes them (in dry run it is called **Save**) and **Discard** puts the old values back. Only what you changed is written, so a value RogControl changed itself meanwhile, for example a safety switch-off, is not overwritten. These act at once and say so: mode buttons, fan response, function keys, display colours, variable refresh rate, local dimming, GPU mode, 'Games use the NVIDIA GPU', start delay and crash guard, recording and language. Applying a Curve Optimizer value only saves it; it is sent with its own button, so a crash-prone value is never sent along with something else. An **Experimental** tag marks what has not been confirmed on real laptops.

Cards show the main settings first; settings most people never change are in fold-outs. Safety warnings are never folded away. Buttons that reset or delete have a red outline.

### Current values
Settings that change something outside RogControl say what is in use now, on a line that starts with **Now:** or in the **Now** column of Automation. It comes from Windows, the firmware, the processor or the graphics driver, so it also shows what Armoury Crate or another program has set. It is read only while you look at it, also in dry run, and nothing is written.

Some values cannot be read. The keyboard does not report its colour, and the NVIDIA driver does not report its core clock limit; there RogControl says so and shows what it last sent. The NVIDIA clock offsets appear only while the GPU works, because asking would wake it. The Curve Optimizer offsets use a reply format that has not been verified on this laptop.

### Home
The panel at the top has the colour of the running mode: Silent blue, Balanced green, Turbo orange. The graph shows the CPU and GPU temperature with the mode that ran as a band underneath; point at it for the values. When the PC went down with an undervolt or power limits on, a warning here leads to Tuning, Safety.

### Tray icon
A left click opens a small panel with the mode, temperatures, fans, profile, function keys, memory kept by Windows with **Clean now**, keep awake, and energy saver. A double click opens the window. A right click opens the menu: Open, the four modes, Profile, Function keys, Energy saver, Keep awake, Dry run, **Tools** (Re-apply settings, Reset CPU boost, Run diagnostics) and Exit.

### Profiles
Save all settings (power, fans, battery, display, keyboard, undervolt, power limits, display colour) as a named profile in Settings, Profiles, and switch profiles there, at the top of the window or from the tray. A profile is loaded (after a confirmation) only when you close the list on another profile, or press Enter; moving through it with the arrow keys loads nothing. **Delete a profile** lists every saved profile. When the current settings differ from the active profile, the window and the tray menu say so and name what changed (for example fans or power limits); **Save changes** writes them into the profile. Dry run, the undervolt risk box, the crash guard and its start-up delay, start with Windows, the Steam folder, the extra game folders, the language and the update settings are never changed by a profile, and the update token is not stored in profile files. A profile remembers the PC it was saved on: on another PC, fan curves, undervolt, clocks, power limits and the charge limit are left out, with a message. Profiles saved before this was added count as saved on the PC you load them on, so save them again before you copy them.

### Automation
**Hardware check:** at every start RogControl reads what the laptop and the main screen can do and hides settings, whole tabs, tray items and graphs for parts that are not there (all ASUS parts on a PC of another maker, undervolt on an unsupported processor, third fan, local dimming, overdrive, GPU mode switch, Eco, NVIDIA, firmware mode, keyboard lighting and more). A part that cannot be checked stays visible, saved values are never changed, and nothing is written. The result is in Settings, App, under **What this laptop supports** (with the processor, its P-cores and E-cores, and the graphics), with a **Check again** button. The screen is checked again when you connect or change one.

**Auto, Silent, Balanced, Turbo:** the buttons on Home and in the tray panel. Silent, Balanced and Turbo picked by hand always apply. Auto follows the table in Automation, which has one column per situation (on battery, weak charger, everyday, gaming, heavy work) and one row each for the power mode, the refresh rate, energy saver and the keyboard light. The switch in front of a row turns that part on or off. Switching the power mode row off returns to Auto and puts back the Windows values (boost, CPU limits, the Windows power mode and ASUS firmware mode from before, NVIDIA GPU) once.

**Keyboard light** (off by default, only with an ASUS keyboard): a level for each situation, Off, Low, Medium, Full or Don't change. RogControl sends it once when the situation changes, so a level you set with the keyboard's own keys stays until then. A game on battery keeps the light of the battery column. While the row is on, the level in Laptop, Keyboard is not used. If Automation switched the light off, it comes on again when you switch the row off or close RogControl.

**What each mode does:** CPU boost, the Windows power mode, optionally the ASUS firmware mode (experimental, off by default) and Eco (NVIDIA GPU off in Silent). In the fold-out: Windows CPU limits (optional, off by default), which cap the maximum processor state and set the energy preference; your own values come back when you switch them off, switch dry run on or close RogControl. They do not touch the CPU power limits in Tuning.

**CPU boost, explained:** the fold-out **What each CPU boost choice does** under that table says what Disabled, Enabled, Aggressive and the two efficient choices make Windows ask for (documented by Microsoft), what you can expect from each, and what they cost on another ROG laptop (published measurements). On processors with CPPC, such as current Ryzen, Efficient enabled is the same as Enabled and Efficient aggressive the same as Aggressive. **Compare on this PC** (Tuning, Core tests, the card CPU boost comparison) runs the same load with all five choices, in about 6 to 10 minutes, and lists the time of a short task, the clocks, speed, power, temperature and fan speed of each. It needs the charger and dry run off, does not run while a game runs, and puts your boost values back afterwards, also after a crash.

**Highest CPU clock and core parking** (like Universal x86 Tuning Utility, unchanged by default): each mode can have its own highest clock, and in the fold-out the share of cores Windows keeps awake at least and uses at most. They are settings of the active Windows power plan. RogControl saves the values it finds before its first change and puts them back when you choose **Don't change**, close RogControl or use **Hand control back to Windows**.

**Games on one part of the processor** (off by default): on a processor with several CCDs, detected games can stay on the one you choose, so their threads share one cache. Windows then prefers those cores; it is not a hard lock. Some games run smoother this way, others slower, so compare with the FPS counter.

**Games** are found in your Steam library, in the folders of the usual stores on any drive, in extra folders, or listed by hand. Launchers and services there do not count.

**Programs noticed by their load** (on by default): a program on no list counts as a game when it uses at least 40 % of the GPU, or 25 % of the processor while it also draws, for most of a minute and is in the front window. It is remembered, and from its next start on it counts at once and gets the refresh rate for games. **Not a game** takes it off again. Any other program at these limits is heavy work, only while it works and for a minute after. It is remembered too: from then on about 20 seconds of load are enough, and **Not heavy work** takes it off again. Programs in folders for temporary files are not remembered. On battery, or in Silent picked by hand, it changes nothing. Browsers, video players, calls, launchers, archivers and Windows itself never count. RogControl reads the numbers behind the Task Manager about every 10 seconds.

**Refresh rate:** the table offers only the rates of the main screen; a saved rate it does not have shows as the one used instead. RogControl sets it once when the situation changes; if a game, the graphics software or you change it afterwards, it is left alone until the situation changes again (or after sleep, a settings change or a dry run change). It is never changed while a full-screen game uses its own display mode. The rate from before RogControl's first change comes back when you switch the row off, switch dry run on or close RogControl, unless you chose another rate since.

When the laptop does not report the charger's wattage, the charger counts as weak if the battery keeps losing charge while plugged in: 3 points, counted from 5 points below the charge limit (or below full). A battery that is held at the limit gives a little power now and then with any charger, so that does not count. The charger counts as strong again once the lost charge is back. A charger found weak this way stays weak while updates and installations run, so the refresh rate does not go back and forth. In Ultimate mode a weak charger does not change the refresh rate at all; games and unplugging still do. A game gets its rate at once; every other change waits until the new situation has lasted 30 seconds. Alt+Tab does not change the rate: a game that was full screen before RogControl could set its rate keeps the one it started with.

Auto switches by itself: battery or a weak charger means Silent, a detected game or sustained load means Turbo, otherwise your idle profile. A profile sets CPU boost, the Windows power mode and optionally the ASUS firmware mode (experimental, off by default). With **Energy saver** on in the table, energy saver is on whenever nothing heavy runs: a few minutes (default 2) after a game or heavy work ends, and after RogControl starts. It goes off as soon as a game starts, a benchmark, rendering, encoding or stress-test app from the heavy-work list runs (Cinebench, 3DMark, Blender, HandBrake, DaVinci Resolve, Premiere, OCCT, Prime95 and more; editable, `*` matches the start of a name), or the smoothed CPU or GPU load stays above 50% (adjustable). It is also off whenever Auto (or you) chose Turbo, because energy saver would hold the power mode at Best power efficiency. Heavy work also makes Auto use Turbo, like a game, but keeps the normal refresh rate. **Installations and updates** do not switch to Turbo (on by default): while one works, Auto ignores the processor load and stays in your everyday mode, and energy saver stays off so it does not lag. A game, heavy work or graphics load still means Turbo. The list has installers (`setup`, `*installer*`, `msiexec`, `unins*` and more), Windows Update (`TiWorker`, `TrustedInstaller`, `MoUsoCoreWorker`), winget, updaters and the game stores (Steam, Epic, Battle.net, GOG Galaxy; these count only by disk and network use). Because installer services stay loaded long after they finish, one counts only while it works (5% of one CPU core or 2 MB/s of disk I/O) and for one minute after. They do not start a statistics recording. The list is editable (`x*` starts with, `*x` ends with, `*x*` contains). RogControl sets the power plan's energy saver threshold to 100% (Windows then keeps energy saver on all the time, plugged in and on battery; 0% while gaming) and turns on the Energy saver switch in Quick Settings at once. Optionally it also turns off transparency and animation effects and gives your own values back afterwards. 'Only in Silent' restricts it to the Silent profile. Switching energy saver by hand is respected until the next game starts or ends. Plugged in this needs Windows 11 24H2 or later. While a game runs, Silent uses the Turbo settings (unless you turn that off), and Eco mode keeps the NVIDIA GPU on. RogControl remembers your original boost values and restores them when it exits. On a laptop without a separate graphics card a charger of 45 W or more is not weak, also over USB-C.

### Battery
Health, capacity and cycle count, plus a charge limit written the same way G-Helper does it. With the limit switched off, RogControl leaves the firmware value alone (a limit set in MyASUS stays), except that it lifts a limit it set itself earlier in the session (also while dry run is on). With a delay set, the limit starts that long after you plug in; a laptop that is plugged in already when RogControl starts gets it at once. A battery write self-test must pass first unless you bypass it. A low-wattage charger is detected from the battery driver, the ASUS USB-C flag, or battery drain while plugged in.

### Fans (experimental)
CPU, GPU and optional mid fan follow max(CPU, GPU temperature) with curves you edit. Writing to firmware is off by default and gated behind a self-test. The Fan curves card has a graph of each curve: drag a point, or Tab into the graph and use the arrow keys; double-click adds a point and Delete removes one. It shows the safety temperature and the temperature the curve follows now. The text box beside it stays, because it is faster for exact values (one `temp,percent` per line), and shows the chosen fan; the graph and the text follow each other. The **Fan response** card sets how many seconds the temperature is averaged (default 6, like G-Helper), how fast fans spin up and down, and the jump when temperature rises quickly. The safety temperature always forces 100%. While linked fans are on, the card warns about a CPU or GPU curve that gives under 25% at 80 °C, is still stopped at 70 °C, or slows down while it gets hotter: the fans then start fully only at the safety temperature. It is only a warning; you can still apply the curve.

### Other laptop brands (experimental)
Every maker's firmware speaks its own language. RogControl uses what open-source projects found out about it ([CREDITS](CREDITS.md)). **No model has been confirmed with RogControl yet.** Fan speeds show by themselves, because reading changes nothing. Everything else needs the tick **Let RogControl control this laptop** (Tuning, Fans) and dry run off.

| Brand | Fan speeds | Power mode follows RogControl | Fans at full speed | Battery limit |
|---|---|---|---|---|
| Lenovo | Legion, LOQ, IdeaPad Gaming | the same models | models that report it | conservation mode, where Lenovo's energy driver is installed |
| HP | Omen, Victus, some others | Omen and Victus boards the Linux driver lists; other HP laptops with HP's thermal profiles | older Omen and Victus boards on that list | no |
| Dell, Alienware | G series, Alienware | 19 model names of the Linux driver, when the firmware lists the modes | yes | no |
| MSI | most gaming and creator models | 182 firmware versions listed by msi-ec | the same | the same, except three: 60, 80 or 100 % |
| Gigabyte | Aero, Aorus | Aero 15 (P75) | no | Aero and Aorus: 60, 80 or 100 % |
| Acer | Predator, Nitro, some Aspire | 12 Predator and Nitro models | 10 Predator and Nitro models | no |

- **Power mode:** sent only when RogControl changes its mode, so the laptop's own key keeps working. On battery, Turbo uses the laptop's balanced mode. The earlier mode comes back when you switch this off or close RogControl; where the laptop does not say which mode it was in, it gets its balanced one.
- **Fans at full speed** is a button and never comes on by itself. There are no fan curves for these brands: a wrong one could stop the fans.
- **Battery limit** (Laptop, Battery and sleep): the laptop keeps it by itself until you choose no limit.
- Gigabyte's functions appear only after Gigabyte's own software was installed once. Close the maker's own app, or both change the same settings.
- Keyboard lighting of these brands is not supported yet.

### Processor
One line at the top says whether the start delay is still running and whether the crash guard is on; **Open Safety** leads there. The Curve Optimizer and the power limits wait for **Apply** like everything else. **Send now** sends what is in use without waiting for the start delay.

- **Curve Optimizer** (experimental): the undervolt (PBO), sent directly to the CPU's SMU through PawnIO; no external tool is needed. Use one value for all cores or a value per core (grouped by CCD; **All cores -5** and **All cores +5** move every box, never above 0). Only zero or negative offsets are accepted, down to -50 (where UXTU stops), or down to -100 after you tick 'Allow offsets below -50' and confirm a warning: digits get a minus sign automatically and positive values are blocked. Values below -50 are sent as typed; the CPU may limit them itself, which 'Read values from the CPU' shows. The CPU forgets the values at every restart. **Send 0 to all cores now** undoes it immediately; **Fill every box with 0** only fills the per-core boxes. Per-core values are refused when Windows did not report the core layout clearly, so a value cannot reach the wrong core.
  Apply saves the values. They go to the processor when you press **Send now**, or by themselves after the start delay and after sleep when **Apply automatically at start** is ticked.
- **ASUS limits** (written through the ASUS ACPI interface, like G-Helper, with G-Helper's ranges): CPU sustained, slow-boost and fast-boost power (5–150 W), CPU temperature target (75–97 °C) and the CPU/GPU power sharing values. Limits must rise from sustained to slow to fast, otherwise nothing is sent.
- **CPU SMU limits** (like Universal x86 Tuning Utility): STAPM, slow and fast power, Tctl temperature, TDC and EDC current, capped at UXTU's highest preset for Dragon Range and Fire Range (125 W sustained and slow, 145 W fast, 95 °C, 150–240 A). The card shows the limits the CPU works with right now, read from its PM table like G-Helper does. Because this laptop's firmware already controls the CPU power, the SMU limits are hidden and not sent unless you tick 'show anyway' (G-Helper also uses only one of the two).
- **Desktop Ryzen** (3000, 5000, 7000 and 9000, experimental): one power limit (PPT), the currents TDC and EDC, and Tctl. They stop at UXTU's highest desktop preset for the model: 105 W and 142 A for models without X, 140 W and 190 A for X and X3D (X3D also at 85 °C), 170 W and 230 A for a Ryzen 9 X of the 3000 and 5000 series, 230 W and 310 A for one of the 7000 and 9000 series. The Curve Optimizer works from Ryzen 5000 on; Ryzen 3000 has none.
- **Intel** (experimental): **PL1** (sustained) and **PL2** (boost), up to UXTU's highest preset for the kind of processor or what the maker had set, and an **undervolt** in millivolts for the cores and the cache, 0 to -150 mV. A positive value is refused at every step. Each value is read back, so a lock in the BIOS is reported. Same risk box, start delay and crash guard as on AMD. No turbo ratios, voltage curve points or temperature offset. Core Ultra processors get power limits only.
- The limits have their own switch, are sent again every 5 minutes, wait for the start delay and stop after a suspected crash.

### NVIDIA GPU
Only shown with an NVIDIA GPU.

- **GPU power and temperature** (ASUS ACPI interface, like G-Helper): the GPU's extra TGP (the range is worked out like G-Helper: the NVIDIA maximum minus the base TGP minus 25 W; until the driver has told that maximum, for example in Eco, the value waits), Dynamic Boost (5–25 W) and the temperature target (75–87 °C). Its switch counts for the clock settings below too.
- **Power limit of a desktop card** (experimental, like Universal x86 Tuning Utility): inside the range the card's driver reports. Switched off, the card gets its own limit back. Not shown on laptops.
- **GPU core clock:** one choice, because the driver can only follow one: **Stock**, **Clock offset** or **Undervolt curve**. The core clock limit works with all three.
- **NVIDIA clocks** (as in G-Helper, through NVIDIA's driver): core clock limit (400–2995 MHz), core clock offset and memory clock offset. The upper ends depend on the GPU: +400 / +1000 MHz on an RTX 5080 or 5090, +300 / +500 on a 5070 Ti, 4080 or 4090, +250 / +500 on others; the lower ends are -250 / -500. Only clock speeds are sent, never a voltage. They are sent once, again after sleep and after Eco, and not every 5 minutes, because each write wakes a sleeping GPU. Switching one off sets it back to the default. A raised offset is only sent after you tick the box about its risk and while the crash guard is on. A graphics driver blue screen while an offset is raised counts as caused by it.
- **Undervolt curve** (experimental, GeForce RTX, not yet run on a real laptop): a graph of voltage against clock with a text box beside it, one `mV,MHz` per line, edited like the fan curves.
  1. Tick the box about the risk, then play or run something heavy for about a minute. RogControl reads the GPU's stock clocks while it works, because at rest the driver can report them about 200 MHz too low.
  2. Pick a suggested curve and start with **Careful** (up to 100 MHz above stock); **Medium** goes up to 175 and **Strong** up to 250 MHz. Play a demanding game for a few hours before you try the next one, and go one back after a crash. A suggestion covers the whole curve like MSI Afterburner, with a point for every voltage step of your GPU, up to its own highest clock. The raise is full where your GPU works under load and gets smaller towards both ends. For a cooler GPU choose a point and press **Flat after point**: the GPU then never uses a higher voltage. The three sizes come from error-checked scans of two other GPUs that [GpuCurveLab](https://github.com/Shadowjump/GpuCurveLab) publishes, so none is tested on yours. You can also press **Start from stock** (every step at its own clock) and raise the points yourself in small steps (15 MHz). The last point is the top: `875,2600` means at most 2600 MHz at 875 mV.
  3. Choose **Undervolt curve** and press Apply. Dry run must be off.

  Only clock offsets are written, never a voltage. A point below the stock curve changes nothing, so no clock ever needs more voltage than from the factory, and a step more than 400 MHz above stock is refused. The curve waits for the start delay and is not sent while the crash guard is off or a processor test runs. It is sent again after sleep and Eco, and switched off with a notice when it has disappeared from the driver, because that usually means the graphics driver restarted. Do not use MSI Afterburner at the same time. NVIDIA does not document these driver calls, so a driver update can stop them from working.

- **GPU power limit above factory** (experimental, RTX 50 laptops only): raises the highest power the NVIDIA driver allows, by 5 to 25 W. **It has never run on a real laptop.** More power means more heat and more load on the power circuits; it can damage the laptop and may void the warranty.
  1. Tick the box about the risk and press **Check this laptop**. RogControl reads the graphics BIOS from the driver and says whether it has the layout RogControl knows. Every other GPU is refused, also RTX 40 and older, and a BIOS that already allows more than 175 W.
  2. Choose a raise and press **Prepare**. The first raise is at most 10 W, each further one 5 W more than the last one you kept. RogControl shows what still has to be right first: charger, crash guard, **Start with Windows**, Standard instead of Ultimate, no undervolt curve or raised clock offset, and so on.
  3. **Restart** Windows (not Shut down, which does not load the driver again). The raise is now on trial.
  4. After 10 minutes at 80 % GPU load or more you can press **Keep**. If you do not, the next restart is back at factory.

  Nothing is flashed: RogControl writes three values (`romOverride00` to `romOverride02`) into the driver's registry key, and the driver applies them to its own copy of the BIOS when it starts. They are bound to the exact BIOS version. During the trial they are already deleted again, so a crash or freeze ends at factory by itself. A raise that was kept is checked at every start and taken back after a crash, a restart of the graphics driver, 90 °C for 30 seconds, a battery that drains on the charger, another BIOS version, a change by another program, or when you switch the crash guard or **Start with Windows** off. The check for a crash runs first at every start and does not need the graphics driver, so a driver that hangs does not keep the raise. **Back to factory** always works, also in dry run; the driver keeps the raise until Windows restarts.

  A raised limit does not promise more power in games: Dynamic Boost and the laptop maker's BIOS set the limit the GPU runs with. If Windows does not start any more, start it in safe mode and press **Back to factory** there, or delete the three values by hand in `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}`, in the numbered key of the NVIDIA GPU. The same helps when RogControl reports values it does not know: they can be its own from before, if its state file was lost. While a raise waits or is on trial, RogControl does not switch to Ultimate, where a failed driver would leave the screen black.

- **GPU test** (experimental, not yet run on a real laptop): loads the NVIDIA GPU and checks every number it calculates, because a too low voltage often gives wrong numbers before it crashes anything. It tests what is active: stock, a clock offset or the curve. The load changes between full and light, so more than one point of a curve is used.
  - **Quick test** (3 minutes) and **Long test** (20 minutes) run on their own and also show clock, voltage, power and temperature flat out, compared with your last test at stock.
  - **Check beside a game or benchmark** takes about 15 % of the GPU and checks while your game or a benchmark draws. The test on its own only calculates, so do this too before you trust a curve. Unigine Superposition, 3DMark (Steel Nomad) and FurMark 2 are linked there; they are not part of RogControl.
  - After a wrong number or a stopped driver, the curve and raised clock offsets are switched off. If the PC goes down, the list shows at the next start what was active. The test stops at 92 °C and needs the charger on a laptop.

### Core tests
The **Curve Optimizer test**, the single-core and all-core tests and chip quality.

- **Core statistics** (in History, CPU cores): per physical core the clock now, minimum, average and maximum, the hottest temperature (per CCD when there is no per-core sensor), average load and highest power. Every thread's load now, on average and at its highest is in the **Threads** fold-out. Collected from each sensor reading since RogControl started or since **Reset statistics**.
- **Chip quality**: read straight from the processor: each core's factory-fused 'highest performance' value (CPPC, MSR 0xC00102B0, the value AMD's preferred-core order and Linux's amd-pstate use), the chip rank, the estimated maximum boost clock, side by side with Windows' preferred order, the single-core test clock and the Curve Optimizer result. The SMU's fused factory limits are shown as raw values (format not verified).
- **Preferred cores**: a column in Core statistics and Chip quality. It is the order Windows uses to put work on the fastest cores (CPPC preferred cores from the firmware, read from Windows' CPU sets or the System log). Ryzen Master's 'best core' stars are a different ranking.
- **Single-core boost test**: a light load on one core at a time records the clock each core holds and ranks them. **All-core test**: every thread runs checked calculations, which shows the all-core clock, temperatures and power and finds cores that calculate wrongly. Neither writes anything to the CPU.
- **Curve Optimizer test** (experimental, needs dry run off, the undervolt risk box and the crash guard): finds the lowest stable Curve Optimizer value per core the way CoreCycler's automatic mode and 1usmus' Hydra do it. One core at a time runs a single-thread load at a more negative value while the others stay at values that passed, or at 0 when nothing passed yet. A start value from your settings is tested itself before lower ones. A step fails on a wrong result, a WHEA hardware error, a stalled core or a freeze/restart; the core then gets its last passed value plus a safety margin. You choose the minutes per core and step, the step size, the margin, the lowest value to try, whether to start at 0 or at your settings, and the load: RogControl's built-in load (light, AVX-512/AVX2, cache and burst phases with idle pauses, every result checked) or y-cruncher's stress test (**Download y-cruncher** in the 'Test load' fold-out gets the latest release from its author's GitHub page, checks its SHA-256, unpacks it to `%ProgramData%\RogControl\y-cruncher` and picks the binary for this processor; or pick a binary you already have). With **Use the factory ranking of the cores** the best quarter of the cores (CPPC) goes down in half steps, because they often take less undervolt than the others; the ranking is only a hint, the tests decide. With **Check every result once more** each result is tested at the end with short bursts from idle, twice as long on the best cores, and its speed is compared with 0; a core that fails or is more than 2% slower gets a value 2 points less negative and is checked again. Both are on by default. After a test with the final check, or with **Compare power and heat with 0**, the same load runs at 0, with all results active and at 0 again, on a few cores and on every core. The card then shows how much power, temperature, clock, speed and fan changed, and the power needed for the same work, because at a power limit the watts stay the same and the clock rises instead. If the PC crashes while all results are active together, every result becomes 2 points less negative and **Continue** checks them again. You can also only check the start values once (pass or fail per core). The value under test is saved before it is sent, so after a crash RogControl marks it as failed, whatever Windows recorded as the cause, and waits for **Continue**. If only RogControl closed during a step (or you logged off), every core is set back to 0 at the next start, also in dry run, because that undoes the test's own values. The test does not start while a crash is suspected, except **Continue** after its own crash. Sleep, a CPU at 100 °C, or switching dry run on, or the risk box or the crash guard off, stops the test, also during a step; **Continue** goes on. When the test ends or stops, your own values are put back, or 0 (always 0 in dry run). Cores that reach the lowest value to try without any error are marked; **Test these cores further** goes on with just those cores down to a lower value (below -50 only with 'Allow offsets below -50'). Only processor WHEA errors (18, 19) count, not PCI Express ones from the GPU or SSD. **Use these results** puts the values into the per-core Curve Optimizer settings (0 for a core that failed even at its start value); they are sent only when you apply them in the Curve Optimizer card above the test.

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
    Step --> Step: final check of every result, 2 points less negative after a failure
    Step --> Finished: every core done and checked, then compared with 0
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

### Safety
The start delay and the crash guard for everything in Tuning.

How many minutes after the PC starts the undervolt and power limits are applied (default 5). If the PC went down while they were active, the **crash guard** stops applying them automatically until you answer, so a bad value cannot cause a crash loop. It reads what Windows recorded and says how likely your tuning is the cause: a processor hardware error or blue screen 0x101 or 0x124 points to the tuning; a graphics driver blue screen (0x116, 0x119) points to the GPU undervolt curve or a raised NVIDIA clock offset if one was active, and otherwise probably has another cause, so the values are applied again once, with a notice, unless there was another crash within 7 days; a freeze, a sudden restart or an empty battery leaves no reason and counts as unclear. Only what was active is held back. While the crash guard is on, nothing is sent when it cannot write its note to the disk, and a note it cannot read counts as a suspected crash. While an undervolt is active, RogControl also looks every 10 minutes for processor hardware errors in the Windows log and warns before a crash. While the GPU undervolt curve or a raised NVIDIA clock offset is active, it looks every minute whether Windows restarted the NVIDIA driver; if so, both are switched off and set back to stock, with a notice. It watches what RogControl really sent since Windows started (negative Curve Optimizer values, and power limits, which stay until Windows restarts). Closing RogControl, or a shut down that another program cancels, does not end the watch while values are active; at the next Windows start it checks the System log for how that session ended. A normal Windows shut down or restart is never taken for a crash.

### History
**CPU cores** has a tile per core with load, clock, temperature and its Windows CPU numbers, the threads (grouped by core or in Windows order like Task Manager), and the core statistics. A colour stripe marks the CCD.

**Graphs** shows what RogControl measures at every poll: temperatures (CPU, GPU, the fan control temperature), CPU clock (average and fastest core), load (CPU, GPU), power (CPU package, GPU) and fan speeds. The last hour is always kept in memory; choose how much to show (5 minutes to everything). Point at a graph to see its values in a small box beside the pointer, and every value at that moment, including each core's clock, temperature and load, the power mode and the game or heavy work that ran.

**FPS counter** (off by default) measures the average frames per second and the 1% low (the slowest 1% of the frames of the last 30 seconds) of a detected game. They go into the graphs and recordings, and can be shown over the game in a corner you choose. The numbers come from Windows' event tracing, as in PresentMon; nothing is put into the game. The display over the game works in borderless and windowed mode, not in exclusive full screen.

**Power saved** (experimental) shows before and after for light use, when full performance is not needed. **Compare now** measures Turbo, Balanced and Silent one after the other, each with your own settings, in about 5 to 10 minutes, and goes back to the mode from before. Leave the PC alone meanwhile; games and heavy work stop it. It needs dry run off. Plugged in, it compares the processor and the NVIDIA GPU. On battery it measures the whole laptop, screen included, and says how long a full battery would last. After the first comparison it also adds up what Silent saves in light use, as an estimate.

**Start recording** writes every sample to a CSV file until you stop it (a new file never overwrites an older one); **Save the last 30 minutes** saves what is in memory, handy right after a stutter or a crash of a game. You can also let RogControl record by itself while a game or heavy work runs; if you stop such a recording, it does not start again until the game or heavy work ends. Pick a recording under **Show** to see it again: **Play** replays it (1×, 5×, 20× or 60×), the slider or a click on a graph jumps to a moment. Recordings are in `%ProgramData%\RogControl\recordings` and open in Excel (numbers use a decimal point).

### Graphics
The **GPU mode** (MUX: Ultimate or Standard) with the **NVIDIA wake fallback**. How often the GPU sensors are read is in Settings, App.

- **Games use the NVIDIA GPU** (in Automation, Games; off by default): each game RogControl detects gets 'High performance' in Settings > System > Display > Graphics, the same per-app setting Windows writes. A game picks its GPU when it starts, so this counts from the game's next start. Other options in that Windows value are kept. If you change a game's setting in Windows afterwards, your choice stays. Switching it off, or **Hand control back to Windows**, puts back the values from before. Nothing is written while dry run is on.
- In **Standard** mode the laptop screen is always connected to the AMD GPU: the NVIDIA GPU renders the game and its frames are copied over. For a laptop screen driven only by the NVIDIA GPU (G-Sync, no copy), use **Ultimate** mode (restart needed).
- **Eco** waits 3 minutes after a game, heavy work or an installation ends before it switches the NVIDIA GPU off, so a game that restarts or a launcher that starts the next program does not switch it off and on. RogControl does not switch Eco or the MUX while a game runs. After a change of the GPU mode, Eco waits until Windows was restarted (**Restart**, not **Shut down**), because the laptop screen can still hang on the NVIDIA GPU until then. It also waits while a monitor is connected to the NVIDIA GPU, because that would go dark, and comes on by itself about half a minute after you unplug it; Automation shows why it waits. RogControl does not notice a monitor connected while the GPU is already off: it stays dark until you pick Balanced or Turbo. If a game started while the NVIDIA GPU was off, a notice says it uses the AMD graphics until it is restarted.
- **Before Eco switches the NVIDIA GPU off** (in Automation, both off by default): close the programs that use it (asked first, ended after 3 seconds, so unsaved work in them is lost; Windows' own programs are left alone) and stop NVIDIA's two services. The services start again a few seconds after the GPU is back on, when Eco was refused and when RogControl closes.
- The NVIDIA wake fallback counts any screen the NVIDIA GPU drives as healthy (for example when the main screen is a USB-C monitor on the AMD graphics).

### Screen and keyboard
Colour values can be typed in. **Local dimming** (Mini-LED) appears when the panel reports it, with panel overdrive. **Variable refresh rate** keeps the Windows switch on, and **G-Sync / GPU mode** switches the MUX between Ultimate (G-Sync on the built-in screen) and Standard; it needs a restart. The **NVIDIA wake fallback** (on by default) handles the black screen after sleep in Ultimate mode: when the NVIDIA driver does not come back within about a minute after a wake, or the Windows log shows that this caused the last restart, RogControl sets Standard mode so the AMD graphics drive the screen from the next start (optionally it restarts Windows at once). Games still run on the NVIDIA GPU in Standard; switch back to Ultimate with the button. **Function keys (F1-F12)** (a choice is used at once): choose plain F keys for games (hold Fn for volume, brightness and the other functions), the laptop functions without Fn, or leave it to the keyboard (Fn+Esc). RogControl sets the choice again at start, after sleep, after a profile load and when dry run is turned off; nothing is sent while dry run is on or when the choice is 'leave as it is' (the default). If the firmware has no Fn lock setting, the keyboard already sends plain F keys, so 'plain F keys' needs nothing, and 'laptop functions' is done in software like G-Helper does it: F1-F11 pressed without Ctrl, Alt, Shift or Win run F1 mute, F2/F3 keyboard backlight, F5 next power mode, F6 Print Screen, F7/F8 screen brightness, F9 display switch (Win+P) and F10 touchpad on or off; F4, F11 and F12 stay F keys. The software remapping never runs in dry run. The card's status line says which way is used (firmware, software or not available). Keyboard lighting has a colour wheel (under the colour box it fills), typed values, brightness, presets, recent colours and saved favourites. Nothing is sent to the keyboard while dry run is on; the saved colour is sent when you turn dry run off.

The keyboard card also sets the **animation speed** and switches the **backlight off** after a number of seconds without keyboard or mouse input, separately for plugged in and on battery (0 = never); the next input switches it on again.

**Special keys and touch pad** (used at once, not in dry run; only what the PC has is shown):
- **Win key**, on every PC: works normally, locked while a detected game runs, or always locked. Locked, its shortcuts do nothing either; Ctrl+Esc still opens Start.
- **Touch pad**, on every laptop with a Windows precision touch pad: on or off, following the touch pad key of the keyboard.
- **ROG key**, on ASUS laptops: open or hide RogControl, next power mode, screenshot, play or pause, or mute. The card shows when the key was pressed last, so you can check that yours is recognised. Armoury Crate reacts to it too while its services run.

### Memory
After you close a game or program, Windows keeps its files in memory, so it opens faster next time. Windows calls this **standby memory**. A lot of it is normal, because Windows gives it away when a program needs memory. Some games stutter when little memory is empty; then cleaning can help. What was cleaned loads more slowly once. Nothing is deleted from the drive.

- **The bar** shows how much memory programs use, how much Windows keeps, and how much is empty.
- **Clean now**, on the card and in the tray panel, removes what games and programs left, file by file. Windows' own files (the Windows folder, the page file, and what Windows and Microsoft's Store apps keep elsewhere), small files (below 1 MB), program code, anti-cheat programs and files a program has open stay.
- **After I close a game or a demanding program** (on by default): 2 minutes later, RogControl removes its files from memory and leaves the rest, also a game's anti-cheat. You can choose 1 to 60 minutes. When a game's folder is not known, the files of all games and programs are removed instead, but not Windows' own, and not while other work is running. When Windows does not let go of the files, they stay and the card says so.
- **Demanding programs** are found by what they do, not by name: any program that used at least 40% of a graphics card or 25% of the whole processor for a minute, such as a game, a render or a benchmark. A line on the card shows the ones that work now. After one closes, only files in its own folder are removed, not your projects elsewhere. This waits while a game RogControl detects runs, and up to 30 minutes longer while another demanding program is working or was in the last 5 minutes. While a demanding program runs, its files stay, also when it has been quiet for long. Windows' own programs, anti-cheat programs, installers and your ignored programs never count. RogControl looks about every 10 seconds while one of the switches here is on, and opens no program for it. Not yet tried on real Windows.
- **When I am away from the PC** (off by default): does what **Clean now** does after some minutes without mouse or keyboard, once per break, if empty memory is low. It waits during heavy work, installations, core tests, full-screen and demanding programs and while the GPU is working.
- **While I play** (experimental, off by default): if empty memory is low, removes files of other games and programs, at most every 15 minutes. A program that works the graphics card hard for a minute counts as a game here.
- **Windows' own files too** (off by default): Windows' own files are never cleaned unless you switch this on. Then everything Windows kept is removed once per break, after a time of its own (60 minutes without mouse or keyboard at first, 1 to 480), if empty memory is low, no game runs, nothing else is working, and every program that was demanding is closed. A browser that once worked hard for a minute holds it back until you close it. Games are noticed at once only while the power mode under Gaming in Automation is Turbo; otherwise only after they worked the graphics card or processor hard for a minute. Not yet tried on real Windows.
- **During a game** RogControl knows, and while a demanding program works, also **Clean now** removes only big files (from 4 MB) that belong to something else: other games, closed programs, downloads, videos and other folders on your drives. The game's folder, anti-cheat programs (BattlEye, Easy Anti-Cheat, EA AntiCheat, Riot Vanguard, FACEIT and others, wherever they are), Windows, drivers, saves, Steam Workshop mods, shaders and files a program has open stay. If Windows does not say where the game is, nothing is cleaned. RogControl works on the files only and does not open the game's process for it. Escape from Tarkov outside Steam is not found by itself: add `EscapeFromTarkov` under Automation, Which programs are games.
- There are no messages; each clean-up is a line on the card and in the log. In dry run nothing is cleaned.
- **What does Windows keep in memory?** (experimental) lists the games, programs and folders, with their biggest files. It reads the same Windows data as Sysinternals RAMMap, which Microsoft does not document, so a Windows update can break it; the card then says so.

If you only want this cleaner, there is a small separate app: [Memzerro](https://github.com/RileyRean/Memzerro). Both are meant to use the same code, the folder `StandbyCore`.

### System
G-Helper's extras, in Laptop. They act at once, change nothing until you use them, and only log in dry run. Each sits with the part of the laptop it belongs to.

- **Firmware settings** (each only when the firmware knows it): memory reserved for the AMD graphics (counts from the next restart) and optimal display brightness (off, on, or on battery only) in Screen and graphics; boot sound and status LEDs in System.
- **Keep awake** (bottom of the left menu, and in the tray): the PC does not fall asleep by itself. The screen may still switch off; **Screen on too** keeps it on as well. It works at once, also in dry run, because it changes no setting: it is a request to Windows that ends when you switch it off or close RogControl, and it is off after every start. The power button, the lid and Sleep in the Start menu still work. On battery, a laptop with Modern Standby ends the request 5 minutes after its own sleep time; that is a rule of Windows.
- **Sleep and lid** (Battery and sleep): keep running with the lid closed while plugged in with an external screen; no network during Modern Standby; no PCIe power saving while plugged in; hibernate after a time asleep on battery. These are settings of the active Windows power plan. RogControl saves the values it finds before its first change, and brings them back when you untick a box or use **Hand control back to Windows**. The lid action also comes back when RogControl closes.
- **ASUS services** (System): shows how many of the Armoury Crate and MyASUS background services run and stops or starts them all. Stopping also disables them, so they stay off after a restart; some Fn keys may stop working with them.

### Settings
- **App:** language, start with Windows, hide to tray, always on top, polling interval, how often the GPU is read, re-check interval.
- **Language / Jazyk**: English or Slovak (Slovenčina). It applies at once and is saved; profiles do not change it. The log, the Diagnostics report, values you typed and a few status lines and messages stay English (some until their next update or a restart of RogControl).
- **Start with Windows** creates a logon task that runs as administrator without a prompt. It starts `RogControl.Autostart.exe`, a small native program that removes .NET variables a normal user could set (`COR_`, `COMPlus_`, `DOTNET_`, `CORECLR_`) and then starts `RogControl.exe` from its own folder. An older task is created again at the next start. A local build without that file starts `RogControl.exe` directly, and the log warns about it.
- **Updates:** RogControl's own updates and the prerequisites (.NET, PawnIO) installed with winget.

### Undo
- **Hand control back to Windows** (Restore Windows values and stop automation) gives control back to Windows, with your own CPU limits, and the refresh rate, Windows power mode and ASUS firmware mode from before RogControl changed them (Balanced where the mode is not known), and turns off automatic power limits; a Curve Optimizer undervolt is set back to 0 and the NVIDIA GPU gets its stock curve back. It also turns off **Games use the NVIDIA GPU** and puts back the Windows graphics preferences RogControl wrote for games (this undo runs in dry run too, because it only undoes RogControl's own write). The crash guard's marker is kept when something RogControl sent is still active, and the report says why. **Reset Windows power plans** runs `powercfg /restoredefaultschemes`, which deletes custom plans.
- **Reset all settings** puts every setting back to its default (profiles and self-test results are kept). Curve Optimizer values RogControl sent are set back to 0 first; power limits already sent stay until Windows restarts.

### Self-test
**Settings, When something is wrong** has the self-test, the diagnostics and the log. The Self-test card checks administrator rights, sensors (CPU, GPU, package power, core and thread layout), CPU power settings, the Windows power mode, energy saver, the AMD SMU, the undervolt safety settings, games, battery, ASUS endpoints, fan curves, keyboard, the settings file, profiles and conflicting apps. The battery and fan write tests write to the firmware even in dry run, after asking.

### Diagnostics
The Diagnostics card below it and the tray menu produce a report: version and .NET, crashes of the last 14 days, power plan, CPU limits, energy saver, power limits, SMU and undervolt state, ASUS programs and services, and findings. There is also a live list of warnings and errors, and at the end of the page the log itself with the **Verbose log** switch (also saved in `%ProgramData%\RogControl\log.txt`).

## First run
1. Start `RogControl.exe` (it installs PawnIO and .NET if needed), keep dry run on, and look for `[DRYRUN]` lines in the log (Settings, When something is wrong).
2. Turn dry run off, press **Check boost in Windows** in Automation, and read the values.
3. Test the charge limit. Test fan writes last, with a stress test running and temperatures in view.
4. Undervolt: start with -5 to -10 all cores, run a stress test and normal use for a day, then go lower in small steps. Only turn on **Apply automatically at start** once a value has been stable.

## Troubleshooting
- **No CPU temperature:** PawnIO is missing or the app is not running as administrator.
- **Crashes:** run the Self-test or the Diagnostics report. Both list the PC's unexpected shut downs and blue screens (Windows System log) and RogControl's own crashes (Windows Application log and `crash-*.txt` next to the settings) of the last 14 days. An error in one part of the window no longer closes RogControl; it is logged and a crash file is written.
- **Crash after an undervolt:** after the restart the crash guard shows a warning on Home and in Tuning, Safety, with what Windows recorded, and does not apply the values. If you are not sure what it was, make the offsets less negative first, then press **I changed the values, apply again** or **It was something else, apply again**.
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
        views["Views built at start, arranged by Places<br/>Home, Automation, Tuning, Laptop, History, Settings,<br/>the bar for changes and the tray panel"]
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
    engine -- "GPU undervolt curve" --> gc["GpuCurveService"]
    views -- "SMU limits, PM table" --> smu
    views -- "Chip quality" --> cq["ChipQuality"]

    subgraph hw["Drivers and firmware"]
        pio1["PawnIO RyzenSMU module"]
        pio2["PawnIO AMDFamily17 module"]
        lhm["LibreHardwareMonitor<br/>on PawnIO"]
        acpi["ASUS ATKACPI driver<br/>AsusAcpi"]
        hid["Keyboard HID"]
        nv["NVIDIA driver<br/>NVAPI, nvidia-smi"]
        win["Windows<br/>powercfg, power API, display, registry"]
    end
    smu --> pio1
    gc -- "clock offset per voltage step" --> nv
    views -- "clock offsets and limit" --> nv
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

**Signed updates.** The workflow signs `RogControl.zip` into `RogControl.zip.sig` (ECDSA P-256) in a separate job that runs no packages or project code, when the secret `RELEASE_SIGNING_KEY` is set. A version that carries the public key checks the signature before it unpacks an update and refuses a missing or wrong one. One-time setup:
1. Run `pwsh -File tools\new-signing-key.ps1` on your own PC. It writes `release-signing-private.pem` and `release-signing-public.pem` (default folder `%USERPROFILE%\RogControl-signing-key`) and prints the next steps. Keep the private key secret and backed up offline.
2. In **Settings, Environments, release-signing** (create it if it is missing), choose **Selected branches and tags** and add the branch `main` and the tag `v*`. Then add the environment secret `RELEASE_SIGNING_KEY` with the content of the private key file. A repository secret of that name works too, but every workflow on every branch can read it; delete it when you use the environment.
3. Paste the public key into `Services/ReleaseKey.cs` (`PublicKeyPem`) and release a new version.
From the first version with a key, every later release must be signed: unsigned releases are refused. While the key is empty, updates are checked with SHA-256 only and the log says so once. To replace the key later, first ship one release that carries the new key but is still signed with the old one. The workflow warns in that release that the two keys differ; in any other release that warning means the secret or `ReleaseKey.cs` is wrong.

## Where things live
- All data (settings, profiles, recordings, logs, test results, y-cruncher) is in `%ProgramData%\RogControl`, which only administrators can change (recordings and the log can be read without administrator rights, for Excel and Explorer), so no other program can alter what the administrator-run RogControl does. Versions before 22 kept it in `%APPDATA%\RogControl`; `settings.json` and the profiles are copied over once at the first start (the old folder gets `moved-to-ProgramData.txt`). In the copies, dry run is switched on and the safety, start, update and path settings go back to their defaults (each one is logged), so set them again after that start.
- Settings: `%ProgramData%\RogControl\settings.json`
- Log: `%ProgramData%\RogControl\log.txt` (rotates at 5 MB). If the screen blinks, look for `Refresh rate` and `display change` at that time: each line says who changed the Hz and why
- Saved boost values: `boost-original.json` next to the settings
- Crash guard: `tuning-active.txt` next to the settings while values RogControl sent are active (also after RogControl closed, until Windows shuts down normally), and `tuning-crash.txt` after a suspected crash until you confirm in Tuning, Safety. The last 20 PC crashes with active values are in `tuning-history.json`. A `tuning-active.txt` that could not be read is kept as `tuning-active.txt.unread`.
- What RogControl still has to put back or wait for, next to the settings and removed when done: `windows-power-original.json` (your values of the Windows power plan), `eco-on.txt` (RogControl switched the NVIDIA GPU off), `display-original.txt` (refresh rate from before), `power-mode-original.json` and `asus-mode-original.json` (Windows power mode and ASUS firmware mode from before), `fans-taken.txt` (RogControl drives the fans), `mux-changed.json` (GPU mode changed, restart still to come)
- Stock clocks of the NVIDIA GPU, read under load for the undervolt curve: `gpu-stock-curve.json` next to the settings
- Results of the GPU test: `gpu-tests.json` next to the settings
- Profiles: `profiles\*.json` next to the settings
- RogControl crash details: `crash-*.txt` next to the settings (the last 10)
- Core test results and the Curve Optimizer test progress: `cpu-tests.json` next to the settings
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
