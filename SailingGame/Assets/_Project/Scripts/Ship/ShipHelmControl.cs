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

        /// <summary>How she sails with all her canvas, unhurt, for the career map (MECHANICS.md M22.7, #386): from her own sails and guns
        /// as they are now, so a ship changed in the career sails so there too. Works on a ship that has not woken.</summary>
        public SailLaw Law()
        {
            var curve = polar != null ? polar : SailPolar.CreateDefault();
            var (foreAft, square, sprit) = GetComponent<ShipSails>().Rig();
            return new SailLaw(curve, foreAft, square, sprit, AsleepClass, GetComponent<ShipHull>().Length);
        }

        /// <summary>The same for a ship that has not woken (a prefab): the scene's builder reckons her class's speed by it.</summary>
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
                radius = h.Length * SailingGame.Core.RealSea.TurnRadiusLengths / fullSailTurn.x;
                if (referenceLength > 0f) limit *= Mathf.Min(1f, referenceLength / h.Length);
            }
            float rate = Mathf.Min(Mathf.Max(best, minSteerSpeed) / Mathf.Max(radius * fullSailTurn.x, 1f),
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

        /// <summary>Turning radius with the helm hard over before the sail set's x, m: by her length (RealSea.TurnRadiusLengths).</summary>
        float turnRadius = 60f;

        [Header("Rudder")]
        [Tooltip("Turn rate limit, degrees per second (for a ship of referenceLength; longer ships less)")]
        public float maxTurnRate = 12f;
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
        /// Turning radius at a sail set, m (MECHANICS.md M7.3): RealSea.TurnRadiusLengths under full sail, less by the sail
        /// set's x (bare poles .. full sail), the same at any speed. The one formula: physics, the bot's turn plans and its
        /// shore watch all use it.
        /// </summary>
        public float TurnRadiusAt(float speed, float sailSet)
        {
            float bySail = Vector2.Lerp(noSailTurn, fullSailTurn, sailSet).x;
            return turnRadius * bySail * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.TurnRadius);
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
            float steerSpeed = Mathf.Max(Mathf.Abs(speed), ByKind ? 0f : SteerFloor);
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
                turnRadius = hull.Length * SailingGame.Core.RealSea.TurnRadiusLengths / fullSailTurn.x;   // #386: RealSea, over the scene's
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
            if (sails != null && sails.HoldAback && !CanGoAstern) sails.HoldAback = false;
            bool byKind = ByKind;
            targetSpeed = SpeedUnderSail(wind, bow, byKind);

            // --- Keel: kills sideways drift, so after a turn the ship goes where the bow points
            // #164 (M8.13): against her speed through the water — less the waves' own flow under her (was: the world)
            Vector3 through = rb.linearVelocity - (floats != null ? floats.WaterFlow : Vector3.zero);
            Vector3 side = Vector3.Cross(Vector3.up, bow);
            float sideSpeed = Vector3.Dot(through, side);
            rb.AddForce(-side * (sideSpeed * LateralDrag(speed)), ForceMode.Acceleration);

            // --- Rudder: moves gradually; the turn rate grows with the speed through the water
            // The rudder jammed or the wheel shot away: it stays where it was (M3.12)
            if (!HelmGone) MoveRudder(speed);
            // Turn rate = speed / radius (M7.3): the same formula the bot plans with
            float turnRate = TurnRateAt(speed, SailSet) * Mathf.Deg2Rad;
            // Only a ship clearly going astern steers reversed (stopped head to wind it still answers the helm, slowly)
            bool refloating = Refloating;
            float desiredYawRate = refloating ? RefloatYawRate(bow) : rudder * turnRate * (speed < (byKind ? 0f : -0.5f) ? -1f : 1f) + WaveYawRate() + (byKind ? LeeFallRate(wind, bow, speed) : 0f);
            float yawRate = rb.angularVelocity.y;
            // #386: the swing closes on the asked rate, up or down, in the time she sails SwingLengths of her length; the
            // water's resistance (angular damping) on the swing she has is paid back on top, so the rate asked is reached
            float yawAccel = refloating
                ? Mathf.Clamp((desiredYawRate - yawRate) * YawGain, -YawAccelMax, YawAccelMax)
                : (desiredYawRate - yawRate) * SwingGain(speed);
            yawAccel += yawRate * rb.angularDamping;
            rb.AddTorque(Vector3.up * yawAccel, ForceMode.Acceleration);

            if (refloating)
            {
                // The sails do not drive her while the crew hauls her off (M16.7)
                targetSpeed = 0f;
                float over = Vector3.Dot(rb.linearVelocity, bow);
                rb.AddForce(bow * (WaterTake(rb.linearDamping) * over + Mathf.Clamp(RefloatWay(bow) - over, -RefloatAccel, RefloatAccel)), ForceMode.Acceleration);
                return;
            }

            float target = byKind ? targetSpeed : Mathf.Max(targetSpeed, 0f);
            // Her way is kept through the water (M8.13): over the ground it breathes with the waves' flow
            float way = Vector3.Dot(through, bow);
            if (!byKind && target <= 0f && way <= 0f) return;
            // The water's drag on her way (rb.linearDamping, taken off after the push in a physics step) is paid back, and
            // her way changes by WayRate: what the sails and the water would make of it, slower — the hull carries its way
            // (M7.7). At the target the push is the drag at the target, as before: the same top speed
            float damp = rb.linearDamping;
            bool carry = !Touching && ShoalSpeedFactor >= 1f && IceSpeedFactor >= 1f;   // ground, ships, ice stop her as they did
            float accel = WaterTake(damp) * way + WayRate(way, target, damp, carry || target < 0f && way <= 0f);
            if (!byKind || !carry && target >= 0f) accel = Mathf.Max(0f, accel);   // the squares aback push her astern (M7.2)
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
        /// How fast her way through the water changes, m/s² (+ gaining), at <paramref name="speed"/> toward
        /// <paramref name="target"/> (the speed the wind and her sail set give): the sails' push, which equals the water's
        /// resistance at the target, less the resistance at her speed, both by the speed squared, over her mass (#386,
        /// RealSea.WayLengths; M7.7). A wrecked rig gains slower. With <paramref name="carry"/> false (touching the ground, a
        /// ship, ice) she loses way by the water's drag alone, quickly. The same numbers FixedUpdate uses: for planning too.
        /// </summary>
        public float WayRate(float speed, float target, float drag, bool carry = true) =>
            WayRate(speed, target, drag, DamageAccelerationFactor, WaterTake(drag), carry);

        /// <summary>The same for a plan's steps (#255).</summary>
        public float WayRate(float speed, float target, in PlanState s) => WayRate(speed, target, s.drag, s.accel, s.take, true);

        float WayRate(float speed, float target, float drag, float accelFactor, float take, bool carry)
        {
            float net = (target * Mathf.Abs(target) - speed * Mathf.Abs(speed)) / (HullLength * SailingGame.Core.RealSea.WayLengths) *
                        SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Acceleration);
            if (net > 0f) return net * accelFactor;   // slowing down is the water's work: not less with a wrecked rig
            return carry ? net : target * drag + Mathf.Max((target - speed) * 0.5f, -maxAcceleration) - take * speed;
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
        /// <summary>Seconds from hard over back to centre at this way ahead (#386, M7.3); astern the water does not help.</summary>
        public float RudderEaseTime(float speed)
        {
            float way = SailingGame.Core.RealSea.RudderEaseWay * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.HelmEaseWay);
            float time = SailingGame.Core.RealSea.RudderEase * Mathf.Pow(SailingGame.Core.RealSea.WaySpeed * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Pace) / Mathf.Max(speed, 0.1f), way);
            if (speed <= 0f) time = SailingGame.Core.RealSea.RudderTime;
            return Mathf.Clamp(time, SailingGame.Core.RealSea.RudderEaseMin, SailingGame.Core.RealSea.RudderTime) /
                   SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.HelmEase);
        }

        /// <summary>The menu ship uses the original polar so she keeps forward drive through a turn (M11.8).</summary>
        internal bool ShowcaseSailing { get; set; }

        /// <summary>The player uses the bots' forward drive and low-speed rudder for this quick battle (M7.2, M7.3).</summary>
        internal bool ArcadeSailing { get; set; }

        /// <summary>Simulator sailing: thrust by sail kind and rudder authority from her actual way (M7.2, M7.3).</summary>
        bool ByKind => !ShowcaseSailing && !ArcadeSailing && sails != null && sails.ByKind;

        float SpeedUnderSail(WindSystem wind, Vector3 bow, bool byKind)
        {
            if (wind == null) return 0f;
            float twa = wind.TrueWindAngle(bow);
            float sailSpeed = byKind
                ? DriveByKind(twa, wind.Speed, sails.BraceOff, sails.HeldOff)
                : PolarSpeed(twa, wind.Speed) * SailSet * (sails != null ? sails.TrimFactor : 1f);
            return sailSpeed * (damage != null ? damage.SailPower : 1f) * Mathf.Lerp(speedWithRaggedSails, 1f, Canvas)
                * (crew != null ? crew.SpeedFactor : 1f) * ShoalSpeedFactor * IceSpeedFactor;
        }

        /// <summary>After placement and repair, give the ship the way she would have on this course under cruising canvas.</summary>
        internal void StartUnderWay()
        {
            sails?.StartUnderWay();
            Vector3 bow = Bow;
            // The menu's helm can still be attached until the battle has finished setting up.
            targetSpeed = SpeedUnderSail(WindSystem.Instance, bow, !ArcadeSailing && sails != null && sails.ByKind);
            helmOrder = rudder = 0f;
            rb.angularVelocity = Vector3.zero;
            rb.linearVelocity = bow * Mathf.Max(targetSpeed, 0f);
        }

        /// <summary>
        /// The speed her canvas would settle at, m/s, negative = astern (M7.2). Each kind pushes with its share of the canvas ×
        /// the square of the speed it would give alone (the water resists by the square); the squares lose by the yards' error
        /// (cos³), and with the wind ahead of them or on the wrong side they push her back.
        /// </summary>
        float DriveByKind(float twa, float windSpeed, float braceOff, float heldOff)
        {
            static float Sq(float v) => v * v;
            float trim = Mathf.Cos(braceOff * Mathf.Deg2Rad);
            // The yards kept against the wind (X): halfway between square and edge-on to it, cos² of half its angle
            float held = Mathf.Max(Mathf.Cos(heldOff * Mathf.Deg2Rad), 0f) * Sq(Mathf.Cos(twa * 0.5f * Mathf.Deg2Rad));
            return SailLaw.Speed(polar, sails.ForeAftSet, sails.SquareSet, sails.SpritSet, twa, windSpeed,
                                 Mathf.Pow(Mathf.Max(trim, 0f), 2f * sails.trimLossPower), Mathf.Max(-trim, held)) * ClassSpeed;
        }

        /// <summary>The yards against the wind would push her astern here: the fore-and-aft sails do not outpull them (#386).</summary>
        public bool CanGoAstern
        {
            get
            {
                var wind = WindSystem.Instance;
                return wind != null && ByKind && sails.SquaresOrdered && DriveByKind(wind.TrueWindAngle(Bow), wind.Speed, 90f, 0f) <= 0f;
            }
        }

        /// <summary>X (#386): the yards kept against the wind, or let go. They are let go by themselves once she can no longer
        /// be pushed astern so. False if that is so already.</summary>
        public bool ToggleYardsAback()
        {
            if (sails == null || !sails.HoldAback && !CanGoAstern) return false;
            sails.HoldAback = !sails.HoldAback;
            return true;
        }

        /// <summary>Near the wind without way the wind turns her bow off itself, rad/s: she never lies in irons for good (M7.3).</summary>
        float LeeFallRate(WindSystem wind, Vector3 bow, float speed)
        {
            if (wind == null) return 0f;
            float signed = wind.SignedTrueWindAngle(bow);
            float near = 1f - Mathf.InverseLerp(45f, 60f, Mathf.Abs(signed));
            float still = 1f - Mathf.Clamp01(Mathf.Abs(speed) / SailingGame.Core.RealSea.LeeFallWay);
            float side = signed > 0f ? -1f : 1f;
            // The yards kept against the wind (X): they turn her the way her helm does, not back where she came from
            if (sails.HoldAback) side = speed < 0f ? -rudder : rudder;
            return side * near * still * SailingGame.Core.RealSea.LeeFall * Mathf.Deg2Rad *
                   SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.LeeFall);
        }

        /// <summary>The way the helm works at when she has less, m/s (at the game's pace).</summary>
        float SteerFloor => minSteerSpeed * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Pace);
        /// <summary>The swing closes on the asked rate at this, 1/s: her way over SwingLengths of her length (#386, M7.3).</summary>
        public float SwingGain(float speed) => Mathf.Max(Mathf.Abs(speed), SteerFloor) /
            (HullLength * SailingGame.Core.RealSea.SwingLengths * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.TurnInertia));
        /// <summary>The point she turns about, m ahead of her centre of mass (#386, M7.3).</summary>
        public float PivotAhead => HullLength * SailingGame.Core.RealSea.PivotLengths * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Pivot);

        /// <summary>The blade follows the order: toward the centre at RudderEaseTime, away from it at RudderTime.</summary>
        void MoveRudder(float speed)
        {
            bool easing = rudder * helmOrder < 0f || Mathf.Abs(helmOrder) < Mathf.Abs(rudder);
            float goal = rudder * helmOrder < 0f ? 0f : helmOrder;   // to the other side: home first, then over
            rudder = Mathf.MoveTowards(rudder, goal, Time.fixedDeltaTime / Mathf.Max(easing ? RudderEaseTime(speed) : RudderTime, 0.05f));
        }

        /// <summary>The keel's resistance to sideways drift, 1/s: her way over PivotAhead, so that point goes where the bow
        /// points; less what the body's own drag (rb.linearDamping) takes already.</summary>
        float LateralDrag(float speed) => Mathf.Max(Mathf.Abs(speed), SteerFloor) / PivotAhead - rb.linearDamping;
        float HullLength => hull != null ? hull.Length : SailingGame.Core.RealSea.YawLength;
        /// <summary>Hauled off the ground: the yaw rate closes on the asked one at this rate, 1/s (a short hull quicker).</summary>
        float YawGain => SailingGame.Core.RealSea.YawGain * SailingGame.Core.RealSea.YawScale(HullLength);
        /// <summary>The yaw rate changes by at most this, rad/s².</summary>
        float YawAccelMax => SailingGame.Core.RealSea.YawAccelMax * SailingGame.Core.RealSea.YawScale(HullLength);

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
            float real = 0.5f * RudderTime + 1f / Mathf.Max(SwingGain(Speed), 0.02f);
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
