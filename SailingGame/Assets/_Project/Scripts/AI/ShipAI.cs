using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// The AI captain of a ship. It commands the ship only through <see cref="ShipHelmControl"/> orders — the same
    /// helm, sails, shot, aim and fire the player has: no extra speed, no faster reload, it sees what the player sees.
    ///
    /// Layers:
    /// - tactics (every few seconds, <see cref="AIDifficulty.reassessInterval"/>): picks a target (allies share them
    ///   out) and what to do — approach, lie broadside, rake (cross her stern or bow), evade, retreat, strike — by
    ///   scoring each; picks the shot for the range and the target's state;
    /// - navigation (4 times a second): tries every heading and scores it — progress toward the goal through the
    ///   polar diagram (so it beats to windward in tacks), the heading the tactic wants, the turn, a collision
    ///   look-ahead against every other ship;
    /// - helm (every frame): steers to that heading without swinging past it;
    /// - gunnery (every frame): lays each loaded side with the same ballistics as the player's aim, leading the
    ///   target; fires when she is in the guns' arc and range, no friend is in the way, and the shot has stayed good
    ///   for the reaction time.
    /// </summary>
    [RequireComponent(typeof(ShipHelmControl))]
    public class ShipAI : MonoBehaviour
    {
        public enum Mode { Idle, Approach, Broadside, Rake, Evade, Retreat, Struck, Ram }

        public AIDifficulty difficulty;
        [Tooltip("Does nothing: helm amidships, idle sail (a target dummy at anchor)")]
        public bool passive;
        [Tooltip("Sail kept set while passive or with no enemy, 0..1")]
        [Range(0f, 1f)] public float idleSail = 0f;

        [Header("Navigation")]
        [Tooltip("Collision look-ahead, seconds")]
        public float lookAhead = 8f;
        [Tooltip("Keep at least this many hull lengths from other ships")]
        public float clearance = 1.3f;
        [Tooltip("Helm: how far ahead the turn is judged, seconds (eases off before the heading, no swinging past it)")]
        public float helmLead = 2.5f;
        [Tooltip("Helm: degrees off the heading for hard over")]
        public float helmFullAt = 20f;

        [Header("Volley planning")]
        [Tooltip("Largest turn to bring a side to bear when it is needed at once, degrees; with more time before the side is " +
                 "loaded the ship may turn as far as it can in that time")]
        public float maxFireTurn = 50f;
        [Tooltip("Seconds to spare: the turn onto the firing heading starts when the time it takes plus this reaches the reload left")]
        public float volleyMargin = 1f;
        [Tooltip("Helm: degrees off the heading for hard over while bringing a side to bear (sharper than cruising)")]
        public float fireHelmFullAt = 8f;
        [Tooltip("Never turns to fire closer to the wind than this, degrees (the ship would lose way)")]
        public float fireNoGo = 40f;

        [Header("Captain's character (each tactic is a chance, not a rule)")]
        [Tooltip("Chance (per battle) that he keeps plenty of sail in a fight (min 85%) — a ship with way on turns fast; else min 60%")]
        [Range(0f, 1f)] public float keepsWayChance = 0.8f;
        [Tooltip("Chance (each time it comes up) that he puts off repairs while in the enemy's reach, unless the water or a fire is urgent")]
        [Range(0f, 1f)] public float patienceChance = 0.75f;
        [Tooltip("Chance (each time the enemy's side toward us is empty and ours loaded) that he closes in for grapeshot range")]
        [Range(0f, 1f)] public float boldChance = 0.6f;
        [Tooltip("Chance (each time) that he turns bow or stern to the enemy's loaded side while his own guns are empty")]
        [Range(0f, 1f)] public float shyChance = 0.6f;
        [Tooltip("Chance (per battle) that he fights on with few men instead of running (running does not bring men back)")]
        [Range(0f, 1f)] public float fightsOnChance = 0.4f;
        [Tooltip("Chance (per battle) that he makes use of an enemy who can hardly turn (dismasted, no way on, barely swinging): " +
                 "he takes station off her bow or stern, where her guns can't bear and his can")]
        [Range(0f, 1f)] public float exploitsCrippleChance = 0.85f;
        [Tooltip("Chance (each time a ram is worth it: way on, her side open to our stem, the blow hurting her far more " +
                 "than us) that he runs his stem into her side (MECHANICS.md M16.4); times 0.4..1 by seeksRaking, never on Easy")]
        [Range(0f, 1f)] public float ramChance = 0.6f;
        [Tooltip("Chance (rolled every windRollEvery seconds) that he reckons with the wind when he turns (MECHANICS.md M6.7): " +
                 "how long a turn takes each way round — through the wind a ship loses her way and barely swings — and picks the " +
                 "quicker way, or a heading he can reach without it; times 0.5..1 by the difficulty's evades")]
        [Range(0f, 1f)] public float readsWindChance = 0.8f;
        public float windRollEvery = 15f;   // 2026-12-08: 20 -> 15 s (the user: 20 s between decisions is too long)
        [Tooltip("A ram is only looked for within this distance, m")]
        public float ramRange = 350f;
        [Tooltip("...and when we can strike her within this many seconds")]
        public float ramTime = 45f;
        [Tooltip("Our speed on the way in at least this, m/s")]
        public float minRamSpeed = 3f;
        [Tooltip("After a ram (or one let go) not another for this long, s")]
        public float ramCooldown = 30f;
        [Tooltip("Chance (per battle) that he steers toward the positions that paid in every battle on the project (distance, " +
                 "the enemy's angle, where the enemy is off his bow, his point of sailing, who has the wind) and away from those that cost")]
        [Range(0f, 1f)] public float readsPositionsChance = 0.7f;
        [Tooltip("How strongly a learned position pulls the heading (the goal and the wanted heading weigh ~1)")]
        public float positionWeight = 0.25f;
        [Tooltip("Seconds ahead the position of a heading is judged at")]
        public float positionLookAhead = 10f;
        [Tooltip("Chance (per battle) that he fights at the distance the players' broadsides did best from (from every " +
                 "battle on the project, BotKnowledge), blended with his own reckoning")]
        [Range(0f, 1f)] public float copyPlayersChance = 0.6f;
        [Tooltip("Shot choice: how sharply he prefers the shot worth most (lower = nearly always the best, higher = more often another)")]
        [Range(0.05f, 1f)] public float ammoTemperature = 0.25f;

        [Header("Debug")]
        [Tooltip("Lines in the Scene view (and the Game view with Gizmos on): heading (yellow), goal (cyan), target (red); a label under the ship")]
        public bool showDebug = true;
        public bool log = true;
        [Tooltip("Every this many seconds in a fight: one [State] line for this ship and one for its target (0 = never)")]
        public float stateLogInterval = 2f;

        public static readonly List<ShipAI> All = new List<ShipAI>();

        public Mode CurrentMode => mode;
        public ShipTeam Target => target;
        public ShipTeam Team => team;

        ShipHelmControl helm;
        ShipTeam team;
        ShipCannons cannons;
        ShipDamage damage;
        ShipHull hull;
        Rigidbody rb;
        ShipCrewOrders crewOrders;

        Mode mode = Mode.Idle;
        ShipTeam target;
        float nextThink, nextNav;
        float desiredHeading;
        bool hasHeading;
        float sailOrder = 1f;
        Vector3 goal;
        bool hasGoal;
        float preferred, preferredWeight;
        AmmoKind ammo = AmmoKind.Round;
        AmmoKind pendingAmmo = AmmoKind.Round;
        float pendingSince;
        float loggedSail = -1f;
        readonly float[] range = { 400f, 300f, 150f };   // reach of each kind of shot, m (refreshed)
        float rangeTime = float.NegativeInfinity;
        readonly float[] goodSince = { -1f, -1f };
        readonly Vector2[] aimNoise = new Vector2[2];
        readonly bool[] noiseRolled = new bool[2];
        readonly float[] leadNoise = new float[2];
        readonly Dictionary<ShipTeam, float> mastTops = new Dictionary<ShipTeam, float>();
        int fireTurnSide = -1;                       // the side being brought to bear, -1 = none
        float fireTurnUntil;                         // give up the turn after this
        readonly float[] fireTurnBlocked = new float[2];   // after giving up: not this side again until then
        readonly string[] noShot = { "", "" };                // why each side did not fire last time it looked (for the log)
        bool committed;                                       // turning onto the firing heading (no other manoeuvre now)
        readonly string[] planWhy = { "", "" };               // why each side has no volley plan (for the log)
        float statusLoggedAt, stateLoggedAt;
        float loggedHeading = float.NaN;
        string loggedHeadingWhy = "", headingWhy = "";
        readonly string[] loggedNoShot = { "", "" };
        readonly float[] noShotLoggedAt = new float[2];
        string loggedDutyWhy = "";

        // Character of this battle and the rolls of the moment
        float minFightSail = 0.85f;
        bool fightsOn, copiesPlayers, readsPositions, exploitsCripple;
        // What we see of the enemy's handling: the fastest she has swung lately (deg/s, slowly forgotten), and how helpless she is
        float enemyYawPeak = 5f, enemyHelpless;
        ShipTeam watched;
        bool loggedCripple;
        float deferUntil = -1f, deferRollAt = -1f;     // repairs put off until then; next roll
        float closeUntil = -1f, windowRolledAt = -1f;  // closing in for grape until then; her reload window rolled for
        float shyUntil = -1f, shyRolledAt = -1f;
        float ammoRollAt = -1f;
        AmmoKind rolledAmmo = AmmoKind.Round;

        // What a hit of each kind of shot does, learned from every hit in the battle (both sides), at full muzzle force:
        // men killed, hull HP, guns dismounted. Starting values from the logged battles of 2026-12-07
        static readonly Vector3[] perHit = { new Vector3(0.9f, 8f, 0.1f), new Vector3(0.5f, 1.5f, 0.03f), new Vector3(0.4f, 0.25f, 0.01f) };
        static bool learning;

        // Gunnery table per shot kind (built from the real ballistics): by distance — time of flight, speed and descent at
        // the end, how far the fall moves per degree of elevation
        class ShotTable { public readonly List<float> d = new(), tof = new(), v = new(), descent = new(); }
        readonly ShotTable[] tables = new ShotTable[3];
        readonly List<Vector3> arc = new List<Vector3>();
        readonly float[] worthRange = { 300f, 220f, 120f };   // hit chance (broadside on) still at least the minimum, m
        readonly float[] bestRange = { 200f, 150f, 80f };     // a ball still does 85% of the best it can, m
        ShipTeam tableTarget;

        // This battle's gunnery, for the summary
        int volleys;
        readonly int[] volleysBySide = new int[2];
        float sumDist, sumChance, sumInterval, lastVolleyAt = -1f, battleStart;
        bool summaryLogged;
        GUIStyle style, struckStyle;

        // ------------------------------------------------------------------ life

        void Awake()
        {
            helm = GetComponent<ShipHelmControl>();
            team = GetComponent<ShipTeam>();
            if (team == null) { team = gameObject.AddComponent<ShipTeam>(); team.team = 1; }
            cannons = GetComponent<ShipCannons>();
            damage = GetComponent<ShipDamage>();
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
            crewOrders = GetComponent<ShipCrewOrders>();
            if (difficulty == null) difficulty = AIDifficulty.Create("Normal");
        }

        void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
            ShipCannons.VolleyFired += OnVolleyFired;
            ShipDamage.HitDone += OnHitForCalibration;
            CannonballSystem.VolleyLanded += OnVolleyLandedForCalibration;
            if (!learning) { ShipDamage.HitDone += Learn; learning = true; }
        }

        /// <summary>
        /// A tactic's chance, moved by how it and its opposite have gone in every battle on the project (BotKnowledge's
        /// journal of moves): each needs 5 tries to count; the better one's average exchange over 20 s, the likelier —
        /// up to ±25 points, never below 5% or above 95%. Still a chance: a move that went badly is still tried now and then.
        /// </summary>
        float Learned(string move, string opposite, float chance)
        {
            var kd = BotKnowledge.Current;
            var a = kd?.Move(move, false);
            var b = kd?.Move(opposite, false);
            if (a == null || b == null || a.count < 5f || b.count < 5f) return chance;
            float shift = Mathf.Clamp((a.Mean - b.Mean) * 5f, -0.25f, 0.25f);
            return Mathf.Clamp(chance + shift, 0.05f, 0.95f);
        }

        /// <summary>A new battle, a new captain: which habits he has this time (each a chance).</summary>
        /// <summary>The captain's thoughts, in Ukrainian, for the battle log window (the English log stays for the records).</summary>
        public static event System.Action<ShipAI, string> Thought;

        void Think(string ua)
        {
            if (log) Thought?.Invoke(this, ua);
        }

        public static string Ua(AmmoKind k) => k switch { AmmoKind.Round => "ядра", AmmoKind.Chain => "книпелі", _ => "картеч" };
        public static string Ua(Broadside s) => s == Broadside.Port ? "лівий борт" : s == Broadside.Starboard ? "правий борт" : "?";
        public static string Ua(Mode m) => m switch
        {
            Mode.Idle => "чекає",
            Mode.Approach => "зближення",
            Mode.Broadside => "бій бортом",
            Mode.Rake => "поздовжній залп",
            Mode.Evade => "ухиляється",
            Mode.Retreat => "відступ",
            Mode.Ram => "таран",
            _ => "здався",
        };
        static string Pct(float share) => $"{share * 100f:F0}%";

        /// <summary>
        /// Only what can be seen: how fast her bow has swung lately. The peak is forgotten at 0.12 deg/s every second, so a
        /// ship that could turn but holds her course still counts as able for a while (her speed counts too, below).
        /// </summary>
        void WatchEnemy(float dt)
        {
            if (target != watched) { watched = target; enemyYawPeak = 5f; }
            if (target == null || target.Body == null) return;
            float yaw = Mathf.Abs(target.Body.angularVelocity.y) * Mathf.Rad2Deg;
            enemyYawPeak = Mathf.Max(yaw, enemyYawPeak - 0.12f * dt);
        }

        /// <summary>
        /// 0..1: how little the enemy can turn, from what is seen — her way through the water (a ship without way hardly
        /// answers her helm; with a mast over the side even 5 m/s is little), how fast her bow has swung lately, a fallen mast.
        /// </summary>
        float EnemyHelplessness()
        {
            if (target == null) return 0f;
            float speed = Mathf.Abs(target.Helm != null ? target.Helm.Speed : Flat(target.Velocity).magnitude);
            int fallen = target.Damage != null ? target.Damage.FallenMasts : 0;
            float slow = Mathf.InverseLerp(fallen > 0 ? 5f : 3.5f, 1.5f, speed);
            float sluggish = Mathf.InverseLerp(2.5f, 0.8f, enemyYawPeak);
            return Mathf.Clamp01(slow * (0.55f + 0.45f * sluggish) + (fallen > 0 ? 0.2f : 0f));
        }

        void RollCharacter()
        {
            minFightSail = Random.value < keepsWayChance ? 0.85f : 0.6f;
            fightsOn = Random.value < Learned("AI: fight on", "AI: run with few men", fightsOnChance);
            copiesPlayers = Random.value < copyPlayersChance;
            readsPositions = Random.value < readsPositionsChance;
            exploitsCripple = Random.value < exploitsCrippleChance;
            loggedCripple = false;
            deferUntil = deferRollAt = closeUntil = windowRolledAt = shyUntil = shyRolledAt = ammoRollAt = -1f;
            ramUntil = ramRolledAt = -1f;
            windRolledAt = -1f;
            turnSign = 0;
            loggedFightOn = false;
            if (log) Debug.Log($"[AI] {name}: character this battle — sail in a fight ≥ {minFightSail * 100f:F0}% (chance {keepsWayChance:P0}), " +
                               $"{(fightsOn ? "fights on with few men" : "runs when too few men")} (chance {fightsOnChance:P0}); each time: " +
                               $"puts off repairs in the enemy's reach {patienceChance:P0}, closes in when the enemy is empty {boldChance:P0}, " +
                               $"turns away from the enemy's loaded side {shyChance:P0}, shot choice temperature {ammoTemperature:F2}; " +
                               $"{(readsPositions ? "steers by the positions that paid" : "ignores what positions paid")} (chance {readsPositionsChance:P0}), " +
                               $"{(copiesPlayers ? "fights at the players' best range" : "keeps his own range")} (chance {copyPlayersChance:P0}), " +
                               $"{(exploitsCripple ? "goes for the dead arc of an enemy who can't turn" : "ignores a crippled enemy's dead arc")} (chance {exploitsCrippleChance:P0})");
            Think($"характер цього бою — у бою тримає ≥ {minFightSail * 100f:F0}% вітрил; " +
                  $"{(fightsOn ? "б'ється далі, навіть коли мало людей" : "тікає, коли мало людей")} (шанс {Pct(fightsOnChance)}); щоразу: " +
                  $"відкладає ремонт під гарматами ворога {Pct(patienceChance)}, зближується, коли борт ворога порожній {Pct(boldChance)}, " +
                  $"відвертає від зарядженого борту ворога {Pct(shyChance)}; " +
                  $"{(readsPositions ? "обирає позиції, що окупались у минулих боях" : "не зважає на минулі позиції")}, " +
                  $"{(copiesPlayers ? "б'ється з дистанції, найкращої для гравців" : "тримає свою дистанцію")}, " +
                  $"{(exploitsCripple ? "заходить у мертву зону ворога, що не може повертати" : "не користається безпорадністю ворога")}");
        }

        /// <summary>
        /// What a hit of this shot does at this distance: from every battle on the project if there are 20 hits there to
        /// go on (blended in by how many), else what this battle has shown, times the force left.
        /// </summary>
        Vector3 PerHitAt(int k, float dist, float force)
        {
            Vector3 mine = perHit[k] * force;
            var kd = BotKnowledge.Current;
            if (kd == null || kd.hitSum == null || kd.hitSum.Length < 3 * BotKnowledge.Bins * 4) return mine;
            int j = (k * BotKnowledge.Bins + BotKnowledge.BinOf(dist)) * 4;
            float hits = kd.hitSum[j];
            if (hits < 20f) return mine;
            var known = new Vector3(kd.hitSum[j + 1], kd.hitSum[j + 2], kd.hitSum[j + 3]) / hits;
            return Vector3.Lerp(mine, known, Mathf.Clamp01(hits / 200f));
        }

        /// <summary>Every hit of any ship: what that kind of shot did, scaled back to full muzzle force (a slow average).</summary>
        static void Learn(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (h.ammo == null) return;
            int k = (int)h.ammo.kind;
            if (k < 0 || k >= perHit.Length) return;
            float force = Mathf.Lerp(0.3f, 1f, Mathf.Clamp01(h.velocity.sqrMagnitude / (150f * 150f)));
            perHit[k] = Vector3.Lerp(perHit[k], new Vector3(crew, hp, guns) / force, 0.01f);
        }
        void OnDisable()
        {
            ShipCannons.VolleyFired -= OnVolleyFired;
            ShipDamage.HitDone -= OnHitForCalibration;
            CannonballSystem.VolleyLanded -= OnVolleyLandedForCalibration;
            All.Remove(this);
            LogSummary("disabled");
        }

        void Start()
        {
            SeedFromKnowledge();
            RollCharacter();
            if (log) Debug.Log($"[AI] {name}: under AI command ({(passive ? "passive" : difficulty.name)}, team {team.team})");
            battleStart = Time.time;
        }

        /// <summary>Forget everything (a new battle).</summary>
        public void ResetBrain()
        {
            SeedFromKnowledge();
            mode = Mode.Idle;
            target = null;
            team.Struck = false;
            nextThink = nextNav = 0f;
            hasHeading = false;
            goodSince[0] = goodSince[1] = -1f;
            noiseRolled[0] = noiseRolled[1] = false;
            rangeTime = float.NegativeInfinity;
            mastTops.Clear();
            LogSummary("new battle");
            fireTurnSide = -1;
            committed = false;
            fireTurnBlocked[0] = fireTurnBlocked[1] = 0f;
            tableTarget = null;
            volleys = 0; volleysBySide[0] = volleysBySide[1] = 0;
            sumDist = sumChance = sumInterval = 0f; lastVolleyAt = -1f; battleStart = Time.time; summaryLogged = false;
            statusLoggedAt = 0f;
            RollCharacter();
            ammo = pendingAmmo = AmmoKind.Round;
            helm.SelectAmmo(AmmoKind.Round);
            loggedSail = -1f;
        }

        void Update()
        {
            lastUpdateTime = Time.time;
            WatchEnemy(Time.deltaTime);
            var wind = WindSystem.Instance;
            if (passive || wind == null)
            {
                helm.HelmOrder = 0f;
                helm.SailOrder = idleSail;
                return;
            }
            // Going down (hull shot to pieces or the sea over her): no more sailing, gunnery or crew jobs
            if (damage != null && damage.Foundering)
            {
                if (mode != Mode.Struck)
                {
                    SetMode(Mode.Struck, "foundering", "тоне");
                    LogSummary("foundering");
                    team.Struck = true;
                    if (crewOrders != null) crewOrders.ResetDuty();
                }
                helm.HelmOrder = 0f;
                helm.SailOrder = 0f;
                return;
            }
            if (mode == Mode.Struck)
            {
                if (!Repaired)
                {
                    helm.HelmOrder = 0f;
                    helm.SailOrder = 0f;
                    return;
                }
                team.Struck = false;
                SetMode(Mode.Idle, "repaired", "відремонтувався");
            }
            if (Time.time >= nextThink)
            {
                nextThink = Time.time + difficulty.reassessInterval * Random.Range(0.85f, 1.15f);
                Think();
                if (mode == Mode.Struck) return;
            }
            if (Time.time >= nextNav)
            {
                nextNav = Time.time + 0.25f;
                Navigate(wind);
            }
            Steer();
            helm.SailOrder = sailOrder;
            Gunnery();
            LogStates();
            if (showDebug) DrawDebug();
        }

        bool Repaired => damage == null || (damage.Crew >= damage.crewMax && damage.Flooding < 0.02f && damage.SailPower > 0.99f);

        // ------------------------------------------------------------------ tactics

        void Think()
        {
            UpdateRanges();
            PickTarget();
            if (target == null)
            {
                SetMode(Mode.Idle, "no enemy", "ворога немає");
                return;
            }

            float crew = damage != null ? damage.Crew / (float)Mathf.Max(1, damage.crewMax) : 1f;
            float flood = damage != null ? damage.Flooding : 0f;
            float power = damage != null ? damage.SailPower : 1f;
            if ((damage != null && damage.Unmanned) || flood > 0.85f || (power < 0.05f && flood > 0.5f))
            {
                Strike(crew, flood, power);
                return;
            }

            Vector3 to = Flat(target.transform.position - transform.position);
            float dist = to.magnitude;
            float engage = worthRange[(int)AmmoKind.Round];
            bool inFight = dist <= engage * 1.15f;

            // Where we are seen from her: 0 = right ahead of her, 180 = right astern
            float rel = Vector3.Angle(target.Helm != null ? target.Helm.Bow : target.transform.forward, to.sqrMagnitude > 1f ? -to.normalized : Vector3.forward);
            float rakeGeometry = Mathf.Max(Mathf.InverseLerp(110f, 165f, rel), 0.6f * Mathf.InverseLerp(70f, 15f, rel));
            float speedEdge = Mathf.Clamp01((helm.TargetSpeed - (target.Helm != null ? target.Helm.TargetSpeed : 0f)) / 3f + 0.5f);

            bool hurt = flood > 0.45f || crew < 0.3f || power < 0.35f;
            bool stillHurt = mode == Mode.Retreat && (flood > 0.2f || crew < 0.3f || power < 0.35f);

            float uApproach = inFight ? 0.15f : 1f;
            float uBroadside = inFight ? 0.75f : 0f;
            float uRake = inFight ? difficulty.seeksRaking * (0.5f + 0.4f * rakeGeometry + 0.3f * (speedEdge - 0.5f)) : 0f;
            // An enemy who can hardly turn: take station in her dead arc (off her bow or stern), where she can't answer
            enemyHelpless = exploitsCripple && inFight ? EnemyHelplessness() : 0f;
            if (enemyHelpless > 0.5f)
            {
                uRake = Mathf.Max(uRake, (1.5f * enemyHelpless + 0.3f) * (0.4f + 0.6f * difficulty.seeksRaking));
                if (!loggedCripple && uRake > 0.9f)
                {
                    loggedCripple = true;
                    float spd = target.Helm != null ? target.Helm.Speed : 0f;
                    int fallen = target.Damage != null ? target.Damage.FallenMasts : 0;
                    BattleRecorder.Move(team, "AI: rake the cripple");
                    if (log) Debug.Log($"[AI] {name}: decision — the enemy can hardly turn (speed {spd:F1} m/s, swung at most {enemyYawPeak:F1}°/s lately, " +
                                       $"{fallen} masts down; helpless {enemyHelpless:F2}): takes station off the bow or stern, out of the enemy's arc");
                    Think($"рішення — ворог майже не повертає (хід {spd:F1} м/с, повертав не більше {enemyYawPeak:F1}°/с, " +
                          $"щогл впало {fallen}): заходить з носа чи корми, де гармати ворога не дістають");
                }
            }
            else if (enemyHelpless < 0.3f) loggedCripple = false;
            RollWind();
            float uRam = RamDecision(dist, inFight, hurt);
            float uEvade = 0f;   // see ReloadWindows: turning away from her loaded side is a chance, not a rule
            float uRetreat = difficulty.retreats && (hurt || stillHurt) ? 1.2f : 0f;
            // Only the men are short (hull and rig sound): running does not bring them back — this captain may fight on
            bool onlyMen = crew < 0.3f && flood <= 0.45f && power >= 0.35f;
            if (uRetreat > 0f && onlyMen && fightsOn)
            {
                if (log && mode != Mode.Retreat && !loggedFightOn)
                {
                    Debug.Log($"[AI] {name}: decision — few men ({crew * 100f:F0}%), but fights on (his character)");
                    Think($"рішення — людей мало ({crew * 100f:F0}%), але б'ється далі (такий характер)");
                    BattleRecorder.Move(team, "AI: fight on");
                }
                loggedFightOn = true;
                uRetreat = 0f;
            }
            ReloadWindows(dist, inFight);
            if (shyUntil > Time.time) uEvade = Mathf.Max(uEvade, 1f);

            Mode best = Mode.Approach;
            float bestU = float.NegativeInfinity;
            void Consider(Mode m, float u)
            {
                if (m == mode) u += 0.15f;   // don't flip-flop
                if (u > bestU) { bestU = u; best = m; }
            }
            Consider(Mode.Approach, uApproach);
            Consider(Mode.Broadside, uBroadside);
            Consider(Mode.Rake, uRake);
            Consider(Mode.Evade, uEvade);
            Consider(Mode.Retreat, uRetreat);
            Consider(Mode.Ram, uRam);
            SetMode(best, $"{target.name} {dist:F0} m; weighed approach {uApproach:F2}, broadside {uBroadside:F2}, " +
                          $"rake {uRake:F2}, evade {uEvade:F2}, retreat {uRetreat:F2}, ram {uRam:F2}; crew {crew * 100f:F0}%, flooding {flood * 100f:F0}%, " +
                          $"rig {power * 100f:F0}%, enemy sees us {rel:F0}° off its bow, our speed edge {speedEdge:F2}",
                    $"{target.name} {dist:F0} м; зважив: зближення {uApproach:F2}, бортом {uBroadside:F2}, поздовжній {uRake:F2}, " +
                    $"ухилитись {uEvade:F2}, відступ {uRetreat:F2}, таран {uRam:F2}; людей {crew * 100f:F0}%, води {flood * 100f:F0}%, рангоут {power * 100f:F0}%");
            ChooseAmmo(dist, to);
            ChooseDuty(flood, inFight);
        }

        /// <summary>
        /// All-hands jobs, the same ones the player orders (timed, cannot be called off, one at a time). A fire: once it
        /// has taken hold the captain weighs it: in the thick of a fight he keeps the men at the guns a while longer
        /// (5-9 s), out of it he sends them at once (1-3 s); a fire eating the hull fast, or the hull nearly gone, at once.
        /// Repairs when the hold fills (sooner while running away), or when a mast is badly hurt and she runs.
        /// </summary>
        void ChooseDuty(float flood, bool inFight)
        {
            if (crewOrders == null || crewOrders.Busy) { fireNoticed = -1f; return; }
            var fire = crewOrders.GetComponent<ShipFire>();
            if (fire != null && fire.Count > 0 && crewOrders.FireReadyIn <= 0f)
            {
                if (fireNoticed < 0f)
                {
                    fireNoticed = Time.time;
                    bool urgent = fire.TotalSize > 2.2f || (damage != null && damage.HullHealth < 0.25f);
                    fireDelay = urgent ? 0f : inFight ? Random.Range(5f, 9f) : Random.Range(1f, 3f);
                    if (log) Debug.Log($"[AI] {name}: decision — fire aboard ({fire.Count} fires, size {fire.TotalSize:F1}, hull {damage?.HullHealth * 100f:F0}%): " +
                                       $"{(urgent ? "urgent, all hands at once" : inFight ? $"in the fight, guns first, all hands in {fireDelay:F1} s" : $"all hands in {fireDelay:F1} s")}");
                    Think($"рішення — пожежа на борту ({fire.Count} вогнищ, корпус {damage?.HullHealth * 100f:F0}%): " +
                          $"{(urgent ? "терміново, всі гасити" : inFight ? $"бій, спершу гармати, всі гасити через {fireDelay:F0} с" : $"всі гасити через {fireDelay:F0} с")}");
                }
                if (Time.time - fireNoticed >= fireDelay && crewOrders.StartJob(CrewDuty.Fire))
                {
                    if (log) Debug.Log($"[AI] {name}: decision — ALL HANDS TO THE FIRE (waited {Time.time - fireNoticed:F1} s)");
                    Think("рішення — ВСІ ГАСИТИ ПОЖЕЖУ");
                    fireNoticed = -1f;
                    return;
                }
            }
            else fireNoticed = -1f;
            bool leaking = damage != null && damage.UnderwaterHoles > 0;
            bool masts = damage != null && (damage.MastRepairNeeded(crewOrders.mastRepairTo) > 0.3f || damage.FallenMasts > 0);
            // More holes than the carpenters can handle: the water only gains, so all hands once it starts to tell
            bool overwhelmed = damage != null && damage.NeedsAllHands && flood > 0.08f;
            bool repair = (leaking && (overwhelmed || flood > 0.5f || (flood > 0.2f && mode == Mode.Retreat))) || (masts && mode == Mode.Retreat);
            string why = "", whyUa = "";
            if (repair)
            {
                whyUa = "ремонт: " + (leaking ? $"{damage.UnderwaterHoles} пробоїн під водою, " : "") + $"води {flood * 100f:F0}%" +
                        (overwhelmed ? ", теслярі не встигають" : "") + (masts ? $", щогли впали {damage.FallenMasts} / пошкоджені" : "") +
                        (mode == Mode.Retreat ? ", відступ" : "");
                why = "repairs: ";
                if (leaking) why += $"{damage.UnderwaterHoles} holes under water, ";
                why += $"flooding {flood * 100f:F0}%";
                if (overwhelmed) why += ", the carpenters can't keep up";
                if (masts) why += $", masts down {damage.FallenMasts}/hurt";
                why += $", {mode}";
            }
            else if (leaking || masts)
            {
                whyUa = "ремонт поки ні: " + (leaking ? $"{damage.UnderwaterHoles} пробоїн, води {flood * 100f:F0}% (всі на ремонт з 50%, у відступі з 20%" +
                        (damage.NeedsAllHands ? ", або з 8%, коли теслярі не встигають" : "") + ")" : "") +
                        (masts ? (leaking ? "; " : "") + "щогли лагодить лише у відступі" : "");
                why = "no repairs yet: ";
                if (leaking)
                {
                    why += $"{damage.UnderwaterHoles} holes, flooding {flood * 100f:F0}% (all hands at 50%, or 20% running away";
                    if (damage.NeedsAllHands) why += ", or 8% when the carpenters can't keep up";
                    why += ")";
                }
                if (masts) why += (leaking ? "; " : "") + "masts to mend (only when running away)";
            }
            // Logged when the situation changes (not every time a number in it moves)
            string key = repair ? "repair" : $"{(leaking ? "holes" : "")}{(masts ? "masts" : "")}{(overwhelmed ? "+" : "")}";
            if (log && why.Length > 0 && key != loggedDutyWhy)
            {
                Debug.Log($"[AI] {name}: decision — {why}");
                Think($"рішення — {whyUa}");
            }
            loggedDutyWhy = why.Length > 0 ? key : "";
            // In her reach and nothing urgent: a patient captain puts it off (the guns would load three times slower)
            if (repair && flood < 0.5f && !(overwhelmed && flood > 0.3f) && target != null && InHerReach())
            {
                if (Time.time > deferRollAt)
                {
                    deferRollAt = Time.time + 12f;
                    float pWait = Learned("AI: put off repairs", "AI: repair under fire", patienceChance);
                    bool wait = Random.value < pWait;
                    deferUntil = wait ? Time.time + 12f : -1f;
                    BattleRecorder.Move(team, wait ? "AI: put off repairs" : "AI: repair under fire");
                    if (log) Debug.Log($"[AI] {name}: decision — {(wait ? "puts off the repairs for now" : "repairs anyway")}: in the enemy's reach, " +
                                       $"flooding {flood * 100f:F0}% (chance to wait {pWait:P0})");
                    Think($"рішення — {(wait ? "поки відкладає ремонт" : "ремонтується все одно")}: під гарматами ворога, води {flood * 100f:F0}% (шанс чекати {Pct(pWait)})");
                }
                if (Time.time < deferUntil) return;
            }
            if (repair && crewOrders.StartJob(CrewDuty.Leaks) && log)
            {
                Debug.Log($"[AI] {name}: decision — ALL HANDS TO REPAIRS (~{crewOrders.EstimateTime(CrewDuty.Leaks):F0} s)");
                Think($"рішення — ВСІ НА РЕМОНТ (~{crewOrders.EstimateTime(CrewDuty.Leaks):F0} с)");
            }
        }

        float fireNoticed = -1f, fireDelay;
        bool loggedFightOn;

        /// <summary>
        /// Her reload against ours (seen, not guessed: her side toward us has fired and is reloading). Her side empty for
        /// more than 5 s and ours loaded (or nearly): he may close in to grapeshot range while it lasts (boldChance). Her
        /// side loaded and ours empty for more than 3 s: he may turn bow or stern to her (shyChance, scaled by the
        /// difficulty). Each window is rolled once.
        /// </summary>
        void ReloadWindows(float dist, bool inFight)
        {
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            if (theirs == null || cannons == null || !inFight) return;
            var facing = SideFacing(theirs, transform.position);
            float herWait = theirs.FirableCount(facing) > 0 ? theirs.ReloadRemaining(facing) : float.PositiveInfinity;
            float ourWait = Mathf.Min(Wait(Broadside.Port), Wait(Broadside.Starboard));
            if (herWait > 5f && ourWait < 2f && dist > IdealRange(AmmoKind.Grape) && Time.time > windowRolledAt)
            {
                windowRolledAt = Time.time + Mathf.Min(herWait, 15f);
                float pBold = Learned("AI: close in", "AI: keep the range", boldChance);
                bool go = Random.value < pBold;
                if (go) closeUntil = Time.time + Mathf.Min(herWait, 15f);
                BattleRecorder.Move(team, go ? "AI: close in" : "AI: keep the range");
                if (log) Debug.Log($"[AI] {name}: decision — enemy {facing} side is empty for {Mathf.Min(herWait, 99f):F0} s, ours loaded: " +
                                   $"{(go ? "closes in for grape" : "keeps the range")} (chance {pBold:P0})");
                Think($"рішення — борт ворога до нас порожній уже {Mathf.Min(herWait, 99f):F0} с, наш заряджений: " +
                      $"{(go ? "зближується на картеч" : "тримає дистанцію")} (шанс {Pct(pBold)})");
            }
            float shy = Learned("AI: turn away", "AI: hold on", shyChance) * difficulty.evades;
            if (herWait <= 0.5f && ourWait > 3f && dist < range[(int)AmmoKind.Round] && Time.time > shyRolledAt && shy > 0f)
            {
                shyRolledAt = Time.time + ourWait;
                bool go = Random.value < shy;
                if (go) shyUntil = Time.time + Mathf.Min(ourWait, 12f);
                BattleRecorder.Move(team, go ? "AI: turn away" : "AI: hold on");
                if (log) Debug.Log($"[AI] {name}: decision — enemy {facing} side is loaded, ours empty for {ourWait:F0} s: " +
                                   $"{(go ? "turns bow or stern to the enemy" : "holds on")} (chance {shy:P0})");
                Think($"рішення — борт ворога до нас заряджений, наш порожній ще {ourWait:F0} с: " +
                      $"{(go ? "повертається до ворога носом чи кормою" : "тримається")} (шанс {Pct(shy)})");
            }
            if (herWait < 1f) closeUntil = Mathf.Min(closeUntil, Time.time);   // she is loaded again: back to the range
            if (ourWait < 0.5f) shyUntil = Mathf.Min(shyUntil, Time.time);       // we are loaded again
        }

        // ------------------------------------------------------------------ ramming (MECHANICS.md M16.4)

        float ramUntil = -1f, ramRolledAt = -1f;
        Vector3 ramAim;

        // ------------------------------------------------------------------ the wind in a turn (MECHANICS.md M6.7)

        bool readsWind;
        float windRolledAt = -1f;
        int turnSign;               // the way round the helm takes: +1 / -1, 0 = the shorter way

        /// <summary>Every windRollEvery seconds: does he reckon with the wind in his turns this while (a chance, scaled by the difficulty).</summary>
        void RollWind()
        {
            if (Time.time < windRolledAt) return;
            windRolledAt = Time.time + windRollEvery;
            float p = Learned("AI: reads the wind", "AI: ignores the wind", readsWindChance) * (0.5f + 0.5f * difficulty.evades);
            bool was = readsWind;
            readsWind = Random.value < p;
            BattleRecorder.Move(team, readsWind ? "AI: reads the wind" : "AI: ignores the wind");
            if (readsWind == was) return;
            if (log) Debug.Log($"[AI] {name}: decision — {(readsWind ? "reckons with the wind in his turns" : "turns the shorter way, wind or no wind")} (chance {p:P0})");
            Think(readsWind ? $"рішення — зважає на вітер у поворотах (шанс {Pct(p)})" : $"рішення — повертає коротшим шляхом, не зважаючи на вітер (шанс зважати {Pct(p)})");
        }

        /// <summary>
        /// Seconds to swing from <paramref name="from"/> to <paramref name="to"/> going round one way (sign +1 / -1), on what
        /// she will do on the way: on each 5° her speed goes toward what the wind gives there (gaining at her acceleration,
        /// losing it to the water's drag), and she swings as fast as that speed lets her. Head to wind she loses her way
        /// and swings at a crawl. <paramref name="eye"/>: the way goes within 30° of the wind.
        /// </summary>
        float TurnPath(WindSystem wind, float from, float to, int sign, out bool eye)
        {
            eye = false;
            float total = sign > 0 ? Mathf.Repeat(to - from, 360f) : Mathf.Repeat(from - to, 360f);
            if (total < 1f) return 0f;
            float v = Mathf.Max(helm.Speed, 0f), sail = helm.SailSet;
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float drag = rb != null ? rb.linearDamping : 0.4f;
            float t = 0f, h = from;
            for (float done = 0f; done < total; done += 5f)
            {
                float d = Mathf.Min(5f, total - done);
                float dt = d / Mathf.Max(helm.TurnRateAt(v, sail) * 0.85f, 0.2f);
                float twa = wind.TrueWindAngle(Dir(h + sign * d * 0.5f));
                if (twa < 30f) eye = true;
                float target = helm.polar.TargetSpeed(twa, wind.Speed) * sail * power;
                v = target > v ? Mathf.Min(target, v + helm.maxAcceleration * 0.7f * dt) : Mathf.Max(target, v * Mathf.Exp(-drag * dt));
                t += dt;
                h += sign * d;
            }
            return t + helm.rudderTime * 0.7f + 0.8f;
        }

        /// <summary>
        /// How long the turn onto <paramref name="to"/> takes and which way round he goes: reckoning with the wind, the
        /// quicker way (TurnPath both ways); not, the shorter way at today's rate (TurnTime).
        /// </summary>
        float TurnChoice(WindSystem wind, float to, out int sign)
        {
            float cur = Heading(helm.Bow);
            float delta = Mathf.DeltaAngle(cur, to);
            int shorter = delta >= 0f ? 1 : -1;
            sign = 0;
            if (!readsWind || wind == null || Mathf.Abs(delta) < 10f) return TurnTime(Mathf.Abs(delta));
            float a = TurnPath(wind, cur, to, shorter, out _), b = TurnPath(wind, cur, to, -shorter, out _);
            sign = b < a * 0.9f ? -shorter : shorter;   // the long way only when clearly quicker
            return Mathf.Min(a, b);
        }

        /// <summary>
        /// Weight of the Ram mode now. A chance of going for it is rolled each time a ram is worth it (RamWorth over 0.5,
        /// rolls at most once per ramCooldown); once going, he holds to it while it is still worth something, until his
        /// stem strikes or the time runs out. Never on Easy (seeksRaking 0), never hurt.
        /// </summary>
        float RamDecision(float dist, bool inFight, bool hurt)
        {
            var col = ShipCollisions.Instance;
            if (col == null || difficulty.seeksRaking <= 0f || target == null) return 0f;
            // The blow is struck: back to the guns (her side is right there)
            if (ramUntil > 0f && Time.time - col.LastBlow(team, target) < 3f)
            {
                ramUntil = -1f;
                ramRolledAt = Time.time + ramCooldown;
                if (log) Debug.Log($"[AI] {name}: decision — the ram is home, back to the guns");
                Think("рішення — таран вдався, назад до гармат");
                return 0f;
            }
            if (hurt || !inFight || dist > ramRange) { ramUntil = Mathf.Min(ramUntil, -1f); return 0f; }
            float worth = RamWorth(out Vector3 aim, out float closing, out float t);
            if (ramUntil > Time.time)
            {
                if (worth > 0.2f) { ramAim = aim; return 1.3f + 0.3f * worth; }
                ramUntil = -1f;
                ramRolledAt = Time.time + ramCooldown * 0.5f;
                if (log) Debug.Log($"[AI] {name}: decision — gives up the ram (no longer worth it: {worth:F2})");
                Think("рішення — кидає таран: більше не варто");
                return 0f;
            }
            if (worth <= 0.5f || Time.time < ramRolledAt) return 0f;
            float p = Learned("AI: ram", "AI: no ram", ramChance) * (0.4f + 0.6f * difficulty.seeksRaking);
            bool go = Random.value < p;
            ramRolledAt = Time.time + ramCooldown;
            col.Reckon(team, target, closing, out float hpHer, out float hpUs, out float holes);
            BattleRecorder.Move(team, go ? "AI: ram" : "AI: no ram");
            if (log) Debug.Log($"[AI] {name}: decision — a ram is worth it ({worth:F2}: in {t:F0} s at {closing:F1} m/s into the enemy's side, " +
                               $"reckoned −{hpHer:F0} HP and {holes:F2} m² of holes to it, −{hpUs:F0} HP to us): {(go ? "RAMS" : "keeps to the guns")} (chance {p:P0})");
            Think($"рішення — таран вигідний ({worth:F2}: за {t:F0} с, {closing:F1} м/с у борт ворога, йому −{hpHer:F0} HP і пробоїни {holes:F2} м², " +
                  $"нам −{hpUs:F0} HP): {(go ? "ТАРАНИТЬ" : "лишається при гарматах")} (шанс {Pct(p)})");
            if (!go) return 0f;
            ramUntil = Time.time + t + 10f;
            ramAim = aim;
            return 1.3f + 0.3f * worth;
        }

        /// <summary>
        /// 0..1: how much a ram is worth now, judged on what is seen — where her middle will be when we reach it at the
        /// speed we can make on that heading, how square our stem meets her side there and how fast we close into it;
        /// the blow as ShipCollisions reckons it (HP to her less HP to us, her holes), against what a good broadside does
        /// (~300 HP). Her loaded side looking at us on the way in (she rakes our bow) makes it worth less; an enemy who
        /// can't turn out of the way, more.
        /// </summary>
        float RamWorth(out Vector3 aim, out float closing, out float t)
        {
            aim = default; closing = 0f; t = 0f;
            var col = ShipCollisions.Instance;
            var wind = WindSystem.Instance;
            if (col == null || wind == null || target == null || target.Body == null || rb == null) return 0f;
            Vector3 pos = transform.position, tp = target.transform.position, tv = Flat(target.Velocity);
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float v = Mathf.Max(helm.Speed, minRamSpeed);
            Vector3 dir = Vector3.zero;
            t = Flat(tp - pos).magnitude / v;
            for (int i = 0; i < 4; i++)
            {
                aim = tp + tv * t;
                dir = Flat(aim - pos);
                float d = dir.magnitude;
                if (d < 1f) return 0f;
                dir /= d;
                // The speed we can make on that heading (not more than we will have, picking up way)
                float vh = helm.polar.TargetSpeed(wind.TrueWindAngle(dir), wind.Speed) * power;
                v = Mathf.Max(0.5f * (Mathf.Max(helm.Speed, 0f) + vh), 0.1f);
                t = d / v;
            }
            if (t > ramTime || v < minRamSpeed) return 0f;
            Vector3 herBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            Vector3 sideN = Vector3.Cross(Vector3.up, herBow);
            if (Vector3.Dot(sideN, pos - aim) < 0f) sideN = -sideN;   // her side toward us
            float square = Mathf.Abs(Vector3.Cross(dir, herBow).y);      // 1 = stem square into her side
            if (square < 0.5f) return 0f;                               // along her: a glancing blow, or into her stem
            closing = Vector3.Dot(dir * v - tv, -sideN);
            if (closing < 1.5f) return 0f;
            col.Reckon(team, target, closing, out float hpHer, out float hpUs, out float holes);
            float worth = (hpHer - hpUs) / 300f + holes / 0.08f * 0.2f;
            // Her guns toward us loaded by the time we are in: she rakes us bow on all the way in
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            if (theirs != null)
            {
                var facing = SideFacing(theirs, pos);
                if (theirs.FirableCount(facing) > 0 && theirs.ReloadRemaining(facing) < t * 0.7f) worth *= 0.6f;
            }
            worth += 0.25f * enemyHelpless;
            return Mathf.Clamp01(worth) * Mathf.InverseLerp(0.5f, 0.85f, square);
        }

        void SetMode(Mode m, string why, string ua = null)
        {
            if (m == mode) return;
            if (log) Debug.Log($"[AI] {name}: {mode} → {m} ({why})");
            Think($"{Ua(mode)} → {Ua(m)}" + (ua != null ? $" ({ua})" : ""));
            mode = m;
        }

        void Strike(float crew, float flood, float power)
        {
            mode = Mode.Struck;
            team.Struck = true;
            helm.HelmOrder = 0f;
            helm.SailOrder = 0f;
            Debug.Log($"[AI] {name}: STRIKES HER COLOURS (crew {crew * 100f:F0}%, flooding {flood * 100f:F0}%, rig {power * 100f:F0}%)");
            Think($"СПУСКАЄ ПРАПОР (людей {crew * 100f:F0}%, води {flood * 100f:F0}%, рангоут {power * 100f:F0}%)");
            LogSummary("struck");
        }

        /// <summary>The nearest fighting enemy; allies spread out over several (each hunter makes a target look farther).</summary>
        void PickTarget()
        {
            ShipTeam best = null;
            float bestScore = float.MaxValue;
            foreach (var t in ShipTeam.All)
            {
                if (t == null || t == team || t.team == team.team || !t.Fighting) continue;
                float d = Flat(t.transform.position - transform.position).magnitude;
                int hunters = 0;
                foreach (var ai in All)
                    if (ai != this && ai.team != null && ai.team.team == team.team && ai.target == t && ai.mode != Mode.Struck) hunters++;
                float score = d + 220f * hunters - (t == target ? 120f : 0f);
                if (score < bestScore) { bestScore = score; best = t; }
            }
            if (best != target && log && best != null)
            {
                Debug.Log($"[AI] {name}: target → {best.name}");
                Think($"ціль → {best.name}");
            }
            target = best;
        }

        /// <summary>1 when her side facing us is loaded, ours is not (for a while), and we are in her reach.</summary>
        float EvadeNeed(float dist)
        {
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            if (theirs == null || cannons == null) return 0f;
            var facingUs = SideFacing(theirs, transform.position);
            if (!theirs.IsReady(facingUs)) return 0f;
            float theirReach = theirs.ammoTypes.Length > 0 ? range[theirs.LoadedAmmoIndex(facingUs)] : range[0];
            if (dist > theirReach) return 0f;
            float ourWait = Mathf.Min(Wait(Broadside.Port), Wait(Broadside.Starboard));
            return ourWait > 3f ? 1f : 0f;
        }

        bool InHerReach()
        {
            float dist = Flat(target.transform.position - transform.position).magnitude;
            return dist < range[(int)AmmoKind.Round] * 0.95f && target.Fighting;
        }

        float Wait(Broadside side) => cannons.FirableCount(side) > 0 ? cannons.ReloadRemaining(side) : float.PositiveInfinity;

        /// <summary>
        /// The shot for the situation: close in — grape at her deck; middle range while her rig is strong — chain to
        /// stop her; otherwise, or when she is sinking or crippled — round shot. Each band has room both ways, and a new
        /// choice must hold a few seconds (at once if both sides are reloading anyway: the new shot goes straight in):
        /// a new kind only goes into loaded guns after their next broadside, so changing its mind would mean it never fires it.
        /// </summary>
        void ChooseAmmo(float dist, Vector3 to)
        {
            AmmoKind want = AmmoKind.Round;
            if (difficulty.switchesAmmo && target.Damage != null)
            {
                // A new draw every 8 s (or at once if the shot drawn can no longer reach her)
                bool reaches = dist <= worthRange[(int)rolledAmmo];
                if (Time.time >= ammoRollAt || !reaches)
                {
                    ammoRollAt = Time.time + 8f;
                    rolledAmmo = DrawAmmo(dist, to);
                }
                want = rolledAmmo;
            }
            if (want == ammo)
            {
                if (pendingAmmo != want && log)
                {
                    Debug.Log($"[AI] {name}: decision — changed its mind, stays with {ammo} (wanted {pendingAmmo}, {dist:F0} m)");
                    Think($"рішення — передумав, лишає {Ua(ammo)} (хотів {Ua(pendingAmmo)}, {dist:F0} м)");
                }
                pendingAmmo = want;
                return;
            }
            if (want != pendingAmmo)
            {
                if (log) Debug.Log($"[AI] {name}: decision — would load {want} instead of {ammo} ({dist:F0} m, enemy rig " +
                                   $"{target.Damage?.SailPower * 100f:F0}%, crew {target.Damage?.Crew}, flooding {target.Damage?.Flooding * 100f:F0}%); holds 3 s first");
                Think($"рішення — зарядив би {Ua(want)} замість {Ua(ammo)} ({dist:F0} м; у ворога рангоут {target.Damage?.SailPower * 100f:F0}%, " +
                      $"людей {target.Damage?.Crew}, води {target.Damage?.Flooding * 100f:F0}%); 3 с думає");
                pendingAmmo = want;
                pendingSince = Time.time;
            }
            bool bothReloading = cannons != null && !cannons.IsReady(Broadside.Port) && !cannons.IsReady(Broadside.Starboard);
            if (!bothReloading && Time.time - pendingSince < 3f) return;
            if (log) Debug.Log($"[AI] {name}: load {want} ({dist:F0} m)");
            Think($"заряджає {Ua(want)} ({dist:F0} м)");
            ammo = want;
            helm.SelectAmmo(want);
        }

        /// <summary>
        /// What a broadside of each shot is worth now, as a share of what still stands between her and defeat: men killed
        /// over the men she can lose before she can no longer be worked, hull HP over her HP, guns over her guns toward
        /// us (half weight: they hurt us), chain — her rig, worth more the faster she is than we are. Expected hits from the
        /// hit chance at this distance and her angle; per hit from what that shot has done in this battle (both sides),
        /// less with the force lost on the way. Then a draw: the better, the likelier (softmax, ammoTemperature).
        /// </summary>
        AmmoKind DrawAmmo(float dist, Vector3 to)
        {
            var d = target.Damage;
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            float sinA = to.sqrMagnitude > 1f ? Mathf.Abs(Vector3.Cross(tBow, to.normalized).y) : 1f;
            int ourGuns = Mathf.Max(cannons.FirableCount(Broadside.Port), cannons.FirableCount(Broadside.Starboard));
            float menLeft = Mathf.Max(d.Crew - d.MinCrew, 1f), hpLeft = Mathf.Max(d.HullHP, 1f);
            float herGuns = theirs != null ? Mathf.Max(theirs.FirableCount(SideFacing(theirs, transform.position)), 1f) : 30f;
            float speedEdge = (target.Helm != null ? target.Helm.TargetSpeed : 0f) - helm.TargetSpeed;   // + = she is faster
            var v = new float[3];
            float best = 0f;
            for (int k = 0; k < 3 && k < cannons.ammoTypes.Length; k++)
            {
                var a = cannons.Ammo(k);
                if (a == null || dist > worthRange[k] || !Lookup(k, dist, out _, out float speed, out _)) continue;
                float hits = ourGuns * Mathf.Max(a.pellets, 1) * HitChance(k, a, dist, sinA);
                float force = Mathf.Lerp(0.3f, 1f, Mathf.Clamp01(speed * speed / (150f * 150f))) * a.KillFalloff(speed);
                Vector3 e = PerHitAt(k, dist, force) * hits;
                v[k] = e.x / menLeft + e.y / hpLeft + 0.5f * e.z / herGuns;
                // Per minute, not per broadside: a shot that loads faster fires more often (grape 7 s, round 10, chain 15)
                v[k] *= 60f / Mathf.Max(cannons.reloadTime * Mathf.Max(a.reloadMultiplier, 0.1f), 1f);
                if ((AmmoKind)k == AmmoKind.Chain)
                    v[k] += hits * 0.004f * d.SailPower * (speedEdge > 0.5f ? 1.5f : 0.6f);
                best = Mathf.Max(best, v[k]);
            }
            if (best <= 0f) return AmmoKind.Round;
            float sum = 0f;
            var p = new float[3];
            for (int k = 0; k < 3; k++) { p[k] = v[k] > 0f ? Mathf.Exp((v[k] - best) / (ammoTemperature * best)) : 0f; sum += p[k]; }
            float r = Random.value * sum, acc = 0f;
            int pick = 0;
            for (int k = 0; k < 3; k++) { acc += p[k]; if (p[k] > 0f && r <= acc) { pick = k; break; } }
            if (log)
                Debug.Log($"[AI] {name}: shot worth at {dist:F0} m (share of the enemy's defeat per minute): Round {v[0] * 100f:F1}% (p {p[0] / sum:P0}), " +
                          $"Chain {v[1] * 100f:F1}% (p {p[1] / sum:P0}), Grape {v[2] * 100f:F1}% (p {p[2] / sum:P0}) → draws {(AmmoKind)pick}");
            Think($"цінність снарядів на {dist:F0} м (частка поразки ворога за хвилину): ядра {v[0] * 100f:F1}% (шанс {Pct(p[0] / sum)}), " +
                  $"книпелі {v[1] * 100f:F1}% ({Pct(p[1] / sum)}), картеч {v[2] * 100f:F1}% ({Pct(p[2] / sum)}) → обрав {Ua((AmmoKind)pick)}");
            return (AmmoKind)pick;
        }

        /// <summary>
        /// The distance to fight at with a kind of shot: where her broadside is still hit well (from the table), m; for a
        /// captain who copies the players, blended toward the distance their broadsides of this shot did best from
        /// (lying broadside on, 60-120° off her bow), by how much there is to go on (at most 60%).
        /// </summary>
        float IdealRange(AmmoKind k)
        {
            float own = bestRange[(int)k];
            if (!copiesPlayers || !PlayersBestRange((int)k, out float theirs, out float n)) return own;
            return Mathf.Lerp(own, Mathf.Min(theirs, worthRange[(int)k]), Mathf.Min(n / 20f, 0.6f));
        }

        /// <summary>
        /// From every battle on the project: the distance (50 m steps) the players' broadsides of this shot, lying broadside
        /// on, did the most from — men over her crew plus HP over her hull, per broadside. Needs 4 broadsides in a step.
        /// </summary>
        bool PlayersBestRange(int k, out float range, out float count)
        {
            range = 0f; count = 0f;
            var kd = BotKnowledge.Current;
            if (kd == null || kd.playerSum == null || kd.playerSum.Length < 3 * BotKnowledge.Bins * BotKnowledge.Aspects * 4) return false;
            float crewMax = target != null && target.Damage != null ? target.Damage.crewMax : 850f;
            float hpMax = target != null && target.Damage != null ? target.Damage.hullHPMax : 3000f;
            float best = -1f;
            for (int i = 0; i < BotKnowledge.Bins; i++)
            {
                float c = 0f, men = 0f, hp = 0f;
                for (int a = 2; a <= 3; a++)
                {
                    int j = ((k * BotKnowledge.Bins + i) * BotKnowledge.Aspects + a) * 4;
                    c += kd.playerSum[j]; men += kd.playerSum[j + 2]; hp += kd.playerSum[j + 3];
                }
                if (c < 4f) continue;
                float value = (men / crewMax + hp / hpMax) / c;
                if (value > best) { best = value; range = (i + 0.5f) * BotKnowledge.Bin; count = c; }
            }
            return best >= 0f;
        }

        string PlayersRangeUa()
        {
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < 3; k++)
                if (PlayersBestRange(k, out float r, out float n)) sb.Append($"{Ua((AmmoKind)k)} {r:F0} м ({n:F0} залпів) ");
            return sb.Length > 0 ? sb.ToString() : "ще невідома";
        }

        string PlayersRangeText()
        {
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < 3; k++)
                if (PlayersBestRange(k, out float r, out float n)) sb.Append($"{(AmmoKind)k} {r:F0} m ({n:F0} broadsides) ");
            return sb.Length > 0 ? sb.ToString() : "not known yet";
        }

        void UpdateRanges()
        {
            if (cannons == null || Time.time - rangeTime < 2f) return;
            rangeTime = Time.time;
            Cannon any = MiddleGun(Broadside.Port) ?? MiddleGun(Broadside.Starboard);
            if (any == null) return;
            for (int k = 0; k < 3 && k < cannons.ammoTypes.Length; k++)
            {
                var a = cannons.Ammo(k);
                if (a == null) continue;
                range[k] = cannons.RangeAt(any, a, cannons.ElevationLimits(a).y, 0f, 0f);
                if (tables[k] == null) BuildTable(any, k, a);
            }
            if (target != null && target != tableTarget) RateRanges();
        }

        /// <summary>Flies the shot at every elevation (half a degree apart) and keeps where it falls, when, how fast, how steep.</summary>
        void BuildTable(Cannon gun, int k, AmmoType a)
        {
            var t = new ShotTable();
            Vector2 lim = cannons.ElevationLimits(a);
            const float Sample = 0.05f;
            for (float e = lim.x; e <= lim.y + 1e-3f; e += 0.5f)
            {
                arc.Clear();
                cannons.Predict(gun, a, e, 0f, 0f, out Vector3 hit, out float tof, arc, Sample);
                float d = Flat(hit - gun.MuzzlePosition).magnitude;
                if (t.d.Count > 0 && d <= t.d[t.d.Count - 1]) continue;
                Vector3 vel = arc.Count >= 3 ? (arc[arc.Count - 2] - arc[arc.Count - 3]) / Sample : gun.Direction * a.muzzleSpeed;
                t.d.Add(d);
                t.tof.Add(tof);
                t.v.Add(vel.magnitude);
                t.descent.Add(Mathf.Atan2(Mathf.Max(-vel.y, 0f), Mathf.Max(Flat(vel).magnitude, 0.1f)) * Mathf.Rad2Deg);
            }
            tables[k] = t.d.Count >= 2 ? t : null;
        }

        /// <summary>From the table at a distance: time of flight, speed and descent angle at the end. False beyond its reach.</summary>
        bool Lookup(int k, float dist, out float tof, out float speed, out float descent)
        {
            tof = dist / 150f; speed = 150f; descent = 1f;
            var t = tables[k];
            if (t == null) return dist <= range[k];
            if (dist > t.d[t.d.Count - 1]) return false;
            int i = 1;
            while (i < t.d.Count - 1 && t.d[i] < dist) i++;
            float u = Mathf.Clamp01((dist - t.d[i - 1]) / Mathf.Max(t.d[i] - t.d[i - 1], 1e-3f));
            tof = Mathf.Lerp(t.tof[i - 1], t.tof[i], u);
            speed = Mathf.Lerp(t.v[i - 1], t.v[i], u);
            descent = Mathf.Max(Mathf.Lerp(t.descent[i - 1], t.descent[i], u), 0.2f);
            return true;
        }

        /// <summary>
        /// Chance that one ball (one pellet for grape) of a broadside hits what this shot is aimed at, at this distance, with
        /// her bow at this angle to the line of fire (sin: 1 = broadside on, 0 = bow or stern on). Across: her length or
        /// beam against the guns' spread plus our aiming error; up and down: the band of her this shot is for (round — the
        /// side from below the waterline to the rail; chain — the rig; grape — side and deck) against the spread in
        /// elevation and our error in range turned into height by how steeply the shot comes down.
        /// </summary>
        float HitChance(int k, AmmoType a, float dist, float sinA) =>
            SpreadScale(k, dist, out float spread) ? RawHitChance(k, a, dist, sinA, spread)
                                                    : RawHitChance(k, a, dist, sinA) * Calibration(k, dist);

        // ------------------------------------------------------------------ how wide it really shoots (size-aware)
        // A broadside that lands tells how much wider than the model the balls really went: the spread scale s at which
        // the model, against THAT target (her length, beam, height, the angle she lay at), expects as many hits as it got.
        // Learnt per shot and 50 m as a mean of log s. Unlike a share of hits, it carries over between ships: the same
        // wild aim misses a low frigate often and a towering three-decker seldom (2026-12-08: against the Trinidad it
        // expected 17 hits of 49 and got 49, its share of hits learnt on smaller ships). MECHANICS.md -> M6.
        // Where nothing is known yet the old share of hits (Calibration) stands in.

        const float SpreadPrior = 1.5f;   // broadsides' worth of "s = 1" each bin starts with
        readonly float[] spreadLog = new float[3 * CalBins], spreadW = new float[3 * CalBins];

        float SpreadLog(int j) => spreadLog[j] / (spreadW[j] + SpreadPrior);

        /// <summary>The learnt spread scale at this distance (between the bins); false where no broadside of it landed yet.</summary>
        bool SpreadScale(int k, float dist, out float scale)
        {
            scale = 1f;
            float x = Mathf.Clamp(dist / CalBin - 0.5f, 0f, CalBins - 1);
            int i = Mathf.Min((int)x, CalBins - 2);
            float u = x - i;
            int ja = Mathf.Clamp(k, 0, 2) * CalBins + i, jb = ja + 1;
            bool ka = spreadW[ja] > 0f, kb = spreadW[jb] > 0f;
            if (!ka && !kb) return false;
            float lg = ka && kb ? Mathf.Lerp(SpreadLog(ja), SpreadLog(jb), u) : ka ? SpreadLog(ja) : SpreadLog(jb);
            scale = Mathf.Clamp(Mathf.Exp(lg), 0.5f, 6f);
            return true;
        }

        /// <summary>Spread scale each landed broadside of the AI showed (for the battle record), by broadside id.</summary>
        public static readonly Dictionary<int, float> SpreadByVolley = new Dictionary<int, float>();
        static readonly Dictionary<int, ShipAI> volleyOwner = new Dictionary<int, ShipAI>();

        /// <summary>
        /// The spread scale broadside <paramref name="volley"/> showed (0: not one of the AI's, or nothing to tell): worked
        /// out once, by whoever asks first when it lands (the AI itself, the battle record).
        /// </summary>
        public static float SpreadFor(int volley)
        {
            if (SpreadByVolley.TryGetValue(volley, out float s)) return s;
            if (!volleyOwner.TryGetValue(volley, out var ai) || ai == null || !ai.pendingVolleys.TryGetValue(volley, out var v)) return 0f;
            s = ai.SolveSpread(v);
            if (SpreadByVolley.Count > 500) SpreadByVolley.Clear();
            SpreadByVolley[volley] = s;
            return s;
        }

        /// <summary>The s at which the model, against the target of the broadside, expects the hits it got (0 = can't tell).</summary>
        float SolveSpread(PendingVolley v)
        {
            if (v.balls <= 0 || v.ammo == null || v.target == null || v.target != target) return 0f;
            float want = Mathf.Clamp(v.got, 0.5f, v.balls - 0.5f);
            float lo = Mathf.Log(0.3f), hi = Mathf.Log(8f);
            for (int it = 0; it < 20; it++)
            {
                float mid = 0.5f * (lo + hi);
                float expect = v.balls * RawHitChance(v.kind, v.ammo, v.dist, v.sinA, Mathf.Exp(mid));
                if (expect > want) lo = mid; else hi = mid;   // more expected than got: it shoots wider than that
            }
            return Mathf.Exp(0.5f * (lo + hi));
        }

        // ------------------------------------------------------------------ what it really hits
        // Per 50 m of distance: balls expected to hit (by the model) and balls that did, over its own broadsides (this
        // session). The model's chance is scaled by the ratio, so where it misses more than it thinks it fires less and
        // comes closer. A prior of 30 expected = 30 hits keeps a few volleys from swinging it.

        const float CalBin = 50f;
        const int CalBins = 14;
        const float CalPrior = 30f;
        readonly float[] calExpected = new float[3 * CalBins], calGot = new float[3 * CalBins];   // per shot kind, per 50 m
        string seededFor;

        /// <summary>
        /// Start from what every battle on the project taught (BotKnowledge, this difficulty): its accuracy per shot and
        /// distance. Once per session; this session's broadsides add to it.
        /// </summary>
        void SeedFromKnowledge()
        {
            string lvl = difficulty != null ? difficulty.name : "Normal";
            if (seededFor == lvl) return;   // a new level: its own accuracy, start again
            seededFor = lvl;
            System.Array.Clear(calExpected, 0, calExpected.Length);
            System.Array.Clear(calGot, 0, calGot.Length);
            System.Array.Clear(spreadLog, 0, spreadLog.Length);
            System.Array.Clear(spreadW, 0, spreadW.Length);
            var kd = BotKnowledge.Current;
            if (kd == null || kd.accExpected == null || kd.accExpected.Length < 3 * 3 * CalBins) return;
            int level = BotKnowledge.LevelIndex(difficulty != null ? difficulty.name : "Normal");
            float exp = 0f, got = 0f;
            for (int k = 0; k < 3; k++)
                for (int i = 0; i < CalBins; i++)
                {
                    int j = (level * 3 + k) * BotKnowledge.Bins + i;
                    calExpected[k * CalBins + i] += kd.accExpected[j];
                    calGot[k * CalBins + i] += kd.accGot[j];
                    if (kd.accSpreadW != null && j < kd.accSpreadW.Length && kd.accSpreadLog != null && j < kd.accSpreadLog.Length)
                    {
                        spreadLog[k * CalBins + i] += kd.accSpreadLog[j];
                        spreadW[k * CalBins + i] += kd.accSpreadW[j];
                    }
                    exp += kd.accExpected[j]; got += kd.accGot[j];
                }
            if (log) Debug.Log($"[AI] {name}: knowledge — {kd.battles} battles, {kd.volleys} broadsides; its own " +
                               $"({difficulty?.name}): expected {exp:F0} hits, got {got:F0}; player's favourite range {PlayersRangeText()}");
            Think($"знання — {kd.battles} боїв, {kd.volleys} залпів; свої ({difficulty?.name}): очікував {exp:F0} влучань, було {got:F0}; " +
                  $"улюблена дистанція гравців: {PlayersRangeUa()}");
        }
        class PendingVolley { public float dist, expected, sinA; public int got, kind, balls; public AmmoType ammo; public ShipTeam target; public readonly HashSet<int> hitBalls = new HashSet<int>(); }
        readonly Dictionary<int, PendingVolley> pendingVolleys = new Dictionary<int, PendingVolley>();
        float firingDist, firingExpected, firingSinA;
        bool firingNow;

        /// <summary>Hits it really gets at this distance over the hits the model expects (0.15..1.2), between the bins.</summary>
        float Calibration(int k, float dist)
        {
            float x = Mathf.Clamp(dist / CalBin - 0.5f, 0f, CalBins - 1);
            int i = Mathf.Min((int)x, CalBins - 2);
            float u = x - i;
            return Mathf.Lerp(CalRatio(k, i), CalRatio(k, i + 1), u);
        }

        float CalRatio(int k, int i)
        {
            int j = Mathf.Clamp(k, 0, 2) * CalBins + i;
            return Mathf.Clamp((calGot[j] + CalPrior) / (calExpected[j] + CalPrior), 0.15f, 1.2f);
        }

        /// <summary>Balls the AI's model expected to hit with each of its broadsides (for the battle record), by broadside id.</summary>
        public static readonly Dictionary<int, float> ExpectedByVolley = new Dictionary<int, float>();

        void OnVolleyFired(ShipCannons who, Broadside side, int volley, int guns, AmmoType a)
        {
            if (who != cannons || !firingNow || volley == 0) return;
            pendingVolleys[volley] = new PendingVolley
            {
                dist = firingDist, expected = firingExpected, kind = (int)a.kind, sinA = firingSinA, ammo = a, target = target,
                balls = guns * Mathf.Max(a.pellets, 1),
            };
            if (volleyOwner.Count > 500) volleyOwner.Clear();
            volleyOwner[volley] = this;
            if (ExpectedByVolley.Count > 500) ExpectedByVolley.Clear();
            ExpectedByVolley[volley] = firingExpected;
        }

        void OnHitForCalibration(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (h.volley == 0 || h.exit || h.part == HitPart.Deck || !pendingVolleys.TryGetValue(h.volley, out var v)) return;
            // Each ball once: one raking along her deck hits many parts (2026-12-08: 87 "hits" from 43 guns)
            if (target != null && ship == target.Damage && (h.ball == 0 || v.hitBalls.Add(h.ball))) v.got++;
        }

        void OnVolleyLandedForCalibration(int volley)
        {
            if (!pendingVolleys.TryGetValue(volley, out var v)) return;
            float spread = SpreadFor(volley);
            pendingVolleys.Remove(volley);
            volleyOwner.Remove(volley);
            int i = Mathf.Clamp(Mathf.FloorToInt(v.dist / CalBin), 0, CalBins - 1);
            float before = CalRatio(v.kind, i);
            calExpected[v.kind * CalBins + i] += v.expected;
            calGot[v.kind * CalBins + i] += v.got;
            if (log) Debug.Log($"[AI] {name}: accuracy at {v.dist:F0} m ({(AmmoKind)v.kind}) — expected {v.expected:F0} hits, got {v.got}; " +
                               $"{i * CalBin:F0}-{(i + 1) * CalBin:F0} m: real/expected {before:F2} → {CalRatio(v.kind, i):F2}");
            Think($"влучність на {v.dist:F0} м ({Ua((AmmoKind)v.kind)}) — очікував {v.expected:F0} влучань, було {v.got}; " +
                  $"на {i * CalBin:F0}–{(i + 1) * CalBin:F0} м реальна/очікувана {before:F2} → {CalRatio(v.kind, i):F2}");
            if (spread > 0f)
            {
                int j = v.kind * CalBins + i;
                float was = Mathf.Exp(SpreadLog(j));
                spreadLog[j] += Mathf.Log(spread);
                spreadW[j] += 1f;
                if (log) Debug.Log($"[AI] {name}: spread at {v.dist:F0} m — this broadside x{spread:F2} of the model; " +
                                   $"{i * CalBin:F0}-{(i + 1) * CalBin:F0} m: x{was:F2} → x{Mathf.Exp(SpreadLog(j)):F2}");
                Think($"розкид на {v.dist:F0} м — цей залп у {spread:F2} раза ширший за модель; " +
                      $"на {i * CalBin:F0}–{(i + 1) * CalBin:F0} м було ×{was:F2}, стало ×{Mathf.Exp(SpreadLog(j)):F2}");
            }
            // The ranges it fights at follow what it really hits
            if (target != null) RateRanges();
        }

        // ------------------------------------------------------------------ aiming mistakes
        // Each broadside the captain misjudges three things (a new draw each time, never zero — even Hard misses):
        // the bearing (aimError degrees across), the range (aimError x 4 in elevation terms) and her speed (leadError,
        // a share of her motion during the flight). Close in all of it is easier: the bearing error is 0.7x at point
        // blank and 1.2x at 500 m; the range and lead errors grow with the distance faster still (0.35x .. 1.8x of 300 m).

        static float BearingScale(float dist) => Mathf.Lerp(0.7f, 1.2f, Mathf.Clamp01(dist / 500f));
        static float RangeScale(float dist) => Mathf.Clamp(dist / 300f, 0.35f, 1.8f);

        /// <summary>Spread of where the aim lands from the lead mistake, m: her speed x flight time x leadError, x the range scale.</summary>
        float LeadSigma(float dist, float tof) =>
            (target != null ? Flat(target.Velocity).magnitude : 0f) * tof * difficulty.leadError * RangeScale(dist);

        float RawHitChance(int k, AmmoType a, float dist, float sinA, float spread = 1f)
        {
            var h = target != null ? target.Hull : null;
            if (h == null || !Lookup(k, dist, out float tofAt, out _, out float descent)) return 0f;
            float length = h.Length, beam = 2f * Mathf.Max(h.HalfWidthAt((h.zMin + h.zMax) * 0.5f), length * 0.12f);
            float width = length * sinA + beam * Mathf.Sqrt(Mathf.Max(0f, 1f - sinA * sinA));
            // insideUnitCircle: each axis has a standard deviation of half the radius
            float aimDeg = difficulty.aimError * BearingScale(dist);
            float sx = Mathf.Sqrt(Mathf.Pow(0.5f * a.dispersion.x + 0.5f * a.pelletSpread, 2f) + aimDeg * aimDeg);
            // The lead mistake moves the aim along her course: across our line of fire when she is broadside on
            float lead = LeadSigma(dist, tofAt);
            float sigmaX = Mathf.Max(Mathf.Sqrt(Mathf.Pow(dist * Mathf.Tan(sx * Mathf.Deg2Rad), 2f) + Mathf.Pow(lead * sinA, 2f)), 0.05f) * spread;
            float pX = Erf(width * 0.5f / (sigmaX * 1.41421f));

            float aimY = AimLocal((AmmoKind)k).y, yMin, yMax;
            switch ((AmmoKind)k)
            {
                case AmmoKind.Chain: yMin = h.deckY + 2f; yMax = aimY * 2f - h.deckY; break;
                case AmmoKind.Grape: yMin = h.waterlineY; yMax = h.deckY + 2.4f; break;
                default: yMin = h.waterlineY - 2f; yMax = h.deckY + 1.5f; break;   // under water the ball still holes her 3-4 m on
            }
            float sigmaDisp = dist * Mathf.Tan(0.5f * a.dispersion.y * Mathf.Deg2Rad);
            float rangeErr = Mathf.Sqrt(Mathf.Pow(dist * Mathf.Tan(difficulty.aimError * Mathf.Deg2Rad) * 4f * RangeScale(dist), 2f) +
                                        Mathf.Pow(lead * Mathf.Sqrt(Mathf.Max(0f, 1f - sinA * sinA)), 2f));
            float sigmaAim = rangeErr * Mathf.Tan(descent * Mathf.Deg2Rad);
            float sigmaY = Mathf.Max(Mathf.Sqrt(sigmaDisp * sigmaDisp + sigmaAim * sigmaAim), 0.05f) * spread;
            float pY = Phi((yMax - aimY) / sigmaY) - Phi((yMin - aimY) / sigmaY);
            return Mathf.Clamp01(pX * pY);
        }

        /// <summary>For this target: up to where each shot is worth firing and where it hits well (broadside on); logged.</summary>
        void RateRanges()
        {
            tableTarget = target;
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < 3 && k < cannons.ammoTypes.Length; k++)
            {
                var a = cannons.Ammo(k);
                if (a == null || tables[k] == null) continue;
                // Worth firing: the chance per ball is at least the minimum. Best: the damage a ball does (its chance times
                // the force it still has: ShipDamage scales every hit by 0.3..1 of the muzzle energy) is still 85% of the
                // most it does at any distance
                float worth = 40f, best = 40f, top = 0f;
                for (float d = 40f; d <= range[k]; d += 10f) top = Mathf.Max(top, ShotValue(k, a, d));
                for (float d = 40f; d <= range[k]; d += 10f)
                {
                    if (HitChance(k, a, d, 1f) >= difficulty.minCoverage) worth = d;
                    if (ShotValue(k, a, d) >= 0.85f * top) best = d;
                }
                worthRange[k] = worth;
                bestRange[k] = Mathf.Clamp(best, 50f, worth);
                sb.Append($" {(AmmoKind)k}:");
                for (int d = 100; d <= range[k] + 1f; d += 100)
                    sb.Append($" {d} m {HitChance(k, a, d, 1f) * 100f:F0}%/{ShotValue(k, a, d) / Mathf.Max(top, 1e-3f) * 100f:F0}%");
                sb.Append($" → fire ≤ {worthRange[k]:F0} m, best ≤ {bestRange[k]:F0} m;");
            }
            if (log) Debug.Log($"[AI] {name}: gunnery vs {target.name} (broadside on; chance per ball / damage per ball vs the best):{sb}");
        }

        /// <summary>What a ball is worth at this distance, broadside on: its chance to hit times the force left to it.</summary>
        float ShotValue(int k, AmmoType a, float dist)
        {
            if (!Lookup(k, dist, out _, out float v, out _)) return 0f;
            float energy = Mathf.Clamp01(v * v / (150f * 150f));
            return HitChance(k, a, dist, 1f) * Mathf.Lerp(0.3f, 1f, energy);
        }

        static float Erf(float x)
        {
            float t = 1f / (1f + 0.3275911f * Mathf.Abs(x));
            float y = 1f - (((((1.061405429f * t - 1.453152027f) * t) + 1.421413741f) * t - 0.284496736f) * t + 0.254829592f) * t * Mathf.Exp(-x * x);
            return x >= 0f ? y : -y;
        }

        static float Phi(float x) => 0.5f * (1f + Erf(x * 0.70710678f));

        /// <summary>Seconds to turn through an angle with the helm hard over: the rudder going over, the swing, settling.</summary>
        float TurnTime(float degrees) => degrees < 1f ? 0f : helm.rudderTime * 0.7f + degrees / Mathf.Max(helm.TurnRateNow * 0.8f, 0.3f) + 0.8f;

        // ------------------------------------------------------------------ navigation

        void Navigate(WindSystem wind)
        {
            hasGoal = false;
            preferredWeight = 0f;
            sailOrder = 1f;
            Vector3 pos = transform.position;
            if (target == null || mode == Mode.Idle)
            {
                // Nothing to fight: keep the heading, easy sail
                sailOrder = Mathf.Max(idleSail, 0.5f);
                if (!hasHeading) { desiredHeading = Heading(helm.Bow); hasHeading = true; }
                return;
            }
            Vector3 tp = target.transform.position;
            Vector3 to = Flat(tp - pos);
            float dist = to.magnitude;
            float bearing = Heading(to);
            float ideal = IdealRange(ammo);
            if (closeUntil > Time.time) ideal = Mathf.Min(ideal, Mathf.Max(IdealRange(AmmoKind.Grape), 90f));   // her guns are empty: in close
            Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;

            switch (mode)
            {
                case Mode.Approach:
                {
                    // Head for a point on her windward side, where she will be
                    float lead = Mathf.Clamp(dist / Mathf.Max(helm.TargetSpeed, 4f), 0f, 40f);
                    Vector3 windward = -wind.DirectionVector;
                    goal = tp + Flat(target.Velocity) * lead + Flat(windward).normalized * ideal * 0.6f;
                    hasGoal = true;
                    break;
                }
                case Mode.Broadside:
                    PreferBroadside(bearing, dist, ideal);
                    break;
                case Mode.Rake when enemyHelpless > 0.5f:
                {
                    // Her guns bear only about her beam and she can't swing them round: lie off her bow or stern
                    float rel = Vector3.Angle(tBow, -to.normalized);   // 0 = right ahead of her, 180 = right astern
                    float station = Mathf.Clamp(ideal, 120f, 260f);
                    bool deadArc = rel > 145f || rel < 35f;
                    if (deadArc && dist < station + 90f && dist > station * 0.45f)
                    {
                        PreferBroadside(bearing, dist, station);
                        break;
                    }
                    // Round her to the nearer end (the stern, unless the bow is clearly nearer), keeping the station distance
                    Vector3 fromHer = dist > 1f ? -to / dist : -tBow;
                    Vector3 end = rel >= 70f ? -tBow : tBow;
                    float swing = Vector3.SignedAngle(fromHer, end, Vector3.up);
                    Vector3 step = Quaternion.AngleAxis(Mathf.Clamp(swing, -50f, 50f), Vector3.up) * fromHer;
                    goal = tp + step * station;
                    hasGoal = true;
                    break;
                }
                case Mode.Rake:
                {
                    float rel = Vector3.Angle(tBow, -to.normalized);
                    if (rel > 140f || rel < 30f)
                    {
                        PreferBroadside(bearing, dist, ideal);   // across her stern / bow: lie broadside there
                        break;
                    }
                    // Go for the point astern of her (or ahead, if that is much nearer), where she will be
                    Vector3 ahead = tp + Flat(target.Velocity) * 8f;
                    Vector3 stern = ahead - tBow * ideal * 0.8f;
                    Vector3 bow = ahead + tBow * ideal;
                    goal = Flat(stern - pos).magnitude * 0.8f < Flat(bow - pos).magnitude ? stern : bow;
                    hasGoal = true;
                    break;
                }
                case Mode.Evade:
                {
                    // Bow or stern to her guns, whichever is the smaller turn
                    float cur = Heading(helm.Bow);
                    preferred = Mathf.Abs(Mathf.DeltaAngle(cur, bearing)) < 90f ? bearing : bearing + 180f;
                    preferredWeight = 1.5f;
                    break;
                }
                case Mode.Ram:
                {
                    // Stem into her side: where her middle will be when we get there
                    if (RamWorth(out Vector3 aim, out _, out _) > 0f) ramAim = aim;
                    goal = ramAim;
                    hasGoal = true;
                    break;
                }
                case Mode.Retreat:
                {
                    // Stern to her first (the smallest target, out of her broadside), downwind if that is near enough
                    Vector3 away = Flat(wind.DirectionVector).normalized * 0.4f + (dist > 1f ? -to / dist : Vector3.zero);
                    goal = pos + (away.sqrMagnitude > 1e-4f ? away.normalized : helm.Bow) * 1000f;
                    hasGoal = true;
                    break;
                }
            }
            desiredHeading = ChooseHeading(wind);
            hasHeading = true;
            headingWhy = mode switch
            {
                Mode.Approach => $"approach: to the enemy's windward side, {Flat(goal - pos).magnitude:F0} m to go",
                Mode.Broadside => $"broadside: {BestSide()} toward the enemy, range {dist:F0} m (wants {ideal:F0})",
                Mode.Rake when enemyHelpless > 0.5f => hasGoal ? $"dead arc: round to the enemy's bow or stern ({Flat(goal - pos).magnitude:F0} m to go)"
                                                                : $"dead arc: lying off the enemy's bow or stern, broadside to it ({dist:F0} m)",
                Mode.Rake => hasGoal ? "rake: across the enemy's bow or stern" : $"rake: lying broadside there ({dist:F0} m)",
                Mode.Evade => "evade: bow or stern to the enemy's loaded guns",
                Mode.Retreat => "retreat: away, off the wind",
                Mode.Ram => $"ram: stem into the enemy's side, {Flat(goal - pos).magnitude:F0} m to go",
                _ => mode.ToString(),
            };
            bool fighting = mode == Mode.Approach || mode == Mode.Broadside || mode == Mode.Rake;
            // Running away she still fires, if a small turn brings a side to bear
            float turnCap = fighting ? 150f : mode == Mode.Retreat ? 35f : mode == Mode.Ram ? 15f : 0f;   // ramming: only a side nearly bearing
            if (turnCap > 0f && PlanVolley(wind, turnCap, out float fireHeading, out float slack))
            {
                if (slack <= volleyMargin)
                {
                    // Time to turn onto the firing heading: nothing else now
                    desiredHeading = fireHeading;
                    committed = true;
                    headingWhy = $"volley {(Broadside)fireTurnSide}: onto the firing heading";
                }
                else
                {
                    // Time to spare: the tactic may steer, but never so far off that turning back takes longer than the time left
                    committed = false;
                    float budget = Mathf.Max(helm.TurnRateNow * 0.8f, 0.3f) * (slack - volleyMargin) * 0.5f;
                    float dev = Mathf.DeltaAngle(fireHeading, desiredHeading);
                    if (Mathf.Abs(dev) > budget)
                    {
                        desiredHeading = fireHeading + Mathf.Sign(dev) * budget;
                        headingWhy += $"; held within {budget:F0}° of the {(Broadside)fireTurnSide} firing heading ({slack:F1} s to spare)";
                    }
                }
            }
            else { fireTurnSide = -1; committed = false; }
            if (mode == Mode.Broadside || (mode == Mode.Rake && !hasGoal)) sailOrder = KeepAbeamSail(wind, to, dist);
            // Which way round the helm goes (reckoning with the wind: the quicker way, M6.7), and does the way go through the wind
            bool throughWind = false;
            float turnLeft = Mathf.Abs(Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading));
            turnSign = 0;
            if (readsWind && turnLeft > 10f)
            {
                TurnChoice(wind, desiredHeading, out turnSign);
                float cur0 = Heading(helm.Bow);
                int way = turnSign != 0 ? turnSign : (Mathf.DeltaAngle(cur0, desiredHeading) >= 0f ? 1 : -1);
                TurnPath(wind, cur0, desiredHeading, way, out throughWind);
                if (turnSign != 0 && Mathf.Sign(Mathf.DeltaAngle(cur0, desiredHeading)) != turnSign) headingWhy += " (the long way round: through the wind would be slower)";
            }
            // Sails are set in tiers (3, like the player's W / S: ShipSails.SetLevel): he thinks in tiers too (M6.7).
            // Turning to fire, slow: way on her — at least two tiers
            if (committed && helm.Speed < 4.5f) sailOrder = Mathf.Max(sailOrder, 2f / 3f);
            // A big turn in the fight: one tier in (never fewer than two of three) — only with way on her (a ship
            // without it swings slower, not faster), and not when the turn goes through the wind (she needs her way there)
            if (mode != Mode.Retreat && dist < range[(int)AmmoKind.Round] * 1.1f && turnLeft > 70f && helm.Speed >= 4f && !throughWind)
                sailOrder = Mathf.Min(sailOrder, 2f / 3f);
            sailOrder = Mathf.Round(Mathf.Clamp01(sailOrder) * 3f) / 3f;
            if (log)
            {
                float h = Mathf.Repeat(desiredHeading, 360f);
                string kind = headingWhy.Split(':')[0];
                if (float.IsNaN(loggedHeading) || Mathf.Abs(Mathf.DeltaAngle(h, loggedHeading)) > 20f || kind != loggedHeadingWhy)
                {
                    Debug.Log($"[AI] {name}: decision — heading {h:F0}° (now {Mathf.Repeat(Heading(helm.Bow), 360f):F0}°, wind from " +
                              $"{Mathf.Repeat(Heading(-wind.DirectionVector), 360f):F0}°): {headingWhy}");
                    loggedHeading = h;
                    loggedHeadingWhy = kind;
                }
            }
            if (log && Mathf.Abs(sailOrder - loggedSail) > 0.2f)
            {
                Debug.Log($"[AI] {name}: sail {Mathf.RoundToInt(sailOrder * 3f)}/3 tiers ({mode})");
                loggedSail = sailOrder;
            }
        }

        /// <summary>
        /// Lying broadside to her: sail to keep her abeam — she falls behind the beam: take in sail; she draws ahead:
        /// set more. Matches her speed along our course plus a correction, as a share of what full sail would give here.
        /// </summary>
        float KeepAbeamSail(WindSystem wind, Vector3 to, float dist)
        {
            if (dist < 1f) return 1f;
            Vector3 bow = helm.Bow;
            float rel = Mathf.Abs(Vector3.SignedAngle(bow, to, Vector3.up));   // 90 = abeam, > 90 = she is aft of the beam
            float theirAlong = Vector3.Dot(Flat(target.Velocity), bow);
            float want = theirAlong - Mathf.Clamp((rel - 90f) * 0.12f, -3f, 3f);
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float full = helm.polar.TargetSpeed(wind.TrueWindAngle(bow), wind.Speed) * power;
            if (full < 0.5f) return 1f;
            // Never below his minimum (85% or 60%, his character): a ship barely moving barely turns
            return Mathf.Clamp(Mathf.Round(want / full / 0.05f) * 0.05f, minFightSail, 1f);
        }

        /// <summary>
        /// The next volley, planned ahead. For each side: when it is loaded, where she and we will be then, the heading that
        /// brings that side's guns onto her (with the lead for the flight), how long the turn takes this ship now (her
        /// turning rate at this speed and sail), and the chance to hit from there. The side that can fire soonest with a
        /// fair chance wins (the side already being brought round keeps a small edge). <paramref name="slack"/> = the
        /// reload left minus the time the turn takes: when it runs out the ship must be turning onto the heading.
        /// Not into the wind, not into another ship; a planned turn that fails gives that side up for a few seconds.
        /// </summary>
        bool PlanVolley(WindSystem wind, float turnCap, out float heading, out float slack)
        {
            heading = 0f; slack = 0f;
            if (cannons == null || target == null || !target.Fighting) return false;
            int hadSide = fireTurnSide;
            if (committed && fireTurnSide >= 0 && Time.time > fireTurnUntil)
            {
                if (log)
                {
                    float off = hasHeading ? Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading) : 0f;
                    string why = noShot[fireTurnSide].Length > 0 ? noShot[fireTurnSide] : "side not loaded yet";
                    Debug.Log($"[AI] {name}: volley {(Broadside)fireTurnSide} — gave up (heading off {off:F0}°, " +
                              $"turning {rb.angularVelocity.y * Mathf.Rad2Deg:F1}°/s of {helm.TurnRateNow:F1}, speed {helm.Speed:F1} m/s; last check: {why})");
                    Think($"залп з {Ua((Broadside)fireTurnSide)} — не вийшов (курс ще на {off:F0}° убік, " +
                          $"повертає {rb.angularVelocity.y * Mathf.Rad2Deg:F1}°/с з {helm.TurnRateNow:F1}, хід {helm.Speed:F1} м/с)");
                }
                fireTurnBlocked[fireTurnSide] = Time.time + 5f;
                fireTurnSide = -1;
                committed = false;
            }
            float cur = Heading(helm.Bow);
            float rate = Mathf.Max(helm.TurnRateNow * 0.8f, 0.3f);
            Vector3 myVel = Flat(rb.linearVelocity), herVel = Flat(target.Velocity);
            Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            int bestSide = -1;
            float bestScore = float.MaxValue, bestH = 0f, bestTurn = 0f, bestReady = 0f, bestTurnTime = 0f, bestChance = 0f, bestDist = 0f;
            for (int s = 0; s < 2; s++)
            {
                var side = (Broadside)s;
                planWhy[s] = "";
                if (Time.time < fireTurnBlocked[s]) { planWhy[s] = "gave it up a moment ago"; continue; }
                if (cannons.FirableCount(side) == 0) { planWhy[s] = "no gun can fire (unmanned, wrecked or ports under water)"; continue; }
                var gun = MiddleGun(side);
                if (gun == null) { planWhy[s] = "no gun"; continue; }
                var a = cannons.LoadedAmmo(side);
                int k = (int)a.kind;
                float ready = cannons.ReloadRemaining(side);
                Vector3 muzzleOff = Flat(gun.MuzzlePosition - transform.position);
                float offset = Mathf.DeltaAngle(cur, Heading(Flat(cannons.FireLine(gun))));   // where this side points, from the bow
                // Where both will be when it fires (two passes: the turn may take longer than the reload)
                float t = ready, h = cur, turn = 0f, tTurn = 0f, d = 0f, tof = 0f;
                bool reach = true;
                for (int it = 0; it < 2; it++)
                {
                    Vector3 me = transform.position + myVel * t + muzzleOff;
                    Vector3 her = target.transform.position + herVel * t;
                    d = Flat(her - me).magnitude;
                    reach = Lookup(k, d, out tof, out _, out _) && d <= range[k] * 0.95f;
                    Vector3 aim = her + herVel * (tof * difficulty.leadAccuracy);   // the mean lead; the mistake is drawn when it fires
                    h = Heading(Flat(aim - me)) - offset;
                    turn = Mathf.Abs(Mathf.DeltaAngle(cur, h));
                    tTurn = readsWind ? TurnChoice(wind, h, out _) : TurnTime(turn);
                    t = Mathf.Max(ready, tTurn);
                }
                if (!reach) { planWhy[s] = $"out of reach then: {d:F0} m ({a.kind} reaches {range[k] * 0.95f:F0})"; continue; }
                float limit = Mathf.Min(Mathf.Max(maxFireTurn, rate * ready), turnCap) + (s == fireTurnSide ? 15f : 0f);
                if (turn > limit) { planWhy[s] = $"turn {turn:F0}° too big (≤ {limit:F0}° now)"; continue; }
                Vector3 dir = Dir(h);
                float twa = wind.TrueWindAngle(dir);
                if (twa < fireNoGo) { planWhy[s] = $"firing heading {twa:F0}° off the wind (≥ {fireNoGo:F0})"; continue; }
                float risk = CollisionRisk(dir, Mathf.Max(helm.Speed, 1f));
                if (risk > 0.3f) { planWhy[s] = $"collision risk {risk:F2} on the firing heading"; continue; }
                Vector3 lineDir = Dir(Heading(Flat(target.transform.position + herVel * t - transform.position - myVel * t)));
                float chance = HitChance(k, a, d, Mathf.Abs(Vector3.Cross(tBow, lineDir).y));
                if (chance < difficulty.minCoverage * 0.7f) { planWhy[s] = $"hit chance then only {chance * 100f:F0}% at {d:F0} m"; continue; }
                // Soonest volley first; a poor chance counts as a few seconds later; keep to the side already chosen
                float score = t + (1f - chance) * 6f - (s == fireTurnSide ? 2f : 0f);
                if (score < bestScore)
                {
                    bestScore = score; bestSide = s; bestH = h; bestTurn = turn; bestReady = ready; bestTurnTime = tTurn;
                    bestChance = chance; bestDist = d;
                }
            }
            if (bestSide < 0)
            {
                if (log && hadSide >= 0)
                {
                    Debug.Log($"[AI] {name}: volley plan dropped — Port: {planWhy[0]}; Starboard: {planWhy[1]}");
                    Think("план залпу скасовано — жоден борт зараз не має доброго пострілу");
                }
                fireTurnSide = -1;
                return false;
            }
            slack = bestReady - bestTurnTime;
            bool mustTurn = slack <= volleyMargin;
            if (bestSide != fireTurnSide || (mustTurn && !committed))
            {
                fireTurnSide = bestSide;
                fireTurnUntil = Time.time + Mathf.Max(bestReady, bestTurnTime) * 1.5f + 4f;
                if (log && !mustTurn)
                    Debug.Log($"[AI] {name}: volley {(Broadside)bestSide} planned{(hadSide >= 0 && hadSide != bestSide ? $" (instead of {(Broadside)hadSide})" : "")}: " +
                              $"loaded in {bestReady:F1} s, turn {bestTurn:F0}° takes ~{bestTurnTime:F1} s, then {bestDist:F0} m, chance {bestChance * 100f:F0}%; " +
                              $"other side: {planWhy[1 - bestSide]}");
                if (!mustTurn)
                    Think($"планує залп з {Ua((Broadside)bestSide)}{(hadSide >= 0 && hadSide != bestSide ? $" (замість {Ua((Broadside)hadSide)})" : "")}: " +
                          $"заряджений через {bestReady:F0} с, поворот на {bestTurn:F0}° займе ~{bestTurnTime:F0} с, потім {bestDist:F0} м, шанс {bestChance * 100f:F0}%");
                if (log && mustTurn && bestTurn > cannons.traverseLimit)
                    Debug.Log($"[AI] {name}: volley {(Broadside)bestSide} — turning {bestTurn:F0}° now: ~{bestTurnTime:F1} s at " +
                              $"{helm.TurnRateNow:F1}°/s, loaded in {bestReady:F1} s; then {bestDist:F0} m, chance {bestChance * 100f:F0}% " +
                              $"({cannons.LoadedAmmo((Broadside)bestSide).kind})");
                if (mustTurn && bestTurn > cannons.traverseLimit)
                    Think($"залп з {Ua((Broadside)bestSide)} — повертає на {bestTurn:F0}° зараз: ~{bestTurnTime:F0} с, " +
                          $"заряджений через {bestReady:F0} с; потім {bestDist:F0} м, шанс {bestChance * 100f:F0}% ({Ua(cannons.LoadedAmmo((Broadside)bestSide).kind)})");
            }
            heading = bestH;
            return true;
        }

        /// <summary>Lie with the side that will be loaded first toward her, closing or opening to the ideal range.</summary>
        void PreferBroadside(float bearing, float dist, float ideal)
        {
            var side = BestSide();
            float correction = Mathf.Clamp((dist - ideal) / 150f, -1f, 1f) * 35f;   // + = turn toward her
            preferred = side == Broadside.Starboard ? bearing - 90f + correction : bearing + 90f - correction;
            preferredWeight = 1.5f;
        }

        /// <summary>The side loaded first (on a tie, the one facing the target now).</summary>
        Broadside BestSide()
        {
            if (cannons == null) return Broadside.Starboard;
            float p = Wait(Broadside.Port), s = Wait(Broadside.Starboard);
            if (Mathf.Abs(p - s) > 1f) return p < s ? Broadside.Port : Broadside.Starboard;
            return target != null ? SideFacing(cannons, target.transform.position) : Broadside.Starboard;
        }

        /// <summary>Tries every heading (5° steps) and keeps the best: progress to the goal, the wanted heading, the turn, collisions.</summary>
        float ChooseHeading(WindSystem wind)
        {
            Vector3 pos = transform.position;
            Vector3 bow = helm.Bow;
            float cur = Heading(bow);
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float maxV = Mathf.Max(helm.polar.TargetSpeed(130f, wind.Speed) * power, 0.1f);
            float vNow = Mathf.Max(helm.Speed, 0f);
            Vector3 gDir = hasGoal ? Flat(goal - pos) : Vector3.zero;
            if (gDir.sqrMagnitude > 1e-4f) gDir.Normalize();
            float signNow = wind.SignedTrueWindAngle(bow);

            float best = float.NegativeInfinity, bestH = cur, bestPos = 0f, bestN = 0f;
            int bestCell = -1;
            for (int k = 0; k < 72; k++)
            {
                float h = k * 5f;
                Vector3 dir = Dir(h);
                float twa = wind.TrueWindAngle(dir);
                float v = helm.polar.TargetSpeed(twa, wind.Speed) * power;
                float score = 0f;
                if (hasGoal)
                {
                    score += v / maxV * Vector3.Dot(dir, gDir);
                    // Stay on this tack unless the other is clearly better (no zig-zag head to wind)
                    float signH = wind.SignedTrueWindAngle(dir);
                    if (Mathf.Abs(signNow) < 100f && Mathf.Abs(signH) < 100f && Mathf.Sign(signNow) != Mathf.Sign(signH)) score -= 0.08f;
                }
                if (preferredWeight > 0f)
                    score += preferredWeight * Mathf.Cos(Mathf.DeltaAngle(h, preferred) * Mathf.Deg2Rad) * (0.5f + 0.5f * v / maxV);
                // Not close to the wind: there she loses her way and with it her helm (the other side of the wanted heading will do)
                if (twa < 50f) score -= 0.6f * Mathf.InverseLerp(50f, 30f, twa);
                score -= 0.12f * Mathf.Abs(Mathf.DeltaAngle(cur, h)) / 180f;
                // Reckoning with the wind: a heading costs the time to get onto it (through the wind she barely swings)
                if (readsWind && Mathf.Abs(Mathf.DeltaAngle(cur, h)) > 10f)
                {
                    int sh = Mathf.DeltaAngle(cur, h) >= 0f ? 1 : -1;
                    float tt = Mathf.Min(TurnPath(wind, cur, h, sh, out _), TurnPath(wind, cur, h, -sh, out _));
                    score -= 0.3f * Mathf.Clamp(tt / 25f, 0f, 2f);
                }
                if (hasHeading) score += 0.03f * Mathf.Cos(Mathf.DeltaAngle(desiredHeading, h) * Mathf.Deg2Rad);
                score -= 3f * CollisionRisk(dir, Mathf.Max(vNow, 0.5f * (vNow + v)));
                float pv = PositionWorth(dir, v, out int pc, out float pn);
                score += pv;
                if (score > best) { best = score; bestH = h; bestPos = pv; bestCell = pc; bestN = pn; }
            }
            LogPosition(wind, bestH, bestCell, bestPos, bestN);
            return bestH;
        }

        /// <summary>
        /// What the position this heading brings us to in positionLookAhead seconds has been worth in every battle on the
        /// project (BotKnowledge: the 20 s exchange of damage from it, any ship's): a pull toward positions that paid and
        /// away from those that cost, positionWeight at most, by how often it was seen (full from 30). Only for a captain
        /// who reads positions this battle, only while fighting (not running away, not on a volley plan).
        /// </summary>
        float PositionWorth(Vector3 dir, float speed, out int cell, out float n)
        {
            cell = -1; n = 0f;
            var kd = BotKnowledge.Current;
            var wind = WindSystem.Instance;
            if (!readsPositions || kd == null || kd.posN == null || kd.posN.Length < BotKnowledge.PositionCells || target == null || wind == null) return 0f;
            if (mode == Mode.Retreat || mode == Mode.Struck || mode == Mode.Idle) return 0f;
            Vector3 me = transform.position + dir * speed * positionLookAhead;
            Vector3 her = target.transform.position + Flat(target.Velocity) * positionLookAhead;
            Vector3 herBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            cell = BotKnowledge.PositionCell(me, dir, her, herBow, wind.DirectionVector);
            float mean = kd.Position(cell, out n);
            if (n < 5f) return 0f;
            return positionWeight * Mathf.Clamp(mean / 0.05f, -1f, 1f) * Mathf.Min(n / 30f, 1f);
        }

        float positionLoggedAt = -99f;
        int positionLoggedCell = -1;

        /// <summary>Now and then: where we stand (and what that has been worth), and where the chosen heading takes us.</summary>
        void LogPosition(WindSystem wind, float heading, int cell, float pull, float n)
        {
            if (!log || !readsPositions || target == null || cell < 0 || Time.time - positionLoggedAt < 10f || cell == positionLoggedCell) return;
            var kd = BotKnowledge.Current;
            if (kd == null) return;
            positionLoggedAt = Time.time;
            positionLoggedCell = cell;
            Vector3 herBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            int now = BotKnowledge.PositionCell(transform.position, helm.Bow, target.transform.position, herBow, wind.DirectionVector);
            float vNow = kd.Position(now, out float nNow);
            float vThen = kd.Position(cell, out _);
            Debug.Log($"[AI] {name}: position — now {BotKnowledge.CellName(now)} (worth {vNow * 100f:+0.0;-0.0}% over 20 s, seen {nNow:F0}x); " +
                      $"heading {heading:F0}° leads in {positionLookAhead:F0} s to {BotKnowledge.CellName(cell)} " +
                      $"({vThen * 100f:+0.0;-0.0}%, seen {n:F0}x, pull {pull:+0.00;-0.00})");
            Think($"позиція — зараз {BotKnowledge.CellNameUa(now)} (у минулих боях {vNow * 100f:+0.0;-0.0}% за 20 с, бачив {nNow:F0} р.); " +
                  $"курс {heading:F0}° за {positionLookAhead:F0} с веде до: {BotKnowledge.CellNameUa(cell)} ({vThen * 100f:+0.0;-0.0}%, бачив {n:F0} р.)");
        }

        /// <summary>0..~1.3: how soon and how close this heading brings us to another ship (straight-line look-ahead).</summary>
        float CollisionRisk(Vector3 dir, float speed)
        {
            float safe = clearance * (hull != null ? hull.Length : 40f);
            Vector3 pos = transform.position;
            float risk = 0f;
            foreach (var other in ShipTeam.All)
            {
                if (other == null || other == team) continue;
                if (mode == Mode.Ram && other == target) continue;   // that one we mean to hit
                Vector3 rp = Flat(other.transform.position - pos);
                float reach = safe + (speed + 8f) * lookAhead;
                if (rp.sqrMagnitude > reach * reach) continue;
                Vector3 rv = Flat(other.Velocity) - dir * speed;
                for (float t = 0.5f; t <= lookAhead; t += 0.75f)
                {
                    float m = (rp + rv * t).magnitude;
                    if (m >= safe) continue;
                    risk = Mathf.Max(risk, (1f - t / (lookAhead + 1f)) * (1f - m / safe) + 0.3f);
                    break;
                }
            }
            return risk;
        }

        /// <summary>Helm toward the wanted heading, easing off before it (the rudder and the ship's swing lag behind).</summary>
        void Steer()
        {
            if (!hasHeading) { helm.HelmOrder = 0f; return; }
            float err = Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading);
            // The long way round (the short one goes through the wind): keep going that way till nearly there
            if (turnSign != 0 && Mathf.Abs(err) > 15f && Mathf.Sign(err) != turnSign) err += 360f * turnSign;
            float yawRate = rb.angularVelocity.y * Mathf.Rad2Deg;
            float fullAt = committed ? fireHelmFullAt : helmFullAt;
            float lead = committed ? helmLead * 0.7f : helmLead;
            helm.HelmOrder = Mathf.Clamp((err - yawRate * lead) / Mathf.Max(fullAt, 1f), -1f, 1f);
        }

        // ------------------------------------------------------------------ gunnery

        void Gunnery()
        {
            if (cannons == null || target == null || !target.Fighting) return;
            LogStatus();
            for (int s = 0; s < 2; s++)
            {
                var side = (Broadside)s;
                if (!cannons.IsReady(side)) { goodSince[s] = -1f; noShot[s] = "reloading"; continue; }
                var gun = MiddleGun(side);
                if (gun == null) continue;
                var a = cannons.LoadedAmmo(side);
                if (a.kind != ammo && ShouldRedraw(a.kind) && helm.Redraw(side))
                {
                    if (log) Debug.Log($"[AI] {name}: decision — {side}: draws the {a.kind} (can't reach the enemy at " +
                                       $"{Flat(target.transform.position - transform.position).magnitude:F0} m or the enemy is nearly done), loads {ammo}");
                    Think($"рішення — {Ua(side)}: витягає {Ua(a.kind)} (не дістає на {Flat(target.transform.position - transform.position).magnitude:F0} м " +
                          $"або ворогу майже кінець), заряджає {Ua(ammo)}");
                    noShot[s] = "redrawing";
                    continue;
                }
                Vector3 point = target.transform.TransformPoint(AimLocal(a.kind));
                Vector3 muzzle = gun.MuzzlePosition;

                // Clearly out of this side's arc or reach: no ballistics this frame
                Vector3 raw = Flat(point - muzzle);
                if (raw.sqrMagnitude < 1f || raw.magnitude > range[(int)a.kind] * 1.2f ||
                    Vector3.Angle(Flat(cannons.FireLine(gun)), raw) > cannons.traverseLimit + 15f)
                {
                    noShot[s] = $"far off: {Vector3.Angle(Flat(cannons.FireLine(gun)), raw):F0}° from the guns, {raw.magnitude:F0} m";
                    goodSince[s] = -1f;
                    LogNoShot(s);
                    continue;
                }

                // This broadside's mistakes: bearing, range, her speed (drawn once per broadside)
                if (!noiseRolled[s])
                {
                    aimNoise[s] = new Vector2(Gauss() * difficulty.aimError, Gauss() * difficulty.aimError);
                    leadNoise[s] = Gauss() * difficulty.leadError;
                    noiseRolled[s] = true;
                }
                float rawDist = Flat(point - muzzle).magnitude;
                // Lead: where she will be when the balls arrive (two passes through the flight time); the speed misjudged
                Vector3 vel = Flat(target.Velocity);
                Vector3 p = point;
                float tof = rawDist / Mathf.Max(a.muzzleSpeed, 1f);
                float leadFactor = difficulty.leadAccuracy + leadNoise[s] * RangeScale(rawDist);
                for (int it = 0; it < 2; it++)
                {
                    p = point + vel * (tof * leadFactor);
                    cannons.LayFor(gun, a, p, out float e, out float y);
                    float stop = Vector3.Dot(p - muzzle, cannons.FireLine(gun, y));
                    cannons.Predict(gun, a, e, 0f, y, out _, out tof, null, 0.08f, stop);
                }

                Vector3 line = Flat(p - muzzle);
                float dist = line.magnitude;
                if (dist < 1f) continue;
                Vector3 lineDir = line / dist;
                Vector3 across = Vector3.Cross(Vector3.up, lineDir);
                p += across * (dist * Mathf.Tan(aimNoise[s].x * BearingScale(dist) * Mathf.Deg2Rad)) +
                     lineDir * (dist * Mathf.Tan(aimNoise[s].y * Mathf.Deg2Rad) * 4f * RangeScale(dist));

                // In the guns' arc, in reach, covered by the spread, nobody of ours in the way?
                float off = Vector3.SignedAngle(Flat(cannons.FireLine(gun)), lineDir, Vector3.up);
                bool inArc = Mathf.Abs(off) <= cannons.traverseLimit + 1f;
                bool inReach = dist <= range[(int)a.kind] * 0.95f && dist > 15f;
                Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
                float sinA = Mathf.Abs(Vector3.Cross(tBow, lineDir).y);
                float chance = HitChance((int)a.kind, a, dist, sinA);
                // The turn onto this heading is about to be given up: a fair shot is better than none
                bool lastChance = committed && fireTurnSide == s && fireTurnUntil - Time.time < 2f;
                float need = lastChance ? difficulty.minCoverage * 0.5f : difficulty.minCoverage;
                bool good = inArc && inReach && chance >= need && LineClear(muzzle, p);

                helm.AimAt(side, p);
                if (!good)
                {
                    noShot[s] = !inArc ? $"out of arc {off:F1}° (limit {cannons.traverseLimit:F0}°)"
                              : !inReach ? $"out of reach {dist:F0} m of {range[(int)a.kind] * 0.95f:F0}"
                              : chance < need ? $"hit chance only {chance * 100f:F0}% (wants {need * 100f:F0}%)"
                              : "a friend in the way";
                    goodSince[s] = -1f;
                    LogNoShot(s);
                    continue;
                }
                noShot[s] = "waiting reaction time";
                LogNoShot(s);
                if (goodSince[s] < 0f) goodSince[s] = Time.time;
                if (Time.time - goodSince[s] < difficulty.reactionTime) continue;
                int guns = cannons.FirableCount(side);
                // What the model expects of this broadside (balls into her, not counting the deck), for the accuracy check
                firingDist = dist;
                firingExpected = guns * Mathf.Max(a.pellets, 1) * chance;
                firingSinA = sinA;
                firingNow = true;
                bool fired = helm.Fire(side);
                firingNow = false;
                if (fired)
                {
                    float since = lastVolleyAt >= 0f ? Time.time - lastVolleyAt : Time.time - battleStart;
                    if (log)
                    {
                        float hits = guns * Mathf.Max(a.pellets, 1) * chance;
                        float aspect = Vector3.Angle(tBow, -lineDir);   // 0 = we are right ahead of her, 90 = abeam, 180 = astern
                        Debug.Log($"[AI] {name}: fires {side} ({a.kind}) at {target.name}, {dist:F0} m, chance {chance * 100f:F0}% " +
                                  $"x {guns} guns ≈ {hits:F0} hits, we are {aspect:F0}° off the enemy's bow, {since:F1} s since last volley, " +
                                  $"flight {tof:F1} s, error {aimNoise[s].x:+0.00;-0.00}°/{aimNoise[s].y:+0.00;-0.00}°, lead x{leadFactor:F2}{(lastChance ? " (last chance)" : "")}");
                    }
                    volleys++;
                    volleysBySide[s]++;
                    sumDist += dist;
                    sumChance += chance;
                    if (lastVolleyAt >= 0f) sumInterval += since;
                    lastVolleyAt = Time.time;
                    committed = false;
                    noiseRolled[s] = false;
                    goodSince[s] = -1f;
                    if (fireTurnSide == s) fireTurnSide = -1;   // fired: back to the course
                }
            }
        }

        /// <summary>A loaded side that does not fire: why, each time the reason changes (at most once a second a side).</summary>
        void LogNoShot(int s)
        {
            if (!log) return;
            string kind = noShot[s];
            int cut = kind.IndexOfAny(new[] { ':', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '(', '-' });
            if (cut > 0) kind = kind.Substring(0, cut).Trim();
            if (kind == loggedNoShot[s] || Time.time - noShotLoggedAt[s] < 1f) return;
            loggedNoShot[s] = kind;
            noShotLoggedAt[s] = Time.time;
            Debug.Log($"[AI] {name}: {(Broadside)s} loaded, holds fire — {noShot[s]}");
        }

        /// <summary>Every few seconds in a fight: everything about both ships, one line each.</summary>
        void LogStates()
        {
            if (!log || stateLogInterval <= 0f || target == null || Time.time - stateLoggedAt < stateLogInterval) return;
            stateLoggedAt = Time.time;
            var wind = WindSystem.Instance;
            Vector3 to = Flat(target.transform.position - transform.position);
            Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            float aspect = Vector3.Angle(tBow, to.sqrMagnitude > 1f ? -to.normalized : Vector3.forward);
            float ourAngle = Vector3.SignedAngle(helm.Bow, to, Vector3.up);
            Debug.Log($"[State] t={Time.time - battleStart:F0} s, {to.magnitude:F0} m apart; enemy bears {ourAngle:+0;-0}° off our bow, " +
                      $"we are {aspect:F0}° off hers; AI {mode}{(fireTurnSide >= 0 ? $", volley {(Broadside)fireTurnSide}{(committed ? " (turning)" : " (planned)")}" : "")}");
            Debug.Log($"[State]   {State(team, wind)}");
            Debug.Log($"[State]   {State(target, wind)}");
        }

        static string State(ShipTeam t, WindSystem wind)
        {
            var h = t.Helm;
            var d = t.Damage;
            var c = h != null ? h.Cannons : null;
            var fire = t.GetComponent<ShipFire>();
            var crew = t.GetComponent<ShipCrewOrders>();
            string sb = $"{t.name}:";
            if (h != null)
                sb += $" heading {Mathf.Repeat(Heading(h.Bow), 360f):F0}°, {h.Speed:F1} m/s, wind {(wind != null ? wind.TrueWindAngle(h.Bow) : 0f):F0}° off the bow, " +
                      $"sail {h.SailSet * 100f:F0}%, helm {h.Rudder:+0.0;-0.0}, turns {h.TurnRateNow:F1}°/s;";
            if (d != null)
                sb += $" HP {d.HullHP:F0} ({d.HullHealth * 100f:F0}%), crew {d.Crew}/{d.crewMax}, flooding {d.Flooding * 100f:F0}% " +
                      $"(holes under water {d.UnderwaterHoles}), rig {d.SailPower * 100f:F0}%, masts down {d.FallenMasts};";
            if (fire != null && fire.Count > 0) sb += $" FIRE x{fire.Count} (size {fire.TotalSize:F1});";
            if (crew != null && crew.Busy) sb += $" all hands: {crew.Duty};";
            if (c != null)
                for (int s = 0; s < 2; s++)
                {
                    var side = (Broadside)s;
                    sb += $" {side} {c.FirableCount(side)} guns {c.LoadedAmmo(side).kind} " +
                          $"{(c.ReloadRemaining(side) > 0f ? $"reload {c.ReloadRemaining(side):F1} s" : "LOADED")};";
                }
            return sb;
        }

        /// <summary>
        /// Within her reach and no volley for 15 s: every 5 s one line on why — the mode, the distance, each side's reload,
        /// guns that can fire, why it did not fire last time it looked and why there is no plan to bring it to bear.
        /// </summary>
        void LogStatus()
        {
            if (!log) return;
            float dist = Flat(target.transform.position - transform.position).magnitude;
            float quiet = Time.time - (lastVolleyAt >= 0f ? lastVolleyAt : battleStart);
            if (dist > worthRange[(int)AmmoKind.Round] * 1.1f || quiet < 15f || Time.time - statusLoggedAt < 5f) return;
            statusLoggedAt = Time.time;
            string Side(int s)
            {
                var side = (Broadside)s;
                string plan = fireTurnSide == s ? (committed ? "turning onto it" : "planned") : planWhy[s].Length > 0 ? "no plan: " + planWhy[s] : "no plan";
                return $"{side} reload {cannons.ReloadRemaining(side):F1} s, {cannons.FirableCount(side)} guns, " +
                       $"{cannons.LoadedAmmo(side).kind}, last check: {(noShot[s].Length > 0 ? noShot[s] : "-")}, {plan}";
            }
            string job = crewOrders != null && crewOrders.Busy ? $", all hands: {crewOrders.Duty}" : "";
            Debug.Log($"[AI] {name}: no volley for {quiet:F0} s — {mode}, {dist:F0} m, speed {helm.Speed:F1} m/s, " +
                      $"turn rate {helm.TurnRateNow:F1}°/s, sail {helm.SailSet * 100f:F0}%{job} | {Side(0)} | {Side(1)}");
        }

        /// <summary>The battle's gunnery in one line: volleys, how often, from how far, with what chance.</summary>
        float lastUpdateTime;

        void LogSummary(string why)
        {
            if (summaryLogged || !log || target == null && volleys == 0) return;
            summaryLogged = true;
            float span = Mathf.Max(Time.time, lastUpdateTime) - battleStart;   // Time.time may read 0 as Play stops
            Debug.Log($"[AI] {name}: gunnery summary ({why}): {volleys} volleys in {span:F0} s (Port {volleysBySide[0]}, " +
                      $"Starboard {volleysBySide[1]}), every {(volleys > 1 ? sumInterval / (volleys - 1) : 0f):F1} s, " +
                      $"average {sumDist / Mathf.Max(volleys, 1):F0} m, average chance {sumChance / Mathf.Max(volleys, 1) * 100f:F0}%");
            Think($"підсумок стрільби: {volleys} залпів за {span:F0} с (лівий {volleysBySide[0]}, правий {volleysBySide[1]}), " +
                  $"кожні {(volleys > 1 ? sumInterval / (volleys - 1) : 0f):F0} с, в середньому {sumDist / Mathf.Max(volleys, 1):F0} м, " +
                  $"шанс {sumChance / Mathf.Max(volleys, 1) * 100f:F0}%");
        }

        /// <summary>
        /// The shot in the guns is no use now: she is well beyond its reach (and has been for a while), or she is nearly
        /// sunk and it is not round shot — draw it and load what was chosen.
        /// </summary>
        bool ShouldRedraw(AmmoKind loaded)
        {
            float dist = Flat(target.transform.position - transform.position).magnitude;
            bool farOut = dist > range[(int)loaded] * 1.1f && dist <= range[(int)ammo] * 0.95f;
            if (!farOut) outOfReachSince = -1f;
            else if (outOfReachSince < 0f) outOfReachSince = Time.time;
            bool finish = ammo == AmmoKind.Round && target.Damage != null && target.Damage.HullHealth < 0.15f;
            return finish || (farOut && Time.time - outOfReachSince > 4f);
        }

        float outOfReachSince = -1f;

        /// <summary>Where on her to aim, her space: the waterline (round), the rig (chain), the deck (grape).</summary>
        Vector3 AimLocal(AmmoKind kind)
        {
            var h = target.Hull;
            if (h == null) return Vector3.zero;
            float mid = (h.zMin + h.zMax) * 0.5f;
            switch (kind)
            {
                case AmmoKind.Chain:
                    if (!mastTops.TryGetValue(target, out float top))
                    {
                        top = h.deckY + 20f;
                        var zones = target.GetComponent<ShipHitZones>();
                        if (zones != null && zones.Masts.Count > 0)
                        {
                            top = float.MinValue;
                            foreach (var m in zones.Masts) top = Mathf.Max(top, m.top);
                        }
                        mastTops[target] = top;
                    }
                    return new Vector3(h.centerX, h.deckY + 0.5f * (top - h.deckY), mid);
                case AmmoKind.Grape:
                    return new Vector3(h.centerX, h.deckY + 1.2f, mid);
                default:
                    return new Vector3(h.centerX, h.waterlineY + 0.6f, mid);
            }
        }

        /// <summary>No ship of ours near the line of fire.</summary>
        bool LineClear(Vector3 from, Vector3 to)
        {
            Vector3 a = Flat(from), b = Flat(to);
            Vector3 ab = b - a;
            float len2 = Mathf.Max(ab.sqrMagnitude, 1e-4f);
            foreach (var t in ShipTeam.All)
            {
                if (t == null || t == team || t.team != team.team) continue;
                Vector3 c = Flat(t.transform.position);
                float k = Mathf.Clamp01(Vector3.Dot(c - a, ab) / len2);
                float clear = (t.Hull != null ? t.Hull.Length * 0.6f : 25f) + 10f;
                if ((a + ab * k - c).sqrMagnitude < clear * clear) return false;
            }
            return true;
        }

        /// <summary>The live gun nearest the middle of a side (no allocation).</summary>
        Cannon MiddleGun(Broadside side)
        {
            Vector3 fwd = transform.forward;
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                float f = Vector3.Dot(c.pivot.position, fwd);
                lo = Mathf.Min(lo, f); hi = Mathf.Max(hi, f);
            }
            if (lo > hi) return null;
            float mid = 0.5f * (lo + hi), bestD = float.MaxValue;
            Cannon best = null;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                float d = Mathf.Abs(Vector3.Dot(c.pivot.position, fwd) - mid);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        /// <summary>The side of a ship whose guns point most toward a point.</summary>
        static Broadside SideFacing(ShipCannons c, Vector3 point)
        {
            Vector3 port = Vector3.zero, starboard = Vector3.zero, centre = c.transform.position;
            foreach (var g in c.cannons)
            {
                if (g.pivot == null) continue;
                if (g.side == Broadside.Port) port += c.FireLine(g);
                else if (g.side == Broadside.Starboard) starboard += c.FireLine(g);
            }
            Vector3 to = point - centre;
            return Vector3.Dot(to, port) > Vector3.Dot(to, starboard) ? Broadside.Port : Broadside.Starboard;
        }

        // ------------------------------------------------------------------ helpers

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
        static float Heading(Vector3 dir) => Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
        static Vector3 Dir(float heading) => new Vector3(Mathf.Sin(heading * Mathf.Deg2Rad), 0f, Mathf.Cos(heading * Mathf.Deg2Rad));

        static float Gauss()
        {
            float u1 = Mathf.Max(Random.value, 1e-6f), u2 = Random.value;
            return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
        }

        void DrawDebug()
        {
            Vector3 up = Vector3.up * 6f, pos = transform.position + up;
            if (hasHeading) Debug.DrawLine(pos, pos + Dir(desiredHeading) * 120f, Color.yellow);
            if (hasGoal) Debug.DrawLine(pos, Flat(goal) + up, Color.cyan);
            if (target != null) Debug.DrawLine(pos, target.transform.position + up, new Color(1f, 0.3f, 0.2f));
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            var cam = Camera.main;
            if (cam == null) return;
            Vector3 sp = cam.WorldToScreenPoint(transform.position - Vector3.up * 3f);
            if (sp.z <= 0f) return;
            float x = sp.x, y = Screen.height - sp.y;
            // Under the ship's status panel, if it is shown
            if (damage != null && !float.IsNaN(damage.StatusBottom)) y = damage.StatusBottom + 2f;
            if (mode == Mode.Struck)
            {
                struckStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter };
                struckStyle.normal.textColor = new Color(1f, 0.85f, 0.4f);
                GUI.Label(new Rect(x - 150f, y, 300f, 26f), "STRUCK HER COLOURS", struckStyle);
                return;
            }
            if (!showDebug || passive) return;
            style ??= new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.UpperCenter };
            style.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
            string t = target != null ? $" → {target.name} {Flat(target.transform.position - transform.position).magnitude:F0} m" : "";
            GUI.Label(new Rect(x - 200f, y, 400f, 22f), $"{mode} · {ammo}{t}", style);
        }
    }
}
