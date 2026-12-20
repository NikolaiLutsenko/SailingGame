using System.Collections.Generic;
using SailingGame.AI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// After the battle (victory, defeat or an escape): who you fought — each AI captain of the battle with his axes,
    /// tricks and habits — and his journal: every decision (leaning, worth, chance, yes / no) and event, with how it went
    /// over the next 20 s (good / bad / even, the exchange of damage; "оцінюється…" while the 20 s run). Opens by itself
    /// 2.5 s after the result; the button under the result opens it again. Save the captain (a random one too) from here.
    /// The game is not paused (the last moves are still being scored). Made by itself. MECHANICS.md M6.9.9.
    /// </summary>
    public class BattleSummaryWindow : MonoBehaviour
    {
        public static bool IsOpen => instance != null && instance.open;

        /// <summary>Over the window: a click there does not fire the guns.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            if (instance == null) return false;
            var p = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            return (instance.open && instance.box.Contains(p)) || (!instance.open && instance.reopen.Contains(p));
        }

        static BattleSummaryWindow instance;
        BattleManager battle;
        bool open, shownThisBattle;
        float resultAt = -1f;
        int tab;
        Rect box, reopen;
        Vector2 scroll, listScroll;
        string saved = "";
        GUIStyle title, head, text, small, wrap, button, listOn, listOff, good, bad, even, pending;
        static readonly Color Back = new Color(0.05f, 0.06f, 0.08f, 0.95f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Make()
        {
            if (instance != null) return;
            var go = new GameObject("BattleSummaryWindow");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<BattleSummaryWindow>();
        }

        void OnEnable() => BattleManager.Began += OnBegan;
        void OnDisable() => BattleManager.Began -= OnBegan;

        void OnBegan(BattleManager.BattleMode m)
        {
            open = shownThisBattle = false;
            resultAt = -1f;
            tab = 0;
            listScroll = Vector2.zero;
            saved = "";
            Forget();
        }

        // ---- #250: the window's texts and the journal's rows are kept and made anew only when what they show changes
        // (they were made on every GUI event: ~63 KB of garbage a frame and a text layout for every journal row)
        readonly List<ShipAI> ais = new List<ShipAI>();
        GUIContent titleText, modeText;
        int titleOf = int.MinValue, modeOf;
        GUIContent[] rowText = new GUIContent[0];
        string[] rowName = new string[0];
        int[] rowState = new int[0];
        static GUIContent[] axisText;
        readonly GUIContent[] axisValue = new GUIContent[Captain.AxisCount];
        readonly float[] axisShown = new float[Captain.AxisCount];
        ShipAI portraitAi; Captain portraitOf; string portraitName; int portraitKey = int.MinValue;
        GUIContent portraitHead, portraitLine, portraitSketch, portraitMore;

        class Row
        {
            public CaptainJournal.Entry e;
            public GUIContent time, body, verdict;
            public GUIStyle style;
            public bool scored;
            public float height;
        }
        readonly List<Row> rows = new List<Row>();
        ShipAI journalAi; int journalCount = -1; float journalTextW = -1f, journalTotal;
        GUIContent journalHead; int headN = -1, headYes, headG, headB, headEv;

        void Forget()
        {
            titleOf = int.MinValue; modeText = null;
            portraitKey = int.MinValue; portraitOf = null;
            journalAi = null; journalCount = -1;
            for (int i = 0; i < rowName.Length; i++) rowName[i] = null;
        }

        static readonly GUIContent measured = new GUIContent();
        static GUIContent Measured(string t) { measured.text = t; return measured; }

        static int StateOf(ShipAI a) => a.Team != null && a.Team.Struck ? 1 : a.Team != null && !a.Team.Fighting ? 2 : 0;

        void Update()
        {
            if (battle == null) battle = FindFirstObjectByType<BattleManager>();
            if (battle == null) return;
            int outcome = battle.Outcome;
            if (outcome == 0) { resultAt = -1f; return; }
            if (resultAt < 0f) resultAt = Time.unscaledTime;
            if (!shownThisBattle && Time.unscaledTime - resultAt > 2.5f && !ShipSelectWindow.IsOpen && !GameMenu.IsOpen)
            {
                shownThisBattle = true;
                open = true;
                scroll = Vector2.zero;
            }
            if (open && Core.PadInput.Cancel()) open = false;   // Esc, the pad's ○ / Options (#155)
        }

        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold };
            head = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            head.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            text = new GUIStyle(GUI.skin.label) { fontSize = 13 };
            text.normal.textColor = new Color(0.88f, 0.88f, 0.88f);
            small = new GUIStyle(GUI.skin.label) { fontSize = 11, clipping = TextClipping.Clip };
            small.normal.textColor = new Color(0.62f, 0.62f, 0.6f);
            wrap = new GUIStyle(text) { wordWrap = true, richText = true };
            button = new GUIStyle(GUI.skin.button) { fontSize = 14 };
            listOff = new GUIStyle(GUI.skin.button) { fontSize = 14, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, padding = new RectOffset(10, 6, 2, 2) };
            listOn = new GUIStyle(listOff) { fontStyle = FontStyle.Bold };
            listOn.normal.background = listOn.hover.background = GUI.skin.button.active.background;
            good = new GUIStyle(text) { fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperRight };
            good.normal.textColor = new Color(0.45f, 0.9f, 0.45f);
            bad = new GUIStyle(good); bad.normal.textColor = new Color(1f, 0.45f, 0.4f);
            even = new GUIStyle(good); even.normal.textColor = new Color(0.75f, 0.75f, 0.75f);
            pending = new GUIStyle(good) { fontStyle = FontStyle.Italic }; pending.normal.textColor = new Color(0.6f, 0.6f, 0.6f);
        }

        static string OutcomeUa(int o) => o switch { 1 => "ПЕРЕМОГА", -1 => "ПОРАЗКА", 2 => "ВОРОГ ВТІК", -2 => "ТИ ВТІК", _ => "" };

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => battle != null && battle.Outcome != 0, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.BattleSummaryWindow");   // #250: IMGUI is drawn inside the render pipeline
            if (battle == null || battle.Outcome == 0 || ShipSelectWindow.IsOpen || CaptainBuilderWindow.IsOpen)
            {
                if (CaptainBuilderWindow.IsOpen) Forget();   // a captain may be changed there
                return;
            }
            Styles();
            GUI.depth = -50;
            if (!open)
            {
                reopen = new Rect(Screen.width / 2f - 110f, Screen.height * 0.22f + 66f, 220f, 34f);
                if (GUI.Button(reopen, HudText.Of("Підсумок бою"), button)) { open = true; scroll = Vector2.zero; Forget(); }
                return;
            }
            PadNav.Layer(PadNav.SummaryLayer);   // the pad's focus (#155); the reopen button above stays the mouse's
            battle.Captained(ais);
            float w = Mathf.Min(1280f, Screen.width - 30f), h = Mathf.Min(800f, Screen.height - 30f);
            box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var back = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = back;

            int outcome = battle.Outcome;
            title.normal.textColor = outcome == 1 ? new Color(1f, 0.85f, 0.4f) : outcome == -1 ? new Color(1f, 0.45f, 0.35f) : new Color(0.8f, 0.85f, 0.9f);
            if (titleText == null || titleOf != outcome) { titleOf = outcome; titleText = new GUIContent($"{OutcomeUa(outcome)} — підсумок бою"); }
            int labels = battle.LabelsKey;
            if (modeText == null || modeOf != labels) { modeOf = labels; modeText = new GUIContent($"{battle.ModeLabel} · {battle.LevelLabel}"); }
            GUI.Label(new Rect(box.x + 20, box.y + 10, 400, 36), titleText, title);
            GUI.Label(new Rect(box.x + 440, box.y + 22, w - 460, 20), modeText, small);
            if (ais.Count == 0)
            {
                GUI.Label(new Rect(box.x + 20, box.y + 60, w - 40, 24), HudText.Of("У цьому бою не було капітанів-ботів."), text);
                Buttons(null);
                return;
            }
            // The captains down the left, allies first, then enemies; it scrolls (5 on 5 is 9 of them, #219)
            tab = Mathf.Clamp(tab, 0, ais.Count - 1);
            float top = box.y + 56f, bottom = box.yMax - 60f;
            List(new Rect(box.x + 20, top, ListW, bottom - top), ais);
            var ai = ais[tab];
            var c = ai.Captain;
            float x0 = box.x + 40 + ListW, rest = box.xMax - 20 - x0;
            float leftW = rest * 0.42f;
            Portrait(new Rect(x0, top, leftW, bottom - top), ai, c);
            Journal(new Rect(x0 + leftW + 20, top, rest - leftW - 20, bottom - top), ai);
            Buttons(c);
        }

        const float ListW = 230f, ListRow = 32f, ListHead = 22f;

        static bool Ally(ShipAI a) => a.Team != null && a.Team.team == SailingGame.Ship.ShipTeam.PlayerTeam;

        /// <summary>Every captain of the battle, one under another under "Союзники" / "Вороги"; a click shows him on the right.</summary>
        void List(Rect r, List<ShipAI> ais)
        {
            int allies = 0;
            foreach (var a in ais) if (Ally(a)) allies++;
            int enemies = ais.Count - allies;
            float total = (allies > 0 ? ListHead + allies * ListRow : 0f) + (enemies > 0 ? ListHead + enemies * ListRow : 0f);
            bool bar = total > r.height;
            float bw = r.width - (bar ? 18f : 0f);
            listScroll = GUI.BeginScrollView(r, listScroll, new Rect(0, 0, bw, Mathf.Max(total, r.height - 2)));
            int first = PadNav.Count;
            float y = 0f;
            if (rowText.Length < ais.Count)
            {
                rowText = new GUIContent[ais.Count]; rowName = new string[ais.Count]; rowState = new int[ais.Count];
            }
            for (int side = 0; side < 2; side++)
            {
                bool ally = side == 0;
                if ((ally ? allies : enemies) == 0) continue;
                GUI.Label(new Rect(4, y, bw, ListHead), HudText.Of(ally ? "Союзники" : "Вороги"), small);
                y += ListHead;
                for (int i = 0; i < ais.Count; i++)
                {
                    var a = ais[i];
                    if (Ally(a) != ally) continue;
                    int state = StateOf(a);
                    string captain = a.Captain.name;
                    if (rowText[i] == null || !ReferenceEquals(rowName[i], captain) || rowState[i] != state)
                    {
                        rowName[i] = captain; rowState[i] = state;
                        rowText[i] = new GUIContent(captain + (state == 1 ? " · здався" : state == 2 ? " · вибув" : ""));
                    }
                    var st = i == tab ? listOn : listOff;
                    st.normal.textColor = st.hover.textColor = ally ? new Color(0.6f, 0.9f, 0.6f) : new Color(1f, 0.6f, 0.55f);
                    if (PadNav.Button(new Rect(0, y, bw, ListRow - 4), rowText[i], st)) { tab = i; scroll = Vector2.zero; }
                    y += ListRow;
                }
            }
            GUI.EndScrollView();
            PadNav.KeepInView(ref listScroll, r, first);
        }

        /// <summary>The captain: name, where he came from, his axes as bars, tricks, habits.</summary>
        void Portrait(Rect r, ShipAI ai, Captain c)
        {
            int state = StateOf(ai);
            int key = state * 64 + (state == 0 ? (int)ai.CurrentMode : 0);
            key = key * 4 + (c.preset ? 0 : c.saved ? 1 : c.generated ? 2 : 3);
            for (int i = 0; i < Captain.AxisCount; i++) key = key * 397 ^ c.axes[i].GetHashCode();
            if (!ReferenceEquals(portraitAi, ai) || !ReferenceEquals(portraitOf, c) || !ReferenceEquals(portraitName, c.name) || portraitKey != key)
            {
                portraitAi = ai; portraitOf = c; portraitName = c.name; portraitKey = key;
                string stateText = state == 1 ? "спустив прапор" : state == 2 ? "вибув з бою" : $"режим: {ShipAI.Ua(ai.CurrentMode)}";
                portraitHead = new GUIContent(c.name);
                portraitLine = new GUIContent($"{ai.name} · {stateText} · {(c.preset ? "готовий капітан" : c.saved ? "твій капітан" : c.generated ? "згенерований" : "випадковий")}");
                portraitSketch = new GUIContent(c.Sketch(4));
                portraitMore = new GUIContent($"<b>Вміння:</b> {c.TricksText()}\n<b>Звички:</b> {c.HabitsText()}\n<b>Як бити:</b> {string.Join("; ", c.Weaknesses())}");
            }
            if (axisText == null)
            {
                axisText = new GUIContent[Captain.AxisCount];
                for (int i = 0; i < Captain.AxisCount; i++) axisText[i] = new GUIContent(Captain.AxisTitle[i], $"0 — {Captain.AxisLow[i]}, 1 — {Captain.AxisHigh[i]}");
            }
            GUI.Label(new Rect(r.x, r.y, r.width, 22), portraitHead, head);
            GUI.Label(new Rect(r.x, r.y + 22, r.width, 18), portraitLine, small);
            GUI.Label(new Rect(r.x, r.y + 40, r.width, 36), portraitSketch, wrap);
            float y = r.y + 78f, row = Mathf.Min(24f, (r.height - 200f) / Captain.AxisCount);
            float labelW = 150f, barW = r.width - labelW - 40f;
            for (int i = 0; i < Captain.AxisCount; i++)
            {
                GUI.Label(new Rect(r.x, y, labelW, row), axisText[i], text);
                var bar = new Rect(r.x + labelW, y + row * 0.25f, barW, row * 0.5f);
                var col = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, 0.12f);
                GUI.DrawTexture(bar, Texture2D.whiteTexture);
                float v = c.axes[i];
                GUI.color = Color.Lerp(new Color(0.45f, 0.65f, 0.9f), new Color(0.95f, 0.55f, 0.35f), v);
                GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * v, bar.height), Texture2D.whiteTexture);
                GUI.color = col;
                if (axisValue[i] == null || axisShown[i] != v) { axisShown[i] = v; axisValue[i] = new GUIContent(v.ToString("0.00")); }
                GUI.Label(new Rect(bar.xMax + 6, y, 40, row), axisValue[i], small);
                y += row;
            }
            y += 6f;
            GUI.Label(new Rect(r.x, y, r.width, r.yMax - y), portraitMore, wrap);
            if (!string.IsNullOrEmpty(GUI.tooltip)) GUI.Label(new Rect(r.x, r.yMax - 16, r.width, 16), GUI.tooltip, small);
        }

        /// <summary>His decisions and events, oldest first, with how each went over 20 s.</summary>
        void Journal(Rect r, ShipAI ai)
        {
            float timeW = 52f, verdictW = 96f, textW = r.width - timeW - verdictW - 30f;
            var all = CaptainJournal.Entries;
            // #250: his rows are picked out and their heights measured when he, the journal's length or the width changes
            bool stale = !ReferenceEquals(journalAi, ai) || journalCount != all.Count;
            if (stale)
            {
                journalAi = ai; journalCount = all.Count;
                rows.Clear();
                foreach (var e in all)
                {
                    if (e.ai != ai) continue;
                    rows.Add(new Row
                    {
                        e = e,
                        time = HudText.Of($"{(int)(e.t / 60f)}:{(int)(e.t % 60f):00}"),
                        body = new GUIContent(e.decision ? e.text : $"<i>{e.text}</i>"),
                    });
                }
            }
            if (stale || journalTextW != textW)
            {
                journalTextW = textW;
                journalTotal = 0f;
                foreach (var row in rows)
                {
                    row.height = Mathf.Max(20f, wrap.CalcHeight(Measured(row.e.text), textW)) + 4f;
                    journalTotal += row.height;
                }
            }
            int n = 0, g = 0, b = 0, ev = 0, yes = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var e = rows[i].e;
                if (!e.decision) continue;
                n++;
                if (e.go) yes++;
                if (!e.scored) continue;
                if (e.verdict == "good") g++; else if (e.verdict == "bad") b++; else ev++;
            }
            if (journalHead == null || n != headN || yes != headYes || g != headG || b != headB || ev != headEv)
            {
                headN = n; headYes = yes; headG = g; headB = b; headEv = ev;
                journalHead = new GUIContent($"рішень {n} (так — {yes}); оцінені: вдалих {g}, невдалих {b}, нейтральних {ev}. Оцінка — обмін шкодою за час дії: його втрати мінус наші (люди, корпус, вода, рангоут); «вдало» — у плюс і краще, ніж бій ішов і так; «невдало» — у мінус і гірше.");
            }
            GUI.Label(new Rect(r.x, r.y, r.width, 22), HudText.Of("Рішення капітана"), head);
            GUI.Label(new Rect(r.x, r.y + 22, r.width, 18), journalHead, small);
            float total = journalTotal;
            var view = new Rect(r.x, r.y + 44, r.width, r.height - 44);
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0, 0, r.width - 18, Mathf.Max(total, view.height - 2)));
            float y = 0f;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var e = row.e;
                // #250: a row out of the scroll's window is clipped away anyway (labels only: no control to keep)
                if (y + Mathf.Max(row.height, 36f) < scroll.y || y > scroll.y + view.height) { y += row.height; continue; }
                if (row.verdict == null || row.scored != e.scored)
                {
                    row.scored = e.scored;
                    GUIStyle st; string v;
                    if (e.move == null) { st = even; v = ""; }
                    else if (!e.scored) { st = pending; v = "оцінюється…"; }
                    else
                    {
                        st = e.verdict == "good" ? good : e.verdict == "bad" ? bad : even;
                        v = $"{(e.verdict == "good" ? "вдало" : e.verdict == "bad" ? "невдало" : "нейтрально")} {e.score * 100f:+0.0;-0.0}%";
                        // Against how the battle was going anyway: that is what the verdict is given by
                        if (Mathf.Abs(e.usual) >= 0.005f) v += $"\nбій і так: {e.usual * 100f:+0.0;-0.0}%";
                    }
                    row.style = st; row.verdict = e.scored ? new GUIContent(v) : HudText.Of(v);
                }
                GUI.Label(new Rect(0, y, timeW, 20), row.time, small);
                GUI.Label(new Rect(timeW, y, textW, row.height), row.body, wrap);
                GUI.Label(new Rect(timeW + textW + 6, y, verdictW + 10, 36), row.verdict, row.style);
                y += row.height;
            }
            PadNav.StickScroll(ref scroll);
            GUI.EndScrollView();
        }

        void Buttons(Captain c)
        {
            float by = box.yMax - 48, w0 = box.width;
            if (c != null && !c.saved)
            {
                if (PadNav.Button(new Rect(box.x + 20, by, 220, 34), HudText.Of("Зберегти цього капітана"), button))
                {
                    var copy = c.Clone();
                    copy.preset = false;
                    saved = CaptainLibrary.Save(copy, true) ? $"збережено: {copy.name} — він тепер у списку капітанів" : "не вдалося зберегти (див. лог)";
                }
                GUI.Label(new Rect(box.x + 250, by + 8, w0 - 860, 20), HudText.Of(saved), small);
            }
            if (ReplayRecorder.LastId != null && PadNav.Button(new Rect(box.xMax - 590, by, 200, 34), HudText.Of("Повтор бою"), button))
            {
                open = false;
                ReplayPlayer.PlayLast();
            }
            if (PadNav.Button(new Rect(box.xMax - 380, by, 200, 34), HudText.Of("Новий бій (F4)"), button))
            {
                open = false;
                var sel = FindFirstObjectByType<ShipSelectWindow>();
                if (sel != null) sel.OpenChoice();
            }
            if (PadNav.Button(new Rect(box.xMax - 170, by, 150, 34), HudText.Of(Core.PadInput.UsingPad ? "Закрити (○)" : "Закрити (Esc)"), button)) open = false;
        }
    }
}
