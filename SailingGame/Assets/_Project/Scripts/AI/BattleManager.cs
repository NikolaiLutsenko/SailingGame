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
    /// F5 — target practice (the anchored dummy), F6 — duel 1 on 1, F7 — 1 against 2, F8 — 2 on 2 (an AI ally),
    /// F9 — difficulty (easy / normal / hard; starts a new battle). R still repairs every ship and puts the AI ships
    /// back where the battle started them.
    /// Won: every enemy sunk (water or hull HP 0), struck or without the men to work her. Lost: the same for your ship.
    /// </summary>
    public class BattleManager : MonoBehaviour
    {
        public enum BattleMode { TargetPractice, Duel, OneVsTwo, TwoVsTwo }

        public ShipTeam player;
        [Tooltip("The anchored target dummy (target practice only)")]
        public GameObject dummy;
        public ShipAI[] enemies = new ShipAI[2];
        public ShipAI ally;
        [Tooltip("Easy, Normal, Hard")]
        public AIDifficulty[] difficulties = new AIDifficulty[3];
        public int difficultyIndex = 1;
        public BattleMode startMode = BattleMode.Duel;
        /// <summary>The enemy captain chosen in the menu (null = a new random one for each enemy, each battle; the ally is always random). MECHANICS.md M6.9.9.</summary>
        [System.NonSerialized] public Captain enemyCaptain;
        /// <summary>The time of day, the wind (weather state) and the clouds chosen in the menu: null = random. MECHANICS.md M17.4.</summary>
        [System.NonSerialized] public SailingGame.Weather.TimeOfDay battleTime;
        [System.NonSerialized] public SailingGame.Weather.WeatherState battleState;
        [System.NonSerialized] public SailingGame.Weather.Cloudiness battleClouds;
        /// <summary>The precipitation chosen in the menu: null = dry. MECHANICS.md M17.4, M17.9.</summary>
        [System.NonSerialized] public SailingGame.Weather.Precipitation? battlePrecipitation;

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
        /// <summary>This battle's start distance to the (first) enemy, m.</summary>
        [System.NonSerialized] public float startDistance = 550f;
        [Tooltip("The ally starts this far to the player's side, m")]
        public float allyDistance = 160f;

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

        GUIStyle bigStyle, smallStyle;
        float startedAt;
        bool announced, begunOnce;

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
        /// <summary>Fixes on trial that change the battle, not one ship (ShipAI.BattleLevel, M20.11): the arena sets them</summary>
        [System.NonSerialized] public ShipAI.Fix battleFixes;
        /// <summary>The quick start's saved captains by ship (M11.9): a ship named here gets this one instead of a draw; null = none</summary>
        [System.NonSerialized] public System.Collections.Generic.Dictionary<string, Captain> fixedCaptains;
        /// <summary>The bot in the player's place (arena), or null.</summary>
        ShipAI OwnAI => arena && player != null ? player.GetComponent<ShipAI>() : null;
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
                if (k.f5Key.wasPressedThisFrame) Begin(BattleMode.TargetPractice);
                if (k.f6Key.wasPressedThisFrame) Begin(BattleMode.Duel);
                if (k.f7Key.wasPressedThisFrame) Begin(BattleMode.OneVsTwo);
                if (k.f8Key.wasPressedThisFrame) Begin(BattleMode.TwoVsTwo);
                if (k.f9Key.wasPressedThisFrame)
                {
                    difficultyIndex = (difficultyIndex + 1) % Mathf.Max(1, difficulties.Length);
                    Begin(Mode);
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

        /// <summary>
        /// The battle's own fixes on trial (ShipAI.BattleLevel, M20.11): at the arena as it set them; in the game those of the
        /// -botFix key, else of the settings (taken here, from this battle on). LongGuns (M1.1, M5.6): one ammo profile for
        /// the whole battle, every ship's guns — logged once. RealSea (M8.9): the sea, every hull, helm and the camera.
        /// </summary>
        void SetBattleFixes()
        {
            if (!arena)
            {
                ShipAI.TakeChosenFixes();   // before the ships' ResetBrain, which takes DefaultFixes
                battleFixes = ShipAI.DefaultFixes & ShipAI.BattleLevel;
            }
            // RealSea (M8.9, #134): the sea's spectrum and every hull's mass and inertia follow (RealSea.Changed); the helm
            // and the bot's models read it live
            bool realSea = (battleFixes & ShipAI.Fix.RealSea) != 0;
            if (realSea != SailingGame.Core.RealSea.On)
                Debug.Log($"[Battle] fix RealSea on trial {(realSea ? "on" : "off")} (M8.9): waves ×0.6 in height, choppiness 0.8, " +
                          "the hull's water over L/6; centre of mass halfway up, added mass, roll gyration 0.45 B; rudder 5.5 s, slow swing, " +
                          "way ×5 / ×6 slower, keel 0.7 1/s; camera pivot smoothed");
            SailingGame.Core.RealSea.Set(realSea);
            bool longGuns = (battleFixes & ShipAI.Fix.LongGuns) != 0;
            AmmoType.SetLongGuns(longGuns);
            if (!longGuns) return;
            var guns = player != null ? player.GetComponent<ShipCannons>() : null;
            string reach = "";
            if (guns != null)
                for (int k = 0; k < 3; k++)
                {
                    var a = guns.Ammo(k);
                    if (a != null) reach += $" {a.kind} {a.LevelReach:F0} m (top {a.MaxElevation:F1}°)";
                }
            Debug.Log($"[Battle] fix LongGuns on trial: each shot's distance profile (M1.1, M5.6) — reach level to level:{reach}; " +
                      "round ×1 → ×0.5 by 600 m flown, chain ×0.36 to 50 m / ×0.9 120–250 m / ×0.72 at 420 m, grape men ×1.35 → ×2.4 50–150 m → ×1.2 at 300 m, rig ×0.48 → ×0.72 → ×0.36, guns ×0.67 → ×1.3 → ×0.65, bot's grape near 200 m (v4)");
        }

        public void Begin(BattleMode mode)
        {
            Mode = mode;
            // Nothing of the last battle flies on into this one (#75): its balls (their broadsides closed while the
            // last battle's record is still open) and its powder smoke
            CannonballSystem.Instance?.ClearAll();
            GunSmoke.Instance?.ClearAll();
            // Battle-level fixes on trial (M20.11): the arena sets them (both ships have them); in the game the -botFix key's
            // or the settings'
            SetBattleFixes();
            Began?.Invoke(mode);
            startedAt = Time.time;
            fireHeldUntil = Time.time + startFireHold;
            announced = false;
            escaped = 0;
            farSince = -1f;
            lastHit = Time.time;
            lastNear = Time.time;   // M20.1: nothing from the previous battle (M20.12)
            quietNearNoted = false;
            met = false;
            if (player == null) return;
            // A new battle after the first: the player's ship is repaired (where she is; brought back if she sank)
            var playerDamage = player.GetComponent<ShipDamage>();
            var ownAI = OwnAI;   // the arena's bot in the player's place: Place below repairs and starts her
            if (begunOnce && playerDamage != null && ownAI == null) playerDamage.Repair(!player.gameObject.activeSelf);
            begunOnce = true;
            ResetForBattle(player.gameObject);

            foreach (var e in enemies) if (e != null) e.gameObject.SetActive(false);
            if (ally != null) ally.gameObject.SetActive(false);
            if (dummy != null) dummy.SetActive(mode == BattleMode.TargetPractice);

            Vector3 p = player.transform.position;
            var helm = player.GetComponent<ShipHelmControl>();
            Vector3 bow = helm != null ? helm.Bow : player.transform.forward;
            Vector3 right = Vector3.Cross(Vector3.up, bow);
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

            // The battle's islands: a new map placed so that all these points are in open deep water (PLAN_MapGen.md)
            var islands = SailingGame.World.IslandMap.Instance;
            if (islands != null)
            {
                var spots = new System.Collections.Generic.List<Vector3>();
                switch (mode)
                {
                    case BattleMode.TargetPractice: if (dummy != null) spots.Add(dummy.transform.position); break;
                    case BattleMode.Duel: spots.Add(duelEnemy); break;
                    case BattleMode.OneVsTwo: spots.Add(firstEnemy); spots.Add(secondEnemy1v2); break;
                    case BattleMode.TwoVsTwo: spots.Add(allyAt); spots.Add(firstEnemy); spots.Add(secondEnemy2v2); break;
                }
                islands.PrepareBattle(p, spots);
            }

            if (ownAI != null) Place(ownAI, p, 0f, bow, ShipTeam.PlayerTeam, ownDifficulty, ownCaptain);
            switch (mode)
            {
                case BattleMode.Duel:
                    Place(enemies[0], duelEnemy, startTurn, bow, 1, arena ? enemyDifficulty : null);
                    break;
                case BattleMode.OneVsTwo:
                    Place(enemies[0], firstEnemy, turnA, bow, 1);
                    Place(enemies[1], secondEnemy1v2, turnB, bow, 1);
                    break;
                case BattleMode.TwoVsTwo:
                    Place(ally, allyAt, 0f, bow, ShipTeam.PlayerTeam);
                    Place(enemies[0], firstEnemy, turnA, bow, 1);
                    Place(enemies[1], secondEnemy2v2, turnB, bow, 1);
                    break;
            }
            SailSet.DrawForBattle();   // the canvas of each side (MECHANICS.md -> M2.4)
            string what = mode == BattleMode.TargetPractice ? "target practice" : $"{mode}, {(Difficulty != null ? Difficulty.name : "?")}";
            var wind = SailingGame.Wind.WindSystem.Instance;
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
                    what += $", rain {rain.mode}";
                }
                var fog = SailingGame.Weather.FogEffect.Instance;
                if (fog != null)
                {
                    fog.level = SailingGame.Weather.PrecipitationRules.Fog(battlePrecipitation);
                    what += $", fog {fog.level}";
                }
            }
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
                if (ownAI != null) battleAIs.Add(ownAI);
            }
            Debug.Log($"[Battle] new battle: {what}");
            BattleRecorder.Instance?.BeginBattle(this, mode, Difficulty != null ? Difficulty.name : "?");
            StartLoading();
        }

        // ------------------------------------------------------------------ loading screen

        // The battle does not run until its world is ready (2026-12-09, the user: "the ship shows first, then everything
        // loads in"; the battle must not start before the terrain is loaded). The terrain, the weather and the ships are
        // set within Begin, but the plants gather for the camera on the next frame, the water, the clouds and the
        // minimap settle over a few frames, and the first frames of a new map hitch. So the game stays stopped under a
        // dark screen for at least LoadMinSeconds and LoadMinFrames, until the plants are gathered and a frame takes
        // under LoadSmoothFrame s; at most LoadMaxSeconds
        const float LoadMinSeconds = 1f, LoadMaxSeconds = 10f, LoadSmoothFrame = 0.05f;
        const int LoadMinFrames = 30;
        static readonly object LoadingKey = new object();
        float loadingSince = -1f;
        int loadingFrames;

        /// <summary>The battle's world is still being made ready (the loading screen is up).</summary>
        public static bool Loading { get; private set; }

        void StartLoading()
        {
            Loading = true;
            loadingSince = Time.realtimeSinceStartup;
            loadingFrames = 0;
            SailingGame.Core.GameTime.Hold(LoadingKey);
        }

        void LateUpdate()
        {
            if (!Loading) return;
            loadingFrames++;
            float waited = Time.realtimeSinceStartup - loadingSince;
            var flora = SailingGame.World.IslandMap.Instance != null
                ? SailingGame.World.IslandMap.Instance.GetComponent<SailingGame.World.IslandFlora>() : null;
            bool ready = waited >= LoadMinSeconds && loadingFrames >= LoadMinFrames
                         && (flora == null || flora.Ready) && Time.unscaledDeltaTime < LoadSmoothFrame;
            // The arena draws nothing: a few frames for the terrain and the waves' heights to arrive, no more
            if (arena && !arenaView) ready = loadingFrames >= 8;
            if (!ready && waited < LoadMaxSeconds) return;
            Loading = false;
            SailingGame.Core.GameTime.Release(LoadingKey);
            Debug.Log($"[Battle] world ready in {waited:F2} s, {loadingFrames} frames" + (ready ? "" : " (gave up waiting)"));
        }


        /// <summary>Puts an AI ship at a point, heading <paramref name="turn"/> degrees from the player's heading, and starts its AI.</summary>
        void Place(ShipAI ai, Vector3 position, float turn, Vector3 playerBow, int team, AIDifficulty level = null, Captain who = null)
        {
            if (ai == null) return;
            var go = ai.gameObject;
            var hull = go.GetComponent<ShipHull>();
            float bowSign = hull != null ? hull.bowSign : 1f;
            position.y = player.transform.position.y;
            Vector3 heading = Rotate(playerBow, turn);
            var rotation = Quaternion.LookRotation(heading * bowSign, Vector3.up);
            var d = go.GetComponent<ShipDamage>();
            bool wokeBefore = d != null && BattleState.Woke(d);
            go.transform.SetPositionAndRotation(position, rotation);
            go.SetActive(true);
            if (d != null)
            {
                d.SetHome(position, rotation);
                if (wokeBefore) d.Repair(true);
                BattleState.MarkWoke(d);
            }
            ResetForBattle(go);
            var t = go.GetComponent<ShipTeam>();
            if (t != null) t.team = team;
            ai.passive = false;
            Captain saved = null;
            if (fixedCaptains != null) fixedCaptains.TryGetValue(go.name, out saved);
            ai.requested = who ?? saved ?? (team == ShipTeam.PlayerTeam ? null : enemyCaptain);   // ResetBrain below takes him (or draws one)
            ai.difficulty = level != null ? level : Difficulty != null ? Difficulty : ai.difficulty;
            ai.ResetBrain();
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

        void OnEnable() { fireHeldUntil = 0f; ShipDamage.HitDone += OnAnyHit; ShipCollisions.Collided += OnCollided; ShipCollisions.HitShore += OnHitShore; ShipCollisions.Shoal += OnShoal; }
        void OnDisable()
        {
            ShipDamage.HitDone -= OnAnyHit; ShipCollisions.Collided -= OnCollided; ShipCollisions.HitShore -= OnHitShore; ShipCollisions.Shoal -= OnShoal;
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
            if (escaped != 0 || Mode == BattleMode.TargetPractice || player == null || !player.Fighting) return;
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
                if (Mode == BattleMode.TargetPractice || player == null) return 0;
                if (escaped != 0 && player.Fighting) return escaped;
                if (!player.Fighting) return -1;
                foreach (var e in enemies)
                    if (e != null && e.gameObject.activeInHierarchy && e.Team != null && e.Team.Fighting) return 0;
                return 1;
            }
        }

        GUIStyle loadingStyle;

        void OnGUI()
        {
            if (Loading)
            {
                // over everything else on screen (the HUD draws at depth 0)
                GUI.depth = -1000;
                GUI.color = Color.black;
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
                GUI.color = Color.white;
                loadingStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 30, alignment = TextAnchor.MiddleCenter };
                loadingStyle.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
                GUI.Label(new Rect(0, 0, Screen.width, Screen.height), "Завантаження…", loadingStyle);
                return;
            }
            smallStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 15, alignment = TextAnchor.UpperRight };
            smallStyle.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
            string diff = Difficulty != null ? Difficulty.name : "?";
            string mode = Mode switch
            {
                BattleMode.TargetPractice => "target practice",
                BattleMode.Duel => "duel 1 on 1",
                BattleMode.OneVsTwo => "1 against 2",
                _ => "2 on 2",
            };
            float right = Screen.width - 20f - SailingGame.UI.BattleMinimap.ReservedWidth;   // left of the minimap (M10.5)
            GUI.Label(new Rect(right - 600f, 52f, 600f, 22f), $"{mode} · AI {diff}{Captains()}", smallStyle);
            GUI.Label(new Rect(right - 600f, 74f, 600f, 22f), "F5 target · F6 1v1 · F7 1v2 · F8 2v2 · F9 difficulty · F10 stats · F11 weather · Space pause · V camera · M map", smallStyle);

            int outcome = Outcome;
            if (outcome == 0) return;
            bigStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 46, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            string text = outcome == 1 ? "VICTORY" : outcome == -1 ? "DEFEAT" : outcome == 2 ? "ENEMY ESCAPED" : outcome == 3 ? "TIME OUT" : outcome == 4 ? "BROKE OFF" : "YOU ESCAPED";
            var r = new Rect(0f, Screen.height * 0.22f, Screen.width, 60f);
            bigStyle.normal.textColor = new Color(0f, 0f, 0f, 0.6f);
            GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, bigStyle);
            bigStyle.normal.textColor = outcome == 1 ? new Color(1f, 0.85f, 0.4f) : outcome == -1 ? new Color(1f, 0.4f, 0.3f) : new Color(0.8f, 0.85f, 0.9f);
            GUI.Label(r, text, bigStyle);
        }

        /// <summary>Which ships have been switched on once (their components have woken up and can be repaired).</summary>
        static class BattleState
        {
            static readonly System.Collections.Generic.HashSet<ShipDamage> woke = new System.Collections.Generic.HashSet<ShipDamage>();
            public static bool Woke(ShipDamage d) => woke.Contains(d);
            public static void MarkWoke(ShipDamage d) => woke.Add(d);
        }
    }
}
