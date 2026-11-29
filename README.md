# RogControl

A tray app for the ASUS ROG Strix G16 (G614PW) written in C# / WPF on .NET 8. It manages power state, battery charging and fan behaviour from one dark-themed window.

> Status: personal project. Charge-limit and fan-write code uses ASUS firmware calls that are unverified on every model except the author's. Dry run is ON by default.

## Features

### Power manager
- Switches between a saver state and a performance state automatically.
- Performance triggers: a detected game is running, or dGPU load stays above a configurable threshold (default 45%).
- Optional rule: always use saver while on battery.
- Configurable delays in minutes before entering saver or performance (hysteresis, so it does not flap).
- Changes the CPU boost mode (powercfg PERFBOOSTMODE) and optionally the Windows power mode overlay.
- Manual override on the dashboard: Auto, Force performance, Force saver.

### Game detection
- Reads Steam library folders from libraryfolders.vdf, including libraries on other drives.
- Any running process whose executable lives in a watched game folder counts as a game.
- Extra folders (Epic, GOG, Xbox), a manual process list and an ignore list (for example Wallpaper Engine).
- Shows running games on the dashboard and the installed Steam games on the Power and games tab.

### Battery
- Battery health %, design vs. current full-charge capacity in mWh and approximate mAh, and cycle count when the battery reports it.
- Charge limit between 60% and 80%, applied after the laptop has been plugged in for a configurable number of minutes.
- The limit is lifted to 100% when unplugged.
- Full charge 100% button that holds 100% until the next unplug.
- Calibration charge button with a reminder every N days (recalibrates the gauge, does not restore capacity).

### Linked fans (experimental)
- Both fans follow max(CPU temp, GPU temp). Each fan keeps its own editable curve.
- Safety override: forces 100% above a configurable temperature.
- Writes flat firmware curves through the ASUS ATKACPI interface. Disabled by default and gated behind a separate checkbox.
- Falls back to firmware control after repeated write failures and on exit.

### App
- Tray icon with open, mode switch and exit.
- Closing the window hides it to the tray. Optional start with Windows (scheduled task, elevated) and optional start hidden.
- Dry run switch in the header: logs what would happen without applying anything.
- Live log tab, settings stored in %APPDATA%\RogControl\settings.json.
- Dark theme.

## Requirements
- Windows 10/11, .NET 8 SDK, Visual Studio 2022 with the .NET desktop workload.
- Administrator rights (the app manifest requires elevation).
- NVIDIA driver (nvidia-smi) for GPU load and temperature.
- PawnIO driver (pawnio.eu) for CPU temperature via LibreHardwareMonitorLib.
- MyASUS / ASUS System Control Interface for the charge limit and fan features.

## Build
1. Open RogControl.csproj in Visual Studio (started as Administrator).
2. Restore NuGet packages and press F5, or run `dotnet run` in an elevated terminal.

## Suggested first run
1. Keep DRY RUN on and watch the Log tab for [DRYRUN] lines.
2. Turn DRY RUN off and test the charge limit; check the readback line in the log.
3. Enable linked fans and fan writes last.

## Compatibility
Power manager, game detection and battery health work on most Windows laptops (GPU load needs NVIDIA). The charge limit and linked fans only work on ASUS laptops and may need a different device ID per model.

## Repo hygiene
Do not commit bin/ or obj/. They contain build output and, with older LibreHardwareMonitorLib versions, a driver file that antivirus flags.
