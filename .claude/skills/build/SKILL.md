---
name: build
description: Build SailingGame.exe for the user to test. Use after any change to the project (code, shaders, data, scenes) and after git pull; also when the user asks for a build or a development (profiling) build.
---

# Білд гри

Шляхи нижче — як у документах (`E:/…`); на цій машині читати їх за `CLAUDE.local.md`.

## Release чи development

| | Release (за замовчуванням) | Development (`-dev`) |
|---|---|---|
| Тека | `Builds/Game` | `Builds/GameDev` |
| Для чого | Те, що тестує користувач; FPS міряти тут | Профайлінг: Unity Profiler підключається до `.exe` (Window → Analysis → Profiler → вибрати гравця), помилки видно на екрані в консолі розробника |
| Швидкість гри | Справжня | Повільніша: скрипти без частини оптимізацій, профайлер і перевірки коштують часу. FPS звідси не порівнювати з release |
| Білд | Інкрементний, швидкий | Окрема тека: перший білд з нуля, десятки хвилин |

Development — **лише коли користувач просить профайлінг**. Не як обхід, коли release-білд не вдається (наприклад, гра запущена).

## Кроки

1. **Чи не запущено цю копію.** Unity Editor, що відкрив цей проєкт, має бути закритий (batch-білд не відкриє вже відкритий проєкт): закритий — далі, відкритий — попросити закрити або зібрати через меню SailingGame → Build Game. `SailingGame.exe` **з `Builds/` цієї копії** — попросити користувача закрити й чекати; процес не вбивати. Гра з іншої копії (`SailingGame2`) білду не заважає. `PerfBuild` сам перевіряє, чи запущено `.exe` цієї копії, і виходить з помилкою в `build.log`; відкритий редактор Unity виявляє сам (рядок про іншу копію Unity з цим проєктом у лозі).
2. **Білд** (з кореня репозиторію):
   `"E:/Unity/Editors/6000.3.30f1/Editor/Unity.exe" -batchmode -quit -projectPath "E:/SailingGame/SailingGame" -executeMethod SailingGame.EditorTools.PerfBuild.BuildBatch -logFile "E:/SailingGame/SailingGame/Logs/build.log"` (додати `-dev` для development).
3. **Перевірити** код виходу й `Logs/build.log` (помилки компіляції й шейдерів). Упав — розібратися й виправити, не віддавати користувачеві.
4. **Відкрити теку:** `explorer "E:\SailingGame\SailingGame\Builds\Game"`.
5. **Сказати користувачеві**, що перевірити руками. Гру самому не запускати й знімків не робити (`CLAUDE.md` → «Як працюємо» п.8): сказати прямо, що картинку не перевірено.
6. **«Зміна не подіяла»** — спершу перевірити, що Unity її підхопив (перекомпілювалось, поле не серіалізоване в сцені: grep по `.unity`), і лише тоді міняти значення знову.
