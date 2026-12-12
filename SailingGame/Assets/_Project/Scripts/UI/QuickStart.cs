using System.Collections;
using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using SailingGame.World;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Test quick start (MECHANICS.md M11.9): every battle begun from the new battle window is written to
    /// QuickStart.json beside the game (the folder of the .exe; in the editor, the project's). With the box on in the
    /// settings the next launch skips the main menu, its map and the window: the saved battle's map is made at once from
    /// its seed and the same battle begins — the ships, the captains, the mode, the biome, the weather (its seed), the
    /// time of day, the start's layout, the sails. F11's changes are not written: only a new battle from the window is.
    /// With the box on the game also runs without the focus (Application.runInBackground) for the whole session.
    /// One file per game folder, not the registry: two or three copies of the game on one machine each keep their own.
    /// The arena and the capture runs ignore it.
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
        }

        [System.Serializable]
        class Store
        {
            public bool enabled;
            public Battle battle;
        }

        const float MapMaxSeconds = 120f;

        static Store store;
        static bool? active;
        static QuickStart instance;

        static string FilePath => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "QuickStart.json");

        static bool Ignored
        {
            get
            {
                if (Application.isBatchMode) return true;
                foreach (var a in System.Environment.GetCommandLineArgs())
                    if (a.StartsWith("-arena") || a.StartsWith("-capture")) return true;
                return false;
            }
        }

        static Store Data
        {
            get
            {
                if (store != null) return store;
                store = new Store();
                try { if (File.Exists(FilePath)) store = JsonUtility.FromJson<Store>(File.ReadAllText(FilePath)) ?? new Store(); }
                catch (System.Exception e) { Debug.LogWarning($"[QuickStart] {FilePath} not read: {e.Message}"); }
                return store;
            }
        }

        static void Write()
        {
            try { File.WriteAllText(FilePath, JsonUtility.ToJson(Data, true)); }
            catch (System.Exception e) { Debug.LogWarning($"[QuickStart] {FilePath} not written: {e.Message}"); }
        }

        /// <summary>The settings' box: the next launch begins the last battle at once.</summary>
        public static bool Enabled
        {
            get => Data.enabled;
            set
            {
                if (Data.enabled == value) return;
                Data.enabled = value;
                Write();
                if (!Ignored) Application.runInBackground = value;
            }
        }

        /// <summary>
        /// With the box on the game goes on without the focus (the project's setting: it stops) — for performance
        /// measurements and typing in another window meanwhile. Before the scene: the first frames run too.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void RunInBackground()
        {
            if (!Ignored && Data.enabled) Application.runInBackground = true;
        }

        /// <summary>This launch begins the saved battle (decided once, before the scene; false again once it has begun or failed).</summary>
        public static bool Active => active ??= !Ignored && Data.enabled && Data.battle != null && !string.IsNullOrEmpty(Data.battle.player);

        /// <summary>The curtain is up: FxWarmup may draw behind it.</summary>
        public static bool Covering => instance != null;

        /// <summary>The battle to begin (null when not <see cref="Active"/>).</summary>
        public static Battle Saved => Active ? Data.battle : null;

        /// <summary>A battle begun from the window: kept for the next launch (not in the arena or the capture runs).</summary>
        public static void Remember(Battle b)
        {
            if (Ignored || b == null) return;
            Data.battle = b;
            Write();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            store = null;
            active = null;
            instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (!Active || instance != null) return;
            var go = new GameObject("Quick Start");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<QuickStart>();
        }

        string stage = "Швидкий старт…";
        GUIStyle label;

        IEnumerator Start()
        {
            var b = Data.battle;
            Core.GameTime.Hold(this);
            var islands = IslandMap.Instance;
            if (islands != null) islands.StartFirst(b.mapSeed, b.ice);
            yield return null;   // the window's Start has run (it stays closed: Active)
            var window = FindFirstObjectByType<ShipSelectWindow>();
            float since = Time.realtimeSinceStartup;
            while (window != null && !ShipSelectWindow.MapReady && Time.realtimeSinceStartup - since < MapMaxSeconds)
            {
                if (islands != null) stage = $"Швидкий старт · мапа {b.mapSeed}: {islands.NextStage} {islands.NextProgress * 100f:F0}%";
                yield return null;
            }
            Core.GameTime.Release(this);
            bool ok = window != null && ShipSelectWindow.MapReady && window.StartSaved(b);
            active = false;
            if (!ok)
            {
                Debug.LogWarning("[QuickStart] the saved battle could not begin: the new battle window instead");
                if (window != null) window.OpenChoice();
            }
            else Debug.Log($"[QuickStart] began the saved battle in {Time.realtimeSinceStartup - since:F1} s");
            Destroy(gameObject);   // the battle's own loading screen takes over
        }

        void OnDestroy()
        {
            Core.GameTime.Release(this);
            if (instance == this) instance = null;
        }

        void OnGUI()
        {
            GUI.depth = -300;
            if (label == null)
            {
                label = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(18f * Screen.height / 1080f), alignment = TextAnchor.LowerRight };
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
            }
            var list = new List<CaptainEntry>();
            foreach (var ai in battle.Captained()) list.Add(new CaptainEntry { ship = ai.name, captain = ai.Captain.ToJson() });
            b.captains = list.ToArray();
            return b;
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
