using System.Collections;
using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using SailingGame.UI.Toolkit;
using SailingGame.World;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Test battles (MECHANICS.md M11.9): every battle begun from the new battle window is written to QuickStart.json
    /// beside the game (the folder of the .exe; in the editor, the project's) as a slot — the ships, the captains, the
    /// mode, the biome, the weather (its seed), the time of day, the map's seed, the start's layout, the sails. With
    /// "record the last battles" on there are up to <see cref="MaxSlots"/> of them (★ pinned ones stay), else one.
    /// The quick start box: the next launch skips the main menu and begins the last slot played, or goes on with the
    /// career the game was closed from (<see cref="CareerPlayed"/>). Esc lists the slots in
    /// test mode and begins one at once. -slot N / -slotFile &lt;file&gt; begin one from the command line, capture runs too.
    /// In test mode the maps are kept whole on disk (QuickStart/maps, IslandMap.GameCache.cs): a slot's map is read, not made.
    /// One file per game folder, not the registry: two or three copies of the game on one machine each keep their own.
    /// The arena ignores all of it; capture runs only take -slot / -slotFile.
    /// </summary>
    public class QuickStart : MonoBehaviour
    {
        [System.Serializable]
        public class CaptainEntry
        {
            public string ship;
            public Captain.Json captain;
        }

        /// <summary>Everything a battle was begun with (asset names, not indices: a new ship or time in the base does not shift them).</summary>
        [System.Serializable]
        public class Battle
        {
            public string player, enemy;
            public int mode, difficulty;
            public CaptainEntry[] captains = new CaptainEntry[0];
            public string biome, time, state, clouds;
            public int precipitation = -1;   // -1: not chosen
            public int weatherSeed, mapSeed;
            public bool ice;
            public int startSeed, spotSeed;
            public float x, z, yaw;
            public string playerSails, enemySails;
            // A fleet battle (#214, M11.3): each side's ships in order (mine[0] — the player's place); none: a battle
            // of before, its sides come from player / enemy / mode
            public Row[] mine, foes;
            /// <summary>Each side's ensign: a Nation's number, −1 — every ship her own.</summary>
            public int flagMine = -1, flagFoes = -1;
            public bool mixed;
            public bool arcadeSailing;
        }

        /// <summary>One ship of a side: her type (the title), the bot's level, and whether the player sails her himself.</summary>
        [System.Serializable]
        public class Row
        {
            public string ship;
            public int level = 1;
            public bool human;
        }

        /// <summary>A kept battle: also the format of a -slotFile (a bare Battle is read too).</summary>
        [System.Serializable]
        public class Slot
        {
            public long id;
            public string label, when;
            public bool pinned;
            public Battle battle;
        }

        [System.Serializable]
        class Store
        {
            public bool enabled;    // quick start: the next launch begins the last slot played
            public bool record;     // keep the last MaxSlots battles, not one
            public bool devDiagnostics;
            public bool devShipDistance, devWorldLoad;
            public long last;       // the slot played last
            public int career;      // the career's save slot being played; 0: none, or a battle since
            public Slot[] slots = new Slot[0];
            public Battle battle;   // the file before the slots (2026-12-12): read once into the first slot
        }

        public const int MaxSlots = 10;
        /// <summary>Map files kept beyond the slots' own: the next battle's map, being written meanwhile.</summary>
        const int SpareMaps = 3;
        const float MapMaxSeconds = 120f;

        static Store store;
        static bool? active;
        static bool launchDecided;
        static Battle launch;
        static QuickStart instance;

        static string Folder => Path.GetDirectoryName(Application.dataPath) ?? ".";
        static string FilePath => Path.Combine(Folder, "QuickStart.json");
        static string MapsDir => Path.Combine(Folder, "QuickStart", "maps");

        static string[] Args => System.Environment.GetCommandLineArgs();

        static string Arg(string name)
        {
            var a = Args;
            for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
            return null;
        }

        static bool Arena
        {
            get
            {
                if (Application.isBatchMode) return true;
                foreach (var a in Args) if (a.StartsWith("-arena")) return true;
                return false;
            }
        }

        /// <summary>The arena and the capture runs: the box, the recording and the slots' list are not theirs.</summary>
        static bool Ignored
        {
            get
            {
                if (Arena) return true;
                foreach (var a in Args) if (a.StartsWith("-capture")) return true;
                return false;
            }
        }

        /// <summary>This launch begins a battle given on the command line (-slot N, -slotFile &lt;file&gt;): capture runs too.</summary>
        public static bool FromArgs => !Arena && (Arg("-slot") != null || Arg("-slotFile") != null);

        /// <summary>Quick start or recording on, or a slot from the command line: cache the maps.</summary>
        public static bool TestMode => FromArgs || (!Ignored && (Data.enabled || Data.record));

        static Store Data
        {
            get
            {
                if (store != null) return store;
                store = new Store();
                try { if (File.Exists(FilePath)) store = JsonUtility.FromJson<Store>(File.ReadAllText(FilePath)) ?? new Store(); }
                catch (System.Exception e) { Debug.LogWarning($"[QuickStart] {FilePath} not read: {e.Message}"); }
                store.slots ??= new Slot[0];
                if (store.slots.Length == 0 && store.battle != null && !string.IsNullOrEmpty(store.battle.player))
                {
                    store.slots = new[] { new Slot { id = 1, label = LabelOf(store.battle), when = "", battle = store.battle } };
                    store.last = 1;
                }
                store.battle = null;
                return store;
            }
        }

        static void Write()
        {
            try { File.WriteAllText(FilePath, JsonUtility.ToJson(Data, true)); }
            catch (System.Exception e) { Debug.LogWarning($"[QuickStart] {FilePath} not written: {e.Message}"); }
        }

        /// <summary>The settings' box: the next launch begins the last slot played.</summary>
        public static bool Enabled
        {
            get => Data.enabled;
            set
            {
                if (Data.enabled == value) return;
                Data.enabled = value;
                Write();
                Refresh();
            }
        }

        /// <summary>The settings' box: the last <see cref="MaxSlots"/> battles are kept (off: the last one only).</summary>
        public static bool Recording
        {
            get => Data.record;
            set
            {
                if (Data.record == value) return;
                Data.record = value;
                if (!value) Trim(Data.slots.Length > 0 ? new List<Slot>(Data.slots) : new List<Slot>());
                Write();
                Refresh();
            }
        }

        public static IReadOnlyList<Slot> Slots => Data.slots;
        public static long LastPlayed => Data.last;

        internal static (bool visible, bool shipDistance) Diagnostics => (Data.devDiagnostics, Data.devShipDistance);

        internal static bool WorldLoadShown
        {
            get => Data.devWorldLoad;
            set { Data.devWorldLoad = value; Write(); }
        }

        internal static void SaveDiagnostics(bool visible, bool shipDistance)
        {
            Data.devDiagnostics = visible;
            Data.devShipDistance = shipDistance;
            Write();
        }

        /// <summary>The career's save slot being played, 0 for none. Written as it changes, not at the exit: a killed game keeps it too.</summary>
        public static int CareerPlayed
        {
            get => Data.career;
            set
            {
                if (Ignored || Data.career == value) return;
                Data.career = value;
                Write();
            }
        }

        /// <summary>The career's save slot this launch goes on with; 0: none. A battle from the command line goes first.</summary>
        public static int CareerLaunch => !Ignored && !FromArgs && Data.enabled ? Data.career : 0;

        /// <summary>
        /// Before the scene: with the quick start box (or a slot from the command line) the game goes on without the focus
        /// (the project's setting: it stops) — for performance runs and typing in another window meanwhile; in test mode the
        /// maps are cached.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Refresh()
        {
            if (UiKitGallery.IsActive) { IslandMap.GameCacheDir = null; return; }
            if (Arena) return;
            if (FromArgs || (!Ignored && Data.enabled)) Application.runInBackground = true;
            else if (!Ignored) Application.runInBackground = false;
            IslandMap.GameCacheDir = TestMode ? MapsDir : null;
        }

        /// <summary>The battle this launch begins: -slotFile, -slot N, or the quick start's last slot; null for none.</summary>
        static Battle Launch
        {
            get
            {
                if (launchDecided) return launch;
                launchDecided = true;
                launch = DecideLaunch();
                return launch;
            }
        }

        /// <summary>The battle of a -slotFile, bare or in its slot.</summary>
        internal static Battle ReadBattle(string file, System.Predicate<Battle> good)
        {
            string json = File.ReadAllText(file);
            var s = JsonUtility.FromJson<Slot>(json);
            return s != null && s.battle != null && good(s.battle) ? s.battle : JsonUtility.FromJson<Battle>(json);
        }

        static Battle DecideLaunch()
        {
            if (Arena) return null;
            string file = Arg("-slotFile");
            if (file != null)
            {
                try
                {
                    var b = ReadBattle(file, v => !string.IsNullOrEmpty(v.player));
                    if (b != null && !string.IsNullOrEmpty(b.player)) { Debug.Log($"[QuickStart] -slotFile {file}: {LabelOf(b)}"); return b; }
                    Debug.LogWarning($"[QuickStart] -slotFile {file}: no battle in it");
                }
                catch (System.Exception e) { Debug.LogWarning($"[QuickStart] -slotFile {file} not read: {e.Message}"); }
                return null;
            }
            string n = Arg("-slot");
            if (n != null)
            {
                if (int.TryParse(n, out int k) && k >= 1 && k <= Data.slots.Length && Data.slots[k - 1].battle != null)
                {
                    Debug.Log($"[QuickStart] -slot {k}: {Data.slots[k - 1].label}");
                    return Data.slots[k - 1].battle;
                }
                Debug.LogWarning($"[QuickStart] -slot {n}: no such slot (there are {Data.slots.Length})");
                return null;
            }
            if (Ignored || !Data.enabled || Data.career > 0) return null;
            var last = Find(Data.last) ?? (Data.slots.Length > 0 ? Data.slots[0] : null);
            return last?.battle;
        }

        /// <summary>This launch begins a saved battle (decided once, before the scene; false again once it has begun or failed).</summary>
        public static bool Active => active ??= Launch != null && !string.IsNullOrEmpty(Launch.player);

        /// <summary>The curtain is up: FxWarmup may draw behind it.</summary>
        public static bool Covering => instance != null;

        /// <summary>A saved battle is being begun: the capture tools wait for it.</summary>
        public static bool Busy => instance != null || Active || BattleSession.Loading;

        /// <summary>A battle begun from the window: kept as the newest slot (not in the arena or the capture runs).</summary>
        public static void Remember(Battle b)
        {
            if (Ignored || b == null) return;
            var s = new Slot { id = System.DateTime.Now.Ticks, label = LabelOf(b), when = System.DateTime.Now.ToString("dd.MM HH:mm"), battle = b };
            var list = new List<Slot>(Data.slots);
            list.Insert(0, s);
            Trim(list);
            Data.last = s.id;
            Data.career = 0;
            Write();
        }

        /// <summary>The oldest unpinned slots out, past <see cref="MaxSlots"/> (or past one without recording); then the maps no slot has.</summary>
        static void Trim(List<Slot> list)
        {
            int keepFree = Data.record ? MaxSlots : 1, free = 0;
            foreach (var s in list) if (!s.pinned) free++;
            for (int i = list.Count - 1; i >= 0 && (list.Count > MaxSlots || free > keepFree); i--)
                if (!list[i].pinned) { list.RemoveAt(i); free--; }
            Data.slots = list.ToArray();
            PruneMaps();
        }

        public static void Pin(Slot s, bool on)
        {
            if (s == null || s.pinned == on) return;
            s.pinned = on;
            if (!on) Trim(new List<Slot>(Data.slots));
            Write();
        }

        public static void Delete(Slot s)
        {
            var list = new List<Slot>(Data.slots);
            if (!list.Remove(s)) return;
            Data.slots = list.ToArray();
            PruneMaps();
            Write();
        }

        /// <summary>F11: this slot's battle begins now and the current one ends.</summary>
        public static void Play(Slot s)
        {
            if (s == null || s.battle == null || instance != null || BattleSession.Loading) return;
            Data.last = s.id;
            Data.career = 0;
            Write();
            Run(s.battle);
        }

        static Slot Find(long id)
        {
            foreach (var s in Data.slots) if (s != null && s.id == id) return s;
            return null;
        }

        /// <summary>The map files of no slot out of QuickStart/maps, but the newest few (the next battle's map); old temp files too.</summary>
        static void PruneMaps()
        {
            try
            {
                if (!Directory.Exists(MapsDir)) return;
                var keep = new HashSet<int>();
                foreach (var s in Data.slots) if (s?.battle != null) keep.Add(s.battle.mapSeed);
                var spare = new List<FileInfo>();
                foreach (var f in new DirectoryInfo(MapsDir).GetFiles())
                {
                    if (f.Extension == ".tmp") { if ((System.DateTime.Now - f.LastWriteTime).TotalHours > 1) f.Delete(); continue; }
                    if (!keep.Contains(IslandMap.GameCacheSeed(f.Name))) spare.Add(f);
                }
                spare.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (int i = SpareMaps; i < spare.Count; i++) spare[i].Delete();
            }
            catch (System.Exception e) { Debug.LogWarning($"[QuickStart] maps not pruned: {e.Message}"); }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            store = null;
            active = null;
            launchDecided = false;
            launch = null;
            instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (UiKitGallery.IsActive) return;
            if (Active && instance == null) Run(Launch, true);
        }

        internal static void Run(Battle b, bool boot = false)
        {
            var go = new GameObject("Quick Start");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<QuickStart>();
            instance.battle = b;
            instance.boot = boot;
        }

        Battle battle;
        bool boot;
        string stage = "Швидкий старт…";
        GUIStyle label;

        IEnumerator Start()
        {
            var b = battle;
            Core.GameTime.Hold(this);
            while (WorldSceneLoader.Pending) yield return null;
            var islands = IslandMap.Instance;
            // M21.1.1: the saved battle was in the open sea — no map is made for it
            var wdb = Weather.WeatherSystem.Instance != null ? Weather.WeatherSystem.Instance.database : null;
            var saved = wdb != null ? Named(wdb.biomes, b.biome) : null;
            if (islands != null && saved != null && saved.openSea) islands.SetNextOpenSea(true);
            else if (islands != null) islands.StartFirst(b.mapSeed, b.ice);
            yield return null;   // the window's Start has run (it stays closed: Active)
            var window = FindFirstObjectByType<ShipSelectWindow>();
            float since = Time.realtimeSinceStartup;
            while (window != null && !ShipSelectWindow.MapReady && Time.realtimeSinceStartup - since < MapMaxSeconds)
            {
                SailingGame.MapGen.MapThreads.Hurry();   // the player waits for this map: every core (issue 124)
                if (islands != null) stage = $"Тестовий бій · мапа {b.mapSeed}: {islands.NextStage} {islands.NextProgress * 100f:F0}%";
                yield return null;
            }
            bool ok = false;
            if (window != null && ShipSelectWindow.MapReady)
            {
                if (boot)
                {
                    Core.BattleRng.Rebase();
                    ok = window.StartPrepared(b, false);
                }
                else ok = BattleSession.StartNew(window.gameObject.scene.buildIndex, b, false);
            }
            Core.GameTime.Release(this);
            active = false;
            if (!ok)
            {
                Debug.LogWarning("[QuickStart] the saved battle could not begin: the new battle window instead");
                if (window != null) window.OpenChoice();
            }
            else Debug.Log($"[QuickStart] began the saved battle in {Time.realtimeSinceStartup - since:F1} s (map {b.mapSeed}), {Time.realtimeSinceStartup:F1} s after launch");
            Destroy(gameObject);   // the battle's own loading screen takes over
        }

        void OnDestroy()
        {
            Core.GameTime.Release(this);
            if (instance == this) instance = null;
        }

        void OnGUI()
        {
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.QuickStart");   // #250: IMGUI is drawn inside the render pipeline
            GUI.depth = -300;
            if (label == null)
            {
                label = new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { fontSize = Mathf.RoundToInt(18f * Screen.height / 1080f), alignment = TextAnchor.LowerRight };
                label.normal.textColor = new Color(1f, 1f, 1f, 0.6f);
            }
            var c = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = c;
            GUI.Label(new Rect(0, 0, Screen.width - 48f, Screen.height - 40f), stage, label);
        }

        // ------------------------------------------------------------------ what a battle is made of

        /// <summary>After BattleManager.Begin: what this battle was begun with.</summary>
        public static Battle Capture(BattleManager battle, string player, string enemy, int startSeed, int spotSeed)
        {
            var b = new Battle
            {
                player = player, enemy = enemy, mode = (int)battle.Mode, difficulty = battle.difficultyIndex,
                time = battle.battleTime != null ? battle.battleTime.name : null,
                state = battle.battleState != null ? battle.battleState.name : null,
                clouds = battle.battleClouds != null ? battle.battleClouds.name : null,
                precipitation = battle.battlePrecipitation.HasValue ? (int)battle.battlePrecipitation.Value : -1,
                startSeed = startSeed, spotSeed = spotSeed,
                playerSails = Ship.SailSet.PlayerSet != null ? Ship.SailSet.PlayerSet.name : null,
                enemySails = Ship.SailSet.EnemySet != null ? Ship.SailSet.EnemySet.name : null,
            };
            var ws = Weather.WeatherSystem.Instance;
            if (ws != null)
            {
                b.weatherSeed = ws.Seed;
                if (ws.database != null && ws.database.Biome != null) b.biome = ws.database.Biome.name;
            }
            var islands = IslandMap.Instance;
            if (islands != null && islands.Map != null) { b.mapSeed = islands.lastSeed; b.ice = islands.Map.ice != null; }
            if (battle.player != null)
            {
                var t = battle.player.transform;
                b.x = t.position.x; b.z = t.position.z; b.yaw = t.eulerAngles.y;
                b.arcadeSailing = battle.player.TryGetComponent<Ship.ShipHelmControl>(out var helm) && helm.ArcadeSailing;
            }
            var list = new List<CaptainEntry>();
            foreach (var ai in battle.Captained()) list.Add(new CaptainEntry { ship = ai.name, captain = ai.Captain.ToJson() });
            b.captains = list.ToArray();
            return b;
        }

        static readonly string[] ModeNames = { "стрільби", "дуель", "1 проти 2", "2 проти 2", "флоти" };

        /// <summary>One line for the slots' list: the ships, the mode, the biome, the weather.</summary>
        internal static string LabelOf(Battle b)
        {
            var db = Weather.WeatherSystem.Instance != null ? Weather.WeatherSystem.Instance.database : null;
            string Shown<T>(T[] all, string name) where T : Object
            {
                var x = db != null ? Named(all, name) : null;
                var f = x != null ? x.GetType().GetField("displayName") : null;
                string d = f != null ? f.GetValue(x) as string : null;
                return !string.IsNullOrEmpty(d) ? d : name;
            }
            string mode = b.mode >= 0 && b.mode < ModeNames.Length ? ModeNames[b.mode] : b.mode.ToString();
            if (b.mode == (int)BattleManager.BattleMode.Fleet && b.mine != null && b.foes != null && b.mine.Length > 0)
                mode = $"{b.mine.Length} на {b.foes.Length}" + (b.mine[0].human ? "" : ", глядач") + (b.mixed ? ", впереміш" : "");
            if (b.mode == (int)BattleManager.BattleMode.TargetPractice && b.mine != null && b.foes != null)
                mode += $" {b.mine.Length} на {b.foes.Length}";
            if (b.arcadeSailing) mode += ", аркадний";
            var parts = new List<string> { $"{ShortShip(b.player)} — {ShortShip(b.enemy)}", mode };
            if (db != null)
            {
                parts.Add(Shown(db.biomes, b.biome) + (b.ice ? ", лід" : ""));
                parts.Add($"{Shown(db.times, b.time)}, {Shown(db.states, b.state)}, {Shown(db.cloudiness, b.clouds)}");
            }
            else parts.Add(b.biome == "OpenSea" ? "Океан" : b.ice ? "лід" : "острови");
            if (b.precipitation >= 0) parts.Add(((Weather.Precipitation)b.precipitation).ToString());
            return string.Join(" · ", parts);
        }

        /// <summary>"Фрегат «Олександр» (1790)" → "Олександр".</summary>
        static string ShortShip(string title)
        {
            if (string.IsNullOrEmpty(title)) return "?";
            int a = title.IndexOf('«'), z = title.IndexOf('»');
            if (a >= 0 && z > a) return title.Substring(a + 1, z - a - 1);
            int p = title.IndexOf(" (");
            return p > 0 ? title.Substring(0, p) : title;
        }

        /// <summary>The saved captains by ship (the AI copy's object name).</summary>
        public static Dictionary<string, Captain> Captains(Battle b)
        {
            var d = new Dictionary<string, Captain>();
            if (b.captains != null)
                foreach (var e in b.captains)
                    if (e != null && !string.IsNullOrEmpty(e.ship) && e.captain != null) d[e.ship] = Captain.FromJson(e.captain);
            return d;
        }

        public static T Named<T>(T[] all, string name) where T : Object
        {
            if (all == null || string.IsNullOrEmpty(name)) return null;
            foreach (var x in all) if (x != null && x.name == name) return x;
            return null;
        }
    }
}
