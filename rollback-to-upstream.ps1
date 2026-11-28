# Restores the original App Group program files from a backup made by install-fork.ps1
# and points every pinned group back at its normal (unbadged) icon.
# Usage:  .\rollback-to-upstream.ps1                 (uses the newest backup)
#         .\rollback-to-upstream.ps1 -BackupPath <folder>

param([string]$BackupPath)
$ErrorActionPreference = 'Stop'

$dest = 'C:\Program Files\App Group'
$data = Join-Path $env:LOCALAPPDATA 'AppGroup'
$pins = Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'

if (-not $BackupPath) {
    $root = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'AppGroup-backups'
    # newest backup that holds the original upstream build (1.6.0), not an earlier fork install
    $all = Get-ChildItem $root -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending
    $BackupPath = $all | Where-Object {
        $exe = Join-Path $_.FullName 'program\AppGroup.exe'
        (Test-Path $exe) -and (Get-Item $exe).VersionInfo.FileVersion -eq '1.6.0.0' } |
        Select-Object -First 1 -ExpandProperty FullName
    if (-not $BackupPath) { $BackupPath = $all | Select-Object -First 1 -ExpandProperty FullName }
}
$prog = Join-Path $BackupPath 'program'
if (-not $BackupPath -or -not (Test-Path (Join-Path $prog 'AppGroup.exe'))) { throw "No usable backup found ($BackupPath)" }
Write-Host "Restoring from $BackupPath" -ForegroundColor Cyan

Get-Process AppGroup -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

$copyScript = Join-Path $env:TEMP 'appgroup-rollback-copy.ps1'
@'
param([string]$Src, [string]$Dest)
robocopy $Src $Dest /MIR /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
exit ([int]($LASTEXITCODE -ge 8))
'@ | Set-Content $copyScript -Encoding UTF8
$p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -WindowStyle Hidden `
    -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$copyScript`" -Src `"$prog`" -Dest `"$dest`""
Remove-Item $copyScript -ErrorAction SilentlyContinue
if ($p.ExitCode -ne 0) { throw "Restore copy failed (exit $($p.ExitCode))" }

# Pins that currently show a badge-folder icon -> back to the group's own icon.
$groups = Get-Content (Join-Path $data 'appgroups.json') -Raw | ConvertFrom-Json
$sh = New-Object -ComObject WScript.Shell
Get-ChildItem $pins -Filter *.lnk | ForEach-Object {
    $s = $sh.CreateShortcut($_.FullName)
    if ($s.TargetPath -like '*AppGroup.exe' -and $s.IconLocation -like '*\AppGroup\Badges\*') {
        $name = [regex]::Match($s.Arguments, '"([^"]+)"\s*$').Groups[1].Value
        $g = $groups.PSObject.Properties.Value | Where-Object { $_.groupName -eq $name } | Select-Object -First 1
        if ($g -and $g.groupIcon) { $s.IconLocation = "$($g.groupIcon),0"; $s.Save(); Write-Host "  reset icon: $name" }
    }
}

Start-Process (Join-Path $dest 'AppGroup.exe') -ArgumentList '--silent'
Write-Host "Restored $((Get-Item (Join-Path $dest 'AppGroup.exe')).VersionInfo.FileVersion). If a pin still shows an old badge, use App Group > Force Taskbar Update." -ForegroundColor Green
