# The stand for the far islands (World/IslandStandCapture): one launch, every distance, and it waits for the next round.
#   stand.ps1 start -Isle 80 -Bearing 219 -Km 1,5,10,15,20,30,39     starts it, comes back when the pictures are there
#   stand.ps1 again -Lines 'km 10 20','material _FarRockLook 3 0.3'   another round with other numbers, no restart
#   stand.ps1 quit
# It measures nothing: a visual launch, the other copies' builds go on. It closes by itself after 20 minutes without a round.
# The pictures: Builds/GameMono/Screenshots/stand; python sheet.py <radius, m> <width to show, m> lays them out.
param([ValidateSet('start','again','quit')][string]$Do, [int]$Seed = 1, [int]$Isle = 80, [int]$Bearing = 219, [int[]]$Km = @(1,5,10,15,20,30,39), [string[]]$Lines = @())
$root = (Resolve-Path "$PSScriptRoot/../..").Path; $dir = "$root/SailingGame/Builds/GameMono/Screenshots/stand"
New-Item -ItemType Directory -Force $dir | Out-Null
$wait = { param($sec) $end = (Get-Date).AddSeconds($sec); while (-not (Test-Path "$dir/done") -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 500 }; if (Test-Path "$dir/done") { "round done in $(Get-Content "$dir/done") s" } else { 'NOT done' } }
if ($Do -eq 'start') {
    Remove-Item "$dir/*.png", "$dir/done", "$dir/again" -ErrorAction SilentlyContinue
    & "$root/Tools/lock.ps1" launch -Profile visual-mono -UntilClosed -Wait -MaxWaitMin 60 -Purpose "#358 стенд островів" -Arguments "-captureIslands -capturePreset 1 -voyageSeed $Seed -voyageAt $Isle -islandStand `"$Bearing $($Km -join ' ')`" -screen-fullscreen 0 -screen-width 1920 -screen-height 1080"
    & $wait 240
}
elseif ($Do -eq 'again') { Remove-Item "$dir/done" -ErrorAction SilentlyContinue; Set-Content "$dir/again" (@($Lines) + '') ; & $wait 120 }
else {
    # till it has gone: a start right after took the file away before the game had read it, and the game stayed open
    $exe = (Resolve-Path "$root/SailingGame/Builds/GameMono/SailingGame.exe").Path
    $on = { Get-CimInstance Win32_Process -Filter "Name='SailingGame.exe'" | Where-Object { $_.ExecutablePath -eq $exe -and $_.CommandLine -match '-islandStand' } }
    if (& $on) { Set-Content "$dir/again" 'quit'; $end = (Get-Date).AddSeconds(30); while ((& $on) -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 500 } }
    if (& $on) { 'the stand is STILL OPEN' } else { 'the stand is closed' }
}
