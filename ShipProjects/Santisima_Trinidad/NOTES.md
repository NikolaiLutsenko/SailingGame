# Santísima Trinidad — нотатки

**Джерела.** `Plans/`: Instituto de Historia y Cultura Naval, 1983. stcuader.tiff — Plano 1, теоретичне креслення (бічний вид, корпус, план напівширин), E 1:75, 400 dpi. st2–st9 — палуби, корма, рангоут тощо. Фото моделі: `Reference/`.

**Масштаб.** Лінійка в бургоських футах підтверджує 1:75: 4.7625 мм креслення = 1 px скану. Скан повернутий на 1.66°.

**Як знято (відтворити):**
1. `python Tools/Blender/ShipBuilder/trace_body_plan.py ShipProjects/Santisima_Trinidad/Data/trace_config.json` → `Data/sections_raw.json` (контроль: `Renders/extract_debug/body_plan.png`).
2. `Plans/Previews/sheer_keel.png` — бічний вид: crop (3900,1300,18727,6100), поворот −1.66°, масштаб до 0.04118 м/px, дзеркально (ніс ліворуч). Низ кіля — рядок 486.
3. `python Tools/Blender/ShipBuilder/sections_to_outlines.py ShipProjects/Santisima_Trinidad/Data/prepare_config.json` → `Data/outlines_raw.json`. Шпангоути — на лініях бічного виду; мідель на 11766 px оригіналу. Кривою «2-1» в носі намальовано два шпангоути: F02 = F01.
4. Blender: `blender -b --factory-startup -P Tools/Blender/ShipBuilder/build_ship.py -- <abs>/Data/build_params.json <abs>/Blender/Santisima_Trinidad.blend <abs>/SailingGame/Assets/_Project/Art/Ships/SantisimaTrinidad/SantisimaTrinidad.glb <abs>/Renders/vN`

**У грі:** меню SailingGame → Create Game Scene (усі кораблі, вибір на старті).

**Рішення:**
- Ширина за кресленням 15.0 м по шпангоутах, джерела дають 16.25 м. Лишили креслення.
- Ватерлінія 7.8 м від кіля (calado medio 28'6").
- Шкафут від 539 до 938 px, напівширина 2.9 м, дно на 2.2 м нижче верхньої палуби: на цій висоті гармати Upper стоять у портах.
- Палубне обладнання знято з Plano 3, корму зроблено за Plano 2 і фото моделей. Рангоут і ніс поки за зразком Victory. A02 — середнє A01 і A03 (трасування зійшло на рамку).
- Фарбування за фото: червоні смуги на рядах портів (`HullRed`), чорні пояси.

Детальніше: `MECHANICS.md` → M13.
