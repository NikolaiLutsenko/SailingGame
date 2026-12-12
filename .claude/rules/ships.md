---
paths:
  - "SailingGame/Assets/_Project/Scripts/Ship/**"
  - "SailingGame/Assets/_Project/Scripts/Editor/*Rig*"
  - "SailingGame/Assets/_Project/Scripts/Editor/Ship*"
  - "SailingGame/Assets/_Project/Scripts/Editor/GraphicsTestSceneBuilder.cs"
  - "SailingGame/Assets/_Project/Art/Ships/**"
  - "ShipProjects/**"
  - "PLAN_Perf.md"
---

# Кораблі й моделі: продуктивність і новий корабель

Замір (`-capturePerf`, `-capturePlayer`) і знімки (`-captureShip`) нижче — **на прохання користувача** (`CLAUDE.md` → «Як працюємо» п.8). Без прохання: запропонувати замір у ключовій точці й перевіряти те, що видно з білду (`Logs/build.log`, лог сцени).

## Однакові моделі — GPU instancing або злиття з мешем корабля

1. **Модель, що повторюється** (ліхтарі, гармати, бочки, дрібниці на палубі), — малювати GPU instancing: один меш і спільний матеріал з `enableInstancing`, `Graphics.RenderMeshInstanced`. Зразки: `CannonInstancer`, `LanternInstancer`. **Не робити кожній копії свій `MeshRenderer` чи власний матеріал**: `ShipDamage.OwnMaterials` копіює матеріали кожному кораблю, і копії перестають злипатись.
2. **Нерухома одинична деталь з тим самим матеріалом, що й корпус,** — злити з мешем корабля (нижче). З іншим матеріалом злиття викликів не зменшує — тоді п.1.
3. Перед комітом: кількість викликів не росте з кількістю копій. Сказати користувачеві, скільки викликів додала модель.

## Покращення продуктивності — для всіх кораблів

Покращення для одного корабля, що підвищує продуктивність без втрати вигляду, — робити для всіх і дописати сюди правилом. Перевірка (на прохання): замір кожним кораблем гравця (`-capturePerf -capturePlayer Victory|Trinidad|Олександр`), вигляд — `-captureShip` тим самим кораблем.

## Новий корабель: гармати й LOD

1. **Гармати — інстансингом по видах** (`CannonInstancer`, `MECHANICS.md` → M15, M15.3). Автоматично: `ShipCannons.instancedGuns` = true, `CannonInstancer.GunTwins` зливає гармати одного виду, навіть з окремими мешами. Нічого не вимикати й не обходити.
2. **Рядок `[Guns]` у Player.log:** пакетів ≈ видів гармат × матеріалів гармати (десяток-два), а не гармат × матеріалів. Сотні — гармати не злились (інший матеріал, розмір, вершини поза допуском `GunTwins`): виправити до коміту.
3. **Тінь — зі спрощеного рівня** (`ShipHull.ShadowsFromLod`, M15.4). З `LODGroup` — від копій `<частина>_LOD1` дочірніми об'єктами частини (як `VictoryRigBuilder.AttachLods`). Без `LODGroup` — mesh LOD (`Editor/ShipMeshLods` з `GraphicsTestSceneBuilder.BuildShip`). Перевірити рядки `[MeshLod]` і `[Shadows] …: N parts cast their shadow from mesh LOD1`.
4. **Замір** `-capturePerf -capturePlayer <назва>` і рядки `[ships]` у perf.log (рендерери, draw call'и, трикутники, тіні) — порівняти з наявними кораблями. На прохання користувача.

## Новий корабель: злиття нерухомих деталей (M15.5)

1. **Пробний прохід:** `"E:/Unity/Editors/6000.3.30f1/Editor/Unity.exe" -batchmode -projectPath "E:/SailingGame/SailingGame" -executeMethod SailingGame.EditorTools.ShipMerge.DryRun -logFile "E:/SailingGame/SailingGame/Logs/merge_dry.log"`, рядок `[ShipMerge] <корабель>`: скільки деталей злилось би, викликів «було → стало», що лишилось окремо.
2. **Зливати** (SailingGame → Merge Ship Parts), лише якщо викликів менше на ≥ 30 на корабель. Деталі з різними матеріалами злиття не зменшує («Олександр»: 42 → 36, не злитий).
3. **Окремо лишається само** все, на що посилаються скрипти (гармати, кермо, щогли, такелаж, реї, вітрила, мотузки), члени `LODGroup` і приховане. Вручну цього не зливати. Новий скрипт, що рухає чи ховає частину корабля, тримає посилання на неї в серіалізованому полі — тоді інструмент її не зачепить.
4. **Після злиття перевірити в грі** (користувач або на його прохання): падіння щогл, такелаж на просвіт біля камери, пошкодження й пожежі, тіні (`[Shadows]`), замір `-capturePerf` і знімки `-captureShip`.
