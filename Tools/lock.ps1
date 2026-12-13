# Locks between the agents and the two copies of the project (issue #125): build, visual, perf, arena, series.
#
#   .\lock.ps1 status
#   .\lock.ps1 watch [-Once]                     live tables for the user: who holds, the queue, the games; redrawn on a change (Ctrl+C ends)
#   Every acquire / run / launch / arena start: -Purpose "#N what" is shown there.
#   .\lock.ps1 run -Kind build|perf [-Series <id>] [-Wait] -Exe <program> [-Arguments "..."]   holds the lock while the program runs; its exit code passes through
#   .\lock.ps1 acquire -Kind build|visual|perf|arena|series [-Series <id>] [-Wait] [-MaxWaitMin 240]   prints the lock id; holds until release (max 12 h)
#   .\lock.ps1 release -Lock <id>                 drop a lock; a game's lock ends with the game
#   .\lock.ps1 launch -Profile <name> (-Timeout 1..10 | -UntilClosed) [-Series <id>] [-Wait]   start the game, lock it
#       [-Checklist <file.json>] shows {"title", "items": [...]} in the game, marks go to the .result.json (M11.10); [-Arguments "..."] more game keys
#   .\lock.ps1 arena start <arena.ps1 keys>       arena start under a lock; other arena commands pass through
#   .\lock.ps1 series-start -Name <text> [-Wait]  prints the series id; its runs pass -Series <id>
#   .\lock.ps1 series-end -Series <id>
#
# Lock files: %LOCALAPPDATA%\SailingGame\locks (SAILING_LOCK_DIR overrides, for tests). Profiles: Tools\lock-profiles.json.
# Test hooks: SAILING_GAME_EXE, SAILING_LOCK_PROFILES, SAILING_GAME_PROCESS (never set in normal use).
param(
    [Parameter(Position = 0)][string]$Command = 'status',
    [ValidateSet('', 'build', 'visual', 'perf', 'arena', 'series')][string]$Kind = '',
    [string]$Series = '',
    [switch]$Wait,
    [int]$MaxWaitMin = 240,
    [string]$Lock = '',
    [string]$Profile = '',
    [int]$Timeout = 0,
    [switch]$UntilClosed,
    [string]$Name = '',
    [string]$Purpose = '',
    [switch]$Once,
    [int]$Minutes = 0,
    [string]$Exe = '',
    [string]$Arguments = '',
    [string]$Checklist = '',
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$copy = Split-Path $root -Leaf
$buildsDir = Join-Path $root 'SailingGame\Builds'
$dir = if ($env:SAILING_LOCK_DIR) { $env:SAILING_LOCK_DIR } else { Join-Path $env:LOCALAPPDATA 'SailingGame\locks' }
$heldDir = Join-Path $dir 'held'
$queueDir = Join-Path $dir 'queue'
New-Item -ItemType Directory -Force $heldDir, $queueDir | Out-Null
$prio = @{ visual = 0; build = 1; perf = 2; arena = 2; series = 2 }
# Lock without a process (acquire): alive until release, at most this long. Visual needs a process within 10 s (launch attaches it at once).
$maxAgeSec = @{ build = 43200; visual = 10; perf = 43200; arena = 60; series = 604800 }

function Get-Json([string]$path) { Get-Content $path -Raw | ConvertFrom-Json }
function Save-Json($obj, [string]$path) { $obj | ConvertTo-Json -Depth 5 | Set-Content $path -Encoding utf8 }

# Check-and-take runs under one short guard file, so two agents cannot both pass the check (CreateNew is atomic).
function Enter-Guard {
    $g = Join-Path $dir 'guard.lock'
    for ($i = 0; $i -lt 400; $i++) {
        try { [IO.File]::Open($g, 'CreateNew', 'Write', 'None').Dispose(); return }
        catch {
            $item = Get-Item $g -ErrorAction SilentlyContinue
            if ($item -and ((Get-Date) - $item.LastWriteTime).TotalSeconds -gt 30) { Remove-Item $g -Force -ErrorAction SilentlyContinue }
            Start-Sleep -Milliseconds 50
        }
    }
    throw 'lock guard is busy'
}
function Exit-Guard { Remove-Item (Join-Path $dir 'guard.lock') -Force -ErrorAction SilentlyContinue }

$gameName = if ($env:SAILING_GAME_PROCESS) { $env:SAILING_GAME_PROCESS } else { 'SailingGame' }
function Get-Games { @(Get-CimInstance Win32_Process -Filter "Name='$gameName.exe'") }
function Get-ArenaCopies { @(Get-Games | Where-Object { $_.CommandLine -match '\s-arena(\s|$)' }) }

# A lock is alive while its process runs (same start time, so no PID reuse); arena: while arena copies run; otherwise until its reservation ends.
function Test-Held($h) {
    if ($h.kind -eq 'arena') { return (@(Get-ArenaCopies).Count -gt 0) -or ((Get-Date) -lt [datetime]$h.reservedUntil) }
    if ($h.proc) {
        $p = Get-Process -Id $h.proc -ErrorAction SilentlyContinue
        return [bool]($p -and $p.StartTime.ToString('o') -eq $h.procStart)
    }
    return (Get-Date) -lt [datetime]$h.reservedUntil
}

function Get-Held {
    $list = @()
    foreach ($f in Get-ChildItem $heldDir -Filter *.json -ErrorAction SilentlyContinue) {
        $h = Get-Json $f.FullName
        if (Test-Held $h) { $list += $h } else { Remove-Item $f.FullName -Force }
    }
    , $list
}

function Get-Waiters {
    $list = @()
    foreach ($f in Get-ChildItem $queueDir -Filter *.json -ErrorAction SilentlyContinue) {
        $w = Get-Json $f.FullName
        if (Get-Process -Id $w.waitPid -ErrorAction SilentlyContinue) { $list += $w } else { Remove-Item $f.FullName -Force }
    }
    , $list
}

# Matrix: perf and arena conflict with everything; build and visual conflict only within one copy.
# series: blocks perf, arena, build (any copy) and other series; visual passes between its runs; the owner's own perf and build\n# (they pass -Series <id>) go through, or a series that builds would wait for itself.
function Test-Conflict($a, $b) {
    if ($b.kind -eq 'series') {
        if ($a.kind -eq 'visual') { return $false }
        if ($a.kind -eq 'series') { return $true }
        return -not ($a.series -and $a.series -eq $b.id)
    }
    if ($a.kind -eq 'series') { return $b.kind -in 'perf', 'arena', 'series', 'build' }
    if ($a.kind -in 'perf', 'arena' -or $b.kind -in 'perf', 'arena') { return $true }
    return $a.copy -eq $b.copy
}

# Games that are not under a lock: a manual game or an arena started outside the lock tool. Perf/arena/series wait for any of them, build/visual only for this copy's.
function Get-Untracked($c, $held) {
    $tracked = @($held | Where-Object { $_.proc } | ForEach-Object { [int]$_.proc })
    $arenaHeld = @($held | Where-Object { $_.kind -eq 'arena' }).Count -gt 0
    $games = @(Get-Games | Where-Object {
        $tracked -notcontains [int]$_.ProcessId -and -not ($arenaHeld -and $_.CommandLine -match '\s-arena(\s|$)')
    })
    if ($c.kind -in 'perf', 'arena', 'series') { return $games }
    return @($games | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($buildsDir, [StringComparison]::OrdinalIgnoreCase) })
}

function New-Entry([string]$kind, [string]$series, [string]$profile, [string]$purpose) {
    [pscustomobject]@{
        id = [guid]::NewGuid().ToString('N').Substring(0, 8)
        agent = "$env:CLAUDE_CODE_SESSION_ID" -replace '^(.{0,4}).*$', '$1'
        kind = $kind; copy = $copy; series = $series; profile = $profile; purpose = $purpose
        prio = $prio[$kind]; waitPid = $PID; created = (Get-Date).ToString('o')
        proc = $null; procStart = $null; takenAt = $null; waitUntil = $null
        reservedUntil = (Get-Date).AddSeconds($maxAgeSec[$kind]).ToString('o')
    }
}

# What keeps this entry from being taken now.
function Get-Blockers($c, $held, $waiters) {
    $blockers = @($held | Where-Object { Test-Conflict $c $_ } | ForEach-Object { "$($_.kind) $($_.copy) $($_.id)" })
    $blockers += @(Get-Untracked $c $held | ForEach-Object { "game pid $($_.ProcessId) (untracked)" })
    # an earlier waiter that conflicts goes first: visual before perf/arena, FIFO inside a class. Not one that the
    # candidate's own series keeps out: it waits for the series to end, the series would wait for it (deadlock)
    $own = $held | Where-Object { $_.kind -eq 'series' -and $c.series -and $_.id -eq $c.series } | Select-Object -First 1
    $waiters = @($waiters | Where-Object { -not ($own -and (Test-Conflict $_ $own)) })
    $blockers += @($waiters | Where-Object {
        $_.id -ne $c.id -and (Test-Conflict $c $_) -and ($_.prio -lt $c.prio -or ($_.prio -eq $c.prio -and $_.created -lt $c.created))
    } | ForEach-Object { "queued $($_.kind) $($_.copy) $($_.id)" })
    , $blockers
}

# One guarded check-and-take. Returns the blockers when busy.
function Try-Take($c) {
    Enter-Guard
    try {
        $held = Get-Held
        $waiters = Get-Waiters
        $blockers = Get-Blockers $c $held $waiters
        if ($blockers.Count -gt 0) { return [pscustomobject]@{ ok = $false; blockers = $blockers } }
        $c.takenAt = (Get-Date).ToString('o')
        Save-Json $c (Join-Path $heldDir "$($c.id).json")
        Remove-Item (Join-Path $queueDir "$($c.id).json") -Force -ErrorAction SilentlyContinue
        return [pscustomobject]@{ ok = $true; blockers = @() }
    }
    finally { Exit-Guard }
}

function Invoke-Acquire([string]$kind, [string]$series, [string]$profile, [string]$purpose) {
    if ($script:Purpose) { $purpose = $script:Purpose }
    $c = New-Entry $kind $series $profile $purpose
    $queueFile = Join-Path $queueDir "$($c.id).json"
    $deadline = (Get-Date).AddMinutes($MaxWaitMin)
    if ($Wait) { $c.waitUntil = $deadline.ToString('o'); Enter-Guard; try { Save-Json $c $queueFile } finally { Exit-Guard } }
    $said = ''
    while ($true) {
        $r = Try-Take $c
        if ($r.ok) { return $c }
        if (-not $Wait) {
            [Console]::Error.WriteLine("busy: $($r.blockers -join '; ')")
            return $null
        }
        if ((Get-Date) -gt $deadline) {
            Remove-Item $queueFile -Force -ErrorAction SilentlyContinue
            throw "waited $MaxWaitMin min for $kind"
        }
        $now = $r.blockers -join '; '
        if ($now -ne $said) { [Console]::Error.WriteLine("waiting for ${kind}: $now"); $said = $now }
        Start-Sleep -Seconds 1
    }
}

# Is the process this script's own child or grandchild (a game the measured program started)?
function Test-Ours([int]$id) {
    for ($i = 0; $i -lt 8 -and $id -gt 0; $i++) {
        if ($id -eq $PID) { return $true }
        $id = [int](Get-CimInstance Win32_Process -Filter "ProcessId=$id").ParentProcessId
    }
    return $false
}

# Waits for the measured program; games that are not its own and under no lock are collected (the measurement is spoiled).
function Wait-Measured($p) {
    $seen = @{}
    $foreign = @{}
    do {
        foreach ($g in Get-Process -Name $gameName -ErrorAction SilentlyContinue) {
            if ($seen.ContainsKey($g.Id) -or $g.Id -eq $p.Id) { continue }
            $seen[$g.Id] = $true
            $locked = @(Get-ChildItem $heldDir -Filter *.json | ForEach-Object { (Get-Json $_.FullName).proc }) -contains $g.Id
            if (-not $locked -and -not (Test-Ours $g.Id)) { $foreign[$g.Id] = "pid $($g.Id) since $($g.StartTime.ToString('HH:mm:ss'))" }
        }
    } while (-not $p.WaitForExit(5000))
    if ($foreign.Count) { [Console]::Error.WriteLine("WARNING: untracked game ran during this measurement: $($foreign.Values -join ', ')") }
}

function Set-Attached([string]$id, [int]$proc) {
    Enter-Guard
    try {
        $f = Join-Path $heldDir "$id.json"
        $h = Get-Json $f
        $h.proc = $proc
        $h.procStart = (Get-Process -Id $proc).StartTime.ToString('o')
        Save-Json $h $f
    }
    finally { Exit-Guard }
}

function Remove-Held([string]$id) {
    Enter-Guard
    try { Remove-Item (Join-Path $heldDir "$id.json") -Force -ErrorAction SilentlyContinue }
    finally { Exit-Guard }
}

function Show-Status {
    Enter-Guard
    try {
        $held = Get-Held
        $waiters = Get-Waiters
        $games = @(Get-Games)
    }
    finally { Exit-Guard }
    if (-not $held.Count) { Write-Host 'no locks held' }
    foreach ($h in $held) {
        $state = if ($h.proc) { "pid $($h.proc)" } else { "until released, since $($h.created)" }
        Write-Host ("{0} {1} {2} {3} {4} {5}" -f $h.id, $h.kind, $h.copy, $(if ($h.series) { "series=$($h.series)" } else { '' }), $(if ($h.profile) { "profile=$($h.profile)" } else { '' }), $state)
    }
    foreach ($w in $waiters) { Write-Host ("queued {0} {1} {2} since {3}" -f $w.id, $w.kind, $w.copy, $w.created) }
    $tracked = @($held | Where-Object { $_.proc } | ForEach-Object { [int]$_.proc })
    foreach ($g in $games) {
        $mark = if ($tracked -contains [int]$g.ProcessId) { '' } else { ' UNTRACKED (no lock)' }
        Write-Host ("SailingGame.exe pid {0} since {1}{2}: {3}" -f $g.ProcessId, $g.CreationDate.ToString('HH:mm:ss'), $mark, $g.ExecutablePath)
    }
}

# ---- the user's window (watch)
function Get-CopyName([string]$c) { if ($c -eq 'SailingGame') { '1' } elseif ($c -match '^SailingGame(.+)$') { $Matches[1] } else { $c } }
function Get-Time([string]$iso) {
    if (-not $iso) { return '-' }
    $t = [datetime]$iso
    if ($t.Date -eq (Get-Date).Date) { $t.ToString('HH:mm:ss') } else { $t.ToString('dd.MM HH:mm') }
}
function Get-Purpose($e) {
    (@($e.purpose, $(if ($e.profile) { "профіль $($e.profile)" }), $(if ($e.series) { "серія $($e.series)" })) | Where-Object { $_ }) -join ' · '
}
# When a held lock ends by itself: the game's deadline (it may be extended), the process, or the age limit.
function Get-Limit($h) {
    $file = Join-Path (Split-Path $dir -Parent) "checks\$($h.id).deadline"
    if (Test-Path $file) {
        try { return 'гра до ' + [datetime]::Parse((Get-Content $file -Raw).Trim(), [cultureinfo]::InvariantCulture, 'RoundtripKind').ToLocalTime().ToString('HH:mm:ss') } catch { }
    }
    if ($h.kind -eq 'arena') { return 'поки йде арена' }
    if ($h.proc) { if ($h.profile) { return 'до закриття' } else { return 'поки працює' } }
    'макс. ' + (Get-Time $h.reservedUntil)
}

# Rows as a table no wider than the window: the last column takes what is left.
function Format-Table2([string[]]$head, $rows, [int]$width) {
    $w = @(for ($i = 0; $i -lt $head.Count; $i++) {
        (@($head[$i].Length) + @($rows | ForEach-Object { "$($_[$i])".Length }) | Measure-Object -Maximum).Maximum
    })
    $used = 2
    for ($i = 0; $i -lt $head.Count - 1; $i++) { $used += $w[$i] + 3 }
    $w[$head.Count - 1] = [math]::Max(20, $width - $used - 1)
    $line = { param($cells)
        $out = @(for ($i = 0; $i -lt $head.Count; $i++) {
            $v = "$($cells[$i])"
            if ($v.Length -gt $w[$i]) { $v = $v.Substring(0, $w[$i] - 1) + '…' }
            $v.PadRight($w[$i])
        })
        '  ' + ($out -join ' │ ').TrimEnd()
    }
    & $line $head
    '  ' + (@(for ($i = 0; $i -lt $head.Count; $i++) { '─' * $w[$i] }) -join '─┼─')
    foreach ($r in $rows) { & $line $r }
}

# Everything that can change what the window shows, read cheaply (no process query by command line).
function Get-WatchState {
    $files = @(Get-ChildItem $heldDir, $queueDir, (Join-Path (Split-Path $dir -Parent) 'checks') -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -in '.json', '.deadline' -and $_.Name -notlike '*.result.json' })
    $text = @($files | ForEach-Object { "$($_.FullName) $($_.LastWriteTimeUtc.Ticks)" })
    $pids = @($files | ForEach-Object { if ((Get-Content $_.FullName -Raw -ErrorAction SilentlyContinue) -match '"(proc|waitPid)":\s+(\d+)') { [int]$Matches[2] } })
    $text += @(Get-Process -Id $pids -ErrorAction SilentlyContinue | ForEach-Object { "alive $($_.Id)" })
    $text += @(Get-Process -Name $gameName -ErrorAction SilentlyContinue | ForEach-Object { "game $($_.Id)" })
    ($text | Sort-Object) -join '|'
}

function Get-View([int]$width) {
    Enter-Guard
    try { $held = Get-Held; $waiters = Get-Waiters }
    finally { Exit-Guard }
    $lines = @('ЗАРАЗ ТРИМАЮТЬ')
    if ($held.Count) {
        $rows = @($held | Sort-Object takenAt, created | ForEach-Object {
            , @($_.kind, (Get-CopyName $_.copy), $(if ($_.agent) { $_.agent } else { '?' }), (Get-Time $_.created), (Get-Time $_.takenAt), (Get-Limit $_), "$(Get-Purpose $_)  [$($_.id)]")
        })
        $lines += Format-Table2 @('тип', 'копія', 'агент', 'поставлено', 'взято', 'таймаут', 'мета') $rows $width
    }
    else { $lines += '  вільно' }
    $lines += @('', 'ЧЕРГА')
    if ($waiters.Count) {
        $i = 0
        $rows = @($waiters | Sort-Object prio, created | ForEach-Object {
            $i++
            $blockers = (Get-Blockers $_ $held $waiters) -join '; '
            , @($i, $_.kind, (Get-CopyName $_.copy), $(if ($_.agent) { $_.agent } else { '?' }), (Get-Time $_.created), (Get-Time $_.waitUntil), $blockers, "$(Get-Purpose $_)  [$($_.id)]")
        })
        $lines += Format-Table2 @('№', 'тип', 'копія', 'агент', 'поставлено', 'чекає до', 'чекає на', 'мета') $rows $width
    }
    else { $lines += '  порожня' }
    $lines += @('', 'ЗАПУЩЕНІ ІГРИ')
    $games = @(Get-Games)
    if ($games.Count) {
        $tracked = @($held | Where-Object { $_.proc } | ForEach-Object { [int]$_.proc })
        $rows = @($games | ForEach-Object {
            $mark = if ($tracked -contains [int]$_.ProcessId) { 'під локом' } elseif ($_.CommandLine -match '\s-arena(\s|$)') { 'арена' } else { 'БЕЗ ЛОКА' }
            , @($_.ProcessId, $_.CreationDate.ToString('HH:mm:ss'), $mark, $_.ExecutablePath)
        })
        $lines += Format-Table2 @('pid', 'з', 'лок', 'exe') $rows $width
    }
    else { $lines += '  немає' }
    $lines
}

function Show-Watch {
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    $state = $null
    $drawn = Get-Date
    do {
        $width = 150
        try { if ([Console]::WindowWidth -gt 40) { $width = [Console]::WindowWidth } } catch { }
        try {
            $now = "$width|$(Get-WatchState)"
            # redrawn on a change; once a minute anyway (a reservation or an age limit ends with no file change)
            if ($now -ne $state -or ((Get-Date) - $drawn).TotalSeconds -ge 60) {
                $view = Get-View $width
                if (-not $Once) { Clear-Host }
                Write-Host "Локи SailingGame · оновлено $((Get-Date).ToString('HH:mm:ss'))`n"
                $view | ForEach-Object { Write-Host $_ }
                $state = $now
                $drawn = Get-Date
            }
        }
        catch { Write-Host "не прочитано: $($_.Exception.Message)"; $state = $null }
        if (-not $Once) { Start-Sleep -Seconds 1 }
    } while (-not $Once)
}

function Invoke-Launch {
    $profilesPath = if ($env:SAILING_LOCK_PROFILES) { $env:SAILING_LOCK_PROFILES } else { Join-Path $PSScriptRoot 'lock-profiles.json' }
    $pr = (Get-Json $profilesPath).$Profile
    if (-not $pr) { throw "no profile '$Profile' in $profilesPath" }
    if (-not $UntilClosed -and ($Timeout -lt 1 -or $Timeout -gt 10)) { throw 'set -Timeout 1..10 minutes or -UntilClosed (ask the user which)' }
    $exe = if ($env:SAILING_GAME_EXE) { $env:SAILING_GAME_EXE } else { Join-Path $root 'SailingGame\Builds\Game\SailingGame.exe' }
    if (-not (Test-Path $exe)) { throw "no build at $exe" }
    if ($Checklist -and -not (Test-Path $Checklist)) { throw "no check list at $Checklist" }
    $c = Invoke-Acquire $pr.kind $Series $Profile "launch $Profile"
    if (-not $c) { exit 1 }
    try {
        $argList = @($pr.args)
        if ($Arguments) { $argList += $Arguments }
        # kept beside the locks, not in a session's temp folder: the game writes the marks and the deadline there
        $checks = Join-Path (Split-Path $dir -Parent) 'checks'
        New-Item -ItemType Directory -Force $checks | Out-Null
        if (-not $UntilClosed) {
            # the game counts down and may move the moment (M11.10); the watcher reads the same file
            $deadline = Join-Path $checks "$($c.id).deadline"
            Set-Content $deadline ((Get-Date).ToUniversalTime().AddMinutes($Timeout).ToString('o'))
            $argList += @('-closeAt', "`"$deadline`"")
        }
        if ($Checklist) {
            $list = Join-Path $checks "$($c.id).json"
            Copy-Item $Checklist $list -Force
            $argList += @('-checklist', "`"$list`"")
        }
        $p = if ($argList.Count) { Start-Process -FilePath $exe -ArgumentList $argList -WorkingDirectory (Split-Path $exe) -PassThru }
             else { Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru }
    }
    catch { Remove-Held $c.id; throw }
    Set-Attached $c.id $p.Id
    if (-not $UntilClosed) {
        Start-Process powershell.exe -WindowStyle Hidden -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '_watch', '-Lock', $c.id, '-Minutes', "$Timeout") | Out-Null
    }
    $end = if ($UntilClosed) { 'until closed' } else { "closes at $((Get-Date).AddMinutes($Timeout).ToString('HH:mm'))" }
    Write-Host "lock $($c.id): $Profile, pid $($p.Id), $end, args: $($argList -join ' ')"
    if ($Checklist) {
        Write-Host "marks: $(Join-Path $checks "$($c.id).result.json")"
        Write-Host "messages: $(Join-Path $checks "$($c.id).messages.txt")"
    }
}

# Backstop of the timeout: the game closes itself at its deadline (and may move it); one still running 10 s later
# gets its window closed, then the process after 5 s. Started by launch.
function Invoke-Watch {
    $f = Join-Path $heldDir "$Lock.json"
    if (-not (Test-Path $f)) { return }
    $h = Get-Json $f
    $end = (Get-Date).AddMinutes($Minutes)
    $deadline = Join-Path (Split-Path $dir -Parent) "checks\$Lock.deadline"
    while (Test-Held $h) {
        if ($Minutes -gt 0 -and (Test-Path $deadline)) {
            try { $end = [datetime]::Parse((Get-Content $deadline -Raw).Trim(), [cultureinfo]::InvariantCulture, 'RoundtripKind').ToLocalTime().AddSeconds(10) }
            catch { }   # being written: the last moment read stays
        }
        if ((Get-Date) -ge $end) { break }
        Start-Sleep -Seconds 2
    }
    if (Test-Held $h) {
        $g = Get-Process -Id $h.proc -ErrorAction SilentlyContinue
        if ($g) { [void]$g.CloseMainWindow() }
        Start-Sleep -Seconds 5
        if (Get-Process -Id $h.proc -ErrorAction SilentlyContinue) { Stop-Process -Id $h.proc -Force -ErrorAction SilentlyContinue }
    }
    Remove-Held $Lock
}

switch ($Command) {
    'status' { Show-Status }
    'watch' { Show-Watch }
    'acquire' {
        $c = Invoke-Acquire $Kind $Series '' ''
        if ($c) { $c.id } else { exit 1 }
    }
    'release' {
        Enter-Guard
        try {
            $f = Join-Path $heldDir "$Lock.json"
            if (-not (Test-Path $f)) { Write-Host "no lock $Lock"; return }
            $h = Get-Json $f
            if ($h.proc -and (Test-Held $h)) { throw "lock $Lock is a running game: it ends with the game" }
            Remove-Item $f -Force
        }
        finally { Exit-Guard }
    }
    'run' {
        if ($Kind -notin 'build', 'perf') { throw 'run: -Kind build or perf' }
        if (-not $Exe) { throw 'run: -Exe <program> [-Arguments "..."]' }
        $c = Invoke-Acquire $Kind $Series '' "$Exe $Arguments"
        if (-not $c) { exit 1 }
        # the lock lives as long as this process: a crash frees it
        Set-Attached $c.id $PID
        try {
            $p = Start-Process -FilePath $Exe -ArgumentList $Arguments -NoNewWindow -PassThru
            $null = $p.Handle   # or ExitCode stays empty without -Wait
            if ($Kind -eq 'perf') { Wait-Measured $p } else { $p.WaitForExit() }
            $code = $p.ExitCode
        }
        finally { Remove-Held $c.id }
        exit $code
    }
    'launch' { Invoke-Launch }
    'arena' {
        $arena = Join-Path $root 'Tools\Arena\arena.ps1'
        if ($Rest.Count -and $Rest[0] -eq 'start') {
            $c = Invoke-Acquire 'arena' $Series '' "arena $($Rest -join ' ')"
            if (-not $c) { exit 1 }
            $keys = @($Rest | Select-Object -Skip 1)
            & $arena start @keys
        }
        else { & $arena @Rest }
    }
    'series-start' {
        $c = Invoke-Acquire 'series' '' '' $Name
        if ($c) { $c.id } else { exit 1 }
    }
    'series-end' { Remove-Held $Series }
    '_watch' { Invoke-Watch }
    default { throw "unknown command '$Command'" }
}
