using System;
using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Core;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.Ship
{
    /// <summary>Masts that lean, hang from their rigging or fall and remain attached to the ship.</summary>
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
        [Tooltip("Turn about its own axis while falling, degrees either way")]
        public float twistJitter = 18f;
        [Tooltip("The ship's side stands this high above the deck: a falling mast or its yards stop on it, m")]
        public float railHeight = 1.1f;
        [Tooltip("A falling mast keeps at least this clear of the yardarms of a mast still standing, m")]
        public float yardClearance = 1f;
        [Tooltip("Splinters where it snaps")]
        public int splinters = 45;

        [Header("Bowsprit wreck")]
        [Tooltip("Drag of the broken bowsprit, per second")]
        public float wreckDrag = 0.12f;
        [Tooltip("Seconds for the drag to build up")]
        public float wreckSettle = 2.5f;

        [Header("Mast in parts (MECHANICS.md M2.10)")]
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
            public bool down, landed, raising, alongside;
            public LineRenderer tether;
            public GameObject stumpFace, wreckFace;
            public float raiseStart, raiseTime, raiseFrom;
            public float angle, speed, rest, restPlan, twist, gravityK, landedAt, bounce;
            public Vector3 dir, axis;
            public Quaternion lean = Quaternion.identity, leanTarget = Quaternion.identity, fallFrom = Quaternion.identity;
            public Vector3 homePos;
            public readonly List<Vector3> probes = new List<Vector3>();   // points of the mast and its yardarms (pivot space)
            public Quaternion homeRot;
        }

        State[] state;
        readonly List<Mesh> fractureMeshes = new List<Mesh>();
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
        public float WreckLoad => 0f;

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
            BuildBowsprit();
        }

        void Start()
        {
            if (HasBowsprit) zones?.AddBowsprit(bowspritHeel, bowspritTip);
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


        /// <summary>A mast of any ship starts to go over the side: the ship and the foot of the mast (world).</summary>
        public static event Action<ShipMasts, Vector3> MastFell;
        /// <summary>A fallen mast comes down on the water (or settles): the ship and the foot of the mast (world).</summary>
        public static event Action<ShipMasts, Vector3> MastLanded;

        /// <summary>Mast i falls onto the deck, away from a shot travelling along <paramref name="shotVelocity"/> (world).</summary>
        public void Lean(int i, Vector3 shotVelocity)
        {
            var m = masts[i];
            if (state[i].down || m.pivot == null) return;
            Vector3 d = m.pivot.parent.InverseTransformDirection(shotVelocity);
            float side = d.x < 0f ? -1f : 1f;
            state[i].leanTarget = Quaternion.AngleAxis(-side * Mathf.Lerp(8f, 12f, Hash(i)), Vector3.forward);
        }

        public void ClearLean(int i)
        {
            if (state != null && i >= 0 && i < state.Length) state[i].leanTarget = Quaternion.identity;
        }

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
            // A broadside hit often drops the mast toward the rail. Other falls can lie across the deck.
            Vector3 shipDirection = transform.InverseTransformDirection(parent.TransformDirection(d));
            float side = shipDirection.x < 0f ? -1f : 1f;
            float fore = shipDirection.z < 0f ? -1f : 1f;
            st.alongside = R() < Mathf.Lerp(0.22f, 0.73f, Mathf.Abs(shipDirection.x));
            float lateral = st.alongside ? Mathf.Lerp(0.72f, 0.96f, R()) : Mathf.Lerp(0.22f, 0.43f, R());
            if (hull != null && !st.alongside)
            {
                float z = transform.InverseTransformPoint(m.pivot.position).z;
                float forwardSpace = hull.zMax - z, aftSpace = z - hull.zMin;
                if (Mathf.Abs(forwardSpace - aftSpace) > 12f)
                    fore = forwardSpace >= aftSpace ? 1f : -1f;
            }
            Vector3 aim = new Vector3(side * lateral, 0f, fore * Mathf.Sqrt(1f - lateral * lateral));
            d = Vector3.ProjectOnPlane(parent.InverseTransformDirection(transform.TransformDirection(aim)), Vector3.up).normalized;
            Vector3 outward = parent.InverseTransformDirection(transform.right * side);
            for (int k = 0; k < 4 && !ClearOfMasts(i, d); k++)
                d = Vector3.Lerp(d, outward, 0.075f).normalized;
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

            st.rest = st.alongside ? Mathf.Lerp(98f, 110f, R()) : Mathf.Lerp(86f, 91f, R());
            if (st.alongside) st.tether = EnableTether(i, st.tether);
            st.restPlan = st.rest;
            st.fallFrom = st.lean;
            if (zones != null) zones.SetMastTilt(i, m.pivot, Quaternion.identity);
            for (int k = 0; k < 2; k++)
            {
                if (!IsPartDown(i, k)) continue;
                var piece = parts[i, k];
                piece.raising = piece.waitingForBase = piece.hoistAfterBase = piece.settled = false;
                piece.quietFor = 0f;
                piece.position = transform.InverseTransformPoint(piece.pivot.position);
                piece.rotation = Quaternion.Inverse(transform.rotation) * piece.pivot.rotation;
                var anchor = transform.InverseTransformPoint(piece.pivot.parent.TransformPoint(piece.homePos));
                Vector3 tie = piece.position + piece.rotation * (Vector3.up * piece.tieHeight);
                piece.slackLength = Mathf.Max(3f, Vector3.Distance(anchor, tie) + 1.4f);
            }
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
            st.landed = false;
            ShowBaseFracture(i, true);

            foreach (var go in m.rigging)
                if (go != null && !ManagedStandingRig(go)) go.SetActive(false);
            if (zones != null) zones.SetMastActive(i, false);
            if (sails != null)
            {
                foreach (var y in sails.yards) if (y != null && y.IsChildOf(m.pivot)) sails.FreezeYard(y);
                if (sailMast != null)
                    for (int s = 0; s < sailMast.Length; s++)
                        if (sailMast[s] == i || sailFoot[s] == i)
                            sails.FreezeSail(s, m.pivot, sails.sails[s].kind == ShipSails.SailKind.Staysail);
            }

            UpdateRopes(true);
            Vector3 carrier = rb != null ? rb.GetPointVelocity(m.pivot.position) : Vector3.zero;
            HitEffects.Instance?.Splinters(m.pivot.position + m.pivot.up * 0.3f, parent.TransformDirection(st.dir), carrier, splinters);
            Debug.Log($"[Masts] {name}: {m.name} falls {(st.alongside ? "alongside" : "onto the ship")} (fall {st.gravityK:F2}x, twist {st.twist:F0}°, " +
                      $"lies at {st.rest:F0}°, {m.length:F0} m)", this);
        }

        /// <summary>
        /// Haul fallen mast i back up over <paramref name="seconds"/> with its yards and sails; when it stands, its rigging is set up again and its
        /// sails work. A mast still standing (broken higher up) is rigged anew in that time. False if already on its way.
        /// </summary>
        public bool Raise(int i, float seconds)
        {
            if (state == null || i < 0 || i >= masts.Length || masts[i].pivot == null) return false;
            var st = state[i];
            if (st.raising) return false;
            st.raising = true;      // (not over the side, broken higher up: the same time to rig it anew, where it stands)
            st.landed = false;
            st.raiseStart = Time.time;
            st.raiseTime = Mathf.Max(seconds, 0.5f);
            st.raiseFrom = st.angle;
            if (st.down)
                for (int k = 0; k < 2; k++)
                {
                    if (!IsPartDown(i, k)) continue;
                    var piece = parts[i, k];
                    piece.raising = false;
                    piece.waitingForBase = piece.hoistAfterBase = true;
                    if (!Looks.Off)
                    {
                        piece.hoistFrom = transform.InverseTransformPoint(piece.pivot.position);
                        piece.hoistRotation = Quaternion.Inverse(transform.rotation) * piece.pivot.rotation;
                    }
                }
            Debug.Log($"[Masts] {name}: hauling {masts[i].name} up ({st.raiseTime:F0} s)", this);
            return true;
        }

        void FinishRaise(int i)
        {
            var st = state[i];
            var m = masts[i];
            st.down = st.landed = st.raising = false;
            st.angle = 0f;
            st.lean = st.leanTarget = Quaternion.identity;
            if (st.tether != null) st.tether.enabled = false;
            ShowBaseFracture(i, false);
            m.pivot.localPosition = st.homePos;
            m.pivot.localRotation = st.homeRot;
            foreach (var go in m.rigging) if (go != null) go.SetActive(ManagedStandingRig(go) || RiggingStands(go));
            if (zones != null)
            {
                zones.SetMastActive(i, true);
                zones.SetMastTop(i, float.NaN);
            }
            bool middleDown = IsPartDown(i, PartTopmast);
            bool topDown = IsPartDown(i, PartTopgallant);
            if ((middleDown || topDown) && HasPart(i, PartTopgallant))
                HideRigOf(i, parts[i, PartTopgallant]);
            if (middleDown) HideRigOf(i, parts[i, PartTopmast]);
            for (int k = 0; k < 2; k++)
                if (HasPart(i, k)) parts[i, k].waitingForBase = false;
            UpdateRopes();
            if (sails != null)
            {
                foreach (var y in sails.yards)
                    if (y != null && y.IsChildOf(m.pivot) && !CarriesLoosePart(y)) sails.ThawYard(y);
                if (sailMast != null)
                    for (int s = 0; s < sailMast.Length; s++)
                    {
                        if (sailMast[s] != i && sailFoot[s] != i) continue;
                        var frame = sails.sails[s].frame;
                        if (IsDown(sailMast[s]) || IsDown(sailFoot[s]) || StayGone(s) || frame != null && CarriesLoosePart(frame)) continue;
                        sails.UnfreezeSail(s, easeBundledCanvas: true);
                    }
            }

            bool CarriesLoosePart(Transform t) =>
                middleDown && t.IsChildOf(parts[i, PartTopmast].pivot) ||
                topDown && t.IsChildOf(parts[i, PartTopgallant].pivot);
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
                st.lean = st.leanTarget = Quaternion.identity;
                if (st.tether != null) st.tether.enabled = false;
                ShowBaseFracture(i, false);
                if (m.pivot != null) m.pivot.localRotation = st.homeRot;
                if (zones != null) zones.SetMastTilt(i, m.pivot, Quaternion.identity);
                if (!st.down) continue;
                st.down = st.landed = st.raising = false;
                st.angle = 0f;
                if (m.pivot != null) { m.pivot.localPosition = st.homePos; m.pivot.localRotation = st.homeRot; }
                foreach (var go in m.rigging) if (go != null) go.SetActive(true);
                if (zones != null) zones.SetMastActive(i, true);
            }
            for (int i = 0; i < masts.Length; i++) ResetParts(i);
            RestoreBowsprit();
            UpdateRopes(true);
            if (sails != null) sails.Unfreeze();
        }

        void ShowBaseFracture(int mast, bool show)
        {
            if (Looks.Off) return;
            var st = state[mast];
            if (show && st.wreckFace == null)
            {
                var m = masts[mast];
                var source = m.pivot.Find("Wreck");
                if (source == null) source = m.pivot;
                var wood = source.GetComponentInChildren<MeshRenderer>();
                if (wood == null || wood.sharedMaterial == null) return;
                float radius = Mathf.Clamp(m.length * 0.013f, 0.24f, 0.85f);
                if (wood.TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null && mf.sharedMesh.isReadable)
                {
                    Matrix4x4 toFoot = m.pivot.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                    float measured = 0f;
                    foreach (var v in mf.sharedMesh.vertices)
                    {
                        Vector3 q = toFoot.MultiplyPoint3x4(v);
                        if (q.y < -0.12f || q.y > 0.65f) continue;
                        float r = Mathf.Sqrt(q.x * q.x + q.z * q.z);
                        if (r < 1.6f) measured = Mathf.Max(measured, r);
                    }
                    if (measured >= 0.2f) radius = measured;
                }

                st.stumpFace = MakeFractureFace("Mast stump fracture", m.pivot.parent, st.homePos, st.homeRot, wood, radius, 1f);
                st.wreckFace = MakeFractureFace("Mast wreck fracture", m.pivot, Vector3.zero, Quaternion.identity, wood, radius, -1f);
            }
            if (st.stumpFace != null) st.stumpFace.SetActive(show);
            if (st.wreckFace != null) st.wreckFace.SetActive(show);
        }

        GameObject MakeFractureFace(string partName, Transform parent, Vector3 pos, Quaternion rot, MeshRenderer wood, float radius, float facing)
        {
            const int sides = 11;
            var points = new Vector3[1 + 2 * sides];
            var uv = new Vector2[points.Length];
            var triangles = new int[9 * sides];
            points[0] = Vector3.up * (0.075f * facing);
            uv[0] = new Vector2(0.5f, 0.5f);
            for (int i = 0; i < sides; i++)
            {
                float a = 2f * Mathf.PI * i / sides;
                Vector3 radial = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius;
                int ring = i + 1, edge = sides + ring;
                points[ring] = radial * 0.97f - Vector3.up * (radius * 0.17f * facing);
                points[edge] = radial * Mathf.Lerp(0.79f, 1.01f, Hash(i + 120)) +
                    Vector3.up * (radius * (0.19f + Hash(i + 40) * 0.53f) * facing);
                uv[ring] = uv[edge] = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 0.5f + Vector2.one * 0.5f;
                int next = (i + 1) % sides + 1, nextEdge = sides + next;
                int tri = 9 * i;
                SetFace(tri, 0, nextEdge, edge);
                SetFace(tri + 3, ring, edge, next);
                SetFace(tri + 6, next, edge, nextEdge);
            }

            var mesh = new Mesh { name = partName, vertices = points, uv = uv, triangles = triangles };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            fractureMeshes.Add(mesh);
            var go = new GameObject(partName);
            go.layer = wood.gameObject.layer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = wood.sharedMaterial;
            renderer.renderingLayerMask = wood.renderingLayerMask;
            return go;

            void SetFace(int start, int a, int b, int c)
            {
                triangles[start] = a;
                triangles[start + 1] = facing > 0f ? b : c;
                triangles[start + 2] = facing > 0f ? c : b;
            }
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
            Quaternion rot = Quaternion.AngleAxis(angle, st.axis) * Quaternion.AngleAxis(st.twist * progress, Vector3.up) *
                Quaternion.Slerp(st.fallFrom, Quaternion.identity, progress) * st.homeRot;
            float top = hull.deckY + railHeight;
            foreach (var probe in st.probes)
            {
                Vector3 p = transform.InverseTransformPoint(parent.TransformPoint(FallingFoot(st, progress) + rot * probe));
                if (p.y > top || p.y < hull.keelY || p.z < hull.zMin || p.z > hull.zMax) continue;
                if (Mathf.Abs(p.x - hull.centerX) < hull.HalfWidthAt(p.z)) return true;
            }
            return false;
        }

        static Vector3 FallingFoot(State st, float progress) =>
            st.homePos + st.dir * (0.72f * progress) + Vector3.up * (0.28f * Mathf.Sin(Mathf.PI * progress));

        void Update()
        {
            if (state == null) return;
            if (ropeMeshes == null) FindRopes();
            using var perf = PerfTimer.Measure("Masts");
            float dt = Time.deltaTime;
            bool leanChanged = false;
            UpdateBowsprit(dt);
            for (int i = 0; i < masts.Length; i++)
            {
                var st = state[i];
                var m = masts[i];
                if (m.pivot == null) continue;
                if (!st.down)
                {
                    if (st.lean != st.leanTarget)
                    {
                        st.lean = Quaternion.RotateTowards(st.lean, st.leanTarget, dt * 15f);
                        leanChanged = true;
                        m.pivot.localRotation = st.lean * st.homeRot;
                        if (zones != null) zones.SetMastTilt(i, m.pivot, st.lean);
                    }
                    if (st.raising && Time.time - st.raiseStart >= st.raiseTime)
                        FinishRaise(i);
                    continue;
                }
                if (st.raising)
                {
                    float t = Mathf.Clamp01((Time.time - st.raiseStart) / st.raiseTime);
                    st.angle = st.raiseFrom * (1f - Mathf.SmoothStep(0f, 1f, t));
                    float pr = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(st.angle / Mathf.Max(st.restPlan, 1f)));
                    m.pivot.localPosition = FallingFoot(st, pr);
                    m.pivot.localRotation = Quaternion.AngleAxis(st.angle, st.axis) * Quaternion.AngleAxis(st.twist * pr, Vector3.up) * Quaternion.Slerp(st.fallFrom, Quaternion.identity, pr) * st.homeRot;
                    DrawLowerTether(m, st);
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
                        MastLanded?.Invoke(this, m.pivot.position);
                    }
                }
                float angle = st.angle;
                if (st.landed)
                {
                    // A small rebound as the spars settle on deck.
                    float t = Time.time - st.landedAt;
                    angle = st.rest - st.bounce * Mathf.Exp(-t / 0.6f) * Mathf.Abs(Mathf.Sin(t * Mathf.PI * 1.4f));
                }
                float progress = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(angle / Mathf.Max(st.restPlan, 1f)));
                m.pivot.localPosition = FallingFoot(st, progress);
                m.pivot.localRotation = Quaternion.AngleAxis(angle, st.axis) *
                    Quaternion.AngleAxis(st.twist * progress, Vector3.up) *
                    Quaternion.Slerp(st.fallFrom, Quaternion.identity, progress) * st.homeRot;
                DrawLowerTether(m, st);
            }
            UpdateParts(dt);
            if (!Looks.Off)
            {
                bool followWreck = Time.time >= nextWreckRopePose && WreckRopesMoving();
                if (followWreck) nextWreckRopePose = Time.time + 0.05f;
                if (leanChanged || followWreck) UpdateRopes(leanChanged, followWreck);
            }
        }

        // ------------------------------------------------------------------ the mast in parts (MECHANICS.md M2.2)
        // Cut at load time for every ship (no model or scene work): above the lower mast, the topmast (the topsail's
        // tier and up) and the topgallant mast (the tier above) get their own hinges on the caps. A part shot away
        // drops off its cap with its yards and sails and hangs by its rigging.

        public const int PartTopmast = 0, PartTopgallant = 1;

        class Part
        {
            public Transform pivot;
            public Vector3 homePos;
            public Quaternion homeRot;
            public float cutY;                 // along the mast, the mast pivot's space
            public bool down, raising, settled, waitingForBase, hoistAfterBase;
            public float rest, raiseStart, raiseTime, quietFor, hoistDegrees;
            public Vector3 direction, angularVelocity, raisePos, position, velocity, hoistFrom;
            public Quaternion raiseRot, rotation, hoistRotation;
            public float movingFor, length, tieHeight, slackLength;
            public readonly List<Vector3> probes = new List<Vector3>();
            public LineRenderer tether;
            public int support = -1;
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
            p.direction = transform.InverseTransformDirection(parent.TransformDirection(d)).normalized;
            p.support = FindPartSupport(i, p);
            p.down = true;
            p.raising = p.waitingForBase = p.hoistAfterBase = p.settled = false;
            p.quietFor = 0f;
            p.position = transform.InverseTransformPoint(p.pivot.position);
            p.rotation = Quaternion.Inverse(transform.rotation) * p.pivot.rotation;
            p.velocity = p.direction * 1.05f;
            p.angularVelocity = Vector3.Cross(Vector3.up, p.direction) * 6f;
            p.movingFor = 0f;
            p.length = Mathf.Max(2f, masts[i].length - p.cutY);
            p.tieHeight = Mathf.Clamp(p.length * 0.19f, 1.2f, 4f);
            if (!Looks.Off) BuildPartProbes(p);
            bool flips = BattleRng.Value(RngShip, BattleRng.Src.Mast, sub) < 0.5f;
            p.rest = flips ? 155f : 58f;
            p.tether = EnableTether(i, p.tether);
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
            if (zones != null)
            {
                Vector3 cap = p.pivot.parent.TransformPoint(p.homePos);
                zones.SetMastTop(i, Mathf.Min(zones.MastTopNow(i), transform.InverseTransformPoint(cap).y));
            }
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
            p.raiseRot = p.pivot.localRotation;
            p.raisePos = p.pivot.localPosition;
            if (p.hoistAfterBase && !Looks.Off)
            {
                p.hoistFrom = transform.InverseTransformPoint(p.pivot.position);
                p.hoistRotation = Quaternion.Inverse(transform.rotation) * p.pivot.rotation;
                var parent = p.pivot.parent;
                Vector3 cap = transform.InverseTransformPoint(parent.TransformPoint(p.homePos));
                Quaternion upright = Quaternion.Inverse(transform.rotation) * parent.rotation * p.homeRot;
                Vector3 axis = Vector3.Cross(Vector3.up, p.direction).normalized;
                p.hoistDegrees = 100f;
                for (float angle = 180f; angle >= 100f; angle -= 5f)
                {
                    if (PartDeckLift(p, cap, Quaternion.AngleAxis(angle, axis) * upright, out _) > 0f) continue;
                    p.hoistDegrees = angle;
                    break;
                }
            }
            Debug.Log($"[Masts] {name}: {masts[i].name} {(part == PartTopmast ? "topmast" : "topgallant mast")} sent back up ({p.raiseTime:F0} s)", this);
        }

        void FinishPart(int i, int part)
        {
            var p = parts[i, part];
            p.down = p.raising = p.waitingForBase = p.hoistAfterBase = false;
            if (p.tether != null) p.tether.enabled = false;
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
                    if (!stillDown) sails.UnfreezeSail(s, easeBundledCanvas: true);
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

        int FindPartSupport(int mast, Part part)
        {
            int nearest = -1;
            float distance = float.PositiveInfinity;
            for (int i = 0; i < masts.Length; i++)
            {
                if (i == mast || IsDown(i) || masts[i].pivot == null) continue;
                float d = (masts[i].pivot.position - part.pivot.position).sqrMagnitude;
                if (d >= distance) continue;
                distance = d;
                nearest = i;
            }
            return nearest;
        }

        LineRenderer EnableTether(int mast, LineRenderer line)
        {
            if (Looks.Off) return line;
            if (line == null)
            {
                Material material = null;
                foreach (var rig in masts[mast].rigging)
                {
                    if (rig == null) continue;
                    var renderer = rig.GetComponentInChildren<MeshRenderer>(true);
                    if (renderer == null) continue;
                    material = renderer.sharedMaterial;
                    if (material != null) break;
                }
                if (material == null) return null;
                var go = new GameObject("Wreck stay");
                go.transform.SetParent(transform, false);
                line = go.AddComponent<LineRenderer>();
                line.sharedMaterial = material;
                line.startWidth = line.endWidth = 0.075f;
                line.positionCount = 2;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            line.enabled = true;
            return line;
        }

        void DrawLowerTether(Mast mast, State st)
        {
            if (st.tether == null || !st.tether.enabled || hull == null) return;
            Vector3 heel = transform.InverseTransformPoint(mast.pivot.parent.TransformPoint(st.homePos));
            float side = transform.InverseTransformDirection(mast.pivot.parent.TransformDirection(st.dir)).x < 0f ? -1f : 1f;
            float half = Mathf.Max(1f, hull.HalfWidthAt(heel.z));
            Vector3 cleat = new Vector3(hull.centerX + side * half * 0.85f, hull.deckY + 0.65f, heel.z);
            st.tether.SetPosition(0, transform.TransformPoint(cleat));
            st.tether.SetPosition(1, mast.pivot.TransformPoint(Vector3.up * (half + 1.5f)));
        }

        void BuildPartProbes(Part p)
        {
            p.probes.Clear();
            p.probes.Add(Vector3.zero);
            for (float h = 1.1f; h < p.length; h += 1.1f) p.probes.Add(Vector3.up * h);
            p.probes.Add(Vector3.up * p.length);
            if (sails == null) return;
            foreach (var yard in sails.yards)
            {
                if (yard == null || !yard.IsChildOf(p.pivot)) continue;
                float half = SparHalf(yard, out Vector3 centre);
                if (half <= 0f) continue;
                p.probes.Add(p.pivot.InverseTransformPoint(yard.TransformPoint(centre)));
                p.probes.Add(p.pivot.InverseTransformPoint(yard.TransformPoint(centre - Vector3.right * half)));
                p.probes.Add(p.pivot.InverseTransformPoint(yard.TransformPoint(centre + Vector3.right * half)));
            }
        }

        Vector3 PartAnchor(Part p, Vector3 cap, bool lowerFalling)
        {
            if (lowerFalling || p.support < 0 || IsDown(p.support)) return cap;
            var neighbor = masts[p.support];
            float h = Mathf.Min(neighbor.length * 0.8f, p.cutY + 2f);
            if (IsPartDown(p.support, PartTopmast)) h = Mathf.Min(h, parts[p.support, PartTopmast].cutY);
            else if (IsPartDown(p.support, PartTopgallant)) h = Mathf.Min(h, parts[p.support, PartTopgallant].cutY);
            return transform.InverseTransformPoint(neighbor.pivot.TransformPoint(Vector3.up * h));
        }

        void MoveBrokenPart(Part p, Vector3 cap, Vector3 support, bool lowerFalling, float settling, float dt)
        {
            if (p.settled)
            {
                p.pivot.SetPositionAndRotation(transform.TransformPoint(p.position), transform.rotation * p.rotation);
                return;
            }

            Vector3 gravity = transform.InverseTransformDirection(Physics.gravity);
            Vector3 down = gravity.normalized;
            Vector3 side = p.direction;
            bool flipped = p.rest > 90f;
            Vector3 lean = Vector3.Slerp(-down, side, Mathf.Min(90f, p.rest) / 90f);
            Vector3 target = flipped ? Vector3.Slerp(side, down, (p.rest - 90f) / 90f) : lean;
            Vector3 offset = side * (flipped ? 1.35f : 0.95f) + down * 1.2f;
            offset += Vector3.ClampMagnitude(support - cap, 2.5f) * 0.3f;

            int steps = Mathf.Max(1, Mathf.CeilToInt(dt / 0.0125f));
            float step = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                p.movingFor += step;
                p.velocity += gravity * step;
                if (lowerFalling)
                {
                    // After the foot breaks, the piece moves independently. A slack stay cannot pull on it.
                    PullTautStay(p, cap, step);
                    p.velocity *= Mathf.Exp(-Mathf.Lerp(0.35f, 3.2f, settling) * step);
                    p.angularVelocity *= Mathf.Exp(-Mathf.Lerp(0.42f, 3.7f, settling) * step);
                }
                else
                {
                    float catchRope = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.28f, 0.8f, p.movingFor));
                    Vector3 tension = ((cap + offset - p.position) * 19f - p.velocity * 5f - gravity * 0.85f) * catchRope;
                    p.velocity += tension * step;

                    float turn = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.12f, flipped ? 2.1f : 1.25f, p.movingFor));
                    Vector3 aim = Vector3.Slerp(-down, target, turn);
                    Quaternion.FromToRotation(p.rotation * Vector3.up, aim).ToAngleAxis(out float degrees, out Vector3 axis);
                    if (degrees > 180f) degrees -= 360f;
                    p.angularVelocity += axis * (degrees * Mathf.Lerp(1.5f, 3.1f, catchRope) * step);
                    p.angularVelocity *= Mathf.Exp(-1.9f * step);
                }

                p.position += p.velocity * step;
                p.angularVelocity = Vector3.ClampMagnitude(p.angularVelocity, flipped ? 68f : 52f);
                float speed = p.angularVelocity.magnitude;
                if (speed > 0.01f)
                    p.rotation = Quaternion.AngleAxis(speed * step, p.angularVelocity / speed) * p.rotation;

                bool contact = KeepPartAboveDeck(p, step, lowerFalling, settling);
                if (settling <= 0f) continue;
                Vector3 tie = p.position + p.rotation * (Vector3.up * p.tieHeight);
                bool held = contact || Vector3.Distance(cap, tie) >= p.slackLength - 0.08f;
                bool slow = p.velocity.sqrMagnitude < 0.12f && p.angularVelocity.sqrMagnitude < 9f;
                p.quietFor = held && slow ? p.quietFor + step : 0f;
                if (p.quietFor >= 0.5f)
                {
                    p.settled = true;
                    break;
                }
            }
            p.pivot.SetPositionAndRotation(transform.TransformPoint(p.position), transform.rotation * p.rotation);
        }

        static void PullTautStay(Part p, Vector3 anchor, float dt)
        {
            Vector3 along = p.rotation * Vector3.up;
            Vector3 span = anchor - (p.position + along * p.tieHeight);
            float distance = span.magnitude;
            if (distance <= p.slackLength) return;
            Vector3 direction = span / distance;
            Vector3 arm = along * (p.tieHeight - p.length * 0.5f);
            Vector3 tieVelocity = p.velocity + Vector3.Cross(p.angularVelocity * Mathf.Deg2Rad, arm);
            float stretch = distance - p.slackLength;
            float speedAway = Mathf.Max(0f, -Vector3.Dot(tieVelocity, direction));
            Vector3 pull = direction * Mathf.Min(65f, 29f * stretch + 4f * speedAway);
            p.velocity += pull * dt;
            p.angularVelocity += Vector3.Cross(arm, pull) * (12f * Mathf.Rad2Deg * dt / (p.length * p.length));
        }

        float PartDeckLift(Part p, Vector3 position, Quaternion rotation, out Vector3 contact)
        {
            contact = Vector3.zero;
            if (hull == null) return 0f;
            float lift = 0f;
            foreach (Vector3 probe in p.probes)
            {
                Vector3 arm = rotation * probe;
                Vector3 point = position + arm;
                if (point.z < hull.zMin || point.z > hull.zMax) continue;
                if (Mathf.Abs(point.x - hull.centerX) > hull.HalfWidthAt(point.z) + 0.35f) continue;
                float rail = zones != null ? zones.RailTopAt(point.z) : float.NaN;
                float deck = float.IsNaN(rail) ? hull.deckY : Mathf.Max(hull.deckY, rail - 0.85f);
                float penetration = deck + 0.28f - point.y;
                if (penetration <= lift) continue;
                lift = penetration;
                contact = arm;
            }
            return lift;
        }

        bool KeepPartAboveDeck(Part p, float dt, bool loose, float settling)
        {
            float lift = PartDeckLift(p, p.position, p.rotation, out Vector3 contact);
            if (lift <= 0f) return false;
            p.position.y += lift;
            if (loose)
            {
                Vector3 lever = contact - p.rotation * (Vector3.up * (p.length * 0.5f));
                float impact = Mathf.Min(5f, Mathf.Max(0f, -p.velocity.y - Vector3.Cross(p.angularVelocity * Mathf.Deg2Rad, lever).y));
                p.angularVelocity += Vector3.Cross(lever, Vector3.up * (impact * (1f - settling))) *
                    (6f * Mathf.Rad2Deg / (p.length * p.length));
                p.velocity *= Mathf.Exp(-4f * dt);
            }
            p.velocity.y = Mathf.Max(p.velocity.y, 0f);
            p.angularVelocity *= 0.86f;
            return true;
        }

        void HoistLoosePart(Part p, float progress, float dt)
        {
            var parent = p.pivot.parent;
            Vector3 cap = transform.InverseTransformPoint(parent.TransformPoint(p.homePos));
            Quaternion upright = Quaternion.Inverse(transform.rotation) * parent.rotation * p.homeRot;
            Vector3 side = Vector3.ProjectOnPlane(p.direction, Vector3.up).normalized;
            Vector3 axis = Vector3.Cross(Vector3.up, side).normalized;
            Vector3 clearance = side * Mathf.Clamp(p.length * 0.13f, 1.25f, 4.5f);
            Quaternion inverted = Quaternion.AngleAxis(p.hoistDegrees, axis) * upright;
            Vector3 approach = new Vector3(cap.x, p.hoistFrom.y, cap.z) + clearance;
            if (hull != null)
            {
                float topBelowFoot = p.length * Mathf.Max(0f, -Mathf.Cos(p.hoistDegrees * Mathf.Deg2Rad));
                approach.y = Mathf.Max(approach.y, hull.deckY + topBelowFoot + 0.28f);
            }
            approach.y = Mathf.Min(approach.y, cap.y - 0.9f);

            // Hoist only to the cap. Once the broken faces meet, rotate about that contact point.
            float gather = Phase(0f, 0.27f);
            float lift = Phase(0.27f, 0.73f);
            float turn = Phase(0.73f, 1f);
            p.position = progress < 0.27f ? Vector3.Lerp(p.hoistFrom, approach, gather) : Vector3.Lerp(approach, cap, lift);
            p.rotation = progress < 0.27f ? Quaternion.Slerp(p.hoistRotation, inverted, gather)
                : Quaternion.AngleAxis(Mathf.Lerp(p.hoistDegrees, 0f, turn), axis) * upright;
            p.velocity = p.angularVelocity = Vector3.zero;
            if (progress < 0.73f)
            {
                KeepPartAboveDeck(p, dt, false, 0f);
                p.position.y = Mathf.Min(p.position.y, cap.y);
            }
            p.pivot.SetPositionAndRotation(transform.TransformPoint(p.position), transform.rotation * p.rotation);
            DrawPartHaul(p, transform.TransformPoint(cap), progress < 1f);

            float Phase(float start, float end) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(start, end, progress));
        }

        static void DrawPartHaul(Part p, Vector3 anchor, bool show)
        {
            if (p.tether == null) return;
            Vector3 tie = p.pivot.TransformPoint(Vector3.up * p.tieHeight);
            p.tether.SetPosition(0, anchor);
            p.tether.SetPosition(1, tie);
            p.tether.enabled = show;
        }

        void UpdateParts(float dt)
        {
            if (parts == null) return;
            dt = Mathf.Min(dt, 0.05f);
            for (int i = 0; i < masts.Length; i++)
                for (int k = 0; k < 2; k++)
                {
                    var p = parts[i, k];
                    if (p == null || !p.down) continue;
                    if (p.waitingForBase)
                    {
                        if (Looks.Off) continue;
                        p.pivot.SetPositionAndRotation(transform.TransformPoint(p.hoistFrom), transform.rotation * p.hoistRotation);
                        Vector3 capAt = p.pivot.parent.TransformPoint(p.homePos);
                        Vector3 tie = p.pivot.TransformPoint(Vector3.up * p.tieHeight);
                        DrawPartHaul(p, capAt, (capAt - tie).sqrMagnitude <= 4f * p.slackLength * p.slackLength);
                        continue;
                    }
                    if (p.raising)
                    {
                        float progress = Mathf.Clamp01((Time.time - p.raiseStart) / p.raiseTime);
                        if (progress >= 1f) { FinishPart(i, k); continue; }
                        if (Looks.Off) continue;
                        if (p.hoistAfterBase) HoistLoosePart(p, progress, dt);
                        else
                        {
                            float t = Mathf.SmoothStep(0f, 1f, progress);
                            p.pivot.localRotation = Quaternion.Slerp(p.raiseRot, p.homeRot, t);
                            p.pivot.localPosition = Vector3.Lerp(p.raisePos, p.homePos, t);
                        }
                        if (p.hoistAfterBase) continue;
                    }

                    if (Looks.Off) continue;
                    bool lowerFalling = IsDown(i) && !IsRaising(i);
                    Vector3 cap = transform.InverseTransformPoint(p.pivot.parent.TransformPoint(p.homePos));
                    Vector3 anchor = PartAnchor(p, cap, lowerFalling);
                    float settling = lowerFalling && state[i].landed
                        ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 1.8f, Time.time - state[i].landedAt))
                        : 0f;
                    if (!p.raising) MoveBrokenPart(p, cap, anchor, lowerFalling, settling, dt);
                    if (p.tether != null)
                    {
                        p.tether.SetPosition(0, transform.TransformPoint(anchor));
                        p.tether.SetPosition(1, p.pivot.TransformPoint(Vector3.up * p.tieHeight));
                    }
                }
        }
    }
}
