using System;
using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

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
    [DefaultExecutionOrder(-50)]   // before ShipHull.Awake: the masts are cut into parts before the shadow twins are made
    public partial class ShipMasts : MonoBehaviour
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

        [Header("Mast in parts (MECHANICS.md M2.2)")]
        [Tooltip("A topmast or topgallant mast shot away hangs off its cap at this angle from upright, degrees min..max " +
                 "(held by its rigging)")]
        public Vector2 partHang = new Vector2(100f, 125f);
        [Tooltip("Seconds to send a topmast shot away back up (repairs; MECHANICS.md M2.10). 2026-12-11: was 4 s for any part — " +
                 "the player's chain brought a topmast down and it stood again before his guns were reloaded")]
        public float topmastRaiseTime = 30f;
        [Tooltip("...and a topgallant mast (only once its topmast stands)")]
        public float topgallantRaiseTime = 20f;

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
        ShipTeam team;
        /// <summary>Her side for BattleRng (ShipTeam.team; 0 without one).</summary>
        int RngShip => team != null || TryGetComponent(out team) ? team.team : 0;
        static readonly int RngPart = BattleRng.Key("part");
        float rollStiffness;   // N·m per radian of heel
        ShipBuoyancy floats;
        /// <summary>The hull's resistance to heeling, N·m per radian: since 2026-12-13 (M8.9) the hull's real righting
        /// stiffness m·g·GM (ShipBuoyancy.MetacentricHeight), so the wind and a wreck over the side heel her as much as they
        /// are meant to; the waterline's widths (the old number) only while the hull has none.</summary>
        public float RollStiffness
        {
            get
            {
                if (rollStiffness <= 0f) return rollStiffness;
                if (floats == null && !TryGetComponent(out floats)) return rollStiffness;
                if (rb == null || floats.MetacentricHeight <= 0f) return rollStiffness;
                return rb.mass * Physics.gravity.magnitude * floats.MetacentricHeight;
            }
        }
        /// <summary>The wrecks over the side now: their weight on the rail, N (ShipBuoyancy's RealSea added mass takes it as
        /// weight she carries).</summary>
        public float WreckLoad { get; private set; }

        const float WaterDensity = 1025f;

        void Awake()
        {
            sails = GetComponent<ShipSails>();
            zones = GetComponent<ShipHitZones>();
            hull = GetComponent<ShipHull>();
            rb = GetComponent<Rigidbody>();
            // Masthead pennants that show the wind (MECHANICS.md -> M18): every ship with masts gets them
            if (masts.Length > 0 && GetComponent<ShipPennants>() == null) gameObject.AddComponent<ShipPennants>();
            // Her lights at night (MECHANICS.md -> M17.15)
            if (masts.Length > 0 && GetComponent<ShipLanterns>() == null) gameObject.AddComponent<ShipLanterns>();
            state = new State[masts.Length];
            for (int i = 0; i < masts.Length; i++)
            {
                state[i] = new State();
                if (masts[i].pivot != null) { state[i].homePos = masts[i].pivot.localPosition; state[i].homeRot = masts[i].pivot.localRotation; }
            }
            BuildParts();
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
            // Which way it goes, how fast and how it lies change her drag and heel: on the arena with a roll seed the
            // fall of mast i is her own throw (issue 96, M20.12), else as before
            var rnd = new System.Random(BattleRng.On ? (int)(BattleRng.Next(RngShip, BattleRng.Src.Mast, i) * 16777216f)
                                                     : unchecked(i * 7919 + Environment.TickCount));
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
                foreach (var y in sails.yards) if (y != null && y.IsChildOf(m.pivot)) sails.FreezeYard(y);
                if (sailMast != null)
                    for (int s = 0; s < sailMast.Length; s++)
                        if (sailMast[s] == i || sailFoot[s] == i)
                            sails.FreezeSail(s, m.pivot, sails.sails[s].kind == ShipSails.SailKind.Staysail);
            }

            UpdateRopes();
            Vector3 carrier = rb != null ? rb.GetPointVelocity(m.pivot.position) : Vector3.zero;
            HitEffects.Instance?.Splinters(m.pivot.position + m.pivot.up * 0.3f, parent.TransformDirection(st.dir), carrier, splinters);
            Debug.Log($"[Masts] {name}: {m.name} goes over the side (fall {st.gravityK:F2}x, twist {st.twist:F0}°, " +
                      $"lies at {st.rest:F0}°, {m.length:F0} m)", this);
        }

        /// <summary>
        /// Haul fallen mast i back up over <paramref name="seconds"/>: it stops dragging in the water at once and swings up
        /// (slowly at first and at the end) with its yards and sails; when it stands, its rigging is set up again and its
        /// sails work. A mast still standing (broken higher up) is rigged anew in that time. False if already on its way.
        /// </summary>
        public bool Raise(int i, float seconds)
        {
            if (state == null || i < 0 || i >= masts.Length || masts[i].pivot == null) return false;
            var st = state[i];
            if (st.raising) return false;
            st.raising = true;      // (not over the side, broken higher up: the same time to rig it anew, where it stands)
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
            foreach (var go in m.rigging) if (go != null) go.SetActive(RiggingStands(go));
            if (zones != null) zones.SetMastActive(i, true);
            ResetParts(i);
            UpdateRopes();
            if (sails != null)
            {
                foreach (var y in sails.yards) if (y != null && y.IsChildOf(m.pivot)) sails.ThawYard(y);
                // Its sails work again; a staysail also needs the mast its stay runs down to
                if (sailMast != null)
                    for (int s = 0; s < sailMast.Length; s++)
                    {
                        if (sailMast[s] != i && sailFoot[s] != i) continue;
                        if (IsDown(sailMast[s]) || IsDown(sailFoot[s]) || StayGone(s)) continue;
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
                st.raising = false;
                if (!st.down) continue;
                st.down = st.landed = st.raising = false;
                st.angle = 0f;
                if (m.pivot != null) { m.pivot.localPosition = st.homePos; m.pivot.localRotation = st.homeRot; }
                foreach (var go in m.rigging) if (go != null) go.SetActive(true);
                if (zones != null) zones.SetMastActive(i, true);
            }
            for (int i = 0; i < masts.Length; i++) ResetParts(i);
            UpdateRopes();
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
            if (ropeMeshes == null) FindRopes();
            using var perf = PerfTimer.Measure("Masts");
            float dt = Time.deltaTime;
            UpdateParts(dt);
            for (int i = 0; i < masts.Length; i++)
            {
                var st = state[i];
                var m = masts[i];
                if (m.pivot == null) continue;
                if (!st.down)
                {
                    if (st.raising && Time.time - st.raiseStart >= st.raiseTime)
                    {
                        st.raising = false;
                        Raised?.Invoke(i);
                    }
                    continue;
                }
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

        // ------------------------------------------------------------------ the mast in parts (MECHANICS.md M2.2)
        // Cut at load time for every ship (no model or scene work): above the lower mast, the topmast (the topsail's
        // tier and up) and the topgallant mast (the tier above) get their own hinges on the caps. A part shot away
        // drops off its cap with its yards and sails and hangs there by its rigging; the whole mast going over takes
        // the parts with it as they are.

        public const int PartTopmast = 0, PartTopgallant = 1;

        class Part
        {
            public Transform pivot;
            public Vector3 homePos;
            public Quaternion homeRot;
            public float cutY;                 // along the mast, the mast pivot's space
            public bool down, landed, raising;
            public float angle, speed, rest, raiseStart, raiseFrom, raiseTime;
            public Vector3 axis;
            public readonly List<Transform> yards = new List<Transform>();
            public readonly List<GameObject> hidden = new List<GameObject>();
        }

        Part[,] parts;

        /// <summary>Mast i has this part (PartTopmast / PartTopgallant).</summary>
        public bool HasPart(int i, int part) => parts != null && i >= 0 && i < masts.Length && part >= 0 && part < 2 && parts[i, part] != null;
        /// <summary>The part of mast i is shot away.</summary>
        public bool IsPartDown(int i, int part) => HasPart(i, part) && parts[i, part].down;
        /// <summary>The part of mast i is on its way back up (it still counts as down until it stands).</summary>
        public bool IsPartRaising(int i, int part) => HasPart(i, part) && parts[i, part].raising;

        /// <summary>Parts of the standing masts shot away (raising or not), and the seconds left to send them all up.</summary>
        public int PartsDown(out float secondsLeft)
        {
            int n = 0;
            secondsLeft = 0f;
            if (parts == null) return 0;
            for (int i = 0; i < masts.Length; i++)
                for (int k = 0; k < 2; k++)
                {
                    if (IsDown(i) || !IsPartDown(i, k)) continue;
                    n++;
                    var p = parts[i, k];
                    secondsLeft += p.raising ? Mathf.Max(0f, p.raiseTime - (Time.time - p.raiseStart)) : PartRaiseTime(k);
                }
            return n;
        }

        /// <summary>Some part of a standing mast is on its way back up.</summary>
        public bool AnyPartRaising
        {
            get
            {
                if (parts == null) return false;
                for (int i = 0; i < masts.Length; i++)
                    for (int k = 0; k < 2; k++) if (IsPartRaising(i, k)) return true;
                return false;
            }
        }

        float PartRaiseTime(int part) => part == PartTopmast ? topmastRaiseTime : topgallantRaiseTime;

        /// <summary>
        /// What carries the point of mast i at height <paramref name="y"/> along it (the mast pivot's space): the topgallant
        /// or topmast part above its cap, else the mast itself. Hang a thing there and it goes with that piece when it is
        /// shot away and comes back up with it (the masthead pennant, MECHANICS.md M2.10, M18).
        /// </summary>
        public Transform PivotAt(int i, float y)
        {
            if (i < 0 || i >= masts.Length) return null;
            if (HasPart(i, PartTopgallant) && y > parts[i, PartTopgallant].cutY) return parts[i, PartTopgallant].pivot;
            if (HasPart(i, PartTopmast) && y > parts[i, PartTopmast].cutY) return parts[i, PartTopmast].pivot;
            return masts[i].pivot;
        }

        /// <summary>
        /// The top of what still stands of mast i (world): its head, or the cap below a topmast or topgallant shot away
        /// (#165: the ship's shape in the sea's mirror, ShipMirror). Only for a mast that is not down.
        /// </summary>
        public Vector3 StandingTop(int i)
        {
            var m = masts[i];
            float y = m.length;
            if (IsPartDown(i, PartTopmast)) y = parts[i, PartTopmast].cutY;
            else if (IsPartDown(i, PartTopgallant)) y = parts[i, PartTopgallant].cutY;
            return m.pivot.position + m.pivot.up * y;
        }

        /// <summary>Mast i lies over the side (it has come down and is not being hauled up).</summary>
        public bool IsLying(int i) => IsDown(i) && state[i].landed && !state[i].raising;

        void BuildParts()
        {
            parts = new Part[masts.Length, 2];
            sails ??= GetComponent<ShipSails>();
            if (sails == null || sails.yards == null) return;
            int cutMeshes = 0, made = 0;
            for (int i = 0; i < masts.Length; i++)
            {
                var pv = masts[i].pivot;
                if (pv == null) continue;
                // The yards on this mast and their tiers (3 course, 2 topsail, 1 above), heights along the mast
                var yardTier = new Dictionary<Transform, int>();
                float max3 = float.MinValue, min2 = float.MaxValue, max2 = float.MinValue, min1 = float.MaxValue;
                foreach (var y in sails.yards)
                {
                    if (y == null || !y.IsChildOf(pv)) continue;
                    int tier = 2;
                    for (int s2 = 0; s2 < sails.sails.Length; s2++)
                        if (sails.sails[s2].frame == y) { tier = sails.SailTier(s2); break; }
                    yardTier[y] = tier;
                    float h = pv.InverseTransformPoint(y.position).y;
                    if (tier == 3) max3 = Mathf.Max(max3, h);
                    else if (tier == 2) { min2 = Mathf.Min(min2, h); max2 = Mathf.Max(max2, h); }
                    else min1 = Mathf.Min(min1, h);
                }
                if (min2 == float.MaxValue) continue;   // no topsail: one piece
                float cutMid = max3 > float.MinValue ? Mathf.Lerp(max3, min2, 0.55f) : min2 - 2f;
                float cutTop = min1 < float.MaxValue && max2 > float.MinValue ? Mathf.Lerp(max2, min1, 0.55f) : float.NaN;

                var p0 = NewPart(pv, $"{masts[i].name}_Topmast", cutMid);
                parts[i, PartTopmast] = p0;
                if (!float.IsNaN(cutTop)) parts[i, PartTopgallant] = NewPart(p0.pivot, $"{masts[i].name}_Topgallant", cutTop, pv);
                made++;

                Transform PivotOf(int section) => section <= -1 ? pv : section == 0 || parts[i, PartTopgallant] == null ? p0.pivot : parts[i, PartTopgallant].pivot;
                int SectionAt(float h) => h > cutTop ? 1 : h > cutMid ? 0 : -1;

                // Every piece on the mast goes to the part it stands in (a yard by its tier); one long mesh (the lower
                // mast with its tops, cut out of the model) is cut at the caps
                var stack = new List<(Transform t, int parentSection)>();
                foreach (Transform c in pv) if (c != p0.pivot) stack.Add((c, -1));
                for (int k = 0; k < stack.Count; k++)
                {
                    var (t, parentSection) = stack[k];
                    int section;
                    if (yardTier.TryGetValue(t, out int tier))
                    {
                        section = tier == 3 ? -1 : tier == 2 ? 0 : 1;
                        if (section >= 0) parts[i, section == 1 && parts[i, PartTopgallant] != null ? PartTopgallant : PartTopmast].yards.Add(t);
                        if (section != parentSection) t.SetParent(PivotOf(section), true);
                        continue;   // a yard keeps its sail, furled canvas and ropes under it
                    }
                    var mf = t.GetComponent<MeshFilter>();
                    var r = t.GetComponent<MeshRenderer>();
                    if (mf != null && r != null && mf.sharedMesh != null)
                    {
                        section = SplitAcross(t, mf, r, pv, cutMid, cutTop, PivotOf, ref cutMeshes);
                    }
                    else section = SectionAt(pv.InverseTransformPoint(t.position).y);
                    if (section != parentSection) t.SetParent(PivotOf(section), true);
                    // Its pieces too (but not its own simplified copies: they go where it goes)
                    foreach (Transform c in t)
                        if (!c.name.Contains("_LOD") && !c.name.StartsWith("ShadowLod")) stack.Add((c, section));
                }
            }
            if (made > 0) Debug.Log($"[Masts] {name}: {made} masts in parts (topmast, topgallant), {cutMeshes} meshes cut at the caps");
        }

        Part NewPart(Transform parent, string partName, float cutY, Transform mastPivot = null)
        {
            var mp = mastPivot != null ? mastPivot : parent;
            var go = new GameObject(partName);
            go.transform.SetParent(parent, false);
            go.transform.position = mp.TransformPoint(new Vector3(0f, cutY, 0f));
            go.transform.rotation = mp.rotation;
            return new Part { pivot = go.transform, homePos = go.transform.localPosition, homeRot = go.transform.localRotation, cutY = cutY };
        }

        /// <summary>
        /// A mesh that runs through a cap is cut there (its triangles by their middle): the lowest share stays on the
        /// object, the rest go to new objects under the parts above. Returns the section the object itself belongs to.
        /// Not readable (or nothing above a cut): the whole object goes by its middle.
        /// </summary>
        int SplitAcross(Transform t, MeshFilter mf, MeshRenderer r, Transform pv, float cutMid, float cutTop,
                        Func<int, Transform> pivotOf, ref int cutMeshes)
        {
            var mesh = mf.sharedMesh;
            Matrix4x4 toMast = pv.worldToLocalMatrix * t.localToWorldMatrix;
            int ByHeight(float h) => h > cutTop ? 1 : h > cutMid ? 0 : -1;
            Vector3 centre = pv.InverseTransformPoint(r.bounds.center);
            bool hasLod = t.Find(t.name + "_LOD1") != null;
            if (hasLod) return ByHeight(centre.y);
            if (!mesh.isReadable)
            {
                Debug.LogWarning($"[Masts] {name}: {t.name} is not readable, goes whole with its middle", this);
                return ByHeight(centre.y);
            }
            // Each mesh LOD level is cut the same way, so the parts keep their LODs (and their LOD shadows, M15.4)
            var v = mesh.vertices;
            int levels = Mathf.Max(1, mesh.lodCount), subs = mesh.subMeshCount;
            var lists = new List<int>[3, subs, levels];
            var count = new int[3];
            for (int sub = 0; sub < subs; sub++)
                for (int lod = 0; lod < levels; lod++)
                {
                    var tris = levels > 1 ? mesh.GetIndices(sub, lod, true) : mesh.GetTriangles(sub);
                    for (int a = 0; a < 3; a++) lists[a, sub, lod] = new List<int>();
                    for (int k = 0; k + 2 < tris.Length; k += 3)
                    {
                        float h = (toMast.MultiplyPoint3x4(v[tris[k]]).y + toMast.MultiplyPoint3x4(v[tris[k + 1]]).y +
                                   toMast.MultiplyPoint3x4(v[tris[k + 2]]).y) / 3f;
                        int sec = ByHeight(h) + 1;
                        var l = lists[sec, sub, lod];
                        l.Add(tris[k]); l.Add(tris[k + 1]); l.Add(tris[k + 2]);
                        if (lod == 0) count[sec]++;
                    }
                }
            int used = (count[0] > 0 ? 1 : 0) + (count[1] > 0 ? 1 : 0) + (count[2] > 0 ? 1 : 0);
            if (used <= 1) return ByHeight(centre.y);
            int own = count[0] > 0 ? 0 : count[1] > 0 ? 1 : 2;
            var group = GetComponentInChildren<LODGroup>(true);
            for (int sec = 0; sec < 3; sec++)
            {
                if (count[sec] == 0) continue;
                var m = new Mesh { name = mesh.name + "_part" + sec, indexFormat = mesh.indexFormat };
                m.vertices = v;
                var nrm = mesh.normals; if (nrm.Length == v.Length) m.normals = nrm;
                var tan = mesh.tangents; if (tan.Length == v.Length) m.tangents = tan;
                // Every UV channel: 2 and 3 hold the ship-space position and normal (ShipSurfaceBuilder) the surface's noise
                // reads; without them frost, wear and damage fell in stripes and wedges, one value per triangle
                var uvs = new List<Vector4>();
                for (int ch = 0; ch < 8; ch++)
                {
                    if (!mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0 + ch)) continue;
                    mesh.GetUVs(ch, uvs);
                    if (uvs.Count == v.Length) m.SetUVs(ch, uvs);
                }
                var col = mesh.colors32; if (col.Length == v.Length) m.colors32 = col;
                m.subMeshCount = subs;
                var ranges = new MeshLodRange[subs, levels];
                for (int sub = 0; sub < subs; sub++)
                {
                    var all = new List<int>();
                    for (int lod = 0; lod < levels; lod++)
                    {
                        ranges[sub, lod] = new MeshLodRange((uint)all.Count, (uint)lists[sec, sub, lod].Count);
                        all.AddRange(lists[sec, sub, lod]);
                    }
                    m.SetIndices(all, MeshTopology.Triangles, sub);
                }
                if (levels > 1)
                {
                    m.lodCount = levels;
                    m.lodSelectionCurve = mesh.lodSelectionCurve;
                    var row = new MeshLodRange[levels];
                    for (int sub = 0; sub < subs; sub++)
                    {
                        for (int lod = 0; lod < levels; lod++) row[lod] = ranges[sub, lod];
                        m.SetLods(row, sub);
                    }
                }
                m.RecalculateBounds();
                if (sec == own) { mf.sharedMesh = m; continue; }
                var go = new GameObject($"{t.name}_Part{sec}");
                go.layer = t.gameObject.layer;
                go.transform.SetParent(pivotOf(sec - 1), false);
                go.transform.SetPositionAndRotation(t.position, t.rotation);
                Vector3 ps = go.transform.parent.lossyScale;
                go.transform.localScale = Vector3.Scale(t.lossyScale, new Vector3(1f / ps.x, 1f / ps.y, 1f / ps.z));
                go.AddComponent<MeshFilter>().sharedMesh = m;
                var nr = go.AddComponent<MeshRenderer>();
                nr.sharedMaterials = r.sharedMaterials;
                nr.shadowCastingMode = r.shadowCastingMode;
                nr.receiveShadows = r.receiveShadows;
                nr.renderingLayerMask = r.renderingLayerMask;
                nr.lightProbeUsage = r.lightProbeUsage;
                nr.reflectionProbeUsage = r.reflectionProbeUsage;
                if (group != null) AddToLods(group, r, nr);
            }
            cutMeshes++;
            return own - 1;
        }

        /// <summary>A new renderer drawn at the same LOD levels as the one it was cut from.</summary>
        static void AddToLods(LODGroup group, Renderer like, Renderer add)
        {
            var lods = group.GetLODs();
            bool changed = false;
            for (int l = 0; l < lods.Length; l++)
            {
                if (Array.IndexOf(lods[l].renderers, like) < 0) continue;
                var list = new List<Renderer>(lods[l].renderers) { add };
                lods[l].renderers = list.ToArray();
                changed = true;
            }
            if (changed) group.SetLODs(lods);
        }

        /// <summary>
        /// A part of mast i is shot away (MECHANICS.md M2.2): it breaks at its cap and drops away from the shot, hanging
        /// by its rigging; its yards and sails go with it (the sails count as lost), the stays and braces led to it go.
        /// </summary>
        public void BreakPart(int i, int part, Vector3 shotVelocity)
        {
            if (!HasPart(i, part) || IsDown(i)) return;
            var p = parts[i, part];
            if (p.down) return;
            // The topgallant goes with the topmast
            if (part == PartTopmast && HasPart(i, PartTopgallant)) HideRigOf(i, parts[i, PartTopgallant]);
            var parent = p.pivot.parent;
            Vector3 d = parent.InverseTransformDirection(shotVelocity);
            d.y = 0f;
            // (her own throws on the arena with a roll seed, issue 96: the part hangs where a ball may still meet it)
            int sub = RngPart + i * 2 + part;
            if (d.sqrMagnitude < 1e-4f) d = new Vector3(BattleRng.Value(RngShip, BattleRng.Src.Mast, sub) < 0.5f ? -1f : 1f, 0f, 0f);
            d = Quaternion.AngleAxis(BattleRng.Range(RngShip, BattleRng.Src.Mast, -directionJitter, directionJitter, sub), Vector3.up) * d.normalized;
            if (Mathf.Abs(d.x) < 0.6f) d = new Vector3((d.x >= 0f ? 1f : -1f) * 0.6f, 0f, (d.z >= 0f ? 1f : -1f) * 0.8f);
            p.axis = Vector3.Cross(Vector3.up, d.normalized).normalized;
            p.down = true;
            p.landed = p.raising = false;
            p.angle = 0f;
            p.speed = 0.1f + 0.15f * BattleRng.Value(RngShip, BattleRng.Src.Mast, sub);
            p.rest = Mathf.Lerp(partHang.x, partHang.y, BattleRng.Value(RngShip, BattleRng.Src.Mast, sub));
            HideRigOf(i, p);
            UpdateRopes();
            // (the masthead pennant hangs on the topmost part from the start, PivotAt: it goes with it)
            Vector3 carrier = rb != null ? rb.GetPointVelocity(p.pivot.position) : Vector3.zero;
            HitEffects.Instance?.Splinters(p.pivot.position, parent.TransformDirection(d), carrier, splinters / 2);
            MastFell?.Invoke(this, p.pivot.position);
            Debug.Log($"[Masts] {name}: {masts[i].name} {(part == PartTopmast ? "topmast" : "topgallant mast")} shot away", this);
        }

        /// <summary>The yards, sails, stays and braces of a part: frozen with it, the ones that can't hang on it gone.</summary>
        void HideRigOf(int i, Part p)
        {
            if (sails != null)
            {
                foreach (var y in p.yards)
                {
                    sails.FreezeYard(y);
                    if (zones != null) zones.SetYardActive(y, false);
                }
                for (int s = 0; s < sails.sails.Length; s++)
                {
                    var sl = sails.sails[s];
                    if (sl.frame != null)
                    {
                        if (sl.frame.IsChildOf(p.pivot)) sails.FreezeSail(s, p.pivot, false);
                        continue;
                    }
                    // A staysail whose stay runs down to the part of this mast, or whose head is on it: its stay is gone
                    if (sailFoot != null && sailFoot[s] == i && OnPart(i, p, sl.p0)) { sails.FreezeSail(s, p.pivot, true); continue; }
                    if (sailMast == null || sailMast[s] != i) continue;
                    float head = masts[i].pivot.InverseTransformPoint(transform.TransformPoint(sl.p1)).y;
                    if (head > p.cutY) sails.FreezeSail(s, p.pivot, true);
                }
            }
            var ropes = GetComponent<ShipYardRopes>();
            if (ropes != null)
                foreach (var r in ropes.ropes)
                {
                    if (r?.filter == null) continue;
                    bool onPart = (r.yardA != null && r.yardA.IsChildOf(p.pivot)) || (r.yardB != null && r.yardB.IsChildOf(p.pivot));
                    if (!onPart || !r.filter.gameObject.activeSelf) continue;
                    r.filter.gameObject.SetActive(false);
                    p.hidden.Add(r.filter.gameObject);
                }
            if (zones != null) zones.SetMastTop(i, Mathf.Min(zones.MastTopNow(i), transform.InverseTransformPoint(p.pivot.position).y));
        }

        /// <summary>A part of mast i is sent back up (repairs; MECHANICS.md M2.2).</summary>
        public void RaisePart(int i, int part)
        {
            if (!HasPart(i, part)) return;
            var p = parts[i, part];
            if (!p.down || p.raising) return;
            p.raising = true;
            p.raiseStart = Time.time;
            p.raiseTime = Mathf.Max(PartRaiseTime(part), 0.2f);
            p.raiseFrom = p.angle;
            Debug.Log($"[Masts] {name}: {masts[i].name} {(part == PartTopmast ? "topmast" : "topgallant mast")} sent back up ({p.raiseTime:F0} s)", this);
        }

        void FinishPart(int i, int part)
        {
            var p = parts[i, part];
            p.down = p.landed = p.raising = false;
            p.angle = 0f;
            p.pivot.localPosition = p.homePos;
            p.pivot.localRotation = p.homeRot;
            foreach (var go in p.hidden) if (go != null) go.SetActive(true);
            p.hidden.Clear();
            UpdateRopes();
            if (zones != null)
            {
                foreach (var y in p.yards) zones.SetYardActive(y, true);
                // The mast as high as its highest part still up
                zones.SetMastTop(i, float.NaN);
                for (int k = 0; k < 2; k++)
                    if (HasPart(i, k) && parts[i, k].down && k != part)
                        zones.SetMastTop(i, Mathf.Min(zones.MastTopNow(i), transform.InverseTransformPoint(parts[i, k].pivot.position).y));
            }
            if (sails != null && !IsDown(i))
            {
                foreach (var y in p.yards) sails.ThawYard(y);
                for (int s = 0; s < sails.sails.Length; s++)
                {
                    var sl = sails.sails[s];
                    bool mine = sl.frame != null ? sl.frame.IsChildOf(p.pivot)
                              : sailMast != null && (sailMast[s] == i && OnPart(i, p, sl.p1) || sailFoot[s] == i && OnPart(i, p, sl.p0));
                    if (!mine || StayGone(s)) continue;
                    // Still on a part that is down (the topgallant while the topmast is not up): stays frozen
                    bool stillDown = false;
                    for (int k = 0; k < 2; k++)
                        if (k != part && IsPartDown(i, k) && sl.frame != null && sl.frame.IsChildOf(parts[i, k].pivot)) stillDown = true;
                    if (!stillDown) sails.UnfreezeSail(s);
                }
            }
        }

        /// <summary>Every part of mast i back in place at once (the mast stands again, a new battle).</summary>
        void ResetParts(int i)
        {
            if (parts == null) return;
            for (int k = 0; k < 2; k++)
                if (HasPart(i, k) && (parts[i, k].down || parts[i, k].raising)) FinishPart(i, k);
            if (zones != null) zones.SetMastTop(i, float.NaN);
        }

        void UpdateParts(float dt)
        {
            if (parts == null) return;
            for (int i = 0; i < masts.Length; i++)
                for (int k = 0; k < 2; k++)
                {
                    var p = parts[i, k];
                    if (p == null || !p.down) continue;
                    if (p.raising)
                    {
                        float t = Mathf.Clamp01((Time.time - p.raiseStart) / Mathf.Max(p.raiseTime, 0.2f));
                        p.angle = p.raiseFrom * (1f - Mathf.SmoothStep(0f, 1f, t));
                        p.pivot.localRotation = Quaternion.AngleAxis(p.angle, p.axis) * p.homeRot;
                        if (t >= 1f) FinishPart(i, k);
                        continue;
                    }
                    if (p.landed) continue;
                    // A rod toppling off its cap, stopped by its rigging (a small rebound)
                    float L = 8f;
                    p.speed += 1.5f * Physics.gravity.magnitude / L * Mathf.Sin(Mathf.Max(p.angle * Mathf.Deg2Rad, 0.05f)) * dt;
                    p.angle += p.speed * Mathf.Rad2Deg * dt;
                    if (p.angle >= p.rest) { p.angle = p.rest; p.landed = true; }
                    p.pivot.localRotation = Quaternion.AngleAxis(p.angle, p.axis) * p.homeRot;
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
            WreckLoad = 0f;
            if (state == null || rb == null) return;
            float stiffness = RollStiffness;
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
                if (stiffness > 0f)
                {
                    float lever = Mathf.Max(half, 1f);
                    float force = stiffness * st.heel * HeelShare() * Mathf.Deg2Rad / lever;
                    rb.AddForceAtPosition(Vector3.down * (force * k), rail, ForceMode.Force);
                    WreckLoad += force * k;
                }
            }
        }
    }
}
