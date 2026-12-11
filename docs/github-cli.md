# GitHub CLI: команди для дошки

Потрібен `gh` зі scope `project` (`gh auth status`).

```sh
# що на дошці
gh project item-list 2 --owner NikolaiLutsenko --limit 200

# створити issue й додати на дошку
gh issue create --repo NikolaiLutsenko/SailingGame --title "..." --body "..." --label bug
gh project item-add 2 --owner NikolaiLutsenko --url <посилання на issue> --format json   # → id картки

# призначити (@me або логін)
gh issue edit 12 --repo NikolaiLutsenko/SailingGame --add-assignee @me

# змінити статус
gh project item-edit --id <id картки> --project-id PVT_kwHOAcic7M4BvZr4 --field-id PVTSSF_lAHOAcic7M4BvZr4zhtaCuw --single-select-option-id <id статусу>
```

Id статусів: Backlog `390a888a` · Todo `f75ad846` · In Progress `47fc9ee4` · Testing `002ad893` · Done `98236657`
