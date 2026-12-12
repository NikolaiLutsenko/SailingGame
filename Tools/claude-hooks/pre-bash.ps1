# Claude Code PreToolUse hook for Bash and PowerShell (.claude/settings.json). Enforces CLAUDE.md rules a model may forget:
#   - no Unity batch build while this copy's game or editor is running (the build would fail); the other copy is fine;
#   - arena runs of 500+ battles are started only by the user;
#   - the game is launched (captures, perf) only when the user asks: such a launch asks the user first.
# Exit 2 blocks the command and shows stderr to Claude; a JSON "ask" makes the user confirm.

try { $hook = [Console]::In.ReadToEnd() | ConvertFrom-Json } catch { exit 0 }
$cmd = [string]$hook.tool_input.command
if (-not $cmd) { exit 0 }

$proj = if ($env:CLAUDE_PROJECT_DIR) { $env:CLAUDE_PROJECT_DIR } else { [string]$hook.cwd }
$proj = [IO.Path]::GetFullPath($proj).TrimEnd('\')

function Block([string]$msg) { [Console]::Error.WriteLine($msg); exit 2 }

function Ask([string]$why) {
    @{ hookSpecificOutput = @{ hookEventName = 'PreToolUse'; permissionDecision = 'ask'; permissionDecisionReason = $why } } |
        ConvertTo-Json -Compress -Depth 3
    exit 0
}

$isArena = $cmd -match '-arena\b' -or $cmd -match 'arena(_console)?\.ps1' -or $cmd -match 'Arena\.bat'

# 1. Unity batch build: this copy's game or editor must be closed
if ($cmd -match 'Unity\.exe' -and $cmd -match '-batchmode') {
    $game = Get-Process SailingGame -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($proj + '\', [StringComparison]::OrdinalIgnoreCase) }
    if ($game) {
        Block ("This copy's SailingGame.exe is running ($(($game | Select-Object -First 1).Path)): the build would fail. " +
               "Ask the user to close it and wait; never kill it. (The other copy's game does not block.)")
    }
    $unityProj = [regex]::Escape("$proj\SailingGame") + '(["''\s\\/]|$)'
    $editor = Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine -notmatch '-batchmode' -and $_.CommandLine.Replace('/', '\') -match $unityProj }
    if ($editor) {
        Block "The Unity Editor has this project open: a batch build cannot open it. Ask the user to close the editor, or to build from the menu SailingGame -> Build Game."
    }
}

# 2. Arena: 500+ battles only by the user
if ($cmd -match 'Arena\.bat' -or $cmd -match 'arena_console\.ps1') {
    Block "Arena.bat / arena_console.ps1 ask questions interactively. For a check run use Tools/Arena/arena.ps1 start -Run <name> -Battles <N under 500>."
}
if ($cmd -match 'arena\.ps1[^;&|]*\bstart\b' -or $cmd -match '-arena(Total|Battles)\b') {
    $n = $null
    if ($cmd -match '-Battles\s+(\d+)') { $n = [int]$Matches[1] }
    elseif ($cmd -match '-arena(?:Total|Battles)\s+"?(\d+)') { $n = [int]$Matches[1] }
    if ($null -eq $n) {
        Block "Arena start without -Battles takes the run's old count (5000 for a new run). Give -Battles under 500; 500+ battles are started only by the user (CLAUDE.md -> Arena)."
    }
    if ($n -ge 500) {
        Block "Arena run of $n battles: runs of 500+ are started only by the user. Propose it (name, battles, copies, pairs, duration) and wait (CLAUDE.md -> Arena)."
    }
}

# 3. Launching the game (captures, perf runs) only when the user asks
if (-not $isArena -and $cmd -match '[\\/]SailingGame\.exe' -and
    $cmd -notmatch '(?i)tasklist|Get-Process|Get-CimInstance|IMAGENAME|\bgrep\b|\brg\b|Select-String|Test-Path|Get-Item|\bls\b|\bdir\b|explorer') {
    Ask "Launching the game: CLAUDE.md allows it only when the user asked for it (captures, perf runs)."
}

exit 0
