# Claude Code PostToolUse hook for Bash and PowerShell (.claude/settings.json): reminds of the changelog steps
# in WORKFLOW.md after git push and git pull.

try { $hook = [Console]::In.ReadToEnd() | ConvertFrom-Json } catch { exit 0 }
$cmd = [string]$hook.tool_input.command
if (-not $cmd) { exit 0 }

# Only a command that starts a line or a chained step, not the words inside a message or an issue body
$step = '(?m)(^\s*|[;&|]\s*)git\s+(-C\s+\S+\s+)?'
$note = $null
if ($cmd -match ($step + 'push\b')) {
    $note = 'git push done. Follow the changelog procedure in WORKFLOW.md: if this push adds something new for the colleague, write the changelog entry ' +
            '(docs/github-cli.md commands) and show the user the level and the text. ' +
            'Tuning or small fixes of the same task: the old entry is enough, say so.'
}
elseif ($cmd -match ($step + 'pull\b')) {
    $note = 'git pull done. Follow the post-pull procedure in WORKFLOW.md: show the user the colleague''s High and Medium changelog entries since the previous pull ' +
            '(none - say so). Then build the game (skill build).'
}
if ($note) {
    @{ hookSpecificOutput = @{ hookEventName = 'PostToolUse'; additionalContext = $note } } | ConvertTo-Json -Compress -Depth 3
}
exit 0
