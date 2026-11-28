# Installs the AppGroup "notification badges" fork over the existing App Group install.
# - Backs up the current program folder, your data (%LOCALAPPDATA%\AppGroup) and the pinned
#   group shortcuts to Documents\AppGroup-backups\<timestamp> first.
# - Your groups and settings are NOT copied anywhere: the fork reads the same data folder.
# - Only the file copy into C:\Program Files needs admin (you'll get one UAC prompt).
# Undo with rollback-to-upstream.ps1.

$ErrorActionPreference = 'Stop'

$src  = Join-Path $PSScriptRoot 'dist\AppGroup-badges-x64'
$dest = 'C:\Program Files\App Group'
$data = Join-Path $env:LOCALAPPDATA 'AppGroup'
$pins = Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'
$backup = Join-Path ([Environment]::GetFolderPath('MyDocuments')) ("AppGroup-backups\" + (Get-Date -Format 'yyyyMMdd-HHmmss'))

if (-not (Test-Path (Join-Path $src 'AppGroup.exe'))) { throw "Fork build not found at $src" }
if (-not (Test-Path (Join-Path $dest 'AppGroup.exe'))) { throw "App Group install not found at $dest" }

Write-Host "1/5  Backing up to $backup" -ForegroundColor Cyan
New-Item -ItemType Directory -Force $backup | Out-Null
Copy-Item $dest (Join-Path $backup 'program') -Recurse
Copy-Item $data (Join-Path $backup 'data') -Recurse
New-Item -ItemType Directory -Force (Join-Path $backup 'pins') | Out-Null
$sh = New-Object -ComObject WScript.Shell
Get-ChildItem $pins -Filter *.lnk | Where-Object { $sh.CreateShortcut($_.FullName).TargetPath -like '*AppGroup.exe' } |
    Copy-Item -Destination (Join-Path $backup 'pins')
$progCount = (Get-ChildItem (Join-Path $backup 'program') -Recurse -File).Count
$origCount = (Get-ChildItem $dest -Recurse -File).Count
if ($progCount -ne $origCount) { throw "Program backup incomplete ($progCount of $origCount files) - nothing was changed." }
Write-Host "     program: $progCount files, data + $((Get-ChildItem (Join-Path $backup 'pins')).Count) pinned group shortcuts saved"

Write-Host "2/5  Closing App Group" -ForegroundColor Cyan
Get-Process AppGroup -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

Write-Host "3/5  Copying fork into $dest (approve the UAC prompt)" -ForegroundColor Cyan
$copyScript = Join-Path $env:TEMP 'appgroup-fork-copy.ps1'
@'
param([string]$Src, [string]$Dest)
robocopy $Src $Dest /E /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
exit ([int]($LASTEXITCODE -ge 8))
'@ | Set-Content $copyScript -Encoding UTF8
$p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -WindowStyle Hidden `
    -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$copyScript`" -Src `"$src`" -Dest `"$dest`""
Remove-Item $copyScript -ErrorAction SilentlyContinue
if ($p.ExitCode -ne 0) { throw "Copy failed (exit $($p.ExitCode)). Run rollback-to-upstream.ps1 -BackupPath '$backup' to restore." }

Write-Host "4/5  Verifying" -ForegroundColor Cyan
$ver = (Get-Item (Join-Path $dest 'AppGroup.exe')).VersionInfo.FileVersion
$want = (Get-Item (Join-Path $src 'AppGroup.exe')).VersionInfo.FileVersion
if ($ver -ne $want) { throw "Unexpected version after copy: $ver (expected $want)" }
Write-Host "     AppGroup.exe is now $ver (fork)"

Write-Host "5/5  Starting App Group" -ForegroundColor Cyan
Start-Process (Join-Path $dest 'AppGroup.exe') -ArgumentList '--silent'

# Builds before 1.6.2 baked badges into the pinned icons. The fork now puts those pins back on
# their original icons at startup; wait for that, then offer an Explorer restart so the taskbar
# drops the cached old images.
$stale = $false
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 1
    $stale = @(Get-ChildItem $pins -Filter *.lnk | Where-Object {
        $s = $sh.CreateShortcut($_.FullName); $s.TargetPath -like '*AppGroup.exe' -and $s.IconLocation -like '*\AppGroup\Badges\*' }).Count -gt 0
    if (-not $stale) { break }
}
if (Test-Path (Join-Path $backup 'pins')) {
    $hadBaked = @(Get-ChildItem (Join-Path $backup 'pins') -Filter *.lnk | Where-Object { $sh.CreateShortcut($_.FullName).IconLocation -like '*\AppGroup\Badges\*' }).Count -gt 0
    if ($hadBaked) {
        $ans = Read-Host "Restart Explorer now to clear old badge images baked into pinned icons? Open File Explorer windows will close. (Y/n)"
        if ($ans -notmatch '^[nN]') {
            Get-Process explorer -ErrorAction SilentlyContinue | Stop-Process -Force
            Start-Sleep -Seconds 2
            if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
        }
        else { Write-Host "     Later, use App Group > (tray) Force Taskbar Update to clear them." }
    }
}

Write-Host ""
Write-Host "Done. Backup: $backup" -ForegroundColor Green
Write-Host "Badges appear within a few seconds of an app in a pinned group getting notifications."
Write-Host "Toggle: App Group > Settings > Others > Notification badges.  Log: $data\Badges\badges.log"
