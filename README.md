# RogControl

A tray app for the ASUS ROG Strix G16 (G614PW), written in C# / WPF on .NET 8. Power profiles, battery charging, fans, refresh rate and keyboard lighting in one dark-themed window.

> Personal project. Charge-limit, fan-write, HID keyboard, undervolt and updater code uses firmware, tool or network calls that are unverified on every model except the author's, and the latest changes have not been compiled or run by the assistant that wrote them. Dry run is ON by default.

See CHANGELOG.md for what changed in each version.

## Requirements
- Windows 10/11, .NET 8 SDK, Visual Studio 2022 with the .NET desktop workload. Run as Administrator (the app manifest requires it).
- **PawnIO driver (required for CPU temperature)** - https://pawnio.eu. Without it there is no CPU temperature, so linked fans stay off.
- NVIDIA driver (nvidia-smi) for GPU load and temperature.
- MyASUS / ASUS System Control Interface for the charge limit and fan features. Turn off Armoury Crate / MyASUS charge control so it does not overwrite the limit.
- Optional: a Curve Optimizer tool such as ryzenadj.exe for the undervolt option.

## Features

### Power profiles (Power tab)
- Four buttons: Auto, Silent, Balanced, Turbo. Auto switches by itself: battery or a low-wattage charger means Silent; a detected game, GPU load or sustained CPU load means Turbo; otherwise the idle profile (Silent or Balanced).
- Each profile sets: CPU boost (don't change or 0-4), Windows power mode (Best power efficiency, Balanced, Higher performance, Best performance) and optionally the ASUS firmware performance mode (experimental, off by default). CPU boost and CPU limits are written into the active plan and into the Windows power mode itself.
- Game guard: while a game runs, Silent uses the Turbo settings.
- Buttons: Re-apply power now, Check boost in Windows (shows boost values of the plan and every power mode).
- BoostGuard saves the original Windows boost values at start and restores them at exit. Tray item 'Reset CPU boost to Enabled' fixes a disabled boost immediately.
- Turning DRY RUN off re-applies power immediately.

### Battery and charger
- Health, capacity, cycle count, calibration reminder. Charge limit written like G-Helper (device 0x00120057 plus the ASUS ChargingRate registry value, 40-100%), gated by a battery write self-test unless bypassed.
- Low-wattage charger detection: battery driver wattage, USB-C flag from ASUS firmware, or battery drain while plugged in.

### Fans (experimental)
- CPU, GPU and optional mid fan follow max(CPU temp, GPU temp) with editable curves. Disabled by default and gated behind a self-test.

### Display, VRR, keyboard
- Refresh rate per situation. Advanced tab: keep the Windows variable refresh rate toggle on (only the Windows flag).
- Keyboard lighting over HID with a colour picker: wheel, brightness slider, 16 presets, recent colours, hex box, live sending while dragging (not in dry run).

### Dashboard, diagnostics, log
- CPU card: load, average clock, per-core load and MHz, temperatures, Windows energy saver and VRR state.
- Diagnostics tab and tray menu: report with the active power plan, CPU limits, ASUS programs and services, and findings; live list of warnings and errors; copy buttons.
- Log in %APPDATA%\RogControl\log.txt (rotates at 5 MB). Verbose log on the Advanced tab.

### Undervolt (experimental)
- Runs a tool you choose with {offset} / {hex}. Only zero or negative offsets are ever sent. Off by default, needs a risk checkbox, dry run only logs. No built-in SMU writer.

### General tab: hand control back to Windows
- 'Restore Windows values and stop automation' switches RogControl's automation off and puts Windows values back (boost, Energy saver, max CPU state, power mode Balanced, refresh rate maximum, charge limit 100%, NVIDIA GPU on, fans to firmware). 'Reset Windows power plans to factory defaults' runs powercfg /restoredefaultschemes (custom plans are lost). Dry run only lists the steps.

### General tab: updates
- Updates come from the latest GitHub Release of the configured repository (a tag like v10.0.1 with a RogControl .zip asset, ideally with RogControl.zip.sha256). Choose Off or an automatic check every N hours, days, weeks or months; optional automatic install; Check now and Install update buttons.
- The repository is private, so a read-only fine-grained access token is needed (stored in settings.json as plain text).
- Install: download, verify checksum, extract, then a cmd script waits for RogControl to exit, keeps the old version in <folder>.previous, copies the new files and restarts. Nothing is downloaded or installed in dry run.
- Publishing a release: build in Release mode, zip the output folder as RogControl.zip (RogControl.exe at the top level), create a GitHub Release with a tag newer than the installed version and attach the zip.

### App
- Hide to tray on minimize and close; tray menu with modes, Re-apply, Reset CPU boost, Run diagnostics, Exit. Logoff and shutdown are not blocked.
- Start with Windows, settings in %APPDATA%\RogControl\settings.json.

## Build
1. Open RogControl.csproj in Visual Studio (as Administrator).
2. Restore packages and press F5, or run `dotnet run` in an elevated terminal.

## First run
1. Install PawnIO, keep DRY RUN on, and watch the Log tab for [DRYRUN] lines.
2. Turn DRY RUN off (power re-applies at once), press Check boost in Windows on the Power tab and read the values.
3. Test the charge limit, then fan writes last, with a stress test running and temperatures in view.

## Repo hygiene
Do not commit bin/ or obj/. They are listed in .gitignore but are still tracked: run `git rm -r --cached bin obj` once and commit.
