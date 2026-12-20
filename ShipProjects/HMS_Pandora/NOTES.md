# HMS Pandora — нотатки

Ігрова назва `HMSPandora`, титул «HMS Pandora (1779)», нація — Англія. Задача [#282](https://github.com/NikolaiLutsenko/SailingGame/issues/282). П'ята з десяти готових моделей.

## Джерело

Готова модель `Blender/HMS_Pandora_source.glb` (архів `hms-pandora-warship.zip`). Джерело — Sketchfab: [HMS Pandora Warship](https://sketchfab.com/3d-models/hms-pandora-warship-e37410e9d0d4410387472e68eacea86b), автор Mixmamo.studio, першоавтор — Olympic HW, ліцензія CC-BY-4.0: автора треба вказувати (`license.txt` поруч із моделлю, `GAME_PLAN.md`, розділ 10).

Історична Pandora мала 24 гармати (22×9 фн і 2×6 фн) і 160 людей — [Вікіпедія](https://en.wikipedia.org/wiki/HMS_Pandora_(1779)). У моделі гармат 30.

Креслень нема: форми, рангоут і фарбування — самої моделі.

## Як зібрати

```text
blender -b --factory-startup -P Tools/Blender/ShipBuilder/import_pandora.py -- <source.glb> <наша HMSVictory.gltf> <тека виводу>
```

Тека виводу — `SailingGame/Assets/_Project/Art/Ships/HMSPandora/`. Спільний код конвертерів — `ship_import.py`, числа корабля — в `import_pandora.py`.

## Рішення

- **Характеристики — попередні**, користувач їх ще не погодив: 160 людей, 1 100 HP, корпус 1.05, рангоут 1.05, осадка 4.1 м, ~600 т (стільки вміщує підводна частина моделі).
- **Гармати — меші старої Victory:** 30 (11 на гарматній палубі й 4 на квартердеку на борт); повних, із розрахунками — 16. Решта — лише стволи.
- **Ванти** — справжні мотузки замість картинок із прозорістю.
- **Гармати** стоять на місцях моделі; у шкафуті, де палуба відкрита, — повні.

## Проблеми, з якими стикнулись

- **Не перенесено** 20 мотузок, що тримали старі вітрила.
