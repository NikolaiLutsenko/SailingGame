# Cloud bench (issue #58): what the clouds, the rain and the sun shafts cost, part by part, in fixed scenes.
#
#   .\cloudbench.ps1 [-Run name] [-Scene storm,dawn] [-Seeds 1,2] [-Only clouds,rain] [-Release]
#   .\cloudbench.ps1 -Report -Run name          the table again from a run's logs
#   .\cloudbench.ps1 -Shots -Run name -Scene broken -Seeds 1   no sweep: a screenshot per clouds variant (issue #58)
#
# Every scene x seed is one launch of the game: -captureIslands -capturePerf with the scene's weather, the camera held
# still at -captureView degrees from the sun's bearing, the same map (-captureSeed) and the same clouds over the camera
# (-captureCloudSeed), no islands drawn (-captureNoIslands: only the sea, the ships and the sky). The perf sweep (PerfSweep, -sweepOnly) measures each part off between full-scene windows.
# The dev build (Builds\GameDev) gives the GPU time of every pass; -Release runs Builds\Game (frame times only).
# Results: SailingGame\Logs\CloudBench\<Run>\ — a perf log and a Player log per launch, report.txt.
# Windowed (PLAN_Perf: full screen looks like a broken game); the player's settings in the registry are saved before
# and put back after (a capture run must not leave its screen or choices to the player).
param(
    [string]$Run = (Get-Date -Format 'yyyyMMdd_HHmm'),
    [string[]]$Scene = @(),
    [int[]]$Seeds = @(1, 2),
    [string]$Only = 'clouds,rain',
    [int]$MapSeed = 4242,
    [switch]$NoSlot,   # the map made from -captureSeed every launch, not read from the slot's map cache
    [switch]$Release,
    [switch]$Report,
    [string[]]$Extra = @(),   # more game arguments, e.g. -Extra '-cloudHeat','5'
    [switch]$Shots   # no sweep: the clouds frozen, a shot per optimisation variant into <run>/<scene>_s<seed>/
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$game = Join-Path $root 'SailingGame'
$build = if ($Release) { Join-Path $game 'Builds\Game' } else { Join-Path $game 'Builds\GameDev' }
$exe = Join-Path $build 'SailingGame.exe'
$out = Join-Path $game "Logs\CloudBench\$Run"

# name: time, state, cloudiness, what falls, biome, view (0 = into the sun)
$scenes = [ordered]@{
    storm    = @('Day',  'Storm',  'Broken',   'Storm', '',         90)
    broken   = @('Day',  'Strong', 'Broken',   'None',  '',         90)
    overcast = @('Day',  'Fresh',  'Overcast', 'None',  '',         90)
    dawn     = @('Dawn', 'Fresh',  'Squally',  'None',  '',         0)
    snow     = @('Day',  'Strong', 'Overcast', 'Snow',  'Northern', 90)
    # a cumulonimbus tower and one with an anvil in view (run with -Seeds 1; the user picked the views): the clouds'
    # own numbers over the weather's (few base clouds, big cumulonimbus), no rain
    cb       = @('Day',  'Strong', 'Broken',   'None',  '',         135, @('-captureCover', '0.25', '-captureStorms', '5', '-captureStormSize', '1'))
    anvil    = @('Day',  'Strong', 'Broken',   'None',  '',         180, @('-captureCover', '0.25', '-captureStorms', '5', '-captureStormSize', '1', '-captureAnvils', '3'))
}

if (-not $Report) {
    if (-not (Test-Path $exe)) { throw "No build at $exe" }
    if (Get-Process SailingGame -ErrorAction SilentlyContinue) { throw 'SailingGame.exe is running: close it first' }
    New-Item -ItemType Directory -Force $out | Out-Null
    $key = 'HKCU\Software\DefaultCompany\SailingGame'
    $saved = Join-Path $out 'player_prefs.reg'
    & reg export $key $saved /y | Out-Null
    try {
    $names = if ($Scene.Count) { $Scene } else { @($scenes.Keys) }
    foreach ($n in $names) {
        $s = $scenes[$n]
        if (-not $s) { throw "Unknown scene $n (known: $($scenes.Keys -join ', '))" }
        foreach ($seed in $Seeds) {
            $tag = "${n}_s$seed"
            # The map from the quick start's cache (issue #40, M11.9): a -slotFile of this map seed, its map kept whole in
            # the build's QuickStart/maps after the first launch (~13 s of map generation -> ~0.6 s). The slot's weather
            # is overridden by the -capture weather keys below
            if ($NoSlot) { $mapArgs = @('-captureSeed', $MapSeed) }
            else {
                $north = [bool]$s[4]
                $slot = Join-Path $out ("slot_{0}_{1}.json" -f $MapSeed, $(if ($north) { 'north' } else { 'temperate' }))
                if (-not (Test-Path $slot)) {
                    [ordered]@{ player = 'HMS Victory (1765)'; enemy = 'HMS Victory (1765)'; mode = 0; difficulty = 1; captains = @()
                        biome = $(if ($north) { 'Northern' } else { 'Temperate' }); time = $s[0]; state = $s[1]; clouds = $s[2]; precipitation = -1
                        weatherSeed = 1; mapSeed = $MapSeed; ice = $north; startSeed = 1; spotSeed = 1; x = 0; z = 0; yaw = 0
                        playerSails = 'New canvas'; enemySails = 'New canvas' } | ConvertTo-Json | Set-Content -Encoding utf8 $slot
                }
                $mapArgs = @('-slotFile', $slot)
            }
            $a = @('-captureIslands', '-capturePerf') + $mapArgs + @(
                   '-captureTime', $s[0], '-captureState', $s[1], '-captureClouds', $s[2], '-captureFall', $s[3],
                   '-captureView', $s[5], '-captureCloudSeed', $seed, '-sweepOnly', $Only, '-captureNoIslands', '-mute',
                   '-screen-fullscreen', '0', '-screen-width', '1920', '-screen-height', '1080',
                   '-logFile', (Join-Path $out "$tag.player.log"))
            if ($s[4]) { $a += @('-captureBiome', $s[4]) }
            if ($s.Count -gt 6) { $a += $s[6] }
            if ($Shots) { $a += @('-captureCloudShots', (Join-Path $out $tag)) }
            $a += $Extra
            Write-Output ("[bench] {0} {1}  ({2})" -f (Get-Date -Format 'HH:mm:ss'), $tag, ($s[0..3] -join ' '))
            # the build's perf.log goes on from launch to launch: only what this one added is its own
            $perf = Join-Path $build 'Logs\perf.log'
            $from = if (Test-Path $perf) { (Get-Item $perf).Length } else { 0 }
            $p = Start-Process $exe -ArgumentList $a -PassThru
            if (-not $p.WaitForExit(15 * 60 * 1000)) { $p.Kill(); Write-Output "[bench] $tag timed out, stopped" }
            if ($Shots) { continue }
            $bytes = [System.IO.File]::ReadAllBytes($perf)
            if ($bytes.Length -lt $from) { $from = 0 }   # begun anew
            [System.IO.File]::WriteAllBytes((Join-Path $out "$tag.perf.log"), $bytes[$from..($bytes.Length - 1)])
        }
    }
    }
    finally {
        # (reg writes its "completed" to stderr: run apart, or PowerShell takes it for an error)
        if (Test-Path $saved) { Start-Process reg -ArgumentList 'import', "`"$saved`"" -Wait -NoNewWindow; Write-Output "[bench] player settings put back from $saved" }
    }
}
if (-not $Shots) { & python (Join-Path $PSScriptRoot 'cloudbench.py') $out }
