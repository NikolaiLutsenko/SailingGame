# Ship Projects — вихідні матеріали кораблів

Тут лежить усе, з чого ми **будуємо** моделі кораблів: креслення, зняті з них дані, .blend-файли.
Готова модель для гри лежить в Unity: `SailingGame/Assets/_Project/Art/Ships/<ShipName>/`.

## Структура

```
ShipProjects/
  README.md                 — цей файл
  <Ship_Name>/              — один корабель = одна папка (напр. HMS_Victory)
    Plans/                  — оригінальні креслення (TIF/PDF/DOC)            [не в git]
      Previews/             — зменшені PNG для перегляду                     [не в git]
    Data/                   — дані, зняті з креслень: перерізи, розміри (JSON) [в git]
    Blender/                — <Ship_Name>.blend — робочий файл моделі        [в git, LFS]
    Renders/                — контрольні рендери для порівняння з кресленнями [не в git]
    NOTES.md                — масштаб, джерела, рішення по цьому кораблю      [в git]
```

Спільні Blender-скрипти генерації (однакові для всіх кораблів) — у `Tools/Blender/ShipBuilder/`.
Скрипт бере дані з `ShipProjects/<Ship_Name>/Data/` і будує модель.

## Як додати новий корабель

1. Створити `ShipProjects/<Ship_Name>/` з підпапками як вище, покласти креслення в `Plans/`.
2. Зняти з креслень перерізи та розміри в `Data/`.
3. Згенерувати модель скриптами з `Tools/Blender/ShipBuilder/`, доробити в `Blender/<Ship_Name>.blend`.
4. Експортувати в `SailingGame/Assets/_Project/Art/Ships/<ShipName>/` (ім'я без підкреслення, як `AleksandrFrigate`): `<ShipName>.gltf` + `.bin`, `<ShipName>_LOD.gltf`, `<ShipName>.rig.json` (генератор пише `.gltf`, навіть якщо в команді вказано `.glb`).

**Форми — з креслень самого корабля, а не з формул генератора** (`MECHANICS.md` → M13.10, зразок — `HMS_Ajax`). Виміри (лінії борту, палуб, поясів і портів кривими по точках, ватерлінія ніс/корма, погибь, щогли, бушприт, кермо, ніс) записати в `Data/shape_measured.json` — кожне число з аркушем, видом і впевненістю. У `Data/make_params.py` прочитати цей файл і заповнити `P["shape"]` (`absolute_lines: true`, `waterline`, `camber`, `well_floor`, `bands`, `open_rails`, списки `_measured` / `_formula`) та ключі щогл (`doubling`, `cap`, `top_platform`, `crosstrees`, `shrouds`, `channel`, `yard_z`, `lateen`), бушприта (`heel`, `flying`, `sprit_yard`), керма (`profile`, `pivot_z`), носа (`rails_curves`, `cathead.tip`); `null` — стара пропорція. Після збірки дивитися рядки `[shape]` (що ще з формули — дописати в `NOTES.md`), `[trim]` (найглибша точка = `draft` у `GraphicsTestSceneBuilder`) і `[guns] … 0 issues`, а бічний ортографічний вид накласти на креслення (`HMS_Ajax/Data/overlay_shape.py`).

Усі кроки з перевірками (рангоут, деталі, текстури, штурвал, LOD, ліхтарі, вимпели, реєстрація в Unity, документи) — **чекліст «Новий корабель: чекліст» у [`.claude/rules/ships.md`](../.claude/rules/ships.md)**.

## Вимоги до готової моделі

Див. `GAME_PLAN.md`, розділ 4: окремі об'єкти `Hull`, `Mast_*`, `Yard_*`, `Sail_*`, `Cannon_*`, `Rudder` з правильними pivot-ами.

**Бюджет трикутників:** орієнтир — поточний фрегат Aleksandr (~587k).
Великі кораблі (лінійні) — до ×2–×3 від нього, менші — відповідно менше.

## Кораблі

| Папка | Корабель | Клас | Джерело креслень | Статус |
|---|---|---|---|---|
| `HMS_Victory` | HMS Victory (1765) | Лінійний корабель 1-го рангу, 104 гармати | Mantua Model, набір Art. 738, 1:78 (1992) + переріз Corel DM 24 | v21: форми з креслень (shape_measured.json, issue #105), фарбування 1805 (графіт + лососева охра), ~482k трикутників |
| `HMS_Victory_V2` | HMS Victory (1765), інша модель | Лінійний корабель 1-го рангу, 106 гармат | Готова модель від друга користувача, без креслень (`import_victory_v2.py`) | ~247k трикутників, характеристики Victory |
| `Santisima_Trinidad` | Santísima Trinidad (1769, перебудова 1795–1805) | Лінійний корабель, 4 гарматні палуби, 114 гармат у моделі | Instituto de Historia y Cultura Naval (1983), теоретичне креслення 1:75 + рангоут, палуби, корма | v1 модель готова (~639k трикутників) |
| `Santisima_Trinidad_2` | Santísima Trinidad (1769), інша модель | Лінійний корабель, 4 гарматні палуби, 138 гармат | Готова модель з відкритого доступу, без креслень (`import_santisima_2.py`) | ~278k трикутників, характеристики Trinidad |
| `HMS_Implacable` | HMS Implacable (1805) | Двопалубний лінійний корабель, 90 гармат у моделі | Готова модель з публічного джерела, без креслень (`import_implacable.py`) | ~206k трикутників, гармати старої Victory |
| `HMS_Agamemnon` | HMS Agamemnon (1781) | Двопалубний лінійний корабель, 64 гармати | Готова модель з публічного джерела, без креслень (`import_agamemnon.py`) | ~205k трикутників, гармати старої Victory |
| `Admiraal_de_Ruyter` | Admiraal de Ruyter (1808) | Двопалубний лінійний корабель, 78 гармат | Готова модель з публічного джерела, без креслень (`import_ruyter.py`) | ~203k трикутників, гармати старої Victory |
| `Bucentaure` | Bucentaure (1803) | Двопалубний лінійний корабель, 88 гармат | Готова модель з публічного джерела, без креслень (`import_bucentaure.py`) | ~201k трикутників, гармати старої Victory |
| `Bon_Homme_Richard` | Bon Homme Richard (1779) | Фрегат, 42 гармати | Набір моделі «Fregata americana del 1779» (аркуші 1–4) | форми з креслень (`shape_measured.json`, issue #105), схема B чорне + червоний фриз, ~344k трикутників, у грі |
| `HMS_Ajax` | HMS Ajax (1765) | Фрегат, 38 гармат (26×12 фн + 12×4 фн) | Euromodel «Fregata inglese AIAX», 1:72, аркуші 1–6 | v4: форми з креслень (~387k трикутників), у грі |
