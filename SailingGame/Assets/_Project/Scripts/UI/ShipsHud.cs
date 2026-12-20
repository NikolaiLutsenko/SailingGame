using SailingGame.AI;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// #250 (MECHANICS.md M15.9). The status panels and the bots' lines of all ships from one OnGUI: the engine sets the
    /// GUI up anew for every behaviour that has one, and a ship had two, though most of a fleet shows neither.
    /// Made with the battle's first ship (ShipDamage.Awake).
    /// </summary>
    public class ShipsHud : MonoBehaviour
    {
        static ShipsHud instance;

        public static void Ensure()
        {
            if (instance != null || Looks.Off) return;
            instance = new GameObject("Ships HUD").AddComponent<ShipsHud>();
            instance.useGUILayout = false;
        }

        void OnGUI()
        {
            using var hud = SailingGame.UI.HudBatch.Scope();
            if (Event.current.type != EventType.Repaint) return;
            var cam = Camera.main;
            using (PerfTimer.Measure("GUI.ShipDamage"))
                for (int i = 0; i < ShipDamage.All.Count; i++)
                {
                    var ship = ShipDamage.All[i];
                    if (ship != null && ship.isActiveAndEnabled) ship.DrawHud(cam);
                }
            // after the panels: a line goes under its ship's
            using (PerfTimer.Measure("GUI.ShipAI"))
                for (int i = 0; i < ShipAI.All.Count; i++)
                {
                    var bot = ShipAI.All[i];
                    if (bot != null && bot.isActiveAndEnabled) bot.DrawHud(cam);
                }
        }
    }
}
