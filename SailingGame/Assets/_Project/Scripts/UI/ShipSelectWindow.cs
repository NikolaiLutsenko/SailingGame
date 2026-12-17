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
    /// the two sides (#214: each a list of ships — her type, the bot's captain and level — and the side's ensign), the map (its minimap and seed), the time of day (a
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
        // ---- the two sides (#214, M11.3): 0 — mine (its first ship is the player's place), 1 — the enemy's
        public const int MaxTeam = 5;
        /// <summary>One ship of a side: her type, who commands her (null captain — a new random one each battle) and the bot's level.</summary>
        class Member
        {
            public int ship;
            public Captain captain;
            /// <summary>The player sails her himself (only the first ship of his side); false there — a bot does, and he watches.</summary>
            public bool human;
            public int level = 1;
        }
        readonly List<Member>[] teams = { new List<Member>(), new List<Member>() };
        /// <summary>Each side's ensign: a Nation's number. The flag is the side's, never the ship's own (the user, #214);
        /// −1 — not chosen yet: <see cref="EnsureSides"/> gives each side one.</summary>
        readonly int[] flags = { -1, -1 };
        /// <summary>The start: every ship somewhere round the player (false: each side together).</summary>
        bool mixed;
        /// <summary>Target practice: the dummy, no fleets.</summary>
        bool practice;
        float listScroll;
        /// <summary>The AI copies of each ship type that battles take: the scene's two, then copies made here when a battle needs more.</summary>
        readonly Dictionary<int, List<ShipAI>> pool = new Dictionary<int, List<ShipAI>>();
        /// <summary>What the battle now fought was begun with (the quick start's and the replay's record).</summary>
        QuickStart.Row[] begunMine, begunFoes;
        int begunFlagMine = -1, begunFlagFoes = -1;
        bool begunMixed;
        /// <summary>A captain generated here or sent from the builder without saving: listed until the game closes.</summary>
        Captain temp;
        /// <summary>The time of day, the wind and the clouds of the next battle (null = random, the default). MECHANICS.md M17.4.</summary>
        readonly WeatherDials dials = new WeatherDials();

        public static bool IsOpen { get; private set; }
        /// <summary>The titles of the ships of the battle now being fought (the replay's record, M11.11).</summary>
        public string PlayerTitle => ships.Length > 0 && ships[Mathf.Clamp(playerIndex, 0, ships.Length - 1)] != null ? ships[Mathf.Clamp(playerIndex, 0, ships.Length - 1)].title : "";
        public string EnemyTitle => ships.Length > 0 && ships[Mathf.Clamp(enemyIndex, 0, ships.Length - 1)] != null ? ships[Mathf.Clamp(enemyIndex, 0, ships.Length - 1)].title : "";

        bool chosenOnce;

        // ------------------------------------------------------------------ layout (unscaled; the whole window scales to fit the screen)

        const float W = 1120f, Pad = 24f, MapW = 340f, LabelW = 180f, RowH = 34f, PanelH = 300f, Gap = 16f;
        const float DialR = 84f, CenterR = 0.56f;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        static readonly Color PanelBack = new Color(0.10f, 0.11f, 0.14f, 1f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);

        GUIStyle title, head, sub, text, note, noteLine, noteCenter, button, chosen, go, small, smallChosen, dialLabel, dialGold, dialCenter, dialCenterGold,
            dialLeft, field, rowButton, rowChosen, popupRow, popupRowOn, popupRowNote, textCenter, headCenter;

        // ------------------------------------------------------------------ drop-downs

        enum Drop { None, Ship, Captain, Level, Flag }
        Drop drop;
        /// <summary>Whose list is open: the side and the ship's row in it (the flag: the side alone).</summary>
        int dropTeam, dropRow;
        /// <summary>The open list's button, in the window's space (the lists are drawn inside a scrolled group).</summary>
        Rect dropAnchor;
        Vector2 sidesAt;
        float sidesH, winH;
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
            if (battle != null) practice = battle.startMode == BattleManager.BattleMode.TargetPractice;
            Recall();
            SyncHeads();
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
            SyncHeads();   // the main menu's tile and the capture tools set playerIndex / enemyIndex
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
        /// The quick start (M11.9): the saved battle — its sides, captains, biome, weather and its seed, map, start —
        /// begins at once, the window unopened. False if its ships are not in the game any more or the map is not made.
        /// </summary>
        public bool StartSaved(QuickStart.Battle b)
        {
            if (battle == null || !MapReady) return false;
            if (!TakeSides(b.mine, b.foes, null, null, b.player, b.enemy, b.mode, b.difficulty, null)) return false;
            flags[0] = b.flagMine;
            flags[1] = b.flagFoes;
            mixed = b.mixed;
            practice = b.mode == (int)BattleManager.BattleMode.TargetPractice;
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

        // ------------------------------------------------------------------ the sides' data (#214)

        int ShipByTitle(string t) => System.Array.FindIndex(ships, e => e != null && e.player != null && e.title == t);

        AIDifficulty Level(int i) => battle != null && battle.difficulties != null && battle.difficulties.Length > 0
            ? battle.difficulties[Mathf.Clamp(i, 0, battle.difficulties.Length - 1)] : null;

        /// <summary>Each side has a ship: mine the player's, the enemy's one bot.</summary>
        void EnsureSides()
        {
            if (teams[0].Count == 0) teams[0].Add(new Member { ship = playerIndex, human = true, level = battle != null ? battle.difficultyIndex : 1 });
            if (teams[1].Count == 0) teams[1].Add(new Member { ship = enemyIndex, level = battle != null ? battle.difficultyIndex : 1 });
            // A side with no flag yet (the first run, a record of before): the country of its first ship; the enemy's
            // differs from mine. From then on the flag is the side's and does not follow the ships
            for (int t = 0; t < 2; t++)
            {
                if (System.Array.Exists(Flags, f => (int)f.nation == flags[t]) || ships.Length == 0) continue;
                var first = ships[Mathf.Clamp(teams[t][0].ship, 0, ships.Length - 1)];
                int own = first != null && first.player != null ? (int)first.player.nation : -1;
                int k = Mathf.Max(0, System.Array.FindIndex(Flags, f => (int)f.nation == own));
                if (t == 1 && (int)Flags[k].nation == flags[0]) k = (k + 1) % Flags.Length;
                flags[t] = (int)Flags[k].nation;
            }
        }

        /// <summary>playerIndex / enemyIndex (set by the main menu's tiles and the capture tools) into the first ship of each side.</summary>
        void SyncHeads()
        {
            if (ships.Length == 0) return;
            EnsureSides();
            teams[0][0].ship = playerIndex = Mathf.Clamp(playerIndex, 0, ships.Length - 1);
            teams[1][0].ship = enemyIndex = Mathf.Clamp(enemyIndex, 0, ships.Length - 1);
        }

        /// <summary>The first ship of each side, chosen here, back into playerIndex / enemyIndex.</summary>
        void PushHeads()
        {
            if (teams[0].Count > 0) playerIndex = teams[0][0].ship;
            if (teams[1].Count > 0) enemyIndex = teams[1][0].ship;
        }

        List<Member> Side(QuickStart.Row[] rows, string[] captains)
        {
            var list = new List<Member>();
            for (int i = 0; i < rows.Length && list.Count < MaxTeam; i++)
            {
                if (rows[i] == null) continue;
                int k = ShipByTitle(rows[i].ship);
                if (k < 0) return null;
                var m = new Member { ship = k, human = rows[i].human, level = rows[i].level >= 0 ? rows[i].level : battle != null ? battle.difficultyIndex : 1 };
                if (captains != null && i < captains.Length && !string.IsNullOrEmpty(captains[i]))
                    foreach (var x in CaptainLibrary.All) if (x.file == captains[i]) { m.captain = x; break; }
                list.Add(m);
            }
            return list;
        }

        /// <summary>
        /// Saved sides into the window. A record of before #214 has none: they come from its two ships and the mode
        /// (1 duel, 2 — two enemies, 3 — two enemies and an ally of the player's type). False if a ship is gone.
        /// </summary>
        bool TakeSides(QuickStart.Row[] mine, QuickStart.Row[] foes, string[] mineCaptains, string[] foeCaptains,
                       string player, string enemy, int oldMode, int oldLevel, string oldCaptain)
        {
            if (mine == null || foes == null || mine.Length == 0 || foes.Length == 0)
            {
                if (string.IsNullOrEmpty(player) || string.IsNullOrEmpty(enemy)) return false;
                var m = new List<QuickStart.Row> { new QuickStart.Row { ship = player, human = true, level = oldLevel } };
                if (oldMode == 3) m.Add(new QuickStart.Row { ship = player, level = oldLevel });
                var f = new List<QuickStart.Row>();
                var fc = new List<string>();
                for (int i = 0; i < (oldMode == 2 || oldMode == 3 ? 2 : 1); i++)
                {
                    f.Add(new QuickStart.Row { ship = enemy, level = oldLevel });
                    fc.Add(oldCaptain);
                }
                mine = m.ToArray(); foes = f.ToArray();
                mineCaptains = null; foeCaptains = fc.ToArray();
            }
            var a = Side(mine, mineCaptains);
            var b = Side(foes, foeCaptains);
            if (a == null || b == null || a.Count == 0 || b.Count == 0) return false;
            for (int i = 1; i < a.Count; i++) a[i].human = false;
            foreach (var x in b) x.human = false;
            teams[0] = a;
            teams[1] = b;
            PushHeads();
            return true;
        }

        QuickStart.Row[] Rows(List<Member> side)
        {
            var rows = new QuickStart.Row[side.Count];
            for (int i = 0; i < side.Count; i++) rows[i] = new QuickStart.Row { ship = ships[side[i].ship].title, level = side[i].level, human = side[i].human };
            return rows;
        }

        static string[] CaptainFiles(List<Member> side)
        {
            var files = new string[side.Count];
            for (int i = 0; i < side.Count; i++) files[i] = side[i].captain != null && side[i].captain.saved ? side[i].captain.file : "";
            return files;
        }

        /// <summary>The sides the battle now fought was begun with, into its record (the quick start's slot, the replay's head).</summary>
        public void FillSides(QuickStart.Battle b)
        {
            if (b == null || begunMine == null) return;
            b.mine = begunMine; b.foes = begunFoes;
            b.flagMine = begunFlagMine; b.flagFoes = begunFlagFoes;
            b.mixed = begunMixed;
        }

        /// <summary>
        /// The n-th AI copy of a ship type for a battle. The scene holds two (Enemy1, Enemy2); a battle that needs more
        /// gets copies made here from the type's third, the Ally, which no battle of the game takes — so she is always
        /// as built, whatever the others have been through. Any copy fights for either side (Place gives her the team).
        /// </summary>
        ShipAI Take(int type, int nth)
        {
            if (!pool.TryGetValue(type, out var list))
            {
                pool[type] = list = new List<ShipAI>();
                if (ships[type].enemy1 != null) list.Add(ships[type].enemy1);
                if (ships[type].enemy2 != null) list.Add(ships[type].enemy2);
            }
            while (list.Count <= nth)
            {
                var from = ships[type].ally != null ? ships[type].ally : null;
                if (from == null) { Debug.LogWarning($"[Ships] {ships[type].title}: no spare copy in the scene to make another from"); return null; }
                float t0 = Time.realtimeSinceStartup;
                var go = Instantiate(from.gameObject, from.transform.parent);
                go.SetActive(false);
                list.Add(go.GetComponent<ShipAI>());
                Debug.Log($"[Ships] {ships[type].title}: copy {list.Count} made in {(Time.realtimeSinceStartup - t0) * 1000f:F0} ms");
            }
            return list[nth];
        }

        static void Flag(Component ship, int nation)
        {
            if (ship == null) return;
            // A bot that has not been in a battle yet is switched off and has never woken, and her pennants are added
            // as she wakes (ShipMasts.Awake): there was nothing to give the flag to, and she flew her own country's in
            // her first battle (the user: "different flags inside one side"). Added here, the flag waits for her Start
            var p = ship.GetComponent<ShipPennants>();
            if (p == null) p = ship.gameObject.AddComponent<ShipPennants>();
            if (p != null) p.SetFlag(nation > 0 ? (Nation)nation : (Nation?)null);
        }

        /// <summary>The chosen sides into the battle; a new battle starts.</summary>
        void Apply()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("ShipSelect.Apply");
            if (ships.Length == 0 || battle == null) { Close(); return; }
            CommitSeed();
            if (!MapReady) return;   // the battle starts only on a finished map (the button waits too)
            if (replay == null) SyncHeads();
            else EnsureSides();
            var mine = teams[0];
            var foes = teams[1];
            foreach (var m in mine) m.ship = Mathf.Clamp(m.ship, 0, ships.Length - 1);
            foreach (var m in foes) m.ship = Mathf.Clamp(m.ship, 0, ships.Length - 1);
            PushHeads();
            var head = mine[0];
            bool drill = practice && head.human;   // target practice is the player's own
            var me = ships[playerIndex];
            var foe = ships[enemyIndex];

            // the previous battle's ships away (all types and the copies made here), the chosen ones in
            Transform old = battle.player != null ? battle.player.transform : null;
            foreach (var e in ships)
            {
                if (e.enemy1 != null) e.enemy1.gameObject.SetActive(false);
                if (e.enemy2 != null) e.enemy2.gameObject.SetActive(false);
                if (e.ally != null) e.ally.gameObject.SetActive(false);
            }
            foreach (var list in pool.Values)
                foreach (var a in list) if (a != null) a.gameObject.SetActive(false);
            // the player's own ship stays as she is (switched on); the other types' player ships wait switched off
            for (int i = 0; i < ships.Length; i++)
                if (!(head.human && i == playerIndex)) SetPlayerActive(i, false);

            // each bot takes the next copy of her type
            var taken = new Dictionary<int, int>();
            var levels = new Dictionary<ShipAI, AIDifficulty>();
            var captains = new Dictionary<ShipAI, Captain>();
            ShipAI Bot(Member m, string name)
            {
                taken.TryGetValue(m.ship, out int n);
                taken[m.ship] = n + 1;
                var ai = Take(m.ship, n);
                if (ai == null) return null;
                ai.name = name;   // the logs', the replay's and the saved captains' key: one name a ship of the battle
                var level = Level(m.level);
                if (level != null) levels[ai] = level;
                if (m.captain != null) captains[ai] = m.captain;
                return ai;
            }

            // the player's place: his own ship, or a bot he watches (#214)
            ShipAI ownAI = head.human ? null : Bot(head, "Flagship");
            ShipTeam ship = ownAI != null ? ownAI.GetComponent<ShipTeam>() : me.player;
            if (ownAI != null) ship.team = ShipTeam.PlayerTeam;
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

            var allies = new List<ShipAI>();
            var enemies = new List<ShipAI>();
            if (!drill)
            {
                for (int i = 1; i < mine.Count; i++)
                {
                    var ai = Bot(mine[i], i == 1 ? "Ally" : "Ally" + i);
                    if (ai != null) allies.Add(ai);
                }
                for (int i = 0; i < foes.Count; i++)
                {
                    var ai = Bot(foes[i], "Enemy" + (i + 1));
                    if (ai != null) enemies.Add(ai);
                }
            }
            battle.player = ship;
            battle.enemies = enemies.ToArray();
            battle.allies = allies.ToArray();
            battle.ally = null;
            battle.enemyCaptain = null;
            battle.levelOf = levels;
            battle.captainOf = captains;
            battle.mixedStart = mixed;
            // each side's ensign (M18.1): the chosen country's, or every ship her own
            Flag(ship, flags[0]);
            foreach (var a in allies) Flag(a, flags[0]);
            foreach (var e in enemies) Flag(e, flags[1]);

            if (replay == null && !NotKept) Remember();   // what was chosen, before the unchosen weather is rolled (#167)
            begunMine = Rows(mine); begunFoes = Rows(foes);
            begunFlagMine = flags[0]; begunFlagFoes = flags[1];
            begunMixed = mixed;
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
            string Line(List<Member> side)
            {
                var parts = new List<string>();
                foreach (var m in side)
                    parts.Add($"{ships[m.ship].title} [{(m.human ? "you" : (m.captain != null ? m.captain.name : "random") + ", " + (Level(m.level) != null ? Level(m.level).name : "?"))}]");
                return string.Join("; ", parts);
            }
            Debug.Log($"[Ships] {(drill ? "target practice" : $"{mine.Count} on {foes.Count}, {(mixed ? "mixed start" : "sides apart")}")}. " +
                      $"Mine (flag {FlagName(flags[0])}): {Line(mine)}. Enemy (flag {FlagName(flags[1])}): {Line(foes)}. " +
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
            try { battle.Begin(drill ? BattleManager.BattleMode.TargetPractice : BattleManager.BattleMode.Fleet); }
            finally
            {
                battle.startRng = null;
                battle.weatherSeed = 0;
                battle.fixedCaptains = null;
                SailSet.Next = null;
                if (islands != null) islands.spotSeed = 0;
            }
            if (replay == null)
            {
                var kept = QuickStart.Capture(battle, me.title, foe.title, startSeed, spotSeed);
                FillSides(kept);
                QuickStart.Remember(kept);
            }
        }

        // ------------------------------------------------------------------ the last choice, kept between runs (#167, #214)

        const string ChoiceKey = "NewBattle.Choice";

        /// <summary>
        /// What the window had chosen at the last «В бій!» (user 2026-12-14: the window remembers it between runs): both
        /// sides (each ship's type, level and captain — a saved one, by file; an unsaved one — random again), their
        /// flags, the start, the biome, and on the dials only what was chosen (the rest stays random). The map is new
        /// each time (its seed is not kept). A record of before #214 (player, enemy, mode, difficulty, captain) is read
        /// as the sides it meant.
        /// </summary>
        [System.Serializable]
        class Choice
        {
            public string player, enemy, captain, biome, time, state, clouds;
            public int mode = -1, difficulty = -1, kind = -1, precipitation = -1;
            public QuickStart.Row[] mine, foes;
            public string[] mineCaptains, foeCaptains;
            public int flagMine = -1, flagFoes = -1;
            public bool mixed, practice;
        }

        /// <summary>A -capture* or arena run: the choice is neither read nor written.</summary>
        static bool NotKept => Application.isBatchMode ||
            System.Array.Exists(System.Environment.GetCommandLineArgs(), a => a.StartsWith("-capture") || a.StartsWith("-arena"));

        void Remember()
        {
            var c = new Choice
            {
                player = ships[playerIndex].title, enemy = ships[enemyIndex].title,
                mode = (int)(practice ? BattleManager.BattleMode.TargetPractice : BattleManager.BattleMode.Fleet),
                difficulty = battle != null ? battle.difficultyIndex : -1,
                mine = Rows(teams[0]), foes = Rows(teams[1]),
                mineCaptains = CaptainFiles(teams[0]), foeCaptains = CaptainFiles(teams[1]),
                flagMine = flags[0], flagFoes = flags[1], mixed = mixed, practice = practice,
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
            if (battle != null && battle.difficulties != null && c.difficulty >= 0 && c.difficulty < battle.difficulties.Length)
                battle.difficultyIndex = c.difficulty;
            bool sides = c.mine != null && c.foes != null && c.mine.Length > 0 && c.foes.Length > 0;
            if (TakeSides(c.mine, c.foes, c.mineCaptains, c.foeCaptains, c.player, c.enemy, c.mode, c.difficulty, c.captain))
            {
                practice = sides ? c.practice : c.mode == (int)BattleManager.BattleMode.TargetPractice;
                if (sides) { flags[0] = c.flagMine; flags[1] = c.flagFoes; mixed = c.mixed; }
            }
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
            Debug.Log($"[Ships] the last choice back: {teams[0].Count} on {teams[1].Count}{(practice ? " (target practice)" : "")}, " +
                      $"you {(teams[0].Count > 0 ? ships[teams[0][0].ship].title : "-")}, first enemy {(teams[1].Count > 0 ? ships[teams[1][0].ship].title : "-")}, " +
                      $"flags {FlagName(flags[0])} / {FlagName(flags[1])}, {(mixed ? "mixed start" : "sides apart")}, biome {c.biome ?? "-"}, time {c.time ?? "random"}, " +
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
            rowButton = new GUIStyle(button) { fontSize = 14, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset(10, 26, 4, 4) };
            rowChosen = new GUIStyle(chosen) { fontSize = 14, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset(10, 26, 4, 4) };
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
        const string YouTitle = "Ти — керуєш сам";

        static string Title(Captain c) => c == null ? RandomTitle : c.preset ? c.name : c.saved ? $"{c.name} (твій)" : $"{c.name} (не збережений)";

        /// <summary>The list: random, every saved captain, the unsaved one made here (if any).</summary>
        List<Captain> Options()
        {
            var list = new List<Captain> { null };
            list.AddRange(CaptainLibrary.All);
            if (temp != null) list.Add(temp);
            return list;
        }

        /// <summary>The builder's answer for a ship: the captain to fight (saved: the library's copy; unsaved: kept as the temp one); null — deleted.</summary>
        void Picked(Member m, Captain c)
        {
            if (c == null) { m.captain = null; return; }
            if (!c.saved) temp = c;
            m.captain = c.saved ? CaptainLibrary.Same(c) ?? c : c;
            m.human = false;
        }

        // ------------------------------------------------------------------ the two sides (#214)

        static readonly string[] SideTitles = { "Моя команда", "Команда ворогів" };

        /// <summary>The ensigns a side can fly: the invented countries of M18.1 (#205).</summary>
        static readonly (Nation nation, string name)[] Flags =
        {
            (Nation.Spain, "Королівство Еспарія"),
            (Nation.England, "Королівство Бритонія"),
            (Nation.France, "Королівство Франсія"),
            (Nation.Russia, "Імперія Росланд"),
            (Nation.USA, "Сполучені Штати Амерії"),
            (Nation.Netherlands, "Республіка Нідерія"),
        };

        static string FlagName(int nation)
        {
            foreach (var f in Flags) if ((int)f.nation == nation) return f.name;
            return "?";
        }

        static string LevelName(AIDifficulty d) => d == null ? "?" : d.name == "Easy" ? "Легкий" : d.name == "Normal" ? "Звичайний" : d.name == "Hard" ? "Важкий" : d.name;

        /// <summary>The pad's focus on a control of the scrolled lists: scrolled into view.</summary>
        void Seen(Rect r)
        {
            if (!PadNav.LastFocused) return;
            if (r.y < 0f) listScroll += r.y;
            else if (r.yMax > sidesH) listScroll += r.yMax - sidesH;
        }

        /// <summary>
        /// The two sides, one under the other, each with its «+»: a row a ship (her type, the captain, the bot's level, the
        /// bin). They take the place the ships and the enemy captain had; what does not fit scrolls (the user, #214).
        /// </summary>
        void SidesPanel(Rect area)
        {
            EnsureSides();
            const float secH = 40f, rowStep = RowH + 4f, between = 12f;
            float contentH = 2f * secH + (teams[0].Count + teams[1].Count) * rowStep + between;
            bool scrolls = contentH > area.height + 0.5f;
            var ev = Event.current;
            if (scrolls && drop == Drop.None && ev.type == EventType.ScrollWheel && area.Contains(ev.mousePosition))
            {
                listScroll += ev.delta.y * 14f;
                ev.Use();
            }
            if (scrolls) listScroll = GUI.VerticalScrollbar(new Rect(area.xMax - 14f, area.y, 14f, area.height), listScroll, area.height, 0f, contentH);
            listScroll = Mathf.Clamp(listScroll, 0f, Mathf.Max(0f, contentH - area.height));
            float w = area.width - (scrolls ? 20f : 0f);
            sidesAt = area.position;
            sidesH = area.height;
            GUI.BeginGroup(new Rect(area.x, area.y, w, area.height));
            float y = -listScroll;
            for (int t = 0; t < 2; t++)
            {
                SideHead(t, new Rect(0f, y, w, RowH));
                y += secH;
                int bin = -1;
                for (int i = 0; i < teams[t].Count; i++)
                {
                    if (SideRow(t, i, new Rect(0f, y, w, RowH))) bin = i;
                    y += rowStep;
                }
                if (bin >= 0)
                {
                    teams[t].RemoveAt(bin);
                    drop = Drop.None;
                    PushHeads();
                }
                y += between;
            }
            GUI.EndGroup();
        }

        /// <summary>A side's heading: its name and size, its ensign, «+» for another bot.</summary>
        void SideHead(int t, Rect r)
        {
            var side = teams[t];
            GUI.Label(new Rect(r.x, r.y, 214f, r.height), $"{SideTitles[t]}  {side.Count}/{MaxTeam}", head);
            // the side's ensign
            var picture = flags[t] > 0 ? ShipPennants.EnsignPicture((Nation)flags[t]) : null;
            if (picture != null) GUI.DrawTexture(new Rect(r.x + 216f, r.y + 2f, 40f, 30f), picture, ScaleMode.StretchToFill);
            DropButton(new Rect(r.x + 262f, r.y, 256f, r.height), Drop.Flag, t, 0, "Прапор: " + FlagName(flags[t]));
            bool was = GUI.enabled;
            GUI.enabled = was && side.Count < MaxTeam;
            var add = new Rect(r.xMax - 140f, r.y, 140f, r.height);
            if (PadNav.Button(add, "+  Додати", small))
            {
                // another bot: the type and level of the side's last ship, a random captain
                var last = side[side.Count - 1];
                side.Add(new Member { ship = last.ship, level = last.level });
                drop = Drop.None;
                listScroll += RowH + 4f;
            }
            Seen(add);
            GUI.enabled = was;
        }

        /// <summary>One ship of a side. True: her bin was pressed.</summary>
        bool SideRow(int t, int i, Rect r)
        {
            var m = teams[t][i];
            bool own = t == 0 && i == 0;   // the player's place
            if (!own) m.human = false;
            const float capW = 250f, levelW = 118f, binW = 34f, gap = 6f;
            float shipW = r.width - capW - levelW - binW - 3f * gap;
            float x = r.x;
            DropButton(new Rect(x, r.y, shipW, r.height), Drop.Ship, t, i, ships[Mathf.Clamp(m.ship, 0, ships.Length - 1)].title);
            x += shipW + gap;
            DropButton(new Rect(x, r.y, capW, r.height), Drop.Captain, t, i, m.human ? YouTitle : Title(m.captain));
            x += capW + gap;
            bool was = GUI.enabled;
            if (m.human)
            {
                GUI.enabled = false;
                GUI.Button(new Rect(x, r.y, levelW, r.height), "—", small);
                GUI.enabled = was;
            }
            else DropButton(new Rect(x, r.y, levelW, r.height), Drop.Level, t, i, LevelName(Level(m.level)));
            x += levelW + gap;
            // the player's place stays; the enemy keeps at least one ship
            bool can = t == 0 ? i > 0 : teams[t].Count > 1;
            return can && BinButton(new Rect(x, r.y, binW, r.height));
        }

        /// <summary>A button with a dustbin drawn on it (the user, #214: an icon, not a cross).</summary>
        bool BinButton(Rect r)
        {
            bool hit = PadNav.Button(r, GUIContent.none, small);
            Seen(r);
            var c = new Color(0.95f, 0.62f, 0.55f, GUI.enabled ? 1f : 0.4f);
            float cx = Mathf.Round(r.center.x), y = Mathf.Round(r.y);
            Fill(new Rect(cx - 3f, y + 7f, 6f, 2f), c);      // the handle
            Fill(new Rect(cx - 8f, y + 9f, 16f, 2f), c);     // the lid
            Fill(new Rect(cx - 6f, y + 13f, 2f, 14f), c);    // the can
            Fill(new Rect(cx + 4f, y + 13f, 2f, 14f), c);
            Fill(new Rect(cx - 6f, y + 25f, 12f, 2f), c);
            Fill(new Rect(cx - 1f, y + 14f, 2f, 9f), c);     // its ribs
            return hit;
        }

        // ------------------------------------------------------------------ drop-downs

        /// <summary>A drop-down button of the sides' lists (drawn inside their scrolled group); a click opens (or closes) its list.</summary>
        void DropButton(Rect r, Drop which, int t, int i, string label)
        {
            bool on = drop == which && dropTeam == t && dropRow == i;
            if (PadNav.Button(r, label, on ? rowChosen : rowButton))
            {
                on = !on;
                drop = on ? which : Drop.None;
                dropTeam = t;
                dropRow = i;
                popupScroll = 0f;
                GUI.FocusControl(null);
            }
            Seen(r);
            // the arrow on the right
            GUI.Label(new Rect(r.xMax - 24f, r.y, 20f, r.height), on ? "▴" : "▾", head);
            if (on) dropAnchor = new Rect(sidesAt.x + r.x, sidesAt.y + r.y, r.width, r.height);
        }

        /// <summary>The open list's rows: the name, a note, whether it is the chosen one, and what picking it does.</summary>
        List<(string name, string extra, bool on, System.Action pick)> PopupRows()
        {
            var rows = new List<(string name, string extra, bool on, System.Action pick)>();
            if (drop == Drop.None || dropTeam < 0 || dropTeam > 1) return rows;
            int t = dropTeam;
            if (drop == Drop.Flag)
            {
                foreach (var f in Flags)
                {
                    int n = (int)f.nation;
                    rows.Add((f.name, "", flags[t] == n, () => flags[t] = n));
                }
                return rows;
            }
            if (dropRow < 0 || dropRow >= teams[t].Count) return rows;
            var m = teams[t][dropRow];
            bool own = t == 0 && dropRow == 0;
            switch (drop)
            {
                case Drop.Ship:
                    for (int i = 0; i < ships.Length; i++)
                    {
                        int k = i;
                        rows.Add((ships[i].title, Stats(ships[i]), i == m.ship, () => { m.ship = k; PushHeads(); }));
                    }
                    break;
                case Drop.Captain:
                    if (own) rows.Add((YouTitle, "бот цим кораблем не керує", m.human, () => m.human = true));
                    foreach (var c in Options())
                    {
                        var who = c;
                        rows.Add((Title(c), c != null ? c.Sketch() : own ? "бот замість тебе: бій дивишся збоку" : "новий на кожен бій",
                                  !m.human && m.captain == c, () => { m.captain = who; m.human = false; }));
                    }
                    rows.Add(("Новий випадковий…", "згенерувати капітана й побачити, хто він", false,
                              () => { temp = CaptainLibrary.Random(); m.captain = temp; m.human = false; }));
                    rows.Add(("Конструктор…", "зібрати свого капітана або змінити обраного", false,
                              () => CaptainBuilderWindow.Open(m.captain, c => Picked(m, c))));
                    break;
                case Drop.Level:
                    for (int i = 0; battle != null && battle.difficulties != null && i < battle.difficulties.Length; i++)
                    {
                        int k = i;
                        rows.Add((LevelName(battle.difficulties[i]), "", Mathf.Clamp(m.level, 0, battle.difficulties.Length - 1) == i, () => m.level = k));
                    }
                    break;
            }
            return rows;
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
                System.Action pick = null;
                if (popupRect.Contains(ev.mousePosition))
                {
                    int i = Mathf.FloorToInt((ev.mousePosition.y - popupRect.y + popupScroll) / PopupRowH);
                    var rows = PopupRows();
                    if (i >= 0 && i < rows.Count) pick = rows[i].pick;
                }
                drop = Drop.None;
                pick?.Invoke();
                ev.Use();
            }
        }

        /// <summary>The open list, under its button (above it when there is no room below).</summary>
        void PopupDraw(Rect under)
        {
            var rows = PopupRows();
            popupCount = rows.Count;
            float h = Mathf.Min(rows.Count * PopupRowH, PopupMaxH);
            // the ships' and the captains' lists carry a note beside the name: wider than their buttons
            float pw = drop == Drop.Ship || drop == Drop.Captain ? Mathf.Max(under.width, 600f) : under.width;
            float px = Mathf.Min(under.x, W - Pad - pw);
            float py = under.yMax + 2f + h <= winH - 6f ? under.yMax + 2f : Mathf.Max(6f, under.y - 2f - h);
            popupRect = new Rect(px, py, pw, h);
            popupScroll = Mathf.Clamp(popupScroll, 0f, Mathf.Max(0f, rows.Count * PopupRowH - h));
            Fill(new Rect(popupRect.x - 1, popupRect.y - 1, popupRect.width + 2, popupRect.height + 2), new Color(0.55f, 0.48f, 0.32f, 1f));
            Fill(popupRect, new Color(0.13f, 0.14f, 0.17f, 1f));
            PadNav.Layer(PadNav.ShipSelectList);   // the pad (#155): the open list takes the focus; ✕ picks a row
            GUI.BeginGroup(popupRect);
            var mouse = Event.current.mousePosition;
            // the name column as wide as the longest name (bold, as the chosen row is drawn), the rest for the note
            float nameW = 0f;
            foreach (var row in rows) nameW = Mathf.Max(nameW, popupRowOn.CalcSize(new GUIContent(row.name)).x);
            nameW = Mathf.Min(nameW + 8f, drop == Drop.Ship || drop == Drop.Captain ? popupRect.width * 0.6f : popupRect.width);
            System.Action picked = null;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = new Rect(0, i * PopupRowH - popupScroll, popupRect.width, PopupRowH);
                if (PadNav.Button(r, GUIContent.none, GUIStyle.none)) picked = rows[i].pick;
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
            if (picked != null)
            {
                drop = Drop.None;
                picked();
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
            // The sides are the lists above (#214); here only how they start, and target practice
            EnsureSides();
            bool drill = practice && teams[0][0].human;
            float bw = (panel.width - 28 - 8) / 2f;
            bool was = GUI.enabled;
            GUI.enabled = was && !drill;
            if (PadNav.Button(new Rect(panel.x + 14, panel.y + 40, bw, 34), "Команди окремо", !mixed ? smallChosen : small)) mixed = false;
            if (PadNav.Button(new Rect(panel.x + 14 + bw + 8, panel.y + 40, bw, 34), "Усі впереміш", mixed ? smallChosen : small)) mixed = true;
            GUI.enabled = was && teams[0][0].human;   // the dummy is for the player's own guns
            if (PadNav.Button(new Rect(panel.x + 14, panel.y + 80, panel.width - 28, 34), "Стрільби по мішені", drill ? smallChosen : small)) practice = !drill;
            GUI.enabled = was;
            string modeNote = drill ? "Манекен замість ворога, команди в бій не йдуть."
                : mixed ? "Кораблі обох команд розкидані навколо тебе, кожен на своєму курсі."
                : "Вороги разом за ~550 м, союзники поруч із тобою.";
            if (!teams[0][0].human) modeNote += " Твоїм кораблем керує бот — бій дивишся збоку.";
            GUI.Label(new Rect(panel.x + 14, panel.y + 122, panel.width - 28, 60), modeNote, note);

            bool ready = MapReady && !seedDirty;
            was = GUI.enabled;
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

            // The sides' lists take the height of the map beside them and scroll inside it (#214)
            float leftW = W - 2 * Pad - Gap - MapW;
            float mapH = 32f + MapW + 10f + 38f + 40f;
            float topH = mapH;
            float H = 62f + topH + Gap + PanelH + Pad;
            winH = H;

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

            // Left: the two sides
            SidesPanel(new Rect(Pad, 62f, leftW, topH));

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
            if (drop != Drop.None) PopupDraw(dropAnchor);

            GUI.matrix = oldMatrix;
        }
    }
}
