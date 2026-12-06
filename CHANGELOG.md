# Changelog

All notable changes to MemWatch are listed here. To publish a release, add a section for the new version,
set the same number in `version.txt` and push to `main`: CI builds, tests and publishes it.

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
