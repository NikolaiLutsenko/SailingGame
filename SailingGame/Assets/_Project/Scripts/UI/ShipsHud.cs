using SailingGame.AI;
using SailingGame.Core;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// #250, #293 (MECHANICS.md M15.9). The status panels and the bots' lines of all ships, updated from one place every
    /// frame after the camera (HudRoot.Late): most of a fleet shows neither, and a ship's elements are made only once she
    /// shows them. Made with the battle's first ship (ShipDamage.Awake).
    /// </summary>
    public class ShipsHud : MonoBehaviour
    {
        static ShipsHud instance;

        public static void Ensure()
        {
            if (instance != null || Looks.Off) return;
            instance = new GameObject("Ships HUD").AddComponent<ShipsHud>();
        }

        void OnEnable() => HudRoot.Late(Tick);
        void OnDisable() => HudRoot.Unlate(Tick);

        void Tick()
        {
            var cam = Camera.main;
            using (PerfTimer.Measure("HUD.ShipDamage"))
                for (int i = 0; i < ShipDamage.All.Count; i++)
                {
                    var ship = ShipDamage.All[i];
                    if (ship != null && ship.isActiveAndEnabled) ship.UpdateHud(cam);
                }
            // after the panels: a line goes under its ship's
            using (PerfTimer.Measure("HUD.ShipAI"))
                for (int i = 0; i < ShipAI.All.Count; i++)
                {
                    var bot = ShipAI.All[i];
                    if (bot != null && bot.isActiveAndEnabled) bot.UpdateHud(cam);
                }
        }
    }
}
