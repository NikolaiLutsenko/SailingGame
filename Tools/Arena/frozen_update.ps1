# Frozen arena tree (<parent>\SailingGame_arena, a git worktree of this repo): move it to the committed main and build
# its exe there, so arena runs play committed code only (no uncommitted work of this tree, no rebuilds of the working
# build). Arena.bat offers it when main has mechanics commits (MECHANICS.md changed) past the frozen tree's commit.
#   frozen_update.ps1            update + build
#   frozen_update.ps1 -Check     only print the mechanics commits the frozen tree lacks (exit 0 = up to date, 1 = behind)
param([switch]$Check, [string]$Unity = 'E:/Unity/Editors/6000.3.30f1/Editor/Unity.exe')
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$frozen = Join-Path (Split-Path $root -Parent) 'SailingGame_arena'
if (-not (Test-Path (Join-Path $frozen '.git'))) { Write-Host "No frozen arena tree at $frozen"; exit 2 }

$at = (git -C $frozen rev-parse HEAD).Trim()
$behind = @(git -C $root log --format='%h %ad %an | %s' --date=format:'%m-%d %H:%M' "$at..main" -- MECHANICS.md)
if ($Check) { $behind | ForEach-Object { Write-Host "  $_" }; exit $(if ($behind.Count -gt 0) { 1 } else { 0 }) }

# Never under a running run: the copies play this exe
$copies = @(Get-CimInstance Win32_Process -Filter "Name='SailingGame.exe'" | Where-Object { $_.CommandLine -match '\s-arena(\s|$)' })
if ($copies.Count -gt 0) { Write-Host "$($copies.Count) arena copies are running: stop the run first."; exit 1 }
if (@(git -C $frozen status --porcelain -- SailingGame/Assets).Count -gt 0) { Write-Host "The frozen tree has uncommitted game files: not touched."; exit 1 }
$unityOpen = @(Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" | Where-Object { $_.CommandLine -match 'SailingGame_arena' })
if ($unityOpen.Count -gt 0) { Write-Host "Unity has the frozen tree open: close it first."; exit 1 }

git -C $frozen checkout --quiet --detach main
$now = (git -C $frozen log --oneline -1)
Write-Host "Frozen tree: $now"
Write-Host 'Building (a few minutes)...'
$log = Join-Path $frozen 'SailingGame\Logs\build.log'
$p = Start-Process $Unity -ArgumentList '-batchmode', '-quit', '-projectPath', "`"$frozen\SailingGame`"", '-executeMethod', 'SailingGame.EditorTools.PerfBuild.BuildBatch', '-logFile', "`"$log`"" -Wait -PassThru -WindowStyle Hidden
$ok = $p.ExitCode -eq 0 -and (Select-String -Path $log -Pattern 'Build Finished, Result: Success' -Quiet)
if (-not $ok) {
    Select-String -Path $log -Pattern 'error CS|Build Finished' | Select-Object -Last 10 | ForEach-Object { Write-Host $_.Line }
    Write-Host "Build FAILED (exit $($p.ExitCode)), log: $log"; exit 1
}
Write-Host "Built: $now"
Write-Host 'Runs played before this build are not comparable with new ones: run the base (no flags) again.'
exit 0
