using System;
using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using UnityEngine;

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

        /// <summary>Two ships touching now (for the grinding sound): a point between them and how fast they slide.</summary>
        public struct Touch { public ShipTeam a, b; public Vector3 point; public float slide; }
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
            public float radius, waterY;
        }

        readonly List<Outline> outlines = new List<Outline>();
        readonly Dictionary<(int, int), float> lastDamage = new Dictionary<(int, int), float>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (Instance != null) return;
            var go = new GameObject("ShipCollisions");
            DontDestroyOnLoad(go);
            go.AddComponent<ShipCollisions>();
        }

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
        }

        void BuildOutlines()
        {
            int used = 0;
            foreach (var s in ShipTeam.All)
            {
                if (s == null || !s.isActiveAndEnabled || s.Hull == null || s.Body == null || s.Body.isKinematic) continue;
                if (s.Damage != null && s.Damage.Foundering) continue;   // going down: the sea has her
                if (used == outlines.Count) outlines.Add(new Outline());
                var o = outlines[used++];
                o.ship = s; o.hull = s.Hull; o.rb = s.Body; o.damage = s.Damage;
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
            for (int i = 0; i < k; i++)
            {
                float z = Mathf.Lerp(h.zMin, h.zMax, i / (float)(k - 1));
                float w = Mathf.Max(h.HalfWidthAt(z), 0.05f);
                Vector3 a = t.TransformPoint(new Vector3(h.centerX + w, h.waterlineY, z));
                Vector3 b = t.TransformPoint(new Vector3(h.centerX - w, h.waterlineY, z));
                o.pts[i] = new Vector2(a.x, a.z);
                o.pts[2 * k - 1 - i] = new Vector2(b.x, b.z);
                sum += o.pts[i] + o.pts[2 * k - 1 - i];
            }
            o.centre = sum / (2 * k);
            float r = 0f;
            foreach (var p in o.pts) r = Mathf.Max(r, (p - o.centre).sqrMagnitude);
            o.radius = Mathf.Sqrt(r);
            o.waterY = t.TransformPoint(new Vector3(h.centerX, h.waterlineY, (h.zMin + h.zMax) * 0.5f)).y;
        }

        // ------------------------------------------------------------------ one pair

        void Pair(Outline a, Outline b)
        {
            float reach = a.radius + b.radius;
            if ((a.centre - b.centre).sqrMagnitude > reach * reach) return;

            // The deepest point of either outline inside the other. n pushes a away from b
            float depth = 0f;
            Vector2 at = default, n = default;
            Deepest(a, b, ref depth, ref at, ref n, false);
            Deepest(b, a, ref depth, ref at, ref n, true);
            if (depth <= 0f) return;

            Vector3 nW = new Vector3(n.x, 0f, n.y);
            Vector3 p = new Vector3(at.x, 0.5f * (a.waterY + b.waterY), at.y);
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
            float ia = 1f / a.rb.mass, ib = 1f / b.rb.mass;
            float move = Mathf.Min(depth * pushOut, maxPushOut);
            a.rb.position += nW * (move * ia / (ia + ib));
            b.rb.position -= nW * (move * ib / (ia + ib));

            if (closing >= minDamageSpeed) Blow(a, b, p, nW, closing, energy);
        }

        /// <summary>How easily a push along dir at p moves the ship there: 1/m plus the swing about her yaw axis.</summary>
        static float InvMass(Rigidbody rb, Vector3 p, Vector3 dir)
        {
            Vector3 r = p - rb.worldCenterOfMass;
            r.y = 0f;
            float cross = r.x * dir.z - r.z * dir.x;   // (r × dir).y, up to sign
            float yaw = Mathf.Max(rb.inertiaTensor.y, 1f);
            return 1f / Mathf.Max(rb.mass, 1f) + cross * cross / yaw;
        }

        /// <summary>
        /// The point of <paramref name="from"/>'s outline deepest inside <paramref name="into"/> (if deeper than what is
        /// found already): depth, the point, and the normal of into's nearest edge (out of into; flipped when swap, so
        /// it always pushes the first ship of the pair away).
        /// </summary>
        static void Deepest(Outline from, Outline into, ref float depth, ref Vector2 at, ref Vector2 n, bool swap)
        {
            var poly = into.pts;
            float r2 = into.radius * into.radius;
            foreach (var q in from.pts)
            {
                if ((q - into.centre).sqrMagnitude > r2 || !Inside(poly, q)) continue;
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
                    Vector2 en = new Vector2(e.y, -e.x).normalized;
                    if (Vector2.Dot(en, (e0 + e1) * 0.5f - into.centre) < 0f) en = -en;   // out of the hull
                    bn = en;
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
            }
            // The heavier ship takes less of it, the lighter more
            shareStruck *= MassFactor(struck.rb.mass, striker.rb.mass);
            shareStriker *= MassFactor(striker.rb.mass, struck.rb.mass);
            imp.striker = striker.ship;
            imp.struck = struck.ship;
            imp.normal = striker == a ? n : -n;   // from the struck toward the striker

            string how = imp.kind == Kind.Ram ? $"rammed by {striker.ship.name}" : imp.kind == Kind.HeadOn ? "head-on collision" : "collision";
            // The struck ship: planking stove in below the water (not where two sides only grind: only a ram or head on)
            if (struck.damage != null)
                imp.toStruck = struck.damage.TakeCollision(p, imp.normal, -imp.normal, hullHPPerMJ * energy * shareStruck,
                    imp.kind == Kind.Sides ? 0f : holeAreaPerMJ * energy * shareStruck, holeEach, maxHoles,
                    crewPerMJ * energy * shareStruck, gunDamagePerMJ * energy * shareStruck, gunRadius, 0f, how);
            // The striker: her stem is the strongest part of her (no holes), but the bowsprit and the foremast stays go
            if (striker.damage != null)
                imp.toStriker = striker.damage.TakeCollision(p, -imp.normal, imp.normal, hullHPPerMJ * energy * shareStriker,
                    imp.kind == Kind.HeadOn ? holeAreaPerMJ * energy * shareStriker : 0f, holeEach, maxHoles,
                    crewPerMJ * energy * shareStriker, imp.kind == Kind.Ram ? 0f : gunDamagePerMJ * energy * shareStriker, gunRadius,
                    imp.kind == Kind.Sides ? 0f : bowRigPerMJ * energy, imp.kind == Kind.Ram ? $"rammed {struck.ship.name}" : how);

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
            float e = 0.5f * mu * closing * closing * (1f - restitution * restitution) * 1e-6f;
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
