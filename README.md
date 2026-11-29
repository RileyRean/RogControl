# RogControl

A tray app for the ASUS ROG Strix G16 (G614PW), written in C# / WPF on .NET 8. Power state, battery charging and linked fan control in one dark-themed window.

> Personal project. Charge-limit and fan-write code uses ASUS firmware calls that are unverified on every model except the author's. Dry run is ON by default.

## Requirements
- Windows 10/11, .NET 8 SDK, Visual Studio 2022 with the .NET desktop workload. Run as Administrator (the app manifest requires it).
- **PawnIO driver (required)** - https://pawnio.eu. RogControl reads the CPU temperature through LibreHardwareMonitorLib, which needs PawnIO. The app checks for it at startup and warns if it is missing. Without it there is no CPU temperature, so linked fans stay off (both CPU and GPU temperatures are required).
- NVIDIA driver (nvidia-smi) for GPU load and temperature.
- MyASUS / ASUS System Control Interface for the charge limit and fan features.

## Architecture
![RogControl architecture](https://mermaid.ink/img/Zmxvd2NoYXJ0IFRECiAgVElNRVJbIlBvbGwgdGltZXIgKDEtNjAgcykiXSAtLT4gRU5HWyJFbmdpbmUgdGljayJdCiAgVUlbIldQRiB3aW5kb3cgYW5kIHRyYXkgaWNvbiJdIDwtLT4gQ0ZHWygic2V0dGluZ3MuanNvbiIpXQogIFVJIC0tPiBFTkcKICBzdWJncmFwaCBJTlsiSW5wdXRzIl0KICAgIE5WWyJudmlkaWEtc21pOiBHUFUgbG9hZCBhbmQgdGVtcCJdCiAgICBMSE1bIkxpYnJlSGFyZHdhcmVNb25pdG9yICsgUGF3bklPOiBDUFUgdGVtcCJdCiAgICBXTUlbIldpbmRvd3MgYmF0dGVyeSBXTUk6IGhlYWx0aCwgY2FwYWNpdHksIEFDIl0KICAgIEdEWyJHYW1lIGRldGVjdG9yOiBTdGVhbSBsaWJyYXJpZXMsIGV4dHJhIGZvbGRlcnMsIG1hbnVhbCBsaXN0Il0KICBlbmQKICBOViAtLT4gRU5HCiAgTEhNIC0tPiBFTkcKICBXTUkgLS0-IEVORwogIEdEIC0tPiBFTkcKICBFTkcgLS0-IFBNWyJQb3dlciBtYW5hZ2VyOiBzYXZlciBvciBwZXJmb3JtYW5jZSJdCiAgRU5HIC0tPiBDTVsiQ2hhcmdlIG1hbmFnZXI6IDYwLTgwJSBsaW1pdCwgMTAwJSBvdmVycmlkZSJdCiAgRU5HIC0tPiBGTFsiRmFuIGxpbms6IG1heCBvZiBDUFUgYW5kIEdQVSB0ZW1wLCByYW1wIHVwL2Rvd24sIGZhaWxzYWZlIGN1cnZlIl0KICBQTSAtLT4gUENGR1sicG93ZXJjZmc6IENQVSBib29zdCBtb2RlIGFuZCBwb3dlciBvdmVybGF5Il0KICBDTSAtLT4gQUNQSVsiQVNVUyBBVEtBQ1BJIGRyaXZlciJdCiAgRkwgLS0-IEFDUEkKICBBQ1BJIC0tPiBGV1siQVNVUyBmaXJtd2FyZTogYmF0dGVyeSBsaW1pdCBhbmQgZmFuIGN1cnZlcyJdCiAgRFJZeyJEcnkgcnVuIG9uPyJ9IC0uICJsb2cgb25seSwgbm8gd3JpdGVzIiAuLT4gTE9HWyJMb2cgdGFiIl0KICBQTSAtLT4gRFJZCiAgQ00gLS0-IERSWQogIEZMIC0tPiBEUlkK?theme=dark)

<details>
<summary>Diagram source (Mermaid)</summary>

```mermaid
flowchart TD
  TIMER["Poll timer (1-60 s)"] --> ENG["Engine tick"]
  UI["WPF window and tray icon"] <--> CFG[("settings.json")]
  UI --> ENG
  subgraph IN["Inputs"]
    NV["nvidia-smi: GPU load and temp"]
    LHM["LibreHardwareMonitor + PawnIO: CPU temp"]
    WMI["Windows battery WMI: health, capacity, AC"]
    GD["Game detector: Steam libraries, extra folders, manual list"]
  end
  NV --> ENG
  LHM --> ENG
  WMI --> ENG
  GD --> ENG
  ENG --> PM["Power manager: saver or performance"]
  ENG --> CM["Charge manager: 60-80% limit, 100% override"]
  ENG --> FL["Fan link: max of CPU and GPU temp, ramp up/down, failsafe curve"]
  PM --> PCFG["powercfg: CPU boost mode and power overlay"]
  CM --> ACPI["ASUS ATKACPI driver"]
  FL --> ACPI
  ACPI --> FW["ASUS firmware: battery limit and fan curves"]
  DRY{"Dry run on?"} -. "log only, no writes" .-> LOG["Log tab"]
  PM --> DRY
  CM --> DRY
  FL --> DRY
```

</details>

## Features

### Power manager
- Switches between a saver state and a performance state automatically.
- Performance triggers: a detected game is running, or dGPU load stays above a configurable threshold (default 45%).
- Optional rule: always use saver while on battery.
- Delays in minutes before entering saver or performance (hysteresis).
- Changes the CPU boost mode (powercfg PERFBOOSTMODE) and optionally the Windows power mode overlay.
- Manual override: Auto, Force performance, Force saver.

### Game detection
- Reads Steam library folders from libraryfolders.vdf, including other drives.
- Any running process whose executable lives in a watched game folder counts as a game.
- Extra folders (Epic, GOG, Xbox), a manual process list and an ignore list (for example Wallpaper Engine).
- Dashboard shows running games; the Power and games tab lists installed Steam games.

### Battery
- Health %, design vs. current full-charge capacity in mWh and approximate mAh, cycle count when reported.
- Charge limit 60-80% after the laptop has been plugged in for a configurable number of minutes; lifted to 100% when unplugged.
- Full charge 100% button (holds until unplugged).
- Calibration charge button with a reminder every N days.

### Linked fans (experimental)
- Both fans follow max(CPU temp, GPU temp); each fan keeps its own editable curve.
- Both temperatures are required. If either is missing the app hands control back to the firmware.
- Ramp-up time (0-100%), ramp-down time (100-0%) and a sudden-load trigger that skips the ramp-up when the temperature jumps between polls (settings in settings.json: FanRampUpSeconds, FanRampDownSeconds, FanSuddenRiseC).
- Safety temperature forces 100%.
- Firmware curves are written flat at the computed percentage with a failsafe ramp starting 8 C above the current temperature, so the firmware still ramps the fans up if the app stops.
- Disabled by default and gated behind a separate checkbox. Falls back to firmware control after repeated write failures and on exit.

### App
- Tray icon (open, mode switch, exit); closing the window hides it to the tray.
- Optional start with Windows and start hidden.
- Dry run switch: logs what would happen without applying anything.
- Live log tab; settings in %APPDATA%\RogControl\settings.json.

## Build
1. Open RogControl.csproj in Visual Studio (started as Administrator).
2. Restore NuGet packages and press F5, or run `dotnet run` in an elevated terminal.

## First run
1. Install PawnIO, keep DRY RUN on and watch the Log tab for [DRYRUN] lines.
2. Turn DRY RUN off and test the charge limit; check the readback line in the log.
3. Enable linked fans and fan writes last, with a stress test running and the temperatures in view.

## Compatibility
Power manager, game detection and battery health work on most Windows laptops (GPU load needs NVIDIA). The charge limit and linked fans only work on ASUS laptops and may need a different device ID per model.

## Repo hygiene
Do not commit bin/ or obj/. With older LibreHardwareMonitorLib versions they contain a driver file that antivirus flags.
