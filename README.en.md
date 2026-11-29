<img src="assets/kibbo.svg" width="56" alt="Kibbo Monitor logo">

# Kibbo Monitor

![Version 0.1.0](https://img.shields.io/badge/version-0.1.0-B31D30)
![Platform Windows x64](https://img.shields.io/badge/Windows-x64-292529)
![Build .NET 10](https://img.shields.io/badge/build-.NET%2010-292529)
![License MIT](https://img.shields.io/badge/license-MIT-292529)

[Español](README.md) · [Roadmap](ROADMAP.md) · [Contributing](CONTRIBUTING.md)

Kibbo Monitor is a local hardware monitor for Windows. The red-and-black dashboard puts live CPU, GPU and memory meters alongside device charts. The app also offers process monitoring, a gaming overlay, Windows diagnostics and configurable alerts.

![Kibbo Monitor overview showing live CPU, GPU and memory readings](assets/screenshots/overview.png)

## Features

- **History** records selected measurements about every 15 seconds. Compare a selected period with the preceding interval, export CSV or JSON and set retention. The default is 30 days. The database is stored at `%LOCALAPPDATA%\KibboMonitor\history.db`.
- **Processes** shows CPU, RAM, uptime, owner, executable path and per-process GPU activity when Windows exposes a valid reading. Search, sort by column or filter to your processes. Ending an eligible process requires explicit confirmation.
- **Storage and Network** use Windows and LibreHardwareMonitor for installed disks, fixed-volume capacity, supported SMART readings, disk activity, adapter addresses and current and accumulated traffic. Enter a hostname or IP address in Network to measure ICMP latency on demand.
- **Gaming** recognizes foreground games installed in a Steam library. The Steam client has its own status. For other games, choose a running application from the list. The local history keeps the last 250 sessions with duration, sampled system CPU/GPU use, temperatures, RAM and VRAM, and exports CSV or JSON. Use the Gaming toggle to show the desktop overlay. Configure its placement, size, opacity and metrics in Settings.
- **Diagnostics** reads Windows System events and classifies unexpected restarts, bug checks, WHEA and driver/storage errors. It inventories available minidump metadata, shows active sensor findings and SMART indications, and exports technical reports in TXT, JSON or HTML.
- **Alerts** keeps configurable rules and recent results locally. Configure severity, limit and duration for temperature, CPU/GPU/RAM load and free disk space. Windows notifications are optional and follow system notification settings.

Live trend charts retain up to three minutes in memory. General display and polling preferences apply to the current session.

## Install on Windows

Both x64 packages include the .NET Desktop Runtime. The installer requires Windows 10 build 19041 or later or Windows 11. Check Microsoft's support table for the Windows editions supported by .NET 10. [Microsoft .NET on Windows](https://learn.microsoft.com/en-us/dotnet/core/install/windows#supported-versions)

- Run **KibboMonitor-Setup.exe** to install for your Windows account and create a Start menu shortcut. Use **Settings → Apps** to uninstall. Kibbo keeps your history and preferences under `%LOCALAPPDATA%\KibboMonitor`.
- Extract **KibboMonitor-Portable.zip** to a writable folder and run **KibboMonitor.App.exe** in that folder. Keep `KibboMonitor.portable` beside the executable. Portable history and preferences live in the adjacent `Data` folder.
- Use `SHA256SUMS.txt` to verify the two files with `Get-FileHash -Algorithm SHA256`. The local builds are unsigned.

### Optional FPS capture

Download the x64 **console executable** from the official PresentMon release, select it in Gaming and enable capture before starting a session. Capture uses ETW for the selected process. Windows may require a user with ETW trace permissions. FPS and frametime describe the cadence of the application's present calls. P95 and P99 are frametime percentiles in milliseconds. The application shows N/A if it cannot capture frames. The desktop overlay is intended for windowed or borderless games. [PresentMon v2.6.0](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0) · [PresentMon console documentation](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/README-ConsoleApplication.md)

## Run from source

Requires Windows 10 version 2004 (build 19041) or later, or Windows 11, on x64 with the .NET 10 SDK. Hardware access depends on the device, driver, Windows policy and user permissions. Missing primary readings are shown as N/A. The application runs as the current user. Windows volume capacity can appear even if physical drive sensors are unavailable.

```powershell
dotnet build KibboMonitor.sln
dotnet run --project src/KibboMonitor.App
```

Run the Windows integration checks:

```powershell
dotnet run --project tests/KibboMonitor.Infrastructure.Tests
dotnet run --project tests/KibboMonitor.Hardware.Tests
dotnet run --project tests/KibboMonitor.Diagnostics.Tests -- --live
```

## Architecture

The WPF app uses CommunityToolkit.Mvvm and LiveCharts2. Core defines device snapshots and history contracts. Hardware provides LibreHardwareMonitor and native Windows readers. Infrastructure handles SQLite persistence and queries.

Kibbo's code is MIT. LibreHardwareMonitor is MPL-2.0 and includes components with distinct terms. CommunityToolkit.Mvvm, LiveCharts2 and Microsoft.Data.Sqlite.Core are MIT. The Windows SQLite provider is Apache-2.0 and loads the SQLite library supplied by Windows. See upstream notices before redistributing binaries. [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) · [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) · [LiveCharts2](https://github.com/Live-Charts/LiveCharts2) · [Microsoft.Data.Sqlite.Core](https://www.nuget.org/packages/Microsoft.Data.Sqlite.Core/10.0.12) · [SQLitePCLRaw Windows provider](https://www.nuget.org/packages/SQLitePCLRaw.provider.winsqlite3/3.0.0)

## Build the packages

On Windows with PowerShell 7, the .NET 10 SDK and Inno Setup 6.3+, run the following from the repository root. Use `-IsccPath` when the compiler is outside the standard installation directory.

```powershell
./scripts/Build-Distribution.ps1
./scripts/Test-Distribution.ps1 -SetupPath ./artifacts/KibboMonitor-Setup.exe -PortablePath ./artifacts/KibboMonitor-Portable.zip
```

The distribution test uses separate folders for installation and application data. Run it from a Windows account that can create its per-user uninstall entry, with Kibbo Monitor closed and uninstalled. The Windows workflow compiles the packages after its tests pass and keeps them as workflow artifacts. [Windows build and distribution](.github/workflows/build.yml)

