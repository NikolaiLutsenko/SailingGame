using SailingGame.Core;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The settings (GameSettings), opened from the ship choice window or the game menu, over it: whichever opened it
    /// keeps the game paused, stays hidden meanwhile and passes Esc here. Every change is seen at once.
    /// Made by itself. MECHANICS.md → M11.7.
    /// </summary>
    public class SettingsWindow : MonoBehaviour
    {
        public static bool IsOpen => instance != null && instance.open;

        static SettingsWindow instance;
        static readonly string[] OnOff = { "Вимк", "Увімк" };
        static readonly string[] AntiAliasingNames = { "Вимк", "SMAA", "2×", "4×" };
        static readonly string[] TextureNames = { "1K", "2K", "4K" };
        static readonly string[] AnisoNames = { "Вимк", "2×", "4×", "8×", "16×" };
        static readonly string[] RippleNames = { "Увімк", "Вимк" };
        static readonly string[] IslandNames = { "Низька", "Середня", "Висока" };
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);

        bool open;
        GUIStyle title, label, value, button, chosen, done, toggle, hint;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Make()
        {
            if (instance != null) return;
            var go = new GameObject("Settings Window");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<SettingsWindow>();
        }

        public static void Open()
        {
            Make();
            instance.open = true;
        }

        public static void Close()
        {
            if (!IsOpen) return;
            instance.open = false;
            GameSettings.Save();
        }

        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            title.normal.textColor = new Color(0.95f, 0.9f, 0.78f);
            label = new GUIStyle(GUI.skin.label) { fontSize = 17, alignment = TextAnchor.MiddleLeft };
            label.normal.textColor = new Color(0.88f, 0.88f, 0.88f);
            value = new GUIStyle(label) { alignment = TextAnchor.MiddleRight };
            button = new GUIStyle(GUI.skin.button) { fontSize = 16 };
            chosen = new GUIStyle(button) { fontStyle = FontStyle.Bold };
            chosen.normal.textColor = chosen.hover.textColor = Gold;
            done = new GUIStyle(GUI.skin.button) { fontSize = 18 };
            toggle = new GUIStyle(GUI.skin.toggle) { fontSize = 17 };
            toggle.normal.textColor = toggle.onNormal.textColor = toggle.hover.textColor = toggle.onHover.textColor = new Color(0.88f, 0.88f, 0.88f);
            hint = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            hint.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
        }

        void OnGUI()
        {
            if (!open || StatsWindow.IsOpen) return;
            Styles();
            GUI.depth = -200;

            const float w = 560f, h = 790f, pad = 30f, rowH = 36f, step = 50f;
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var color = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = color;
            GUI.Label(new Rect(box.x, box.y + 14f, w, 34f), "Налаштування", title);

            var row = new Rect(box.x + pad, box.y + 64f, w - 2f * pad, rowH);
            var right = Right(row, "Гучність");
            float volume = GUI.HorizontalSlider(new Rect(right.x, right.y + 12f, right.width - 64f, 16f), GameSettings.Volume, 0f, 1f);
            if (volume != GameSettings.Volume) GameSettings.Volume = volume;
            GUI.Label(new Rect(right.xMax - 60f, right.y, 60f, rowH), $"{GameSettings.Volume * 100f:F0}%", value);

            row.y += step;
            int at = GameSettings.VSync ? 1 : 0;
            int pick = Choice(row, "Вертикальна синхронізація", OnOff, at);
            if (pick != at) GameSettings.VSync = pick == 1;

            row.y += step;
            at = System.Array.IndexOf(GameSettings.AntiAliasingLevels, GameSettings.AntiAliasing);
            pick = Choice(row, "Згладжування", AntiAliasingNames, at);
            if (pick != at) GameSettings.AntiAliasing = GameSettings.AntiAliasingLevels[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.TextureSizes, GameSettings.TextureSize);
            pick = Choice(row, "Розмір текстур", TextureNames, at);
            if (pick != at) GameSettings.TextureSize = GameSettings.TextureSizes[pick];

            // #118: the sea and the rest each with their own anisotropic filtering; the sea's ripples by distance
            row.y += step;
            at = System.Array.IndexOf(GameSettings.AnisoLevels, GameSettings.SeaAniso);
            pick = Choice(row, "Анізотропія: море", AnisoNames, at);
            if (pick != at) GameSettings.SeaAniso = GameSettings.AnisoLevels[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.AnisoLevels, GameSettings.RestAniso);
            pick = Choice(row, "Анізотропія: решта", AnisoNames, at);
            if (pick != at) GameSettings.RestAniso = GameSettings.AnisoLevels[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.RippleReaches, GameSettings.RippleReach);
            pick = Choice(row, "Брижа на воді", RippleNames, at);
            if (pick != at) GameSettings.RippleReach = GameSettings.RippleReaches[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.IslandCoarseness, GameSettings.IslandDetail);
            pick = Choice(row, "Деталізація островів", IslandNames, at);
            if (pick != at) GameSettings.IslandDetail = GameSettings.IslandCoarseness[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.IslandCoarseness, GameSettings.IslandDetail);
            pick = Choice(row, "Деталізація островів", IslandNames, at);
            if (pick != at) GameSettings.IslandDetail = GameSettings.IslandCoarseness[pick];

            row.y += step;
            at = GameSettings.PrepareNextMap ? 1 : 0;
            pick = Choice(row, "Готувати мапу наперед", OnOff, at);
            if (pick != at) GameSettings.PrepareNextMap = pick == 1;
            GUI.Label(new Rect(row.x, row.y + rowH, row.width, 40f),
                "Мапа наступного бою генерується у фоні, поки йде бій. Вимк — менше навантаження в бою, але вікно «Новий бій» чекатиме мапу ~15 с.", hint);

            // the test quick start (M11.9): this game folder's own, not the registry's
            row.y += step + 30f;
            bool quick = GUI.Toggle(new Rect(row.x, row.y, row.width, rowH), QuickStart.Enabled, "  Швидкий старт (тест)", toggle);
            if (quick != QuickStart.Enabled) QuickStart.Enabled = quick;
            GUI.Label(new Rect(row.x, row.y + rowH - 4f, row.width, 40f),
                "Запуск одразу в останній зіграний тестовий бій: ті самі кораблі, мапа, погода, час доби. Лише для цієї теки гри.", hint);

            row.y += step + 30f;
            bool record = GUI.Toggle(new Rect(row.x, row.y, row.width, rowH), QuickStart.Recording, $"  Записувати останні бої (до {QuickStart.MaxSlots}, тест)", toggle);
            if (record != QuickStart.Recording) QuickStart.Recording = record;
            GUI.Label(new Rect(row.x, row.y + rowH - 4f, row.width, 40f),
                "Кожен бій з мапою на диску: Esc — вибрати й одразу почати, ★ — закріпити. Мапа з диска замість генерації.", hint);

            if (GUI.Button(new Rect(box.x + pad, box.yMax - 62f, w - 2f * pad, 44f), "Назад  (Esc)", done)) Close();

            // nothing beneath the window takes its clicks
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && box.Contains(ev.mousePosition)) ev.Use();
        }

        /// <summary>The row's name on the left; returns the place for its control.</summary>
        Rect Right(Rect row, string name)
        {
            const float nameW = 240f;
            GUI.Label(new Rect(row.x, row.y, nameW, row.height), name, label);
            return new Rect(row.x + nameW, row.y, row.width - nameW, row.height);
        }

        /// <summary>A row of buttons, one of them chosen; returns the index chosen now.</summary>
        int Choice(Rect row, string name, string[] options, int current)
        {
            const float gap = 6f;
            var r = Right(row, name);
            float bw = (r.width - gap * (options.Length - 1)) / options.Length;
            for (int i = 0; i < options.Length; i++)
                if (GUI.Button(new Rect(r.x + i * (bw + gap), r.y, bw, r.height), options[i], i == current ? chosen : button)) current = i;
            return current;
        }
    }
}
