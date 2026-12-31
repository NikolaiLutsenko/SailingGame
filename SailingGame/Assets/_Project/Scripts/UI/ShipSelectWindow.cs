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
    public partial class ShipSelectWindow : MonoBehaviour
    {
        [System.Serializable]
        public class Entry
        {
            public string title, note, shipClass;
            // what is shown and reckoned of her without her model (GraphicsTestSceneBuilder.WriteEntry)
            public Nation nation;
            public string stats;
            public int guns, crew;
            public float knots, turn, draft, safeDepth, mastTop, classSpeed;
            public SailPolar polar;

            [System.NonSerialized] ShipModel model;
            [System.NonSerialized] ResourceRequest loading;
            [System.NonSerialized] ShipTeam madePlayer;
            [System.NonSerialized] ShipAI made1, made2, madeAlly;

            /// <summary>Her own ship if she has been made, else null.</summary>
            public ShipTeam MadePlayer => madePlayer;
            // Made switched off at the first asking; her model is read at once if <see cref="Load"/> has not brought it
            public ShipTeam player => madePlayer != null ? madePlayer : madePlayer = Make(false, shipClass, ShipTeam.PlayerTeam);
            public ShipAI enemy1 => made1 != null ? made1 : made1 = NewBot("Enemy1", 1);
            public ShipAI enemy2 => made2 != null ? made2 : made2 = NewBot("Enemy2", 1);
            public ShipAI ally => madeAlly != null ? madeAlly : madeAlly = NewBot("Ally", ShipTeam.PlayerTeam);

            /// <summary>Her model from the disk, without holding the frame.</summary>
            public System.Collections.IEnumerator Load()
            {
                if (model != null) yield break;
                var read = loading ??= Resources.LoadAsync<ShipModel>(ShipModel.Folder + shipClass);
                while (!read.isDone) yield return null;
                model = read.asset as ShipModel;
                loading = null;
            }

            /// <summary>How she sails, from her own sails and guns: of her made ship if there is one, else of her model, which is read
            /// from the disk meanwhile (null). What the career changes in a ship goes here into both (#386).</summary>
            public SailLaw Law()
            {
                if (madePlayer != null) return madePlayer.GetComponent<ShipHelmControl>().Law();
                if (model == null)
                {
                    loading ??= Resources.LoadAsync<ShipModel>(ShipModel.Folder + shipClass);
                    if (!loading.isDone) return null;
                    model = loading.asset as ShipModel;
                    loading = null;
                    if (model == null) { Debug.LogError($"[Ships] {title}: no model in Resources/{ShipModel.Folder}{shipClass}"); return null; }
                }
                return model.player.GetComponent<ShipHelmControl>().Law();
            }

            public ShipAI NewBot(string name, int team)
            {
                var ship = Make(true, name, team);
                return ship != null ? ship.GetComponent<ShipAI>() : null;
            }

            /// <summary>Every made ship off.</summary>
            public void Hide()
            {
                if (madePlayer != null) madePlayer.gameObject.SetActive(false);
                foreach (var ai in new[] { made1, made2, madeAlly }) if (ai != null) ai.gameObject.SetActive(false);
            }

            ShipTeam Make(bool bot, string name, int team)
            {
                float t0 = Time.realtimeSinceStartup;
                if (model == null) model = Resources.Load<ShipModel>(ShipModel.Folder + shipClass);
                var prefab = model == null ? null : bot ? model.bot : model.player;
                if (prefab == null) { Debug.LogError($"[Ships] {title}: no model in Resources/{ShipModel.Folder}{shipClass}"); return null; }
                // under a switched-off holder, so that she does not wake before she is placed
                var holder = new GameObject("Ship being made");
                holder.SetActive(false);
                var go = Instantiate(prefab, holder.transform);
                go.SetActive(false);
                go.transform.SetParent(null, false);
                if (Application.isPlaying) Destroy(holder);
                else { DestroyImmediate(holder); go.hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild; }
                go.name = name;
                go.transform.position = new Vector3(0f, -go.GetComponent<ShipHull>().waterlineY, 0f);
                var ship = go.GetComponent<ShipTeam>();
                ship.team = team;
                Debug.Log($"[Ships] {title}: {name} made in {(Time.realtimeSinceStartup - t0) * 1000f:F0} ms");
                return ship;
            }
        }

        public Entry[] ships = new Entry[0];

        /// <summary>The chosen ship grounds in water shallower than this, m; 0: none is chosen.</summary>
        float PlayerGrounds()
        {
            if (ships.Length == 0) return 0f;
            return ships[Mathf.Clamp(playerIndex, 0, ships.Length - 1)].safeDepth;
        }
        public BattleManager battle;
        public ShipCamera shipCamera;
        public int playerIndex, enemyIndex;
        // ---- the two sides (#214, M11.3): 0 — mine (its first ship is the player's place), 1 — the enemy's
        /// <summary>Ships a side at most (#214, #251). Not over 10: the replay's roles 10 + i and 20 + j would meet (ReplayRecorder).</summary>
        public const int MaxTeam = 10;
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
        /// <summary>Target practice: both fleets are stationary except for the player.</summary>
        bool practice;
        bool arcadeSailing;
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

        bool chosenOnce, startFailed;

        internal void ShowStartFailure()
        {
            OpenChoice();
            startFailed = true;
        }

        // ------------------------------------------------------------------ layout (unscaled; the whole window scales to fit the screen)

        const float W = 1120f, Pad = 24f, MapW = 340f, LabelW = 180f, RowH = 34f, PanelH = 340f, Gap = 16f;
        const float DialR = 84f, CenterR = 0.56f;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.97f);
        static readonly Color PanelBack = new Color(0.10f, 0.11f, 0.14f, 1f);
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);

        GUIStyle title, head, sub, text, note, noteLine, noteGold, noteCenter, button, chosen, go, small, smallChosen, dialLabel, dialGold, dialCenter, dialCenterGold,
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

        System.Collections.IEnumerator Start()
        {
            while (WorldSceneLoader.Pending) yield return null;
            if (battle != null) practice = battle.startMode == BattleManager.BattleMode.TargetPractice;
            Recall();
            SyncHeads();
            // only the chosen player's ship lives; the others wait switched off
            bool preview = !BattleSession.Loading && !QuickStart.Active && !CareerScreen.Booting && !ArenaRunner.On;
            for (int i = 0; i < ships.Length; i++) SetPlayerActive(i, preview && i == playerIndex);
            // the game starts in the main menu: its «В бій» opens this (M11.8); the quick start begins its battle itself (M11.9)
            if (!MainMenu.Wanted && !QuickStart.Active && !CareerScreen.Booting && !BattleSession.Loading && !ArenaRunner.On) Open();
        }

        void Update()
        {
            if (BattleSession.Loading || WorldSceneLoader.Pending) return;
            // Esc and the pad's ○ / Options (#155): PadInput.Cancel, once a frame for the thing on top
            var kb = Keyboard.current;
            bool enter = kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
            if (!IsOpen) { if (kb != null && kb.f4Key.wasPressedThisFrame && !StatsWindow.IsOpen && !SettingsWindow.IsOpen && !CareerScreen.IsOpen && !CareerVoyage.Active) Open(); }
            else if (SettingsWindow.IsOpen) { if (PadInput.Cancel()) SettingsWindow.Close(); }
            else if (CaptainBuilderWindow.IsOpen) { if (PadInput.Cancel()) CaptainBuilderWindow.Close(); }
            else if (drop != Drop.None) { if (PadInput.Cancel()) drop = Drop.None; }
            else if (namingMap != null && (enter || PadInput.Cancel())) { if (enter) CommitName(); else CancelName(); }
            else if (mapsOpen && !enter && PadInput.Cancel()) CloseMaps();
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
                var own = MapHistory.Default;   // the list's top map to begin with (#393): the biome goes with it
                if (own.HasValue && wdb != null && wdb.Biome != null && !wdb.Biome.openSea && !IslandMap.Instance.NextOpenSea)
                {
                    IslandMap.Instance.EnsureNext();
                    if (IslandMap.Instance.NextSeed == own.Value.seed && IslandMap.Instance.NextIce == own.Value.ice)
                        FitMapBiome(own.Value.ice, MapHistory.Find(own.Value.seed, own.Value.ice)?.biome);
                }
                if (wdb != null && wdb.Biome != null)
                    IslandMap.Instance.ChooseNextBiome(wdb.Biome.openSea, IsNorth(wdb.Biome));
                else IslandMap.Instance.EnsureNext();
            }
        }

        void Close()
        {
            CloseMaps();
            IsOpen = false;
            drop = Drop.None;
            SailingGame.Core.GameTime.Release(this);
        }

        void SetPlayerActive(int i, bool on)
        {
            if (i < 0 || i >= ships.Length) return;
            var ship = on ? ships[i].player : ships[i].MadePlayer;
            if (ship != null) ship.gameObject.SetActive(on);
            if (on && ship != null && shipCamera != null) { shipCamera.target = ship.transform; shipCamera.SnapToConfigured(); }
        }

        /// <summary>
        /// The battle with what is chosen now, without a click (IslandViewCapture's -captureIslands). False while the
        /// map is still being made.
        /// </summary>
        public bool StartNow()
        {
            if (BattleSession.Loading) return false;
            if (!IsOpen) return true;
            if (!MapReady) return false;
            Apply();
            return !IsOpen && !BattleSession.Loading;
        }

        QuickStart.Battle currentRequest;
        static readonly System.Random launchSeeds = new System.Random();

        internal bool Restart(BattleManager.BattleMode mode, bool nextLevel)
        {
            if (currentRequest == null || BattleSession.Loading) return false;
            var request = JsonUtility.FromJson<QuickStart.Battle>(JsonUtility.ToJson(currentRequest));
            request.mode = (int)mode;
            request.x = request.z = request.yaw = 0f;
            request.startSeed = launchSeeds.Next(1, int.MaxValue);
            request.spotSeed = launchSeeds.Next(1, int.MaxValue);
            request.weatherSeed = launchSeeds.Next(1, 1 << 24);
            request.playerSails = request.enemySails = null;
            if (mode == BattleManager.BattleMode.TargetPractice) request.mine[0].human = true;
            if (nextLevel)
            {
                request.difficulty = (request.difficulty + 1) % Mathf.Max(1, battle.difficulties.Length);
                foreach (var row in request.mine) row.level = request.difficulty;
                foreach (var row in request.foes) row.level = request.difficulty;
            }
            var map = IslandMap.Instance;
            if (map != null)
            {
                var biome = WeatherSystem.Instance != null ? QuickStart.Named(WeatherSystem.Instance.database.biomes, request.biome) : null;
                if (biome != null && biome.openSea) map.SetNextOpenSea(true);
                else map.StartFirst(request.mapSeed, request.ice);
            }
            return BattleSession.StartNew(gameObject.scene.buildIndex, request, true);
        }

        // ------------------------------------------------------------------ the sides' data (#214)

        int ShipByTitle(string t) => System.Array.FindIndex(ships, e => e != null && e.title == t);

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
                int own = first != null ? (int)first.nation : -1;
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
            if (!pool.TryGetValue(type, out var list)) pool[type] = list = new List<ShipAI>();
            while (list.Count <= nth)
            {
                var made = ships[type].NewBot("Bot", 1);
                if (made == null) return null;
                list.Add(made);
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

        void Apply()
        {
            if (ships.Length == 0 || battle == null || BattleSession.Loading) return;
            startFailed = false;
            CommitSeed();
            if (!MapReady) return;
            SyncHeads();
            if (!NotKept) Remember();
            dials.RollUnchosen();
            var map = IslandMap.Instance;
            var biome = WeatherSystem.Instance != null ? WeatherSystem.Instance.database.Biome : null;
            var request = new QuickStart.Battle
            {
                mine = Rows(teams[0]), foes = Rows(teams[1]),
                player = PlayerTitle, enemy = EnemyTitle,
                mode = (int)(practice && teams[0][0].human ? BattleManager.BattleMode.TargetPractice : BattleManager.BattleMode.Fleet),
                difficulty = battle.difficultyIndex,
                flagMine = flags[0], flagFoes = flags[1], mixed = mixed, arcadeSailing = arcadeSailing,
                biome = biome != null ? biome.name : null,
                time = dials.time != null ? dials.time.name : null,
                state = dials.state != null ? dials.state.name : null,
                clouds = dials.cloudsChoice != null ? dials.cloudsChoice.name : null,
                precipitation = dials.precipitation.HasValue ? (int)dials.precipitation.Value : -1,
                weatherSeed = launchSeeds.Next(1, 1 << 24),
                mapSeed = map != null && !map.NextOpenSea ? map.NextSeed : 0,
                ice = map != null && !map.NextOpenSea && map.NextIce,
                startSeed = launchSeeds.Next(1, int.MaxValue), spotSeed = launchSeeds.Next(1, int.MaxValue),
                captains = SelectedCaptains(),
            };
            if (BattleSession.StartNew(gameObject.scene.buildIndex, request, true)) Close();
        }

        QuickStart.CaptainEntry[] SelectedCaptains()
        {
            var entries = new List<QuickStart.CaptainEntry>();
            void Add(Member member, string name)
            {
                if (member.captain != null)
                    entries.Add(new QuickStart.CaptainEntry { ship = name, captain = member.captain.ToJson() });
            }
            if (!teams[0][0].human) Add(teams[0][0], "Flagship");
            for (int i = 1; i < teams[0].Count; i++) Add(teams[0][i], i == 1 ? "Ally" : "Ally" + i);
            for (int i = 0; i < teams[1].Count; i++) Add(teams[1][i], "Enemy" + (i + 1));
            return entries.ToArray();
        }

        /// <summary>The models of these types (by title or class) from the disk, all at once, under the loading screen.</summary>
        internal System.Collections.IEnumerator LoadShips(IEnumerable<string> which)
        {
            float t0 = Time.realtimeSinceStartup;
            var wanted = new HashSet<string>(which);
            var going = new List<Coroutine>();
            foreach (var e in ships) if (wanted.Contains(e.title) || wanted.Contains(e.shipClass)) going.Add(StartCoroutine(e.Load()));
            foreach (var g in going) yield return g;
            Debug.Log($"[Ships] {going.Count} of {ships.Length} models loaded in {Time.realtimeSinceStartup - t0:F1} s");
        }

        /// <summary>Bind a launch description to untouched templates in the newly loaded scene.</summary>
        internal bool StartPrepared(QuickStart.Battle request, bool remember)
        {
            if (battle == null || !MapReady ||
                !TakeSides(request.mine, request.foes, null, null, request.player, request.enemy, request.mode, request.difficulty, null))
                return false;
            var mode = (BattleManager.BattleMode)request.mode;
            if (!System.Enum.IsDefined(typeof(BattleManager.BattleMode), mode)) return false;
            bool drill = mode == BattleManager.BattleMode.TargetPractice;
            var mine = teams[0];
            var foes = teams[1];
            if (drill) mine[0].human = true;
            flags[0] = request.flagMine;
            flags[1] = request.flagFoes;
            mixed = request.mixed;
            practice = drill;
            arcadeSailing = request.arcadeSailing;
            EnsureSides();
            battle.difficultyIndex = Mathf.Clamp(request.difficulty, 0, Mathf.Max(0, battle.difficulties.Length - 1));

            var taken = new Dictionary<int, int>();
            var levels = new Dictionary<ShipAI, AIDifficulty>();
            ShipAI Bot(Member member, string name)
            {
                taken.TryGetValue(member.ship, out int nth);
                taken[member.ship] = nth + 1;
                var ai = Take(member.ship, nth);
                if (ai == null) return null;
                ai.name = name;
                levels[ai] = Level(member.level);
                return ai;
            }

            var own = mine[0].human ? null : Bot(mine[0], "Flagship");
            if (!mine[0].human && own == null) return false;
            var ship = own != null ? own.GetComponent<ShipTeam>() : ships[playerIndex].player;
            if (ship == null) return false;
            var hull = ship.GetComponent<ShipHull>();
            ship.transform.SetPositionAndRotation(
                new Vector3(request.x, hull != null ? -hull.waterlineY : ship.transform.position.y, request.z),
                Quaternion.Euler(0f, request.yaw, 0f));
            ship.team = ShipTeam.PlayerTeam;

            var allies = new List<ShipAI>();
            var enemies = new List<ShipAI>();
            for (int i = 1; i < mine.Count; i++)
            {
                var ally = Bot(mine[i], i == 1 ? "Ally" : "Ally" + i);
                if (ally == null) return false;
                allies.Add(ally);
            }
            for (int i = 0; i < foes.Count; i++)
            {
                var enemy = Bot(foes[i], "Enemy" + (i + 1));
                if (enemy == null) return false;
                enemies.Add(enemy);
            }
            if ((mode == BattleManager.BattleMode.OneVsTwo || mode == BattleManager.BattleMode.TwoVsTwo) && enemies.Count != 2 ||
                mode == BattleManager.BattleMode.TwoVsTwo && allies.Count != 1) return false;

            battle.player = ship;
            if (mine[0].human && ship.TryGetComponent<ShipHelmControl>(out var helm))
                helm.ArcadeSailing = arcadeSailing;
            battle.enemies = enemies.ToArray();
            battle.allies = allies.ToArray();
            battle.ally = mode == BattleManager.BattleMode.TwoVsTwo ? allies[0] : null;
            battle.levelOf = levels;
            battle.mixedStart = mixed;
            Flag(ship, flags[0]);
            foreach (var ally in allies) Flag(ally, flags[0]);
            foreach (var enemy in enemies) Flag(enemy, flags[1]);

            begunMine = Rows(mine);
            begunFoes = Rows(foes);
            begunFlagMine = flags[0];
            begunFlagFoes = flags[1];
            begunMixed = mixed;
            var weather = WeatherSystem.Instance;
            if (weather != null && weather.database != null)
            {
                weather.database.chosenBiome = QuickStart.Named(weather.database.biomes, request.biome);
                TakeWeather(request, weather.database);
            }
            var islands = IslandMap.Instance;
            if (islands != null && !islands.NextOpenSea) islands.UseNext();
            // the map's picture is the next map's only until the battle takes it (#393)
            var picture = islands != null && !islands.NextOpenSea ? islands.NextMinimap : null;
            battle.startRng = new System.Random(request.startSeed);
            if (islands != null) islands.spotSeed = (ulong)(uint)request.spotSeed;
            battle.weatherSeed = request.weatherSeed;
            battle.fixedCaptains = QuickStart.Captains(request);
            if (!string.IsNullOrEmpty(request.playerSails)) SailSet.Next = (request.playerSails, request.enemySails);
            bool started;
            try { started = battle.Begin(mode); }
            finally
            {
                battle.startRng = null;
                battle.weatherSeed = 0;
                battle.fixedCaptains = null;
                SailSet.Next = null;
                if (islands != null) islands.spotSeed = 0;
            }
            if (!started) return false;
            currentRequest = JsonUtility.FromJson<QuickStart.Battle>(JsonUtility.ToJson(request));
            currentRequest.mine = begunMine;
            currentRequest.foes = begunFoes;
            if (shipCamera != null) { shipCamera.target = ship.transform; shipCamera.SnapToConfigured(); }
            Close();
            chosenOnce = true;
            if (remember)
            {
                var kept = QuickStart.Capture(battle, PlayerTitle, EnemyTitle, request.startSeed, request.spotSeed);
                if (mode == BattleManager.BattleMode.Fleet) kept.yaw = request.yaw;   // mixed positions use the original frame
                FillSides(kept);
                QuickStart.Remember(kept);
                if (islands != null && islands.Map != null && !islands.OpenSea)
                    MapHistory.Played(islands.lastSeed, islands.Map.ice != null, (int)islands.Map.theme, request.biome, picture);
            }
            return true;
        }

        /// <summary>
        /// The career's ship at an island, in a freshly loaded scene whose next map is the career's square (M22.9): exactly
        /// where she was left there, or, come from the paper map, on the nearest good water.
        /// </summary>
        internal bool StartVoyage(SailingGame.Career.CareerState career)
        {
            var islands = IslandMap.Instance;
            var weather = WeatherSystem.Instance;
            int k = System.Array.FindIndex(ships, e => e != null && e.shipClass == career.ActiveShip.shipClass);
            if (battle == null || islands == null || weather == null || weather.database == null || k < 0 || !islands.ShowPlace()) return false;
            var ship = ships[k].player;
            var hull = ship.GetComponent<ShipHull>();
            float x = (float)(career.x - SailingGame.MapGen.WorldTerrain.X(career.Place, islands.settings)),
                  z = (float)(career.z - SailingGame.MapGen.WorldTerrain.Z(career.Place, islands.settings));
            bool resumed = career.atIsland;
            if (!resumed || !islands.GroundAt(new Vector3(x, 0f, z), out float ground) || ground > 0f)
            {
                resumed = false;
                if (!islands.SeaSpot(ref x, ref z, hull.Draft)) return false;
            }
            Vector3 bow = Quaternion.Euler(0f, career.heading, 0f) * Vector3.forward;
            ship.transform.SetPositionAndRotation(new Vector3(x, -hull.waterlineY, z), Quaternion.LookRotation(bow * hull.bowSign, Vector3.up));
            ship.team = ShipTeam.PlayerTeam;
            playerIndex = k;

            battle.player = ship;
            battle.enemies = new ShipAI[0];
            battle.allies = new ShipAI[0];
            battle.ally = null;
            battle.levelOf = null;
            battle.enemyCaptain = null;
            var db = weather.database;
            var biome = CareerVoyage.Caribbean(db);
            if (biome != null) db.chosenBiome = biome;
            var given = VoyageRoute.Weather;   // the stand's: a battle's weather, and it stands as in one
            if (given != null)
            {
                TakeWeather(given, db);
                battle.weatherSeed = given.weatherSeed;
            }
            else battle.voyageWeather = () => CareerVoyage.SetWeather(career);
            bool started;
            try { started = battle.Begin(BattleManager.BattleMode.Voyage); }
            finally { battle.voyageWeather = null; battle.weatherSeed = 0; }
            if (!started) return false;
            career.atIsland = true;
            CareerVoyage.Begin(career, ship, resumed);
            if (shipCamera != null) { shipCamera.target = ship.transform; shipCamera.SnapToConfigured(); }
            return true;
        }

        void TakeWeather(QuickStart.Battle from, WeatherDatabase db)
        {
            battle.battleTime = QuickStart.Named(db.times, from.time);
            battle.battleState = QuickStart.Named(db.states, from.state);
            battle.battleClouds = QuickStart.Named(db.cloudiness, from.clouds);
            battle.battlePrecipitation = from.precipitation >= 0 ? (Precipitation?)from.precipitation : null;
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
            public bool mixed, practice, arcadeSailing;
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
                flagMine = flags[0], flagFoes = flags[1], mixed = mixed, practice = practice, arcadeSailing = arcadeSailing,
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
            arcadeSailing = c.arcadeSailing;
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
            noteGold = new GUIStyle(noteLine) { fontStyle = FontStyle.Bold };
            noteGold.normal.textColor = Gold;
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
            return e.stats;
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
                        islands.ChooseNextBiome(b.openSea, IsNorth(b));
                    }
                    bx += bw + 4f;
                }
            }

            if (dropFocus && Event.current.type == EventType.Repaint) { GUI.FocusControl(null); dropFocus = false; }
            float y = img.yMax + 10;
            const float mapsW = SeedButtonW;
            if (PadNav.Button(new Rect(r.xMax - mapsW, y, mapsW, 32), "Мапи", mapsOpen ? smallChosen : small)) ToggleMaps();
            if (mapsOpen) MapList(img, islands);
            if (mapsOpen) MapDefault(new Rect(r.x, y + 40f, r.width, 30f));   // not else: a map picked just now closes the list
            if (islands.NextOpenSea)
            {
                if (mapsOpen) return;
                // M21.1.1: the open sea — nothing to show and no seed to choose
                Fill(img, new Color(0.07f, 0.19f, 0.28f, 1f));
                GUI.Label(new Rect(img.x + 16, img.y, img.width - 32, img.height),
                    "Відкрите море\n\nОстровів нема: лише море й погода.", textCenter);
                return;
            }

            // the picture: made on the map's worker thread, here only copied into a texture
            // v16: the shoals the chosen ship grounds on (M16.6) are marked
            var px = islands.NextMinimapFor(PlayerGrounds());
            if (px != null && px != shownPixels && Event.current.type == EventType.Repaint)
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

            var known = ShownMap(islands);
            if (known != null && known.Stale && islands.NextMinimap != null && islands.NextMap != null && Event.current.type == EventType.Repaint)
            {
                MapHistory.Redrawn(known.Key, (int)islands.NextMap.theme, islands.NextMinimap);
                if (mapPictures.TryGetValue(known.Key, out var old)) { if (old != null) Destroy(old); mapPictures.Remove(known.Key); }
                known = ShownMap(islands);
            }
            if (!mapsOpen) BigMap(img, islands, ready, known);
            SeedRow(r, y, islands, known);
        }

        /// <summary>The map of the next battle, or how far it is made (over its kept picture, if it is one of the last maps).</summary>
        void BigMap(Rect img, IslandMap islands, bool ready, MapHistory.Entry known)
        {
            Fill(new Rect(img.x - 1, img.y - 1, img.width + 2, img.height + 2), new Color(0.55f, 0.48f, 0.32f, 1f));
            var kept = !ready && !islands.NextFailed && known != null && !known.Stale ? MapPicture(known.Key) : null;
            if (kept != null)
            {
                GUI.DrawTexture(img, kept, ScaleMode.StretchToFill, false);
                Fill(new Rect(img.x, img.yMax - 40f, img.width, 40f), new Color(0f, 0f, 0f, 0.6f));
            }
            else if (minimap != null)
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
                if (kept == null) GUI.Label(img, islands.NextFailed ? "Мапа не вийшла (див. Console)" : "Малюю мапу…", headCenter);
                // M19.16 (the user: the map takes longer to make — show its stages): a small bar and the stage's name
                if (!islands.NextFailed)
                {
                    var bar = new Rect(img.x + img.width * 0.15f, kept != null ? img.yMax - 32f : img.center.y + 22, img.width * 0.7f, 6);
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
        }

        /// <summary>«Нова», «Копія» and «Мапи» are of one width, 6 apart, after the seed's field.</summary>
        const float SeedFieldEnd = 154f, SeedButtonW = (MapW - SeedFieldEnd - 3f * 6f) / 3f;

        void SeedRow(Rect r, float y, IslandMap islands, MapHistory.Entry known)
        {
            // the seed: type or paste someone's seed; the dice — a new random map; copy — to share it
            GUI.Label(new Rect(r.x, y, 40, 32), "Seed", sub);
            GUI.SetNextControlName("seed");
            string typed = GUI.TextField(new Rect(r.x + 40, y, SeedFieldEnd - 40, 32), seedText, 11, field);
            if (typed != seedText)
            {
                var clean = new System.Text.StringBuilder();
                foreach (char ch in typed) if (char.IsDigit(ch) || (ch == '-' && clean.Length == 0)) clean.Append(ch);
                seedText = clean.ToString();
                seedDirty = true;
                seedEditedAt = Time.realtimeSinceStartup;
            }
            seedFocused = GUI.GetNameOfFocusedControl() == "seed";
            if (seedDirty && (commitSeedNow || Time.realtimeSinceStartup - seedEditedAt > 0.7f) && Event.current.type == EventType.Repaint)
            {
                if (commitSeedNow) GUI.FocusControl(null);
                commitSeedNow = false;
                CommitSeed();
            }
            if (PadNav.Button(new Rect(r.x + SeedFieldEnd + 6, y, SeedButtonW, 32), "Нова", small))
            {
                GUI.FocusControl(null);
                seedDirty = false;
                if (mapsOpen) CloseMaps();
                islands.SetNextSeed(0);
            }
            if (PadNav.Button(new Rect(r.x + SeedFieldEnd + 12 + SeedButtonW, y, SeedButtonW, 32), "Копія", small))
                GUIUtility.systemCopyBuffer = islands.NextSeed.ToString();
            if (mapsOpen) return;   // the list's own row is there
            y += 38;
            var map = islands.NextMap;
            string info = map != null && map.ice != null
                ? $"Льодові поля: {map.ice.iceShare * 100f:F0}% мапи · айсбергів: {map.ice.bergs.Count} · проходів: {map.ice.passages}"
                : map != null ? $"Тема: {ThemeName(map.theme)} · островів: {map.islands.Count} · генератор v{map.version}" : " ";
            GUI.Label(new Rect(r.x, y, r.width, 20), info, noteLine);
            if (known != null && !string.IsNullOrEmpty(known.name)) GUI.Label(new Rect(r.x, y + 20, r.width, 20), "★ " + known.name, noteGold);
            else GUI.Label(new Rect(r.x, y + 20, r.width, 20), "Свій seed — встав у поле; «Копія» — щоб поділитись.", noteLine);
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
            // The sides are the lists above (#214); here their start and the player's sailing model.
            EnsureSides();
            bool drill = practice && teams[0][0].human;
            float bw = (panel.width - 28 - 8) / 2f;
            bool was = GUI.enabled;
            GUI.enabled = was && !drill;
            if (PadNav.Button(new Rect(panel.x + 14, panel.y + 40, bw, 34), "Команди окремо", !mixed ? smallChosen : small)) mixed = false;
            if (PadNav.Button(new Rect(panel.x + 14 + bw + 8, panel.y + 40, bw, 34), "Усі впереміш", mixed ? smallChosen : small)) mixed = true;
            GUI.enabled = was && teams[0][0].human;
            if (PadNav.Button(new Rect(panel.x + 14, panel.y + 80, panel.width - 28, 34), "Стрільби", drill ? smallChosen : small)) practice = !drill;
            GUI.enabled = was;
            string modeNote = drill ? "Союзники ліворуч, вороги праворуч під усіма вітрилами. Крок між кораблями 100 м, ближче ті, хто вище в списку."
                : mixed ? "Кораблі розкидані навколо тебе й одразу йдуть під вітрилами."
                : "Команди йдуть назустріч на різних галсах. Між найближчими противниками 1,3–1,5 км.";
            if (startFailed) modeNote = "Не вдалося почати бій із цими налаштуваннями. Спробуй інший сід або розстановку.";
            if (!teams[0][0].human) modeNote += " Твоїм кораблем керує бот — бій дивишся збоку.";
            GUI.Label(new Rect(panel.x + 14, panel.y + 122, panel.width - 28, 60), modeNote, note);

            GUI.enabled = was && teams[0][0].human;
            if (PadNav.Button(new Rect(panel.x + 14, panel.yMax - 148, bw, 34), "Аркадний", arcadeSailing ? smallChosen : small)) arcadeSailing = true;
            if (PadNav.Button(new Rect(panel.x + 14 + bw + 8, panel.yMax - 148, bw, 34), "Симуляторний", !arcadeSailing ? smallChosen : small)) arcadeSailing = false;
            GUI.enabled = was;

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

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => IsOpen, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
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
