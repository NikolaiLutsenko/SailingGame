using System;
using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.MapGen;
using UnityEngine;
using Random = UnityEngine.Random;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>
    /// Ships running into each other (MECHANICS.md M16). One object for every ship, made when a scene starts.
    /// Not Unity's own contacts: colliders on a ship would change the mass and inertia ShipBuoyancy sets, and a concave
    /// hull can't be on a moving body. Each ship is her waterline in plan instead (the hull's measured half-widths, a
    /// closed outline); every physics step each pair of ships is tested, the deepest point of one inside the other
    /// gives the contact, its depth and the side's normal.
    /// - Response: an impulse along the normal at the contact (little rebound: wood doesn't spring), friction along the
    ///   side, and the overlap pushed out over a few steps. A blow off the centre swings the ship round; the lighter
    ///   ship is thrown harder (the masses are the hulls' real ones, from ShipBuoyancy).
    /// - Damage from the energy the blow takes out of the closing speed (½·μ·v², μ = the pair's effective mass at the
    ///   contact): hull HP, planking stove in below the water, men, guns by the place; the stem of a ship that rams
    ///   breaks her bowsprit and hurts her foremast. A ship ramming with her stem takes a small share; the one struck
    ///   takes it all; head on, both take much; sides grinding take little (the normal speed is small).
    /// - Feedback: <see cref="Collided"/> (sound, camera shake, battle log, the record), splinters and smashed planking.
    /// </summary>
    public class ShipCollisions : MonoBehaviour
    {
        public static ShipCollisions Instance { get; private set; }

        [Header("Contact")]
        [Tooltip("Rebound: share of the closing speed given back (wood doesn't spring)")]
        [Range(0f, 1f)] public float restitution = 0.15f;
        [Tooltip("Friction along the side while the hulls press together")]
        [Range(0f, 1f)] public float friction = 0.3f;
        [Tooltip("Share of the overlap pushed out each physics step")]
        [Range(0f, 1f)] public float pushOut = 0.3f;
        [Tooltip("Never push out more than this per step, m")]
        public float maxPushOut = 0.25f;
        [Tooltip("Points per side of the waterline outline")]
        [Range(8, 64)] public int outlinePoints = 32;

        [Header("Damage (per MJ the blow takes out of the closing speed)")]
        [Tooltip("Below this closing speed the hulls only rub: no damage, m/s")]
        public float minDamageSpeed = 1f;
        [Tooltip("Hull HP per MJ (before the hull's toughness)")]
        public float hullHPPerMJ = 25f;          // 2026-12-08: ÷1.6 (was 40), the user: rams hit too hard
        [Tooltip("Planking stove in below the water, m^2 per MJ (before toughness)")]
        public float holeAreaPerMJ = 0.0075f;    // ÷1.6 (was 0.012)
        [Tooltip("Area of each separate hole, m^2 (a shot hole below the water is ~0.035)")]
        public float holeEach = 0.025f;
        public int maxHoles = 8;
        [Tooltip("Men killed per MJ (crushed, thrown down, spars from above)")]
        public float crewPerMJ = 0.5f;            // ÷1.6 (was 0.8)
        [Tooltip("Damage to each gun near the place, per MJ (a gun is 100)")]
        public float gunDamagePerMJ = 7.5f;       // ÷1.6 (was 12)
        [Tooltip("Guns this near the place are hurt, m")]
        public float gunRadius = 5f;
        [Tooltip("Foremast section damage of a ship that strikes with her stem, per MJ (as from shot: a section is 150)")]
        public float bowRigPerMJ = 3.75f;         // ÷1.6 (was 6)

        [Header("Who takes what")]
        [Tooltip("Share of the bow (of the hull's length) that counts as the stem")]
        [Range(0.05f, 0.4f)] public float stemZone = 0.15f;
        [Tooltip("A ship striking with her stem takes this share of the hull damage (no holes below the water); the one struck takes all")]
        [Range(0f, 1f)] public float strikerShare = 0.3f;
        [Tooltip("Stem to stem: each takes this share")]
        [Range(0f, 1f)] public float headOnShare = 0.7f;
        [Tooltip("Side to side (or a quarter): each takes this share")]
        [Range(0f, 1f)] public float sideShare = 0.5f;
        [Tooltip("Weight: each ship's share × (the other's mass / her own)^this — a heavy ship running down a light one takes " +
                 "less, the light one more (2026-12-08, the user's choice; not strict physics, the usual game rule)")]
        [Range(0f, 1f)] public float massExponent = 0.5f;
        [Tooltip("The weight factor stays within 1/x … x")]
        public float maxMassFactor = 2f;
        [Tooltip("The same pair is not damaged again sooner than this, s (one blow, not a blow each step)")]
        public float damageCooldown = 0.6f;

        [Header("Sea floor: land, shoal, deep water (M16.5, M16.6)")]
        [Tooltip("Ground shallower than this below the sea is land: every ship strikes it (M16.5), m")]
        public float landDepth = 1f;
        /// <summary>A ship grounds in water less than this deeper than she draws (M16.6; by each one's own draught — the user, 2026-12-28), m.</summary>
        public const float KeelRoom = 0.5f;

        [Header("Shore: islands (M16.5)")]
        [Tooltip("Points along the keel tested against the ground")]
        [Range(4, 32)] public int keelPoints = 12;
        [Tooltip("Points along each bilge (85% of the half-width, a little above the keel)")]
        [Range(4, 32)] public int bilgePoints = 10;
        [Tooltip("The bilge points' height above the keel, share of the draft")]
        [Range(0f, 1f)] public float bilgeRise = 0.4f;
        [Tooltip("Rebound off the ground")]
        [Range(0f, 1f)] public float shoreRestitution = 0.1f;
        [Tooltip("Friction along the ground while she touches it (sand and rock drag)")]
        [Range(0f, 1f)] public float shoreFriction = 0.5f;
        [Tooltip("Share of the overlap (along the ground's slope) pushed out each physics step")]
        [Range(0f, 1f)] public float shorePushOut = 0.3f;
        [Tooltip("Never push off the ground more than this per step, m")]
        public float maxShorePush = 0.1f;
        [Tooltip("Below this speed into the ground she only touches: no damage, m/s")]
        public float minShoreSpeed = 1f;
        [Tooltip("Hull lost, share of hullHPMax per (m/s)² of the speed into the ground (on rock; × softBottom on sand or mud)")]
        public float shoreHullShare = 0.002f;   // 2026-12-12 (#104, the user: "one blow took half his hull"): was 0.004
        [Tooltip("At most this share of hullHPMax from one blow")]
        [Range(0f, 1f)] public float maxShoreHullShare = 0.2f;   // 2026-12-12 (#104): was 0.4
        [Tooltip("Sand, mud, beach, grass: this share of the rock's damage, and no holes")]
        [Range(0f, 1f)] public float softBottom = 0.5f;
        [Tooltip("Planking stove in below the water on rock or reef, m² per whole hullHPMax lost (25% → 0.2 m²)")]
        public float shoreHoleArea = 0.8f;
        [Tooltip("From this speed into the ground men die (thrown down, spars from above), m/s")]
        public float shoreCrewSpeed = 4f;
        [Tooltip("Men killed, share of crewMax per m/s above shoreCrewSpeed")]
        public float shoreCrewShare = 0.006f;
        [Tooltip("The same ship is not damaged by the ground again sooner than this, s")]
        public float shoreCooldown = 3f;   // 2026-12-12 (#104): was 1

        [Header("Ice (M21)")]
        [Tooltip("Friction along an iceberg (ice is slippery)")]
        [Range(0f, 1f)] public float bergFriction = 0.15f;
        [Tooltip("Speed lost among the thickest floes (the sails' speed × 1 − this × how thick they lie)")]
        [Range(0f, 1f)] public float floeSpeedLoss = 0.35f;

        [Header("A big ship on a shoal (M16.6), × the share of her keel over it")]
        [Tooltip("Speed lost (the sails' speed × 1 − this)")]
        [Range(0f, 1f)] public float shoalSpeedLoss = 0.55f;
        [Tooltip("Turn rate lost")]
        [Range(0f, 1f)] public float shoalTurnLoss = 0.5f;
        [Tooltip("Hull lost, share of hullHPMax per second at shoalFullSpeed (a quarter of it stopped, up to 1.5x faster)")]
        public float shoalHullPerSec = 0.003f;
        [Tooltip("The speed of the full rates, m/s")]
        public float shoalFullSpeed = 4f;
        [Tooltip("Holes below the waterline per second at shoalFullSpeed (as a shot's: shoalHoleArea each)")]
        public float shoalHolesPerSec = 0.1f;
        [Tooltip("Each such hole, m² (a ball's below the water is ~0.035)")]
        public float shoalHoleArea = 0.035f;
        [Tooltip("Going onto a shoal faster than this: a thud (sound, a jolt of the camera), m/s")]
        public float shoalThudSpeed = 2f;

        [Header("Look")]
        [Tooltip("Splinters per MJ (at most 3x splintersPerHit)")]
        public float splintersPerMJ = 25f;

        public enum Kind { Ram, HeadOn, Sides }

        /// <summary>One blow between two ships.</summary>
        public struct Impact
        {
            public Kind kind;
            /// <summary>With Ram: the ship that struck with her stem; otherwise the first of the pair.</summary>
            public ShipTeam striker, struck;
            public Vector3 point, normal;     // normal: level, from the struck ship toward the striker
            public float speed;               // closing speed along the normal, m/s
            public float energy;              // MJ
            public ShipDamage.CollisionDamage toStriker, toStruck;
        }

        /// <summary>A blow that did damage (closing at minDamageSpeed or more).</summary>
        public static event Action<Impact> Collided;

        /// <summary>A ship running into an island or onto a shoal (M16.5).</summary>
        public struct ShoreImpact
        {
            public ShipTeam ship;
            public Vector3 point, normal;     // point: at the waterline over the contact; normal: level, out to deep water
            public float speed;               // speed into the ground, m/s
            public float energy;              // MJ
            public float share;               // share of hullHPMax lost (before the hull ran out)
            public bool ice;                  // an iceberg (M21.3): rock is set too
            public bool rock;                 // rock, reef or cliff (else sand, mud, beach)
            public SailingGame.MapGen.Biome bottom;
            public ShipDamage.CollisionDamage damage;
        }

        /// <summary>A ship struck the ground at minShoreSpeed or more.</summary>
        public static event Action<ShoreImpact> HitShore;

        /// <summary>A big ship on a shoal (M16.6): on — she went onto it (speed: how fast); off — she is off it (hp, holes: what it cost her).</summary>
        public struct ShoalEvent
        {
            public ShipTeam ship;
            public bool on;
            public Vector3 point;
            public float speed, share, hp;
            public int holes;
        }
        public static event Action<ShoalEvent> Shoal;

        /// <summary>She grounds in water shallower than this, by her own draught (M16.6), m.</summary>
        public static float SafeDepth(ShipHull h) => h != null ? Mathf.Max(1f, h.Draft + KeelRoom) : 1f;

        /// <summary>Two ships touching now (for the grinding sound): a point between them and how fast they slide; b null — the ground.</summary>
        public struct Touch { public ShipTeam a, b; public Vector3 point; public float slide; public bool keel; }   // keel: dragging over a shoal
        public readonly List<Touch> Touching = new List<Touch>();

        class Outline
        {
            public ShipTeam ship;
            public ShipHull hull;
            public Rigidbody rb;
            public ShipDamage damage;
            public ShipHitZones zones;
            public Vector2[] pts = new Vector2[0];
            public Vector2 centre;
            public float radius, waterY, bottomY, topY;
            public bool foundering;
        }

        readonly List<Outline> outlines = new List<Outline>();
        readonly Dictionary<(int, int), float> lastDamage = new Dictionary<(int, int), float>();

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // ------------------------------------------------------------------ every step

        void FixedUpdate()
        {
            using var _ = PerfTimer.Measure("Collisions");
            Touching.Clear();
            BuildOutlines();
            for (int i = 0; i < outlines.Count; i++)
                for (int j = i + 1; j < outlines.Count; j++)
                    Pair(outlines[i], outlines[j]);
            var map = SailingGame.World.IslandMap.Instance;
            if (map != null && map.Map != null)
                using (PerfTimer.Measure("ShoreContact"))
                        for (int i = 0; i < outlines.Count; i++)
                            if (!outlines[i].foundering) Shore(outlines[i], map);
            var ice = SailingGame.World.IceField.Instance;
            if (ice != null && ice.On)
                using (PerfTimer.Measure("IceContact"))
                        for (int i = 0; i < outlines.Count; i++)
                            if (!outlines[i].foundering) Ice(outlines[i], ice);
            if (ice != null && ice.On && ice.Drifts.Count > 0)
                using (PerfTimer.Measure("IceDrift")) IceOnIce(ice);
        }

        void BuildOutlines()
        {
            int used = 0;
            foreach (var s in ShipTeam.All)
            {
                if (s == null || !s.isActiveAndEnabled || s.Hull == null || s.Body == null || s.Body.isKinematic) continue;
                if (used == outlines.Count) outlines.Add(new Outline());
                var o = outlines[used++];
                o.ship = s; o.hull = s.Hull; o.rb = s.Body; o.damage = s.Damage;
                o.foundering = o.damage != null && o.damage.Foundering;
                if (o.zones == null || o.zones.gameObject != s.gameObject) o.zones = s.GetComponent<ShipHitZones>();
                Fill(o);
            }
            if (outlines.Count > used) outlines.RemoveRange(used, outlines.Count - used);
        }

        /// <summary>The waterline in plan, world XZ: down one side from bow to stern and back up the other.</summary>
        void Fill(Outline o)
        {
            int k = Mathf.Max(outlinePoints, 4);
            if (o.pts.Length != 2 * k) o.pts = new Vector2[2 * k];
            var h = o.hull;
            var t = h.transform;
            Vector2 sum = Vector2.zero;
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            for (int i = 0; i < k; i++)
            {
                float z = Mathf.Lerp(h.zMin, h.zMax, i / (float)(k - 1));
                float w = Mathf.Max(h.HalfWidthAt(z), 0.05f);
                Vector3 a = t.TransformPoint(new Vector3(h.centerX + w, h.waterlineY, z));
                Vector3 b = t.TransformPoint(new Vector3(h.centerX - w, h.waterlineY, z));
                o.pts[i] = new Vector2(a.x, a.z);
                o.pts[2 * k - 1 - i] = new Vector2(b.x, b.z);
                sum += o.pts[i] + o.pts[2 * k - 1 - i];
                low = Mathf.Min(low, Mathf.Min(a.y, b.y));
                high = Mathf.Max(high, Mathf.Max(a.y, b.y));
            }
            o.centre = sum / (2 * k);
            float r = 0f;
            foreach (var p in o.pts) r = Mathf.Max(r, (p - o.centre).sqrMagnitude);
            o.radius = Mathf.Sqrt(r);
            o.waterY = t.TransformPoint(new Vector3(h.centerX, h.waterlineY, (h.zMin + h.zMax) * 0.5f)).y;
            // Extend the sampled waterline vertically toward the keel and deck, accounting for heel and pitch.
            float vertical = t.localToWorldMatrix.m11;
            float keel = (h.keelY - h.waterlineY) * vertical;
            float deck = (h.deckY - h.waterlineY) * vertical;
            o.bottomY = low + Mathf.Min(keel, deck);
            o.topY = high + Mathf.Max(keel, deck);
        }

        // ------------------------------------------------------------------ ice (M21)

        readonly Outline berg = new Outline();

        /// <summary>The floes slow her (M21.5); an iceberg stands like a rock and she strikes it (M21.3).</summary>
        void Ice(Outline o, SailingGame.World.IceField ice)
        {
            float thick = 0f;
            var h = o.hull;
            for (int i = 0; i < 3; i++)
                thick += ice.FloesAt(h.transform.TransformPoint(new Vector3(h.centerX, h.waterlineY, Mathf.Lerp(h.zMin, h.zMax, 0.15f + 0.35f * i)))) / 3f;
            if (thick > 0.01f) o.ship.Helm?.SetIce(1f - floeSpeedLoss * thick);

            foreach (int id in ice.Near(o.centre, o.radius))
            {
                var g = ice.Bergs[id];
                Ice(o, ice, true, id, g.outline, g.centre, g.radius, g.mass, 1f);
            }
            foreach (int id in ice.NearFloes(o.centre, o.radius))
            {
                var f = ice.Floes[id];
                Ice(o, ice, false, id, f.outline, f.centre, f.radius, f.mass, FloeBlow);
            }
        }

        /// <summary>A flat floe breaks at its edge where a berg does not: its blow is this much of a berg's as heavy (M21.8).
        /// A constant: the scene keeps a field's first value.</summary>
        const float FloeBlow = 0.4f;

        /// <summary>Ice that gives way (M21.9) takes part of the blow into itself: of the damage it would do standing, and of the
        /// turn it would give her, from the smallest to the largest of it.</summary>
        const float LooseBlow = 0.6f, LooseTurnLeast = 0.25f, LooseTurnMost = 0.45f;

        void Ice(Outline o, SailingGame.World.IceField ice, bool isBerg, int id, Vector2[] outline, Vector2 centre, float radius, float mass, float blow)
        {
            float reach = o.radius + radius;
            if ((o.centre - centre).sqrMagnitude > reach * reach) return;
            berg.pts = outline; berg.centre = centre; berg.radius = radius;
            float depth = 0f;
            Vector2 at = default, n2 = default;
            Deepest(o, berg, ref depth, ref at, ref n2, false);
            Deepest(berg, o, ref depth, ref at, ref n2, true);
            if (depth <= 0f) return;

            Vector3 n = new Vector3(n2.x, 0f, n2.y), p = new Vector3(at.x, o.waterY, at.y);
            var loose = ice.Loose(isBerg, id);
            float turn = loose != null ? Mathf.Lerp(LooseTurnLeast, LooseTurnMost, loose.large) : 1f;
            Vector3 v = o.rb.GetPointVelocity(p);
            if (loose != null) v -= loose.VelocityAt(p);
            v.y = 0f;
            float vn = Vector3.Dot(v, n), k = InvMass(o.rb, p, n, turn);
            if (k > 0f && loose != null) k += loose.InvMass(p, n);
            Vector3 tang = v - n * vn;
            if (v.sqrMagnitude > 0.04f) Touching.Add(new Touch { a = o.ship, b = null, point = p, slide = tang.magnitude });
            if (vn < 0f && k > 0f)
            {
                float j = -(1f + shoreRestitution) * vn / k;
                Vector3 imp = n * j;
                float ts = tang.magnitude;
                if (ts > 0.01f)
                {
                    Vector3 td = tang / ts;
                    float kt = InvMass(o.rb, p, td, turn);
                    if (kt > 0f && loose != null) kt += loose.InvMass(p, td);
                    imp -= td * Mathf.Min(bergFriction * j, kt > 0f ? ts / kt : 0f);
                }
                // nearer her middle, as much as it turns her less
                Vector3 hold = o.rb.worldCenterOfMass;
                hold.y = p.y;
                o.rb.AddForceAtPosition(imp, Vector3.Lerp(hold, p, turn), ForceMode.Impulse);
                loose?.Push(-imp, p);
            }
            // out of each other, the lighter more
            float move = Mathf.Min(depth * pushOut, maxPushOut), hers = 1f;
            if (loose != null)
            {
                hers = CanShift(o.rb) ? loose.mass / (loose.mass + o.rb.mass) : 0f;
                loose.Shift(-n2 * (move * (1f - hers)));
                ice.Settle(loose);
                mass = loose.mass;
                blow *= LooseBlow;
            }
            if (CanShift(o.rb)) o.rb.position += n * (move * hers);

            if (k <= 0f || -vn < minShoreSpeed) return;
            int ship = o.ship.GetInstanceID();
            if (lastShore.TryGetValue(ship, out float last) && Time.time - last < shoreCooldown) return;
            lastShore[ship] = Time.time;
            // a bit of ice gives way where a mountain of it does not: the berg's part of the two masses
            float weight = blow * mass / (mass + o.rb.mass);
            float energy = 0.5f * vn * vn * (1f - shoreRestitution * shoreRestitution) / k * 1e-6f * weight;
            float share = Mathf.Min(shoreHullShare * vn * vn, maxShoreHullShare) * weight;
            GroundBlow(o, Biome.Water, true, true, p, n, -vn, energy, share);
        }

        readonly Outline moving = new Outline();
        readonly List<int> met = new List<int>();

        /// <summary>The ice the ships have set moving: it goes on, and strikes the other ice (M21.9).</summary>
        /// <summary>PerfSweep: a step of the moving ice alone, the game paused.</summary>
        internal void SweepIce() => IceOnIce(SailingGame.World.IceField.Instance);

        void IceOnIce(SailingGame.World.IceField ice)
        {
            ice.Step(Time.fixedDeltaTime);
            for (int i = 0; i < ice.Drifts.Count; i++)      // those struck on the way join the list
            {
                var d = ice.Drifts[i];
                if (!d.Awake) continue;
                for (int kind = 0; kind < 2; kind++)
                {
                    met.Clear();
                    met.AddRange(kind == 0 ? ice.Near(d.centre, d.radius) : ice.NearFloes(d.centre, d.radius));
                    foreach (int k in met)
                        if (d.berg != (kind == 0) || k != d.index) IceOnIce(ice, d, kind == 0, k);
                }
            }
        }

        void IceOnIce(SailingGame.World.IceField ice, SailingGame.World.IceDrift a, bool isBerg, int k)
        {
            if (isBerg) { var g = ice.Bergs[k]; berg.pts = g.outline; berg.centre = g.centre; berg.radius = g.radius; }
            else { var f = ice.Floes[k]; berg.pts = f.outline; berg.centre = f.centre; berg.radius = f.radius; }
            float reach = a.radius + berg.radius;
            if ((a.centre - berg.centre).sqrMagnitude > reach * reach) return;
            moving.pts = a.berg ? ice.Bergs[a.index].outline : ice.Floes[a.index].outline;
            moving.centre = a.centre; moving.radius = a.radius;
            float depth = 0f;
            Vector2 at = default, n2 = default;
            Deepest(moving, berg, ref depth, ref at, ref n2, false);
            Deepest(berg, moving, ref depth, ref at, ref n2, true);
            if (depth < 0.02f) return;

            var b = ice.Loose(isBerg, k);
            Vector3 n = new Vector3(n2.x, 0f, n2.y), p = new Vector3(at.x, 0f, at.y);
            Vector3 v = a.VelocityAt(p) - (b != null ? b.VelocityAt(p) : Vector3.zero);
            float vn = Vector3.Dot(v, n);
            if (vn < 0f)
            {
                Vector3 imp = n * (-1.1f * vn / (a.InvMass(p, n) + (b != null ? b.InvMass(p, n) : 0f)));
                a.Push(imp, p);
                b?.Push(-imp, p);
            }
            float move = Mathf.Min(depth * pushOut, maxPushOut), part = b != null ? b.mass / (a.mass + b.mass) : 1f;
            a.Shift(n2 * (move * part));
            ice.Settle(a);
            if (b == null) return;
            b.Shift(-n2 * (move * (1f - part)));
            ice.Settle(b);
        }

        // ------------------------------------------------------------------ one pair

        void Pair(Outline a, Outline b)
        {
            float reach = a.radius + b.radius;
            if ((a.centre - b.centre).sqrMagnitude > reach * reach) return;

            float contactY = 0.5f * (a.waterY + b.waterY);
            if (a.foundering || b.foundering)
            {
                // A sinking hull is still an obstacle until the other hull can pass above it.
                float bottom = Mathf.Max(a.bottomY, b.bottomY);
                float top = Mathf.Min(a.topY, b.topY);
                if (bottom >= top) return;
                contactY = Mathf.Clamp(contactY, bottom, top);
            }

            // The deepest point of either outline inside the other. n pushes a away from b
            float depth = 0f;
            Vector2 at = default, n = default;
            Deepest(a, b, ref depth, ref at, ref n, false);
            Deepest(b, a, ref depth, ref at, ref n, true);
            if (depth <= 0f) return;

            Vector3 nW = new Vector3(n.x, 0f, n.y);
            Vector3 p = new Vector3(at.x, contactY, at.y);
            Vector3 va = a.rb.GetPointVelocity(p), vb = b.rb.GetPointVelocity(p);
            Vector3 rel = va - vb;
            rel.y = 0f;
            float vn = Vector3.Dot(rel, nW);   // < 0: closing

            float ka = InvMass(a.rb, p, nW), kb = InvMass(b.rb, p, nW);
            float k = ka + kb;
            Vector3 tang = rel - nW * vn;
            Touching.Add(new Touch { a = a.ship, b = b.ship, point = p, slide = tang.magnitude });

            float energy = 0f, closing = 0f;
            if (vn < 0f && k > 0f)
            {
                closing = -vn;
                float j = -(1f + restitution) * vn / k;
                Vector3 imp = nW * j;
                // Friction along the side, at most what stops the sliding
                float ts = tang.magnitude;
                if (ts > 0.01f)
                {
                    Vector3 td = tang / ts;
                    float kt = InvMass(a.rb, p, td) + InvMass(b.rb, p, td);
                    imp -= td * Mathf.Min(friction * j, kt > 0f ? ts / kt : 0f);
                }
                a.rb.AddForceAtPosition(imp, p, ForceMode.Impulse);
                b.rb.AddForceAtPosition(-imp, p, ForceMode.Impulse);
                energy = 0.5f * vn * vn * (1f - restitution * restitution) / k * 1e-6f;   // MJ
            }

            // Out of each other, the lighter more
            float ia = CanShift(a.rb) ? 1f / a.rb.mass : 0f;
            float ib = CanShift(b.rb) ? 1f / b.rb.mass : 0f;
            float move = Mathf.Min(depth * pushOut, maxPushOut);
            if (ia > 0f) a.rb.position += nW * (move * ia / (ia + ib));
            if (ib > 0f) b.rb.position -= nW * (move * ib / (ia + ib));

            if (closing >= minDamageSpeed) Blow(a, b, p, nW, closing, energy);
        }

        /// <summary>How easily a push along dir at p moves the ship there: 1/m plus the swing about her yaw axis.</summary>
        /// <param name="turn">the share of the arm a push acts with (ice that gives way: less than 1)</param>
        static float InvMass(Rigidbody rb, Vector3 p, Vector3 dir, float turn = 1f)
        {
            if (!CanShift(rb)) return 0f;
            Vector3 r = p - rb.worldCenterOfMass;
            r.y = 0f;
            float cross = r.x * dir.z - r.z * dir.x;   // (r × dir).y, up to sign
            float yaw = Mathf.Max(rb.inertiaTensor.y, 1f);
            return 1f / Mathf.Max(rb.mass, 1f) + turn * cross * cross / yaw;
        }

        static bool CanShift(Rigidbody rb)
        {
            const RigidbodyConstraints horizontal = RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezePositionZ;
            return (rb.constraints & horizontal) != horizontal;
        }

        /// <summary>
        /// The point of <paramref name="from"/>'s outline deepest inside <paramref name="into"/> (if deeper than what is
        /// found already): depth, the point, and the normal of into's nearest edge (out of into; flipped when swap, so
        /// it always pushes the first ship of the pair away).
        /// </summary>
        static void Deepest(Outline from, Outline into, ref float depth, ref Vector2 at, ref Vector2 n, bool swap)
        {
            var poly = into.pts;
            float r2 = into.radius * into.radius, turn = 0f;   // turn: which way the outline goes round (it may bend in, as an iceberg's)
            foreach (var q in from.pts)
            {
                if ((q - into.centre).sqrMagnitude > r2 || !Inside(poly, q)) continue;
                if (turn == 0f)
                {
                    for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++) turn += poly[j].x * poly[i].y - poly[i].x * poly[j].y;
                    turn = turn < 0f ? -1f : 1f;
                }
                float best = float.MaxValue;
                Vector2 bn = default;
                for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                {
                    Vector2 e0 = poly[j], e1 = poly[i], e = e1 - e0;
                    float len2 = e.sqrMagnitude;
                    if (len2 < 1e-6f) continue;
                    float s = Mathf.Clamp01(Vector2.Dot(q - e0, e) / len2);
                    float d = (q - (e0 + e * s)).magnitude;
                    if (d >= best) continue;
                    best = d;
                    bn = new Vector2(e.y, -e.x).normalized * turn;   // out of the outline
                }
                if (best == float.MaxValue || best <= depth) continue;
                depth = best;
                at = q;
                n = swap ? -bn : bn;
            }
        }

        static bool Inside(Vector2[] poly, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                if ((poly[i].y > p.y) != (poly[j].y > p.y) &&
                    p.x < (poly[j].x - poly[i].x) * (p.y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                    inside = !inside;
            return inside;
        }

        // ------------------------------------------------------------------ the blow

        /// <summary>Is the point in the ship's stem zone (the fore part of her length)?</summary>
        bool AtStem(ShipHull h, Vector3 world)
        {
            float z = h.transform.InverseTransformPoint(world).z;
            float fore = h.bowSign > 0f ? Mathf.InverseLerp(h.zMin, h.zMax, z) : Mathf.InverseLerp(h.zMax, h.zMin, z);
            return fore >= 1f - stemZone;
        }

        void Blow(Outline a, Outline b, Vector3 p, Vector3 n, float closing, float energy)
        {
            var key = a.ship.GetInstanceID() < b.ship.GetInstanceID()
                ? (a.ship.GetInstanceID(), b.ship.GetInstanceID()) : (b.ship.GetInstanceID(), a.ship.GetInstanceID());
            if (lastDamage.TryGetValue(key, out float last) && Time.time - last < damageCooldown) return;
            lastDamage[key] = Time.time;

            bool stemA = AtStem(a.hull, p), stemB = AtStem(b.hull, p);
            var imp = new Impact { point = p, speed = closing, energy = energy };
            Outline striker = a, struck = b;
            float shareStriker, shareStruck;
            if (stemA != stemB)
            {
                imp.kind = Kind.Ram;
                if (stemB) { striker = b; struck = a; }
                shareStriker = strikerShare;
                shareStruck = 1f;
            }
            else
            {
                imp.kind = stemA ? Kind.HeadOn : Kind.Sides;
                shareStriker = shareStruck = stemA ? headOnShare : sideShare;
                // Neither is the striker: a is (her place in ShipTeam.All). A ship re-enabled after sinking goes to the end
                // of that list, so on the arena with a roll seed the lower side is a (issue 96): head on only the
                // "striker" loses her bowsprit (bowRigPerMJ), and that must not hang on the last battle
                if (BattleRng.On && b.ship.team < a.ship.team) { striker = b; struck = a; }
            }
            // The heavier ship takes less of it, the lighter more
            shareStruck *= MassFactor(struck.rb.mass, striker.rb.mass);
            shareStriker *= MassFactor(striker.rb.mass, struck.rb.mass);
            // #117: the ram's knob, on what the blow does (the wreckage and the log keep the blow's own energy)
            float ram = SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Ram);
            imp.striker = striker.ship;
            imp.struck = struck.ship;
            imp.normal = striker == a ? n : -n;   // from the struck toward the striker

            string how = imp.kind == Kind.Ram ? $"rammed by {striker.ship.name}" : imp.kind == Kind.HeadOn ? "head-on collision" : "collision";
            // The struck ship: planking stove in below the water (not where two sides only grind: only a ram or head on)
            if (struck.damage != null)
                imp.toStruck = struck.damage.TakeCollision(p, imp.normal, -imp.normal, hullHPPerMJ * ram * energy * shareStruck,
                    imp.kind == Kind.Sides ? 0f : holeAreaPerMJ * ram * energy * shareStruck, holeEach, maxHoles,
                    crewPerMJ * ram * energy * shareStruck, gunDamagePerMJ * ram * energy * shareStruck, gunRadius, 0f, how);
            // The striker: her stem is the strongest part of her (no holes), but the bowsprit and the foremast stays go
            if (striker.damage != null)
                imp.toStriker = striker.damage.TakeCollision(p, -imp.normal, imp.normal, hullHPPerMJ * ram * energy * shareStriker,
                    imp.kind == Kind.HeadOn ? holeAreaPerMJ * ram * energy * shareStriker : 0f, holeEach, maxHoles,
                    crewPerMJ * ram * energy * shareStriker, imp.kind == Kind.Ram ? 0f : gunDamagePerMJ * ram * energy * shareStriker, gunRadius,
                    imp.kind == Kind.Sides ? 0f : bowRigPerMJ * ram * energy, imp.kind == Kind.Ram ? $"rammed {struck.ship.name}" : how);

            Wreckage(struck, p, imp.normal, energy * shareStruck, striker.rb.GetPointVelocity(p), imp.kind, imp.kind == Kind.HeadOn);
            Wreckage(striker, p, -imp.normal, energy * shareStriker, struck.rb.GetPointVelocity(p), imp.kind, imp.kind != Kind.Sides);

            Debug.Log($"[Collision] {Describe(imp)}");
            Collided?.Invoke(imp);
        }

        /// <summary>(other / own mass)^massExponent, within 1/maxMassFactor … maxMassFactor.</summary>
        float MassFactor(float own, float other)
        {
            float f = Mathf.Pow(Mathf.Max(other, 1f) / Mathf.Max(own, 1f), massExponent);
            float m = Mathf.Max(maxMassFactor, 1f);
            return Mathf.Clamp(f, 1f / m, m);
        }

        /// <summary>
        /// Splinters out of the side and the mark of the blow (not shot holes: HitEffects.CrushMark): the struck side stove
        /// in along the planking, longer the harder the blow; the striker's stem a short tall patch; sides grinding a long
        /// low scrape.
        /// </summary>
        void Wreckage(Outline o, Vector3 p, Vector3 outward, float energy, Vector3 carrier, Kind kind, bool stem)
        {
            var fx = HitEffects.Instance;
            if (fx == null || energy <= 0.05f) return;
            fx.Splinters(p + Vector3.up * 1.2f, outward + Vector3.up * 0.4f, carrier,
                         Mathf.Clamp(Mathf.RoundToInt(splintersPerMJ * energy), 8, fx.splintersPerHit * 3));
            if (o.zones == null || o.zones.HullCollider == null) return;
            float length, height, up;
            if (stem) { length = Mathf.Clamp(1f + 0.05f * energy, 1f, 2.2f); height = Mathf.Clamp(1.2f + 0.05f * energy, 1.2f, 2.5f); up = 1.2f; }
            else if (kind == Kind.Sides) { length = Mathf.Clamp(3f + 0.4f * energy, 3f, 9f); height = 0.6f; up = 1.5f; }
            else { length = Mathf.Clamp(2f + 0.2f * energy, 2f, 7f); height = Mathf.Clamp(0.9f + 0.04f * energy, 0.9f, 2f); up = 0.8f; }
            Vector3 from = p + outward * 8f + Vector3.up * up;
            if (o.zones.SyncOnce()) Physics.SyncTransforms();
            if (o.zones.HullCollider.Raycast(new Ray(from, -outward), out var hit, 16f))
                fx.CrushMark(o.zones, hit.point, hit.normal, length, height);
        }

        public static string Describe(in Impact i)
        {
            string Part(ShipTeam s, in ShipDamage.CollisionDamage d) =>
                $"{(s != null ? s.name : "?")} −{d.hp:F0} HP" +
                (d.holes > 0 ? $", {d.holes} holes below water ({d.holeArea:F2} m²)" : "") +
                (d.crew > 0 ? $", {d.crew} killed" : "") + (d.guns > 0 ? $", {d.guns} guns" : "") +
                (d.rig > 0.05f ? $", foremast −{d.rig:F0}%" : "") + (d.mastDown ? " (DOWN)" : "");
            string what = i.kind == Kind.Ram ? $"{i.striker.name} rams {i.struck.name}" :
                          i.kind == Kind.HeadOn ? $"{i.striker.name} and {i.struck.name} collide head on" :
                          $"{i.striker.name} and {i.struck.name} collide";
            return $"{what} at {i.speed:F1} m/s ({i.energy:F1} MJ): {Part(i.struck, i.toStruck)}; {Part(i.striker, i.toStriker)}";
        }

        // ------------------------------------------------------------------ the shore (M16.5)

        readonly Dictionary<int, float> lastShore = new Dictionary<int, float>();

        class ShoalState { public bool on; public float since, hp, acc; public int holes; public Vector3 point; }
        readonly Dictionary<int, ShoalState> shoals = new Dictionary<int, ShoalState>();
        static readonly int RngShoalHole = BattleRng.Key("shoal hole"), RngShoalZ = BattleRng.Key("shoal z"), RngShoalSide = BattleRng.Key("shoal side");
        readonly List<(int, int)> forget = new List<(int, int)>();

        /// <summary>
        /// A ship set right for a new battle (ShipDamage.Repair): what this keeps of her by instance id — the cooldowns of
        /// her blows (ships, the shore) and her shoal state — is forgotten, so nothing of the last battle carries into the
        /// next (issue 96: a collision just before the end skipped the first blow of the next battle; the AI read LastBlow).
        /// </summary>
        public void Forget(ShipTeam ship)
        {
            if (ship == null) return;
            int id = ship.GetInstanceID();
            lastShore.Remove(id);
            shoals.Remove(id);
            forget.Clear();
            foreach (var k in lastDamage.Keys) if (k.Item1 == id || k.Item2 == id) forget.Add(k);
            foreach (var k in forget) lastDamage.Remove(k);
        }

        /// <summary>
        /// The ship's bottom against the islands' ground (M16.5, M16.6): points along the keel and both bilges, moving with
        /// her heel and pitch, over the terrain. Three kinds of sea floor: land (shallower than landDepth), shoal (to
        /// her SafeDepth), deep water. Land every ship strikes: the deepest point over it is the contact (her bottom counts no
        /// deeper than landDepth — the hull is struck at the land's edge); its normal is the
        /// ground's slope, level (downhill, out to deep water). The ground doesn't move: an impulse stops her way into it (a
        /// little below the waterline, so she pitches and heels with the blow), friction drags along it, and she is pushed
        /// back off along the slope; a blow at minShoreSpeed or more does damage (<see cref="ShoreBlow"/>). A keel
        /// over a shoal: <see cref="OnShoal"/>.
        /// </summary>
        void Shore(Outline o, SailingGame.World.IslandMap map)
        {
            var h = o.hull;
            var t = h.transform;
            int nk = Mathf.Max(keelPoints, 2), nb = Mathf.Max(bilgePoints, 2);
            float bilgeY = h.keelY + bilgeRise * (h.waterlineY - h.keelY);
            float floorY = -Mathf.Max(landDepth, 0f), afloat = SafeDepth(h);
            float best = 0f;
            int shoalN = 0;
            Vector3 at = default, gn = Vector3.up, shoalAt = default;
            for (int i = 0; i < nk + 2 * nb; i++)
            {
                Vector3 local;
                if (i < nk) local = new Vector3(h.centerX, h.keelY, Mathf.Lerp(h.zMin, h.zMax, i / (float)(nk - 1)));
                else
                {
                    int b = i - nk;
                    float side = b < nb ? 1f : -1f;
                    float z = Mathf.Lerp(h.zMin, h.zMax, (b % nb) / (float)(nb - 1));
                    local = new Vector3(h.centerX + side * 0.85f * h.HalfWidthAt(z), bilgeY, z);
                }
                Vector3 w = t.TransformPoint(local);
                if (!map.SurfaceAt(w, out float gy, out Vector3 nrm, out _)) continue;
                if (i < nk && -gy < afloat) { shoalN++; shoalAt = w; }
                float d = gy - Mathf.Max(w.y, floorY);
                if (d <= best) continue;
                best = d; at = w; gn = nrm;
            }
            OnShoal(o, shoalN / (float)nk, shoalAt);
            if (best <= 0f) return;
            o.ship.Helm?.SetAground(at);

            // The blow lands a quarter of the draft below the waterline (at the keel itself it would roll her over)
            Vector3 p = new Vector3(at.x, Mathf.Lerp(Mathf.Max(at.y, floorY), o.waterY, 0.75f), at.z);
            Vector3 v = o.rb.GetPointVelocity(p);
            v.y = 0f;
            Vector3 n = new Vector3(gn.x, 0f, gn.z);
            float slope = n.magnitude / Mathf.Max(gn.y, 0.05f);   // tan of the ground's slope
            if (n.sqrMagnitude < 0.0025f)
            {
                // Flat ground under her: it stops her way, whichever way that is
                if (v.sqrMagnitude < 0.01f) return;
                n = -v.normalized;
                slope = 0f;
            }
            else n.Normalize();

            float vn = Vector3.Dot(v, n);   // < 0: into the ground
            float k = InvMass(o.rb, p, n);
            Vector3 tang = v - n * vn;
            if (v.sqrMagnitude > 0.04f) Touching.Add(new Touch { a = o.ship, b = null, point = p, slide = tang.magnitude });

            float energy = 0f, closing = 0f;
            if (vn < 0f && k > 0f)
            {
                closing = -vn;
                float j = -(1f + shoreRestitution) * vn / k;
                Vector3 imp = n * j;
                float ts = tang.magnitude;
                if (ts > 0.01f)
                {
                    Vector3 td = tang / ts;
                    float kt = InvMass(o.rb, p, td);
                    imp -= td * Mathf.Min(shoreFriction * j, kt > 0f ? ts / kt : 0f);
                }
                o.rb.AddForceAtPosition(imp, p, ForceMode.Impulse);
                energy = 0.5f * vn * vn * (1f - shoreRestitution * shoreRestitution) / k * 1e-6f;   // MJ
            }

            // Back off the ground along its slope: the level distance to where it is as deep as her bottom there
            float across = best / Mathf.Max(slope, 0.2f);
            if (CanShift(o.rb)) o.rb.position += n * Mathf.Min(across * shorePushOut, maxShorePush);

            if (closing < minShoreSpeed) return;
            int id = o.ship.GetInstanceID();
            if (lastShore.TryGetValue(id, out float last) && Time.time - last < shoreCooldown) return;
            lastShore[id] = Time.time;
            ShoreBlow(o, map, at, n, closing, energy);
        }

        /// <summary>
        /// A big ship with <paramref name="share"/> of her keel over a shoal (M16.6): slower and slower to turn
        /// (ShipHelmControl.SetShoal), the hull worn away bit by bit (a share of hullHPMax a second, by her speed), now and
        /// then a hole below the waterline as from a shot, the keel heard dragging. Going on and coming off are events
        /// (<see cref="Shoal"/>: the log, the record, a thud).
        /// </summary>
        void OnShoal(Outline o, float share, Vector3 point)
        {
            int id = o.ship.GetInstanceID();
            if (!shoals.TryGetValue(id, out var st)) shoals[id] = st = new ShoalState();
            Vector3 vel = o.rb.linearVelocity;
            vel.y = 0f;
            float speed = vel.magnitude;
            if (share <= 0f)
            {
                if (st.on)
                {
                    st.on = false;
                    Debug.Log($"[Shoal] {o.ship.name} is off the shoal after {Time.time - st.since:F0} s: −{st.hp:F0} HP, {st.holes} holes below water");
                    Shoal?.Invoke(new ShoalEvent { ship = o.ship, on = false, point = st.point, speed = speed, hp = st.hp, holes = st.holes });
                }
                return;
            }
            st.point = point;
            if (!st.on)
            {
                st.on = true; st.since = Time.time; st.hp = 0f; st.acc = 0f; st.holes = 0;
                Debug.Log($"[Shoal] {o.ship.name} runs onto a shoal at {speed:F1} m/s ({share * 100f:F0}% of the keel over it, draft {o.hull.Draft:F1} m)");
                Shoal?.Invoke(new ShoalEvent { ship = o.ship, on = true, point = point, speed = speed, share = share });
            }
            o.ship.Helm?.SetShoal(1f - shoalSpeedLoss * share, 1f - shoalTurnLoss * share);
            if (speed > 0.2f) Touching.Add(new Touch { a = o.ship, b = null, point = point, slide = speed, keel = true });
            if (o.damage == null) return;

            float pace = share * (0.25f + 0.75f * Mathf.Min(speed / Mathf.Max(shoalFullSpeed, 0.1f), 1.5f));
            float dt = Time.fixedDeltaTime;
            st.acc += shoalHullPerSec * pace * dt * o.damage.hullHPMax;
            // (her own throws: BattleRng, issue 96 — plain Random off)
            int team = o.ship.team;
            bool hole = BattleRng.Value(team, BattleRng.Src.Shoal, RngShoalHole) < shoalHolesPerSec * pace * dt;
            if (st.acc < 5f && !hole) return;   // the hull a few HP at a time (not every step), a hole when it comes
            // A hole: low in one side, somewhere along the part of the keel over the shoal
            var h = o.hull;
            float z = h.transform.InverseTransformPoint(point).z + BattleRng.Range(team, BattleRng.Src.Shoal, -0.15f, 0.15f, RngShoalZ) * h.Length;
            z = Mathf.Clamp(z, h.zMin + 1f, h.zMax - 1f);
            float side = BattleRng.Value(team, BattleRng.Src.Shoal, RngShoalSide) < 0.5f ? 1f : -1f;
            Vector3 at = h.transform.TransformPoint(new Vector3(h.centerX + side * h.HalfWidthAt(z), h.waterlineY, z));
            Vector3 outward = h.transform.TransformDirection(new Vector3(side, 0f, 0f));
            var d = o.damage.TakeCollision(at, outward, -outward, st.acc, hole ? shoalHoleArea : 0f, shoalHoleArea, 1, 0f, 0f, gunRadius, 0f,
                                           "aground on a shoal", tough: false);
            st.hp += d.hp;
            st.holes += d.holes;
            st.acc = 0f;
            if (d.holes > 0) Debug.Log($"[Shoal] {o.ship.name}: the shoal opens a hole below the water ({shoalHoleArea:F3} m²); −{st.hp:F0} HP on it so far");
        }

        /// <summary>
        /// The ground struck at <paramref name="speed"/> m/s (M16.5): hull lost = shoreHullShare × speed² of her hullHPMax
        /// (at most maxShoreHullShare; × softBottom on sand, mud or beach), planking stove in below the water on rock or
        /// reef, men killed above shoreCrewSpeed. Splinters, water thrown up, the side or stem stove in (as a ram's).
        /// </summary>
        void ShoreBlow(Outline o, SailingGame.World.IslandMap map, Vector3 contact, Vector3 n, float speed, float energy)
        {
            var bottom = map.BiomeAt(contact);
            bool rock = bottom == Biome.Rock || bottom == Biome.Cliff || bottom == Biome.Reef || bottom == Biome.SeabedRock;
            GroundBlow(o, bottom, rock, false, contact, n, speed, energy, Mathf.Min(shoreHullShare * speed * speed, maxShoreHullShare) * (rock ? 1f : softBottom));
        }

        /// <summary>The blow of something that does not move: the ground, or an iceberg (M21.3).</summary>
        void GroundBlow(Outline o, Biome bottom, bool rock, bool ice, Vector3 contact, Vector3 n, float speed, float energy, float share)
        {
            using var perf = PerfTimer.Measure("GroundBlow");
            var imp = new ShoreImpact
            {
                ship = o.ship, point = new Vector3(contact.x, o.waterY, contact.z), normal = n,
                speed = speed, energy = energy, share = share, rock = rock, ice = ice, bottom = bottom,
            };
            if (o.damage != null)
            {
                float crew = speed > shoreCrewSpeed ? shoreCrewShare * (speed - shoreCrewSpeed) * o.damage.crewMax : 0f;
                imp.damage = o.damage.TakeCollision(imp.point, -n, -n, share * o.damage.hullHPMax, rock ? shoreHoleArea * share : 0f,
                    holeEach, maxHoles, crew, 0f, gunRadius, 0f, ice ? "struck an iceberg" : rock ? "struck the rocks" : "ran aground", tough: false);
            }

            var fx = HitEffects.Instance;
            float pct = share * 100f;
            if (fx != null && pct >= 0.5f && !SailingGame.Core.Looks.Off)
            {
                fx.Splinters(imp.point + Vector3.up * 1.2f, -n + Vector3.up * 0.6f, Vector3.zero,
                             Mathf.Clamp(Mathf.RoundToInt(splintersPerMJ * energy * (rock ? 1f : 0.4f)), 8, fx.splintersPerHit * 3));
                if (o.zones != null && o.zones.HullCollider != null)
                {
                    // Rock stoves her in like a ram; sand and mud only scrape her low along the side
                    float length = rock ? Mathf.Clamp(2f + 0.2f * pct, 2f, 7f) : Mathf.Clamp(3f + 0.15f * pct, 3f, 6f);
                    float height = rock ? Mathf.Clamp(0.9f + 0.05f * pct, 0.9f, 2f) : 0.6f;
                    Vector3 from = imp.point - n * 8f + Vector3.up * (rock ? 0.8f : 0.3f);
                    if (o.zones.SyncOnce()) Physics.SyncTransforms();
                    if (o.zones.HullCollider.Raycast(new Ray(from, n), out var hit, 16f))
                        fx.CrushMark(o.zones, hit.point, hit.normal, length, height);
                }
            }
            var balls = CannonballSystem.Instance;
            if (balls != null)
            {
                float power = Mathf.Clamp(speed / 8f, 0.3f, 1.2f) * (rock ? 1f : 0.7f);
                Vector3 side = Vector3.Cross(Vector3.up, n);
                balls.Splash(imp.point - n * 1.5f + side * 2f, -n * speed, power);
                balls.Splash(imp.point - n * 1.5f - side * 2f, -n * speed, power * 0.8f);
            }

            Debug.Log($"[Collision] {Describe(imp)}");
            HitShore?.Invoke(imp);
        }

        public static string Describe(in ShoreImpact i)
        {
            var d = i.damage;
            return $"{(i.ship != null ? i.ship.name : "?")} {(i.ice ? "strikes an iceberg" : i.rock ? $"strikes the rocks ({i.bottom})" : $"runs aground ({i.bottom})")} at {i.speed:F1} m/s " +
                   $"({i.energy:F1} MJ): −{d.hp:F0} HP ({i.share * 100f:F1}% of max)" +
                   (d.holes > 0 ? $", {d.holes} holes below water ({d.holeArea:F2} m²)" : "") + (d.crew > 0 ? $", {d.crew} killed" : "");
        }

        // ------------------------------------------------------------------ for the AI

        /// <summary>
        /// What a ram would do, as the collision itself reckons it (the same numbers): closing at
        /// <paramref name="closing"/> m/s along the normal, the stem of <paramref name="striker"/> into the side of
        /// <paramref name="struck"/> near her middle (no swing). Hull HP to her and to us, holes' area to her.
        /// </summary>
        public void Reckon(ShipTeam striker, ShipTeam struck, float closing, out float hpToStruck, out float hpToStriker, out float holesToStruck)
        {
            hpToStruck = hpToStriker = holesToStruck = 0f;
            if (striker == null || struck == null || striker.Body == null || struck.Body == null || closing < minDamageSpeed) return;
            float ma = striker.Body.mass, mb = struck.Body.mass;
            float mu = ma * mb / Mathf.Max(ma + mb, 1f);
            float e = 0.5f * mu * closing * closing * (1f - restitution * restitution) * 1e-6f * SailingGame.Core.CombatTune.Get(SailingGame.Core.Knob.Ram);
            float tStruck = struck.Damage != null ? Mathf.Max(struck.Damage.hullToughness, 0.1f) : 1f;
            float tStriker = striker.Damage != null ? Mathf.Max(striker.Damage.hullToughness, 0.1f) : 1f;
            float fStruck = MassFactor(mb, ma), fStriker = MassFactor(ma, mb);
            hpToStruck = hullHPPerMJ * e * fStruck / tStruck;
            hpToStriker = hullHPPerMJ * e * strikerShare * fStriker / tStriker;
            holesToStruck = holeAreaPerMJ * e * fStruck / tStruck;
        }

        /// <summary>When a ship last did damage by running into another (-inf if never).</summary>
        public float LastBlow(ShipTeam a, ShipTeam b)
        {
            if (a == null || b == null) return float.NegativeInfinity;
            var key = a.GetInstanceID() < b.GetInstanceID() ? (a.GetInstanceID(), b.GetInstanceID()) : (b.GetInstanceID(), a.GetInstanceID());
            return lastDamage.TryGetValue(key, out float t) ? t : float.NegativeInfinity;
        }
    }
}
