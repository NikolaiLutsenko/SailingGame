using SailingGame.AI;
using SailingGame.Core;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The settings (GameSettings), opened from the ship choice window or the game menu, over it: whichever opened it
    /// keeps the game paused, stays hidden meanwhile and passes Esc here. Every change is seen at once. Tabs (#138):
    /// graphics, audio, game, controls (#154), dev; the last one chosen is remembered.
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

        static readonly string[] TabNames = { "Графіка", "Аудіо", "Гра", "Керування", "Dev" };
        const int Graphics = 0, Audio = 1, Play = 2, ControlsTab = 3, Dev = 4;
        const string TabPref = "SettingsWindow.Tab";

        const float rowH = 36f, step = 50f;

        /// <summary>The battle's controls in short (user 2026-12-14, #114 #127 #154), on the controls tab.</summary>
        const string Controls =
            "• Миша над морем — точка прицілу. Колесо — її висота (крок 2 м), Ctrl + колесо — відстань камери.\n" +
            "• ЛКМ — постріл однією гарматою в перехрестя; затиснута ЛКМ — черга.\n" +
            "• Q / E — залп лівим / правим бортом у його зону.\n" +
            "• ПКМ (клік) — закріпити зону борту; ще клік на закріпленому борті — зняти (зона знову йде за мишею, поза віялом її не видно).\n" +
            "• ПКМ з протягуванням — форма зони: вбік — ширша, вгору — вища.\n" +
            "• Tab — ворог під курсором у фокус (червоний шпиль з упередженням, стрілка, коли він за кадром); без ворога під курсором — зняти фокус.\n" +
            "• Клік колесом — вид з палуби й назад; затиснуте колесо — обертати камеру. З палуби миша водить точку, затиснутий Alt — вільний курсор.\n" +
            "• Кожна гармата заряджається окремо; Q / E блимає, коли борт майже заряджений. Кільце прицілу — гармати борту: жовта заряджена, біла блимає — наступна для ЛКМ; червоне блимання — нема чим стріляти.\n" +
            "• Зона — куди наведено гармати, конус — куди полетять ядра. Червоне біля прицілу — межа стелі чи дальності.\n" +
            "• Caps Lock більше нічого не робить; у бою камера за ворогом не повертається.";

        bool open;
        Vector2 scroll;
        static int tab = -1;   // the last tab chosen, remembered between launches (PlayerPrefs)
        GUIStyle title, label, value, button, chosen, done, toggle, hint, section, tabStyle, tabChosen;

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
            if (AimSettingsWindow.IsOpen) { AimSettingsWindow.Close(); return; }   // Esc / Back: its own window first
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
            section = new GUIStyle(label) { fontStyle = FontStyle.Bold };
            section.normal.textColor = Gold;
            tabStyle = new GUIStyle(GUI.skin.button) { fontSize = 17 };
            tabChosen = new GUIStyle(tabStyle) { fontStyle = FontStyle.Bold };
            tabChosen.normal.textColor = tabChosen.hover.textColor = Gold;
            tabChosen.normal.background = tabChosen.hover.background = tabChosen.active.background;   // looks pressed
        }

        void OnGUI()
        {
            if (!open || StatsWindow.IsOpen || AimSettingsWindow.IsOpen) return;
            Styles();
            GUI.depth = -200;

            if (tab < 0) tab = Mathf.Clamp(PlayerPrefs.GetInt(TabPref, Graphics), 0, TabNames.Length - 1);

            // tabs under the title; the box fits the tallest tab, so it does not jump when the tab changes
            // (640 wide: the controls guide, #154)
            const float w = 640f, pad = 30f, tabsAt = 58f, tabH = 34f, top = 108f, bottom = 80f;
            float inner = w - 2f * pad;
            float tallest = 0f;
            for (int i = 0; i < TabNames.Length; i++) tallest = Mathf.Max(tallest, TabHeight(i, inner));
            float h = Mathf.Min(top + tallest + 10f + bottom, Screen.height - 20f);
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var color = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = color;
            GUI.Label(new Rect(box.x, box.y + 14f, w, 34f), "Налаштування", title);

            const float tabGap = 6f;
            float tw = (inner - tabGap * (TabNames.Length - 1)) / TabNames.Length;
            for (int i = 0; i < TabNames.Length; i++)
                if (GUI.Button(new Rect(box.x + pad + i * (tw + tabGap), box.y + tabsAt, tw, tabH), TabNames[i], i == tab ? tabChosen : tabStyle) && i != tab)
                {
                    tab = i;
                    scroll = Vector2.zero;
                    PlayerPrefs.SetInt(TabPref, tab);
                }

            // the tab's rows scroll when the screen is too low for them (the fixes grow with the fixes on trial)
            float content = TabHeight(tab, inner) + 10f;
            var view = new Rect(box.x, box.y + top, w, h - top - bottom);
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, w - 20f, content));
            var row = new Rect(pad, 0f, inner, rowH);
            if (tab == Graphics) GraphicsTab(row);
            else if (tab == Audio) AudioTab(row);
            else if (tab == Play) PlayTab(row);
            else if (tab == ControlsTab) ControlsTabRows(row, inner);
            else DevTab(row);
            GUI.EndScrollView();

            if (GUI.Button(new Rect(box.x + pad, box.yMax - 62f, w - 2f * pad, 44f), "Назад  (Esc)", done)) Close();

            // nothing beneath the window takes its clicks
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && box.Contains(ev.mousePosition)) ev.Use();
        }

        /// <summary>The tab's content height, as its *Tab method lays it out.</summary>
        float TabHeight(int t, float inner)
        {
            switch (t)
            {
                case Graphics: return 6f * step + rowH;    // 7 rows
                case Audio: return rowH;
                case Play: return rowH + 40f;              // a row with its hint
                case ControlsTab: return GuideHeight(inner) + rowH;
                default: return DevFixesAt + Fixes(0f, 0f, inner, false);
            }
        }

        // the dev tab: two test toggles with hints of 80 each, then the fixes on trial
        const float DevFixesAt = 2f * (step + 30f) + 10f;

        /// <summary>The controls guide's height: its title, the text, a gap.</summary>
        float GuideHeight(float inner) => 30f + hint.CalcHeight(new GUIContent(Controls), inner) + 14f;

        /// <summary>The controls tab: the battle's controls in short, then the aiming aids' own window (#154).</summary>
        void ControlsTabRows(Rect row, float inner)
        {
            float guide = GuideHeight(inner);
            GUI.Label(new Rect(row.x, row.y, inner, 28f), "Керування в бою", section);
            GUI.Label(new Rect(row.x, row.y + 30f, inner, guide - 44f), Controls, hint);
            row.y += guide;
            if (GUI.Button(row, "Налаштування прицілювання…", button)) AimSettingsWindow.Open();
        }

        void AudioTab(Rect row)
        {
            var right = Right(row, "Гучність");
            float volume = GUI.HorizontalSlider(new Rect(right.x, right.y + 12f, right.width - 64f, 16f), GameSettings.Volume, 0f, 1f);
            if (volume != GameSettings.Volume) GameSettings.Volume = volume;
            GUI.Label(new Rect(right.xMax - 60f, right.y, 60f, rowH), $"{GameSettings.Volume * 100f:F0}%", value);
        }

        void GraphicsTab(Rect row)
        {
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
        }

        void PlayTab(Rect row)
        {
            int at = GameSettings.PrepareNextMap ? 1 : 0;
            int pick = Choice(row, "Готувати мапу наперед", OnOff, at);
            if (pick != at) GameSettings.PrepareNextMap = pick == 1;
            GUI.Label(new Rect(row.x, row.y + rowH, row.width, 40f),
                "Мапа наступного бою генерується у фоні, поки йде бій. Вимк — менше навантаження в бою, але вікно «Новий бій» чекатиме мапу ~15 с.", hint);
        }

        void DevTab(Rect row)
        {
            // the test quick start (M11.9): this game folder's own, not the registry's
            bool quick = GUI.Toggle(new Rect(row.x, row.y, row.width, rowH), QuickStart.Enabled, "  Швидкий старт (тест)", toggle);
            if (quick != QuickStart.Enabled) QuickStart.Enabled = quick;
            GUI.Label(new Rect(row.x, row.y + rowH - 4f, row.width, 40f),
                "Запуск одразу в останній зіграний тестовий бій: ті самі кораблі, мапа, погода, час доби. Лише для цієї теки гри.", hint);

            row.y += step + 30f;
            bool record = GUI.Toggle(new Rect(row.x, row.y, row.width, rowH), QuickStart.Recording, $"  Записувати останні бої (до {QuickStart.MaxSlots}, тест)", toggle);
            if (record != QuickStart.Recording) QuickStart.Recording = record;
            GUI.Label(new Rect(row.x, row.y + rowH - 4f, row.width, 40f),
                "Кожен бій з мапою на диску: Esc — вибрати й одразу почати, ★ — закріпити. Мапа з диска замість генерації.", hint);

            Fixes(DevFixesAt, row.x, row.width, true);
        }

        /// <summary>
        /// "Правки на перевірці" (M20.11): one toggle per fix whose code is in the game (ShipAI.Implemented), with its note
        /// (ShipAI.FixNoteAttribute), in force from the next battle; the -botFix key, if given, wins and the toggles are off.
        /// Measures only (<paramref name="draw"/> false) or draws; returns the height.
        /// </summary>
        float Fixes(float y, float x, float width, bool draw)
        {
            float y0 = y;
            if (draw) GUI.Label(new Rect(x, y, width, 30f), "Правки на перевірці", section);
            y += 30f;
            string about = ShipAI.FixesByKey
                ? $"Задано ключем запуску (-botFix {ShipAI.FixKeyText}): перемикачі не діють."
                : "Зміни балансу, які ще перевіряємо. Діє з наступного бою. Бої з правкою не йдуть у знання бота.";
            float ah = hint.CalcHeight(new GUIContent(about), width);
            if (draw) GUI.Label(new Rect(x, y, width, ah), about, hint);
            y += ah + 6f;

            var shown = ShipAI.FixesByKey ? ShipAI.DefaultFixes : ShipAI.ChosenFixes;
            bool any = false;
            foreach (var f in ShipAI.FixValues())
            {
                if ((ShipAI.Implemented & f) == 0) continue;
                any = true;
                var note = ShipAI.NoteOf(f);
                bool on = (shown & f) != 0;
                string name = "  " + (note != null ? $"{note.name}   [{f}]" : f.ToString());   // the code name too: the arena, logs and docs use it
                if (!ShipAI.FixesByKey && ((ShipAI.ChosenFixes ^ ShipAI.DefaultFixes) & f) != 0) name += "   (з наступного бою)";
                if (draw)
                {
                    bool was = GUI.enabled;
                    GUI.enabled = was && !ShipAI.FixesByKey;
                    bool now = GUI.Toggle(new Rect(x, y, width, rowH), on, name, toggle);
                    GUI.enabled = was;
                    if (now != on && !ShipAI.FixesByKey) ShipAI.ChosenFixes = now ? ShipAI.ChosenFixes | f : ShipAI.ChosenFixes & ~f;
                }
                y += rowH - 4f;
                string text = note != null ? note.text : "(без опису)";
                float th = hint.CalcHeight(new GUIContent(text), width);
                if (draw) GUI.Label(new Rect(x, y, width, th), text, hint);
                y += th + 10f;
            }
            if (!any)
            {
                if (draw) GUI.Label(new Rect(x, y, width, rowH), "Зараз правок на перевірці нема", label);
                y += rowH;
            }
            return y - y0;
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
