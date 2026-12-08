# Changelog

All notable changes to MemWatch are listed here. To publish a release, add a section for the new version,
set the same number in `version.txt` and push to `main`: CI builds, tests and publishes it.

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
