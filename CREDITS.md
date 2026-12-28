# Credits

RogControl stands on the work of these projects. Thank you to their authors.

RogControl itself is licensed under the GNU General Public License v3.0 or later (see [LICENSE](LICENSE)), the same license as G-Helper, Universal x86 Tuning Utility and ZenStates-Core.

The licenses below were read from each project's LICENSE or COPYING file in December 2026.

## Projects RogControl learned from

| Project | Author | License | What RogControl uses from it |
|---|---|---|---|
| [G-Helper](https://github.com/seerge/g-helper) | seerge and contributors | GPL-3.0 | The reference for ASUS laptops: ATKACPI device IDs and packet formats (performance modes, fans and fan curves, charge limit, Eco and Ultimate GPU modes, Mini-LED, panel overdrive), the keyboard lighting HID packets, the Fn lock (ATKACPI 0x00100023 and the keyboard's D0 4E input report), the software Fn lock key mapping for keyboards without a firmware Fn lock (`app/Input/InputDispatcher.cs`: which F key does what), the touchpad toggle report (`ToggleTouchpad`, 5A F4 6B), screen brightness through WMI (`app/Display/ScreenBrightness.cs`), the SMU mailbox access through PawnIO (`app/Pawn/RyzenSmu.cs`), reading the PM table, the choice to show either firmware or SMU CPU limits, the NVIDIA clock offsets and clock limit with their ranges (`app/Gpu/NVidia/NvidiaGpuControl.cs`), and the extras: memory for the AMD graphics, optimal brightness, status LEDs, boot sound, lid, standby and PCIe settings, keyboard backlight timeout, the ROG key events, the touch pad shortcut and the list of ASUS services (`app/Extra.cs`, `app/AsusACPI.cs`, `app/Mode/PowerNative.cs`, `app/Helpers/`). |
| [MetricLens](https://github.com/RileyRean/MetricLens) | RileyRean | GPL-3.0 | Noticing games by name, folder and load, remembering the ones found, and the lists of game folders, launchers and programs that are never a game (pull request 20: `GameWatcher.cs`, `FoundGames.cs`, `CollectorSettings.cs`), adapted in `Services/LoadRules.cs` and `Services/FoundGames.cs`. |
| [Universal x86 Tuning Utility](https://github.com/JamesCJ60/Universal-x86-Tuning-Utility) (UXTU) | JamesCJ60 and the UXTU team | GPL-3.0 | SMU command tables per AMD CPU family, the highest power preset per kind of processor, the 20-bit Curve Optimizer value encoding (`BuildCoperArg`), reading back Curve Optimizer values (`get-coper-options`), the fused-limit read commands, and the power-limit ceilings and presets for Dragon Range and Fire Range. For desktops the AM4 command table, the presets per model and the NVIDIA power limit. For Intel the registers, voltage mailbox commands, known models and presets (`Scripts/Intel Backend/`). Also the FPS counter (event tracing, frame times, 1% low), keeping games on one CCD, and the highest clock and core parking settings of the Windows power plan. |
| [GpuCurveLab](https://github.com/Shadowjump/GpuCurveLab) | Shadowjump | GPL-3.0 | The NVIDIA undervolt curve: ids and table layout of the private NVAPI calls (`src/NvCurve.cs`), and what it found on a laptop GPU: stock clocks read too low at rest, the clock limit at the top of the curve, P-state writes that clear the curve, the published scans of two GPUs behind the sizes of the suggested curves, and the method of the GPU test (small CUDA pieces with every result compared, in a helper process; `src/CudaWorker.cs`, `src/CudaHelper.cs`). The program that runs on the GPU is RogControl's own. |
| [nvtune](https://github.com/POEG1726/nvtune) | POEG1726 | GPL-3.0 | A second source for the same NVAPI calls and table layout (`src/win/nvapi_private.h`), and the driver's lowest offset. |
| [NVIDIA VBIOS Vix Editor](https://github.com/Panchovix/nvidia-vbios-vix-editor) | panchovix | GPL-3.0-or-later | The raised GPU power limit: the layout of the RTX 50 graphics BIOS, where its power table is, how the laptop version is recognised and which checksums protect it (`rom/blackwell.py`, `rom/structure.py`), ported to C#. |
| [Druta](https://github.com/Thermetery-Technology-Co-Limited/Druta) | Thermetery Technology Co Limited | GPL-3.0-or-later | The raised GPU power limit: reading the graphics BIOS from the driver, the format of the `romOverride` registry values, and how to find the driver's registry key of a GPU (`registry_overrides.py`, `vbios_fields.py`), ported to C#. |
| [RyzenAdj](https://github.com/FlyGoat/RyzenAdj) | FlyGoat and contributors | LGPL-3.0 | SMU command ids and the "all cores" Curve Optimizer encoding (0x100000 minus the amount). |
| [ZenStates-Core](https://github.com/irusanov/ZenStates-Core) | irusanov | GPL-3.0 | The per-core Curve Optimizer core mask (CCD in bits 28–31, core in bits 20–23) and the SMU mailbox layout. |
| [CoreCycler](https://github.com/sp00n/corecycler) | sp00n | CC BY-NC-SA 4.0 | The method of the Curve Optimizer test (one core at a time with a single-thread load, automatic search for the lowest stable value), counting WHEA errors, and the y-cruncher stress-test settings (test list, memory, stop on error). No CoreCycler script is included. |
| [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) | Bartosz Cichecki, Kaguya, Dr. Skinner and contributors | GPL-3.0 | Lenovo laptops: WMI classes, feature and capability ids for power modes and fans, the codes of the battery charge mode, and the detours for two firmware bugs. |
| [Linux kernel](https://github.com/torvalds/linux) drivers `hp-wmi`, `alienware-wmi`, `acer-wmi`, `msi-wmi-platform`, `lenovo-wmi-gamezone`, `lenovo-wmi-other` | their authors | GPL-2.0-or-later (these files) | Commands, mode values and model lists for HP, Dell, Alienware and Acer laptops, MSI's fan speeds, Lenovo's mode values. |
| [msi-ec](https://github.com/BeardOverflow/msi-ec) | BeardOverflow and contributors | GPL-2.0-or-later | MSI laptops: the embedded controller registers for power mode, Cooler Boost and charge limit, and the firmware versions they are right for. |
| [OmenMon](https://github.com/OmenMon/OmenMon) | Piotr Szczepański | GPL-3.0 | HP laptops: how Windows calls the HP BIOS (`hpqBIntM`). |
| [tcc-g15](https://github.com/AlexIII/tcc-g15) | AlexIII | GPL-3.0 | Dell G series: the same calls on Windows and the extra fan speed. |
| [AeroCtl](https://github.com/cabal95/aeroctl) | nitroxis and contributors | GPL-3.0 | Gigabyte Aero: WMI methods, power modes and charge policy. |
| [gigabyte-laptop-wmi](https://github.com/tangalbert919/gigabyte-laptop-wmi) | Albert Tang | GPL-2.0-or-later | Gigabyte laptops: product families and the byte order of the fan speeds. |
| [MemInfo](https://github.com/zodiacon/WindowsInternals) (Windows Internals tools) | Pavel Yosifovich and Alex Ionescu | MIT | The map of standby memory: the Windows calls, versions and data layouts that say what each page of memory holds and the names of the files. |
| [phnt](https://github.com/winsiderss/phnt) (System Informer's headers) | Winsider Seminars & Solutions and contributors | MIT | The call that reads and cleans the standby list and its commands, and the layouts of the process list and of the call that gives a program's path. |
| Hydra | 1usmus | Proprietary | The idea of testing and tuning Curve Optimizer per core automatically. No code or data from Hydra is used. |

## Software RogControl ships with or uses

| Project | Author | License | How it is used |
|---|---|---|---|
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (`LibreHardwareMonitorLib` NuGet package) | LibreHardwareMonitor contributors | MPL-2.0 (some parts under other terms, see its THIRD-PARTY-LICENSES) | Ships with RogControl. CPU, GPU and core sensors; its embedded PawnIO modules are loaded from the library. |
| [NvAPIWrapper](https://github.com/falahati/NvAPIWrapper) (`NvAPIWrapper.Net` NuGet package) | Soroush Falahati | LGPL-3.0 | Ships with RogControl. The NVIDIA clock offsets and the list of programs that use the NVIDIA GPU. |
| [TraceEvent](https://github.com/microsoft/perfview) (`Microsoft.Diagnostics.Tracing.TraceEvent` NuGet package) | Microsoft | MIT | Ships with RogControl, with the Microsoft libraries it needs. Reads the frame events for the FPS counter. |
| [PawnIO](https://github.com/namazso/PawnIO) | namazso | GPL-2.0 | The signed kernel driver that gives access to the SMU and MSRs. The starter installs it with winget; it is not part of RogControl's files. |
| [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) | namazso | LGPL-2.1 | The RyzenSMU and AMDFamily17 modules, taken from the copies embedded in LibreHardwareMonitorLib. The signed IntelMSR module (`Assets/PawnIO/IntelMSR.bin`, unchanged, LGPL-2.1-or-later, license in `Assets/PawnIO/COPYING.txt`, source `IntelMSR.p` in the project) ships with RogControl; the copy is the one from Universal x86 Tuning Utility. |
| [y-cruncher](http://www.numberworld.org/y-cruncher/) | Alexander J. Yee | Freeware | Optional load for the Curve Optimizer test. Not shipped: on request RogControl downloads the official release from [the author's GitHub page](https://github.com/Mysticial/y-cruncher/releases), checks it and starts it. |
| NVIDIA Management Library (`nvml.dll`) | NVIDIA | Part of the NVIDIA driver | GPU load, temperature and power. Loaded from the installed driver, not shipped. |
| [Barlow](https://github.com/jpt/barlow) font | Jeremy Tribby and the Barlow Project Authors | OFL-1.1 (`Assets/Fonts/OFL.txt`) | The window's font (`Assets/Fonts/`), built into the app. |
| [.NET](https://github.com/dotnet/runtime) and `System.Management` | Microsoft and the .NET Foundation | MIT | Runtime and WMI access. |
| [winget](https://github.com/microsoft/winget-cli) | Microsoft | MIT | The starter installs and updates .NET and PawnIO with it. |
| [xUnit.net](https://github.com/xunit/xunit) and [Microsoft.NET.Test.Sdk](https://github.com/microsoft/vstest) | .NET Foundation and contributors, Microsoft | Apache-2.0 (xUnit.net), MIT (Test SDK) | The automated tests (`Tests/`). Not shipped. |
| [Inno Setup](https://jrsoftware.org/isinfo.php) | Jordan Russell, Martijn Laan | Inno Setup License (free, modified BSD style) | Builds `RogControl-Setup.exe`; its setup and uninstall programs are part of that file. |
| [OpenSSL](https://github.com/openssl/openssl) | The OpenSSL Project | Apache-2.0 | The release workflow signs `RogControl.zip` with it; `tools/new-signing-key.ps1` can use it to create the key. Not shipped. |

## Data sources

- AMD's CPPC registers (`MSR_AMD_CPPC_CAP1`) for the chip quality table and the step sizes of the Curve Optimizer test, as documented by AMD and used in the Linux `amd-pstate` driver.
- Core kinds (P-core, E-core): CPUID leaf 0x80000026 (AMD) and 0x1A (Intel), decoded as in the Linux kernel (`arch/x86/kernel/cpu/topology_common.c`).
- Windows' preferred-core ranking from `GetSystemCpuSetInformation` (SchedulingClass) and the Kernel-Processor-Power event 55.
- Event numbers and keyword of the frame events (DXGI and the graphics kernel): [PresentMon](https://github.com/GameTechDev/PresentMon) (Intel, MIT). No code from it is included.
- What the CPU boost modes do: Microsoft, [Processor performance boost mode](https://learn.microsoft.com/en-us/windows-server/administration/performance-tuning/hardware/power/power-performance-tuning) and [PERFBOOSTMODE](https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-perfboostmode).
- The boost measurements of another laptop: [G-Helper CPU Boost: All 7 Modes Explained](https://techonramen.com/g-helper-cpu-boost/) (Timothy Doubovikov, TechonRamen, 2026).
- Dropping one file from Windows' file cache by opening it without buffering: Microsoft's FAT driver sample, [fastfat create.c](https://github.com/microsoft/Windows-driver-samples/blob/main/filesys/fastfat/create.c). No code from it is included.
- Windows' per-app graphics preference (`HKCU\Software\Microsoft\DirectX\UserGpuPreferences`, `GpuPreference=2` for High performance), the value Settings > System > Display > Graphics writes.

RogControl is not affiliated with ASUS, AMD, NVIDIA or any of the projects above. "ROG" and "ASUS" are trademarks of ASUSTeK Computer Inc.
