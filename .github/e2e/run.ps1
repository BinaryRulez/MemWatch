param($Project, $Name)
$ErrorActionPreference = 'Stop'
$menu = (Get-ChildItem app -Recurse -Filter UpdateMenu.cs | Select-Object -First 1).FullName
$t = [IO.File]::ReadAllText($menu)
$t = $t.Replace('private readonly NotifyIcon _tray', 'internal NotifyIcon _tray').Replace('private readonly Func<AppUpdate> _find', 'internal Func<AppUpdate> _find')
$t = $t.Replace('private ToolStripMenuItem _installItem', 'internal ToolStripMenuItem _installItem').Replace('private bool _searching', 'internal bool _searching')
$t = $t.Replace('_tray.BalloonTipClicked +=', 'TestDriver.Attach(this); _tray.BalloonTipClicked +=')
[IO.File]::WriteAllText($menu, $t + [IO.File]::ReadAllText("$PSScriptRoot/TestDriver.cs"))
dotnet build "app/$Project" -c Release -v q -p:Version=0.0.1
if ($LASTEXITCODE) { exit 1 }
$exe = Get-ChildItem app -Recurse -Filter "$Name.exe" | Where-Object FullName -like '*bin*Release*' | Select-Object -First 1
"built $($exe.FullName) $($exe.VersionInfo.FileVersion)"
New-Item -ItemType Directory "$env:PUBLIC/e2e" -Force | Out-Null
$log = "$env:PUBLIC/e2e/log.txt"
$setup = "$env:RUNNER_TEMP/$Name.exe"; Copy-Item $exe.FullName $setup
$latest = [version](gh api "repos/BinaryRulez/$env:REPO/releases/latest" --jq .tag_name).TrimStart('v')
$p = Start-Process $setup '--install --quiet --silent' -PassThru
$installed = $null; $ok = $false
for ($i = 0; $i -lt 100; $i++) {
    Start-Sleep 1
    if (Test-Path $log) {
        if (-not $installed) { $m = Select-String -Path $log -Pattern '^running (.*\.exe) ' | Select-Object -First 1; if ($m) { $installed = $m.Matches[0].Groups[1].Value } }
        if (Select-String -Path $log -Pattern '^FAIL' -Quiet) { break }
    }
    if ($installed -and (Test-Path $installed)) {
        $v = [version](Get-Item $installed).VersionInfo.FileVersion
        $run = Get-Process $Name -ErrorAction SilentlyContinue
        if ($v.ToString(3) -eq $latest.ToString(3) -and $run) { $ok = $true; break }
    }
}
if (Test-Path $log) { Get-Content $log } else { 'no log: the app did not start'; Get-Process | Where-Object MainWindowTitle | Format-Table Name, MainWindowTitle }
"installed: $installed = $(if ($installed) { (Get-Item $installed).VersionInfo.FileVersion }), expected $latest, running: $([bool](Get-Process $Name -ErrorAction SilentlyContinue))"
if (-not $ok) { exit 1 }
"UPDATED $Name 0.0.1 -> $latest"
