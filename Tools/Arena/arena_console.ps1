# Arena in one window (Arena.bat in the repository root): asks how many battles and copies, the pairs and, for a new run,
# the seeds (default 1 = all four seeds, so battle n replays in a later run: M20.10, M20.12; an old run keeps its own)
# and the bot fix flags (-Fix, M20.11: names read from ShipAI.Implemented of the played build's tree; Enter = none,
# * = all; an old run keeps its own), starts arena.ps1, then shows a progress bar and the time left until the run ends or Q stops it the right way
# (arena.ps1 stop). MECHANICS.md M20.
# -Game <folder with SailingGame.exe>: a new run plays that build (e.g. the frozen tree E:\SailingGame_arena); an old run keeps its own
param([string]$Game = '')
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
[Console]::InputEncoding = [Text.Encoding]::UTF8
$Host.UI.RawUI.WindowTitle = 'Арена'
$arena = Join-Path $PSScriptRoot 'arena.ps1'
$live = -not [Console]::IsInputRedirected -and -not [Console]::IsOutputRedirected   # a real window (not a test with piped answers)
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$dataDir = Join-Path $root 'ArenaData'

function Read-Int([string]$prompt, [int]$default, [int]$min, [int]$max) {
    while ($true) {
        $s = Read-Host "$prompt [Enter = $default]"
        if (-not $s) { return $default }
        $n = 0
        if ([int]::TryParse($s.Trim(), [ref]$n) -and $n -ge $min -and $n -le $max) { return $n }
        Write-Host "  Потрібне ціле число від $min до $max." -ForegroundColor Yellow
    }
}

function Get-RunProcs([string]$runDir) {
    $pidPath = Join-Path $runDir 'pids.json'
    if (-not (Test-Path $pidPath)) { return @() }
    $ids = @(Get-Content $pidPath -Raw | ConvertFrom-Json)
    # A pid counts only while its command line has -arenaDir of this run: Windows reuses pids (2026-12-13 a pid of the
    # finished 'sc_volley_twin' was a copy of 'v43b_fix11', and Arena.bat showed the old run instead of the questions).
    # By the folder's name: ArenaData of the frozen tree is a junction, the path may come through either tree.
    $mine = '-arenaDir\s+"?[^"]*[\\/]' + [regex]::Escape((Split-Path $runDir -Leaf)) + '"?(\s|$)'
    $ok = @(Get-CimInstance Win32_Process -Filter "Name='SailingGame.exe'" | Where-Object { $ids -contains [int]$_.ProcessId -and $_.CommandLine -match $mine } | ForEach-Object { [int]$_.ProcessId })
    @($ok | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue } | Where-Object { $_ })
}

function Format-Span([double]$sec) {
    if ($sec -lt 0 -or [double]::IsInfinity($sec) -or [double]::IsNaN($sec)) { return '—' }
    $t = [TimeSpan]::FromSeconds([math]::Round($sec))
    if ($t.TotalHours -ge 1) { return '{0} год {1:00} хв' -f [math]::Floor($t.TotalHours), $t.Minutes }
    if ($t.TotalMinutes -ge 1) { return '{0} хв {1:00} с' -f $t.Minutes, $t.Seconds }
    return '{0} с' -f $t.Seconds
}

# The fixes the played build knows (M20.11): Fix.<Name> tokens of ShipAI.Implemented in that build's source tree;
# a Game folder <tree>\SailingGame\Builds\Game -> <tree>\SailingGame\Assets\...; none = this tree. $null if not found,
# an empty list if the build has nothing on trial (Implemented = Fix.None)
function Get-FixNames([string]$game) {
    $proj = Join-Path $root 'SailingGame'
    if ($game) {
        $dir = if ($game -like '*.exe') { Split-Path ([IO.Path]::GetFullPath($game)) -Parent } else { [IO.Path]::GetFullPath($game) }
        $proj = Split-Path (Split-Path $dir -Parent) -Parent
    }
    $src = Join-Path $proj 'Assets\_Project\Scripts\AI\ShipAI.cs'
    if (-not (Test-Path $src)) { return $null }
    $m = [regex]::Match((Get-Content $src -Raw), 'Fix\s+Implemented\s*=\s*([^;]+);')
    if (-not $m.Success) { return $null }
    $names = @([regex]::Matches($m.Groups[1].Value, 'Fix\.(\w+)') | ForEach-Object { $_.Groups[1].Value } | Where-Object { $_ -ne 'None' })
    # The player's own controls (ShipAI.PlayerOnly, e.g. GunLaying, M10.8): the arena has no player and refuses them
    $p = [regex]::Match((Get-Content $src -Raw), 'Fix\s+PlayerOnly\s*=\s*([^;]+);')
    if ($p.Success) {
        $player = @([regex]::Matches($p.Groups[1].Value, 'Fix\.(\w+)') | ForEach-Object { $_.Groups[1].Value })
        $names = @($names | Where-Object { $player -notcontains $_ })
    }
    return , $names
}

function Wait-Key { if (-not $live) { return }; Write-Host ''; Write-Host 'Натисни будь-яку клавішу, щоб закрити вікно.'; [void][Console]::ReadKey($true) }

# No -Game: a new run plays the frozen tree next to this one (<parent>\SailingGame_arena), so a double click on Arena.bat
# never plays the working build, which is rebuilt after every change (user's request 2026-12-13).
# -Game default = this tree's own Builds\Game.
$frozen = Join-Path (Split-Path $root -Parent) 'SailingGame_arena\SailingGame\Builds\Game'
if (-not $Game -and (Split-Path $root -Leaf) -ne 'SailingGame_arena' -and (Test-Path (Join-Path $frozen 'SailingGame.exe'))) { $Game = $frozen }
$fixGame = if ($Game -eq 'default') { '' } else { $Game }

if ($live) { Clear-Host }
Write-Host '=== Арена: бої ботів без картинки ===' -ForegroundColor Cyan
Write-Host "Білд для нового прогону: $(if ($fixGame) { $fixGame } else { Join-Path $root 'SailingGame\Builds\Game' })"
Write-Host ''

# A run already going (the window was closed while it ran): watch it instead of starting a second one
$run = $null
$going = @(Get-ChildItem $dataDir -Directory -ErrorAction SilentlyContinue | Where-Object { (Get-RunProcs $_.FullName).Count -gt 0 })
if ($going.Count -gt 0) {
    $run = $going[0].Name
    Write-Host "Прогін '$run' уже йде (копій гри: $((Get-RunProcs $going[0].FullName).Count)). Показую його." -ForegroundColor Yellow
    $goingCfg = try { Get-Content (Join-Path $going[0].FullName 'run.json') -Raw | ConvertFrom-Json } catch { $null }
    if ($goingCfg) { Write-Host "  Прапорці: $(if ($goingCfg.fix) { $goingCfg.fix } else { 'без прапорців' })." }
    Start-Sleep -Seconds 2
} elseif (@(Get-CimInstance Win32_Process -Filter "Name='SailingGame.exe'" | Where-Object { $_.CommandLine -match '\s-arena(\s|$)' }).Count -gt 0) {
    Write-Host 'Копії арени вже працюють без прогону. Зупини їх і запусти арену знову:' -ForegroundColor Yellow
    Write-Host 'дві арени одночасно 2026-12-11 поклали Windows. (Сама гра арені не заважає.)'
    Wait-Key; exit 1
} else {
    # The frozen build behind main's mechanics (MECHANICS.md commits): offer to update and rebuild it first (2026-12-13)
    $upd = Join-Path $PSScriptRoot 'frozen_update.ps1'
    if ($fixGame -and $fixGame -eq $frozen -and (Test-Path $upd)) {
        $lack = @(& pwsh -NoProfile -File $upd -Check)
        if ($LASTEXITCODE -eq 1) {
            Write-Host 'У замороженому білді арени нема цих змін механік з main:' -ForegroundColor Yellow
            $lack | ForEach-Object { Write-Host $_ }
            $ans = Read-Host 'Перебілдити заморожений білд зараз (кілька хвилин)? Enter = так, н = ні'
            if ("$ans".Trim() -notmatch '^(н|n|ні|no)$') {
                & pwsh -NoProfile -File $upd
                if ($LASTEXITCODE -ne 0) { Write-Host 'Перебілд не вдався (див. вище). Прогін не запускаю.' -ForegroundColor Red; Wait-Key; exit 1 }
                Write-Host 'Старі прогони з новими не порівнюються: базовий прогін (без прапорців) — заново.' -ForegroundColor Yellow
            }
            Write-Host ''
        }
    }
    $default = 'arena_' + (Get-Date).ToString('MMdd_HHmm')
    $run = Read-Host "Назва прогону (та сама назва продовжить старий) [Enter = $default]"
    if (-not $run) { $run = $default }
    $run = $run.Trim()
    $old = Join-Path $dataDir "$run\run.json"
    $cfgOld = if (Test-Path $old) { Get-Content $old -Raw | ConvertFrom-Json } else { $null }
    if ($cfgOld) { Write-Host "  Прогін '$run' уже є: $($cfgOld.battles) боїв, $($cfgOld.workers) копій. Більше боїв — додасть нові." }
    $battles = Read-Int 'Скільки боїв усього' $(if ($cfgOld) { [int]$cfgOld.battles } else { 5000 }) 1 1000000
    $workers = Read-Int 'Скільки копій гри паралельно (24 — найшвидше на цьому ПК, макс. 32)' $(if ($cfgOld) { [int]$cfgOld.workers } else { 24 }) 1 32
    $p = Read-Host 'Пари кораблів: Enter = дзеркальні (однаковий корабель з обох боків), 1 = будь-які'
    $pairs = if ($p -eq '1') { '' } else { 'mirror' }
    # Seeds (M20.10, M20.12): a new run asks; an old one keeps its own (arena.ps1 would overwrite them with any given again)
    $seed = 0
    if ($cfgOld) {
        Write-Host "  Прогін продовжується зі своїми сидами: бот $([int]$cfgOld.botSeed), погода $([int]$cfgOld.weatherSeed), мапа $([int]$cfgOld.mapSeed) (пул $([int]$cfgOld.mapPool)), кидки $([int]$cfgOld.rollSeed)."
    } else {
        $seed = Read-Int 'Сиди (той самий бій № n у наступному прогоні з тим самим сидом — для порівняння "до / після"): число = свій сид, 0 = без сидів (усе випадкове, як раніше)' 1 0 ([int]::MaxValue)
    }
    # Fix flags (M20.11): a new run asks, checked against ShipAI.Implemented before any copy starts; an old one keeps its own
    # (arena.ps1 would overwrite them with any -Fix given again)
    $fix = ''
    if ($cfgOld) {
        Write-Host "  Прогін продовжується зі своїми прапорцями: $(if ($cfgOld.fix) { $cfgOld.fix } else { 'без прапорців' })."
    } else {
        $known = Get-FixNames $fixGame
        if ($null -ne $known -and $known.Count -eq 0) { Write-Host '  У цьому білді правок на перевірці нема: прогін без прапорців.' }
        elseif ($known) { Write-Host "  Правки на перевірці в цьому білді: $($known -join ', ')" }
        else { Write-Host '  Не знайшов перелік правок (ShipAI.Implemented) у коді цього білду: назви не перевіряю, гра сама відмовить невідомі.' -ForegroundColor Yellow }
        while ($null -eq $known -or $known.Count -gt 0) {
            $s = Read-Host 'Прапорці правок (ShipAI.Fix): Enter = без прапорців, * = усі, або назви через кому'
            $s = "$s".Trim()
            if (-not $s) { break }
            if ($s -eq '*') {
                if ($known) { $fix = $known -join ','; break }
                Write-Host '  Без переліку правок "*" не розгорнути: введи назви.' -ForegroundColor Yellow; continue
            }
            $want = @($s -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
            if (-not $known) { $fix = $want -join ','; break }
            $bad = @($want | Where-Object { $known -notcontains $_ })   # -notcontains is case-insensitive
            if ($bad.Count -gt 0) { Write-Host "  Невідомі назви: $($bad -join ', '). Є: $($known -join ', ')." -ForegroundColor Yellow; continue }
            $fix = @($want | ForEach-Object { $w = $_; $known | Where-Object { $_ -eq $w } | Select-Object -First 1 } | Select-Object -Unique) -join ','
            break
        }
    }
    Write-Host ''
    $a = @{ Run = $run; Battles = $battles; Workers = $workers; Big = $true }
    if ($pairs) { $a.Pairs = $pairs }
    if ($Game -and -not $cfgOld) { $a.Game = $Game; Write-Host "Білд: $(if ($fixGame) { $fixGame } else { Join-Path $root 'SailingGame\Builds\Game' })" }
    if ($cfgOld) { Write-Host "Білд: свій, з першого запуску прогону ($(if ($cfgOld.game) { $cfgOld.game } else { 'Builds\Game дерева, де його запустили' }))." }
    if ($seed -gt 0) { $a.BotSeed = $seed; $a.WeatherSeed = $seed; $a.MapSeed = $seed; $a.RollSeed = $seed }   # MapPool: arena.ps1 gives a new run 32
    if ($fix) { $a.Fix = $fix }
    if (-not $cfgOld) {
        Write-Host $(if ($seed -gt 0) { "Сиди: $seed (бот, погода, мапа — пул 32 мап, кидки)." } else { 'Сиди: без сидів (усе випадкове).' })
        Write-Host $(if ($fix) { "Прапорці: $fix" } else { 'Прапорці: без прапорців.' })
    }
    & $arena start @a
    if ((Get-RunProcs (Join-Path $dataDir $run)).Count -eq 0) { Write-Host 'Арена не стартувала (див. вище).' -ForegroundColor Red; Wait-Key; exit 1 }
}

# Watch: progress bar, time left, Q stops the right way
$runDir = Join-Path $dataDir $run
$cfg = Get-Content (Join-Path $runDir 'run.json') -Raw | ConvertFrom-Json
if ($live) { [Console]::TreatControlCAsInput = $true }
$since = Get-Date
$doneAtOpen = -1
$stopAsked = $false
if ($live) { Clear-Host }
while ($true) {
    $procs = Get-RunProcs $runDir
    $st = @(Get-ChildItem $runDir -Filter status.json -Recurse -ErrorAction SilentlyContinue |
            ForEach-Object { try { Get-Content $_.FullName -Raw | ConvertFrom-Json } catch { } })
    $done = [int](($st | Measure-Object done -Sum).Sum)
    $target = if ($cfg.pool) { [int]$cfg.battles } else { [int]$cfg.battlesPerWorker * [int]$cfg.workers }   # pool: M20.6
    $errors = [int](($st | Measure-Object errors -Sum).Sum)
    $fighting = @($st | Where-Object state -eq 'battle').Count
    if ($doneAtOpen -lt 0 -and $st.Count -gt 0) { $doneAtOpen = $done; $since = Get-Date }
    $elapsed = ((Get-Date) - $since).TotalSeconds
    # Time left: by the battles this window saw end; until there are a few, by the copies' own rate
    $gained = $done - [math]::Max(0, $doneAtOpen)
    $rate = if ($gained -ge 5 -and $elapsed -gt 30) { $gained / $elapsed } else { (($st | Measure-Object battlesPerHour -Sum).Sum) / 3600.0 }
    $eta = if ($rate -gt 0) { ($target - $done) / $rate } else { -1 }

    $runStart = if ($procs.Count) { ($procs | ForEach-Object { try { $_.StartTime } catch { } } | Measure-Object -Minimum).Minimum } else { $null }
    $cw = if ($live) { [Console]::WindowWidth - 1 } else { 120 }
    $w = [math]::Max(20, [math]::Min(60, $cw - 30))
    $frac = if ($target -gt 0) { [math]::Min(1.0, $done / $target) } else { 0 }
    $fill = [int][math]::Round($frac * $w)
    $lines = @(
        "=== Арена '$run' ===",
        '',
        ('[' + ('█' * $fill) + ('░' * ($w - $fill)) + ']  {0,5:0.0}%' -f ($frac * 100)),
        ('Бої:        {0} з {1}' -f $done, $target),
        ('Залишилось: {0}{1}' -f $(if ($done -ge $target -or $eta -lt 0) { '' } else { '~' }), $(if ($done -ge $target) { '0 с' } else { Format-Span $eta })),
        ('Швидкість:  {0:0} боїв/год' -f ($rate * 3600)),
        ('Копії гри:  {0} працюють, {1} у бою (з {2})' -f $procs.Count, $fighting, $cfg.workers),
        ('Помилки:    {0}' -f $errors),
        ('Минуло:     {0}' -f $(if ($runStart) { Format-Span ((Get-Date) - $runStart).TotalSeconds } else { '—' })),
        '',
        'Q (або Ctrl+C) — зупинити правильно. Зіграні бої збережуться (втратяться лише ті, що йдуть зараз);',
        '                 Arena.bat з тією ж назвою прогону потім продовжить.',
        'R — відкрити звіт у браузері.',
        'Не закривай вікно хрестиком: копії гри працюватимуть далі приховано.',
        '                 Тоді Arena.bat знову покаже прогрес, і там можна натиснути Q.'
    )
    if ($live) { [Console]::SetCursorPosition(0, 0) }
    foreach ($l in $lines) { Write-Host ($l.PadRight($cw).Substring(0, [math]::Min($l.PadRight($cw).Length, $cw))) }

    if ($procs.Count -eq 0) {
        Write-Host ''
        Write-Host $(if ($done -ge $target) { 'Готово: усі бої зіграно.' } else { "Прогін зупинено: зіграно $done з $target. Arena.bat з назвою '$run' продовжить." }) -ForegroundColor Green
        if ($errors -gt 0) { Write-Host "Помилок: $errors — див. ArenaData\$run\w*\player.log" -ForegroundColor Yellow }
        Remove-Item (Join-Path $runDir 'pids.json') -ErrorAction SilentlyContinue
        & $arena status -Run $run 6>$null | Out-Null
        Write-Host "Дані: $runDir. Звіт: report.html там же. Аналіз: .\Tools\Arena\arena.ps1 analyse -Run $run"
        if ($cfg.botSeed -or $cfg.rollSeed) { Write-Host "Порівняти наступний прогін з тими самими сидами бій за боєм: .\Tools\Arena\arena.ps1 pair -Run $run -With <наступний>" }
        break
    }

    $until = (Get-Date).AddSeconds(2)
    while ((Get-Date) -lt $until) {
        if ($live -and [Console]::KeyAvailable) {
            $k = [Console]::ReadKey($true)
            $ctrlC = $k.Key -eq 'C' -and ($k.Modifiers -band [ConsoleModifiers]::Control)
            if ($k.Key -eq 'Q' -or $k.Key -eq 'Escape' -or $ctrlC -or $k.KeyChar -eq 'й' -or $k.KeyChar -eq 'Й') { $stopAsked = $true; break }
            if ($k.Key -eq 'R' -or $k.KeyChar -eq 'к' -or $k.KeyChar -eq 'К') { & $arena report -Run $run 6>$null | Out-Null }
        }
        Start-Sleep -Milliseconds 150
    }
    if ($stopAsked) {
        Write-Host ''
        Write-Host 'Зупиняю (до 20 с): копії збережуть зігране й вийдуть...' -ForegroundColor Yellow
        & $arena stop -Run $run
        Write-Host "Зупинено. Зіграно $((@(Get-ChildItem $runDir -Filter status.json -Recurse | ForEach-Object { Get-Content $_.FullName -Raw | ConvertFrom-Json }) | Measure-Object done -Sum).Sum) боїв. Arena.bat з назвою '$run' продовжить." -ForegroundColor Green
        break
    }
}
if ($live) { [Console]::TreatControlCAsInput = $false }
Wait-Key
