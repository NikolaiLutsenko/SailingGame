# Arena: mass battles bot against bot, nothing drawn (MECHANICS.md M20).
#
#   .\arena.ps1 start  [-Run main] [-Workers 18] [-Battles 5000]   start, or go on after a stop (the same -Run)
#   .\arena.ps1 stop   [-Run main]                                  stop every copy at once; nothing breaks
#   .\arena.ps1 status [-Run main]                                  how far it is, in the console
#   .\arena.ps1 report [-Run main]                                  write report.html and open it
#   .\arena.ps1 watch  [-Run main]                                  the report, rewritten every 20 s until Ctrl+C
#   .\arena.ps1 analyse [-Run main]                                 traits vs data, balance -> ArenaData\<Run>\analysis.txt (M20.7)
#
# A run lives in ArenaData\<Run>. Stopping (this script, closing the PC, a crash) loses only the battles being fought
# at that moment; "start" with the same -Run goes on until -Battles are in the index. -Battles larger than before
# simply adds battles to the run.
param(
    [Parameter(Position = 0)][ValidateSet('start', 'stop', 'status', 'report', 'watch', 'analyse')][string]$Command = 'status',
    [string]$Run = 'main',
    [int]$Workers = 0,          # 0 = as the run was started (18 for a new run: more than the processor can carry gives fewer battles, M20.2)
    [int]$Battles = 0,          # all copies together; 0 = as the run was started (5000 for a new run)
    [int]$Step = 0,             # physics steps a frame: 1 = as the game (default), 2 = faster, bots think at 25 Hz
    [double]$Probe = -1,        # chance a bot's decision is a coin (default 0.08)
    [string]$Level = '',        # Easy / Normal / Hard for both sides (default: random each)
    [string]$Pairs = '',        # which ships meet: 'mirror' (the same ship on both sides), or 'Victory-Trinidad,Frigate-Victory' (default: any two)
    [string]$Extra = '',        # more command-line keys for every copy, e.g. '-arenaOceanEvery 10' (this start only)
    [int]$Jobs = 2,             # Unity job threads a copy (a copy with all 31 fights the other copies for the cores)
    [string]$Exe = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$runDir = Join-Path $root "ArenaData\$Run"
$cfgPath = Join-Path $runDir 'run.json'
$pidPath = Join-Path $runDir 'pids.json'
$stopPath = Join-Path $runDir 'stop'
if (-not $Exe) { $Exe = Join-Path $root 'SailingGame\Builds\Game\SailingGame.exe' }

function Get-ArenaProcs {
    if (-not (Test-Path $pidPath)) { return @() }
    $ids = @(Get-Content $pidPath -Raw | ConvertFrom-Json)
    @($ids | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue } | Where-Object { $_ -and $_.ProcessName -eq 'SailingGame' })
}

function Write-Report([switch]$Open, [switch]$NoRefresh) {
    $a = @((Join-Path $PSScriptRoot 'arena_report.py'), $runDir)
    if ($NoRefresh) { $a += '--no-refresh' }
    & python @a
    if ($Open) { Start-Process (Join-Path $runDir 'report.html') }
}

switch ($Command) {
    'start' {
        if (-not (Test-Path $Exe)) { throw "No game build at $Exe (build it first: SailingGame -> Build Game)" }
        $alive = Get-ArenaProcs
        if ($alive.Count -gt 0) { Write-Host "Run '$Run' is already going: $($alive.Count) copies. Stop it first (arena.ps1 stop -Run $Run)."; break }
        New-Item -ItemType Directory -Force $runDir | Out-Null
        $cfg = if (Test-Path $cfgPath) { Get-Content $cfgPath -Raw | ConvertFrom-Json } else { [pscustomobject]@{ workers = 18; battles = 5000; step = 1; probe = 0.08; level = '' } }
        if ($Workers -gt 0) { $cfg.workers = $Workers }
        if ($Battles -gt 0) { $cfg.battles = $Battles }
        if ($Step -gt 0) { $cfg.step = $Step }
        if ($Probe -ge 0) { $cfg.probe = $Probe }
        if ($Level) { $cfg.level = $Level }
        if ($Pairs) { $cfg | Add-Member -NotePropertyName pairs -NotePropertyValue $Pairs -Force }
        $per = [int][math]::Ceiling($cfg.battles / $cfg.workers)
        $cfg | Add-Member -NotePropertyName battlesPerWorker -NotePropertyValue $per -Force
        $cfg | ConvertTo-Json | Set-Content $cfgPath -Encoding utf8
        Remove-Item $stopPath -ErrorAction SilentlyContinue
        $ids = @()
        for ($w = 0; $w -lt $cfg.workers; $w++) {
            $wd = Join-Path $runDir "w$w"
            New-Item -ItemType Directory -Force $wd | Out-Null
            $a = @('-batchmode', '-arena', '-arenaDir', "`"$runDir`"", '-arenaWorker', $w, '-arenaBattles', $per, '-arenaStep', $cfg.step,
                   '-arenaProbe', ([string]$cfg.probe).Replace(',', '.'), '-job-worker-count', $Jobs, '-logFile', "`"$(Join-Path $wd 'player.log')`"")
            if ($cfg.level) { $a += @('-arenaLevel', $cfg.level) }
            if ($cfg.pairs) { $a += @('-arenaPairs', "`"$($cfg.pairs)`"") }
            if ($Extra) { $a += $Extra.Split(' ', [StringSplitOptions]::RemoveEmptyEntries) }
            $p = Start-Process -FilePath $Exe -ArgumentList $a -WindowStyle Hidden -PassThru
            try { $p.PriorityClass = 'BelowNormal' } catch { }   # the PC stays usable while it runs
            $ids += $p.Id
        }
        ConvertTo-Json $ids | Set-Content $pidPath -Encoding utf8
        Write-Host "Arena '$Run': $($cfg.workers) copies, $per battles each ($($cfg.battles) in all), step $($cfg.step), probe $($cfg.probe). Folder: $runDir"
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
    'report' { Write-Report -Open -NoRefresh:((Get-ArenaProcs).Count -eq 0) }
    'analyse' { & python (Join-Path $PSScriptRoot 'arena_analysis.py') $runDir }
    'watch' {
        Write-Report -Open
        while ($true) { Start-Sleep -Seconds 20; Write-Report }
    }
}
