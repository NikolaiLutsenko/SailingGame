using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Weather;
using SailingGame.Wind;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// The new battle window at the start of the game (Game scene: every ship of the game is built into it, inactive):
    /// your ship and the enemy's (drop-downs), the enemy captain, the map (its minimap and seed), the time of day (a
    /// 24-hour dial), the wind (a scale of weather states) and the kind of battle. The game waits while it is open; F4
    /// opens it again (a new battle). Swaps the player's ship for the camera, the battle, the wind streaks;
    /// enemies and the ally come from the chosen type's AI copies. See MECHANICS.md → M11.3, M17.4, M19.4.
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
        bool chosenOnce;

        static readonly (BattleManager.BattleMode mode, string label, string note)[] Modes =
        {
            (BattleManager.BattleMode.Duel, "Дуель 1 на 1", "Один ворог за 550 м."),
            (BattleManager.BattleMode.OneVsTwo, "1 проти 2", "Два вороги обраного типу."),
            (BattleManager.BattleMode.TwoVsTwo, "2 на 2", "Союзник — того ж типу, що й твій корабель."),
            (BattleManager.BattleMode.TargetPractice, "Стрільби", "Манекен замість ворога; погода не міняється."),
        };

        // ------------------------------------------------------------------ layout (unscaled; the whole window scales to fit the screen)

        const float W = 1120f, Pad = 24f, MapW = 340f, LabelW = 180f, RowH = 34f, PanelH = 300f, Gap = 16f;
        const float DialR = 84f, CenterR = 0.56f;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        static readonly Color PanelBack = new Color(0.10f, 0.11f, 0.14f, 1f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);

        GUIStyle title, head, sub, text, note, noteLine, noteCenter, button, chosen, go, small, smallChosen, dialLabel, dialGold, dialCenter, dialCenterGold,
            dialLeft, beaufort, field, popupRow, popupRowOn, popupRowNote, textCenter, headCenter;

        // ------------------------------------------------------------------ drop-downs

        enum Drop { None, Player, Enemy, Captain }
        Drop drop;
        /// <summary>Where the open list was drawn last (clicks are taken before anything else is drawn).</summary>
        Rect popupRect;
        float popupScroll;
        int popupCount;
        const float PopupRowH = 32f, PopupMaxH = 360f;

        // ------------------------------------------------------------------ the map

        Texture2D minimap;
        Color32[] shownPixels;
        string seedText = "";
        bool seedDirty, seedFocused, commitSeedNow;
        float seedEditedAt;

        // ------------------------------------------------------------------ dials

        Texture2D dayRing, windScale, disc;
        float ringRise = -1f, ringSet = -1f;
        WeatherState[] windStates;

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
            bool enter = kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame;
            if (!IsOpen && kb.f4Key.wasPressedThisFrame && !StatsWindow.IsOpen) Open();
            else if (IsOpen && CaptainBuilderWindow.IsOpen) { if (kb.escapeKey.wasPressedThisFrame) CaptainBuilderWindow.Close(); }
            else if (IsOpen && drop != Drop.None) { if (kb.escapeKey.wasPressedThisFrame) drop = Drop.None; }
            else if (IsOpen && enter) { if (seedFocused) commitSeedNow = true; else Apply(); }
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
            SailingGame.Core.GameTime.Hold(this);
            drop = Drop.None;
            seedDirty = false;
            if (IslandMap.Instance != null) IslandMap.Instance.EnsureNext();
        }

        void Close()
        {
            IsOpen = false;
            drop = Drop.None;
            SailingGame.Core.GameTime.Release(this);
        }

        void SetPlayerActive(int i, bool on)
        {
            if (i < 0 || i >= ships.Length || ships[i].player == null) return;
            ships[i].player.gameObject.SetActive(on);
        }

        /// <summary>
        /// The battle with what is chosen now, without a click (IslandViewCapture's -captureIslands). False while the
        /// map is still being made.
        /// </summary>
        public bool StartNow()
        {
            if (!IsOpen) return true;
            if (!MapReady) return false;
            Apply();
            return !IsOpen;
        }

        /// <summary>The chosen ships into the battle; a new battle starts.</summary>
        void Apply()
        {
            if (ships.Length == 0 || battle == null) { Close(); return; }
            CommitSeed();
            if (!MapReady) return;   // the battle starts only on a finished map (the button waits too)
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
            var islands = IslandMap.Instance;
            if (islands != null) islands.UseNext();   // the battle is fought on the map shown here

            Close();
            chosenOnce = true;
            Debug.Log($"[Ships] you: {me.title}, enemy: {foe.title}, {mode}, captain: {(captain != null ? captain.name : "random")}, " +
                      $"time: {(time != null ? time.displayName : "random")}, wind: {(state != null ? state.displayName : "random")}, " +
                      $"map seed: {(islands != null ? islands.NextSeed.ToString() : "none")}");
            battle.Begin(mode);
        }

        /// <summary>The next map is made (or there are no islands, or making it failed: then the battle goes without it).</summary>
        static bool MapReady
        {
            get
            {
                var islands = IslandMap.Instance;
                return islands == null || islands.NextMap != null || islands.NextFailed;
            }
        }

        // ------------------------------------------------------------------ styles and pictures

        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            title.normal.textColor = new Color(0.95f, 0.9f, 0.78f);
            head = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            head.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            text = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
            text.normal.textColor = new Color(0.85f, 0.85f, 0.85f);
            sub = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
            sub.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            note = new GUIStyle(text) { fontSize = 13 };
            note.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
            noteLine = new GUIStyle(note) { wordWrap = false, clipping = TextClipping.Clip };
            button = new GUIStyle(GUI.skin.button) { fontSize = 16, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(12, 8, 6, 6) };
            chosen = new GUIStyle(button) { fontStyle = FontStyle.Bold };
            chosen.normal.textColor = chosen.hover.textColor = Gold;
            chosen.normal.background = chosen.hover.background = Tex(new Color(0.32f, 0.24f, 0.1f, 1f));
            go = new GUIStyle(GUI.skin.button) { fontSize = 22, fontStyle = FontStyle.Bold };
            small = new GUIStyle(button) { fontSize = 14, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(4, 4, 2, 2) };
            smallChosen = new GUIStyle(chosen) { fontSize = 14, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(4, 4, 2, 2) };
            dialLabel = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Overflow };
            dialLabel.normal.textColor = new Color(0.85f, 0.85f, 0.85f);
            dialCenter = new GUIStyle(dialLabel) { fontSize = 14, fontStyle = FontStyle.Bold };
            field = new GUIStyle(GUI.skin.textField) { fontSize = 16, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(8, 8, 4, 4) };
            popupRow = new GUIStyle(GUI.skin.label) { fontSize = 16, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(12, 8, 0, 0), clipping = TextClipping.Clip, wordWrap = false };
            popupRow.normal.textColor = new Color(0.9f, 0.9f, 0.9f);
            popupRowOn = new GUIStyle(popupRow) { fontStyle = FontStyle.Bold };
            popupRowOn.normal.textColor = Gold;
            popupRowNote = new GUIStyle(noteLine) { alignment = TextAnchor.MiddleLeft };
            noteCenter = new GUIStyle(noteLine) { alignment = TextAnchor.MiddleCenter };
            dialGold = new GUIStyle(dialLabel) { fontStyle = FontStyle.Bold };
            dialGold.normal.textColor = Gold;
            dialCenterGold = new GUIStyle(dialCenter);
            dialCenterGold.normal.textColor = Gold;
            dialLeft = new GUIStyle(dialLabel) { alignment = TextAnchor.MiddleLeft };
            beaufort = new GUIStyle(dialLabel) { fontStyle = FontStyle.Bold };
            beaufort.normal.textColor = new Color(0.08f, 0.08f, 0.1f);
            textCenter = new GUIStyle(text) { alignment = TextAnchor.MiddleCenter };
            headCenter = new GUIStyle(head) { alignment = TextAnchor.MiddleCenter };
            disc = DialArt.Disc();
        }

        static Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c); t.Apply();
            return t;
        }

        static void Fill(Rect r, Color c)
        {
            var back = GUI.color; GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = back;
        }

        void Dot(Vector2 at, float radius, Color c)
        {
            var back = GUI.color; GUI.color = c;
            GUI.DrawTexture(new Rect(at.x - radius, at.y - radius, 2f * radius, 2f * radius), disc);
            GUI.color = back;
        }

        /// <summary>A line from <paramref name="a"/> to <paramref name="b"/> (the dials' hands).</summary>
        static void Line(Vector2 a, Vector2 b, float width, Color c)
        {
            var d = b - a;
            var m = GUI.matrix;
            // (GUIUtility.RotateAroundPivot puts the pivot wrong under a scaled GUI.matrix)
            GUI.matrix = m * Matrix4x4.TRS(a, Quaternion.Euler(0f, 0f, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg), Vector3.one) * Matrix4x4.Translate(-a);
            Fill(new Rect(a.x, a.y - width * 0.5f, d.magnitude, width), c);
            GUI.matrix = m;
        }

        /// <summary>A label beside a point outside a dial: to the left of it on the left side, to the right on the right side.</summary>
        static void SideLabel(Vector2 at, Vector2 dir, string s, GUIStyle style)
        {
            const float w = 110f, h = 36f;
            var keep = style.alignment;
            style.alignment = dir.x < -0.3f ? TextAnchor.MiddleRight : dir.x > 0.3f ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            float x = dir.x < -0.3f ? at.x - w : dir.x > 0.3f ? at.x : at.x - w * 0.5f;
            float y = dir.y < -0.3f && Mathf.Abs(dir.x) <= 0.3f ? at.y - h : dir.y > 0.3f && Mathf.Abs(dir.x) <= 0.3f ? at.y : at.y - h * 0.5f;
            GUI.Label(new Rect(x, y, w, h), s, style);
            style.alignment = keep;
        }

        // ------------------------------------------------------------------ text helpers

        string Stats(Entry e)
        {
            if (e.player == null) return "";
            var d = e.player.GetComponent<ShipDamage>();
            var c = e.player.GetComponent<ShipCannons>();
            int guns = c != null ? c.cannons.Length : 0;
            return $"{guns} гармат · екіпаж {(d != null ? d.crewMax : 0)} · корпус {(d != null ? d.hullHPMax : 0):F0} HP";
        }

        const string RandomTitle = "Випадковий";

        static string Bullets(string[] lines) => lines == null ? "" : "• " + string.Join("\n• ", lines);

        static string Title(Captain c) => c == null ? RandomTitle : c.preset ? c.name : c.saved ? $"{c.name} (твій)" : $"{c.name} (не збережений)";

        /// <summary>The list: random, every saved captain, the unsaved one made here (if any).</summary>
        List<Captain> Options()
        {
            var list = new List<Captain> { null };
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
                var names = new List<string>();
                foreach (var x in CaptainLibrary.All) names.Add(x.name);
                string t = "Кожен ворожий корабель отримає нового випадкового капітана: осі навколо одного з відомих (" +
                           string.Join(", ", names) + ") або зовсім випадкові, 2–4 вміння, 0–2 звички, вигадане ім'я. Він живе лише один бій. " +
                           "Хто тобі трапився, видно вгорі праворуч, у лозі бою й у підсумку бою.";
                float h0 = note.CalcHeight(new GUIContent(t), r.width);
                if (draw) GUI.Label(new Rect(r.x, r.y, r.width, h0), t, note);
                return h0;
            }
            float y = r.y;
            string sketch = $"{c.Sketch(4)}.   Вміння: {c.TricksText()}.   Звички: {c.HabitsText()}.";
            float hs = note.CalcHeight(new GUIContent(sketch), r.width);
            if (draw) GUI.Label(new Rect(r.x, y, r.width, hs), sketch, note);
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

        // ------------------------------------------------------------------ drop-downs

        /// <summary>A drop-down button; a click opens (or closes) its list.</summary>
        void DropButton(Rect r, Drop which, string label)
        {
            if (GUI.Button(r, label, drop == which ? chosen : button))
            {
                drop = drop == which ? Drop.None : which;
                popupScroll = 0f;
                GUI.FocusControl(null);
            }
            // the arrow on the right
            GUI.Label(new Rect(r.xMax - 30, r.y, 24, r.height), drop == which ? "▴" : "▾", head);
        }

        /// <summary>Clicks on an open list come first (it is drawn last, on top): pick a row, or close it on a click anywhere else.</summary>
        void PopupInput()
        {
            if (drop == Drop.None) return;
            var ev = Event.current;
            if (ev.type == EventType.ScrollWheel && popupRect.Contains(ev.mousePosition))
            {
                popupScroll = Mathf.Clamp(popupScroll + ev.delta.y * 12f, 0f, Mathf.Max(0f, popupCount * PopupRowH - popupRect.height));
                ev.Use();
            }
            else if (ev.type == EventType.MouseDown)
            {
                if (popupRect.Contains(ev.mousePosition))
                {
                    int i = Mathf.FloorToInt((ev.mousePosition.y - popupRect.y + popupScroll) / PopupRowH);
                    if (i >= 0 && i < popupCount) PickRow(i);
                }
                drop = Drop.None;
                ev.Use();
            }
        }

        void PickRow(int i)
        {
            switch (drop)
            {
                case Drop.Player: playerIndex = i; break;
                case Drop.Enemy: enemyIndex = i; break;
                case Drop.Captain: var o = Options(); if (i < o.Count) captain = o[i]; break;
            }
        }

        /// <summary>The open list, under its button.</summary>
        void PopupDraw(Rect under)
        {
            var rows = new List<(string name, string extra, bool on)>();
            switch (drop)
            {
                case Drop.Player:
                case Drop.Enemy:
                    for (int i = 0; i < ships.Length; i++)
                        rows.Add((ships[i].title, Stats(ships[i]), i == (drop == Drop.Player ? playerIndex : enemyIndex)));
                    break;
                case Drop.Captain:
                    foreach (var c in Options()) rows.Add((Title(c), c != null ? c.Sketch() : "новий на кожен бій", c == captain));
                    break;
            }
            popupCount = rows.Count;
            float h = Mathf.Min(rows.Count * PopupRowH, PopupMaxH);
            popupRect = new Rect(under.x, under.yMax + 2f, under.width, h);
            popupScroll = Mathf.Clamp(popupScroll, 0f, Mathf.Max(0f, rows.Count * PopupRowH - h));
            Fill(new Rect(popupRect.x - 1, popupRect.y - 1, popupRect.width + 2, popupRect.height + 2), new Color(0.55f, 0.48f, 0.32f, 1f));
            Fill(popupRect, new Color(0.13f, 0.14f, 0.17f, 1f));
            GUI.BeginGroup(popupRect);
            var mouse = Event.current.mousePosition;
            // the name column as wide as the longest name (bold, as the chosen row is drawn), the rest for the note
            float nameW = 0f;
            foreach (var row in rows) nameW = Mathf.Max(nameW, popupRowOn.CalcSize(new GUIContent(row.name)).x);
            nameW = Mathf.Min(nameW + 8f, popupRect.width * 0.6f);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = new Rect(0, i * PopupRowH - popupScroll, popupRect.width, PopupRowH);
                if (r.yMax < 0 || r.y > h) continue;
                if (rows[i].on) Fill(r, new Color(0.32f, 0.24f, 0.1f, 1f));
                else if (r.Contains(mouse)) Fill(r, new Color(0.22f, 0.23f, 0.27f, 1f));
                GUI.Label(new Rect(r.x, r.y, nameW, r.height), rows[i].name, rows[i].on ? popupRowOn : popupRow);
                GUI.Label(new Rect(r.x + nameW + 8, r.y, r.width - nameW - 16, r.height), rows[i].extra, popupRowNote);
            }
            GUI.EndGroup();
            if (rows.Count * PopupRowH > h)   // a scroll hint on the right
            {
                float bar = h * h / (rows.Count * PopupRowH), at = popupScroll / (rows.Count * PopupRowH) * h;
                Fill(new Rect(popupRect.xMax - 5, popupRect.y + at, 3, bar), new Color(1f, 1f, 1f, 0.3f));
            }
        }

        // ------------------------------------------------------------------ the map

        /// <summary>The typed seed goes to the map maker (after a pause in typing, on Enter, or on «В бій!»).</summary>
        void CommitSeed()
        {
            var islands = IslandMap.Instance;
            if (!seedDirty || islands == null) return;
            seedDirty = false;
            if (int.TryParse(seedText.Trim(), out int s) && s != 0)
            {
                if (s != islands.NextSeed) islands.SetNextSeed(s);
            }
            else seedText = islands.NextSeed.ToString();   // empty or not a number: back to the map shown
        }

        void MapPanel(Rect r)
        {
            GUI.Label(new Rect(r.x, r.y, r.width, 28), "Мапа бою", head);
            var img = new Rect(r.x, r.y + 32, r.width, r.width);
            var islands = IslandMap.Instance;
            if (islands == null)
            {
                Fill(img, PanelBack);
                GUI.Label(new Rect(img.x + 16, img.y, img.width - 32, img.height),
                    "У сцені немає островів: перезбери сцену (SailingGame → Create Game Scene).", textCenter);
                return;
            }

            // the picture: made on the map's worker thread, here only copied into a texture
            var px = islands.NextMinimap;
            if (px != null && px != shownPixels && Event.current.type == EventType.Layout)
            {
                if (minimap == null)
                    minimap = new Texture2D(IslandMap.MinimapSize, IslandMap.MinimapSize, TextureFormat.RGBA32, false)
                    { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
                minimap.SetPixels32(px);
                minimap.Apply(false, false);
                shownPixels = px;
            }
            bool ready = px != null && px == shownPixels;
            if (!seedDirty && !seedFocused && seedText != islands.NextSeed.ToString()) seedText = islands.NextSeed.ToString();

            Fill(new Rect(img.x - 1, img.y - 1, img.width + 2, img.height + 2), new Color(0.55f, 0.48f, 0.32f, 1f));
            if (minimap != null)
            {
                var back = GUI.color;
                if (!ready) GUI.color = new Color(0.45f, 0.45f, 0.45f, 1f);
                GUI.DrawTexture(img, minimap, ScaleMode.StretchToFill, false);
                GUI.color = back;
            }
            else Fill(img, PanelBack);
            if (!ready)
                GUI.Label(img, islands.NextFailed ? "Мапа не вийшла (див. Console)" : "Малюю мапу…", headCenter);
            else
            {
                // north and the scale: the map is 14 km (v6); the battle starts in open water (M19.1)
                GUI.Label(new Rect(img.xMax - 34, img.y + 4, 30, 20), "N ▲", dialGold);
                int barKm = islands.NextMap.size > 10000f ? 3 : 1;
                float bar = img.width / (islands.NextMap.size / 1000f) * barKm;
                Fill(new Rect(img.x + 10, img.yMax - 14, bar, 3), new Color(1f, 1f, 1f, 0.85f));
                GUI.Label(new Rect(img.x + 10, img.yMax - 34, 80, 20), barKm + " км", dialLeft);
            }

            // the seed: type or paste someone's seed; the dice — a new random map; copy — to share it
            float y = img.yMax + 10;
            GUI.Label(new Rect(r.x, y, 50, 32), "Seed", sub);
            GUI.SetNextControlName("seed");
            string typed = GUI.TextField(new Rect(r.x + 50, y, 150, 32), seedText, 11, field);
            if (typed != seedText)
            {
                var clean = new System.Text.StringBuilder();
                foreach (char ch in typed) if (char.IsDigit(ch) || (ch == '-' && clean.Length == 0)) clean.Append(ch);
                seedText = clean.ToString();
                seedDirty = true;
                seedEditedAt = Time.realtimeSinceStartup;
            }
            seedFocused = GUI.GetNameOfFocusedControl() == "seed";
            if (seedDirty && (commitSeedNow || Time.realtimeSinceStartup - seedEditedAt > 0.7f) && Event.current.type == EventType.Layout)
            {
                if (commitSeedNow) GUI.FocusControl(null);
                commitSeedNow = false;
                CommitSeed();
            }
            if (GUI.Button(new Rect(r.x + 206, y, 60, 32), "Нова", small))
            {
                GUI.FocusControl(null);
                seedDirty = false;
                islands.SetNextSeed(0);
            }
            if (GUI.Button(new Rect(r.x + 272, y, r.width - 272, 32), "Копія", small))
                GUIUtility.systemCopyBuffer = islands.NextSeed.ToString();
            y += 38;
            var map = islands.NextMap;
            string info = map != null ? $"Тема: {ThemeName(map.theme)} · островів: {map.islands.Count} · генератор v{map.version}" : " ";
            GUI.Label(new Rect(r.x, y, r.width, 20), info, noteLine);
            GUI.Label(new Rect(r.x, y + 20, r.width, 20), "Свій seed — встав у поле; «Копія» — щоб поділитись.", noteLine);
        }

        static string ThemeName(SailingGame.MapGen.MapTheme t) => t switch
        {
            SailingGame.MapGen.MapTheme.SandyCays => "піщані острови",
            SailingGame.MapGen.MapTheme.SandForest => "пісок і ліс",
            SailingGame.MapGen.MapTheme.ForestMountains => "ліс і гори",
            _ => "змішана",
        };

        // ------------------------------------------------------------------ the time of day: a 24-hour dial

        void TimeDial(Rect panel, WeatherDatabase db)
        {
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Час доби", head);
            if (db == null) { GUI.Label(new Rect(panel.x + 14, panel.y + 40, panel.width - 28, 40), "Немає бази погоди.", note); return; }
            var biome = db.battleBiome;
            float rise = 6f, set = 18f;
            if (biome != null) SunPosition.Daylight(biome.latitude, biome.solarDeclination, out rise, out set);
            if (dayRing == null || rise != ringRise || set != ringSet) { dayRing = DialArt.DayRing(rise, set); ringRise = rise; ringSet = set; }

            var c = new Vector2(panel.center.x, panel.y + 40 + 26 + DialR);
            GUI.DrawTexture(new Rect(c.x - DialR, c.y - DialR, 2 * DialR, 2 * DialR), dayRing);
            var ev = Event.current;
            float mid = DialR * (DialArt.RingIn + DialArt.RingOut) * 0.5f;
            int hover = -1;
            Vector2 m = ev.mousePosition - c;
            bool onRing = m.magnitude > DialR * DialArt.RingIn - 10f && m.magnitude < DialR + 12f;
            float best = 22f;   // degrees: how near a click on the ring must be to a time
            for (int i = 0; i < db.times.Length; i++)
            {
                if (db.times[i] == null || !onRing) continue;
                float da = Mathf.Abs(Mathf.DeltaAngle(DialArt.AngleOf(m), DialArt.HourAngle(SunPosition.BaseHour(biome, db.times[i]))));
                if (da < best) { best = da; hover = i; }
            }
            bool centerHover = m.magnitude < DialR * CenterR;
            if (ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (hover >= 0) { time = db.times[hover]; ev.Use(); }
                else if (centerHover) { time = null; ev.Use(); }
            }

            // the hand to the chosen time
            if (time != null)
            {
                var d = DialArt.Dir(DialArt.HourAngle(SunPosition.BaseHour(biome, time)));
                Line(c + d * DialR * CenterR, c + d * (mid - 8f), 3f, Gold);
            }
            // the center: random
            Dot(c, DialR * CenterR, time == null ? new Color(0.32f, 0.24f, 0.1f, 1f) : centerHover ? new Color(0.22f, 0.23f, 0.27f) : new Color(0.16f, 0.17f, 0.2f));
            GUI.Label(new Rect(c.x - 40, c.y - 12, 80, 24), "Випадково", time == null ? dialCenterGold : dialCenter);

            // the times of the base: dots on the ring where the sun is at that time, names outside
            for (int i = 0; i < db.times.Length; i++)
            {
                var t = db.times[i];
                if (t == null) continue;
                float hour = SunPosition.BaseHour(biome, t);
                var d = DialArt.Dir(DialArt.HourAngle(hour));
                bool on = t == time;
                var at = c + d * mid;
                Dot(at, on ? 11f : hover == i ? 10f : 8f, new Color(0f, 0f, 0f, 0.6f));
                Dot(at, on ? 9f : hover == i ? 8f : 6f, on ? Gold : hover == i ? Color.white : new Color(1f, 0.95f, 0.8f));
                SideLabel(c + d * (DialR + 10f), d, $"{t.displayName}\n{SunPosition.Clock(hour)}", on ? dialGold : dialLabel);
            }

            string s = time == null ? "Час доби випадковий." : $"{time.displayName}: сонце о {SunPosition.Clock(SunPosition.BaseHour(biome, time))} (сонячний час).";
            GUI.Label(new Rect(panel.x + 14, panel.yMax - 46, panel.width - 28, 40), s + "\nТицни точку на колі або центр.", note);
        }

        // ------------------------------------------------------------------ the wind: a scale of weather states

        static readonly Color[] WindStops =
        {
            new Color(0.55f, 0.78f, 0.95f), new Color(0.45f, 0.82f, 0.62f), new Color(0.93f, 0.85f, 0.38f),
            new Color(0.95f, 0.58f, 0.27f), new Color(0.86f, 0.32f, 0.26f), new Color(0.62f, 0.27f, 0.58f),
        };

        static Color WindColour(float t)
        {
            float f = Mathf.Clamp01(t) * (WindStops.Length - 1);
            int i = Mathf.Min(WindStops.Length - 2, (int)f);
            return Color.Lerp(WindStops[i], WindStops[i + 1], f - i);
        }

        /// <summary>Scale position (segment units) of a wind speed among the states' bands.</summary>
        static float WindUnits(WeatherState[] st, float v)
        {
            for (int i = 0; i < st.Length; i++)
                if (v <= st[i].windSpeed.y || i == st.Length - 1)
                    return i + Mathf.Clamp01((v - st[i].windSpeed.x) / Mathf.Max(0.01f, st[i].windSpeed.y - st[i].windSpeed.x));
            return 0f;
        }

        void WindDial(Rect panel, WeatherDatabase db)
        {
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Вітер", head);
            if (db == null) return;
            var biome = db.battleBiome;
            var list = new List<WeatherState>();
            foreach (var st in db.states) if (st != null && (biome == null || biome.Allows(st))) list.Add(st);
            if (list.Count == 0) return;
            var states = list.ToArray();
            int k = states.Length;
            Vector2 lim = db.battleWindLimit;
            if (windScale == null || windStates == null || windStates.Length != k || !System.Linq.Enumerable.SequenceEqual(windStates, states))
            {
                var cols = new Color[k];
                for (int i = 0; i < k; i++) cols[i] = WindColour(k > 1 ? i / (k - 1f) : 0f);
                windScale = DialArt.WindScale(cols, WindUnits(states, lim.x), WindUnits(states, lim.y));
                windStates = states;
            }

            var c = new Vector2(panel.center.x, panel.y + 40 + 26 + DialR);
            GUI.DrawTexture(new Rect(c.x - DialR, c.y - DialR, 2 * DialR, 2 * DialR), windScale);
            float seg = DialArt.WindSweep / k, start = -DialArt.WindSweep * 0.5f;
            float mid = DialR * (DialArt.RingIn + DialArt.RingOut) * 0.5f;

            var ev = Event.current;
            Vector2 m = ev.mousePosition - c;
            int hover = -1;
            if (m.magnitude > DialR * DialArt.RingIn - 10f && m.magnitude < DialR + 12f)
            {
                float s = Mathf.Repeat(DialArt.AngleOf(m) - start, 360f);
                if (s <= DialArt.WindSweep) hover = Mathf.Min(k - 1, (int)(s / seg));
            }
            bool centerHover = m.magnitude < DialR * CenterR;
            if (ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (hover >= 0) { state = states[hover]; ev.Use(); }
                else if (centerHover) { state = null; ev.Use(); }
            }

            // the hand to the chosen state
            int chosenAt = System.Array.IndexOf(states, state);
            if (chosenAt >= 0)
            {
                var d = DialArt.Dir(start + (chosenAt + 0.5f) * seg);
                Line(c + d * DialR * CenterR, c + d * (DialR * DialArt.RingIn - 10f), 3f, Gold);
            }
            Dot(c, DialR * CenterR, state == null ? new Color(0.32f, 0.24f, 0.1f, 1f) : centerHover ? new Color(0.22f, 0.23f, 0.27f) : new Color(0.16f, 0.17f, 0.2f));
            GUI.Label(new Rect(c.x - 40, c.y - 20, 80, 24), "Випадково", state == null ? dialCenterGold : dialCenter);
            GUI.Label(new Rect(c.x - 40, c.y + 2, 80, 20), $"{lim.x:0.#}–{lim.y:0.#} м/с", noteCenter);

            for (int i = 0; i < k; i++)
            {
                var st = states[i];
                var d = DialArt.Dir(start + (i + 0.5f) * seg);
                bool on = st == state;
                // the Beaufort number on the segment
                var at = c + d * mid;
                if (on || hover == i) { Dot(at, 12f, new Color(0f, 0f, 0f, 0.55f)); Dot(at, 10f, on ? Gold : Color.white); }
                GUI.Label(new Rect(at.x - 15, at.y - 10, 30, 20), st.beaufort.ToString(), beaufort);
                SideLabel(c + d * (DialR + 10f), d, $"{st.displayName}\n{st.windSpeed.x:0.#}–{st.windSpeed.y:0.#}", on ? dialGold : dialLabel);
            }

            string text0 = state == null
                ? $"Випадковий: {lim.x:0.#}–{lim.y:0.#} м/с (біла дуга)."
                : $"{state.displayName}: {state.windSpeed.x:0.#}–{state.windSpeed.y:0.#} м/с.";
            if (state != null && state.windSpeed.y > lim.y + 0.01f) text0 += "\nБот майже не воював при такому вітрі.";
            else text0 += "\nЦифри — бали Бофорта; напрям випадковий.";
            GUI.Label(new Rect(panel.x + 14, panel.yMax - 46, panel.width - 28, 40), text0, note);
        }

        // ------------------------------------------------------------------ the battle: kind and start

        void BattlePanel(Rect panel)
        {
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Бій", head);
            float bw = (panel.width - 28 - 8) / 2f;
            for (int i = 0; i < Modes.Length; i++)
            {
                var r = new Rect(panel.x + 14 + (i % 2) * (bw + 8), panel.y + 40 + (i / 2) * 40, bw, 34);
                if (GUI.Button(r, Modes[i].label, Modes[i].mode == mode ? smallChosen : small)) mode = Modes[i].mode;
            }
            string modeNote = "";
            foreach (var x in Modes) if (x.mode == mode) modeNote = x.note;
            GUI.Label(new Rect(panel.x + 14, panel.y + 122, panel.width - 28, 40), modeNote, note);

            bool ready = MapReady && !seedDirty;
            var was = GUI.enabled;
            GUI.enabled = ready;
            if (GUI.Button(new Rect(panel.x + 14, panel.yMax - 106, panel.width - 28, 56), ready ? "В бій!" : "Мапа малюється…", go)) Apply();
            GUI.enabled = was;
            GUI.Label(new Rect(panel.x + 14, panel.yMax - 44, panel.width - 28, 40),
                chosenOnce ? "F4 — знову це вікно\nEsc — назад до бою" : "F4 — знову це вікно під час гри", note);
        }

        // ------------------------------------------------------------------ the window

        void OnGUI()
        {
            if (!IsOpen || CaptainBuilderWindow.IsOpen) return;
            Styles();
            GUI.depth = -100;

            // Measure first: the window grows to what it holds (the captain text: its tallest, so it does not jump)
            float leftW = W - 2 * Pad - Gap - MapW, valueW = leftW - LabelW;
            float shipNoteH = 0f;
            foreach (var e in ships)
                if (!string.IsNullOrEmpty(e.note)) shipNoteH = Mathf.Max(shipNoteH, note.CalcHeight(new GUIContent(e.note), valueW));
            float shipH = RowH + 20f + shipNoteH;
            var options = Options();
            float capTextH = 0f;
            foreach (var c in options) capTextH = Mathf.Max(capTextH, CaptainText(new Rect(0, 0, leftW, 0), c, false));
            float leftH = 2f * (shipH + 14f) + RowH + 10f + capTextH;
            float mapH = 32f + MapW + 10f + 38f + 40f;
            float topH = Mathf.Max(leftH, mapH);
            float H = 62f + topH + Gap + PanelH + Pad;

            // Scale the whole window down on small screens
            float scale = Mathf.Min(1f, (Screen.width - 20f) / W, (Screen.height - 20f) / H);
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - W * scale) * 0.5f, (Screen.height - H * scale) * 0.5f, 0f), Quaternion.identity, new Vector3(scale, scale, 1f));

            PopupInput();   // an open list takes its clicks before the controls under it

            var box = new Rect(0, 0, W, H);
            Fill(box, Back);
            GUI.Label(new Rect(0, 14, W, 36), "Новий бій", title);

            // Left: the ships and the enemy captain
            float x = Pad, y = 62f;
            Rect playerDrop = new Rect(x + LabelW, y, valueW, RowH);
            GUI.Label(new Rect(x, y, LabelW, RowH), "Твій корабель", head);
            if (ships.Length > 0)
            {
                var me = ships[Mathf.Clamp(playerIndex, 0, ships.Length - 1)];
                DropButton(playerDrop, Drop.Player, me.title);
                GUI.Label(new Rect(x + LabelW + 4, y + RowH + 2, valueW, 18), Stats(me), noteLine);
                if (!string.IsNullOrEmpty(me.note)) GUI.Label(new Rect(x + LabelW + 4, y + RowH + 20, valueW - 4, shipNoteH), me.note, note);
            }
            y += shipH + 14f;
            Rect enemyDrop = new Rect(x + LabelW, y, valueW, RowH);
            GUI.Label(new Rect(x, y, LabelW, RowH), "Корабель ворога", head);
            if (ships.Length > 0)
            {
                var foe = ships[Mathf.Clamp(enemyIndex, 0, ships.Length - 1)];
                DropButton(enemyDrop, Drop.Enemy, foe.title);
                GUI.Label(new Rect(x + LabelW + 4, y + RowH + 2, valueW, 18), Stats(foe), noteLine);
                if (!string.IsNullOrEmpty(foe.note)) GUI.Label(new Rect(x + LabelW + 4, y + RowH + 20, valueW - 4, shipNoteH), foe.note, note);
            }
            y += shipH + 14f;
            GUI.Label(new Rect(x, y, LabelW, RowH), "Капітан ворога", head);
            float capDropW = valueW - 8 - 130 - 8 - 110;
            Rect capDrop = new Rect(x + LabelW, y, capDropW, RowH);
            DropButton(capDrop, Drop.Captain, Title(captain));
            if (GUI.Button(new Rect(capDrop.xMax + 8, y, 130, RowH), "Конструктор…", small))
            {
                drop = Drop.None;
                CaptainBuilderWindow.Open(captain, Picked);
            }
            if (GUI.Button(new Rect(capDrop.xMax + 146, y, 110, RowH), "Новий", small))
            {
                drop = Drop.None;
                temp = CaptainLibrary.Random();
                captain = temp;
            }
            CaptainText(new Rect(x, y + RowH + 10f, leftW, capTextH), captain, true);

            // Right: the map
            MapPanel(new Rect(W - Pad - MapW, 62f, MapW, mapH));

            // Bottom: the time of day, the wind, the battle
            float py = 62f + topH + Gap, pw = (W - 2 * Pad - 2 * Gap) / 3f;
            var db = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            var p1 = new Rect(Pad, py, pw, PanelH);
            var p2 = new Rect(Pad + pw + Gap, py, pw, PanelH);
            var p3 = new Rect(Pad + 2 * (pw + Gap), py, pw, PanelH);
            Fill(p1, PanelBack); Fill(p2, PanelBack); Fill(p3, PanelBack);
            TimeDial(p1, db);
            WindDial(p2, db);
            BattlePanel(p3);

            // The open list on top of everything
            if (drop == Drop.Player) PopupDraw(playerDrop);
            else if (drop == Drop.Enemy) PopupDraw(enemyDrop);
            else if (drop == Drop.Captain) PopupDraw(new Rect(capDrop.x, capDrop.y, valueW, capDrop.height));

            GUI.matrix = oldMatrix;
        }
    }
}
