# Прапорці запуску SailingGame

[Запуск гри](#запуск-гри) · [Зйомка](#зйомка) · [Профайлінг](#профайлінг) · [Кар’єра](#карєра) · [Арена](#арена) · [Збірка](#збірка)

Приклади для PowerShell із кореня репозиторію. Шляхи з пробілами бери в лапки. Прапорці проєкту чутливі до регістру, десяткові числа в більшості сценаріїв пишуться через крапку. У прикладах заміни шляхи, номери слотів і сіди на потрібні. Варіанти, що потребують сценарію, додавай до команди цього сценарію.

**Як вести довідник.** З’явився новий постійний ключ запуску гри чи збірки — додай його сюди в тому самому коміті: рядок із прикладом і дією в таблицю відповідного розділу. Змінився ключ — онови рядок, прибрано — видали. Тимчасових ключів, які зникнуть до пуша, не вноси.

## Запуск гри

```powershell
& ".\SailingGame\Builds\Game\SailingGame.exe" -slotFile "D:\Tests\battle.json" -screen-fullscreen 0 -logFile "D:\Tests\player.log"
& ".\SailingGame\Builds\ShaderDiagnostics\SailingGame.exe" -graphicsPreset 1
```

У профілі `lock.ps1 launch` аргументи гри йдуть у `-Arguments`. Профілі `perf*` додають `-muteAudio`. Для чекліста використовуй `-Checklist` і за потреби `-Timeout` в обгортці. Вона передасть грі `-checklist` і, якщо задано таймер, `-closeAt`. Після запуску з чеклістом одразу підключи монітор за [процедурою build](../.claude/skills/build/SKILL.md#моніторинг-чату-перевірки). Профілі описані в [lock-profiles.json](../Tools/lock-profiles.json), локальні шляхи й порядок запуску — в `CLAUDE.local.md`.

| Прапорець і приклад | Дія |
| --- | --- |
| `-slot 1` | Починає бій із першої позиції в списку швидкого старту. |
| `-uiKit` | Відкриває сцену огляду UI-кіта з перемиканням фону та масштабу. У редакторі вона доступна через SailingGame → Open UI Kit Scene. |
| `-slotFile "D:\Tests\battle.json"` | Починає бій із JSON швидкого старту. Приймає об’єкт бою або слот із вкладеним `battle`. Поле `arcadeSailing: true` задає аркадну тягу для корабля гравця. Має пріоритет над `-slot`. |
| `-checklist "D:\Tests\check.json"` | Відкриває панель перевірки з JSON, наприклад `{"title":"Причал","items":["Видно край пірса"]}`. |
| `-closeAt "D:\Tests\deadline.txt"` | Читає час завершення з файла в ISO 8601, наприклад `2026-12-30T20:30:00Z`. Гра показує таймер за 30 с до виходу й записує новий час у той самий файл, якщо тест продовжили. |
| `-muteAudio` | Вимикає звук на цей запуск. |
| `-queuedFrames 2` | Задає `QualitySettings.maxQueuedFrames`. Типово `4`. |
| `-trees 0` | Задає щільність дерев у межах `0–3`. `0` вимикає дерева, `3` дає найбільшу щільність. |
| `-graphicsPreset 1` | Запускає діагностичний Player з пресетом `1` Medium, `2` Above Medium, `3` High або `4` Low. У `-shaderPresetCheck` доступний лише `1`. Для сценаріїв з `-capture…` є `-capturePreset`. |
| `-noPsoWarmup` | Вимикає автоматичний прогрів PSO. |
| `-shaderLog` | Лише в development-білді: кожен варіант шейдера, який гра вперше малює, іде в `Player.log`. Вимикає прогрів PSO. З логів `python Tools/Shaders/used.py <Player.log>` доповнює список для `-usedShaders`. |
| `-tracePso` | Записує PSO в development-білді під час гри й зберігає список у `PSO/<API>.graphicsstate` при виході. Запуск із записом іде без автоматичного прогріву. |
| `-gcSections` | Увімкнути детальний облік алокацій за секціями. Лічильник алокацій кадру доступний у development-білді. |
| `-botFix ","` | Задає перелік експериментальних правок бота через кому замість збереженого вибору. Поточний enum `ShipAI.Fix` містить лише `None`, тому приклад задає порожній набір. |

`-slot` і `-slotFile` вмикають фонову роботу й кеш мап для швидкого старту. Будь-який прапорець із префіксом `-capture` переводить запуск у режим зйомки з фоновою роботою та вимкненим звуком. У таблицях нижче перелічені конкретні сценарії й модифікатори, які читає код. [QuickStart.cs](../SailingGame/Assets/_Project/Scripts/UI/QuickStart.cs) · [GameSettings.cs](../SailingGame/Assets/_Project/Scripts/Core/GameSettings.cs) · [PsoCache.cs](../SailingGame/Assets/_Project/Scripts/Core/PsoCache.cs)

### Параметри Unity Player

Проєкт використовує стандартні прапорці Unity для вікна, логів і режиму без графіки. Повний список параметрів рушія є в [довідці Unity Player](https://docs.unity3d.com/6000.3/Documentation/Manual/PlayerCommandLineArguments.html).

| Прапорець і приклад | Дія |
| --- | --- |
| `-screen-fullscreen 0` | Віконний режим. `1` запитує повноекранний режим. |
| `-screen-width 1920`, `-screen-height 1080` | Ширина й висота вікна або режиму екрана в пікселях. |
| `-popupwindow` | Вікно без рамки. |
| `-logFile "D:\Tests\player.log"` | Окремий файл лога цього запуску. |
| `-batchmode -nographics` | Пакетний запуск без графічного пристрою, зокрема для арени. Прапорець арени передається окремо. |
| `-job-worker-count 2` | Початкова кількість воркерів Unity Jobs. Цей прапорець передає обгортка арени. |

### Перемикачі рендерингу

| Прапорець і приклад | Дія |
| --- | --- |
| `-groundLive` | Малює землю наживо, без запікання сторінок поверхні. |
| `-terrainLegacy` | Використовує старий шлях малювання землі через URP Terrain/Lit. |
| `-landShadowMap` | Вимикає окрему систему тіні суші `LandShade` і повертає землю до карти тіней сонця. |
| `-noEco` | Вимикає карту вологості ґрунту. |
| `-noRockAlt` | Вимикає альтернативний матеріал скель у терені. |
| `-noSeabedCut` | Вимикає відсікання прихованого морем дна. |
| `-flatLand` | Вмикає однотонний прохід землі для заміру, із збереженням її геометрії. |
| `-foliageLit` | Перемикає матеріали рослинності зі спеціального шейдера листя на освітлений матеріал. |
| `-impostorRaw` | Залишає атласи імпосторів рослинності без стиснення. |
| `-impostorDebug 1` | Передає діагностичне значення `_ImpDebug` матеріалу імпостора. |
| `-patchDebug 1` | Діагностика латок покриву під пальмами. `1` підсвічує покриття пурпуровим, `2` показує колір без освітлення. |
| `-bakeFarWoods` | Запитує запікання атласу далекого лісу. |
| `-oceanRipple 0.5` | Задає силу дрібної хвилі в межах `0–1`. |
| `-cloudNoTurn` | Вимикає спеціальну обробку повороту камери в накопиченні хмар. |
| `-rainAlways` | Залишає прохід дощу активним навіть без частинок. |
| `-noShadowLod` | Вимикає окремі LOD для тіней корпусу. |
| `-proceduralSails` | Вмикає процедурне полотно вітрил. |
| `-ballBillboards` | Перемикає бризки від ядер на шлях із billboard. |
| `-jetBillboards` | Перемикає струмені гарматного диму на шлях із billboard. |
| `-smokeLowQuality` | Вибирає низьку якість диму й обмежує його відбиття. |
| `-smokeFullResolution` | Вимикає зниження роздільності проходу диму. |
| `-smokeMirrorEveryFrame` | Оновлює відбиття диму щокадру. |

Джерела [IslandMap.cs](../SailingGame/Assets/_Project/Scripts/World/IslandMap.cs), [IslandFlora.cs](../SailingGame/Assets/_Project/Scripts/World/IslandFlora.cs), [GunSmoke.cs](../SailingGame/Assets/_Project/Scripts/Combat/GunSmoke.cs), [PerfSweep.Terrain.cs](../SailingGame/Assets/_Project/Scripts/Core/PerfSweep.Terrain.cs).

## Зйомка

```powershell
& ".\SailingGame\Builds\Game\SailingGame.exe" -captureIslands -captureSeed 404 -captureTime Day -captureTag land-404
& ".\SailingGame\Builds\Game\SailingGame.exe" -captureDeckAim -capturePlayer Victory
```

`-captureIslands` запускає сценарій `IslandViewCapture`. `-captureOcean` та `-captureDeckAim` запускають його самі. Решта перемикачів цього сценарію потребують `-captureIslands`, якщо в таблиці прямо не вказано іншу точку входу. Наприклад, для залпу передай `-captureIslands -captureVolley`.

| Прапорець і приклад | Дія |
| --- | --- |
| `-captureIslands` | Знімає стандартні ракурси острова й моря. Також запускає спеціальні сценарії нижче. |
| `-captureDeckAim` | Знімає приціл із палуби на обидва борти. Без `-capturePlayer` проходить усі доступні кораблі. |
| `-captureStartup` | Додає кадри перших восьми секунд бою. |
| `-capturePadAim` | Знімає прицілювання за допомогою віртуального геймпада. |
| `-captureEnemyPanel` | Знімає панель вибраного ворога на різних відстанях і масштабах. |
| `-captureHull` | Знімає панель стану й пошкодження корпусу. З `-captureShip` потім знімає пошкоджений корабель зблизька. |
| `-captureShip` | Додає крупні плани корабля в наборі кадрів острова. |
| `-captureSpin` | Записує послідовність кадрів під час повороту камери для перевірки мерехтіння. |
| `-blinkFrames` | Тримає кадри останньої хвилини в `Screenshots/blink`. Кнопка «Лишити запис» у чаті перевірки зберігає їх. Прогін із ним не годиться для замірів часу (M11.10). |
| `-captureMenu` | Самостійно запускає зйомку головного меню. |
| `-captureControls` | Самостійно запускає зйомку довідки з керування. |
| `-captureShipIcons` | Самостійно запускає зйомку іконок кораблів. |
| `-captureReplay last` | Самостійно знімає останній повтор. Приймає також ID повтору або `now` для тестового запису й зйомки поточного бою. |
| `-captureEnsign` | Самостійно запускає серії кадрів кормового прапора за різного вітру. |
| `-captureEnsignStills` | Самостійно запускає одиночні кадри кормового прапора. |
| `-captureEnsignOnly astern` | Фільтрує назви серій `-captureEnsign` за підрядком. |
| `-capturePlayer Victory`, `-captureEnemy Frigate` | Задають кораблі за фрагментами назв у підборі для зйомки. |
| `-captureSeed 404` | Сід мапи бою для зйомки. `-slot` або `-slotFile` мають пріоритет. |
| `-captureIslandRank 2` | Вибирає острів за місцем у списку за розміром, починаючи з `1`. |
| `-captureTime Day`, `-captureState Light`, `-captureClouds Few` | Вибирають записи часу доби, погоди й хмарності з бази погоди. |
| `-captureBiome Northern` | Задає біом для заміру через `-capturePerf` або `-captureOcean`. |
| `-captureWeatherSeed 12345` | Фіксує випадкові параметри погоди для кадрів. |
| `-captureFall Snow`, `-captureRain Heavy` | Фіксують опади. `-captureFall` застосовується в перф-сценарії, `-captureRain` — під час зйомки кадрів. Значення `None`, `Weak`, `Heavy`, `Storm`, `Snow`, `Blizzard`. |
| `-captureFog Light` | Задає туман у перф-сценарії. Значення `None`, `Light`, `Heavy`. |
| `-captureTag baseline` | Ім’я підтеки результатів у сценаріях, що використовують теги. |
| `-captureViews 5_shore,8_open` | Лишає ракурси, чиї назви починаються з указаних префіксів. |
| `-captureHours 8,17.2` | Запускає серію кадрів для заданих сонячних годин. |
| `-capturePresets 1,3` | Задає список пресетів для серії `-captureHours`. `0` лишає поточний. |
| `-capturePreset 1` | Задає графічний пресет запуску зйомки. Нумерація та сама, що для `-graphicsPreset`, з урахуванням обмежень білда. |
| `-captureMedium` | Вмикає окремі середні налаштування для зйомки, зокрема текстури 2048, анізотропію 8× для решти поверхонь і середній дим. |
| `-captureMsaa 2` | Задає рівень MSAA для зйомки. Код приймає `0`, `1`, `2` або `4`. |
| `-captureHdr 64` | Задає 32- або 64-бітний HDR-буфер камери. |
| `-captureSoftShadows High` | Задає м’якість сонячних тіней. Типові рівні `Low`, `Medium`, `High`. |
| `-postSat 0`, `-postCon 0` | Задають насиченість і контраст у постобробці сценарію. |
| `-postTonemap neutral` | Вибирає тонмапінг `neutral` або `none`. Інше непорожнє значення вибирає ACES. |
| `-captureShipMirror 2`, `-captureIslandMirror 0` | Рівні відбиттів кораблів і островів. `0` вимикає, `2` задає SSR. |
| `-captureSmokeMirror 1` | Рівень відбиття диму. `0` вимикає, `1` відбиває контур. |
| `-captureShipMirrorCalm 0.5`, `-captureShipMirrorBoost 1.5` | Задають згладжування відбиття корабля в межах `0–1` і невід’ємний множник його яскравості. |
| `-captureShipMirrorAB` | Додає кадри з альтернативними режимами відбиття кораблів та островів. |
| `-captureOceanAB` | Додає кадри без пропуску роботи в шейдері моря. |
| `-captureSeabedAB` | Додає кадри без відсікання дна, якщо відсікання було активне. |
| `-captureLodAB` | Додає кадри з примусовим LOD0 кораблів. |
| `-captureNoSea` | Вимикає море перед зйомкою. |
| `-captureNoLand` | Вимикає малювання землі під час зйомки ракурсів. |
| `-captureNoInstancing` | Вимикає інстансинг цілого Unity Terrain під час зйомки ракурсів. |
| `-captureFlatLand` | Прибирає карти нормалей із шарів цілого Unity Terrain під час зйомки ракурсів. |
| `-captureProfile` | Друкує у лог профілі висот острова за вісьмома напрямками. |

Джерела [IslandViewCapture.cs](../SailingGame/Assets/_Project/Scripts/World/IslandViewCapture.cs), [EnsignCapture.cs](../SailingGame/Assets/_Project/Scripts/World/EnsignCapture.cs), [ReplayPlayer.cs](../SailingGame/Assets/_Project/Scripts/UI/ReplayPlayer.cs).

## Профайлінг

```powershell
& ".\SailingGame\Builds\Game\SailingGame.exe" -captureIslands -capturePerf -captureSeed 404 -sweepOnly "flora="
& ".\SailingGame\Builds\Game\SailingGame.exe" -captureOcean -oceanViews sun,away -oceanSteps ocean,rippleoff
& ".\SailingGame\Builds\Game\SailingGame.exe" -captureIslands -captureVolley -volleySide port -volleyRepeats 2
```

Модифікатори різних замірів можуть читатися тільки у своїй гілці. Для `-sweepLive`, `-terrainBench`, `-mirrorBench`, `-iceBench`, `-sailBench`, `-sailScript`, `-sweepRock`, `-crewAt`, `-sweepIsland` і `-sweepFleetView` починай із `-captureIslands -capturePerf`. Для сценаріїв без додаткових модифікаторів використай перший рядок таблиці або потрібну окрему точку входу.

| Прапорець і приклад | Дія |
| --- | --- |
| `-capturePerf` | Запускає автоматичний замір компонентів кадру й завершує гру після сценарію. |
| `-sweepOnly "flora="` | Лишає в загальному проході кроки за префіксами через кому. Суфікс `=` вимагає повного збігу назви. |
| `-sweepRepeat 3` | Повторює вибраний набір кроків до 20 разів. |
| `-captureOcean` | Окремий замір моря. Самостійна точка входу. |
| `-oceanViews sun,away,down` | Ракурси заміру моря. Типово `sun,away`. |
| `-oceanSteps ocean,rippleoff` | Кроки заміру моря. Типовий набір також містить `seaaniso1`, `seaaniso2`, `seaaniso4`, `seaaniso8`, `ripple400` і `ripple150`. |
| `-oceanShots` | Додає знімки до заміру моря. |
| `-captureVolley` | Замірює серії бортових залпів у заданій сцені й завершує гру. |
| `-volleySide port` | Залпи лівим бортом. Правий борт типовий. |
| `-volleyOnly full,powder` | Фільтрує варіанти за префіксами через кому. `powder`, `sprites` і `resolution` додають окремі контрольні варіанти. |
| `-volleyRepeats 2` | Кількість залпів на варіант. Типово `2`, мінімум `1`. |
| `-volleyWindow 20` | Вікно виміру після команди, у секундах. Межі `1–60`. |
| `-volleyKeepSmoke` | Залишає дим попередніх залпів між вимірами. |
| `-sweepLive 150` | Живий замір бою флотів. Без значення 150 с, числове значення обмежене `20–600` с, `end` запускає варіант до кінця бою з межею 1800 с. |
| `-liveOwnCamera` | Для `-sweepLive` лишає штатну ігрову камеру. |
| `-liveSweepAtGpu 12` | Після перших 30 с запускає замір компонентів, якщо час GPU у вікні досяг заданих мілісекунд. |
| `-liveShots baseline` | Зберігає кадри живого заміру в `Screenshots/live/baseline`. |
| `-profileRaw` | Пише сиру трасу Unity Profiler для живого заміру в development-білді. |
| `-markers` | Виводить маркери профайлінгу кадру. У живому замірі робить це на шостому вікні. |
| `-sweepFleetView` | Замір флоту зі сценарною камерою. |
| `-sweepIsland 404,405` | Замірює наведені сіди островів. |
| `-islandFlight` | У `-sweepIsland` використовує проліт над островом. |
| `-terrainBench` | Запускає замір проходів землі. |
| `-terrainOnly flight` | Обирає частину заміру землі. Код розрізняє `all`, `turn`, `sail`, `total`, `pace`, `parts`, `baked` і `flight`. |
| `-sweepRock` | Запускає замір варіантів скель. |
| `-crewAt 40,100,165` | Замірює екіпаж із заданих відстаней у метрах. |
| `-sailBench both` | Замірює вітрила з боку, зблизька або з обох ракурсів. Значення `side`, `close`, `both`. |
| `-sailBenchLive` | Лишає сцену живою під час заміру вітрил. |
| `-sailBenchShot canvas` | Задає ім’я для знімків крупного ракурсу вітрил. |
| `-sailScript` | Окремий замір коду вітрил. |
| `-mirrorBench` | Запускає A/B замір відбиттів. |
| `-iceBench` | Замір льоду на північній мапі з трьох ракурсів: айсберги, великі крижини, велетень. Разом із `-captureIslands -capturePerf -slotFile <файл бою з "ice": true> -sweepOnly ice`. Кроки: `iceMirror`, `iceBergs`, `iceSheets`, `iceSlabs`, `iceSlush`, `iceFloes`, `iceRide`, `iceMoving` (навпаки: у кроці «off» рухаються 20 шматків). |
| `-mirrorViews island,veil,open` | Вибирає ракурси заміру відбиттів. |
| `-mirrorProfile` | Замість звичайних кроків заміру відбиттів запускає профіль кожного ракурсу. |

Джерела [PerfSweep.cs](../SailingGame/Assets/_Project/Scripts/Core/PerfSweep.cs), [PerfSweep.Terrain.cs](../SailingGame/Assets/_Project/Scripts/Core/PerfSweep.Terrain.cs), [VolleyPerfCapture.cs](../SailingGame/Assets/_Project/Scripts/World/VolleyPerfCapture.cs).

## Кар’єра

```powershell
& ".\SailingGame\Builds\Game\SailingGame.exe" -captureIslands -voyageSeed 404 -voyageAt big -voyageHour 17.2 -voyagePlay
```

Починай із `-captureIslands -voyageSeed <n>`. Сід активує сценарій кар’єри навіть коли далі вибрано збережений слот.

| Прапорець і приклад | Дія |
| --- | --- |
| `-voyageSeed 404` | Вибирає сід світу кар’єри й активує сценарій. |
| `-voyagePlay` | Лишає кар’єру відкритою для гри після підготовки. |
| `-voyageSave 1` | Читає наявний слот кар’єри для сценарію. |
| `-voyageCareer400` | У збірках із раннім прототипом світу перемикає генератор тестової кар’єри на світ завширшки 400 км. У новішій `main` цей генератор застосовується штатно. |
| `-islandStand "90 10 20"` | Порівнює повну землю, далеку модель і штатний вигляд острова. Першим числом передай азимут у градусах, далі — дистанції в кілометрах. |
| `-voyageRoute "D:\Tests\route"` | Програє записане плавання кар'єри з теки (`career.json`, `track.csv`) і пише підсумок кадрів у `result.txt` (M22.15). |
| `-routeRecord "D:\Tests\routes"` | Записує кожне плавання кар'єри в окрему теку для `-voyageRoute`. |
| `-routeWeather "Tools\Perf\noon_clear.json"` | Погода й час доби на старті для `-voyageRoute` або `-voyageShots`. Для однакової погоди на всіх знімках залиш три поля погоди в списку ракурсів порожніми. |
| `-voyageAt big` | Починає біля найбільшого острова. `group` вибирає групу островів, число — острів за номером у сценарії. |
| `-voyageShift 500` | Зсуває стартову координату `x`. |
| `-voyageHour 17.2`, `-voyageDay 2` | Час доби й номер дня для тестової кар’єри. |
| `-voyageClock 60` | Задає швидкість годинника кар’єри для сценарію заміру. |
| `-voyageFog Heavy` | Вибирає туман `None`, `Light` або `Heavy`. |
| `-voyageFarOver` | Вмикає експериментальний режим далеких островів і відповідний ракурс. |
| `-voyagePort 1` | Вибирає автоматично згенерований порт за номером. |
| `-voyageQuay "D:\Tests\quay.json"` | Читає постановку причалу з JSON для зйомки. |
| `-voyageHarborAssets "D:\Tests\harbor-assets"` | У збірках із прототипом `HarborAssetPreview` бере набір моделей для зйомки порту з указаної теки. |
| `-voyageHarborFleet` | У збірках із прототипом `HarborAssetPreview` додає кораблі в постановку зйомки порту. |
| `-voyageWoods` | Знімає далекий ліс. |
| `-voyageShots "D:\Tests\shots.txt"` | Знімає ракурси кар’єри за списком із текстового файла. |
| `-nearIslandMirrorModels` | У кар’єрі вмикає прототип ближніх відбиттів на перевернутих моделях (#383). Для A/B на ракурсах із `-voyageShots` додай `-capturePerf -sweepOnly nearIslandMirrorModels`. |

Кроки `-sweepOnly` для далеких островів (разом із `-captureIslands -voyageSeed <n> -capturePerf`):

| Крок | Що вимикає |
| --- | --- |
| `farIslesOff` | Далекі острови разом із затіненням від них. |
| `farIslesModelsOff` | Моделі далеких островів. |
| `farIslesEdgeOff` | Окремий прохід краю лісу на моделях. |
| `farIslesMirrorOff` | Відбиття далеких островів. |
| `farIslesFlipUnread` | Читання відбиття морем. Саме відбиття малюється. |
| `farIslesShoalsOff` | Мілини далеких островів. |
| `farIslesVapourOff` | Серпанок. |
| `farIslesWoodsOld` | Нинішні відстані лісу. Порівнює зі старими 5,5 і 4,5 км. |
| `farIslesPlane8km` | Далеку межу камери. Порівнює з 8 км. |

Прапорці замірів кар’єри й далеких островів залежать від версії білда. Основна точка входу в [IslandViewCapture.cs](../SailingGame/Assets/_Project/Scripts/World/IslandViewCapture.cs).

## Арена

```powershell
& ".\SailingGame\Builds\Game\SailingGame.exe" -batchmode -nographics -arena -arenaBattles 10 -arenaPairs mirror -arenaDir "D:\Tests\arena-smoke"
& ".\SailingGame\Builds\Game\SailingGame.exe" -arena -arenaView 2 -arenaBattles 1 -arenaOpenSea
```

Для всіх параметрів нижче передавай `-arena`. Типовий запуск арени працює без малювання. З `-arenaView` використовуй графічний запуск. Порядок тестових прогонів описаний у [CLAUDE.md](../CLAUDE.md#код-і-перевірка).

| Прапорець і приклад | Дія |
| --- | --- |
| `-arena` | Запускає серію боїв ботів. |
| `-arenaDir "D:\Tests\arena-smoke"` | Тека прогону. Типово `Logs/arena/default` поруч із Player. Та сама тека дає продовжити збережений прогін. |
| `-arenaWorker 0` | Номер воркера, що пише в підпапку `w<n>`. |
| `-arenaBattles 10` | Кількість завершених боїв для цього воркера. `0` вимикає його окремий ліміт. |
| `-arenaTotal 20` | Спільний ліміт боїв між усіма воркерами. `0` вимикає спільний ліміт. |
| `-arenaStep 2` | Кроків фізики за кадр. Межі `1–10`, типово `1`. |
| `-arenaTimeLimit 900` | Ліміт ігрового часу одного бою в секундах. |
| `-arenaView 2` | Малює бій і ставить масштаб часу. Типово `4`, межі `0.25–20`. |
| `-arenaLevel "Hard"` | Вибирає один наявний рівень ботів за назвою для обох сторін. |
| `-arenaPairs mirror` | Той самий корабель по обидва боки. Список пар можна подати як `Victory-Trinidad,Frigate-Victory`. |
| `-arenaScenario all` | Запускає постановочні сценарії. Приймає `all`, одну назву або список назв через кому. |
| `-arenaProbe 0.08`, `-arenaAmmoProbe 0.12` | Імовірності випадкового рішення бота та випадкового вибору боєприпасу, `0–1`. |
| `-arenaVerify` | Вмикає додаткову звірку обчислень бота й перевірок наближення ядер. |
| `-arenaSlowShore`, `-arenaSlowLay` | Вмикають повільні контрольні шляхи оцінки берега та наведення. |
| `-arenaBotSeed 101`, `-arenaWeatherSeed 102` | Фіксують вибір ботів, кораблів, старту та окремо погоди з вітром. `0` лишає випадковість. |
| `-arenaMapSeed 103` | Фіксує мапи та місця старту за сідом і номером бою. `0` лишає випадковість. |
| `-arenaMapPool 8` | Розмір пулу за заданого сіда мапи. Типово `32`. `0` генерує окрему мапу на бій. |
| `-arenaNoMapCache` | Не використовує дисковий кеш мап пулу. |
| `-arenaMapEvery 4` | У випадковому режимі змінює мапу кожні чотири бої. `0` лишає одну мапу для воркера. |
| `-arenaOpenSea` | Бої у відкритому морі без островів і мілин. |
| `-arenaOpenRadius 220` | Потрібний радіус глибокої води довкола точки старту корабля, у метрах. |
| `-arenaRollSeed 104` | Фіксує випадкові кидки рішень усередині бою. `0` вимикає цей режим. |
| `-arenaPerturb 60` | Із `-arenaRollSeed` інвертує перший кидок рішення корабля №0 від указаної секунди бою. |
| `-arenaFix <A,B>` | Задає перелік експериментальних правок для обох сторін. |
| `-arenaFixMix <A,B>` | Призначає кожну із зазначених правок кожному кораблю незалежно з імовірністю 50%. |
| `-arenaFixSides <A,B>` | Призначає перелік одній стороні, чергуючи сторони за номером бою. |
| `-arenaFixIdle` | Дозволяє прийняті парсером назви без реалізації для тесту механізму експериментів. |
| `-arenaPerf` | Вмикає замір часу підготовки бою на арені. |
| `-arenaKeepScene` | Із `-arenaPerf` повторно використовує поточну сцену для порівняння зі штатним перезавантаженням. |
| `-arenaStateDump` | Пише діагностичні знімки стану та додаткові записи про початок бою. |
| `-arenaFull` | Вмикає повніший шлях підготовки для контрольного порівняння. |
| `-arenaMapCheck` | Використовує детальну мапу в контрольному прогоні. |
| `-arenaSeaCheck` | Вмикає контрольний розрахунок поверхні моря на CPU. |
| `-arenaSeaMips` | Дозволяє обчислювати mip-рівні моря в контрольному прогоні. |
| `-arenaFlush` | Вмикає діагностичний flush після обчислень моря. |
| `-arenaOceanEvery 5` | Перераховує хвилі кожні N кадрів. Межі `1–25`, типово `5`. |
| `-arenaRenderEvery 5` | Інтервал рендерингу в кадрах для контрольного прогону. Типово дорівнює `-arenaOceanEvery`. |
| `-arenaJobWorkers 2` | Задає кількість воркерів Unity Jobs для арени. |

Переліки експериментів читає `ShipAI.ParseFixes`. У поточному `ShipAI.Fix` немає активних імен експериментів. Джерела [ArenaRunner.cs](../SailingGame/Assets/_Project/Scripts/AI/ArenaRunner.cs), [ArenaScenarios.cs](../SailingGame/Assets/_Project/Scripts/AI/ArenaScenarios.cs), [ShipAI.cs](../SailingGame/Assets/_Project/Scripts/AI/ShipAI.cs), [процедура арени](../MECHANICS.md#m206-запуск-зупинка-продовження-звіт).

## Збірка

Ці параметри передаються `Unity.exe`. Знайди локальний шлях до редактора в `CLAUDE.local.md` і використовуй [процедуру build](../.claude/skills/build/SKILL.md).

```powershell
$unity = "C:\Path\To\Unity.exe"
$project = (Resolve-Path ".\SailingGame").Path
& $unity -batchmode -quit -projectPath $project -executeMethod SailingGame.EditorTools.PerfBuild.BuildBatch -logFile "$project\Logs\build.log" -mono -quality medium
& $unity -batchmode -quit -projectPath $project -executeMethod SailingGame.EditorTools.PerfBuild.BuildBatch -logFile "$project\Logs\shader-build.log" -mono -shaderDiagnostics
```

| Прапорець і приклад | Дія |
| --- | --- |
| `-mono` | Збирає Mono Player у теку відповідного режиму із суфіксом `Mono`. |
| `-il2cpp` | Явно вибирає IL2CPP, типовий бекенд. З `-mono` несумісний. |
| `-dev` | Збирає development Player у `Builds/GameDev` або `Builds/GameDevMono`. |
| `-scripts` | Оновлює лише скрипти в наявному Player того самого режиму й бекенда. Дані гри беруться з попереднього білда. |
| `-quality medium` | Обмежує release-білд із даними одним пресетом `low`, `medium`, `above-medium`, `high` або набором `presets`. Прапорець доступний один раз за команду й несумісний із `-scripts` та development-режимами. Без нього release має ручні налаштування. |
| `-usedShaders <список>` | Швидка збірка для перевірки правок кар'єри, не для бою чи релізу: компілює тільки варіанти шейдерів зі списку `Tools/Shaders/used_variants.tsv`. Прохід, якого в списку нема, збирається повністю. Відсутній варіант гра замінить найближчим. |
| `-shaderDiagnostics` | Збирає development Player у `Builds/ShaderDiagnostics`. Експортує матрицю варіантів і вмикає збір завантажень шейдерів під час запусків. |
| `-shaderPresetCheck` | Збирає development Player у `Builds/ShaderPresetCheck` зі строгим збігом варіантів для Medium та відсіканням недоступних рівнів анізотропії моря. |
| `-batchmode`, `-quit` | Пакетний режим редактора та вихід після виконання. |
| `-projectPath <тека>` | Шлях до Unity-проєкту, в цьому репозиторії `SailingGame/`. |
| `-executeMethod SailingGame.EditorTools.PerfBuild.BuildBatch` | Викликає точку входу збірки Player. |
| `-logFile "$project\Logs\build.log"` | Пише лог редактора у вказаний файл. |

Прапорці редактора для суміжних точок входу:

| Прапорець і приклад | Точка входу й дія |
| --- | --- |
| `-shipClass HMSAjax` | `GraphicsTestSceneBuilder.BuildShipBatch`. Вибирає клас корабля для генерації префабів. |
| `-mapSeed 404` | `MapCacheCheck.Run`. Вибирає сід для перевірки кешу мапи. |
| `-profileDir "D:\Tests\profile"` | `ProfileReport.Batch`. Вибирає теку з файлами `.raw` для зведення профайлера. |
| `-crewOut "D:\Tests\crew.bin"` | `CrewCheck.Run`. Задає шлях до бінарних даних перевірки екіпажу. |
| `-crewPictures` | `CrewCheck.Run`. Додає зйомку екіпажу на вітрилах. |
| `-crewShip Ajax` | `CrewPreview`. Вибирає корабель за фрагментом назви для підтримуваних сценаріїв прев’ю. |
| `-crewOnly` | `CrewPreview.Sails`. Обмежує зйомку вибраним кораблем і пропускає фільм. |
| `-crewFps 30` | `CrewPreview`. Задає частоту кадрів зйомки у сценаріях, що її читають. |
| `-releaseCodeOptimization` | Параметр Unity Editor для сесії з release-оптимізаціями C#. Використовується, зокрема, в замірах `CrewCheck`. |

Джерела [PerfBuild.cs](../SailingGame/Assets/_Project/Scripts/Editor/PerfBuild.cs), [GraphicsTestSceneBuilder.Prefabs.cs](../SailingGame/Assets/_Project/Scripts/Editor/GraphicsTestSceneBuilder.Prefabs.cs), [CrewPreview.cs](../SailingGame/Assets/_Project/Scripts/Editor/CrewPreview.cs), [довідка Unity Editor](https://docs.unity3d.com/6000.3/Documentation/Manual/EditorCommandLineArguments.html).
