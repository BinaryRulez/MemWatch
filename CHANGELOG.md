# Changelog

All notable changes to MemWatch are listed here. To publish a release, add a section for the new version,
set the same number in `version.txt` and push to `main`: CI builds, tests and publishes it.

## [2.2.0] - 2026-12-27

Updates in one click.

- Updates work the same way as in the other BinaryRulez apps. When one is found, click the notification to install it.
- Too late to click? *Install update x.y.z* stays in the right-click menu, next to *Check for updates*.
- If the update has been withdrawn in the meantime, a message says so and the menu entry goes away.
- Fixed: a click on the "update available" notification did nothing.

## [2.1.0] - 2026-12-27

The dashboard updates by itself.

- While the dashboard window is open, MemWatch rewrites its data after every reading (every minute) and the page
  reloads itself within 5 seconds, keeping the tab, the scroll position, the process selection and the time window.
  A window that showed the latest readings slides forward with them; one moved back in time stays put.
- The reload waits while you drag, zoom, hover a chart or select text.
- The “Refresh” button is gone; “● live” in the header shows that updates are coming in.

## [2.0.0] - 2026-12-16

Numbers and fixed rules instead of hypotheses and advice: the dashboard diagnoses any PC on its own.

- **What grows**: one table for the current kernel session with every process (private RAM, handles), kind of
  memory (unattributed, pools, committed, hypervisor, compressed, shared GPU), page category (advanced
  measurements), pool tag and graphics chip: current value, change, MB/day, %/day, R², time observed, leak yes/no.
- **One leak criterion** for every series, written under the table: slope ≥ 50 MB/day (handles ≥ 2,000/day) with
  R² ≥ 0.8 over at least 12 hours, computed on hourly minimums.
- **Kernel sessions**: the same metrics per session (unattributed, other active, pools, shared GPU, handles), so a
  restart after a change reads as a before / after.
- **Configuration**: laptop or desktop (SMBIOS chassis type, battery), each graphics chip integrated or dedicated,
  active or not, with its driver version and date, hybrid / dedicated-only mode, fast startup, VBS, page file.
- **Rules**: deterministic conditions on those numbers, each listed with the measurement that triggers it, one
  targeted action and a source (Microsoft Learn, Sysinternals, DirectX blog): hybrid laptop or desktop with a leak
  outside the pools → dedicated-GPU mode (Lenovo Vantage, Armoury Crate, MSI Center, OMEN Gaming Hub) or the BIOS;
  shared GPU memory of one chip → its driver with the installed version; pool tag → its owner, call-stack trace or
  third-party file-system filters; process private memory or handles; fast startup with a kernel leak; before /
  after; pace linked to a program; steps at wake-ups; committed memory near the limit. No rule met, nothing shown.
- Removed: the verdict, hypotheses, confidence levels, generic recommendations and “leave it running” notes.
- The Markdown report holds the same tables, without prose.

## [1.4.1] - 2026-12-14

Says clearly when a change fixed the leak.

- **Before / after**: the verdict compares the current kernel session with the previous one (unattributed memory per
  day, “other active” growth). When the leak of the previous sessions does not come back after a restart, the verdict
  says so and points at whatever changed just before that restart.
- Unattributed memory counts as a leak only when it rises steadily (R² ≥ 0.75, at least 400 MB): programs opening and
  closing no longer produce a “leak, cause not identified” verdict.
- The correlation verdict line (“the leak advances at the same pace whatever runs”) only appears when there is a leak.
- Memory-manager tags (`Mm*`, which follow mapped files) are no longer picked for the call-stack trace.

## [1.4.0] - 2026-12-12

A short verdict that blames what really grows.

- The verdict first measures the whole leak (unattributed memory + pools since the last restart) and only blames a
  cause that explains a real share of it: a pool tag of 34 MB no longer “explains” a 6 GB leak. Otherwise it names
  the kind of kernel memory that grows (page-by-page breakdown) with the clues that point at a driver.
- **Graphics memory**: shared and dedicated GPU memory per graphics chip and per program (what Task Manager shows),
  read every minute without admin rights. A graphics driver that keeps more and more RAM is named with its share of
  the leak; when the declared GPU memory stays flat, the verdict says so.
- “Other active” growth (pages a driver takes directly): clues from dwm.exe, DirectX tags, steps at wake-ups,
  the hypervisor, and the integrated graphics chip, with the dedicated-GPU test for laptops.
- One screen: verdict, at most three actions, and programs that leak on their own (browsers) in one line each.
  The detailed analyses are folded under “Details” on the dashboard and moved to an appendix in the report.
- **Correlation**: the leak pace is measured hour by hour and compared with what ran or was plugged in (each
  program, screens, mains / battery). The verdict names a program or situation that drives the leak, or says that
  the leak advances at the same pace whatever runs (a driver leaking on its own). Table in the report appendix.
- Power source (mains / battery) recorded every minute.
- The call-stack trace is announced only for tags that will actually be traced.

## [1.3.0] - 2026-12-09

Names the driver behind a growing pool tag, with proof.

- **Call-stack trace** (advanced measurements): 2 hours after MemWatch starts, then at most once a day, the helper
  records the allocations of the fastest-growing pool tag with their call stacks for 15 minutes (Windows Performance
  Recorder, built into Windows), keeps the ones not given back and attributes each to the first driver of its stack
  above the kernel and the filter manager. The verdict then names that driver and what to do about it. No symbols,
  nothing to install; the trace file is deleted after analysis.
- Verdict: known Windows drivers explained (Defender, OneDrive cloud files, containers…), list of the file-system
  filters loaded, and what MemWatch will do next when the culprit is not known yet.
- Report: “Call-stack trace” and “File-system filters loaded” sections. Export: `pooltrace.json`.
- `--pooltrace FILE [--tag TAG] [--seconds N]` runs one trace from the command line (administrator).

## [1.2.0] - 2026-12-08

A report that concludes.

- **Verdict** at the top of the dashboard and of the report: what leaks, at what pace, the likely culprit and what to
  do, in a few lines.
- Tags allocated by a Windows component **on behalf of other drivers** (filter manager `FM*`, DirectX `Dx*`, network
  stack, kernel objects of programs) are explained as such: fltmgr.sys or dxgkrnl.sys is no longer given as the owner.
- Advanced measurements now list the **file-system filter drivers** (what `fltmc filters` shows) with their publisher;
  when a filter-manager tag grows, filters from other publishers than Microsoft become the suspects.
- The unattributed baseline can no longer end above the measured value.
- Suspects are listed only with a clue (a growing tag in their driver, or a growing tag of their kind of driver).
- Compressed-memory store tags (`sm*`) are no longer reported as growing.
- “Large program started” events: only for programs that really reach 300 MB right after starting; system processes
  (svchost, TiWorker…) and MemWatch itself are left out.

## [1.1.0] - 2026-12-07

Better diagnosis of kernel and driver leaks, and figures that agree with each other.

- **Pool tags** (what PoolMon shows) every 15 minutes, without admin rights. MemWatch finds which loaded driver
  contains each growing tag and names it in a new “Pool tags that grow” analysis.
- **Advanced measurements** (optional, tray menu, admin approval once): a helper started by a scheduled task reads
  the page-by-page breakdown of RAM every 15 minutes, like RAMMap (page tables, driver-locked memory, memory given to
  the hypervisor…). It runs only while MemWatch runs; Quit and uninstall remove it.
- Memory deposited into the hypervisor is recorded when Windows exposes it.
- Compressed memory and virtualization-based security are shown apart from programs.
- Unattributed memory trends use a **baseline** (hourly minimum) and leave out the first hour after boot, so opening
  and closing programs no longer distort the leak rate. Start, end, growth and rate now come from the same trend.
- **Steps**: unattributed memory is compared before and after wake-ups, Modern Standby, display and network changes,
  sign-ins and large programs starting, to tell a continuous leak from one triggered by an event.
- Severity and confidence are capped while a session has less than 24 hours of readings.
- The 90% projection is based on the leak alone. R² is shown with two decimals.
- Suspects are ranked: a growing pool tag first, then the age of their drivers.
- New analysis: total handle count rising.
- New events: Modern Standby (also imported from the past 90 days), suspend / resume, display and network changes,
  large programs starting, MemWatch updates.
- Report: last reading time, standby cache and free memory, pool tags and page breakdown tables.
- Updates: checked 1 minute after start and every 6 hours; when one is available the tray menu offers
  “Install update x.y.z” and the dashboard shows it.

## [1.0.1] - 2026-12-06

- Fixed: the one-line installer (`irm … | iex`) never returned after a successful install or update,
  because it waited for MemWatch itself, which keeps running in the notification area.
- CI now tests an install that starts MemWatch, exactly like the one-line installer does.

## [1.0.0] - 2026-12-06

First release of the compiled version (it replaces the PowerShell prototype, whose history is kept and reused).

- Notification-area app with a memory-chip icon that fills up and changes colour with RAM usage.
- One reading per minute (kept 90 days): programs, file cache, paged and non-paged pools, drivers,
  modified pages and **unattributed** memory (page tables, hypervisor, driver-locked, shared memory).
- Boots (cold boot vs fast startup), shutdowns, crashes, sleep, sign-in/sign-out and lock events.
- Dashboard: analyses with hypotheses and recommendations, zoomable timeline, per-process trends, events, help.
- "Export for Claude": a zip with the data, the PC configuration (drivers included) and instructions.
- Single exe, per-user install without admin rights, autostart, "Installed apps" entry, clean uninstall.
  "Quit" also removes autostart.
- One-line install / update (`irm … | iex`) and update from the tray menu, with SHA-256 verification.
- English and French; follows the Windows language by default, switchable from the menu.
