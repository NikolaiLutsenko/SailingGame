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
        public enum Mode { Idle, Approach, Broadside, Rake, Evade, Retreat, Struck }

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

        [Header("Turn to fire")]
        [Tooltip("A loaded side whose guns miss her by up to this many degrees: put the helm over, fire, then back to the course")]
        public float maxFireTurn = 50f;
        [Tooltip("Never turns to fire closer to the wind than this, degrees (she would lose her way)")]
        public float fireNoGo = 40f;
        [Tooltip("Starts the turn this many seconds before the side is reloaded")]
        public float fireTurnEarly = 2f;

        [Header("Debug")]
        [Tooltip("Lines in the Scene view (and the Game view with Gizmos on): heading (yellow), goal (cyan), target (red); a label under the ship")]
        public bool showDebug = true;
        public bool log = true;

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
        readonly Dictionary<ShipTeam, float> mastTops = new Dictionary<ShipTeam, float>();
        int fireTurnSide = -1;                       // the side being brought to bear, -1 = none
        float fireTurnUntil;                         // give up the turn after this
        readonly float[] fireTurnBlocked = new float[2];   // after giving up: not this side again until then
        readonly string[] noShot = { "", "" };                // why each side did not fire last time it looked (for the log)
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

        void OnEnable() { if (!All.Contains(this)) All.Add(this); }
        void OnDisable() => All.Remove(this);

        void Start()
        {
            if (log) Debug.Log($"[AI] {name}: under AI command ({(passive ? "passive" : difficulty.name)}, team {team.team})");
        }

        /// <summary>Forget everything (a new battle).</summary>
        public void ResetBrain()
        {
            mode = Mode.Idle;
            target = null;
            team.Struck = false;
            nextThink = nextNav = 0f;
            hasHeading = false;
            goodSince[0] = goodSince[1] = -1f;
            noiseRolled[0] = noiseRolled[1] = false;
            rangeTime = float.NegativeInfinity;
            mastTops.Clear();
            fireTurnSide = -1;
            fireTurnBlocked[0] = fireTurnBlocked[1] = 0f;
            ammo = pendingAmmo = AmmoKind.Round;
            helm.SelectAmmo(AmmoKind.Round);
            loggedSail = -1f;
        }

        void Update()
        {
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
                    SetMode(Mode.Struck, "foundering");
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
                SetMode(Mode.Idle, "repaired");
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
                SetMode(Mode.Idle, "no enemy");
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
            float engage = range[(int)AmmoKind.Round] * 0.85f;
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
            float uEvade = difficulty.evades * EvadeNeed(dist);
            float uRetreat = difficulty.retreats && (hurt || stillHurt) ? 1.2f : 0f;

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
            SetMode(best, $"{target.name} {dist:F0} m");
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
                }
                if (Time.time - fireNoticed >= fireDelay && crewOrders.StartJob(CrewDuty.Fire)) { fireNoticed = -1f; return; }
            }
            else fireNoticed = -1f;
            bool leaking = damage != null && damage.UnderwaterHoles > 0;
            bool masts = damage != null && (damage.MastRepairNeeded(crewOrders.mastRepairTo) > 0.3f || damage.FallenMasts > 0);
            // More holes than the carpenters can handle: the water only gains, so all hands once it starts to tell
            bool overwhelmed = damage != null && damage.NeedsAllHands && flood > 0.08f;
            if ((leaking && (overwhelmed || flood > 0.5f || (flood > 0.2f && mode == Mode.Retreat))) || (masts && mode == Mode.Retreat))
                crewOrders.StartJob(CrewDuty.Leaks);
        }

        float fireNoticed = -1f, fireDelay;

        void SetMode(Mode m, string why)
        {
            if (m == mode) return;
            if (log) Debug.Log($"[AI] {name}: {mode} → {m} ({why})");
            mode = m;
        }

        void Strike(float crew, float flood, float power)
        {
            mode = Mode.Struck;
            team.Struck = true;
            helm.HelmOrder = 0f;
            helm.SailOrder = 0f;
            Debug.Log($"[AI] {name}: STRIKES HER COLOURS (crew {crew * 100f:F0}%, flooding {flood * 100f:F0}%, rig {power * 100f:F0}%)");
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
            if (best != target && log && best != null) Debug.Log($"[AI] {name}: target → {best.name}");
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
                var d = target.Damage;
                float tCrew = d.Crew / (float)Mathf.Max(1, d.crewMax);
                float tPower = d.SailPower;
                float grapeIn = range[(int)AmmoKind.Grape] * (ammo == AmmoKind.Grape ? 0.95f : 0.8f);
                float chainIn = range[(int)AmmoKind.Chain] * (ammo == AmmoKind.Chain ? 0.95f : 0.85f);
                float rigStrong = ammo == AmmoKind.Chain ? 0.45f : 0.6f;
                if (d.Flooding > 0.35f || tPower < 0.3f) want = AmmoKind.Round;                          // finish her
                else if (dist < grapeIn && tCrew > 0.25f) want = AmmoKind.Grape;                          // sweep the deck
                else if (dist < chainIn && tPower > rigStrong) want = AmmoKind.Chain;                     // stop her
            }
            if (want == ammo) { pendingAmmo = want; return; }
            if (want != pendingAmmo) { pendingAmmo = want; pendingSince = Time.time; }
            bool bothReloading = cannons != null && !cannons.IsReady(Broadside.Port) && !cannons.IsReady(Broadside.Starboard);
            if (!bothReloading && Time.time - pendingSince < 3f) return;
            if (log) Debug.Log($"[AI] {name}: load {want} ({dist:F0} m)");
            ammo = want;
            helm.SelectAmmo(want);
        }

        /// <summary>The distance to fight at with a kind of shot, m.</summary>
        float IdealRange(AmmoKind k) => k switch
        {
            AmmoKind.Grape => range[(int)AmmoKind.Grape] * 0.6f,
            AmmoKind.Chain => range[(int)AmmoKind.Chain] * 0.55f,
            _ => Mathf.Clamp(range[(int)AmmoKind.Round] * 0.45f, 120f, 260f),
        };

        void UpdateRanges()
        {
            if (cannons == null || Time.time - rangeTime < 2f) return;
            rangeTime = Time.time;
            Cannon any = null;
            for (int i = 0; i < cannons.cannons.Length && any == null; i++)
                if (cannons.cannons[i].pivot != null && cannons.CanFire(i)) any = cannons.cannons[i];
            if (any == null) return;
            for (int k = 0; k < 3 && k < cannons.ammoTypes.Length; k++)
            {
                var a = cannons.Ammo(k);
                if (a != null) range[k] = cannons.RangeAt(any, a, cannons.ElevationLimits(a).y, 0f, 0f);
            }
        }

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
                case Mode.Retreat:
                {
                    Vector3 away = Flat(wind.DirectionVector).normalized + (dist > 1f ? -to / dist : Vector3.zero);
                    goal = pos + (away.sqrMagnitude > 1e-4f ? away.normalized : helm.Bow) * 1000f;
                    hasGoal = true;
                    break;
                }
            }
            desiredHeading = ChooseHeading(wind);
            hasHeading = true;
            bool fighting = mode == Mode.Approach || mode == Mode.Broadside || mode == Mode.Rake;
            if (fighting && TurnToFire(wind, dist, out float fireHeading)) desiredHeading = fireHeading;
            else if (fireTurnSide >= 0) fireTurnSide = -1;
            if (mode == Mode.Broadside || (mode == Mode.Rake && !hasGoal)) sailOrder = KeepAbeamSail(wind, to, dist);
            // A big turn in the fight: take in sail while she still carries her way — she turns tighter and faster
            if (mode != Mode.Retreat && dist < range[(int)AmmoKind.Round] * 1.1f &&
                Mathf.Abs(Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading)) > 70f)
                sailOrder = Mathf.Min(sailOrder, 0.45f);
            if (log && Mathf.Abs(sailOrder - loggedSail) > 0.2f)
            {
                Debug.Log($"[AI] {name}: sail {sailOrder * 100f:F0}% ({mode})");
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
            return Mathf.Clamp(Mathf.Round(want / full / 0.05f) * 0.05f, 0.3f, 1f);
        }

        /// <summary>
        /// Turn to fire: a side that is loaded (or nearly) with her in its reach, but not in its arc (the guns only
        /// traverse a few degrees): the heading that brings that side's middle gun to bear on where she will be when the
        /// balls arrive. The smaller turn wins; the side being brought round is kept unless the other is clearly
        /// nearer. Not into the wind, not into another ship. Gives up after a while (then leaves that side alone a few
        /// seconds); once the side has fired the tactic's own heading takes over again — back to the course.
        /// </summary>
        bool TurnToFire(WindSystem wind, float dist, out float heading)
        {
            heading = 0f;
            if (cannons == null || target == null || !target.Fighting) return false;
            if (fireTurnSide >= 0 && Time.time > fireTurnUntil)
            {
                if (log)
                {
                    float off = hasHeading ? Mathf.DeltaAngle(Heading(helm.Bow), desiredHeading) : 0f;
                    string why = noShot[fireTurnSide].Length > 0 ? noShot[fireTurnSide] : "side not loaded yet";
                    Debug.Log($"[AI] {name}: turn to fire {(Broadside)fireTurnSide} — gave up (heading off {off:F0}°, " +
                              $"turning {rb.angularVelocity.y * Mathf.Rad2Deg:F1}°/s, speed {helm.Speed:F1} m/s; last check: {why})");
                }
                fireTurnBlocked[fireTurnSide] = Time.time + 5f;
                fireTurnSide = -1;
            }
            float cur = Heading(helm.Bow);
            int bestSide = -1;
            float bestScore = float.MaxValue, bestH = 0f, bestTurn = 0f;
            for (int s = 0; s < 2; s++)
            {
                var side = (Broadside)s;
                if (Time.time < fireTurnBlocked[s] || cannons.FirableCount(side) == 0 || cannons.ReloadRemaining(side) > fireTurnEarly) continue;
                var gun = MiddleGun(side);
                if (gun == null) continue;
                var a = cannons.LoadedAmmo(side);
                if (dist > range[(int)a.kind] * 0.9f || dist < 20f) continue;
                float tof = dist / Mathf.Max(a.muzzleSpeed, 1f) * 1.15f;
                Vector3 aim = Flat(target.transform.position + target.Velocity * (tof * difficulty.leadAccuracy) - gun.MuzzlePosition);
                float offset = Mathf.DeltaAngle(cur, Heading(Flat(cannons.FireLine(gun))));   // where this side points, from the bow
                float h = Heading(aim) - offset;
                float turn = Mathf.Abs(Mathf.DeltaAngle(cur, h));
                if (turn > maxFireTurn + (s == fireTurnSide ? 15f : 0f)) continue;
                Vector3 dir = Dir(h);
                if (wind.TrueWindAngle(dir) < fireNoGo) continue;
                if (CollisionRisk(dir, Mathf.Max(helm.Speed, 1f)) > 0.3f) continue;
                float score = turn - (s == fireTurnSide ? 15f : 0f);
                if (score < bestScore) { bestScore = score; bestSide = s; bestH = h; bestTurn = turn; }
            }
            if (bestSide < 0)
            {
                fireTurnSide = -1;
                return false;
            }
            if (bestSide != fireTurnSide)
            {
                fireTurnSide = bestSide;
                fireTurnUntil = Time.time + 6f + bestTurn / 6f;
                if (log && bestTurn > cannons.traverseLimit)
                    Debug.Log($"[AI] {name}: turn to fire {(Broadside)bestSide} — {bestTurn:F0}° ({dist:F0} m, {cannons.LoadedAmmo((Broadside)bestSide).kind})");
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

            float best = float.NegativeInfinity, bestH = cur;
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
                score -= 0.12f * Mathf.Abs(Mathf.DeltaAngle(cur, h)) / 180f;
                if (hasHeading) score += 0.03f * Mathf.Cos(Mathf.DeltaAngle(desiredHeading, h) * Mathf.Deg2Rad);
                score -= 3f * CollisionRisk(dir, Mathf.Max(vNow, 0.5f * (vNow + v)));
                if (score > best) { best = score; bestH = h; }
            }
            return bestH;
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
            float yawRate = rb.angularVelocity.y * Mathf.Rad2Deg;
            helm.HelmOrder = Mathf.Clamp((err - yawRate * helmLead) / Mathf.Max(helmFullAt, 1f), -1f, 1f);
        }

        // ------------------------------------------------------------------ gunnery

        void Gunnery()
        {
            if (cannons == null || target == null || !target.Fighting) return;
            for (int s = 0; s < 2; s++)
            {
                var side = (Broadside)s;
                if (!cannons.IsReady(side)) { goodSince[s] = -1f; noShot[s] = "reloading"; continue; }
                var gun = MiddleGun(side);
                if (gun == null) continue;
                var a = cannons.LoadedAmmo(side);
                Vector3 point = target.transform.TransformPoint(AimLocal(a.kind));
                Vector3 muzzle = gun.MuzzlePosition;

                // Clearly out of this side's arc or reach: no ballistics this frame
                Vector3 raw = Flat(point - muzzle);
                if (raw.sqrMagnitude < 1f || raw.magnitude > range[(int)a.kind] * 1.2f ||
                    Vector3.Angle(Flat(cannons.FireLine(gun)), raw) > cannons.traverseLimit + 15f)
                {
                    noShot[s] = $"far off: {Vector3.Angle(Flat(cannons.FireLine(gun)), raw):F0}° from the guns, {raw.magnitude:F0} m";
                    goodSince[s] = -1f;
                    continue;
                }

                // Lead: where she will be when the balls arrive (two passes through the flight time)
                Vector3 vel = Flat(target.Velocity);
                Vector3 p = point;
                float tof = Flat(point - muzzle).magnitude / Mathf.Max(a.muzzleSpeed, 1f);
                for (int it = 0; it < 2; it++)
                {
                    p = point + vel * (tof * difficulty.leadAccuracy);
                    cannons.LayFor(gun, a, p, out float e, out float y);
                    float stop = Vector3.Dot(p - muzzle, cannons.FireLine(gun, y));
                    cannons.Predict(gun, a, e, 0f, y, out _, out tof, null, 0.08f, stop);
                }

                // This broadside's mistake: sideways and in range
                if (!noiseRolled[s])
                {
                    aimNoise[s] = new Vector2(Gauss() * difficulty.aimError, Gauss() * difficulty.aimError);
                    noiseRolled[s] = true;
                }
                Vector3 line = Flat(p - muzzle);
                float dist = line.magnitude;
                if (dist < 1f) continue;
                Vector3 lineDir = line / dist;
                Vector3 across = Vector3.Cross(Vector3.up, lineDir);
                p += across * (dist * Mathf.Tan(aimNoise[s].x * Mathf.Deg2Rad)) +
                     lineDir * (dist * Mathf.Tan(aimNoise[s].y * Mathf.Deg2Rad) * 4f);

                // In the guns' arc, in reach, covered by the spread, nobody of ours in the way?
                float off = Vector3.SignedAngle(Flat(cannons.FireLine(gun)), lineDir, Vector3.up);
                bool inArc = Mathf.Abs(off) <= cannons.traverseLimit + 1f;
                bool inReach = dist <= range[(int)a.kind] * 0.95f && dist > 15f;
                float spread = dist * Mathf.Tan((a.dispersion.x + a.pelletSpread) * Mathf.Deg2Rad) + 1f;
                Vector3 tBow = target.Helm != null ? target.Helm.Bow : target.transform.forward;
                float sinA = Mathf.Abs(Vector3.Cross(tBow, lineDir).y);
                float length = target.Hull != null ? target.Hull.Length : 40f;
                float coverage = Mathf.Clamp01((length * sinA + 10f * (1f - sinA)) / (2f * spread));
                bool good = inArc && inReach && coverage >= difficulty.minCoverage && LineClear(muzzle, p);

                helm.AimAt(side, p);
                if (!good)
                {
                    noShot[s] = !inArc ? $"out of arc {off:F1}° (limit {cannons.traverseLimit:F0}°)"
                              : !inReach ? $"out of reach {dist:F0} m of {range[(int)a.kind] * 0.95f:F0}"
                              : coverage < difficulty.minCoverage ? $"spread too wide (covers {coverage * 100f:F0}%)"
                              : "a friend in the way";
                    goodSince[s] = -1f;
                    continue;
                }
                noShot[s] = "waiting reaction time";
                if (goodSince[s] < 0f) goodSince[s] = Time.time;
                if (Time.time - goodSince[s] < difficulty.reactionTime) continue;
                if (helm.Fire(side))
                {
                    if (log) Debug.Log($"[AI] {name}: fires {side} ({a.kind}) at {target.name}, {dist:F0} m, flight {tof:F1} s, " +
                                       $"error {aimNoise[s].x:+0.00;-0.00}°/{aimNoise[s].y:+0.00;-0.00}°");
                    noiseRolled[s] = false;
                    goodSince[s] = -1f;
                    if (fireTurnSide == s) fireTurnSide = -1;   // fired: back to the course
                }
            }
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
