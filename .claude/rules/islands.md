---
paths:
  - "SailingGame/Assets/_Project/Scripts/World/**"
  - "SailingGame/Assets/_Project/Scripts/MapGen/**"
  - "SailingGame/Assets/_Project/Shaders/Island*"
  - "SailingGame/Assets/_Project/Art/Islands/**"
  - "SailingGame/Assets/_Project/Shaders/Resources/Flora*"
  - "Tools/Textures/**"
  - "Tools/MapGenPreview/**"
  - "PLAN_MapGen.md"
  - "PLAN_TerrainAAA.md"
---

# Острови: вигляд (рішення користувача, «НЕ РОБИ ТАК НІКОЛИ»)

1. **Жодних текстур каміння в піску чи на пляжі.** Ні плит (beachrock), ні гальки, ні тріщин шаром терену на сухому піску, на мокрій смузі чи в зоні прибою. Камінь на піску — **лише об'єктами** (меші `IslandFlora`) з коричневою текстурою каменю. Форми різні: пласкі плити, об'ємні брили, кілька каменів, що вросли один в одного.
2. **Текстури з крупним зерном (камінці, гравій) здалеку виглядають погано.** Брати рідко, латками, і з відстанню згладжувати.
