using SailingGame.UI.Toolkit;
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
        float cornerHover;
        static readonly GUIContent MenuIcon = new GUIContent("≡", "Меню");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (UiKitGallery.IsActive || FindAnyObjectByType<GameMenu>() != null) return;
            var go = new GameObject("Game Menu");
            DontDestroyOnLoad(go);
            go.AddComponent<GameMenu>();
        }

        /// <summary>The menu takes this mouse click (open, or over its corner button): guns must not fire on it.</summary>
        public static bool Blocks(Vector2 mouseScreen) =>
            IsOpen || CornerButton.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y));

        static Rect CornerButton => new Rect(12f, 10f, 36f, 36f);

        static bool OtherOpen => ShipSelectWindow.IsOpen || StatsWindow.IsOpen || BattleSummaryWindow.IsOpen || ReplayPlayer.ListOpen ||
                                 SnapshotEditor.Busy;
        static bool MenuVisible => !ShipSelectWindow.IsOpen && !StatsWindow.IsOpen && !SettingsWindow.IsOpen &&
                                   !ReplayPlayer.ListOpen && !MainMenu.IsOpen && !WeatherOverlay.IsOpen;
        static bool ShowsGlass() => IsOpen && MenuVisible;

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

        void OnEnable() => UiKitGlassBackdrop.Register(ShowsGlass);

        void OnDisable()
        {
            if (IsOpen) Close();
            UiKitGlassBackdrop.Unregister(ShowsGlass);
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
            if (item != null) return;
            corner = UiKitGui.Button(surface: UiButtonSurface.Glass);
            corner.fontSize = UiTheme.FontSize(UiTextRole.Title);
            corner.fontStyle = FontStyle.Bold;
            corner.padding = new RectOffset();
            item = UiKitGui.Button();
            title = UiKitGui.Label(UiTextRole.Title, TextAnchor.MiddleCenter);
        }

        void OnGUI()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.GameMenu");   // #250: IMGUI is drawn inside the render pipeline
            if (!MenuVisible) return;
            Styles();
            GUI.depth = -90;
            if (!IsOpen)
            {
                if (UiKitGui.GlassButton(CornerButton, MenuIcon, corner, ref cornerHover)) Open();
                return;
            }
            cornerHover = 0f;

            bool voyage = CareerVoyage.Active;   // the career at an island: no battles, statistics and replays from there (M22.9)
            float w = 360f, h = voyage ? 300f : 456f;
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            UiKitGui.GlassPanel(box);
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
