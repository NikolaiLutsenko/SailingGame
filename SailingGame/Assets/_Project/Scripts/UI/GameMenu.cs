using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The game menu: a "Меню" button in the top left corner (or Esc) opens it, the game waits while it is open.
    /// New battle (back to the ship choice: your ship and the enemy's), statistics, settings, the main menu, quit. Created on its own in every
    /// scene, like the statistics window. MECHANICS.md → M11.4.
    /// </summary>
    public class GameMenu : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }

        bool otherWasOpen;   // another window was open last frame: its own Esc closed it, not ours to open the menu
        GUIStyle corner, item, title;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.96f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<GameMenu>() != null) return;
            var go = new GameObject("Game Menu");
            DontDestroyOnLoad(go);
            go.AddComponent<GameMenu>();
        }

        /// <summary>The menu takes this mouse click (open, or over its corner button): guns must not fire on it.</summary>
        public static bool Blocks(Vector2 mouseScreen) =>
            IsOpen || new Rect(ButtonX, Screen.height - 46f, 100f, 36f).Contains(mouseScreen);   // (GUI y down, mouse y up)

        /// <summary>The corner button's left edge: left of the battle minimap when it shows (M10.5).</summary>
        static float ButtonX => 12f;   // the top left corner (2026-12-11, the user; was the top right, left of the minimap)

        static bool OtherOpen => ShipSelectWindow.IsOpen || StatsWindow.IsOpen || BattleSummaryWindow.IsOpen || ReplayPlayer.ListOpen ||
                                 SnapshotEditor.Busy;

        void Update()
        {
            if (otherWasOpen || OtherOpen) return;
            if (WeatherOverlay.IsOpen)
            {
                if (IsOpen) Close();
                if (Core.PadInput.Cancel()) WeatherOverlay.Close();
                return;
            }
            // Esc; the pad (#155): Options opens and closes it, ○ closes it (in a battle ○ picks the enemy)
            if (IsOpen)
            {
                if (!Core.PadInput.Cancel()) return;
                if (SettingsWindow.IsOpen) SettingsWindow.Close();
                else Close();
            }
            else if (Core.PadInput.Menu()) Open();
        }

        void LateUpdate() => otherWasOpen = OtherOpen;

        void OnDisable()
        {
            if (IsOpen) Close();
        }

        void Open()
        {
            IsOpen = true;
            if (CareerVoyage.Active) SailingGame.Career.CareerSaves.Save();
            SailingGame.Core.GameTime.Hold(this);
        }

        void Close()
        {
            IsOpen = false;
            SailingGame.Core.GameTime.Release(this);
        }

        void Styles()
        {
            if (corner != null) return;
            corner = new GUIStyle(GUI.skin.button) { fontSize = 16, fontStyle = FontStyle.Bold };
            item = new GUIStyle(GUI.skin.button) { fontSize = 18, alignment = TextAnchor.MiddleCenter };
            title = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            title.normal.textColor = new Color(0.95f, 0.9f, 0.78f);
        }

        void OnGUI()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.GameMenu");   // #250: IMGUI is drawn inside the render pipeline
            if (ShipSelectWindow.IsOpen || StatsWindow.IsOpen || SettingsWindow.IsOpen || ReplayPlayer.ListOpen ||
                MainMenu.IsOpen || WeatherOverlay.IsOpen) return;
            Styles();
            GUI.depth = -90;
            if (!IsOpen)
            {
                if (GUI.Button(new Rect(ButtonX, 10f, 100f, 36f), "≡  Меню", corner)) Open();
                return;
            }

            bool voyage = CareerVoyage.Active;   // the career at an island: no battles, statistics and replays from there (M22.9)
            float w = 360f, h = voyage ? 300f : 456f;
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var back = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = back;
            GUI.Label(new Rect(box.x, box.y + 14, w, 34), "Меню", title);

            float y = box.y + 66f, bw = w - 60f, bx = box.x + 30f;
            PadNav.Layer(PadNav.GameMenuLayer);   // the pad's focus (#155); the corner button stays the mouse's (Options)
            if (PadNav.Button(new Rect(bx, y, bw, 44), Core.PadInput.UsingPad ? "Продовжити  (○)" : "Продовжити  (Esc)", item)) Close();
            y += 52f;
            if (!voyage && PadNav.Button(new Rect(bx, y, bw, 44), "Новий бій: вибір кораблів", item))
            {
                Close();
                var select = FindAnyObjectByType<ShipSelectWindow>();
                if (select != null) select.OpenChoice();
            }
            if (!voyage) y += 52f;
            if (!voyage && PadNav.Button(new Rect(bx, y, bw, 44), "Статистика боїв  (F10)", item))
            {
                Close();
                var stats = FindAnyObjectByType<StatsWindow>();
                if (stats != null) stats.Toggle();
            }
            if (!voyage) y += 52f;
            if (!voyage && PadNav.Button(new Rect(bx, y, bw, 44), "Повтори боїв", item))
            {
                Close();
                ReplayPlayer.OpenList();
            }
            if (!voyage) y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Налаштування", item)) SettingsWindow.Open();
            y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Вийти в головне меню", item))
            {
                Close();
                if (voyage) CareerVoyage.ToMainMenu();
                else BattleSession.ToMenu(UnityEngine.SceneManagement.SceneManager.GetActiveScene().buildIndex);
                return;
            }
            y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Вийти з гри", item))
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                Application.Quit();
#endif
            }
        }
    }
}
