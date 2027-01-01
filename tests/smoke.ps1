<#
    End-to-end smoke tests run by CI on a Windows runner.
    Uses MEMWATCH_HOME / MEMWATCH_INSTALL_DIR so nothing touches the real profile folders.
#>
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$ExpectedVersion,
    [switch]$Quick   # without the traces that take half a minute each: they are in long-test.yml
)
$ErrorActionPreference = 'Stop'

$root = Join-Path ([IO.Path]::GetTempPath()) ('memwatch-smoke-' + [guid]::NewGuid().ToString('N'))
$env:MEMWATCH_HOME = Join-Path $root 'home'
$env:MEMWATCH_INSTALL_DIR = Join-Path $root 'install'
$log = Join-Path $env:MEMWATCH_HOME 'data\memwatch.log'
$Exe = (Resolve-Path $Exe).Path

# Waits for the process itself only (Start-Process -Wait would also wait for the tray app the installer starts).
function Invoke-MemWatch([string]$Path, [string[]]$Arguments, [int]$TimeoutSeconds = 120) {
    $p = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru
    $null = $p.Handle
    if (-not $p.WaitForExit($TimeoutSeconds * 1000)) { $p.Kill(); Fail "MemWatch $($Arguments -join ' ') did not exit within $TimeoutSeconds s" }
    return $p.ExitCode
}
function Fail([string]$Message) {
    if (Test-Path $log) { Write-Host '--- memwatch.log ---'; Get-Content $log | Write-Host }
    throw $Message
}
function Step([string]$Name) { Write-Host "==> $Name" -ForegroundColor Cyan }

Step 'Self-test'
$code = Invoke-MemWatch $Exe @('--selftest')
if ($code -ne 0) { Fail "--selftest exited with $code" }

Step 'One reading (--once)'
$code = Invoke-MemWatch $Exe @('--once')
if ($code -ne 0) { Fail "--once exited with $code" }
$minute = Get-ChildItem (Join-Path $env:MEMWATCH_HOME 'data\minute') -Filter *.jsonl | Select-Object -First 1
if (-not $minute) { Fail 'no minute file written' }
$sample = Get-Content $minute.FullName -TotalCount 1 | ConvertFrom-Json
if ($sample.used -le 0 -or $sample.tot -le 0) { Fail "implausible reading: used=$($sample.used) tot=$($sample.tot)" }
if (@($sample.p).Count -lt 5) { Fail 'process list is too short' }
Write-Host ("    used {0:N0} MB of {1:N0} MB, unattributed {2:N0} MB, {3} processes" -f $sample.used, $sample.tot, $sample.na, $sample.n)
$dataJs = Join-Path $env:MEMWATCH_HOME 'web\data.js'
if (-not (Test-Path $dataJs)) { Fail 'data.js missing' }
$js = Get-Content $dataJs -Raw
foreach ($needle in @('"min":[', '"agg":[', '"ev":[', '"sys":{')) { if (-not $js.Contains($needle)) { Fail "data.js lacks $needle" } }
if (-not (Test-Path (Join-Path $env:MEMWATCH_HOME 'web\dashboard.html'))) { Fail 'dashboard.html missing' }
$events = Join-Path $env:MEMWATCH_HOME 'data\events.jsonl'
if (Test-Path $events) { Write-Host ('    {0} events imported from the System log' -f (Get-Content $events).Count) }

Step 'Pool tags written by --once'
$ptFile = Join-Path $env:MEMWATCH_HOME 'data\pooltags.jsonl'
if (-not (Test-Path $ptFile)) { Fail 'pooltags.jsonl missing' }
$pt = Get-Content $ptFile -TotalCount 1 | ConvertFrom-Json
if (@($pt.tags).Count -lt 20) { Fail "too few pool tags: $(@($pt.tags).Count)" }
Write-Host ("    {0} tags, non-paged {1:N0} MB, paged {2:N0} MB (counters: {3:N0} / {4:N0} MB)" -f @($pt.tags).Count, $pt.np, $pt.pp, $sample.np, $sample.ppv)
if ($pt.np -lt $sample.np * 0.3 -or $pt.np -gt $sample.np * 3) { Fail 'pool tag total does not match the non-paged pool counter' }
if ($js -notmatch '"pt":\[\{') { Fail 'data.js lacks pool tag readings' }

Step 'Native measurements with administrator rights (--probe)'
$probe = Join-Path $root 'probe-admin.json'
$code = Invoke-MemWatch $Exe @('--probe', $probe)
if ($code -ne 0 -or -not (Test-Path $probe)) { Fail "--probe exited with $code" }
$p = Get-Content $probe -Raw | ConvertFrom-Json
Write-Host ('    elevated={0} poolTags={1} ({2} tags) pageUse={3} hypervisorMB={4} compressedMB={5} gpuSharedMB={6} gpu={7}' -f $p.elevated, $p.poolTags, $p.poolTagCount, $p.pageUse, $p.hypervisorMB, $p.compressedMB, $p.gpuSharedMB, $p.gpuAdapters)
if ($null -eq $p.gpuSharedMB) { Fail "GPU memory reading missing: $($p.counters)" }
if ($p.poolTags -ne 'ok') { Fail "pool tags: $($p.poolTags)" }
if ($p.elevated) {
    if ($p.pageUse -ne 'ok') { Fail "page-by-page breakdown: $($p.pageUse)" }
    $u = $p.pageUseLine | ConvertFrom-Json
    $active = 0; foreach ($k in 'priv','file','pfm','pt','pp','np','pte','sess','meta','awe','lock','kstk','other') { $active += $u.$k }
    $sum = $active + $u.zero + $u.free + $u.sb + $u.mod + $u.bad
    $ram = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1MB
    Write-Host ('    pages: total {0:N0} MB (RAM {1:N0} MB) · private {2:N0} · page tables {3:N0} · non-paged {4:N0} · driver-locked {5:N0} · other {6:N0} · standby {7:N0} · free {8:N0} · {9} s' -f $u.tot, $ram, $u.priv, $u.pt, $u.np, $u.lock, $u.other, $u.sb, ($u.free + $u.zero), $u.sec)
    if ([math]::Abs($sum - $u.tot) -gt $u.tot * 0.01) { Fail "page categories ($sum MB) do not add up to the total ($($u.tot) MB)" }
    if ($u.tot -lt $ram * 0.85 -or $u.tot -gt $ram * 1.15) { Fail "page total $($u.tot) MB is far from the installed RAM $ram MB" }
    if ($u.priv -le 0 -or $u.pt -le 0 -or $u.np -le 0) { Fail 'implausible page breakdown (private, page tables or non-paged pool at 0)' }
    Write-Host ('    file-system filters: {0} · {1}' -f $p.miniFilters, $p.miniFilterList)
    if (-not ($p.miniFilters -is [int] -or $p.miniFilters -is [long]) -or $p.miniFilters -lt 3) { Fail "file-system filters: $($p.miniFilters)" }
    if ($p.miniFilterList -notmatch 'WdFilter|FileInfo|bindflt|luafv|wcifs') { Fail 'no well-known Microsoft filter in the list' }
}

if (-not $Quick) {
Step 'Native measurements without administrator rights (runas /trustlevel, informative)'
$probeUser = Join-Path $root 'probe-user.json'
try {
    Start-Process runas.exe -ArgumentList @('/trustlevel:0x20000', "`"$Exe --probe $probeUser`"") -WindowStyle Hidden
    for ($i = 0; $i -lt 30 -and -not (Test-Path $probeUser); $i++) { Start-Sleep -Seconds 1 }
    if (Test-Path $probeUser) { Write-Host ('    ' + (Get-Content $probeUser -Raw)) } else { Write-Host '    (no result: runas /trustlevel did not run here)' -ForegroundColor Yellow }
} catch { Write-Host "    (runas failed: $_)" -ForegroundColor Yellow }
}

Step 'One advanced reading (--advanced-once)'
$pagesOut = Join-Path $root 'pages.jsonl'
$code = Invoke-MemWatch $Exe @('--advanced-once', $pagesOut)
if ($p.elevated) {
    if ($code -ne 0 -or -not (Test-Path $pagesOut)) { Fail "--advanced-once exited with $code" }
    $l = Get-Content $pagesOut -TotalCount 1 | ConvertFrom-Json
    if ($l.tot -le 0) { Fail 'empty advanced reading' }
}

if (-not $Quick -and $p.elevated) {
    Step 'Pool tag trace with call stacks (--pooltrace FMfn, 25 s)'
    $traceOut = Join-Path $root 'pooltrace.json'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $code = Invoke-MemWatch $Exe @('--pooltrace', $traceOut, '--tag', 'FMfn', '--seconds', '25')
    if (-not (Test-Path $traceOut)) { Fail "--pooltrace exited with $code and wrote nothing" }
    $tr = Get-Content $traceOut -Raw | ConvertFrom-Json
    Write-Host ('    {0:N0} s · allocations {1} · frees {2} · stacks {3} · not freed {4} ({5} KB) · error: {6}' -f $sw.Elapsed.TotalSeconds, $tr.allocs, $tr.frees, $tr.stacks, $tr.outN, $tr.outKb, $tr.err)
    foreach ($o in @($tr.owners)) { Write-Host ('      {0} ({1}) · {2} allocations · {3} not freed, {4} KB' -f $o.m, $o.company, $o.allocs, $o.n, $o.kb) }
    foreach ($o in @($tr.procs)) { Write-Host ('      process {0} · {1} not freed, {2} KB' -f $o.m, $o.n, $o.kb) }
    if ($tr.err) { Fail "pool trace: $($tr.err)" }
    if ($tr.allocs -lt 10) { Fail 'pool trace: no FMfn allocation recorded' }
    if ($tr.stacks -lt $tr.allocs * 0.5) { Fail 'pool trace: most allocations have no call stack' }
    if (@($tr.owners | Where-Object { $_.m -like '*.sys' }).Count -lt 1) { Fail 'pool trace: no driver found above the filter manager' }
    if (Test-Path (Join-Path $env:MEMWATCH_HOME 'data\trace\pool.etl')) { Fail 'pool trace: the .etl file was not deleted' }
}

Step 'Install (--install --quiet --no-launch)'
$code = Invoke-MemWatch $Exe @('--install', '--quiet', '--no-launch')
if ($code -ne 0) { Fail "--install exited with $code" }
$installed = Join-Path $env:MEMWATCH_INSTALL_DIR 'MemWatch.exe'
if (-not (Test-Path $installed)) { Fail 'exe not copied to the install folder' }
$run = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name MemWatch -ErrorAction SilentlyContinue
if (-not $run -or $run.MemWatch -notlike "*$installed*") { Fail 'autostart (HKCU Run) not registered' }
$entry = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MemWatch' -ErrorAction SilentlyContinue
if (-not $entry) { Fail '"Installed apps" entry missing' }
if ($entry.DisplayVersion -ne $ExpectedVersion) { Fail "DisplayVersion is $($entry.DisplayVersion), expected $ExpectedVersion" }
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'MemWatch.lnk'
if (-not (Test-Path $lnk)) { Fail 'Start menu shortcut missing' }

Step 'Advanced measurements task (--advanced-enable)'
$code = Invoke-MemWatch $installed @('--advanced-enable')
if ($code -ne 0) { Fail "--advanced-enable exited with $code" }
schtasks.exe /Query /TN 'MemWatch Advanced' /XML | Select-String -Pattern 'RunLevel|Arguments' | ForEach-Object { Write-Host ('    ' + $_.Line.Trim()) }
if ($LASTEXITCODE -ne 0) { Fail 'the "MemWatch Advanced" task was not created' }
Start-Sleep -Seconds 3
Get-Process MemWatch -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq $installed } catch { $false } } | Stop-Process -Force -ErrorAction SilentlyContinue

Step 'Install again with launch, like install.ps1 (must return while MemWatch keeps running)'
$code = Invoke-MemWatch $Exe @('--install', '--quiet') 60
if ($code -ne 0) { Fail "--install with launch exited with $code" }
Start-Sleep -Seconds 5
$running = Get-Process MemWatch -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq $installed } catch { $false } }
if ($running) { Write-Host '    the installed copy is running in the background' }
else { Write-Host '    warning: the installed copy is not running (no interactive desktop on this runner?)' -ForegroundColor Yellow }

Step 'Uninstall (--uninstall --quiet)'
$code = Invoke-MemWatch $installed @('--uninstall', '--quiet')
if ($code -ne 0) { Fail "--uninstall exited with $code" }
for ($i = 0; $i -lt 25 -and (Test-Path $env:MEMWATCH_INSTALL_DIR); $i++) { Start-Sleep -Seconds 1 }   # the folder goes last
schtasks.exe /Query /TN 'MemWatch Advanced' 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) { Fail 'the "MemWatch Advanced" task is still there after uninstall' }
if (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name MemWatch -ErrorAction SilentlyContinue) { Fail 'autostart still registered' }
if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MemWatch') { Fail '"Installed apps" entry still present' }
if (Test-Path $lnk) { Fail 'shortcut still present' }
if (Get-Process MemWatch -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq $installed } catch { $false } }) { Fail 'the running copy was not stopped' }
if (Test-Path $env:MEMWATCH_INSTALL_DIR) { Fail 'install folder not removed' }
if (-not (Test-Path (Join-Path $env:MEMWATCH_HOME 'data'))) { Fail 'quiet uninstall must keep the history' }

Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'All smoke tests passed.' -ForegroundColor Green
exit 0  # the last native command (schtasks /Query on a removed task) leaves LASTEXITCODE at 1
