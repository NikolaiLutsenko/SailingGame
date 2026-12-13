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
            float d = spreadHeight * spreadAtEffective * (f < 1f ? Mathf.Pow(f, spreadCloseExponent) : f);
            return Mathf.Max(d, spreadMin);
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
