<#
    Installs or updates MemWatch for the current user (no administrator rights needed).

        irm https://raw.githubusercontent.com/BinaryRulez/MemWatch/main/install.ps1 | iex

    Downloads MemWatch.exe from the latest GitHub release, checks its SHA-256 and runs it with --install.
#>
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $repo = 'BinaryRulez/MemWatch'
    $headers = @{ 'User-Agent' = 'MemWatch-installer' }

    Write-Host 'MemWatch: looking for the latest release...'
    $release = Invoke-RestMethod -UseBasicParsing -Headers $headers -Uri "https://api.github.com/repos/$repo/releases/latest"
    $exeAsset = $release.assets | Where-Object { $_.name -eq 'MemWatch.exe' } | Select-Object -First 1
    $shaAsset = $release.assets | Where-Object { $_.name -eq 'MemWatch.exe.sha256' } | Select-Object -First 1
    if (-not $exeAsset) { throw "Release $($release.tag_name) has no MemWatch.exe." }

    $dir = Join-Path $env:TEMP 'MemWatch-setup'
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $exe = Join-Path $dir "MemWatch-$($release.tag_name).exe"

    Write-Host "Downloading MemWatch $($release.tag_name)..."
    Invoke-WebRequest -UseBasicParsing -Headers $headers -Uri $exeAsset.browser_download_url -OutFile $exe

    if ($shaAsset) {
        $shaFile = "$exe.sha256"
        Invoke-WebRequest -UseBasicParsing -Headers $headers -Uri $shaAsset.browser_download_url -OutFile $shaFile
        $expected = ((Get-Content -Raw $shaFile).Trim() -split '\s+')[0]
        $actual = (Get-FileHash -Algorithm SHA256 $exe).Hash
        if ($expected -ne $actual) { Remove-Item $exe -Force; throw 'Checksum mismatch: the download is corrupted. Please try again.' }
    }

    Write-Host 'Installing...'
    $p = Start-Process -FilePath $exe -ArgumentList '--install' -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "The installer failed (exit code $($p.ExitCode)). See $env:LOCALAPPDATA\MemWatch\data\memwatch.log" }
    Write-Host "MemWatch $($release.tag_name) is installed and running: look for the chip icon near the clock." -ForegroundColor Green
}
