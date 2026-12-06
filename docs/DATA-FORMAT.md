# Data format

MemWatch stores everything under `%LOCALAPPDATA%\MemWatch\data` as JSON lines (one JSON object per line, UTF-8).
Memory values are in **MB**. Times are local, formatted `yyyy-MM-ddTHH:mm:ss`, and every line starts with
`{"t":"…"` so files can be filtered by time without parsing.

| File | Content | Kept |
|---|---|---|
| `minute/yyyy-MM-dd.jsonl` | one reading per minute | 90 days |
| `agg15.jsonl` | 15-minute averages (long-term history) | 90 days |
| `events.jsonl` | boots, shutdowns, sessions, sleep, lock… | 90 days |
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
| `priv` / `pcom` | sum of private working sets / private bytes (commit) of all processes | Process\Working Set - Private, Private Bytes |
| `na` | **unattributed** = `used − priv − pp − np − drv − code − fc − mod` (≥ 0): page tables, shared and mapped memory, driver-locked memory, memory given to the hypervisor, kernel stacks | computed |
| `h` / `n` | total handles / process count | |
| `p` | `[name, private RAM, commit, instances, handles]` per process **name**: top 20 by private RAM + top 10 by commit | |
| `tp` | `[name, PID, private RAM, commit, handles]`: top 10 individual processes by commit (minute readings only) | |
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
| `lock` / `unlock`, `app_start` / `app_stop`, `export` | seen by MemWatch itself (`app_stop` `d` = `quit`, `update`, `logoff`, `shutdown`) | MemWatch |

## Dashboard file (`%LOCALAPPDATA%\MemWatch\web\data.js`)

`window.MW = { ver, gen, lang, host, repo, sampleSec, aggMin, retention, minuteHours, dataDir, sys, names, min, agg, ev }`
where `min` holds the last 48 hours of minute readings, `agg` the 15-minute history, `ev` the events,
`names` every current process name and `sys` a few system facts (fast startup, VBS, GPUs…).
