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
        static readonly string[] TreeNames = { "Вимк", "Мало", "Середньо", "Густо" };   // GameSettings.TreeDensity
        static readonly string[] FrameRateNames = { "30 FPS", "60 FPS", "90 FPS", "120 FPS", "Без обмеження" };
        static readonly int[] QualityPresets = { GraphicsPresets.Low, GraphicsPresets.Medium, GraphicsPresets.AboveMedium, GraphicsPresets.High };
        static readonly string[] QualityNames = System.Array.ConvertAll(QualityPresets, preset => GraphicsPresets.Get(preset).Name);
        static readonly string[] AntiAliasingNames = { "Вимк", "SMAA", "2×", "4×" };
        static readonly string[] TextureNames = { "1K", "2K", "4K" };
        static readonly string[] AnisoNames = { "Вимк", "2×", "4×", "8×", "16×" };
        static readonly string[] RippleNames = { "Увімк", "Вимк" };
        static readonly string[] IslandNames = { "Низька", "Середня", "Вище середньої", "Висока" };
        static readonly string[] GroundPoolNames = { "160 МБ", "320 МБ" };
        static readonly string[] ShipMirrorNames = { "Вимк", "SSR" };
        static readonly string[] SmokeQualityNames = { "Низька", "Середня", "Висока" };
        static readonly string[] ShadowQualityNames = { "Низька (без тіней на вітрилах)", "Середня (2К)", "Висока (4К)" };
        static readonly string[] SmokeMirrorNames = { "Нема", "Силует" };
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);

        static readonly string[] TabNames = { "Графіка", "Аудіо", "Гра", "Керування", "Dev" };
        const int Graphics = 0, Audio = 1, Play = 2, ControlsTab = 3, Dev = 4;
        const string TabPref = "SettingsWindow.Tab";

        const float rowH = 36f, step = 50f;

        bool open;
        static bool padGuide;          // the controls tab shows the gamepad (else the keyboard and the mouse)
        int guideSeenTab = -1;         // the tab last drawn: the guide opens on the device in use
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
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureControls") >= 0)
                instance.StartCoroutine(instance.CaptureControls());
        }

        /// <summary>
        /// -captureControls: the controls tab shot for a look without the user (#155): the keyboard and the gamepad, each
        /// at the top and scrolled down, to Screenshots/controls; then the game quits.
        /// </summary>
        System.Collections.IEnumerator CaptureControls()
        {
            string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "controls"));
            System.IO.Directory.CreateDirectory(dir);
            yield return new WaitForSecondsRealtime(4f);
            open = true;
            tab = ControlsTab;
            foreach (bool pad in new[] { false, true })
                foreach (float down in new[] { 0f, 100000f })
                {
                    padGuide = pad;
                    guideSeenTab = ControlsTab;
                    scroll = new Vector2(0f, down);
                    yield return new WaitForSecondsRealtime(0.6f);
                    string file = System.IO.Path.Combine(dir, $"{(pad ? "pad" : "keys")}_{(down > 0f ? "bottom" : "top")}_{Screen.width}x{Screen.height}.png");
                    ScreenCapture.CaptureScreenshot(file);
                    yield return new WaitForSecondsRealtime(0.6f);
                    Debug.Log($"[Capture] {file}");
                }
            Application.Quit();
        }

        public static void Open()
        {
            Make();
            instance.open = true;
            instance.guideSeenTab = -1;   // the controls guide opens on the device in use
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

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => open, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.SettingsWindow");   // #250: IMGUI is drawn inside the render pipeline
            if (!open || StatsWindow.IsOpen || AimSettingsWindow.IsOpen) return;
            Styles();
            GUI.depth = -200;

            if (tab < 0) tab = Mathf.Clamp(PlayerPrefs.GetInt(TabPref, Graphics), 0, TabNames.Length - 1);

            // tabs under the title; the box fits the tallest tab, so it does not jump when the tab changes
            // (760 wide: the controls guide's gamepad scheme with its callouts, #155)
            const float w = 760f, pad = 30f, tabsAt = 58f, tabH = 34f, top = 108f, bottom = 80f;
            float inner = w - 2f * pad;
            float tallest = 0f;
            for (int i = 0; i < TabNames.Length; i++) tallest = Mathf.Max(tallest, TabHeight(i, inner));
            float h = Mathf.Min(top + tallest + 10f + bottom, Screen.height - 20f);
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var color = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = color;
            GUI.Label(new Rect(box.x, box.y + 14f, w, 34f), "Налаштування", title);
            PadNav.Layer(PadNav.SettingsLayer);   // the pad's focus (#155)

            // the pad's L1 / R1: the tab before / after (once a frame: at the repaint; no Layout event comes, GuiNoLayout)
            var gp = PadInput.Pad;
            if (Event.current.type == EventType.Repaint && gp != null && PadNav.Active)
            {
                int turn = PadInput.Take(gp.leftShoulder) ? -1 : PadInput.Take(gp.rightShoulder) ? 1 : 0;
                if (turn != 0)
                {
                    tab = (tab + turn + TabNames.Length) % TabNames.Length;
                    scroll = Vector2.zero;
                    PlayerPrefs.SetInt(TabPref, tab);
                }
            }

            const float tabGap = 6f;
            float tw = (inner - tabGap * (TabNames.Length - 1)) / TabNames.Length;
            for (int i = 0; i < TabNames.Length; i++)
                if (PadNav.Button(new Rect(box.x + pad + i * (tw + tabGap), box.y + tabsAt, tw, tabH), TabNames[i], i == tab ? tabChosen : tabStyle) && i != tab)
                {
                    tab = i;
                    scroll = Vector2.zero;
                    PlayerPrefs.SetInt(TabPref, tab);
                }

            // the tab's rows scroll when the screen is too low for them (the fixes grow with the fixes on trial)
            float content = TabHeight(tab, inner) + 10f;
            var view = new Rect(box.x, box.y + top, w, h - top - bottom);
            int firstInScroll = PadNav.Count;
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, w - 20f, content));
            var row = new Rect(pad, 0f, inner, rowH);
            if (tab == Graphics) GraphicsTab(row);
            else if (tab == Audio) AudioTab(row);
            else if (tab == Play) PlayTab(row);
            else if (tab == ControlsTab) ControlsTabRows(row, inner);
            else DevTab(row);
            if (Event.current.type == EventType.Repaint) guideSeenTab = tab;
            GUI.EndScrollView();
            PadNav.KeepInView(ref scroll, view, firstInScroll);

            if (PadNav.Button(new Rect(box.x + pad, box.yMax - 62f, w - 2f * pad, 44f), PadInput.UsingPad ? "Назад  (○)" : "Назад  (Esc)", done)) Close();

            // nothing beneath the window takes its clicks
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && box.Contains(ev.mousePosition)) ev.Use();
        }

        /// <summary>The tab's content height, as its *Tab method lays it out.</summary>
        float TabHeight(int t, float inner)
        {
            switch (t)
            {
                case Graphics: return (GameSettings.BuildQuality == GraphicsPresets.Free ? 16f : 3f) * step + rowH;   // #295: + the forest's density
                case Audio: return rowH;
                case Play: return 5f * (rowH + 46f);       // five rows with their hints
                case ControlsTab: return 2f * step + Mathf.Max(GuideHeight(false, inner), GuideHeight(true, inner));
                default: return Fixes(0f, 0f, inner, false);
            }
        }

        /// <summary>The controls guide's height: the keyboard's table, or the gamepad's scheme and table.</summary>
        static float GuideHeight(bool pad, float inner) => pad
            ? ControlsGuide.SchemeHeight(inner) + 16f + ControlsGuide.TableHeight(ControlsGuide.Pad, inner)
            : ControlsGuide.TableHeight(ControlsGuide.Keyboard, inner);

        /// <summary>
        /// The controls tab (#155, the user 2026-12-14): the aiming aids' window (#154), then every control of the game
        /// (UI/ControlsGuide) — the keyboard and the mouse as a table, or the gamepad as a scheme with callouts.
        /// </summary>
        void ControlsTabRows(Rect row, float inner)
        {
            if (guideSeenTab != ControlsTab) padGuide = PadInput.UsingPad;   // opened on the device in use
            // the aiming aids' button first: the pad reaches it without scrolling past the text (the right stick scrolls it)
            if (PadNav.Button(row, "Налаштування прицілювання…", button)) AimSettingsWindow.Open();
            row.y += step;
            float half = (inner - 6f) / 2f;
            if (PadNav.Button(new Rect(row.x, row.y, half, rowH), "Клавіатура й миша", padGuide ? button : chosen)) padGuide = false;
            if (PadNav.Button(new Rect(row.x + half + 6f, row.y, half, rowH), "Геймпад PS", padGuide ? chosen : button)) padGuide = true;
            row.y += step;
            if (padGuide)
            {
                row.y += ControlsGuide.Scheme(new Rect(row.x, row.y, inner, 0f)) + 16f;
                ControlsGuide.Table(new Rect(row.x, row.y, inner, 0f), ControlsGuide.Pad);
            }
            else ControlsGuide.Table(new Rect(row.x, row.y, inner, 0f), ControlsGuide.Keyboard);
            PadNav.StickScroll(ref scroll);
        }

        void AudioTab(Rect row)
        {
            var right = Right(row, "Гучність");
            float volume = PadNav.Slider(new Rect(right.x, right.y + 12f, right.width - 64f, 16f), GameSettings.Volume, 0f, 1f);
            if (volume != GameSettings.Volume) GameSettings.Volume = volume;
            GUI.Label(new Rect(right.xMax - 60f, right.y, 60f, rowH), $"{GameSettings.Volume * 100f:F0}%", value);
        }

        void GraphicsTab(Rect row)
        {
            int at = System.Array.IndexOf(GameSettings.FrameRateLimits, GameSettings.FrameRateLimit);
            int pick = Choice(row, "Ліміт кадрів", FrameRateNames, at);
            if (pick != at) GameSettings.FrameRateLimit = GameSettings.FrameRateLimits[pick];

            row.y += step;
            at = GameSettings.VSync ? 1 : 0;
            pick = Choice(row, "Вертикальна синхронізація", OnOff, at);
            if (pick != at) GameSettings.VSync = pick == 1;

            int buildQuality = GameSettings.BuildQuality;
            row.y += step;
            at = GameSettings.TreeDensity;
            pick = Choice(row, "Дерева", TreeNames, at);   // in every build, apart from the preset (#333)
            if (pick != at) GameSettings.TreeDensity = pick;

            row.y += step;
            if (GraphicsPresets.IsPreset(buildQuality))
            {
                GUI.Label(Right(row, "Якість"), GraphicsPresets.Get(buildQuality).Name, value);
                return;
            }

            at = System.Array.IndexOf(QualityPresets, GameSettings.CurrentGraphicsPreset);
            pick = Choice(row, "Якість", QualityNames, at, nameWidth: 72f);
            if (pick != at) GameSettings.SelectGraphicsPreset(QualityPresets[pick]);
            if (buildQuality == GraphicsPresets.PresetsOnly) return;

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

            // #165: the ships in the sea's mirror
            row.y += step;
            at = System.Array.IndexOf(GameSettings.ShipMirrorLevels, GameSettings.ShipMirror);
            pick = Choice(row, "Відбиття кораблів", ShipMirrorNames, at);
            if (pick != at) GameSettings.ShipMirror = GameSettings.ShipMirrorLevels[pick];

            // #265: the sun's shadow (the global map's atlas; the lowest takes no shadow on the sails)
            row.y += step;
            at = System.Array.IndexOf(GameSettings.ShadowQualityLevels, GameSettings.ShadowQuality);
            pick = Choice(row, "Тіні", ShadowQualityNames, at);
            if (pick != at) GameSettings.ShadowQuality = GameSettings.ShadowQualityLevels[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.SmokeQualityLevels, GameSettings.SmokeQuality);
            pick = Choice(row, "Якість диму", SmokeQualityNames, at);
            if (pick != at) GameSettings.SmokeQuality = GameSettings.SmokeQualityLevels[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.SmokeMirrorLevels, GameSettings.SmokeMirror);
            pick = Choice(row, "Якість відбиття диму", SmokeMirrorNames, at);
            if (pick != at) GameSettings.SmokeMirror = GameSettings.SmokeMirrorLevels[pick];

            // #169: the islands in the sea's mirror, the same levels
            row.y += step;
            at = System.Array.IndexOf(GameSettings.ShipMirrorLevels, GameSettings.IslandMirror);
            pick = Choice(row, "Відбиття островів", ShipMirrorNames, at);
            if (pick != at) GameSettings.IslandMirror = GameSettings.ShipMirrorLevels[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.IslandMeshErrors, GameSettings.IslandDetail);
            pick = Choice(row, "Деталізація островів", IslandNames, at);
            if (pick != at) GameSettings.IslandDetail = GameSettings.IslandMeshErrors[pick];

            row.y += step;
            at = System.Array.IndexOf(GameSettings.GroundPools, GameSettings.GroundPool);
            pick = Choice(row, "Пам'ять текстури островів", GroundPoolNames, at);
            if (pick != at) GameSettings.GroundPool = GameSettings.GroundPools[pick];

            // #243: the men on the decks; looks only
            row.y += step;
            at = GameSettings.ShowCrew ? 1 : 0;
            pick = Choice(row, "Команда на палубах", OnOff, at);
            if (pick != at) GameSettings.ShowCrew = pick == 1;
        }

        void PlayTab(Rect row)
        {
            int at = GameSettings.PrepareNextMap ? 1 : 0;
            int pick = Choice(row, "Готувати мапу наперед", OnOff, at);
            if (pick != at) GameSettings.PrepareNextMap = pick == 1;
            GUI.Label(new Rect(row.x, row.y + rowH, row.width, 40f),
                "Мапа наступного бою генерується у фоні, поки йде бій. Вимк — менше навантаження в бою, але вікно «Новий бій» чекатиме мапу ~15 с.", hint);

            // #189: the ship's status panel (hull, guns, masts, crew) bigger or smaller
            row.y += rowH + 46f;
            var right = Right(row, "Розмір панелі корабля");
            float size = PadNav.Slider(new Rect(right.x, right.y + 12f, right.width - 64f, 16f), GameSettings.ShipPanelScale, GameSettings.ShipPanelMin, GameSettings.ShipPanelMax);
            if (size != GameSettings.ShipPanelScale) GameSettings.ShipPanelScale = size;
            GUI.Label(new Rect(right.xMax - 60f, right.y, 60f, rowH), $"{GameSettings.ShipPanelScale * 100f:F0}%", value);
            GUI.Label(new Rect(row.x, row.y + rowH, row.width, 40f),
                "Панель стану свого корабля в лівому нижньому куті: корпус, гармати, щогли, екіпаж.", hint);

            // #193: the panel under the picked enemy, its own size
            row.y += rowH + 46f;
            right = Right(row, "Розмір панелі ворога");
            size = PadNav.Slider(new Rect(right.x, right.y + 12f, right.width - 64f, 16f), GameSettings.EnemyPanelScale, GameSettings.ShipPanelMin, GameSettings.ShipPanelMax);
            if (size != GameSettings.EnemyPanelScale) GameSettings.EnemyPanelScale = size;
            GUI.Label(new Rect(right.xMax - 60f, right.y, 60f, rowH), $"{GameSettings.EnemyPanelScale * 100f:F0}%", value);
            GUI.Label(new Rect(row.x, row.y + rowH, row.width, 40f),
                "Панель стану під ворогом, якого взято у фокус.", hint);

            // #190: the battle minimap bigger or smaller
            row.y += rowH + 46f;
            right = Right(row, "Розмір мінімапи");
            size = PadNav.Slider(new Rect(right.x, right.y + 12f, right.width - 64f, 16f), GameSettings.MinimapScale, GameSettings.ShipPanelMin, GameSettings.ShipPanelMax);
            if (size != GameSettings.MinimapScale) GameSettings.MinimapScale = size;
            GUI.Label(new Rect(right.xMax - 60f, right.y, 60f, rowH), $"{GameSettings.MinimapScale * 100f:F0}%", value);
            GUI.Label(new Rect(row.x, row.y + rowH, row.width, 40f),
                "Мінімапа бою в правому верхньому куті.", hint);

            // #393: the ★ maps of the new battle window whole on disk
            row.y += rowH + 46f;
            at = MapHistory.KeepFiles ? 1 : 0;
            pick = Choice(row, "Зберігати обрані мапи на диск", OnOff, at);
            if (pick != at) MapHistory.KeepFiles = pick == 1;
            GUI.Label(new Rect(row.x, row.y + rowH, row.width, 40f),
                "Мапи із зірочкою у вікні «Новий бій» відкриваються без генерації. До 90 МБ на мапу, разом до 900 МБ. Вимк — файли видаляються.", hint);
        }

        void DevTab(Rect row)
        {
            Fixes(row.y, row.x, row.width, true);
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
                    bool now = PadNav.Toggle(new Rect(x, y, width, rowH), on, name, toggle);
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
        Rect Right(Rect row, string name, float nameWidth = 240f)
        {
            GUI.Label(new Rect(row.x, row.y, nameWidth, row.height), name, label);
            return new Rect(row.x + nameWidth, row.y, row.width - nameWidth, row.height);
        }

        /// <summary>A row of buttons, one of them chosen; returns the index chosen now.</summary>
        int Choice(Rect row, string name, string[] options, int current, float nameWidth = 240f)
        {
            const float gap = 6f;
            var r = Right(row, name, nameWidth);
            float bw = (r.width - gap * (options.Length - 1)) / options.Length;
            for (int i = 0; i < options.Length; i++)
                if (PadNav.Button(new Rect(r.x + i * (bw + gap), r.y, bw, r.height), options[i], i == current ? chosen : button)) current = i;
            return current;
        }
    }
}
