using SailingGame.Core;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.UIElements;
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
        Label big, small;   // #293: texts of UI Toolkit

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<ActivePause>() != null) return;
            var go = new GameObject("Active Pause");
            DontDestroyOnLoad(go);
            go.AddComponent<ActivePause>();
        }

        void OnEnable()
        {
            SailingGame.AI.BattleManager.Began += OnBattle;
            HudRoot.Late(Tick);
        }

        void OnDisable()
        {
            SailingGame.AI.BattleManager.Began -= OnBattle;
            HudRoot.Unlate(Tick);
            Set(false);
            if (big != null) { big.Show(false); small.Show(false); }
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

        void Tick()
        {
            bool shown = On && !GameMenu.IsOpen && !ShipSelectWindow.IsOpen && !StatsWindow.IsOpen;
            if (!shown) Bottom = 0f;
            if (big == null)
            {
                if (!shown) return;
                var layer = HudRoot.Layer(HudLayer.Center);
                if (layer == null) return;
                big = Ui.Text(layer, 30, true, TextAnchor.MiddleCenter);
                small = Ui.Text(layer, 15, false, TextAnchor.MiddleCenter);
            }
            big.Show(shown); small.Show(shown);
            if (!shown) return;
            // a soft blink so the pause is not mistaken for a hang
            float a = 0.75f + 0.25f * Mathf.Cos(Time.unscaledTime * 3f);
            var r = new Rect((Screen.width - 420f) * 0.5f, Mathf.Max(70f, TeamFlagsHud.Bottom + 6f), 420f, 40f);   // under the sides' flags (#224)
            Shadowed(big, r, "ПАУЗА", new Color(1f, 0.86f, 0.45f, a));
            Shadowed(small, new Rect(r.x, r.y + 38f, r.width, 22f), "Пробіл — продовжити · V — вільна камера", new Color(1f, 1f, 1f, 0.8f));
            Bottom = r.y + 38f + 22f;
        }

        static void Shadowed(Label l, Rect r, string text, Color c)
        {
            l.Place(r);
            l.Set(text, c);
            l.Shadow(2f, new Color(0f, 0f, 0f, c.a * 0.7f));
        }
    }
}
