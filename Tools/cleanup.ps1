# Daily cleanup of regenerated junk (CLAUDE.md -> "Прибирання хламу").
#   .\Tools\cleanup.ps1            -- once a day: deletes safe junk, lists arena runs to ask about
#   .\Tools\cleanup.ps1 -Force     -- run again even if already done today
#   .\Tools\cleanup.ps1 -Arena a,b -- also delete these ArenaData runs (only after the user agreed)
param([switch]$Force, [string[]]$Arena = @())

$root   = Split-Path -Parent $PSScriptRoot
$game   = Join-Path $root 'SailingGame'
$marker = Join-Path $game 'Logs\cleanup_last.txt'
$today  = (Get-Date).ToString('yyyy-MM-dd')

function Get-SizeGB($p) {
    if (-not (Test-Path $p)) { return 0 }
    [math]::Round(((Get-ChildItem $p -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1GB, 2)
}

if (-not $Force -and $Arena.Count -eq 0 -and (Test-Path $marker) -and ((Get-Content $marker -Raw).Trim() -eq $today)) {
    Write-Output "[cleanup] already done today ($today). Use -Force to run again."
    exit 0
}

$drive  = (Get-Item $root).PSDrive
$before = (Get-PSDrive $drive.Name).Free
$cutDay = (Get-Date).AddDays(-1)
$cut3   = (Get-Date).AddDays(-3)

# 1. Blender simulation caches (VDB): effects are already baked into textures.
$cache = Join-Path $root 'Blender\Cache'
if (Test-Path $cache) {
    Write-Output ("[cleanup] Blender\Cache: {0} GB" -f (Get-SizeGB $cache))
    Get-ChildItem $cache -Force | Remove-Item -Recurse -Force -Confirm:$false
}

# 2. Auto-capture screenshots in builds, older than a day (islands, startup, deckaim — -captureDeckAim, #136 — and the rest).
Get-ChildItem (Join-Path $game 'Builds') -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $shots = Join-Path $_.FullName 'Screenshots'
    if (Test-Path $shots) {
        $old = Get-ChildItem $shots -Recurse -File -Force | Where-Object LastWriteTime -lt $cutDay
        if ($old) {
            Write-Output ("[cleanup] {0}\Screenshots: {1} files, {2} GB" -f $_.Name, $old.Count, [math]::Round(($old | Measure-Object Length -Sum).Sum / 1GB, 2))
            $old | Remove-Item -Force -Confirm:$false
        }
    }
    # 3. Logs and battle records in builds, older than 3 days.
    foreach ($sub in 'Logs', 'BattleData') {
        $dir = Join-Path $_.FullName $sub
        if (Test-Path $dir) {
            $old = Get-ChildItem $dir -Recurse -File -Force | Where-Object LastWriteTime -lt $cut3
            # Replays the player gave a name to stay (MECHANICS.md M11.11, #188): "name" in replay_<id>.info.json.
            $named = @(Get-ChildItem (Join-Path $dir 'replays') -Filter 'replay_*.info.json' -File -ErrorAction SilentlyContinue | Where-Object {
                try { [bool](Get-Content $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).name } catch { $false }
            } | ForEach-Object { $_.Name -replace '\.info\.json$', '' })
            if ($named.Count -gt 0) {
                $old = $old | Where-Object { $named -notcontains ($_.Name -replace '\.(info\.json|jsonl)$', '') }
            }
            if ($old) {
                Write-Output ("[cleanup] {0}\{1}: {2} files older than 3 days" -f $_.Name, $sub, $old.Count)
                $old | Remove-Item -Force -Confirm:$false
            }
        }
    }
}

# 4. Development build older than a day: the next -dev build makes it again.
$dev = Join-Path $game 'Builds\GameDev'
if ((Test-Path $dev) -and (Get-Item $dev).LastWriteTime -lt $cutDay) {
    Write-Output ("[cleanup] Builds\GameDev: {0} GB" -f (Get-SizeGB $dev))
    Remove-Item $dev -Recurse -Force -Confirm:$false
}

# Check lists of visual runs (lock.ps1 launch -Checklist), older than 3 days.
$checks = Join-Path $env:LOCALAPPDATA 'SailingGame\checks'
if (Test-Path $checks) { Get-ChildItem $checks -File | Where-Object LastWriteTime -lt $cut3 | Remove-Item -Force -Confirm:$false }

# 5. Arena runs: delete only the ones named with -Arena (the user agreed); list the rest.
$arenaDir = Join-Path $root 'ArenaData'
foreach ($run in $Arena) {
    $p = Join-Path $arenaDir $run
    if (Test-Path $p) {
        Write-Output ("[cleanup] ArenaData\{0}: {1} GB" -f $run, (Get-SizeGB $p))
        Remove-Item $p -Recurse -Force -Confirm:$false
    }
}
if (Test-Path $arenaDir) {
    # _maps (and any _name) is the arena's map cache (M20.10), not a run: kept, never offered for deletion
    $runs = Get-ChildItem $arenaDir -Directory | Where-Object { $_.LastWriteTime -lt $cutDay -and -not $_.Name.StartsWith('_') }
    if ($runs) {
        Write-Output "[cleanup] arena runs older than a day (ask the user which to delete):"
        $runs | ForEach-Object { Write-Output ("  {0,-16} {1,6} GB  {2}" -f $_.Name, (Get-SizeGB $_.FullName), $_.LastWriteTime.ToString('yyyy-MM-dd')) }
    }
}

New-Item -ItemType Directory -Force (Split-Path $marker) | Out-Null
Set-Content $marker $today
Write-Output ("[cleanup] freed {0} GB" -f [math]::Round(((Get-PSDrive $drive.Name).Free - $before) / 1GB, 1))
