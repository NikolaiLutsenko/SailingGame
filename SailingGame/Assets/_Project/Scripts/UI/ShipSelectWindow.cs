using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Weather;
using SailingGame.Wind;
using SailingGame.World;
using SailingGame.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// The new battle window at the start of the game (Game scene: every ship of the game is built into it, inactive):
    /// your ship and the enemy's (drop-downs), the enemy captain, the map (its minimap and seed), the time of day (a
    /// 24-hour dial), the weather (a ring: clouds above, wind below) and the kind of battle. The game waits while it is open; F4
    /// opens it again (a new battle). Swaps the player's ship for the camera and the battle;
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

        /// <summary>The chosen ship grounds on the shoals (its draft is ShipCollisions.deepDraft or more).</summary>
        bool PlayerDrawsDeep()
        {
            if (ships.Length == 0) return false;
            var me = ships[Mathf.Clamp(playerIndex, 0, ships.Length - 1)];
            var hull = me != null && me.player != null ? me.player.GetComponent<ShipHull>() : null;
            float deep = ShipCollisions.Instance != null ? ShipCollisions.Instance.deepDraft : 5f;
            return hull != null && hull.Draft >= deep;
        }
        public BattleManager battle;
        public ShipCamera shipCamera;
        public int playerIndex, enemyIndex;
        /// <summary>The enemy captain for the next battle: null = a new random one for each enemy (the default), else this one (saved or generated).</summary>
        Captain captain;
        /// <summary>A captain generated here or sent from the builder without saving: listed until the game closes.</summary>
        Captain temp;
        /// <summary>The time of day, the wind and the clouds of the next battle (null = random, the default). MECHANICS.md M17.4.</summary>
        readonly WeatherDials dials = new WeatherDials();

        public static bool IsOpen { get; private set; }
        /// <summary>The titles of the ships of the battle now being fought (the replay's record, M11.11).</summary>
        public string PlayerTitle => ships.Length > 0 && ships[Mathf.Clamp(playerIndex, 0, ships.Length - 1)] != null ? ships[Mathf.Clamp(playerIndex, 0, ships.Length - 1)].title : "";
        public string EnemyTitle => ships.Length > 0 && ships[Mathf.Clamp(enemyIndex, 0, ships.Length - 1)] != null ? ships[Mathf.Clamp(enemyIndex, 0, ships.Length - 1)].title : "";

        BattleManager.BattleMode mode = BattleManager.BattleMode.Duel;
        bool chosenOnce;

        static readonly (BattleManager.BattleMode mode, string label, string note)[] Modes =
        {
            (BattleManager.BattleMode.Duel, "Дуель 1 на 1", "Один ворог за 550 м."),
            (BattleManager.BattleMode.OneVsTwo, "1 проти 2", "Два вороги обраного типу."),
            (BattleManager.BattleMode.TwoVsTwo, "2 на 2", "Союзник — того ж типу, що й твій корабель."),
            (BattleManager.BattleMode.TargetPractice, "Стрільби", "Манекен замість ворога."),
        };

        // ------------------------------------------------------------------ layout (unscaled; the whole window scales to fit the screen)

        const float W = 1120f, Pad = 24f, MapW = 340f, LabelW = 180f, RowH = 34f, PanelH = 300f, Gap = 16f;
        const float DialR = 84f, CenterR = 0.56f;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        static readonly Color PanelBack = new Color(0.10f, 0.11f, 0.14f, 1f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);

        GUIStyle title, head, sub, text, note, noteLine, noteCenter, button, chosen, go, small, smallChosen, dialLabel, dialGold, dialCenter, dialCenterGold,
            dialLeft, field, popupRow, popupRowOn, popupRowNote, textCenter, headCenter;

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

        Texture2D disc;

        void Start()
        {
            if (battle != null) mode = battle.startMode;
            Recall();
            // only the chosen player's ship lives; the others wait switched off
            for (int i = 0; i < ships.Length; i++) SetPlayerActive(i, i == playerIndex);
            // the game starts in the main menu: its «В бій» opens this (M11.8); the quick start begins its battle itself (M11.9)
            if (!MainMenu.Wanted && !QuickStart.Active) Open();
        }

        void Update()
        {
            // Esc and the pad's ○ / Options (#155): PadInput.Cancel, once a frame for the thing on top
            var kb = Keyboard.current;
            bool enter = kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
            if (!IsOpen) { if (kb != null && kb.f4Key.wasPressedThisFrame && !StatsWindow.IsOpen && !SettingsWindow.IsOpen) Open(); }
            else if (SettingsWindow.IsOpen) { if (PadInput.Cancel()) SettingsWindow.Close(); }
            else if (CaptainBuilderWindow.IsOpen) { if (PadInput.Cancel()) CaptainBuilderWindow.Close(); }
            else if (drop != Drop.None) { if (PadInput.Cancel()) drop = Drop.None; }
            else if (enter) { if (seedFocused) commitSeedNow = true; else Apply(); }
            // the pad's R2 (#167): «В бій!» — with no list open and no other window over this one
            else if (PadInput.UsingPad && PadInput.Pad != null && PadInput.Take(PadInput.Pad.rightTrigger)) Apply();
            else if (chosenOnce && PadInput.Cancel()) Close();
            else if (MainMenu.CanReturn && PadInput.Cancel()) BackToMenu();
        }

        /// <summary>Before the first battle: back to the main menu (M11.8).</summary>
        void BackToMenu()
        {
            Close();
            MainMenu.Return();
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
            // opened from the main menu before the first battle: its sea goes on behind the window (M11.8)
            if (!MainMenu.CanReturn) SailingGame.Core.GameTime.Hold(this);
            drop = Drop.None;
            seedDirty = false;
            dials.ForgetRolled();
            if (IslandMap.Instance != null)
            {
                var wdb = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
                if (wdb != null && wdb.Biome != null) IslandMap.Instance.SetNextOpenSea(wdb.Biome.openSea);   // M21.1.1
                IslandMap.Instance.EnsureNext();
            }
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

        /// <summary>The quick start's saved battle (M11.9), being begun by <see cref="StartSaved"/>; null for one chosen here.</summary>
        QuickStart.Battle replay;

        /// <summary>
        /// The quick start (M11.9): the saved battle — its ships, mode, captains, biome, weather and its seed, map, start —
        /// begins at once, the window unopened. False if its ships are not in the game any more or the map is not made.
        /// </summary>
        public bool StartSaved(QuickStart.Battle b)
        {
            int p = System.Array.FindIndex(ships, e => e != null && e.player != null && e.title == b.player);
            int f = System.Array.FindIndex(ships, e => e != null && e.title == b.enemy);
            if (p < 0 || f < 0 || battle == null || !MapReady) return false;
            playerIndex = p;
            enemyIndex = f;
            mode = (BattleManager.BattleMode)b.mode;
            if (battle.difficulties != null && battle.difficulties.Length > 0) battle.difficultyIndex = Mathf.Clamp(b.difficulty, 0, battle.difficulties.Length - 1);
            var db = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            if (db != null)
            {
                var biome = QuickStart.Named(db.biomes, b.biome);
                if (biome != null) db.chosenBiome = biome;
                dials.SetRolled(QuickStart.Named(db.times, b.time), QuickStart.Named(db.states, b.state), QuickStart.Named(db.cloudiness, b.clouds),
                                b.precipitation >= 0 ? (Precipitation)b.precipitation : (Precipitation?)null);
            }
            replay = b;
            try { Apply(); }
            finally { replay = null; }
            return chosenOnce;
        }

        /// <summary>The chosen ships into the battle; a new battle starts.</summary>
        void Apply()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("ShipSelect.Apply");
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
            if (replay != null)   // where she was when the saved battle began (the map is laid round her)
            {
                var hull = ship.GetComponent<ShipHull>();
                var at = new Vector3(replay.x, hull != null ? -hull.waterlineY : ship.transform.position.y, replay.z);
                ship.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, replay.yaw, 0f));
            }
            ship.gameObject.SetActive(true);
            var body = ship.GetComponent<Rigidbody>();
            if (body != null && !body.isKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }

            battle.player = ship;
            battle.enemies = new[] { foe.enemy1, foe.enemy2 };
            battle.ally = me.ally;
            battle.enemyCaptain = captain;
            if (replay == null && !NotKept) Remember();   // what was chosen, before the unchosen weather is rolled (#167)
            dials.RollUnchosen();
            battle.battleTime = dials.time;
            battle.battleState = dials.state;
            battle.battleClouds = dials.cloudsChoice;
            battle.battlePrecipitation = dials.precipitation;
            if (shipCamera != null) { shipCamera.target = ship.transform; shipCamera.SnapToConfigured(); }
            var islands = IslandMap.Instance;
            if (islands != null) islands.UseNext();   // the battle is fought on the map shown here

            Close();
            chosenOnce = true;
            Debug.Log($"[Ships] you: {me.title}, enemy: {foe.title}, {mode}, captain: {(captain != null ? captain.name : "random")}, " +
                      $"time: {(dials.time != null ? dials.time.displayName : "random")}, wind: {dials.state.displayName}, " +
                      $"clouds: {dials.cloudsChoice.displayName}, precipitation: {(dials.precipitation.HasValue ? dials.precipitation.Value.ToString() : "not chosen")}, " +
                      $"map seed: {(islands != null ? islands.NextSeed.ToString() : "none")}");
            // the start's layout and the map's spot from seeds of our own, so the quick start can draw them again (M11.9)
            int startSeed = replay != null ? replay.startSeed : Random.Range(1, int.MaxValue);
            int spotSeed = replay != null ? replay.spotSeed : Random.Range(1, int.MaxValue);
            battle.startRng = new System.Random(startSeed);
            if (islands != null) islands.spotSeed = (ulong)(uint)spotSeed;
            if (replay != null)
            {
                battle.weatherSeed = replay.weatherSeed;
                battle.fixedCaptains = QuickStart.Captains(replay);
                if (!string.IsNullOrEmpty(replay.playerSails)) SailSet.Next = (replay.playerSails, replay.enemySails);
            }
            try { battle.Begin(mode); }
            finally
            {
                battle.startRng = null;
                battle.weatherSeed = 0;
                battle.fixedCaptains = null;
                SailSet.Next = null;
                if (islands != null) islands.spotSeed = 0;
            }
            if (replay == null) QuickStart.Remember(QuickStart.Capture(battle, me.title, foe.title, startSeed, spotSeed));
        }

        // ------------------------------------------------------------------ the last choice, kept between runs (#167)

        const string ChoiceKey = "NewBattle.Choice";

        /// <summary>
        /// What the window had chosen at the last «В бій!» (user 2026-12-14: the window remembers it between runs): the
        /// ships, mode, difficulty, captain (a saved one, by file; an unsaved one — random again), biome, and on the dials
        /// only what was chosen (the rest stays random). The map is new each time (its seed is not kept).
        /// </summary>
        [System.Serializable]
        class Choice
        {
            public string player, enemy, captain, biome, time, state, clouds;
            public int mode = -1, difficulty = -1, kind = -1, precipitation = -1;
        }

        /// <summary>A -capture* or arena run: the choice is neither read nor written.</summary>
        static bool NotKept => Application.isBatchMode ||
            System.Array.Exists(System.Environment.GetCommandLineArgs(), a => a.StartsWith("-capture") || a.StartsWith("-arena"));

        void Remember()
        {
            var c = new Choice
            {
                player = ships[playerIndex].title, enemy = ships[enemyIndex].title, mode = (int)mode,
                difficulty = battle != null ? battle.difficultyIndex : -1,
                captain = captain != null && captain.saved ? captain.file : null,
                time = dials.time != null ? dials.time.name : null, state = dials.state != null ? dials.state.name : null,
                clouds = dials.cloudsChoice != null ? dials.cloudsChoice.name : null,
                kind = dials.kind.HasValue ? (int)dials.kind.Value : -1,
                precipitation = dials.precipitation.HasValue ? (int)dials.precipitation.Value : -1,
            };
            var db = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            if (db != null && db.chosenBiome != null) c.biome = db.chosenBiome.name;
            PlayerPrefs.SetString(ChoiceKey, JsonUtility.ToJson(c));
            PlayerPrefs.Save();
        }

        /// <summary>The last choice back into the window (once, at the start); what is gone from the game stays as it was.</summary>
        void Recall()
        {
            // the -capture* runs and the arena choose for themselves: the player's last choice would change their pictures
            if (!PlayerPrefs.HasKey(ChoiceKey) || NotKept) return;
            Choice c;
            try { c = JsonUtility.FromJson<Choice>(PlayerPrefs.GetString(ChoiceKey)); }
            catch (System.Exception e) { Debug.LogWarning("[Ships] the last choice unread: " + e.Message); return; }
            if (c == null) return;
            int p = System.Array.FindIndex(ships, e => e != null && e.player != null && e.title == c.player);
            int f = System.Array.FindIndex(ships, e => e != null && e.title == c.enemy);
            if (p >= 0) playerIndex = p;
            if (f >= 0) enemyIndex = f;
            if (System.Enum.IsDefined(typeof(BattleManager.BattleMode), c.mode)) mode = (BattleManager.BattleMode)c.mode;
            if (battle != null && battle.difficulties != null && c.difficulty >= 0 && c.difficulty < battle.difficulties.Length)
                battle.difficultyIndex = c.difficulty;
            if (!string.IsNullOrEmpty(c.captain))
                foreach (var x in CaptainLibrary.All) if (x.file == c.captain) { captain = x; break; }
            var db = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            if (db != null)
            {
                var biome = QuickStart.Named(db.biomes, c.biome);
                if (biome != null) db.chosenBiome = biome;
                dials.time = QuickStart.Named(db.times, c.time);
                dials.state = QuickStart.Named(db.states, c.state);
                dials.cloudsChoice = QuickStart.Named(db.cloudiness, c.clouds);
            }
            dials.kind = c.kind >= 0 ? (NightLight)c.kind : (NightLight?)null;
            dials.precipitation = c.precipitation >= 0 ? (Precipitation)c.precipitation : (Precipitation?)null;
            Debug.Log($"[Ships] the last choice back: you {ships[playerIndex].title}, enemy {ships[enemyIndex].title}, {mode}, " +
                      $"captain {(captain != null ? captain.name : "random")}, biome {c.biome ?? "-"}, time {c.time ?? "random"}, " +
                      $"wind {c.state ?? "random"}, clouds {c.clouds ?? "random"}, precipitation {(c.precipitation >= 0 ? ((Precipitation)c.precipitation).ToString() : "random")}");
        }

        /// <summary>The next map is made (or there are no islands, or making it failed: then the battle goes without it).</summary>
        public static bool MapReady
        {
            get
            {
                var islands = IslandMap.Instance;
                return islands == null || islands.NextOpenSea || islands.NextMap != null || islands.NextFailed;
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
            return $"{guns} гармат · екіпаж {(d != null ? d.crewMax : 0)} · борт {(d != null ? d.ArmourMax(ShipDamage.HullPart.Port) : 0):F0} HP · структура {(d != null ? d.StructureMax : 0):F0} HP";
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
            if (PadNav.Button(r, label, drop == which ? chosen : button))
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
            PadNav.Layer(PadNav.ShipSelectList);   // the pad (#155): the open list takes the focus; ✕ picks a row
            GUI.BeginGroup(popupRect);
            var mouse = Event.current.mousePosition;
            // the name column as wide as the longest name (bold, as the chosen row is drawn), the rest for the note
            float nameW = 0f;
            foreach (var row in rows) nameW = Mathf.Max(nameW, popupRowOn.CalcSize(new GUIContent(row.name)).x);
            nameW = Mathf.Min(nameW + 8f, popupRect.width * 0.6f);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = new Rect(0, i * PopupRowH - popupScroll, popupRect.width, PopupRowH);
                if (PadNav.Button(r, GUIContent.none, GUIStyle.none)) { PickRow(i); drop = Drop.None; }
                if (PadNav.LastFocused)
                {
                    // the focused row in view, and lit as under the mouse
                    if (r.y < 0) popupScroll = i * PopupRowH;
                    else if (r.yMax > h) popupScroll = (i + 1) * PopupRowH - h;
                    if (!rows[i].on) Fill(r, new Color(0.22f, 0.23f, 0.27f, 1f));
                }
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

            // the biome (M21.1): islands, or the north's ice; its weather with it
            var wdb = WeatherSystem.Instance != null ? WeatherSystem.Instance.database : null;
            if (wdb != null && wdb.biomes.Length > 1)
            {
                const float bw = 92f;
                float bx = r.xMax - wdb.biomes.Length * (bw + 4f) + 4f;
                foreach (var b in wdb.biomes)
                {
                    if (b == null) continue;
                    if (PadNav.Button(new Rect(bx, r.y, bw, 28f), BiomeName(b), b == wdb.Biome ? smallChosen : small) && b != wdb.Biome)
                    {
                        GUI.FocusControl(null);
                        wdb.chosenBiome = b;
                        dials.FitBiome(b);
                        CommitSeed();
                        islands.SetNextOpenSea(b.openSea);   // M21.1.1: no map for the open sea
                        if (!b.openSea) islands.SetNextIce(IsNorth(b));
                    }
                    bx += bw + 4f;
                }
            }

            if (islands.NextOpenSea)
            {
                // M21.1.1: the open sea — nothing to show and no seed to choose
                Fill(img, new Color(0.07f, 0.19f, 0.28f, 1f));
                GUI.Label(new Rect(img.x + 16, img.y, img.width - 32, img.height),
                    "Відкрите море\n\nОстровів нема: лише море й погода.", textCenter);
                return;
            }

            // the picture: made on the map's worker thread, here only copied into a texture
            var px = islands.NextMinimap;
            // v16: a ship that grounds on the shoals (M16.6) sees them marked on the map
            if (PlayerDrawsDeep() && islands.NextMinimapDeep != null) px = islands.NextMinimapDeep;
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
            {
                SailingGame.MapGen.MapThreads.Hurry();   // the player looks at "Малюю мапу…": every core (issue 124)
                GUI.Label(img, islands.NextFailed ? "Мапа не вийшла (див. Console)" : "Малюю мапу…", headCenter);
                // M19.16 (the user: the map takes longer to make — show its stages): a small bar and the stage's name
                if (!islands.NextFailed)
                {
                    var bar = new Rect(img.x + img.width * 0.15f, img.center.y + 22, img.width * 0.7f, 6);
                    Fill(new Rect(bar.x - 1, bar.y - 1, bar.width + 2, bar.height + 2), new Color(0f, 0f, 0f, 0.55f));
                    Fill(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(islands.NextProgress), bar.height), new Color(0.85f, 0.72f, 0.42f, 1f));
                    GUI.Label(new Rect(img.x, bar.yMax + 4, img.width, 20), islands.NextStage, noteCenter);
                }
            }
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
            if (PadNav.Button(new Rect(r.x + 206, y, 60, 32), "Нова", small))
            {
                GUI.FocusControl(null);
                seedDirty = false;
                islands.SetNextSeed(0);
            }
            if (PadNav.Button(new Rect(r.x + 272, y, r.width - 272, 32), "Копія", small))
                GUIUtility.systemCopyBuffer = islands.NextSeed.ToString();
            y += 38;
            var map = islands.NextMap;
            string info = map != null && map.ice != null
                ? $"Льодові поля: {map.ice.iceShare * 100f:F0}% мапи · айсбергів: {map.ice.bergs.Count} · проходів: {map.ice.passages}"
                : map != null ? $"Тема: {ThemeName(map.theme)} · островів: {map.islands.Count} · генератор v{map.version}" : " ";
            GUI.Label(new Rect(r.x, y, r.width, 20), info, noteLine);
            GUI.Label(new Rect(r.x, y + 20, r.width, 20), "Свій seed — встав у поле; «Копія» — щоб поділитись.", noteLine);
        }

        /// <summary>The biome whose maps are ice (the asset's id: its file name).</summary>
        static bool IsNorth(WeatherBiome b) => b.name == "Northern";
        static string BiomeName(WeatherBiome b) => b.openSea ? "Море" : IsNorth(b) ? "Північ" : b.name == "Temperate" ? "Помірний" : b.displayName;

        static string ThemeName(SailingGame.MapGen.MapTheme t) => t switch
        {
            SailingGame.MapGen.MapTheme.SandyCays => "піщані острови",
            SailingGame.MapGen.MapTheme.SandForest => "пісок і ліс",
            SailingGame.MapGen.MapTheme.ForestMountains => "ліс і гори",
            _ => "змішана",
        };

        // ------------------------------------------------------------------ the battle: kind and start

        void BattlePanel(Rect panel)
        {
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Бій", head);
            float bw = (panel.width - 28 - 8) / 2f;
            for (int i = 0; i < Modes.Length; i++)
            {
                var r = new Rect(panel.x + 14 + (i % 2) * (bw + 8), panel.y + 40 + (i / 2) * 40, bw, 34);
                if (PadNav.Button(r, Modes[i].label, Modes[i].mode == mode ? smallChosen : small)) mode = Modes[i].mode;
            }
            string modeNote = "";
            foreach (var x in Modes) if (x.mode == mode) modeNote = x.note;
            GUI.Label(new Rect(panel.x + 14, panel.y + 122, panel.width - 28, 40), modeNote, note);

            bool ready = MapReady && !seedDirty;
            var was = GUI.enabled;
            GUI.enabled = ready;
            if (PadNav.Button(new Rect(panel.x + 14, panel.yMax - 106, panel.width - 28, 56), ready ? "В бій!" : "Мапа малюється…", go) && ready) Apply();
            GUI.enabled = was;
            GUI.Label(new Rect(panel.x + 14, panel.yMax - 44, panel.width - 28, 40),
                PadInput.UsingPad
                    ? (chosenOnce ? "Options — меню гри\n○ — назад до бою" : MainMenu.CanReturn ? "○ — головне меню" : " ")
                    : chosenOnce ? "F4 — знову це вікно\nEsc — назад до бою"
                    : MainMenu.CanReturn ? "F4 — знову це вікно під час гри\nEsc — головне меню" : "F4 — знову це вікно під час гри", note);
        }

        // ------------------------------------------------------------------ the window

        void OnGUI()
        {
            if (!IsOpen || CaptainBuilderWindow.IsOpen || SettingsWindow.IsOpen) return;
            using var perf = SailingGame.Core.PerfTimer.Measure("ShipSelect.OnGUI");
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
            PadNav.Layer(PadNav.ShipSelectLayer);   // the pad's focus (#155); the seed field stays the keyboard's

            var box = new Rect(0, 0, W, H);
            Fill(box, Back);
            GUI.Label(new Rect(0, 14, W, 36), "Новий бій", title);
            if (!chosenOnce && MainMenu.CanReturn && PadNav.Button(new Rect(Pad, 14f, 170f, 34f), "← Головне меню", small))
            {
                drop = Drop.None;
                GUI.FocusControl(null);
                BackToMenu();
                GUI.matrix = oldMatrix;
                return;
            }
            if (PadNav.Button(new Rect(W - Pad - 140f, 14f, 140f, 34f), "Налаштування", small))
            {
                drop = Drop.None;
                GUI.FocusControl(null);
                SettingsWindow.Open();
            }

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
            if (PadNav.Button(new Rect(capDrop.xMax + 8, y, 130, RowH), "Конструктор…", small))
            {
                drop = Drop.None;
                CaptainBuilderWindow.Open(captain, Picked);
            }
            if (PadNav.Button(new Rect(capDrop.xMax + 146, y, 110, RowH), "Новий", small))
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
            dials.TimeDial(p1, db);
            dials.WeatherDial(p2, db);
            BattlePanel(p3);

            // The open list on top of everything
            if (drop == Drop.Player) PopupDraw(playerDrop);
            else if (drop == Drop.Enemy) PopupDraw(enemyDrop);
            else if (drop == Drop.Captain) PopupDraw(new Rect(capDrop.x, capDrop.y, valueW, capDrop.height));

            GUI.matrix = oldMatrix;
        }
    }
}
