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

# HUD бою — на UI Toolkit, без `OnGUI`

Рішення користувача 2026-12-21, #292/#293 (`PLAN_UIToolkit.md`, `MECHANICS.md` → M15.9). IMGUI будує все наново щокадру; HUD бою — дерево елементів UI Toolkit, яке оновлюється лише там, де щось змінилось.

1. **Усе, що на екрані під час бою постійно,** — елементи UI Toolkit під `UI/Toolkit/HudRoot`: `HudRoot.Layer(HudLayer.…)` дає шар на весь екран, координати — px екрана, y вниз (як було в GUI). Жодного нового `OnGUI` у HUD бою.
2. **Створювати елементи один раз** (ліниво, коли вперше показуються), далі лише писати в них: `Ui.Place`, `Ui.Set`, `Ui.Fill`, `Ui.Show`, `Ui.Move` (`UI/Toolkit/Ui.cs`) — вони не чіпають стиль, коли значення те саме. Ховати — `Show(false)`, а не видаляти. Видаляти (`RemoveFromHierarchy`) — в `OnDestroy` власника.
3. **Оновлення** — `HudRoot.Late(метод)` в `OnEnable`, `HudRoot.Unlate` в `OnDisable` (після руху камери). Вимкнений компонент ховає свої елементи сам. Замір — `PerfTimer.Measure("HUD.<панель>")`.
4. **Що рухається за кораблем чи курсором** — `Ui.PlaceMoving` / `Ui.Move` (translate, без нової розкладки), не `Place`; тексти, що з'являються в змінній кількості, — `HudLabels` (`Begin` … `Text`/`Box` … `End`). **Написи й панелі — лише для кораблів у фокусі** (свій і вибраний ворог, `ShipDamage.InFocus`; рішення користувача 2026-12-21): елементи для інших кораблів не створювати взагалі.
5. **Свої фігури** (план корпусу, гармати, прапор, мінікарта, рамка прицілу) — `HudShape`: `Clear` → `Fill`/`Quad`/`Turned`/`Grid` → `Done`. `Done` віддає меш у UI Toolkit лише якщо він змінився (хеш), тож координати округлювати до пікселя; те, що змінюється безперервно (хвиля, кораблі на мапі), — не частіше 30 разів на секунду. Перевірка — рядок `[HUD] … meshes handed anew …/s` у `Player.log`. Що часто повторюється однією текстурою — однією текстурою-атласом, тоді це один шматок мешу.
6. **Тінь і обведення тексту** — властивості напису (`Ui.Shadow`, `Ui.Outline`), а не копії напису. Рядки — без складання щокадру: `HudText.Num(…).text` або кеш при зміні числа.
7. **Миша:** клік і наведення на HUD читати з `Mouse.current` по прямокутниках, як `CrewOrdersHud.Blocks` (елементи HUD мишу не беруть, `PickingMode.Ignore`).
8. **На IMGUI поки лишаються** меню й вікна на вимогу (`GuiPainter`), екрани завантаження, `PadWheel`, дев-панелі — їх переводить етап 2 епіка #292. Повтор малює план корпусу через `HudShape.DrawNow`.
9. **Арена:** під `Looks.Off` `HudRoot` нічого не створює, `Layer` повертає null — код HUD має це пережити.
10. **Перевірка:** `-captureIslands -capturePerf -sweepLive 70 -liveShots <назва> -slotFile Tools/Perf/fleet_melee.json` — знімок кожного вікна і стоячий кадр з HUD (`Screenshots/live/<назва>/hud.png`); рядки `HUD.<панель>` у `perf.log`. Гру запускати з дозволу користувача (`CLAUDE.local.md`).
