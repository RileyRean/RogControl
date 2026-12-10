# Changes

What changed in each version, newest first. The text of a version can be copied into its GitHub release.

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

### y-cruncher download
- **Download y-cruncher** (CPU section, Curve Optimizer test, 'Test load') downloads the latest y-cruncher from its author's GitHub releases, checks it against the SHA-256 GitHub publishes, unpacks it and selects the binary for this processor (Zen 5: 24-ZN5 ~ Komari). Not while dry run is on.

### Statistics (new)
- Graphs of temperatures, CPU clock, load, power and fan speeds, measured at every poll. The last hour is always kept; choose how much to show.
- Point at a graph to see every value at that moment: also each core's clock, temperature and load, the power mode and the game that ran.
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
