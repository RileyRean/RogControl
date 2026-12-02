# AI_README - RogControl

Notes for AI assistants working on this repo. Read before changing anything.

## What this is
WPF / .NET 8 tray app for one laptop: ASUS ROG Strix G16 G614PW. The owner builds and tests locally; assistants cannot compile or run it.

## Rules
1. Never push placeholder text. Every push_files call must contain the complete real file contents, and the user must have seen exactly those contents first.
2. Do not claim a build or test passed unless the user reported it.
3. Dry run stays ON by default. Anything that writes to firmware, registry, HID or display must log only when dry run is on.
4. Do not commit bin/ or obj/.
5. Do not change firmware device IDs or packet formats without a source (G-Helper is the reference).

## File map
- MainWindow.xaml / .xaml.cs: all UI, save/load per tab, tray hooks (ShowFromTray, ReapplyNow, ExitApp).
- Services/Engine.cs: poll tick; owns sensors, power, charge, fans, display, charger.
- Services/PowerManager.cs: saver/performance, powercfg, Energy saver, Eco, CPU cap.
- Services/ChargeManager.cs: charge limit. Device 0x00120057 plus HKLM ASUS ChargingRate registry value, clamped 40-100.
- Services/ChargerService.cs: charger wattage, USB-C, drain fallback.
- Services/FanLinkService.cs: CPU, GPU and mid fan curves and failsafe.
- Services/DisplayService.cs: refresh rate per state.
- Services/KeyboardLightingService.cs: HID lighting (packets from G-Helper).
- Services/AsusAcpi.cs: ATKACPI DeviceIoControl wrapper and device IDs.
- Services/SelfTest.cs: write-test gates for charge and fans.
- Services/TrayService.cs: tray icon and menu.
- Services/ConfigService.cs, Log.cs, Proc.cs, StartupService.cs, GameDetector.cs, SensorService.cs, BatteryService.cs, FanLinkService.cs, PawnIoCheck.cs.

## Known untested or risky
- Everything pushed on 2026-12-01 and 2026-12-02 has not been compiled or run by the assistant.
- HID keyboard packets and brightness level, mid fan IDs, USB-C charger mode ID, Eco mode switching and refresh-rate switching are unverified on this laptop.
- Fan writes are experimental.
- Pause/Resume automation does not exist yet (Engine has no pause support).
- bin/ and obj/ may still be tracked in git.

## Settings
Stored at %APPDATA%\RogControl\settings.json via AppSettings. The Reset button copies defaults onto every writable property, so new settings need correct defaults in AppSettings.
