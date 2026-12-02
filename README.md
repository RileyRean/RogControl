# RogControl

A tray app for the ASUS ROG Strix G16 (G614PW), written in C# / WPF on .NET 8. Power state, battery charging, fans, refresh rate and keyboard lighting in one dark-themed window.

> Personal project. Charge-limit, fan-write, HID keyboard and undervolt code uses firmware or tool calls that are unverified on every model except the author's, and the latest changes have not been compiled or run by the assistant that wrote them. Dry run is ON by default.

See CHANGELOG.md for what changed in each version.

## Requirements
- Windows 10/11, .NET 8 SDK, Visual Studio 2022 with the .NET desktop workload. Run as Administrator (the app manifest requires it).
- **PawnIO driver (required for CPU temperature)** - https://pawnio.eu. Without it there is no CPU temperature, so linked fans stay off.
- NVIDIA driver (nvidia-smi) for GPU load and temperature.
- MyASUS / ASUS System Control Interface for the charge limit and fan features. Turn off Armoury Crate / MyASUS charge control so it does not overwrite the limit.
- Optional: a Curve Optimizer tool such as ryzenadj.exe for the undervolt option.

## Architecture

```mermaid
flowchart TD
  TIMER["Poll timer"] --> ENG["Engine tick"]
  UI["WPF window, tray icon and extra tabs"] <--> CFG[("settings.json")]
  UI --> ENG
  subgraph IN["Inputs"]
    NV["nvidia-smi: GPU load and temp (own interval)"]
    LHM["LibreHardwareMonitor + PawnIO: CPU temp, per-core load and clock"]
    WMI["Windows battery WMI: health, capacity, AC"]
    CH["Charger: battery driver wattage, ASUS charger mode, USB-C, drain fallback"]
    GD["Game detector"]
    FR["ASUS firmware: fan RPM"]
  end
  NV --> ENG
  LHM --> ENG
  WMI --> ENG
  CH --> ENG
  GD --> ENG
  FR --> ENG
  ENG --> PM["Power manager: saver or performance, game guard, CPU cap, Eco, Energy saver, readback"]
  ENG --> CM["Charge manager: limit, 100% override"]
  ENG --> FL["Fan link: CPU, GPU and mid fan curves"]
  ENG --> DS["Display service: refresh rate per state"]
  ENG --> VRR["VRR service: Windows variable refresh rate flag"]
  ENG --> UV["Undervolt service: runs your chosen tool"]
  ENG --> DG["Diagnostics: powercfg readbacks, ASUS programs and services, findings"]
  UI --> KB["Keyboard lighting over HID"]
  PM --> PCFG["powercfg and Windows Energy saver"]
  CM --> ACPI["ASUS ATKACPI driver"]
  CM --> REG["ASUS registry ChargingRate"]
  FL --> ACPI
  PM --> ACPI
  DS --> WIN["Windows display settings"]
  VRR --> REG2["HKCU DirectXUserGlobalSettings"]
  UV --> TOOL["External tool, for example ryzenadj"]
  ACPI --> FW["ASUS firmware"]
  DRY{"Dry run on?"} -. "log only, no writes" .-> LOG["Log tab and log.txt"]
  PM --> DRY
  CM --> DRY
  FL --> DRY
  DS --> DRY
  VRR --> DRY
  UV --> DRY
```

## Features

### Power manager
- Switches between saver and performance automatically: a detected game or high GPU load means performance; battery, a low-wattage charger or idle GPU means saver.
- Optional saver extras: CPU boost mode, Windows power overlay, maximum processor state and energy preference (off by default), Windows Energy saver, and NVIDIA Eco mode (AMD graphics only).
- Game guard (on by default): while a game is running, saver never limits the CPU.
- After every apply the app reads the values back from Windows and logs a warning if they differ.
- Manual override: Auto, Force performance, Force saver.

### Low-wattage charger
- Reads charger wattage from the battery driver when available, a USB-C flag from ASUS firmware, or detects battery drain while plugged in as a fallback.
- Charger below the configured wattage switches to saver; the fallback is optionally disabled during games.

### Battery
- Health, design and current capacity, cycle count when reported, calibration reminder.
- Charge limit written the same way G-Helper does: ASUS battery limit device 0x00120057 plus the ASUS ChargingRate registry value, clamped to 40-100%.
- Applied after the configured plugged-in time, re-checked on a timer, after wake and at startup. Lifted to 100% on battery.
- Gated by a battery write self-test unless bypassed. Dry run only logs.

### Fans (experimental)
- CPU and GPU fans follow max(CPU temp, GPU temp) with editable curves; an optional third (mid) fan has its own curve and source.
- Safety temperature forces 100%. Fan percentages are commanded values; RPM comes from the firmware when available.
- Disabled by default and gated behind a separate checkbox and self-test.

### Display, VRR and keyboard
- Display tab: refresh rate per situation (normal, gaming, battery, low-wattage charger); 0 means highest.
- Advanced tab: optionally keep the Windows variable refresh rate toggle on (only the Windows flag; the panel and GPU driver still decide).
- Keyboard lighting over HID: color, effects and optional backlight level.

### Dashboard CPU card
- CPU load, average clock, per-core load and MHz, CPU and CCD temperatures, Windows energy saver state. Per-core temperatures only appear if the CPU reports them (Ryzen usually does not).

### Undervolt (experimental)
- Advanced tab: runs a tool you choose (for example ryzenadj.exe) with your arguments; {offset} and {hex} are replaced by the clamped offset. Limits default to -40..0 and can be edited. Needs a risk checkbox; off by default; dry run only logs. RogControl has no built-in SMU writer.

### Diagnostics and log
- Diagnostics tab and tray menu: report with the active power plan, CPU limits, Windows energy saver state, ASUS programs and services, and findings; live list of warnings and errors; copy and open-folder buttons.
- Log records warnings, errors, readbacks and unhandled exceptions; enable Verbose log on the Advanced tab for debug detail. The log file is in %APPDATA%\RogControl and rotates at 5 MB.

### App
- Minimize and close both hide to the tray when the tray option is on; tray menu has Open, modes, Re-apply settings, Run diagnostics and Exit.
- Start with Windows and start hidden.
- Settings re-applied at startup, after wake and every N minutes.
- Reset to defaults, settings in %APPDATA%\RogControl\settings.json.
- Dark theme: dark dropdowns, filled checkboxes, thin scrollbars and rounded buttons are defined in App.xaml.

## Build
1. Open RogControl.csproj in Visual Studio (as Administrator).
2. Restore packages and press F5, or run `dotnet run` in an elevated terminal.

## First run
1. Install PawnIO, keep DRY RUN on, and watch the Log tab for [DRYRUN] lines.
2. Turn DRY RUN off and test the charge limit; check the readback line in the log.
3. Enable fan writes last, with a stress test running and temperatures in view.

## Compatibility
Power manager, game detection and battery health work on most Windows laptops (GPU load needs NVIDIA). Charge limit, fans, Eco mode and USB-C detection only work on ASUS laptops.

## Repo hygiene
Do not commit bin/ or obj/. If they are already tracked, run `git rm -r --cached bin obj` once and commit.
