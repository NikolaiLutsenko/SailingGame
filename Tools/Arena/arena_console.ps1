# Arena in one window (Arena.bat in the repository root): asks how many battles and copies, the pairs and, for a new run,
# the seeds (default 1 = all four seeds, so battle n replays in a later run: M20.10, M20.12; an old run keeps its own),
# starts arena.ps1, then shows a progress bar and the time left until the run ends or Q stops it the right way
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
    @($ids | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue } | Where-Object { $_ -and $_.ProcessName -eq 'SailingGame' })
}

function Format-Span([double]$sec) {
    if ($sec -lt 0 -or [double]::IsInfinity($sec) -or [double]::IsNaN($sec)) { return '—' }
    $t = [TimeSpan]::FromSeconds([math]::Round($sec))
    if ($t.TotalHours -ge 1) { return '{0} год {1:00} хв' -f [math]::Floor($t.TotalHours), $t.Minutes }
    if ($t.TotalMinutes -ge 1) { return '{0} хв {1:00} с' -f $t.Minutes, $t.Seconds }
    return '{0} с' -f $t.Seconds
}

function Wait-Key { if (-not $live) { return }; Write-Host ''; Write-Host 'Натисни будь-яку клавішу, щоб закрити вікно.'; [void][Console]::ReadKey($true) }

if ($live) { Clear-Host }
Write-Host '=== Арена: бої ботів без картинки ===' -ForegroundColor Cyan
Write-Host ''

# A run already going (the window was closed while it ran): watch it instead of starting a second one
$run = $null
$going = @(Get-ChildItem $dataDir -Directory -ErrorAction SilentlyContinue | Where-Object { (Get-RunProcs $_.FullName).Count -gt 0 })
if ($going.Count -gt 0) {
    $run = $going[0].Name
    Write-Host "Прогін '$run' уже йде (копій гри: $((Get-RunProcs $going[0].FullName).Count)). Показую його." -ForegroundColor Yellow
    Start-Sleep -Seconds 2
} elseif (@(Get-CimInstance Win32_Process -Filter "Name='SailingGame.exe'" | Where-Object { $_.CommandLine -match '\s-arena(\s|$)' }).Count -gt 0) {
    Write-Host 'Копії арени вже працюють без прогону. Зупини їх і запусти арену знову:' -ForegroundColor Yellow
    Write-Host 'дві арени одночасно 2026-12-11 поклали Windows. (Сама гра арені не заважає.)'
    Wait-Key; exit 1
} else {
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
    Write-Host ''
    $a = @{ Run = $run; Battles = $battles; Workers = $workers; Big = $true }
    if ($pairs) { $a.Pairs = $pairs }
    if ($Game -and -not $cfgOld) { $a.Game = $Game; Write-Host "Білд: $Game" }
    if ($seed -gt 0) { $a.BotSeed = $seed; $a.WeatherSeed = $seed; $a.MapSeed = $seed; $a.RollSeed = $seed }   # MapPool: arena.ps1 gives a new run 32
    if (-not $cfgOld) { Write-Host $(if ($seed -gt 0) { "Сиди: $seed (бот, погода, мапа — пул 32 мап, кидки)." } else { 'Сиди: без сидів (усе випадкове).' }) }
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
