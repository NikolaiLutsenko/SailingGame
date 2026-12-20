using SailingGame.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// Active pause (MECHANICS.md M11.6): Space stops the battle and starts it again. While it stands, the camera works
    /// (orbit, aim view, the free flight on V), the HUD and the minimap show, and the player may give orders that are
    /// only settings — sails, helm, shot, crew jobs; they take effect when the game goes on. Broadsides can't be fired
    /// in the pause. A new battle ends the pause. Created on its own in every scene, like the menu.
    /// </summary>
    public class ActivePause : MonoBehaviour
    {
        /// <summary>The active pause stands.</summary>
        public static bool On => GameTime.IsHeld(Key);
        /// <summary>The lowest point the pause label takes this frame, px (0 when hidden): what sits at the top centre goes under it.</summary>
        public static float Bottom { get => On ? bottom : 0f; private set => bottom = value; }
        static float bottom;

        static readonly object Key = new object();
        GUIStyle big, small;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<ActivePause>() != null) return;
            var go = new GameObject("Active Pause");
            DontDestroyOnLoad(go);
            go.AddComponent<ActivePause>();
        }

        void OnEnable() => SailingGame.AI.BattleManager.Began += OnBattle;

        void OnDisable()
        {
            SailingGame.AI.BattleManager.Began -= OnBattle;
            Set(false);
        }

        void OnBattle(SailingGame.AI.BattleManager.BattleMode mode) => Set(false);

        public static void Set(bool on)
        {
            if (on == On) return;
            if (on) GameTime.Hold(Key);
            else GameTime.Release(Key);
            Debug.Log(on ? "[Pause] active pause on" : "[Pause] active pause off");
        }

        void Update()
        {
            var kb = Keyboard.current;
            bool pressed = (kb != null && kb.spaceKey.wasPressedThisFrame) || SailingGame.Core.PadInput.Take(SailingGame.Core.PadInput.Touchpad);   // the pad's touchpad (#155)
            if (!pressed) return;
            // Windows that stop the game themselves, or a text field taking the key
            if (GameMenu.IsOpen || ShipSelectWindow.IsOpen || StatsWindow.IsOpen || BattleSummaryWindow.IsOpen || WeatherOverlay.Typing) return;
            Set(!On);
        }

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => On, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var hud = SailingGame.UI.HudBatch.Scope();
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.ActivePause");   // #250: IMGUI is drawn inside the render pipeline
            if (!On || GameMenu.IsOpen || ShipSelectWindow.IsOpen || StatsWindow.IsOpen) { Bottom = 0f; return; }
            big ??= new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            small ??= new GUIStyle(GUI.skin.label) { fontSize = 15, alignment = TextAnchor.MiddleCenter };
            // a soft blink so the pause is not mistaken for a hang
            float a = 0.75f + 0.25f * Mathf.Cos(Time.unscaledTime * 3f);
            var r = new Rect((Screen.width - 420f) * 0.5f, Mathf.Max(70f, TeamFlagsHud.Bottom + 6f), 420f, 40f);   // under the sides' flags (#224)
            Shadowed(r, "ПАУЗА", big, new Color(1f, 0.86f, 0.45f, a));
            Shadowed(new Rect(r.x, r.y + 38f, r.width, 22f), "Пробіл — продовжити · V — вільна камера", small, new Color(1f, 1f, 1f, 0.8f));
            Bottom = r.y + 38f + 22f;
        }

        static void Shadowed(Rect r, string text, GUIStyle style, Color c)
        {
            style.normal.textColor = new Color(0f, 0f, 0f, c.a * 0.7f);
            SailingGame.UI.HudBatch.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, style);
            style.normal.textColor = c;
            SailingGame.UI.HudBatch.Label(r, text, style);
        }
    }
}
