---
paths:
  - "SailingGame/Assets/_Project/Scripts/UI/**"
  - "SailingGame/Assets/_Project/Scripts/Ship/ShipDamage.cs"
  - "SailingGame/Assets/_Project/Scripts/Ship/PlayerShipInput.cs"
  - "SailingGame/Assets/_Project/Scripts/AI/BattleManager.cs"
  - "SailingGame/Assets/_Project/Scripts/AI/ShipAI.cs"
  - "SailingGame/Assets/_Project/Scripts/Combat/GunLaying.cs"
  - "SailingGame/Assets/_Project/Scripts/Combat/ShipAiming.cs"
---

# HUD бою: малювати через `HudBatch`, а не викликами IMGUI

Рішення 2026-12-20, #250 (`MECHANICS.md` → M15.9, пункт «HUD бою одним мешем»). Кожен `GUI.Label` і `GUI.DrawTexture` — окремий виклик малювання з головного потоку щокадру; напис з обведенням — дев'ять таких. Те, що видно під час бою постійно, збирається в один меш.

1. **Усе, що на екрані під час бою постійно** (панелі, написи, іконки, смужки, позначки над кораблями), малювати через `UI/HudBatch.cs`: `HudBatch.Label` замість `GUI.Label`, `HudBatch.Texture` замість `GUI.DrawTexture` і `GUI.DrawTextureWithTexCoords`, `HudBatch.Fit` замість `ScaleMode.ScaleToFit`. Прямокутники, стилі й `GUI.color` — ті самі.
2. **Багато однакових прямокутників однієї текстури** (клітинки гармат, стрілки мінікарти) — `HudMesh`, а що міняється рідко — тримати готовим мешем (`HudMesh.Hold` … `Keep`, як панель корабля).
3. **На початку кожного `OnGUI` з такими викликами:** `using var hud = SailingGame.UI.HudBatch.Scope();` — додане малюється при виході з методу будь-яким шляхом.
4. **Порядок.** `HudBatch` малює пізніше, ніж викликано. Перед тим, що IMGUI малює сам поверх чи під низом (`GUI.Box`, кнопки, заокруглений `GUI.DrawTexture`, текст з `richText`), — `HudBatch.Flush()`. `HudMesh.Draw` робить це сам.
5. **Чого `HudBatch` не вміє:** `richText`, різати літеру навпіл на межі прямокутника, `GUI.BeginGroup`. Таке лишати на IMGUI з `Flush()` перед ним або розширити `HudBatch`. Поворот через `GUIUtility.RotateAroundPivot` працює.
6. **Меню й вікна, що відкриваються на вимогу** (вибір корабля, налаштування, статистика, підсумок бою), лишаються на IMGUI через `GuiPainter`: вони коштують лише поки відкриті. Кнопки, повзунки й усе, що приймає ввід, — теж IMGUI.
7. **Тексти** — через `HudText.Of` / `HudText.Num`, без складання рядків щокадру.
8. **Перевірка:** `-captureIslands -capturePerf -sweepLive 70 -liveShots <назва> -slotFile Tools/Perf/fleet_melee.json` знімає наприкінці той самий стоячий кадр через `HudBatch` і через IMGUI (`Screenshots/live/<назва>/hud_batch.png`, `hud_imgui.png`); порівняти нову панель на обох. `-hudImgui` малює весь HUD по-старому. Таймер `PerfTimer.Measure("GUI.<панель>")` у новому `OnGUI` — рядок у `perf.log`.
