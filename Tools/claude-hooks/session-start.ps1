# Claude Code SessionStart hook (.claude/settings.json): the daily cleanup (Tools/cleanup.ps1 skips itself if it ran today)
# and a check that the repository's git hooks are on. Its output goes into Claude's context.

$proj = if ($env:CLAUDE_PROJECT_DIR) { $env:CLAUDE_PROJECT_DIR } else { (Get-Location).Path }

& (Join-Path $proj 'Tools\cleanup.ps1') 2>&1 | ForEach-Object { "$_" }

$hooksPath = git -C $proj config core.hooksPath 2>$null
if ($hooksPath -ne 'Tools/githooks') {
    "[hooks] git hooks are off in this copy: tell the user to run once:  git config core.hooksPath Tools/githooks"
}
exit 0
