<#
    End-to-end smoke tests run by CI on a Windows runner.
    Uses MEMWATCH_HOME / MEMWATCH_INSTALL_DIR so nothing touches the real profile folders.
#>
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$ExpectedVersion
)
$ErrorActionPreference = 'Stop'

$root = Join-Path ([IO.Path]::GetTempPath()) ('memwatch-smoke-' + [guid]::NewGuid().ToString('N'))
$env:MEMWATCH_HOME = Join-Path $root 'home'
$env:MEMWATCH_INSTALL_DIR = Join-Path $root 'install'
$log = Join-Path $env:MEMWATCH_HOME 'data\memwatch.log'
$Exe = (Resolve-Path $Exe).Path

function Invoke-MemWatch([string]$Path, [string[]]$Arguments) {
    $p = Start-Process -FilePath $Path -ArgumentList $Arguments -Wait -PassThru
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

Step 'Uninstall (--uninstall --quiet)'
$code = Invoke-MemWatch $installed @('--uninstall', '--quiet')
if ($code -ne 0) { Fail "--uninstall exited with $code" }
Start-Sleep -Seconds 8
if (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name MemWatch -ErrorAction SilentlyContinue) { Fail 'autostart still registered' }
if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MemWatch') { Fail '"Installed apps" entry still present' }
if (Test-Path $lnk) { Fail 'shortcut still present' }
if (Test-Path $env:MEMWATCH_INSTALL_DIR) { Fail 'install folder not removed' }
if (-not (Test-Path (Join-Path $env:MEMWATCH_HOME 'data'))) { Fail 'quiet uninstall must keep the history' }

Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
Write-Host 'All smoke tests passed.' -ForegroundColor Green
