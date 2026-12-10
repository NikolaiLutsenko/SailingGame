using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Damage model of a ship (one module for every ship), driven by <see cref="CannonballSystem.HitShip"/>.
    /// - Every part the hit zones know (hull, each mast, yard and sail) has health; for now masts, yards and sails
    ///   only count their damage (breaking and effects on sailing come next).
    /// - Hull: every shot hole is kept in ship space. Water comes in through each hole by Torricelli's law,
    ///   driven by how deep the hole is under the water outside and above the water inside: holes below the waterline
    ///   leak all the time, holes just above it when a wave or the heel puts them under.
    /// - The water in the hold has weight: it settles toward the low side and end (free surface, with a lag),
    ///   and water coming in lands by its hole first, so the damaged side lists and its holes go deeper.
    /// - Pumps take water out at a steady rate (later tied to the crew).
    /// - When the deck goes under (or the ship rolls over) she founders: the hold floods and she goes down.
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(ShipHull))]
    public class ShipDamage : MonoBehaviour
    {
        const float WaterDensity = 1025f;
        const float DischargeCoefficient = 0.6f;

        [Header("Shot holes (12-pounder)")]
        [Tooltip("Radius of the hole where a ball went in, m (the ball is ~0.12 m across; splintered edges make it larger)")]
        public Vector2 entryHoleRadius = new Vector2(0.07f, 0.10f);
        [Tooltip("Radius of the hole where a ball came out (wood torn outward), m")]
        public Vector2 exitHoleRadius = new Vector2(0.11f, 0.17f);
        [Tooltip("A ball stuck in the side plugs most of its hole")]
        [Range(0f, 1f)] public float stuckHoleOpen = 0.3f;
        [Tooltip("A hole below the waterline is this much bigger (and a ball stuck there leaves it fully open): a shot " +
                 "'between wind and water' was the one that sank ships")]
        public float underwaterHoleScale = 2.5f;
        [Tooltip("A new hole this close to an old one makes that one bigger, m")]
        public float mergeDistance = 0.35f;

        [Header("Flooding")]
        [Tooltip("Game-time speed-up of the leaks (a real frigate takes hours to sink from shot holes)")]
        public float leakScale = 3f;
        [Tooltip("Holes below the waterline let the sea in this many times faster (on top of leakScale; water going out is not changed)")]
        public float underwaterLeakBoost = 1.5f;
        [Tooltip("Pumps, m^3 of water per second (game time), worked by the reference crew (ShipCrewOrders.referenceCrew): more men, more water")]
        public float pumpRate = 0.3f;
        [Tooltip("The hull is shot to pieces (the ship sinks) when its HP falls to this share of the full, 0..1")]
        [Range(0f, 0.1f)] public float brokenUpAt = 0.01f;
        [Tooltip("Carpenters plug holes, m² of hole per second for the reference crew (normal duties; the lowest leaking hole first). " +
                 "All hands to the leaks: faster (ShipCrewOrders)")]
        public float plugRate = 0.0006f;
        [Tooltip("On normal duties the carpenters cope with this many holes below the waterline (reference crew; grows with the " +
                 "square root of the hands). With more they cannot keep up and stop gaining on them: all hands to the leaks is needed")]
        public int carpentersCope = 3;
        [Tooltip("Share of the hull's box (length x beam x keel-to-deck) that holds water")]
        [Range(0.3f, 1f)] public float holdCoefficient = 0.62f;
        [Tooltip("How far the water runs to the low side (1 = a free surface across the whole hold)")]
        [Range(0f, 1f)] public float freeSurface = 0.6f;
        [Tooltip("Seconds for the water to settle after the ship tilts")]
        public float sloshTime = 4f;
        [Tooltip("How often the water height outside every hole is measured, s")]
        public float sampleInterval = 0.1f;

        [Header("Sinking")]
        [Tooltip("The ship founders when the deck amidships is this deep under the water (m) for a moment, with the hold this flooded")]
        public float founderDeckDepth = 0.3f;
        [Range(0f, 1f)] public float founderMinFlooding = 0.6f;
        [Tooltip("...or when the ship heels this far, degrees")]
        public float founderHeel = 55f;
        [Tooltip("While foundering the open deck takes water this fast, m^3/s")]
        public float founderFloodRate = 25f;
        [Tooltip("While foundering the ship loses this share of its buoyancy (air escaping, deck under), reached in founderTime")]
        [Range(0f, 1f)] public float founderLostBuoyancy = 0.5f;
        public float founderTime = 15f;
        [Tooltip("A repair in place sets a ship upright when she is heeled or pitched more than this (or foundering), degrees")]
        public float refloatTilt = 25f;
        [Tooltip("Once the deck is this deep, the wreck is gone, m")]
        public float goneDepth = 35f;

        [Header("How strongly the ship is built (1 = a frigate; a first-rate's 60 cm of oak ~1.6)")]
        [Tooltip("Thickness of the sides: a ball loses this many times more speed going through them (more balls stay " +
                 "in the timbers, fewer come out the far side) and the holes are this many times smaller in area")]
        public float hullToughness = 1f;
        [Tooltip("Masts, yards and sails: every hit takes this many times less of a section's 100 HP")]
        public float rigToughness = 1f;

        [Header("Hull strength (HP): at 0 the ship breaks up and sinks")]
        [Tooltip("HP of the hull: frames, beams, knees, planking. A frigate ~1000, a first-rate ~3000")]
        public float hullHPMax = 1000f;
        [Tooltip("HP a full-speed round shot through the side takes (times AmmoType.hullHPScale), divided by hullToughness; " +
                 "coming out the far side a third. 2026-12-07: 8 -> 11.2 (+40%): a first-rate goes down in ~3-4 broadsides of a first-rate")]
        public float hullHitHP = 16f;
        [Tooltip("HP a fire of ordinary size burns away per second (less as the crew beats it down)")]
        public float fireHPPerSecond = 3f;

        [Header("Fire from hits")]
        [Tooltip("Chance a full-speed round shot through the side above the water sets the ship on fire (burning wad, hot iron " +
                 "in the splinters, a lantern or cartridge hit), times AmmoType.hullDamage")]
        [Range(0f, 0.2f)] public float fireChancePerHit = 0.025f;
        [Tooltip("No new fire from hits while this many already burn")]
        public int maxFiresFromHits = 4;
        [Tooltip("Men a full fire kills per second near it, on average (burns, smoke, men jumping over the side)")]
        public float fireCrewKillsPerSecond = 0.25f;
        [Tooltip("Guns this close to a fire are damaged by it, m")]
        public float fireGunRadius = 4f;
        [Tooltip("Damage per second (of a gun's 100) a full fire does to a gun right next to it")]
        public float fireGunDamagePerSecond = 4f;

        [Header("Battered look")]
        [Tooltip("Every time the hull loses this share of its HP, wreckage is spread somewhere on its sides (not only " +
                 "where the balls struck); the surface shader also grows grime, chipped paint and smoke streaks all over")]
        public float scatterEveryHealth = 0.04f;

        [Header("Crew needed to work the ship")]
        [Tooltip("Below this share of the full crew there are not enough hands to sail and fight the ship: it is lost " +
                 "(a bigger ship needs more men: 12% of a frigate's 250 is 30, of a first-rate's 850 is 102)")]
        [Range(0f, 0.5f)] public float minCrewShare = 0.12f;

        [Header("Part health (a full-speed hit takes this much of 100)")]
        public float hullHitDamage = 1f;
        [Tooltip("Each mast's section (its spar, yards and sails) has sectionHP; these hits take from it")]
        public float mastHitDamage = 25f;
        public float yardHitDamage = 10f;
        public float sailHitDamage = 2.8f;   // 2026-12-07: -30% (chain and grape are multiples of it)
        [Tooltip("HP of each mast's section (spar, yards, sails) against the hits above (2026-12-07: x1.5 = 150; 2026-12-08: +33% = 200, MECHANICS.md M2.1)")]
        public float sectionHP = 220f;   // 2026-12-09: +10% (was 200), MECHANICS.md M2.1
        [Tooltip("Ship speed with every section at 0 HP (share of full speed); between, speed follows the sections' average")]
        [Range(0f, 1f)] public float speedWithNoRig = 0f;

        [Header("Crew (a simple count until Stage 4)")]
        public int crewMax = 200;
        [Tooltip("Killed by a hit through the side below the gun deck (the hold), min..max. Hits at gun-deck height and " +
                 "shots sweeping the deck kill as the shot type says (AmmoType)")]
        public Vector2Int killedBelowDeck = new Vector2Int(0, 1);
        [Tooltip("Killed by falling wreckage when a mast or yard is hit, min..max")]
        public Vector2Int killedSpar = new Vector2Int(0, 2);
        [Tooltip("Gun crew killed when their gun is wrecked, min..max")]
        public Vector2Int killedWithGun = new Vector2Int(1, 3);

        [Header("Guns")]
        [Tooltip("A shot passing this close to a gun (m) does it full damage; it falls to nothing at gunHitFar")]
        public float gunHitNear = 0.5f;
        public float gunHitFar = 1.2f;
        [Tooltip("Damage (of a gun's 100) a round shot does passing right by it (times AmmoType.gunDamage, ±20%)")]
        public float gunHitDamage = 130f;

        [Header("Status bars")]
        public bool showStatus = true;
        [Tooltip("Bar width at close range, px")]
        public float barWidth = 170f;
        public float barHeight = 9f;
        [Tooltip("Gap between the ship's waterline on screen and the top of the bars, px")]
        public float barGapBelowShip = 10f;
        [Tooltip("Above this distance the bars shrink (down to 60%), m")]
        public float barFullSizeDistance = 120f;

        public struct Hole
        {
            public Vector3 local;   // ship space, on the hull side
            public float area;      // m^2
            public float outsideY;  // water height outside, sampled
            public bool wet;        // has had the sea over it (the ship settled or heeled): leaks, so it is on the carpenters' list
        }

        public static readonly List<ShipDamage> All = new List<ShipDamage>();

        public IReadOnlyList<Hole> Holes => holes;
        /// <summary>Water in the hold, m^3.</summary>
        public float WaterVolume { get; private set; }
        /// <summary>Water in the hold as a share of what puts the deck under (1 = deck awash).</summary>
        public float Flooding => reserveVolume > 0f ? WaterVolume / reserveVolume : 0f;
        public int LeakingHoles { get; private set; }
        /// <summary>Net water coming in, m^3/s (negative = pumps winning).</summary>
        public float Inflow { get; private set; }
        /// <summary>Water the pumps throw over the side now, m³/s.</summary>
        public float PumpFlow { get; private set; }
        public bool Foundering { get; private set; }
        public float Heel => Mathf.Asin(Mathf.Clamp(transform.right.y, -1f, 1f)) * Mathf.Rad2Deg;
        public int Crew { get; private set; }
        /// <summary>Hull HP left (0..hullHPMax).</summary>
        public float HullHP { get; private set; }
        public float HullHealth => hullHPMax > 0f ? Mathf.Clamp01(HullHP / hullHPMax) : 1f;
        /// <summary>The fewest men that can still work her.</summary>
        public int MinCrew => Mathf.CeilToInt(crewMax * minCrewShare);
        /// <summary>Too few men left to sail and fight her: she is out of the fight.</summary>
        public bool Unmanned => Crew < MinCrew;
        /// <summary>Out of the fight for good: sinking (water or hull broken) or not enough hands.</summary>
        public bool Defeated => Foundering || Unmanned || !gameObject.activeInHierarchy;
        public int MastCount => sectionDamage.Length;
        /// <summary>0..1 health of a mast's section: the mast, its yards and its sails (bow first).</summary>
        public float MastHealth(int mast) => mast >= 0 && mast < sectionDamage.Length ? Mathf.Clamp01(1f - sectionDamage[mast] / 100f) : 1f;
        // ------------------------------------------------------------------ repairs (ShipCrewOrders: "all hands to repairs")

        [Header("Repairs")]
        [Tooltip("Holes up to this high above the waterline count as below it (waves and heel put them under)")]
        public float underwaterMargin = 0.5f;

        /// <summary>A hole that lets water in: below the waterline, or one the sea has reached since (she settled or heeled).</summary>
        bool Underwater(in Hole h) => h.wet || h.local.y <= hull.waterlineY + underwaterMargin;

        /// <summary>Holes below the waterline (still open).</summary>
        public int UnderwaterHoles
        {
            get { int n = 0; foreach (var h in holes) if (Underwater(h)) n++; return n; }
        }

        /// <summary>Open area of the holes below the waterline, m².</summary>
        public float UnderwaterHoleArea
        {
            get { float a = 0f; foreach (var h in holes) if (Underwater(h)) a += h.area; return a; }
        }

        /// <summary>Plugs this much hole area below the waterline, the lowest holes first.</summary>
        public void PlugUnderwater(float area)
        {
            while (area > 0f)
            {
                int best = -1;
                float lowest = float.MaxValue;
                for (int i = 0; i < holes.Count; i++)
                    if (Underwater(holes[i]) && holes[i].local.y < lowest) { lowest = holes[i].local.y; best = i; }
                if (best < 0) return;
                var hl = holes[best];
                float done = Mathf.Min(area, hl.area);
                hl.area -= done;
                area -= done;
                if (hl.area <= 1e-5f) holes.RemoveAt(best);
                else holes[best] = hl;
            }
        }

        public void PlugAllUnderwater()
        {
            for (int i = holes.Count - 1; i >= 0; i--)
                if (Underwater(holes[i])) holes.RemoveAt(i);
        }

        /// <summary>
        /// How much the masts still standing are below <paramref name="toHealth"/>, summed (0 = nothing to fish).
        /// Masts shot away do not count: they cannot be repaired at sea.
        /// </summary>
        public float MastRepairNeeded(float toHealth)
        {
            float sum = 0f;
            for (int i = 0; i < sectionDamage.Length; i++)
                if (sectionDamage[i] < 100f) sum += Mathf.Max(0f, toHealth - MastHealth(i));
            return sum;
        }

        /// <summary>Masts shot away and still lying over the side (not yet on their way up).</summary>
        public int FallenMasts
        {
            get
            {
                int n = 0;
                for (int i = 0; i < sectionDamage.Length; i++)
                    if (sectionDamage[i] >= 100f && masts != null && !masts.IsRaising(i)) n++;
                return n;
            }
        }

        /// <summary>A mast on its way back up.</summary>
        public bool RaisingMast
        {
            get
            {
                if (masts == null) return false;
                for (int i = 0; i < sectionDamage.Length; i++) if (masts.IsRaising(i)) return true;
                return false;
            }
        }

        float[] raisedHealth;

        /// <summary>Haul the first fallen mast back up over <paramref name="seconds"/>; it stands with <paramref name="health"/>. False if none.</summary>
        public bool RaiseNextMast(float seconds, float health)
        {
            if (masts == null) return false;
            for (int i = 0; i < sectionDamage.Length; i++)
            {
                if (sectionDamage[i] < 100f || masts.IsRaising(i)) continue;
                if (!masts.Raise(i, seconds)) continue;
                raisedHealth ??= new float[sectionDamage.Length];
                raisedHealth[i] = Mathf.Clamp01(health);
                return true;
            }
            return false;
        }

        void OnMastRaised(int i)
        {
            if (i < 0 || i >= sectionDamage.Length) return;
            float h = raisedHealth != null ? raisedHealth[i] : 0.5f;
            sectionDamage[i] = (1f - h) * 100f;
            UpdateWear(i);
        }

        /// <summary>Fishes the standing masts: takes away this share of what each lacks up to <paramref name="toHealth"/>.</summary>
        public void RepairMasts(float toHealth, float share)
        {
            float target = (1f - toHealth) * 100f;
            for (int i = 0; i < sectionDamage.Length; i++)
            {
                if (sectionDamage[i] >= 100f || sectionDamage[i] <= target) continue;
                sectionDamage[i] -= (sectionDamage[i] - target) * Mathf.Clamp01(share);
                UpdateWear(i);
            }
        }

        /// <summary>Share of full speed the rig can still give (the sections' average).</summary>
        public float SailPower => Mathf.Lerp(speedWithNoRig, 1f, RigHealth);

        /// <summary>The rig as a whole, 0..1: the masts' health averaged (a mast over the side counts 0 until it is up again).</summary>
        public float RigHealth
        {
            get
            {
                if (sectionDamage.Length == 0) return 1f;
                float sum = 0f;
                for (int i = 0; i < sectionDamage.Length; i++) sum += MastHealth(i);
                return sum / sectionDamage.Length;
            }
        }

        Rigidbody rb;
        ShipHull hull;
        ShipHitZones zones;
        SailingGame.Combat.ShipCannons cannons;
        ShipSails sails;
        ShipMasts masts;
        ShipCrewOrders crewOrders;
        static AmmoType defaultAmmo;
        readonly List<Hole> holes = new List<Hole>(128);
        readonly Dictionary<(HitPart, int), float> partDamage = new Dictionary<(HitPart, int), float>();
        float[] sectionDamage = new float[0];
        int[] sailMast = new int[0];
        float length, beam, holdArea, capacity, reserveVolume;
        Vector3 waterCg;    // ship space
        float sampleTimer, deckUnderTime, founderStart, nextDeckWarning;
        Vector3 startPos;
        Quaternion startRot;
        bool startMask;
        GUIStyle style;
        string perfKey;

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            hull = GetComponent<ShipHull>();
            zones = GetComponent<ShipHitZones>();
            cannons = GetComponent<ShipCannons>();
            masts = GetComponent<ShipMasts>();
            if (masts != null) masts.Raised += OnMastRaised;
            crewOrders = GetComponent<ShipCrewOrders>();
            startPos = transform.position;
            startRot = transform.rotation;
            startMask = hull.maskOcean;
            length = hull.Length;
            beam = 0f;
            foreach (float w in hull.halfWidths) beam = Mathf.Max(beam, w * 2f);
            holdArea = holdCoefficient * length * Mathf.Max(beam, 1f);
            capacity = holdArea * (hull.deckY - hull.keelY);
            // Same waterplane as ShipBuoyancy: what the deck can take before it goes under
            float waterplane = 0.72f * length * Mathf.Max(beam, 1f);
            reserveVolume = waterplane * Mathf.Max(hull.deckY - hull.waterlineY, 0.2f);
            waterCg = new Vector3(hull.centerX, hull.keelY, (hull.zMin + hull.zMax) * 0.5f);
            perfKey = $"{name} water m3";
            // Full crew and hull from the first frame: Start comes a frame late for a ship spawned mid-frame (the ship
            // choice), and with Crew 0 the battle read her as unmanned and scored "player lost" at 0 s (2026-12-08)
            Crew = crewMax;
            HullHP = hullHPMax;
            if (!All.Contains(this)) All.Add(this);
        }


        void Start()
        {
            Crew = crewMax;
            HullHP = hullHPMax;
            OwnMaterials();
            nextScatter = 1f - scatterEveryHealth;
            fire = GetComponent<ShipFire>();
            // Sections: one per mast; every sail belongs to the mast it hangs from (staysails and jibs by their head)
            int masts = zones != null ? zones.Masts.Count : 0;
            sectionDamage = new float[masts];
            sails = GetComponent<ShipSails>();
            if (sails == null || masts == 0) return;
            sailMast = new int[sails.sails.Length];
            for (int i = 0; i < sails.sails.Length; i++)
            {
                var s = sails.sails[i];
                Vector3 p = s.kind == ShipSails.SailKind.Square ? (s.p0 + s.p1) * 0.5f : s.p1;
                Vector3 local = transform.InverseTransformPoint(s.frame != null ? s.frame.TransformPoint(p) : transform.TransformPoint(p));
                sailMast[i] = zones.NearestMast(local.z);
            }
        }

        ShipFire fire;
        bool unmannedHandled;

        /// <summary>A hit through the side above the water may start a fire just inside it, on the gun deck.</summary>
        void TryIgnite(in CannonballSystem.ShipHit h, AmmoType ammo, float energy)
        {
            if (fire == null || Foundering || fire.Count >= maxFiresFromHits) return;
            Vector3 local = transform.InverseTransformPoint(h.point);
            if (local.y < hull.waterlineY + 0.3f) return;
            if (Random.value > fireChancePerHit * ammo.hullDamage * Mathf.Lerp(0.5f, 1f, energy)) return;
            // A little inboard of the hole, on the deck it went through
            Vector3 inward = h.velocity.sqrMagnitude > 1e-4f ? h.velocity.normalized : -h.normal;
            if (h.exit) inward = -inward;
            fire.Ignite(h.point + inward * 1.2f, Random.Range(0.6f, 1f));
        }

        // ------------------------------------------------------------------ battered look

        static readonly int BattleDamageId = Shader.PropertyToID("_BattleDamage");
        readonly List<Material> ownMaterials = new List<Material>();
        float nextScatter = 1f, shownDamage = -1f;

        /// <summary>
        /// The ship's surface materials are shared by every ship built from the same model: give this one its own copies,
        /// so her battle damage shows on her alone.
        /// </summary>
        void OwnMaterials()
        {
            var copies = new Dictionary<Material, Material>();
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || !m.HasProperty(BattleDamageId)) continue;
                    if (!copies.TryGetValue(m, out var c))
                    {
                        c = new Material(m) { name = m.name + " (" + name + ")" };
                        copies[m] = c;
                        ownMaterials.Add(c);
                    }
                    mats[i] = c;
                    changed = true;
                }
                if (changed) r.sharedMaterials = mats;
            }
        }

        void UpdateBattleLook()
        {
            float d = 1f - HullHealth;
            if (Mathf.Abs(d - shownDamage) < 0.005f) return;
            shownDamage = d;
            foreach (var m in ownMaterials) if (m != null) m.SetFloat(BattleDamageId, d);
        }

        /// <summary>Wreckage somewhere on its sides, between the waterline and a little above the deck.</summary>
        void ScatterWreckage()
        {
            var fx = HitEffects.Instance;
            if (fx == null || zones == null) return;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                float z = Mathf.Lerp(hull.zMin, hull.zMax, Random.Range(0.08f, 0.92f));
                float y = Random.Range(hull.waterlineY + 0.3f, hull.deckY + 0.8f);
                float side = Random.value < 0.5f ? -1f : 1f;
                Vector3 from = transform.TransformPoint(new Vector3(hull.centerX + side * (hull.HalfWidthAt(z) + 5f), y, z));
                Vector3 dir = transform.TransformDirection(new Vector3(-side, 0f, 0f));
                float best = float.MaxValue;
                RaycastHit hit = default;
                foreach (var h in Physics.RaycastAll(from, dir, 12f, ~0, QueryTriggerInteraction.Ignore))
                    if (h.rigidbody == rb && h.distance < best) { best = h.distance; hit = h; }
                if (best == float.MaxValue) continue;
                fx.ScatterDamage(zones, hit.point, hit.normal);
                return;
            }
        }

        void OnDestroy()
        {
            All.Remove(this);
            if (masts != null) masts.Raised -= OnMastRaised;
            foreach (var m in ownMaterials) if (m != null) Destroy(m);
        }

        /// <summary>Takes HP off the hull; at 0 her frames give way and she goes down.</summary>
        public void DamageHull(float hp, string why) => DamageHull(hp, why, true);

        /// <summary>
        /// The same; <paramref name="scatter"/> false: no shot wreckage spread over her sides for this loss (a collision
        /// leaves its own mark where it struck, HitEffects.CrushMark), the next spread counts from here.
        /// </summary>
        public void DamageHull(float hp, string why, bool scatter)
        {
            if (hp <= 0f || HullHP <= 0f) return;
            HullHP = Mathf.Max(0f, HullHP - hp);
            UpdateBattleLook();
            for (int guard = 0; guard < 60 && scatterEveryHealth > 0f && HullHealth < nextScatter; guard++)
            {
                nextScatter -= scatterEveryHealth;
                if (scatter && guard < 6) ScatterWreckage();
            }
            // Nothing left of her but splinters: she goes (not a ship hanging on with a handful of HP)
            if (HullHP <= hullHPMax * Mathf.Clamp01(brokenUpAt)) HullHP = 0f;
            if (HullHP <= 0f && !Foundering)
            {
                Debug.Log($"[Damage] {name}: hull HP 0 ({why}): the ship breaks up and sinks");
                Founder();
            }
        }

        void Update()
        {
            // Fire eats the timbers, burns the men near it and ruins the guns beside it
            if (fire != null && fire.Count > 0)
            {
                float dt = Time.deltaTime, held = 1f - fire.Suppression;
                DamageHull(fireHPPerSecond * fire.TotalSize * held * dt, "burnt out");
                for (int f = 0; f < fire.Count; f++)
                {
                    fire.GetFire(f, out Vector3 at, out float strength);
                    strength *= held;
                    if (strength <= 0.01f) continue;
                    if (Random.value < fireCrewKillsPerSecond * strength * dt) Crew = Mathf.Max(0, Crew - 1);
                    if (cannons == null) continue;
                    for (int i = 0; i < cannons.cannons.Length; i++)
                    {
                        var c = cannons.cannons[i];
                        if (c.pivot == null || cannons.IsDestroyed(i)) continue;
                        float d = Vector3.Distance(c.pivot.position, at);
                        if (d > fireGunRadius) continue;
                        cannons.DamageGun(i, fireGunDamagePerSecond * strength * (1f - d / fireGunRadius) * dt);
                        if (cannons.IsDestroyed(i)) Kill(killedWithGun);
                    }
                }
            }
            // Too few hands: the sails come in, the guns fall silent (ShipCannons mans guns by the crew), she drifts
            if (Unmanned && !unmannedHandled)
            {
                unmannedHandled = true;
                if (sails != null) sails.SetTier(0);
                Debug.Log($"[Damage] {name}: only {Crew} men left of {crewMax} (need {MinCrew}): the ship can no longer be worked");
            }
            else if (!Unmanned) unmannedHandled = false;
        }

        void OnEnable() => CannonballSystem.HitShip += OnHit;
        void OnDisable() => CannonballSystem.HitShip -= OnHit;

        /// <summary>0..1 health of a part (1 = untouched). Index as in <see cref="ShipHitZones"/>.</summary>
        public float PartHealth(HitPart part, int index) =>
            partDamage.TryGetValue((part, index), out float d) ? Mathf.Clamp01(1f - d / 100f) : 1f;

        /// <summary>
        /// What one ball did to a ship: the ship, the hit, men killed, hull HP lost, guns dismounted, masts brought down
        /// (for the broadside report).
        /// </summary>
        public static event System.Action<ShipDamage, CannonballSystem.ShipHit, int, float, int, int> HitDone;

        void OnHit(CannonballSystem.ShipHit h)
        {
            if (zones == null || h.ship != zones) return;
            int crew0 = Crew, guns0 = DestroyedGuns(), masts0 = FallenMasts;
            float hp0 = HullHP;
            ApplyHit(h);
            HitDone?.Invoke(this, h, crew0 - Crew, hp0 - HullHP, DestroyedGuns() - guns0, FallenMasts - masts0);
        }

        int DestroyedGuns()
        {
            if (cannons == null) return 0;
            int n = 0;
            for (int i = 0; i < cannons.cannons.Length; i++) if (cannons.IsDestroyed(i)) n++;
            return n;
        }

        void ApplyHit(CannonballSystem.ShipHit h)
        {
            using var _ = PerfTimer.Measure("Damage");
            var ammo = h.ammo != null ? h.ammo : defaultAmmo ??= AmmoType.CreateDefault(AmmoKind.Round);
            float energy = Mathf.Clamp01(h.velocity.sqrMagnitude / (150f * 150f));
            // A spent ball or pellet kills fewer men: the same 0.3..1 of its force as for the hull
            float killForce = Mathf.Lerp(0.3f, 1f, energy) * ammo.KillFalloff(h.velocity.magnitude);
            if (h.part == HitPart.Deck)
            {
                Kill(ammo.crewKillsDeck, ammo.crewKillScale * killForce);
                return;
            }
            float dmg = h.part switch
            {
                HitPart.Hull => hullHitDamage * ammo.hullDamage,
                HitPart.Mast => mastHitDamage * ammo.mastDamage,
                HitPart.Yard => yardHitDamage * ammo.yardDamage,
                _ => sailHitDamage * ammo.sailDamage,
            } * Mathf.Lerp(0.3f, 1f, energy) / (h.part == HitPart.Hull ? 1f : Mathf.Max(rigToughness, 0.1f));
            // Chain and grape tear set canvas and drag the spars with it; through furled sails they mostly fly clear
            if (h.part != HitPart.Hull)
                dmg *= Mathf.Lerp(ammo.rigDamageSailsFurled, ammo.rigDamageSailsSet, sails != null ? sails.Deployed : 1f);
            var key = (h.part, h.index);
            partDamage.TryGetValue(key, out float old);
            partDamage[key] = old + dmg;

            int mast = h.part switch
            {
                HitPart.Mast => h.index,
                HitPart.Yard => zones.YardMast(h.index),
                HitPart.Sail => h.index >= 0 && h.index < sailMast.Length ? sailMast[h.index] : -1,
                _ => -1,
            };
            if (mast >= 0 && mast < sectionDamage.Length)
            {
                sectionDamage[mast] = Mathf.Min(sectionDamage[mast] + dmg * 100f / Mathf.Max(sectionHP, 1f), 100f);
                UpdateWear(mast);
                // The section is done: the mast goes over the side, away from the shot
                if (sectionDamage[mast] >= 100f && masts != null) masts.Fall(mast, h.velocity);
            }
            if (h.part == HitPart.Sail && sails != null) sails.AddHole(h.index, h.uv, ammo.sailHoleRadius, ammo.sailHoleStretch);

            if (h.part == HitPart.Hull)
            {
                // Through the side at gun-deck height the splinters fly among the gun crews; below it, into the hold
                bool gunDeck = transform.InverseTransformPoint(h.point).y > hull.deckY - 0.3f;
                Vector2Int k = gunDeck ? ammo.crewKillsHull : killedBelowDeck;
                Kill(h.exit ? new Vector2Int(k.x / 2, k.y / 2) : k, ammo.crewKillScale * killForce);
                if (!h.exit) HitGuns(h, ammo);
                DamageHull(hullHitHP * ammo.hullHPScale * Mathf.Lerp(0.3f, 1f, energy) * (h.exit ? 0.33f : 1f) / Mathf.Max(hullToughness, 0.1f),
                           "shot to pieces");
                TryIgnite(h, ammo, energy);
                if (ammo.holeScale > 0f) AddHole(h, ammo.holeScale);
            }
            else if (h.part != HitPart.Sail && (h.part == HitPart.Mast ? ammo.mastDamage : ammo.yardDamage) >= 0.5f)
                Kill(killedSpar);
        }

        /// <summary>The sails of a mast look as battered as the mast's section is hurt.</summary>
        void UpdateWear(int mast)
        {
            if (sails == null) return;
            float w = 1f - MastHealth(mast);
            for (int i = 0; i < sailMast.Length; i++)
                if (sailMast[i] == mast) sails.SetWear(i, w);
        }

        void Kill(Vector2Int range) => Crew = Mathf.Max(0, Crew - Random.Range(range.x, range.y + 1));

        /// <summary>Kills from a shot, times the shot's crewKillScale (a fraction rounds up or down at random).</summary>
        void Kill(Vector2Int range, float scale)
        {
            float n = Random.Range(range.x, range.y + 1) * scale;
            int whole = Mathf.FloorToInt(n);
            if (Random.value < n - whole) whole++;
            Crew = Mathf.Max(0, Crew - whole);
        }

        /// <summary>Guns near the shot's path through the side are knocked off their carriages.</summary>
        /// <summary>A ball hit a gun of any ship: the ship and the gun (world).</summary>
        public static event System.Action<ShipDamage, Vector3> GunHit;

        void HitGuns(in CannonballSystem.ShipHit h, AmmoType ammo)
        {
            if (cannons == null || ammo.gunDamage <= 0f) return;
            Vector3 dir = h.velocity.sqrMagnitude > 1e-4f ? h.velocity.normalized : -h.normal;
            Vector3 a = h.point, b = h.point + dir * (h.stopped ? 0.8f : beam * 1.1f);
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c.pivot == null || cannons.IsDestroyed(i)) continue;
                float d = SegmentDistance(a, b, c.pivot.position, c.MuzzlePosition);
                float near = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(gunHitNear, gunHitFar, d));
                if (near <= 0f) continue;
                cannons.DamageGun(i, gunHitDamage * ammo.gunDamage * near * Random.Range(0.8f, 1.2f));
                GunHit?.Invoke(this, c.pivot.position);
                if (cannons.IsDestroyed(i)) Kill(killedWithGun);
            }
        }

        /// <summary>Shortest distance between segments p1-q1 and p2-q2.</summary>
        static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
        {
            Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float s, t;
            if (a < 1e-8f && e < 1e-8f) return r.magnitude;
            if (a < 1e-8f) { s = 0f; t = Mathf.Clamp01(f / e); }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e < 1e-8f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else
                {
                    float bb = Vector3.Dot(d1, d2), denom = a * e - bb * bb;
                    s = denom > 1e-8f ? Mathf.Clamp01((bb * f - c * e) / denom) : 0f;
                    t = (bb * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((bb - c) / a); }
                }
            }
            return Vector3.Distance(p1 + d1 * s, p2 + d2 * t);
        }

        /// <summary>What a collision did to one ship (for the log, the record and the AI).</summary>
        public struct CollisionDamage
        {
            public float hp;          // hull HP lost
            public int holes;         // new holes below the waterline
            public float holeArea;    // their area, m^2
            public int crew;          // men killed
            public int guns;          // guns dismounted
            public float rig;         // damage to the foremast section, % of it
            public bool mastDown;     // the foremast went over the side
        }

        /// <summary>
        /// A collision with another ship (ShipCollisions, MECHANICS.md M16): the stem or side stove in at
        /// <paramref name="point"/> (world, at the waterline), <paramref name="outward"/> = level, out of this hull.
        /// <paramref name="hp"/> and <paramref name="holeArea"/> are before this hull's toughness; the planking is
        /// broken in pieces of <paramref name="holeEach"/> m^2 spread along the side, just below the water.
        /// <paramref name="rig"/>: section damage (as from shot) to the mast nearest the bow — the bowsprit and the
        /// foremast stays go when the stem strikes.
        /// </summary>
        public CollisionDamage TakeCollision(Vector3 point, Vector3 outward, Vector3 push, float hp, float holeArea, float holeEach,
                                             int maxHoles, float crewKilled, float gunDamage, float gunRadius, float rig, string why)
        {
            var r = new CollisionDamage();
            if (Foundering || hull == null) return r;
            int crew0 = Crew, guns0 = DestroyedGuns();
            float hp0 = HullHP;
            Vector3 local = transform.InverseTransformPoint(point);
            float side = Mathf.Sign(local.x - hull.centerX);
            if (side == 0f) side = 1f;

            // Planking stove in just below the water, in pieces along the side (one hole would be one job for the carpenters)
            float area = holeArea / Mathf.Max(hullToughness, 0.1f);
            int n = area > 1e-4f ? Mathf.Clamp(Mathf.CeilToInt(area / Mathf.Max(holeEach, 0.005f)), 1, Mathf.Max(maxHoles, 1)) : 0;
            float seaLevel = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            for (int i = 0; i < n; i++)
            {
                float z = Mathf.Clamp(local.z + (n > 1 ? Mathf.Lerp(-1f, 1f, i / (float)(n - 1)) * Mathf.Min(0.6f * n, 3f) : 0f) + Random.Range(-0.3f, 0.3f),
                                      hull.zMin + 0.5f, hull.zMax - 0.5f);
                float y = hull.waterlineY - Random.Range(0.2f, 1.4f);
                var at = new Vector3(hull.centerX + side * hull.HalfWidthAt(z), y, z);
                holes.Add(new Hole { local = at, area = area / n, outsideY = seaLevel });   // apart by > mergeDistance: separate holes
                r.holes++;
            }
            r.holeArea = area;
            if (n > 0) sampleTimer = 0f;

            Kill(new Vector2Int(Mathf.FloorToInt(crewKilled * 0.5f), Mathf.CeilToInt(crewKilled * 1.5f)));

            // Guns by the stove-in side are thrown off their carriages
            if (cannons != null && gunDamage > 0f)
                for (int i = 0; i < cannons.cannons.Length; i++)
                {
                    var c = cannons.cannons[i];
                    if (c.pivot == null || cannons.IsDestroyed(i)) continue;
                    Vector3 g = c.pivot.position - point;
                    g.y *= 0.5f;   // decks above the waterline still feel it
                    float d = g.magnitude;
                    if (d > gunRadius) continue;
                    cannons.DamageGun(i, gunDamage * (1f - d / gunRadius) * Random.Range(0.8f, 1.2f));
                    GunHit?.Invoke(this, c.pivot.position);
                    if (cannons.IsDestroyed(i)) Kill(killedWithGun);
                }

            // The stem struck: bowsprit and foremast stays
            if (rig > 0f && zones != null && sectionDamage.Length > 0)
            {
                int mast = zones.NearestMast(hull.bowSign > 0f ? hull.zMax : hull.zMin);
                if (mast >= 0 && mast < sectionDamage.Length && sectionDamage[mast] < 100f)
                {
                    float before = sectionDamage[mast];
                    sectionDamage[mast] = Mathf.Min(before + rig / Mathf.Max(rigToughness, 0.1f) * 100f / Mathf.Max(sectionHP, 1f), 100f);
                    r.rig = sectionDamage[mast] - before;
                    UpdateWear(mast);
                    if (sectionDamage[mast] >= 100f && masts != null) { masts.Fall(mast, push); r.mastDown = true; }
                }
            }

            DamageHull(hp / Mathf.Max(hullToughness, 0.1f), why, false);
            r.hp = hp0 - HullHP;
            r.crew = crew0 - Crew;
            r.guns = DestroyedGuns() - guns0;
            return r;
        }

        void AddHole(in CannonballSystem.ShipHit h, float scale)
        {
            Vector2 range = h.exit ? exitHoleRadius : entryHoleRadius;
            float r = Random.Range(range.x, range.y) * scale;
            Vector3 local = transform.InverseTransformPoint(h.point);
            bool below = hull != null && local.y < hull.waterlineY;
            float area = Mathf.PI * r * r * (below ? underwaterHoleScale : h.stopped && !h.exit ? stuckHoleOpen : 1f) / Mathf.Max(hullToughness, 0.1f);
            for (int i = 0; i < holes.Count; i++)
            {
                if ((holes[i].local - local).sqrMagnitude > mergeDistance * mergeDistance) continue;
                var m = holes[i];
                m.area += area;
                holes[i] = m;
                return;
            }
            float seaLevel = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            holes.Add(new Hole { local = local, area = area, outsideY = seaLevel });
            sampleTimer = 0f; // measure the new hole right away
        }

        void FixedUpdate()
        {
            if (WaterVolume <= 0f && holes.Count == 0 && !Foundering) return;
            using var _ = PerfTimer.Measure("Damage");
            var ocean = OceanFFT.Instance;
            float dt = Time.fixedDeltaTime;
            float g = Physics.gravity.magnitude;
            float seaLevel = ocean != null ? ocean.SeaLevel : 0f;

            // Water height outside each hole (sampled a few times a second; high, dry holes are skipped)
            sampleTimer -= dt;
            if (sampleTimer <= 0f && ocean != null)
            {
                sampleTimer = sampleInterval;
                for (int i = 0; i < holes.Count; i++)
                {
                    var hl = holes[i];
                    Vector3 wp = transform.TransformPoint(hl.local);
                    hl.outsideY = wp.y > seaLevel + 4f ? seaLevel : ocean.GetWaterHeight(wp);
                    holes[i] = hl;
                }
            }

            // Inside water: depth in the hold and its surface (horizontal in the world)
            float depth = Mathf.Min(WaterVolume / holdArea, hull.deckY - hull.keelY);
            float insideY = transform.TransformPoint(new Vector3(waterCg.x, hull.keelY + depth, waterCg.z)).y;

            // Leaks: flow through each hole from the higher water to the lower one
            float inflow = 0f, inPositive = 0f;
            int leaking = 0;
            Vector3 inflowAt = Vector3.zero;
            for (int i = 0; i < holes.Count; i++)
            {
                var hl = holes[i];
                if (hl.local.y > hull.deckY && !Foundering) continue; // above the deck: water on deck runs off through the scuppers
                float y = transform.TransformPoint(hl.local).y;
                float hOut = Mathf.Max(hl.outsideY - y, 0f);
                if (hOut > 0f && !hl.wet) { hl.wet = true; holes[i] = hl; }
                float hIn = WaterVolume > 0f ? Mathf.Max(insideY - y, 0f) : 0f;
                float head = hOut - hIn;
                if (Mathf.Abs(head) < 1e-4f) continue;
                float q = Mathf.Sign(head) * DischargeCoefficient * hl.area * Mathf.Sqrt(2f * g * Mathf.Abs(head)) * leakScale;
                if (q > 0f) q *= underwaterLeakBoost;
                inflow += q;
                if (q > 0f) { leaking++; inPositive += q; inflowAt += hl.local * q; }
            }
            LeakingHoles = leaking;

            float extra = 0f;
            if (Foundering) extra = founderFloodRate;
            float pumps = Foundering || WaterVolume <= 0f ? 0f : pumpRate * (crewOrders != null ? crewOrders.PumpingFactor : 1f);
            PumpFlow = Mathf.Min(pumps, WaterVolume / Mathf.Max(dt, 1e-4f) + Mathf.Max(inflow, 0f));
            if (!Foundering) PlugHoles(dt);
            float dV = (inflow + extra - pumps) * dt;
            Inflow = inflow + extra - pumps;

            // Water coming in lands by its holes first
            float added = (inPositive + extra) * dt;
            if (added > 0f && WaterVolume + added > 0f)
            {
                float positiveFlow = inPositive;
                Vector3 landAt = positiveFlow > 1e-6f ? inflowAt / positiveFlow : waterCg;
                if (extra > 0f) landAt = Vector3.Lerp(landAt, waterCg, extra / (positiveFlow + extra));
                float wNew = Mathf.Min(added / (WaterVolume + added), 1f);
                waterCg.x = Mathf.Lerp(waterCg.x, Mathf.Lerp(hull.centerX, landAt.x, 0.6f), wNew);
                waterCg.z = Mathf.Lerp(waterCg.z, landAt.z, wNew);
            }
            WaterVolume = Mathf.Clamp(WaterVolume + dV, 0f, capacity);

            if (WaterVolume > 0f)
            {
                // Free surface: the water runs to the low side and the low end, with a lag
                depth = Mathf.Min(WaterVolume / holdArea, hull.deckY - hull.keelY);
                Vector3 down = transform.InverseTransformDirection(Vector3.down);
                float up = Mathf.Max(-down.y, 0.2f);
                float h = Mathf.Max(depth, 0.3f);
                float eqX = hull.centerX + Mathf.Clamp(freeSurface * beam * beam / (12f * h) * down.x / up, -0.3f * beam, 0.3f * beam);
                float midZ = (hull.zMin + hull.zMax) * 0.5f;
                float eqZ = midZ + Mathf.Clamp(freeSurface * length * length / (12f * h) * down.z / up, -0.3f * length, 0.3f * length);
                float k = 1f - Mathf.Exp(-dt / Mathf.Max(sloshTime, 0.1f));
                waterCg.x = Mathf.Lerp(waterCg.x, eqX, k);
                waterCg.z = Mathf.Lerp(waterCg.z, eqZ, k);
                waterCg.y = hull.keelY + depth * 0.5f;

                rb.AddForceAtPosition(Vector3.down * (WaterDensity * WaterVolume * g), transform.TransformPoint(waterCg), ForceMode.Force);
            }

            // Foundering: the deck amidships goes under, or she rolls over
            Vector3 deckMid = transform.TransformPoint(new Vector3(hull.centerX, hull.deckY, (hull.zMin + hull.zMax) * 0.5f));
            float waterAtDeck = ocean != null ? ocean.GetWaterHeight(deckMid, 1) : seaLevel;
            if (!Foundering)
            {
                bool deckUnder = waterAtDeck - deckMid.y > founderDeckDepth;
                // Only a flooded ship founders: a wave over a dry ship's deck runs off again
                deckUnderTime = deckUnder && Flooding > founderMinFlooding ? deckUnderTime + dt : 0f;
                if (deckUnder && Flooding <= founderMinFlooding && Time.time > nextDeckWarning)
                {
                    nextDeckWarning = Time.time + 5f;
                    Debug.LogWarning($"[Damage] {name}: deck amidships {waterAtDeck - deckMid.y:F2} m under water with a dry-ish hold " +
                                     $"(flooding {Flooding * 100f:F0}%): deck y {deckMid.y:F2}, water {waterAtDeck:F2}, sea {seaLevel:F2}, " +
                                     $"ship y {transform.position.y:F2}, heel {Heel:F1}°, pitch {transform.eulerAngles.x:F1}°", this);
                }
                if (deckUnderTime > 1.5f || (Mathf.Abs(Heel) > founderHeel && Flooding > 0.3f)) Founder();
            }
            else
            {
                float t = Mathf.Clamp01((Time.time - founderStart) / Mathf.Max(founderTime, 0.1f));
                rb.AddForce(Vector3.down * (rb.mass * g * founderLostBuoyancy * t), ForceMode.Force);
                if (deckMid.y < seaLevel - goneDepth) gameObject.SetActive(false);
            }

            PerfTimer.SetValue(perfKey, WaterVolume);
        }

        /// <summary>
        /// Carpenters at work: they plug the lowest hole below the deck (it leaks the most), then the next; a plugged hole
        /// stops leaking (its mark on the side stays).
        /// </summary>
        /// <summary>Holes below the waterline the carpenters can plug on their own, on normal duties.</summary>
        public int CarpentersCope => Mathf.Max(1, Mathf.RoundToInt(carpentersCope * Mathf.Sqrt(crewOrders != null ? crewOrders.Workforce : 1f)));
        /// <summary>Too many holes below the waterline for the carpenters alone: only all hands to the leaks will stop them.</summary>
        public bool NeedsAllHands => UnderwaterHoles > CarpentersCope;

        void PlugHoles(float dt)
        {
            // Normal duties: a few holes the carpenters plug by themselves, slowly; more and they are overwhelmed
            if ((crewOrders == null || crewOrders.Duty != CrewDuty.Leaks) && NeedsAllHands) return;
            float work = plugRate * (crewOrders != null ? crewOrders.PluggingFactor : 1f) * dt;
            while (work > 0f && holes.Count > 0)
            {
                int best = -1;
                float lowest = float.MaxValue;
                for (int i = 0; i < holes.Count; i++)
                    if (holes[i].local.y <= hull.deckY && holes[i].local.y < lowest) { lowest = holes[i].local.y; best = i; }
                if (best < 0) return;
                var hl = holes[best];
                float done = Mathf.Min(work, hl.area);
                hl.area -= done;
                work -= done;
                if (hl.area <= 1e-5f)
                {
                    holes.RemoveAt(best);
                    Debug.Log($"[Damage] {name}: a hole is plugged ({holes.Count} left)");
                }
                else holes[best] = hl;
            }
        }

        void Founder()
        {
            Foundering = true;
            founderStart = Time.time;
            hull.maskOcean = false; // the deck is under: water must show over it
            Debug.Log($"{name} founders: {WaterVolume:F0} m3 of water, {holes.Count} holes, heel {Heel:F0}°", this);
        }

        /// <summary>
        /// Patches every hole, pumps the hold dry and heals every part. With <paramref name="resetPose"/> the ship goes back
        /// where she started. Without it a ship that was going down (foundering, or heeled / pitched more than
        /// <see cref="refloatTilt"/>) is set upright on the water where she is, on her heading (2026-12-08: a new battle
        /// started while the player's frigate was sinking bow first kept her at -70° trim, under the water).
        /// </summary>
        public void Repair(bool resetPose)
        {
            bool sinking = Foundering || Vector3.Angle(transform.up, Vector3.up) > refloatTilt;
            holes.Clear();
            partDamage.Clear();
            System.Array.Clear(sectionDamage, 0, sectionDamage.Length);
            Crew = crewMax;
            HullHP = hullHPMax;
            nextScatter = 1f - scatterEveryHealth;
            UpdateBattleLook();
            if (cannons != null) cannons.RepairGuns();
            if (sails != null) sails.ClearDamage();
            if (masts != null) masts.Restore();
            WaterVolume = 0f;
            Inflow = 0f;
            PumpFlow = 0f;
            if (crewOrders != null) crewOrders.ResetDuty();
            LeakingHoles = 0;
            Foundering = false;
            deckUnderTime = 0f;
            waterCg = new Vector3(hull.centerX, hull.keelY, (hull.zMin + hull.zMax) * 0.5f);
            hull.maskOcean = startMask;
            if (zones != null) HitEffects.Instance?.ClearHoles(zones);
            if (fire != null) { fire.ExtinguishAll(); fire.ClearMarks(); }
            bool wasGone = !gameObject.activeSelf;
            if (resetPose || wasGone)
            {
                transform.SetPositionAndRotation(startPos, startRot);
                rb.position = startPos;
                rb.rotation = startRot;
                gameObject.SetActive(true);
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            else if (sinking)
            {
                Vector3 fwd = transform.forward;
                fwd.y = 0f;
                if (fwd.sqrMagnitude < 1e-4f) { fwd = transform.up; fwd.y = 0f; }   // standing on her bow or stern
                if (fwd.sqrMagnitude < 1e-4f) fwd = startRot * Vector3.forward;
                Vector3 pos = transform.position;
                pos.y = startPos.y;
                var rot = Quaternion.LookRotation(fwd.normalized, Vector3.up);
                transform.SetPositionAndRotation(pos, rot);
                rb.position = pos;
                rb.rotation = rot;
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                Debug.Log($"[Damage] {name}: was going down — set upright on the water where she was", this);
            }
        }

        /// <summary>Where a repair that resets the pose puts the ship back (a new battle sets it).</summary>
        public void SetHome(Vector3 position, Quaternion rotation)
        {
            startPos = position;
            startRot = rotation;
        }

        /// <summary>Repairs every ship: <paramref name="player"/> where she is, the others back at their start.</summary>
        public static void RepairAll(ShipDamage player)
        {
            foreach (var d in All.ToArray())
                if (d != null) d.Repair(d != player);
        }

        // ------------------------------------------------------------------ status bars

        static Texture2D white;
        static readonly Color BarBack = new Color(0f, 0f, 0f, 0.55f);
        static readonly Color CrewFull = new Color(0.92f, 0.92f, 0.88f), CrewLow = new Color(0.9f, 0.18f, 0.12f);
        static readonly Color HullFull = new Color(0.45f, 0.85f, 0.3f), HullLow = new Color(0.95f, 0.2f, 0.12f);
        static readonly Color WaterColor = new Color(0.25f, 0.55f, 1f), WaterDanger = new Color(0.55f, 0.8f, 1f);
        static readonly Color CanvasColor = new Color(0.9f, 0.82f, 0.64f), CanvasGone = new Color(0.35f, 0.35f, 0.35f, 0.8f);
        string infoText, portText, starboardText;
        static readonly Color GunsOk = new Color(0.95f, 0.93f, 0.88f, 0.95f), GunsLow = new Color(1f, 0.42f, 0.32f, 1f);
        Vector2Int gunsShown = new Vector2Int(-1, -1);
        int infoHoles = -1, infoHeel = int.MinValue;
        bool infoSinking;
        CrewDuty infoDuty;

        /// <summary>GUI y of the bottom of what the status panel drew last (other labels go under it); NaN = not shown.</summary>
        public float StatusBottom { get; private set; } = float.NaN;

        static readonly Color TextColor = new Color(1f, 0.95f, 0.84f, 1f);
        GUIStyle infoStyle;

        /// <summary>
        /// Lowest point of the hull's waterline on screen (GUI y, down), and the ship's centre x. Measured with her
        /// heading only, so the panel doesn't sway with the roll.
        /// </summary>
        bool ShipBottomOnScreen(Camera cam, out float centreX, out float bottomY)
        {
            centreX = bottomY = 0f;
            Vector3 c = cam.WorldToScreenPoint(transform.position);
            if (c.z <= 0f) return false;
            centreX = c.x;
            bottomY = Screen.height - c.y;
            var yaw = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            float hw = beam * 0.5f;
            for (int k = 0; k < 4; k++)
            {
                Vector3 local = new Vector3(hull.centerX + (k % 2 == 0 ? -hw : hw), hull.waterlineY, k < 2 ? hull.zMin : hull.zMax);
                Vector3 p = cam.WorldToScreenPoint(transform.position + yaw * local);
                if (p.z > 0f) bottomY = Mathf.Max(bottomY, Screen.height - p.y);
            }
            return true;
        }

        /// <summary>Her HUD may show: not an enemy, or the enemy the player has picked (M10.6).</summary>
        public bool InFocus
        {
            get
            {
                if (team == null && !TryGetComponent(out team)) return true;
                if (team.team == ShipTeam.PlayerTeam) return true;
                if (shipCamera == null && Camera.main != null) Camera.main.TryGetComponent(out shipCamera);
                return shipCamera != null && shipCamera.PickedEnemy == transform;
            }
        }

        void OnGUI()
        {
            if (!showStatus || Event.current.type != EventType.Repaint) return;
            StatusBottom = float.NaN;
            var cam = Camera.main;
            if (cam == null) return;
            // The ship the camera follows: when an enemy is picked (or she is off the screen) her panel
            // sits in the lower-left corner, full size, so her state is always in sight
            shipCamera ??= cam.GetComponent<SailingGame.CameraControl.ShipCamera>();
            bool own = shipCamera != null && shipCamera.Target == transform;
            if (own && selector == null) selector = GetComponent<TargetSelector>();
            if (!own && !InFocus) return;
            bool onScreen = ShipBottomOnScreen(cam, out float cx, out float shipBottom);
            bool docked = own && ((selector != null && selector.Current != null) || !onScreen || shipBottom > Screen.height - 40f ||
                                  cx < 0f || cx > Screen.width);
            if (!onScreen && !docked) return;
            if (white == null) white = Texture2D.whiteTexture;
            style ??= new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            infoStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 12, alignment = TextAnchor.UpperCenter };

            float distance = Vector3.Distance(cam.transform.position, transform.position);
            float scale = docked ? 1f : Mathf.Clamp(barFullSizeDistance / Mathf.Max(distance, 1f), 0.6f, 1f);
            float w = barWidth * scale, h = Mathf.Max(4f, barHeight * scale), gap = Mathf.Max(3f, 4f * scale);
            float block = h * 4f + gap * 3f;
            if (docked)
            {
                // Lower-left corner, clear of the gun icon and its count on the left
                cx = 24f + 46f + 46f + w * 0.5f;
                shipBottom = Screen.height - 150f;
                infoStyle.fontSize = 12;
                Shadowed(new Rect(cx - 150f, shipBottom - 22f, 300f, 20f), "YOUR SHIP", infoStyle, new Color(TextColor.r, TextColor.g, TextColor.b, 0.7f));
            }
            float x = cx - w * 0.5f, y0 = shipBottom + (docked ? 0f : barGapBelowShip * scale), y = y0;

            // Hull HP: green to red, blinks when low
            float hpShare = HullHealth;
            Color hpColor = Color.Lerp(HullLow, HullFull, hpShare);
            if (hpShare < 0.25f) hpColor.a = 0.6f + 0.4f * Mathf.Sin(Time.time * 8f);
            Bar(x, y, w, h, hpShare, hpColor);
            y += h + gap;
            // Sails: one section per mast, bow first
            int n = Mathf.Max(1, sectionDamage.Length);
            float sg = Mathf.Max(2f, 3f * scale), sw = (w - sg * (n - 1)) / n;
            for (int i = 0; i < n; i++)
            {
                float hp = sectionDamage.Length == 0 ? 1f : MastHealth(i);
                float sx = x + i * (sw + sg);
                Fill(sx - 1f, y - 1f, sw + 2f, h + 2f, BarBack);
                if (hp <= 0f) Fill(sx, y, sw, h, CanvasGone);
                else Fill(sx, y, sw * hp, h, CanvasColor);
            }
            y += h + gap;
            // Crew
            float crew = crewMax > 0 ? Crew / (float)crewMax : 0f;
            Color crewColor = Color.Lerp(CrewLow, CrewFull, crew);
            Bar(x, y, w, h, crew, crewColor);
            y += h + gap;
            // Water: fills up as the ship floods (blinks while it comes in fast)
            float blink = Inflow > 0.3f ? 0.5f + 0.5f * Mathf.Sin(Time.time * 10f) : 0f;
            Bar(x, y, w, h, Foundering ? 1f : Mathf.Clamp01(Flooding), Color.Lerp(WaterColor, WaterDanger, blink));
            y += h + gap;

            int fs = Mathf.RoundToInt(Mathf.Lerp(12f, 16f, (scale - 0.6f) / 0.4f));
            style.fontSize = fs;
            // Guns that can still fire: a gun icon each side of the bars (muzzle outward) with the count beside it
            if (cannons != null)
            {
                int pa = cannons.AliveCount(Broadside.Port), sa = cannons.AliveCount(Broadside.Starboard);
                int pt = cannons.GunCount(Broadside.Port), st = cannons.GunCount(Broadside.Starboard);
                if (pa != gunsShown.x || sa != gunsShown.y || portText == null)
                {
                    gunsShown = new Vector2Int(pa, sa);
                    portText = pa.ToString();
                    starboardText = sa.ToString();
                }
                float ih = Mathf.Max(13f, 20f * scale), iw = ih * 2f, cy = y0 + block * 0.5f, pad = 6f * scale;
                // Port: [count][icon] on the left
                Color pc = pa * 2 < pt ? GunsLow : GunsOk;
                Icon(new Rect(x - pad - iw, cy - ih * 0.5f, iw, ih), false, pc);
                style.alignment = TextAnchor.MiddleRight;
                Shadowed(new Rect(x - pad - iw - 46f, cy - 11f, 44f, 22f), portText, style, pc);
                // Starboard: [icon][count] on the right
                Color scol = sa * 2 < st ? GunsLow : GunsOk;
                Icon(new Rect(x + w + pad, cy - ih * 0.5f, iw, ih), true, scol);
                style.alignment = TextAnchor.MiddleLeft;
                Shadowed(new Rect(x + w + pad + iw + 2f, cy - 11f, 44f, 22f), starboardText, style, scol);
            }

            // Crew: a sailor and how many men are left, under the bars
            if (crewText == null || crewShown != Crew) { crewShown = Crew; crewText = Crew.ToString(); }
            float ch = Mathf.Max(14f, 18f * scale);
            Color crewLabel = crew < 0.35f ? Color.Lerp(CrewLow, TextColor, 0.25f) : TextColor;
            float textW = fs * 0.62f * crewText.Length + 4f;
            float startX = cx - (ch + 3f + textW) * 0.5f;
            DrawShadowedTexture(new Rect(startX, y + 1f, ch, ch), SailingGame.UI.HudIcons.Crew, crewLabel);
            style.alignment = TextAnchor.MiddleLeft;
            Shadowed(new Rect(startX + ch + 3f, y, textW + 20f, ch + 2f), crewText, style, crewLabel);
            y += ch + gap;

            // Small debug line while the balance is tuned
            int heel = Mathf.RoundToInt(Heel);
            var duty = crewOrders != null ? crewOrders.Duty : CrewDuty.Normal;
            if (holes.Count != infoHoles || heel != infoHeel || Foundering != infoSinking || duty != infoDuty)
            {
                infoHoles = holes.Count; infoHeel = heel; infoSinking = Foundering; infoDuty = duty;
                infoText = (Foundering ? "SINKING   " : "") + (duty == CrewDuty.Leaks ? "ALL HANDS: LEAKS   " : "") + $"holes {infoHoles}   heel {infoHeel}°";
            }
            if (holes.Count > 0 || Mathf.Abs(heel) > 2 || Foundering || duty != CrewDuty.Normal)
            {
                infoStyle.fontSize = Mathf.Max(11, fs - 2);
                Shadowed(new Rect(cx - 150f, y, 300f, 20f), infoText, infoStyle,
                         Foundering ? new Color(1f, 0.5f, 0.4f) : new Color(TextColor.r, TextColor.g, TextColor.b, 0.85f));
                y += 18f;
            }
            StatusBottom = y;
        }

        string crewText;
        int crewShown = -1;
        SailingGame.CameraControl.ShipCamera shipCamera;
        ShipTeam team;
        TargetSelector selector;

        static void Shadowed(Rect r, string text, GUIStyle s, Color color)
        {
            s.normal.textColor = new Color(0f, 0f, 0f, 0.75f * color.a);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, s);
            s.normal.textColor = color;
            GUI.Label(r, text, s);
        }

        static void DrawShadowedTexture(Rect r, Texture tex, Color color)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), tex);
            GUI.color = color;
            GUI.DrawTexture(r, tex);
            GUI.color = old;
        }

        static void Bar(float x, float y, float w, float h, float fill, Color color)
        {
            Fill(x - 1f, y - 1f, w + 2f, h + 2f, BarBack);
            Fill(x, y, w * Mathf.Clamp01(fill), h, color);
        }

        /// <summary>The gun icon with a dark shadow; <paramref name="mirror"/> = muzzle to the right.</summary>
        static void Icon(Rect r, bool mirror, Color color)
        {
            var tex = SailingGame.UI.HudIcons.Gun;
            var uv = mirror ? new Rect(1f, 0f, -1f, 1f) : new Rect(0f, 0f, 1f, 1f);
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTextureWithTexCoords(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), tex, uv);
            GUI.color = color;
            GUI.DrawTextureWithTexCoords(r, tex, uv);
            GUI.color = old;
        }

        static void Fill(float x, float y, float w, float h, Color c)
        {
            if (w <= 0f) return;
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(new Rect(x, y, w, h), white);
            GUI.color = old;
        }
    }
}
