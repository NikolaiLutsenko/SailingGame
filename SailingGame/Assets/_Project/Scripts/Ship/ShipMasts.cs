using System;
using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Masts that can be shot away (any ship; the masts are cut out of the model by the scene builder).
    /// When a mast's section is done (<see cref="ShipDamage"/>) it snaps at the cut and topples like a falling rod,
    /// away from the shot that finished it — each mast a little differently (direction, speed, twist, how it lies).
    /// It ends up over the side with its top in the water: the yards and the sails go with it frozen in their shape,
    /// the shrouds and stays of that mast are gone, the stays' sails with them. Lying alongside, the wreck drags in the
    /// water (the ship slows and is pulled round toward it) and its weight heels her a few degrees.
    /// Nothing on a fallen mast can be hit any more. <see cref="Raise"/> hauls one back up (all hands to repairs: it swings
    /// up out of the water with its yards and sails, then the shrouds and stays are set up again);
    /// <see cref="Restore"/> puts everything back at once (a new battle).
    /// </summary>
    public class ShipMasts : MonoBehaviour
    {
        [Serializable]
        public class Mast
        {
            public string name;
            [Tooltip("Turns about the cut; local up = along the mast")]
            public Transform pivot;
            [Tooltip("From the cut to the top, m")]
            public float length = 20f;
            [Tooltip("Shrouds and stays that go when this mast falls")]
            public List<GameObject> rigging = new List<GameObject>();
        }

        public Mast[] masts = Array.Empty<Mast>();

        [Header("Fall")]
        [Tooltip("Speed of the fall, times that of a free rod toppling from the cut, min..max (each mast its own)")]
        public Vector2 fallSpeed = new Vector2(0.75f, 1.2f);
        [Tooltip("The fall goes this many degrees either way from straight away from the shot")]
        public float directionJitter = 25f;
        [Tooltip("A mast always goes over a side at least this much (0..1, the rest along the ship)")]
        [Range(0f, 1f)] public float minSideways = 0.7f;
        [Tooltip("Turn about its own axis while falling, degrees either way (on top of the turn that lays the yards flat)")]
        public float twistJitter = 18f;
        [Tooltip("The top ends this far under the water, m")]
        public float tipUnderWater = 0.8f;
        [Tooltip("How it lies varies by this many degrees either way")]
        public float restJitter = 4f;
        [Tooltip("The ship's side stands this high above the deck: a falling mast or its yards stop on it, m")]
        public float railHeight = 1.1f;
        [Tooltip("A falling mast keeps at least this clear of the yardarms of a mast still standing, m")]
        public float yardClearance = 1f;
        [Tooltip("Splinters where it snaps")]
        public int splinters = 45;

        [Header("Wreck alongside")]
        [Tooltip("Drag of a wreck in the water, 1/s of the speed of the side it lies on (slows the ship, pulls it round to that side)")]
        public float wreckDrag = 0.12f;
        [Tooltip("Heel from a wreck hanging over the side, degrees min..max")]
        public Vector2 wreckHeel = new Vector2(3f, 4f);
        [Tooltip("All the wrecks together never heel the ship more than this, degrees (two masts on one side don't put the deck under)")]
        public float maxWreckHeel = 5f;
        [Tooltip("Seconds for the drag and the heel to build up once it is in the water")]
        public float wreckSettle = 2.5f;

        public int Count => masts.Length;
        public bool IsDown(int i) => state != null && i >= 0 && i < state.Length && state[i].down;
        /// <summary>Mast i is being hauled back up (it still counts as down until it stands).</summary>
        public bool IsRaising(int i) => state != null && i >= 0 && i < state.Length && state[i].raising;
        /// <summary>A mast of this ship stands again after <see cref="Raise"/>: its index.</summary>
        public event Action<int> Raised;

        class State
        {
            public bool down, landed, reported, raising;
            public float raiseStart, raiseTime, raiseFrom;
            public float angle, speed, rest, restPlan, twist, gravityK, heel, landedAt, bounce;
            public Vector3 dir, axis;
            public Vector3 homePos;
            public readonly List<Vector3> probes = new List<Vector3>();   // points of the mast and its yardarms (pivot space)
            public Quaternion homeRot;
        }

        State[] state;
        int[] sailMast, sailFoot;
        ShipSails sails;
        ShipHitZones zones;
        ShipHull hull;
        Rigidbody rb;
        float rollStiffness;   // N·m per radian of heel

        const float WaterDensity = 1025f;

        void Awake()
        {
            sails = GetComponent<ShipSails>();
            zones = GetComponent<ShipHitZones>();
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
            // Masthead pennants that show the wind (MECHANICS.md -> M18): every ship with masts gets them
            if (masts.Length > 0 && GetComponent<ShipPennants>() == null) gameObject.AddComponent<ShipPennants>();
            state = new State[masts.Length];
            for (int i = 0; i < masts.Length; i++)
            {
                state[i] = new State();
                if (masts[i].pivot != null) { state[i].homePos = masts[i].pivot.localPosition; state[i].homeRot = masts[i].pivot.localRotation; }
            }
        }

        void Start()
        {
            // Which mast carries each sail: a square sail hangs from one of its yards; the others go with the nearest mast
            // to their head (jibs and staysails are set on that mast's stays, the spanker on its gaff)
            if (sails != null)
            {
                sailMast = new int[sails.sails.Length];
                sailFoot = new int[sails.sails.Length];
                for (int s = 0; s < sailMast.Length; s++)
                {
                    var sail = sails.sails[s];
                    int best = -1;
                    float bestD = float.MaxValue;
                    for (int m = 0; m < masts.Length; m++)
                    {
                        if (masts[m].pivot == null) continue;
                        if (sail.frame != null)
                        {
                            if (sail.frame.IsChildOf(masts[m].pivot)) { best = m; break; }
                            continue;
                        }
                        float z = transform.InverseTransformPoint(masts[m].pivot.position).z;
                        float d = Mathf.Abs(z - sail.p1.z);
                        if (d < bestD) { bestD = d; best = m; }
                    }
                    sailMast[s] = best;
                    // A staysail's stay runs down to the next mast: if it is fastened up that mast, it goes when that one falls too
                    sailFoot[s] = -1;
                    if (sail.kind == ShipSails.SailKind.Staysail)
                    {
                        float footD = float.MaxValue;
                        for (int m = 0; m < masts.Length; m++)
                        {
                            if (masts[m].pivot == null || m == best) continue;
                            Vector3 cut = transform.InverseTransformPoint(masts[m].pivot.position);
                            float d = Mathf.Abs(cut.z - sail.p0.z);
                            if (d < footD && d < 3f && sail.p0.y > cut.y) { footD = d; sailFoot[s] = m; }
                        }
                    }
                }
            }

            // Roll stiffness of the waterplane: ρ g ∫ (2/3) w³ dz
            if (hull != null && hull.halfWidths != null && hull.halfWidths.Length > 1)
            {
                float dz = hull.Length / (hull.halfWidths.Length - 1);
                float sum = 0f;
                foreach (float w in hull.halfWidths) sum += 2f / 3f * w * w * w * dz;
                rollStiffness = WaterDensity * Physics.gravity.magnitude * sum * 0.8f;
            }
        }

        static float Hash(int i) => Mathf.Repeat(Mathf.Sin(i * 12.9898f + 3.1f) * 43758.5453f, 1f);

        float SeaLevel => OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;

        /// <summary>A mast of any ship starts to go over the side: the ship and the foot of the mast (world).</summary>
        public static event Action<ShipMasts, Vector3> MastFell;
        /// <summary>A fallen mast comes down on the water (or settles): the ship and the foot of the mast (world).</summary>
        public static event Action<ShipMasts, Vector3> MastLanded;

        /// <summary>Mast i goes over the side, away from a shot travelling along <paramref name="shotVelocity"/> (world).</summary>
        public void Fall(int i, Vector3 shotVelocity)
        {
            if (state == null || i < 0 || i >= masts.Length || state[i].down) return;
            var m = masts[i];
            if (m.pivot == null) return;
            MastFell?.Invoke(this, m.pivot.position);
            var st = state[i];
            var parent = m.pivot.parent != null ? m.pivot.parent : transform;
            var rnd = new System.Random(unchecked(i * 7919 + Environment.TickCount));
            float R() => (float)rnd.NextDouble();
            float trait = Hash(i);   // each mast's own character, plus a little chance

            // Direction (in the pivot's parent space): away from the shot, varied, always partly over a side
            Vector3 d = parent.InverseTransformDirection(shotVelocity);
            d.y = 0f;
            if (d.sqrMagnitude < 1e-4f) d = new Vector3(R() < 0.5f ? -1f : 1f, 0f, 0f);
            d.Normalize();
            d = Quaternion.AngleAxis((trait * 1.2f - 0.6f + (R() - 0.5f) * 0.8f) * directionJitter, Vector3.up) * d;
            if (Mathf.Abs(d.x) < minSideways)
            {
                float sx = d.x >= 0f ? 1f : -1f, sz = d.z >= 0f ? 1f : -1f;
                d = new Vector3(sx * minSideways, 0f, sz * Mathf.Sqrt(1f - minSideways * minSideways));
            }
            // Never through a mast still standing: swing the fall further over the side until it clears its yardarms
            d.Normalize();
            for (int k = 0; k < 18 && !ClearOfMasts(i, d); k++)
            {
                float a = 5f * (d.x >= 0f ? 1f : -1f) * (d.z >= 0f ? 1f : -1f);
                d = Quaternion.AngleAxis(a, Vector3.up) * d;
            }
            st.dir = d.normalized;
            st.axis = Vector3.Cross(Vector3.up, st.dir).normalized;

            // Twist that lays the yards flat on the water (a yard along the turning axis stays level), then a bit more
            float twist = 0f;
            Transform yard = null;
            foreach (Transform c in m.pivot) if (c.name.Contains("_Yard")) { yard = c; break; }
            if (yard != null)
            {
                Vector3 y = parent.InverseTransformDirection(yard.right);
                y.y = 0f;
                if (y.sqrMagnitude > 1e-4f)
                {
                    twist = Vector3.SignedAngle(y, st.axis, Vector3.up);
                    if (twist > 90f) twist -= 180f;
                    if (twist < -90f) twist += 180f;
                }
            }
            st.twist = twist + ((trait - 0.5f) * 1.2f + (R() - 0.5f) * 0.8f) * twistJitter;
            st.gravityK = Mathf.Lerp(fallSpeed.x, fallSpeed.y, Mathf.Clamp01(0.6f * trait + 0.4f * R()));
            st.speed = 0.04f + 0.12f * R();   // the first lurch, rad/s

            // It comes to rest with its top just under the water
            float above = m.pivot.position.y - SeaLevel;
            float c0 = Mathf.Clamp(-(above + tipUnderWater) / Mathf.Max(m.length, 2f), -0.5f, 0.2f);
            st.rest = Mathf.Clamp(Mathf.Acos(c0) * Mathf.Rad2Deg + (R() * 2f - 1f) * restJitter, 78f, 112f);
            st.restPlan = st.rest;
            st.heel = Mathf.Lerp(wreckHeel.x, wreckHeel.y, R());
            // Points that must not go into the ship: along the mast and the ends of its yards
            st.probes.Clear();
            for (float s2 = 2f; s2 <= m.length; s2 += 1.5f) st.probes.Add(Vector3.up * s2);
            foreach (Transform c in m.pivot)
            {
                if (!c.name.Contains("_Yard")) continue;
                float half = SparHalf(c, out Vector3 centre);
                if (half <= 0f) continue;
                Vector3 mid = c.localPosition + c.localRotation * centre;
                Vector3 across = c.localRotation * Vector3.right * half;
                st.probes.Add(mid + across);
                st.probes.Add(mid - across);
            }
            st.angle = 0f;
            st.down = true;
            st.landed = st.reported = false;

            foreach (var go in m.rigging) if (go != null) go.SetActive(false);
            if (zones != null) zones.SetMastActive(i, false);
            if (sails != null)
            {
                foreach (Transform c in m.pivot) if (c.name.Contains("_Yard")) sails.FreezeYard(c);
                if (sailMast != null)
                    for (int s = 0; s < sailMast.Length; s++)
                        if (sailMast[s] == i || sailFoot[s] == i)
                            sails.FreezeSail(s, m.pivot, sails.sails[s].kind == ShipSails.SailKind.Staysail);
            }

            Vector3 carrier = rb != null ? rb.GetPointVelocity(m.pivot.position) : Vector3.zero;
            HitEffects.Instance?.Splinters(m.pivot.position + m.pivot.up * 0.3f, parent.TransformDirection(st.dir), carrier, splinters);
            Debug.Log($"[Masts] {name}: {m.name} goes over the side (fall {st.gravityK:F2}x, twist {st.twist:F0}°, " +
                      $"lies at {st.rest:F0}°, {m.length:F0} m)", this);
        }

        /// <summary>
        /// Haul fallen mast i back up over <paramref name="seconds"/>: it stops dragging in the water at once and swings up
        /// (slowly at first and at the end) with its yards and sails; when it stands, its rigging is set up again and its
        /// sails work. False if it is not down or already on its way up.
        /// </summary>
        public bool Raise(int i, float seconds)
        {
            if (state == null || i < 0 || i >= masts.Length || masts[i].pivot == null) return false;
            var st = state[i];
            if (!st.down || st.raising) return false;
            st.raising = true;
            st.landed = false;   // no more drag or heel from the wreck
            st.raiseStart = Time.time;
            st.raiseTime = Mathf.Max(seconds, 0.5f);
            st.raiseFrom = st.angle;
            Debug.Log($"[Masts] {name}: hauling {masts[i].name} up ({st.raiseTime:F0} s)", this);
            return true;
        }

        void FinishRaise(int i)
        {
            var st = state[i];
            var m = masts[i];
            st.down = st.landed = st.raising = false;
            st.angle = 0f;
            m.pivot.localPosition = st.homePos;
            m.pivot.localRotation = st.homeRot;
            foreach (var go in m.rigging) if (go != null) go.SetActive(true);
            if (zones != null) zones.SetMastActive(i, true);
            if (sails != null)
            {
                foreach (Transform c in m.pivot) if (c.name.Contains("_Yard")) sails.ThawYard(c);
                // Its sails work again; a staysail also needs the mast its stay runs down to
                if (sailMast != null)
                    for (int s = 0; s < sailMast.Length; s++)
                    {
                        if (sailMast[s] != i && sailFoot[s] != i) continue;
                        if (IsDown(sailMast[s]) || IsDown(sailFoot[s])) continue;
                        sails.UnfreezeSail(s);
                    }
            }
            Debug.Log($"[Masts] {name}: {m.name} stands again", this);
            Raised?.Invoke(i);
        }

        /// <summary>Every mast standing again, with its rigging, yards and sails (repair).</summary>
        public void Restore()
        {
            if (state == null) return;
            for (int i = 0; i < masts.Length; i++)
            {
                var st = state[i];
                var m = masts[i];
                if (!st.down) continue;
                st.down = st.landed = st.raising = false;
                st.angle = 0f;
                if (m.pivot != null) { m.pivot.localPosition = st.homePos; m.pivot.localRotation = st.homeRot; }
                foreach (var go in m.rigging) if (go != null) go.SetActive(true);
                if (zones != null) zones.SetMastActive(i, true);
            }
            if (sails != null) sails.Unfreeze();
        }

        /// <summary>Half length of a yard (its spar) and the spar's centre in the yard's space; 0 = no spar.</summary>
        static float SparHalf(Transform yard, out Vector3 centre)
        {
            centre = Vector3.zero;
            var spar = yard.Find("Spar");
            var mf = spar != null ? spar.GetComponent<MeshFilter>() : null;
            if (mf == null || mf.sharedMesh == null) return 0f;
            Bounds b = mf.sharedMesh.bounds;
            centre = spar.localPosition + b.center;
            return b.size.x * 0.5f;
        }

        /// <summary>Does a mast falling along d (pivot's parent space) keep clear of every other standing mast and its yards?</summary>
        bool ClearOfMasts(int i, Vector3 d)
        {
            float L = masts[i].length;
            for (int j = 0; j < masts.Length; j++)
            {
                if (j == i || state[j].down || masts[j].pivot == null) continue;
                Vector3 rel = state[j].homePos - state[i].homePos;
                rel.y = 0f;
                float along = Vector3.Dot(rel, d);
                if (along <= 0f || along > L) continue;
                float lateral = Mathf.Abs(d.x * rel.z - d.z * rel.x);
                float span = 0f;
                foreach (Transform c in masts[j].pivot)
                    if (c.name.Contains("_Yard")) span = Mathf.Max(span, SparHalf(c, out _));
                if (lateral < span + yardClearance) return false;
            }
            return true;
        }

        /// <summary>At this angle, would any point of the mast or its yards be inside the hull (below the rail)?</summary>
        bool HitsShip(Mast m, State st, float angle)
        {
            if (hull == null) return false;
            var parent = m.pivot.parent != null ? m.pivot.parent : transform;
            float progress = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(angle / Mathf.Max(st.restPlan, 1f)));
            Quaternion rot = Quaternion.AngleAxis(angle, st.axis) * Quaternion.AngleAxis(st.twist * progress, Vector3.up) * st.homeRot;
            float top = hull.deckY + railHeight;
            foreach (var probe in st.probes)
            {
                Vector3 p = transform.InverseTransformPoint(parent.TransformPoint(st.homePos + rot * probe));
                if (p.y > top || p.y < hull.keelY || p.z < hull.zMin || p.z > hull.zMax) continue;
                if (Mathf.Abs(p.x - hull.centerX) < hull.HalfWidthAt(p.z)) return true;
            }
            return false;
        }

        Vector3 MastDirection(State st) =>
            Quaternion.AngleAxis(st.angle, st.axis) * Vector3.up;

        void Update()
        {
            if (state == null) return;
            using var perf = PerfTimer.Measure("Masts");
            float dt = Time.deltaTime;
            for (int i = 0; i < masts.Length; i++)
            {
                var st = state[i];
                var m = masts[i];
                if (!st.down || m.pivot == null) continue;
                if (st.raising)
                {
                    float t = Mathf.Clamp01((Time.time - st.raiseStart) / st.raiseTime);
                    st.angle = st.raiseFrom * (1f - Mathf.SmoothStep(0f, 1f, t));
                    float pr = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(st.angle / Mathf.Max(st.restPlan, 1f)));
                    m.pivot.localRotation = Quaternion.AngleAxis(st.angle, st.axis) * Quaternion.AngleAxis(st.twist * pr, Vector3.up) * st.homeRot;
                    if (t >= 1f) FinishRaise(i);
                    continue;
                }
                float L = Mathf.Max(m.length, 2f);
                if (!st.landed)
                {
                    // A rod toppling about its foot: θ'' = 3g / (2L) · sin θ
                    float a = Mathf.Max(st.angle * Mathf.Deg2Rad, 0.03f);
                    st.speed += 1.5f * Physics.gravity.magnitude / L * Mathf.Sin(a) * st.gravityK * dt;
                    float before = st.angle;
                    st.angle += st.speed * Mathf.Rad2Deg * dt;
                    // It comes down on the ship's side or deck: it stops there
                    if (st.angle < st.rest && HitsShip(m, st, st.angle))
                    {
                        st.angle = before;
                        st.rest = before;
                        Debug.Log($"[Masts] {name}: {m.name} came down on the ship at {before:F0}°", this);
                    }
                    if (st.angle >= st.rest)
                    {
                        st.angle = st.rest;
                        st.landed = true;
                        st.landedAt = Time.time;
                        st.bounce = Mathf.Min(5f, st.speed * Mathf.Rad2Deg * 0.04f);
                        SplashAlong(m, st);
                        MastLanded?.Invoke(this, m.pivot.position);
                    }
                }
                float angle = st.angle;
                if (st.landed)
                {
                    // A small rebound off the water, then it lies there
                    float t = Time.time - st.landedAt;
                    angle = st.rest - st.bounce * Mathf.Exp(-t / 0.6f) * Mathf.Abs(Mathf.Sin(t * Mathf.PI * 1.4f));
                }
                float progress = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(angle / Mathf.Max(st.restPlan, 1f)));
                m.pivot.localRotation = Quaternion.AngleAxis(angle, st.axis) * Quaternion.AngleAxis(st.twist * progress, Vector3.up) * st.homeRot;

                if (st.landed && !st.reported && Time.time - st.landedAt > wreckSettle + 3f)
                {
                    st.reported = true;
                    float heel = Mathf.Asin(Mathf.Clamp(transform.right.y, -1f, 1f)) * Mathf.Rad2Deg;
                    Debug.Log($"[Masts] {name}: {m.name} lies alongside, heel now {heel:F1}° (wanted {st.heel:F1}°), " +
                              $"speed {(rb != null ? rb.linearVelocity.magnitude : 0f):F1} m/s", this);
                }
            }
        }

        void SplashAlong(Mast m, State st)
        {
            var balls = CannonballSystem.Instance;
            if (balls == null) return;
            var parent = m.pivot.parent != null ? m.pivot.parent : transform;
            Vector3 along = parent.TransformDirection(MastDirection(st));
            float sea = SeaLevel;
            int n = 0;
            for (float f = 0.4f; f <= 1.001f && n < 5; f += 0.15f)
            {
                Vector3 p = m.pivot.position + along * (m.length * f);
                if (p.y > sea + 2f) continue;
                p.y = OceanFFT.Instance != null ? OceanFFT.Instance.GetWaterHeight(p, 1) : sea;
                balls.Splash(p, Vector3.down * 12f, Mathf.Lerp(0.6f, 1.2f, f));
                n++;
            }
        }

        /// <summary>Scale on each wreck's heel so that all of them together stay within <see cref="maxWreckHeel"/>.</summary>
        float HeelShare()
        {
            float sum = 0f;
            foreach (var st in state) if (st.down && st.landed) sum += st.heel;
            return sum > maxWreckHeel ? maxWreckHeel / sum : 1f;
        }

        void FixedUpdate()
        {
            if (state == null || rb == null) return;
            for (int i = 0; i < masts.Length; i++)
            {
                var st = state[i];
                var m = masts[i];
                if (!st.down || !st.landed || m.pivot == null) continue;
                float k = Mathf.Clamp01((Time.time - st.landedAt) / Mathf.Max(wreckSettle, 0.1f));
                var parent = m.pivot.parent != null ? m.pivot.parent : transform;

                // Where it lies across the rail
                Vector3 local = transform.InverseTransformPoint(m.pivot.position);
                Vector3 dirShip = transform.InverseTransformDirection(parent.TransformDirection(st.dir));
                float half = hull != null ? hull.HalfWidthAt(local.z) : 4f;
                float side = Mathf.Abs(dirShip.x) > 0.05f ? Mathf.Sign(dirShip.x) : 1f;
                Vector3 rail = transform.TransformPoint(new Vector3((hull != null ? hull.centerX : 0f) + side * half, local.y, local.z));

                // Drag in the water: the side it lies on is held back
                Vector3 v = rb.GetPointVelocity(rail);
                v.y = 0f;
                rb.AddForceAtPosition(-v * (wreckDrag * rb.mass * k), rail, ForceMode.Force);

                // Its weight on the rail heels her
                if (rollStiffness > 0f)
                {
                    float lever = Mathf.Max(half, 1f);
                    float force = rollStiffness * st.heel * HeelShare() * Mathf.Deg2Rad / lever;
                    rb.AddForceAtPosition(Vector3.down * (force * k), rail, ForceMode.Force);
                }
            }
        }
    }
}
