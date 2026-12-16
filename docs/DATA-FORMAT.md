# Data format

MemWatch stores everything under `%LOCALAPPDATA%\MemWatch\data` as JSON lines (one JSON object per line, UTF-8).
Memory values are in **MB**. Times are local, formatted `yyyy-MM-ddTHH:mm:ss`, and every line starts with
`{"t":"…"` so files can be filtered by time without parsing.

| File | Content | Kept |
|---|---|---|
| `minute/yyyy-MM-dd.jsonl` | one reading per minute | 90 days |
| `agg15.jsonl` | 15-minute averages (long-term history) | 90 days |
| `events.jsonl` | boots, shutdowns, sessions, sleep, lock… | 90 days |
| `pooltags.jsonl` | kernel pool usage per tag, every 15 minutes | 30 days |
| `pages.jsonl` | page-by-page RAM breakdown (advanced measurements only), every 15 minutes | 90 days |
| `tagmap.json` | loaded driver files that contain each tracked pool tag | rebuilt weekly |
| `minifilters.json` | file-system filter drivers loaded (advanced measurements only), refreshed hourly | latest only |
| `pooltrace.json` | last call-stack trace of the fastest-growing pool tag (advanced measurements, at most daily) | latest only |
| `advanced-status.json` | last run of the advanced-measurements helper | — |
| `state.json` | last imported event-log record | — |
| `memwatch.log` | errors | ~2 MB |

## Readings (`minute/*.jsonl`, `agg15.jsonl`)

| Key | Meaning | Source |
|---|---|---|
| `t` | time of the reading (start of the slot for `agg15`) | |
| `bt` | kernel boot time (`LastBootUpTime`). It does **not** change with fast startup, so it identifies a *kernel session* | `Win32_OperatingSystem` |
| `tot` | RAM visible to Windows | `Win32_OperatingSystem` |
| `used` / `avail` | used (= `tot` − `avail`) / available (standby + free) | Memory\Available Bytes |
| `com` / `lim` | commit charge / commit limit (RAM + page file) | Memory\Committed Bytes, Commit Limit |
| `pp` / `ppv` | paged pool resident / total | Memory\Pool Paged Resident Bytes, Pool Paged Bytes |
| `np` | non-paged pool | Memory\Pool Nonpaged Bytes |
| `drv` / `code` | resident driver / system code | Memory\System Driver / Code Resident Bytes |
| `fc` | resident system file cache | Memory\System Cache Resident Bytes |
| `mod` / `sb` / `free` | modified / standby / free + zero page lists | Memory\* |
| `priv` / `pcom` | sum of private working sets / private bytes (commit) of all processes. Since 1.1, `priv` leaves out `mc` and `vbs` | Process\Working Set - Private, Private Bytes |
| `mc` | private working set of the compressed memory store (“Memory Compression”) — 1.1+ | Process |
| `vbs` | private working set of virtualization-based security (“Secure System”, LsaIso) — 1.1+ | Process |
| `hv` | memory deposited into the hypervisor by the root partition, `-1` when not readable — 1.1+ | Hyper-V Hypervisor Root Partition\Deposited Pages |
| `gsh` / `gde` | shared / dedicated GPU memory of all graphics chips (RAM kept for the GPU / video memory) — 1.4+ | GPU Adapter Memory |
| `ac` | power source: 1 mains, 0 battery, -1 unknown — 1.4+ | System power status |
| `na` | **unattributed** = `used − priv − mc − vbs − pp − np − drv − code − fc − mod` (≥ 0): page tables, shared and mapped memory, driver-locked memory, memory given to the hypervisor, kernel stacks | computed |
| `h` / `n` | total handles / process count | |
| `p` | `[name, private RAM, commit, instances, handles]` per process **name**: top 20 by private RAM + top 10 by commit | |
| `tp` | `[name, PID, private RAM, commit, handles]`: top 10 individual processes by commit (minute readings only) | |
| `gpu` | `[chip, shared MB, dedicated MB]` per graphics chip (minute readings only) — 1.4+ | GPU Adapter Memory + DXGI names |
| `gp` | `[name, shared MB, dedicated MB]`: biggest GPU memory users (minute readings only) — 1.4+ | GPU Process Memory |
| `mx` / `c` | `agg15` only: maximum `used` in the slot / number of readings averaged | |

All counters come from the raw WMI performance classes (`Win32_PerfRawData_PerfOS_Memory`,
`Win32_PerfRawData_PerfProc_Process`), which have the same names on every Windows language.

## Events (`events.jsonl`)

`{"t":…, "k":kind, "d":detail, "src":"os"|"app", "rid":record id}`

| `k` | Meaning | Source |
|---|---|---|
| `boot_cold` / `boot_fast` / `resume_hib` | cold boot / fast startup (kernel kept) / resume from hibernation | Kernel-Boot 27 |
| `shutdown` | operating system shutdown | Kernel-General 13 |
| `req_restart` / `req_shutdown` | restart / shutdown requested (`d` = process and user) | User32 1074 |
| `crash` | unexpected shutdown (`d` = `bugcheck:0x…` or `nobugcheck`) | Kernel-Power 41 |
| `sleep` / `hibernate` | entering sleep (`d` = target state `S3`, `S4`…) | Kernel-Power 42 |
| `wake` | wake from sleep | Power-Troubleshooter 1 |
| `logon` / `logoff` | sign-in / sign-out (`d` = account) | Winlogon 7001 / 7002 |
| `standby_in` / `standby_out` | entering / leaving Modern Standby (laptops without S3 sleep) | Kernel-Power 506 / 507 |
| `suspend` / `resume`, `display` (`d` = screens), `net`, `proc_big` (`d` = program and size), `app_update` (`d` = old → new version) | seen by MemWatch itself (1.1+) | MemWatch |
| `lock` / `unlock`, `app_start` / `app_stop`, `export` | seen by MemWatch itself (`app_stop` `d` = `quit`, `update`, `logoff`, `shutdown`) | MemWatch |

## Pool tags (`pooltags.jsonl`)

`{"t", "bt", "np": total non-paged MB, "pp": total paged MB, "tags": [[tag, non-paged KB, paged KB, non-paged live allocations, paged live allocations], …]}`
holds the 50 biggest tags plus every tag already followed in the current kernel session (fast growers included), from
`NtQuerySystemInformation(SystemPoolTagInformation)` — the data PoolMon shows.

## Page-by-page breakdown (`pages.jsonl`, advanced measurements)

`{"t", "bt", priv, file, pfm, pt, pp, np, pte, sess, meta, awe, lock, kstk, other, zero, free, sb, mod, bad, tot, sec}` in MB:
active pages by use (process private, mapped files, page-file-backed shared memory, page tables, paged / non-paged pool,
system PTEs, session private, metafile, AWE, driver-locked, kernel stacks, other = “Unused → Active” in RAMMap),
then the zero, free, standby, modified and bad lists, the total and how long the query took. Read from the PFN database
(`NtQuerySystemInformation(SystemSuperfetchInformation)`, the source RAMMap uses) by an elevated helper started by
the “MemWatch Advanced” scheduled task.

## File-system filters (`minifilters.json`, advanced measurements)

`{"t", "filters": [{"name", "altitude", "instances", "legacy", "file", "company", "description", "version"}, …]}`: the list
`fltmc filters` shows (`FilterFindFirst` / `FilterFindNext`), with the driver file and its version details read from the
service's `ImagePath`. Tags such as `FMfn` are allocated by fltmgr.sys on behalf of one of these filters.

## Call-stack trace (`pooltrace.json`, advanced measurements)

`{"t", "tag", "sec", "err", "allocs", "frees", "stacks", "outN", "outKb", "owners": [{"m", "company", "desc", "ver", "n", "kb", "allocs"}], "procs": [{"m", "n", "kb"}]}`:
allocations of `tag` recorded for `sec` seconds with their call stacks (WPR, `Pool` keyword, `PoolAllocation` stacks,
tag filter), how many were freed during the trace, and the ones not given back (`outN`, `outKb`) grouped by the first
driver of their stack that is not the kernel, HAL or fltmgr.sys (`owners`: `n` / `kb` not given back, `allocs` all
allocations), and by the process that triggered them (`procs`).

## Dashboard file (`%LOCALAPPDATA%\MemWatch\web\data.js`)

`window.MW = { ver, gen, lang, host, repo, sampleSec, aggMin, retention, minuteHours, dataDir, sys, names, upd, advOn, adv, ptStatus, tagmap, mf, ptr, min, agg, ev, pt, pg }`
where `min` holds the last 48 hours of minute readings, `agg` the 15-minute history, `ev` the events,
`names` every current process name, `sys` a few system facts (fast startup, VBS, GPUs `{name, driver, driverDate, error}` — `error` is the device-manager code, 0 = working —, `chassis` SMBIOS chassis types, `battery` number of batteries — 2.0+, third-party drivers…),
`upd` the version offered by the update check, `advOn` / `adv` the state of advanced measurements, `pt` the pool tag
readings (first reading of each kernel session + last 7 days), `mf` the content of `minifilters.json`, `ptr` the content of `pooltrace.json` and `pg` the
page-by-page readings.
