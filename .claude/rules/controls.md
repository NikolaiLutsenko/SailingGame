---
paths:
  - "SailingGame/Assets/_Project/Scripts/Ship/PlayerShipInput.cs"
  - "SailingGame/Assets/_Project/Scripts/Camera/**"
  - "SailingGame/Assets/_Project/Scripts/Core/PadInput.cs"
  - "SailingGame/Assets/_Project/Scripts/UI/**"
  - "SailingGame/Assets/_Project/Scripts/Combat/GunLaying.cs"
  - "SailingGame/Assets/_Project/Scripts/Combat/TargetSelector.cs"
  - "SailingGame/Assets/_Project/Scripts/AI/BattleManager.cs"
  - "SailingGame/Assets/_Project/Scripts/Core/Perf*.cs"
  - "SailingGame/Assets/_Project/Scripts/World/IslandViewCapture.cs"
---

# Керування: довідка в налаштуваннях — разом зі зміною

Рішення користувача (2026-12-14, #155): у налаштуваннях, вкладка «Керування», — **усі** кнопки гри: клавіатура й миша таблицею, геймпад PS схемою з виносками й таблицею. Список — один, у коді: `UI/ControlsGuide.cs` (`Keyboard`, `LeftCallouts` / `RightCallouts`, `Pad`).

1. **Зміна керування** — нова клавіша чи кнопка миші або геймпада, інша дія на ній, прибрана, умова (утримання, модифікатор, лише в якомусь вікні), тестова клавіша — **у тій самій роботі оновлює `ControlsGuide.cs`** і пункт механіки (`MECHANICS.md` → M10.9 для геймпада, пункт системи для клавіатури). Без цього робота не завершена.
2. Тестові й дев-клавіші — у групі «Для тестів» (сіра); чого на геймпаді ще нема — у групі «Поки нема».
3. Перевірка: `SailingGame.exe -captureControls` знімає вкладку (клавіатура й геймпад, верх і низ) у `Builds/Game/Screenshots/controls/` і закривається. Глянути, що новий рядок є і нічого не налізло; роздільність знімка — з `CLAUDE.local.md` машини (`-screen-width`, `-screen-height`, `-screen-fullscreen 0`; реєстр екрана зберегти й повернути, як для інших `-capture*`).
4. Приціл з геймпада без геймпада: `-captureIslands -capturePadAim` — віртуальний геймпад водить точку, R3, ✕ до палуби, L2 + стік; знімки в `Builds/Game/Screenshots/padaim/`. Вібрацію й курок DualSense так не перевірити — лише користувач з джоєм.
