using SailingGame.Combat;
using SailingGame.Wind;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>
    /// What the ship does, by orders: helm (-1..1), sail level (0..1), shot to load, where each side aims, fire a side.
    /// Whoever commands the ship — the player's keyboard and mouse (<see cref="PlayerShipInput"/>) or the AI
    /// (<see cref="SailingGame.AI.ShipAI"/>) — gives the same orders, so every ship behaves the same.
    /// The speed comes from the wind, the polar diagram, the set sail and the damage; the rudder turns the ship.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(ShipHull))]
    public class ShipHelmControl : MonoBehaviour, IShipSteering
    {
        public SailPolar polar;

        [Header("Speed by class")]
        [Tooltip("Top speed x for a frigate (fewer guns than lineShipGuns). 2026-12-09: frigates +10%, ships of the line -10% (all used to sail alike)")]
        public float frigateSpeed = 1.1f;
        [Tooltip("Top speed x for a ship of the line (lineShipGuns guns or more)")]
        public float lineShipSpeed = 0.9f;
        [Tooltip("A ship with this many guns or more is a ship of the line (the rate system's 60+)")]
        public int lineShipGuns = 60;
        float classSpeed = -1f;

        /// <summary>Top speed x for the ship's class: frigate or ship of the line, by her guns (MECHANICS.md M2.3).</summary>
        public float ClassSpeed
        {
            get
            {
                float tune = SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Speed);
                if (classSpeed >= 0f) return classSpeed * tune;
                int guns = cannons != null ? cannons.GunCount(Broadside.Port) + cannons.GunCount(Broadside.Starboard) : 0;
                if (guns <= 0) return tune;   // the guns are not set up yet
                classSpeed = guns >= lineShipGuns ? lineShipSpeed : frigateSpeed;
                return classSpeed * tune;
            }
        }

        /// <summary>The speed this ship makes at a true wind angle with full sail and no damage (the polar x her class).</summary>
        public float PolarSpeed(float trueWindAngle, float windSpeed) => polar.TargetSpeed(trueWindAngle, windSpeed) * ClassSpeed;

        /// <summary>The same for a ship that has not woken (a prefab): the career map sails by it (MECHANICS.md M22.7).</summary>
        public float AsleepPolarSpeed(float trueWindAngle, float windSpeed)
        {
            if (polar == null) polar = SailPolar.CreateDefault();
            return polar.TargetSpeed(trueWindAngle, windSpeed) * AsleepClass * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Speed);
        }

        /// <summary>x for her class by the guns set in the prefab, as <see cref="ClassSpeed"/> has it once they are ready.</summary>
        float AsleepClass
        {
            get
            {
                var c = GetComponent<ShipCannons>();
                int guns = c != null ? c.cannons.Length : 0;
                return guns <= 0 ? 1f : guns >= lineShipGuns ? lineShipSpeed : frigateSpeed;
            }
        }

        /// <summary>
        /// The main menu's ship card (MECHANICS.md M11.8): her best speed under full sail in this wind, knots, and how
        /// fast she turns at that speed with the helm hard over, degrees a second. The battle's own numbers
        /// (<see cref="PolarSpeed"/>, <see cref="TurnRateAt"/>), undamaged; the speed without the polar's game multiplier,
        /// so it reads as a ship's knots. Works on a ship that has not woken yet (the menu's other ships).
        /// </summary>
        public void CardNumbers(float windSpeed, out float knots, out float turnRate)
        {
            var p = polar != null ? polar : SailPolar.CreateDefault();
            var h = GetComponent<ShipHull>();
            float best = 0f;
            for (float a = 0f; a <= 180f; a += 5f) best = Mathf.Max(best, p.TargetSpeed(a, windSpeed));
            best *= AsleepClass;
            knots = best / Mathf.Max(p.gameSpeedMultiplier, 0.1f) * 1.94384f;

            // Awake sizes the radius and the rate limit by her length: the same here for a ship still asleep
            float radius = turnRadius, limit = maxTurnRate;
            if (rb == null && h != null && h.Length > 1f)
            {
                if (turnRadiusInLengths > 0f) radius = h.Length * turnRadiusInLengths;
                if (referenceLength > 0f) limit *= Mathf.Min(1f, referenceLength / h.Length);
            }
            float bySpeed = Mathf.Lerp(slowTurnRadius, fastTurnRadius, Mathf.InverseLerp(slowTurnSpeed, fastTurnSpeed, best));
            float rate = Mathf.Min(Mathf.Max(best, minSteerSpeed) / Mathf.Max(radius * fullSailTurn.x * bySpeed, 1f),
                                   limit * fullSailTurn.y * Mathf.Deg2Rad);
            turnRate = rate * Mathf.Rad2Deg;
        }

        [Tooltip("Maximum push, m/s^2")]
        public float maxAcceleration = 0.9f;

        [Header("Damage to the rig")]
        [Tooltip("With every mast gone, the ship gains speed this many times slower (fewer sails, less push); in between by the rig's health")]
        [Range(0f, 1f)] public float accelerationWithNoRig = 0.25f;
        [Tooltip("With every mast gone the ship turns this many times slower: a ship turns with its sails too (headsails and " +
                 "mizzen help the rudder); in between by the rig's health")]
        [Range(0f, 1f)] public float turnWithNoRig = 0.45f;
        [Tooltip("Sails shot to rags (all of them): top speed x this; in between by how much canvas still holds the wind")]
        [Range(0f, 1f)] public float speedWithRaggedSails = 0.7f;
        [Tooltip("Sails shot to rags: turn rate x this")]
        [Range(0f, 1f)] public float turnWithRaggedSails = 0.75f;
        [Tooltip("Sails shot to rags: acceleration x this")]
        [Range(0f, 1f)] public float accelerationWithRaggedSails = 0.6f;

        /// <summary>0..1: how much of her canvas still holds the wind (shot holes; the sails of fallen masts count in the rig).</summary>
        float Canvas => sails != null ? sails.CanvasHealth : 1f;
        float Rig => damage != null ? damage.RigHealth : 1f;
        [Tooltip("With the rudder shot away she turns this many times slower (with her sails alone); in between by its health (MECHANICS.md M3.12)")]
        [Range(0f, 1f)] public float turnWithNoRudder = 0.45f;
        /// <summary>Turn rate x from the rudder's health.</summary>
        public float RudderFactor => damage != null ? Mathf.Lerp(turnWithNoRudder, 1f, damage.RudderHealth) : 1f;
        /// <summary>The helm does nothing now: the rudder jammed, or the wheel hit (M3.12).</summary>
        public bool HelmGone => damage != null && (damage.RudderJammed || damage.WheelDown);
        /// <summary>Turn rate x: fewer masts and torn sails, slower turns; a damaged rudder.</summary>
        public float DamageTurnFactor => Mathf.Lerp(turnWithNoRig, 1f, Rig) * Mathf.Lerp(turnWithRaggedSails, 1f, Canvas) * RudderFactor;
        /// <summary>Acceleration x: fewer masts and torn sails, slower to gain way.</summary>
        public float DamageAccelerationFactor => Mathf.Lerp(accelerationWithNoRig, 1f, Rig) * Mathf.Lerp(accelerationWithRaggedSails, 1f, Canvas);

        [Header("Rudder")]
        [Tooltip("Turning radius with full rudder, m (~1.5 hull lengths). Replaced at start by turnRadiusInLengths if that is > 0")]
        public float turnRadius = 60f;
        [Tooltip("Turn rate limit, degrees per second (for a ship of referenceLength; longer ships less)")]
        public float maxTurnRate = 12f;
        [Tooltip("Turning radius in hull lengths (any ship: a first-rate turns a far wider circle than a frigate); 0 = use turnRadius")]
        public float turnRadiusInLengths = 1.5f;
        [Tooltip("Hull length the turn rate limit is given for, m (the frigate's); a longer ship's limit is lower in proportion")]
        public float referenceLength = 40f;
        [Tooltip("The rudder acts as if the ship moved at least this fast, m/s. Real ships cannot steer without speed; " +
                 "a small minimum keeps the ship from getting stuck head to wind")]
        public float minSteerSpeed = 3f;
        [Tooltip("Seconds to move the rudder from centre to hard over")]
        public float rudderTime = 1.5f;
        [Tooltip("Turning radius and turn rate limit by the sail set (0 = bare poles, 1 = full sail): more canvas, wider and " +
                 "slower turn — taking sail in while still carrying way turns the ship tighter (x = radius ×, y = rate limit ×)")]
        public Vector2 noSailTurn = new Vector2(0.6f, 1.25f);
        public Vector2 fullSailTurn = new Vector2(1.3f, 0.8f);
        [Tooltip("Speed through the water at which the turning radius is the smallest (slowTurnRadius), m/s (MECHANICS.md M7.3)")]
        public float slowTurnSpeed = 3f;
        [Tooltip("Speed through the water at which the turning radius is the widest (fastTurnRadius), m/s")]
        public float fastTurnSpeed = 12f;
        [Tooltip("Turning radius x at slowTurnSpeed and below: a slow ship turns a tighter circle")]
        public float slowTurnRadius = 0.75f;
        [Tooltip("Turning radius x at fastTurnSpeed and above: a fast ship turns a wider circle (a little faster in degrees)")]
        public float fastTurnRadius = 1.6f;
        [Tooltip("How strongly the keel resists sideways drift, 1/s")]
        public float lateralDrag = 1.5f;

        Rigidbody rb;
        ShipHull hull;
        ShipSails sails;
        ShipCannons cannons;
        ShipDamage damage;
        ShipBuoyancy floats;
        float waveYaw;   // rad: her heading off the helm's from the waves (M8.14)
        ShipCrewOrders crew;
        float helmOrder;    // -1 = hard to port (left), +1 = hard to starboard (right)
        float rudder;       // where the blade actually is (follows the order at rudderTime)
        float targetSpeed;

        // ------------------------------------------------------------------ orders

        /// <summary>Helm order, -1 (hard to port, turn left) .. +1 (hard to starboard, turn right). The rudder follows it.</summary>
        public float HelmOrder
        {
            get => helmOrder;
            set => helmOrder = Mathf.Clamp(value, -1f, 1f);
        }

        /// <summary>Sail order, 0..1: the crew sets or takes in sail toward it (no ShipSails = always full sail).</summary>
        public float SailOrder
        {
            get => sails != null ? sails.Level : 1f;
            set { if (sails != null) sails.SetLevel(value); }
        }

        /// <summary>Shot to load next (it goes in after the next broadside if the guns are already loaded).</summary>
        public void SelectAmmo(AmmoKind kind)
        {
            if (cannons != null) cannons.SelectAmmo((int)kind);
        }

        /// <summary>Draw the charge of a side and load the selected shot instead (a whole reload). True if it does.</summary>
        public bool Redraw(Broadside side) => cannons != null && cannons.Redraw(side);

        /// <summary>Lay a side's guns on a point (on the water, or on a ship — then the point rides with her).</summary>
        public void AimAt(Broadside side, Vector3 point, Transform target = null)
        {
            if (cannons != null) cannons.SetAimPoint(side, point, target);
        }

        /// <summary>Fire a side (Other = both). True if any gun went off.</summary>
        /// <param name="queue">The player's order: kept if the side is a moment from loaded (ShipCannons.Fire).</param>
        public bool Fire(Broadside side, bool queue = false)
        {
            if (cannons == null) return false;
            if (side != Broadside.Other) return cannons.Fire(side, queue);
            bool port = cannons.Fire(Broadside.Port, queue);
            bool starboard = cannons.Fire(Broadside.Starboard, queue);
            return port || starboard;
        }

        // ------------------------------------------------------------------ state

        /// <summary>Rudder blade: -1 = hard to port, +1 = hard to starboard (lags behind the helm order).</summary>
        public float Rudder => rudder;
        /// <summary>Sail actually set, 0..1.</summary>
        public float SailSet => sails != null ? sails.Deployed : 1f;
        /// <summary>Speed the wind, sails and damage would give now, m/s.</summary>
        public float TargetSpeed => targetSpeed;
        /// <summary>Speed through the water along the bow, m/s (negative = going astern).</summary>
        public float Speed => rb != null ? Vector3.Dot(rb.linearVelocity, Bow) : 0f;
        public ShipSails Sails => sails;
        public ShipCannons Cannons => cannons;
        public ShipDamage Damage => damage;
        public Rigidbody Body => rb;

        /// <summary>Turning radius now, m (grows with the sail set and the speed).</summary>
        public float TurnRadius => TurnRadiusAt(Speed, SailSet);

        /// <summary>
        /// Turning radius at a speed through the water and sail set, m (MECHANICS.md M7.3): the base radius x the sail
        /// set's x (bare poles .. full sail) x the speed's x (slowTurnRadius at slowTurnSpeed .. fastTurnRadius at
        /// fastTurnSpeed). The one formula: physics, the bot's turn plans and its shore watch all use it.
        /// </summary>
        public float TurnRadiusAt(float speed, float sailSet)
        {
            float bySail = Vector2.Lerp(noSailTurn, fullSailTurn, sailSet).x;
            float bySpeed = Mathf.Lerp(slowTurnRadius, fastTurnRadius, Mathf.InverseLerp(slowTurnSpeed, fastTurnSpeed, Mathf.Abs(speed)));
            return turnRadius * bySail * bySpeed * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.TurnRadius);
        }

        /// <summary>
        /// How fast she turns now with the helm hard over, degrees per second: her speed over the turning radius, at most
        /// the turn rate limit (both by the sail set), less with water in the hold. The same numbers FixedUpdate uses.
        /// </summary>
        public float TurnRateNow => TurnRateAt(Speed, SailSet);

        float shoalSpeed = 1f, shoalTurn = 1f, shoalAt = -1f;
        /// <summary>A big ship on a shoal (ShipCollisions, MECHANICS.md M16.6): speed and turn multipliers, set every physics step she is on it.</summary>
        public void SetShoal(float speed, float turn) { shoalSpeed = speed; shoalTurn = turn; shoalAt = Time.fixedTime; }
        /// <summary>Is she on a shoal now (set within the last physics steps)?</summary>
        public bool OnShoal => Time.fixedTime - shoalAt <= 0.1f;
        public float ShoalSpeedFactor => OnShoal ? shoalSpeed : 1f;
        public float ShoalTurnFactor => OnShoal ? shoalTurn : 1f;

        float iceSpeed = 1f, iceAt = -1f;
        /// <summary>Among ice floes (ShipCollisions, MECHANICS.md M21.5): the speed multiplier, set every physics step.</summary>
        public void SetIce(float speed) { iceSpeed = speed; iceAt = Time.fixedTime; }
        public float IceSpeedFactor => Time.fixedTime - iceAt <= 0.1f ? iceSpeed : 1f;

        /// <summary>The same at another speed through the water and sail set (0..1 of the canvas): for planning a turn.</summary>
        public float TurnRateAt(float speed, float sailSet) =>
            TurnRateAt(speed, sailSet, crew != null ? crew.TurnFactor : 1f, DamageTurnFactor, ShoalTurnFactor);

        /// <summary>#255: what a plan takes from her state, read once for all its steps (every read goes over all the masts).</summary>
        public struct PlanState { public float crewTurn, damageTurn, shoalTurn, accel, drag, take; }

        public PlanState ReadPlanState()
        {
            float drag = rb != null ? rb.linearDamping : 0.4f;
            return new PlanState
            {
                crewTurn = crew != null ? crew.TurnFactor : 1f, damageTurn = DamageTurnFactor, shoalTurn = ShoalTurnFactor,
                accel = DamageAccelerationFactor, drag = drag, take = WaterTake(drag),
            };
        }

        public float TurnRateAt(float speed, float sailSet, in PlanState s) => TurnRateAt(speed, sailSet, s.crewTurn, s.damageTurn, s.shoalTurn);

        float TurnRateAt(float speed, float sailSet, float crewTurn, float damageTurn, float shoalTurnNow)
        {
            float steerSpeed = Mathf.Max(Mathf.Abs(speed), minSteerSpeed);
            Vector2 sailTurn = Vector2.Lerp(noSailTurn, fullSailTurn, sailSet);
            float rate = Mathf.Min(steerSpeed / Mathf.Max(TurnRadiusAt(speed, sailSet), 1f), maxTurnRate * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.TurnRate) * sailTurn.y * Mathf.Deg2Rad) *
                         crewTurn * damageTurn * shoalTurnNow;
            return rate * Mathf.Rad2Deg;
        }

        /// <summary>Where the bow points, level.</summary>
        public Vector3 Bow
        {
            get
            {
                Vector3 bow = transform.forward * (hull != null ? hull.bowSign : 1f);
                bow.y = 0f;
                return bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
            }
        }

        void OnDestroy() => World.SceneZero.Moved -= Carry;

        void Awake()
        {
            World.SceneZero.Moved += Carry;
            rb = GetComponent<Rigidbody>();
            hull = GetComponent<ShipHull>();
            sails = GetComponent<ShipSails>();
            cannons = GetComponent<ShipCannons>();
            damage = GetComponent<ShipDamage>();
            crew = GetComponent<ShipCrewOrders>();
            floats = GetComponent<ShipBuoyancy>();
            if (polar == null) polar = SailPolar.CreateDefault();
            // A bigger ship turns a wider circle and, at most, more slowly
            if (hull != null && hull.Length > 1f)
            {
                if (turnRadiusInLengths > 0f) turnRadius = hull.Length * turnRadiusInLengths;
                if (referenceLength > 0f) maxTurnRate *= Mathf.Min(1f, referenceLength / hull.Length);
            }
        }

        [Header("Heel from the wind (MECHANICS.md M7.5)")]
        [Tooltip("Heel under full sail, the wind 10 m/s on the beam, degrees: a frigate (≤ 42 m) .. a ship of the line (≥ 57 m)")]
        public Vector2 windHeelAtBeam = new Vector2(5.5f, 3.5f);
        [Tooltip("Never more heel from the wind than this, degrees")]
        public float windHeelMax = 8f;

        /// <summary>The heel the wind gives now, degrees (+ = to starboard).</summary>
        public float WindHeel { get; private set; }
        ShipMasts mastsForHeel;

        /// <summary>
        /// The wind on the sails heels her to leeward (M7.5): a torque about the keel equal to the hull's righting
        /// stiffness times the heel asked, so she settles about there (waves and water in the hold on top).
        /// </summary>
        void ApplyWindHeel(WindSystem wind, Vector3 bow)
        {
            WindHeel = 0f;
            if (wind == null || hull == null) return;
            if (mastsForHeel == null) mastsForHeel = GetComponent<ShipMasts>();
            if (mastsForHeel == null || mastsForHeel.RollStiffness <= 0f) return;
            float signed = wind.SignedTrueWindAngle(bow);
            float cls = Mathf.Lerp(windHeelAtBeam.x, windHeelAtBeam.y, Mathf.InverseLerp(42f, 57f, hull.Length));
            float w = wind.Speed / 10f;
            float heel = cls * SailSet * (damage != null ? damage.SailPower : 1f) * Mathf.Sin(Mathf.Abs(signed) * Mathf.Deg2Rad) * w * w;
            heel = Mathf.Min(heel, windHeelMax);
            WindHeel = signed > 0f ? -heel : heel;   // wind from starboard: she heels to port
            // + about the bow lifts the starboard side
            rb.AddTorque(bow * (mastsForHeel.RollStiffness * Mathf.Sign(signed) * heel * Mathf.Deg2Rad), ForceMode.Force);
        }

        void FixedUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("HelmControl");
            var wind = WindSystem.Instance;
            Vector3 bow = Bow;
            ApplyWindHeel(wind, bow);
            float speed = Vector3.Dot(rb.linearVelocity, bow);
            targetSpeed = wind != null ? PolarSpeed(wind.TrueWindAngle(bow), wind.Speed) * SailSet * (damage != null ? damage.SailPower : 1f) *
                          Mathf.Lerp(speedWithRaggedSails, 1f, Canvas) *
                          (sails != null ? sails.TrimFactor : 1f) *   // yards braced where the wind wants them (M7.6)
                          (crew != null ? crew.SpeedFactor : 1f) * ShoalSpeedFactor * IceSpeedFactor : 0f;

            // --- Keel: kills sideways drift, so after a turn the ship goes where the bow points
            // #164 (M8.13): against her speed through the water — less the waves' own flow under her (was: the world)
            Vector3 through = rb.linearVelocity - (floats != null ? floats.WaterFlow : Vector3.zero);
            Vector3 side = Vector3.Cross(Vector3.up, bow);
            float sideSpeed = Vector3.Dot(through, side);
            rb.AddForce(-side * (sideSpeed * LateralDrag), ForceMode.Acceleration);

            // --- Rudder: moves gradually; the turn rate grows with the speed through the water
            float rudderStep = Time.fixedDeltaTime / Mathf.Max(RudderTime, 0.05f);
            // The rudder jammed or the wheel shot away: it stays where it was (M3.12)
            if (!HelmGone) rudder = Mathf.MoveTowards(rudder, helmOrder, rudderStep);
            // Turn rate = speed / radius, the radius wider at speed (M7.3): the same formula the bot plans with
            float turnRate = TurnRateAt(speed, SailSet) * Mathf.Deg2Rad;
            // Only a ship clearly going astern steers reversed (stopped head to wind it still answers the helm, slowly)
            bool refloating = Refloating;
            float desiredYawRate = refloating ? RefloatYawRate(bow) : rudder * turnRate * (speed < -0.5f ? -1f : 1f) + WaveYawRate();
            float yawRate = rb.angularVelocity.y;
            // M8.9: the swing closes on the asked rate at YawGain 1/s, its change at most YawAccelMax rad/s² (both
            // × RealSea.YawScale for a short hull); the water's resistance (angular damping) on the swing she has is paid
            // back on top, so the rate asked is the rate reached. Before 2026-12-13: gain 1.5 1/s, at most 0.08 rad/s²
            float yawAccel = Mathf.Clamp((desiredYawRate - yawRate) * YawGain, -YawAccelMax, YawAccelMax) + yawRate * rb.angularDamping;
            rb.AddTorque(Vector3.up * yawAccel, ForceMode.Acceleration);

            if (refloating)
            {
                // The sails do not drive her while the crew hauls her off (M16.7)
                targetSpeed = 0f;
                float over = Vector3.Dot(rb.linearVelocity, bow);
                rb.AddForce(bow * (WaterTake(rb.linearDamping) * over + Mathf.Clamp(RefloatWay(bow) - over, -RefloatAccel, RefloatAccel)), ForceMode.Acceleration);
                return;
            }

            float target = Mathf.Max(targetSpeed, 0f);
            // Her way is kept through the water (M8.13): over the ground it breathes with the waves' flow
            float way = Vector3.Dot(through, bow);
            if (target <= 0f && way <= 0f) return;
            // The water's drag on her way (rb.linearDamping, taken off after the push in a physics step) is paid back, and
            // her way changes by WayRate: what the sails and the water would make of it, slower — the hull carries its way
            // (M7.7). At the target the push is the drag at the target, as before: the same top speed
            float damp = rb.linearDamping;
            bool carry = !Touching && ShoalSpeedFactor >= 1f && IceSpeedFactor >= 1f;   // ground, ships, ice stop her as they did
            float accel = Mathf.Max(0f, WaterTake(damp) * way + WayRate(way, target, damp, carry));
            rb.AddForce(bow * accel, ForceMode.Acceleration);
        }

        /// <summary>
        /// #164 (M8.14): the waves turn her a little — the water's turn under her (ShipBuoyancy.WaterYawRate) builds an
        /// offset off the helm's heading that drifts back over RealSea.WaveYawBack s, at most RealSea.WaveYawMax degrees,
        /// changing at most RealSea.WaveYawRateMax degrees a second (the guns' aim stays steady). Returns the offset's
        /// rate, rad/s, added to the turn the helm asks for.
        /// </summary>
        float WaveYawRate()
        {
            float dt = Time.fixedDeltaTime;
            float turn = floats != null ? floats.WaterYawRate * SailingGame.Ocean.SeaTune.WaveYaw : 0f;
            if (dt <= 0f || (turn == 0f && waveYaw == 0f)) return 0f;
            const float D = Mathf.Deg2Rad;
            float next = waveYaw + (turn - waveYaw / SailingGame.Core.RealSea.WaveYawBack) * dt;
            next = Mathf.Clamp(next, -SailingGame.Core.RealSea.WaveYawMax * D, SailingGame.Core.RealSea.WaveYawMax * D);
            float rate = Mathf.Clamp((next - waveYaw) / dt, -SailingGame.Core.RealSea.WaveYawRateMax * D, SailingGame.Core.RealSea.WaveYawRateMax * D);
            waveYaw += rate * dt;
            return rate;
        }

        /// <summary>Her heading off the helm's from the waves now, degrees (M8.14).</summary>
        public float WaveYawDegrees => waveYaw * Mathf.Rad2Deg;

        /// <summary>
        /// 2026-12-13 (the user: "add inertia to the ship when sails are set / taken in", M7.7): gaining way she is this many
        /// times slower than the sails' push alone made her (0 → 90% of 10 m/s: 3.5 → 5.9 s; × 1.7, and since the same day's
        /// M8.9 × 5: 17.4 s)...
        /// </summary>
        public const float GainSlower = SailingGame.Core.RealSea.GainSlower;
        /// <summary>...and losing it, with the sails taken in, this many times slower than the water's drag alone (10 → 5 m/s:
        /// 1.7 → 3.5 s at × 2; M8.9 × 6: 10.4 s).</summary>
        public const float CoastSlower = SailingGame.Core.RealSea.CoastSlower;

        /// <summary>
        /// How fast her way through the water changes, m/s² (+ gaining), at <paramref name="speed"/> toward
        /// <paramref name="target"/> (the speed the wind and her sail set give): the sails' push (the water's drag at the
        /// target + up to maxAcceleration toward it, less with a wrecked rig) less the water's drag at her speed, slowed by
        /// the hull's way (GainSlower / CoastSlower; not going astern, nor with <paramref name="carry"/> false). The same
        /// numbers FixedUpdate uses: for planning (the bot's turn and way models).
        /// </summary>
        public float WayRate(float speed, float target, float drag, bool carry = true) =>
            WayRate(speed, target, drag, DamageAccelerationFactor, WaterTake(drag), carry);

        /// <summary>The same for a plan's steps (#255).</summary>
        public float WayRate(float speed, float target, in PlanState s) => WayRate(speed, target, s.drag, s.accel, s.take, true);

        float WayRate(float speed, float target, float drag, float accelFactor, float take, bool carry)
        {
            target = Mathf.Max(target, 0f);
            float gain = maxAcceleration * accelFactor;   // slowing down is the water's work: not less with a wrecked rig
            float extra = Mathf.Clamp((target - speed) * 0.5f, -maxAcceleration, gain);
            // The push (as before 2026-12-13) against the drag a physics step really takes: zero at her old top speed
            float net = (target > 0f ? Mathf.Max(0f, target * drag + extra) : 0f) - take * speed;
            if (speed <= 0f) return net;
            float tune = SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Acceleration);
            if (net > 0f) return net * tune / GainSlower;
            return carry ? net * tune / CoastSlower : net;
        }

        // ------------------------------------------------------------------ hauled off the ground (MECHANICS.md M16.7, #317)

        const float AgroundNear = 4f;         // m from where she last touched: still aground (the ground nudges her clear of it)
        const float AgroundSpeed = 1.5f;      // m/s: faster she is not stuck, only grazing by
        const float RefloatLengths = 0.9f;    // how far she is hauled off, hull lengths
        const float RefloatHaulShare = 0.6f;  // this part of the job she is hauled off, the rest she turns
        const float RefloatMaxWay = 2f;       // m/s
        const float RefloatAccel = 0.5f;      // m/s²

        bool touched;
        Vector3 touchedAt, touchPoint;        // where she was, and the point of her bottom on the ground
        Vector3 refloatTo;                    // level, to the deep water
        float refloatSign, refloatGone;       // −1 astern, +1 ahead (her stern is aground); m gone so far
        bool refloatTurning;                  // hauled off: refloatTo is now where her bow goes, her side to the shore

        /// <summary>Her bottom is on land (ShipCollisions, each physics step she touches it).</summary>
        void Carry(Vector3 by) { touchedAt += by; touchPoint += by; }   // the scene's zero has moved
        public void SetAground(Vector3 point) { touched = true; touchedAt = rb.position; touchPoint = point; }

        /// <summary>She lies where she struck land and makes no way.</summary>
        public bool Aground
        {
            get
            {
                if (!touched || rb == null) return false;
                Vector3 d = rb.position - touchedAt, v = rb.linearVelocity;
                d.y = v.y = 0f;
                return d.sqrMagnitude < AgroundNear * AgroundNear && v.sqrMagnitude < AgroundSpeed * AgroundSpeed;
            }
        }

        bool Refloating => crew != null && crew.Duty == CrewDuty.Refloat;
        /// <summary>The last part of hauling her off: she turns her side to the shore.</summary>
        public bool RefloatTurning => Refloating && refloatTurning;

        Vector3 Middle => hull != null ? transform.TransformPoint(new Vector3(hull.centerX, hull.waterlineY, (hull.zMin + hull.zMax) * 0.5f)) : transform.position;

        /// <summary>The crew begins to haul her off (ShipCrewOrders): where the deep water is, and by which end she goes there.</summary>
        public void BeginRefloat()
        {
            Vector3 bow = Bow;
            refloatGone = 0f;
            refloatTurning = false;
            refloatTo = DeepWater();
            // The end that looks to the deep water; lying along the shore — the one that is not aground
            float to = Vector3.Dot(bow, refloatTo);
            refloatSign = Mathf.Abs(to) > 0.5f ? Mathf.Sign(to) : Vector3.Dot(touchPoint - Middle, bow) >= 0f ? -1f : 1f;
        }

        /// <summary>Time left to haul her off before she turns, s (ahead she does not turn: her bow looks out already).</summary>
        float RefloatHaulLeft => crew.JobTime * (refloatSign < 0f ? RefloatHaulShare : 1f) - crew.JobElapsed;

        /// <summary>The way she should make over the ground now, m/s (− astern): the distance left in the time left, less
        /// while that end of her is not round to the deep water yet.</summary>
        float RefloatWay(Vector3 bow)
        {
            if (refloatTurning) return 0f;
            refloatGone += Mathf.Max(0f, Vector3.Dot(rb.linearVelocity, bow) * refloatSign) * Time.fixedDeltaTime;
            float left = RefloatLengths * HullLength - refloatGone, time = RefloatHaulLeft;
            if (refloatSign < 0f && (left <= 0f || time <= 0f))
            {
                refloatTurning = true;
                refloatTo = OpenSide(bow);
                return 0f;
            }
            float round = Mathf.Clamp01(Vector3.Dot(bow * refloatSign, refloatTo));
            return refloatSign * round * Mathf.Clamp(left / Mathf.Max(time, 1f), 0f, RefloatMaxWay);
        }

        /// <summary>Hauled off, the end she goes by is kept to the deep water; then her side comes round to the shore.</summary>
        float RefloatYawRate(Vector3 bow)
        {
            float off = Vector3.SignedAngle(refloatTurning ? bow : bow * refloatSign, refloatTo, Vector3.up) * Mathf.Deg2Rad;
            return off / Mathf.Max(refloatTurning ? crew.JobLeft * 0.7f : RefloatHaulLeft * 0.4f, 4f);
        }

        /// <summary>A quarter turn: of the two ways the one with more water ahead; alike — the one with the better wind.</summary>
        Vector3 OpenSide(Vector3 bow)
        {
            var wind = WindSystem.Instance;
            float Score(Vector3 to) => WaterAlong(to) + (wind != null ? 0.3f * wind.TrueWindAngle(to) / 180f : 0f);
            Vector3 right = Quaternion.AngleAxis(90f, Vector3.up) * bow;
            return Score(right) >= Score(-right) ? right : -right;
        }

        /// <summary>The way to the deep water from where she lies: the most of it ahead, off the ground she touches, a fair wind.</summary>
        Vector3 DeepWater()
        {
            const int Ways = 24;
            Vector3 off = Middle - touchPoint;
            off.y = 0f;
            off.Normalize();
            var wind = WindSystem.Instance;
            Vector3 best = Bow;
            float bestScore = float.NegativeInfinity;
            for (int i = 0; i < Ways; i++)
            {
                Vector3 dir = Quaternion.AngleAxis(i * 360f / Ways, Vector3.up) * Vector3.forward;
                // with its neighbours: not a narrow gap
                float score = 0.5f * WaterAlong(dir) + 0.25f * (WaterAlong(Quaternion.AngleAxis(20f, Vector3.up) * dir) + WaterAlong(Quaternion.AngleAxis(-20f, Vector3.up) * dir)) +
                              0.15f * Vector3.Dot(dir, off) + (wind != null ? 0.1f * wind.TrueWindAngle(dir) / 180f : 0f);
                if (score > bestScore) { bestScore = score; best = dir; }
            }
            return best;
        }

        /// <summary>How much water lies that way, 0..1: its depth (20 m and more — full) over 300 m, up to the first land.</summary>
        float WaterAlong(Vector3 dir)
        {
            const int Steps = 20;
            const float Step = 15f, Deep = 20f;
            var map = SailingGame.World.IslandMap.Instance;
            var col = ShipCollisions.Instance;
            if (map == null) return 1f;
            float land = col != null ? col.landDepth : 1f, sum = 0f;
            Vector3 from = Middle;
            for (int i = 1; i <= Steps; i++)
            {
                float depth = map.SurfaceAt(from + dir * (i * Step), out float y, out _, out _) ? -y : Deep;
                if (depth < land) break;
                sum += Mathf.Min(depth, Deep) / Deep;
            }
            return sum / Steps;
        }

        // ------------------------------------------------------------------ the heavy hull's helm (MECHANICS.md M8.9)

        /// <summary>Seconds to move the rudder from centre to hard over: RealSea.RudderTime (5.5), over the scene's rudderTime (1.5).</summary>
        public float RudderTime => SailingGame.Core.RealSea.RudderTime / SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Helm);
        /// <summary>The keel's resistance to sideways drift, 1/s: RealSea.LateralDrag (0.7), over the scene's lateralDrag (1.5).</summary>
        public float LateralDrag => SailingGame.Core.RealSea.LateralDrag;
        float HullLength => hull != null ? hull.Length : SailingGame.Core.RealSea.YawLength;
        /// <summary>The yaw rate closes on the asked one at this rate, 1/s (a short hull quicker).</summary>
        public float YawGain => SailingGame.Core.RealSea.YawGain * SailingGame.Core.RealSea.YawScale(HullLength);
        /// <summary>The yaw rate changes by at most this, rad/s².</summary>
        public float YawAccelMax => SailingGame.Core.RealSea.YawAccelMax * SailingGame.Core.RealSea.YawScale(HullLength);

        /// <summary>
        /// The seconds the heavy hull's slow helm and swing (M8.9) add to a turn's start (and to the swing carrying on once
        /// the helm eases): the rudder going over (half its time) and the swing closing on the rate (1 / gain) — or the
        /// rate's limit, if the rate asked grows faster than it allows — against the same of the old quick helm the bot's
        /// base reckoning was tuned for (half of the scene's rudderTime, 1 / (1.5 + angular damping)). The bot's turn
        /// models add it (TurnTime, TurnPath, Steer).
        /// </summary>
        public float YawLagExtra(float rateDeg)
        {
            float damp = rb != null ? rb.angularDamping : 0.5f;
            float ramp = Mathf.Max(RudderTime, Mathf.Abs(rateDeg) * Mathf.Deg2Rad / Mathf.Max(YawAccelMax, 1e-4f));
            float real = 0.5f * ramp + 1f / Mathf.Max(YawGain, 0.05f);
            float plain = 0.5f * rudderTime + 1f / (1.5f + damp);
            return Mathf.Max(0f, real - plain);
        }

        /// <summary>The bot's reckoning of the time a turn takes to get going, s (M6.7.1): 0.7 × the rudder's time + 0.8,
        /// and the heavy hull's extra lag (<see cref="YawLagExtra"/>, M8.9).</summary>
        public float TurnLag(float rateDeg) => rudderTime * 0.7f + 0.8f + YawLagExtra(rateDeg);

        /// <summary>The drag a physics step takes off her way, per m/s (the damping comes off after the push).</summary>
        static float WaterTake(float damp) => damp / Mathf.Max(1f - damp * Time.fixedDeltaTime, 0.5f);

        /// <summary>The same with her own drag (rb.linearDamping).</summary>
        public float WayRate(float speed, float target) => WayRate(speed, target, rb != null ? rb.linearDamping : 0.4f);

        /// <summary>Touching the ground or another ship (ShipCollisions, last physics step).</summary>
        bool Touching
        {
            get
            {
                var col = ShipCollisions.Instance;
                if (col == null) return false;
                var list = col.Touching;
                for (int i = 0; i < list.Count; i++)
                    if ((list[i].a != null && list[i].a.gameObject == gameObject) || (list[i].b != null && list[i].b.gameObject == gameObject)) return true;
                return false;
            }
        }
    }
}
