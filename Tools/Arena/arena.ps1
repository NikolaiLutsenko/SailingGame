# Arena: mass battles bot against bot, nothing drawn (MECHANICS.md M20).
#
#   .\arena.ps1 start  [-Run main] [-Workers 24] [-Battles 5000]   start, or go on after a stop (the same -Run)
#   .\arena.ps1 stop   [-Run main]                                  stop every copy at once; nothing breaks
#   .\arena.ps1 status [-Run main]                                  how far it is, in the console
#   .\arena.ps1 report [-Run main] [-Open]                          write report.html (-Open: and open it in the browser)
#   .\arena.ps1 budget [-Run main] [-First N]                       where the firing time goes -> analysis_budget.txt (#148)
#   .\arena.ps1 watch  [-Run main]                                  the report, rewritten every 20 s until Ctrl+C
#   .\arena.ps1 analyse [-Run main]                                 traits vs data, balance -> ArenaData\<Run>\analysis.txt (M20.7)
#   .\arena.ps1 pair -Run A -With B                                 battle by battle, A against B (runs with the same seeds, M20.10)
#   .\arena.ps1 diverge -Run A -With B                              the same two runs: when and why battle n parts from its twin (issue 96)
#
# A run lives in ArenaData\<Run>. Stopping (this script, closing the PC, a crash) loses only the battles being fought
# at that moment; "start" with the same -Run goes on until -Battles are in the index. -Battles larger than before
# simply adds battles to the run.
param(
    [Parameter(Position = 0)][ValidateSet('start', 'stop', 'status', 'report', 'watch', 'analyse', 'pair', 'diverge', 'budget')][string]$Command = 'status',
    [string]$Run = 'main',
    [int]$Workers = 0,          # 0 = as the run was started (24 for a new run, M20.8)
    [int]$Battles = 0,          # all copies together; 0 = as the run was started (5000 for a new run)
    [int]$Step = 0,             # physics steps a frame: 1 = as the game (default), 2 = faster, bots think at 25 Hz
    [double]$Probe = -1,        # chance a bot's decision is a coin (default 0.08)
    [string]$Level = '',        # Easy / Normal / Hard for both sides (default: random each)
    [string]$Pairs = '',        # which ships meet: 'mirror' (the same ship on both sides), or 'Victory-Trinidad,Frigate-Victory' (default: any two)
    [int]$BotSeed = -1,         # M20.10: the same ships, levels, captains and start in battle n of every run with this seed; 0 = random (default)
    [int]$WeatherSeed = -1,     # M20.10: the same weather and wind in battle n; 0 = random
    [int]$MapSeed = -1,         # M20.10: the same map and place on it in battle n (a new map every battle); 0 = random
    [int]$MapPool = -1,         # M20.10 (issue 96): with -MapSeed, battle n plays map n mod N of a fixed pool, cached in ArenaData\_maps (default 32 for a new run; 0 = a new map every battle)
    [int]$RollSeed = -1,        # M20.12 (issue 96): every throw inside battle n from (seed, n): common random numbers; 0 = off (default)
    [double]$Perturb = [double]::NaN,   # M20.12: turn over ship 0's first decision roll at or after this battle second (needs -RollSeed); negative = none (clears the run's)
    [string]$Fix = '',          # M20.11: fixes on trial in both ships of every battle, 'A,B'; 'none' clears the run's
    [string]$FixMix = '',       # each ship each of these with a chance of 50%
    [string]$FixSides = '',     # side A with them, B without; the next battle the other way round
    [string]$Scenario = '',     # M20.13: every battle a short staged scenario: 'all', a name or 'a,b'; 'none' clears the run's
    [string]$Extra = '',        # more command-line keys for every copy, e.g. '-arenaOceanEvery 10' (this start only)
    [int]$Jobs = 2,             # Unity job threads a copy (a copy with all 31 fights the other copies for the cores)
    [int]$MaxWorkers = 32,      # the most copies a start gives (one for each processor thread; M20.8: 24 is the best here)
    [int]$Wave = 6,             # copies started at a time; the next ones wait until these are in their first battle (memory, see below)
    [switch]$OpenSea,           # M21.1.1: every battle in the open sea, no map made (kept in run.json); for bot-against-bot measurements
    [switch]$Graphics,          # the copies open the graphics card as before (needed for -Extra '-arenaFull' or '-arenaSeaCheck'); default: none (M20.8)
    [int]$First = 0,          # budget: only battles 1..N of the run (to pair a short run with a long one's same battles)
    [switch]$Open,            # report: also open report.html in the browser (2026-12-14: never by default — agents polling 'report' opened a new tab each time and took the user's focus)
    [switch]$Force,          # start although other copies of the game are running, or with more than -MaxWorkers
    [string]$With = '',         # pair: the other run
    [switch]$Big,             # a run of 500+ battles: only the user starts it (Arena.bat passes it; CLAUDE.md -> Arena)
    [string]$Game = '',         # the build the copies run: a folder with SailingGame.exe (e.g. the frozen tree E:\SailingGame_arena\SailingGame\Builds\Game) or the .exe; kept in run.json; 'default' = this tree's Builds\Game. The data stays in this tree's ArenaData
    [string]$Exe = ''           # this start only (not kept); -Game is the run's
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
# ArenaData\_maps (and any _name) is the arena's own cache, not a run
if ($Run.StartsWith('_') -or ($With -and $With.StartsWith('_'))) { Write-Host "'$Run$(if ($With) { "' / '$With" })': a name starting with '_' is the arena's cache folder (ArenaData\_maps), not a run."; exit 1 }
$runDir = Join-Path $root "ArenaData\$Run"
$cfgPath = Join-Path $runDir 'run.json'
$pidPath = Join-Path $runDir 'pids.json'
$stopPath = Join-Path $runDir 'stop'
$defaultExe = Join-Path $root 'SailingGame\Builds\Game\SailingGame.exe'
# A folder or an .exe -> the .exe's full path
function Resolve-GameExe([string]$g) { if ($g -like '*.exe') { [IO.Path]::GetFullPath($g) } else { [IO.Path]::GetFullPath((Join-Path $g 'SailingGame.exe')) } }
# Copies of the game started as arena copies (-arena on the command line): the user's own game does not count
function Get-ArenaCopies { @(Get-CimInstance Win32_Process -Filter "Name='SailingGame.exe'" | Where-Object { $_.CommandLine -match '\s-arena(\s|$)' }) }

# Copies of this run: a pid from pids.json counts only while its command line has -arenaDir of this run. Windows reuses
# pids: 2026-12-13 a pid of the finished 'sc_volley_twin' belonged to a copy of 'v43b_fix11', and the old run looked alive.
# Matched by the run folder's name: ArenaData of the frozen tree is a junction, the path may come through either tree.
function Get-ArenaProcs {
    if (-not (Test-Path $pidPath)) { return @() }
    $ids = @(Get-Content $pidPath -Raw | ConvertFrom-Json)
    $mine = '-arenaDir\s+"?[^"]*[\\/]' + [regex]::Escape((Split-Path $runDir -Leaf)) + '"?(\s|$)'
    $ok = @(Get-ArenaCopies | Where-Object { $ids -contains [int]$_.ProcessId -and $_.CommandLine -match $mine } | ForEach-Object { [int]$_.ProcessId })
    @($ok | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue } | Where-Object { $_ })
}

function Write-Report([switch]$Open, [switch]$NoRefresh) {
    $a = @((Join-Path $PSScriptRoot 'arena_report.py'), $runDir)
    if ($NoRefresh) { $a += '--no-refresh' }
    & python @a
    if ($Open) { Start-Process (Join-Path $runDir 'report.html') }
}

switch ($Command) {
    'start' {
        $alive = Get-ArenaProcs
        if ($alive.Count -gt 0) { Write-Host "Run '$Run' is already going: $($alive.Count) copies. Stop it first (arena.ps1 stop -Run $Run)."; break }
        # One run at a time, whatever its name (2026-12-11: 'perf_base' and 'mirror3' were started 18 s apart, 36 copies
        # were opening a Direct3D device on one card at once, and Windows fell with the blue screen 0x10E, video memory).
        # Only arena copies count: the user may play the game (another build) while a run goes (M20.8: copies open no device)
        $others = Get-ArenaCopies
        if ($others.Count -gt 0 -and -not $Force) {
            Write-Host "$($others.Count) arena copies of the game are running already (another run). Two runs at once brought Windows down on 2026-12-11."
            Write-Host "Stop that run first (arena.ps1 stop -Run <its name>); -Force starts anyway."
            break
        }
        $isNew = -not (Test-Path $cfgPath)
        $cfg = if (Test-Path $cfgPath) { Get-Content $cfgPath -Raw | ConvertFrom-Json } else { [pscustomobject]@{ workers = 24; battles = 5000; step = 1; probe = 0.08; level = '' } }
        # The build is the run's (kept in run.json, a restart runs the same build); none kept = this tree's Builds\Game
        if ($Game) { $cfg | Add-Member -NotePropertyName game -NotePropertyValue $(if ($Game -eq 'default') { '' } else { Resolve-GameExe $Game }) -Force }
        elseif (-not ($cfg.PSObject.Properties.Name -contains 'game')) { $cfg | Add-Member -NotePropertyName game -NotePropertyValue '' -Force }
        if (-not $Exe) { $Exe = if ($cfg.game) { $cfg.game } else { $defaultExe } }
        if (-not (Test-Path $Exe)) { throw "No game build at $Exe (build it first: SailingGame -> Build Game)" }
        New-Item -ItemType Directory -Force $runDir | Out-Null
        if ($Workers -gt 0) { $cfg.workers = $Workers }
        if ($cfg.workers -gt $MaxWorkers -and -not $Force) { Write-Host "-Workers $($cfg.workers) is more than ${MaxWorkers}: more copies than processor threads give fewer battles (M20.8). Now $MaxWorkers (-Force keeps your number)."; $cfg.workers = $MaxWorkers }
        if ($Battles -gt 0) { $cfg.battles = $Battles }
        if ($Step -gt 0) { $cfg.step = $Step }
        if ($Probe -ge 0) { $cfg.probe = $Probe }
        if ($Level) { $cfg.level = $Level }
        if ($Pairs) { $cfg | Add-Member -NotePropertyName pairs -NotePropertyValue $Pairs -Force }
        # Fixes on trial (M20.11): the run's, kept in run.json like the seeds
        foreach ($s in @(@('fix', $Fix), @('fixMix', $FixMix), @('fixSides', $FixSides))) {
            if ($s[1]) { $cfg | Add-Member -NotePropertyName $s[0] -NotePropertyValue $(if ($s[1] -eq 'none') { '' } else { $s[1] }) -Force }
            elseif (-not ($cfg.PSObject.Properties.Name -contains $s[0])) { $cfg | Add-Member -NotePropertyName $s[0] -NotePropertyValue '' -Force }
        }
        # Scenarios (M20.13): the run's, kept in run.json
        if ($Scenario) { $cfg | Add-Member -NotePropertyName scenario -NotePropertyValue $(if ($Scenario -eq 'none') { '' } else { $Scenario }) -Force }
        elseif (-not ($cfg.PSObject.Properties.Name -contains 'scenario')) { $cfg | Add-Member -NotePropertyName scenario -NotePropertyValue '' -Force }
        # The seeds are the run's: kept in run.json, a restart goes on with them (M20.10)
        foreach ($s in @(@('botSeed', $BotSeed), @('weatherSeed', $WeatherSeed), @('mapSeed', $MapSeed), @('rollSeed', $RollSeed))) {
            if ($s[1] -ge 0) { $cfg | Add-Member -NotePropertyName $s[0] -NotePropertyValue $s[1] -Force }
            elseif (-not ($cfg.PSObject.Properties.Name -contains $s[0])) { $cfg | Add-Member -NotePropertyName $s[0] -NotePropertyValue 0 -Force }
        }
        if ($OpenSea) { $cfg | Add-Member -NotePropertyName openSea -NotePropertyValue $true -Force }
        # The map pool (issue 96) is the run's too: 32 for a new run, 0 for a run started before the pool (its maps stay as they were)
        if ($MapPool -ge 0) { $cfg | Add-Member -NotePropertyName mapPool -NotePropertyValue $MapPool -Force }
        elseif (-not ($cfg.PSObject.Properties.Name -contains 'mapPool')) { $cfg | Add-Member -NotePropertyName mapPool -NotePropertyValue $(if ($isNew) { 32 } else { 0 }) -Force }
        # The perturbation trial (M20.12) is the run's too; negative = none
        if (-not [double]::IsNaN($Perturb)) { $cfg | Add-Member -NotePropertyName perturb -NotePropertyValue $(if ($Perturb -lt 0) { -1 } else { $Perturb }) -Force }
        elseif (-not ($cfg.PSObject.Properties.Name -contains 'perturb')) { $cfg | Add-Member -NotePropertyName perturb -NotePropertyValue -1 -Force }
        if ($cfg.perturb -ge 0 -and -not $cfg.rollSeed) { Write-Host "-Perturb works only with -RollSeed (the run has none): the trial is off." }
        # One pool for all copies (-arenaTotal, M20.6): a copy takes the next battle while the run has fewer than -Battles,
        # so fast copies play more and all end together. Until 2026-12-11 each copy had a fixed share (battlesPerWorker):
        # the fast ones quit early and the last ~10 minutes of a run went on 2-3 copies out of 24
        $per = [int][math]::Ceiling($cfg.battles / $cfg.workers)   # only for the line below and old reports
        $cfg | Add-Member -NotePropertyName battlesPerWorker -NotePropertyValue $per -Force
        $cfg | Add-Member -NotePropertyName pool -NotePropertyValue $true -Force
        if ($cfg.battles -ge 500 -and -not $Big) {
            Write-Host "A run of $($cfg.battles) battles: runs of 500+ are started only by the user (Arena.bat, or -Big). A check run: -Battles under 500."
            exit 1
        }
        # The code the run plays (2026-12-13): the commit of the build's tree and when its code was built, so two runs can be
        # checked to play the same code. Written at the first start only (an old run has none); "+changes" = the tree had uncommitted game files then
        if ($isNew) {
            $tree = Split-Path (Split-Path (Split-Path (Split-Path ([IO.Path]::GetFullPath($Exe)) -Parent) -Parent) -Parent) -Parent
            $c = (git -C $tree rev-parse --short HEAD 2>$null)
            if ($c -and (git -C $tree status --porcelain -- SailingGame/Assets 2>$null)) { $c += '+changes' }
            $dll = Join-Path (Split-Path $Exe -Parent) 'GameAssembly.dll'   # the game's code (IL2CPP, #250)
            if (-not (Test-Path $dll)) { $dll = Join-Path (Split-Path $Exe -Parent) 'SailingGame_Data\Managed\Assembly-CSharp.dll' }   # a frozen build of before it
            $cfg | Add-Member -NotePropertyName commit -NotePropertyValue $(if ($c) { "$c" } else { '' }) -Force
            $cfg | Add-Member -NotePropertyName built -NotePropertyValue $(if (Test-Path $dll) { (Get-Item $dll).LastWriteTime.ToString('yyyy-MM-dd HH:mm') } else { '' }) -Force
        }
        $cfg | ConvertTo-Json | Set-Content $cfgPath -Encoding utf8
        Remove-Item $stopPath -ErrorAction SilentlyContinue
        $ids = @()
        for ($w = 0; $w -lt $cfg.workers; $w++) {
            $wd = Join-Path $runDir "w$w"
            New-Item -ItemType Directory -Force $wd | Out-Null
            Remove-Item (Join-Path $wd 'status.json') -ErrorAction SilentlyContinue   # of the last start: the wave waits for a new one
            $a = @('-batchmode', '-arena', '-arenaDir', "`"$runDir`"", '-arenaWorker', $w, '-arenaTotal', $cfg.battles, '-arenaStep', $cfg.step,
                   '-arenaProbe', ([string]$cfg.probe).Replace(',', '.'), '-job-worker-count', $Jobs, '-logFile', "`"$(Join-Path $wd 'player.log')`"")
            if ($cfg.level) { $a += @('-arenaLevel', $cfg.level) }
            if ($cfg.pairs) { $a += @('-arenaPairs', "`"$($cfg.pairs)`"") }
            if ($cfg.botSeed) { $a += @('-arenaBotSeed', $cfg.botSeed) }
            if ($cfg.weatherSeed) { $a += @('-arenaWeatherSeed', $cfg.weatherSeed) }
            if ($cfg.openSea) { $a += '-arenaOpenSea' }
            elseif ($cfg.mapSeed) { $a += @('-arenaMapSeed', $cfg.mapSeed, '-arenaMapPool', $cfg.mapPool) }
            if ($cfg.rollSeed) { $a += @('-arenaRollSeed', $cfg.rollSeed) }
            if ($cfg.rollSeed -and $cfg.perturb -ge 0) { $a += @('-arenaPerturb', ([string]$cfg.perturb).Replace(',', '.')) }
            if ($cfg.fix) { $a += @('-arenaFix', $cfg.fix) }
            if ($cfg.fixMix) { $a += @('-arenaFixMix', $cfg.fixMix) }
            if ($cfg.fixSides) { $a += @('-arenaFixSides', $cfg.fixSides) }
            if ($cfg.scenario) { $a += @('-arenaScenario', $cfg.scenario) }
            if (-not $Graphics) { $a += '-nographics' }   # M20.8: rules only, the copy opens no graphics device
            if ($Extra) { $a += $Extra.Split(' ', [StringSplitOptions]::RemoveEmptyEntries) }
            $p = Start-Process -FilePath $Exe -ArgumentList $a -WindowStyle Hidden -PassThru
            try { $p.PriorityClass = 'BelowNormal' } catch { }   # the PC stays usable while it runs
            $ids += $p.Id
            ConvertTo-Json $ids | Set-Content $pidPath -Encoding utf8   # at once: 'stop' finds the copies even if this start is cut short
            # In waves (2026-12-11, measured): while it loads the scene and makes its map a copy holds 3.5 GB of memory and
            # 1.7 GB of video memory, in the battle 2 GB and 0.5 GB. 18 copies loading at once took 62 GB of the PC's 62
            # and 30 GB of the card's 32. The next wave starts when this one is fighting (its status.json is written)
            if (($w + 1) % $Wave -eq 0 -and $w + 1 -lt $cfg.workers) {
                $from = $w + 1 - $Wave
                $deadline = (Get-Date).AddSeconds(120)
                Write-Host "  copies $from-$w are loading..."
                while ((Get-Date) -lt $deadline) {
                    $ready = @($from..$w | Where-Object { Test-Path (Join-Path $runDir "w$_\status.json") }).Count
                    if ($ready -ge $Wave) { break }
                    Start-Sleep -Milliseconds 500
                }
            }
        }
        ConvertTo-Json $ids | Set-Content $pidPath -Encoding utf8
        Write-Host "Build: $Exe"
        Write-Host "Arena '$Run': $($cfg.workers) copies, $($cfg.battles) battles shared by all (~$per each), step $($cfg.step), probe $($cfg.probe), seeds bot $($cfg.botSeed) weather $($cfg.weatherSeed) map $($cfg.mapSeed)$(if ($cfg.mapSeed) { " (pool $($cfg.mapPool))" }) roll $($cfg.rollSeed)$(if ($cfg.rollSeed -and $cfg.perturb -ge 0) { ", perturb at $($cfg.perturb) s" })$(if ($cfg.fix -or $cfg.fixMix -or $cfg.fixSides) { ", fixes: all '$($cfg.fix)' mix '$($cfg.fixMix)' sides '$($cfg.fixSides)'" }). Folder: $runDir"
        Write-Host "Progress: arena.ps1 report -Run $Run   |   stop: arena.ps1 stop -Run $Run"
    }
    'stop' {
        if (-not (Test-Path $runDir)) { Write-Host "No run '$Run'."; break }
        Set-Content $stopPath 'stop'
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-ArenaProcs).Count -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
        $left = Get-ArenaProcs
        foreach ($p in $left) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }   # safe: the index is whole after every battle
        Remove-Item $pidPath -ErrorAction SilentlyContinue
        Write-Host "Arena '$Run' stopped$(if ($left.Count) { " ($($left.Count) copies were ended by force)" }). 'arena.ps1 start -Run $Run' goes on from here."
        Write-Report -NoRefresh
    }
    'status' {
        if (-not (Test-Path $runDir)) { Write-Host "No run '$Run' in $(Split-Path $runDir -Parent)."; break }
        $alive = Get-ArenaProcs
        Write-Host "Run '$Run': $($alive.Count) copies running."
        Get-ChildItem $runDir -Filter status.json -Recurse | ForEach-Object { Get-Content $_.FullName -Raw | ConvertFrom-Json } |
            Sort-Object worker | Format-Table worker, state, done, target, @{n = 'x'; e = { [math]::Round($_.speed, 1) } },
                @{n = 'battles/h'; e = { [math]::Round($_.battlesPerHour) } }, @{n = 'eta min'; e = { if ($_.etaSec -ge 0) { [math]::Round($_.etaSec / 60) } else { '-' } } }, errors, last -AutoSize
        Write-Report -NoRefresh:($alive.Count -eq 0)
    }
    'report' { Write-Report -Open:$Open -NoRefresh:((Get-ArenaProcs).Count -eq 0) }
    'analyse' { & python (Join-Path $PSScriptRoot 'arena_analysis.py') $runDir }
    'budget' {
        # Where the firing time goes (#148, M20.7): fire_budget.py -> analysis_budget.txt (and the console)
        $env:PYTHONIOENCODING = 'utf-8'
        $a = @((Join-Path $PSScriptRoot 'fire_budget.py'), $runDir)
        if ($First -gt 0) { $a += @('--first', $First) }
        & python @a | Tee-Object -FilePath (Join-Path $runDir 'analysis_budget.txt')
    }
    'pair' { & python (Join-Path $PSScriptRoot 'arena_analysis.py') $runDir --pair (Join-Path $root "ArenaData\$With") }
    'diverge' { & python (Join-Path $PSScriptRoot 'arena_analysis.py') $runDir --diverge (Join-Path $root "ArenaData\$With") }
    'watch' {
        Write-Report -Open
        while ($true) { Start-Sleep -Seconds 20; Write-Report }
    }
}
