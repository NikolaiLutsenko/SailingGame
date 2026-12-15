using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// The game menu: a "Меню" button in the top left corner (or Esc) opens it, the game waits while it is open.
    /// New battle (back to the ship choice: your ship and the enemy's), statistics, settings, quit. Created on its own in every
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

        static bool OtherOpen => ShipSelectWindow.IsOpen || StatsWindow.IsOpen || BattleSummaryWindow.IsOpen || ReplayPlayer.ListOpen;

        void Update()
        {
            if (otherWasOpen || OtherOpen) return;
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
            if (ShipSelectWindow.IsOpen || StatsWindow.IsOpen || SettingsWindow.IsOpen || ReplayPlayer.ListOpen || MainMenu.IsOpen) return;   // their own windows over everything
            Styles();
            GUI.depth = -90;
            if (!IsOpen)
            {
                if (GUI.Button(new Rect(ButtonX, 10f, 100f, 36f), "≡  Меню", corner)) Open();
                return;
            }

            float w = 360f, h = 404f;
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var back = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = back;
            GUI.Label(new Rect(box.x, box.y + 14, w, 34), "Меню", title);

            float y = box.y + 66f, bw = w - 60f, bx = box.x + 30f;
            PadNav.Layer(PadNav.GameMenuLayer);   // the pad's focus (#155); the corner button stays the mouse's (Options)
            if (PadNav.Button(new Rect(bx, y, bw, 44), Core.PadInput.UsingPad ? "Продовжити  (○)" : "Продовжити  (Esc)", item)) Close();
            y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Новий бій: вибір кораблів", item))
            {
                Close();
                var select = FindAnyObjectByType<ShipSelectWindow>();
                if (select != null) select.OpenChoice();
            }
            y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Статистика боїв  (F10)", item))
            {
                Close();
                var stats = FindAnyObjectByType<StatsWindow>();
                if (stats != null) stats.Toggle();
            }
            y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Повтори боїв", item))
            {
                Close();
                ReplayPlayer.OpenList();
            }
            y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Налаштування", item)) SettingsWindow.Open();
            y += 52f;
            if (PadNav.Button(new Rect(bx, y, bw, 44), "Вийти з гри", item))
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                Application.Quit();
#endif
            }
            if (QuickStart.TestMode) TestSlots(box);
        }

        GUIStyle slotItem, slotLast, slotNote, slotSmall;

        /// <summary>Test mode (M11.9): the kept battles right of the menu — a click begins one at once, ★ pins it, ✕ drops it.</summary>
        void TestSlots(Rect menu)
        {
            if (slotItem == null)
            {
                slotItem = new GUIStyle(GUI.skin.button) { fontSize = 14, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
                slotItem.padding.left = 10;
                slotLast = new GUIStyle(slotItem) { fontStyle = FontStyle.Bold };
                slotLast.normal.textColor = slotLast.hover.textColor = new Color(1f, 0.82f, 0.38f);
                slotSmall = new GUIStyle(GUI.skin.button) { fontSize = 16 };
                slotNote = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
                slotNote.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
            }
            var slots = QuickStart.Slots;
            const float rowH = 34f, gap = 6f, pad = 16f;
            float w = Mathf.Min(640f, Screen.width - menu.xMax - 24f);
            if (w < 260f) return;
            float listH = Mathf.Min(QuickStart.MaxSlots, Mathf.Max(1, slots.Count)) * (rowH + gap);
            var box = new Rect(menu.xMax + 12f, menu.y, w, Mathf.Max(menu.height, 66f + listH + 50f));
            var back = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = back;
            GUI.Label(new Rect(box.x, box.y + 14, w, 34), "Тестові бої", title);

            var list = new Rect(box.x + pad, box.y + 62f, w - 2f * pad, listH);
            if (slots.Count == 0)
                GUI.Label(list, "Ще нема: бій з вікна «Новий бій» записується сюди сам.", slotNote);
            QuickStart.Slot play = null, drop = null, pin = null;
            for (int i = 0; i < slots.Count; i++)
            {
                var s = slots[i];
                float y = list.y + i * (rowH + gap);
                string text = $"{i + 1}.  {s.label}" + (string.IsNullOrEmpty(s.when) ? "" : $"   ({s.when})");
                if (PadNav.Button(new Rect(list.x, y, list.width - 2f * (rowH + gap), rowH), new GUIContent(text, text), s.id == QuickStart.LastPlayed ? slotLast : slotItem)) play = s;
                if (PadNav.Button(new Rect(list.xMax - 2f * rowH - gap, y, rowH, rowH), new GUIContent(s.pinned ? "★" : "☆", s.pinned ? "Відкріпити" : "Закріпити: не витісняється новими"), slotSmall)) pin = s;
                if (PadNav.Button(new Rect(list.xMax - rowH, y, rowH, rowH), new GUIContent("✕", "Видалити"), slotSmall)) drop = s;
            }
            GUI.Label(new Rect(list.x, box.yMax - 44f, list.width, 40f),
                string.IsNullOrEmpty(GUI.tooltip) ? "Клік — цей бій одразу, мапа з диска. Запуск з командного рядка: -slot N (номер тут) або -slotFile <файл>." : GUI.tooltip, slotNote);
            if (pin != null) QuickStart.Pin(pin, !pin.pinned);
            if (drop != null) QuickStart.Delete(drop);
            if (play != null)
            {
                Close();
                QuickStart.Play(play);
            }
        }
    }
}
