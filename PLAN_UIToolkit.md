# План: інтерфейс на UI Toolkit замість IMGUI

Рішення користувача 2026-12-21: перевести UI з IMGUI (`OnGUI`, що будує все наново щокадру) на UI Toolkit. Перший етап — увесь HUD бою одразу, після нього `HudBatch` і `HudMesh` прибрати. Статуси — на дошці (епік і підзадачі).

## Чому

- IMGUI викликає `OnGUI` кожного компонента кілька разів за кадр (Layout, Repaint, події) і малює всередині проходу рендеру головного потоку (M15.9: `GUI.Repaint` — ~60 % рендеру на головному потоці в бою флоту).
- `HudBatch` / `HudMesh` (#250) — милиця поверх IMGUI: той самий опис кадру наново щокадру, лише в один меш.
- UI Toolkit тримає дерево елементів (retained), перебудовує лише змінене, текст — SDF (чіткий на будь-якому масштабі), стилі — властивостями.

## Основа (`UI/Toolkit/`)

1. **Один `UIDocument`** на гру (`HudRoot`, створюється з коду, `DontDestroyOnLoad`), `PanelSettings` з коду (`ScriptableObject.CreateInstance`), без UXML/USS-ассетів — у дусі «Made by code». `ScaleMode.ConstantPixelSize`, масштаб 1: координати збігаються з нинішніми (px, y вниз, від верхнього лівого кута), тож числа розкладки переносяться як є.
2. **Шрифт** — той самий, що в IMGUI (`GUI.skin.font`, LegacyRuntime), як SDF `FontAsset` (`FontAsset.CreateFontAsset`). Тінь і обведення тексту — `textShadow` / `unityTextOutline` замість двох-дев'яти копій напису.
3. **Шари:** кожна панель — свій кореневий `VisualElement` з `pickingMode = Ignore` (крім кнопок), абсолютне положення. Що рухається за кораблем чи курсором — `style.translate`, без перерахунку розкладки.
4. **Свої фігури** (план корпусу, щогли, квадратики гармат, хвиля прапора, мінікарта, кільце прицілу, стрілки) — елемент з `generateVisualContent` (`MeshGenerationContext.Allocate` + текстура-атлас, або `painter2D`). Меш перебудовується `MarkDirtyRepaint()` лише коли змінились дані (хеш стану), а не щокадру; там, де рух безперервний (хвиля прапора, мінікарта), — з частотою, як зараз панелі (`PanelPace`).
5. **Оновлення** — у `Update`/`LateUpdate` власника: порівняти нове значення з показаним і лише тоді писати в елемент (`text`, `style.*`). Жодного `OnGUI` у HUD бою.
6. **Видимість** — `style.display`, не створення-знищення.
7. **Ввід:** кнопки наказів команді — `PointerDownEvent` на елементі; «миша над HUD — не стріляти» (`CrewOrdersHud.Blocks`, `BattleMinimap.Blocks`) — через `panel.Pick` або збережені прямокутники.
8. **Замір:** `PerfTimer.Measure("HUD.<панель>")` в оновленні; ціна самого UI Toolkit — маркери `UIElements…` у `-capturePerf -markers`.

## Етапи

1. **HUD бою** (перша підзадача): `AmmoHud`, `CrewOrdersHud`, `TargetingHud`, `TeamFlagsHud`, `BattleMinimap`, панелі стану кораблів (`ShipDamage.DrawHud`, `ShipStatusPanel`, `GunRack`), рядки ботів (`ShipAI.DrawHud`), `ShipsHud`, `VolleyReport`, `ActivePause`, штурвал, вітрила й банер робіт (`PlayerShipInput`), написи `BattleManager` (крім екрана завантаження), написи прицілу (`GunLaying`, `ShipAiming`). Потім видалити `HudBatch`, `HudMesh`, `-hudImgui`, порівняння `hud_batch/hud_imgui` у `PerfSweep`, правило `.claude/rules/hud.md` переписати під UI Toolkit, M15.9 оновити.
2. **Меню й вікна:** головне меню, `QuickStart`, вибір корабля, налаштування (з `ControlsGuide`), підсумок бою, статистика, меню гри, екран завантаження. Навігація геймпадом (`PadNav`, #155) — фокусом UI Toolkit.
3. **Дев-оверлеї** (perf, чекліст, реплей, погода) — останніми або лишити на IMGUI.

## Перевірка етапу 1

- Знімки HUD до/після з того самого стоячого кадру (`-liveShots`, бій флоту) і на 21:9: розкладка й кольори ті самі, текст може бути трохи інакшим (SDF).
- Замір бою флоту `-capturePerf` до/після: головний потік і рендер на ньому (M15.9 — база 6,35 мс / 2,04 мс). Запуск гри — з дозволу користувача.
- Арена: `Looks.Off` — HUD не створюється взагалі.
