using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Weather;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// Ship choice at the start of the game (Battle scene: every ship of the game is built into it, inactive): your
    /// ship, the enemy's ship and the kind of battle. The game waits while it is open; F4 opens it again (a new battle).
    /// Swaps the player's ship for the camera, the battle, the wind streaks and the buoys; enemies and the ally come
    /// from the chosen type's AI copies. See MECHANICS.md → M11.3.
    /// </summary>
    public class ShipSelectWindow : MonoBehaviour
    {
        [System.Serializable]
        public class Entry
        {
            public string title, note;
            public ShipTeam player;
            public ShipAI enemy1, enemy2, ally;
        }

        public Entry[] ships = new Entry[0];
        public BattleManager battle;
        public ShipCamera shipCamera;
        public WindStreaks streaks;
        public TestBuoys buoys;
        public int playerIndex, enemyIndex;
        /// <summary>The enemy captain for the next battle: null = a new random one for each enemy (the default), else this one (saved or generated).</summary>
        Captain captain;
        /// <summary>A captain generated here or sent from the builder without saving: listed until the game closes.</summary>
        Captain temp;
        /// <summary>The time of day and the wind of the next battle (null = random, the default). MECHANICS.md M17.4.</summary>
        TimeOfDay time;
        WeatherState state;

        public static bool IsOpen { get; private set; }

        BattleManager.BattleMode mode = BattleManager.BattleMode.Duel;
        float pausedScale = 1f;
        bool chosenOnce, captainListOpen;
        Vector2 listScroll;
        GUIStyle title, head, sub, text, note, noteLine, button, chosen, go, small, smallChosen;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.96f);

        static readonly (BattleManager.BattleMode mode, string label)[] Modes =
        {
            (BattleManager.BattleMode.Duel, "Дуель 1 на 1"),
            (BattleManager.BattleMode.OneVsTwo, "1 проти 2"),
            (BattleManager.BattleMode.TwoVsTwo, "2 на 2 (союзник — як твій)"),
            (BattleManager.BattleMode.TargetPractice, "Стрільби по мішені"),
        };

        void Start()
        {
            if (battle != null) mode = battle.startMode;
            // only the chosen player's ship lives; the others wait switched off
            for (int i = 0; i < ships.Length; i++) SetPlayerActive(i, i == playerIndex);
            Open();
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (!IsOpen && kb.f4Key.wasPressedThisFrame && !StatsWindow.IsOpen) Open();
            else if (IsOpen && !CaptainBuilderWindow.IsOpen && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)) Apply();
            else if (IsOpen && CaptainBuilderWindow.IsOpen) { if (kb.escapeKey.wasPressedThisFrame) CaptainBuilderWindow.Close(); }
            else if (IsOpen && captainListOpen && kb.escapeKey.wasPressedThisFrame) captainListOpen = false;
            else if (IsOpen && chosenOnce && kb.escapeKey.wasPressedThisFrame) Close();
        }

        void OnDisable()
        {
            if (IsOpen) Close();
        }

        /// <summary>Back to the ship choice (the game menu's "new battle"): the current battle goes on until a new one starts.</summary>
        public void OpenChoice()
        {
            if (!IsOpen) Open();
        }

        void Open()
        {
            IsOpen = true;
            pausedScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            Time.timeScale = 0f;
        }

        void Close()
        {
            IsOpen = false;
            Time.timeScale = pausedScale;
        }

        void SetPlayerActive(int i, bool on)
        {
            if (i < 0 || i >= ships.Length || ships[i].player == null) return;
            ships[i].player.gameObject.SetActive(on);
        }

        /// <summary>The chosen ships into the battle; a new battle starts.</summary>
        void Apply()
        {
            if (ships.Length == 0 || battle == null) { Close(); return; }
            playerIndex = Mathf.Clamp(playerIndex, 0, ships.Length - 1);
            enemyIndex = Mathf.Clamp(enemyIndex, 0, ships.Length - 1);
            var me = ships[playerIndex];
            var foe = ships[enemyIndex];

            // the previous battle's ships away (all types), the chosen player's ship in its place
            Transform old = battle.player != null ? battle.player.transform : null;
            foreach (var e in ships)
            {
                if (e.enemy1 != null) e.enemy1.gameObject.SetActive(false);
                if (e.enemy2 != null) e.enemy2.gameObject.SetActive(false);
                if (e.ally != null) e.ally.gameObject.SetActive(false);
            }
            for (int i = 0; i < ships.Length; i++)
                if (i != playerIndex) SetPlayerActive(i, false);
            var ship = me.player;
            if (old != null && old != ship.transform)
            {
                // the new ship takes the old one's place and heading on the water
                var hull = ship.GetComponent<ShipHull>();
                Vector3 p = old.position;
                p.y = hull != null ? -hull.waterlineY : ship.transform.position.y;
                ship.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, old.eulerAngles.y, 0f));
            }
            ship.gameObject.SetActive(true);
            var body = ship.GetComponent<Rigidbody>();
            if (body != null && !body.isKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }

            battle.player = ship;
            battle.enemies = new[] { foe.enemy1, foe.enemy2 };
            battle.ally = me.ally;
            battle.enemyCaptain = captain;
            battle.battleTime = time;
            battle.battleState = state;
            if (shipCamera != null) { shipCamera.target = ship.transform; shipCamera.SnapToConfigured(); }
            if (streaks != null) streaks.focus = ship.transform;
            if (buoys != null) buoys.target = ship.transform;

            Close();
            chosenOnce = true;
            Debug.Log($"[Ships] you: {me.title}, enemy: {foe.title}, {mode}, captain: {(captain != null ? captain.name : "random")}, " +
                      $"time: {(time != null ? time.displayName : "random")}, wind: {(state != null ? state.displayName : "random")}");
            battle.Begin(mode);
        }

        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            title.normal.textColor = new Color(0.95f, 0.9f, 0.78f);
            head = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };
            head.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            text = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
            sub = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
            sub.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            text.normal.textColor = new Color(0.85f, 0.85f, 0.85f);
            note = new GUIStyle(text) { fontSize = 13 };
            noteLine = new GUIStyle(note) { wordWrap = false, clipping = TextClipping.Clip };
            note.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 16, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(12, 8, 6, 6) };
            chosen = new GUIStyle(button) { fontStyle = FontStyle.Bold };
            chosen.normal.textColor = chosen.hover.textColor = new Color(1f, 0.85f, 0.4f);
            chosen.normal.background = chosen.hover.background = Tex(new Color(0.32f, 0.24f, 0.1f, 1f));
            go = new GUIStyle(GUI.skin.button) { fontSize = 20, fontStyle = FontStyle.Bold };
            small = new GUIStyle(button) { fontSize = 14, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(4, 4, 2, 2) };
            smallChosen = new GUIStyle(chosen) { fontSize = 14, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(4, 4, 2, 2) };
        }

        static Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c); t.Apply();
            return t;
        }

        string Stats(Entry e)
        {
            if (e.player == null) return "";
            var d = e.player.GetComponent<ShipDamage>();
            var c = e.player.GetComponent<ShipCannons>();
            int guns = c != null ? c.cannons.Length : 0;
            return $"{guns} гармат · екіпаж {(d != null ? d.crewMax : 0)} · корпус {(d != null ? d.hullHPMax : 0):F0} HP";
        }

        /// <summary>A ship column (your ship / the enemy's); returns where it ends. <paramref name="draw"/> false: only measures.</summary>
        float Column(Rect r, string caption, ref int index, bool draw = true)
        {
            if (draw) GUI.Label(new Rect(r.x, r.y, r.width, 28), caption, head);
            float y = r.y + 34;
            for (int i = 0; i < ships.Length; i++)
            {
                var e = ships[i];
                if (draw && GUI.Button(new Rect(r.x, y, r.width, 34), e.title, i == index ? chosen : button)) index = i;
                y += 36;
                if (draw) GUI.Label(new Rect(r.x + 12, y, r.width - 12, 20), Stats(e), note);
                y += 20;
                if (!string.IsNullOrEmpty(e.note))
                {
                    float h = note.CalcHeight(new GUIContent(e.note), r.width - 12);
                    if (draw) GUI.Label(new Rect(r.x + 12, y, r.width - 12, h), e.note, note);
                    y += h;
                }
                y += 10;
            }
            return y;
        }

        const string RandomTitle = "Випадковий";

        static string Bullets(string[] lines) => lines == null ? "" : "• " + string.Join("\n• ", lines);

        static string Title(Captain c) => c == null ? RandomTitle : c.preset ? c.name : c.saved ? $"{c.name} (твій)" : $"🎲 {c.name} (не збережений)";

        /// <summary>The list: random, every saved captain, the unsaved one made here (if any).</summary>
        System.Collections.Generic.List<Captain> Options()
        {
            var list = new System.Collections.Generic.List<Captain> { null };
            list.AddRange(CaptainLibrary.All);
            if (temp != null) list.Add(temp);
            return list;
        }

        /// <summary>The builder's answer: the captain to fight (saved: the library's copy; unsaved: kept as the temp one); null — deleted.</summary>
        void Picked(Captain c)
        {
            if (c == null) { captain = null; return; }
            if (!c.saved) temp = c;
            captain = c.saved ? CaptainLibrary.Same(c) ?? c : c;
        }

        /// <summary>Who the chosen captain is (or what "random" means). <paramref name="draw"/> false: only measures.</summary>
        float CaptainText(Rect r, Captain c, bool draw)
        {
            if (c == null)
            {
                var names = new System.Collections.Generic.List<string>();
                foreach (var x in CaptainLibrary.All) names.Add(x.name);
                string t = "Кожен ворожий корабель отримає нового випадкового капітана: осі навколо одного з відомих (" +
                           string.Join(", ", names) + ") або зовсім випадкові, 2–4 вміння, 0–2 звички, вигадане ім'я. Він живе лише один бій. " +
                           "Хто тобі трапився, видно вгорі праворуч, у лозі бою й у підсумку бою. Обери капітана в списку, щоб побачити, чим він відрізняється, " +
                           "або збери свого в конструкторі.";
                float h0 = text.CalcHeight(new GUIContent(t), r.width);
                if (draw) GUI.Label(new Rect(r.x, r.y, r.width, h0), t, text);
                return h0;
            }
            float y = r.y;
            string sketch = $"{c.Sketch(4)}.   Вміння: {c.TricksText()}.   Звички: {c.HabitsText()}.";
            float hs = text.CalcHeight(new GUIContent(sketch), r.width);
            if (draw) GUI.Label(new Rect(r.x, y, r.width, hs), sketch, text);
            y += hs + 6;
            float half = (r.width - 20f) / 2f;
            string a = Bullets(c.Strengths().ToArray()), b = Bullets(c.Weaknesses().ToArray());
            float ha = note.CalcHeight(new GUIContent(a), half), hb = note.CalcHeight(new GUIContent(b), half);
            if (draw)
            {
                GUI.Label(new Rect(r.x, y, half, 22), "Сильні сторони:", sub);
                GUI.Label(new Rect(r.x + half + 20f, y, half, 22), "Слабкості — як його бити:", sub);
                GUI.Label(new Rect(r.x, y + 22, half, ha), a, note);
                GUI.Label(new Rect(r.x + half + 20f, y + 22, half, hb), b, note);
            }
            return y + 22 + Mathf.Max(ha, hb) - r.y;
        }

        const float WeatherRowH = 46f;

        /// <summary>The weather of the next battle: the time of day and the wind (a weather state with its band), random by default.</summary>
        float WeatherRows(Rect r, bool draw)
        {
            var db = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            if (db == null) return 0f;
            var biome = db.battleBiome;
            if (draw)
            {
                float lw = 110f, x = r.x + lw;
                GUI.Label(new Rect(r.x, r.y + 6, lw, 30), "Час доби:", head);
                int n = db.times.Length + 1;
                float bw = (r.width - lw) / n;
                if (GUI.Button(new Rect(x, r.y, bw - 6, 40), "Випадковий", time == null ? smallChosen : small)) time = null;
                for (int i = 0; i < db.times.Length; i++)
                {
                    var t = db.times[i];
                    if (t != null && GUI.Button(new Rect(x + (i + 1) * bw, r.y, bw - 6, 40), t.displayName, t == time ? smallChosen : small)) time = t;
                }
                float y = r.y + WeatherRowH;
                GUI.Label(new Rect(r.x, y + 6, lw, 30), "Вітер:", head);
                var states = new System.Collections.Generic.List<WeatherState>();
                foreach (var st in db.states) if (st != null && (biome == null || biome.Allows(st))) states.Add(st);
                bw = (r.width - lw) / (states.Count + 1);
                Vector2 lim = db.battleWindLimit;
                if (GUI.Button(new Rect(x, y, bw - 6, 40), $"Випадковий\n{lim.x:0.#}–{lim.y:0.#} м/с", state == null ? smallChosen : small)) state = null;
                for (int i = 0; i < states.Count; i++)
                {
                    var st = states[i];
                    if (GUI.Button(new Rect(x + (i + 1) * bw, y, bw - 6, 40), $"{st.displayName}\n{st.windSpeed.x:0.#}–{st.windSpeed.y:0.#} м/с",
                                   st == state ? smallChosen : small)) state = st;
                }
                if (state != null && state.windSpeed.y > lim.y + 0.01f)
                    GUI.Label(new Rect(x, y + 42, r.width - lw, 20),
                        "Бот ще майже не воював при такому вітрі: його знання з боїв — для 4–11 м/с.", note);
            }
            return 2f * WeatherRowH + 18f;
        }

        void OnGUI()
        {
            if (!IsOpen || CaptainBuilderWindow.IsOpen) return;
            Styles();
            GUI.depth = -100;
            float w = Mathf.Min(1040f, Screen.width - 40f);
            float colW = (w - 90f) / 2f, innerW = w - 60f;

            // Measure first: the window grows to what it holds (the character text: its tallest, so it does not jump)
            float colH = Mathf.Max(Column(new Rect(0, 0, colW, 0), "", ref playerIndex, false), Column(new Rect(0, 0, colW, 0), "", ref enemyIndex, false));
            var options = Options();
            int n = options.Count;
            float textH = 0f;
            foreach (var c in options) textH = Mathf.Max(textH, CaptainText(new Rect(0, 0, innerW, 0), c, false));
            float listH = n * 32f;
            float capH = 38f + Mathf.Max(textH, Mathf.Min(listH, 360f)) + 12f;
            float weatherH = WeatherRows(new Rect(0, 0, innerW, 0), false);
            float h = Mathf.Min(70f + colH + 8f + capH + weatherH + 44f + 84f, Screen.height - 40f);

            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var back = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = back;
            GUI.Label(new Rect(box.x, box.y + 14, w, 36), "Вибір кораблів", title);

            float top = box.y + 70f;
            Column(new Rect(box.x + 30, top, colW, 0), "Твій корабель", ref playerIndex);
            Column(new Rect(box.x + 60 + colW, top, colW, 0), "Корабель ворога", ref enemyIndex);

            // The enemy captain: a drop-down (random by default), the builder, a random one; who he is below
            float cy = top + colH + 8f;
            GUI.Label(new Rect(box.x + 30, cy, 200, 32), "Капітан ворога:", head);
            var drop = new Rect(box.x + 200, cy, 340, 32);
            if (GUI.Button(drop, $"{Title(captain)}   ▾", captainListOpen ? chosen : button)) captainListOpen = !captainListOpen;
            if (GUI.Button(new Rect(drop.xMax + 10, cy, 150, 32), "Конструктор…", button))
            {
                captainListOpen = false;
                CaptainBuilderWindow.Open(captain, Picked);
            }
            if (GUI.Button(new Rect(drop.xMax + 170, cy, 170, 32), "🎲 Згенерувати", button))
            {
                captainListOpen = false;
                temp = CaptainLibrary.Random();
                captain = temp;
            }
            var below = new Rect(box.x + 30, cy + 38f, innerW, Mathf.Max(textH, Mathf.Min(listH, 360f)));
            if (captainListOpen)
            {
                float rowsH = Mathf.Min(listH, 360f);
                var view = new Rect(drop.x, below.y, box.xMax - drop.x - 30, rowsH);
                listScroll = GUI.BeginScrollView(view, listScroll, new Rect(0, 0, view.width - 18, listH));
                for (int i = 0; i < n; i++)
                {
                    var c = options[i];
                    var r = new Rect(0, i * 32f, drop.width, 30);
                    if (GUI.Button(r, Title(c), c == captain ? chosen : button)) { captain = c; captainListOpen = false; }
                    if (c != null) GUI.Label(new Rect(drop.width + 12, r.y + 6, view.width - drop.width - 40, 22), c.Sketch(), noteLine);
                }
                GUI.EndScrollView();
            }
            else CaptainText(below, captain, true);

            float my = box.yMax - 120;
            WeatherRows(new Rect(box.x + 30, my - weatherH, innerW, weatherH), true);
            GUI.Label(new Rect(box.x + 30, my, 120, 30), "Бій:", head);
            float mx = box.x + 100, mw = (w - 130f) / Modes.Length;
            for (int i = 0; i < Modes.Length; i++)
                if (GUI.Button(new Rect(mx + i * mw, my, mw - 8, 32), Modes[i].label, Modes[i].mode == mode ? chosen : button))
                    mode = Modes[i].mode;

            if (GUI.Button(new Rect(box.x + w / 2 - 120, box.yMax - 64, 240, 44), "В бій!  (Enter)", go)) Apply();
            GUI.Label(new Rect(box.x + 30, box.yMax - 26, w - 60, 20),
                chosenOnce ? "F4 — знову це вікно · Esc — повернутись до бою" : "F4 — знову це вікно під час гри", note);
        }
    }
}
