<p align="center"><img src="docs/icon.png" width="96" alt=""></p>

<h1 align="center">MemWatch</h1>

<p align="center">
  <b>See where your RAM really goes over time — including the memory Task Manager attributes to nobody.</b><br>
  A small Windows tray app that records memory usage every minute, spots leaks (programs, drivers, kernel)
  and tells you what to do about them.
</p>

<p align="center">
  <a href="https://github.com/BinaryRulez/MemWatch/actions/workflows/ci.yml"><img src="https://github.com/BinaryRulez/MemWatch/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/BinaryRulez/MemWatch/releases/latest"><img src="https://img.shields.io/github/v/release/BinaryRulez/MemWatch" alt="Latest release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>

---

## Why

Task Manager may say 20 GB of RAM are used while all the processes it lists add up to 8 GB. The rest lives in the kernel:
page tables, driver pools, driver-locked memory, memory handed to the hypervisor… A leaking driver can eat gigabytes
there, survive every sign-out and even every *shutdown* (thanks to fast startup), and only a real **restart** clears it.

MemWatch measures that hidden part continuously, links it to boots, shutdowns and sessions, and turns the data into
plain-language findings.

![Measurements and rules](docs/screenshot-analysis.png)

## Features

- **Tray icon** shaped like a memory chip that fills up and turns green / orange / red with RAM usage.
  Hover for used and unattributed memory.
- **One reading per minute**, kept 90 days: programs, file cache, paged and non-paged pools, drivers, modified pages
  and **unattributed** memory.
- **Kernel pool tags** every 15 minutes (like PoolMon, no admin rights needed), with the loaded driver that owns
  each growing tag.
- **Optional advanced measurements** (admin approval once): the page-by-page breakdown of RAM, like RAMMap —
  page tables, driver-locked memory, memory handed to the hypervisor.
- **Timeline of boots and sessions** from the Windows event log: cold boots vs fast startups, shutdowns, crashes,
  sleep and Modern Standby, sign-in / sign-out, lock, plus display and network changes and large programs starting.
- **Dashboard** (left-click the icon):
  - **What grows**: every process (private RAM, handles), kind of kernel memory, pool tag and graphics chip of the
    current kernel session, with its current value, change, MB/day, %/day, R² and a yes/no leak verdict from one
    fixed criterion (≥ 50 MB/day, R² ≥ 0.8, ≥ 12 h, on hourly minimums);
  - the same metrics per kernel session (before / after a restart) and the PC configuration (laptop or desktop,
    integrated and dedicated graphics, hybrid mode, driver versions);
  - **rules**: fixed conditions on those numbers, each with the measurement that triggers it, one targeted action
    and a source (for example: laptop in hybrid graphics mode with “other active” memory leaking → dedicated-GPU
    mode); no rule met, nothing to do;
  - a zoomable, draggable stacked timeline with event markers;
  - per-process trends with regression slopes;
  - the event list and a help page.
- **Export for Claude**: one click builds a zip on the Desktop with the data, the PC configuration (including every
  third-party driver and its version) and instructions, ready to hand to [Claude](https://claude.ai) for a deeper analysis
  or to improve MemWatch itself.
- **English and French**: follows the Windows language, switchable from the menu.
- **Clean install**: a single exe, no admin rights, starts with Windows, listed in *Installed apps*, uninstalls cleanly.
  Built-in updates.

![Memory over time](docs/screenshot-timeline.png)

## Install

**PowerShell (recommended)** — installs or updates to the latest release, no admin rights needed:

```powershell
irm https://raw.githubusercontent.com/BinaryRulez/MemWatch/main/install.ps1 | iex
```

**Or** download `MemWatch.exe` from the [latest release](https://github.com/BinaryRulez/MemWatch/releases/latest) and
double-click it. The exe is not code-signed, so Windows SmartScreen may show *“Windows protected your PC”*:
click *More info* → *Run anyway*. (The PowerShell method avoids this prompt.)

Either way, MemWatch copies itself to `%LOCALAPPDATA%\Programs\MemWatch`, adds itself to startup, to the Start menu
and to *Settings › Apps › Installed apps*, then starts. Requirements: Windows 10 or 11 (.NET Framework 4.8, built in).

## Use

| Action | Result |
|---|---|
| Left-click the icon | Opens the dashboard |
| Right-click › *Export for Claude* | Creates `MemWatch-export-….zip` on the Desktop |
| Right-click › *Check for updates* | When there is one, click the notification to download, verify and install it (data is kept) |
| Right-click › *Install update x.y.z* | The same, later. Only there when an update has been found |
| Right-click › *Advanced measurements (admin)* | Turns on or off the page-by-page breakdown, the list of file-system filters and the call-stack trace that names the driver behind a growing pool tag (Windows asks for approval once) |
| Right-click › *Language / Langue* | Automatic, English or Français |
| Right-click › *Quit* | Closes MemWatch **and** removes it from startup. Start it again from the Start menu to re-enable startup. |

MemWatch also checks for updates on its own a minute after it starts and every 6 hours (can be turned off in the menu)
and only notifies you.

## Update

Use the tray menu, or run the PowerShell command above again.

## Uninstall

*Settings › Apps › Installed apps › MemWatch › Uninstall*. You choose whether to keep the recorded history.
From a script: `& "$env:LOCALAPPDATA\Programs\MemWatch\MemWatch.exe" --uninstall --quiet` (keeps the history).

## Privacy

Everything stays on your PC (`%LOCALAPPDATA%\MemWatch`). The optional advanced measurements run a copy of
MemWatch with administrator rights, only to read memory statistics. The only network access is the update check, which reads
the public GitHub Releases API of this repository. The export zip is created only when you ask for it; review it
before sharing (it contains your computer name, user name and driver list).

## How it works

Readings come from the raw WMI performance classes (`Win32_PerfRawData_PerfOS_Memory`,
`Win32_PerfRawData_PerfProc_Process`), which work on every Windows language and without admin rights.

**Unattributed** memory = used − process private working sets − compressed memory − virtualization-based security −
pools − drivers − system code − file cache − modified pages. Its trend is measured on a baseline (the minimum of each
hour, first hour after boot left out). When that baseline keeps growing during a *kernel session* (from one cold boot
to the next) and does not drop on sign-out, the cause is in the kernel or a driver; pool tags and, with advanced
measurements, the page-by-page breakdown then say where. The kernel boot time (`LastBootUpTime`) identifies the session: it does not change
with fast startup, which is exactly why a “shut down” does not clear such leaks.

See [docs/DATA-FORMAT.md](docs/DATA-FORMAT.md) for every field.

## Build from source

Requirements: Windows, the [.NET SDK](https://dotnet.microsoft.com/download) (8 or later; it builds the
.NET Framework 4.8 target through reference assemblies) and Node.js for the dashboard check.

```powershell
dotnet build src/MemWatch/MemWatch.csproj -c Release -o out
node tests/check-dashboard.mjs
./tests/smoke.ps1 -Exe out/MemWatch.exe -ExpectedVersion (Get-Content version.txt)
out/MemWatch.exe --once      # one reading into %LOCALAPPDATA%\MemWatch, no install
```

Command line: `--install [--quiet] [--no-launch]`, `--uninstall [--quiet]`, `--once`, `--selftest`, `--probe FILE`
(which measurements work with the current rights), `--advanced-once FILE` (one page-by-page reading, admin),
`--advanced-enable` / `--advanced-disable` (the scheduled task, admin), `--advanced` (the helper itself).
`MEMWATCH_HOME` and `MEMWATCH_INSTALL_DIR` override the data and install folders (used by the tests).

### Project layout

```
src/MemWatch/
  Program.cs              entry point and command line
  AppInfo.cs              identity, version, paths
  Settings.cs             settings.json (language, update checks)
  Localization.cs         English / French strings of the native UI
  Monitoring/             Collector (WMI), EventCollector (event log), Store (JSON lines), MonitorService (loop), SystemInfo,
                          PoolTags + TagResolver (pool tags and their drivers), PageUse + Advanced (page breakdown, elevated helper)
  Native/                 NtQuerySystemInformation and privileges
  UI/                     TrayApp (icon and menu), ChipIcon, Dashboard (writes and opens the HTML)
  Setup/                  Installer (per-user install, autostart, uninstall), Updater (GitHub Releases), Instance
  Export/                 ClaudeExporter (zip for Claude)
  Resources/              dashboard.html (embedded, bilingual), MemWatch.ico
tests/                    smoke.ps1 (end-to-end on Windows), check-dashboard.mjs, dashboard-scenario.mjs (tables and rules on synthetic leaks)
.github/workflows/ci.yml  build + tests on every push / PR, automatic release
install.ps1               the `irm | iex` installer
```

### Releasing

1. Add a `## [x.y.z]` section to [CHANGELOG.md](CHANGELOG.md).
2. Put `x.y.z` in [version.txt](version.txt).
3. Push to `main`. CI builds and tests on Windows, then publishes release `vx.y.z` with `MemWatch.exe`,
   its SHA-256 and `install.ps1`, using the changelog section as release notes. Installed copies offer the update.

## License

[MIT](LICENSE) © 2026 BinaryRulez
