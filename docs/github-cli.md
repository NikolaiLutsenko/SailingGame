# GitHub CLI: команди для дошки

Потрібен `gh` зі scope `project` (`gh auth status`).

## Читання дошки

Для старту покажи тільки потрібні колонки активних карток. Заміни `Tools` системою задачі. Картки без системи теж потрапляють у вибірку.

```sh
gh project item-list 2 --owner NikolaiLutsenko --limit 500 --format json --jq '.items[] | select(.status == "In Progress" and (.system == "Tools" or .system == null or .system == "")) | [.content.number, .title, .status, .system, (.assignees // [] | join(", "))] | @tsv'
gh issue view <номер> --repo accept-all-changes/SailingGame --json title,body,state,assignees
```

Для Git почни з `git status --porcelain | Group-Object { $_.Substring(0, 2) } | Select-Object Name, Count` у PowerShell (у Bash — `git status --porcelain | cut -c1-2 | sort | uniq -c`). Гілка — `git branch --show-current`, нові коміти колеги після fetch — `git log --oneline HEAD..origin/main`. Перелік змін показуй за шляхами задачі: `git status --short -- <шляхи>`, `git diff --stat -- <шляхи>`.

## Робота із задачею

```sh
# створити issue й додати на дошку
gh issue create --repo accept-all-changes/SailingGame --title "..." --body-file <файл> --assignee @me
gh project item-add 2 --owner NikolaiLutsenko --url <посилання на issue> --format json   # → id картки

# призначити (@me або логін)
gh issue edit 12 --repo accept-all-changes/SailingGame --add-assignee @me

# змінити статус
gh project item-edit --id <id картки> --project-id PVT_kwHOAcic7M4BvZr4 --field-id PVTSSF_lAHOAcic7M4BvZr4zhtaCuw --single-select-option-id <id статусу>
```

Id статусів: Backlog `390a888a` · Todo `f75ad846` · In Progress `47fc9ee4` · Testing `002ad893` · Done `98236657`

## Ідеї

```sh
# додати чернетку  → id картки
gh project item-create 2 --owner NikolaiLutsenko --title "..." --format json --jq .id

# позначити
gh project item-edit --id <id картки> --project-id PVT_kwHOAcic7M4BvZr4 --field-id PVTSSF_lAHOAcic7M4BvZr4zhtdWUA --single-select-option-id <id позначки>

# уся купа: позначка, id картки, ідея
gh project item-list 2 --owner NikolaiLutsenko --limit 500 --format json --jq '.items[] | select(.content.type=="DraftIssue" and .idea) | [.idea, .id, .title] | @tsv'

# перетворити на issue, далі поставити статус (сам стає Todo)
gh api graphql -f query='mutation($i:ID!,$r:ID!){convertProjectV2DraftIssueItemToIssue(input:{itemId:$i,repositoryId:$r}){item{id content{... on Issue{number url}}}}}' -f i=<id картки> -f r=R_kgDOWIU4Qw

# видалити
gh project item-delete 2 --owner NikolaiLutsenko --id <id картки>
```

Id позначок: ❗ Важлива `43289d7f` · 💭 Подумати `1d1f3025`

## Ченджлог

```sh
# Impact
gh project item-edit --id <id картки> --project-id PVT_kwHOAcic7M4BvZr4 --field-id PVTSSF_lAHOAcic7M4BvZr4zhtcjKc --single-select-option-id <id рівня>

# рядок Changelog
gh project item-edit --id <id картки> --project-id PVT_kwHOAcic7M4BvZr4 --field-id PVTF_lAHOAcic7M4BvZr4zhtcjKk --text "..."

# ще один запис до вже закритої задачі (перший не чіпати): чернетка → id картки, далі Status Done, Impact, Changelog як вище
gh project item-create 2 --owner NikolaiLutsenko --title "#12: що додано" --format json --jq .id

# усі записи: рівень, номер, автор, рядок (у чернеток номера нема — він у назві)
gh project item-list 2 --owner NikolaiLutsenko --limit 500 --format json --jq '.items[] | select(.status=="Done" and .impact) | [.impact, (if .content.number then "#\(.content.number)" else .title end), (.assignees // [] | join(",")), .changelog] | @tsv'

# які задачі закрито з дати
gh issue list --repo accept-all-changes/SailingGame --state closed --search "closed:>=2026-12-11" --json number,closedAt
```

Id рівнів: 🔴 High `e12f6844` · 🟡 Medium `b3be1403` · ⚪ Low `d37ff3be`
