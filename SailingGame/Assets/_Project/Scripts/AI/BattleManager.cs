using SailingGame.UI.Toolkit;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.AI
{
    /// <summary>
    /// Test battles against the AI. The ships are already in the scene (built by the scene builder, inactive until a
    /// battle needs them); a battle places them around the player, by the wind, and lets the AI loose.
    /// F5 — target practice with both fleets holding position, F9 — start again with the next difficulty for every bot.
    /// The game's battles are fleets (#214, M11.3): the new battle window gives each side's ships, each bot's captain
    /// and level; the duel / 1 against 2 / 2 on 2 modes stay for the arena and the saved battles of before. R still repairs every ship and puts the AI ships
    /// back where the battle started them.
    /// Won: every enemy sunk (water or hull HP 0), struck or without the men to work her. Lost: the same for your ship.
    /// </summary>
    public class BattleManager : MonoBehaviour
    {
        public enum BattleMode { TargetPractice, Duel, OneVsTwo, TwoVsTwo, Fleet,
            /// <summary>The career's ship alone at an island (M22.9): no enemy, no outcome, no record.</summary>
            Voyage }

        public ShipTeam player;
        public ShipAI[] enemies = new ShipAI[2];
        public ShipAI ally;
        // ---- a fleet battle (BattleMode.Fleet, #214, M11.3): set by the new battle window before Begin
        /// <summary>The bots of the player's side (beside <see cref="player"/>); <see cref="enemies"/> holds the other side, any number.</summary>
        [System.NonSerialized] public ShipAI[] allies;
        /// <summary>Each bot's own level and captain (a ship not named: <see cref="difficultyIndex"/>'s level, a random captain).</summary>
        [System.NonSerialized] public System.Collections.Generic.Dictionary<ShipAI, AIDifficulty> levelOf;
        [System.NonSerialized] public System.Collections.Generic.Dictionary<ShipAI, Captain> captainOf;
        /// <summary>The fleets start mixed: every ship somewhere round the player (false: each side together).</summary>
        [System.NonSerialized] public bool mixedStart;
        [Tooltip("Fleet: ships of one side start this far apart, m")]
        public float fleetGap = 140f;
        [Tooltip("Fleet, mixed start: no two ships nearer than this, m")]
        public float mixGap = 230f;
        [Tooltip("Easy, Normal, Hard")]
        public AIDifficulty[] difficulties = new AIDifficulty[3];
        public int difficultyIndex = 1;
        public BattleMode startMode = BattleMode.Duel;
        /// <summary>The enemy captain chosen in the menu (null = a new random one for each enemy, each battle; the ally is always random). MECHANICS.md M6.9.9.</summary>
        [System.NonSerialized] public Captain enemyCaptain;
        /// <summary>The time of day, the wind (weather state) and the clouds chosen in the menu: null = random. MECHANICS.md M17.4.</summary>
        [System.NonSerialized] public SailingGame.Weather.TimeOfDay battleTime;
        /// <summary>The solar hour (the career's); null = the time of day's own.</summary>
        [System.NonSerialized] public SailingGame.Weather.WeatherState battleState;
        [System.NonSerialized] public SailingGame.Weather.Cloudiness battleClouds;
        /// <summary>The precipitation chosen in the menu: null = dry. MECHANICS.md M17.4, M17.9.</summary>
        [System.NonSerialized] public SailingGame.Weather.Precipitation? battlePrecipitation;
        /// <summary>Sets the career's weather for a voyage and tells of it for the log (M22.11).</summary>
        [System.NonSerialized] public System.Func<string> voyageWeather;

        [Tooltip("The player's guns are held this long after a battle starts, s: the click that started it (or a stray one) fires nothing. MECHANICS.md M11.5")]
        public float startFireHold = 4f;
        static float fireHeldUntil;
        /// <summary>The player may not fire yet: a battle has just begun (<see cref="startFireHold"/>).</summary>
        public static bool PlayerFireHeld => Time.time < fireHeldUntil;

        [Header("Placement")]
        [Tooltip("Distance to the enemy at the start, m: the middle of the start's spread (M11.4)")]
        public float enemyDistance = 550f;
        [Tooltip("Each battle the start distance is drawn within ± this of enemyDistance, m; and the enemies' bearing and heading at random (M11.4)")]
        public float startSpread = 100f;
        [Tooltip("Off: the enemy at startBearing / startTurn and enemyDistance, as before 2026-12-11")]
        public bool randomStart = true;
        /// <summary>Fleet: closest opposing pair. Legacy battle modes: start distance to the first enemy, m.</summary>
        [System.NonSerialized] public float startDistance = 550f;
        [Tooltip("The ally starts this far to the player's side, m")]
        public float allyDistance = 160f;
        const float PracticeEnemyDistance = 150f;
        const float PracticeGap = 100f;
        /// <summary>A side of more ships than this starts in two rows (#251, M11.3), so the outer ones are not left far from the fight.</summary>
        const int RowShips = 5;
        /// <summary>Between the two rows of a big side, m.</summary>
        const float RowGap = 200f;

        [Header("Weather")]
        [Tooltip("Every battle starts with new weather (WeatherSystem: a new seed, state, wind; the wind limit is in the WeatherDatabase)")]
        public bool randomWind = true;

        [Header("Getting away")]
        [Tooltip("A side gets away when it keeps more than this from every ship of the other side, m ...")]
        public float escapeDistance = 1050f;   // v40 (2026-12-12, the user: ×1.5): was 700 (M20.1)
        [Tooltip("... for this long, s")]
        public float escapeTime = 90f;   // v40: was 60
        [Tooltip("Or when nobody has hit anybody for this long and they are further apart than quietDistance, s: the one " +
                 "opening the distance (a retreating AI first) got away. Arena: unless one of them runs, the battle broke off")]
        public float quietTime = 150f;   // 2026-12-11: was 120 (the user: they may be repairing; M20.1)
        public float quietDistance = 400f;

        public BattleMode Mode { get; private set; }

        /// <summary>+2: the enemy escaped; -2: the player escaped (0 while it goes on).</summary>
        int escaped;
        float farSince = -1f, lastHit;
        // M20.1 (QuietApart, accepted 2026-12-13): the last time the two were within QuietNear of each other, and whether
        // "quiet by the hits but near lately" was logged for this stretch
        float lastNear;
        bool quietNearNoted;
        /// <summary>M20.1: within this they are still at it, hits or not, m.</summary>
        const float QuietNear = 350f;
        /// <summary>M20.1: quiet anyway this long after the last hit, whatever the distance meanwhile, s.</summary>
        const float QuietCap = 300f;

        UnityEngine.UIElements.Label headLabel, keysLabel, outcomeLabel;   // #293: texts of UI Toolkit
        float startedAt;
        bool announced;
        readonly System.Collections.Generic.HashSet<ShipDamage> wokenShips = new();

        [Tooltip("The ship choice window (Battle scene) starts the first battle, not Start")]
        public bool waitForShipChoice;

        // ------------------------------------------------------------------ the arena: bot against bot (MECHANICS.md M20)

        /// <summary>The arena runs this battle (ArenaRunner): <see cref="player"/> is a ship under AI command, nobody plays.</summary>
        [System.NonSerialized] public bool arena;
        /// <summary>The arena shown on screen (-arenaView): the loading screen and the camera as in a game.</summary>
        [System.NonSerialized] public bool arenaView;
        /// <summary>Arena: each side's level (null = <see cref="difficultyIndex"/>'s) and our side's captain (null = a random one).</summary>
        [System.NonSerialized] public AIDifficulty ownDifficulty, enemyDifficulty;
        [System.NonSerialized] public Captain ownCaptain;
        /// <summary>The battle ends as "time out" after this long, s of game time (0 = never; the arena sets it).</summary>
        [System.NonSerialized] public float timeLimit;
        /// <summary>Where the duel's enemy starts: degrees off the player's bow, and her heading from the player's (the arena draws them).</summary>
        [System.NonSerialized] public float startBearing = 45f, startTurn = 255f;
        /// <summary>The arena's bot seed (M20.10): the start (distance, bearing, headings) drawn from this; null = UnityEngine.Random</summary>
        [System.NonSerialized] public System.Random startRng;
        /// <summary>The arena's weather seed (M20.10): this battle's weather from this seed; 0 = a new one</summary>
        [System.NonSerialized] public int weatherSeed;
        /// <summary>The quick start's saved captains by ship (M11.9): a ship named here gets this one instead of a draw; null = none</summary>
        [System.NonSerialized] public System.Collections.Generic.Dictionary<string, Captain> fixedCaptains;
        /// <summary>The bot in the player's place (arena), or null.</summary>
        ShipAI OwnAI => player != null ? player.GetComponent<ShipAI>() : null;   // the game too: a bot in the player's place, watched (#214)
        public float StartedAt => startedAt;

        void Start()
        {
            if (!waitForShipChoice) Begin(startMode);
        }

        void Update()
        {
            var k = Keyboard.current;
            if (!arena)
            {
                if (k == null || SailingGame.UI.ShipSelectWindow.IsOpen) return;
                if (!Loading && !SailingGame.UI.BattleSession.Loading &&
                    (k.f5Key.wasPressedThisFrame || k.f9Key.wasPressedThisFrame))
                {
                    var window = FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>();
                    if (window != null)
                        window.Restart(k.f5Key.wasPressedThisFrame ? BattleMode.TargetPractice : Mode, k.f9Key.wasPressedThisFrame);
                }
            }
            WatchEscape();
            if (timeLimit > 0f && escaped == 0 && !Loading && Outcome == 0 && Mode != BattleMode.TargetPractice && Time.time - startedAt > timeLimit)
            {
                escaped = 3;
                Debug.Log($"[Battle] time out: {timeLimit:F0} s and nobody is beaten");
            }
            if (!announced && Outcome != 0)
            {
                announced = true;
                Debug.Log($"[Battle] {OutcomeText.ToUpperInvariant()} after {Time.time - startedAt:F0} s");
            }
        }

        AIDifficulty Difficulty => difficulties != null && difficulties.Length > 0
            ? difficulties[Mathf.Clamp(difficultyIndex, 0, difficulties.Length - 1)] : null;

        /// <summary>A battle (or target practice) starts or restarts.</summary>
        public static event System.Action<BattleMode> Began;

        static bool reachLogged;

        /// <summary>
        /// In the game the fixes on trial of the -botFix key, else of the settings, are taken here, from this battle on (M20.11;
        /// the arena sets each ship's itself). The guns' reach of each shot (M1.1, M5.6) is logged once.
        /// </summary>
        void TakeFixes()
        {
            if (!arena)
            {
                ShipAI.TakeChosenFixes();   // before the ships' ResetBrain, which takes DefaultFixes
            }
            if (reachLogged) return;
            ShipCannons guns = null;
            if (player != null) guns = player.Helm != null && player.Helm.Cannons != null ? player.Helm.Cannons : player.GetComponentInChildren<ShipCannons>();
            if (guns == null) return;
            reachLogged = true;
            string reach = "";
            for (int k = 0; k < 3; k++)
            {
                var a = guns.Ammo(k);
                if (a != null) reach += $" {a.kind} {a.LevelReach:F0} m (top {a.MaxElevation:F1}°)";
            }
            Debug.Log($"[Battle] each shot's distance profile (M1.1, M5.6) — reach level to level:{reach}");
        }

        public bool Begin(BattleMode mode)
        {
            if (player == null) return false;
            var ownAI = OwnAI;
            Vector3 p = player.transform.position;
            var hull = player.GetComponent<ShipHull>();
            Vector3 bow = player.transform.forward * (hull != null ? hull.bowSign : 1f);
            Vector3 right = Vector3.Cross(Vector3.up, bow);
            bool fleet = mode == BattleMode.Fleet;
            // Fleet headings use the actual wind at zero time, including its seeded drift and gusts.
            string weatherDetails = fleet ? SetBattleWeather(mode) : "";
            var wind = SailingGame.Wind.WindSystem.Instance;
            Vector3 courseReference = fleet && wind != null ? wind.DirectionVector : bow;
            // Each battle a new start (2026-12-11, the user, M11.4): the distance within ±startSpread of enemyDistance,
            // the enemy anywhere round the player and on any heading; with two enemies the pair turns round the player
            // as a whole and each heading is drawn ±40° about the old one
            float spin = 0f, turnA = 225f + 30f, turnB = 225f + 20f;
            startDistance = enemyDistance;
            if (randomStart && mode != BattleMode.TargetPractice)
            {
                startDistance = enemyDistance + StartDraw(-startSpread, startSpread);
                startBearing = StartDraw(-180f, 180f);
                startTurn = StartDraw(0f, 360f);
                spin = StartDraw(-180f, 180f);
                turnA += spin + StartDraw(-40f, 40f);
                turnB += spin + StartDraw(-40f, 40f);
            }
            // Where everyone starts (relative to the player, who stays where he is)
            Vector3 duelEnemy = p + Rotate(bow, startBearing) * startDistance;
            Vector3 firstEnemy = p + Rotate(bow, 40f + spin) * startDistance;
            Vector3 secondEnemy1v2 = p + Rotate(bow, 15f + spin) * (startDistance + 120f);
            Vector3 secondEnemy2v2 = p + Rotate(bow, 10f + spin) * (startDistance + 120f);
            Vector3 allyAt = p - right * allyDistance - bow * 40f;
            // The same placements are validated, checked against the map, and used to activate the ships.
            var fleetAllies = new System.Collections.Generic.List<(ShipAI ai, Vector3 at, float turn)>();
            var fleetEnemies = new System.Collections.Generic.List<(ShipAI ai, Vector3 at, float turn)>();
            switch (mode)
            {
                case BattleMode.Fleet:
                    if (!LayFleet(p, bow, courseReference, fleetAllies, fleetEnemies, out float playerTurn)) return false;
                    bow = Rotate(courseReference, playerTurn);
                    break;
                case BattleMode.TargetPractice:
                    for (int i = 0; i < enemies.Length; i++)
                        fleetEnemies.Add((enemies[i], p + right * (PracticeEnemyDistance + i % RowShips * PracticeGap) + bow * (i / RowShips * RowGap), 0f));
                    if (allies != null)
                        for (int i = 0; i < allies.Length; i++)
                            fleetAllies.Add((allies[i], p - right * (allyDistance + i % RowShips * PracticeGap) + bow * (i / RowShips * RowGap), 0f));
                    break;
                case BattleMode.Duel:
                    fleetEnemies.Add((enemies[0], duelEnemy, startTurn));
                    break;
                case BattleMode.OneVsTwo:
                    fleetEnemies.Add((enemies[0], firstEnemy, turnA));
                    fleetEnemies.Add((enemies[1], secondEnemy1v2, turnB));
                    break;
                case BattleMode.TwoVsTwo:
                    fleetAllies.Add((ally, allyAt, 0f));
                    fleetEnemies.Add((enemies[0], firstEnemy, turnA));
                    fleetEnemies.Add((enemies[1], secondEnemy2v2, turnB));
                    break;
                case BattleMode.Voyage: break;
                default: return false;
            }

            var occupied = new System.Collections.Generic.List<(ShipHull hull, Vector2 at, float radius)>();
            bool Fits(ShipHull shipHull, Vector3 position)
            {
                if (shipHull == null) return false;
                float radius = shipHull.SpawnRadius;
                var at = new Vector2(position.x, position.z);
                foreach (var other in occupied)
                {
                    float gap = radius + other.radius;
                    if (shipHull != other.hull && (at - other.at).sqrMagnitude >= gap * gap) continue;
                    Debug.LogWarning($"[Battle] invalid start: {shipHull.name} and {other.hull.name} have overlapping hull bounds");
                    return false;
                }
                occupied.Add((shipHull, at, radius));
                return true;
            }
            if (!Fits(hull, p)) return false;
            var spots = new System.Collections.Generic.List<Vector3>(fleetAllies.Count + fleetEnemies.Count);
            foreach (var member in fleetAllies)
            {
                if (member.ai == null || !Fits(member.ai.GetComponent<ShipHull>(), member.at)) return false;
                spots.Add(member.at);
            }
            foreach (var member in fleetEnemies)
            {
                if (member.ai == null || !Fits(member.ai.GetComponent<ShipHull>(), member.at)) return false;
                spots.Add(member.at);
            }
            var islands = SailingGame.World.IslandMap.Instance;
            if (mode != BattleMode.Voyage && islands != null && !islands.PrepareBattle(p, spots, arena)) return false;

            string what = mode == BattleMode.TargetPractice ? $"target practice {1 + fleetAllies.Count} on {fleetEnemies.Count}"
                : mode == BattleMode.Fleet ? $"Fleet {1 + fleetAllies.Count} on {fleetEnemies.Count} ({(mixedStart ? "mixed" : "sides apart")})"
                : $"{mode}, {(Difficulty != null ? Difficulty.name : "?")}";
            what += fleet ? weatherDetails : SetBattleWeather(mode);
            // Activate the fleet only once the selected map and weather are installed.
            Mode = mode;
            if (arena)
            {
                CannonballSystem.Instance?.ClearAll();
                GunSmoke.Instance?.ClearAll();
            }
            TakeFixes();
            startedAt = lastHit = lastNear = Time.time;
            fireHeldUntil = Time.time + startFireHold;
            announced = quietNearNoted = met = false;
            escaped = 0;
            farSince = -1f;

            if (ownAI != null) Place(ownAI, p, 0f, bow, ShipTeam.PlayerTeam, ownDifficulty, ownCaptain);
            else if (fleet) ActivateShip(player.gameObject, p, bow, ShipTeam.PlayerTeam);
            else player.gameObject.SetActive(true);
            GunLaying.SetUp(player.GetComponent<ShipCannons>(), !arena && ownAI == null);
            bool stationary = mode == BattleMode.TargetPractice;
            foreach (var s in fleetAllies) Place(s.ai, s.at, s.turn, courseReference, ShipTeam.PlayerTeam, stationary: stationary);
            foreach (var s in fleetEnemies) Place(s.ai, s.at, s.turn, courseReference, 1, arena ? enemyDifficulty : null, stationary: stationary);
            if (fleet)
            {
                var starts = new System.Collections.Generic.List<string>(1 + fleetAllies.Count + fleetEnemies.Count);
                void StartUnderWay(GameObject ship)
                {
                    if (!ship.TryGetComponent<ShipHelmControl>(out var helm)) return;
                    helm.StartUnderWay();
                    float angle = wind != null ? wind.SignedTrueWindAngle(helm.Bow) : 0f;
                    starts.Add($"{ship.name} {angle:+0.0;-0.0;0}°/{helm.Speed:F2} m/s/tier {helm.Sails?.Tier}");
                }
                StartUnderWay(player.gameObject);
                foreach (var s in fleetAllies) StartUnderWay(s.ai.gameObject);
                foreach (var s in fleetEnemies) StartUnderWay(s.ai.gameObject);
                what += $", closest opponents {startDistance:F0} m, sails ready: {string.Join(", ", starts)}";
            }
            if (stationary)
            {
                string Station(ShipAI ship)
                {
                    Vector3 offset = ship.transform.position - player.transform.position;
                    int abeam = Mathf.RoundToInt(Vector3.Dot(offset, right));
                    int along = Mathf.RoundToInt(Vector3.Dot(offset, bow));
                    return $"{ship.name} {abeam:+0;-0;0}/{along:+0;-0;0}";
                }
                var stations = new System.Collections.Generic.List<string>(fleetAllies.Count + fleetEnemies.Count);
                foreach (var s in fleetAllies) stations.Add(Station(s.ai));
                foreach (var s in fleetEnemies) stations.Add(Station(s.ai));
                what += $", stations (right/ahead, m) {string.Join(", ", stations)}";
            }
            SailSet.DrawForBattle();   // the canvas of each side (MECHANICS.md -> M2.4)

            Began?.Invoke(mode);
            if (wind != null)
            {
                // Where the wind comes from, seen from the player's bow (0 = right ahead)
                float from = Mathf.Repeat(wind.baseDirection + 180f, 360f);
                float rel = Vector3.SignedAngle(bow, Rotate(Vector3.forward, from), Vector3.up);
                what += $", wind {wind.baseSpeed:F1} m/s from {from:F0}° ({rel:+0;-0}° off the player's bow)";
            }
            if (islands != null && islands.Map != null) what += $", map seed {islands.lastSeed} ({islands.Map.theme})";
            battleAIs.Clear();
            if (mode != BattleMode.TargetPractice)
            {
                foreach (var e in enemies) if (e != null && e.gameObject.activeInHierarchy) battleAIs.Add(e);
                if (ally != null && ally.gameObject.activeInHierarchy) battleAIs.Add(ally);
                if (allies != null) foreach (var a in allies) if (a != null && a.gameObject.activeInHierarchy && !battleAIs.Contains(a)) battleAIs.Add(a);
                if (ownAI != null) battleAIs.Add(ownAI);
            }
            Debug.Log($"[Battle] new battle: {what}");
            BattleRecorder.Instance?.BeginBattle(this, mode, Difficulty != null ? Difficulty.name : "?");
            StartLoading();
            return true;
        }

        string SetBattleWeather(BattleMode mode)
        {
            if (mode == BattleMode.Voyage && voyageWeather != null) return voyageWeather();
            string what = "";
            if (randomWind)   // target practice too: its weather is the menu's (2026-12-10, the user)
            {
                var weather = SailingGame.Weather.WeatherSystem.Instance;
                if (weather == null)
                    Debug.LogWarning("[Battle] no WeatherSystem in the scene (rebuild it: SailingGame → Create … Test Scene): the wind is left as it is");
                else if (weather.BeginRandomBattle(battleTime, battleState, battleClouds, weatherSeed))
                    what += $", weather {weather.Selection} (seed {weather.Seed})";
                var rain = SailingGame.Weather.RainEffect.Instance;
                if (rain != null)
                {
                    rain.mode = SailingGame.Weather.PrecipitationRules.Rain(battlePrecipitation, weather != null ? weather.Selection.biome : null);
                    rain.force = 1f;
                    what += $", rain {rain.mode}";
                }
                var fog = SailingGame.Weather.FogEffect.Instance;
                if (fog != null)
                {
                    fog.level = SailingGame.Weather.PrecipitationRules.Fog(battlePrecipitation);
                    fog.force = 1f;
                    what += $", fog {fog.level}";
                }
            }
            return what;
        }

        // ------------------------------------------------------------------ loading screen

        // The battle does not run until its world is ready (2026-12-09, the user: "the ship shows first, then everything
        // loads in"; the battle must not start before the terrain is loaded). The terrain, the weather and the ships are
        // set within Begin, but the plants gather for the camera on the next frame, the water, the clouds and the
        // minimap settle over a few frames, and the first frames of a new map hitch. So the game stays stopped under a
        // dark screen for at least LoadMinSeconds and LoadMinFrames, until the plants are gathered and LoadSmoothFrames
        // frames in a row go evenly (#124: one good frame between two bad ones used to be enough); at most LoadMaxSeconds.
        // Evenly: under LoadSmoothFrame s, or on a slow machine not far over its own usual frame
        const float LoadMinSeconds = 1f, LoadMaxSeconds = 10f, LoadMaxVoyage = 10f, LoadSmoothFrame = 0.05f;
        const int LoadMinFrames = 30, LoadSmoothFrames = 20;
        static readonly object LoadingKey = new object();
        float loadingSince = -1f;
        int loadingFrames, loadingSmooth;
        float loadingUsual;

        /// <summary>The battle's world is still being made ready (the loading screen is up).</summary>
        public static bool Loading { get; private set; }
        internal static BattleMode LoadingMode { get; private set; }

        void StartLoading()
        {
            LoadingMode = Mode;
            Loading = true;
            loadingSince = Time.realtimeSinceStartup;
            loadingFrames = loadingSmooth = 0;
            loadingUsual = LoadSmoothFrame;
            SailingGame.Core.GameTime.Hold(LoadingKey);
        }

        void LateUpdate()
        {
            if (!Loading) return;
            loadingFrames++;
            float waited = Time.realtimeSinceStartup - loadingSince;
            var flora = SailingGame.World.IslandMap.Instance != null
                ? SailingGame.World.IslandMap.Instance.GetComponent<SailingGame.World.IslandFlora>() : null;
            var ocean = SailingGame.Ocean.OceanFFT.Instance;
            bool heightsReady = ocean == null || ocean.HeightsReady;
            bool far = Mode == BattleMode.Voyage && !arena;   // the career's horizon (#379)
            if (far) SailingGame.Core.IdleCores.Hurry();   // the player waits for the islands: every core on them
            bool settled = heightsReady && (flora == null || flora.Ready) && (!far || SailingGame.World.FarIslands.Arrived);
            float frame = Time.unscaledDeltaTime;
            loadingSmooth = settled && frame < Mathf.Max(LoadSmoothFrame, loadingUsual * 1.5f) ? loadingSmooth + 1 : 0;
            loadingUsual = Mathf.Lerp(loadingUsual, Mathf.Min(frame, 0.25f), 0.2f);
            bool ready = settled && waited >= LoadMinSeconds && loadingFrames >= LoadMinFrames && loadingSmooth >= LoadSmoothFrames;
            // The arena draws nothing: a few frames for the terrain and the waves' heights to arrive, no more
            if (arena && !arenaView) ready = heightsReady && loadingFrames >= 8;
            if (!ready && waited < (far ? LoadMaxVoyage : LoadMaxSeconds)) return;
            Loading = false;
            SailingGame.Core.GameTime.Release(LoadingKey);
            Debug.Log($"[Battle] world ready in {waited:F2} s, {loadingFrames} frames" + (ready ? "" : " (gave up waiting)"));
        }


        /// <summary>Fleet starts (#394, M11.3). Turns are offsets from the downwind direction.</summary>
        bool LayFleet(Vector3 p, Vector3 originalBow, Vector3 downwind,
                      System.Collections.Generic.List<(ShipAI ai, Vector3 at, float turn)> own,
                      System.Collections.Generic.List<(ShipAI ai, Vector3 at, float turn)> foes,
                      out float playerTurn)
        {
            var mine = new System.Collections.Generic.List<ShipAI>();
            var theirs = new System.Collections.Generic.List<ShipAI>();
            if (allies != null) foreach (var a in allies) if (a != null) mine.Add(a);
            if (enemies != null) foreach (var e in enemies) if (e != null) theirs.Add(e);
            if (mixedStart)
            {
                // Keep the seeded positions and spacing within the original circle (#251).
                int bots = mine.Count + theirs.Count;
                float radius = 300f + 70f * Mathf.Min(bots, 9) + 30f * Mathf.Max(0, bots - 9);
                var taken = new System.Collections.Generic.List<Vector3> { p };
                bool valid = true;
                Vector3 Spot()
                {
                    Vector3 at = p;
                    for (int tries = 0; tries < 40; tries++)
                    {
                        at = p + Rotate(originalBow, StartDraw(-180f, 180f)) * (radius * Mathf.Sqrt(StartDraw(0.08f, 1f)));
                        bool clear = true;
                        foreach (var t in taken) if ((t - at).sqrMagnitude < mixGap * mixGap) { clear = false; break; }
                        if (clear) { taken.Add(at); return at; }
                    }
                    valid = false;
                    return at;
                }
                foreach (var a in mine) own.Add((a, Spot(), StartDraw(-120f, 120f)));
                foreach (var e in theirs) foes.Add((e, Spot(), StartDraw(-120f, 120f)));
                playerTurn = StartDraw(-120f, 120f);
                startDistance = ClosestOpponents(p, own, foes);
                return valid;
            }

            float side = StartDraw(0f, 1f) < 0.5f ? -1f : 1f;
            Vector3 towardFoes = Vector3.Cross(Vector3.up, downwind) * side;
            playerTurn = side * StartDraw(45f, 75f);
            float range = StartDraw(1300f, 1500f);

            // Rows run downwind. Both teams' courses lead across the gap, towards one another.
            for (int j = 0; j < mine.Count; j++)
            {
                int slot = (j + 1) % RowShips, row = (j + 1) / RowShips;
                int rank = (slot + 1) / 2 * (slot % 2 == 1 ? -1 : 1);
                own.Add((mine[j], p + downwind * (rank * fleetGap) - towardFoes * (RowGap * row), playerTurn));
            }
            int front = theirs.Count > RowShips ? (theirs.Count + 1) / 2 : theirs.Count;
            var enemyOffsets = new Vector3[theirs.Count];
            float gap = 0f;
            // Translate the enemy line until the nearest opposing pair is at the chosen range.
            float RequiredGap(Vector3 delta)
            {
                float along = Vector3.Dot(delta, downwind);
                return Mathf.Sqrt(Mathf.Max(0f, range * range - along * along)) - Vector3.Dot(delta, towardFoes);
            }
            for (int i = 0; i < theirs.Count; i++)
            {
                int row = i / front, inRow = row == 0 ? front : theirs.Count - front;
                Vector3 offset = downwind * ((i % front - (inRow - 1) * 0.5f) * fleetGap) + towardFoes * (row * RowGap);
                enemyOffsets[i] = offset;
                gap = Mathf.Max(gap, RequiredGap(offset));
                foreach (var a in own) gap = Mathf.Max(gap, RequiredGap(offset - (a.at - p)));
            }
            for (int i = 0; i < theirs.Count; i++)
                foes.Add((theirs[i], p + towardFoes * gap + enemyOffsets[i], -playerTurn));
            startDistance = ClosestOpponents(p, own, foes);
            return true;
        }

        static float ClosestOpponents(Vector3 p,
                                      System.Collections.Generic.List<(ShipAI ai, Vector3 at, float turn)> own,
                                      System.Collections.Generic.List<(ShipAI ai, Vector3 at, float turn)> foes)
        {
            float closest = float.PositiveInfinity;
            foreach (var e in foes)
            {
                closest = Mathf.Min(closest, (e.at - p).sqrMagnitude);
                foreach (var a in own) closest = Mathf.Min(closest, (e.at - a.at).sqrMagnitude);
            }
            return foes.Count > 0 ? Mathf.Sqrt(closest) : 0f;
        }

        /// <summary>"3 на 2" for a fleet, the mode's name for the rest (the summary, the screen).</summary>
        public string ModeLabel
        {
            get
            {
                if (Mode != BattleMode.Fleet) return Mode.ToString();
                int a = 1, e = 0;
                if (allies != null) foreach (var x in allies) if (x != null) a++;
                if (enemies != null) foreach (var x in enemies) if (x != null) e++;
                return $"{a} на {e}";
            }
        }

        /// <summary>The levels of this battle's bots: one name if they all share it, else "різна".</summary>
        public string LevelLabel
        {
            get
            {
                string one = null;
                foreach (var a in battleAIs)
                {
                    if (a == null || a.difficulty == null) continue;
                    if (one == null) one = a.difficulty.name;
                    else if (one != a.difficulty.name) return "різна";
                }
                return one ?? (Difficulty != null ? Difficulty.name : "?");
            }
        }

        /// <summary>Puts an AI ship at a point, heading <paramref name="turn"/> degrees from the player's heading, and starts its AI.</summary>
        void Place(ShipAI ai, Vector3 position, float turn, Vector3 playerBow, int team, AIDifficulty level = null, Captain who = null,
                   bool stationary = false)
        {
            if (ai == null) return;
            var go = ai.gameObject;
            ai.passive = stationary;
            if (stationary)
            {
                ai.enabled = false;
                if (go.TryGetComponent<Rigidbody>(out var body))
                    body.constraints |= RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezePositionZ |
                                        RigidbodyConstraints.FreezeRotationY;
            }
            ActivateShip(go, position, Rotate(playerBow, turn), team, stationary);
            if (stationary) return;
            Captain saved = null;
            if (fixedCaptains != null) fixedCaptains.TryGetValue(go.name, out saved);
            Captain given = null;
            if (captainOf != null) captainOf.TryGetValue(ai, out given);   // a fleet battle: her own (#214)
            ai.requested = who ?? saved ?? given ?? (team == ShipTeam.PlayerTeam ? null : enemyCaptain);   // ResetBrain below takes him (or draws one)
            AIDifficulty own = null;
            if (levelOf != null) levelOf.TryGetValue(ai, out own);
            ai.difficulty = level != null ? level : own != null ? own : Difficulty != null ? Difficulty : ai.difficulty;
            ai.ResetBrain();
        }

        void ActivateShip(GameObject go, Vector3 position, Vector3 heading, int team, bool stationary = false)
        {
            var hull = go.GetComponent<ShipHull>();
            float bowSign = hull != null ? hull.bowSign : 1f;
            position.y = hull != null ? -hull.waterlineY : player.transform.position.y;
            var rotation = Quaternion.LookRotation(heading * bowSign, Vector3.up);
            var damage = go.GetComponent<ShipDamage>();
            bool wokeBefore = damage != null && !wokenShips.Add(damage);
            if (go.TryGetComponent<ShipTeam>(out var shipTeam)) shipTeam.team = team;
            go.transform.SetPositionAndRotation(position, rotation);
            go.SetActive(true);
            if (stationary && team != ShipTeam.PlayerTeam && go.TryGetComponent<ShipSails>(out var sails))
                sails.SetNow(sails.FullTier);
            if (damage != null)
            {
                damage.SetHome(position, rotation);
                if (wokeBefore) damage.Repair(true);
            }
            if (wokeBefore) ResetForBattle(go);
        }

        /// <summary>
        /// What a repair does not put back but a new battle must (#75): the sails ordered and set as at the start
        /// (ShipSails.startLevel), round shot selected and loaded on both sides and both ready (#102: the reload of the
        /// last battle used to go on into the new one).
        /// </summary>
        static void ResetForBattle(GameObject ship)
        {
            if (ship == null) return;
            if (ship.TryGetComponent<ShipSails>(out var sails)) sails.ResetToStart();
            if (ship.TryGetComponent<ShipCannons>(out var cannons)) cannons.ResetForBattle();
        }

        float StartDraw(float min, float max) => startRng != null ? min + (max - min) * (float)startRng.NextDouble() : Random.Range(min, max);

        static Vector3 Rotate(Vector3 dir, float degrees) => Quaternion.AngleAxis(degrees, Vector3.up) * dir;

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => Loading, DrawLoading);   // the loading screen: the GUI, over everything, only while it stands (#293)

        void OnEnable() { fireHeldUntil = 0f; ShipDamage.HitDone += OnAnyHit; ShipCollisions.Collided += OnCollided; ShipCollisions.HitShore += OnHitShore; ShipCollisions.Shoal += OnShoal; SailingGame.UI.Toolkit.HudRoot.Late(TickHud); }
        void OnDisable()
        {
            ShipDamage.HitDone -= OnAnyHit; ShipCollisions.Collided -= OnCollided; ShipCollisions.HitShore -= OnHitShore; ShipCollisions.Shoal -= OnShoal;
            SailingGame.UI.Toolkit.HudRoot.Unlate(TickHud);
            ShowHud(false, false);
            if (Loading) { Loading = false; SailingGame.Core.GameTime.Release(LoadingKey); }
        }
        void OnCollided(ShipCollisions.Impact i) { lastHit = Time.time; met = true; }
        /// <summary>The sides have come to blows or within quietDistance of each other this battle (the arena's escape rule).</summary>
        bool met;
        void OnHitShore(ShipCollisions.ShoreImpact i) => lastHit = Time.time;
        void OnShoal(ShipCollisions.ShoalEvent e) => lastHit = Time.time;
        void OnAnyHit(ShipDamage s, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts) { lastHit = Time.time; met = true; }

        /// <summary>
        /// A side that keeps away gets away and the battle ends: further than escapeDistance from every ship of the other
        /// side for escapeTime; or nobody hit anybody for quietTime while further apart than quietDistance. Who got away:
        /// a retreating AI, else the ship opening the distance faster.
        /// </summary>
        void WatchEscape()
        {
            if (escaped != 0 || Mode == BattleMode.TargetPractice || Mode == BattleMode.Voyage || player == null || !player.Fighting) return;
            ShipAI near = null;
            float dist = float.MaxValue;
            foreach (var e in enemies)
            {
                if (e == null || !e.gameObject.activeInHierarchy || e.Team == null || !e.Team.Fighting) continue;
                float d = Vector3.Distance(e.transform.position, player.transform.position);
                if (d < dist) { dist = d; near = e; }
            }
            if (near == null) return;
            if (dist <= quietDistance) met = true;
            // Arena (M20.1, 2026-12-10): two bots start 300-800 m apart at any heading; until they have met nobody has
            // "escaped" — 31 battles of 630 ended at 60 or 120 s without a shot. Unless one of them is running outright
            if (arena && !met && near.CurrentMode != ShipAI.Mode.Retreat && (OwnAI == null || OwnAI.CurrentMode != ShipAI.Mode.Retreat))
            {
                farSince = -1f;
                lastHit = Time.time;
                return;
            }
            if (dist > escapeDistance) { if (farSince < 0f) farSince = Time.time; }
            else farSince = -1f;
            bool far = farSince >= 0f && Time.time - farSince >= escapeTime;
            // M20.1 (QuietApart, accepted 2026-12-13, #104; v44_main: battles "broke off" while they had been within 350 m a
            // moment before and only stopped hitting while manoeuvring): quiet from the later of the last hit and the last
            // time within QuietNear, and quiet anyway QuietCap after the last hit (was: from the last hit alone)
            if (dist <= QuietNear) lastNear = Time.time;
            float now = Time.time;
            bool byHits = now - lastHit >= quietTime && dist > quietDistance;
            bool quiet = dist > quietDistance && (now - Mathf.Max(lastHit, lastNear) >= quietTime || now - lastHit >= QuietCap);
            if (byHits && !quiet)
            {
                if (!quietNearNoted)
                {
                    quietNearNoted = true;
                    Debug.Log($"[Battle] quiet {now - lastHit:F0} s but under {QuietNear:F0} m {now - lastNear:F0} s ago: goes on");
                }
            }
            else quietNearNoted = false;
            if (!far && !quiet) return;

            Vector3 away = near.transform.position - player.transform.position;
            away.y = 0f;
            away.Normalize();
            var pb = player.GetComponent<Rigidbody>();
            var eb = near.GetComponent<Rigidbody>();
            float herAway = eb != null ? Vector3.Dot(eb.linearVelocity, away) : 0f;
            float ourAway = pb != null ? Vector3.Dot(pb.linearVelocity, -away) : 0f;
            bool sheRan = near.CurrentMode == ShipAI.Mode.Retreat || herAway >= ourAway;
            // Arena: our side is a bot too, and may be the one running
            var own = OwnAI;
            if (own != null && own.CurrentMode == ShipAI.Mode.Retreat && near.CurrentMode != ShipAI.Mode.Retreat) sheRan = false;
            escaped = sheRan ? 2 : -2;
            // Arena (2026-12-11, M20.1): quiet, nobody running — not an escape: they drifted apart and stopped hitting each
            // other (mirror run: 160 of 223 "escapes" in a sample, the "escaper" with 59% of his hull). Its own outcome
            bool running = near.CurrentMode == ShipAI.Mode.Retreat || (own != null && own.CurrentMode == ShipAI.Mode.Retreat);
            if (arena && !far && !running)
            {
                escaped = 4;
                Debug.Log($"[Battle] broke off — no hits for {quietTime:F0} s at {dist:F0} m, nobody running (enemy {near.CurrentMode}, opening {herAway:F1} m/s; " +
                          $"you {(own != null ? own.CurrentMode.ToString() : "-")}, {ourAway:F1} m/s)");
                return;
            }
            Debug.Log($"[Battle] {(sheRan ? near.name + " escaped" : "player escaped")} — {(far ? $"over {escapeDistance:F0} m for {escapeTime:F0} s" : $"no hits for {quietTime:F0} s at {dist:F0} m")} " +
                      $"(enemy {near.CurrentMode}, opening {herAway:F1} m/s; you {ourAway:F1} m/s)");
        }

        /// <summary>" · капітан: Чорний Лис" (or two, 1 against 2): the enemy captains of this battle.</summary>
        string Captains()
        {
            if (Mode == BattleMode.TargetPractice || enemies == null) return "";
            var names = new System.Collections.Generic.List<string>();
            foreach (var e in enemies)
                if (e != null && e.gameObject.activeInHierarchy && e.Captain != null) names.Add(e.Captain.name);
            return names.Count == 0 ? "" : $" · капітан{(names.Count > 1 ? "и" : "")}: {string.Join(", ", names)}";
        }

        /// <summary>The AI ships of this battle (enemies, then the ally), as placed when it began — a ship that sank since stays in.</summary>
        public System.Collections.Generic.List<ShipAI> Captained()
        {
            var list = new System.Collections.Generic.List<ShipAI>();
            foreach (var a in battleAIs) if (a != null && a.Captain != null) list.Add(a);
            return list;
        }

        /// <summary>#250: the same into a list of the caller's (the summary asks on every GUI event).</summary>
        public void Captained(System.Collections.Generic.List<ShipAI> into)
        {
            into.Clear();
            foreach (var a in battleAIs) if (a != null && a.Captain != null) into.Add(a);
        }

        /// <summary>#250: changes whenever <see cref="ModeLabel"/> or <see cref="LevelLabel"/> may have — a text made
        /// from them is kept while this stays the same.</summary>
        public int LabelsKey
        {
            get
            {
                int k = (int)Mode;
                if (allies != null) foreach (var x in allies) k = k * 31 + (x != null ? 1 : 2);
                if (enemies != null) foreach (var x in enemies) k = k * 37 + (x != null ? 1 : 2);
                foreach (var a in battleAIs) k = k * 397 ^ (a == null || a.difficulty == null ? 0 : a.difficulty.GetInstanceID());
                return k * 397 ^ (Difficulty != null ? Difficulty.GetInstanceID() : 0);
            }
        }

        readonly System.Collections.Generic.List<ShipAI> battleAIs = new System.Collections.Generic.List<ShipAI>();

        /// <summary>The captains of this battle for the record: "ShipName: Чорний Лис; ShipName2: Капітан Сивий".</summary>
        public string CaptainsRecord()
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (var a in Captained()) parts.Add($"{a.name}: {a.Captain.name}");
            return string.Join("; ", parts);
        }

        /// <summary>Each captain of this battle in full (ship, name, axes, tricks, habits), one JSON line each, for the record.</summary>
        public System.Collections.Generic.List<string> CaptainDetails()
        {
            var list = new System.Collections.Generic.List<string>();
            foreach (var a in Captained()) list.Add($"{{\"ship\":\"{a.name}\",\"captain\":{a.Captain.RecordLine()}}}");
            return list;
        }

        /// <summary>For the record and the screen: "player won", "player lost", "enemy escaped", "player escaped", "" while it goes on.</summary>
        public string OutcomeText => Outcome switch
        {
            1 => "player won",
            -1 => "player lost",
            2 => "enemy escaped",
            -2 => "player escaped",
            3 => "time out",
            4 => "broke off",
            _ => "",
        };

        /// <summary>+1 won, -1 lost, +2 enemy escaped, -2 player escaped, +3 time out (arena), +4 broke off (arena: quiet, nobody running), 0 still fighting (or target practice).</summary>
        public int Outcome
        {
            get
            {
                if (Mode == BattleMode.TargetPractice || Mode == BattleMode.Voyage || player == null) return 0;
                if (escaped != 0 && player.Fighting) return escaped;
                if (!player.Fighting) return -1;
                foreach (var e in enemies)
                    if (e != null && e.gameObject.activeInHierarchy && e.Team != null && e.Team.Fighting) return 0;
                return 1;
            }
        }

        GUIStyle loadingStyle;
        long headOf;

        /// <summary>What the line at the top right is made of, as one number: it is written anew only when this changes (#250).</summary>
        long HeadOf()
        {
            long k = (int)Mode + 1;
            void Mix(int v) => k = unchecked(k * 1099511628211L + v + 1);
            Mix(Difficulty != null ? Difficulty.GetInstanceID() : 0);
            foreach (var a in battleAIs) Mix(a != null && a.difficulty != null ? a.difficulty.GetInstanceID() : 0);
            if (allies != null) foreach (var a in allies) Mix(a != null ? 1 : 0);
            Mix(-7);
            if (enemies != null)
                foreach (var e in enemies)
                    Mix(e == null ? 0 : !e.gameObject.activeInHierarchy || e.Captain == null ? 1 : e.Captain.name != null ? e.Captain.name.GetHashCode() : 2);
            return k;
        }

        void DrawLoading()
        {
            if (!Loading) return;
            // over everything else on screen (the HUD of UI Toolkit draws under the GUI)
            GUI.depth = -1000;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;
            loadingStyle ??= new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { fontSize = 30, alignment = TextAnchor.MiddleCenter };
            loadingStyle.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
            GUI.Label(new Rect(0, 0, Screen.width, Screen.height), Mode == BattleMode.Voyage ? "Завантаження островів навколо…" : "Завантаження…", loadingStyle);
        }

        string headText;

        void ShowHud(bool head, bool outcome)
        {
            if (headLabel == null) return;
            SailingGame.UI.Toolkit.Ui.Show(headLabel, head);
            SailingGame.UI.Toolkit.Ui.Show(keysLabel, head);
            SailingGame.UI.Toolkit.Ui.Show(outcomeLabel, outcome);
        }

        /// <summary>The mode line and the keys at the top right, the outcome in the middle (#293: UI Toolkit, written when they change).</summary>
        void TickHud()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.BattleManager");
            if (headLabel == null)
            {
                var layer = SailingGame.UI.Toolkit.HudRoot.Layer(SailingGame.UI.Toolkit.HudLayer.Center);
                if (layer == null) return;
                headLabel = SailingGame.UI.Toolkit.Ui.Text(layer, 15, false, TextAnchor.UpperRight);
                keysLabel = SailingGame.UI.Toolkit.Ui.Text(layer, 15, false, TextAnchor.UpperRight);
                outcomeLabel = SailingGame.UI.Toolkit.Ui.Text(layer, 46, true, TextAnchor.MiddleCenter);
                SailingGame.UI.Toolkit.Ui.Shadow(outcomeLabel, 2f, new Color(0f, 0f, 0f, 0.6f));
            }
            if (Loading || Mode == BattleMode.Voyage) { ShowHud(false, false); return; }
            long of = HeadOf();
            if (headText == null || of != headOf)
            {
                headOf = of;
                string mode = Mode switch
                {
                    BattleMode.TargetPractice => "target practice",
                    BattleMode.Duel => "duel 1 on 1",
                    BattleMode.OneVsTwo => "1 against 2",
                    BattleMode.TwoVsTwo => "2 on 2",
                    _ => ModeLabel,
                };
                headText = $"{mode} · AI {LevelLabel}{Captains()}";
            }
            float right = Screen.width - 20f - SailingGame.UI.BattleMinimap.ReservedWidth;   // left of the minimap (M10.5)
            var white = new Color(1f, 1f, 1f, 0.85f);
            SailingGame.UI.Toolkit.Ui.Place(headLabel, new Rect(right - 600f, 52f, 600f, 22f));
            SailingGame.UI.Toolkit.Ui.Set(headLabel, headText + TuneMark(), white);
            SailingGame.UI.Toolkit.Ui.Place(keysLabel, new Rect(right - 600f, 74f, 600f, 22f));
            SailingGame.UI.Toolkit.Ui.Set(keysLabel, "F4 new battle · F5 target · F9 difficulty · F10 stats · F11 weather · Space pause · V camera · M map", white);

            int outcome = Outcome;
            ShowHud(true, outcome != 0);
            if (outcome == 0) return;
            string text = outcome == 1 ? "VICTORY" : outcome == -1 ? "DEFEAT" : outcome == 2 ? "ENEMY ESCAPED" : outcome == 3 ? "TIME OUT" : outcome == 4 ? "BROKE OFF" : "YOU ESCAPED";
            SailingGame.UI.Toolkit.Ui.Place(outcomeLabel, new Rect(0f, Screen.height * 0.22f, Screen.width, 60f));
            SailingGame.UI.Toolkit.Ui.Set(outcomeLabel, text, outcome == 1 ? new Color(1f, 0.85f, 0.4f) : outcome == -1 ? new Color(1f, 0.4f, 0.3f) : new Color(0.8f, 0.85f, 0.9f));
        }

        int tuneMarkOf = -1;
        string tuneMark = "", tuneMarkPreset;
        /// <summary>#117: the combat knobs (F11) are off ×1 — said on the battle's line, with the preset's name.</summary>
        string TuneMark()
        {
            int now = SailingGame.Core.CombatTune.Version;
            string preset = SailingGame.Core.CombatTune.PresetName;
            if (now == tuneMarkOf && ReferenceEquals(preset, tuneMarkPreset)) return tuneMark;
            tuneMarkOf = now;
            tuneMarkPreset = preset;
            return tuneMark = SailingGame.Core.CombatTune.IsDefault ? "" : preset.Length > 0 ? $" · ручки: {preset}" : " · ручки змінено";
        }

        /// <summary>Which ships have been switched on once (their components have woken up and can be repaired).</summary>
    }
}
