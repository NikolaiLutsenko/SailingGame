using SailingGame.Core;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// How fast the battle runs (#332, MECHANICS.md M11.12): − and = go through ×0.5, ×1, ×2 and ×4, the same at an island
    /// in the career. Told at the top of the screen unless it is ×1. Under the minimap a row of small buttons: the active
    /// pause, on its own whatever the speed, and the four speeds, the one chosen lit. Every battle and voyage begins at ×1. Not in the arena
    /// or a replay: their clocks are their own.
    /// </summary>
    public class BattleSpeed : MonoBehaviour
    {
        static readonly float[] Speeds = { 0.5f, 1f, 2f, 4f };
        static readonly string[] Names = { "0,5×", "1×", "2×", "4×" };
        const int Usual = 1;

        static int current = Usual;
        /// <summary>The lowest point the label takes this frame, px (0 when hidden): what sits at the top centre goes under it.</summary>
        public static float Bottom { get; private set; }

        /// <summary>The bottom of the row of buttons (GUI y), px; 0 when hidden.</summary>
        public static float ButtonsBottom => buttonsAt.height > 0f ? buttonsAt.yMax : 0f;
        static Rect buttonsAt;

        Label label;
        VisualElement row, barA, barB;
        readonly VisualElement[] boxes = new VisualElement[1 + 4];   // the pause, the speeds
        readonly Label[] names = new Label[4];
        readonly float[] hoverAmount = new float[1 + 4];

        /// <summary>The buttons take this click: the guns do not fire (mouse px, y up).</summary>
        public static bool Blocks(Vector2 mouseScreen) => buttonsAt.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y));

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            current = Usual;
            Bottom = 0f;
            if (SailingGame.AI.ArenaRunner.On || FindAnyObjectByType<BattleSpeed>() != null) return;
            var go = new GameObject("Battle Speed");
            DontDestroyOnLoad(go);
            go.AddComponent<BattleSpeed>();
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
            Set(Usual);
            Bottom = 0f;
            buttonsAt = Rect.zero;
            if (label != null) label.Show(false);
            row?.Show(false);
        }

        void OnBattle(SailingGame.AI.BattleManager.BattleMode mode) => Set(Usual);

        static void Set(int which)
        {
            which = Mathf.Clamp(which, 0, Speeds.Length - 1);
            if (which == current) return;
            current = which;
            GameTime.SetSpeed(Speeds[which]);
            SailingGame.AI.BattleRecorder.Instance?.SpeedChanged(Speeds[which]);
            Debug.Log($"[Speed] x{Speeds[which]}: physics step {Time.fixedDeltaTime:F3} s");
        }

        void Update()
        {
            if (MainMenu.IsOpen || CareerScreen.IsOpen || ReplayPlayer.Playing) { Set(Usual); return; }
            var kb = Keyboard.current;
            if (kb == null) return;
            int by = (kb.equalsKey.wasPressedThisFrame ? 1 : 0) - (kb.minusKey.wasPressedThisFrame ? 1 : 0);
            if (by == 0 || GameMenu.IsOpen || SettingsWindow.IsOpen || ShipSelectWindow.IsOpen || StatsWindow.IsOpen || BattleSummaryWindow.IsOpen ||
                CaptainBuilderWindow.IsOpen || SailingGame.AI.BattleManager.Loading || WeatherOverlay.Typing) return;
            Set(current + by);
        }

        void Tick()
        {
            bool shown = current != Usual && !GameMenu.IsOpen && !ShipSelectWindow.IsOpen && !StatsWindow.IsOpen;
            Bottom = 0f;
            Buttons();
            if (label == null)
            {
                if (!shown) return;
                var layer = HudRoot.Layer(HudLayer.Center);
                if (layer == null) return;
                label = Ui.Text(layer, 22, true, TextAnchor.MiddleCenter);
                label.Shadow(2f, new Color(0f, 0f, 0f, 0.7f));
            }
            label.Show(shown);
            if (!shown) return;
            var r = new Rect((Screen.width - 120f) * 0.5f, Mathf.Max(70f, TeamFlagsHud.Bottom + 6f, ActivePause.Bottom + 4f), 120f, 30f);
            label.Place(r);
            label.Set(Names[current], UiTheme.Text);
            Bottom = r.yMax;
        }

        /// <summary>The row under the minimap (in the screen's corner when it is hidden), left of the voyage's "to the map".</summary>
        void Buttons()
        {
            bool shown = !GameMenu.IsOpen && !SettingsWindow.IsOpen && !ShipSelectWindow.IsOpen && !StatsWindow.IsOpen && !BattleSummaryWindow.IsOpen &&
                         !SailingGame.AI.BattleManager.Loading && !BattleSession.Loading;
            if (row == null && shown) Make();
            if (row == null) return;
            row.Show(shown);
            if (!shown) { buttonsAt = Rect.zero; return; }

            float u = Mathf.Max(1f, Screen.height / 1080f), h = Mathf.Round(26f * u), w = Mathf.Round(33f * u), gap = Mathf.Round(3f * u);
            var map = BattleMinimap.ScreenRect;
            float right = (map.width > 0f ? map.xMax + 3f : Screen.width - 12f) - (CareerVoyage.Active ? h + 2f * gap : 0f);
            float width = boxes.Length * w + (boxes.Length - 1) * gap;
            buttonsAt = new Rect(right - width, map.width > 0f ? map.yMax + 8f : 12f, width, h);
            row.Place(buttonsAt);

            var mouse = Mouse.current;
            Vector2 at = mouse != null && !PadInput.UsingPad && UnityEngine.Cursor.lockState != CursorLockMode.Locked ? mouse.position.ReadValue() : new Vector2(-1f, -1f);
            at.y = Screen.height - at.y;
            bool click = mouse != null && mouse.leftButton.wasPressedThisFrame;
            for (int i = 0; i < boxes.Length; i++)
            {
                var r = new Rect(i * (w + gap), 0f, w, h);
                bool over = new Rect(buttonsAt.x + r.x, buttonsAt.y, w, h).Contains(at);
                if (over && click)
                {
                    if (i == 0) ActivePause.Set(!ActivePause.On);
                    else Set(i - 1);
                }
                bool on = i == 0 ? ActivePause.On : i - 1 == current;
                hoverAmount[i] = Mathf.MoveTowards(hoverAmount[i], over ? 1f : 0f,
                    Time.unscaledDeltaTime / UiTheme.TransitionSeconds);
                float hover = hoverAmount[i];
                Color ink = UiTheme.Text;
                boxes[i].Place(r);
                boxes[i].Fill(UiTheme.GlassButtonFill(hover));
                boxes[i].Frame(UiTheme.BorderWidth, on ? UiTheme.SelectionEdge : UiTheme.GlassButtonEdge(hover));
                if (i == 0)
                {
                    float bw = Mathf.Round(4f * u), bh = Mathf.Round(12f * u), y = Mathf.Round((h - bh) * 0.5f), mid = Mathf.Round(w * 0.5f);
                    barA.Place(mid - bw - Mathf.Round(1.5f * u), y, bw, bh);
                    barB.Place(mid + Mathf.Round(1.5f * u), y, bw, bh);
                    barA.Fill(ink);
                    barB.Fill(ink);
                    continue;
                }
                var name = names[i - 1];
                name.Size(Mathf.RoundToInt(13f * u));
                name.Place(0f, 0f, w, h);
                name.Set(Names[i - 1], ink);
            }
        }

        void Make()
        {
            var layer = HudRoot.Layer(HudLayer.Minimap);
            if (layer == null) return;
            row = Ui.Box(layer, null, "Battle speed");
            row.SendToBack();   // the voyage's tip opens over it
            for (int i = 0; i < boxes.Length; i++)
            {
                boxes[i] = Ui.Box(row);
                if (i == 0) { barA = Ui.Box(boxes[i]); barB = Ui.Box(boxes[i]); continue; }
                var l = names[i - 1] = Ui.Text(boxes[i], 13, true, TextAnchor.MiddleCenter);
                l.style.paddingLeft = 0f; l.style.paddingRight = 0f;
            }
        }
    }
}
