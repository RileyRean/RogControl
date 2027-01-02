# Changes

What changed in each version, newest first. The text of a version can be copied into its GitHub release.

## Next release

- **Heavy programs are added to a list by themselves.** A program noticed by its load that is no game, such as a render or a compiler, is now remembered like a game is. From then on it means Turbo in Auto after about 20 seconds of load instead of a minute. Open but idle it still changes nothing. **Automation, How a situation is recognised, Programs noticed by their load** lists these programs with a **Not heavy work** button. What works only during an installation, or from a folder for temporary files, is not remembered. Not run on a laptop yet.
- **Fixed, the Unreal Engine editor counted as a game** when it was installed by the Epic launcher, because it lies in the same folder as Epic's games. It switched Auto to Turbo and the screen to the refresh rate for games as long as it was open. Now it counts as heavy work, and only while it works hard.
- **Fixed, heavy work noticed by its load changed the keyboard light in Silent:** with Silent picked by hand it is meant to change nothing, but the keyboard got the light level for heavy work (only with the keyboard light in Automation switched on), and the table marked that column.
- **Fixed, an automatic update could interrupt the power comparison** (History, Power saved), which takes several minutes. It now waits for it, as it does for the core and GPU tests.
- **Fixed, a remembered game could turn into heavy work** when noticing games by their load was switched off and the game then ran. It now stays on the list as a game.
- **Fixed, both fans could stay at 100 %** when RogControl was closed while the fan test (Settings, When something is wrong) still asked whether you heard them. They now go back to normal when it closes, and an automatic update waits for the answer. Not run on a laptop yet.
- **NVIDIA limits after a restart of the graphics driver:** with only a raised power limit active, a core clock limit or a lowered offset was not sent again. Now it is. Not run on a laptop yet.

## 37.0.0

**Games and demanding programs are noticed by themselves** (learned from MetricLens; not run on a laptop yet)
- **Games no list knows:** a program that uses 40 % of the GPU for a minute in the front window, or 25 % of the processor while it also draws, counts as a game and is remembered. From its next start on it counts at once, however light it is. **Automation, How a situation is recognised, Programs noticed by their load** lists these games with a **Not a game** button, and has the limits and the switches (on by default).
- **Heavy work no list knows:** any other program at these limits, such as a render or a compiler, means Turbo in Auto while it works and for a minute after. It is not remembered. It changes nothing on battery or while you have picked Silent yourself, and the processor does not count during an installation. Switching off Turbo from GPU or CPU load also switches it off here.
- **More games are found by their folder**, on any drive: Epic, GOG, Xbox, Riot, Ubisoft, EA, Origin, Rockstar, Battle.net's games and Escape from Tarkov. Before, only Steam and three folders on C: were known.
- **Launchers, crash reporters and services in game folders** no longer count as a game: known ones by name, others when they have drawn nothing for two minutes. A game that is only minimised still counts.
- **No blink while you play:** a game noticed for the first time keeps the refresh rate it runs with. It gets the one for games from its next start on.

**Also**
- **The log says why the screen's Hz changed:** every change by RogControl has its reason in `log.txt`, such as "game: Space Engineers", "weak charger: battery drains while plugged in", settings that were applied or a wake from sleep, and what was going on before. Changes RogControl did not make (Windows, a game, the graphics driver or you) are logged too, also in dry run and with the refresh rate row off, and so are display changes that keep the rate. Not run on a laptop yet.
- **New, power saved in light use** (History, Power saved; experimental): **Compare now** measures how much power the PC needs in Turbo, Balanced and Silent while it has little to do, and shows before and after. Plugged in, it counts the processor and the NVIDIA GPU; on battery the whole laptop, with the time a full battery would last. From then on it adds up what Silent saves. Games and heavy work are left out. Not run on a laptop yet.
- **Fixed, the screen blinked now and then on a weak charger:** while an update or installation ran in the background, RogControl forgot that the charger is weak ("the battery drains while plugged in"). The refresh rate went from the weak charger's to the everyday one and about 80 seconds later back, and each change can make the screen blink. The keyboard light followed. A charger found weak now stays weak until the battery has charged again, you unplug it, start a game or heavy work, or switch the check off. Not run on a laptop yet.
- **Fixed, the normal charger counted as weak:** 20 seconds of battery drain were enough, and the charger then counted as weak until you unplugged it or a game started. But a battery that is full or held at the charge limit gives a little power now and then with any charger. Now the battery has to be 5 points below the charge limit (or below full) and lose 3 more points. The charger counts as strong again once that charge is back. A USB-C charger or a too low reported wattage still counts as weak at once. The log says when this changes, with the battery level and the limit. Not run on a laptop yet.
- **Ultimate mode, refresh rate:** a weak charger no longer changes the refresh rate there. Only games and unplugging do. Not run on a laptop yet.
- **No refresh rate change for something short:** a game still gets its rate at once, but every other change waits until the new situation has lasted 30 seconds. A launcher that closes and starts the game, or a charger that loses contact for a moment, no longer blinks the screen twice. Not run on a laptop yet.
- **Alt+Tab never changes the refresh rate** once a game has run for a minute. Before, a game that was full screen before RogControl noticed it got its rate at the first Alt+Tab, in the middle of playing. Now such a game keeps the rate it started with. Not run on a laptop yet.

## 36.0.0

Fixes from a full review of the functions and safeguards, a memory cleaner that notices demanding programs by itself and spares Windows' own files, and settings in better places. None of it has been run on a real laptop yet.

**New**
- **GPU power limit above factory** (Tuning, NVIDIA GPU; experimental, RTX 50 laptops only, off by default): raises the highest power the NVIDIA driver allows by 5 to 25 W. Nothing is flashed: the driver reads three registry values when Windows starts. The raise is on trial after the restart and ends at factory by itself unless you press **Keep** after 10 minutes under load; a crash, a driver restart, too much heat, a draining battery, or switching the crash guard or **Start with Windows** off take it back. It can damage the laptop, and a higher limit does not promise more power in games. **It has never run on a real laptop.**

**Tray panel**
- **The dry run switch is gone from the panel a left click on the tray icon opens,** because an accidental double click could hit it. Its place stays empty. Dry run is still in the left menu of the window and in the right-click menu of the tray icon.

**Slow clocks in a game**
- **Fixed, the ASUS mode when the fans go back to the firmware** (dry run switched on, RogControl closed, fan test ended): RogControl wrote back the mode the laptop reported. The G614PW reports 3 in every mode, so it got mode 3 instead of Turbo, Balanced or Silent. Now it gets the mode RogControl set last. In mode 3 a recorded game fell from 5.3 GHz and 80 W to 1 to 2 GHz and 22 W within 3 seconds, and stayed there. The fix is not yet tried on the laptop.
- **Fixed, energy saver was read as on when it was off:** Windows reports 2 for off, and RogControl counted that as on. It therefore left out the Windows power mode of every profile, Turbo included.
- **The log says when the processor is slow:** if every core stays below 2 GHz during a game, heavy work or graphics load, the log gets a line with the likely reason, the charger, energy saver, the power mode, temperature and power limits.
- **Fixed, game detection:** when Windows did not give a program's folder at the first look, RogControl never asked again and could miss a game until RogControl or the game was restarted.

**Every PC**
- **Settings follow the PC.** Desktops, laptops, gaming laptops and handhelds now show only what they have: tabs (Fans, Processor, NVIDIA GPU, Safety), tray items, readings, graphs, self-test rows and texts for missing parts are gone. A desktop is recognised by its lid and battery too, not only by what its firmware calls it. A graphics card taken out of a desktop no longer counts. Tried on simulated PCs only.
- **Fixed, chargers:** a laptop without a separate GPU no longer counts its normal USB-C or 45 W and stronger charger as weak, which kept Auto in Silent. A UPS on a desktop is never a weak charger.
- **Fixed, self-test on other PCs:** the battery and fan write tests are only for ASUS laptops. On a desktop with an ASUS main board they could have written to its firmware. RogControl also sends nothing to ASUS mice, keyboards or main boards of other PCs any more.
- **More processors:** power limits for Ryzen 4000 and 5000 laptop chips and 5000G; the right ranges for Ryzen 200 and Core 5, 7 and 9 names; the highest limit of the maker is remembered, so a lower limit of yours does not shrink the range after a restart. Processor tests no longer stop at once on Intel processors that normally run at 100 °C. On Intel processors with P-cores and E-cores the clock limit counts for both kinds.
- **The core test is hidden where the processor cannot take one offset per core** (6 and 12 cores). It used to fail at its first step.
- **Laptops of other makers:** the check is repeated when the laptop did not answer every call; Lenovo's full fan speed is offered only where the laptop lists it; Dell and Alienware models outside the list of the Linux driver show readings only; your own earlier mode comes back exactly.
- **Profiles know their PC:** one from another PC leaves out fan curves, undervolt, clocks, power limits and the charge limit, and says so. Your existing profiles work as before.
- **Steam** is found where it is installed when the folder in Automation does not exist. **Fn lock** follows G-Helper's list of ASUS models that work the other way round. **Diagnostics** names the laptop maker's own app when it may overwrite settings.

**What RogControl puts back**
- **Refresh rate:** Exit, **Hand control back to Windows** and switching the refresh rate row off bring back the rate from before RogControl's first change. Before, Exit set the highest rate. A rate you chose yourself in the meantime stays.
- **CPU limits in Windows** (maximum processor state and energy preference): your own values come back, also after a crash. Before, the ones set for Turbo stayed in Windows.
- **Dry run switched on, or a mode that leaves CPU boost alone:** your own boost values and CPU limits come back at once. Dry run also stops writes that are already on their way, and an update or y-cruncher download that is running.
- **Fans after a crash:** if RogControl ended without handing the fans back, it does so at the next start. When the firmware refuses to take them back, the report and the self-test say so, and fan writes stay locked after such a self-test.
- **Laptops of other makers:** when the laptop does not take its own power mode back, RogControl tries again.
- **Windows power mode:** Exit, switching the power manager off, dry run and **Hand control back to Windows** bring back the mode from before RogControl's first change, for plugged in and battery. Before, Exit left RogControl's mode and the others set Balanced. A mode you chose yourself in the meantime stays. While energy saver is on, Windows may refuse; the log says so. After a crash it comes back at the next start, also with the power manager off. Not run on a laptop yet.
- **ASUS firmware mode** (only if you let RogControl set it): goes back too. If the laptop does not say reliably which mode it had, like the G614PW, it gets Balanced. Not run on a laptop yet.
- **Exit:** an error in one step no longer keeps the others from putting things back.

**Screen and GPU**
- **Eco waits for the restart after a GPU mode change.** Until Windows was restarted, RogControl does not switch the NVIDIA GPU off, because the laptop screen can still hang on it.
- **Eco waits while a monitor is connected to the NVIDIA GPU,** which would go dark, and comes on by itself after you unplug it. Automation says why Eco waits. A monitor connected while the GPU is already off stays dark until you pick Balanced or Turbo. Not run on a laptop yet.
- **NVIDIA GPU left off by a crash in Silent** is switched on again when Silent ends. When the firmware refuses, RogControl keeps trying. A GPU that another program switched off is left alone.
- **NVIDIA wake fallback:** a second sleep shortly after a wake no longer spoils the check.
- **Display colours** are applied at start again, and kept, without opening their page.
- **Energy saver, 'Only in Silent':** it goes off before Silent ends, so Windows accepts the next power mode.

**Tuning**
- **Fixed, GPU extra power:** when the NVIDIA driver did not tell its power limit at start, for example in Eco, the general range up to 75 W stayed and could be sent. The value now waits until the real maximum is known, and the card says so. It also says when the laptop does not report the base power, without which the value cannot be sent. Driver maximums from 25 W count (before: from 50 W), so smaller GPUs get their real range.
- **Crash guard:** while it is on, nothing is sent when its note cannot be written to the disk. A note it cannot read counts as a suspected crash and asks you, instead of being ignored.
- **Curve Optimizer test:** a start value from your settings is tested itself before lower ones, and the other cores wait at 0 until they passed. A core that failed even at its start value gets 0 with **Use these results**. Switching dry run on, or the risk box or the crash guard off, stops the test during a step. When your values cannot be put back, every core goes to 0.
- **Going back to 0** works during the other core tests, and a profile without undervolt also takes back values sent before RogControl was restarted.
- **Power and temperature limits of the ASUS firmware** are checked once more right before they are sent; a value outside the range of your laptop model is refused.
- **Power limits, Send now** sends nothing while their switch is off or a processor test runs, and says so.
- **Weak fan curves get a warning** in the Fan curves card while you edit: under 25% at 80 °C, stopped at 70 °C, or slower while it gets hotter. You can still apply them. Not run on a laptop yet.
- **Safety temperature of the fans:** the field takes 60 to 95 °C, the range that was already used. It accepted up to 105 before.

**Battery, tray and updates**
- **Charge limit:** a laptop that is plugged in already when RogControl starts gets its limit at once. Before, every start or update let it charge to 100% for the length of the delay.
- **Tray:** choosing a profile asks first, like in the window, and the arrow keys only move through the list.
- **Automatic updates wait** for a game, heavy work, an installation, a core or GPU test and a full-screen program, and are tried again after 15 minutes.
- **Safer signing of releases:** the signing key is now used in a separate step of the release workflow that runs no downloaded packages and no project code, so a bad package can no longer read it. That step checks the zip against its checksum and hands on only the signature. If signing fails, nothing is attached. It warns when the key does not belong to the public key in the release. The key can now be kept in the GitHub environment `release-signing`, limited to `main` and version tags; a repository secret still works.
- **Starting RogControl:** another program that uses the starter's lock can no longer keep RogControl from starting, and a second copy from another folder is recognised.
- **Security:** driver libraries are no longer looked for in the folders of the user's PATH.

**Memory and places**
- **Cleaning memory no longer needs to know your games.** RogControl notices by itself every program that works the graphics card (40%) or the processor (25%) hard for a minute, such as games, renders and benchmarks. The switch is now called **After I close a game or a demanding program** (Laptop, Memory): 2 minutes after such a program closes, the files in its own folder leave memory. While it runs, its files stay; while it works, the other clean-ups wait for it. The card shows which programs are demanding now. No program is opened for this. Not yet tried on real Windows.
- **Cleaning memory leaves Windows' own files alone** (Laptop, Memory). **Clean now** and the automatic clean-ups remove only what games and programs left, file by file, which frees less than before. If you want Windows' files cleaned too, a new switch, off by default, does it only while no game runs, after a time of its own (60 minutes without mouse or keyboard at first). Cleaning stops when a game starts, and the card says when Windows let go of little or another clean-up is still running. Not yet tried on real Windows.
- **Some settings moved to where you look for them.** The CPU boost comparison is in Tuning, Core tests; what each choice does is a fold-out in Automation, What each mode does, and the switch for Turbo's settings in Silent is there too. Display colour has its own group. On a desktop, sleep and keyboard share one tab and Fans is the last tab of Tuning. Status lines stand next to the buttons they answer, and texts name the present places.

## 31.0.0 to 35.0.0

These versions were released from 2026-12-22 to 2026-12-26; the notes are in one list.

The first step towards other laptops: features follow the hardware. The ranges, commands and fan rules of the ASUS ROG G614PW are unchanged, and tests now keep them that way. Not yet run on a real laptop, neither the G614PW nor another one.

- **The memory cleaner has its own folder in the source** (`StandbyCore`), so the separate app Memzerro can use the same code. Nothing changes in RogControl.
- **The Memory tab is easier to read** (Laptop, Memory). It says in plain words what the memory is used for, what Windows keeps, and whether cleaning makes sense now. Each switch has its explanation under it; the limits moved to a fold-out.
- **Cleaning memory leaves anti-cheat programs alone**, while you play and after a game: files of BattlEye, Easy Anti-Cheat, EA AntiCheat, Riot Vanguard, FACEIT and others are never opened for it, wherever they are.
- **RogControl removes a game's files from memory 2 minutes after you close it.** Only that game's files; what other programs left stays. This is on by default and replaces the old switch, which removed everything and was off. You can choose 1 to 60 minutes or switch it off in Laptop, Memory. Not yet tried on real Windows.
- **Every setting shows its current value.** Under a setting, or in a new **Now** column in Automation, a line says what Windows, the firmware, the processor or the graphics driver has now, whoever set it: the memory the AMD graphics really use, the charge limit, the power limits, the Curve Optimizer offset of each core, the sleep settings and more. What the hardware does not report says so, with the value RogControl last sent where there is one. Reading changes nothing and does not wake the NVIDIA GPU. The firmware and processor readings have not been compared with a real laptop yet.
- **Keyboard light in Automation** (off by default): a new row in the table sets the level, Off, Low, Medium or Full, for each situation: on battery, weak charger, everyday, gaming and heavy work. A level you set with the keyboard's own keys stays until the situation changes. Not yet tried on a real laptop.
- **New logo:** a dial in the colours of the three modes, Silent blue, Balanced green and Turbo orange. It replaces the red one on the program files, the setup, the window, the taskbar and the tray icon.
- **Curve Optimizer test that uses the quality of each core** (Tuning, Core tests). The best quarter of the cores, by AMD's factory ranking (CPPC), goes down in half steps, because these cores often take less undervolt. The ranking is only a hint: the tests decide every value. The search now goes down to -50 instead of stopping at -30, unless you chose another lowest value.
- **Final check in the Curve Optimizer test** (on by default): every result is tested once more with short bursts of work from idle, where a too low value often fails, twice as long on the best cores. It also compares the speed with 0. A core that fails or is more than 2% slower gets a value 2 points less negative and is checked again. The normal test load has such bursts too. Not yet run on a real processor.
- **What the undervolt saves** (Tuning, Core tests): after the Curve Optimizer test, or with **Compare power and heat with 0**, the same load runs at 0 and with all results active. The card shows the power for the same work, the measured power, temperature, clock, speed and fan, with every core busy and with a few cores busy like in a game. Not yet run on a real processor.
- **Fixed, comparison with 0:** when the PC crashed with all results active together, the results were still offered as finished. Now every result becomes 2 points less negative and has to be checked again.
- **Standby memory cleaner** (Laptop, Memory; the automatic part is off by default): shows how much memory is in use, standby and free, and cleans standby memory on request, a few minutes after a game closes, or when the PC is not in use and little memory is free. While a game runs, **Clean now** and an experimental switch drop only big files that belong to something else (other games, closed programs, downloads, videos) and keep the game's files. Not yet tried on real Windows. No messages, only a line on the card and in the log. Also in the tray panel.
- **What is in standby memory** (Laptop, Memory; experimental): lists the games, programs and folders the memory is kept for, with their biggest files. Not yet tried on real Windows.
- **Installations and updates no longer switch to Turbo.** They needlessly made noise and heat. While one works, Auto ignores the processor load and stays in your everyday mode; energy saver stays off, so it does not lag. A game, heavy work or graphics load still means Turbo. More installers are recognised, also Steam, Epic, Battle.net and GOG Galaxy while they download or unpack. If you edited the installation list, it stays as it is: **Default installation list** adds the new names.
- **FPS counter** (History, Graphs; off by default): average frames per second and 1% low while a game runs, in the graphs, in recordings and, if you like, over the game with the load, temperature and power of the CPU and GPU. It uses Windows' own event tracing, so nothing is put into the game. The display over the game shows in borderless and windowed mode, not in exclusive full screen.
- **Games on one part of the processor** (Automation, Games; off by default): on processors with two or more CCDs, such as the Ryzen 9 8940HX, the games RogControl detects can stay on one of them. If an anti-cheat program refuses it, the game runs as before and the card says so.
- **Highest CPU clock and core parking per power mode** (Automation, What each mode does; unchanged by default): a clock limit in MHz, the share of cores Windows keeps awake and the share it uses at most, for Silent, Balanced and Turbo. Your own Windows values come back when you choose "Don't change", close RogControl or hand control back to Windows. Curve Optimizer tests run without these limits. These three features follow Universal x86 Tuning Utility.
- **Tuning and Laptop are sorted by part of the laptop.** Tuning: Fans, Processor (undervolt and power limits), NVIDIA GPU (power, temperature, clocks and undervolt curve), Core tests, Safety (start delay and crash guard). Laptop has tabs: Screen and graphics, Battery and sleep, Keyboard, System. Eco's two helper switches moved to Automation, the GPU reading interval to Settings, App.
- **Settings sit where they belong:** Automation has a card **Games** for what a detected game gets (NVIDIA GPU, one part of the processor), and the highest CPU clock is right under CPU boost. On other PCs, tabs and tests without a use there are hidden: NVIDIA GPU, System, and on Intel the Curve Optimizer test and chip quality. On a desktop the readings on Home are no longer stretched.
- **Power limits have two switches,** one for the processor and one for the graphics card. Both start as the old single switch was.
- **GPU core clock is one choice:** stock, clock offset or undervolt curve. Before, two cards could disagree and the curve won.
- **The Curve Optimizer waits for the same bar** as everything else. **Send now** replaces Save only and Save and send to the CPU. Applying only saves; the processor gets the values when you press Send now or when the automatic start is ticked.
- **Same words everywhere:** an **Experimental** tag, and one line on every card whose changes are used at once. The keyboard card says that only the colour wheel shows a colour before you press Apply.
- **Shorter pages:** the text box of a curve is beside its graph and shows the chosen fan; the list of what the laptop supports is folded and names what is missing; the diagnostics box appears when there is a report.
- **Fixed:** after RogControl switched the GPU curve or the fan writes off for safety, switching them on again was not seen as a change until something else was applied.
- **GPU test** (Tuning, NVIDIA GPU, experimental): loads the GPU and checks every number it calculates, for 3 or 20 minutes, or beside a game or benchmark such as Unigine Superposition or 3DMark. The table compares clock, voltage and power with your last test at stock. After an error the undervolt curve and raised offsets are switched off. Not yet run on a real GPU.
- **The GPU undervolt suggestions fill the whole curve,** like MSI Afterburner: a point for every voltage step, from the lowest to the GPU's own highest clock. Before, they had a few points and stopped at the clock under load, which could cost speed in light games. Dragging a point takes its neighbours along, and **Flat after point** caps the voltage there.
- **Fixed, GPU undervolt curve:** a curve that ends above 2995 MHz kept the clock limit of the curve before it.
- **Fixed, GPU test:** beside a game it took about 25% of the GPU instead of 15%, and the light parts of the test were not light. Eco switching the GPU off could count as an error and switch the undervolt off. The test now also stops when the charger is unplugged, and no processor test starts beside it.
- **Suggested GPU undervolt** (Tuning, NVIDIA GPU, experimental): three curves, Careful, Medium and Strong, built from your GPU's own stock clocks and the voltage it used under load. A click fills the graph; nothing is sent until you press Apply. The sizes (up to 100, 175 and 250 MHz above stock) come from error-checked scans of two other GPUs. Tried against a simulated GPU only.
- **NVIDIA GPU undervolt curve** (Tuning, NVIDIA GPU, experimental): a graph and a text box with one `mV,MHz` per line, like the fan curves, for GeForce RTX GPUs. The GPU reaches its clocks at a lower voltage; no clock ever gets more voltage than from the factory, and no step goes more than 400 MHz above stock. You tick a box about the risk first. RogControl reads the stock clocks while the GPU works before it sends anything, follows the start delay and the crash guard, and switches the curve off when the graphics driver has lost it. It replaces the core clock offset while it is on. Tried against a simulated GPU only.
- **NVIDIA clocks** (Tuning, NVIDIA GPU): core clock limit, core clock offset and memory clock offset, with G-Helper's ranges for each GPU. They are clock speeds; RogControl never sends a voltage. They sit with the GPU power, Dynamic Boost and temperature target under the name of the GPU, and follow the same switch, start delay and crash guard. A graphics driver blue screen while an offset is raised counts as caused by it.
- **CPU boost explained** (Automation): a card says what each choice does, with numbers measured on another ROG laptop, and **Compare on this PC** measures all five on yours: short tasks, clocks, speed, power, temperature and fan. Your own values come back afterwards. Tried against simulated boost values only.
- **Watch for graphics driver restarts:** while the GPU undervolt curve or a raised NVIDIA clock offset is active, RogControl looks every minute whether Windows restarted the NVIDIA driver. If so, it switches both off, sets the GPU back to stock and tells you. Before, a curve that crashed the driver could be sent again after sleep or a restart of RogControl.
- **Raised NVIDIA clock offsets** need a tick in a box about the risk, and like the GPU undervolt curve they need the crash guard. A profile can never tick the box.
- **Fixed, NVIDIA GPU:** an old clock limit could come back after Eco; an offset the driver did not take back was forgotten instead of tried again; offsets sent before RogControl restarted were not set back when a profile without them was loaded; after a graphics blue screen with the undervolt curve active, the warning said the tuning was probably not the cause.
- **Fixed, processor test:** the GPU undervolt curve and NVIDIA clocks are not sent for the first time while a processor test runs, so a crash is not blamed on the wrong value.
- **Fixed, hand control back to Windows:** it reported a failure every time after a power plan that RogControl had changed was deleted.
- **More of G-Helper's extras** (Laptop): memory for the AMD graphics, optimal display brightness, boot sound, status LEDs, keep running with the lid closed (clamshell), no network during sleep, no PCIe power saving while plugged in, hibernate after sleeping on battery, and stop or start the ASUS services. Everything is off or unchanged until you switch it, and rows the firmware does not know are hidden.
- **Eco:** can close the programs that use the NVIDIA GPU and stop NVIDIA's services before it switches the GPU off (Automation, both off by default).
- **Keyboard:** animation speed, and the backlight can go off after a time without input, set separately for plugged in and on battery.
- **Special keys and touch pad** (Laptop, Keyboard): lock the Win key always or only while a game runs (every PC), switch the touch pad on and off (every laptop with a precision touch pad), and choose what the ROG key does: open or hide RogControl, next power mode, screenshot, play or pause, mute (ASUS laptops). What the PC does not have is hidden.
- **Window always on top** (Settings, App).
- **Hand control back to Windows** also puts back your own values for the lid, sleep network, PCIe and hibernation.
- **Crash guard, fewer false alarms:** after a crash it reads what Windows recorded and says whether your tuning is the likely cause, probably not the cause, or unclear. After a graphics driver blue screen your values are applied again once, with a notice; a second crash within 7 days holds them back. Freezes and sudden restarts still hold them back, because a too low undervolt often looks like that.
- **During the Curve Optimizer test** every crash counts against the value being tested, whatever Windows recorded.
- **No longer taken for a PC crash:** RogControl ended or crashed and Windows shut down normally later, a crash in a later Windows session, a clock correction, and power limits that were all refused. Only what was active is held back: a crash with only power limits active no longer stops the undervolt.
- **Fixed, a missed crash:** when you cancelled a Windows shut down, RogControl had closed and the crash guard was off while the values stayed on the CPU.
- **Early warning:** while an undervolt is active, RogControl looks every 10 minutes for processor hardware errors in the Windows log and warns on Home and in Tuning, Safety.
- The warning shows when the PC went down instead of when the values were sent, and which values were active. The last crashes are listed under **How the start delay and crash guard work**.
- **Lenovo, HP, Dell, Alienware, MSI, Gigabyte and Acer laptops** (experimental, tried against simulated laptops only): their fan speeds show in RogControl. After you tick **Let RogControl control this laptop** (Tuning, Fans; off by default), the laptop's own power mode can follow Silent, Balanced and Turbo, a button sets the fans to full speed, and Lenovo, MSI and Gigabyte get a battery limit. Commands go only to models that the open-source projects behind them list, or whose firmware says that it has the function; other models show readings only. The laptop's mode and fans go back when you close RogControl. No fan curves and no keyboard lighting for these brands yet. ASUS laptops are not affected.
- **Safety review of the new features:** closing RogControl now also gives back the CPU boost, energy saver, the clock and core limits and the games' cores when dry run was switched on in the meantime; before, a slowed-down processor could stay behind in Windows. The boost comparison can no longer leave the last mode it measured. **Take the undervolt back now** on an Intel processor leaves an undervolt of the maker alone when RogControl has sent none. On some Lenovo laptops the fans could stay at full speed after switching that off.
- **Desktops** (experimental, tried on a simulated PC only): RogControl recognises a desktop and leaves out the battery, charger, lid and ASUS laptop parts, also with an ASUS main board. Clock offsets now work on desktop NVIDIA cards, and the card's own power limit can be set inside the range of its driver.
- **Desktop Ryzen 3000, 5000, 7000 and 9000** (experimental): power (PPT), current (TDC, EDC) and temperature limits with Universal x86 Tuning Utility's highest value for each model, and the Curve Optimizer from Ryzen 5000 on.
- **Intel processors** (experimental): power limits PL1 and PL2 from the 4th Core generation to Core Ultra 200, and an undervolt for cores and cache up to the 14th generation, 0 to -150 mV and never above 0. Risk box, start delay and crash guard count for it as for AMD. Tried against a simulated processor only.
- **Unknown hardware gets no tuning:** a processor RogControl does not know has only modes and sensors, and the clocks of an unknown NVIDIA GPU can only be lowered. Before, any NVIDIA GPU was offered raised clocks.
- **Fixed, hand control back to Windows:** on a PC that is not an ASUS laptop it always reported the charge limit as failed.
- **PCs of other makers:** the ASUS parts (fans, charge limit, function keys, keyboard, firmware mode, Eco, GPU mode switch) are hidden, and Tuning, Fans says so when no fan control was found. On an ASUS laptop whose ASUS driver is missing they stay visible.
- **No NVIDIA GPU needed:** load, temperature and power of AMD and Intel graphics are read through LibreHardwareMonitor. Linked fans work without an NVIDIA GPU: graphics inside the processor count with its temperature. A separate AMD GPU that reports no temperature leaves the fans to the firmware.
- **Core kinds:** on processors with different cores, History, CPU cores and Tuning name each P-core, E-core and low-power E-core (AMD's compact cores count as E-cores).
- **CPU power limits (SMU)** stop at Universal x86 Tuning Utility's highest preset for the processor, or at what the laptop maker already set. Before, every Ryzen was offered up to 145 W.
- **ASUS power limits** use G-Helper's lower ranges on the models that have them.
- **Vivobook and similar models:** the firmware mode uses their own control, as in G-Helper.
- **Per-core undervolt** is only offered when every core of the chip is active. On processors with some cores switched off (for example 12 cores on two CCDs) a value could reach the wrong core, so they get one value for all cores.
- **What this laptop supports** also lists the processor, the graphics, undervolt, the AMD power limits and the ASUS firmware.
- **Processor of the G614PW:** the texts, notes and tests name the Ryzen 9 8940HX (Dragon Range, Zen 4) instead of the 9955HX. Its power limits and undervolt commands were already right and are unchanged.
- **Fixed, Chip quality:** the maximum clock per core took AMD's core ranking for a clock and could show far too much. It is now worked out as in Linux and marked as an estimate; where the cores are only ranked, it is the same for all of them.
- **Clearer controls:** the outlines of buttons, fields, lists and sliders are lighter, so they stand out on the cards. The self-test uses the same title size and grey as the other cards, the graph tooltip in History matches the one on Home, and disabled lists fade like other controls.

## 30.0.1

RogControl now checks what the laptop and the screen can do, and shows only that. Not yet run on a real laptop.

- **Hardware check at every start**, also the first one after setup: refresh rates of the main screen, energy saver while plugged in, ASUS firmware mode, NVIDIA GPU, Eco, GPU mode switch, third fan, local dimming, panel overdrive, battery, USB-C charger detection and keyboard lighting. It only reads, so it also runs in dry run.
- **Refresh rates:** the table in Automation offers only rates the main screen has. Before, a saved rate such as 60 Hz stayed in the list even when the screen did not offer it. A saved rate the screen does not have shows as the rate used instead, with a line that says so. A screen with a single rate hides the row. Connecting another screen updates the list.
- **Hidden when missing:** the third fan and its curve, local dimming and overdrive, the GPU mode switch, NVIDIA settings, Eco, the ASUS firmware mode, the USB-C charger rule, battery cards and keyboard lighting. Your saved values are not changed. A part that could not be checked, for example because the ASUS driver is not open, stays visible.
- **What this laptop supports** is a new card in Settings, App, with the result and a **Check again** button. The Diagnostics report and the log have it too.
- Before Windows 11 24H2, the energy saver row says that energy saver while plugged in needs 24H2.
- Fixed: the state of panel overdrive was written in black on the dark card.

## 30.0.0

A completely new window. No setting was removed. Not yet run on a real laptop, so keep dry run on for the first start.

- **Six places instead of one long page:** Home, Automation, Tuning, Laptop, History and Settings. Tuning, History and Settings have tabs. The search box (Ctrl+F) finds a setting in any of them and opens it.
- **Home** shows the running mode in its own colour (Silent blue, Balanced green, Turbo orange), why it runs and what comes next, the four mode buttons, the temperatures of the last 30 minutes and the CPU, GPU, fans, battery and screen. A warning appears here when the crash guard suspects a crash.
- **Automation** is one table: what the laptop does on battery, on a weak charger, every day, in games and during heavy work. The column that applies now is marked. Below it: what each mode does, and how games, heavy work and a weak charger are recognised. It replaces Power modes, Games, the refresh rate card, the Eco mode card and Windows CPU limits.
- **One bar for changes:** when you change a setting that waits for you, a bar at the bottom lists every change with the old and the new value, with **Apply** and **Discard**. It replaces Save all and the Apply and Revert buttons of the cards. Only what you changed is written. The Curve Optimizer is not part of it: it keeps its own button, now called **Save and send to the CPU**.
- **Power limits** wait for that bar too. Before, a tick or a moved slider counted at once. **Send now** sends the limits in use without waiting for the start delay.
- **Tray panel:** a left click on the tray icon opens a small panel with the mode, temperatures, profile, function keys, energy saver and dry run. A right click opens the menu as before, a double click the window.
- **Dry run** is a switch at the bottom left, on every page, next to the running mode. Switching it off asks first.
- **Undervolt:** the cores are grouped by CCD, and **All cores -5** and **All cores +5** move every box. A value never goes above 0.
- **Function keys:** a choice is used at once; there is no Apply button any more.
- **Buttons:** the main button of a page is light, buttons that reset or delete have a red outline. Check boxes are switches.
- **Look:** larger text, more contrast, and the Barlow font, which comes with the app.
- **Tray menu:** the chosen mode is ticked, separators group the items, and Re-apply settings, Reset CPU boost and Run diagnostics are in a **Tools** submenu.
- The window is at least 1060 pixels wide (it was 900).
- "Changed since saved" names Windows CPU limits as power limits and the verbose log as log, to match the new places.
- **Installer:** releases now have `RogControl-Setup.exe`. It installs RogControl to `C:\Program Files\RogControl`, where in-app updates are allowed, with a Start menu entry, an optional desktop icon and an uninstaller. Settings and profiles are kept. It asks you to exit a running RogControl first. The zip stays, and in-app updates still use it.
- **Uninstall:** in Windows' Installed apps. It removes the program and its autostart task and asks before it deletes settings.
- The version in Installed apps follows in-app updates.
- The messages about an unsafe program folder point to the installer.
- Local builds carry version 29.0.0, like the latest release.

## 29.0.0

Fixes from the full code review of 2026-12-22. None of them has been run on a real laptop yet.

- **Charge limit:** switching the limit off now really lifts it to 100%. Before, pressing Apply made RogControl forget that it had set the limit, so the battery stayed capped. It also works after **Apply limit now**, after **Reset all settings to defaults** and while dry run is on. A limit set in MyASUS is still left alone.
- **Fans:** when the firmware refuses to take the fans back, RogControl tries again (up to five polls) instead of giving up after one try.
- **NVIDIA wake fallback:** it reads the Windows log in a form that does not depend on the Windows language, and it no longer keeps the NVIDIA library open after its checks.
- **GPU readings:** when the NVIDIA GPU does not answer at the start (for example in Eco), RogControl tries again every 30 seconds instead of starting nvidia-smi on every poll until it is restarted.
- **Updates:** a check that did not reach GitHub no longer counts as done. It is tried again after an hour instead of after the whole interval.
- **Crash list:** only real PC crash events are counted, not events of other programs with the same number.
- **All-core test:** when it stops early (100 °C), the result says so instead of "done".
- **Smaller:** the self-test accepts two fan curve points at the same temperature, like the graph; "changed since saved" names the right section for installer detection and game GPU preferences; the power limits line no longer says "Applied" when nothing was sent; the dry-run question of **Hand control back to Windows** mentions the GPU preferences it puts back; poll times in a damaged settings file are kept in range.
- Local builds carry version 28.0.0, like the latest release.

## 22.0.0 (not released yet)

### Not yet tested on hardware
None of the changes below has been run on a real laptop yet. The code has not been started on Windows. Keep dry run on for the first start, and treat the Curve Optimizer test as experimental.

### New logo
- RogControl has its own logo. It is used for both programs (`RogControl.exe` and `RogControl.App.exe`) in Explorer, for the window and the taskbar, for the tray icon and for the starter's small install window.

### Same layout on every card
- The cards RogControl adds follow one order: title with its buttons on the right, a short note, the main settings, then fold-out **Advanced** sections for settings most people never change, and the status line last.
- Fold-out sections are closed by default. Click the header to open them.
- Warnings about safety stay visible and are never folded away (dry run, restarts, deleted power plans, crash risk).
- The Power tab has its own **Energy saver** card. Before, energy saver was part of the Power profiles card.
- The Advanced tab no longer has its own copy of "never limit the CPU in Silent while a game runs". A note there points to the Power tab, where the setting is (Automatic switching card).
- No setting, button action or hardware write changed with the new layout.

### CPU tab (new)
- **Core statistics**: per physical core the clock now, minimum, average and maximum, the hottest temperature (per CCD when there is no per-core sensor), average load and highest power. Thread loads are in a fold-out. **Reset statistics** starts again.
- **Preferred cores**: a column shows the order Windows uses to put work on the fastest cores (CPPC preferred cores).
- **Chip quality**: every core's factory value for "highest performance" (CPPC), read straight from the processor, with the chip rank and maximum boost clock it means. Next to it: Windows' preferred order, the single-core test clock and the Curve Optimizer test result. The SMU's fused factory limits are shown as raw values; their format is not verified.
- **Single-core boost test**: a light load on one core at a time. It records the clock each core holds and ranks the cores.
- **All-core test**: checked calculations on every thread. It shows the all-core clock, temperatures and power, and finds cores that calculate wrongly.
- **Curve Optimizer test** (experimental): finds the lowest stable Curve Optimizer value per core, one core at a time, like CoreCycler's automatic mode. You choose the minutes per step, the step size, the safety margin, the lowest value to try and where to start (0 or your settings). It can also just check the start values once.
- The test load is RogControl's own built-in load, or y-cruncher's stress test (you download y-cruncher and pick a binary).
- Cores that reach the lowest value without an error are marked. **Test these cores further** goes on with only those cores, down to a lower value (below -50 only with "Allow offsets below -50").
- **Use these results** copies the values into the per-core Curve Optimizer settings. They are sent only when you apply them in the Advanced tab.
- The test needs dry run off, the undervolt risk box and the crash guard. While it runs, no other Curve Optimizer value is sent, and RogControl treats the test like heavy work (Turbo, no energy saver).

### Curve Optimizer test safety
- The value under test is recorded before it is sent. If the PC crashes, freezes or restarts during a step, that value is marked as failed at the next start and the test waits for **Continue**.
- If RogControl itself closed during a step but Windows kept running, every core is set back to 0 at the next start.
- A Windows shut down during a step is not taken for a crash.
- Sleep during a step stops the test, because the step did not run its full time. The PC is kept awake while a test runs, but closing the lid or pressing the power button can still put it to sleep.
- The test stops when the CPU reaches 100 °C. **Continue** tests the same value again.
- The test also stops before the next step if dry run, the risk box or the crash guard was switched off meanwhile.
- When the test ends or is stopped, your own values are put back (what your settings last sent, or 0). If the CPU is busy, RogControl tries up to four times.
- Only processor hardware errors count (WHEA events 18 and 19). PCI Express errors from the GPU or SSD do not fail a core.
- A core the test did not finish gets its last passed value plus the safety margin, like a finished core.

### Never a positive Curve Optimizer value
- Besides the limits in the settings, the tester and the Curve Optimizer card, the last step before the CPU now refuses any value above 0 (or below -100) and logs it. A positive value, which would raise the voltage, can never be sent, even from a damaged settings file.

### One page with a menu on the left and search
- All settings are on one page that scrolls. The tabs became a menu on the left; click a section to jump to it, and the section in view is marked.
- A search box at the top (Ctrl+F) finds any setting, button or fold-out by its text. Choosing a result opens the fold-outs around it, scrolls to it and marks it for a moment.
- Self-test and Diagnostics are one section, **Self-test and diagnostics**: the self-test card first, then the diagnostics report and the live list of warnings and errors.
- The mouse wheel scrolls the page also over text boxes, unless the box itself still has text to scroll.
- Live values (CPU tab, power limits, dashboard tiles) only update while their section is on screen, as before with tabs.

### Checked after all changes
Two full read-throughs of the code against this README, plus automated checks of the logic, after the reorganisation and the security changes. Everything is wired; these were fixed:
- Recordings and the log can be opened again without administrator rights (Explorer, Excel): the recordings folder and the log are readable for users, the rest of the data folder (settings, test state) stays administrator-only.
- A y-cruncher downloaded by an older version (in `%LOCALAPPDATA%`) is re-pointed to the data folder when it is there, otherwise the setting is cleared and the log says to press **Download y-cruncher** once.
- The first start after the move to `%ProgramData%` no longer runs a full winget update check against your choice; it only installs what is missing.
- The temperature filter forgets the last value after a gap (sleep, NVIDIA GPU off in Eco), so the first reading after it is used at once.
- Logging never fails if the data folder cannot be prepared; texts point to the right sections; one card that fails to build no longer hides other sections.

### Sections reorganised
- The left menu has groups: **Overview** (Dashboard, Statistics), **Performance** (Power, Power limits, CPU and undervolt, Graphics), **Hardware** (Display, Battery, Fans, Keyboard lighting), **App** (General, Updates) and **Help** (Self-test and diagnostics, Log, Reset).
- **CPU and undervolt** now holds everything for undervolting: core statistics, chip quality, the Curve Optimizer settings (were in Advanced), start-up safety and the crash guard (were in General), the Curve Optimizer test and the core tests.
- New **Graphics** section: GPU mode (MUX) with the NVIDIA wake fallback (was in Display), Eco mode (was in Power) and the GPU sensor interval (was in Advanced).
- New **Updates** section (RogControl updates and prerequisites, were in General) and **Reset** section at the end (Hand control back to Windows and Reset all settings, were in General).
- The **Advanced** section is gone; the verbose log is in General. The keyboard re-apply option is in Keyboard lighting. The duplicate "Rescan game folders" button in General is removed (it is in Power).
- The Dashboard's old "Auto / Force performance / Force saver" buttons are replaced by an **Auto / Silent / Balanced / Turbo** bar, the same modes as the Power section.
- Messages that pointed to the old places now name the new sections. No setting, default or hardware write changed.

### Fix: impossible GPU temperatures drove the fans to full speed
- The NVIDIA driver can report nonsense such as 500000 °C (for example around sleep and wake). RogControl took it as real heat and ran the fans flat out. Now a temperature outside 1–125 °C counts as "no reading" (the firmware then controls the fans, as when a sensor is missing), a single jump of more than 25 °C is held back for up to two polls as a possible glitch, and the fan control checks the values again right before use. Every rejected reading is written to the log with its source and value (for example `Sensors: rejected GPU (NVML) reading 500000 °C (outside 1-125 °C); used as no reading`), so it also shows in Diagnostics under warnings and errors; after 20 from one source in 10 minutes, further ones are counted and summed up in one line. Statistics and Auto switching get the cleaned values too.

### Security
RogControl runs as administrator and starts at logon without a prompt, so any program running as you could have used it to gain administrator rights. Two security reviews found these ways in; all are closed.
- **Data moves to `%ProgramData%\RogControl`**, which only administrators can change: settings, profiles, recordings, logs, test results and y-cruncher. Your data is copied from `%APPDATA%\RogControl` once at the first start. Editing these files by hand now needs administrator rights.
- **Program folder:** the starter locks a folder of RogControl's own so only administrators can change it, and warns when RogControl sits in a shared folder or a folder others can rename. Recommended place: `C:\Program Files\RogControl`.
- **System tools** (powercfg, wevtutil, schtasks, shutdown, explorer, nvidia-smi) are always started from Windows' own folders, never by bare name. **winget** is taken only from its protected install folder.
- **Profiles** can no longer set the y-cruncher path, the test load or the charge-limit device. y-cruncher is only started from RogControl's data folder (Download y-cruncher) or Program Files.
- **Hardware values are checked right before they are sent:** the charge limit only goes to the battery setting; fan safety temperature and curves are clamped and the fans always run at 100% from 90 °C; SMU power limits have hard caps (145 W, 60–95 °C, 240 A); SMU commands are refused when the shared hardware lock is not available. Curve Optimizer values stay 0 or negative, as before.
- **Updates:** the repository name is checked, downloads follow only https redirects, links in the program or backup folder stop the update, and the autostart task file no longer passes through the temp folder.
- **Other:** .NET startup hooks are off and the starter clears variables that could inject code; links open in your normal (not administrator) browser; another program can no longer block RogControl from starting; the release workflow only gets write access where it publishes.

### NVIDIA wake fallback
- In Ultimate mode the screen sometimes stays black after sleep because the NVIDIA driver does not wake up, and Windows then restarts. RogControl now watches the NVIDIA GPU for 90 seconds after every wake; if it does not recover, it switches the GPU mode to Standard, so the restart comes up on the AMD graphics. At start it also checks the Windows log for such a failed wake and switches for the next start. Optional: restart Windows at once. On by default (Display page, GPU mode card); nothing is changed in dry run.

### New background
- The window has a dark halftone background: grey dot clouds with a slight red tint in places, darker towards the lower corners. It is drawn for the screen's real resolution, so the dots stay sharp at any display scaling. The title bar and the left menu let it show through; cards stay solid so text is easy to read.
- The dots and clouds grow with the window (and so with the screen it is maximised on), so the look stays the same from a small window to a full 2560 x 1600 screen. Windows' high-contrast themes get a plain background.

### Full code review fixes
A review of every part of the app found these problems; all are fixed. No path could send a positive Curve Optimizer value; the checks are now stricter still.
- **Crash detection:** RogControl now records which Windows start an undervolt or test step was written in, so a crash and restart within seconds of a write is caught (before, the first minute after a write was blind and the tester could send the crashing value again).
- **Curve Optimizer test:** never tests a value again that already failed; a core counts as reaching the lowest value only after a passed test; 'check the start values' refuses values below the lowest value to try; switching off the extended range stops the test instead of quietly sending -50 while recording -80; WHEA errors count from the exact step start and a failed event-log read stops the test; testing further after a crash needs Continue first; y-cruncher is ended together with RogControl.
- **Undervolt:** the crash guard is armed before the first value is sent, also when a core refuses it.
- **Fans:** RogControl's own fan curves are always handed back to the firmware: also in dry run, at exit, when fan writes or the mid fan are switched off, and when only one curve was accepted. The current performance mode is restored, not the one from the takeover. The Fans boxes untick when RogControl switches fan writes off after failures. The GPU temperature for linked fans is at most 5 seconds old.
- **Power:** switching the power manager off puts the Windows values back once and returns to Auto; Silent, Balanced and Turbo picked by hand work with the manager off; unticking energy saver hands it back to Windows at once; a change applied during a power switch is no longer lost; exit restores are no longer skipped after a re-apply.
- **Hand control back to Windows** updates every section, so a later Apply cannot turn the automation back on. **Reset all settings to defaults** no longer re-runs an old settings upgrade at the next start and updates the profile pickers.
- **Updates:** refused in a shared or system folder (an update replaces the folder's contents); prepared in an administrators-only folder in ProgramData instead of the user's temp folder; refused without a checksum; the copy no longer retries for ever and puts the previous version back when it fails.
- **Start with Windows** runs RogControl at normal priority (it ran below normal); only one starter runs at a time.
- **Settings:** a settings file another program briefly locks is read again instead of being replaced by defaults.
- **Display:** a colour ramp RogControl applied is reset also in dry run; switching the GPU mode no longer freezes the window.
- **Statistics:** a graph of an almost flat line no longer freezes the window; playback stops when going back to live data.
- **Page:** typed values are no longer lost when scrolling away and back; less work while the window is minimised.
- **Release workflow:** a manual run builds the tag's commit; prerelease tags work.

### y-cruncher download
- **Download y-cruncher** (CPU section, Curve Optimizer test, 'Test load') downloads the latest y-cruncher from its author's GitHub releases, checks it against the SHA-256 GitHub publishes, unpacks it and selects the binary for this processor (Zen 5: 24-ZN5 ~ Komari). Not while dry run is on.

### Statistics (new)
- Graphs of temperatures, CPU clock, load, power and fan speeds, measured at every poll. The last hour is always kept; choose how much to show.
- Point at a graph to see the values right next to the pointer (time, then each line's colour, name and value), and every value at that moment: also each core's clock, temperature and load, the power mode and the game that ran.
- **Start recording** saves every sample to a CSV file (it opens in Excel); **Save the last 30 minutes** saves what is in memory. Optionally RogControl records by itself while a game or heavy work runs.
- Saved recordings can be opened again and replayed at 1×, 5×, 20× or 60×; the slider or a click on a graph jumps to a moment.

### Profiles show unsaved changes
- When the settings differ from the active profile as saved, the Dashboard's profile bar and the Profiles card say "changed since saved" and name the areas (for example fans, power limits, undervolt). **Save changes** writes the current settings into that profile after a confirmation. In the tray menu the active profile shows "(changed, not saved)".
- The CPU tab's test choices and view options do not count as changes.

### Clean-up
- The old hidden Power tab and the code that kept it in sync are gone. **Save all** no longer reads hidden power controls, so it cannot write stale power values back.
- After **Hand control back to Windows**, the Display, Battery, Fans and General tabs show the new values at once, so **Save all** does not undo the hand-back.
- Unused code removed (an unused settings value, helper methods and parameters). "Rescan game folders" on the General tab writes the number of games found to the log; the list itself is on the Power tab.

### License and credits
- RogControl is now licensed under the GNU GPL v3.0 or later (LICENSE), like G-Helper and Universal x86 Tuning Utility.
- CREDITS.md thanks the projects RogControl builds on and lists their licenses.

### Installations and updates do not lag
- Installers, Windows Update, winget and app updaters now count like heavy work: Auto uses Turbo and energy saver stays off while they work. On by default; switch it off or edit the list in the Games and heavy work card (**Installation list** fold-out).
- Installer services stay loaded long after they finish, so a listed process counts only while it actually works (5% of one CPU core or 2 MB/s of disk I/O) and for one minute after. Installations do not start a statistics recording.
- Process lists now also accept `*x` (ends with) and `*x*` (contains), next to `x*` (starts with).

### Function keys for games
- The **Keyboard lighting** section is now called **Keyboard**, because it also holds the function keys.
- New **Function keys (F1-F12)** card at the top of Keyboard lighting. Choose **plain F keys** (for games; hold Fn for volume, brightness and the other laptop functions), **laptop functions** without Fn, or **leave as it is** (the default, nothing is sent; Fn+Esc on the keyboard switches it).
- RogControl sets the choice again at start, after sleep, after a profile is loaded and when dry run is turned off, because Fn+Esc or the firmware can switch it back.
- It uses the same firmware setting and keyboard packet as G-Helper and is sent only when the firmware reports that setting. Nothing is sent while dry run is on.
- Profiles save this choice too.

### Safer autostart (native launcher)
- The logon task now starts `RogControl.Autostart.exe`, a small native program (no .NET), which then starts `RogControl.exe` from its own folder.
- Before it starts the starter, it removes every `COR_`, `COMPlus_`, `DOTNET_` and `CORECLR_` variable. A normal user could set such variables (for example a .NET profiler) and have their DLL loaded into the elevated starter at logon. That way in is closed.
- An existing autostart task is created again for the new program at the next start. A local build without `RogControl.Autostart.exe` still starts `RogControl.exe` directly, and the log warns about it.
- A task that starts `RogControl.Autostart.exe` while that file is missing (for example after an older version was installed over this one) is created again for `RogControl.exe`, so RogControl still starts at logon.
- This automatic repair only writes to the log while dry run is on. The **Start with Windows** switch itself still works in dry run, because it is your explicit choice.
- The release workflow builds it with the Visual C++ compiler. The starter and the updater accept it in the program folder.

### Signed updates
- The release workflow can sign `RogControl.zip`. The signature is `RogControl.zip.sig` (ECDSA P-256), attached to the release next to the checksum.
- When a version carries the release key, **Install update** downloads the signature and checks it before anything is unpacked. A missing or wrong signature stops the update. The checksum only proves the download is complete; the signature proves the owner's workflow built it.
- Until the key is set, updates are checked with the checksum only, as before, and the log says so once.
- After unpacking, **Install update** checks the version inside the download: `RogControl.App.exe` must carry exactly the version of the release tag and be newer than the running version, else nothing is installed. So an older (validly signed) download attached to a new release cannot install an older version. This check runs with and without a release key.
- One-time steps for the owner:
  1. Run `tools/new-signing-key.ps1` on your own PC. It writes a private and a public key file and prints what to do next. Keep the private key secret and backed up offline.
  2. In the repository settings, add the secret `RELEASE_SIGNING_KEY` with the content of the private key file.
  3. Paste the public key into `Services/ReleaseKey.cs` (`PublicKeyPem`) and release a new version.
- From the first version with a key, every later release must be signed: unsigned releases are refused. Without the secret, the workflow warns that the release is not signed.

### Automated tests
- A test project (`Tests/`, 148 tests) checks the safety-relevant logic: Curve Optimizer encoding and the refusal of positive or too low values, settings clean-up, SMU limit ranges, process name patterns and the temperature filter. Other tests check that the safety checks in the CPU code still run in the same order before anything is sent.
- The release workflow runs the tests before it publishes. A failing test stops the release.
- To make this possible, small pure parts moved into their own files. Their behaviour did not change.

### Tray quick toggles
- The tray menu has a **Function keys** submenu (leave as it is, plain F keys, laptop functions), **Energy saver** and **Dry run**. A tick shows the current state.
- Turning dry run off from the tray asks first, like the switch in the window.

### Function keys without firmware Fn lock
- Some firmware has no Fn lock setting. There, the keyboard already sends plain F1-F12 and the laptop functions only with Fn held, so **plain F keys** needs nothing.
- **Laptop functions without Fn** is then done in software, like G-Helper does it: F1-F11 pressed without Ctrl, Alt, Shift or Win run the laptop function instead. F1 mute, F2/F3 keyboard backlight, F5 next power mode (a small notice shows it), F6 Print Screen, F7/F8 screen brightness, F9 display switch (Win+P), F10 touchpad on or off. F4, F11 and F12 stay F keys.
- The software remapping never runs while dry run is on. **Leave as it is** removes it.
- The status line says which way is used: firmware, software or not available.
- A held key (backlight or brightness) queues at most one step at a time, so it never runs behind after you let go. Key presses still waiting when the remapping stops or dry run turns on are dropped instead of run.

### Fan curve graph
- The Fan curves card has a graph of the CPU, GPU and mid fan curves. Drag a point to change it; the safety temperature (100% from there) and the current temperature are shown.
- The text boxes stay, because they are faster for exact values. The graph and the text follow each other both ways.
- The graph saves nothing by itself: **Apply fan settings** saves the curves as before.
- A curve needs at least two points. Starting a graph on an empty curve gives one point after the first click; until there is a second, the warning shows and Apply keeps the saved curve.

### Section cards with Apply inside
- The own settings of Display, Battery, Fans, Keyboard lighting and General are now one card each, with the section's Apply button at the bottom of that card. The separate bar at the bottom of these sections is gone.
- Typed values are saved with the Apply button in their card. Switches, mode and preset buttons save at once; their cards say so.
- The keyboard colour picker sits inside the Lighting card, right under the colour box it fills.

### Same mode and profile pickers everywhere
- The Dashboard and the Power section use the same **Auto / Silent / Balanced / Turbo** buttons. The chosen mode is filled, the profile running now has a light outline.
- The Dashboard and the General section use the same profile list. A profile is loaded only when you close the list on another profile, or press Enter. Moving through the list with the arrow keys loads nothing.
- **Delete a profile** opens a list of all saved profiles, so any profile can be deleted, not only the loaded one.

### Slovak language
- New **Language / Jazyk** card in General: English or Slovak (Slovenčina). It applies at once and is saved; profiles do not change it.
- What stays English: the log, the Diagnostics report, values you typed, and a few status lines and messages until their next update or a restart of RogControl.

### Games and the GPU
- The refresh rate is set once per situation (normal, game, battery, weak charger). If a game, the graphics software or you change it, RogControl leaves it alone until the situation changes. It is no longer written again every 20 seconds.
- The refresh rate is never changed while a full-screen game uses its own display mode, so the game is not pulled out of full screen.
- It also waits while Windows reports a full-screen program (Direct3D full screen or another busy full-screen app) or presentation mode, so the screen does not flicker in a borderless game or a presentation. The change is made once that ends; waiting does not use up a try.
- Eco waits 3 minutes after a game, heavy work or an installation ends before it switches the NVIDIA GPU off. A game that restarts or a launcher that starts the next program no longer makes the NVIDIA GPU switch off and on.
- If a game started while the NVIDIA GPU was off, RogControl shows a notice: the game uses the AMD graphics until it is restarted.
- New option in Graphics, GPU mode card: **Games use the NVIDIA GPU (Windows graphics preference)**, off by default. Each detected game gets 'High performance' in Windows' graphics settings, from the game's next start. If you change a game's setting in Windows afterwards, your choice stays. Unticking it, or **Hand control back to Windows**, puts back the values from before. Nothing is written while dry run is on.
- When you change a game's setting in Windows, the card's status line now says that your choice is kept and RogControl no longer manages that game.
- In Standard mode the laptop screen is always connected to the AMD GPU: the NVIDIA GPU renders the game and its frames are copied over. For a laptop screen driven only by the NVIDIA GPU, use Ultimate mode (restart needed).
- The NVIDIA wake fallback counts any screen driven by the NVIDIA GPU as healthy, for example when the main screen is a USB-C monitor on the AMD graphics.

### Review fixes (UI, safety and security)
A review of the window, the code and the security found these problems; all are fixed.

**Safety**
- **Crash guard:** RogControl now tracks what it really sent since Windows started: negative Curve Optimizer values (all cores or per core) and power limits. Power limits count as active until Windows restarts. When nothing is active, the crash guard has nothing to watch and removes its marker.
- Closing RogControl while values are active no longer clears the crash guard, because the CPU keeps them. Starting RogControl again in the same Windows session is never taken for a crash. At the next Windows start after such an exit, RogControl looks in the Windows System log for an unexpected shut down after the exit time. If there is none, it was a normal shut down; if there is one, or the log cannot be read, a crash is suspected.
- A Windows shut down or restart is still never taken for a crash. A log off is treated like closing RogControl: the values stay active, and a Curve Optimizer test step that was running is set back to 0 at the next start.
- **I checked my settings** clears only the crash warning. The guard keeps watching values that are still active.
- **Hand control back to Windows** also sets the Curve Optimizer back to 0 when a curve RogControl sent is still active (not only when the risk box is ticked). The report says why the crash guard is kept when something is still active or a step failed.
- **Reset all settings** first sets Curve Optimizer values RogControl sent back to 0 (also in dry run, because it undoes RogControl's own write). The dialog says what will happen; power limits already sent stay until Windows restarts.
- **Profiles** no longer change the crash guard, the start-up delay, the Steam folder or the extra game folders.
- **Power limits:** the crash guard is switched on before the first value is sent. **Apply now** waits for an apply that is still running. Slider changes are saved after a short pause, and a change that is still waiting is saved when RogControl closes.
- **Curve Optimizer test:** after an interrupted step the cores are set back to 0 also in dry run (it undoes the test's own values). The test does not start while a crash is suspected, except **Continue** after its own crash.
- **Per-core Curve Optimizer** values are refused unless Windows reported the cores and their cache groups consistently, so a value can never reach the wrong core. The first refusal is written to the log as a warning.
- **Chip quality** shows "MSR not readable" for a core whose read could not run on that core, instead of a wrong value.
- **Settings:** values from a damaged or edited settings file are kept inside the ranges the window allows (keyboard colour, start-up delay, charge limit 60 to 80 %, switching and energy saver minutes, fan seconds, CPU test times and more). Values that are not a number go back to their default.
- **Keyboard lighting:** two writes can no longer mix; colour values are kept within 0 to 255. Applying lighting, the re-apply after wake and the keyboard self-test run in the background, so the window does not freeze. The self-test no longer changes your settings.
- **NVIDIA wake fallback:** only one GPU check runs at a time.
- **Poll:** a fault in one part of the poll no longer skips the rest. Display, VRR, charge limit, fans and statistics always run; a repeated fault is logged once every 10 minutes. When the sensors cannot be read, the fans go back to the firmware.
- RogControl can no longer reopen the CPU driver while it is closing.

**Security**
- **Copy from `%APPDATA%`** (first start of version 22): only `settings.json` and the profiles are copied. Safety, update and path settings are set back to their defaults in the copies: dry run on, the risk boxes, the extended range, undervolt at start and the battery test bypass off, the crash guard on, start with Windows off, update checks off, the update repository, token and prerequisite updates, the y-cruncher path, the test load and the charge-limit device. Set them again after the first start. Each reset is logged; a file that is not valid settings is dropped. The copy is checked before it gets its real name.
- **Updates:** refused when a user without administrator rights could change or rename the program folder or a folder above it, when the path holds a link, or when it contains `%`, `"` or `!`. The install script checks the folder for a link again before every copy and before starting RogControl, and stops without starting anything if it finds one (the reason is in `<folder>.update-failed.txt`). The access token is only sent to GitHub over https. Pre-release versions are never offered.
- **Starter:** finds Program Files through Windows itself, not through a variable another program could set. It never uses a winget from your user folders while it runs as administrator. Arguments are quoted the way Windows reads them. Prerequisites still install when the data folder cannot be trusted. **Install updates now** starts the starter in the same protected way.
- **y-cruncher download:** a release name with unusual characters falls back to the known good version, and files are only unpacked inside the y-cruncher folder.
- **Release workflow:** the GitHub actions it uses are pinned to fixed versions.

**Interface**
- **Keyboard:** a visible focus ring (only when you use the keyboard) on buttons, tick boxes, drop-down lists, the left menu and fold-out headers. Fold-outs can be reached with Tab. The mode bar, the Power mode buttons, fan presets and colour swatches work with Tab and Enter or Space. A favourite colour can be removed with Delete. Screen readers get names for the window buttons, the search box and the fold-outs.
- Box and list borders are brighter so their edges are easy to see; disabled drop-down lists are dimmed.
- **Save all** says in its tooltip what it saves (Display, Battery, Fans, Keyboard lighting, General) and shows "Saved ✓".
- **Power section:** each card has its own status line, and its **Reset** button is now **Revert**. The power profile lists fit at the smallest window size. **Rescan Steam games** scans the folder you typed without saving it, says how many games it found and opens the list. Minute boxes accept 0 to 240. An old "Custom" Windows power mode no longer shows up.
- **Curve Optimizer card:** the buttons are now **Send 0 to all cores now** and **Fill every box with 0**, so it is clear which one writes to the CPU.
- The power state shows Silent, Balanced or Turbo. Battery health shows n/a when the battery does not report its design capacity. The charge limit label follows the slider. Temperatures use °C everywhere, "Colour" is spelled one way, and texts say "section" instead of "tab". The VRR text points to the card below it. The minimize button's tooltip says whether it hides to the tray. The update token is typed into a password box.
- **Reset all colour values** and **Reset test results** ask before they reset.

**Fixes**
- A change applied while a poll is running (mode change, Apply) now runs right after it instead of being skipped.
- **Statistics:** stopping a recording by hand keeps auto record from starting it again until the game or heavy work ends. Unticking auto record stops a recording it started. A recording never overwrites an older file (`-2`, `-3` is added). The per-core columns follow the real core layout.
- **Temperatures:** the filter forgets the last value after a gap of 15 seconds or three polls, whichever is longer. After an NVIDIA read failure RogControl waits 30 seconds before it tries again; meanwhile the GPU counts as not measured and the fans go back to the firmware.
- **Games:** the Steam library is only scanned again when the Steam folder changes or you press Rescan, and the watched folders are only logged when they change.
- **Tray:** notifications no longer block the poll, and the tray icon is removed when RogControl closes.
- **Display colour:** slider changes are saved after a short pause; values that are not a number are refused.
- Moving the pointer over a graph redraws it at most about 30 times a second.

### Smaller fixes
- The CPU tab's tables no longer risk a crash from the table font.
- Typing 30 or -30 as the lowest value to try both mean -30.
- All test choices on the CPU tab are saved, and the boxes show the values the test really uses.
- A message from a button stays in the status line for a while instead of being overwritten at once.
- The preferred-core order leaves out cores Windows reports no value for.
- With y-cruncher, the next step waits until the previous y-cruncher process has ended.
- If the built-in load cannot be pinned to the core, the step reports it instead of testing the wrong core.

## 21.0.0 and older
The notes for these versions are on the GitHub releases page.
