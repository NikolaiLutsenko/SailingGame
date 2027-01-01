# Закриті ассети

Репозиторій гри публічний. Голови й волосся MetaHuman і рухи з наборів Fab безкоштовні для гри, але роздавати їх файлами не можна. Тому вони лежать у закритому [accept-all-changes/SailingGame-assets](https://github.com/accept-all-changes/SailingGame-assets), підключеному як git submodule:

`SailingGame/Assets/_Project/Art/Private/` → `Crew/Resources/Crew/Sailor*` (вісім матросів) і `Moves.bytes` (рухи акторів).

Коміт гри пам'ятає точну версію ассетів, тож код і моделі завжди пасують одне до одного.

## Перший раз на новому комп'ютері

1. Власник акаунта GitHub приймає запрошення: <https://github.com/accept-all-changes/SailingGame-assets/invitations>. Це робить людина, не агент.
2. З кореня гри: `git pull`, потім `sh Tools/private_assets.sh`. У PowerShell: `git -c "alias.private=!sh Tools/private_assets.sh" private`.
3. Перевірити: `git submodule status` показує хеш без `-` і `+` на початку, у теці є `SailorTopman.fbx` розміром у мегабайти. Якщо файл на сто байтів, це вказівник LFS: `git -C SailingGame/Assets/_Project/Art/Private lfs pull`.
4. Зібрати гру **з даними** (не `-scripts`) за [навичкою build](../.claude/skills/build/SKILL.md). Додаткових прапорців не треба: Unity бере моделі з цієї теки сама.

## Далі

Після `git pull` ассети оновлює git-хук `post-merge`, на старті сесії Claude Code — `session-start.ps1`. Обидва викликають `Tools/private_assets.sh`; локальних змін і комітів він не чіпає. Git-хуки вмикає `git config core.hooksPath Tools/githooks`. Після `git pull --rebase` хук може не спрацювати, тоді виконай скрипт сам. Рядок `[private assets] … needs a build with data` означає: потрібен білд із даними.

## Змінити або додати

1. Поклади файли в `Art/Private/` разом із `.meta`. Інструменти `Tools/Blender/Crew/export_doll.py` і `bake_moves.py` приймають цю теку як місце призначення. Unity вантажить з неї за тією самою назвою: `Resources.Load("Crew/<Name>")`.
2. Перевір гру, потім закоміть і запуш **спершу ассети**:
   ```
   git -C SailingGame/Assets/_Project/Art/Private add -A
   git -C SailingGame/Assets/_Project/Art/Private commit -m "..."
   git -C SailingGame/Assets/_Project/Art/Private push origin main
   ```
3. Потім гру, з новою версією ассетів у тому самому коміті, що й код: `git add SailingGame/Assets/_Project/Art/Private`, коміт, пуш. Хук `pre-push` зупинить пуш гри, якщо ассети ще не на сервері.

Проміжних версій важких файлів не комітити: сховище LFS в організації спільне й невелике.

## Якщо ассетів немає

Гра збирається і працює: на палубах попередні фігурки, їх рухає лише код (`CrewCast.FileOf`, M3.20). У лозі рядок `[Crew] no figures Resources/Crew/Sailor*`. Якщо старі фігурки видно в того, хто має доступ, ассети не підтягнуто або білд був без даних.
