using UnityEngine;

namespace SailingGame.Combat
{
    public enum AmmoKind { Round = 0, Chain = 1, Grape = 2 }

    /// <summary>
    /// A kind of shot (data only, balance without code): how it flies, how fast it loads, what it does to each part.
    /// Round shot — hull and guns, long range. Chain shot — two half-balls on a chain, tumbling: tears sails, cuts yards
    /// and masts, hardly goes through a hull; shorter range, slower to load. Grapeshot — a bag of 9 small balls that
    /// spreads: kills the crew on deck, pocks the sails; short range, quick to load.
    /// </summary>
    [CreateAssetMenu(menuName = "SailingGame/Ammo Type", fileName = "Ammo")]
    public class AmmoType : ScriptableObject
    {
        /// <summary>
        /// Every hit of every shot does this many times what its numbers say (ShipDamage.ApplyHit): hull HP, men, rig and
        /// canvas, guns, the rudder, the leak, the chance of a fire. 2026-12-13 (the user's balance decision): 1 -> 1.2
        /// (MECHANICS.md M1.1). One number here rather than in every asset (Data/Ammo) and every default below.
        /// </summary>
        public const float HitScale = 1.2f;

        public AmmoKind kind;
        public string displayName = "Round shot";

        [Header("Flight")]
        [Tooltip("Muzzle velocity, m/s")]
        public float muzzleSpeed = 150f;
        [Tooltip("Diameter of one ball / pellet, m")]
        public float diameter = 0.117f;
        [Tooltip("Mass of one ball / pellet, kg")]
        public float mass = 5.4f;
        [Tooltip("Air drag times that of a ball of this size (a tumbling chain shot drags much more)")]
        public float dragScale = 1f;
        [Tooltip("The guns are not raised higher than this for this shot, degrees (its useful range)")]
        public float maxElevation = 15f;
        [Header("Spread (MECHANICS.md M5.6): a circle round the aim, fully converged")]
        [Tooltip("The silhouette the spread is measured against, m: an average frigate's side, waterline to rail (round, grape); " +
                 "chain, a tumbling shot at the rig, x1.5")]
        public float spreadHeight = 5f;
        [Tooltip("The shot's range the spread is reckoned from, m (fixed, the same from any ship)")]
        public float spreadRange = 400f;
        [Tooltip("Effective range, a share of spreadRange")]
        [Range(0.2f, 1f)] public float effectiveShare = 0.6f;
        [Tooltip("At the effective range the circle (where ~86% of the balls land) is this share of spreadHeight: every ball on her, " +
                 "but no picking a spot. From there out to the reach it grows with the distance (the same angle): 1.3x at the reach")]
        public float spreadAtEffective = 0.78f;
        [Tooltip("Closer than the effective range the circle shrinks faster: x (distance / effective)^this. " +
                 "2.77: at 60% of the effective range a quarter of it (a gun port, a mast can be picked)")]
        public float spreadCloseExponent = 2.77f;
        [Tooltip("Never tighter than this circle, m (point blank)")]
        public float spreadMin = 0.3f;
        [Tooltip("Balls per shot (grapeshot: a bag of 9)")]
        [Min(1)] public int pellets = 1;
        [Tooltip("Cone the pellets spread in, degrees (half-angle)")]
        public float pelletSpread = 0f;

        [Header("Loading")]
        [Tooltip("Reload time times the ship's broadside reload")]
        public float reloadMultiplier = 1f;

        [Header("Against a ship")]
        [Tooltip("Speed lost through one hull side, m/s (v' = sqrt(v² − this²)); higher than the speed = it never goes through")]
        public float hullPenetrationSpeed = 86f;   // 2026-12-10: 95 -> 86 with the angle / stern / fatigue model (MECHANICS.md M3.9)
        [Tooltip("The same for a yard")]
        public float yardPenetrationSpeed = 60f;
        [Tooltip("Part of its speed kept after tearing through a sail")]
        [Range(0.3f, 1f)] public float sailSpeedKept = 0.97f;
        [Tooltip("Shot-hole size (and leak) times a round shot's; 0 = no hole")]
        public float holeScale = 1f;
        [Tooltip("Hole it tears in a sail: radius (m) and stretch (1 = round, more = a long rip)")]
        public float sailHoleRadius = 0.35f;
        public float sailHoleStretch = 1f;
        [Tooltip("Splinters times a round shot's")]
        public float splinterScale = 1f;
        [Tooltip("Damage to each part times a round shot's")]
        public float hullDamage = 1f, mastDamage = 1f, yardDamage = 1f, sailDamage = 1f;
        [Tooltip("Rig damage (sail, yard, mast) times this with all sail set / all sail taken in (between: by the canvas set). " +
                 "Set canvas catches chain and grape and drags the spars with it; furled, they mostly fly through the rigging")]
        public float rigDamageSailsSet = 1f, rigDamageSailsFurled = 1f;
        [Tooltip("Hull HP a hit of this shot takes, times ShipDamage.hullHitHP (per pellet for grape: 9 pellets x 0.04 ~ a third of a round shot)")]
        public float hullHPScale = 1f;
        [Tooltip("Men this shot kills, times this (crewKillsHull / crewKillsDeck)")]
        public float crewKillScale = 1f;
        [Tooltip("Men killed fall off further out: at speed x (m/s) still x1, at speed y and slower x z (between, in proportion). " +
                 "The speed stands for the distance flown. z = 1: no falloff")]
        public Vector3 crewKillFalloff = new Vector3(0f, 0f, 1f);
        [Tooltip("Men killed × this at crewKillFalloff.x speed and faster (close in), falling to crewKillFalloff.z at .y (M1.1; grape 2.8 from 2026-12-11)")]
        public float crewKillNear = 1f;

        /// <summary>The crew-kill multiplier for a ball or pellet striking at this speed: crewKillNear at crewKillFalloff.x and faster, falling to .z at .y.</summary>
        public float KillFalloff(float speed) =>
            crewKillFalloff.x <= crewKillFalloff.y || (crewKillFalloff.z >= 1f && crewKillNear <= 1f) ? 1f
                : Mathf.Lerp(crewKillNear, crewKillFalloff.z, Mathf.InverseLerp(crewKillFalloff.x, crewKillFalloff.y, speed));
        [Tooltip("Damage to a gun the shot passes close to, times a round shot's (a round shot close by wrecks it at once)")]
        public float gunDamage = 1f;
        [Tooltip("Crew killed by a hit through the side at gun-deck height (splinters), min..max")]
        public Vector2Int crewKillsHull = new Vector2Int(0, 4);
        [Tooltip("Crew killed by a shot sweeping across the open deck, min..max")]
        public Vector2Int crewKillsDeck = new Vector2Int(0, 3);

        [Header("Look")]
        [Tooltip("Drawn this many times bigger than it is (so it can be followed)")]
        public float visualScale = 2.5f;
        [Tooltip("Never drawn smaller than this many pixels")]
        public float minPixels = 5f;
        [Tooltip("Chain shot: distance between the two halves, m (0 = a single ball)")]
        public float chainSpan = 0f;
        [Tooltip("Turns per second of a chain shot")]
        public float spinRate = 6f;
        [Tooltip("Smoke trail density times a round shot's (0 = none)")]
        public float trailScale = 1f;
        [Tooltip("Splash size times a round shot's")]
        public float splashScale = 1f;

        /// <summary>
        /// Diameter of the circle (m) round the aim where ~86% of this shot's balls land at <paramref name="dist"/>, fully
        /// converged. MECHANICS.md M5.6
        /// </summary>
        public float SpreadCircle(float dist)
        {
            float e = Mathf.Max(effectiveShare, 0.05f);
            float f = Mathf.Max(dist, 0f) / Mathf.Max(spreadRange, 1f) / e;   // 1 = the effective range
            // LongGuns (M5.6): past the effective range (the same metres as without it) the circle grows faster than the distance
            float d = spreadHeight * spreadAtEffective * (f < 1f ? Mathf.Pow(f, spreadCloseExponent) : LongGuns ? Mathf.Pow(f, LongFarExponent) : f);
            return Mathf.Max(d, spreadMin);
        }

        // ------------------------------------------------------------------ the LongGuns trial (MECHANICS.md M1.1, M5.6, M20.11)
        // The user's design (2026-12-13, #104): each shot's whole distance profile — longer reach, damage by the distance
        // flown, spread growing faster past the effective range. One flag for the battle (ShipAI.Fix.LongGuns, battle level:
        // on when both ships have it; BattleManager.Begin sets it). Without it every number below is unused and the shots are
        // exactly as before (the same expressions, the same draws).

        /// <summary>The LongGuns profile is on for this battle (BattleManager.Begin).</summary>
        public static bool LongGuns { get; private set; }
        /// <summary>Counts the profile's changes: whoever keeps ballistics (reach, tables) builds them anew when it moves.</summary>
        public static int ProfileVersion { get; private set; }

        public static void SetLongGuns(bool on)
        {
            if (on == LongGuns) return;
            LongGuns = on;
            ProfileVersion++;
        }

        /// <summary>LongGuns: the top elevation, degrees — the reach comes from raising the guns (the quoins out, above the
        /// carriages' usual 15°), not from the speed or the drag: every flight within the old reach stays the same.
        /// Round 15 → 19° (~513 → ~606 m level to level), chain 14 → 17.5° (~368 → ~420 m), grape 8.5 → 13.7° (~204 → ~300 m).</summary>
        float LongElevation => kind switch { AmmoKind.Chain => 17.5f, AmmoKind.Grape => 13.7f, _ => 19f };

        /// <summary>LongGuns: past the effective range the circle grows as (distance / effective)^this (1 = linear, as without
        /// it). Round 1.65: 300 m 6.2 m, 400 m 10 m, 500 m 14.4 m, 600 m 19.5 m; chain 1.4: 420 m 16.4 m; grape unchanged
        /// (its pellets' cone already puts most of them off her at its reach).</summary>
        float LongFarExponent => kind switch { AmmoKind.Round => 1.65f, AmmoKind.Chain => 1.4f, _ => 1f };

        /// <summary>The guns are raised no higher than this for this shot, degrees (its useful range).</summary>
        public float MaxElevation => LongGuns ? LongElevation : maxElevation;

        /// <summary>The force a hit has by its speed (without LongGuns): 0.3 of the hit for a spent ball … 1 at 150 m/s.</summary>
        public static float SpeedForce(float speedSq) => Mathf.Lerp(0.3f, 1f, Mathf.Clamp01(speedSq / (150f * 150f)));

        /// <summary>
        /// The share of a hit's damage a ball still carries at this speed after flying this far (planning: a ball that went
        /// through nothing on the way) — HP, rig, guns, rudder, leak, fire: without LongGuns by its speed
        /// (<see cref="SpeedForce"/>); with it by the distance flown (<see cref="LongForce"/>).
        /// </summary>
        public float HitForce(float speedSq, float flown) => LongGuns ? LongForce(flown) : SpeedForce(speedSq);

        /// <summary>The men such a hit kills, × this: without LongGuns its speed's force × <see cref="KillFalloff"/>; with it
        /// the distance law (<see cref="LongCrew"/>).</summary>
        public float CrewForce(float speedSq, float speed, float flown) =>
            LongGuns ? LongCrew(flown) : SpeedForce(speedSq) * KillFalloff(speed);

        /// <summary>
        /// A real hit (ShipDamage, and what the bot learns from it): its <paramref name="force"/> (HP, rig, guns, rudder,
        /// leak, fire) and the men it kills × <paramref name="crew"/>. Without LongGuns by its speed, as ever. With it the
        /// distance law, less only what the ball lost going through something on the way (a side, a sail, a skip off the
        /// water): its speed's force against that of a ball that flew as far through the air alone.
        /// </summary>
        public void HitForces(Vector3 velocity, float flown, out float force, out float crew) =>
            HitForces(velocity, flown, out force, out crew, out _, out _);

        /// <summary>
        /// <see cref="HitForces(Vector3, float, out float, out float)"/> and, apart: <paramref name="rig"/> — the share of
        /// the damage to sails, yards and masts (without LongGuns the same <paramref name="force"/>; with it
        /// <see cref="LongRig"/>, less what the ball lost on the way); <paramref name="guns"/> — × the damage to the guns
        /// near its path inside her (without LongGuns 1: the guns never took the speed's force; with it
        /// <see cref="LongGunHit"/>).
        /// </summary>
        public void HitForces(Vector3 velocity, float flown, out float force, out float crew, out float rig, out float guns)
        {
            float sq = velocity.sqrMagnitude;
            if (!LongGuns) { force = SpeedForce(sq); crew = force * KillFalloff(velocity.magnitude); rig = force; guns = 1f; return; }
            float air = AirSpeedAt(flown);
            float lost = Mathf.Min(1f, SpeedForce(sq) / SpeedForce(air * air));
            force = LongForce(flown) * lost;
            crew = LongCrew(flown) * lost;
            rig = LongRig(flown) * lost;
            guns = LongGunHit(flown);
        }

        /// <summary>
        /// LongGuns: the hit's force by the distance flown (horizontal, muzzle to the hit), the whole law (the speed's force
        /// is not on top of it). Round (v5): linear 1 at the muzzle → <see cref="LongRoundFar"/> 0.65 at 600 m (it loses its
        /// energy all the way). Chain
        /// (v2, 2026-12-13: the whole curve × 0.9): 0.36 to 50 m (not yet spun open, it passes between the rigging),
        /// smoothly to 0.9 at 120 m, 0.9 to 250 m, linear to 0.72 at 420 m. Grape (hull HP, the rudder; v4): 3/7 to
        /// 25 m, smoothly to 1 at 50 m, 1 to 150 m, linear to 0.5 at 300 m.
        /// </summary>
        public float LongForce(float flown)
        {
            switch (kind)
            {
                case AmmoKind.Chain:
                    if (flown <= 120f) return ChainScale * Smooth(flown, 50f, 120f, 0.4f, 1f);
                    return ChainScale * Mathf.Lerp(1f, 0.8f, Mathf.InverseLerp(250f, 420f, flown));
                case AmmoKind.Grape:
                    return GrapeLaw(flown, 3f / 7f, 1f);
                default:
                    return Mathf.Max(1f - (1f - LongRoundFar) * flown / 600f, LongRoundFar);
            }
        }

        /// <summary>LongGuns: men killed × this by the distance flown. Grape (v3, 2026-12-13): ×1.35 to 25 m (no time to
        /// spread: the pellets go in together; today's ×2.03 there / 1.5), smoothly to the full ×2.4 at 50 m, ×2.4 to
        /// 150 m (v4; v3 240 m), linear to 0.5 of it (×1.2; v3 0.75, ×1.8) at 300 m (weaker, not nothing). Round and chain:
        /// their <see cref="LongForce"/>.</summary>
        public float LongCrew(float flown) =>
            kind == AmmoKind.Grape ? GrapeLaw(flown, GrapeMenNear, GrapePeak) : LongForce(flown);

        /// <summary>LongGuns: the damage to sails, yards and masts × this by the distance flown. Grape (v3, band v4): ×0.72 from 50
        /// to 150 m (1.1 × today's mean force over 50–175 m, 0.658), ×0.48 to 25 m (today's 0.726 there / 1.5), 0.5 of
        /// the band at 300 m. Round and chain: their <see cref="LongForce"/>.</summary>
        public float LongRig(float flown) =>
            kind == AmmoKind.Grape ? GrapeLaw(flown, GrapeRigNear, GrapeRigPeak) : LongForce(flown);

        /// <summary>LongGuns: the damage to the guns near the ball's path inside her × this (today it takes no force: ×1 at
        /// any distance). Grape (v3, band v4): ×1.3 from 50 to 150 m, ×1/1.5 to 25 m, 0.5 of the band at 300 m. Round and chain:
        /// ×1, as without it.</summary>
        public float LongGunHit(float flown) =>
            kind == AmmoKind.Grape ? GrapeLaw(flown, GrapeGunNear, GrapeGunPeak) : 1f;

        /// <summary>Grape's shape for every law: <paramref name="near"/> to 25 m, smoothly to <paramref name="peak"/> at
        /// 50 m, the peak to <see cref="LongGrapeFullTo"/>, linear to <see cref="LongGrapeFar"/> of it at 300 m.</summary>
        static float GrapeLaw(float flown, float near, float peak) =>
            flown <= 50f ? Smooth(flown, 25f, 50f, near, peak)
                         : Mathf.Lerp(peak, peak * LongGrapeFar, Mathf.InverseLerp(LongGrapeFullTo, 300f, flown));

        // v2 (2026-12-13, #104, run v46_main / v46_long: losers struck with no men left 337 → 646 of 1000, grape kills per
        // gun at 50–200 m 3.5–5.2 → 5.6–6.9; the user: ×1–1.5 of today at the best distances, a shorter full band):
        // grape peak ×2.8 → 2.4, full band to 275 → 240 m, 300 m ×2.2 → 1.8; chain × 1 → 0.9
        const float GrapePeak = 2.4f;
        const float ChainScale = 0.9f;
        // v3 (2026-12-13, #104, the user, against today's game — no flag, its speed's force 0.726 at 25 m, 0.705 at 50 m,
        // 0.666 at 100 m, 0.615 at 175 m, mean 0.658 over 50–175 m): men point blank today / 1.5 (v2: 3/7 of the peak,
        // ×1.03); rig (sails, yards, masts) ×1.1 of today on the band (v2 ×1, i.e. ×1.42–1.63 of today) and today / 1.5
        // point blank; guns ×1.3 of today on the band (v2 ×1, as today — the guns never took the force) and / 1.5 point blank
        const float GrapeMenNear = 2.03f / 1.5f;
        const float GrapeRigPeak = 1.1f * 0.658f, GrapeRigNear = 0.726f / 1.5f;
        const float GrapeGunPeak = 1.3f, GrapeGunNear = 1f / 1.5f;
        // v4 (2026-12-13, #104, run v46_long2 against v46_main, 1000 mirror battles each: losers sunk 471 → 247, struck with
        // no men left 337 → 587 — grape still decides most battles; at 200–300 m it killed 4.0–4.7 men a gun where today's
        // grape does not reach at all; the user: grape may win, not win everything): the full band 50–240 → 50–150 m,
        // 300 m 0.75 → 0.5 of the band (men ×2.4 at 150 m, ×2.0 at 200 m, ×1.68 at 240 m, ×1.2 at 300 m)
        /// <summary>LongGuns: grape's laws are full out to this, m (v4: 240 → 150).</summary>
        public const float LongGrapeFullTo = 150f;
        /// <summary>LongGuns: grape's laws at 300 m, × their full value (v4: 0.75 → 0.5).</summary>
        public const float LongGrapeFar = 0.5f;
        // v5 (2026-12-13, #104, run v46_long4 against v46_main, 1000 mirror battles each: losers sunk 471 → 284, struck with
        // no men left 337 → 537, hull lost −0.17 (p 0.000) — round shot weakening all the way (0.5 at 600 m) broke hulls
        // ~16% slower and the crews ran out first): round 0.5 → 0.65 at 600 m (100 m 0.92 → 0.94, 300 m 0.75 → 0.83,
        // 500 m 0.58 → 0.71)
        /// <summary>LongGuns: round shot's force at 600 m flown, linear from 1 at the muzzle (v5: 0.5 → 0.65).</summary>
        public const float LongRoundFar = 0.65f;

        static float Smooth(float x, float x0, float x1, float y0, float y1) => Mathf.Lerp(y0, y1, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(x0, x1, x)));

        // The speed a ball has at a distance from the air alone (level to level, the lowest elevation that gets there): with
        // LongGuns a hit is weaker than its distance law only by what it lost going through something on the way (a side,
        // a sail, a skip off the water) — ShipDamage takes that share from its speed against this one
        float[] airSpeed;
        int airSpeedFor = -1;
        const float AirStep = 10f;

        /// <summary>The speed a ball of this shot has after <paramref name="flown"/> m of air (the game's own flight, sea level
        /// to sea level, the lowest elevation that reaches), m/s; and the reach of the top elevation (<see cref="LevelReach"/>).</summary>
        public float AirSpeedAt(float flown)
        {
            BuildAirSpeed();
            float i = Mathf.Clamp(flown / AirStep, 0f, airSpeed.Length - 1.001f);
            int i0 = (int)i;
            return Mathf.Lerp(airSpeed[i0], airSpeed[i0 + 1], i - i0);
        }

        /// <summary>Level-to-level reach at the top elevation, m (the profile now; for the battle's log).</summary>
        public float LevelReach { get { BuildAirSpeed(); return levelReach; } }
        float levelReach;

        void BuildAirSpeed()
        {
            if (airSpeed != null && airSpeedFor == ProfileVersion) return;
            airSpeedFor = ProfileVersion;
            const float Dt = 0.02f;
            Vector3 g = CannonballSystem.Instance != null ? CannonballSystem.Instance.BallGravity : CannonballSystem.DefaultBallGravity;
            float k = DragK, top = MaxElevation;
            var speeds = new System.Collections.Generic.List<float> { muzzleSpeed };
            levelReach = 0f;
            for (float e = 0.1f; e <= top + 1e-3f; e = Mathf.Min(e + 0.1f, e < top ? top : top + 1f))
            {
                // One flight at this elevation from sea level to sea level: its speed at every AirStep it has newly reached
                float rad = e * Mathf.Deg2Rad;
                Vector3 pos = Vector3.zero, vel = new Vector3(0f, Mathf.Sin(rad), Mathf.Cos(rad)) * muzzleSpeed;
                for (float t = 0f; t < 20f; t += Dt)
                {
                    Vector3 prev = pos, pv = vel;
                    CannonballSystem.Step(ref pos, ref vel, k, g, Dt);
                    while (speeds.Count * AirStep <= pos.z && pos.y > 0f)
                    {
                        float u = Mathf.InverseLerp(prev.z, pos.z, speeds.Count * AirStep);
                        speeds.Add(Mathf.Lerp(pv.magnitude, vel.magnitude, u));
                    }
                    if (pos.y <= 0f) { levelReach = Mathf.Max(levelReach, Mathf.Lerp(prev.z, pos.z, prev.y / Mathf.Max(prev.y - pos.y, 1e-5f))); break; }
                }
                if (e >= top) break;
            }
            if (speeds.Count < 2) speeds.Add(muzzleSpeed);
            airSpeed = speeds.ToArray();
        }

        /// <summary>Spread of one ball, degrees (standard deviation each way, fully converged): the circle is 2 of them round the aim.</summary>
        public float SpreadSigmaDeg(float dist) =>
            Mathf.Atan(SpreadCircle(dist) * 0.25f / Mathf.Max(dist, 1f)) * Mathf.Rad2Deg;

        /// <summary>Air drag: a = k v², k = 0.5 ρ Cd A / m.</summary>
        public float DragK => 0.5f * 1.225f * 0.47f * (Mathf.PI * diameter * diameter * 0.25f) / Mathf.Max(mass, 0.01f) * dragScale;

        public static AmmoType CreateDefault(AmmoKind kind)
        {
            var a = CreateInstance<AmmoType>();
            a.name = kind.ToString();
            a.Apply(kind);
            return a;
        }

        /// <summary>The default values of a kind (12-pounder).</summary>
        public void Apply(AmmoKind k)
        {
            kind = k;
            switch (k)
            {
                case AmmoKind.Round:
                    displayName = "Round shot";
                    hullHPScale = 0.9f;   // 2026-12-11: 1 -> 0.75 (v25) -> 0.9 (v27: the 4-broadside median was ships of the line sinking frigates)
                    reloadMultiplier = 1.1f;   // 2026-12-09: every shot +10% (was 1)
                    // 2026-12-09 (user): the converged circle much wider at middle distances, a little at the reach (M5.6)
                    spreadAtEffective = 0.86f; spreadCloseExponent = 1.5f;   // was 0.78, 2.77
                    rigDamageSailsSet = 1f; rigDamageSailsFurled = 0.6f;   // furled canvas: less to tear, for any shot
                    break;
                case AmmoKind.Chain:
                    displayName = "Chain shot";
                    muzzleSpeed = 145f; dragScale = 2.6f;   // 2026-12-11 (v25): reaches ~360 m (was 125, x3: ~300 m)
                    maxElevation = 14f;   // high enough to reach the rig at close range
                    spreadHeight = 7.5f;   // aimed at the rig, a tumbling shot: a wider circle (M5.6)
                    spreadRange = 360f;   // 2026-12-11: with the reach (was 300)
                    spreadAtEffective = 0.86f; spreadCloseExponent = 1.5f;   // 2026-12-09, as round shot (was 0.78, 2.77)
                    reloadMultiplier = 1.65f;   // 2026-12-09: +10% (was 1.5)
                    hullPenetrationSpeed = 400f;
                    yardPenetrationSpeed = 30f;
                    sailSpeedKept = 0.9f;
                    holeScale = 0.3f;
                    splinterScale = 0.5f;
                    hullDamage = 0.2f; mastDamage = 3.8f; yardDamage = 5.05f; sailDamage = 12.65f;   // 2026-12-11 (v39, the user: a little more): +15% (was 3.3 / 4.4 / 11); (v26): +10% (was 3 / 4 / 10)
                    rigDamageSailsSet = 1.2f; rigDamageSailsFurled = 0.4f;
                    gunDamage = 0.3f;
                    crewKillsHull = new Vector2Int(0, 2);
                    crewKillsDeck = new Vector2Int(0, 3);
                    chainSpan = 2.5f;
                    sailHoleRadius = 0.6f;
                    hullHPScale = 0.3f;
                    sailHoleStretch = 3.5f;
                    splashScale = 0.8f;
                    break;
                case AmmoKind.Grape:
                    displayName = "Grapeshot";
                    muzzleSpeed = 120f;
                    diameter = 0.055f;
                    mass = 0.68f;
                    maxElevation = 8.5f;  // reach ~205 m level to level (was 12: ~275; user 2026-12-08: 60–70 m shorter)
                    pellets = 9;
                    spreadRange = 205f;
                    pelletSpread = 1.55f;   // 2026-12-09: 2.5 -> 1.8 (at 140 m Ø 12 m, half the pellets over and under her), then -> 1.55 (user: converged -10%, unconverged -5%)
                    reloadMultiplier = 0.77f;   // 2026-12-09: +10% (was 0.7)
                    hullPenetrationSpeed = 400f;
                    yardPenetrationSpeed = 400f;
                    sailSpeedKept = 0.95f;
                    holeScale = 0f;
                    splinterScale = 0.12f;
                    sailHoleRadius = 0.14f;
                    hullHPScale = 0.0446f;   // 2026-12-07: +20%; 2026-12-08: -7%
                    crewKillScale = 0.744f;  // 2026-12-07: -20%; 2026-12-08: -7%
                    crewKillFalloff = new Vector3(101f, 93f, 0.91f);   // v39 (2026-12-11, the user): full ×2.8 out to ~175 m (101 m/s; was 107 m/s ≈ 120 m), down to ×0.91 by ~250 m
                    crewKillNear = 2.8f;   // 2026-12-11 (v30): x4 the men a round shot kills within ~100 m (was x1.43), down to x0.91 at its reach   // 2026-12-08: -9% from ~120 m (107 m/s) to ~250 m (93 m/s)   // x2 the area of a musket-ball hole: grape is the anti-canvas shot
                    hullDamage = 0f; mastDamage = 0.0465f; yardDamage = 0.093f; sailDamage = 0.279f;   // 2026-12-08: -7%; 2026-12-07: /2 (9 pellets: ~3x a round shot, ~1/3.7 of chain)
                    rigDamageSailsSet = 1.2f; rigDamageSailsFurled = 0.4f;
                    gunDamage = 0.14f;   // 2026-12-08: -7%
                    crewKillsHull = new Vector2Int(0, 1);
                    crewKillsDeck = new Vector2Int(0, 1);
                    visualScale = 3f;
                    minPixels = 3f;
                    trailScale = 0.15f;
                    splashScale = 0.25f;
                    break;
            }
        }
    }
}
