using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)
using BattleRng = SailingGame.Core.BattleRng;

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
        public enum Mode { Idle, Approach, Broadside, Rake, Evade, Retreat, Struck, Ram, Lure }

        public AIDifficulty difficulty;
        [Tooltip("Does nothing: helm amidships, idle sail (a target dummy at anchor)")]
        public bool passive;
        /// <summary>
        /// The arena's "turn" scenario only (ArenaScenarios, MECHANICS.md M20.13): a heading ordered from outside, put in
        /// place of his tactics' heading just before his ground watch — the helm, the way round, the sail for the turn and
        /// his turn model (LastTurnPlan) stay his. NaN (always in the game) = none.
        /// </summary>
        [System.NonSerialized] public float arenaHeading = float.NaN;
        /// <summary>
        /// The arena's "kite" scenario only (ArenaScenarios, MECHANICS.md M20.13, #133): ship B plays a kiting player — she
        /// keeps this range (m) from her target, broadside on (beam to the line, edging away or in by up to 90° at ±40 m;
        /// all sail inside it, two tiers to + 40 m, one beyond), turns onto a firing heading up to 60° whatever her mode and fires at a chance
        /// of 30% (or her own bar if lower). The game never sets it. NaN (always in the game) = none.
        /// </summary>
        [System.NonSerialized] public float arenaKite = float.NaN;
        /// <summary>
        /// The arena's "circle" scenario only (ArenaScenarios, MECHANICS.md M20.13, #133): ship B plays a circling player —
        /// she keeps her target on her beam (the side it was on at the start) at about this range (m; the beam heading up
        /// to 25° toward or away from it at ±50 m) by her own tracking helm (<see cref="CircleSteer"/>, not his), never
        /// past <see cref="arenaCircleHelm"/>; all sail, no turning onto a firing heading; fires as her side bears at a
        /// chance of 30% (or her own bar if lower). The game never sets it.
        /// NaN (always in the game) = none.
        /// </summary>
        [System.NonSerialized] public float arenaCircle = float.NaN;
        /// <summary>"circle" only: the most helm she puts on, 0..1 (a player circling with partial helm, never hard over).</summary>
        [System.NonSerialized] public float arenaCircleHelm = 1f;
        /// <summary>"circle" only: the way she circles, +1 to starboard, -1 to port; 0 = the side he is on at her first frame.</summary>
        [System.NonSerialized] public int arenaCircleSide;
        /// <summary>
        /// The arena's "steer" scenario only (ArenaScenarios, MECHANICS.md M20.13, #140): a world point he makes for. In
        /// place of his tactics: that point is the goal his heading choice (ChooseHeading) weighs, with no preferred
        /// heading, no volley plan, no held turn and no pull of past positions; his ground watch, his way round and his
        /// helm (Steer) stay his; all sail. x NaN (always in the game) = none.
        /// </summary>
        [System.NonSerialized] public Vector3 arenaGoal = new Vector3(float.NaN, 0f, 0f);
        bool ArenaGoalOn => !float.IsNaN(arenaGoal.x);
        /// <summary>
        /// The arena's "ram" scenario only (ArenaScenarios, M20.13, #140): at his next rethink the ram plan begins as on a
        /// "yes" of his ram decision (the worth threshold, the cooldown and the roll skipped); all after it — the aim,
        /// the plans' review, the cancels — as in the game. Cleared once used. False (always in the game) = none.
        /// </summary>
        [System.NonSerialized] public bool arenaRam;
        /// <summary>The ram plan is on now (read only; the arena's "ram" record).</summary>
        public bool RamPlanOn => ramUntil > Time.time;
        /// <summary>When the ram plan runs out, battle clock (read only; -1 = none or cancelled).</summary>
        public float RamPlanUntil => ramUntil;
        /// <summary>His last look at the ram's aim (Navigate, Ram mode) found it worth nothing: the aim point kept from before (read only).</summary>
        public bool RamAimFrozen { get; private set; }
        /// <summary>Which way he is going round the ground now (M6.13.1): +1 starboard, -1 port, 0 none (read only; the arena's "island").</summary>
        public int DetourSide => escaping ? escapeSign : skirting ? skirtSign : 0;
        /// <summary>His own turn model's seconds for a turn of this many degrees with the helm hard over (read only; the arena's "steer").</summary>
        public float TurnTimeFor(float degrees) => helm != null ? TurnTime(degrees) : 0f;
        /// <summary>#142 (read only; the arena's "steer"): the heading his last choice would have taken with no turn cost
        /// and no hysteresis — where the goal, the wind and the dangers alone put it. NaN before the first.</summary>
        public float ArenaFreeHeading { get; private set; } = float.NaN;
        [Tooltip("Sail kept set while passive or with no enemy, 0..1")]
        [Range(0f, 1f)] public float idleSail = 0f;

        [Header("Navigation")]
        [Tooltip("Collision look-ahead, seconds")]
        public float lookAhead = 8f;
        [Tooltip("Keep at least this many hull lengths from other ships")]
        public float clearance = 1.3f;
        [Tooltip("Islands and shoals (M6.13): weight of the ground ahead in choosing a heading (other ships: 3)")]
        public float shoreWeight = 4f;
        [Tooltip("Steering round the ground (M6.13.1): he leaves the way he holds only for one this much cheaper (cost: shore weight × risk + turn)")]
        public float escapeReplan = 0.6f;
        [Tooltip("His lapses (Captain.ShoreLapse) × this at judgeError 0.12 (Normal), more for a worse level")]
        public float shoreLapseLevel = 1f;
        [Tooltip("A small ship running from a big one (M6.13): pull of headings over water she can't follow into (× Captain.ShoalCunning)")]
        public float refugeWeight = 1.5f;
        [Tooltip("How far he looks for such water, m (× Captain.ShoalCunning)")]
        public float refugeSearch = 1500f;
        [Tooltip("Helm: how far ahead the turn is judged, seconds (eases off before the heading, no swinging past it)")]
        public float helmLead = 2.5f;
        [Tooltip("Helm: degrees off the heading for hard over. 2026-12-11 (v35): 10, a new field — the old helmFullAt was 20 " +
                 "(saved in the scene): a third of every turn was sailed with the helm eased, the last 30° took a third of the time, " +
                 "and turns took 1.4-1.6x what the bot reckoned (MECHANICS.md M6.7.1)")]
        public float helmHardWithin = 10f;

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

        [Header("Captain (MECHANICS.md M6.9): his axes, tricks and habits set every chance and number below")]
        [Tooltip("How much the worth of an action now outweighs his leaning: the odds of his leaning × e^(K·(worth − 0.5)). " +
                 "Lower — more of his character, higher — more reason (MECHANICS.md M6.9.3)")]
        public float decisionSharpness = 6f;
        [Tooltip("A ram is only looked for within this distance, m")]
        public float ramRange = 350f;
        [Tooltip("...and when we can strike her within this many seconds")]
        public float ramTime = 35f;   // v40 (2026-12-12, the user's number): was 45 — run v39c_check: a ram reckoned 10-20 s hit 38%, 30+ s 14% (M16.4)
        [Tooltip("Our speed on the way in at least this, m/s")]
        public float minRamSpeed = 3f;
        [Tooltip("After a ram (or one let go) not another for this long, s")]
        public float ramCooldown = 30f;
        [Header("Plans: risk, commitment, abort (MECHANICS.md M6.10)")]
        [Tooltip("A plan is never dropped for looking poor in its first seconds (only for going badly), s: the worth jumps as the ships turn " +
                 "(2026-12-09: he took up a ram and dropped it 1-3 s later five times in one battle)")]
        public float planCommit = 2f;
        [Tooltip("A plan is going badly when, since it began, we have lost (share of men + share of hull) more than (this + planHurtOver × " +
                 "what he reckoned as a share of the hull) × his nerve 0.7..1.3. 2026-12-09: 4% and 1.5× tripped far too often")]
        public float planHurt = 0.12f;
        [Tooltip("...× the loss he reckoned with when he took the plan up")]
        public float planHurtOver = 2.5f;
        [Tooltip("× the risk he reckons for closing in to grape (v39, 2026-12-11: he took 1.56× the hull he reckoned, MECHANICS.md M6.10)")]
        public float closeInRiskScale = 1.5f;
        [Tooltip("The grossest blunders, never on any level: an action whose fire from her (HP) would take this share of the hull we have left")]
        public float blunderVeto = 0.8f;
        [Tooltip("A feint (false retreat) is only begun this close, m: further off there is nothing to lure her into (2026-12-09)")]
        public float feintMaxRange = 300f;
        [Tooltip("Rig this low (SailPower), he can't run: no retreat, he fights where he lies (2026-12-09)")]
        public float cantRunRig = 0.2f;
        [Tooltip("A ship drawing little (a frigate: only the land's edge stops her) keeps this much more water under her than she needs, m (2026-12-11, M6.13: frigates struck the shore 6x as often as ships of the line)")]
        public float smallShipShoreMargin = 2f;
        [Tooltip("A side loaded longer than this, s, waits for less convergence: convergePatienceDecay of bloom more each second (2026-12-09)")]
        public float convergePatienceAfter = 8f;
        public float convergePatienceDecay = 0.03f;
        [Tooltip("...but never fires on less convergence than this from waiting alone")]
        public float convergePatienceFloor = 0.25f;
        [Tooltip("Running in to ram: HP a ball of her raking broadside takes from us (records 2026-12-08: 7-8.5 HP a hit), MECHANICS.md M16.4")]
        public float ramRakeHPPerBall = 8f;
        [Tooltip("...and the share of her guns that hit our bow on the way in")]
        public float ramRakeHitShare = 0.8f;
        [Tooltip("How strongly a learned position pulls the heading (the goal and the wanted heading weigh ~1)")]
        public float positionWeight = 0.25f;
        [Tooltip("Seconds ahead the position of a heading is judged at")]
        public float positionLookAhead = 10f;

        /// <summary>The captain asked for in the next battle (BattleManager: the menu's choice); null = a random one each battle.</summary>
        [System.NonSerialized] public Captain requested;

        [Header("Debug")]
        [Tooltip("Lines in the Scene view (and the Game view with Gizmos on): heading (yellow), goal (cyan), target (red); a label under the ship")]
        public bool showDebug = true;
        public bool log = true;
        [Tooltip("Every this many seconds in a fight: one [State] line for this ship and one for its target (0 = never)")]
        public float stateLogInterval = 2f;

        public static readonly List<ShipAI> All = new List<ShipAI>();

        public Mode CurrentMode => mode;
        /// <summary>Why he struck (the arena's record, M20.5): "unmanned" or "sinking dismasted" — forced; "water" or "men" — his own limits. "" while he fights.</summary>
        public string StrikeReason { get; private set; } = "";
        public ShipTeam Target => target;
        public ShipTeam Team => team;
        /// <summary>This battle's captain (drawn by ResetBrain, or on the first Start).</summary>
        public Captain Captain => captain;
        Captain captain;
        string captainOrigin = "";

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

        /// <summary>What his gunnery saw on a side the last time it looked, for the battle's replay (MECHANICS.md M11.11): read only.</summary>
        public struct GunSight
        {
            /// <summary>Why the side does not fire (English, as in the log).</summary>
            public string why;
            /// <summary>The numbers below belong to this moment (the shot was worked out), else only <see cref="why"/> does.</summary>
            public bool numbers;
            public float chance, settled, need, full, bloom, wantBloom, bearShare, dist, reach, sinA, lossOk;
            public bool lastChance;
            internal float at;
        }
        readonly GunSight[] sights = new GunSight[2];
        float gunneryAt = -99f;

        /// <summary>The side's last look (<see cref="GunSight"/>).</summary>
        public GunSight Sight(Broadside side)
        {
            var g = sights[(int)side];
            bool looked = Time.time - gunneryAt < 0.2f;
            g.numbers = looked && Time.time - g.at < 0.2f;
            g.why = looked ? noShot[(int)side] : $"not looking: {mode}";
            return g;
        }
        readonly float[] noShotLoggedAt = new float[2];

        // #250: the reasons with numbers in them are for the log and the replay only; each is written at most once a second a
        // side (they were written every frame, the largest garbage of the battle). What he does never reads them
        enum NoFire { FarOff, OutOfReach, LowChance, Swinging, BetterSoon, Count }
        const float WhyEvery = 1f;
        readonly string[] whyText = new string[2 * (int)NoFire.Count];
        readonly float[] whyAt = new float[2 * (int)NoFire.Count];

        /// <summary>The reason's text is a second old or more: time to write it again.</summary>
        bool WhyDue(int s, NoFire why, out int slot)
        {
            slot = s * (int)NoFire.Count + (int)why;
            if (whyText[slot] != null && Time.time >= whyAt[slot] && Time.time - whyAt[slot] < WhyEvery) return false;
            whyAt[slot] = Time.time;
            return true;
        }
        string loggedDutyWhy = "";

        // His character's rolls of this battle and of the moment (MECHANICS.md M6.9)
        float minFightSail = 0.85f;
        bool fightsOn, runsNow, copiesPlayers, readsPositions, crippleOn;
        float crippleRollAt = -1f, fightOnRollAt = -1f;
        // Tricks (M6.9.6): feint, tactical repair, crossing her bow, chase, weather gauge, hitting her while she repairs, mast hunt
        float lureUntil = -1f, lureStart, feintRollAt = -1f, springUntil = -1f;
        float tacRollAt = -1f, tacRepairUntil = -1f, tacStart;
        bool tacRepairing, tacInArc;
        float crossUntil = -1f, crossRollAt = -1f;
        Vector3 crossPoint;
        float chaseUntil = -1f, chaseRollAt = -1f;
        float gaugeUntil = -1f, gaugeRollAt = -1f;
        float hitRepRollAt = -1f;
        int huntMast = -1;
        float huntRollAt = -1f;
        // Habits (M6.9.7) and nerve (M6.9.5)
        float vengeUntil = -1f, mastPanicUntil = -1f, recentLoss;
        /// <summary>M6.9.7: the leaning of the "take revenge" roll (a Vengeful habit, not an axis: one value).</summary>
        const float VengeLean = 0.85f;
        /// <summary>M6.9.7: chain's taste × this while the revenge lasts.</summary>
        const float VengeChainBias = 3f;
        /// <summary>M6.9.7: the revenge ends with his hull under this.</summary>
        const float VengeMinHull = 0.4f;
        int ownFallen;
        readonly float[] lastWorth = new float[3];   // the last draw's worth of each shot (before his taste), for 'close in for grape'
        // What we see of the enemy's handling: the fastest she has swung lately (deg/s, slowly forgotten), and how helpless she is
        float enemyYawPeak = 5f, enemyHelpless;
        float enemyYaw, enemyAccel, herSpeedSeen;   // as seen now: her turn (deg/s, + = to starboard), her gain of way along her bow (m/s², − = braking)
        ShipTeam watched;
        float deferUntil = -1f, deferRollAt = -1f;     // repairs put off until then; next roll
        float blastFleeUntil = -1f;   // running from her magazine about to blow (M3.11)
        float closeUntil = -1f, windowRolledAt = -1f;  // closing in for grape until then; her reload window rolled for
        // A retreat that gets nowhere (the distance not growing over 10 s): stern to her until 60 m further off
        float retreatCheckAt = -1f, retreatCheckDist, retreatStuckDist;
        bool retreatStuck, cantRunNoted;

        void UpdateRetreatProgress(float dist)
        {
            if (retreatStuck)
            {
                if (dist > retreatStuckDist + 60f)
                {
                    retreatStuck = false;
                    Note($"retreat: {dist:F0} m now — away from her", $"відступ: уже {dist:F0} м — відірвався", null);
                }
                return;
            }
            if (retreatCheckAt < 0f) { retreatCheckAt = Time.time + 10f; retreatCheckDist = dist; return; }
            if (Time.time < retreatCheckAt) return;
            if (dist < retreatCheckDist + 10f)
            {
                retreatStuck = true;
                retreatStuckDist = dist;
                Note($"retreat gets nowhere ({retreatCheckDist:F0} → {dist:F0} m in 10 s): stern to her, no turning to fire",
                     $"відступ не вдається ({retreatCheckDist:F0} → {dist:F0} м за 10 с): кормою до нього, без поворотів на залп", null);
            }
            retreatCheckAt = Time.time + 10f;
            retreatCheckDist = dist;
        }
        float shyUntil = -1f, shyRolledAt = -1f;
        float ammoRollAt = -1f;
        AmmoKind rolledAmmo = AmmoKind.Round;
        bool ammoRollNow;   // a side has just fired: the moment to think about the shot (2026-12-10)

        // His moods (Unpredictability, M6.9.5): offsets on the modes' weights and on his range, redrawn every 30-50 s
        float moodUntil = -1f, moodBroadside, moodRake, moodRange = 1f;
        // His temper (M6.9.5): anger 0..1 from the losses just taken, cooling
        float anger, angerAt;
        bool angerNoted;
        /// <summary>His anger now, 0..1 (losses just taken × his temper, cooling).</summary>
        float Anger => Mathf.Clamp01(anger * Mathf.Exp(-(Time.time - angerAt) / Mathf.Max(Cap.TemperCool, 1f)));
        float windBias;               // his mistake (this battle) about how long a turn through the wind takes
        float posPull, copyBlend;     // how much the learned positions pull him, how far he copies the players' range
        [Tooltip("A risk of this share of our whole hull counts as 1 (M6.10; was 300 HP for every ship until 2026-12-10)")]
        public float riskHullShare = 0.45f;
        [Tooltip("Of the enemy broadsides he reckons will come at him during an action, the share that really does (she holds her fire, turns, is busy), from a side he saw fire within its usual reload. Arena, 2026-12-11. MECHANICS.md M6.10.")]
        public float herFireComes = 0.55f;
        [Tooltip("The same from a side silent for two reloads or more, or one that has not fired yet.")]
        public float herFireComesQuiet = 0.22f;
        [Tooltip("Degrees either way of her beam that her guns bear without her turning (the risk of her fire: beyond it she must swing first).")]
        public float herGunArc = 25f;
        [Tooltip("The men her fire takes, on top of the hull's share, in a decision's risk (arena: men 35% of the loss, the hull 65%).")]
        public float riskMen = 0.5f;
        const float TeamSpread = 180f;   // a target already hunted by a ship of ours looks this much further per hunter, m

        // What a hit of each kind of shot does, learned from every hit in the battle (both sides), at full muzzle force:
        // men killed, hull HP, guns dismounted. Starting values from the logged battles of 2026-12-07
        // 2026-12-10: the HP is kept for a hull of toughness 1 (× the target's toughness when learnt, ÷ when used): what
        // was learnt on a frigate held for a three-decker
        /// <summary>His first guess of what a hit at full force does (men, hull HP, guns) by shot, before any is seen: the
        /// numbers before v45 × AmmoType.HitScale (2026-12-13, v45: every hit 20% harder, M1.1).</summary>
        static readonly Vector3[] PerHitSeed =
        {
            new Vector3(0.9f, 12f, 0.1f) * AmmoType.HitScale, new Vector3(0.5f, 2.2f, 0.03f) * AmmoType.HitScale,
            new Vector3(0.4f, 0.4f, 0.01f) * AmmoType.HitScale,
        };
        static readonly Vector3[] perHit = (Vector3[])PerHitSeed.Clone();   // after PerHitSeed: statics start in this order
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
            ShipDamage.HitDone += OnHitTaken;
            CannonballSystem.VolleyLanded += OnVolleyLandedForCalibration;
            BattleRecorder.MoveScored += OnMoveScored;
            if (!learning) { ShipDamage.HitDone += Learn; learning = true; }
        }

        /// <summary>
        /// His leaning toward a move, moved by how it and its opposite have gone in every battle on the project (BotKnowledge's
        /// journal of moves): the better one's average exchange over 20 s, the likelier — by at most his memory
        /// (±5..±15 points), kept within 10..90%. 2026-12-10: only when the battles tell clearly — each needs 12 tries, and
        /// the difference must stand out of its own noise (z = difference / its standard error: nothing under 1, the whole
        /// shift from 3). Before, 5 tries and (difference × 5) gave the full shift from noise alone (58 battles: "close in"
        /// −12.5 ± 6%, "keep the range" −7.1 ± 3.5%). MECHANICS.md M6.9.3.
        /// </summary>
        float Learned(string move, string opposite, float lean)
        {
            var kd = BotKnowledge.Current;
            var a = kd?.Move(move, false);
            var b = kd?.Move(opposite, false);
            if (a == null || b == null || a.count < 12f || b.count < 12f) return lean;
            float va = Mathf.Max(a.sumSq / a.count - a.Mean * a.Mean, 0f) / a.count, vb = Mathf.Max(b.sumSq / b.count - b.Mean * b.Mean, 0f) / b.count;
            float diff = a.Mean - b.Mean, z = Mathf.Abs(diff) / Mathf.Max(Mathf.Sqrt(va + vb), 1e-4f);
            float shift = Mathf.Sign(diff) * Cap.LearnShift * Mathf.InverseLerp(1f, 3f, z);
            return Mathf.Clamp(lean + shift, 0.10f, 0.90f);
        }

        /// <summary>
        /// A decision (MECHANICS.md M6.9.3): his leaning (from his axes, moved by the battles on the project), the worth of
        /// the action now as he sees it (his level's mistake + his unpredictability; a trick × his mastery), his level's
        /// threshold (gate), then the chance — odds of the leaning × e^(K·(seen − 0.5)), 5..95% — and the roll.
        /// Recorded as a move (scored over the next 20 s) when move / noMove are given; shown in the logs and the
        /// captain's journal unless <paramref name="show"/> is false.
        /// </summary>
        /// <summary>A leaning with what it is made of (his axes) and what the action is for: for his journal (M6.9.13).</summary>
        readonly struct Why
        {
            public readonly float lean; public readonly Captain.Term[] mix; public readonly string goal;
            public Why(float lean, Captain.Term[] mix, string goal) { this.lean = lean; this.mix = mix; this.goal = goal; }
        }
        Why For(Act a) => new Why(Cap.Lean(a), Captain.Mix(a), Captain.ActGoal[(int)a]);
        Why For(Trick t) => new Why(Cap.Lean(t), Captain.Mix(t), Captain.TrickNote[(int)t]);

        static string Cap1(string x) => string.IsNullOrEmpty(x) ? x : char.ToUpper(x[0]) + x.Substring(1);

        // ------------------------------------------------------------------ fixes on trial (M20.11)

        /// <summary>
        /// Bot fixes on trial at the arena (PLAN_BotNN.md, section 9): each is switched on per ship, a run hands the ships
        /// random sets and the analysis (section 20) counts what each did. An accepted fix becomes plain code, a rejected one is
        /// deleted with its code: only what is on trial now lives here. New values go at the END (the arena draws one number
        /// per value in this order: a value in the middle shifts every set of the same seed). At most 5–6 at a time.
        /// </summary>
        [System.Flags] public enum Fix
        {
            None = 0,
            // #104: the 11 fixes of the first round accepted 2026-12-13 (M20.11). A new fix goes here, its own bit, at the end.
            // Of the second round (2026-12-13, research on v44_main), accepted (#104, v45_main / v45_fix8): QuietApart,
            // RamReach, VengeRoll, MastHuntAim, ApproachAngle (paired run against v45_main, 400 battles); rejected:
            // GrapeInReach, LevelFreeReach, LineComesRound (M20.11)
            // Gunnery, the user's idea (2026-12-13, #104: far captains win too much): FarSpread, FarDamage, FarMarksman
            // rejected the same day (no clear effect; M20.11)
            // LongGuns (1 << 0, #104) — each shot's distance profile — made the law 2026-12-14 (#143, M1.1, M5.6).
            // #133 (2026-12-14, #144): ReturnFire (1 << 1), SettleOutgunned (1 << 5), PlanClock (1 << 7) accepted — plain code
            // now (M6.12.10, M6.12.11, M6.3); AngleOnlyIfFiring (1 << 2), GrapeOutOfReach (1 << 3) rejected, code removed.
            // #134: RealSea (1 << 4) accepted 2026-12-13 — the game's sea and hulls now (Core.RealSea, MECHANICS.md M8.9).
            // #142 (2026-12-14): HeadingCost (1 << 8) accepted — plain code now (M6.7, ChooseHeading).
            // #114 #127 (Serhii; accepted by the user 2026-12-14, v49): GunLaying (1 << 8), AimCone (1 << 9), HonestFan (1 << 10)
            // — plain code now: the player aims at a point with the broadside's cone (M10.8), the honest fan for both ships (M5.9).
            // #152 (2026-12-14), rejected by the user, code removed — no effect on the fire rate or the wins in the runs:
            // HelmTrack (1 << 6, #133, M6.7.1), SailBrake (1 << 14, M6.7.3), VolleyThenRepair (1 << 15, M6.14.1),
            // FightRepair (1 << 16, M6.14.2), BreakCircle (1 << 17, M6.7.4).
            // #152 (accepted by the user 2026-12-14, v50): ReachStuck (1 << 18) — plain code now: a shot that does not reach
            // her from a side lying toward her is drawn (M6.4).
            // The bits of the values left are kept as they were (PlayerPrefs keep names; the arena draws in value order).
            // #175 (found in the battle replay with the user; accepted by the user 2026-12-15, v55): HullInArc (1 << 19),
            // FireByWorth (1 << 20), HoldForVolley (1 << 21) — plain code now (M6.3).
        }

        /// <summary>
        /// Every value of <see cref="Fix"/> carries one (M20.11): its short Ukrainian name and 1–2 sentences of what it does, for
        /// the settings' section "fixes on trial" (UI/SettingsWindow). A fix without one shows "(без опису)" there and an
        /// error goes to the log at the start.
        /// </summary>
        [System.AttributeUsage(System.AttributeTargets.Field)]
        public sealed class FixNoteAttribute : System.Attribute
        {
            public readonly string name, text;
            public FixNoteAttribute(string name, string text) { this.name = name; this.text = text; }
        }

        static readonly System.Collections.Generic.Dictionary<Fix, FixNoteAttribute> notes = new System.Collections.Generic.Dictionary<Fix, FixNoteAttribute>();

        /// <summary>The fix's note (name, text), or null — then the settings show "(без опису)"; the error is logged once.</summary>
        public static FixNoteAttribute NoteOf(Fix f)
        {
            if (notes.TryGetValue(f, out var note)) return note;
            var field = typeof(Fix).GetField(f.ToString());
            note = field != null ? (FixNoteAttribute)System.Attribute.GetCustomAttribute(field, typeof(FixNoteAttribute)) : null;
            if (note == null || string.IsNullOrWhiteSpace(note.name) || string.IsNullOrWhiteSpace(note.text))
            {
                note = null;
                Debug.LogError($"[AI] the fix on trial {f} has no [FixNote(name, text)]: the settings show it \"(без опису)\" (M20.11)");
            }
            notes[f] = note;
            return note;
        }
        /// <summary>M6.9.8 (FairJudge, accepted 2026-12-13, #104): the chance as he misjudges it — the same mean for every
        /// level. z = Φ(draw) is uniform, so E[(1 − w)·p + w·[z &lt; p]] = (1 − w)·p + w·p = p; the level (σ) sets only how
        /// far a single chance strays. Before: clamp01(worth + N(0, σ)) is lifted near 0 (worth 0.05 seen 0.13 on average at
        /// Easy σ 0.25) and the chance is convex in it, so a poor captain took poor chances more often by rule.</summary>
        static float FairChance(float p, float draw, float sigma)
        {
            float w = Mathf.Min(1f, 2f * sigma);
            float z = Phi(draw);
            return (1f - w) * p + w * (z < p ? 1f : 0f);
        }
        /// <summary>
        /// The bar under which an action is not even considered — one for every level (M6.9.8; LevelGate accepted 2026-12-13,
        /// #104, the user: "the level changes only HOW WELL, not WHAT he decides"). Was his level's AIDifficulty.actThreshold
        /// (Easy 0.1, Normal 0.2, Hard 0.28): ref1 (every 5th of 10 000) — at the same leaning a Hard captain hunted a mast
        /// in 9% of the evaluations, an Easy one in 23% (gate 79% vs 46%). The level acts only through judgeError.
        /// </summary>
        const float ActBar = 0.2f;

        /// <summary>Fixes whose code is in the bot. A name not here is refused by the keys (a run "with" a fix that does nothing
        /// would pass unnoticed) — unless -arenaFixIdle, to test the arena's own machinery.</summary>
        public static readonly Fix Implemented = Fix.None;
        /// <summary>Fixes of the player's own controls and looks (M10.8): the arena has no player, its keys refuse them; the bots never have them.</summary>
        public static readonly Fix PlayerOnly = Fix.None;

        /// <summary>This ship's fixes on trial (the arena sets them before each battle; in the game <see cref="DefaultFixes"/>).
        /// Not serialized on purpose: a scene's value beats the code's (so the tactical repair's risk ×1.4 got lost in v40).</summary>
        [System.NonSerialized] public Fix fixes;
        /// <summary>The game's fixes in this battle: the -botFix A,B key's if given, else those switched on in the settings
        /// (<see cref="ChosenFixes"/>, taken at each battle's start); none at the arena and in the capture runs.</summary>
        public static Fix DefaultFixes;
        /// <summary>The exe was started with a valid -botFix key: it wins over the settings (their toggles are off).</summary>
        public static bool FixesByKey { get; private set; }
        /// <summary>The key's text as given (for the settings to show).</summary>
        public static string FixKeyText { get; private set; }
        /// <summary>The arena or a capture run: the settings' fixes are never read (their numbers must not depend on them).</summary>
        static bool fixPrefsIgnored;
        const string FixPrefsKey = "Settings.FixesOnTrial";
        static Fix chosenFixes;

        /// <summary>
        /// The fixes switched on in the settings (M20.11): kept in PlayerPrefs as names ("HelmTrack,X" — not bits, which shift
        /// when a value is removed; a name no longer on trial, e.g. LongGuns made the law, is dropped), in force from the next battle (<see cref="TakeChosenFixes"/>).
        /// </summary>
        public static Fix ChosenFixes
        {
            get => chosenFixes;
            set
            {
                value &= Implemented;
                if (value == chosenFixes) return;
                chosenFixes = value;
                PlayerPrefs.SetString(FixPrefsKey, value == Fix.None ? "" : FixNames(value).Replace(" ", ""));
                PlayerPrefs.Save();
                Debug.Log($"[AI] settings: fixes on trial from the next battle — {FixNames(value)}");
            }
        }

        /// <summary>At a game battle's start (BattleManager): the settings' fixes become this battle's, unless the key gave them.</summary>
        public static void TakeChosenFixes()
        {
            if (FixesByKey || fixPrefsIgnored) return;
            if (DefaultFixes != chosenFixes) Debug.Log($"[AI] fixes on trial from the settings: {FixNames(chosenFixes)}");
            DefaultFixes = chosenFixes;
        }

        /// <summary>The settings' saved names: unknown ones, and ones with no code, are ignored.</summary>
        static Fix ReadChosenFixes()
        {
            var f = Fix.None;
            foreach (var raw in PlayerPrefs.GetString(FixPrefsKey, "").Split(','))
            {
                string name = raw.Trim();
                if (name.Length > 0 && char.IsLetter(name[0]) && System.Enum.TryParse(name, false, out Fix one) && one != Fix.None
                    && System.Enum.IsDefined(typeof(Fix), one) && (Implemented & one) != 0) f |= one;
            }
            return f;
        }
        bool Has(Fix f) => (fixes & f) != 0;

        /// <summary>The single values of <see cref="Fix"/> in order (the arena draws one number for each).</summary>
        public static Fix[] FixValues()
        {
            var list = new System.Collections.Generic.List<Fix>();
            foreach (Fix f in System.Enum.GetValues(typeof(Fix))) if (f != Fix.None && ((int)f & ((int)f - 1)) == 0) list.Add(f);
            list.Sort((a, b) => ((int)a).CompareTo((int)b));
            return list.ToArray();
        }

        /// <summary>"A,B" → fixes; an unknown name, or one with no code (unless <paramref name="idle"/>) → error, null.</summary>
        public static Fix? ParseFixes(string text, bool idle, out string error)
        {
            error = null;
            var f = Fix.None;
            if (string.IsNullOrWhiteSpace(text)) return f;
            foreach (var raw in text.Split(','))
            {
                string name = raw.Trim();
                if (name.Length == 0) continue;
                if (!System.Enum.TryParse(name, true, out Fix one) || one == Fix.None || !System.Enum.IsDefined(typeof(Fix), one))
                { error = $"no fix called \"{name}\" (on trial: {FixNames(~Fix.None & AllFixes)})"; return null; }
                if (!idle && (Implemented & one) == 0) { error = $"the fix \"{name}\" has no code in the bot yet"; return null; }
                f |= one;
            }
            return f;
        }

        static Fix AllFixes { get { var a = Fix.None; foreach (var f in FixValues()) a |= f; return a; } }

        /// <summary>"FightingSail, TurnLead" or "none".</summary>
        public static string FixNames(Fix f)
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (var v in FixValues()) if ((f & v) != 0) parts.Add(v.ToString());
            return parts.Count > 0 ? string.Join(", ", parts) : "none";
        }

        /// <summary>The game's -botFix key, read once; else the settings' fixes (not at the arena nor in a capture run).</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void ReadBotFix()
        {
            var args = System.Environment.GetCommandLineArgs();
            foreach (var v in FixValues()) if ((Implemented & v) != 0) NoteOf(v);   // a fix with no note: an error at once
            fixPrefsIgnored = System.Array.Exists(args, a => a.StartsWith("-arena") || a.StartsWith("-capture"));
            if (!fixPrefsIgnored) chosenFixes = ReadChosenFixes();
            int i = System.Array.IndexOf(args, "-botFix");
            if (i < 0 || i + 1 >= args.Length) { TakeChosenFixes(); return; }
            var f = ParseFixes(args[i + 1], false, out string error);
            if (f == null) { Debug.LogError("[AI] -botFix: " + error); TakeChosenFixes(); return; }
            DefaultFixes = f.Value;
            FixesByKey = true;
            FixKeyText = args[i + 1];
            Debug.Log($"[AI] -botFix: the game's bots have the fixes on trial {FixNames(DefaultFixes)} (the settings' are not used)");
        }

        /// <summary>Arena only: the chance that a decision with a pair of moves is made by a coin (0 = never). M20.3.</summary>
        public static float ProbeChance;
        /// <summary>A decision was made by the arena's coin: who, and the move taken.</summary>
        public static event System.Action<ShipAI, string> Probed;

        /// <param name="window">Seconds the move is judged over (BattleRecorder.Move): the time the action takes to
        /// show what it is worth — a ram's way in, a feint's lure. 0: the usual 20 s. The same for "yes" and "no".</param>
        bool Decide(string what, string ua, Why why, float worth, string move = null, string noMove = null,
                    Trick? trick = null, string whyUa = "", bool gate = true, bool show = true, float riskHP = 0f, float window = 0f)
        {
            var cap = Cap;
            float lean = why.lean;
            // A trick (2026-12-10): any captain may try it; what he never drilled he seldom reaches for and misjudges the
            // moment for (before, mastery cut the worth itself, and on Hard a trick all but never passed the threshold)
            if (trick.HasValue) lean *= cap.TrickUse(trick.Value);
            float c = move != null && noMove != null ? Learned(move, noMove, lean) : lean;
            float learnt = c - lean;
            // This battle's lessons (M6.11) and his temper: angry, he leans to whatever takes him at her
            if (move != null) { decided.Add(move); c = Remembered(move, c); }
            float heat = Anger;
            if (move != null && HotMoves.Contains(move)) c = Mathf.Min(c + 0.2f * heat, 0.92f);
            // His mistake: his level's; an angry man judges worse (Unpredictability no longer adds to it: it is variety now)
            float sigma = difficulty.judgeError * (1f + 0.6f * heat);
            if (trick.HasValue) sigma *= cap.TrickError(trick.Value);
            // The decision's own streams (M20.12): keyed by the move (stable across runs; `what` carries numbers)
            int site = BattleRng.On ? BattleRng.Key(move ?? ua) : 0;
            float judgeDraw = Gauss(BattleRng.Src.Perception, site);
            float misjudged = Mathf.Clamp01(worth + judgeDraw * sigma);
            float seen = misjudged;
            // The risk (M6.10): what she may do to us meanwhile, as a share of what we are (RiskOf), more when we are
            // already hurt; dreaded by his character, taken off the worth (seen as it is since 2026-12-13, below)
            float risk = RiskOf(riskHP);
            // M6.9.8 (FairJudge, accepted 2026-12-13, #104): the gate and the chance from the true net worth; his level's
            // misjudging only spreads the chance around it, never moves its mean (FairChance). The risk's perception draw
            // is still taken (unused), so the draws stay the same and in the same order (M20.12)
            Gauss(BattleRng.Src.Perception, site);
            float seenRisk = risk;
            float net = Mathf.Clamp01(worth - cap.RiskDread * risk);
            lastNet = net; lastRiskHP = riskHP;
            float mastery = trick.HasValue ? cap.Mastery(trick.Value) : -1f;
            string riskEn = riskHP > 0f ? $", risk {riskHP:F0} HP ({risk:F2}, sees {seenRisk:F2} × dread {cap.RiskDread:F2})" : "";
            string riskUa = riskHP > 0f ? $", ризик −{riskHP:F0} HP ({risk:F2}, бачить {seenRisk:F2} × страх {cap.RiskDread:F2}) → чиста {net:F2}" : "";
            // The grossest blunders, on every level: her fire alone would all but finish us (M6.10)
            if (riskHP > 0f && damage != null && riskHP >= blunderVeto * damage.HullHP)
            {
                if (move != null && noMove != null) BattleRecorder.Move(team, noMove, window);
                BattleRecorder.Decision(team, move, noMove, "veto", false, c, worth, seen, riskHP, risk, seenRisk, cap.RiskDread, net, 0f, window, mastery);
                if (log && show) Debug.Log($"[AI] {name}: VETO {what} — her fire meanwhile −{riskHP:F0} HP of the {damage.HullHP:F0} left: never");
                if (show)
                {
                    Think($"запобіжник — {ua}: його вогонь за цей час −{riskHP:F0} HP із {damage.HullHP:F0}, що лишилось — ніколи");
                    CaptainJournal.Add(this, $"<b>{Cap1(ua)} → ні (запобіжник)</b>\n" +
                                             (why.goal.Length > 0 ? $"Хотів: {why.goal}.\n" : "") +
                                             (whyUa.Length > 0 ? $"Зараз: {whyUa}.\n" : "") +
                                             $"Його вогонь за цей час −{riskHP:F0} HP із {damage.HullHP:F0}, що лишилось: найгрубіша дурниця — не робить ніколи, на будь-якому рівні.",
                                       move != null && noMove != null ? noMove : null, true, false);
                }
                return false;
            }
            // The arena's probe (MECHANICS.md M20.3): now and then a coin decides instead of him, so that actions he would
            // all but never take are tried and scored too. Never in a game with a player (ProbeChance is 0 there)
            bool probe = ProbeChance > 0f && move != null && noMove != null && Roll(BattleRng.Src.Decide, KProbe ^ site) < ProbeChance;
            if (gate && net < ActBar && !probe)
            {
                BattleRecorder.Decision(team, move, noMove, "gate", false, c, worth, seen, riskHP, risk, seenRisk, cap.RiskDread, net, 0f, window, mastery);
                if (log && show) Debug.Log($"[AI] {name}: weighs {what} — worth {worth:F2}, sees {seen:F2}{riskEn} → {net:F2}: under the bar {ActBar:F2}, not even considered");
                return false;
            }
            float odds = c / Mathf.Max(1f - c, 1e-3f) * Mathf.Exp(decisionSharpness * (net - 0.5f));
            float p = Mathf.Clamp(odds / (1f + odds), 0.05f, 0.95f);
            p = FairChance(p, judgeDraw, sigma);
            // what he "saw": the net worth that would give this chance (journal, record, section 22)
            float lc = Mathf.Log(Mathf.Clamp(c, 1e-3f, 0.999f) / Mathf.Max(1f - c, 1e-3f));
            seen = Mathf.Clamp01(0.5f + (Mathf.Log(Mathf.Clamp(p, 1e-3f, 0.999f) / Mathf.Max(1f - p, 1e-3f)) - lc) / decisionSharpness);
            misjudged = seen;
            bool go = RollDecision(site) < p;
            if (probe)
            {
                go = Roll(BattleRng.Src.Decide, KProbeCoin ^ site) < 0.5f;
                Probed?.Invoke(this, go ? move : noMove);
                if (log) Debug.Log($"[AI] {name}: PROBE — {what}: a coin instead of his {p:P0} → {(go ? "YES" : "no")}");
            }
            if (move != null && noMove != null) BattleRecorder.Move(team, go ? move : noMove, window);
            BattleRecorder.Decision(team, move, noMove, probe ? "probe" : "roll", go, c, worth, seen, riskHP, risk, seenRisk, cap.RiskDread, net, p, window, mastery);
            if (!show) return go;
            string line = $"{ua}{(whyUa.Length > 0 ? " (" + whyUa + ")" : "")}: схильність {Pct(c)}, вигідність {worth:F2} (бачить {seen:F2}){riskUa} → шанс {Pct(p)} → {(go ? "ТАК" : "ні")}";
            if (log) Debug.Log($"[AI] {name}: decision — {what}: leaning {c:P0}, worth {worth:F2} (sees {seen:F2}){riskEn} → chance {p:P0} → {(go ? "YES" : "no")}");
            Think("рішення — " + line);
            CaptainJournal.Add(this, JournalText(ua, why, whyUa, go, p, c, lean, learnt, worth, misjudged, seen, trick, riskHP, risk, seenRisk, net),
                               move != null && noMove != null ? (go ? move : noMove) : null, true, go);
            return go;
        }

        /// <summary>
        /// A decision for his journal, in plain words (MECHANICS.md M6.9.13): what he did and the chance; what he wanted
        /// and what he saw; the worth as he saw it (his level's mistake shown when it was large, a trick's mastery); the
        /// risk in HP and in broadsides, how he saw it and how much he dreads it; the net worth, his leaning (and how the
        /// battles on the project moved it); and the tags of his character for and against.
        /// </summary>
        string JournalText(string ua, Why why, string whyUa, bool go, float p, float c, float lean, float learnt, float worth, float misjudged,
                           float seen, Trick? trick, float riskHP, float risk, float seenRisk, float net)
        {
            var cap = Cap;
            var sb = new System.Text.StringBuilder();
            sb.Append($"<b>{Cap1(ua)} → {(go ? "ТАК" : "ні")}</b> (шанс {Pct(p)})\n");
            if (why.goal.Length > 0) sb.Append($"Хотів: {why.goal}.\n");
            if (whyUa.Length > 0) sb.Append($"Зараз: {whyUa}.\n");
            sb.Append($"Вигідність {worth:F2}, побачив {misjudged:F2}");
            float err = misjudged - worth;
            if (Mathf.Abs(err) >= 0.12f)
                sb.Append($" — {(err > 0f ? "переоцінив" : "недооцінив")} на {Mathf.Abs(err):F2} (#рівень {LevelUa}" +
                          (Anger >= 0.4f ? ", #розлючений" : "") +
                          (trick.HasValue && cap.Mastery(trick.Value) < 0.5f ? ", трюк не відпрацьований" : "") + ")");
            if (trick.HasValue) sb.Append($"; трюк: майстерність {cap.Mastery(trick.Value) * 100f:F0}% (береться за нього ×{cap.TrickUse(trick.Value):F2}, помилка оцінки ×{cap.TrickError(trick.Value):F1})");
            sb.Append(".\n");
            if (riskHP > 0f)
                sb.Append($"Ризик: його вогонь за цей час −{riskHP:F0} HP корпусу й люди ≈ {risk:F2} (1 = {riskHullShare * 100f:F0}% нашого корпусу)" +
                          (Losses > 0.05f ? $" (×{1f + Losses:F2}: ми вже побиті)" : "") +
                          $"; побачив {seenRisk:F2}; {cap.DreadTags()} → −{cap.RiskDread * seenRisk:F2}.\n");
            else sb.Append("Ризик: немає — його гармати не дістають або дія безпечна.\n");
            sb.Append($"Чиста оцінка {net:F2}; схильність {Pct(c)}");
            if (Mathf.Abs(learnt) >= 0.005f) sb.Append($" (з них {learnt * 100f:+0;-0} п. — з минулих боїв, #{cap.AxisTag(Axis.Learning)})");
            if (Mathf.Abs(c - lean - learnt) >= 0.01f) sb.Append($" ({(c - lean - learnt) * 100f:+0;-0} п. — уроки цього бою й настрій)");
            sb.Append($" → шанс {Pct(p)}.\n");
            var forIt = new List<string>(); var against = new List<string>();
            if (why.mix != null) cap.Tags(why.mix, forIt, against);
            string pro = forIt.Count > 0 ? string.Join(" ", forIt) : "—", con = against.Count > 0 ? string.Join(" ", against) : "—";
            sb.Append($"Характер: за — {pro}; проти — {con}");
            // Who decided: the character (the leaning far from the middle) or the moment (the net worth far from the middle)
            float character = Mathf.Abs(c - 0.5f), moment = Mathf.Abs(net - 0.5f) * 0.7f;
            sb.Append(character > moment ? ". Вирішив характер." : ". Вирішила ситуація.");
            return sb.ToString();
        }

        string LevelUa => difficulty == null ? "?" : difficulty.name switch { "Easy" => "легкий", "Hard" => "складний", "Normal" => "середній", _ => difficulty.name };

        /// <summary>Something worth knowing in his journal (a trick sprung, a ram home); a move if given (scored over 20 s).</summary>
        void Note(string en, string ua, string move = null)
        {
            if (log) Debug.Log($"[AI] {name}: {en}");
            Think(ua);
            if (move != null) BattleRecorder.Move(team, move);
            CaptainJournal.Add(this, ua, move, false, true);
        }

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
            Mode.Lure => "фальшивий відступ",
            _ => "здався",
        };
        static string Pct(float share) => $"{share * 100f:F0}%";

        /// <summary>
        /// Only what can be seen: how fast her bow has swung lately. The peak is forgotten at 0.12 deg/s every second, so a
        /// ship that could turn but holds her course still counts as able for a while (her speed counts too, below).
        /// </summary>
        void WatchEnemy(float dt)
        {
            bool fresh = target != watched;
            if (fresh) { watched = target; enemyYawPeak = 5f; enemyYaw = enemyAccel = 0f; }
            if (target == null || target.Body == null) return;
            float signed = target.Body.angularVelocity.y * Mathf.Rad2Deg;
            float yaw = Mathf.Abs(signed);
            enemyYawPeak = Mathf.Max(yaw, enemyYawPeak - 0.12f * dt);
            // Her turn and her braking, smoothed over ~0.5 s and ~1 s (the waves jerk both): what his lead reckons with (M6.12.2)
            Vector3 herBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            float way = Vector3.Dot(Flat(target.Velocity), herBow);
            if (fresh || dt <= 1e-4f) herSpeedSeen = way;
            else
            {
                enemyYaw = Mathf.Lerp(enemyYaw, signed, 1f - Mathf.Exp(-dt / 0.5f));
                enemyAccel = Mathf.Lerp(enemyAccel, Mathf.Clamp((way - herSpeedSeen) / dt, -3f, 3f), 1f - Mathf.Exp(-dt / 1f));
                herSpeedSeen = way;
            }
            // Where she was when each of our broadsides came down: did she turn or brake out of it? (M6.12.3)
            if (pendingVolleys.Count > 0)
                foreach (var v in pendingVolleys.Values)
                    if (!v.sampled && v.target == target && Time.time >= v.landAt)
                    {
                        v.sampled = true;
                        v.turned = Mathf.Abs(Mathf.DeltaAngle(v.herHeading, Heading(herBow)));
                        v.slowed = v.herSpeed - way;
                    }
        }

        /// <summary>
        /// Where she will be after <paramref name="t"/> s if she goes on as she is seen to now: along the arc of her turn, with
        /// the way she is gaining or losing (2026-12-10; before: a straight line at her speed, so a ship turning or taking
        /// her sail in as the broadside went was simply somewhere else).
        /// </summary>
        Vector3 LeadOffset(Vector3 vel, float t)
        {
            float v = vel.magnitude;
            if (v < 0.3f || t <= 0f) return vel * Mathf.Max(t, 0f);
            Vector3 fwd = vel / v;
            float a = Mathf.Abs(enemyAccel) > 0.3f ? enemyAccel * 0.7f : 0f;
            float run = a < 0f && v + a * t < 0f ? v * v / (2f * -a) : v * t + 0.5f * a * t * t;
            float turn = Mathf.Abs(enemyYaw) > 0.5f ? Mathf.Clamp(enemyYaw * t, -60f, 60f) * Mathf.Deg2Rad : 0f;
            if (Mathf.Abs(turn) < 0.01f) return fwd * run;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            return fwd * (run * Mathf.Sin(turn) / turn) + right * (run * (1f - Mathf.Cos(turn)) / turn);
        }

        /// <summary>
        /// v40 (2026-12-12, M6.11.2): 0..1, his speed edge for running from her — the best way he makes within 45° of
        /// straight away from her (polar × his rig × the water in him), over hers on that heading, seen the same way as
        /// HerBestSpeed (her rig, the water in her): 0 at 0.95 … 1 at 1.20. A ship that can't chase (helpless): 1.
        /// </summary>
        /// <summary>
        /// M6.11.2 (RunByCharacter, accepted 2026-12-13; the user: "run less often, and by character"). While he is losing:
        /// a gate — he can get away (his best way off her ≥ runEdgeRatio × hers, or she can't chase) and has the rig to run
        /// (cantRunRig) — only says there is a reason to think of it (recorded once a losing spell); then a roll, the leaning
        /// alone: 15% … 85% by the more of his fear and his battle sense (runLeanFrom → runLeanTo), held RollHold(60 s),
        /// rolled again sooner only when he is 15% further down. ref1: the gate (no speed edge) was 77% of the evaluations
        /// and was written every 8-20 s; a brave dullard was weighed only when hopeless and then ran in 61%; a "no" was rolled
        /// again every 8-20 s — 46% of those who ran had a leaning under 0.3.
        /// </summary>
        void RunRoll(float ourDown, float herDown, float tradeNow, float flood, bool sparesMen, float power)
        {
            var cap = Cap;
            float edge = RunEdge(out float vOurs, out float vHers);
            bool canGet = edge >= 1f || vOurs >= runEdgeRatio * Mathf.Max(vHers, 0.1f);
            // How bad it is (the old path's worth of running, without the speed edge — that is the gate above): under the
            // bar (ActBar, the same for every level) it is not a reason to think of running
            float e = Mathf.Clamp01(1.6f * (ourDown - herDown) + 0.8f * (0.45f - (tradeNow >= 0f ? tradeNow : 0.5f)) + (flood > cap.StrikeFlood * 0.75f ? 0.2f : 0f) + (sparesMen ? 0.2f : 0f));
            bool deep = ourDown >= runDownMin && ourDown - herDown >= runLeadMin;
            if (!canGet || power < cantRunRig || !deep || e < ActBar)
            {
                runRollAt = -1f;
                if (!runGateNoted)
                {
                    runGateNoted = true;
                    string why = !deep ? $"not deep enough (wants {runDownMin * 100f:F0}% down and {runLeadMin * 100f:F0}% worse than she is)"
                               : e < ActBar ? $"worth {e:F2} under the bar {ActBar:F2}"
                               : $"can't get away (ours {vOurs:F1} m/s, his {vHers:F1}, wants ×{runEdgeRatio:F2}; rig {power * 100f:F0}%)";
                    BattleRecorder.Decision(team, "AI: run", "AI: fight on", "gate", false, RunLean, e, e, 0f, 0f, 0f, cap.RiskDread, e, 0f, 40f, -1f);
                    if (log) Debug.Log($"[AI] {name}: run roll — losing ({ourDown * 100f:F0}% down, she {herDown * 100f:F0}%), {why}: fights on");
                    Think($"програє ({ourDown * 100f:F0}% проти {herDown * 100f:F0}%), але тікати не думає — б'ється далі");
                }
                return;
            }
            runGateNoted = false;
            if (Time.time < runRollAt && ourDown < runDownAtRoll + 0.15f) return;
            runRollAt = Time.time + cap.RollHold(60f);
            runDownAtRoll = ourDown;
            float lean = RunLean;
            bool go = RollDecision(KRunRoll) < lean;
            BattleRecorder.Move(team, go ? "AI: run" : "AI: fight on", 40f);
            BattleRecorder.Decision(team, "AI: run", "AI: fight on", "roll", go, lean, e, e, 0f, 0f, 0f, cap.RiskDread, e, lean, 40f, -1f);
            if (log) Debug.Log($"[AI] {name}: decision — runs from a fight he is losing (we are {ourDown * 100f:F0}% of the way down, she {herDown * 100f:F0}%, " +
                               $"ours {vOurs:F1} m/s, his {vHers:F1}): leaning {lean:P0} → {(go ? "YES" : "no")}, held {runRollAt - Time.time:F0} s");
            Think($"рішення — вийти з бою, який програє (ми побиті на {ourDown * 100f:F0}%, він — на {herDown * 100f:F0}%): схильність {Pct(lean)} → {(go ? "ТАК" : "ні")}");
            CaptainJournal.Add(this, $"<b>Вийти з бою, який програє → {(go ? "ТАК" : "ні")}</b> (шанс {Pct(lean)})\n" +
                                     $"Зараз: ми побиті на {ourDown * 100f:F0}%, він — на {herDown * 100f:F0}%; наш хід геть від нього {vOurs:F1} м/с, його {vHers:F1} м/с.\n" +
                                     $"Вирішує характер: страх {cap.Fear:F2}, тямущість {cap.BattleSense:F2} → схильність {Pct(lean)}; рішення тримається {runRollAt - Time.time:F0} с.",
                               go ? "AI: run" : "AI: fight on", true, go);
            runsNow = go;
            if (go) fightOnRollAt = Time.time + cap.RetreatEvery;   // running: the speed edge is looked at again then, as before
        }
        /// <summary>M6.11.2: his leaning to run, 15% (neither fearful nor quick) … 85%.</summary>
        float RunLean => Captain.LeanOfMix(Mathf.InverseLerp(runLeanFrom, runLeanTo, Mathf.Max(Cap.Fear, Cap.BattleSense)));
        const float runEdgeRatio = 1.10f;              // M6.11.2: his way off her at least this × hers to think of running (was 1.05)
        const float runDownMin = 0.55f, runLeadMin = 0.25f;   // M6.11.2: at least this far down, and this much worse off than she is
        const float runLeanFrom = 0.5f, runLeanTo = 0.9f;   // M6.11.2: max(fear, battle sense) at 15% … at 85%
        float runRollAt = -1f, runDownAtRoll;
        bool runGateNoted;

        float RunEdge(out float ours, out float hers)
        {
            ours = hers = 0f;
            var wind = WindSystem.Instance;
            var h = target != null ? target.Helm : null;
            if (wind == null || h == null) return 1f;
            Vector3 away = Flat(transform.position - target.transform.position);
            away = away.sqrMagnitude > 1f ? away.normalized : helm.Bow;
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float water = damage != null ? 1f - 0.45f * damage.Flooding : 1f;
            float herPower = target.Damage != null ? Mathf.Max(target.Damage.SailPower, 0.05f) : 1f;
            float herWater = target.Damage != null ? 1f - 0.45f * target.Damage.Flooding : 1f;
            for (float a = -45f; a <= 45f; a += 15f)
            {
                Vector3 d = Quaternion.AngleAxis(a, Vector3.up) * away;
                float v = helm.PolarSpeed(wind.TrueWindAngle(d), wind.Speed) * power * water;
                if (v > ours) { ours = v; hers = h.PolarSpeed(wind.TrueWindAngle(d), wind.Speed) * herPower * herWater; }
            }
            if (enemyHelpless > 0.5f) return 1f;
            return Mathf.InverseLerp(0.95f, 1.2f, ours / Mathf.Max(hers, 0.1f));
        }

        /// <summary>The way she could make on her heading with the rig she has left (what is seen: wind, masts, sails, water in her).</summary>
        float HerBestSpeed()
        {
            var wind = WindSystem.Instance;
            var h = target != null ? target.Helm : null;
            if (wind == null || h == null) return 99f;
            float power = target.Damage != null ? Mathf.Max(target.Damage.SailPower, 0.05f) : 1f;
            float water = target.Damage != null ? 1f - 0.45f * target.Damage.Flooding : 1f;
            return h.PolarSpeed(wind.TrueWindAngle(h.Bow), wind.Speed) * power * water;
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
            // Helpless is one who can't, not one who doesn't (2026-12-10: at the start of a battle, before she had got
            // under way, and when she took her sail in to steady her guns, he went for the "cripple's" stern under two
            // loaded broadsides): the way she could make on this heading with her rig — 3 m/s or less counts in full,
            // 6 m/s or more not at all
            float cant = Mathf.InverseLerp(6f, 3f, HerBestSpeed());
            // 2026-12-10 (M3.12): her rudder shot away is seen — she circles, or answers the helm slowly
            float rudderGone = target.Damage != null ? 1f - target.Damage.RudderHealth : 0f;
            return Mathf.Clamp01(slow * (0.55f + 0.45f * sluggish) * cant + (fallen > 0 ? 0.2f : 0f) + 0.5f * rudderGone + HerAground());
        }

        static readonly HashSet<ShipTeam> aground = new HashSet<ShipTeam>();
        static ShipAI() { ShipCollisions.Shoal += e => { if (e.ship == null) return; if (e.on) aground.Add(e.ship); else aground.Remove(e.ship); }; }
        bool herAgroundSeen;

        /// <summary>
        /// 2026-12-11 (the user, M6.13): she sits on a shoal and hardly moves (under 3 m/s) — to a captain with the wit
        /// for it (Captain.AgroundWit: seamanship, manoeuvre, mind) she is helpless, 0.45..0.9: he takes station off her
        /// bow or stern, where his guns bear and hers don't (the cripple's dead arc). Others fight on as before.
        /// </summary>
        bool WaterFor(Vector3 point)
        {
            var map = SailingGame.World.IslandMap.Instance;
            var col = ShipCollisions.Instance;
            if (map == null || map.Map == null || col == null || hull == null) return true;
            return !map.NavGroundAt(point, out float g) || col.SafeDepth(hull) + Cap.ShoreMargin + g <= 0f;
        }

        float HerAground()
        {
            bool on = target != null && aground.Contains(target) && Mathf.Abs(target.Helm != null ? target.Helm.Speed : 0f) < 3f;
            float wit = Cap.AgroundWit;
            if (on && !herAgroundSeen && wit > 0f)
            {
                crippleRollAt = -1f;   // reckon the dead arc now
                if (log) Debug.Log($"[AI] {name}: {target.name} is aground — goes for the end where her guns don't bear (wit {wit * 100f:F0}%)");
                Think($"ворог сів на мілину — заходить з носа чи корми, куди його гармати не дістають");
            }
            herAgroundSeen = on;
            return on && wit > 0f ? Mathf.Lerp(0.45f, 0.9f, wit) : 0f;
        }

        /// <summary>
        /// The captain of this battle: the one asked for (the menu's choice), else a new random one (CaptainLibrary.Random,
        /// for this battle only). Everything he does differently follows from his axes, tricks and habits (MECHANICS.md M6.9).
        /// </summary>
        void ChooseCaptain()
        {
            captain = requested != null ? requested : CaptainLibrary.Random();
            captainOrigin = requested == null ? "випадковий" : requested.generated ? "згенерований" : "обраний";
            var c = captain;
            if (log)
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < Captain.AxisCount; i++) sb.Append($"{Captain.AxisKey[i]} {c.axes[i]:F2}, ");
                Debug.Log($"[AI] {name}: captain — {c.name} ({(requested == null ? "random" : requested.generated ? "generated" : "chosen")}): {sb}" +
                          $"tricks: {c.TricksText()}; habits: {c.HabitsText()}; range x{c.RangeScale:F2}, holds fire x{c.HoldFire:F2}, " +
                          $"runs at water {Pct(c.RetreatFlood)} / men {Pct(c.RetreatCrew)} / rig {Pct(c.RetreatRig)}, repairs at water {Pct(c.RepairFlood)}");
            }
            Think($"капітан — {c.name} ({captainOrigin}): {c.Sketch()}; вміння: {c.TricksText()}; звички: {c.HabitsText()}");
            CaptainJournal.Add(this, $"капітан {c.name} ({captainOrigin}): {c.Sketch()}", null, false, true);
        }

        /// <summary>His character (a default captain if none yet: the first saved, or an even one).</summary>
        Captain Cap => captain ??= requested ?? (CaptainLibrary.All.Count > 0 ? CaptainLibrary.All[0] : new Captain());

        /// <summary>The once-a-battle rolls (no move to score: they last the whole battle) and every trick and habit reset.</summary>
        void RollCharacter()
        {
            var c = Cap;
            // 2026-12-10: seamanship and learning are a measure now, not a coin thrown once a battle (a captain who "lives
            // by the wind" ignored it in 15% of his battles)
            ForgetBattle();
            minFightSail = c.MinFightSail;
            posPull = c.PositionPull; readsPositions = posPull > 0.05f;
            copyBlend = c.CopyBlend; copiesPlayers = copyBlend > 0.05f;
            windBias = Mathf.Clamp(Gauss(BattleRng.Src.Mood, KWindBias) * c.WindMisjudge, -0.6f, 0.6f);
            readsWind = true;
            StrikeReason = "";
            anger = 0f; angerNoted = false; moodUntil = -1f; moodBroadside = moodRake = 0f; moodRange = 1f; ammoRollNow = false;
            if (log) Debug.Log($"[AI] {name}: character — least sail in a fight {minFightSail * 100f:F0}%, misjudges a turn through the wind by {windBias * 100f:+0;-0}%, " +
                               $"learned positions pull x{posPull:F2}, copies the players' range x{copyBlend:F2}, answers the enemy's habits after {c.CounterNeeds} (0 = never)");
            fightsOn = runsNow = crippleOn = false;
            crippleRollAt = fightOnRollAt = openFirstRollAt = rigExploitRollAt = holdTillInRollAt = -1f;
            openFirst = rigExploit = holdTillIn = holdDeadArc = false;
            blastFleeUntil = -1f;
            deferUntil = deferRollAt = closeUntil = windowRolledAt = shyUntil = shyRolledAt = ammoRollAt = -1f;
            ramUntil = ramRolledAt = -1f;
            turnSign = 0;
            loggedFightOn = false;
            lureUntil = feintRollAt = springUntil = -1f;
            tacRollAt = tacRepairUntil = -1f; tacRepairing = false;
            crossUntil = crossRollAt = chaseUntil = chaseRollAt = gaugeUntil = gaugeRollAt = hitRepRollAt = huntRollAt = -1f;
            stallPlanUntil = -1f; stalls = 0; settleOut = false; settleRollAt = settleSlowSince = -1f; trimRollAt = -1f; System.Array.Clear(bestReach, 0, 3); rangeChance = 1f;
            huntMast = -1;
            ramReachNotedAt = -99f;   // fixes' logs (#104)
            vengeUntil = mastPanicUntil = -1f; recentLoss = 0f;
            recentLossAt = lastDealtAt = -1f; chasePress = reEngage = grapeNearOn = false;   // v39
            chasePressRollAt = reEngageRollAt = grapeNearRollAt = -1f;
            foreach (var pl in plans) pl.on = false;
            lossTotal = 0f; firstBloodAt = -1f;
            ownFallen = damage != null ? damage.FallenMasts : 0;
        }

        /// <summary>
        /// What a hit of this shot does at this distance: from every battle on the project if there are 20 hits there to
        /// go on (blended in by how many), else what this battle has shown, times the force left.
        /// </summary>
        Vector3 PerHitAt(int k, float dist, float force)
        {
            Vector3 tune = HitTune(k);   // #117: learnt at ×1, used with the knobs
            Vector3 mine = Vector3.Scale(perHit[k], tune) * force;
            if (target != null && target.Damage != null) mine.y /= Mathf.Max(target.Damage.hullToughness, 0.5f);
            var kd = BotKnowledge.Current;
            if (kd == null || kd.hitSum == null || kd.hitSum.Length < 3 * BotKnowledge.Bins * 4) return mine;
            int j = (k * BotKnowledge.Bins + BotKnowledge.BinOf(dist)) * 4;
            float hits = kd.hitSum[j];
            if (hits < 20f) return mine;
            var known = new Vector3(kd.hitSum[j + 1], kd.hitSum[j + 2], kd.hitSum[j + 3]) / hits;
            known = Vector3.Scale(known, tune);
            return Vector3.Lerp(mine, known, Mathf.Clamp01(hits / 200f));
        }

        /// <summary>The knobs' part (#117, CombatTune) of what a hit does: men, hull HP, guns; (1, 1, 1) in the game as it is.</summary>
        static Vector3 HitTune(int k)
        {
            float d = AmmoType.DamageTune((AmmoKind)k);
            return new Vector3(d * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.CrewKills), d, d / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Guns));
        }

        /// <summary>Every hit of any ship: what that kind of shot did, scaled back to full muzzle force (a slow average).</summary>
        static void Learn(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (h.ammo == null) return;
            int k = (int)h.ammo.kind;
            if (k < 0 || k >= perHit.Length) return;
            h.ammo.HitForces(h.velocity, CannonballSystem.Flown(h), out float force, out _);   // by the distance flown (M1.1)
            var seen = new Vector3(crew, hp * (ship != null ? Mathf.Max(ship.hullToughness, 0.5f) : 1f), guns) / force;
            Vector3 tune = HitTune(k);
            if (tune.x <= 0f) { seen.x = perHit[k].x; tune.x = 1f; }   // no men killed at all by the knob: nothing to learn
            perHit[k] = Vector3.Lerp(perHit[k], new Vector3(seen.x / tune.x, seen.y / tune.y, seen.z / tune.z), 0.01f);
        }
        void OnDisable()
        {
            ShipCannons.VolleyFired -= OnVolleyFired;
            ShipDamage.HitDone -= OnHitForCalibration;
            ShipDamage.HitDone -= OnHitTaken;
            CannonballSystem.VolleyLanded -= OnVolleyLandedForCalibration;
            BattleRecorder.MoveScored -= OnMoveScored;
            All.Remove(this);
            HideHud();
            LogSummary("disabled");
        }

        void Start()
        {
            SeedFromKnowledge();
            if (captain == null) { ChooseCaptain(); RollCharacter(); }   // a battle (ResetBrain) has not drawn one yet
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
            worthDrawn[0] = worthDrawn[1] = false; worthAt[0] = worthAt[1] = -1f; hullShiftAt[0] = hullShiftAt[1] = -1f; holdTurnUntil = holdTurnNext = -1f;
            rangeTime = float.NegativeInfinity;
            mastTops.Clear();
            LogSummary("new battle");
            if (!ArenaRunner.On) fixes = DefaultFixes & ~PlayerOnly;   // the arena sets each ship's before the battle
            if (fixes != Fix.None) Debug.Log($"[AI] {name}: fixes on trial — {FixNames(fixes)}");
            ChooseCaptain();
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
            ForgetLastBattle();
        }

        /// <summary>
        /// What the last battle left behind on this ship (issue 96, 2026-12-12: ships are reused between arena battles, the
        /// next one starts seconds after; these carried over — a way round ground long gone, a retreat "stuck", a false
        /// approach stall measured against the old distance, broadsides of the last battle still waiting to land).
        /// </summary>
        void ForgetLastBattle()
        {
            // With the arena's roll seed (M20.12) a battle must not depend on the battles the copy played before: the
            // accuracy he learnt this session and the damage a hit does start again from the project's knowledge
            if (BattleRng.On)
            {
                seededFor = null;
                SeedFromKnowledge();
                for (int k = 0; k < perHit.Length; k++) perHit[k] = PerHitSeed[k];
            }
            retreatCheckAt = -1f; retreatStuck = cantRunNoted = false;
            escaping = false; escapeClearSince = -1f; escapeSince = escapeNotedAt = -99f; escapeSign = 0; escapeSail = 1f; skirting = false; skirtSign = 0; skirtNotedAt = -99f; skirtBowSince = -1f; offGroundNotedAt = -99f; offGroundUntil = -99f;
            shoreSailCap = 1f; shoreAhead = false; shoreLapseUntil = shoreRollAt = -99f;
            refugeFound = false; refugeSearchedAt = -99f;
            approachCheckAt = approachStallUntil = -1f;
            approachAngled = false; approachAngleNoted = -1f;
            closingSmooth = 0f; closingSmoothAt = -1f;   // #133
            returnFireOn = false; returnFireLogAt = -99f;
            planFireAt = -1f; planFireSide = -1; planClockLogAt = -99f;   // #133 (PlanClock)
            mastDownUntil = -99f; herFallenSeen = 0;
            outOfReachSince = -1f; reachStuckSince[0] = reachStuckSince[1] = -1f;
            headingHeldUntil = -1f; turnSailPick = turnSailUntil = -1f; stationFarUntil = -1f; stationFar = false;
            choiceHeld = choiceNote = float.NaN; choiceAt = choiceLogAt = -99f;   // #142 (HeadingCost)
            fireNoticed = -1f;
            for (int i = 0; i < layHint.Length; i++) layHint[i] = float.NaN;
            foreach (var id in pendingVolleys.Keys) volleyOwner.Remove(id);
            pendingVolleys.Clear();
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("AI");
            lastUpdateTime = Time.time;
            using (var p0 = SailingGame.Core.PerfTimer.Measure("AI.Watch")) WatchEnemy(Time.deltaTime);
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
                nextThink = Time.time + difficulty.reassessInterval * Cap.ThinkScale * RollRange(BattleRng.Src.Think, 0.85f, 1.15f, KThink);
                using (var p1 = SailingGame.Core.PerfTimer.Measure("AI.Think")) Think();
                if (mode == Mode.Struck) return;
            }
            if (Time.time >= nextNav)
            {
                // his course is worked out every 0.25 s × his ThinkScale, 0.16 .. 0.45 s (v39: a dull mind turns late; was 0.25)
                nextNav = Time.time + Mathf.Clamp(0.25f * Cap.ThinkScale, 0.16f, 0.45f);
                using (var p2 = SailingGame.Core.PerfTimer.Measure("AI.Navigate")) Navigate(wind);
            }
            using (var p3 = SailingGame.Core.PerfTimer.Measure("AI.Steer")) Steer();
            helm.SailOrder = sailOrder;
            TrimYards();
            using (var p4 = SailingGame.Core.PerfTimer.Measure("AI.Gunnery")) Gunnery();
            using (var p5 = SailingGame.Core.PerfTimer.Measure("AI.Log")) LogStates();
            if (showDebug) using (var p6 = SailingGame.Core.PerfTimer.Measure("AI.Debug")) DrawDebug();
        }

        /// <summary>Seconds his turn model gives the turn he is steering now, the way he goes (no seamanship error): for the arena's turn record.</summary>
        public float LastTurnPlan { get; private set; }
        /// <summary>The degrees that plan was for (v41): the heading wanted moves on as she turns, the turn made is often longer.</summary>
        public float LastTurnPlanDeg { get; private set; }
        /// <summary>The heading he wants now (after the tactic, the volley and the ground watch) — ManoeuvreWatch counts its jumps in a turn (#104).</summary>
        public float WantedHeading => desiredHeading;
        /// <summary>The side he is turning onto a firing heading for now (0 port, 1 starboard), -1 none — the arena's "circle" (#133).</summary>
        public int VolleyTurnSide => committed ? fireTurnSide : -1;

        float trimRollAt = -1f;
        bool trimSloppy;

        /// <summary>
        /// His crew at the braces (M7.6; the user, 2026-12-11): how quick — a manner, smooth by the Manoeuvre axis (×0.5 …
        /// ×1.5 of the brace speed); how carefully — a roll held RollHold(30 s), 15…85% by (1 − Manoeuvre), that this
        /// time the yards are left short of the wind (14° … 3°); and a poor hand (Manoeuvre under 0.35) never gets them
        /// quite right (up to 8° more), even on a steady course. Axis 0: ~22° off, −11% speed; 0.5: 8°, −1.5%.
        /// </summary>
        void TrimYards()
        {
            var sails = helm.Sails;
            if (sails == null) return;
            float m = Cap[Axis.Manoeuvre];
            sails.BraceSpeedScale = Mathf.Lerp(0.5f, 1.5f, m);
            if (Time.time > trimRollAt)
            {
                trimRollAt = Time.time + Cap.RollHold(30f);
                bool was = trimSloppy;
                trimSloppy = RollDecision(KTrim) < Captain.LeanOfMix(1f - m);
                if (log && trimSloppy != was) Debug.Log($"[AI] {name}: the yards — {(trimSloppy ? "left short of the wind" : "braced right round")} (Manoeuvre {m * 100f:F0}%)");
                if (trimSloppy != was) Think(trimSloppy ? "команда недобрасопила реї — корабель іде трохи повільніше" : "реї добрасопили як слід");
            }
            sails.TrimSlack = (trimSloppy ? Mathf.Lerp(14f, 3f, m) : 0f) + Mathf.Max(0f, 0.35f - m) / 0.35f * 8f;
        }

        bool Repaired => damage == null || (damage.Crew >= damage.crewMax && damage.Flooding < 0.02f && damage.SailPower > 0.99f);

        // ------------------------------------------------------------------ the short memory of this battle (MECHANICS.md M6.11)
        // Nothing here outlives the battle. Three things: what his own moves cost or paid (he does not walk into the
        // same thing twice — by his memory), what the enemy keeps doing (he answers it — by his cunning), and what he has
        // seen of her guns (when each side fired, with what, how many — instead of reading her reload off her).

        class Lesson { public float burns, wins, at, lastBurn = -99f; }
        readonly Dictionary<string, Lesson> lessons = new Dictionary<string, Lesson>();
        readonly HashSet<string> decided = new HashSet<string>();
        static readonly HashSet<string> HotMoves = new HashSet<string> { "AI: close in", "AI: ram", "AI: chase", "AI: fight on", "AI: cross her bow", "AI: hit the repairer" };
        // What she does: her broadsides at us by shot and from how far; the times she raked us or ran into us; what we did to her
        readonly int[] herVolleysByKind = new int[3];
        int herVolleys, rakedUs, rammedUs, rakeVolley, rakeBalls;
        float herVolleyDistSum, herFarthestVolley, dealtTotal, lastBlowSeen = float.NegativeInfinity;
        float answerAt = -1f, memRange = 1f, memRangeFloor, guardNotedAt = -99f;
        string answerKey = "";
        bool guardOblique, fireRangeNoted, ramGuard;
        // #133 (ReturnFire): her fire at us from beyond his far-approach range (farEdge): the last hit, her balls fired from
        // there and how many of them hit (each ball once): ReturnFire and SettleOutgunned (accepted 2026-12-14, #144)
        float herFarHitAt = -1f, herFarHitDist, herFarBalls, farEdge = float.MaxValue, herHitAt = -1f;
        readonly HashSet<long> herFarBallsHit = new HashSet<long>();

        class SeenSide { public float firedAt = -1f, readyAt; public int guns, kind; }
        readonly Dictionary<ShipCannons, SeenSide[]> seenGuns = new Dictionary<ShipCannons, SeenSide[]>();

        void ForgetBattle()
        {
            lessons.Clear(); decided.Clear(); seenGuns.Clear();
            System.Array.Clear(herVolleysByKind, 0, herVolleysByKind.Length);
            herVolleys = rakedUs = rammedUs = rakeBalls = 0; rakeVolley = -1;
            herVolleyDistSum = herFarthestVolley = dealtTotal = 0f;
            lastBlowSeen = Time.time;
            answerAt = -1f; memRange = 1f; memRangeFloor = 0f; guardNotedAt = -99f; answerKey = "";
            guardOblique = fireRangeNoted = ramGuard = false;
            firstBloodAt = -1f; dodges = 0; dodgeGuard = false; pressNotedAt = -99f;
            herFarHitAt = herHitAt = -1f; herFarHitDist = herFarBalls = 0f; farEdge = float.MaxValue; herFarBallsHit.Clear();   // #133
        }

        void Remember(string en, string ua)
        {
            if (log) Debug.Log($"[AI] {name}: memory — {en}");
            Think("пам'ять — " + ua);
            CaptainJournal.Add(this, $"<b>Пам'ять бою</b>\n{Cap1(ua)}.", null, false, true);
        }

        SeenSide Seen(ShipCannons c, Broadside side)
        {
            if (!seenGuns.TryGetValue(c, out var s)) seenGuns[c] = s = new[] { new SeenSide(), new SeenSide() };
            return s[side == Broadside.Starboard ? 1 : 0];
        }

        /// <summary>
        /// Seconds until a side of hers is loaded, as he reckons it: from when he saw it fire, the usual reload of her
        /// class for the shot it fired, misjudged by his level (drawn when it fired). A side that has not fired yet is
        /// loaded (the guns are silent the first 4 s of a battle, M11.5). All hands at the pumps, the water in her
        /// hold — he does not know of; he sees only that she is slow (SeenSilence).
        /// </summary>
        float SeenWait(ShipCannons c, Broadside side)
        {
            var s = Seen(c, side);
            if (s.firedAt < 0f) return Mathf.Max(0f, 4f - (Time.time - battleStart));
            return Mathf.Max(0f, s.readyAt - Time.time);
        }

        /// <summary>Her guns on a side: as many as fired in its last broadside; before the first, what her class mounts; none once the side is plainly dead.</summary>
        int SeenGuns(ShipCannons c, Broadside side)
        {
            if (c.FirableCount(side) == 0) return 0;   // every port empty or under water: that much anyone sees
            var s = Seen(c, side);
            return s.firedAt >= 0f ? Mathf.Max(s.guns, 1) : c.GunCount(side);
        }

        /// <summary>The shot he takes her side to hold: what it fired last (round before its first broadside).</summary>
        AmmoType SeenShot(ShipCannons c, Broadside side)
        {
            var s = Seen(c, side);
            return c.Ammo(s.firedAt >= 0f ? s.kind : 0);
        }

        /// <summary>× her usual reload that her side has been silent, with us in its reach and near its beam (0 = can't tell).</summary>
        float SeenSilence(ShipCannons c, Broadside side, float dist)
        {
            var s = Seen(c, side);
            if (s.firedAt < 0f || target == null) return 0f;
            var shot = c.Ammo(s.kind);
            if (dist > c.Reach(shot) * 0.9f) return 0f;
            Vector3 herBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            float off = Vector3.Angle(herBow, Flat(transform.position - target.transform.position));
            if (Mathf.Abs(off - 90f) > 25f) return 0f;   // her guns do not bear: silence tells nothing
            return (Time.time - s.firedAt) / Mathf.Max(c.ReloadTime * Mathf.Max(shot.reloadMultiplier, 0.1f), 1f);
        }

        /// <summary>A broadside of another ship, seen: that side is empty now; and if it is our enemy's at us — her habits.</summary>
        void SeeVolley(ShipCannons who, Broadside side, int guns, AmmoType a)
        {
            if (who == null || a == null || side == Broadside.Other) return;
            var s = Seen(who, side);
            s.firedAt = Time.time; s.guns = guns; s.kind = Mathf.Clamp((int)a.kind, 0, 2);
            s.readyAt = Time.time + who.ReloadTime * Mathf.Max(a.reloadMultiplier, 0.1f) * Mathf.Clamp(1f + Gauss(BattleRng.Src.Perception, KHerReload) * difficulty.judgeError, 0.5f, 1.6f);
            if (target == null || target.Helm == null || target.Helm.Cannons != who || SideFacing(who, transform.position) != side) return;
            float d = Flat(target.transform.position - transform.position).magnitude;
            herVolleys++;
            herVolleysByKind[s.kind]++;
            herVolleyDistSum += d;
            herFarthestVolley = Mathf.Max(herFarthestVolley, d);
            if (d >= farEdge) herFarBalls += guns * Mathf.Max(a.pellets, 1);   // #133 (ReturnFire): her balls from far off
        }

        /// <summary>#133 (ReturnFire): the share of her balls fired from beyond his far-approach range that hit us; -1 while
        /// under 30 balls (too few to tell).</summary>
        float HerFarShare => herFarBalls >= 30f ? herFarBallsHit.Count / herFarBalls : -1f;

        /// <summary>× his leaning toward a move from this battle's lessons: each time it cost him takes his memory's share off, each time it paid gives a third back.</summary>
        float LessonFactor(Lesson l)
        {
            var cap = Cap;
            float fade = Mathf.Pow(0.5f, (Time.time - l.at) / Mathf.Max(cap.MemoryHalfLife, 1f)), g = cap.MemoryGain;
            return Mathf.Pow(1f - 0.6f * g, l.burns * fade) * (1f + 0.3f * g * Mathf.Min(l.wins * fade, 2f));
        }

        float Remembered(string move, float c) =>
            lessons.TryGetValue(move, out var l) ? Mathf.Clamp(c * LessonFactor(l), 0.03f, 0.92f) : c;

        /// <summary>A move of his own has shown what it is worth in this battle (scored over 20 s, or a plan dropped for going badly).</summary>
        void Learnt(string move, bool bad, float cost)
        {
            if (move == null || !decided.Contains(move)) return;
            var cap = Cap;
            if (!lessons.TryGetValue(move, out var l)) lessons[move] = l = new Lesson { at = Time.time };
            if (bad && Time.time - l.lastBurn < 25f) return;   // the same failure, told twice (the plan dropped, then its score)
            float fade = Mathf.Pow(0.5f, (Time.time - l.at) / Mathf.Max(cap.MemoryHalfLife, 1f));
            l.burns *= fade; l.wins *= fade; l.at = Time.time;
            if (bad) { l.burns += 1f; l.lastBurn = Time.time; } else l.wins += 1f;
            float f = LessonFactor(l);
            string what = MoveUa(move);
            if (bad)
                Remember($"lesson: '{move}' cost {cost * 100f:F1}% — his leaning to it x{f:F2} now",
                         $"урок: «{what}» обійшлось у {cost * 100f:F1}% — у цьому бою береться за це рідше (схильність ×{f:F2}, #{cap.AxisTag(Axis.Learning)})");
            else if (log) Debug.Log($"[AI] {name}: memory — '{move}' paid ({cost * 100f:F1}%): his leaning to it x{f:F2} now");
        }

        void OnMoveScored(ShipTeam ship, bool player, string move, float dist, float score, float usual, string verdict)
        {
            if (ship != team || player) return;
            // Against what the same time of this battle cost him anyway (2026-12-10: losing a battle every move scored
            // "bad", so he learnt that everything he tried was a mistake): a lesson is a move clearly worse than the
            // battle's run, a success one clearly better. 2026-12-11: the verdict itself is given that way now
            // (BattleRecorder.ScoreMoves) — one judgement for his memory, the journal and the record
            bool bad = verdict == "bad", good = verdict == "good";
            if (bad || good) Learnt(move, bad, Mathf.Abs(score));
        }

        float firstBloodAt = -1f;

        /// <summary>
        /// How much the range matters more than the next broadside, 0..1 (M6.12.4). Lying broadside he can close only
        /// between broadsides, and the turn back to fire eats that: 100 s at 440-490 m with a wanted range of 90-240 m
        /// (2026-12-10). Far outside his range he closes on a slanting course and fires later: the further out, the more
        /// he is losing the exchange there, the angrier and the bolder he is, the more.
        /// </summary>
        float Press(float dist, float ideal)
        {
            // 2026-12-11: closing in (Approach) too, and a base drive of 0.4 (was 0.15, broadside only: the volley clock
            // held every heading and nobody reached his range)
            if (mode != Mode.Broadside && mode != Mode.Approach) return 0f;
            // 2026-12-11 (v32): she runs and his guns reach her — his broadsides now, a turn onto each, not the range
            if (HerRunning(dist) && dist <= worthRange[(int)ammo]) return 0f;
            // 2026-12-11 (v32): too close for him — lying broadside, opening the range counts as closing it does (PreferBroadside
            // turns him away from her); the more, the further his Range axis: one who fights far does not let her in
            if (dist <= ideal)
            {
                if (mode != Mode.Broadside) return 0f;
                float near = Mathf.InverseLerp(ideal * 0.85f - 10f, ideal * 0.55f - 10f, dist);
                return Mathf.Clamp01(near * (0.3f + 0.7f * Cap[Axis.Range]));
            }
            // 2026-12-11 (v32): from ideal × 1.1 + 10 … + 100 m (was × 1.2 + 20 … + 170: he lay broadside ~100 m outside his range)
            float far = Mathf.InverseLerp(ideal * 1.1f + 10f, ideal * 1.1f + 100f, dist);
            if (far <= 0f) return 0f;
            float losing = Mathf.InverseLerp(0.02f, 0.10f, lossTotal - dealtTotal);
            float drive = 0.4f + 0.3f * Cap.Lean(Act.Bold) + 0.35f * Anger + 0.6f * losing + (closeUntil > Time.time ? 0.6f : 0f);
            return Mathf.Clamp01(far * drive);
        }
        const float PressHold = 10f, PressAngle = 40f;

        /// <summary>
        /// She is running from him (v32): he chases her, or her AI retreats and the range opens at 1.5+ m/s. Not every
        /// opening: closing in, both sail every way round each other.
        /// </summary>
        bool HerRunning(float dist)
        {
            if (target == null || dist < 1f) return false;
            if (chaseUntil > Time.time) return true;
            if (targetAIOf != target) { targetAIOf = target; targetAI = target.GetComponent<ShipAI>(); }
            if (targetAI == null || targetAI.CurrentMode != Mode.Retreat) return false;
            Vector3 to = Flat(target.transform.position - transform.position) / dist;
            return Vector3.Dot(Flat(target.Velocity), to) > 1.5f;
        }
        ShipTeam targetAIOf;
        ShipAI targetAI;
        float pressHoldNow, pressNotedAt = -99f;

        int dodges;
        bool dodgeGuard;

        /// <summary>A broadside of ours that should have hit and did not, while she turned or braked in its flight (M6.12.3).</summary>
        void Dodged(PendingVolley v)
        {
            dodges++;
            int needs = Cap.CounterNeeds;
            if (log) Debug.Log($"[AI] {name}: she got out of a broadside — expected {v.expected:F0} hits, got {v.got}; in its flight she turned {v.turned:F0}° and lost {Mathf.Max(v.slowed, 0f):F1} m/s ({dodges}x)");
            if (needs <= 0 || dodges != needs) return;
            dodgeGuard = true;
            Remember($"she turns or brakes out of his broadsides ({dodges}x): holds a fresh side while she swings, fights closer (x0.85)",
                     $"він ухиляється від залпів поворотом чи гальмуванням ({dodges} р.) — не стріляє, поки той різко крутиться (до 4 с), і тримається ближче: ядро летить менше (#{Cap.AxisTag(Axis.Cunning)})");
        }

        static string MoveUa(string move)
        {
            string key = move.StartsWith("AI: ") ? move.Substring(4) : move;
            return key switch
            {
                "fight on" => "битись далі побитим",
                "rake the cripple" => "мертва зона калеки",
                "hunt a mast" => "полювання на щогли",
                "hit the repairer" => "тиснути на того, хто ремонтується",
                _ => PlanUaOf(key),
            };
        }

        /// <summary>
        /// She has raked us before (as often as his cunning needs): while she is off our bow or stern, in her reach, with
        /// her side loaded or nearly — he swings his broadside to her (and runs at an angle, not stern on).
        /// </summary>
        bool SternGuard(float dist, bool inFight, Vector3 to)
        {
            var cap = Cap;
            int needs = cap.CounterNeeds;
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            if (needs == 0 || rakedUs < needs || !inFight || theirs == null || to.sqrMagnitude < 1f) return false;
            float off = Vector3.Angle(helm.Bow, to);   // 0 = she is right ahead of us, 180 = right astern
            if (off > 40f && off < 140f) return false;
            var facing = SideFacing(theirs, transform.position);
            if (dist > theirs.Reach(SeenShot(theirs, facing)) * 1.05f || SeenWait(theirs, facing) > 6f) return false;
            if (Time.time - guardNotedAt > 40f)
            {
                guardNotedAt = Time.time;
                Remember($"she raked us {rakedUs}x: her loaded side off our {(off < 90f ? "bow" : "stern")} again — swings broadside to her",
                         $"він уже бив нас поздовжнім ({rakedUs} р.) і знову заходить з {(off < 90f ? "носа" : "корми")} із зарядженим бортом — розвертає борт, корму не підставляє (#{cap.AxisTag(Axis.Cunning)})");
            }
            return true;
        }

        /// <summary>
        /// What she keeps doing, and his answer (every 30 s, by his cunning — a blunt captain never answers): she ran into
        /// us — he keeps way on and gives her a wide berth; her favourite shot and range are winning the exchange — he
        /// takes the fight where they do not work: out of her grape, in under her chain and her long round shot, further
        /// off from her close round shot.
        /// </summary>
        void ReadEnemy(float dist, bool inFight)
        {
            var cap = Cap;
            int needs = cap.CounterNeeds;
            var col = ShipCollisions.Instance;
            if (col != null && target != null)
            {
                float blow = col.LastBlow(team, target);
                if (blow > lastBlowSeen + 1f)
                {
                    lastBlowSeen = blow;
                    if (mode != Mode.Ram && ramUntil <= Time.time)
                    {
                        rammedUs++;
                        if (needs > 0 && rammedUs >= needs && !ramGuard)
                        {
                            ramGuard = true;
                            minFightSail = Mathf.Max(minFightSail, 0.85f);
                            Remember($"she ran into us {rammedUs}x: keeps way on and a wide berth from now",
                                     $"він уже таранив нас ({rammedUs} р.) — відтепер тримає хід і не підпускає впритул (#{cap.AxisTag(Axis.Cunning)})");
                        }
                    }
                }
            }
            if (!inFight || Time.time < answerAt) return;
            answerAt = Time.time + 30f;
            string key = "", en = "", ua = "";
            float scale = 1f, floor = 0f;
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            if (needs > 0 && herVolleys >= needs + 1 && theirs != null && lossTotal > dealtTotal + 0.03f)
            {
                int fav = 0;
                for (int k = 1; k < 3; k++) if (herVolleysByKind[k] > herVolleysByKind[fav]) fav = k;
                bool mostly = herVolleysByKind[fav] * 2 >= herVolleys;
                float herAvg = herVolleyDistSum / herVolleys, mine = bestRange[(int)ammo] * cap.RangeScale;
                if (mostly && fav == (int)AmmoKind.Grape && ammo != AmmoKind.Grape)
                {
                    floor = theirs.Reach(theirs.Ammo(fav)) * 1.1f;
                    if (floor < worthRange[(int)AmmoKind.Round])
                    {
                        key = "grape";
                        en = $"her grape is winning the exchange ({herVolleysByKind[fav]} of {herVolleys} broadsides): stays beyond {floor:F0} m";
                        ua = $"його картеч виграє обмін ({herVolleysByKind[fav]} з {herVolleys} залпів) — тримається далі ніж {floor:F0} м, куди картеч не дістає";
                    }
                    else floor = 0f;
                }
                else if (mostly && fav == (int)AmmoKind.Chain && damage != null && damage.SailPower < 0.9f)
                {
                    key = "chain"; scale = 0.75f;
                    en = $"her chain is taking our rig ({herVolleysByKind[fav]} of {herVolleys} broadsides): closes in while we still have way";
                    ua = $"він ріже наш рангоут книпелями ({herVolleysByKind[fav]} з {herVolleys} залпів) — зближується, поки ще є хід";
                }
                else if (herAvg > mine * 1.2f)
                {
                    key = "far"; scale = 0.8f;
                    en = $"she wins the fight from afar (her broadsides from {herAvg:F0} m, ours best at {mine:F0}): closes in";
                    ua = $"він виграє бій здалеку (стріляє в середньому з {herAvg:F0} м) — зближується";
                }
                else if (herAvg < mine * 0.85f)
                {
                    key = "near"; scale = 1.2f;
                    en = $"she wins the close fight (her broadsides from {herAvg:F0} m): opens the range";
                    ua = $"він виграє ближній бій (стріляє в середньому з {herAvg:F0} м) — відходить далі";
                }
            }
            if (key == answerKey) return;
            answerKey = key; memRange = scale; memRangeFloor = floor;
            if (key.Length > 0) Remember(en, ua + $" (обмін: ми втратили {lossTotal * 100f:F0}%, він {dealtTotal * 100f:F0}%; #{cap.AxisTag(Axis.Cunning)})");
            else Think("пам'ять — обмін вирівнявся: повертається до своєї дистанції");
        }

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
            var cap = Cap;
            float crew = damage != null ? damage.Crew / (float)Mathf.Max(1, damage.crewMax) : 1f;
            float flood = damage != null ? damage.Flooding : 0f;
            float power = damage != null ? damage.SailPower : 1f;
            WatchOwnMasts();
            // Strikes: the game's limit for men (M3.6), his own for the water (habits: Never strikes 92%, Strikes early 70% / 20% men)
            if ((damage != null && damage.Unmanned) || flood > cap.StrikeFlood || (power < 0.05f && flood > 0.5f) || (cap.StrikeCrew > 0f && crew < cap.StrikeCrew))
            {
                StrikeReason = damage != null && damage.Unmanned ? "unmanned" : power < 0.05f && flood > 0.5f ? "sinking dismasted" : flood > cap.StrikeFlood ? "water" : "men";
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

            // When he runs: his character's limits (M6.9.5) — water, men, rig and (2026-12-10) the hull, which did not
            // count at all; he comes back when the water is under 45% of his limit
            float hullLeft = damage != null ? damage.HullHealth : 1f;
            bool hurt = flood > cap.RetreatFlood || crew < cap.RetreatCrew || power < cap.RetreatRig || hullLeft < cap.RetreatHull;
            bool stillHurt = mode == Mode.Retreat && (flood > cap.RetreatFlood * 0.45f || crew < cap.RetreatCrew || power < cap.RetreatRig || hullLeft < cap.RetreatHull);

            RollMood();
            FeelAnger();
            ReadEnemy(dist, inFight);   // this battle's memory: what she does and his answers (M6.11)

            // 2026-12-11 (M6.12.4): in his guns' reach but well outside his own range, he still closes (approach 0.15 →
            // 1.05 between his range × 1.15 + 20 m and + 150 m). Before: broadside at once in the guns' reach (~490 m) —
            // in arena run "main" bots wanted 197 m (90…285) and fought at 328 m whatever their Range axis
            float idealNow = IdealRange(ammo);
            idealSeen = idealNow;
            GrapeTrack(dist);
            // 2026-12-11 (v32): + 10 … + 80 m over his range × 1.1 (was × 1.15 + 20 … + 150): run "arena_121126_balance" — a
            // close captain wanted ~90-120 m and fought at 286, a far one wanted ~260 and fought at 311
            float uApproach = inFight ? 0.15f + 0.9f * Mathf.InverseLerp(idealNow * 1.1f + 10f, idealNow * 1.1f + 80f, dist) : 1f;
            float uBroadside = inFight ? 0.75f + moodBroadside : 0f;
            // The trade lying broadside (2026-12-10): who goes down first if both just stand and fire. Losing it he will
            // not stand there (down to −0.25: the manoeuvre gets its chance); winning it he is glad to (+0.1)
            float trade = inFight ? TradeEdge() : -1f;
            if (trade >= 0f) uBroadside += trade < 0.45f ? -0.25f * Mathf.InverseLerp(0.45f, 0.15f, trade) : 0.1f * Mathf.InverseLerp(0.55f, 0.8f, trade);
            // Raking: weight × (0.35 + 0.9 × his leaning) — 0.49..1.12 — × (0.6 + 0.4 × geometry + 0.3 × (speed edge − 0.5)).
            // 2026-12-10: was 0.5·(0.4 + 1.2 × leaning) × (0.5 + ...), at most 0.745 against broadside's 0.75: without a
            // trick no captain ever chose it. Now: a captain always on the move goes for her ends from abeam once he has
            // ~1 m/s on her; a middling one only when he is nearly there (past 150° off her bow); one who stands broadside, never
            float rakeDrive = cap.RakeDrive;
            float uRake = inFight ? rakeDrive * (0.6f + 0.4f * rakeGeometry + 0.3f * (speedEdge - 0.5f)) + moodRake : 0f;
            // 2026-12-10 (damage model 2.0, MECHANICS.md M3.10): a ball in through her stern runs along her decks — worth
            // going for when he is nearly there (within 25° of her keel astern)
            if (inFight && rel > 155f) uRake += 0.5f * rakeGeometry * rakeDrive;
            // Trick: an enemy who can hardly turn — take station in her dead arc (off her bow or stern), where she can't answer
            enemyHelpless = inFight ? EnemyHelplessness() : 0f;
            if (enemyHelpless > 0.5f)
            {
                if (Time.time > crippleRollAt)
                {
                    crippleRollAt = Time.time + Cap.RollHold(20f);
                    float spd = target.Helm != null ? target.Helm.Speed : 0f;
                    int fallen = target.Damage != null ? target.Damage.FallenMasts : 0;
                    // The risk is the way there, under her guns, not only lying in her dead arc (2026-12-10: reckoned 44-53 HP, cost 17.5%)
                    float trip = Mathf.Min(rel, 180f - rel) * Mathf.Deg2Rad * dist / Mathf.Max(helm.TargetSpeed, 2f);
                    crippleOn = Decide($"the dead arc of an enemy who can hardly turn (speed {spd:F1} m/s of the {HerBestSpeed():F1} she could make, swung ≤ {enemyYawPeak:F1}°/s, {fallen} masts down, {trip:F0} s to get round)",
                                       "мертва зона ворога, що майже не повертає", For(Trick.Cripple), enemyHelpless,
                                       "AI: rake the cripple", "AI: leave the cripple", Trick.Cripple,
                                       $"хід ворога {spd:F1} м/с, повертав ≤ {enemyYawPeak:F1}°/с, щогл впало {fallen}", riskHP: HerFireHP(Mathf.Clamp(trip, 0f, 60f), dist) + HerFireHP(20f, dist, 0.3f, false),
                                       window: Mathf.Clamp(trip + 20f, 20f, 60f));
                }
                if (crippleOn) uRake = Mathf.Max(uRake, (1.5f * enemyHelpless + 0.3f) * (0.5f + 0.5f * cap.Mastery(Trick.Cripple)));
            }
            else if (enemyHelpless < 0.3f) { crippleOn = false; crippleRollAt = -1f; }
            // 2026-12-11 (M6.4, the user: "a mast shot away is good only if it is then used"): her mast has just gone —
            // he reckons the dead arc anew at once, draws his shot anew (the chain has done its work), and for a minute
            // goes for her ends more readily. And always: the more of her rig is gone, the slower she swings — the more
            // her bow and stern are worth (+0.6 × his rake drive × the share of her rig lost)
            {
                // 2026-12-11 (v32, the user: chain is worth it only if he then uses her slowness): her rig worse off than
                // his — she turns and sails slower than he does. A roll every 30 s while it lasts (CLAUDE.md: a chance,
                // not a rule), 15% … 85% by Mind and Manoeuvre: "use her slowness" — her bow or stern weighs +0.5 when
                // she has lost 40% more of her rig than he has (from 10% more), × how near her end he already is
                // (0.3 abeam … 1 within 25-70° of her keel). Run "arena_121126_balance": rig hunters, once her rig was
                // under half, spent 47% of the time in Rake and only 29% in her dead arc; her hull went 10.7 → 7.8%/min —
                // the trip round her ends cost more fire than it won
                float herRigGone = target.Damage != null ? 1f - target.Damage.RigHealth : 0f, ourRigGone = damage != null ? 1f - damage.RigHealth : 0f;
                float rigEdge = Mathf.InverseLerp(0.1f, 0.4f, herRigGone - ourRigGone);
                // M6.12.8 (RigFollowUp, accepted 2026-12-13): the moment her rig is broken enough (ChainDone), "use her
                // slowness" is rolled at once, not up to 30 s later — ref1: her rig is back over 0.6 in 104 s (p50)
                {
                    string doneWhy = null;
                    bool done = inFight && ChainDone(out doneWhy);
                    if (done && !chainDoneSeen)
                    {
                        rigExploitRollAt = -1f;
                        if (log) Debug.Log($"[AI] {name}: rig follow-up — her rig is broken ({doneWhy}): no more chain, uses it now");
                        Think($"рангоут ворога розбито ({doneWhy}) — книпелі більше не потрібні, заходить з носа чи корми й б'є");
                    }
                    chainDoneSeen = done;
                    RigHuntRoll(dist, inFight);
                }
                if (rigEdge <= 0f) rigExploitRollAt = -1f;
                else if (inFight && Time.time > rigExploitRollAt)
                {
                    // v41 (2026-12-12): held 30 s × his ThinkScale (was 12) — run v40_check: the roll changed his mind 2479
                    // times in 400 battles, a hold lasted 18 s (p50) and 36% of them ended in a plain rake
                    rigExploitRollAt = Time.time + Cap.RollHold(30f);
                    bool was = rigExploit;
                    // 2026-12-11 (the user: "the whole point of hunting masts is to use it after"): the rig hunter first of
                    // all — RigTarget weighs half, Mind and Manoeuvre a quarter each; held 12 s × his ThinkScale (7…19 s)
                    // v39 (the user: Mind weights now; a clever captain knows the dead arc): RigTarget 0.4, Mind 0.35, Manoeuvre 0.25 (was 0.5 / 0.25 / 0.25)
                    rigExploit = RollDecision(KRigExploit) < Captain.LeanOfMix(0.4f * cap[Axis.RigTarget] + 0.35f * cap[Axis.Mind] + 0.25f * cap[Axis.Manoeuvre]);
                    if (rigExploit != was)
                    {
                        if (log) Debug.Log($"[AI] {name}: her rig is worse off (she has lost {herRigGone * 100f:F0}%, we {ourRigGone * 100f:F0}%) — " +
                                           (rigExploit ? "uses her slowness: for her bow or stern" : "fights on as before"));
                        if (rigExploit) Think($"рангоут ворога побитий ({herRigGone * 100f:F0}%) — заходить з носа чи корми, поки він повільно повертає");
                    }
                }
                // v39 (2026-12-11, the user: "the dead arc hold does not work as I meant: find out why he doesn't stand in
                // it"): run v39_check — with the hold on he was in Rake 54% of the time (Approach 20%, Broadside 11%) and in
                // her dead arc 33%, at p50 284 m. Rolled "yes", Rake now wins over a plain broadside or approach: +0.35 +
                // 0.5 × the edge (was +0.5 × the edge × 0.3 … 1 by how near her end he already was)
                if (inFight && rigEdge > 0f && rigExploit) uRake += 0.35f + 0.5f * rigEdge;
                holdDeadArc = inFight && rigExploit && rigEdge > 0f;   // v39: Rake then takes station in her dead arc (Navigate)
                int fallenNow = target.Damage != null ? target.Damage.FallenMasts : 0;
                if (fallenNow > herFallenSeen && inFight)
                {
                    mastDownUntil = Time.time + 60f;
                    crippleRollAt = -1f;
                    ammoRollNow = true;
                    if (log) Debug.Log($"[AI] {name}: her mast is down ({fallenNow}) — goes for her bow or stern, where she can't bring her guns round");
                    Think($"щогла ворога впала ({fallenNow}) — заходить з носа чи корми, куди він не доверне борт");
                }
                herFallenSeen = fallenNow;
                float rigLost = target.Damage != null ? 1f - target.Damage.RigHealth : 0f;
                if (inFight) uRake += rakeDrive * (0.6f * rigLost + (Time.time < mastDownUntil ? 0.25f : 0f));
            }
            ReviewPlans(dist, rel);
            float uRam = RamDecision(dist, inFight, hurt);
            float uEvade = 0f;   // see ReloadWindows: turning away from her loaded side is a chance, not a rule
            // Running (2026-12-11, M6.11.2; the user: only a coward or a quick head runs, only when he sees he is losing,
            // and not always). Before: everyone hurt past his limits (water, men, rig, hull) ran unless a roll said fight
            // on — 47% of the ships in arena run "main" retreated, and 14% of those won. Now hurt alone is no reason:
            // losing is — he is further down than she is (Down: hull, water, men), at least 20% of the way, or he loses
            // the trade broadside to broadside. Since 2026-12-13 (RunByCharacter accepted) weighed by RunRoll: a held roll
            // of his leaning (RunLean: fear or battle sense) once he can get away; once running he runs till he is no
            // longer losing (or loses the speed edge)
            float uRetreat = 0f;
            {
                float ourDown = Down(damage), herDown = Down(target.Damage);
                float tradeNow = inFight ? TradeEdge() : -1f;
                bool sparesMen = cap.Has(Habit.SparesMen) && crew < 0.5f;
                // Clearly losing (arena run "check2": "3 points worse off" is every fight's middle — 50% ran, with 57% of the hull)
                // v39 (2026-12-11, the user: run only when really losing): 45% of the way down and 20% further than she
                // is, or losing the trade at 35% (was 35% / 15%, 25%): run arena_121126_2 — 24% of battles ended in an
                // escape, the runner's hull median 48%
                bool losing = (ourDown >= 0.45f && ourDown > herDown + 0.2f) || (tradeNow >= 0f && tradeNow < 0.3f && ourDown >= 0.35f) || sparesMen;
                if (!losing) { runsNow = false; fightOnRollAt = -1f; runRollAt = -1f; runGateNoted = false; }
                // M6.11.2 (RunByCharacter, accepted 2026-12-13): a held roll of his character, weighed only with a reason
                else if (!runsNow) RunRoll(ourDown, herDown, tradeNow, flood, sparesMen, power);
                if (runsNow && retreatStuck && Time.time > fightOnRollAt) runsNow = false;   // gets nowhere: weighs it anew next time
                else if (runsNow && Time.time > fightOnRollAt)
                {
                    // v40 (M6.11.2): running — at each of his rolls, is the edge still there? Gone: back into the fight
                    fightOnRollAt = Time.time + cap.RetreatEvery;
                    if (RunEdge(out float vOurs, out float vHers) <= 0f)
                    {
                        runsNow = false;
                        if (log) Debug.Log($"[AI] {name}: running, but no speed edge any more (ours {vOurs:F1} m/s, his {vHers:F1} m/s) — back into the fight");
                        Think($"тікав, але переваги в ході вже нема (наш {vOurs:F1} м/с, його {vHers:F1} м/с) — повертається в бій");
                    }
                }
                if (runsNow) uRetreat = 1.2f;
            }
            fightsOn = !runsNow;
            // No rig, no running: stern to her at a standstill only hides the guns (battle_20261209_000651_4cfe: dismasted,
            // 0.2 m/s, he "retreated" 120 s without a shot and sank). He fights where he lies
            bool cantRun = power < cantRunRig;
            if (cantRun && uRetreat > 0f)
            {
                if (!cantRunNoted)
                    Note($"can't run (rig {power * 100f:F0}%): fights where he lies", $"не може тікати (рангоут {power * 100f:F0}%): б'ється на місці", "AI: fight dismasted");
                cantRunNoted = true;
                uRetreat = 0f;
            }
            else if (!cantRun) cantRunNoted = false;
            ReloadWindows(dist, inFight, !hurt && !stillHurt && mode != Mode.Retreat);
            if (shyUntil > Time.time) uEvade = Mathf.Max(uEvade, 1f);

            // Tricks and habits of the moment (M6.9.6, M6.9.7)
            float uLure = FeintDecision(dist, inFight, hurt, rel);
            if (springUntil > Time.time) uBroadside = Mathf.Max(uBroadside, 1.5f);
            if (CrossBowDecision(dist, inFight, hurt, rel)) uRake = Mathf.Max(uRake, 1.35f);
            if (ChaseDecision(dist, inFight, hurt, rel)) uApproach = Mathf.Max(uApproach, 1.1f);
            // 2026-12-11 (v33): she runs (her AI retreats, the range opening) and is past 0.8 of his range — after her, not
            // lying broadside. Check run "v33_check": while the runner retreated the other spent 30% of the time broadside
            // and 23% raking, his bow 89° off the line to her: escapes 25% of the battles (M6.12.8)
            if (inFight && !hurt && HerRunning(dist) && dist > idealNow * 0.8f) uApproach = Mathf.Max(uApproach, 1.2f);
            ChasePressRoll(dist, hurt);
            if (ReEngageRoll(dist, hurt) && dist > idealNow * 0.75f) uApproach = Mathf.Max(uApproach, 1.2f);
            if (WeatherGaugeDecision(dist, inFight)) uApproach += 0.3f;
            HitRepairerDecision(dist, inFight);
            // Hothead (habit): his anger rises 1.5× faster (Captain.TemperGain) and anger presses him in (Press). 2026-12-10:
            // the 20 s "close in" after every broadside is gone — it never closed (the volley clock held the heading) and
            // wrote a move "AI: close in" at the worst moment, which taught him and the knowledge that closing in is bad
            if (!cantRun && (tacRepairUntil > Time.time || (tacRepairing && crewOrders != null && crewOrders.Busy)))
            {
                // v40 (M6.9.6): the "she can't turn" window — the dead arc (Rake holding station off her bow or stern), not stern to her
                if (tacInArc && inFight) { holdDeadArc = true; uRake = Mathf.Max(uRake, 1.3f); }
                else uRetreat = Mathf.Max(uRetreat, 1.3f);
            }
            else { tacRepairing = false; tacInArc = false; }

            // 2026-12-10 (M3.11): her magazine is about to go and he is within the blast — away from her while it counts
            // down, and 5 s more
            var herDmg = target.Damage;
            if (herDmg != null && herDmg.MagazineDanger && dist < Cap.BlastFleeRange)
            {
                if (blastFleeUntil < Time.time) Think($"рішення — у ворога пожежа біля порохового погреба, тікає від вибуху ({dist:F0} м)");
                blastFleeUntil = Time.time + herDmg.MagazineCountdown + 5f;
            }
            if (blastFleeUntil > Time.time && !cantRun) uRetreat = Mathf.Max(uRetreat, 2f);

            // Memory (M6.11): she has raked us before — he does not show her his ends again while her side is loaded
            guardOblique = SternGuard(dist, inFight, to);
            if (guardOblique && uRetreat <= 0f) uBroadside += 0.6f;

            Mode best = Mode.Approach;
            float bestU = float.NegativeInfinity;
            float hyst = cap.Hysteresis;
            void Consider(Mode m, float u)
            {
                if (m == mode) u += hyst;   // don't flip-flop (his stubbornness)
                if (u > bestU) { bestU = u; best = m; }
            }
            Consider(Mode.Approach, uApproach);
            Consider(Mode.Broadside, uBroadside);
            Consider(Mode.Rake, uRake);
            Consider(Mode.Evade, uEvade);
            Consider(Mode.Retreat, uRetreat);
            Consider(Mode.Ram, uRam);
            Consider(Mode.Lure, uLure);
            SetMode(best, $"{target.name} {dist:F0} m; weighed approach {uApproach:F2}, broadside {uBroadside:F2}, " +
                          $"rake {uRake:F2}, evade {uEvade:F2}, retreat {uRetreat:F2}, ram {uRam:F2}, feint {uLure:F2}; crew {crew * 100f:F0}%, flooding {flood * 100f:F0}%, " +
                          $"rig {power * 100f:F0}%, enemy sees us {rel:F0}° off its bow, our speed edge {speedEdge:F2}",
                    $"{target.name} {dist:F0} м; зважив: зближення {uApproach:F2}, бортом {uBroadside:F2}, поздовжній {uRake:F2}, " +
                    $"ухилитись {uEvade:F2}, відступ {uRetreat:F2}, таран {uRam:F2}, фальшивий відступ {uLure:F2}; людей {crew * 100f:F0}%, води {flood * 100f:F0}%, рангоут {power * 100f:F0}%");
            ChooseAmmo(dist, to);
            ChooseDuty(flood, inFight);
        }

        /// <summary>Our losses as the larger share of hull or men (0..1), for his nerve.</summary>
        float Losses => damage == null ? 0f : Mathf.Max(1f - damage.HullHealth, 1f - damage.Crew / (float)Mathf.Max(1, damage.crewMax));

        /// <summary>His aiming mistake now: his level's × his nerve (losses shake him; a mast of his own just gone over, more).</summary>
        /// <summary>
        /// × his aim error for hurry (2026-12-11, v35, M6.11.3): 1 + 1.5 × anger × (0.6 cold .. 1 hot by his Temper; the Hothead habit, 1, until v39) × how far
        /// (0 at 120 m … 1 at 400 m). Close in a hurried broadside still lands; at 400 m a hothead in a rage spreads 2.5× as
        /// wide. Run "knipel": the hothead dealt 2-2.5% more a minute (anger lowers his threshold, so he fired more) and the
        /// hurry cost him nothing.
        /// </summary>
        float HasteAim(float dist) =>
            1f + 1.5f * Anger * (0.6f + 0.4f * Cap[Axis.Temper]) * Mathf.InverseLerp(120f, 400f, dist);

        float AimError => difficulty.aimError * Cap.NerveScale(Losses, Time.time < mastPanicUntil) * Cap.AimCare;

        /// <summary>0..1: how near a ship is to defeat, from what is seen — the hull gone, the hold full (85% sinks her), the men she can still lose.</summary>
        static float Down(ShipDamage d) => d == null ? 0f : Mathf.Max(1f - d.HullHealth, Mathf.Clamp01(d.Flooding / 0.85f),
            Mathf.Clamp01((1f - d.Crew / (float)Mathf.Max(1, d.crewMax)) / Mathf.Max(1f - d.minCrewShare, 0.1f)));

        /// <summary>
        /// 0..1 (0.5 = even), −1 = can't tell: who goes down first if both just lie broadside and fire — the guns each can
        /// bring (hers as last seen), into the hull the other has left, through its thickness.
        /// </summary>
        float TradeEdge()
        {
            if (target == null || target.Damage == null || damage == null || cannons == null) return -1f;
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            if (theirs == null) return -1f;
            float ourGuns = Mathf.Max(cannons.FirableCount(Broadside.Port), cannons.FirableCount(Broadside.Starboard));
            float herGuns = Mathf.Max(SeenGuns(theirs, Broadside.Port), SeenGuns(theirs, Broadside.Starboard));
            float a = ourGuns / Mathf.Max(target.Damage.hullToughness, 0.5f) / Mathf.Max(target.Damage.HullHP, 1f);
            float b = herGuns / Mathf.Max(damage.hullToughness, 0.5f) / Mathf.Max(damage.HullHP, 1f);
            return a + b <= 0f ? -1f : a / (a + b);
        }

        /// <summary>His moods (Unpredictability, M6.9.5): every 30-50 s new offsets on broadside and raking and a new factor on his range.</summary>
        void RollMood()
        {
            if (Time.time < moodUntil) return;
            moodUntil = Time.time + RollRange(BattleRng.Src.Mood, 30f, 50f, KMoodTime);
            var cap = Cap;
            float m = cap.ModeMood, was = moodRange;
            moodBroadside = Mathf.Clamp(Gauss(BattleRng.Src.Mood, KMoodBroadside), -1.5f, 1.5f) * m;
            moodRake = Mathf.Clamp(Gauss(BattleRng.Src.Mood, KMoodRake), -1.5f, 1.5f) * m;
            moodRange = 1f + Mathf.Clamp(Gauss(BattleRng.Src.Mood, KMoodRange), -1.5f, 1.5f) * cap.RangeMood;
            if (m < 0.03f) return;
            if (log) Debug.Log($"[AI] {name}: mood — broadside {moodBroadside:+0.00;-0.00}, rake {moodRake:+0.00;-0.00}, range x{moodRange:F2}");
            if (Mathf.Abs(moodRange - 1f) > 0.07f && Mathf.Abs(moodRange - was) > 0.07f)
                Think($"настрій (#{cap.AxisTag(Axis.Unpredictability)}): тепер тримається {(moodRange < 1f ? "ближче" : "далі")} (дистанція ×{moodRange:F2})");
        }

        /// <summary>His temper (M6.9.5): said once when the losses have made him angry, and once when he has cooled.</summary>
        void FeelAnger()
        {
            float a = Anger;
            if (!angerNoted && a >= 0.5f)
            {
                angerNoted = true;
                Note($"angry ({a * 100f:F0}%): closes in, fires sooner, judges worse", $"розлютився (#{Cap.AxisTag(Axis.Temper)}): лізе ближче, стріляє поспіхом, гірше зважує");
            }
            else if (angerNoted && a < 0.2f) { angerNoted = false; Think("охолов: знову діє за своїм планом"); }
        }

        /// <summary>A mast of ours has gone over: nerve shaken for 10 s; a vengeful captain wants chain for 60 s.</summary>
        void WatchOwnMasts()
        {
            int fallen = damage != null ? damage.FallenMasts : 0;
            if (fallen > ownFallen)
            {
                mastPanicUntil = Time.time + 10f;
                anger = Mathf.Min(1f, Anger + 0.3f * Cap.TemperGain); angerAt = Time.time;
                if (Cap.Has(Habit.Vengeful) && !Cap.Has(Habit.HatesChain))
                {
                    // M6.9.7 (VengeRoll, accepted 2026-12-13, #104; v44_main): revenge is a roll (bot rule 1), held RollHold(60 s),
                    // and a yes only weighs chain ×3 in the draw (softmax, his stubbornness). Was: forced chain for 60 s
                    float hold = Cap.RollHold(60f);
                    bool yes = RollDecision(KVengeRoll) < VengeLean;
                    vengeUntil = yes ? Time.time + hold : -1f;
                    if (log) Debug.Log($"[AI] {name}: a mast of ours is down: take revenge — {(yes ? "YES" : "no")} " +
                                       $"(lean {VengeLean * 100f:F0}%, held {hold:F0} s{(yes ? $"; chain ×{VengeChainBias:F0} in the draw" : "")})");
                    Think(yes ? $"мстивий: нашу щоглу збито — {hold:F0} с книпелі важать ×{VengeChainBias:F0} (кидок {VengeLean * 100f:F0}%)"
                              : $"нашу щоглу збито — не мститься (кидок {VengeLean * 100f:F0}%)");
                }
            }
            ownFallen = fallen;
        }

        /// <summary>0..1: our strength against hers (guns toward each other × share of men): 0.5 → 0, 1.5 → 1. For fighting on with few men.</summary>
        float StrengthWorth()
        {
            if (target == null || target.Damage == null || cannons == null) return 0.5f;
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            float ours = Mathf.Max(cannons.FirableCount(Broadside.Port), cannons.FirableCount(Broadside.Starboard)) *
                         (damage != null ? damage.Crew / (float)Mathf.Max(1, damage.crewMax) : 1f);
            float hers = (theirs != null ? Mathf.Max(SeenGuns(theirs, Broadside.Port), SeenGuns(theirs, Broadside.Starboard)) : 30f) *
                         target.Damage.Crew / (float)Mathf.Max(1, target.Damage.crewMax);
            return Mathf.InverseLerp(0.5f, 1.5f, ours / Mathf.Max(hers, 0.1f));
        }

        // ------------------------------------------------------------------ tricks (MECHANICS.md M6.9.6)

        /// <summary>
        /// Feint: sound and in her reach, with her coming at us bow on, he may run (mode Lure, 40 s at most); if she follows
        /// bow on (we within 30° of her bow — her guns can't bear) nearer than his range × 1.3, he springs it: lies broadside
        /// (15 s). She does not follow for 30 s, or we are out of reach — he lets it go.
        /// </summary>
        float FeintDecision(float dist, bool inFight, bool hurt, float rel)
        {
            var cap = Cap;
            if (lureUntil > Time.time)
            {
                float ideal = IdealRange(ammo);
                if (rel < 30f && dist < ideal * 1.3f && Time.time - lureStart > 8f)
                {
                    lureUntil = -1f;
                    springUntil = Time.time + 15f;
                    Note($"the feint works: she follows bow on at {dist:F0} m — lies broadside", $"пастка спрацювала: ворог женеться носом на {dist:F0} м — лягає бортом", "AI: spring the feint");
                    return 0f;
                }
                if (dist > worthRange[(int)AmmoKind.Round] * 0.8f + 40f || (Time.time - lureStart > 30f && rel > 60f) || hurt)   // v41: was × 1.3
                {
                    lureUntil = -1f;
                    Note("the feint does not work: she does not follow", "пастка не спрацювала: ворог не женеться — кидає фальшивий відступ");
                    return 0f;
                }
                return 1.4f;
            }
            if (!inFight || hurt || Time.time < feintRollAt || target.Helm == null) return 0f;
            float closing = Vector3.Dot(Flat(target.Velocity), Flat(transform.position - target.transform.position).normalized);
            if (rel > 40f || closing < 0.5f || dist < IdealRange(ammo) * 0.9f || dist > feintMaxRange) return 0f;
            // v41 (2026-12-12, M6.9.6): not from where running would soon take him out of his own reach (beyond 0.8 of
            // it), and after a feint the next roll no sooner than RollHold(60 s) (below). Run v40_check: 370 feints by 242
            // sides, 77 sides twice or more; the move scored +2.0 … +3.2 "yes" against +6.2 … +8.1 "no"; two sound ships
            // of the line 190 m apart went to 450 m on it and the battle broke off without a broadside
            if (dist > worthRange[(int)AmmoKind.Round] * 0.8f) return 0f;   // ...and let go at × 0.8 + 40 m (above; was × 1.3)
            feintRollAt = Time.time + Cap.RollHold(45f);
            float ourWait = Mathf.Min(Wait(Broadside.Port), Wait(Broadside.Starboard));
            float e = 0.6f * Mathf.InverseLerp(0.5f, 3f, closing) + 0.4f * (ourWait < 2f ? 1f : 0.3f);
            if (!Decide($"a feint (she closes at {closing:F1} m/s bow on)", "фальшивий відступ", For(Trick.Feint), e,
                        "AI: feint", "AI: no feint", Trick.Feint, $"ворог іде на нас носом, {closing:F1} м/с", riskHP: FeintRiskHP(dist, rel), window: 45f)) return 0f;
            lureUntil = Time.time + 40f;
            lureStart = Time.time;
            feintRollAt = lureUntil + Cap.RollHold(60f);
            BeginPlan(Plan.Feint);
            return 1.4f;
        }

        /// <summary>
        /// Crossing her bow: she heads at us (we within 25° of her bow), 150..450 m, we have way — get across her course
        /// ahead of her stem and rake her there (Rake toward a point ahead of her bow). Worth: how much sooner we are there than she is.
        /// </summary>
        bool CrossBowDecision(float dist, bool inFight, bool hurt, float rel)
        {
            if (crossUntil > Time.time)
            {
                if (target.Helm != null) crossPoint = target.transform.position + target.Helm.Bow * Mathf.Clamp(dist * 0.4f, 60f, 150f);
                return true;
            }
            var cap = Cap;
            if (!inFight || hurt || Time.time < crossRollAt || target.Helm == null) return false;
            if (rel > 25f || dist < 150f || dist > 450f || helm.Speed < 3f) return false;
            crossRollAt = Time.time + Cap.RollHold(30f);
            float ahead = Mathf.Clamp(dist * 0.4f, 60f, 150f);
            Vector3 p = target.transform.position + target.Helm.Bow * ahead;
            float ours = Flat(p - transform.position).magnitude / Mathf.Max(helm.Speed, 3f);
            float hers = ahead / Mathf.Max(target.Helm.Speed, 0.5f);
            float e = Mathf.InverseLerp(0.5f, 2f, hers / Mathf.Max(ours, 1f));
            if (!Decide($"crossing her bow ({ours:F0} s for us, {hers:F0} s for her)", "прохід під носом ворога", For(Trick.CrossBow), e,
                        "AI: cross her bow", "AI: no crossing", Trick.CrossBow, $"нам {ours:F0} с, йому {hers:F0} с до точки",
                        riskHP: HerFireHP(ours, dist, Mathf.InverseLerp(25f, 70f, rel), false), window: Mathf.Clamp(ours + 15f, 20f, 50f))) return false;
            crossPoint = p;
            crossUntil = Time.time + Mathf.Min(ours * 1.5f + 5f, 40f);
            BeginPlan(Plan.Cross);
            return true;
        }

        /// <summary>Chase: she runs (opening, her stern to us) — go after her (straight, full sail, chain liked ×1.5) for 40 s.</summary>
        bool ChaseDecision(float dist, bool inFight, bool hurt, float rel)
        {
            if (chaseUntil > Time.time) return true;
            var cap = Cap;
            if (hurt || Time.time < chaseRollAt || target.Helm == null || target.Damage == null) return false;
            float away = Vector3.Dot(Flat(target.Velocity), Flat(target.transform.position - transform.position).normalized);
            if (away < 1f || rel < 110f || dist < IdealRange(ammo) * 1.1f) return false;
            chaseRollAt = Time.time + Cap.RollHold(30f);
            float edge = helm.polar != null ? helm.TargetSpeed - target.Helm.TargetSpeed : 0f;
            float herDamage = Mathf.Max(1f - target.Damage.HullHealth, 1f - target.Damage.Crew / (float)Mathf.Max(1, target.Damage.crewMax));
            // 2026-12-11 (v33): her AI retreating — she gives up the fight, a win is on the table: +0.3 to the worth. Run
            // "knipel": 23% of mirror battles ended in an escape (the runner's hull 53%), half the chase rolls were "let her go"
            if (targetAIOf != target) { targetAIOf = target; targetAI = target.GetComponent<ShipAI>(); }
            bool sheRetreats = targetAI != null && targetAI.CurrentMode == Mode.Retreat;
            float e = Mathf.Clamp01(0.5f * Mathf.InverseLerp(-1f, 1.5f, edge) + 0.4f * herDamage + (sheRetreats ? 0.3f : 0f));
            if (!Decide($"a chase (she opens at {away:F1} m/s)", "переслідування втікача", For(Trick.Chase), e,
                        "AI: chase", "AI: let her go", Trick.Chase, $"він відходить {away:F1} м/с, наша перевага в ході {edge:+0.0;-0.0} м/с",
                        riskHP: HerFireHP(20f, dist, ChaseExposure(rel), false) * chaseRiskScale, window: 40f)) return false;
            chaseUntil = Time.time + 40f;
            BeginPlan(Plan.Chase);
            return true;
        }

        /// <summary>
        /// v39 (2026-12-11, the user): she runs (HerRunning: his chase, or her running seen) — a roll 15…85% by Predation,
        /// held RollHold(30 s): "press the chase" — all sail whatever the turns (no tier taken in) and chain at her rig
        /// ×3.5 in the draw (×2.5 without). Run arena_121126_2: the runner made 8.6 m/s, the pursuer 8.2.
        /// </summary>
        void ChasePressRoll(float dist, bool hurt)
        {
            if (hurt || !HerRunning(dist)) { chasePress = false; chasePressRollAt = -1f; return; }
            if (Time.time < chasePressRollAt) return;
            chasePressRollAt = Time.time + Cap.RollHold(30f);
            float lean = Cap.LeanOf(Axis.Predation);
            bool was = chasePress;
            chasePress = RollDecision(KChasePress) < lean;
            if (log && chasePress != was) Debug.Log($"[AI] {name}: chase — {(chasePress ? "all sail and chain after her" : "as before")} (Predation → {lean * 100f:F0}%)");
            if (chasePress != was) Think(chasePress ? $"женеться на всіх вітрилах, книпелі по рангоуту втікача (кидок {lean * 100f:F0}%)" : "погоня як була");
        }
        bool chasePress;
        float chasePressRollAt = -1f;

        /// <summary>
        /// v39 (2026-12-11, the user): no hits either way for 45 s, and he is ahead (she is 5% further down than he is, or he
        /// has dealt 3% more) — a roll 15…85% by Aggression, held RollHold(30 s): "back into the fight", closing to 0.75 of
        /// his range. Run arena_121126_2: 14% of battles "broke off" (150 s without a hit beyond 400 m, nobody running).
        /// </summary>
        bool ReEngageRoll(float dist, bool hurt)
        {
            float quiet = Time.time - Mathf.Max(recentLossAt, lastDealtAt, battleStart);
            bool ahead = Down(target.Damage) > Down(damage) + 0.05f || dealtTotal > lossTotal + 0.03f;
            if (hurt || runsNow || quiet < 45f || !ahead) { reEngage = false; reEngageRollAt = -1f; return false; }
            if (Time.time < reEngageRollAt) return reEngage;
            reEngageRollAt = Time.time + Cap.RollHold(30f);
            float lean = Cap.LeanOf(Axis.Aggression);
            reEngage = RollDecision(KReEngage) < lean;
            if (log) Debug.Log($"[AI] {name}: quiet for {quiet:F0} s and ahead — {(reEngage ? "back into the fight" : "stays off")} (Aggression → {lean * 100f:F0}%, {dist:F0} m)");
            Think(reEngage ? $"тиша {quiet:F0} с, а він попереду — назад у бій (кидок {lean * 100f:F0}%)" : $"тиша {quiet:F0} с — тримається осторонь (кидок {lean * 100f:F0}%)");
            return reEngage;
        }
        bool reEngage;
        float reEngageRollAt = -1f;

        /// <summary>Weather gauge: before the fight, from leeward, he may go round to her windward side first (90 s at most).</summary>
        bool WeatherGaugeDecision(float dist, bool inFight)
        {
            var wind = WindSystem.Instance;
            if (wind == null) return false;
            float windward = Vector3.Dot(Flat(transform.position - target.transform.position), -Flat(wind.DirectionVector).normalized);
            if (gaugeUntil > Time.time)
            {
                if (inFight || windward > IdealRange(ammo) * 0.5f)
                {
                    gaugeUntil = -1f;
                    Note("weather gauge: done", windward > 0f ? "навітряна позиція: вітер наш" : "навітряна позиція: бій почався раніше");
                    return false;
                }
                return true;
            }
            var cap = Cap;
            if (inFight || Time.time < gaugeRollAt) return false;
            gaugeRollAt = Time.time + Cap.RollHold(60f);
            float e = 0.5f * Mathf.InverseLerp(3f, 9f, wind.Speed) + 0.5f * (windward < 0f ? 1f : 0.2f);
            if (!Decide($"the weather gauge (wind {wind.Speed:F1} m/s, {(windward < 0f ? "we are to leeward" : "we have it")})", "вийти на навітряну позицію",
                        For(Trick.WeatherGauge), e, "AI: weather gauge", "AI: no weather gauge", Trick.WeatherGauge,
                        $"вітер {wind.Speed:F1} м/с, {(windward < 0f ? "ми під вітром" : "вітер уже наш")}", riskHP: HerFireHP(10f, dist) * gaugeRiskScale, window: 60f)) return false;
            gaugeUntil = Time.time + 90f;
            BeginPlan(Plan.Gauge);
            return true;
        }

        /// <summary>
        /// Hitting her while she repairs: her side toward us stays silent longer than 1.3 × her usual reload (her men are
        /// busy: guns load three times slower) — close in for 15 s.
        /// </summary>
        const float repairerFrom = 2f;   // M6.9.6: her side's silence, × her reload, before he weighs it (was 1.5)
        void HitRepairerDecision(float dist, bool inFight)
        {
            var cap = Cap;
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            if (!inFight || theirs == null || Time.time < hitRepRollAt || closeUntil > Time.time) return;
            var facing = SideFacing(theirs, transform.position);
            if (SeenGuns(theirs, facing) == 0) return;
            // Seen, not read off her (2026-12-10): how long that side has been silent with us in its arc and reach,
            // against her usual reload for the shot she last fired
            float slow = SeenSilence(theirs, facing, dist);
            // M6.9.6 (RepairerWorth, accepted 2026-12-13, #104): weighed once her silence is worth something (2× her reload,
            // worth 0.33), not the moment it passes 1.5× (worth 0: every first roll was "not even considered" and then held
            // 30 s; ref1: the slope of "yes" on the leaning +0.17 / −0.04 / −0.14, Easy / Normal / Hard)
            if (slow < repairerFrom) return;
            hitRepRollAt = Time.time + Cap.RollHold(30f);
            if (Decide($"pressing her while her guns are slow ({slow:F1}× her reload)", "тиснути, поки ворог ремонтується", For(Trick.HitRepairer),
                       Mathf.InverseLerp(1.5f, 3f, slow), "AI: hit the repairer", "AI: leave the repairer", Trick.HitRepairer,
                       $"його борт мовчить {slow:F1}× довше звичайного", riskHP: HerFireHP(15f, Mathf.Min(dist, IdealRange(AmmoKind.Grape))) * hitRepairerRiskScale, window: 30f))
            {
                closeUntil = Time.time + 15f;
                BeginPlan(Plan.Close);
            }
        }

        /// <summary>
        /// v39: 0..1, how good a moment this is to send all hands to the pumps with her in reach, and why — the best of:
        /// her side toward us reloading (4 → 12 s still to go), silent 1.5 → 3× her reload (she may be repairing), far
        /// off (0.6 → 0.9 of our reach), unable to turn (EnemyHelplessness; less the nearer she is to going down — then
        /// finishing her is worth more), or past us: the time she needs to bring a side to bear on us (4 → 15 s).
        /// </summary>
        float TacRepairWindow(out string what, out string whatUa, out bool helpless)
        {
            string w = "", wUa = "";
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            float dist = Flat(target.transform.position - transform.position).magnitude;
            float best = 0f;
            helpless = false;
            // v40 (2026-12-12, M6.9.6): abeam of her (50-130° off her bow) within her reach — no window at all: runs
            // v39b_check + v39c_check, the move scored −2…−10 there whatever he chose (+4…+10 off her bow or stern)
            Vector3 hb = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            float relHer = Vector3.Angle(Flat(hb), Flat(transform.position - target.transform.position));
            if (relHer > 50f && relHer < 130f && InHerReach()) { what = "abeam of her"; whatUa = "навпроти його борту"; return 0f; }
            void Take(float v, string en, string ua) { if (v > best) { best = v; w = en; wUa = ua; } }
            if (theirs != null)
            {
                var facing = SideFacing(theirs, transform.position);
                // v40: "her side reloading" is gone — 1-8 s left of a ~12 s reload against a ~40 s repair: −16…−25 in
                // both runs, yes or no (M6.9.6)
                float slow = SeenSilence(theirs, facing, dist);
                Take(Mathf.InverseLerp(1.5f, 3f, slow), $"her guns silent {slow:F1}× her reload", $"його борт мовчить {slow:F1}× довше звичайного");
            }
            Take(Mathf.InverseLerp(0.6f, 0.9f, dist / Mathf.Max(range[(int)AmmoKind.Round], 1f)), $"she is far, {dist:F0} m", $"він далеко, {dist:F0} м");
            float herHull = target.Damage != null ? target.Damage.HullHealth : 1f;
            float cantTurn = enemyHelpless * Mathf.Lerp(0.3f, 1f, herHull);
            Take(cantTurn, "she can't turn", "він не може повернути");
            float swing = HerSwingToBear(out float rate);
            Take(Mathf.InverseLerp(4f, 15f, swing), $"she needs {swing:F0} s to bring a side round", $"йому {swing:F0} с, щоб повернути борт до нас");
            helpless = best > 0f && best == cantTurn;
            what = w; whatUa = wUa;
            return best;
        }

        /// <summary>Seconds she needs to bring a broadside to bear on us (we within 50-130° off her bow): 0 when one bears.</summary>
        float HerSwingToBear(out float rate)
        {
            rate = target.Helm != null ? Mathf.Max(target.Helm.TurnRateNow, 0.3f) : 3f;
            Vector3 bow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            float rel = Vector3.Angle(Flat(bow), Flat(transform.position - target.transform.position));
            float need = rel < 50f ? 50f - rel : rel > 130f ? rel - 130f : 0f;
            return need <= 0f ? 0f : 2f + need / rate;
        }

        /// <summary>
        /// v39 (the user: "he must be able to stop the repair after 20 s if it gets dangerous"): a tactical repair under way
        /// 20 s or more is called off when her loaded side bears on us within 0.7 of our reach, or we lost 3%+ (men + hull)
        /// in the last seconds — unless the water is urgent. Then no new tactical repair for RollHold(20 s).
        /// </summary>
        void TacRepairAbort(float flood)
        {
            if (!tacRepairing || target == null || crewOrders.Duty != CrewDuty.Leaks || Time.time - tacStart < 20f) return;
            if (flood >= Mathf.Max(Cap.RepairFlood, 0.5f)) return;
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            float dist = Flat(target.transform.position - transform.position).magnitude;
            bool loadedBears = theirs != null && SeenWait(theirs, SideFacing(theirs, transform.position)) < 1.5f
                               && HerSwingToBear(out _) < 3f && dist < range[(int)AmmoKind.Round] * 0.7f;
            float lately = recentLoss * Mathf.Exp(-(Time.time - recentLossAt) / 4f);
            if (!loadedBears && lately < 0.03f) return;
            if (!crewOrders.CancelJob()) return;
            tacRepairing = false;
            tacRollAt = Time.time + Cap.RollHold(20f);
            string why = loadedBears ? "her loaded side bears on us" : $"we lost {lately * 100f:F0}% just now";
            if (log) Debug.Log($"[AI] {name}: decision — tactical repair CALLED OFF after {Time.time - tacStart:F0} s ({why})");
            Think($"рішення — тактичний ремонт ПЕРЕРВАНО через {Time.time - tacStart:F0} с ({(loadedBears ? "заряджений борт ворога дивиться на нас" : "щойно втратили " + (lately * 100f).ToString("F0") + "%")})");
        }

        /// <summary>
        /// All-hands jobs, the same ones the player orders (timed, cannot be called off, one at a time). A fire: once it
        /// has taken hold the captain weighs it: in the thick of a fight he keeps the men at the guns a while longer
        /// (5-9 s), out of it he sends them at once (1-3 s); a fire eating the hull fast, the hull nearly gone, or a captain
        /// who fears fire, at once. Repairs when the hold fills past his limit (sooner while running away), or when a mast
        /// is badly hurt and she runs. Not urgent and in her reach: a tactical repair (trick) or putting it off (a decision).
        /// </summary>
        void ChooseDuty(float flood, bool inFight)
        {
            if (crewOrders == null) { fireNoticed = -1f; return; }
            if (crewOrders.Busy)
            {
                fireNoticed = -1f;
                if (tacRepairUntil > 0f) { tacRepairing = true; tacRepairUntil = -1f; }
                TacRepairAbort(flood);
                return;
            }
            var cap = Cap;
            var fire = crewOrders.GetComponent<ShipFire>();
            if (fire != null && fire.Count > 0 && crewOrders.FireReadyIn <= 0f)
            {
                if (fireNoticed < 0f)
                {
                    fireNoticed = Time.time;
                    // 2026-12-10 (M3.11): a fire heating a magazine is urgent for every captain
                    bool urgent = fire.TotalSize > 2.2f || (damage != null && damage.HullHealth < 0.25f) || cap.Has(Habit.FearsFire);
                    fireDelay = urgent ? 0f : inFight ? RollRange(BattleRng.Src.FireDelay, 5f, 9f, KFireDelay) : RollRange(BattleRng.Src.FireDelay, 1f, 3f, KFireDelay);
                    // A fire by a magazine: 0..5 s by his risk and nerve (M6.14)
                    if (!urgent && damage != null && damage.MagazineHeat > 0f) fireDelay = Mathf.Min(fireDelay, cap.MagazineFireDelay);
                    if (log) Debug.Log($"[AI] {name}: decision — fire aboard ({fire.Count} fires, size {fire.TotalSize:F1}, hull {damage?.HullHealth * 100f:F0}%): " +
                                       $"{(urgent ? "urgent, all hands at once" : inFight ? $"in the fight, guns first, all hands in {fireDelay:F1} s" : $"all hands in {fireDelay:F1} s")}");
                    Think($"рішення — пожежа на борту ({fire.Count} вогнищ, корпус {damage?.HullHealth * 100f:F0}%): " +
                          $"{(urgent ? (cap.Has(Habit.FearsFire) ? "боїться вогню — всі гасити одразу" : "терміново, всі гасити") : inFight ? $"бій, спершу гармати, всі гасити через {fireDelay:F0} с" : $"всі гасити через {fireDelay:F0} с")}");
                }
                if ((Time.time - fireNoticed >= fireDelay || (damage != null && damage.MagazineHeat > 0f && Time.time - fireNoticed >= cap.MagazineFireDelay)) && crewOrders.StartJob(CrewDuty.Fire))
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
            // 2026-12-10 (M3.12): the rudder nearly gone with her in reach — mend it now, he can't manoeuvre
            bool rudder = damage != null && target != null && damage.RudderHealth < cap.RudderRepairAt && Flat(target.transform.position - transform.position).magnitude < range[(int)AmmoKind.Round];
            // More holes than the carpenters can handle: the water only gains, so all hands once it starts to tell
            // 2026-12-10: at 8…25% water by his character (was 8% for everyone: a captain who "mends later" spent 66 s of a
            // 237 s battle with all hands at the leaks at 8-9% water)
            float overAt = cap.OverwhelmedFlood;
            bool overwhelmed = damage != null && damage.NeedsAllHands && flood > overAt;
            float repairAt = cap.RepairFlood;   // his character: all hands at this much water in a fight (M6.9.5)
            bool repair = (leaking && (overwhelmed || flood > repairAt || (flood > Mathf.Min(0.2f, repairAt) && mode == Mode.Retreat))) || (masts && (mode == Mode.Retreat || !inFight)) || rudder;
            string why = "", whyUa = "";
            if (repair)
            {
                whyUa = "ремонт: " + (leaking ? $"{damage.UnderwaterHoles} пробоїн під водою, " : "") + $"води {flood * 100f:F0}%" +
                        (overwhelmed ? ", теслярі не встигають" : "") + (masts ? $", щогли впали {damage.FallenMasts} / пошкоджені" : "") +
                        (mode == Mode.Retreat ? ", відступ" : "") + (rudder ? $", стерно розбите ({damage.RudderHealth * 100f:F0}%)" : "");
                why = "repairs: ";
                if (leaking) why += $"{damage.UnderwaterHoles} holes under water, ";
                why += $"flooding {flood * 100f:F0}%";
                if (overwhelmed) why += ", the carpenters can't keep up";
                if (masts) why += $", masts down {damage.FallenMasts}/hurt";
                if (rudder) why += $", rudder shot away ({damage.RudderHealth * 100f:F0}%)";
                why += $", {mode}";
            }
            else if (leaking || masts)
            {
                whyUa = "ремонт поки ні: " + (leaking ? $"{damage.UnderwaterHoles} пробоїн, води {flood * 100f:F0}% (всі на ремонт з {repairAt * 100f:F0}%, у відступі з 20%" +
                        (damage.NeedsAllHands ? $", або з {overAt * 100f:F0}%, коли теслярі не встигають" : "") + ")" : "") +
                        (masts ? (leaking ? "; " : "") + "щогли лагодить у відступі або поза боєм" : "");
                why = "no repairs yet: ";
                if (leaking)
                {
                    why += $"{damage.UnderwaterHoles} holes, flooding {flood * 100f:F0}% (all hands at {repairAt * 100f:F0}%, or 20% running away";
                    if (damage.NeedsAllHands) why += $", or {overAt * 100f:F0}% when the carpenters can't keep up";
                    why += ")";
                }
                if (masts) why += (leaking ? "; " : "") + "masts to mend (running away or out of the fight)";
            }
            // Logged when the situation changes (not every time a number in it moves)
            string key = repair ? (rudder ? "repair rudder" : "repair") : $"{(leaking ? "holes" : "")}{(masts ? "masts" : "")}{(overwhelmed ? "+" : "")}";
            if (log && why.Length > 0 && key != loggedDutyWhy)
            {
                Debug.Log($"[AI] {name}: decision — {why}");
                Think($"рішення — {whyUa}");
            }
            loggedDutyWhy = why.Length > 0 ? key : "";
            bool urgentWater = flood >= Mathf.Max(repairAt, 0.5f) || (overwhelmed && flood > 0.3f) || rudder;
            if (!repair) tacRepairUntil = -1f;   // nothing to repair any more: no reason to keep stern to her
            // Tactical repair (trick), v39 (2026-12-11, the user): weighed only when there is a window — her side toward us
            // reloading, her guns silent longer than her reload (she may be repairing: seen, not read off her), she far off,
            // she can't turn, or she has gone past and needs long to bring a side round (TacRepairWindow). Yes: all hands at
            // once and stern to her while they work; called off after 20 s if it turns dangerous (TacRepairAbort). It was:
            // stern to her for up to 25 s first, then all hands — run arena_121126_2: score yes −3.1 / no +1.3, coin −11.5 /
            // +1.9, real loss 1.66× what he reckoned (M6.9.6)
            if (repair && !urgentWater && target != null && InHerReach() && Time.time > tacRollAt)
            {
                float window = TacRepairWindow(out string what, out string whatUa, out bool helplessWindow);
                if (window >= 0.2f)
                {
                    tacRollAt = Time.time + Cap.RollHold(20f);
                    float e = window * (1f - 0.5f * Mathf.Clamp01(flood / Mathf.Max(repairAt * 1.3f, 0.05f)));
                    float tdist = Flat(target.transform.position - transform.position).magnitude;
                    if (Decide($"a tactical repair (flooding {flood * 100f:F0}%, {what})", "тактичний ремонт: зараз, поки " + whatUa, For(Trick.TacticalRepair), e,
                               "AI: tactical repair", "AI: plain repair", Trick.TacticalRepair, $"води {flood * 100f:F0}%, {whatUa}",
                               riskHP: HerFireHP(15f, tdist, 0.8f) * tacRepairRiskScale, window: 40f)
                        && crewOrders.StartJob(CrewDuty.Leaks))
                    {
                        tacRepairing = true;
                        tacStart = Time.time;
                        // v40 (M6.9.6): she can't turn — he repairs in her dead arc, not stern to her (that window's "yes"
                        // scored −5…−18 in runs v39b_check, v39c_check)
                        tacInArc = helplessWindow;
                        BeginPlan(Plan.TacRepair);
                        if (log) Debug.Log($"[AI] {name}: decision — ALL HANDS TO REPAIRS, tactical ({what})");
                        Think($"рішення — ВСІ НА РЕМОНТ, тактичний ({whatUa})");
                        return;
                    }
                }
                else tacRollAt = -1f;   // no window: the first roll comes as soon as there is one
            }
            // In her reach and nothing urgent: he may put it off (the guns would load three times slower). v39 (2026-12-11,
            // the user: "a serious problem, look into it and fix the rules"): run v39_check — yes −7.1 / no −0.8, worse in
            // every situation but one: close (< 200 m) with little water. Putting off pays only for the broadside it saves:
            // our loaded side bears on her now or within a few seconds, close enough to hurt, little water. Elsewhere there
            // is nothing to weigh (no roll). It was: worth (1 − water / repair line) × (our side loaded ? 1 : 0.6) — rolled
            // every 12 s in her reach, wherever she was (M6.9.6)
            float deferWorth = repair && !urgentWater && target != null && InHerReach() ? DeferWorth(flood, repairAt) : 0f;
            if (deferWorth <= 0f) deferRollAt = -1f;   // no chance now: the first roll comes as soon as there is one
            if (deferWorth > 0f || Time.time < deferUntil)
            {
                if (deferWorth > 0f && Time.time > deferRollAt)
                {
                    deferRollAt = Time.time + Cap.RollHold(12f);
                    float e = deferWorth;
                    bool wait = Decide($"putting off the repairs in the enemy's reach (flooding {flood * 100f:F0}%)", "відкласти ремонт під гарматами ворога",
                                       For(Act.Patience), e, "AI: put off repairs", "AI: repair under fire", null, $"води {flood * 100f:F0}%",
                                       riskHP: DeferRiskHP(flood), window: 30f);
                    deferUntil = wait ? Time.time + 12f : -1f;
                    if (wait) BeginPlan(Plan.Defer);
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
        /// more than 5 s and ours loaded (or nearly): he may close in to grapeshot range while it lasts — worth: whether he
        /// gets there before she is loaded again and how much better grape is now. Her side loaded and ours empty for more
        /// than 3 s: he may turn bow or stern to her — worth: how long ours still takes and how close she is. Each window is
        /// weighed once (MECHANICS.md M6.9.4).
        /// </summary>
        void ReloadWindows(float dist, bool inFight, bool mayClose = true)
        {
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            if (theirs == null || cannons == null || !inFight) return;
            var cap = Cap;
            var facing = SideFacing(theirs, transform.position);
            float herWait = SeenGuns(theirs, facing) > 0 ? SeenWait(theirs, facing) : float.PositiveInfinity;
            float ourWait = Mathf.Min(Wait(Broadside.Port), Wait(Broadside.Starboard));
            float grape = IdealRange(AmmoKind.Grape);
            if (!mayClose) closeUntil = Mathf.Min(closeUntil, Time.time);   // running or hurt: no closing in (2026-12-08)
            if (mayClose && herWait > 5f && ourWait < 2f && dist > grape && Time.time > windowRolledAt)
            {
                float window = Mathf.Min(herWait, 15f);
                windowRolledAt = Time.time + window;
                float closeTime = Mathf.Max(dist - grape, 0f) / Mathf.Max(helm.TargetSpeed, 2f);
                float fits = Mathf.Clamp01(window / Mathf.Max(closeTime, 1f));
                float cur = lastWorth[(int)ammo];
                float grapeEdge = cur > 0f ? Mathf.InverseLerp(0.8f, 1.5f, lastWorth[(int)AmmoKind.Grape] / cur) : 0.5f;
                if (Decide($"closing in for grape (her {facing} side empty for {Mathf.Min(herWait, 99f):F0} s, {closeTime:F0} s to get there)",
                           "зблизитись на картеч, поки борт ворога порожній", For(Act.Bold), 0.6f * fits + 0.4f * grapeEdge,
                           "AI: close in", "AI: keep the range", null, $"його борт порожній ще {Mathf.Min(herWait, 99f):F0} с, дійти — {closeTime:F0} с",
                           // × closeInRiskScale (v39): run arena_121126_2 — real loss / reckoned 1.56 (yes) and 1.48 (no)
                           riskHP: HerFireHP(closeTime + 3f, grape) * closeInRiskScale, window: Mathf.Clamp(closeTime + 12f, 20f, 45f)))
                {
                    closeUntil = Time.time + window;
                    BeginPlan(Plan.Close);
                }
            }
            float reach = range[(int)AmmoKind.Round];
            // Memory (M6.11): bow or stern to her is how she raked us — not again
            bool raked = cap.CounterNeeds > 0 && rakedUs >= cap.CounterNeeds;
            if (herWait <= 0.5f && ourWait > 3f && dist < reach && Time.time > shyRolledAt && !raked)
            {
                shyRolledAt = Time.time + ourWait;
                float e = 0.5f * Mathf.InverseLerp(3f, 12f, ourWait) + 0.5f * Mathf.InverseLerp(reach, 0.4f * reach, dist);
                if (Decide($"turning bow or stern to her loaded {facing} side (ours empty for {ourWait:F0} s)", "відвернути від зарядженого борту ворога",
                           For(Act.Shy), e, "AI: turn away", "AI: hold on", null, $"наш борт порожній ще {ourWait:F0} с, до нього {dist:F0} м"))
                    shyUntil = Time.time + Mathf.Min(ourWait, 12f);
            }
            if (herWait < 1f) closeUntil = Mathf.Min(closeUntil, Time.time);   // she is loaded again: back to the range
            if (ourWait < 0.5f) shyUntil = Mathf.Min(shyUntil, Time.time);       // we are loaded again
        }

        // ------------------------------------------------------------------ ramming (MECHANICS.md M16.4)

        float ramUntil = -1f, ramRolledAt = -1f;
        Vector3 ramAim;

        // ------------------------------------------------------------------ the wind in a turn (MECHANICS.md M6.7)

        bool farFromHer;    // v36: Navigate — far from her and wanting the range: TurnChoice counts the ground each way loses
        float farLine;      // ...the heading to her
        bool readsWind = true;   // always since 2026-12-10 (his seamanship is the mistake in it: windBias)
        int turnSign;               // the way round the helm takes: +1 / -1, 0 = the shorter way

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
                TurnStep(wind, sign, Mathf.Min(5f, total - done), done, sail, power, drag, ref v, ref t, ref h, ref eye);
            // M8.9: + the slow helm and swing (ShipHelmControl.TurnLag)
            float rate = helm.TurnRateAt(v, sail) * 0.85f;
            return t + helm.TurnLag(rate) + TurnTail(total, rate);
        }

        /// <summary>
        /// Metres made toward <paramref name="line"/> (a heading) on the way round, as TurnPath walks it: negative when the
        /// way carries her away (v36, M6.7). From the heading of the last <see cref="BuildSweep"/>, its whole steps read off it.
        /// </summary>
        float TurnGain(WindSystem wind, float to, int sign, float line)
        {
            float total = sign > 0 ? Mathf.Repeat(to - sweepFrom, 360f) : Mathf.Repeat(sweepFrom - to, 360f);
            if (total < 1f) return 0f;
            int o = sign > 0 ? 0 : SweepSteps + 1;
            float v = sweepV[o], t = sweepT[o], h = sweepH[o], gain = 0f;
            bool eye = false;
            int n = 0;
            float vw = v, tw = t, hw = h, walked = 0f;   // -arenaVerify: the same walked in full
            for (float done = 0f; done < total; done += 5f)
            {
                float t0 = t, v0 = v, h0 = h;
                if (VerifySweep)
                {
                    float tw0 = tw, vw0 = vw, hw0 = hw;
                    TurnStep(wind, sign, Mathf.Min(5f, total - done), done, sweepSail, sweepPower, sweepDrag, ref vw, ref tw, ref hw, ref eye);
                    walked += 0.5f * (vw0 + vw) * (tw - tw0) * Mathf.Cos(Mathf.DeltaAngle(line, 0.5f * (hw0 + hw)) * Mathf.Deg2Rad);
                }
                if (done + 5f < total && ++n <= SweepSteps) { t = sweepT[o + n]; v = sweepV[o + n]; h = sweepH[o + n]; }
                else TurnStep(wind, sign, Mathf.Min(5f, total - done), done, sweepSail, sweepPower, sweepDrag, ref v, ref t, ref h, ref eye);
                gain += 0.5f * (v0 + v) * (t - t0) * Mathf.Cos(Mathf.DeltaAngle(line, 0.5f * (h0 + h)) * Mathf.Deg2Rad);
            }
            if (VerifySweep) CheckPlan("ground made in a turn", gain, walked);
            return gain;
        }

        /// <summary>One step of <see cref="TurnPath"/>: <paramref name="d"/> degrees further round, with what it does to her speed.</summary>
        void TurnStep(WindSystem wind, int sign, float d, float done, float sail, float power, float drag, ref float v, ref float t, ref float h, ref bool eye)
        {
            float dt = turnPlanScale * d / Mathf.Max(helm.TurnRateAt(v, sail, planState) * 0.85f * (done >= 90f ? longSwingShare : 1f), 0.2f);
            if (VerifySweep) CheckPlan("turn rate", helm.TurnRateAt(v, sail, planState), helm.TurnRateAt(v, sail));
            float twa = wind.TrueWindAngle(Dir(h + sign * d * 0.5f));
            if (twa < 30f) eye = true;
            float target = helm.PolarSpeed(twa, wind.Speed) * sail * power;
            v = WayAfter(v, target, drag, dt);
            t += dt;
            h += sign * d;
        }

        /// <summary>
        /// Her way after <paramref name="dt"/> s toward <paramref name="target"/> m/s, by the same law as the physics
        /// (ShipHelmControl.WayRate: the hull carries its way, M7.7, v45), in steps of at most 0.5 s, never past the target.
        /// </summary>
        float WayAfter(float v, float target, float drag, float dt)
        {
            int n = Mathf.Clamp(Mathf.CeilToInt(dt / 0.5f), 1, 60);
            float h = dt / n;
            for (int i = 0; i < n; i++)
            {
                if (VerifySweep) CheckPlan("way", helm.WayRate(v, target, planState), helm.WayRate(v, target, drag));
                float nv = v + helm.WayRate(v, target, planState) * h;
                v = v < target ? Mathf.Min(nv, target) : Mathf.Max(nv, target);
                if (Mathf.Abs(v - target) < 1e-3f) break;
            }
            return Mathf.Max(v, 0f);
        }

        /// <summary>Seconds to get 90% of the way lost back, from <paramref name="from"/> to <paramref name="to"/> m/s, by the
        /// physics' law (ShipHelmControl.WayRate, M7.7, v45); 0 when there is none to get back.</summary>
        float WayBackTime(float from, float to, float drag)
        {
            if (to <= from + 0.01f) return 0f;
            float goal = from + 0.9f * (to - from), v = Mathf.Max(from, 0f), t = 0f;
            const float dt = 0.25f;
            while (v < goal && t < 60f)
            {
                v += Mathf.Max(helm.WayRate(v, to, planState), 0.01f) * dt;
                t += dt;
            }
            return t;
        }

        // The whole circle walked once each way from the present heading, in TurnPath's own 5° steps: the time, speed and
        // heading after each. ChooseHeading weighs 72 headings, each by TurnPath both ways — 72 × 72 steps, most of what
        // Navigate cost (2.4 ms a call, 2026-12-10). The same numbers are read off this instead: a heading's way is the
        // whole steps before it and one last part step (MECHANICS.md M20.2).
        const int SweepSteps = 72;
        readonly float[] sweepT = new float[2 * (SweepSteps + 1)], sweepV = new float[2 * (SweepSteps + 1)], sweepH = new float[2 * (SweepSteps + 1)];
        readonly bool[] sweepEye = new bool[2 * (SweepSteps + 1)];
        float sweepSail, sweepPower, sweepDrag, sweepFrom;
        bool sweepReady;                          // built in this Navigate
        ShipHelmControl.PlanState planState;      // her turning and way, read at the start of this Navigate
        /// <summary>Arena's check (-arenaVerify): every time read off the sweep is compared with TurnPath walked in full.</summary>
        public static bool VerifySweep;

        /// <summary>-arenaVerify (#255): what is read once for a whole plan, compared with the same read afresh.</summary>
        public static int PlanChecks, PlanMismatches;
        void CheckPlan(string what, float quick, float slow)
        {
            PlanChecks++;
            if (quick == slow) return;
            if (++PlanMismatches <= 20) Debug.LogError($"[AI] {name}: {what} read once {quick:R}, afresh {slow:R}");
        }

        /// <summary>The sweep from this heading, walked once a Navigate (#255: the volley plans and the way round read it too).</summary>
        void BuildSweep(WindSystem wind, float from)
        {
            if (sweepReady && sweepFrom == from) return;
            sweepReady = true;
            sweepFrom = from;
            sweepSail = helm.SailSet;
            sweepPower = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            sweepDrag = rb != null ? rb.linearDamping : 0.4f;
            for (int way = 0; way < 2; way++)
            {
                int sign = way == 0 ? 1 : -1, o = way * (SweepSteps + 1);
                float v = Mathf.Max(helm.Speed, 0f), t = 0f, h = from;
                bool eye = false;
                sweepT[o] = t; sweepV[o] = v; sweepH[o] = h; sweepEye[o] = eye;
                for (int n = 1; n <= SweepSteps; n++)
                {
                    TurnStep(wind, sign, 5f, (n - 1) * 5f, sweepSail, sweepPower, sweepDrag, ref v, ref t, ref h, ref eye);
                    sweepT[o + n] = t; sweepV[o + n] = v; sweepH[o + n] = h; sweepEye[o + n] = eye;
                }
            }
        }

        /// <summary><see cref="TurnPath"/> from the heading of the last <see cref="BuildSweep"/>, read off it.
        /// <paramref name="lagShare"/> (#142, HeadingCost): the share of the helm's start-up lag (TurnLag) counted — less
        /// than 1 when a turn that way is already under way; 1 = as TurnPath.</summary>
        float SweepPath(WindSystem wind, float to, int sign, out bool eye, float lagShare = 1f)
        {
            eye = false;
            float total = sign > 0 ? Mathf.Repeat(to - sweepFrom, 360f) : Mathf.Repeat(sweepFrom - to, 360f);
            if (total < 1f) return 0f;
            int whole = 0;
            float done = 0f;
            while (done + 5f < total && whole < SweepSteps) { done += 5f; whole++; }   // the steps TurnPath takes in full
            int o = (sign > 0 ? 0 : SweepSteps + 1) + whole;
            float v = sweepV[o], t = sweepT[o], h = sweepH[o];
            eye = sweepEye[o];
            TurnStep(wind, sign, Mathf.Min(5f, total - done), done, sweepSail, sweepPower, sweepDrag, ref v, ref t, ref h, ref eye);
            float rate = helm.TurnRateAt(v, sweepSail, planState) * 0.85f;
            float lag = helm.TurnLag(rate);
            float result = t + (lagShare >= 1f ? lag : lag * lagShare) + TurnTail(total, rate);   // as TurnPath (lagShare 1)
            if (VerifySweep)
            {
                float full = TurnPath(wind, sweepFrom, to, sign, out bool eyeFull);
                if (lagShare < 1f) full -= lag * (1f - lagShare);
                if (Mathf.Abs(full - result) > 1e-4f * Mathf.Max(1f, full) || eyeFull != eye)
                    Debug.LogError($"[AI] sweep mismatch: to {to}, sign {sign}: read {result} (eye {eye}), walked {full} (eye {eyeFull})");
            }
            return result;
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
            BuildSweep(wind, cur);
            float a = SweepPath(wind, to, shorter, out bool eyeA), b = SweepPath(wind, to, -shorter, out bool eyeB);
            // 2026-12-11 (v36, M6.7): far from her and wanting the range, the ground each way loses counts too — the metres
            // it carries her away from her (or toward) on the way round, as the seconds it takes to make them good again.
            // Run "v35_check2": at 350 m+ the bow was over 100° off the line to her 43% of the time, mostly turning back to
            // her after a rake or a broadside — 44% of that the long way round, downwind, away from her at 8 m/s
            if (farFromHer)
            {
                float vRef = Mathf.Max(helm.Speed, 4f);
                a -= TurnGain(wind, to, shorter, farLine) / vRef;
                b -= TurnGain(wind, to, -shorter, farLine) / vRef;
            }
            // His seamanship (2026-12-10; it was a coin: "reads the wind" or not): a way through the wind takes, as he
            // reckons it, (1 + his mistake of this battle) × what it will — a landsman tacks when he should wear, or the other way
            if (eyeA) a *= 1f + windBias;
            if (eyeB) b *= 1f + windBias;
            sign = b < a * 0.9f ? -shorter : shorter;   // the long way only when clearly quicker
            // A captain who never turns through the wind (habit): the way round that keeps off it, if there is one —
            // 2026-12-11 (v36, M6.9.4): unless it takes over twice as long. It was always: a 60° tack became a 300° wear,
            // and his turns cost him 1.1% of the exchange a battle where the others' made 4.1% (run "v35_check2")
            if (Cap.Has(Habit.NeverThroughWind) && eyeA != eyeB)
            {
                float keep = eyeA ? b : a, through = eyeA ? a : b;
                if (keep <= through * 2f) { sign = eyeA ? -shorter : shorter; return keep; }
                sign = eyeA ? shorter : -shorter;
                return through;
            }
            return Mathf.Min(a, b);
        }

        /// <summary>
        /// Weight of the Ram mode now. Weighed each time a ram is worth something (RamWorth over 0.2, at most once per
        /// ramCooldown) as a decision (M6.9.3: his leaning × the worth); once going, he holds to it while it is still
        /// worth something, until his stem strikes or the time runs out. Never when hurt.
        /// </summary>
        float RamDecision(float dist, bool inFight, bool hurt)
        {
            var col = ShipCollisions.Instance;
            if (col == null || target == null) return 0f;
            // The blow is struck: back to the guns (her side is right there)
            if (ramUntil > 0f && Time.time - col.LastBlow(team, target) < 3f)
            {
                ramUntil = -1f;
                ramRolledAt = Time.time + ramCooldown;
                Note("the ram is home, back to the guns", "таран вдався, назад до гармат");
                return 0f;
            }
            if (hurt || !inFight || dist > ramRange) { ramUntil = Mathf.Min(ramUntil, -1f); return 0f; }
            float worth = RamWorth(out Vector3 aim, out float closing, out float t, out float rake);
            float net = worth - Cap.RiskDread * RiskOf(rake);
            if (ramUntil > Time.time)
            {
                // Holding on; a moment's dip (the ships turning) keeps the last good aim. Whether to give it up is the
                // plans' rule (ReviewPlans, M6.10): poor for his abort delay, or going badly
                if (net > Cap.PlanHold) ramAim = aim;
                return 1.3f + 0.3f * Mathf.Clamp01(net);
            }
            if (arenaRam)
            {
                // The arena's "ram" (M20.13, #140; never in the game): the plan begins as on a "yes" below, unrolled
                arenaRam = false;
                ramRolledAt = Time.time + ramCooldown;
                lastNet = Mathf.Clamp01(net); lastRiskHP = rake;
                if (log) Debug.Log($"[AI] {name}: arena: a ram appointed (in {t:F0} s at {closing:F1} m/s, worth {worth:F2}, net {net:F2})");
                ramUntil = Time.time + t + 10f;
                ramAim = aim;
                BeginPlan(Plan.Ram);
                return 1.3f + 0.3f * Mathf.Clamp01(net);
            }
            if (net <= 0.2f || Time.time < ramRolledAt) return 0f;
            ramRolledAt = Time.time + ramCooldown;
            col.Reckon(team, target, closing, out float hpHer, out float hpUs, out float holes);
            bool sinks = target.Damage != null && hpHer >= target.Damage.HullHP;
            bool go = Decide($"a ram (in {t:F0} s at {closing:F1} m/s into her side, reckoned −{hpHer:F0} HP and {holes:F2} m² of holes to her{(sinks ? ", sinks her" : "")}, −{hpUs:F0} HP to us; her fire on the way in −{rake:F0} HP)",
                             "таран", For(Act.Ram), worth, "AI: ram", "AI: no ram", null,
                             $"за {t:F0} с, {closing:F1} м/с у борт; йому −{hpHer:F0} HP і пробоїни {holes:F2} м²{(sinks ? " — потопить" : "")}, нам −{hpUs:F0} HP; " +
                             $"його вогонь на підході −{rake:F0} HP", riskHP: rake, window: Mathf.Clamp(t + 10f, 20f, 60f));
            if (!go) return 0f;
            ramUntil = Time.time + t + 10f;
            ramAim = aim;
            BeginPlan(Plan.Ram);
            return 1.3f + 0.3f * Mathf.Clamp01(net);
        }

        /// <summary>
        /// 0..1: how much a ram is worth now, judged on what is seen — where her middle will be when we reach it at the
        /// speed we can make on that heading, how square our stem meets her side there and how fast we close into it;
        /// the blow as ShipCollisions reckons it (HP to her less HP to us, her holes), against what a good broadside does
        /// (~300 HP). Her loaded side looking at us on the way in (she rakes our bow) makes it worth less; an enemy who
        /// can't turn out of the way, more. Her fire on the way in is the risk (<paramref name="rakeHP"/>), weighed apart
        /// (2026-12-09, M6.10: it was taken off the worth here).
        /// </summary>
        float RamWorth(out Vector3 aim, out float closing, out float t, out float rakeHP)
        {
            aim = default; closing = 0f; t = 0f; rakeHP = 0f;
            var col = ShipCollisions.Instance;
            var wind = WindSystem.Instance;
            if (col == null || wind == null || target == null || target.Body == null || rb == null) return 0f;
            Vector3 pos = transform.position, tp = target.transform.position, tv = Flat(target.Velocity);
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float v = Mathf.Max(helm.Speed, minRamSpeed);
            Vector3 dir = Vector3.zero;
            t = Flat(tp - pos).magnitude / v;
            // v39 (2026-12-11, the user: "read the failed rams and improve"): our own swing onto the ram heading is part of
            // the time — she sails on while we come round. Run v39_check: 906 rams, 86% decided with her 45°+ off our bow
            // (the swing alone p50 15-37 s), the stem struck in 3-6% of those and 26% of those within 45°; the ram was
            // given up "no longer worth it" when the swing had left her abeam of us, closing at 0 (M16.4)
            Vector3 bowNow = helm.Bow;
            float swing = 0f;
            for (int i = 0; i < 4; i++)
            {
                aim = tp + tv * t;
                dir = Flat(aim - pos);
                float d = dir.magnitude;
                if (d < 1f) return 0f;
                dir /= d;
                // The speed we can make on that heading (not more than we will have, picking up way)
                float vh = helm.PolarSpeed(wind.TrueWindAngle(dir), wind.Speed) * power;
                v = Mathf.Max(0.5f * (Mathf.Max(helm.Speed, 0f) + vh), 0.1f);
                swing = TurnTime(Vector3.Angle(Flat(bowNow), dir));
                // While she swings she still makes way along her bow: that much less to go
                float made = Mathf.Max(helm.Speed, 0f) * swing * 0.5f;
                t = swing + Mathf.Max(d - made, 0f) / v;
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
            // Her side toward us fires at our bow all the way in and ours can't answer: every volley she gets off before
            // the blow (her guns × a share hitting × HP a ball) — the risk, weighed by Decide and the plans' rule
            // v41 (2026-12-12, M16.4): + her fire for ramAfterTime s (8) after the blow, alongside her (× ramRiskScale 1.7 and
            // 15 s were tried: run v41_check reckoned 342 HP against 172 lost). Run
            // v40_check, rams decided "yes" whose stem struck (n 18): reckoned 129 HP, lost 222 before the blow and 181
            // more after it within the window; no blow (n 45): reckoned 110, lost 147
            rakeHP = RamRakeHP(pos, t) * ramRiskScale + HerFireHP(ramAfterTime, 40f, 1f, false);
            float worth = (hpHer - hpUs) / 300f + holes / 0.08f * 0.2f;
            // The blow alone sinks her: the end of the fight is worth a lot
            if (target.Damage != null && hpHer >= target.Damage.HullHP) worth += 0.5f;
            worth += 0.25f * enemyHelpless;
            // v39 (2026-12-11, second look): she must be near his bow already. Run v39b_check (with the swing in the time):
            // 414 rams, the stem struck in 20% with her within 45° of his bow, 4% at 45-90°, 0% beyond — and 85% were
            // still decided beyond 45° (the aim point ahead of her looked near his bow). v40 (2026-12-12): for a helpless
            // enemy too — run v39c_check: 43 of 104 rams were decided beyond 70° through that bypass, and not one struck (M16.4)
            // M16.4 (RamReach, accepted 2026-12-13, #104; v44_main): the gate by the time to bring her onto his bow — his turn
            // (a share of the rate he has now) less her drift across his bow — not by the angle alone (was: full worth within
            // 40° of his bow, none past 70°): she slid away as he swung
            float off = Vector3.Angle(Flat(helm.Bow), Flat(tp - pos));
            Vector3 rel = Flat(tp - pos);
            Vector3 rv = tv - Flat(rb.linearVelocity);
            float drift = rel.sqrMagnitude > 1f
                ? Vector3.Cross(rel, rv).y / rel.sqrMagnitude * Mathf.Rad2Deg * Mathf.Sign(Vector3.SignedAngle(Flat(helm.Bow), rel, Vector3.up))
                : 0f;   // + = she slides away from his bow
            float net = RamYawShare * helm.TurnRateNow - drift;
            float tBow = net > 0.2f ? off / net : 999f;
            float bowGate = Mathf.InverseLerp(RamBowTimeNone, RamBowTimeFull, tBow);
            if (bowGate <= 0f && log && worth > 0f && Time.time - ramReachNotedAt > 10f)
            {
                ramReachNotedAt = Time.time;
                Debug.Log($"[AI] {name}: no ram: her bow-on in {tBow:F0} s (off {off:F0}°, she drifts {drift:F1}°/s of his {net:F1})");
            }
            return Mathf.Clamp01(worth) * Mathf.InverseLerp(0.5f, 0.85f, square) * RamMakesIt(t) * bowGate;
        }
        /// <summary>M16.4: the share of his turn rate now he can put into bringing her onto the bow.</summary>
        const float RamYawShare = 0.55f;
        /// <summary>M16.4: her bow-on in this long or more — no ram; within RamBowTimeFull — full worth, s.</summary>
        const float RamBowTimeNone = 15f, RamBowTimeFull = 8f;
        float ramReachNotedAt = -99f;

        /// <summary>
        /// v39 (2026-12-11, the user: "will I make it?"): 0..1, whether the stem gets there before she turns out of the way.
        /// She needs ramDodgeReact s to see it and ramDodgeAngle° at her turn rate now to swing clear: a ram reaching her in
        /// that time is sure (1), in 2.5× that time worthless (0); a ship that can't turn (dismasted, enemyHelpless) can't
        /// dodge. Run arena_121126_2: 1555 rams decided, the stem struck in 5% (M16.4).
        /// </summary>
        float RamMakesIt(float t)
        {
            if (target == null || target.Helm == null) return 1f;
            float dodge = ramDodgeReact + ramDodgeAngle / Mathf.Max(target.Helm.TurnRateNow, 0.3f);
            dodge += target.Helm.YawLagExtra(target.Helm.TurnRateNow);   // M8.9: her swing is slow to start
            return Mathf.Lerp(Mathf.InverseLerp(dodge * 2.5f, dodge, t), 1f, enemyHelpless);
        }
        [SerializeField] float ramDodgeReact = 2f, ramDodgeAngle = 35f;
        [Tooltip("Ram (v41, M16.4): × her fire reckoned on the way in; and her fire for this many seconds after the blow counts too")]
        [SerializeField] float ramRiskScale = 1f, ramAfterTime = 8f;   // v41: 1.7 and 15 s over-reckoned (run v41_check: 342 HP reckoned, 172 lost)
        [Tooltip("× the risk he reckons (v41, run v41_check: real / reckoned — a chase 0.42 (n 517) and 0.37, the weather gauge 0.38 and 0.22, firing at one who repairs 0.60 and 0.75; MECHANICS.md M6.10)")]
        [SerializeField] float chaseRiskScale = 0.45f, gaugeRiskScale = 0.4f, hitRepairerRiskScale = 0.7f;

        /// <summary>
        /// HP her side toward us takes from our bow before the blow lands t s from now: her first volley when that side is
        /// loaded, then one every reload (+2 s to lay the guns). A ram from 200 m into a loaded side is many volleys
        /// with none back (2026-12-08: a bot ran 44 s into three raking broadsides and sank 25 m short).
        /// </summary>
        float RamRakeHP(Vector3 pos, float t)
        {
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            if (theirs == null) return 0f;
            var facing = SideFacing(theirs, pos);
            int guns = SeenGuns(theirs, facing);
            float first = SeenWait(theirs, facing);
            if (guns <= 0 || first >= t) return 0f;
            float cycle = Mathf.Max(theirs.ReloadTime * 1.1f + 2f, 4f);
            int volleys = 1 + Mathf.FloorToInt((t - first) / cycle);
            // × herFireComes (2026-12-11): rams decided in arena run "knipel" reckoned 476 HP on the way in and lost 125
            return volleys * guns * ramRakeHitShare * BallHP * HerFireComes(theirs, facing);
        }

        // ------------------------------------------------------------------ risk and plans (MECHANICS.md M6.10)

        /// <summary>
        /// HP her side toward us may take from us over the next <paramref name="t"/> s with us <paramref name="dist"/> m off:
        /// her first volley once that side is loaded, then one every reload (+2 s to lay); a share of her balls hits —
        /// 0.8 at 50 m, 0.15 at her reach; × <paramref name="exposure"/> (1 broadside to her; less when her guns hardly bear,
        /// more stern to her — raked). Nothing beyond her reach. Only what is seen: her guns, her reload, the distance.
        /// 2026-12-11 (arena run "knipel", 8412 decisions with a risk): he reckoned 332 HP and lost 99 — 0.38 of it
        /// lying on her beam, 0.15 off her bow or stern; in 64% of them not a ball came. So: her side fires no sooner
        /// than she can swing it onto us (<paramref name="turnsToBear"/>: HerTimeToBear; false where the caller's
        /// exposure already is that geometry — a feint, her bow crossed, a chase), her reload is that of the shot she
        /// fires, and of the broadsides so reckoned only a share really comes (HerFireComes: she holds her fire, turns
        /// away, is busy) — more from a side he has just seen fire than from one that lies silent.
        /// </summary>
        float HerFireHP(float t, float dist, float exposure = 1f, bool turnsToBear = true)
        {
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            if (theirs == null || t <= 0f || exposure <= 0f) return 0f;
            var facing = SideFacing(theirs, transform.position);
            int guns = SeenGuns(theirs, facing);
            if (guns <= 0) return 0f;
            var shot = SeenShot(theirs, facing);
            float reach = Mathf.Max(theirs.Reach(shot), 60f);
            if (dist > reach * 1.1f) return 0f;
            float first = SeenWait(theirs, facing);
            if (turnsToBear) first = Mathf.Max(first, HerTimeToBear());
            if (first >= t) return 0f;
            float cycle = Mathf.Max(theirs.ReloadTime * (shot != null ? Mathf.Max(shot.reloadMultiplier, 0.1f) : 1f) * 1.1f + 2f, 4f);
            int volleys = 1 + Mathf.FloorToInt((t - first) / cycle);
            float share = Mathf.Lerp(0.8f, 0.15f, Mathf.InverseLerp(50f, reach, dist));
            float hp = volleys * guns * share * BallHP * exposure * HerFireComes(theirs, facing);
            // Memory (M6.11): she has never fired from this far — a cunning captain counts on it (and can be caught out)
            var cap = Cap;
            if (herVolleys >= 3 && cap.CounterNeeds > 0 && dist > herFarthestVolley * 1.1f)
            {
                hp *= 1f - 0.5f * cap[Axis.Cunning];
                if (!fireRangeNoted)
                {
                    fireRangeNoted = true;
                    Remember($"she has not fired from beyond {herFarthestVolley:F0} m in {herVolleys} broadsides: counts on it",
                             $"за {herVolleys} залпів він жодного разу не стріляв далі ніж з {herFarthestVolley:F0} м — далі за це вважає його вогонь менш небезпечним");
                }
            }
            return hp;
        }

        /// <summary>
        /// Of the broadsides he reckons from that side of hers, the share that really comes, by what he sees: a side
        /// that fired within its usual reload is at work (herFireComes), one silent for two reloads or not fired yet is
        /// not shooting at him now (herFireComesQuiet). Arena runs "knipel" and "v34_check", 2026-12-11: what was lost
        /// over what the old reckoning gave — 0.51-0.56 from a side reloading, 0.20-0.24 from a loaded, silent one.
        /// </summary>
        float HerFireComes(ShipCannons theirs, Broadside side)
        {
            var s = Seen(theirs, side);
            if (s.firedAt < 0f) return herFireComesQuiet;
            var shot = theirs.Ammo(s.kind);
            float usual = Mathf.Max(theirs.ReloadTime * (shot != null ? Mathf.Max(shot.reloadMultiplier, 0.1f) : 1f), 1f);
            return Mathf.Lerp(herFireComes, herFireComesQuiet, Mathf.InverseLerp(1.2f, 2f, (Time.time - s.firedAt) / usual));
        }

        /// <summary>
        /// Seconds before the side she shows us can bear on us: her guns train herGunArc either way of her beam; what
        /// we lie beyond that she must swing, at the rate her way and her sails give her now (all of it seen). A ship
        /// that can hardly turn can't bring her side round: her bow and stern are safe — as they are.
        /// </summary>
        float HerTimeToBear()
        {
            if (target == null || target.Helm == null) return 0f;
            float off = Mathf.Abs(Vector3.Angle(target.Helm.Bow, Flat(transform.position - target.transform.position)) - 90f);
            float swing = off - herGunArc;
            if (swing <= 0f) return 0f;
            float bear = swing / Mathf.Max(target.Helm.TurnRateNow, 0.5f);
            return bear + target.Helm.YawLagExtra(target.Helm.TurnRateNow);   // M8.9: her swing is slow to start
        }

        /// <summary>
        /// HP one of her balls takes from OUR hull, as he reckons it: ramRakeHPPerBall is for a hull of toughness 1.6 (the
        /// records of 2026-12-08 were ships of the line), a frigate's planking lets more through. Was 8 for every ship.
        /// </summary>
        float BallHP => ramRakeHPPerBall * 1.6f / Mathf.Max(damage != null ? damage.hullToughness : 1.6f, 0.5f);

        /// <summary>
        /// A risk in HP as a share of what we are (riskHullShare of our whole hull = 1), more when we are already hurt:
        /// × (1 + our losses). 2026-12-10: was 300 HP = 1 for every ship — 30% of a frigate, 8% of the Trinidad.
        /// 2026-12-11: her fire takes men too — riskMen of the hull's share on top (arena run "knipel": of what a ship
        /// lost under such fire, men were 35% and the hull 65%, as shares of each); the risk counted the hull alone.
        /// </summary>
        float RiskOf(float hp) => hp <= 0f ? 0f : hp / Mathf.Max(riskHullShare * (damage != null ? damage.hullHPMax : 1000f), 1f) * (1f + riskMen) * (1f + Losses);

        /// <summary>
        /// A feint: 10 s stern to her. Bow on to us (we within 15° of her bow) her side can't bear; the more she swings it
        /// onto us, the more she rakes our stern: exposure 0 .. 1.3 from 15° to 70° off her bow.
        /// </summary>
        float FeintRiskHP(float dist, float rel) => HerFireHP(10f, dist, 1.3f * Mathf.InverseLerp(15f, 70f, rel), false);

        /// <summary>A chase: her side bears as she turns from running (her stern to us, 180°) toward us.</summary>
        static float ChaseExposure(float rel) => Mathf.Lerp(0.2f, 1f, Mathf.InverseLerp(150f, 100f, rel));

        /// <summary>
        /// Putting off the repairs: her fire for the 12 s he waits, and the water, as if 150 HP at his striking limit.
        /// </summary>
        /// <summary>
        /// v39: seconds until a ship at <paramref name="speed"/> meets one at <paramref name="rel"/> making
        /// <paramref name="her"/> (flat); 0 when he can't catch her (then: straight at where she is).
        /// </summary>
        static float Intercept(Vector3 rel, Vector3 her, float speed)
        {
            float a = Vector3.Dot(her, her) - speed * speed, b = 2f * Vector3.Dot(rel, her), c = Vector3.Dot(rel, rel);
            if (Mathf.Abs(a) < 1e-3f) return b < 0f ? -c / b : 0f;
            float disc = b * b - 4f * a * c;
            if (disc < 0f) return 0f;
            float sq = Mathf.Sqrt(disc), t1 = (-b - sq) / (2f * a), t2 = (-b + sq) / (2f * a);
            float t = Mathf.Min(t1, t2) > 0f ? Mathf.Min(t1, t2) : Mathf.Max(t1, t2);
            return t > 0f ? t : 0f;
        }

        /// <summary>
        /// v39: what putting the repairs off is worth — the broadside it saves. Our loaded side bears on her now or within
        /// deferBearWithin s (our swing at our turn rate), at deferNear (full) … deferFar (none) m, water under
        /// deferFloodMax × his repair line. 0 — nothing to weigh.
        /// </summary>
        float DeferWorth(float flood, float repairAt)
        {
            if (cannons == null || target == null) return 0f;
            float dist = Flat(target.transform.position - transform.position).magnitude;
            float near = Mathf.InverseLerp(deferFar, deferNear, dist);
            float dry = 1f - Mathf.Clamp01(flood / Mathf.Max(repairAt * deferFloodMax, 0.02f));
            if (near <= 0f || dry <= 0f) return 0f;
            var side = SideFacing(cannons, target.transform.position);
            if (Wait(side) > 2f) return 0f;
            Vector3 bow = helm != null ? helm.Bow : transform.forward;
            float rel = Vector3.Angle(Flat(bow), Flat(target.transform.position - transform.position));
            float need = rel < 50f ? 50f - rel : rel > 130f ? rel - 130f : 0f;
            float rate = helm != null ? Mathf.Max(helm.TurnRateNow, 0.3f) : 3f;
            float swing = need <= 0f ? 0f : 1f + need / rate;
            if (swing > 0f && helm != null) swing += helm.YawLagExtra(rate);   // M8.9: slow to start the swing
            float bears = Mathf.InverseLerp(deferBearWithin, 0f, swing);
            return near * dry * bears;
        }

        float DeferRiskHP(float flood)
        {
            float dist = target != null ? Flat(target.transform.position - transform.position).magnitude : 999f;
            return HerFireHP(12f, dist) + 150f * Mathf.Clamp01(flood / Mathf.Max(Cap.StrikeFlood, 0.1f));
        }

        enum Plan { Ram, Close, Shy, Feint, Cross, Chase, Gauge, TacRepair, Defer }   // Ambush removed 2026-12-11 (M6.9.6)
        static readonly string[] PlanKey = { "ram", "close in", "turn away", "feint", "cross her bow", "chase", "weather gauge", "tactical repair", "put off repairs" };
        static readonly string[] PlanUa = { "таран", "зближення впритул", "відвертає від залпу", "фальшивий відступ", "прохід під носом", "переслідування", "навітряна позиція", "тактичний ремонт", "відкладений ремонт" };
        public static string PlanUaOf(string key) { int i = System.Array.IndexOf(PlanKey, key); return i >= 0 ? PlanUa[i] : key; }

        class PlanState { public bool on; public float start, worth0, riskHP0, loss0, badSince = -1f, hurtSince = -1f; }
        readonly PlanState[] plans = { new(), new(), new(), new(), new(), new(), new(), new(), new() };
        float lastNet, lastRiskHP;   // the last decision's net worth as he saw it and its risk (for BeginPlan)
        float lossTotal;              // share of men + share of hull lost this battle

        /// <summary>A plan begins (right after its decision): what he expected of it, and our losses so far.</summary>
        void BeginPlan(Plan k)
        {
            var p = plans[(int)k];
            p.on = true; p.start = Time.time; p.worth0 = lastNet; p.riskHP0 = lastRiskHP; p.loss0 = lossTotal;
            p.badSince = p.hurtSince = -1f;
        }

        bool PlanActive(Plan k) => k switch
        {
            Plan.Ram => ramUntil > Time.time,
            Plan.Close => closeUntil > Time.time,
            Plan.Shy => shyUntil > Time.time,
            Plan.Feint => lureUntil > Time.time,
            Plan.Cross => crossUntil > Time.time,
            Plan.Chase => chaseUntil > Time.time,
            Plan.Gauge => gaugeUntil > Time.time,
            Plan.TacRepair => tacRepairing && crewOrders != null && crewOrders.Busy,   // v39: the repair itself
            _ => deferUntil > Time.time,   // Defer
        };

        void CancelPlan(Plan k)
        {
            switch (k)
            {
                case Plan.Ram: ramUntil = -1f; ramRolledAt = Time.time + ramCooldown * 0.5f; break;
                case Plan.Close: closeUntil = -1f; break;
                case Plan.Shy: shyUntil = -1f; break;
                case Plan.Feint: lureUntil = -1f; break;
                case Plan.Cross: crossUntil = -1f; break;
                case Plan.Chase: chaseUntil = -1f; break;
                case Plan.Gauge: gaugeUntil = -1f; break;
                case Plan.TacRepair: tacRepairUntil = -1f; tacRepairing = false; break;   // stern no longer to her; the men work on
                case Plan.Defer: deferUntil = -1f; break;
            }
            plans[(int)k].on = false;
        }

        /// <summary>
        /// What a plan under way is worth now and what it risks, judged as when it was decided (no mistake: he sees it
        /// happen). False — not judged this way (it ends by its own rule; only 'going badly' can cut it short).
        /// </summary>
        bool PlanNow(Plan k, float dist, float rel, out float worth, out float riskHP)
        {
            worth = 1f; riskHP = 0f;
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            switch (k)
            {
                case Plan.Ram:
                    worth = RamWorth(out _, out _, out _, out riskHP);
                    return true;
                case Plan.Close:
                {
                    if (theirs == null) return false;
                    var facing = SideFacing(theirs, transform.position);
                    float herWait = SeenGuns(theirs, facing) > 0 ? SeenWait(theirs, facing) : 99f;
                    float grape = IdealRange(AmmoKind.Grape);
                    if (dist <= grape * 1.1f) return false;                        // there: the plan has done its part
                    float closeTime = Mathf.Max(dist - grape, 0f) / Mathf.Max(helm.TargetSpeed, 2f);
                    worth = Mathf.Clamp01(herWait / Mathf.Max(closeTime, 1f));   // still there before she is loaded again
                    riskHP = HerFireHP(closeTime, grape);                          // her fire before we get there
                    return true;
                }
                case Plan.Feint:
                    worth = Mathf.InverseLerp(90f, 30f, rel);                     // she follows: we stay off her bow
                    riskHP = FeintRiskHP(dist, rel);
                    return true;
                case Plan.Cross:
                {
                    if (target.Helm == null) return false;
                    float ours = Flat(crossPoint - transform.position).magnitude / Mathf.Max(helm.Speed, 1f);
                    float hers = Flat(crossPoint - target.transform.position).magnitude / Mathf.Max(target.Helm.Speed, 0.5f);
                    worth = Mathf.InverseLerp(0.5f, 2f, hers / Mathf.Max(ours, 1f));
                    riskHP = HerFireHP(ours, dist, Mathf.InverseLerp(25f, 70f, rel), false);   // she swings a side onto us
                    return true;
                }
                case Plan.Chase:
                {
                    if (target.Helm == null || target.Damage == null) return false;
                    float edge = helm.TargetSpeed - target.Helm.TargetSpeed;
                    float herDamage = Mathf.Max(1f - target.Damage.HullHealth, 1f - target.Damage.Crew / (float)Mathf.Max(1, target.Damage.crewMax));
                    float away = Vector3.Dot(Flat(target.Velocity), Flat(target.transform.position - transform.position).normalized);
                    worth = (0.6f * Mathf.InverseLerp(-1f, 1.5f, edge) + 0.4f * herDamage) * (away > 0f ? 1f : 0.4f);
                    riskHP = HerFireHP(20f, dist, ChaseExposure(rel), false) * chaseRiskScale;
                    return true;
                }
                case Plan.Gauge:
                {
                    var wind = WindSystem.Instance;
                    if (wind == null) return false;
                    float windward = Vector3.Dot(Flat(transform.position - target.transform.position), -Flat(wind.DirectionVector).normalized);
                    worth = 0.5f * Mathf.InverseLerp(3f, 9f, wind.Speed) + 0.5f * (windward < 0f ? 1f : 0.2f);
                    riskHP = HerFireHP(10f, dist);
                    return true;
                }
                case Plan.Defer:
                {
                    float flood = damage != null ? damage.Flooding : 0f;
                    worth = 1f - Mathf.Clamp01(flood / Mathf.Max(Cap.RepairFlood, 0.05f));
                    riskHP = DeferRiskHP(flood);
                    return true;
                }
                default: return false;   // turning away, tactical repair: their own rules end them
            }
        }

        /// <summary>
        /// Every rethink, each plan under way (MECHANICS.md M6.10):
        /// 1) going badly — since it began we lost ≥ planHurt and ≥ 1.5 × the risk he reckoned (a defensive turn away
        ///    excepted): dropped once he notices, 0.3 × his abort delay;
        /// 2) never dropped for looking poor in its first planCommit s;
        /// 3) its worth less his dread of its risk under his hold (PlanHold) for his abort delay (mind, stubbornness): dropped.
        /// </summary>
        void ReviewPlans(float dist, float rel)
        {
            var cap = Cap;
            float delay = cap.AbortDelay;
            for (int i = 0; i < plans.Length; i++)
            {
                var p = plans[i];
                var k = (Plan)i;
                if (!p.on) continue;
                if (!PlanActive(k)) { p.on = false; continue; }   // over by its own rule
                float age = Time.time - p.start;
                float lost = lossTotal - p.loss0;
                float reckoned = damage != null ? p.riskHP0 / Mathf.Max(damage.hullHPMax, 1f) : 0f;
                float limit = (planHurt + planHurtOver * reckoned) * cap.HurtTolerance;
                bool badly = k != Plan.Shy && lost >= limit;
                if (badly)
                {
                    if (p.hurtSince < 0f) p.hurtSince = Time.time;
                    if (Time.time - p.hurtSince >= 0.3f * delay)
                    {
                        float usual = firstBloodAt >= 0f && Time.time - firstBloodAt >= 40f ? lossTotal / (Time.time - firstBloodAt) * age : 0f;
                        if (lost > usual * 1.3f + 0.02f) Learnt("AI: " + PlanKey[(int)k], true, lost);
                        Abort(k, $"going badly: lost {lost * 100f:F1}% in {age:F0} s (reckoned {reckoned * 100f:F1}%, bears {limit * 100f:F1}%)",
                              $"іде не так: за {age:F0} с втратили {lost * 100f:F1}% (людей + корпусу), а він закладав {reckoned * 100f:F1}% і терпить до {limit * 100f:F1}% " +
                              $"(#{cap.AxisTag(Axis.Nerve)}); помітив за {Time.time - p.hurtSince:F1} с (#{cap.AxisTag(Axis.Mind)})");
                        continue;
                    }
                }
                else p.hurtSince = -1f;
                if (age < planCommit || !PlanNow(k, dist, rel, out float worth, out float riskHP)) continue;
                float net = worth - cap.RiskDread * RiskOf(riskHP);
                if (net >= cap.PlanHold) { p.badSince = -1f; continue; }
                if (p.badSince < 0f) p.badSince = Time.time;
                if (Time.time - p.badSince < delay) continue;
                Abort(k, $"no longer worth it: {worth:F2} less risk {riskHP:F0} HP = {net:F2} under his {cap.PlanHold:F2} for {Time.time - p.badSince:F1} s (began at {p.worth0:F2})",
                      $"більше не варто: вигідність {worth:F2}, ризик −{riskHP:F0} HP → чиста {net:F2} (на початку {p.worth0:F2}); тримається, поки ≥ {cap.PlanHold:F2} " +
                      $"(#{cap.AxisTag(Axis.Stubbornness)}), а вже {Time.time - p.badSince:F1} с нижче — терпів до {delay:F1} с (#{cap.AxisTag(Axis.Mind)})");
            }
        }

        void Abort(Plan k, string why, string whyUa)
        {
            CancelPlan(k);
            string move = "AI: abort " + PlanKey[(int)k];
            if (log) Debug.Log($"[AI] {name}: drops the {PlanKey[(int)k]}: {why}");
            Think($"кидає план «{PlanUa[(int)k]}»: {whyUa}");
            BattleRecorder.Move(team, move);
            CaptainJournal.Add(this, $"<b>Кидає план «{PlanUa[(int)k]}»</b>\n{Cap1(whyUa)}.", move, false, true);
        }

        void SetMode(Mode m, string why, string ua = null)
        {
            if (m == mode) return;
            if (log) Debug.Log($"[AI] {name}: {mode} → {m} ({why})");
            Think($"{Ua(mode)} → {Ua(m)}" + (ua != null ? $" ({ua})" : ""));
            if (m != Mode.Retreat) { retreatCheckAt = -1f; retreatStuck = false; }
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
                // Allies spread over several (180 m per hunter); a predator is drawn to a hurt one (up to −200 m)
                float hurtShare = t.Damage != null ? Mathf.Max(1f - t.Damage.HullHealth, 1f - t.Damage.Crew / (float)Mathf.Max(1, t.Damage.crewMax)) : 0f;
                float score = d + TeamSpread * hunters - (t == target ? 120f : 0f) - 200f * Cap[Axis.Predation] * hurtShare;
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
            if (SeenWait(theirs, facingUs) > 0f) return 0f;
            float theirReach = theirs.Reach(SeenShot(theirs, facingUs));
            if (dist > theirReach) return 0f;
            float ourWait = Mathf.Min(Wait(Broadside.Port), Wait(Broadside.Starboard));
            return ourWait > 3f ? 1f : 0f;
        }

        bool InHerReach()
        {
            float dist = Flat(target.transform.position - transform.position).magnitude;
            return dist < range[(int)AmmoKind.Round] * 0.95f && target.Fighting;
        }

        /// <summary>The hit chance a ball must have for his plans, his range and his shot (since v55 not for the firing itself:
        /// WaitsForBetter, M6.3): his level's minimum × his fire discipline (0.85..1.35), at most 90%; angry, up to 30% less.</summary>
        float MinChance => Mathf.Min(Mathf.Min(difficulty.minCoverage * Cap.HoldFire, rangeChance) * (1f - 0.3f * Anger), 0.9f);

        /// <summary>
        /// The chance per ball he plans to fire at now: MinChance — lower only (#133, ReturnFire, accepted 2026-12-14, #144) while
        /// she out-shoots him from afar (<see cref="returnFireOn"/>) or in the arena's "kite" (ship B).
        /// </summary>
        float FireBar
        {
            get
            {
                float bar = MinChance;
                if (returnFireOn) bar = Mathf.Min(bar, returnBar);
                if (!float.IsNaN(arenaKite) || !float.IsNaN(arenaCircle)) bar = Mathf.Min(bar, KiteFireBar);   // the arena's kite / circle B
                return bar;
            }
        }
        /// <summary>The plan's "hit chance then only" gate: × 0.7 of the bar. #133 (ReturnFire): × 0.85 of the lowered bar,
        /// never above MinChance × 0.7 — the bar is already near its floor.</summary>
        float PlanBar => returnFireOn ? Mathf.Min(MinChance * 0.7f, FireBar * ReturnFirePlanScale) : FireBar * 0.7f;
        /// <summary>
        /// #133 (ReturnFire): the chance per ball he fires at far off while she out-shoots him from there. 0.35: the user's
        /// battle — his round shot at 378-426 m had 34-46% (Victory class against Ajax; the gunnery table 54% at 400 m
        /// broadside on, 29% at 500 m) while his bar was 55% (Normal × fire discipline 0.96); 0.35 opens 400-450 m, not 500 m.
        /// Her own share of hits from there, if lower, down to 0.30: she wins the exchange with it, so it is worth his powder.
        /// </summary>
        const float ReturnFireBar = 0.35f, ReturnFireFloor = 0.30f;
        const float ReturnFirePlanScale = 0.85f;
        /// <summary>#133 (ReturnFire): her last hit from far off counts this long, s (≈ 4 of her reloads).</summary>
        const float ReturnFireMemory = 60f;
        /// <summary>#133 (ReturnFire): × his lean to "hold fire till he is in" while it is on — still a roll (6-34%).</summary>
        const float ReturnFireHoldLean = 0.4f;
        /// <summary>The arena's "kite" (#133): ship B's bar.</summary>
        const float KiteFireBar = 0.30f;
        bool returnFireOn;
        float returnBar = ReturnFireBar, returnFireLogAt = -99f;

        /// <summary>
        /// #133 (ReturnFire), each Navigate: on while she has hit him from beyond his far-approach range (farEdge) within
        /// ReturnFireMemory s and he is still that far off. Switching on: the "hold fire till in" roll is thrown again at
        /// once with its lean × 0.4 (bot.md: the first roll as soon as the chance is there).
        /// </summary>
        void UpdateReturnFire(float dist)
        {
            bool was = returnFireOn;
            returnFireOn = (target != null && target.Fighting && herFarHitAt >= 0f
                            && Time.time - herFarHitAt < ReturnFireMemory && dist > farEdge)
                           || SettledOutgunned   // SettleOutgunned: fighting at her range is firing at her range (same bar)
                           || fightHere;   // #152 (FightFromHere, v48): the same bar
            if (!returnFireOn) return;
            float share = HerFarShare;
            returnBar = share >= 0f ? Mathf.Clamp(share, ReturnFireFloor, ReturnFireBar) : ReturnFireBar;
            if (!was)
            {
                holdTillInRollAt = -1f;
                if (log && Time.time - returnFireLogAt > 20f)
                {
                    returnFireLogAt = Time.time;
                    Debug.Log($"[AI] {name}: return fire — she hits us from {herFarHitDist:F0} m ({Time.time - herFarHitAt:F0} s ago; her share from far off " +
                              $"{(share >= 0f ? $"{share * 100f:F0}%" : "not known yet")}): fires at {Mathf.Min(MinChance, returnBar) * 100f:F0}% from here, not {MinChance * 100f:F0}% ({dist:F0} m)");
                    Think($"він б'є нас здалеку ({herFarHitDist:F0} м) — відповідає вогнем звідси, з шансом від {Mathf.Min(MinChance, returnBar) * 100f:F0}%");
                }
            }
        }

        /// <summary>
        /// v36 (M6.12.4): the round-shot range his Range axis wants, m, the same for every ship and enemy: 220 × RangeScale
        /// (130 m at 0 … 210 m at the middle) up to farReach (450 m) at the top (FarRange); never past 0.85 of the guns' reach.
        /// </summary>
        float RoundRange => Mathf.Min(Mathf.Lerp(roundRangeBase * Cap.RangeScale, farReach, Cap.FarRange), range[(int)AmmoKind.Round] * 0.85f);
        [SerializeField] float roundRangeBase = 220f, farReach = 450f;
        /// <summary>v36: the chance per ball at his RoundRange — he fires there whatever his level's threshold (a far fighter
        /// takes the chance his range gives; it was the threshold that set his range).</summary>
        float rangeChance = 1f;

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
            if (target.Damage != null)
            {
                // A new draw when it matters (2026-12-10; was every 8 s, and each draw could flip the load): a side has
                // just fired (the next load is being chosen), the shot drawn can no longer reach her, or 30 s have gone
                bool reaches = AheadDist((int)rolledAmmo, dist, ClosingSpeed(to, dist)) <= worthRange[(int)rolledAmmo];
                if (Time.time >= ammoRollAt || !reaches || ammoRollNow)
                {
                    ammoRollAt = Time.time + Cap.RollHold(30f);
                    ammoRollNow = false;
                    rolledAmmo = DrawAmmo(dist, to);
                }
                // v40 (M6.4): on the way in, the grape roll's "yes" loads grape now — by grapeNear it is in the guns
                if (rolledAmmo != AmmoKind.Grape && dist > GrapeNear && !FightingHere && GrapeNearRoll(dist))
                {
                    rolledAmmo = AmmoKind.Grape;
                    ammoRollAt = Time.time + Cap.RollHold(30f);
                    if (log) Debug.Log($"[AI] {name}: loads grape on the way in ({dist:F0} m, at {GrapeNear:F0} m within a reload)");
                    Think($"заряджає картеч на підході: {dist:F0} м, до {GrapeNear:F0} м — менше за перезарядку");
                }
                want = rolledAmmo;
                // #152 (FightFromHere, v48): he fires from here — not a shot that cannot reach her from here
                if (FightingHere && want != AmmoKind.Round && dist > worthRange[(int)want]) want = AmmoKind.Round;
            }
            if (want == AmmoKind.Chain) MastHuntDecision();
            else huntMast = -1;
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
            // M6.4 (GrapeAhead, accepted 2026-12-13): a side that has just fired takes the new shot into this reload only within
            // ShipCannons.freeSwitchWindow (3 s) — the 3 s "holds first" missed it (ref1: the new pick came 4.6 s after the
            // broadside, p50; grape picked so was in that side's next broadside 29%). Within the window: at once
            bool freeNow = cannons != null && (cannons.CanSwitchFree(Broadside.Port) || cannons.CanSwitchFree(Broadside.Starboard));
            if (!bothReloading && !freeNow && Time.time - pendingSince < 3f) return;
            if (freeNow && log) Debug.Log($"[AI] {name}: grape ahead — next load {want} into the reload just begun ({dist:F0} m)");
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
        /// <summary>Arena: the chance that a draw of the shot is blind (0 in the game). See DrawAmmo.</summary>
        public static float AmmoProbeChance;

        /// <summary>
        /// What her whole rig is worth to this captain, as a share of her defeat (M6.4): 0.10 for anyone (a ship that
        /// can't move can't bring her guns round), +0.30 when she is the faster, +0.30 when she is opening the range or
        /// he is chasing, +0.45 × how much he would use it — his leaning to go for her ends, or his mastery of the
        /// cripple's dead arc; all × 0.3..1.5 by his Target axis. Nothing for a ship that is helpless already.
        /// </summary>
        float RigWorth(float speedEdge, float opening)
        {
            var cap = Cap;
            float use = Mathf.Max(Mathf.Clamp01((cap.RakeDrive - 0.35f) / 0.9f), cap.Mastery(Trick.Cripple));
            float w = 0.10f + (speedEdge > 0.5f ? 0.30f : 0f) + (opening > 1.5f || chaseUntil > Time.time ? 0.30f : 0f) + 0.45f * use;
            // v39 (2026-12-11, the user: "a crippled enemy can't turn — keep where you fire and she can't; I win 8 of 10 so"):
            // her lost way and turn are worth for the dead arc they open (rigExploit, the Rake station), not only the damage —
            // +0.25, more the nearer she is to our speed (from 1 m/s slower than us to as fast or faster: her way is the edge)
            w += 0.25f * Mathf.InverseLerp(-1f, 0.5f, speedEdge);
            // His character decides (the user, 2026-12-11: "not in every battle — by his traits"): × 0.3 for one who
            // aims at hulls .. × 1.5 for a hunter of rigs (the Target axis), on top of his taste in shot (M6.9.4).
            // The first version (0.25 + 0.35 + 0.35 + 0.5 × use for anyone) drew chain in 27% of all draws, and a
            // captain with no liking for rigs fired it nearly as often as a rig hunter (22% of ships against 36%)
            // M6.12.8 (RigFollowUp, accepted 2026-12-13): where hunting her rig is in question (RigHuntRoll), his held roll
            // "hunt her rig now" decides — ×1.5 yes, ×0.3 no — instead of the smooth multiplier that gave the same every time
            if (rigHuntActive) w *= rigHuntOn ? 1.5f : 0.3f;
            else w *= Mathf.Lerp(0.3f, 1.5f, cap[Axis.RigTarget]);
            if (ChainDone(out _)) return 0f;
            // 2026-12-11 (v32): her rig already broken is worth little more — nothing under 30% of her sail power, all from
            // 70%. Run "arena_121126_balance": rig hunters fired 27% of their chain at a rig under half, and still had
            // chain in the guns 31% of the time after it broke, while her hull went 10.7 → 7.8%/min
            if (target != null && target.Damage != null) w *= Mathf.InverseLerp(0.3f, 0.7f, target.Damage.SailPower);
            return w * (1f - enemyHelpless);
        }

        /// <summary>
        /// M6.12.8 (RigFollowUp): chain has done its work — her sail power under chainDoneSail, or (a quarter of
        /// her rig gone) she swings so slowly that he can keep off her end at his station: his way / (her turn rate hard over
        /// × 1.1) ≥ the station (100-200 m), the same reckoning as the dead-arc hold (Navigate). ref1: after her rig fell
        /// under 0.4 the hunter still fired chain in 23% of his broadsides and had it in a side 41% of the time.
        /// </summary>
        bool ChainDone(out string why)
        {
            why = null;
            var d = target != null ? target.Damage : null;
            if (d == null) return false;
            if (d.SailPower < chainDoneSail) { why = $"her sail power {d.SailPower * 100f:F0}%"; return true; }
            if (d.SailPower > 0.75f || target.Helm == null) return false;
            float herRate = Mathf.Max(target.Helm.TurnRateNow, 0.3f) * Mathf.Deg2Rad;
            float canHold = Mathf.Max(helm.Speed, 4f) / (herRate * 1.1f), station = Mathf.Clamp(idealSeen, 100f, 200f);
            if (canHold < station) return false;
            why = $"she swings {herRate * Mathf.Rad2Deg:F1}°/s, he can keep off her end at {station:F0} m";
            return true;
        }
        const float chainDoneSail = 0.45f;   // M6.12.8: under this sail power of hers chain is done
        bool chainDoneSeen;
        float cashInLogAt = -99f;

        /// <summary>
        /// M6.12.8 (RigFollowUp): "hunt her rig now" — a roll held RollHold(45 s), 15…85% by 0.6 Rig target + 0.4 Mind,
        /// weighed while it is in question: in his reach (≤ 300 m), her rig still whole (sail power ≥ 0.6), his hull ≥ half.
        /// Yes: her rig is worth ×1.5 to him in the shot's draw (RigWorth), no: ×0.3. Out of the question: by his Rig target.
        /// ref1: hunters began chaining at 184 m with her rig 0.98 (p50), and lost 10.8%/min against her 9.2 while chain was
        /// in a side.
        /// </summary>
        void RigHuntRoll(float dist, bool inFight)
        {
            var d = target != null ? target.Damage : null;
            rigHuntActive = inFight && d != null && dist <= 300f && d.SailPower >= 0.6f && damage != null && damage.HullHealth >= 0.5f;
            if (!rigHuntActive) { rigHuntRollAt = -1f; return; }
            if (Time.time < rigHuntRollAt) return;
            rigHuntRollAt = Time.time + Cap.RollHold(45f);
            float lean = Captain.LeanOfMix(0.6f * Cap[Axis.RigTarget] + 0.4f * Cap[Axis.Mind]);
            bool was = rigHuntOn;
            rigHuntOn = RollDecision(KRigHunt) < lean;
            if (log) Debug.Log($"[AI] {name}: hunt her rig now: {(rigHuntOn ? "YES" : "no")} at {dist:F0} m (her sail {d.SailPower * 100f:F0}%, Rig target and Mind → {lean * 100f:F0}%)");
            if (rigHuntOn != was || rigHuntOn)
                Think(rigHuntOn ? $"полює на рангоут зараз: {dist:F0} м (кидок {lean * 100f:F0}%)" : $"не полює на рангоут зараз (кидок {lean * 100f:F0}%)");
        }
        bool rigHuntActive, rigHuntOn;
        float rigHuntRollAt = -1f;

        int herFallenSeen;
        bool holdDeadArc;
        float mastDownUntil = -99f;

        /// <summary>0..1: how broken the side she shows him is (the mean of its three zones, M3.4).</summary>
        float HerSideOpen(ShipDamage d, ShipCannons theirs)
        {
            if (d == null || theirs == null) return 0f;
            return Mathf.Clamp01(d.SideDamage(SideFacing(theirs, transform.position) == Broadside.Port) / 3f);
        }

        /// <summary>Men killed by grape against the side she shows him, over what a grape hit did on average (v32).</summary>
        float GrapeSideFactor(ShipDamage d, ShipCannons theirs)
        {
            if (d == null) return 1f;
            return Mathf.Lerp(d.grapeIntact, d.grapeWrecked, HerSideOpen(d, theirs)) / Mathf.Lerp(d.grapeIntact, d.grapeWrecked, 0.3f);
        }

        /// <summary>
        /// Her fire (0..1 of her whole) that this many of her men killed takes away for good: the guns her crew can man
        /// (all down to crewToManAllGuns of her crew, then in proportion) over the reload her lost gunners slow
        /// (1 + gunLossSlow × the share lost; the men lost taken as gunners in their share). v32.
        /// </summary>
        float HerFireLost(ShipDamage d, ShipCannons theirs, float killed)
        {
            if (d == null || d.crewMax <= 0 || killed <= 0f) return 0f;
            float man = theirs != null ? Mathf.Max(theirs.crewToManAllGuns, 0.01f) : 0.75f;
            if (herOrdersOf != target) { herOrdersOf = target; herOrders = target != null ? target.GetComponent<ShipCrewOrders>() : null; }
            float slow = herOrders != null ? herOrders.gunLossSlow : 0.5f;
            float Fire(float c) => Mathf.Clamp01(c / man) / (1f + slow * Mathf.Clamp01(1f - c));
            float now = d.Crew / (float)d.crewMax;
            return Mathf.Max(Fire(now) - Fire(Mathf.Max(now - killed / d.crewMax, 0f)), 0f);
        }
        ShipTeam herOrdersOf;
        ShipCrewOrders herOrders;
        float openFirstRollAt = -1f, rigExploitRollAt = -1f, holdTillInRollAt = -1f;
        bool openFirst, rigExploit, holdTillIn;

        AmmoKind DrawAmmo(float dist, Vector3 to)
        {
            var d = target.Damage;
            var theirs = target.Helm != null ? target.Helm.Cannons : null;
            Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            float sinA = to.sqrMagnitude > 1f ? Mathf.Abs(Vector3.Cross(tBow, to.normalized).y) : 1f;
            int ourGuns = Mathf.Max(cannons.FirableCount(Broadside.Port), cannons.FirableCount(Broadside.Starboard));
            float menLeft = Mathf.Max(d.Crew - d.MinCrew, 1f), hpLeft = Mathf.Max(d.HullHP, 1f);
            float herGuns = theirs != null ? Mathf.Max(SeenGuns(theirs, SideFacing(theirs, transform.position)), 1f) : 30f;
            float speedEdge = (target.Helm != null ? target.Helm.TargetSpeed : 0f) - helm.TargetSpeed;   // + = she is faster
            var v = new float[3];
            float best = 0f;
            float opening = to.sqrMagnitude > 1f ? Vector3.Dot(Flat(target.Velocity) - Flat(rb != null ? rb.linearVelocity : Vector3.zero), to.normalized) : 0f;   // + = the range grows
            for (int k = 0; k < 3 && k < cannons.ammoTypes.Length; k++)
            {
                var a = cannons.Ammo(k);
                float dk = AheadDist(k, dist, -opening);   // M6.4: the range when this shot's reload ends (closing; else dist)
                if (a == null || dk > worthRange[k] || !Lookup(k, dk, out _, out _, out _)) continue;
                // Another shot takes a reload to be in the guns: no use if she will be out of its reach by then (2026-12-10)
                if ((AmmoKind)k != ammo && dk + Mathf.Max(opening, 0f) * cannons.ReloadTime * Mathf.Max(a.reloadMultiplier, 0.1f) > worthRange[k]) continue;
                float hits = ourGuns * Mathf.Max(a.pellets, 1) * HitChance(k, a, dk, sinA);
                float force = a.CrewForce(dk);   // the distance law (M1.1)
                Vector3 e = PerHitAt(k, dk, force) * hits;
                // 2026-12-11 (v32, the user: does he know round shot opens her side for grape?): grape over her deck kills
                // ×0.6 past a whole bulwark … ×1.3 past one shot to pieces (ShipDamage.grapeIntact / grapeWrecked, M3.4).
                // He sees the side she shows him; what a grape hit did on average (PerHitAt) is taken as against a side
                // ~30% broken (×0.81)
                if ((AmmoKind)k == AmmoKind.Grape) e.x *= GrapeSideFactor(d, theirs);
                // v39 (2026-12-11, the user chose "A"): her men weigh crewWorthScale × her hull. Run v39_check, the state
                // halfway through the battle against who won (logistic, 490 points): a lead in men as a share of the crew
                // weighs 6.3, in hull as a share of the hull 3.2 — men count about twice (M6.4)
                v[k] = crewWorthScale * e.x / menLeft + e.y / hpLeft + 0.5f * e.z / herGuns;
                // 2026-12-11 (v32): men killed take her fire away for good, not only her way to defeat — fewer gunners load
                // slower (ShipCrewOrders.gunLossSlow) and under crewToManAllGuns of her crew guns stand unmanned (M4.1,
                // M5.2). Her fire lost, as a share of her whole fire, weighs as guns knocked out do (× 0.5)
                v[k] += 0.5f * HerFireLost(d, theirs, e.x);
                // 2026-12-11 (M4.4, v28): the shock of these losses slows her reload and sail work for half a minute —
                // her fire kept off him is worth up to 0.15 of her defeat at the full shock
                v[k] += 0.15f * d.ShockFor(e.x) / ShipDamage.ShockMax;
                // 2026-12-11 (M6.4, v25): chain — her rig as a share of her defeat. It was a small sum on top (0.004 a hit),
                // 7-15 times under round shot at any range: 21 chain broadsides in 630 arena battles. Now: the share of her
                // rig these hits take (a hit ≈ 30 section HP at full force — × AmmoType.HitScale since v45, 2026-12-13 —
                // through her rig's toughness, of all her masts' HP) × what her whole rig is worth to this captain (RigWorth)
                if ((AmmoKind)k == AmmoKind.Chain)
                {
                    float rigHP = Mathf.Max(d.rigToughness, 0.1f) * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Spars) * Mathf.Max(d.sectionHP, 1f) * Mathf.Max(d.MastCount, 1);
                    v[k] += Mathf.Min(hits * 30f * a.Punch * force / rigHP, d.RigHealth) * RigWorth(speedEdge, opening);
                }
                // Per minute, not per broadside: a shot that loads faster fires more often (its reloadMultiplier × the base reload)
                v[k] *= 60f / Mathf.Max(cannons.ReloadTime * Mathf.Max(a.reloadMultiplier, 0.1f), 1f);
                // 2026-12-10 (M4.1): she is faster — grape among her sail handlers slows her sail work (worth +30% while
                // she still has them)
                if ((AmmoKind)k == AmmoKind.Grape && speedEdge > 0.5f)
                    v[k] *= 1f + Cap.GrapeAtHandlers * (1f - d.DeckLoss);
            }
            // His taste in shot (M6.9.4): the worth as he sees it; chasing — chain ×1.5
            var raw = (float[])v.Clone();
            for (int k = 0; k < 3; k++) lastWorth[k] = raw[k];
            // Arena (M20.3): now and then the shot is drawn blind among those that reach her, so that chain and grape
            // are fired often enough to measure what they really do
            if (AmmoProbeChance > 0f && Roll(BattleRng.Src.Ammo, KAmmoProbe) < AmmoProbeChance)
            {
                int reach = 0;
                for (int k = 0; k < 3; k++) if (v[k] > 0f) reach++;
                if (reach > 1)
                {
                    int nth = BattleRng.Range(RngShip, BattleRng.Src.Ammo, 0, reach, KAmmoProbeNth), blind = 0;
                    for (int k = 0; k < 3; k++) if (v[k] > 0f && nth-- == 0) blind = k;
                    if (log) Debug.Log($"[AI] {name}: PROBE — shot drawn blind at {dist:F0} m: {(AmmoKind)blind} (worth Round {raw[0] * 100f:F1}%, Chain {raw[1] * 100f:F1}%, Grape {raw[2] * 100f:F1}%)");
                    Probed?.Invoke(this, "ammo " + (AmmoKind)blind);
                    return (AmmoKind)blind;
                }
            }
            var cap = Cap;
            if (GrapeNearRoll(dist)) return AmmoKind.Grape;
            Vector3 bias = cap.AmmoTaste;
            // 2026-12-11 (v32, the user: chain the runner if it reaches, to slow her): she runs — chain ×2.5 (was ×1.5, chasing only)
            if ((HerRunning(dist) || StallChain) && !ChainDone(out _)) bias.y *= chasePress ? 3.5f : 2.5f;   // ...and when he can't catch her (M6.12.11); v39: pressing the chase ×3.5
            // M6.9.7 (VengeRoll): the revenge rolled "yes" — chain ×3 in the draw; over when her rig is done or his hull is low
            if (vengeUntil > Time.time)
            {
                bool rigDone = ChainDone(out string doneWhy);
                float hullNow = damage != null ? damage.HullHealth : 1f;
                if (rigDone || hullNow < VengeMinHull)
                {
                    vengeUntil = -1f;
                    if (log) Debug.Log($"[AI] {name}: revenge over: {(rigDone ? doneWhy : $"his hull {hullNow * 100f:F0}%")}");
                    Think(rigDone ? "помста скінчилась: його рангоут уже розбито" : $"помста скінчилась: наш корпус {hullNow * 100f:F0}%");
                }
                else bias.y *= VengeChainBias;
            }
            // The shot already in the guns is worth a little more: changing it costs a broadside (his stubbornness)
            v[(int)ammo] *= cap.AmmoStay;
            for (int k = 0; k < 3; k++) { v[k] *= Mathf.Max(bias[k], 0f); best = Mathf.Max(best, v[k]); }
            if (best <= 0f) return AmmoKind.Round;
            float temperature = cap.AmmoTemperature, sum = 0f;
            var p = new float[3];
            for (int k = 0; k < 3; k++) { p[k] = v[k] > 0f ? Mathf.Exp((v[k] - best) / (temperature * best)) : 0f; sum += p[k]; }
            // Every shot that reaches her keeps a chance by his unpredictability, 0..5% (was 5% for everyone: a draw every
            // 8 s meant a few senseless reloads a battle)
            for (int k = 0; k < 3; k++) p[k] /= sum;
            sum = 0f;
            float floor = cap.AmmoFloor;
            for (int k = 0; k < 3; k++) { if (v[k] > 0f) p[k] = Mathf.Max(p[k], floor); sum += p[k]; }
            float r = Roll(BattleRng.Src.Ammo, KAmmoDraw) * sum, acc = 0f;
            int pick = 0;
            for (int k = 0; k < 3; k++) { acc += p[k]; if (p[k] > 0f && r <= acc) { pick = k; break; } }
            if (log)
                Debug.Log($"[AI] {name}: shot worth at {dist:F0} m (share of the enemy's defeat per minute; his taste x{bias.x:F1}/{bias.y:F1}/{bias.z:F1}): " +
                          $"Round {raw[0] * 100f:F1}% (p {p[0] / sum:P0}), Chain {raw[1] * 100f:F1}% (p {p[1] / sum:P0}), Grape {raw[2] * 100f:F1}% (p {p[2] / sum:P0}) → draws {(AmmoKind)pick}");
            Think($"цінність снарядів на {dist:F0} м (частка поразки ворога за хвилину): ядра {raw[0] * 100f:F1}% (шанс {Pct(p[0] / sum)}), " +
                  $"книпелі {raw[1] * 100f:F1}% ({Pct(p[1] / sum)}), картеч {raw[2] * 100f:F1}% ({Pct(p[2] / sum)}) → обрав {Ua((AmmoKind)pick)}" +
                  $" (смак капітана: ×{bias.x:F1} / ×{bias.y:F1} / ×{bias.z:F1})");
            return (AmmoKind)pick;
        }

        /// <summary>
        /// v39 (2026-12-11, the user): within grapeNear (175 m) of her, grape reaching and her side at least 25% broken, a roll
        /// 15…85% by the Crew target axis (Captain.LeanOf), held RollHold(20 s): "grape now". Run arena_121126_2: grape was
        /// 5-7% of volleys although within 150 m it killed 4× the men of round shot (142-171 against 36-40 a volley). The
        /// first roll comes as soon as the chance is there; out of it the roll is forgotten (CLAUDE.md, a chance not a rule).
        /// </summary>
        /// <remarks>v40 (2026-12-12, M6.4): also on the way in — the range closing and grapeNear less than a grape reload
        /// away ((range − grapeNear) / closing): loading takes a reload, so the roll's "yes" loads it now. The same roll,
        /// held the same way; reaching is the grape's worth-firing range (was the draw's "worth > 0", which is that range).</remarks>
        bool GrapeNearRoll(float dist)
        {
            var d = target != null ? target.Damage : null;
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            bool near = dist <= GrapeNear && dist <= worthRange[(int)AmmoKind.Grape];
            bool soon = dist > GrapeNear && GrapeSoon(dist);
            // M6.4 (GrapeAhead, accepted 2026-12-13): her side broken 25%+ is asked for only when he rolled "open her side
            // with round shot first" (the Mind roll, IdealRange); otherwise the Crew target roll alone decides
            bool chance = (near || soon) && d != null && !Cap.Has(Habit.SparesMen) && (HerSideOpen(d, theirs) >= 0.25f || !openFirst);
            if (!chance) { grapeNearRollAt = -1f; grapeNearOn = false; return false; }
            if (Time.time >= grapeNearRollAt)
            {
                grapeNearRollAt = Time.time + Cap.RollHold(20f);
                float lean = Cap.LeanOf(Axis.CrewTarget);
                grapeNearOn = RollDecision(KGrapeNear) < lean;
                if (log) Debug.Log($"[AI] {name}: grape near — {(grapeNearOn ? "YES" : "no")} at {dist:F0} m (her side {HerSideOpen(d, theirs) * 100f:F0}% broken, Crew target → {lean * 100f:F0}%)");
                Think(grapeNearOn ? $"картеч упритул: {dist:F0} м, борт розбито на {HerSideOpen(d, theirs) * 100f:F0}% (кидок {lean * 100f:F0}%)"
                                  : $"не бере картеч на {dist:F0} м (кидок {lean * 100f:F0}%)");
            }
            return grapeNearOn;
        }
        float grapeNearRollAt = -1f;
        bool grapeNearOn;

        /// <summary>Seconds a side takes to load grape now (its reload × the grape's multiplier × the crew's pace).</summary>
        float GrapeReload()
        {
            if (cannons == null) return 10f;
            var a = cannons.Ammo((int)AmmoKind.Grape);
            return cannons.ReloadTime * (a != null ? Mathf.Max(a.reloadMultiplier, 0.1f) : 1f) * Mathf.Max(cannons.ReloadScale, 0.1f);
        }

        /// <summary>v40 (M6.4): closing on her, and at this pace he is at grapeNear sooner than a grape reload takes.</summary>
        bool GrapeSoon(float dist)
        {
            if (target == null || worthRange[(int)AmmoKind.Grape] < GrapeNear) return false;
            Vector3 to = Flat(target.transform.position - transform.position);
            float closing = ClosingSpeed(to, dist);
            return closing > 0.3f && (dist - GrapeNear) / closing < GrapeReload();
        }

        /// <summary>
        /// v40 (2026-12-12, M6.4): grape in the guns is kept while she is within grapeNear × grapeKeep (~236 m; or the grape's
        /// own reach × 1.1 if further), or while the range closes and grapeNear is less than a reload away. Run v39b_check:
        /// 515 grape broadsides against 372 grape loads drawn unfired (each one a lost reload); within 175 m he drew grape
        /// in 48% of the draws, but only 28% of the broadsides at 100-175 m were grape.
        /// </summary>
        bool GrapeKeep(float dist) =>
            dist < Mathf.Max(GrapeNear * grapeKeep, range[(int)AmmoKind.Grape] * 1.1f) || GrapeSoon(dist);
        [Tooltip("Grape in the guns is kept within grapeNear × this (v40, MECHANICS.md M6.4)")]
        [SerializeField] float grapeKeep = 1.35f;
        [Tooltip("Grape is drawn unfired only after she has been beyond that for this long and the range is not closing, s (v40)")]
        [SerializeField] float grapeDrawAfter = 20f;   // v41: was 10
        /// <summary>Within this many metres a roll may load grape (v39, MECHANICS.md M6.4). 175 → 200 m with the distance
        /// profile (LongGuns, the law since 2026-12-14, #143; its v4): where grape is still clearly worth it (the crew law
        /// full to 150 m, ×2.0 at 200 m). With it move grapeKeep's hold (× 1.35: 270 m), the grape fighter's range cap, the
        /// station "close" (≤ GrapeNear, within + 50 m) and "grape coming back" (× 1.2: 240 m). A const, not a serialized
        /// field: the scene kept the old 175 (a scene's value beats the code's).</summary>
        const float GrapeNear = 200f;
        [Tooltip("× the risk he reckons for a tactical repair (v39: 1.8 — run v39_check real / reckoned 2.66; v40: 1.4 — run v40_check real / reckoned 0.71 at 1.8, the user wants ~0.9; MECHANICS.md M6.9.6)")]
        [SerializeField] float tacRepairRiskScale = 1.4f;
        [Tooltip("× her men against her hull in the worth of a shot (v39, MECHANICS.md M6.4: a lead in men wins about twice as often as the same lead in hull)")]
        [SerializeField] float crewWorthScale = 2f;
        [Tooltip("Putting off repairs (v39, M6.9.6): weighed only when our loaded side bears on her within this many s")]
        [SerializeField] float deferBearWithin = 6f;
        [Tooltip("Putting off repairs: full worth at this distance or nearer (m)")]
        [SerializeField] float deferNear = 180f;
        [Tooltip("Putting off repairs: no worth at this distance or farther (m)")]
        [SerializeField] float deferFar = 280f;
        [Tooltip("Putting off repairs: no worth with water at this share of his repair line or more")]
        [SerializeField] float deferFloodMax = 0.6f;

        /// <summary>
        /// Mast hunt (trick): with chain, he may aim at her most hurt mast still standing (worth: how near it is to going
        /// over, from what is seen) until it falls. Weighed every 20 s while chain is his shot.
        /// </summary>
        void MastHuntDecision()
        {
            var d = target != null ? target.Damage : null;
            if (d == null) { huntMast = -1; return; }
            if (huntMast >= 0 && (huntMast >= d.MastCount || d.MastHealth(huntMast) <= 0f))
            {
                if (log) Debug.Log($"[AI] {name}: mast down: the hunted mast {huntMast} is over");
                Note($"mast hunt: mast {huntMast} is down", "полювання на щогли: щогла впала");
                huntMast = -1;
            }
            var cap = Cap;
            if (huntMast >= 0 || Time.time < huntRollAt) return;
            // M6.9.6 (MastHuntAim, accepted 2026-12-13, #104; v44_main): weighed only when it can pay now — chain in a side
            // that bears (or nearly), her weakest mast at HuntMastMax or less, her rig not done (M6.12.8); else the roll
            // waits for the chance (bot rule 3), silently. Was: every 20 s while chain was his shot
            int weakest = -1;
            float low = 2f;
            for (int i = 0; i < d.MastCount; i++)
            {
                float h = d.MastHealth(i);
                if (h > 0f && h < low) { low = h; weakest = i; }
            }
            if (weakest < 0 || low > HuntMastMax || !ChainBears() || ChainDone(out _)) { huntRollAt = -1f; return; }
            huntRollAt = Time.time + Cap.RollHold(20f);
            if (Decide($"hunting her weakest mast ({weakest}, {low * 100f:F0}%)", "полювання на щогли", For(Trick.MastHunt),
                       Mathf.InverseLerp(0.1f, 0.8f, 1f - low), "AI: hunt a mast", "AI: chain anywhere", Trick.MastHunt, $"найслабша щогла — {low * 100f:F0}%", window: 45f))
            {
                huntMast = weakest;
                if (log) Debug.Log($"[AI] {name}: hunts mast {weakest} ({low * 100f:F0}%): the chain's aim halfway to it, at the chain's height");
            }
        }
        /// <summary>M6.9.6: the hunt is weighed only with her weakest mast at this health or less.</summary>
        const float HuntMastMax = 0.6f;
        /// <summary>M6.9.6: a side "bears" within its traverse + this, ° (as FixRedraw's "about to bear").</summary>
        const float HuntBearSlack = 20f;
        /// <summary>M6.9.6: a side loaded (or loading) with chain points at her, within its traverse + HuntBearSlack.</summary>
        bool ChainBears()
        {
            if (cannons == null || target == null) return false;
            for (int s = 0; s < 2; s++)
            {
                var side = (Broadside)s;
                if (cannons.FirableCount(side) == 0 || cannons.LoadedAmmo(side).kind != AmmoKind.Chain) continue;
                var gun = MiddleGun(side);
                if (gun == null) continue;
                float off = Vector3.Angle(Flat(cannons.FireLine(gun)), Flat(target.transform.position - gun.MuzzlePosition));
                if (off <= cannons.TraverseLimit + HuntBearSlack) return true;
            }
            return false;
        }

        /// <summary>
        /// The distance to fight at with a kind of shot: where her broadside is still hit well (from the table), m; for a
        /// captain who copies the players, blended toward the distance their broadsides of this shot did best from
        /// (lying broadside on, 60-120° off her bow), by how much there is to go on (at most 60%).
        /// </summary>
        float IdealRange(AmmoKind k)
        {
            // His character: nearer or further than the table's best, never past where the shot still hits
            // ...× his mood of the moment (unpredictability), his answer to her habits (memory), and his anger (closer)
            float top = Mathf.Max(worthRange[(int)k], 50f);
            // 2026-12-11 (v32, the user: "why is the far fight 207 m and not 400+?"): above the middle of the Range axis he
            // goes from the best range (≈ 180 m: a ball does 85% of its most) toward 0.9 × where it still hits (400-510 m),
            // all the way at the top. It was best × 1.3 at most — ≈ 230 m for the furthest
            // v33: to 0.95 of it (was 0.9) — run "v33_check": far captains wanted ~370 m and fired from ~320-340
            // v36 (the user: "why do frigates and ships of the line fire from different ranges? it must not be so"): round
            // shot by the axis in metres, the same for every ship (RoundRange) — it was from her table, and a frigate's
            // lighter guns against a smaller hull gave the same captain ~60 m less (far: 237 m frigate, 298 m line)
            float far = k == AmmoKind.Round ? Mathf.Min(RoundRange, top) : Mathf.Lerp(bestRange[(int)k] * Cap.RangeScale, top * 0.95f, Cap.FarRange);
            if (k != AmmoKind.Round) far = Mathf.Min(far, range[(int)k] * 0.88f);   // M6.4 (#152, v50): not at the very edge of its reach
            // Anger draws him in (up to 30%); a far fighter only half as much (v33: his range is his manner, anger or not)
            float own = Mathf.Clamp(far * moodRange * memRange * (dodgeGuard ? 0.85f : 1f) * (1f - 0.3f * Anger * (1f - 0.5f * Cap.FarRange)), 50f, top);
            // A close fighter (the Range axis under its middle) wants round shot's range part of the way to grape's (M6.4)
            if (k == AmmoKind.Round && Cap.GrapeRange > 0f && cannons != null && cannons.ammoTypes.Length > (int)AmmoKind.Grape)
            {
                // 2026-12-11 (v32, the user: "not hard-coded — he makes the right decision more often"): every 30 s a
                // roll, 15% (dull) … 85% (clever, the Mind axis): "first open her side with round shot" — then he stays
                // at round shot's range and goes in for grape as her side breaks (0 → 60% broken); else he goes in at once
                float open = target != null && target.Damage != null && target.Helm != null
                    ? Mathf.Clamp01(HerSideOpen(target.Damage, target.Helm.Cannons) / 0.6f) : 1f;
                if (Time.time > openFirstRollAt)
                {
                    openFirstRollAt = Time.time + Cap.RollHold(20f);
                    bool was = openFirst;
                    openFirst = RollDecision(KOpenFirst) < Cap.LeanOf(Axis.Mind);
                    if (log && openFirst != was) Debug.Log($"[AI] {name}: grape plan — {(openFirst ? "opens her side with round shot first" : "goes in for grape at once")} " +
                                                          $"(her side {open * 60f:F0}% broken, Mind {Cap[Axis.Mind] * 100f:F0}% → {Cap.LeanOf(Axis.Mind) * 100f:F0}%)");
                    if (openFirst != was && open < 1f && target != null)
                        Think(openFirst ? $"спершу розбити йому борт ядрами, тоді впритул з картеччю (борт розбито на {open * 60f:F0}%)"
                                        : "іде на картеч одразу, не чекаючи, поки борт розіб'ють");
                }
                float closeIn = Cap.GrapeRange * (openFirst ? open : 1f);
                // v39: the grape fighter's range never past grapeNear (175 m), where a roll may load grape (GrapeNearRoll)
                own = Mathf.Lerp(own, Mathf.Clamp(bestRange[(int)AmmoKind.Grape] * Cap.RangeScale * 1.4f, 50f, Mathf.Min(own, GrapeNear)), closeIn);
            }
            if (memRangeFloor > 0f && k != AmmoKind.Grape) own = Mathf.Max(own, Mathf.Min(memRangeFloor, top));
            if (StallSettle && k != AmmoKind.Grape) own = Mathf.Max(own, Mathf.Min(settleRange, top));   // M6.12.11
            if (!copiesPlayers || !PlayersBestRange((int)k, out float theirs, out float n)) return own;
            return Mathf.Lerp(own, Mathf.Min(theirs, worthRange[(int)k]), Mathf.Min(n / 20f, 0.6f) * copyBlend);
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

        readonly float[] bestReach = new float[3];

        int tuneVersion;
        void UpdateRanges()
        {
            if (cannons == null || Time.time - rangeTime < 2f) return;
            rangeTime = Time.time;
            Cannon port = MiddleGun(Broadside.Port), stbd = MiddleGun(Broadside.Starboard);
            Cannon any = port ?? stbd;
            if (any == null) return;
            // #117: the combat knobs moved — another flight and another spread: the tables and the ranges anew
            if (tuneVersion != SailingGame.Core.CombatTune.Version)
            {
                tuneVersion = SailingGame.Core.CombatTune.Version;
                System.Array.Clear(tables, 0, tables.Length);
                System.Array.Clear(bestReach, 0, bestReach.Length);
                tableTarget = null;
            }
            for (int k = 0; k < 3 && k < cannons.ammoTypes.Length; k++)
            {
                var a = cannons.Ammo(k);
                if (a == null) continue;
                // 2026-12-11 (v35, a bug): the reach from both sides' middle guns, the longer. Heeled 8-11° or trimmed, the
                // lee lower-deck gun's muzzle is under the still sea level and Predict "lands" the ball at once: the reach
                // came out under 100 m, the gunnery table said "fire ≤ 40 m", the bot wanted 50 m and fired at nothing — in
                // 40% of the battles of runs "knipel" … "v35_check", for 43 s (median) or to the end (a quarter), half of
                // the "escapes". A reach under 0.6 of the best this battle is a bad reading: the best is kept
                float e = cannons.ElevationLimits(a).y;
                float r = Mathf.Max(port != null ? cannons.RangeAt(port, a, e, 0f, 0f) : 0f, stbd != null ? cannons.RangeAt(stbd, a, e, 0f, 0f) : 0f);
                if (float.IsNaN(r)) r = 0f;
                bestReach[k] = Mathf.Max(bestReach[k], r);
                range[k] = r >= 0.6f * bestReach[k] ? r : bestReach[k];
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
        float HitChance(int k, AmmoType a, float dist, float sinA, float lay = -1f, float aimOff = 0f) =>
            SpreadScale(k, dist, out float spread) ? RawHitChance(k, a, dist, sinA, spread, lay, aimOff)
                                                    : RawHitChance(k, a, dist, sinA, 1f, lay, aimOff) * Calibration(k, dist);

        // ------------------------------------------------------------------ convergence (M5.6, his nerve M6.9.5)

        /// <summary>
        /// How far from converged (ShipCannons.Bloom) he lets a side be when he fires: his nerve (Captain.ConvergeWant),
        /// worse under fire — her loaded side on us in her reach, or hits just taken.
        /// </summary>
        float WantBloom => Cap.ConvergeWant(UnderFire());

        /// <summary>
        /// The spread he waits for on this side: his nerve's (WantBloom), less patient the longer the side has been loaded
        /// past convergePatienceAfter (2026-12-09: an iron-nerved captain wanting 95% held a loaded side 47 s while the
        /// ship's motion never let it pass 60%). Never past convergePatienceFloor's convergence from waiting alone.
        /// </summary>
        float WantBloomFor(Broadside side)
        {
            float want = WantBloom;
            float over = cannons.LoadedFor(side) - convergePatienceAfter;
            if (over > 0f) want = Mathf.Max(want, Mathf.Min(want + over * convergePatienceDecay, 1f - convergePatienceFloor));
            return want;
        }

        /// <summary>The spread his plans count on: the guns converged as far as he waits for (when calm).</summary>
        float PlanLay => cannons != null ? cannons.SpreadScaleAt(Cap.ConvergeWant(false)) : 1f;

        bool UnderFire()
        {
            if (recentLoss * Mathf.Exp(-(Time.time - recentLossAt) / 4f) > 0.01f) return true;
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            if (theirs == null) return false;
            var facingUs = SideFacing(theirs, transform.position);
            if (SeenWait(theirs, facingUs) > 0f) return false;
            float dist = Flat(target.transform.position - transform.position).magnitude;
            return dist <= theirs.Reach(SeenShot(theirs, facingUs));
        }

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
        /// The arena's seeded battle in a scene loaded anew (M20.12): the broadside tables (cleared at 500 entries, so a
        /// lookup's answer depended on how many broadsides the copy had fired before) and who is aground, as in a copy just started.
        /// </summary>
        public static void ForgetSession()
        {
            SpreadByVolley.Clear(); volleyOwner.Clear(); ExpectedByVolley.Clear(); aground.Clear();
        }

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
                float expect = v.balls * RawHitChance(v.kind, v.ammo, v.dist, v.sinA, Mathf.Exp(mid), v.lay);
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
        class PendingVolley { public float herHeading, herSpeed, landAt, turned, slowed; public bool sampled; public float dist, expected, sinA, lay = 1f; public int got, kind, balls; public AmmoType ammo; public ShipTeam target; public readonly HashSet<int> hitBalls = new HashSet<int>(); }
        readonly Dictionary<int, PendingVolley> pendingVolleys = new Dictionary<int, PendingVolley>();
        float firingDist, firingExpected, firingSinA, firingLay = 1f, firingTof;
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
            if (who != cannons) { if (!who.SingleShot) SeeVolley(who, side, guns, a); return; }   // a single gun (GunLaying, M10.8) is no broadside
            if (!firingNow || volley == 0) return;
            pendingVolleys[volley] = new PendingVolley
            {
                dist = firingDist, expected = firingExpected, kind = (int)a.kind, sinA = firingSinA, lay = firingLay, ammo = a, target = target,
                balls = guns * Mathf.Max(a.pellets, 1),
                herHeading = target != null ? Heading(target.Helm != null ? target.Helm.Bow : target.transform.forward) : 0f,
                herSpeed = herSpeedSeen, landAt = Time.time + firingTof,
            };
            if (volleyOwner.Count > 500) volleyOwner.Clear();
            volleyOwner[volley] = this;
            if (ExpectedByVolley.Count > 500) ExpectedByVolley.Clear();
            ExpectedByVolley[volley] = firingExpected;
        }

        /// <summary>What hits on us cost lately (share of men + share of hull, forgotten over ~4 s): a hothead answers it (M6.9.7).</summary>
        void OnHitTaken(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (ship != damage || damage == null) return;
            recentLoss *= Mathf.Exp(-(Time.time - recentLossAt) / 4f);
            recentLossAt = Time.time;
            float loss = crew / (float)Mathf.Max(1, damage.crewMax) + hp / Mathf.Max(damage.hullHPMax, 1f);
            recentLoss += loss;
            lossTotal += loss;
            if (firstBloodAt < 0f && loss > 0f) firstBloodAt = Time.time;
            // #133 (ReturnFire): a ball of hers from beyond his far-approach range
            if (target != null && !h.exit && h.owner is Component hc && hc != null && hc.GetComponentInParent<ShipTeam>() == target)
            {
                float d = Flat(target.transform.position - transform.position).magnitude;
                herHitAt = Time.time;   // SettleOutgunned: she still out-shoots him (from any range)
                if (d >= farEdge)
                {
                    herFarHitAt = Time.time; herFarHitDist = d;
                    if (h.ball != 0) herFarBallsHit.Add(((long)h.volley << 32) | (uint)h.ball);
                }
            }
            // His temper (M6.9.5): a 5% broadside angers an ice-cold captain by 0.1, a hot one by 0.8
            anger = Mathf.Min(1f, Anger + loss * 10f * Cap.TemperGain);
            angerAt = Time.time;
            // Memory (M6.11): a broadside of hers that came along our keel (3 balls of it within 35° of it) raked us
            if (h.part == HitPart.Hull && !h.exit && h.volley != 0)
            {
                float along = Vector3.Angle(Flat(h.velocity), transform.forward);
                if (along < 35f || along > 145f)
                {
                    if (h.volley != rakeVolley) { rakeVolley = h.volley; rakeBalls = 0; }
                    if (++rakeBalls == 3)
                    {
                        rakedUs++;
                        int needs = Cap.CounterNeeds;
                        if (needs > 0 && rakedUs == needs)
                            Remember($"raked from {(along < 35f ? "astern" : "ahead")} ({rakedUs}x): will not show her his ends to a loaded side again",
                                     $"він дав поздовжній залп {(along < 35f ? "з корми" : "з носа")} ({rakedUs} р.) — більше не підставляє ніс і корму під його заряджений борт (#{Cap.AxisTag(Axis.Cunning)})");
                    }
                }
            }
        }

        float recentLossAt, lastDealtAt;

        void OnHitForCalibration(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            // What we have done to her this battle (share of her men + of her hull), for the exchange his memory weighs
            if (ship != null && target != null && ship == target.Damage && h.owner is Component oc && oc != null && oc.gameObject == gameObject)
            {
                dealtTotal += crew / (float)Mathf.Max(1, ship.crewMax) + hp / Mathf.Max(ship.hullHPMax, 1f);
                lastDealtAt = Time.time;
                if (firstBloodAt < 0f) firstBloodAt = Time.time;
            }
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
            if (v.sampled && v.expected >= 5f && v.got < 0.35f * v.expected && (v.turned >= 8f || v.slowed >= 1.5f)) Dodged(v);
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

        float RawHitChance(int k, AmmoType a, float dist, float sinA, float spread = 1f, float lay = -1f, float aimOff = 0f)
        {
            var h = target != null ? target.Hull : null;
            if (h == null || !Lookup(k, dist, out float tofAt, out _, out float descent)) return 0f;
            float length = h.Length, beam = 2f * Mathf.Max(h.HalfWidthAt((h.zMin + h.zMax) * 0.5f), length * 0.12f);
            float width = length * sinA + beam * Mathf.Sqrt(Mathf.Max(0f, 1f - sinA * sinA));
            // insideUnitCircle: each axis has a standard deviation of half the radius
            float aimDeg = AimError * BearingScale(dist);
            // The guns' spread (M5.6): the shot's own at this distance x how converged the side is (lay; < 0 = as he plans)
            float gunDeg = a.SpreadSigmaDeg(dist) * (lay > 0f ? lay : PlanLay);
            float sx = Mathf.Sqrt(Mathf.Pow(gunDeg + 0.5f * a.PelletCone, 2f) + aimDeg * aimDeg);
            // The lead mistake moves the aim along her course: across our line of fire when she is broadside on
            float lead = LeadSigma(dist, tofAt);
            float sigmaX = Mathf.Max(Mathf.Sqrt(Mathf.Pow(dist * Mathf.Tan(sx * Mathf.Deg2Rad), 2f) + Mathf.Pow(lead * sinA, 2f)), 0.05f) * spread;
            // HullShift (#175): the aim this far (m, across the line of fire) from her middle
            float pX = aimOff == 0f ? Erf(width * 0.5f / (sigmaX * 1.41421f))
                                    : Phi((width * 0.5f - aimOff) / sigmaX) - Phi((-width * 0.5f - aimOff) / sigmaX);

            float aimY = AimLocal((AmmoKind)k).y, yMin, yMax;
            switch ((AmmoKind)k)
            {
                case AmmoKind.Chain: yMin = h.deckY + 2f; yMax = aimY * 2f - h.deckY; break;
                case AmmoKind.Grape: yMin = h.waterlineY; yMax = h.deckY + 2.4f; break;
                default: yMin = h.waterlineY - 2f; yMax = h.deckY + 1.5f; break;   // under water the ball still holes her 3-4 m on
            }
            float sigmaDisp = dist * Mathf.Tan(gunDeg * Mathf.Deg2Rad);
            float rangeErr = Mathf.Sqrt(Mathf.Pow(dist * Mathf.Tan(AimError * Mathf.Deg2Rad) * 4f * RangeScale(dist), 2f) +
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
                    // 2026-12-11 (v32): by his own threshold (his level's × his fire discipline, as he fires: MinChance
                    // without anger). It was the level's alone: a disciplined captain planned broadsides out to where he
                    // then held fire ("hit chance only 46% (wants 65%)" at 475 m, worth firing said 510)
                    if (HitChance(k, a, d, 1f) >= Mathf.Min(difficulty.minCoverage * Cap.HoldFire, 0.9f)) worth = d;
                    if (ShotValue(k, a, d) >= 0.85f * top) best = d;
                }
                // v36: at his own round-shot range he fires, whatever the chance there (rangeChance, MinChance)
                if (k == (int)AmmoKind.Round)
                {
                    rangeChance = Mathf.Clamp(HitChance(k, a, RoundRange, 1f) * 0.95f, 0.05f, 1f);
                    for (float d = worth + 10f; d <= range[k]; d += 10f)
                        if (HitChance(k, a, d, 1f) >= Mathf.Min(rangeChance, difficulty.minCoverage * Cap.HoldFire)) worth = d;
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
            if (!Lookup(k, dist, out _, out _, out _)) return 0f;
            return HitChance(k, a, dist, 1f) * a.HitForce(dist);   // the distance law (M1.1)
        }

        static float Erf(float x)
        {
            float t = 1f / (1f + 0.3275911f * Mathf.Abs(x));
            float y = 1f - (((((1.061405429f * t - 1.453152027f) * t) + 1.421413741f) * t - 0.284496736f) * t + 0.254829592f) * t * Mathf.Exp(-x * x);
            return x >= 0f ? y : -y;
        }

        static float Phi(float x) => 0.5f * (1f + Erf(x * 0.70710678f));

        /// <summary>Seconds to turn through an angle with the helm hard over: the rudder going over, the swing, settling.</summary>
        float TurnTime(float degrees) => degrees < 1f ? 0f : helm.TurnLag(helm.TurnRateNow * 0.8f)   // RealSea (M8.9): + its slower helm and swing
                                                             + turnPlanScale * (Mathf.Min(degrees, 90f) + Mathf.Max(degrees - 90f, 0f) / longSwingShare) / Mathf.Max(helm.TurnRateNow * 0.8f, 0.3f)
                                                             + TurnTail(degrees, helm.TurnRateNow * 0.8f);

        /// <summary>
        /// The time the helm's easing adds at the end of a turn (2026-12-11, v35, M6.7.1): within helmHardWithin + the swing
        /// he reckons ahead (rate × helmLead) the helm comes off in proportion and the swing slows like a decay with
        /// τ = helmHardWithin / rate + helmLead, down to the last 3°. The turn model took the helm hard over to the end:
        /// turns took 1.36 (tack) … 1.57 (a plain turn) of what he reckoned (run "v33_check").
        /// </summary>
        /// <summary>
        /// 2026-12-11 (v36, M6.7.1): past the first 90° of a swing she turns at this share of the hard-over rate. On a long
        /// swing the helm is not hard over all the way (run "v35_check2": 20-26% of a 90°+ turn under full helm — the
        /// heading wanted moves as she goes round, the volley and the shore call), and the turns took 1.21 (90-135°),
        /// 1.26 (135-200°), 1.61 (200°+) of what he reckoned, the short ones 0.82-0.98.
        /// </summary>
        [SerializeField] float longSwingShare = 0.72f;
        /// <summary>
        /// 2026-12-11 (v39, M6.7.1, the user: "take the median and slow the model by it"): × the swing time in his turn
        /// models (TurnTime, TurnStep). Run arena_121126_2 (v36), real / planned time p50: tack 1.16 (n 473), turn 1.22
        /// (n 1057), wear 1.26 (n 1694) — 1.23 weighted by count.
        /// 2026-12-13 (TurnModel accepted, #104): × 0.9 (was the serialized 1.23; a stale value in a scene is ignored). The
        /// 1.23 came from real / planned medians of records that ran several orders into one turn; turns that went where
        /// planned took 0.70 of the plan (ref1).
        /// </summary>
        const float turnPlanScale = 0.9f;

        float TurnTail(float degrees, float rate)
        {
            float r = Mathf.Max(rate, 0.3f);
            float lead = SteerLead(helmLead, r);   // RealSea (M8.9): as Steer reckons it
            float zone = helmHardWithin + r * lead;
            float d = Mathf.Min(degrees, zone);
            if (d <= 3f) return 0f;
            float tau = helmHardWithin / r + lead;
            return Mathf.Max(0f, tau * Mathf.Log(d / 3f) - d / r);
        }

        // ------------------------------------------------------------------ navigation

        void Navigate(WindSystem wind)
        {
            planState = helm.ReadPlanState();   // #255: nothing of hers changes while he reckons
            sweepReady = false;
            hasGoal = false; farFromHer = false; stationKeep = false;
            preferredWeight = 0f;
            if (mode != Mode.Approach || target == null) { approachAngled = false; approachAngleNoted = -1f; }   // M6.12.4 (ApproachAngle)
            sailOrder = 1f;
            shoreSailCap = 1f;
            Vector3 pos = transform.position;
            if (ArenaGoalOn) { NavigateToArenaGoal(wind); return; }   // M20.13 "steer" only (#140)
            if (target == null || mode == Mode.Idle)
            {
                // Nothing to fight: keep the heading, easy sail
                returnFireOn = false;   // #133
                sailOrder = Mathf.Max(idleSail, 0.5f);
                if (!hasHeading) { desiredHeading = Heading(helm.Bow); hasHeading = true; }
                if (!float.IsNaN(arenaHeading)) desiredHeading = arenaHeading;   // M20.13 "turn" only (no turn model here: LastTurnPlan stays)
                ShoreGuard(wind);
                sailOrder = CapSail(sailOrder);
                return;
            }
            Vector3 tp = target.transform.position;
            Vector3 to = Flat(tp - pos);
            float dist = to.magnitude;
            float bearing = Heading(to);
            float ideal = IdealRange(ammo);
            if (closeUntil > Time.time) ideal = Mathf.Min(ideal, Mathf.Max(IdealRange(AmmoKind.Grape), 90f));   // her guns are empty: in close
            Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            farFromHer = (mode == Mode.Approach || mode == Mode.Rake || mode == Mode.Broadside) && dist > ideal * 1.3f + 40f;
            farLine = bearing;
            // #133: his far-approach edge (her hits from beyond it: ReturnFire) and the closing rate smoothed over ~5 s
            // (SettleOutgunned) — bookkeeping only, no roll
            farEdge = ideal * 1.3f + 40f;
            {
                float closingNow = ClosingSpeed(to, dist);
                float dtc = closingSmoothAt >= 0f ? Mathf.Max(Time.time - closingSmoothAt, 0f) : 999f;
                closingSmooth = Mathf.Lerp(closingSmooth, closingNow, 1f - Mathf.Exp(-dtc / 5f));
                closingSmoothAt = Time.time;
            }
            SettleOutgunnedTick(dist, ideal);   // #133, accepted 2026-12-14, #144 (before the bar: it may switch it)
            FightHereTick(dist, ideal);   // #152 (FightFromHere, v48)
            UpdateReturnFire(dist);

            switch (mode)
            {
                case Mode.Approach:
                {
                    // Head for a point on her windward side, where she will be (weather gauge: further to windward;
                    // a chase: straight for her)
                    // 2026-12-11 (M6.12.4): in his guns' reach, a short lead (≤ 10 s, was 40) and half the windward offset —
                    // arena run "check2": he made for a point ~240 m ahead of her, shot past, turned away, 254 → 413 m
                    bool near = dist <= worthRange[(int)AmmoKind.Round] * 1.15f;
                    // 2026-12-11 (M6.12.4): an approach that gets nowhere — both aim ahead of and to windward of each
                    // other and sail side by side (arena run "mirror1": 128 of 185 "escapes" were 2 min without a hit at
                    // 450-520 m, both approaching). Not 25 m nearer in 20 s, outside his range: straight at her for 30 s.
                    if (Time.time - approachCheckAt > 20f || approachCheckAt < 0f)
                    {
                        if (approachCheckAt >= 0f && Time.time - approachCheckAt < 25f && dist > approachCheckDist - 25f && dist > ideal * 1.3f + 40f
                            && approachStallUntil < Time.time)
                        {
                            approachStallUntil = Time.time + 30f;
                            stalls++;
                            Debug.Log($"[AI] {name}: approach gets nowhere ({approachCheckDist:F0} → {dist:F0} m in 20 s): straight at her for 30 s");
                            if (stalls >= 2) StallPlanRoll(dist);
                        }
                        else if (approachCheckAt >= 0f && dist < approachCheckDist - 25f) stalls = 0;
                        approachCheckAt = Time.time; approachCheckDist = dist;
                    }
                    bool stalled = approachStallUntil > Time.time;
                    // 2026-12-11 (v33): she runs (her AI retreats, the range opening) — after her, chase or no chase: no
                    // windward offset, a short lead. Run "knipel": while the runner retreated, the other was in Approach 63%
                    // of the time, his bow 90° off the line to her (median), the range opening 3.6 m/s, not one broadside
                    bool running = HerRunning(dist);
                    // v39 (2026-12-11, the user: "no-winner battles: 10% at most"): run v39_check — 36% without a winner;
                    // in their last 150 s both bots were in Approach (193 of 310 ship-runs), 450+ m apart, the range opening
                    // 61% of the time, she 104° off his bow (p50), his heading 96% the approach's own, the "gets nowhere"
                    // rule firing 8 times a battle. He made for where she would be in dist / his speed (up to 40 s, 300-
                    // 400 m ahead of her) and 0.6 × his range to windward of that: two bots doing it sail side by side.
                    // Now: the lead is the real intercept (her way against his speed; none — straight at her), at most
                    // 20 s; to windward 0.25 × his range when far (was 0.6), the weather gauge's 1.3 only within 600 m
                    float lead = stalled ? 0f : Mathf.Min(Intercept(Flat(tp - transform.position), Flat(target.Velocity), Mathf.Max(helm.TargetSpeed, 4f)),
                                                          running ? 15f : near ? 10f : 20f);
                    Vector3 windward = -wind.DirectionVector;
                    float offset = running || stalled ? 0f : gaugeUntil > Time.time && dist < 600f ? 1.3f : near ? 0.3f : 0.25f;
                    goal = tp + Flat(target.Velocity) * lead + Flat(windward).normalized * ideal * offset;
                    hasGoal = true;
                    // M6.12.4 (ApproachAngle, accepted 2026-12-13, #104; v44_main): far out of his reach and in hers, he scored
                    // headings by speed × cos(angle to the goal) — a beam reach ~69° off the line to her (goal led 10–20 s, to
                    // windward), closing 0.7–1.7 m/s at 6–7 m/s. Now the bow at a set angle off the line, on the side nearer his
                    // heading (as Evade): his evade angle when he holds his fire, else ApproachFireAngle (a side can still come to bear)
                    approachAngled = dist > ideal * 1.3f + 40f && InHerReach() && !running && !stalled;
                    if (approachAngled)
                    {
                        float angle = holdTillIn ? Cap.EvadeAngle : ApproachFireAngle;
                        float cur = Heading(helm.Bow);
                        float a = bearing + angle, b = bearing - angle;
                        preferred = Mathf.Abs(Mathf.DeltaAngle(cur, a)) <= Mathf.Abs(Mathf.DeltaAngle(cur, b)) ? a : b;
                        preferredWeight = 1.5f;
                        if (log && Mathf.Abs(angle - approachAngleNoted) > 1f)
                        {
                            float closing = Vector3.Dot(Flat(rb.linearVelocity) - Flat(target.Velocity), to / Mathf.Max(dist, 1f));
                            Debug.Log($"[AI] {name}: approaches at {angle:F0}° off the line (closing {closing:F1} m/s; {dist:F0} m, wants {ideal:F0})");
                        }
                        approachAngleNoted = angle;
                    }
                    else approachAngleNoted = -1f;
                    break;
                }
                case Mode.Broadside:
                    PreferBroadside(bearing, dist, ideal);
                    break;
                // v39 (the user): also when he uses her slowness (rigExploit) — hold station off her bow or stern, where his
                // side bears and hers doesn't, and follow her as she turns (he is the quicker), instead of raking passes
                case Mode.Rake when enemyHelpless > 0.5f || (holdDeadArc && !(stationFar && Time.time < stationFarUntil)):
                {
                    // Her guns bear only about her beam and she can't swing them round: lie off her bow or stern
                    float rel = Vector3.Angle(tBow, -to.normalized);   // 0 = right ahead of her, 180 = right astern
                    // v39: nearer (100-200 m, was 120-260 — run v39_check p50 284 m) and kept: a broadside only when the
                    // side toward her is loaded (or nearly), else back for the point on her keel line, led by her way —
                    // lying broadside to her end with the guns empty sailed him across and out of the arc (in it 41% of
                    // his Rake time)
                    float station = Mathf.Clamp(ideal, 100f, 200f);
                    // v41 (2026-12-12, M6.12.8): no further off than he can keep up with her swing — her turn rate hard
                    // over × the station is the way he needs across her end; his way now (4 m/s at least) / 1.1 of it.
                    // Run v40_check: he needed 5.9 m/s (p50) and made 4.8, had the way in 39% of the hold; with her rig
                    // over 70% he needed 9.2. Not nearer than 60 m: nearer still, no hold (stationFar, below)
                    float herRate = (target.Helm != null ? Mathf.Max(target.Helm.TurnRateNow, 0.3f) : 3f) * Mathf.Deg2Rad;
                    float canHold = Mathf.Max(helm.Speed, 4f) / (herRate * 1.1f);
                    stationFar = enemyHelpless <= 0.5f && canHold < 60f;
                    bool deadArc = rel > 145f || rel < 35f;
                    // (a nearer station while still rounding to her end, × 0.55, was tried and taken back: run v41b_check —
                    // in the arc 25% of the hold against 30%)
                    station = Mathf.Clamp(Mathf.Min(station, canHold), 60f, 200f);
                    stationWay = herRate * station * 1.1f;
                    if (stationFar)
                    {
                        // She swings faster than he can follow even at 60 m: a plain rake for RollHold(20 s), then he looks again
                        if (Time.time > stationFarUntil)
                        {
                            stationFarUntil = Time.time + Cap.RollHold(20f);
                            if (log) Debug.Log($"[AI] {name}: dead arc — she swings {herRate * Mathf.Rad2Deg:F1}°/s, he makes {helm.Speed:F1} m/s: can't keep up even at 60 m, rakes her in passes");
                            Think($"ворог повертає {herRate * Mathf.Rad2Deg:F1}°/с, наш хід {helm.Speed:F1} м/с — у мертвій зоні не втриматись, бере його проходами");
                        }
                    }
                    Vector3 end = rel >= 70f ? -tBow : tBow;
                    Vector3 herAhead = tp + Flat(target.Velocity) * 6f;
                    stationKeep = true;   // v40 (M6.12.8): sail by the way he needs to hold the station, below
                    if (deadArc && dist < station + 90f && dist > station * 0.45f)
                    {
                        bool ready = cannons == null || Wait(SideFacing(cannons, tp)) < 2.5f;
                        if (ready) { PreferBroadside(bearing, dist, station); break; }
                        goal = herAhead + end * station;
                        hasGoal = true;
                        break;
                    }
                    // Round her to the nearer end (the stern, unless the bow is clearly nearer), keeping the station distance
                    Vector3 fromHer = dist > 1f ? -to / dist : -tBow;
                    float swing = Vector3.SignedAngle(fromHer, end, Vector3.up);
                    Vector3 step = Quaternion.AngleAxis(Mathf.Clamp(swing, -50f, 50f), Vector3.up) * fromHer;
                    goal = herAhead + step * station;
                    hasGoal = true;
                    break;
                }
                case Mode.Rake when crossUntil > Time.time:
                {
                    // Crossing her bow: for the point ahead of her stem; there (within 30° of her bow) lie broadside
                    float rel = Vector3.Angle(tBow, -to.normalized);
                    if (rel < 30f) { PreferBroadside(bearing, dist, Mathf.Min(ideal, dist)); break; }
                    goal = crossPoint;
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
                    // She is aground: the end that lies in water we can float in ourselves (2026-12-11)
                    if (herAgroundSeen)
                    {
                        bool sternOk = WaterFor(stern), bowOk = WaterFor(bow);
                        if (sternOk != bowOk) goal = sternOk ? stern : bow;
                    }
                    hasGoal = true;
                    break;
                }
                case Mode.Evade:
                {
                    // 2026-12-10 (damage model 2.0, M3.9, M3.10): bow toward her at his evade angle (Captain.EvadeAngle, 25..45°) off the line — her balls glance
                    // off a slanting side; a stern or bow end-on to her is raked. The side nearer the heading now
                    float cur = Heading(helm.Bow);
                    float a = bearing + Cap.EvadeAngle, b = bearing - Cap.EvadeAngle;
                    preferred = Mathf.Abs(Mathf.DeltaAngle(cur, a)) <= Mathf.Abs(Mathf.DeltaAngle(cur, b)) ? a : b;
                    preferredWeight = 1.5f;
                    break;
                }
                case Mode.Ram:
                {
                    // Stem into her side: where her middle will be when we get there
                    RamAimFrozen = !(RamWorth(out Vector3 aim, out _, out _, out float rk) - Cap.RiskDread * RiskOf(rk) > 0f);   // read only: the arena's "ram" (#140)
                    if (!RamAimFrozen) ramAim = aim;
                    goal = ramAim;
                    hasGoal = true;
                    break;
                }
                case Mode.Retreat:
                case Mode.Lure:
                {
                    // Stern to her first (the smallest target, out of her broadside), downwind if that is near enough;
                    // getting nowhere for 10 s: stern to her, wind or no wind (MECHANICS.md M6.2)
                    if (mode == Mode.Retreat) UpdateRetreatProgress(dist);   // a feint is meant to let her close (2026-12-09)
                    float downwind = retreatStuck ? 0f : 0.4f;
                    Vector3 away = Flat(wind.DirectionVector).normalized * downwind + (dist > 1f ? -to / dist : Vector3.zero);
                    // Memory (M6.11): she rakes a stern shown to her — run 30° off the line, on the side nearer our heading.
                    // 2026-12-10 (damage model 2.0, M3.10): within her round-shot reach always — a stern square to her is raked
                    if ((guardOblique || dist < range[(int)AmmoKind.Round]) && away.sqrMagnitude > 1e-4f)
                        away = Quaternion.AngleAxis(Vector3.SignedAngle(away, helm.Bow, Vector3.up) >= 0f ? 30f : -30f, Vector3.up) * away;
                    goal = pos + (away.sqrMagnitude > 1e-4f ? away.normalized : helm.Bow) * 1000f;
                    // A small ship from a big one (M6.13): for the shoal she can't follow into, if there is one near
                    if (mode == Mode.Retreat && ShoalEscape && !RefugeWater(pos) && FindRefuge(out Vector3 refuge)) goal = refuge;
                    hasGoal = true;
                    break;
                }
            }
            // The arena's "kite" (M20.13, #133; never in the game): beam to the line to her, edging away (or in) to keep the range
            if (!float.IsNaN(arenaKite))
            {
                float cur = Heading(helm.Bow);
                float a = bearing + 90f, b = bearing - 90f;
                float beam = Mathf.Abs(Mathf.DeltaAngle(cur, a)) <= Mathf.Abs(Mathf.DeltaAngle(cur, b)) ? a : b;
                float away = Mathf.Clamp((arenaKite - dist) / 40f, -1f, 1f) * 90f;   // + = away from her (90: straight away)
                preferred = beam + Mathf.Sign(Mathf.DeltaAngle(bearing, beam)) * away;
                preferredWeight = 3f;
                hasGoal = false; approachAngled = false; stationKeep = false;
            }
            desiredHeading = ChooseHeading(wind);
            hasHeading = true;
            headingWhy = mode switch
            {
                Mode.Approach when approachAngled => $"approach: {approachAngleNoted:F0}° off the line to the enemy, {dist:F0} m",
                Mode.Approach => $"approach: to the enemy's windward side, {Flat(goal - pos).magnitude:F0} m to go",
                Mode.Broadside => $"broadside: {BestSide()} toward the enemy, range {dist:F0} m (wants {ideal:F0})",
                Mode.Rake when crossUntil > Time.time => "crossing the enemy's bow",
                Mode.Rake when stationKeep => hasGoal ? $"dead arc: round to the enemy's bow or stern ({Flat(goal - pos).magnitude:F0} m to go)"
                                                                : $"dead arc: lying off the enemy's bow or stern, broadside to it ({dist:F0} m)",
                Mode.Rake => hasGoal ? "rake: across the enemy's bow or stern" : $"rake: lying broadside there ({dist:F0} m)",
                Mode.Evade => "evade: bow toward the enemy's loaded guns, at an angle",
                Mode.Retreat => tacRepairUntil > Time.time || tacRepairing ? "tactical repair: stern to the enemy"
                              : ShoalEscape && RefugeWater(pos) ? "retreat: on the shoal, where the enemy can't follow"
                              : ShoalEscape && refugeFound ? $"retreat: for the shoal the enemy can't follow into, {Flat(refugeAt - pos).magnitude:F0} m"
                              : "retreat: away, off the wind",
                Mode.Lure => "feint: running, to draw the enemy in bow on",
                Mode.Ram => $"ram: stem into the enemy's side, {Flat(goal - pos).magnitude:F0} m to go",
                _ => mode.ToString(),
            };
            bool fighting = mode == Mode.Approach || mode == Mode.Broadside || mode == Mode.Rake;
            // Running away she still fires, if a small turn brings a side to bear; a retreat that gets nowhere: only a
            // side that already bears (2026-12-08: he kept broadside at 150 m "retreating", her grape on him)
            float turnCap = fighting ? 150f : mode == Mode.Retreat ? (retreatStuck ? cannons.TraverseLimit : 35f) : mode == Mode.Ram ? 15f : 0f;   // ramming: only a side nearly bearing
            // 2026-12-11 (v32): closing in, well outside his range — only a side nearly bearing (≤ 40° of turn), he keeps
            // closing. Run "v32_check": 40-47% of the time in Approach at 390-480 m, half the broadsides from it at 330-380 m
            // (turning up to 150° for each), the approach "getting nowhere" 5 times a battle. A runner he still turns on (M6.12.8)
            if (mode == Mode.Approach && dist > ideal * 1.3f + 40f && !HerRunning(dist))
            {
                // ...65° when the approach got nowhere and he chains her or fights from here (M6.12.11)
                // M6.12.4 (ApproachAngle): closing at ApproachFireAngle (not holding fire), a side is 50° off — up to 50° of turn
                if (!fightHere)   // #152 (FightFromHere, v48): any turn onto a firing heading
                    turnCap = Mathf.Min(turnCap, StallChain || StallSettle ? 65f : approachAngled && !holdTillIn ? ApproachFireTurn : 40f);
                // ...and not at all while the chance per ball here is under what he fires at (run "v32_check3": 38% of his
                // headings in a far approach were "onto the firing heading", for broadsides he then held)
                var shot = cannons.Ammo((int)ammo);
                if (shot != null && HitChance((int)ammo, shot, dist, 1f) < FireBar) turnCap = 0f;   // #133: MinChance unless ReturnFire
                // 2026-12-11 (v32): "holds his fire till he is in" — a roll every 30 s of such an approach, 15% … 85% by
                // Fire discipline (CLAUDE.md: a chance). Held: no turning onto a firing heading at all, only a side that
                // already bears fires. Run "v32_check5": a close fighter beyond 300 m spent 42% of his heading calls turning
                // onto a broadside, 78° off the line to her, closing at 1 m/s — and seldom got to his grape
                if (Time.time > holdTillInRollAt)
                {
                    holdTillInRollAt = Time.time + Cap.RollHold(20f);
                    bool was = holdTillIn;
                    // #133 (ReturnFire): she out-shoots him from here — the lean × 0.4 (15-85% → 6-34%), still a roll
                    float holdLean = Cap.LeanOf(Axis.FireDiscipline);
                    if (returnFireOn) holdLean *= ReturnFireHoldLean;
                    holdTillIn = RollDecision(KHoldTillIn) < holdLean;
                    if (log && holdTillIn != was) Debug.Log($"[AI] {name}: closing in from {dist:F0} m (wants {ideal:F0}) — {(holdTillIn ? "holds his fire till he is in" : "fires on the way in")}" +
                                                            (returnFireOn ? $" (return fire: lean {holdLean * 100f:F0}%)" : ""));
                }
                if (holdTillIn && !fightHere) turnCap = 0f;   // #152: the hold does not count while he fights from here
            }
            else holdTillInRollAt = -1f;
            // 2026-12-11 (v36, M6.12.4): a rake or a broadside well outside his range — the same: only a side nearly
            // bearing (≤ 60° of turn), the tactic steers the rest. Run "v35_check2": in no-winner battles the ships were at
            // 243 m (median) 160 s before the end and over 700 m by the end, each turning onto his firing heading (up to
            // 150°) broadside after broadside — square to the line or away from her — while the range opened
            bool farFight = (mode == Mode.Rake || mode == Mode.Broadside) && dist > ideal * 1.3f + 40f && !(mode == Mode.Rake && enemyHelpless > 0.5f && dist < 320f);
            // M6.12.8 (RigFollowUp): her rig broken and her loaded side not bearing on him — every side fires on the way
            // round her (ref1: 2.2 broadsides in the 120 s after her rig fell under 0.4; 3+ of them: won 76% against 30%)
            bool cashIn = mode == Mode.Rake && dist < 320f && ChainDone(out _) && !HerLoadedSideBears();
            if (cashIn && log && Time.time - cashInLogAt > 20f)
            {
                cashInLogAt = Time.time;
                Debug.Log($"[AI] {name}: rig follow-up — she is crippled and her side doesn't bear: fires on the way round ({dist:F0} m)");
            }
            if (farFight && !cashIn) turnCap = Mathf.Min(turnCap, 60f);
            // v41 (2026-12-12, M6.12.8): going for his station in her dead arc and not in the arc yet — the same 60°: a
            // side nearly bearing fires, the station steers the rest. Run v40_check: 43% of the hold's heading calls
            // were "onto the firing heading" (up to 150°), in the arc 31% of the time
            if (stationKeep && hasGoal && enemyHelpless <= 0.5f)
            {
                float relHer = Vector3.Angle(tBow, -to.normalized);
                if (relHer > 35f && relHer < 145f && !cashIn) turnCap = Mathf.Min(turnCap, 60f);
            }
            // 2026-12-11 (v33): after a runner, beyond 0.7 of his reach — only a short turn onto a broadside (≤ 45°), not one
            // that loses him the ground he made (M6.12.8; it was up to 150°: he fell behind at every broadside)
            if (mode == Mode.Approach && HerRunning(dist) && dist > worthRange[(int)AmmoKind.Round] * 0.7f) turnCap = Mathf.Min(turnCap, 45f);
            // 2026-12-10 (M3.12): the helm gone (rudder jammed, wheel hit): no turning onto a firing heading — only the side that bears
            if (!float.IsNaN(arenaKite)) turnCap = 60f;   // the arena's "kite" (#133): she fires whatever her mode's restraint
            if (!float.IsNaN(arenaCircle)) turnCap = 0f;   // the arena's "circle" (#133): only a side that bears; her helm is CircleSteer's
            if (helm.HelmGone) turnCap = 0f;
            float press = Press(dist, ideal);
            pressHoldNow = press * PressHold;
            if (turnCap > 0f && PlanVolley(wind, turnCap, out float fireHeading, out float slack))
            {
                if (MustTurn(slack, fireTurnSide))
                {
                    // Time to turn onto the firing heading: nothing else now
                    desiredHeading = fireHeading;
                    if (!committed) latchMode = mode;
                    committed = true;
                    headingWhy = $"volley {(Broadside)fireTurnSide}: onto the firing heading";
                }
                else
                {
                    // Time to spare: the tactic may steer, but never so far off that turning back takes longer than the time left
                    committed = false;
                    float budget = Mathf.Max(helm.TurnRateNow * 0.8f, 0.3f) * Mathf.Max(slack - volleyMargin, 0f) * 0.5f;
                    // 2026-12-11 (v32): closing in well outside his range, a loaded side does not hold the heading — he goes
                    // for her and fires only when the turn onto the firing heading comes (≤ 40°, above). Run "v32_check2":
                    // in Approach beyond 300 m his heading was 85° off the line to her (median), the range closed in half
                    // the time not at all — the side waited broadside on for a chance his level would not take (46% of 65%)
                    if ((mode == Mode.Approach && dist > ideal * 1.3f + 40f && !HerRunning(dist) && !fightHere) || farFight) budget = 180f;   // #152: fighting from here the side holds the heading
                    // Far outside his range (Press): the range first — up to 40° off the firing heading, the broadside up to 10 s late
                    if (press > 0.05f && !fightHere)
                    {
                        budget = Mathf.Max(budget, press * (mode == Mode.Approach ? 90f : PressAngle));   // closing in: up to straight at her
                        if (Time.time - pressNotedAt > 30f)
                        {
                            pressNotedAt = Time.time;
                            if (log) Debug.Log($"[AI] {name}: presses in (x{press:F2}): {dist:F0} m, wants {ideal:F0} — the range before the broadside " +
                                               $"(exchange so far: lost {lossTotal * 100f:F0}%, dealt {dealtTotal * 100f:F0}%; anger {Anger * 100f:F0}%)");
                            Think($"надто далеко для нього ({dist:F0} м, хоче {ideal:F0}) — іде ближче навскоси, залпи рідше " +
                                  $"(обмін: втратив {lossTotal * 100f:F0}%, завдав {dealtTotal * 100f:F0}%)");
                        }
                    }
                    float dev = Mathf.DeltaAngle(fireHeading, desiredHeading);
                    if (Mathf.Abs(dev) > budget)
                    {
                        desiredHeading = fireHeading + Mathf.Sign(dev) * budget;
                        headingWhy += $"; held within {budget:F0}° of the {(Broadside)fireTurnSide} firing heading ({slack:F1} s to spare{(press > 0.05f ? $", pressing in x{press:F2}" : "")})";
                    }
                }
            }
            else { fireTurnSide = -1; committed = false; }
            // v41 (2026-12-12, M6.7): a turn of 60°+ once begun is kept for headingHold s (or till the bow is within 20° of
            // it): another heading over 90° away from it waits — unless it is the firing heading he must turn onto now, the
            // mode changed, or the kept heading runs into a ship (the ground watch, below, overrides it as any heading).
            // Run v40_check: the heading wanted swung over 90° within 4 s 1.59 times a ship-minute (v39c 1.32); a
            // broadside came of 27% of the turns onto a firing heading, such a call lasted 3 s (p50)
            {
                float bowH = Heading(helm.Bow);
                bool held = fighting && Time.time < headingHeldUntil && mode == headingHeldMode
                            && Mathf.Abs(Mathf.DeltaAngle(bowH, headingHeld)) >= 20f;
                if (held && !committed && Mathf.Abs(Mathf.DeltaAngle(desiredHeading, headingHeld)) > 90f
                    && CollisionRisk(Dir(headingHeld), Mathf.Max(helm.Speed, 1f)) <= 0.3f)
                {
                    desiredHeading = headingHeld;
                    headingWhy += $"; keeps the turn he began ({headingHeldUntil - Time.time:F0} s more)";
                }
                else if (!fighting) headingHeldUntil = -1f;
                else if (held && Mathf.Abs(Mathf.DeltaAngle(desiredHeading, headingHeld)) <= 90f) headingHeld = desiredHeading;
                else if (Mathf.Abs(Mathf.DeltaAngle(bowH, desiredHeading)) > 60f)
                {
                    headingHeld = desiredHeading;
                    headingHeldUntil = Time.time + headingHold;
                    headingHeldMode = mode;
                }
                else headingHeldUntil = -1f;
            }
            // v40 (M6.12.8, M6.12.9): holding a station — the dead arc, or a grape fighter within grapeNear + 50 m — he may
            // take in sail down to one tier (his character's least sail in a fight is for the plain broadside); going for
            // the point in her dead arc, sail for her way plus the distance to go (StationSail), not all sail
            bool closeStation = mode == Mode.Broadside && ideal <= GrapeNear && dist < GrapeNear + 50f;
            if (stationKeep && hasGoal) sailOrder = StationSail(wind, goal);
            else if (mode == Mode.Broadside || (mode == Mode.Rake && !hasGoal))
                sailOrder = KeepAbeamSail(wind, to, dist, stationKeep || closeStation ? 1f / 3f : -1f);
            if (mode == Mode.Approach) sailOrder = ApproachSail(sailOrder, to, dist, ideal);   // v40: not past her at 25 m/s (M6.12.4)
            if (!float.IsNaN(arenaHeading)) { desiredHeading = arenaHeading; headingWhy = "arena: ordered heading"; }   // M20.13 "turn" only
            if (!float.IsNaN(arenaCircle)) { desiredHeading = CircleHeading(out _); headingWhy = "arena: circling, her beam to him"; }   // M20.13 "circle" (B) only
            ShoreGuard(wind);   // last: no tactic or volley takes her onto the ground (unless he doesn't see it, M6.13)
            NoteHeldChoice();   // #142: logged only if the heading held is the one steered
            // Which way round the helm goes (reckoning with the wind: the quicker way, M6.7), and does the way go through the wind
            bool throughWind = false;
            float turnLeft = Mathf.Abs(Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading));
            turnSign = 0;
            if (readsWind && turnLeft > 10f)
            {
                TurnChoice(wind, desiredHeading, out turnSign);
                float cur0 = Heading(helm.Bow);
                int way = turnSign != 0 ? turnSign : (Mathf.DeltaAngle(cur0, desiredHeading) >= 0f ? 1 : -1);
                BuildSweep(wind, cur0);
                LastTurnPlan = SweepPath(wind, desiredHeading, way, out throughWind);
                LastTurnPlanDeg = way > 0 ? Mathf.Repeat(desiredHeading - cur0, 360f) : Mathf.Repeat(cur0 - desiredHeading, 360f);   // the arena's record compares it with the turn made
                if (turnSign != 0 && Mathf.Sign(Mathf.DeltaAngle(cur0, desiredHeading)) != turnSign) headingWhy += " (the long way round: through the wind would be slower)";
            }
            // Round the ground (M6.13.1): the way he chose, whatever the wind would rather (the sweep over the ground was reckoned that way)
            if (escaping && escapeSign != 0) turnSign = escapeSign;
            // Sails are set in tiers (3, like the player's W / S: ShipSails.SetLevel): he thinks in tiers too (M6.7).
            // v40 (2026-12-12, M6.7.2, the user: "he weighs what matters now: way, or a tighter turn"): the tier that turns
            // her soonest, counting the time to make way again after it by how much he needs way now (TurnSail). It was:
            // a big turn in the fight (> 70°), one tier in
            sailOrder = TurnSail(wind, turnLeft, sailOrder, throughWind, to, dist, ideal, bearing);
            // Turning to fire, slow: way on her — at least two tiers
            if (committed && helm.Speed < 4.5f) sailOrder = Mathf.Max(sailOrder, 2f / 3f);
            if (!float.IsNaN(arenaKite)) sailOrder = dist < arenaKite ? 1f : dist < arenaKite + 40f ? 2f / 3f : 1f / 3f;   // the arena's "kite" (#133)
            if (!float.IsNaN(arenaCircle)) sailOrder = 1f;   // the arena's "circle" (#133)
            if (chasePress && mode != Mode.Retreat) sailOrder = 1f;   // v39: pressing the chase, all sail (the ground watch still caps it)
            sailOrder = Mathf.Round(Mathf.Clamp01(sailOrder) * 3f) / 3f;
            sailOrder = CapSail(sailOrder);   // last: the ground watch (M6.13.1)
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
        /// The arena's "steer" (M20.13, #140; never in the game): Navigate with <see cref="arenaGoal"/> the goal and no
        /// tactic — his heading choice for it, the ground watch, the way round as Navigate reckons it, all sail.
        /// </summary>
        void NavigateToArenaGoal(WindSystem wind)
        {
            goal = arenaGoal; goal.y = transform.position.y;
            hasGoal = true;
            approachAngled = false; stationKeep = false;
            committed = false; fireTurnSide = -1; headingHeldUntil = -1f;
            desiredHeading = ChooseHeading(wind);
            hasHeading = true;
            headingWhy = $"arena: for the goal, {Flat(goal - transform.position).magnitude:F0} m";
            ShoreGuard(wind);
            NoteHeldChoice();
            float turnLeft = Mathf.Abs(Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading));
            turnSign = 0;
            if (readsWind && turnLeft > 10f)
            {
                TurnChoice(wind, desiredHeading, out turnSign);
                float cur0 = Heading(helm.Bow);
                int way = turnSign != 0 ? turnSign : (Mathf.DeltaAngle(cur0, desiredHeading) >= 0f ? 1 : -1);
                BuildSweep(wind, cur0);
                LastTurnPlan = SweepPath(wind, desiredHeading, way, out _);
                LastTurnPlanDeg = way > 0 ? Mathf.Repeat(desiredHeading - cur0, 360f) : Mathf.Repeat(cur0 - desiredHeading, 360f);
            }
            if (escaping && escapeSign != 0) turnSign = escapeSign;
            sailOrder = CapSail(1f);
        }

        float stationWay;          // v41: m/s across her end to keep up with her swing at the station (Navigate)
        bool stationFar;           // v41: her swing outruns his way even at the nearest station (Navigate)
        float stationFarUntil = -1f;
        [Tooltip("A turn of 60°+ once begun is kept this long against a heading over 90° away from it, s (v41, MECHANICS.md M6.7)")]
        [SerializeField] float headingHold = 8f;
        float headingHeld, headingHeldUntil = -1f;
        Mode headingHeldMode;
        bool stationKeep;          // v40: Rake holds a station in her dead arc this tick (Navigate)
        bool approachEased;        // v40: a tier in, closing too fast (ApproachSail)
        float turnSailPick = -1f, turnSailUntil = -1f;   // v40: the tier TurnSail chose, held till then

        /// <summary>Speed at which the range closes, m/s (+ = closing): our way and hers along the line between us.</summary>
        float ClosingSpeed(Vector3 to, float dist) =>
            dist > 1f && target != null ? Vector3.Dot(Flat(rb.linearVelocity) - Flat(target.Velocity), to / dist) : 0f;

        /// <summary>The share of the canvas (ShipSails.AreaAtLevel) a sail order gives; the order itself without sails.</summary>
        float AreaAt(float level) => helm.Sails != null ? helm.Sails.AreaAtLevel(level) : Mathf.Clamp01(level);

        /// <summary>The fewest tiers whose canvas gives at least this share of the full-sail speed (thrust = canvas × polar).</summary>
        float TierForShare(float share)
        {
            for (int t = 1; t < 3; t++) if (AreaAt(t / 3f) >= share - 0.02f) return t / 3f;
            return 1f;
        }

        /// <summary>
        /// v40 (2026-12-12, M6.12.4): closing in, within 2.5 × his range — no faster than the room he has to lose:
        /// allowed = max(3 m/s, (range now − his range) / 15 s). Closing faster: a tier less (one at least), back when the
        /// closing falls under 0.7 × allowed. Not when he presses a chase, she runs or draws away, or he makes under 4 m/s.
        /// Why: in Approach the sails were always full; two Trinidads in a gale at 10-16 m/s passed 72 m apart closing at
        /// ~25 m/s without a broadside and were 700 m apart a minute later. Liners: no winner in 11-18% at a 0-3 m/s wind,
        /// 64-66% at 12+ (run v39b_check).
        /// </summary>
        float ApproachSail(float order, Vector3 to, float dist, float ideal)
        {
            float closing = ClosingSpeed(to, dist);
            float herAway = dist > 1f ? Vector3.Dot(Flat(target.Velocity), to / dist) : 0f;   // + = she draws away
            bool applies = dist < ideal * 2.5f && !chasePress && !HerRunning(dist) && herAway < 1f && helm.Speed >= 4f;
            if (!applies) { approachEased = false; return order; }
            float allowed = Mathf.Max(3f, (dist - ideal) / 15f);
            bool was = approachEased;
            if (closing > allowed) approachEased = true;
            else if (closing < 0.7f * allowed) approachEased = false;
            if (approachEased != was)
            {
                if (log) Debug.Log($"[AI] {name}: closing at {closing:F1} m/s, {dist:F0} m (wants {ideal:F0}, allowed {allowed:F1}) — " +
                                   (approachEased ? "a tier less sail, not to shoot past her" : "sail again"));
                Think(approachEased ? $"зближується надто швидко ({closing:F1} м/с на {dist:F0} м, хоче {ideal:F0}) — ярус менше вітрил, щоб не проскочити"
                                    : "зближення сповільнилось — вітрила знову");
            }
            if (!approachEased) return order;
            float tier = Mathf.Round(Mathf.Clamp01(order) * 3f) / 3f;
            return Mathf.Max(tier - 1f / 3f, 1f / 3f);
        }

        /// <summary>
        /// v40 (2026-12-12, M6.12.8): going for his station in her dead arc — the way he needs: her way along his heading +
        /// the distance to the point / 20 s (0…6 m/s), as the fewest tiers that give it (one tier at least). Run v39c_check:
        /// the holder made 6.0 m/s against her 2.5 under all sail (0.88), circling a 100-200 m station on a 123 m radius,
        /// in the arc 34% of the time, a stay 11 s.
        /// </summary>
        float StationSail(WindSystem wind, Vector3 point)
        {
            Vector3 dir = Dir(desiredHeading);
            float theirAlong = Vector3.Dot(Flat(target.Velocity), dir);
            float want = theirAlong + Mathf.Clamp(Flat(point - transform.position).magnitude / 20f, 0f, 6f);
            want = Mathf.Max(want, stationWay);   // v41: never less than her swing takes across her end at this station
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float full = helm.PolarSpeed(wind.TrueWindAngle(dir), wind.Speed) * power;
            if (full < 0.5f) return 1f;
            return Mathf.Clamp(TierForShare(want / full), 1f / 3f, 1f);
        }

        /// <summary>
        /// v40 (2026-12-12, M6.7.2, the user: "the bot weighs what matters more now: way — running, chasing, a manoeuvre,
        /// the blind spot — or taking sail in to turn tighter at the cost of way"). For each tier up to the order: the way
        /// it gives on the new heading (polar × canvas share × rig), the mean way over the turn ((now + that) / 2), the
        /// time to swing turnLeft at it (ShipHelmControl.TurnRateAt: the radius shrinks with the sail and the speed, M7.3),
        /// and the time to make way again after (the speed lost / her acceleration) × how much he needs way now (speedNeed:
        /// 1 closing on her from beyond his range as she draws away; 0.5 in Approach within 1.1 × his reach and by default;
        /// 0.75 in Approach further out; 0.25 turning back to her (> 90°), going for her dead arc, onto a firing heading).
        /// The cheapest tier, held 6 s or till 20° are left. Way first, no sail taken in: running, a feint, a ram, pressing
        /// a chase, a turn through the wind, under 4 m/s, or her far off (> 1.5 × his reach) with < 60° to turn.
        /// </summary>
        float TurnSail(WindSystem wind, float turnLeft, float order, bool throughWind, Vector3 to, float dist, float ideal, float bearing)
        {
            float tier = Mathf.Round(Mathf.Clamp01(order) * 3f) / 3f;
            if (wind == null || target == null || mode == Mode.Retreat || mode == Mode.Lure || mode == Mode.Ram || chasePress || throughWind
                || turnLeft < 20f || tier < 0.5f)
            { turnSailPick = -1f; return order; }
            if (turnSailPick > 0f && Time.time < turnSailUntil) return Mathf.Min(order, turnSailPick);
            float roundReach = range[(int)AmmoKind.Round];
            if (helm.Speed < 4f || (dist > roundReach * 1.5f && turnLeft < 60f)) { turnSailPick = -1f; return order; }
            float closing = ClosingSpeed(to, dist);
            bool turnBack = turnLeft > 90f && Mathf.Abs(Mathf.DeltaAngle(desiredHeading, bearing)) < 60f;
            float need = committed || (mode == Mode.Rake && hasGoal) || turnBack ? 0.25f
                       : mode == Mode.Approach && dist > ideal && closing < 0f ? 1f
                       : mode == Mode.Approach && dist > roundReach * 1.1f ? 0.75f
                       : 0.5f;
            Vector3 dir = Dir(desiredHeading);
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float vFull = helm.PolarSpeed(wind.TrueWindAngle(dir), wind.Speed) * power;
            float vOrder = vFull * AreaAt(tier);
            float drag = rb != null ? rb.linearDamping : 0.4f;
            // v41 (2026-12-12, M6.7.2): the turn as it really goes (TurnSim) — the canvas comes in over the furl time and
            // the way follows it, the turn rate by both at every step. It was: the mean of the way now and the way after,
            // the canvas in at once. Run v40_check: 8264 times (20.7 a battle) he took sail in reckoning 20 s against 26;
            // turns of 60°+ from 7+ m/s took 30.7 s per 90° with sail taken in (least way 4.6 m/s) and 24.8 s without
            // (8.3 m/s). Less sail only when it is clearly cheaper: by a tenth and a second
            float tOrder = TurnSim(turnLeft, AreaAt(tier), vFull, out float vEndOrder);
            // v45 (2026-12-13, M7.7): the way back as the physics gives it (WayRate: 90% of what was lost), not the speed lost
            // over the full push
            float costOrder = tOrder + need * WayBackTime(vEndOrder, vOrder, drag);
            float best = tier, bestCost = costOrder, tBest = tOrder;
            for (int t = Mathf.RoundToInt(tier * 3f) - 1; t >= 1; t--)
            {
                float s = t / 3f;
                float tTurn = TurnSim(turnLeft, AreaAt(s), vFull, out float vEnd);
                float cost = tTurn + need * WayBackTime(vEnd, vOrder, drag);
                if (cost < costOrder * 0.9f - 1f && cost < bestCost - 0.01f) { bestCost = cost; best = s; tBest = tTurn; }
            }
            turnSailUntil = Time.time + 6f;
            if (best < tier - 0.01f && Mathf.Abs(best - turnSailPick) > 0.01f)
            {
                if (log) Debug.Log($"[AI] {name}: takes in sail to turn tighter ({turnLeft:F0}° left: {tBest:F0} s at {Mathf.RoundToInt(best * 3f)}/3, " +
                                   $"{tOrder:F0} s under {Mathf.RoundToInt(tier * 3f)}/3; way needed {need:F2})");
                Think($"прибирає вітрила, щоб повернути крутіше (лишилось {turnLeft:F0}°: {tBest:F0} с на {Mathf.RoundToInt(best * 3f)}/3 ярусах, " +
                      $"{tOrder:F0} с на {Mathf.RoundToInt(tier * 3f)}/3; потреба в ході {need:F2})");
            }
            turnSailPick = best;
            return Mathf.Min(order, best);
        }

        /// <summary>
        /// v41 (M6.7.2): seconds to swing <paramref name="turnLeft"/>° with the sail going to this share of the canvas, as
        /// the ship really does it (ShipHelmControl.FixedUpdate, ShipSails): the canvas moves from what is set now over
        /// the set / furl time, the way follows the canvas (the water's drag + the limited push), the turn rate at every
        /// half second by the way and the canvas then (× 0.8: the helm is not hard over all the way). vEnd: her way at the end.
        /// </summary>
        float TurnSim(float turnLeft, float areaTo, float vFull, out float vEnd)
        {
            float a = helm.SailSet, v = Mathf.Max(helm.Speed, 0f), done = 0f, t = 0f;
            var sl = helm.Sails;
            float over = sl != null ? (areaTo < a ? sl.furlTime : sl.setTime) / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.SailWork) : 1f;
            float aRate = Mathf.Abs(areaTo - a) / Mathf.Max(over, 0.1f);
            float damp = rb.linearDamping;
            const float dt = 0.5f;
            while (done < turnLeft && t < 120f)
            {
                a = Mathf.MoveTowards(a, areaTo, aRate * dt);
                float vTo = vFull * a;
                v = WayAfter(v, vTo, damp, dt);   // v45 (M7.7): the physics' own law (was the push before the hull carried its way)
                done += Mathf.Max(helm.TurnRateAt(v, a, planState) * 0.8f, 0.3f) * dt;
                t += dt;
            }
            vEnd = v;
            return t;
        }

        /// <summary>
        /// Lying broadside to her: sail to keep her abeam — she falls behind the beam: take in sail; she draws ahead:
        /// set more. Matches her speed along our course plus a correction, as a share of what full sail would give here.
        /// </summary>
        /// <param name="floor">The least sail, 0..1; below 0 — his character's least sail in a fight (minFightSail). v40:
        /// one tier when he holds a station (the dead arc, a grape fighter close in): 0.85 rounds to all sail.</param>
        float KeepAbeamSail(WindSystem wind, Vector3 to, float dist, float floor = -1f)
        {
            if (dist < 1f) return 1f;
            Vector3 bow = helm.Bow;
            float rel = Mathf.Abs(Vector3.SignedAngle(bow, to, Vector3.up));   // 90 = abeam, > 90 = she is aft of the beam
            float theirAlong = Vector3.Dot(Flat(target.Velocity), bow);
            float want = theirAlong - Mathf.Clamp((rel - 90f) * 0.12f, -3f, 3f);
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float full = helm.PolarSpeed(wind.TrueWindAngle(bow), wind.Speed) * power;
            if (full < 0.5f) return 1f;
            // Never below his minimum (85% or 60%, his character): a ship barely moving barely turns
            float sail = Mathf.Clamp(Mathf.Round(want / full / 0.05f) * 0.05f, floor >= 0f ? floor : minFightSail, 1f);
            // 2026-12-10 (M7.5): the heel puts the ports of his fighting side under: a tier less sail to stand up
            var fs = BestSide();
            if (cannons != null && fs != Broadside.Other && cannons.DrownedCount(fs) > Cap.DrownedPortsLimit * Mathf.Max(cannons.GunCount(fs), 1))
                sail = Mathf.Max(sail - 0.33f, 0.3f);
            return sail;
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
            float bestT = 0f, bestFloor = 0f;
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
                // #133 (PlanClock, accepted 2026-12-14, #144): the side he is turning onto — its planned time of fire is the
                // least time of the plan
                float floor = committed && s == fireTurnSide && planFireAt > Time.time ? planFireAt - Time.time : 0f;
                t = Mathf.Max(t, floor);
                bool reach = true;
                for (int it = 0; it < 2; it++)
                {
                    // v41 (2026-12-12, M6.3): both ships carried on in a straight line for planLookAhead s at most. It was
                    // the whole turn — a slow ship's 60 s swing put them 895 m apart from 190 m ("out of reach then"), and
                    // he dropped the plan: run v41_check, 6181 plans dropped (15.5 a battle), 41% of the reasons "out of
                    // reach then" (28% with round shot in the guns)
                    // #152 (LeadShort, accepted 2026-12-14, v48): ...for where she will be when the side is loaded and the swing itself
                    // is done (the angle over his turn rate), not when the plan's whole time has run (the helm's lag, the
                    // easing tail, the guns' converging: 8-19 s even for a turn of 3°) — with the line to her turning
                    // 1.4°/s he swung 15-25° past her: in his turns with the side loaded she was 14° behind his beam (p50)
                    float tPos = Mathf.Min(Mathf.Max(ready, turn / rate), planLookAhead);
                    Vector3 me = transform.position + myVel * tPos + muzzleOff;
                    Vector3 her = target.transform.position + herVel * tPos;
                    d = Flat(her - me).magnitude;
                    reach = Lookup(k, d, out tof, out _, out _) && d <= range[k] * 0.95f;
                    Vector3 aim = her + herVel * (tof * difficulty.leadAccuracy);   // the mean lead; the mistake is drawn when it fires
                    // ...less what our own way carries the ball along our course (M6.12.1): the guns point that much aft of her
                    aim -= Dir(h) * (Mathf.Max(helm.Speed, 0f) * d / Mathf.Max(a.muzzleSpeed, 1f));
                    h = Heading(Flat(aim - me)) - offset;
                    turn = Mathf.Abs(Mathf.DeltaAngle(cur, h));
                    tTurn = readsWind ? TurnChoice(wind, h, out _) : TurnTime(turn);
                    // ...and then the guns, spread by the swing, must converge as far as he waits for (M5.6): he holds
                    // the firing heading for that long
                    float bAfter = turn > 1f ? cannons.BloomAfterTurn(side, turn, rate) : cannons.Bloom(side);
                    tTurn += cannons.SecondsToConverge(side, bAfter, Cap.ConvergeWant(false));
                    t = Mathf.Max(Mathf.Max(ready, tTurn), floor);
                }
                if (!reach) { planWhy[s] = $"out of reach then: {d:F0} m ({a.kind} reaches {range[k] * 0.95f:F0})"; continue; }
                // The longer a side waits loaded with her in reach, the further he will swing for it (M6.3, 2026-12-08)
                float waiting = Mathf.Max(0f, cannons.LoadedFor(side) - 5f) * Cap.FireTurnGrowth;
                // v41: the side he is already turning onto keeps the plan 40° past the limit (was 15): 20% of the dropped
                // plans' reasons were "turn too big" — she moved as he swung
                float limit = Mathf.Min(Mathf.Max(maxFireTurn * Cap.FireTurnScale + waiting, rate * ready), turnCap) + (s == fireTurnSide ? 40f : 0f);
                if (turn > limit) { planWhy[s] = $"turn {turn:F0}° too big (≤ {limit:F0}° now)"; continue; }
                Vector3 dir = Dir(h);
                float twa = wind.TrueWindAngle(dir);
                // v41: with way on (4 m/s+) she may luff to 0.75 of the no-go angle for the broadside (30° of 40) — her way
                // carries her that long; 18% of the reasons
                float noGo = helm.Speed >= 4f ? fireNoGo * 0.75f : fireNoGo;
                // M6.3 (VolleyLatch, accepted 2026-12-13): the side he is already turning onto keeps its plan 6° past the
                // no-go angle, and the luff allowance from 3 m/s (not 4) — ref1: 33% of the planned side's drops were "off the
                // wind", short by 1° (p50), 61% of them planned again within 5 s
                if (s == fireTurnSide)
                {
                    float kept = (helm.Speed >= 3f ? fireNoGo * 0.75f : fireNoGo) - latchNoGoSlack;
                    if (twa < noGo && twa >= kept && log && Time.time - latchNoGoLogAt > 5f)
                    {
                        latchNoGoLogAt = Time.time;
                        Debug.Log($"[AI] {name}: volley latch — keeps the {side} plan {twa:F0}° off the wind (≥ {kept:F0}, not {noGo:F0})");
                    }
                    noGo = kept;
                }
                if (twa < noGo) { planWhy[s] = $"firing heading {twa:F0}° off the wind (≥ {noGo:F0})"; continue; }
                float risk = CollisionRisk(dir, Mathf.Max(helm.Speed, 1f));
                // v41: 0.5 (was 0.3 — the least risk there is: any pass within the clearance at the very end of the look-ahead); 10%
                if (risk > 0.5f) { planWhy[s] = $"collision risk {risk:F2} on the firing heading"; continue; }
                Vector3 lineDir = Dir(Heading(Flat(target.transform.position + herVel * t - transform.position - myVel * t)));
                float chance = HitChance(k, a, d, Mathf.Abs(Vector3.Cross(tBow, lineDir).y));
                if (chance < PlanBar) { planWhy[s] = $"hit chance then only {chance * 100f:F0}% at {d:F0} m"; continue; }
                // Soonest volley first; a poor chance counts as a few seconds later, and so does a side with fewer guns left
                // than the other (2026-12-10: half the guns = 2 s); keep to the side already chosen
                int most = Mathf.Max(cannons.FirableCount(Broadside.Port), cannons.FirableCount(Broadside.Starboard), 1);
                float score = t + (1f - chance) * 6f + 4f * (1f - cannons.FirableCount(side) / (float)most) - (s == fireTurnSide ? 2f : 0f);
                if (score < bestScore)
                {
                    bestScore = score; bestSide = s; bestH = h; bestTurn = turn; bestReady = ready; bestTurnTime = tTurn;
                    bestChance = chance; bestDist = d; bestT = t; bestFloor = floor;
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
            bool mustTurn = MustTurn(slack, bestSide);
            if (bestSide != fireTurnSide || (mustTurn && !committed))
            {
                fireTurnSide = bestSide;
                // v41: × 2 + 6 s (was × 1.5 + 4): 793 turns given up with the heading still 36° off (p50), the helm at half
                // the hard-over rate (it eases as the firing heading moves)
                fireTurnUntil = Time.time + Mathf.Max(bestReady, bestTurnTime) * 2f + 6f;
                if (log && !mustTurn)
                    Debug.Log($"[AI] {name}: volley {(Broadside)bestSide} planned{(hadSide >= 0 && hadSide != bestSide ? $" (instead of {(Broadside)hadSide})" : "")}: " +
                              $"loaded in {bestReady:F1} s, turn {bestTurn:F0}° takes ~{bestTurnTime:F1} s, then {bestDist:F0} m, chance {bestChance * 100f:F0}%; " +
                              $"other side: {planWhy[1 - bestSide]}");
                if (!mustTurn)
                    Think($"планує залп з {Ua((Broadside)bestSide)}{(hadSide >= 0 && hadSide != bestSide ? $" (замість {Ua((Broadside)hadSide)})" : "")}: " +
                          $"заряджений через {bestReady:F0} с, поворот на {bestTurn:F0}° займе ~{bestTurnTime:F0} с, потім {bestDist:F0} м, шанс {bestChance * 100f:F0}%");
                if (log && mustTurn && bestTurn > cannons.TraverseLimit)
                    Debug.Log($"[AI] {name}: volley {(Broadside)bestSide} — turning {bestTurn:F0}° now: ~{bestTurnTime:F1} s at " +
                              $"{helm.TurnRateNow:F1}°/s, loaded in {bestReady:F1} s; then {bestDist:F0} m, chance {bestChance * 100f:F0}% " +
                              $"({cannons.LoadedAmmo((Broadside)bestSide).kind})");
                if (mustTurn && bestTurn > cannons.TraverseLimit)
                    Think($"залп з {Ua((Broadside)bestSide)} — повертає на {bestTurn:F0}° зараз: ~{bestTurnTime:F0} с, " +
                          $"заряджений через {bestReady:F0} с; потім {bestDist:F0} м, шанс {bestChance * 100f:F0}% ({Ua(cannons.LoadedAmmo((Broadside)bestSide).kind)})");
            }
            heading = bestH;
            {
                // #133 (PlanClock): the time of fire this plan reckons, for the next plan of the same turn (MustTurn decides
                // the turn after this: a plan not turned onto keeps no clock)
                bool wasRunning = planFireAt > Time.time && bestSide == planFireSide;
                planFireAt = Time.time + bestT; planFireSide = bestSide;
                if (log && bestFloor > 0f && bestT <= bestFloor + 0.01f && Time.time - planClockLogAt > 10f && wasRunning)
                {
                    planClockLogAt = Time.time;
                    Debug.Log($"[AI] {name}: plan clock — holds the {(Broadside)bestSide} firing heading ({bestTurn:F0}° to go): she comes " +
                              $"into the arc in {bestT:F1} s, as planned (not led afresh)");
                }
            }
            return true;
        }
        // #133 (PlanClock): the time of fire the last plan reckoned, and its side
        float planFireAt = -1f, planClockLogAt = -99f;
        int planFireSide = -1;

        /// <summary>
        /// Time to turn onto this side's firing heading now: the slack (reload left less the turn) has run out, less what the
        /// press holds it back (Press). M6.3 (VolleyLatch, accepted 2026-12-13): with a side loaded the slack is minus the
        /// turn, so the press made him commit only while the turn was long and let go as it got short — then the tactic swung
        /// him off and he committed again (ref1: 39% of the turns onto a firing heading that broke off and came back within
        /// 10 s). So a turn begun is kept (till it fires, is given up or dropped, or the mode changes), and the press delays
        /// the start by at most the time the side has waited loaded.
        /// </summary>
        bool MustTurn(float slack, int side)
        {
            if (slack <= volleyMargin - pressHoldNow) return true;
            if (side < 0 || cannons == null) return false;
            if (!committed) latchLogged = false;
            if (committed && side == fireTurnSide && mode == latchMode)
            {
                if (log && !latchLogged)
                {
                    latchLogged = true;
                    Debug.Log($"[AI] {name}: volley latch — keeps the turn onto the {(Broadside)side} firing heading (press x{pressHoldNow / PressHold:F2}, {slack:F1} s to spare)");
                }
                return true;
            }
            var b = (Broadside)side;
            if (cannons.ReloadRemaining(b) <= 0f && cannons.LoadedFor(b) >= pressHoldNow)
            {
                if (log && Time.time - latchLoadLogAt > 5f) Debug.Log($"[AI] {name}: volley latch — {b} loaded {cannons.LoadedFor(b):F0} s: the press waits no longer (x{pressHoldNow / PressHold:F2})");
                latchLoadLogAt = Time.time;
                return true;
            }
            return false;
        }
        Mode latchMode;
        bool latchLogged;
        float latchLoadLogAt = -99f;
        float latchNoGoLogAt = -99f;
        const float latchNoGoSlack = 6f;   // M6.3: degrees past the no-go angle the planned side keeps its plan

        [Tooltip("The volley plan carries both ships on in a straight line this long at most, s (v41, MECHANICS.md M6.3)")]
        [SerializeField] float planLookAhead = 12f;

        /// <summary>Lie with the side that will be loaded first toward her, closing or opening to the ideal range.</summary>
        void PreferBroadside(float bearing, float dist, float ideal)
        {
            var side = BestSide();
            float correction = Mathf.Clamp((dist - ideal) / 90f, -1f, 1f) * 50f;   // + = turn toward her (v32: was / 150 × 35°)
            // v41 (2026-12-12, M6.12.4): closing under her loaded side that bears on him — 25° toward her at most, his own
            // side still bears as he closes. Run v40_check: the close fighter (Range < 0.33) lost 10.3% of his hull a
            // minute at 175-250 m against her 7.0 (the far one 7.9 against 14.0), half his fighting time beyond 250 m
            if (correction > closeUnderFire && HerLoadedSideBears()) correction = closeUnderFire;
            preferred = side == Broadside.Starboard ? bearing - 90f + correction : bearing + 90f - correction;
            preferredWeight = 1.5f;
        }

        [Tooltip("Lying broadside, closing to his range under her loaded side: at most this many degrees toward her (v41; 50 otherwise)")]
        [SerializeField] float closeUnderFire = 25f;

        /// <summary>Her side toward us is loaded (as far as he sees), bears on us or will within 3 s, and we are in her reach.</summary>
        bool HerLoadedSideBears()
        {
            var theirs = target != null && target.Helm != null ? target.Helm.Cannons : null;
            return theirs != null && SeenWait(theirs, SideFacing(theirs, transform.position)) < 1.5f && HerSwingToBear(out _) < 3f && InHerReach();
        }

        /// <summary>The side loaded first (on a tie, the one facing the target now).</summary>
        Broadside BestSide()
        {
            if (cannons == null) return Broadside.Starboard;
            float p = Wait(Broadside.Port), s = Wait(Broadside.Starboard);
            if (target != null && !float.IsInfinity(p) && !float.IsInfinity(s))
            {
                // #152 (SideByTime, accepted 2026-12-14, v48): the side that can fire soonest — its reload or the turn onto
                // her beam, whichever is longer; the side facing her keeps 3 s. It was "the side loaded first": after a
                // broadside the tactic swung him ~140° (p50) to show the other side, the helm hard over 97% of that time
                float rel = Vector3.SignedAngle(helm.Bow, Flat(target.transform.position - transform.position), Vector3.up);   // + = she is to starboard
                float tp = Mathf.Max(p, TurnTime(Mathf.Abs(Mathf.DeltaAngle(rel, -90f)))), ts = Mathf.Max(s, TurnTime(Mathf.Abs(Mathf.DeltaAngle(rel, 90f))));
                if (rel >= 0f) ts -= 3f; else tp -= 3f;
                return tp < ts ? Broadside.Port : Broadside.Starboard;
            }
            if (Mathf.Abs(p - s) > 3f) return p < s ? Broadside.Port : Broadside.Starboard;
            // 2026-12-10 (damage model 2.0, M3.8): loaded at much the same time — show her the fresher side
            if (damage != null)
            {
                float dp = damage.SideDamage(true), ds = damage.SideDamage(false);
                if (Mathf.Abs(dp - ds) > Cap.NoticeWear) return dp < ds ? Broadside.Port : Broadside.Starboard;
            }
            if (Mathf.Abs(p - s) > 1f) return p < s ? Broadside.Port : Broadside.Starboard;
            return target != null ? SideFacing(cannons, target.transform.position) : Broadside.Starboard;
        }

        /// <summary>Tries every heading (5° steps) and keeps the best: progress to the goal, the wanted heading, the turn, collisions.</summary>
        float ChooseHeading(WindSystem wind)
        {
            using var perfHeading = SailingGame.Core.PerfTimer.Measure("AI.Heading");
            Vector3 pos = transform.position;
            Vector3 bow = helm.Bow;
            float cur = Heading(bow);
            float power = damage != null ? Mathf.Max(damage.SailPower, 0.05f) : 1f;
            float maxV = Mathf.Max(helm.PolarSpeed(130f, wind.Speed) * power, 0.1f);
            float vNow = Mathf.Max(helm.Speed, 0f);
            Vector3 gDir = hasGoal ? Flat(goal - pos) : Vector3.zero;
            if (gDir.sqrMagnitude > 1e-4f) gDir.Normalize();
            float signNow = wind.SignedTrueWindAngle(bow);

            // +1 = the holes are to starboard, -1 = to port, 0 = none or both alike
            int holedSide = 0;
            if (damage != null)
            {
                int hp = damage.WaterlineHoles(true), hs = damage.WaterlineHoles(false);
                if (Mathf.Abs(hp - hs) >= 2) holedSide = hs > hp ? 1 : -1;
            }
            float best = float.NegativeInfinity, bestH = cur, bestPos = 0f, bestN = 0f;
            float freeBest = float.NegativeInfinity, freeBestH = cur;   // #142, arena "steer": the pick with no turn cost
            int bestCell = -1;
            // Running from a big ship: headings over the shoal she can't follow into are better (M6.13)
            float refugePull = mode == Mode.Retreat && ShoalEscape ? refugeWeight * Cap.ShoalCunning : 0f;
            if (readsWind) BuildSweep(wind, cur);
            // #142 (HeadingCost, accepted 2026-12-14): the turn under way each side and the heading held (M6.7)
            float lagShareStbd = 1f, lagSharePort = 1f, goalRef = float.NaN, prefRef = float.NaN;
            {
                float yaw = rb != null ? rb.angularVelocity.y * Mathf.Rad2Deg : 0f;
                float rudder = helm.Rudder;
                if (yaw * rudder > 0f)
                {
                    // a turn under way: the rudder over that way and the swing going — its start-up lag is paid already
                    float under = Mathf.Clamp01(Mathf.Abs(rudder) / UnderWayHelm)
                                * Mathf.Clamp01(Mathf.Abs(yaw) / (UnderWayRate * Mathf.Max(helm.TurnRateNow, 0.3f)));
                    if (yaw > 0f) lagShareStbd = 1f - under; else lagSharePort = 1f - under;
                }
                if (hasGoal && gDir.sqrMagnitude > 1e-4f) goalRef = Heading(gDir);
                if (preferredWeight > 0f) prefRef = preferred;
                if (!float.IsNaN(choiceHeld))
                {
                    bool moved(float now, float then) => float.IsNaN(now) != float.IsNaN(then)
                                                         || (!float.IsNaN(now) && Mathf.Abs(Mathf.DeltaAngle(now, then)) > HeadingHoldRelease);
                    if (Time.time - choiceAt > 1.5f || mode != choiceMode || moved(goalRef, choiceGoalRef) || moved(prefRef, choicePrefRef)
                        || Mathf.Abs(Mathf.DeltaAngle(cur, choiceHeld)) < 5f)
                        choiceHeld = float.NaN;
                }
            }
            // #142 round 3: going for a point (the arena's "steer", Approach for her, Rake's points — not Ram,
            // Retreat or a preferred heading), with the bearing sailable (not in the no-go 50°): the straight heading is
            // tried exactly and any other pays DirectMargin × its VMG (ramped over DirectRamp°) — a detour must make good
            // over 10% more toward the point. Progress is VMG (speed × cos of the angle to the goal); a reach 10° off paid
            // only 1.5% in cos for its speed, so it won with no gain worth the name (sc142b_steer: freeLag 10°)
            float directVmg = 0f;
            if (hasGoal && !float.IsNaN(goalRef) && preferredWeight <= 0f
                && (ArenaGoalOn || mode == Mode.Approach || mode == Mode.Rake))
            {
                float twaD = wind.TrueWindAngle(gDir);
                if (twaD >= 50f) directVmg = helm.PolarSpeed(twaD, wind.Speed) * power / maxV;
            }
            int headings = directVmg > 0f ? 73 : 72;
            ScanOthers();
            HoldForHeadings(wind);
            for (int k = 0; k < headings; k++)
            {
                float h = k < 72 ? k * 5f : goalRef;
                Vector3 dir = Dir(h);
                float twa = wind.TrueWindAngle(dir);
                float v = helm.PolarSpeed(twa, wind.Speed) * power;
                float score = 0f;
                if (hasGoal)
                {
                    score += v / maxV * Vector3.Dot(dir, gDir);
                    if (directVmg > 0f) score -= DirectMargin * directVmg * Mathf.Min(1f, Mathf.Abs(Mathf.DeltaAngle(h, goalRef)) / DirectRamp);
                    // Stay on this tack unless the other is clearly better (no zig-zag head to wind)
                    float signH = wind.SignedTrueWindAngle(dir);
                    if (Mathf.Abs(signNow) < 100f && Mathf.Abs(signH) < 100f && Mathf.Sign(signNow) != Mathf.Sign(signH)) score -= 0.08f;
                }
                if (preferredWeight > 0f)
                    score += preferredWeight * Mathf.Cos(Mathf.DeltaAngle(h, preferred) * Mathf.Deg2Rad) * (0.5f + 0.5f * v / maxV);
                // Not close to the wind: there she loses her way and with it her helm (the other side of the wanted heading will do)
                if (twa < 50f) score -= 0.6f * Mathf.InverseLerp(50f, 30f, twa);
                // 2026-12-10 (M7.5): holes at the waterline on one side: keep that side to windward (the heel lifts it)
                if (holedSide != 0) score += Cap.WindwardHoles * Mathf.Clamp(holedSide * Mathf.Sin(wind.SignedTrueWindAngle(dir) * Mathf.Deg2Rad), -1f, 1f);
                float scoreFree0 = score;   // #142: the score with no turn cost and no hysteresis (read below)
                {
                    // #142: the turn's cost grows from zero (× (angle / 45°)²); the heading held has paid it
                    float dAbs = Mathf.Abs(Mathf.DeltaAngle(cur, h));
                    bool isHeld = !float.IsNaN(choiceHeld) && Mathf.Abs(Mathf.DeltaAngle(h, choiceHeld)) < 2.5f;
                    if (!isHeld)
                    {
                        float shape = Mathf.Min(1f, (dAbs / HeadingCostFullAt) * (dAbs / HeadingCostFullAt));
                        score -= 0.12f * dAbs / 180f * shape;
                        if (readsWind && dAbs >= 1f)
                        {
                            int sh = Mathf.DeltaAngle(cur, h) >= 0f ? 1 : -1;
                            float tt = Mathf.Min(SweepPath(wind, h, sh, out _, sh > 0 ? lagShareStbd : lagSharePort),
                                                 SweepPath(wind, h, -sh, out _, -sh > 0 ? lagShareStbd : lagSharePort));
                            score -= 0.3f * Mathf.Clamp(tt / 25f, 0f, 2f) * shape;
                        }
                    }
                }
                if (hasHeading) score += 0.03f * Mathf.Cos(Mathf.DeltaAngle(desiredHeading, h) * Mathf.Deg2Rad);
                float scoreFree1 = score;
                score -= 3f * RiskAhead(dir, Mathf.Max(vNow, 0.5f * (vNow + v)));
                if (!ShoreBlind) score -= shoreWeight * ShoreRisk(dir, Mathf.Max(vNow, 0.5f * (vNow + v)), out _);
                if (refugePull > 0f) score += refugePull * RefugeShare(dir, Mathf.Max(vNow, 0.5f * (vNow + v)));
                float pv = PositionWorth(dir, v, out int pc, out float pn);
                score += pv;
                if (score > best) { best = score; bestH = h; bestPos = pv; bestCell = pc; bestN = pn; }
                {
                    float free = scoreFree0 + (score - scoreFree1);
                    if (free > freeBest) { freeBest = free; freeBestH = h; }
                }
            }
            headingsHeld = false;
            if (ArenaGoalOn) ArenaFreeHeading = freeBestH;
            choiceNote = float.NaN;
            {
                // #142: the turn cost decides whether and which way to turn; how far — the heading the goal, the wind and
                // the dangers put it at with no turn cost, when that lies on further the same way (≤ 45° on, not through
                // the wind's eye): not "a part of the turn now, the rest later"
                float dB = Mathf.DeltaAngle(cur, bestH), dF = Mathf.DeltaAngle(cur, freeBestH);
                if (Mathf.Abs(dB) >= 10f && dB * dF > 0f && Mathf.Abs(dF) > Mathf.Abs(dB) + 2.5f && Mathf.Abs(dF) - Mathf.Abs(dB) <= HeadingExtendMax)
                {
                    bool eye = false;
                    if (readsWind) SweepPath(wind, freeBestH, dF > 0f ? 1 : -1, out eye);
                    if (!eye) bestH = freeBestH;
                }
                // a turn of 10°+ picked is held (free of its turn cost) until the goal moves, the bow is on it, or another
                // heading beats it with its own cost
                bool same = !float.IsNaN(choiceHeld) && Mathf.Abs(Mathf.DeltaAngle(bestH, choiceHeld)) < 2.5f;
                if (!same)
                {
                    choiceHeld = Mathf.Abs(Mathf.DeltaAngle(cur, bestH)) >= 10f ? bestH : float.NaN;
                    choiceGoalRef = goalRef; choicePrefRef = prefRef; choiceMode = mode;
                    if (!float.IsNaN(choiceHeld)) { choiceNote = bestH; choiceNoteBow = cur; choiceNoteGoal = goalRef; }   // logged if it steers (NoteHeldChoice)
                }
                choiceAt = Time.time;
            }
            LogPosition(wind, bestH, bestCell, bestPos, bestN);
            return bestH;
        }

        // #250: what every heading of one choice reads alike — her place, the ground watch's numbers, where the enemy will
        // be — is worked out once for the 72 (ChooseHeading) and read from here by ShoreRiskNow and PositionWorth; the
        // answers are the same to the bit. -arenaVerify checks the ground's against the one worked out afresh
        bool headingsHeld, heldShore, heldWorth;
        Vector3 heldPos, heldHer, heldHerBow, heldWindWay;
        float heldSight, heldNeed, heldGuardTime;

        void HoldForHeadings(WindSystem wind)
        {
            heldPos = transform.position;
            var col = ShipCollisions.Instance;
            heldShore = hull != null && col != null;
            if (heldShore)
            {
                heldSight = ShoreSightNow;
                heldNeed = col.SafeDepth(hull) + Cap.ShoreMargin + (col.DeepDraft(hull) ? 0f : smallShipShoreMargin);
                heldGuardTime = ShoreGuardTime;
            }
            heldWorth = target != null && wind != null;
            if (heldWorth)
            {
                heldHer = target.transform.position + Flat(target.Velocity) * positionLookAhead;
                heldHerBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
                heldWindWay = wind.DirectionVector;
            }
            headingsHeld = true;
        }

        /// <summary>#142: the pick is carried on to the no-turn-cost heading at most this much further the same way, °.</summary>
        const float HeadingExtendMax = 45f;
        /// <summary>#142 round 3: a heading off the sailable bearing to the goal must make good this share more (VMG)...</summary>
        const float DirectMargin = 0.10f;
        /// <summary>...the share growing from 0 on the bearing to full this many degrees off it, °.</summary>
        const float DirectRamp = 5f;

        // #142 (HeadingCost, accepted 2026-12-14, M6.7): the heading choice's turn cost and the heading held
        /// <summary>The turn cost is × (angle / this)², full from here, °.</summary>
        const float HeadingCostFullAt = 45f;
        /// <summary>A turn is under way when the rudder is this far over its way (share of hard over)...</summary>
        const float UnderWayHelm = 0.5f;
        /// <summary>...and she swings that way at this share of her hard-over rate; less — in proportion.</summary>
        const float UnderWayRate = 0.5f;
        /// <summary>The heading held is let go when the goal (or the preferred heading) has moved this far since, °.</summary>
        const float HeadingHoldRelease = 15f;
        float choiceHeld = float.NaN, choiceGoalRef = float.NaN, choicePrefRef = float.NaN, choiceAt = -99f, choiceLogAt = -99f;
        Mode choiceMode;
        /// <summary>A heading newly picked and held this Navigate (NaN: none), with the bow and the goal then, for the log.</summary>
        float choiceNote = float.NaN, choiceNoteBow, choiceNoteGoal;

        /// <summary>
        /// After every override of the heading (volley plan, turn hold, the arena, the ground watch): the "holds the heading"
        /// line only when the heading held is what goes to the helm — before, it was written also while the volley plan
        /// (or another override) steered.
        /// </summary>
        void NoteHeldChoice()
        {
            float h = choiceNote;
            choiceNote = float.NaN;
            if (float.IsNaN(h) || !log || Time.time - choiceLogAt <= 5f || Mathf.Abs(Mathf.DeltaAngle(desiredHeading, h)) >= 2.5f) return;
            choiceLogAt = Time.time;
            Debug.Log($"[AI] {name}: holds the heading {Mathf.Repeat(h, 360f):F0}° he picked ({Mathf.DeltaAngle(choiceNoteBow, h):+0;-0}° from the bow" +
                      $"{(float.IsNaN(choiceNoteGoal) ? "" : $", goal {Mathf.Repeat(choiceNoteGoal, 360f):F0}°")}): the turn is not paid for again till the goal moves");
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
            if (ArenaGoalOn) return 0f;   // the arena's "steer" (#140): no fight, no pull of past positions
            if (headingsHeld && heldWorth)
            {
                cell = BotKnowledge.PositionCell(heldPos + dir * speed * positionLookAhead, dir, heldHer, heldHerBow, heldWindWay);
                if (VerifySweep)
                    CheckPlan("position cell", cell, BotKnowledge.PositionCell(transform.position + dir * speed * positionLookAhead, dir,
                        target.transform.position + Flat(target.Velocity) * positionLookAhead,
                        target.Helm != null ? target.Helm.Bow : target.transform.forward, wind.DirectionVector));
            }
            else
            {
                Vector3 me = transform.position + dir * speed * positionLookAhead;
                Vector3 her = target.transform.position + Flat(target.Velocity) * positionLookAhead;
                Vector3 herBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
                cell = BotKnowledge.PositionCell(me, dir, her, herBow, wind.DirectionVector);
            }
            float mean = kd.Position(cell, out n);
            if (n < 5f) return 0f;
            return positionWeight * posPull * Mathf.Clamp(mean / 0.05f, -1f, 1f) * Mathf.Min(n / 30f, 1f);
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
            ScanOthers();
            return RiskAhead(dir, speed);
        }

        Vector3[] otherAt = new Vector3[8], otherWay = new Vector3[8];   // from us to them; their velocity
        float[] otherSafe = new float[8];                                // the clearance kept from them, m
        int others;

        /// <summary>#255: the other ships read once for all the headings weighed (with 20 ships: 1400 reads a choice).</summary>
        void ScanOthers()
        {
            float safe0 = clearance * (hull != null ? hull.Length : 40f);
            Vector3 pos = transform.position;
            others = 0;
            foreach (var other in ShipTeam.All)
            {
                if (other == null || other == team) continue;
                if (mode == Mode.Ram && other == target) continue;   // that one we mean to hit
                float safe = ramGuard && other == target ? safe0 * 1.8f : safe0;   // memory (M6.11): she rams — a wide berth
                if (others == otherAt.Length)
                {
                    System.Array.Resize(ref otherAt, others * 2);
                    System.Array.Resize(ref otherWay, others * 2);
                    System.Array.Resize(ref otherSafe, others * 2);
                }
                otherAt[others] = Flat(other.transform.position - pos);
                otherWay[others] = Flat(other.Velocity);
                otherSafe[others++] = safe;
            }
        }

        /// <summary><see cref="CollisionRisk"/> on the ships of the last <see cref="ScanOthers"/>.</summary>
        float RiskAhead(Vector3 dir, float speed)
        {
            float risk = 0f;
            for (int i = 0; i < others; i++)
            {
                Vector3 rp = otherAt[i];
                float safe = otherSafe[i], reach = safe + (speed + 8f) * lookAhead;
                if (rp.sqrMagnitude > reach * reach) continue;
                Vector3 rv = otherWay[i] - dir * speed;
                for (float t = 0.5f; t <= lookAhead; t += 0.75f)
                {
                    float m = (rp + rv * t).magnitude;
                    if (m >= safe) continue;
                    risk = Mathf.Max(risk, (1f - t / (lookAhead + 1f)) * (1f - m / safe) + 0.3f);
                    break;
                }
            }
            if (VerifySweep) CheckPlan("collision risk", risk, RiskAfresh(dir, speed));
            return risk;
        }

        /// <summary>-arenaVerify: the risk as it was reckoned before #255, every ship read for every heading.</summary>
        float RiskAfresh(Vector3 dir, float speed)
        {
            float safe0 = clearance * (hull != null ? hull.Length : 40f), risk = 0f;
            Vector3 pos = transform.position;
            foreach (var other in ShipTeam.All)
            {
                if (other == null || other == team) continue;
                if (mode == Mode.Ram && other == target) continue;
                float safe = ramGuard && other == target ? safe0 * 1.8f : safe0;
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

        // ------------------------------------------------------------------ islands and shoals (M6.13)

        float shoreLapseUntil = -99f, shoreRollAt = -99f, shoreNotedAt = -99f;
        bool shoreAhead;

        /// <summary>He has missed the ground ahead for a while (a lapse, Captain.ShoreLapse): steers as if it weren't there.</summary>
        bool ShoreBlind => Time.time < shoreLapseUntil;
        float shoreSlowNotedAt = -99f;
        readonly float[] guardRisk = new float[72];

        // 2026-12-11 (M6.13.1): the way round the ground, held until she is clear. It was chosen anew every 0.25 s from
        // the tactic's heading of the moment: in arena run "main" the helm went +1 / -1 between 255°, 135°, 190°, 55°...,
        // her heading hardly moved in 45 s, and the tactic set full sail again each time — 86% of groundings came after a
        // warning 15+ s ahead (median 52 s)
        bool escaping;
        float escapeH, escapeSince = -99f, escapeClearSince = -1f, escapeSail = 1f, escapeNotedAt = -99f;
        bool skirting;              // M6.13.1 (SkirtGround, accepted 2026-12-13): the bow clear, he follows the nearest clear heading to the tactic's (no held way round)
        int skirtSign;              // ...on this side of the bow
        float skirtNotedAt = -99f, skirtBowSince = -1f, offGroundNotedAt = -99f;
        float offGroundUntil = -99f;   // M6.13.1 (OffTheGround, 2026-12-13): "at the ground with no way" held till then (no flip at 2 m/s)
        float escapeTNow, escapeTWant, escapeGuardT;   // the watch's last look: s of way to the ground on the bow / on the tactic's heading, the room in s (log)
        int escapeSign;
        /// <summary>Sail no tactic may go above this turn (the ground watch, M6.13.1); 1 = no limit, 0 = sails in.</summary>
        float shoreSailCap = 1f;
        /// <summary>He is steering round the ground: the turn goes one way only (no flip-flop) until it is done.</summary>
        float approachCheckAt = -1f, approachCheckDist, approachStallUntil = -1f;   // M6.12.4
        bool approachAngled;                 // M6.12.4 (ApproachAngle): this Navigate he closes at a set angle off the line
        float approachAngleNoted = -1f;      // ...at this angle (logged on a change; -1 = not)
        /// <summary>M6.12.4 (ApproachAngle): the angle off the line to her when closing in and not holding his fire, °.</summary>
        const float ApproachFireAngle = 50f;
        /// <summary>M6.12.4 (ApproachAngle): the turn onto a firing heading allowed then (was 40), °.</summary>
        const float ApproachFireTurn = 50f;
        /// <summary>#133: the closing rate (m/s, + = closing) smoothed over ~5 s in Navigate, and when it was last taken.</summary>
        float closingSmooth, closingSmoothAt = -1f;
        int stalls;                                  // approaches that got nowhere in a row (M6.12.11)
        enum StallPlan { Press, Chain, Settle }
        StallPlan stallPlan;
        float stallPlanUntil = -1f, settleRange;

        /// <summary>
        /// The approach has got nowhere twice running (equal ships: she keeps the range as fast as he closes it). A roll,
        /// held RollHold(40 s) (CLAUDE.md: a chance, not a rule): chain her rig to slow her and catch her, 15…85% by
        /// 0.5 × Rig target + 0.5 × Mind (the user, 2026-12-11: "he could bring her masts down, and that would let him
        /// catch her"); failing that, fight from where he is, 15…85% by how little stubborn he is; else press on (M6.12.11).
        /// </summary>
        void StallPlanRoll(float dist)
        {
            if (stallPlanUntil > Time.time) return;
            var cap = Cap;
            float chain = Captain.LeanOfMix(0.5f * cap[Axis.RigTarget] + 0.5f * cap[Axis.Mind]);
            float settle = Captain.LeanOfMix(1f - cap[Axis.Stubbornness]);
            bool canChain = cannons != null && cannons.ammoTypes.Length > (int)AmmoKind.Chain && !cap.Has(Habit.HatesChain)
                            && target != null && target.Damage != null && target.Damage.SailPower > 0.6f;
            stallPlan = canChain && RollDecision(KStallChain) < chain ? StallPlan.Chain : RollDecision(KStallSettle) < settle ? StallPlan.Settle : StallPlan.Press;
            stallPlanUntil = Time.time + cap.RollHold(40f);
            settleRange = dist;
            string what = stallPlan == StallPlan.Chain ? "chains her rig to slow her" : stallPlan == StallPlan.Settle ? "fights from here" : "presses on";
            if (log) Debug.Log($"[AI] {name}: the approach gets nowhere ({stalls}x, {dist:F0} m) — {what} " +
                               $"(chain {(canChain ? chain : 0f) * 100f:F0}%, fight from here {settle * 100f:F0}%)");
            Think(stallPlan switch
            {
                StallPlan.Chain => $"не може наздогнати ({dist:F0} м) — книпелями по рангоуту, щоб сповільнити його",
                StallPlan.Settle => $"не може наздогнати ({dist:F0} м) — б'ється з цієї дистанції",
                _ => $"не може наздогнати ({dist:F0} м) — далі зближується",
            });
        }

        bool StallChain => stallPlan == StallPlan.Chain && stallPlanUntil > Time.time;
        bool StallSettle => stallPlan == StallPlan.Settle && stallPlanUntil > Time.time;
        public bool EscapingGround => escaping;

        // #133 (SettleOutgunned, accepted 2026-12-14, #144): the stall plan "fights from here" taken because she out-shoots
        // him from afar
        bool settleOut;
        float settleRollAt = -1f, settleSlowSince = -1f, settleWant, settleLogAt = -99f;
        /// <summary>The stall plan "fights from here" is on because of SettleOutgunned (not the two-stall roll).</summary>
        bool SettledOutgunned => settleOut && StallSettle;
        /// <summary>#133: the approach is "not working" after this long under SettleSlowClosing m/s (smoothed), s.
        /// 15 s: the stall rule looks every 20 s and wants 25 m (1.25 m/s); in the user's battle he closed −2.4…+4 m/s
        /// for 9 min, in "kite" 0.13 m/s on average — 15 s of under 1.5 m/s is already the same picture.</summary>
        const float SettleSlowFor = 15f, SettleSlowClosing = 1.5f;
        /// <summary>#133: his round shot's chance must be at least this here (or FireBar if lower) to settle; the settle
        /// range is pulled in (10 m steps) until it is — no point lying broadside where he will not fire.</summary>
        const float SettleMinChance = 0.30f;
        /// <summary>#133: her last hit (any range) older than this — she no longer out-shoots him: back to his own range, s.</summary>
        const float SettleHerSilence = 60f;

        // #152 (FightFromHere, accepted 2026-12-14, v48). The user's battles 2026-12-13/14: the bot 0.46 volleys a minute
        // against his 2.7 within 450 m (7-9 December: 2.55) — he held 250-410 m and the bot sat in Approach 65% of the silent
        // time: wanting 60-200 m, "holding his fire till he is in" 18-38 s a roll, a turn onto a firing heading capped at
        // 40-50° (he needed 110-130°), grape for his wanted range in the guns
        bool fightHere;
        /// <summary>#152: firing from where he is — on the way in (fightHere) or lying broadside there (the settle plan).</summary>
        bool FightingHere => fightHere || SettledOutgunned;
        float fightHereUntil = -1f, fightHereLogAt = -99f;
        /// <summary>#152: once on it stays this long after the reason has gone, s (his turn onto the firing heading itself
        /// closes or opens the range for a few seconds).</summary>
        const float FightHereHold = 20f;
        /// <summary>#152: her hit counts this long as "she is hitting him", s (about two of her reloads).</summary>
        const float FightHereHit = 30f;

        /// <summary>
        /// #152 (FightFromHere, v48), each Navigate: on while he is in an approach beyond his far edge, she is not running and is
        /// inside 0.9 of his round shot's reach, and the approach is not working — the smoothed closing under 1.5 m/s for
        /// 15 s (the SettleOutgunned clock), the stall rule fired, or her hit within 30 s. Not a roll: no captain holds his
        /// fire under hers when he cannot get in. Off: back within his own far edge, she runs, or the reasons gone for 20 s.
        /// </summary>
        void FightHereTick(float dist, float ideal)
        {
            bool was = fightHere;
            fightHere = false;
            if (target == null || !target.Fighting || mode != Mode.Approach) { fightHereUntil = -1f; return; }
            float now = Time.time;
            bool far = dist > ideal * 1.3f + 40f && !HerRunning(dist) && dist <= range[(int)AmmoKind.Round] * 0.9f;
            if (!far) { fightHereUntil = -1f; return; }
            bool slow = settleSlowSince >= 0f && now - settleSlowSince >= SettleSlowFor;
            bool hit = herHitAt >= 0f && now - herHitAt < FightHereHit;
            if (slow || stalls >= 1 || hit) fightHereUntil = now + FightHereHold;
            fightHere = fightHereUntil > now;
            if (fightHere && !was && log && now - fightHereLogAt > 20f)
            {
                fightHereLogAt = now;
                string why = hit ? $"she hits us ({now - herHitAt:F0} s ago)" : slow ? $"closing {closingSmooth:F1} m/s for {now - settleSlowSince:F0} s" : $"the approach got nowhere {stalls}x";
                Debug.Log($"[AI] {name}: fights from here — {dist:F0} m (wants {ideal:F0}), {why}: fires on the way in, no hold, any turn onto a firing heading");
                Think($"підійти не вдається ({dist:F0} м, хоче {ideal:F0}) — стріляє звідси");
            }
        }

        /// <summary>
        /// #133 (SettleOutgunned), each Navigate. The situation: she hit him within ReturnFireMemory s from beyond his far
        /// edge, he is still beyond it in an approach, and it is not working (smoothed closing &lt; 1.5 m/s for 15 s, or
        /// the stall rule fired once — StallPlanRoll waits for two), and his round shot has ≥ min(FireBar, 0.30) here.
        /// Then a roll (bot.md), 15…85% by 0.6 × Range + 0.4 × Mind (a far fighter takes a gunnery duel readily — it is his
        /// manner; a clever one sees the approach is lost; a close fighter mostly keeps closing), held RollHold(30 s),
        /// thrown at once when the situation appears and forgotten when it goes. "Yes" = StallPlan.Settle (M6.12.11) at the
        /// range now (pulled in to where the chance holds): his wanted range becomes that (IdealRange), so he lies broadside
        /// to her (Mode.Broadside, PreferBroadside) and fires at the ReturnFire bar. Over: she is within his own far edge
        /// again, no hit of hers for 60 s, or the hold ends and the re-roll (if the situation is still there) says no.
        /// </summary>
        void SettleOutgunnedTick(float dist, float ideal)
        {
            if (target == null) return;
            float now = Time.time;
            // #152 (FightFromHere, v48): an approach that is not working with her inside his round shot's reach — he lies
            // broadside here whether she has hit him or not, and without the roll (below)
            bool ffh = target.Fighting && dist <= range[(int)AmmoKind.Round] * 0.9f;
            if (settleOut)
            {
                string over = !StallSettle ? null
                            : dist <= settleWant * 1.3f + 40f ? $"she is within his own range again ({dist:F0} m, wants {settleWant:F0})"
                            : !ffh && (herHitAt < 0f || now - herHitAt > SettleHerSilence) ? $"she has not hit him for {SettleHerSilence:F0} s"
                            : HerRunning(dist) ? "she runs: the chase decides"
                            : mode == Mode.Retreat || mode == Mode.Struck ? "he breaks off"
                            : null;
                if (StallSettle && over == null) return;
                if (over != null) stallPlanUntil = now;   // ends the plan
                settleOut = false;
                settleRollAt = -1f;
                if (log && over != null) Debug.Log($"[AI] {name}: settle outgunned — over: {over}");
                if (over != null) Think("бій звідси скінчено — повертається до своєї дистанції");
                if (over != null) return;
                // the hold ran out: the roll again below, at once if the situation is still there
            }
            // Approach, or Broadside right after a settle ran out (he lay broadside out there): the re-roll comes at once
            bool far = (mode == Mode.Approach || mode == Mode.Broadside) && dist > ideal * 1.3f + 40f && !HerRunning(dist);
            bool outshot = (herFarHitAt >= 0f && now - herFarHitAt < ReturnFireMemory) || ffh;
            if (far && closingSmooth < SettleSlowClosing) { if (settleSlowSince < 0f) settleSlowSince = now; }
            else settleSlowSince = -1f;
            bool stuck = (settleSlowSince >= 0f && now - settleSlowSince >= SettleSlowFor) || stalls >= 1;
            var shot = cannons != null ? cannons.Ammo((int)AmmoKind.Round) : null;
            float bar = Mathf.Min(FireBar, SettleMinChance);
            bool chance = shot != null && HitChance((int)AmmoKind.Round, shot, dist, 1f) >= bar;
            if (!(far && outshot && stuck && chance) || stallPlanUntil > now) { if (!(far && outshot)) settleRollAt = -1f; return; }
            if (now < settleRollAt) return;
            var cap = Cap;
            settleRollAt = now + cap.RollHold(30f);
            float lean = Captain.LeanOfMix(0.6f * cap[Axis.Range] + 0.4f * cap[Axis.Mind]);
            bool yes = ffh || RollDecision(KSettleOut) < lean;
            if (log && now - settleLogAt > 10f)
            {
                settleLogAt = now;
                Debug.Log($"[AI] {name}: settle outgunned — she out-shoots us from {herFarHitDist:F0} m, the approach gets nowhere (closing {closingSmooth:F1} m/s, {dist:F0} m, wants {ideal:F0}): " +
                          $"{(yes ? "fights from here" : "presses on")} (leaning {lean * 100f:F0}%)");
            }
            if (!yes) { Think($"він б'є здалеку, а зближення не вдається ({dist:F0} м) — усе одно зближується (кидок {lean * 100f:F0}%)"); return; }
            // the range: here, pulled in (10 m steps, not under his own wanted range) to where the chance holds
            float r = dist;
            while (r > ideal + 10f && HitChance((int)AmmoKind.Round, shot, r, 1f) < bar) r -= 10f;
            settleWant = ideal;
            settleOut = true;
            stallPlan = StallPlan.Settle;
            stallPlanUntil = settleRollAt;
            settleRange = r;
            if (log) Debug.Log($"[AI] {name}: settle outgunned — fights from here: broadside on at {r:F0} m (was wanting {ideal:F0}) for {settleRollAt - now:F0} s");
            Think($"він б'є здалеку, а зближення не вдається — б'ється звідси, бортом на {r:F0} м (кидок {lean * 100f:F0}%)");
        }

        /// <summary>
        /// How far ahead he watches for ground now, s of way (2026-12-11, M6.13): his own sight (Captain.ShoreSight,
        /// 12..35 s), but no less than the time she needs to swing 45° clear as she turns now — in full for a seaman,
        /// half of it for a landsman; 90 s at most. It was his sight alone: a ship of the line swings ~1°/s, and the first
        /// warning came a median of 4 s before the ground (of 142 groundings in 540 arena battles, 128 were seen).
        /// </summary>
        // 2026-12-11 (v32): running, ×1.25 — 17% of the groundings came in Retreat, 8% of the time (run "arena_121126_balance")
        float ShoreSightNow => Mathf.Max(Cap.ShoreSight, Mathf.Min(TurnTime(45f) * Mathf.Lerp(0.5f, 1f, Cap[Axis.Seamanship]), 90f)) * (mode == Mode.Retreat || mode == Mode.Approach ? 1.25f : 1f);   // v33: closing in too (M6.13.4)

        /// <summary>
        /// v40 (2026-12-12, M6.13.4): the room he needs to bear away from the ground, m — one and a half turning circles at
        /// this speed and sail (ShipHelmControl.TurnRadiusAt), the way she makes while the rudder goes over and he makes up
        /// his mind (rudderTime + 2 s), half her length; × 0.7 (a landsman sees it late) … 1.3 (a seaman early) by his
        /// Seamanship. The watch (ShoreGuard) and the sail it takes in work by it. It was seconds of way × his sight (up to
        /// ~770 m at 12 m/s, 60-140 m at 3 m/s) while the circle she turns was ~125 m at any speed: run v39b_check — round
        /// the ground 18% of the fighting time in battles without a winner, 8% in the won ones.
        /// </summary>
        float ShoreRoom()
        {
            float v = Mathf.Abs(helm.Speed);
            // v41 (2026-12-12): one turning radius (was 1.5) — run v40_check: the way round began 25 s (p50) and 136-185 m
            // off at 3-9 m/s (v39c: 19 s, 87-147 m), the blows did not change (8 ships of 800), the watch took 14% of the
            // silent time in reach
            // M8.9: the way made while its slow rudder and swing get going too
            float react = helm.rudderTime + 2f + helm.YawLagExtra(helm.TurnRateNow);
            float room = helm.TurnRadiusAt(v, helm.SailSet) * shoreRoomCircles + v * react + (hull != null ? hull.Length * 0.5f : 20f);
            return room * Mathf.Lerp(0.7f, 1.3f, Cap[Axis.Seamanship]);
        }

        [Tooltip("The room to bear away from the ground, in turning radii at this speed and sail (v41: 1; v40: 1.5; MECHANICS.md M6.13.4)")]
        [SerializeField] float shoreRoomCircles = 1f;

        /// <summary>The same room in seconds of way at this speed (2.5 m/s at least), what the watch compares the time to the ground with.</summary>
        float ShoreGuardTime => ShoreRoom() / Mathf.Max(helm.Speed, 2.5f);

        /// <summary>
        /// 0..1.3: how much of this heading, within his sight (Captain.ShoreSight, seconds of way), runs over water he
        /// mustn't take her into: a big ship — a shoal (ShipCollisions.SafeDepth: shoalDepth), a small one — only the land's
        /// edge (landDepth); + his margin (Captain.ShoreMargin). The island map's ground along three lines (the keel's and
        /// either side, a little wider than the hull), from where the bow would be: the nearer, the more it counts (an
        /// average, so on a shoal already the heading out of it soonest is the best). firstT: the time to the first such
        /// water, -1 if none.
        /// </summary>
        /// <summary>-arenaSlowShore: ShoreRisk reads the chart cell by cell everywhere, as before 2026-12-11 (an A/B of speed).</summary>
        public static bool SlowShore;
        /// <summary>-arenaVerify: every quick answer of ShoreRisk is checked against the cell-by-cell one.</summary>
        static bool shoreChecking;

        float ShoreRisk(Vector3 dir, float speed, out float firstT)
        {
            if (VerifySweep && !shoreChecking && !SlowShore)
            {
                float quick = ShoreRiskNow(dir, speed, out firstT);
                bool held = headingsHeld;
                headingsHeld = false;   // and with her place and the watch's numbers read afresh (#250)
                shoreChecking = SlowShore = true;
                float slow = ShoreRiskNow(dir, speed, out float slowT);
                shoreChecking = SlowShore = false;
                headingsHeld = held;
                ShoreChecks++;
                if (quick != slow || firstT != slowT)
                {
                    ShoreMismatches++;
                    Debug.LogError($"[AI] {name}: ShoreRisk by blocks {quick} / {firstT} s, cell by cell {slow} / {slowT} s");
                }
                return quick;
            }
            return ShoreRiskNow(dir, speed, out firstT);
        }
        public static int ShoreChecks, ShoreMismatches;

        float ShoreRiskNow(Vector3 dir, float speed, out float firstT)
        {
            firstT = -1f;
            var map = SailingGame.World.IslandMap.Instance;
            var col = ShipCollisions.Instance;
            if (map == null || map.Map == null || hull == null || col == null) return 0f;
            bool held = headingsHeld && heldShore;
            float sight = held ? heldSight : ShoreSightNow;
            float need = held ? heldNeed : col.SafeDepth(hull) + Cap.ShoreMargin + (col.DeepDraft(hull) ? 0f : smallShipShoreMargin);
            float half = hull.Length * 0.5f, beam = 0.12f * hull.Length + 4f;
            float v = Mathf.Max(speed, 2.5f);
            // v39 (2026-12-11, the user: look further the faster she goes): × 1 at 6 m/s … × 1.35 at 12 m/s. Run
            // arena_121126_2: the frigate (avg 9.8 m/s) struck 0.26 times a ship, the ships of the line (7 m/s) 0.02-0.03;
            // the warning came a median of 8 s before the ground
            sight *= Mathf.Lerp(1f, 1.35f, Mathf.InverseLerp(6f, 12f, v));
            // v40: never shorter than the room the watch needs at her speed (slow, a wide circle is many seconds of way)
            sight = Mathf.Max(sight, (held ? heldGuardTime : ShoreGuardTime) * 1.15f);
            float reach = v * sight;
            // Along the line no further apart than the sea chart's cells (≈ 10 m, each its shallowest ground): a narrow strip of
            // shoal is not stepped over (2026-12-10: was 11 points on the 16 m map — 25+ m apart at speed)
            float cell = map.NavCell;
            // v39: up to 140 points (was 80: at 10 m/s and 90 s of sight the points stood 14 m apart, over a 10 m cell — a
            // sea stack of a mountain map could fall between them)
            int count = Mathf.Clamp(Mathf.CeilToInt(reach / Mathf.Max(cell > 0f ? 0.8f * cell : reach / 10f, 1f)), 10, 140);
            Vector3 pos = held ? heldPos : transform.position;
            Vector3 side = Vector3.Cross(Vector3.up, dir) * beam;
            // 2026-12-11 (M6.13.2, the arena's speed): the same answer with far fewer looks at the chart. Most headings
            // run over deep open water: the chart in blocks (IslandMap.NavDeepFar / NavDeepNear) says so in one read, and
            // only where there may be ground is it read cell by cell, as before
            using var perf = SailingGame.Core.PerfTimer.Measure("AI.Shore");
            bool blocks = cell > 0f && beam <= 2f * cell && !SlowShore;
            if (blocks)
            {
                bool deep = true;
                float end = half + v * sight, stride = 16f * cell;
                for (float d = half; deep; d += stride)
                {
                    deep = map.NavDeepFar(pos + dir * Mathf.Min(d, end), need);
                    if (d >= end) break;
                }
                if (deep) return 0f;   // no point of the line finds ground: firstT stays -1
            }
            float sum = 0f, weights = 0f;
            for (int i = 0; i <= count; i++)
            {
                float t = sight * i / count;
                Vector3 c = pos + dir * (half + v * t);
                if (blocks && map.NavDeepNear(c, need)) { weights += 1f - t / (sight + 1f); continue; }   // all three points over deep water
                float worst = float.NegativeInfinity;
                for (int k = -1; k <= 1; k++)
                    if (map.NavGroundAt(c + side * k, out float g)) worst = Mathf.Max(worst, need + g);   // g < 0 under water
                float w = 1f - t / (sight + 1f);
                weights += w;
                if (worst <= 0f) continue;
                if (firstT < 0f) firstT = t;
                // 2026-12-11: the shallower, the worse (was the same from 2 m short of water on: for a ship of the line
                // already on a shoal a reef and the shoal's edge looked alike, and she drove on onto the reef)
                sum += w * (Mathf.Clamp01(worst / 2f) + Mathf.Clamp01((worst - 2f) / 6f));
            }
            return firstT < 0f ? 0f : sum / Mathf.Max(weights, 1e-3f) + 0.3f;
        }

        /// <summary>
        /// M6.13.1 (OffTheGround): ShoreRisk's measure over the first two hull lengths past the bow only — the way off the
        /// ground he is on or at (on a shoal the whole line of his sight runs over it whichever way he heads). 0 = clear water
        /// there; the same scale as ShoreRisk (+0.3 once any ground).
        /// </summary>
        float NearGroundRisk(Vector3 dir)
        {
            var map = SailingGame.World.IslandMap.Instance;
            var col = ShipCollisions.Instance;
            if (map == null || map.Map == null || hull == null || col == null) return 0f;
            float need = col.SafeDepth(hull) + Cap.ShoreMargin + (col.DeepDraft(hull) ? 0f : smallShipShoreMargin);
            float half = hull.Length * 0.5f, beam = 0.12f * hull.Length + 4f, len = 2f * hull.Length;
            float step = Mathf.Max(map.NavCell > 0f ? 0.8f * map.NavCell : 10f, 4f);
            Vector3 pos = transform.position, side = Vector3.Cross(Vector3.up, dir) * beam;
            float sum = 0f, weights = 0f;
            bool any = false;
            for (float d = 0f; d <= len; d += step)
            {
                Vector3 c = pos + dir * (half + d);
                float worst = float.NegativeInfinity;
                for (int k = -1; k <= 1; k++)
                    if (map.NavGroundAt(c + side * k, out float g)) worst = Mathf.Max(worst, need + g);
                float w = 1f - d / (len + 1f);
                weights += w;
                if (worst <= 0f) continue;
                any = true;
                sum += w * (Mathf.Clamp01(worst / 2f) + Mathf.Clamp01((worst - 2f) / 6f));
            }
            return any ? sum / Mathf.Max(weights, 1e-3f) + 0.3f : 0f;
        }

        /// <summary>We draw little and she much (a frigate and a ship of the line): there is water we can go and she can't (M6.13).</summary>
        bool ShoalEscape
        {
            get
            {
                var col = ShipCollisions.Instance;
                return col != null && target != null && hull != null && target.Hull != null && col.DeepDraft(target.Hull) && !col.DeepDraft(hull)
                       && SailingGame.World.IslandMap.Instance != null && SailingGame.World.IslandMap.Instance.Map != null;
            }
        }

        /// <summary>Water safe for us (our SafeDepth + his margin) and a shoal for a big ship: she can't follow us there.</summary>
        bool RefugeWater(Vector3 p)
        {
            var map = SailingGame.World.IslandMap.Instance;
            var col = ShipCollisions.Instance;
            if (map == null || col == null || hull == null || !map.NavGroundAt(p, out float g)) return false;
            return -g >= col.SafeDepth(hull) + Cap.ShoreMargin + smallShipShoreMargin && -g < col.shoalDepth - 0.5f;
        }

        /// <summary>0..1: how much of this heading, within his sight, runs over such water (the nearer, the more it counts).</summary>
        float RefugeShare(Vector3 dir, float speed)
        {
            if (hull == null) return 0f;
            float sight = Cap.ShoreSight, v = Mathf.Max(speed, 2.5f), half = hull.Length * 0.5f;
            const int count = 16;
            float sum = 0f, weights = 0f;
            Vector3 pos = transform.position;
            for (int i = 0; i <= count; i++)
            {
                float t = sight * i / count, w = 1f - t / (sight + 1f);
                weights += w;
                if (RefugeWater(pos + dir * (half + v * t))) sum += w;
            }
            return sum / weights;
        }

        Vector3 refugeAt;
        bool refugeFound;
        float refugeSearchedAt = -99f, refugeLoggedAt = -99f;

        /// <summary>
        /// The nearest shoal she can't follow us into (M6.13): rings of 60 m out to refugeSearch × Captain.ShoalCunning, 32
        /// bearings; such water there and 25 m round it (not a speck she reaches over), nearer to us than to her (0.7×), and
        /// no land or our own shoal on the way. Looked for every 3 s.
        /// </summary>
        bool FindRefuge(out Vector3 refuge)
        {
            refuge = refugeAt;
            if (Time.time - refugeSearchedAt < 3f) return refugeFound;
            refugeSearchedAt = Time.time;
            refugeFound = false;
            var map = SailingGame.World.IslandMap.Instance;
            var col = ShipCollisions.Instance;
            Vector3 pos = transform.position, her = target.transform.position;
            float reach = refugeSearch * Cap.ShoalCunning, bestCost = float.PositiveInfinity;
            for (float r = 120f; r <= reach; r += 60f)
            {
                if (r - 0.5f * (r + Flat(her - pos).magnitude) > bestCost) break;   // no further ring can be better
                for (int b = 0; b < 32; b++)
                {
                    Vector3 c = pos + Dir(b * 360f / 32f) * r;
                    float fromHer = Flat(c - her).magnitude;
                    if (fromHer < 0.7f * r) continue;
                    float cost = r - 0.5f * fromHer;
                    if (cost >= bestCost || !RefugeWater(c)) continue;
                    bool wide = true;
                    for (int q = 0; q < 4 && wide; q++)
                        wide = map.NavGroundAt(c + Dir(q * 90f) * 25f, out float g) && -g < col.shoalDepth;
                    if (!wide || !ClearWay(pos, c)) continue;
                    bestCost = cost; refugeAt = c; refugeFound = true;
                }
            }
            refuge = refugeAt;
            if (refugeFound && log && Time.time - refugeLoggedAt > 15f)
            {
                refugeLoggedAt = Time.time;
                float d = Flat(refugeAt - pos).magnitude;
                Debug.Log($"[AI] {name}: runs for the shoal {d:F0} m off — {target.name} draws {target.Hull.Draft:F1} m and can't follow " +
                          $"(we draw {hull.Draft:F1} m; shoal cunning {Cap.ShoalCunning * 100f:F0}%)");
                Think($"тікає на мілину за {d:F0} м — {target.name} з осадкою {target.Hull.Draft:F1} м туди не пройде (у нас {hull.Draft:F1} м)");
            }
            return refugeFound;
        }

        /// <summary>No water too shallow for us (SafeDepth + margin) on the straight way, every sea-chart cell.</summary>
        bool ClearWay(Vector3 from, Vector3 to)
        {
            var map = SailingGame.World.IslandMap.Instance;
            var col = ShipCollisions.Instance;
            float need = col.SafeDepth(hull) + Cap.ShoreMargin, len = Flat(to - from).magnitude;
            float step = Mathf.Max(map.NavCell > 0f ? 0.8f * map.NavCell : 10f, 4f);
            for (float d = 0f; d <= len; d += step)
                if (map.NavGroundAt(Vector3.Lerp(from, to, d / Mathf.Max(len, 1f)), out float g) && -g < need) return false;
            return true;
        }

        /// <summary>
        /// The watch for the ground (M6.13), after the tactic and the volley have chosen the heading. Ground coming in sight
        /// (on the course or the wanted heading; at most once in 20 s): a captain poor at seamanship may miss it for a few
        /// seconds (Captain.ShoreLapse × his level) — then he goes on as if it weren't there and may run onto it. Otherwise,
        /// when the wanted heading meets the ground within the room he needs to bear away (ShoreRoom, v40): the nearest heading clear of it (not
        /// into the wind); none clear and the ground close ahead: sails in, to strike it as softly as he can.
        /// </summary>
        void ShoreGuard(WindSystem wind)
        {
            using var perfGuard = SailingGame.Core.PerfTimer.Measure("AI.ShoreGuard");
            var map = SailingGame.World.IslandMap.Instance;
            if (map == null || map.Map == null || hull == null || !hasHeading) { shoreAhead = false; return; }
            float v = Mathf.Max(helm.Speed, 0f);
            float riskNow = ShoreRisk(helm.Bow, v, out float tNow);
            float riskWant = ShoreRisk(Dir(desiredHeading), v, out float tWant);
            bool ahead = riskNow > 0f || riskWant > 0f;
            if (ahead && !shoreAhead && Time.time - shoreRollAt > 20f)
            {
                shoreRollAt = Time.time;
                float level = shoreLapseLevel * Mathf.Clamp(0.4f + 5f * (difficulty != null ? difficulty.judgeError : 0.12f), 0.5f, 1.7f);
                float p = Mathf.Clamp01(Cap.ShoreLapse * level);
                if (Roll(BattleRng.Src.Shore, KShoreLapse) < p)
                {
                    shoreLapseUntil = Time.time + Cap.ShoreLapseTime * RollRange(BattleRng.Src.Shore, 0.7f, 1.3f, KShoreLapseTime);
                    if (log) Debug.Log($"[AI] {name}: misses the ground ahead ({tNow:F0} s on this course) for {shoreLapseUntil - Time.time:F0} s " +
                                       $"(seamanship {Cap[Axis.Seamanship] * 100f:F0}%, chance {p * 100f:F0}%)");
                    Think($"не помітив мілину / берег попереду (за {Mathf.Max(tNow, tWant):F0} с ходу) — {shoreLapseUntil - Time.time:F0} с іде, як ішов " +
                          $"(морська вправність {Cap[Axis.Seamanship] * 100f:F0}%, шанс {p * 100f:F0}%)");
                }
            }
            shoreAhead = ahead;
            if (ShoreBlind) { EndEscape(null); return; }
            // v40 (M6.13.4): the room to bear away in metres (ShoreRoom), as seconds of way — was 0.7 of his sight in
            // seconds, × 1.25 closing in or running, × up to 1.35 by speed
            float guardT = ShoreGuardTime;
            bool wantClear = tWant < 0f || tWant > guardT;
            // The bow itself runs onto it soon too, not only the tactic's heading (arena run "shore1": the tactic's heading
            // was clear, she ran on at 18 m/s while the tactic swung between two clear headings she never reached)
            bool bowClear = tNow < 0f || tNow > guardT;
            // v41 (2026-12-12, M6.13.1): swinging onto a firing heading that is itself clear — the bow only sweeps past
            // the ground: no way round while it is still half the room off. Run v40_check: the watch cut into 2 of 10
            // turns onto a firing heading ("volley Port: onto the firing heading; ground ahead in 38 s: bears away"),
            // a broadside came of 16% of those
            if (!escaping && committed && wantClear && !bowClear && tNow > 0.5f * guardT
                && Mathf.Abs(Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading)) > 15f) bowClear = true;

            // The way round the ground he is on (M6.13.1): over once the bow and the tactic's heading are both clear for
            // 2 s (or after 60 s — then he looks anew)
            escapeTNow = tNow; escapeTWant = tWant; escapeGuardT = guardT;   // for the log lines (#104)
            if (escaping)
            {
                // v41: the bow clear for 1.3 × the room (was: no ground on the bow within his whole sight, 12-60 s of way)
                bool bowFar = tNow < 0f || tNow > guardT * 1.3f;
                if (bowFar && wantClear) { if (escapeClearSince < 0f) escapeClearSince = Time.time; }
                else escapeClearSince = -1f;
                // M6.13.1 (SkirtGround, accepted 2026-12-13, #104): the bow clear for 2 s and only the tactic's heading meets
                // the ground — the held way round ends, he skirts the ground below
                if (bowFar && !wantClear) { if (skirtBowSince < 0f) skirtBowSince = Time.time; }
                else skirtBowSince = -1f;
                if (escapeClearSince >= 0f && Time.time - escapeClearSince > 2f) EndEscape("clear of the ground");
                else if (skirtBowSince >= 0f && Time.time - skirtBowSince > 2f) { EndEscape("skirts: the bow clear, only the heading to her meets the ground — skirts it"); skirtBowSince = -1f; }
                else if (Time.time - escapeSince > 60f) EndEscape("60 s round the ground — looks anew");
            }
            // M6.13.1 (SkirtGround): not on a held way round, the bow clear, only the tactic's heading meets the ground
            bool skirtNow = !escaping && (tNow < 0f || tNow > guardT) && !wantClear;
            if (!skirtNow) skirting = false;
            // M6.13.1 (OffTheGround): at the ground (on the bow within a second) with no way — the way out by the first two
            // hull lengths, not the whole line of his sight (on a shoal every line of it runs over ground)
            bool stuckNow = helm.Speed < 2f && tNow >= 0f && tNow <= 1f;
            // M6.13.1 (OffTheGround), 2026-12-13: held 5 s past the moment (and while under 3.5 m/s) — it flipped at 2 m/s between
            // the near look and the whole line, and the whole line then held a heading with near ground on it
            if (stuckNow) offGroundUntil = Time.time + 5f;
            bool stuck = stuckNow || (Time.time < offGroundUntil && helm.Speed < 3.5f);

            if (escaping || !wantClear || !bowClear)
            {
                for (int k = 0; k < 72; k++) guardRisk[k] = stuck ? NearGroundRisk(Dir(k * 5f)) : ShoreRisk(Dir(k * 5f), v, out _);
                float bowNow = Heading(helm.Bow), tactic = desiredHeading;
                // M6.13.1 (BothBroadsides, accepted 2026-12-13, #104): a broadside tactic's heading is either firing heading —
                // the way round goes by the nearer one (it flipped 0° → 175° → 0° as the tactic's side flipped)
                bool both = (headingWhy.StartsWith("volley") || headingWhy.Contains("broadside"));
                // 2026-12-11 (M6.13): the swing itself — the worst ground her bow passes over on the way round to this
                // heading (the shorter way) counts too, and so does how far round it is from where she heads NOW. It was
                // only the heading's own line and its distance from the wanted one: he "bore away" 110° across the shoal
                float Cost(float h)
                {
                    int kh = Mathf.RoundToInt(Mathf.Repeat(h, 360f) / 5f) % 72;
                    // v41: a heading right beside the ground (the next 5° either way runs onto it) is not a clear one —
                    // he bore away 5° at a time (295°, 290°, 285°) with the ground 9 → 1 s ahead, and struck at 14 m/s
                    float r = Mathf.Max(guardRisk[kh], 0.6f * Mathf.Max(guardRisk[(kh + 1) % 72], guardRisk[(kh + 71) % 72]));
                    float swing = Mathf.DeltaAngle(bowNow, h), sweep = 0f;
                    for (float a = 15f; a < Mathf.Abs(swing); a += 15f)
                        sweep = Mathf.Max(sweep, guardRisk[Mathf.RoundToInt(Mathf.Repeat(bowNow + Mathf.Sign(swing) * a, 360f) / 5f) % 72]);
                    // 2026-12-11 (mirror2): the bow sweeping past far ground (risk under 0.4) is no danger — only near ground
                    // on the way round counts; and the tactic's heading weighs more than the size of the turn (0.6 / 0.3,
                    // was 0.3 / 0.5): wanting her 180° astern with far ground somewhere on the way round, he "bore away"
                    // straight on, away from her, again and again — 480 → 1050 m in a minute, the battle lost as an escape
                    sweep = Mathf.Max(0f, sweep - 0.4f) / 0.6f;
                    // M6.13.1 (OffTheGround), 2026-12-13: at the ground with no way she pivots — the sweep past near ground does not
                    // count (it outweighed a clear way out, and the bow into the land won or tied)
                    if (stuck) sweep = 0f;
                    float off = Mathf.Abs(Mathf.DeltaAngle(tactic, h));
                    if (both) off = Mathf.Min(off, Mathf.Abs(Mathf.DeltaAngle(tactic + 180f, h)));
                    float c = shoreWeight * (r + 0.7f * sweep) + 0.6f * off / 180f
                              + 0.3f * Mathf.Abs(swing) / 180f + (wind.TrueWindAngle(Dir(h)) < 45f ? 0.8f : 0f);
                    // M6.13.1 (SkirtGround): he keeps passing the ground on the side he chose (of the tactic's heading)
                    if (skirtNow && skirting && skirtSign != 0) { float d = Mathf.DeltaAngle(tactic, h); if (Mathf.Abs(d) > 10f && Mathf.Sign(d) != skirtSign) c += 1f; }
                    return c;
                }
                float bestCost = float.PositiveInfinity, bestH = tactic;
                for (int k = 0; k < 72; k++)
                {
                    float c = Cost(k * 5f);
                    if (c < bestCost) { bestCost = c; bestH = k * 5f; }
                }
                string why = null;
                int kBest = Mathf.RoundToInt(Mathf.Repeat(bestH, 360f) / 5f) % 72;
                if (skirtNow && guardRisk[kBest] <= 0f)
                {
                    // M6.13.1 (SkirtGround): the cheapest clear heading each tick — no hold, the volley turn kept, no sail cap (the bow is clear)
                    if (!skirting) { float d = Mathf.DeltaAngle(tactic, bestH); skirtSign = Mathf.Abs(d) < 3f ? 0 : (d > 0f ? 1 : -1); }
                    bool newSkirt = !skirting;
                    skirting = true;
                    desiredHeading = bestH;
                    headingWhy += $"; ground on her heading in {tWant:F0} s: skirts it at {bestH:F0}°";
                    if (log && (newSkirt || Time.time - skirtNotedAt > 10f))
                    {
                        skirtNotedAt = Time.time;
                        Debug.Log($"[AI] {name}: skirts the ground — the bow clear (ground {tNow:F0} s), the heading to her meets the ground in {tWant:F0} s " +
                                  $"(room {guardT:F0} s): skirts it at {bestH:F0}° on its {(skirtSign > 0 ? "starboard" : skirtSign < 0 ? "port" : "near")} side");
                    }
                }
                else
                {
                if (skirtNow) skirting = false;
                if (!escaping)
                {
                    escaping = true;
                    escapeSince = Time.time;
                    escapeClearSince = -1f;
                    escapeSail = 1f;
                    why = "starts";
                }
                else if (bestCost < Cost(escapeH) - escapeReplan   // only a clearly better way, not every flicker
                         || (stuck && guardRisk[Mathf.RoundToInt(Mathf.Repeat(escapeH, 360f) / 5f) % 72] > 0f && guardRisk[kBest] <= 0f))
                {
                    why = "a clearly better way";
                    // M6.13.1 (OffTheGround), 2026-12-13: at the ground with no way, a held way over near ground is dropped as soon
                    // as a clear one exists, whatever the gain
                    int kHeld = Mathf.RoundToInt(Mathf.Repeat(escapeH, 360f) / 5f) % 72;
                    bool offClear = stuck && guardRisk[kHeld] > 0f && guardRisk[kBest] <= 0f;
                    if (offClear)
                    {
                        why = "a clear way off the ground";
                        if (log)
                            Debug.Log($"[AI] {name}: off the ground — the held way out {escapeH:F0}° runs over ground (near risk {guardRisk[kHeld]:F2}): " +
                                      $"takes the clear {bestH:F0}° (near risk {guardRisk[kBest]:F2})");
                    }
                    // M6.13.1 (BothBroadsides): to the other side of the bow only for twice the gain
                    float sNew = Mathf.DeltaAngle(bowNow, bestH), sOld = Mathf.DeltaAngle(bowNow, escapeH);
                    if (!offClear && Mathf.Abs(sNew) > 15f && Mathf.Abs(sOld) > 15f && Mathf.Sign(sNew) != Mathf.Sign(sOld)
                        && bestCost >= Cost(escapeH) - 2f * escapeReplan)
                    {
                        why = null;
                        if (log && Time.time - escapeNotedAt > 3f)
                        {
                            escapeNotedAt = Time.time;
                            Debug.Log($"[AI] {name}: both broadsides — keeps the way round at {escapeH:F0}° (not across the bow to {bestH:F0}°: gain {Cost(escapeH) - bestCost:F2} < {2f * escapeReplan:F2})");
                        }
                    }
                }
                if (why != null)
                {
                    float sw = Mathf.DeltaAngle(bowNow, bestH);
                    escapeSign = Mathf.Abs(sw) < 3f ? 0 : (sw > 0f ? 1 : -1);
                    escapeH = bestH;
                    if (log && Time.time - escapeNotedAt > 3f)
                    {
                        escapeNotedAt = Time.time;
                        int k = Mathf.RoundToInt(Mathf.Repeat(bestH, 360f) / 5f) % 72;
                        Debug.Log($"[AI] {name}: ground ahead in {Mathf.Max(tWant, tNow):F0} s (risk {Mathf.Max(riskWant, riskNow):F2}) — bears away to {bestH:F0}° " +
                                  $"(risk {guardRisk[k]:F2}), turning {(escapeSign > 0 ? "to starboard" : escapeSign < 0 ? "to port" : "—")}, holds it till clear ({why}) " +
                                  $"[bow {tNow:F0} s, her heading {tWant:F0} s, room {guardT:F0} s{(stuck ? ", judged by 2 hull lengths" : "")}{(both ? ", either broadside" : "")}]");
                        Think($"мілина / берег попереду за {Mathf.Max(tWant, tNow):F0} с — відвертає на {bestH:F0}° і тримає цей курс, доки не мине");
                    }
                }
                desiredHeading = escapeH;
                committed = false;
                headingWhy += $"; ground ahead in {Mathf.Max(tWant, tNow):F0} s: bears away to {escapeH:F0}° (held)";
                }
            }

            // 2026-12-11 (M6.13): the ground lies on the bow and she will not have swung onto her heading before she is
            // on it — sail comes in, the less time the more (she covers less water while she turns). A landsman does it
            // late (0.6 of the time the turn takes), a seaman early (1.1). M6.13.1: while he steers round the ground the
            // sail only comes in (the lowest so far), till the bow is clear — no tactic sets it again (it was overwritten
            // by the next tactic tick and by "turning to fire, slow: two tiers at least")
            float cap = 1f;
            if (tNow > 0.5f && !skirting)   // M6.13.1 (SkirtGround): no sail cap while the bow is clear
            {
                float swing = Mathf.Abs(Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading));
                float need = TurnTime(Mathf.Min(swing, 60f)) * Mathf.Lerp(0.6f, 1.1f, Cap[Axis.Seamanship]);
                if (swing > 8f && tNow < need)
                {
                    cap = Mathf.Lerp(0.2f, 0.8f, tNow / need);
                    if (log && cap < 0.99f && Time.time - shoreSlowNotedAt > 10f)
                    {
                        shoreSlowNotedAt = Time.time;
                        Debug.Log($"[AI] {name}: ground on the bow in {tNow:F0} s, the turn of {swing:F0}° takes {need:F0} s — shortens sail to {cap * 100f:F0}%");
                        Think($"ґрунт по носу за {tNow:F0} с, а поворот на {swing:F0}° займе {need:F0} с — прибирає вітрила до {cap * 100f:F0}%");
                    }
                }
            }
            if (escaping)
            {
                // Ground on the bow while he steers round it: sail by the time left to it, whether he is turning or not —
                // 80% at the room he needs (v40; was 70% of his sight) … one tier at none (shore1: he held "the least bad" heading, straight on, at full
                // sail, because the sail came in only for a turn of more than 8°)
                if (tNow >= 0f)
                {
                    cap = Mathf.Min(cap, Mathf.Lerp(0.34f, 0.8f, tNow / Mathf.Max(guardT, 1f)));
                    escapeSail = Mathf.Min(escapeSail, cap);
                    cap = escapeSail;
                }
                else escapeSail = 1f;   // the bow is clear: she may make way again
                // No way on her, the way out a big turn off: she needs steerage to swing at all — two tiers (mirror1: one
                // tier, 1 m/s, a 165° turn off a lee shore took over a minute, his guns silent)
                float off = Mathf.Abs(Mathf.DeltaAngle(Heading(helm.Bow), escapeH));
                int ke = Mathf.RoundToInt(Mathf.Repeat(escapeH, 360f) / 5f) % 72;
                // M6.13.1 (OffTheGround), 2026-12-13: at the ground with no way, two tiers for steerage only toward a clear way out
                // (no clear way: the sail stays at what the ground allows, one tier at least)
                if (helm.Speed < 2.5f && off > 40f && (!stuck || guardRisk[ke] <= 0f)) { cap = Mathf.Max(cap, 0.67f); escapeSail = Mathf.Max(escapeSail, 0.67f); }
                // 2026-12-11 (v35): on his way out (bow within 15° of it) and that way is clearly less risky than where the
                // bow was: two tiers, she must make way to get out. Run "v35_check": the sail only ever came in while he
                // steered round the ground — a pursuer crawled at 2 m/s on 17% sail for a minute, "ground ahead in 0 s"
                // on the very heading out, and the enemy got away (M6.13.4)
                if (off < 15f && guardRisk[ke] < riskNow - 0.1f) { cap = Mathf.Max(cap, 0.67f); escapeSail = Mathf.Max(escapeSail, 0.67f); }
                // M6.13.1 (OffTheGround): at the ground with no way and the bow on the way out — two tiers (on a shoal the way out
                // is not "clearly less risky" by the whole line, and one tier left her at 0.6 m/s). 2026-12-13: only onto a
                // clear way out (near risk 0 over two hull lengths) — 708 of 731 such lines chose a way with near risk ≥ 1.5,
                // and 193 of 230 shore blows came after them
                else if (stuck && off < 15f && guardRisk[ke] <= 0f)
                {
                    cap = Mathf.Max(cap, 0.67f); escapeSail = Mathf.Max(escapeSail, 0.67f);
                    if (log && Time.time - offGroundNotedAt > 10f)
                    {
                        offGroundNotedAt = Time.time;
                        Debug.Log($"[AI] {name}: off the ground — at the ground with no way ({helm.Speed:F1} m/s), the bow on the way out {escapeH:F0}° " +
                                  $"(near risk {guardRisk[ke]:F2}): two tiers");
                    }
                }
                else if (stuck && off < 15f && log && Time.time - offGroundNotedAt > 10f)
                {
                    offGroundNotedAt = Time.time;
                    Debug.Log($"[AI] {name}: off the ground — at the ground with no way ({helm.Speed:F1} m/s), the way out {escapeH:F0}° not clear " +
                              $"(near risk {guardRisk[ke]:F2}): no two tiers, the sail stays at {cap * 100f:F0}%");
                }
            }
            // No clear way and the ground close ahead (not on it already: off a shoal she needs her way): sails in
            int ki = Mathf.RoundToInt(Mathf.Repeat(desiredHeading, 360f) / 5f) % 72;
            bool strike = escaping && guardRisk[ki] > 0.8f && tNow > 0f && tNow < 0.35f * guardT && !stuck;   // M6.13.1 (OffTheGround): no way, no blow to soften   // v40: was a quarter of his sight (0.35 of the room ≈ the same share of the old 70%)
            if (strike)
            {
                cap = 0f;
                if (log && Time.time - shoreNotedAt > 8f)
                {
                    shoreNotedAt = Time.time;
                    Debug.Log($"[AI] {name}: ground ahead in {tNow:F0} s, no way clear — sails in");
                    Think("чистого шляху від мілини нема — прибирає вітрила");
                }
            }
            shoreSailCap = cap;
        }

        void EndEscape(string why)
        {
            if (!escaping) return;
            escaping = false;
            escapeClearSince = -1f;
            escapeSail = 1f;
            skirtBowSince = -1f;
            if (log && why != null) Debug.Log($"[AI] {name}: round the ground — {why} ({Time.time - escapeSince:F0} s) " +
                                              $"[bow {escapeTNow:F0} s{(escapeTNow < 0f || escapeTNow > 1.3f * escapeGuardT ? " clear" : "")}, her heading {escapeTWant:F0} s" +
                                              $"{(escapeTWant < 0f || escapeTWant > escapeGuardT ? " clear" : "")}, room {escapeGuardT:F0} s]");
        }

        /// <summary>The ground watch's limit on the sail (M6.13.1), in the tiers he thinks in: never above it; at least one tier unless it says sails in.</summary>
        float CapSail(float order) =>
            order <= shoreSailCap ? order : shoreSailCap <= 0f ? 0f : Mathf.Max(Mathf.Floor(shoreSailCap * 3f + 0.01f) / 3f, 1f / 3f);

        /// <summary>Helm toward the wanted heading, easing off before it (the rudder and the ship's swing lag behind).</summary>
        void Steer()
        {
            if (!float.IsNaN(arenaCircle)) { CircleSteer(); return; }   // the arena's "circle" B (#133): her own helm
            if (!hasHeading) { helm.HelmOrder = 0f; return; }
            float err = Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading);
            if (Time.time < holdTurnUntil)   // #175 (M6.3): steady for a broadside, then on round
            {
                if (HoldIsSafe())
                {
                    float swing = rb.angularVelocity.y * Mathf.Rad2Deg;
                    err = Mathf.DeltaAngle(Heading(helm.Bow), holdTurnHeading);
                    helm.HelmOrder = Mathf.Clamp((err - swing * SteerLead(helmLead, helm.TurnRateNow)) / Mathf.Max(fireHelmFullAt, 1f), -1f, 1f);
                    return;
                }
                holdTurnUntil = -1f;
            }
            // The long way round (the short one goes through the wind): keep going that way till nearly there
            if (turnSign != 0 && Mathf.Abs(err) > 15f && Mathf.Sign(err) != turnSign) err += 360f * turnSign;
            float yawRate = rb.angularVelocity.y * Mathf.Rad2Deg;
            float fullAt = committed ? fireHelmFullAt : helmHardWithin;
            float lead = SteerLead(committed ? helmLead * 0.7f : helmLead, helm.TurnRateNow);
            helm.HelmOrder = Mathf.Clamp((err - yawRate * lead) / Mathf.Max(fullAt, 1f), -1f, 1f);
        }


        /// <summary>The arena's "circle" B (#133): the heading that puts her target on her beam (the side she circles to),
        /// up to 25° toward it (beyond the range) or away (inside) at ±50 m; <paramref name="rate"/> — how fast that heading
        /// turns now (the line to him: their relative motion across it over the range), °/s, clockwise + as Heading.</summary>
        float CircleHeading(out float rate)
        {
            rate = 0f;
            if (target == null) return Heading(helm.Bow);
            Vector3 to = Flat(target.transform.position - transform.position);
            if (arenaCircleSide == 0) arenaCircleSide = Vector3.SignedAngle(helm.Bow, to, Vector3.up) >= 0f ? 1 : -1;
            float dist = Mathf.Max(to.magnitude, 1f);
            float inward = Mathf.Clamp((dist - arenaCircle) / 50f, -1f, 1f) * 25f;
            Vector3 rel = Flat(target.Velocity) - Flat(rb.linearVelocity);
            rate = Vector3.Cross(to, rel).y / (dist * dist) * Mathf.Rad2Deg;
            return Heading(to) - arenaCircleSide * (90f - inward);
        }

        /// <summary>The arena's "circle" B (#133): a player's tracking helm on <see cref="CircleHeading"/> every frame — the
        /// error, its rate, and the helm the line's turn needs (as a player sees the line swing) — never past
        /// ± arenaCircleHelm: she circles with him, partial helm, never hard over.</summary>
        void CircleSteer()
        {
            float want = CircleHeading(out float rate);
            float err = Mathf.DeltaAngle(Heading(helm.Bow), want);
            float yawRate = rb.angularVelocity.y * Mathf.Rad2Deg;
            float maxRate = Mathf.Max(helm.TurnRateNow, 0.5f);
            float order = (err - (yawRate - rate) * SteerLead(helmLead * 0.6f, helm.TurnRateNow)) / 10f + rate / maxRate;
            float cap = Mathf.Clamp01(arenaCircleHelm);
            helm.HelmOrder = Mathf.Clamp(order, -cap, cap);
        }

        /// <summary>The seconds of swing he reckons ahead when easing the helm: <paramref name="lead"/> + the time its slow
        /// rudder and swing take to stop her (ShipHelmControl.YawLagExtra, M8.9) — else she overshoots.</summary>
        float SteerLead(float lead, float rateDeg) => lead + helm.YawLagExtra(rateDeg);

        // ------------------------------------------------------------------ gunnery

        readonly float[] layHint = { float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN };
        /// <summary>-arenaSlowLay: the bot's elevation by a full bisection every time, as before 2026-12-11 (an A/B).</summary>
        public static bool SlowLay;

        /// <summary>Seconds of game time between his looks along the guns: just under the arena's shortest frame (0.02 s).</summary>
        const float GunneryEvery = 0.019f;
        float gunneryDue = -99f;

        void Gunnery()
        {
            if (cannons == null || target == null || !target.Fighting) return;
            LogStatus();
            // #250: he looks along his guns GunneryEvery s of game time apart, not every drawn frame — the arena's frame
            // (ArenaRunner: 0.02 s or longer), so there he looks every frame as before; in the game at 150 frames a second
            // every third. Each bot starts from his own moment, so they do not all look in the same frame
            if (gunneryDue < -1f) gunneryDue = Time.time - ((GetInstanceID() & 0x7fffffff) % 8) * (GunneryEvery / 8f);
            if (gunneryDue > Time.time + GunneryEvery) gunneryDue = Time.time;   // the clock went back (a new battle in the arena)
            if (Time.time < gunneryDue) return;
            gunneryDue += GunneryEvery;
            if (gunneryDue < Time.time) gunneryDue = Time.time;
            gunneryAt = Time.time;
            for (int s = 0; s < 2; s++)
            {
                var side = (Broadside)s;
                if (!cannons.IsReady(side)) { goodSince[s] = -1f; noShot[s] = "reloading"; continue; }
                Cannon gun;
                using (SailingGame.Core.PerfTimer.Measure("AI.Guns")) gun = MiddleGun(side);
                if (gun == null) continue;
                var a = cannons.LoadedAmmo(side);
                // GrapeAhead (M6.4) / RigFollowUp (M6.12.8): a loaded side drawn for grape going in, or chain whose work is done
                if (a.kind != ammo && FixRedraw(s, a.kind, gun, out string fixWhy) && helm.Redraw(side))
                {
                    drawnOutAt[s] = Time.time;
                    if (log) Debug.Log($"[AI] {name}: {fixWhy}");
                    Think($"рішення — {Ua(side)}: витягає {Ua(a.kind)}, заряджає {Ua(ammo)} ({fixWhy.Split('—')[0].Trim()})");
                    noShot[s] = "redrawing";
                    continue;
                }
                // M6.4 (#152, v50): the shot in this side does not reach her and the range is not closing
                if (a.kind != ammo && ReachStuckTick(s, a.kind) && helm.Redraw(side))
                {
                    drawnOutAt[s] = Time.time; reachStuckSince[s] = -1f;
                    float dNow = Flat(target.transform.position - transform.position).magnitude;
                    if (log) Debug.Log($"[AI] {name}: decision — {side}: draws the {a.kind} (reaches {range[(int)a.kind] * 0.95f:F0} m, the enemy at {dNow:F0} m " +
                                       $"for {ReachStuckAfter:F0} s, closing {closingSmooth:F1} m/s), loads {ammo}");
                    Think($"рішення — {Ua(side)}: {Ua(a.kind)} не дістає ({dNow:F0} м) і дистанція не скорочується — заряджає {Ua(ammo)}");
                    noShot[s] = "redrawing";
                    continue;
                }
                if (a.kind != ammo && !GrapeCooling(s) && ShouldRedraw(a.kind) && helm.Redraw(side))
                {
                    drawnOutAt[s] = Time.time;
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
                // M5.9 (the honest fan): the arc is any of the side's guns', not the middle one's
                using (SailingGame.Core.PerfTimer.Measure("AI.Guns")) cannons.ScanSide(side);   // #255: for every "which guns bear" below
                bool farOff = Bearing(side, point, out _, 15f) == 0;
                if (raw.sqrMagnitude < 1f || raw.magnitude > range[(int)a.kind] * 1.2f || farOff)
                {
                    if (WhyDue(s, NoFire.FarOff, out int w0)) whyText[w0] = $"far off: {Vector3.Angle(Flat(cannons.FireLine(gun)), raw):F0}° from the guns, {raw.magnitude:F0} m";
                    noShot[s] = whyText[w0];
                    goodSince[s] = -1f;
                    LogNoShot(s);
                    continue;
                }

                // This broadside's mistakes: bearing, range, her speed (drawn once per broadside)
                if (!noiseRolled[s])
                {
                    // his level's × his nerve × his care (M6.9.5) × his haste: an angry man lays his guns in a hurry, and far off
                    // that tells (v35, M6.11.3: the user — a hothead's numbers at range must be much worse than 2-3%)
                    float err = AimError * HasteAim(Flat(target.transform.position - transform.position).magnitude);
                    aimNoise[s] = new Vector2(Gauss(BattleRng.Src.Perception, KAimX + s) * err, Gauss(BattleRng.Src.Perception, KAimY + s) * err);
                    leadNoise[s] = Gauss(BattleRng.Src.Perception, KLead + s) * difficulty.leadError;
                    noiseRolled[s] = true;
                }
                float rawDist = Flat(point - muzzle).magnitude;
                // Lead: where she will be when the balls arrive (two passes through the flight time); the speed misjudged
                // ...along the arc of her turn and with her braking, as far as they are seen now (LeadOffset).
                // Our own way: the ball leaves with the ship's velocity (ShipCannons.ShotVelocity), so a ship making 10 m/s
                // carries it ~3 m along her course for every 50 m of range. The player sees that in the drawn fall of shot;
                // the bot laid its guns straight at the point (2026-12-10: every broadside fell 20-25 m toward her bow —
                // all 20 hits of one on a stopped ship in her bow, and 0 hits of 19 and 37 expected on her end-on). Now the
                // guns are laid that much back (two more passes through the flight)
                Vector3 vel = Flat(target.Velocity);
                Vector3 p = point, carried = Vector3.zero;
                float tof = rawDist / Mathf.Max(a.muzzleSpeed, 1f);
                float leadFactor = difficulty.leadAccuracy + leadNoise[s] * RangeScale(rawDist);
                var gunNow = cannons.ReadGun(gun);
                using (SailingGame.Core.PerfTimer.Measure("AI.Lay"))
                for (int it = 0; it < 3; it++)
                {
                    p = point + LeadOffset(vel, tof * leadFactor);
                    Vector3 laid = p - carried;
                    // 2026-12-11 (M6.4.1, the bot's cost): the elevation is found from the one found a frame ago (a few
                    // secant steps to 2 cm at the target, as the player's sight does), not by a full bisection of 14
                    // flights every time — this was most of the bot's gunnery, every frame, three times a side.
                    // The guns themselves still lay each for itself when they fire (ShipCannons.Fire)
                    int hk = s * 3 + it;
                    // #250: the flight that found the elevation also tells where and when the ball comes down
                    cannons.Lay(gunNow, a, laid, out float e, out float y, out var flight, SlowLay ? float.NaN : layHint[hk]);
                    layHint[hk] = e;
                    Vector3 fireLine = gunNow.FireLine(y), falls = flight.hit;
                    tof = flight.time;
                    if (VerifySweep) CheckFlight(gun, a, e, y, Vector3.Dot(laid - muzzle, cannons.FireLine(gun, y)), flight);
                    Vector3 acrossLine = Vector3.Cross(Vector3.up, fireLine);
                    carried += acrossLine * Vector3.Dot(Flat(falls - p), acrossLine);
                }
                p -= carried;   // where the guns are laid, for the balls to come down where she will be

                Vector3 line = Flat(p - muzzle);
                float dist = line.magnitude;
                if (dist < 1f) continue;
                Vector3 lineDir = line / dist;
                Vector3 across = Vector3.Cross(Vector3.up, lineDir);
                p += across * (dist * Mathf.Tan(aimNoise[s].x * BearingScale(dist) * Mathf.Deg2Rad)) +
                     lineDir * (dist * Mathf.Tan(aimNoise[s].y * Mathf.Deg2Rad) * 4f * RangeScale(dist));

                float aimOff = 0f;
                float shift = HullShift(s, side, a, p, dist, lineDir, tof * leadFactor, out Vector3 keel);
                if (shift != 0f)
                {
                    p += keel * shift;
                    line = Flat(p - muzzle);
                    dist = line.magnitude;
                    lineDir = line / Mathf.Max(dist, 1f);
                    aimOff = Mathf.Abs(shift) * Mathf.Abs(Vector3.Cross(keel, lineDir).y);
                }

                // In the guns' arc, in reach, covered by the spread, nobody of ours in the way?
                float off = Vector3.SignedAngle(Flat(cannons.FireLine(gun)), lineDir, Vector3.up);
                bool inArc = Mathf.Abs(off) <= cannons.TraverseLimit + 1f;
                // M5.9 (HonestFan): in arc while any gun bears; the shot weighed by the share that bears (the rest hold fire)
                float bearShare = 1f;
                {
                    int bearing = Bearing(side, p, out int firable);
                    bearShare = firable > 0 ? bearing / (float)firable : 0f;
                    inArc = bearing > 0;
                }
                bool inReach = dist <= range[(int)a.kind] * 0.95f && dist > 15f;
                Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
                // Her side as it will lie to the balls when they come: she goes on turning in their flight
                if (Mathf.Abs(enemyYaw) > 0.5f) tBow = Quaternion.AngleAxis(Mathf.Clamp(enemyYaw * tof * leadFactor, -60f, 60f), Vector3.up) * tBow;
                float sinA = Mathf.Abs(Vector3.Cross(tBow, lineDir).y);
                // The spread now, as converged as the side is, and once it has converged as far as he waits for (M5.6)
                using var chancePerf = SailingGame.Core.PerfTimer.Measure("AI.Chance");
                float layNow = cannons.SpreadScale(side), bloomNow = cannons.Bloom(side), wantBloom = WantBloomFor(side);
                float chance = HitChance((int)a.kind, a, dist, sinA, layNow, aimOff) * bearShare;
                float settled = bloomNow > wantBloom ? HitChance((int)a.kind, a, dist, sinA, cannons.SpreadScaleAt(wantBloom), aimOff) * bearShare : chance;
                // 2026-12-11 (the user: Nerve 1 is not "waits for 100% converged" but "fires when few balls go wide"): the
                // hits a fully converged side would give here — what he weighs his spread now against
                float full = bloomNow > 0.001f ? HitChance((int)a.kind, a, dist, sinA, cannons.SpreadScaleAt(0f), aimOff) * bearShare : chance;
                // The turn onto this heading is about to be given up: a fair shot is better than none
                bool lastChance = committed && fireTurnSide == s && fireTurnUntil - Time.time < 2f;
                // v55 (#175): fire or wait by what waiting is worth, not by a bar of his level's (15 / 30 / 45%); under WorthFloor never
                const float need = WorthFloor;
                bool waits = inArc && inReach && WaitsForBetter(s, side, a, chance, gun);
                bool good = inArc && inReach && Mathf.Max(chance, settled) >= need && LineClear(muzzle, p);

                helm.AimAt(side, p);
                sights[s] = new GunSight
                {
                    at = Time.time, chance = chance, settled = settled, need = need, full = full, bloom = bloomNow, wantBloom = wantBloom,
                    bearShare = bearShare, dist = dist, reach = range[(int)a.kind] * 0.95f, sinA = sinA, lossOk = -1f, lastChance = lastChance,
                };
                if (!good)
                {
                    if (!inArc) noShot[s] = "out of arc: no gun bears";
                    else if (!inReach)
                    {
                        if (WhyDue(s, NoFire.OutOfReach, out int w1)) whyText[w1] = $"out of reach {dist:F0} m of {range[(int)a.kind] * 0.95f:F0}";
                        noShot[s] = whyText[w1];
                    }
                    else if (Mathf.Max(chance, settled) < need)
                    {
                        if (WhyDue(s, NoFire.LowChance, out int w2)) whyText[w2] = $"hit chance only {Mathf.Max(chance, settled) * 100f:F0}% (wants {need * 100f:F0}%)";
                        noShot[s] = whyText[w2];
                    }
                    else noShot[s] = "a friend in the way";
                    goodSince[s] = -1f;
                    LogNoShot(s);
                    continue;
                }
                // Memory (M6.12.3): she turns or brakes out of his broadsides — a side loaded less than 4 s waits while she swings hard
                if (dodgeGuard && !lastChance && cannons.LoadedFor(side) < 4f && (Mathf.Abs(enemyYaw) > 3f || enemyAccel < -0.8f))
                {
                    if (WhyDue(s, NoFire.Swinging, out int w3)) whyText[w3] = $"she is swinging ({enemyYaw:+0.0;-0.0}°/s, {enemyAccel:+0.0;-0.0} m/s²): waits for her to steady";
                    noShot[s] = whyText[w3];
                    goodSince[s] = -1f;
                    LogNoShot(s);
                    continue;
                }
                if (waits || chance < WorthFloor)
                {
                    if (goodSince[s] < 0f) goodSince[s] = Time.time;
                    if (WhyDue(s, NoFire.BetterSoon, out int w4)) whyText[w4] = $"a better shot soon: {laterChance[s] * 100f:F0}% in {laterIn[s]:F1} s (now {chance * 100f:F0}%)";
                    noShot[s] = whyText[w4];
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
                firingLay = layNow;
                firingTof = tof;
                firingNow = true;
                bool fired = helm.Fire(side);
                firingNow = false;
                noShot[s] = fired ? "fired" : "the guns did not take the order";
                if (fired)
                {
                    float since = lastVolleyAt >= 0f ? Time.time - lastVolleyAt : Time.time - battleStart;
                    if (log)
                    {
                        float hits = guns * Mathf.Max(a.pellets, 1) * chance;
                        float aspect = Vector3.Angle(tBow, -lineDir);   // 0 = we are right ahead of her, 90 = abeam, 180 = astern
                        Debug.Log($"[AI] {name}: fires {side} ({a.kind}) at {target.name}, {dist:F0} m, chance {chance * 100f:F0}% " +
                                  $"x {guns} guns ≈ {hits:F0} hits, we are {aspect:F0}° off the enemy's bow, {since:F1} s since last volley, " +
                                  $"flight {tof:F1} s, error {aimNoise[s].x:+0.00;-0.00}°/{aimNoise[s].y:+0.00;-0.00}°, lead x{leadFactor:F2}, " +
                                  $"aim {(1f - bloomNow) * 100f:F0}% (spread x{layNow:F2}, waits for {(1f - wantBloom) * 100f:F0}%){(lastChance ? " (last chance)" : "")}");
                    }
                    volleys++;
                    ammoRollNow = true;
                    // M6.4 (GrapeAhead, accepted 2026-12-13): the next shot is drawn now, so that it goes into the reload just begun
                    ChooseAmmo(Flat(target.transform.position - transform.position).magnitude, Flat(target.transform.position - transform.position));
                    volleysBySide[s]++;
                    sumDist += dist;
                    sumChance += chance;
                    if (lastVolleyAt >= 0f) sumInterval += since;
                    lastVolleyAt = Time.time;
                    committed = false;
                    noiseRolled[s] = false;
                    worthDrawn[s] = false; worthAt[s] = -1f; holdTurnUntil = -1f;
                    goodSince[s] = -1f;
                    if (fireTurnSide == s) fireTurnSide = -1;   // fired: back to the course
                }
            }
        }

        /// <summary>-arenaVerify (#250): the flight kept from the laying against the same flown afresh from the gun.</summary>
        void CheckFlight(Cannon gun, AmmoType a, float e, float yaw, float range, in ShipCannons.BallFlight f)
        {
            CheckPlan("ball's height", f.height, cannons.HeightAtRange(gun, a, e, yaw, range));
            cannons.Predict(gun, a, e, 0f, yaw, out Vector3 hit, out float time, null, 0.08f, range);
            CheckPlan("ball's fall x", f.hit.x, hit.x);
            CheckPlan("ball's fall y", f.hit.y, hit.y);
            CheckPlan("ball's fall z", f.hit.z, hit.z);
            CheckPlan("ball's flight time", f.time, time);
        }

        readonly string[] noShotSeen = new string[2];
        static readonly char[] NoShotEnds = { ':', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '(', '-' };

        /// <summary>A loaded side that does not fire: why, each time the reason changes (at most once a second a side).</summary>
        void LogNoShot(int s)
        {
            if (!log || Time.time - noShotLoggedAt[s] < 1f) return;
            string kind = noShot[s];
            if (ReferenceEquals(kind, noShotSeen[s])) return;   // the very text looked at last time (#250)
            noShotSeen[s] = kind;
            int cut = kind.IndexOfAny(NoShotEnds);
            if (cut > 0) kind = kind.Substring(0, cut).Trim();
            if (kind == loggedNoShot[s]) return;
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
            // v40 (M6.4): grape only when she is beyond GrapeKeep for grapeDrawAfter s and he is not closing on her
            // v41 (2026-12-12): ...for 20 s (was 10), and only while the range is not closing — run v40_check: 239 grape
            // loads drawn unfired, 88% of them beyond 250 m, thrown out of his range after a pass and on his way back
            if (loaded == AmmoKind.Grape)
                farOut = dist <= range[(int)ammo] * 0.95f && !GrapeKeep(dist) && !GrapeComingBack()
                         && ClosingSpeed(Flat(target.transform.position - transform.position), dist) < -0.5f;   // M6.4 (GrapeAhead, 2026-12-13): only while the range opens (was < 0.5)
            // #152 (FightFromHere, v48): he fires from here — a load that cannot reach her from here is drawn (after 4 s), grape too
            bool hereOut = FightingHere && loaded != ammo && dist > range[(int)loaded] * 0.95f && dist <= range[(int)ammo] * 0.95f;
            if (hereOut) farOut = true;
            if (!farOut) outOfReachSince = -1f;
            else if (outOfReachSince < 0f) outOfReachSince = Time.time;
            bool finish = ammo == AmmoKind.Round && target.Damage != null && target.Damage.HullHealth < 0.15f;
            return finish || (farOut && Time.time - outOfReachSince > (loaded == AmmoKind.Grape && !hereOut ? grapeDrawAfter : 4f));
        }

        float outOfReachSince = -1f;

        /// <summary>M6.4 (#152, v50; run sea_clean 2026-12-14: he lay broadside with chain at 420-430 m of its 406, grape at
        /// 310-330 m of its 290, up to 113 s — neither "far out" (reach × 1.1) nor "the range opens" drew it). Side s
        /// (toward her) holds a shot that does not reach her, she is in reach of the chosen one, and the range is not
        /// closing (smoothed, under 1.5 m/s) — for ReachStuckAfter s: the shot is drawn. Run sea_rs: 48 draws in 192 battles.</summary>
        bool ReachStuckTick(int s, AmmoKind loaded)
        {
            Vector3 to = Flat(target.transform.position - transform.position);
            float dist = to.magnitude;
            bool herSide = (Vector3.Dot(to, transform.right) > 0f) == (s == (int)Broadside.Starboard);
            bool stuck = herSide && dist > range[(int)loaded] * 0.95f && dist <= range[(int)ammo] * 0.95f && closingSmooth < 1.5f;
            if (!stuck) { reachStuckSince[s] = -1f; return false; }
            if (reachStuckSince[s] < 0f) reachStuckSince[s] = Time.time;
            return Time.time - reachStuckSince[s] > ReachStuckAfter;
        }
        readonly float[] reachStuckSince = { -1f, -1f };
        const float ReachStuckAfter = 10f;

        /// <summary>His wanted range at the last tactics pass (Think), for the grape reckoning below — no new reckoning, no roll.</summary>
        float idealSeen = 200f;

        /// <summary>M6.4 (GrapeAhead, accepted 2026-12-13): the range when a reload of shot k would end, if he is closing
        /// (not nearer than his own wanted range); not closing: the range now.</summary>
        float AheadDist(int k, float dist, float closing)
        {
            if (closing <= 0.3f || cannons == null) return dist;
            var a = cannons.Ammo(k);
            float reload = cannons.ReloadTime * (a != null ? Mathf.Max(a.reloadMultiplier, 0.1f) : 1f) * Mathf.Max(cannons.ReloadScale, 0.1f);
            return Mathf.Max(dist - closing * reload, Mathf.Min(dist, idealSeen));
        }

        /// <summary>M6.4: he means to fight within grape range (his wanted range ≤ grapeNear × 1.2) and is closing or
        /// lying broadside — the range will come back: grape in the guns stays.</summary>
        bool GrapeComingBack() => idealSeen <= GrapeNear * 1.2f && (mode == Mode.Approach || mode == Mode.Broadside);

        /// <summary>
        /// M6.4 (GrapeAhead), the hysteresis (2026-12-12, the user: "do not change the load back until the range has clearly moved
        /// away"). Run fix_grape: 862 loaded round sides drawn for grape — the far side (p50 140° off her), fired next p50 81 s
        /// later and grape within 60 s in only 16%; half of the 369 grape draw-outs undid such a swap (p50 93 s later).
        /// Now a round side goes for grape only if it is ≤ grapeSwapMaxOff off her, she has been in grape range (grapeNear or
        /// GrapeSoon) for grapeSwapSteady s, and once a close spell (again only after the range opened past grapeKeep);
        /// and no side is drawn twice within grapeDrawCooldown s. Run fix_grape, these together: 80% of the swaps out
        /// (grape within 60 s: 13% of them), the rest 29%.
        /// </summary>
        void GrapeTrack(float dist)
        {
            bool inZone = dist <= GrapeNear || GrapeSoon(dist);
            if (!inZone) grapeZoneSince = -1f;
            else if (grapeZoneSince < 0f) grapeZoneSince = Time.time;
            if (dist > GrapeNear * grapeKeep) grapeSwapped[0] = grapeSwapped[1] = false;   // the close spell is over
        }
        bool GrapeCooling(int s) => Time.time - drawnOutAt[s] < grapeDrawCooldown;

        float grapeZoneSince = -1f;
        readonly bool[] grapeSwapped = new bool[2];
        readonly float[] drawnOutAt = { -99f, -99f };
        const float grapeSwapMaxOff = 100f;     // M6.4: a round side farther off her than this is not drawn for grape (°)
        const float grapeSwapSteady = 5f;       // ...she has been in grape range at least this long (s)
        const float grapeDrawCooldown = 30f;    // ...no side drawn out twice within this (s)

        /// <summary>
        /// A loaded side drawn for what he wants in it now. GrapeAhead (M6.4, accepted 2026-12-13) — grape is the chosen shot
        /// (his Crew target roll or the draw), she is within grapeNear or will be within a grape reload, she is not nearly
        /// done, and this side is neither the one he is bringing round to fire nor
        /// near bearing (20° past its traverse): round loaded 340 m off is not fired at 80 m (ref1: 36% of the round fired
        /// at 0-175 m went off with grape already chosen). RigFollowUp (M6.12.8) — chain loaded, its work done (ChainDone),
        /// the side not about to bear.
        /// </summary>
        bool FixRedraw(int s, AmmoKind loaded, Cannon gun, out string why)
        {
            why = null;
            if (target == null || gun == null) return false;
            float d = Flat(target.transform.position - transform.position).magnitude;
            if (fireTurnSide == s) return false;
            float off = Vector3.Angle(Flat(cannons.FireLine(gun)), Flat(target.transform.position - gun.MuzzlePosition));
            if (off <= cannons.TraverseLimit + 20f) return false;
            if (ammo == AmmoKind.Grape && loaded != AmmoKind.Grape
                && (target.Damage == null || target.Damage.HullHealth >= 0.15f) && (d <= GrapeNear || GrapeSoon(d))
                && off <= grapeSwapMaxOff && !grapeSwapped[s] && !GrapeCooling(s)
                && grapeZoneSince >= 0f && Time.time - grapeZoneSince >= grapeSwapSteady)
            {
                grapeSwapped[s] = true;
                why = $"grape going in — {(Broadside)s}: draws the {loaded} at {d:F0} m for grape (the side {off:F0}° off her, grape in {GrapeReload():F0} s; " +
                      $"in grape range {Time.time - grapeZoneSince:F0} s)";
                return true;
            }
            if (loaded == AmmoKind.Chain && ChainDone(out string done))
            {
                why = $"chain done — {(Broadside)s}: chain's work done ({done}), draws the Chain, loads {ammo}";
                return true;
            }
            return false;
        }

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
                    // Mast hunt (M6.9.6, MastHuntAim accepted 2026-12-13, #104; v44_main): the chain's own height (the whole
                    // rig), only halfway along her toward the hunted mast (was: at that mast's z and half its height)
                    var mz = huntMast >= 0 ? target.GetComponent<ShipHitZones>() : null;
                    if (mz != null && huntMast < mz.Masts.Count)
                        return new Vector3(h.centerX, h.deckY + 0.5f * (top - h.deckY), Mathf.Lerp(mid, mz.Masts[huntMast].z, 0.5f));
                    return new Vector3(h.centerX, h.deckY + 0.5f * (top - h.deckY), mid);
                case AmmoKind.Grape:
                    return new Vector3(h.centerX, h.deckY + 1.2f, mid);
                default:
                {
                    // 2026-12-10 (damage model 2.0, M3.8): toward the section of the side facing us shot most to pieces
                    // (he sees her battered side), no further than a quarter of her length from the middle
                    float z = mid;
                    var dmg = target.Damage;
                    // A dull captain sees it only now and then (M6.14): a roll that holds for 10 s at a time
                    // (M20.12: on the arena's roll seed a number of (his side, the 10 s window) — the instance id and the
                    // absolute clock differ between two runs of the same battle)
                    float roll = BattleRng.On
                        ? BattleRng.At(RngShip, BattleRng.Src.Perception, KAimWear, Mathf.FloorToInt(BattleRng.Time / 10f))
                        : Mathf.Repeat(Mathf.Floor(Time.time / 10f) * 0.618034f + (GetInstanceID() & 255) * 0.0137f, 1f);
                    if (dmg != null && roll < Cap.AimWearChance)
                    {
                        Vector3 me = target.transform.InverseTransformPoint(transform.position);
                        bool port = (me.x - h.centerX) * h.bowSign < 0f;
                        float waist = dmg.ZoneDamage(ShipDamage.ZoneIndex(HitLocation.Section.Waist, port));
                        float bow = dmg.ZoneDamage(ShipDamage.ZoneIndex(HitLocation.Section.Bow, port));
                        float stern = dmg.ZoneDamage(ShipDamage.ZoneIndex(HitLocation.Section.Stern, port));
                        float q = h.Length * 0.25f * h.bowSign;
                        float see = Cap.NoticeWear;
                        if (bow > waist + see && bow >= stern) z = mid + q;
                        else if (stern > waist + see && stern > bow) z = mid - q;
                    }
                    return new Vector3(h.centerX, h.waterlineY + 0.6f, z);
                }
            }
        }

        // ------------------------------------------------------------------ #175: where to aim, fire or wait, steady for it

        readonly float[] hullShift = new float[2], hullShiftAt = { -1f, -1f };

        /// <summary>
        /// #175 (M6.3): metres along her keel (+ to her bow) from the point he aims at to where more of the side's guns
        /// bear for a better chance; 0 while they all bear. Her side is tens of metres long: her stern was under 2-12 guns of
        /// 15 for 10 s while the one point, led 10 m ahead, lay out of the arc. Moved smoothly, not to shake the guns' converging.
        /// </summary>
        float HullShift(int s, Broadside side, AmmoType a, Vector3 p, float dist, Vector3 lineDir, float flight, out Vector3 keel)
        {
            keel = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            if (Mathf.Abs(enemyYaw) > 0.5f) keel = Quaternion.AngleAxis(Mathf.Clamp(enemyYaw * flight, -60f, 60f), Vector3.up) * keel;
            keel = Flat(keel).normalized;
            float want = 0f;
            int bears = Bearing(side, p, out int firable);
            if (target.Hull != null && firable > 0 && bears < firable)
            {
                float lay = cannons.SpreadScale(side), across = Mathf.Abs(Vector3.Cross(keel, lineDir).y), step = target.Hull.Length * 0.12f;
                float best = HitChance((int)a.kind, a, dist, across, lay) * bears / firable * 1.5f + 0.005f;
                for (int i = 1; i <= 3; i++)
                    for (int way = -1; way <= 1; way += 2)
                    {
                        float z = way * i * step;
                        int n = Bearing(side, p + keel * z, out _);
                        if (n <= bears) continue;
                        float c = HitChance((int)a.kind, a, dist, across, lay, Mathf.Abs(z) * across) * n / firable;
                        if (c > best) { best = c; want = z; }
                    }
            }
            float since = Time.time - hullShiftAt[s];
            hullShift[s] = hullShiftAt[s] < 0f || since > 0.5f || bears == 0 && hullShift[s] == 0f ? want : Mathf.MoveTowards(hullShift[s], want, HullShiftSpeed * since);
            hullShiftAt[s] = Time.time;
            return hullShift[s];
        }
        const float HullShiftSpeed = 6f;   // m/s

        const float WorthFloor = 0.08f;       // he never fires under this chance a ball
        const float WorthEvery = 0.1f;        // s between two reckonings
        const float HoldTurnMost = 5f;        // s he holds a turn for a broadside at most
        const float HoldTurnRest = 10f;       // s from one hold's end to the next
        static readonly float[] WorthTimes = { 0.5f, 1f, 1.5f, 2f, 3f, 4f, 5f, 7f, 9f, 12f };
        readonly float[] worthAt = { -1f, -1f }, laterChance = new float[2], laterIn = new float[2], worthSeen = new float[2], worthWaited = new float[2];
        readonly bool[] worthDrawn = new bool[2], worthWaits = new bool[2];
        float holdTurnUntil = -1f, holdTurnNext = -1f, holdTurnHeading;

        /// <summary>
        /// #175 (M6.3): is a shot within this reload worth waiting for? A second of waiting costs a second of reloading,
        /// so the chance u seconds on counts × (1 − price × u / reload); a target about to leave the arc has none. He never waits for
        /// a chance no better than now. The price: his level misjudges it (drawn once a broadside), a cool captain and a calm one
        /// put it lower, a hot one higher; it grows with the seconds already waited (a better shot that never comes).
        /// And the same reckoned with the turn stopped — clearly better, he steadies her for it.
        /// </summary>
        bool WaitsForBetter(int s, Broadside side, AmmoType a, float chance, Cannon gun)
        {
            if (worthAt[s] >= 0f && Time.time - worthAt[s] < WorthEvery) return worthWaits[s];
            worthAt[s] = Time.time;
            if (!worthDrawn[s])
            {
                worthSeen[s] = Mathf.Exp(Mathf.Clamp(Gauss(BattleRng.Src.Perception, KWorth + s), -2f, 2f) * difficulty.judgeError * 2f);
                worthDrawn[s] = true;
                worthWaited[s] = 0f;
            }
            float reload = Mathf.Max(cannons.ReloadTime * Mathf.Max(a.reloadMultiplier, 0.1f) * 1.1f, 2f);
            float price = (1.4f - 0.8f * Cap[Axis.FireDiscipline]) * (1f + 0.5f * Anger) * worthSeen[s] * (1f + worthWaited[s] / 4f);
            bool holding = Time.time < holdTurnUntil;
            float best = BestLater(gun, side, a, chance, reload / price, 12f, holding, out float c, out float at);
            laterChance[s] = c; laterIn[s] = at;
            if (!holding && Time.time >= holdTurnNext && HoldIsSafe()
                && Mathf.Abs(rb.angularVelocity.y) * Mathf.Rad2Deg > 0.7f)
            {
                float steady = BestLater(gun, side, a, chance, reload / price, HoldTurnMost, true, out float hc, out float hAt);
                if (hc >= WorthFloor * 2f && steady > 1.2f * Mathf.Max(chance, best))
                {
                    holdTurnHeading = Heading(helm.Bow) + rb.angularVelocity.y * Mathf.Rad2Deg * 0.5f;
                    holdTurnUntil = Time.time + Mathf.Min(hAt + difficulty.reactionTime + 0.5f, HoldTurnMost);
                    holdTurnNext = holdTurnUntil + HoldTurnRest;
                    laterChance[s] = hc; laterIn[s] = hAt; best = steady;
                    if (log) Debug.Log($"[AI] {name}: steadies her for the {side} broadside — {hc * 100f:F0}% in {hAt:F1} s on this heading, turning on {Mathf.Max(chance, c) * 100f:F0}% (now {chance * 100f:F0}%)");
                    Think($"притримує поворот заради залпу ({Ua(side)}): за {hAt:F1} с шанс {hc * 100f:F0}%, зараз {chance * 100f:F0}%");
                }
            }
            worthWaits[s] = best > chance;
            if (worthWaits[s]) worthWaited[s] += WorthEvery;
            return worthWaits[s];
        }

        /// <summary>The best chance ahead, less what waiting for it costs (its own chance and time are given too).</summary>
        float BestLater(Cannon gun, Broadside side, AmmoType a, float chance, float reload, float upTo, bool hold, out float c, out float at)
        {
            float best = 0f, model = ChanceIn(gun, side, a, 0f, hold);
            c = 0f; at = 0f;
            foreach (float u in WorthTimes)
            {
                if (u > upTo || u >= reload) break;
                float later = ChanceIn(gun, side, a, u, hold);
                if (later <= 0f) continue;
                later = Mathf.Clamp01(later + (model > 0f ? chance - model : 0f));   // the model against the shot as it is really laid now
                float v = later * (1f - u / reload);
                if (v > best) { best = v; c = later; at = u; }
            }
            return best;
        }

        /// <summary>The chance a ball of this side has in u seconds, both ships going on as they do (<paramref name="hold"/>: our turn stopped).</summary>
        float ChanceIn(Cannon gun, Broadside side, AmmoType a, float u, bool hold)
        {
            if (VerifySweep) CheckPlan("middle gun", 1f, MiddleGun(side) == gun ? 1f : 0f);
            int k = (int)a.kind;
            float cur = Heading(helm.Bow), swing = rb.angularVelocity.y * Mathf.Rad2Deg, turn = swing * (hold ? Mathf.Min(u, 0.5f) : u);
            float left = Mathf.DeltaAngle(cur, desiredHeading);
            if (!hold && turn * left > 0f && Mathf.Abs(turn) > Mathf.Abs(left)) turn = left;   // he stops at his heading
            float Off(float time, float turned, out float d, out Vector3 to, out bool reach)
            {
                Vector3 way = Dir(cur + turned * 0.5f) * Mathf.Max(helm.Speed, 0f);
                Vector3 me = gun.MuzzlePosition + way * time, vel = Flat(target.Velocity);
                Vector3 her = target.transform.position;
                d = Flat(her + LeadOffset(vel, time) - me).magnitude;
                reach = Lookup(k, d, out float tof, out _, out _) && d <= range[k] * 0.95f;
                to = Flat(her + LeadOffset(vel, time + tof) - me - Dir(cur + turned) * (Mathf.Max(helm.Speed, 0f) * tof));
                return Mathf.DeltaAngle(Heading(Flat(cannons.FireLine(gun))) + turned, Heading(to));
            }
            float off = Off(u, turn, out float dist, out Vector3 line, out bool inReach);
            if (!inReach) return 0f;
            Vector3 bow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
            bow = Quaternion.AngleAxis(Mathf.Clamp(enemyYaw * u, -90f, 90f), Vector3.up) * bow;
            float sinA = Mathf.Abs(Vector3.Cross(bow, line.normalized).y);
            // The share of the battery that bears: its guns stand along the side, so she leaves their arcs one by one
            float battery = Mathf.Atan2((team.Hull != null ? team.Hull.Length : 40f) * 0.33f, dist) * Mathf.Rad2Deg, arc = cannons.TraverseLimit;
            if (target.Hull != null) arc += Mathf.Atan2(target.Hull.Length * 0.25f * sinA, dist) * Mathf.Rad2Deg;
            float share = Mathf.Clamp01((arc + battery - Mathf.Abs(off)) / Mathf.Max(2f * battery, 0.1f));
            if (share <= 0f) return 0f;
            float b = cannons.Bloom(side);
            if (u > 0f)
            {
                float rate = Mathf.Max(Mathf.Abs(Mathf.DeltaAngle(Off(0f, 0f, out _, out _, out _), off)) / u, 0.1f);
                b = cannons.BloomAfterTurn(side, rate * u, rate);
            }
            return HitChance(k, a, dist, sinA, cannons.SpreadScaleAt(b)) * share;
        }

        /// <summary>To hold a turn for a broadside: nothing on this heading for the next seconds, and he is neither ramming, dodging nor running.</summary>
        bool HoldIsSafe()
        {
            if (mode == Mode.Ram || mode == Mode.Retreat || mode == Mode.Evade || mode == Mode.Struck || mode == Mode.Idle) return false;
            if (target == null || !target.Fighting || Time.time < offGroundUntil) return false;
            Vector3 dir = helm.Bow;
            float speed = Mathf.Max(helm.Speed, 1f);
            return ShoreRisk(dir, speed, out _) < 0.2f && CollisionRisk(dir, speed) <= 0.5f;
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

        /// <summary>The side's guns that bear on the point, by the last ScanSide (-arenaVerify: compared with every gun read afresh).</summary>
        int Bearing(Broadside side, Vector3 point, out int firable, float slack = ShipCannons.BearSlack)
        {
            int n = cannons.BearingScanned(point, out firable, slack);
            if (VerifySweep)
            {
                CheckPlan("guns that bear", n, cannons.BearingGuns(side, point, out int can, slack));
                CheckPlan("guns that can fire", firable, can);
            }
            return n;
        }

        static float[] gunAlong;   // MiddleGun's: each gun's place along the ship
        /// <summary>The live gun nearest the middle of a side (no allocation). -arenaVerify: its distance from the middle against
        /// the one found afresh (two guns as near as each other, on two decks, are one answer: to a centimetre).</summary>
        Cannon MiddleGun(Broadside side)
        {
            var gun = cannons.MiddleGun(side);
            if (VerifySweep)
            {
                var old = MiddleGunAfresh(side, out float mid);
                float Off(Cannon c) => c == null ? -1f : Mathf.Abs(Vector3.Dot(c.pivot.position, transform.forward) - mid);
                CheckPlan("middle gun", Mathf.Abs(Off(gun) - Off(old)) < 0.01f ? 1f : 0f, 1f);
            }
            return gun;
        }

        Cannon MiddleGunAfresh(Broadside side, out float mid)
        {
            mid = 0f;
            Vector3 fwd = transform.forward;
            float lo = float.MaxValue, hi = float.MinValue;
            if (gunAlong == null || gunAlong.Length < cannons.cannons.Length) gunAlong = new float[cannons.cannons.Length];
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                gunAlong[i] = float.NaN;
                if (c.side != side || c.pivot == null || !cannons.CanFire(i)) continue;
                float f = gunAlong[i] = Vector3.Dot(c.pivot.position, fwd);
                lo = Mathf.Min(lo, f); hi = Mathf.Max(hi, f);
            }
            if (lo > hi) return null;
            mid = 0.5f * (lo + hi);
            float bestD = float.MaxValue;
            Cannon best = null;
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                if (float.IsNaN(gunAlong[i])) continue;
                float d = Mathf.Abs(gunAlong[i] - mid);
                if (d < bestD) { bestD = d; best = cannons.cannons[i]; }
            }
            return best;
        }

        /// <summary>The side of a ship whose guns point most toward a point.</summary>
        Broadside SideFacing(ShipCannons c, Vector3 point)
        {
            var side = c.SideFacing(point);
            if (VerifySweep) CheckPlan("side facing", (int)side, (int)SideFacingAfresh(c, point));
            return side;
        }

        static Broadside SideFacingAfresh(ShipCannons c, Vector3 point)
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

        // ---- His throws (issue 96, M20.12): off — plain UnityEngine.Random, as before; on (the arena's roll seed) — each
        // roll site its own stream of (his side, source, site), so one throw more or less elsewhere shifts nothing here.

        /// <summary>The ship as the battle's numbers know her: her side (0 / 1 on the arena), never an instance id.</summary>
        int RngShip => team != null ? team.team : 0;

        /// <summary>[0, 1) of one roll site's stream.</summary>
        float Roll(BattleRng.Src src, int site) => BattleRng.Value(RngShip, src, site);

        float RollRange(BattleRng.Src src, float min, float max, int site) => BattleRng.Range(RngShip, src, min, max, site);

        /// <summary>A 15-85% character roll (and Decide's): the k-th roll of this decision gets the same u in two runs.</summary>
        float RollDecision(int site) => BattleRng.Decision(RngShip, site);

        /// <summary>A standard normal number of one site's stream (off: two Random.value, exactly as the old static Gauss).</summary>
        float Gauss(BattleRng.Src src, int site) => BattleRng.Gauss(RngShip, src, site);

        // The roll sites' keys (part of the number's key: rename one and its numbers change)
        static readonly int KProbe = BattleRng.Key("decide: probe?"), KProbeCoin = BattleRng.Key("decide: probe coin"),
            KThink = BattleRng.Key("think jitter"), KTrim = BattleRng.Key("trim sloppy"), KRigExploit = BattleRng.Key("rig exploit"),
            KWindBias = BattleRng.Key("wind bias"), KHerReload = BattleRng.Key("her reload seen"),
            KMoodTime = BattleRng.Key("mood time"), KMoodBroadside = BattleRng.Key("mood broadside"),
            KMoodRake = BattleRng.Key("mood rake"), KMoodRange = BattleRng.Key("mood range"),
            KChasePress = BattleRng.Key("chase press"), KReEngage = BattleRng.Key("re-engage"),
            KFireDelay = BattleRng.Key("fire delay"), KAmmoProbe = BattleRng.Key("ammo probe?"), KAmmoProbeNth = BattleRng.Key("ammo probe pick"),
            KAmmoDraw = BattleRng.Key("ammo draw"), KGrapeNear = BattleRng.Key("grape near"), KOpenFirst = BattleRng.Key("open first"),
            KHoldTillIn = BattleRng.Key("hold till in"), KStallChain = BattleRng.Key("stall: chain"), KStallSettle = BattleRng.Key("stall: settle"),
            KShoreLapse = BattleRng.Key("shore lapse"), KShoreLapseTime = BattleRng.Key("shore lapse time"),
            KAimX = BattleRng.Key("aim noise x"), KAimY = BattleRng.Key("aim noise y"), KLead = BattleRng.Key("lead noise"),
            KAimWear = BattleRng.Key("aim at wear"), KRigHunt = BattleRng.Key("fix: hunt her rig"), KRunRoll = BattleRng.Key("fix: run by character"),
            KVengeRoll = BattleRng.Key("fix: venge roll"), KSettleOut = BattleRng.Key("fix: settle outgunned"),
            KWorth = BattleRng.Key("fix: a better shot later");

        void DrawDebug()
        {
            Vector3 up = Vector3.up * 6f, pos = transform.position + up;
            if (hasHeading) Debug.DrawLine(pos, pos + Dir(desiredHeading) * 120f, Color.yellow);
            if (hasGoal) Debug.DrawLine(pos, Flat(goal) + up, Color.cyan);
            if (target != null) Debug.DrawLine(pos, target.transform.position + up, new Color(1f, 0.3f, 0.2f));
        }

        Mode lineMode;
        AmmoKind lineAmmo;
        ShipTeam lineTarget;
        int lineRange;
        string line;
        UnityEngine.UIElements.Label lineLabel;   // #293: the line, an element of the HUD (UI Toolkit)

        /// <summary>The bot's line under her panel, or that she has struck — for the ship in focus only (ShipsHud, every frame after the camera).</summary>
        public void UpdateHud(Camera cam)
        {
            bool struck = mode == Mode.Struck;
            // #293: only for the ship in focus (the user 2026-12-21: no texts over the ships not in focus), under her panel
            bool shown = cam != null && (damage == null || damage.InFocus) && (struck || (showDebug && !passive));
            float x = 0f, y = 0f;
            if (shown)
            {
                // Under the ship's status panel, if it is shown (the picked enemy's is in the lower-right corner, #220)
                if (damage != null && !float.IsNaN(damage.StatusBottom)) { x = damage.StatusCenterX; y = damage.StatusBottom + 2f; }
                else
                {
                    Vector3 sp = cam.WorldToScreenPoint(transform.position - Vector3.up * 3f);
                    if (sp.z <= 0f) shown = false;
                    x = sp.x; y = Screen.height - sp.y;
                }
            }
            if (lineLabel == null)
            {
                if (!shown) return;
                lineLabel = SailingGame.UI.Toolkit.Ui.Text(SailingGame.UI.Toolkit.HudRoot.Layer(SailingGame.UI.Toolkit.HudLayer.Ships), 13, false, TextAnchor.UpperCenter, "Bot line " + name);
                if (lineLabel == null) return;
            }
            SailingGame.UI.Toolkit.Ui.Show(lineLabel, shown);
            if (!shown) return;
            if (struck)
            {
                SailingGame.UI.Toolkit.Ui.Place(lineLabel, new Rect(x - 150f, y, 300f, 26f));
                SailingGame.UI.Toolkit.Ui.Size(lineLabel, 18);
                lineLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
                SailingGame.UI.Toolkit.Ui.Set(lineLabel, "STRUCK HER COLOURS", new Color(1f, 0.85f, 0.4f));
                return;
            }
            int range = target != null ? Mathf.RoundToInt(Flat(target.transform.position - transform.position).magnitude) : -1;
            if (line == null || mode != lineMode || ammo != lineAmmo || target != lineTarget || range != lineRange)
            {
                lineMode = mode; lineAmmo = ammo; lineTarget = target; lineRange = range;
                line = $"{mode} · {ammo}" + (target != null ? $" → {target.name} {range} m" : "");
            }
            SailingGame.UI.Toolkit.Ui.Place(lineLabel, new Rect(x - 200f, y, 400f, 22f));
            SailingGame.UI.Toolkit.Ui.Size(lineLabel, 13);
            lineLabel.style.unityFontStyleAndWeight = FontStyle.Normal;
            SailingGame.UI.Toolkit.Ui.Set(lineLabel, line, new Color(1f, 1f, 1f, 0.85f));
        }

        void HideHud() { if (lineLabel != null) SailingGame.UI.Toolkit.Ui.Show(lineLabel, false); }

        void OnDestroy() { if (lineLabel != null) { lineLabel.RemoveFromHierarchy(); lineLabel = null; } }
    }
}
