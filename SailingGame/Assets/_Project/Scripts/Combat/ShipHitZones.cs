using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>What a ball hit. Deck = it flew low across the open deck (over the rail), through the crew there.</summary>
    public enum HitPart { Hull, Mast, Yard, Sail, Deck, Bowsprit }

    /// <summary>
    /// Where cannonballs can hit a ship. Built for any ship from what was measured on its model:
    /// - hull: a closed mesh lofted through the hull's cross-sections (measured by the scene builder, keel to rail);
    /// - masts: capsules from the deck up past the highest yard; yards: capsules along each yard (they turn when braced);
    /// - sails: tested against the live canvas itself (ShipSails), so a hit lands exactly on the cloth.
    /// The colliders live on a separate kinematic object that follows the ship: under the ship's own Rigidbody
    /// they would change its mass and inertia (and a concave hull can't be on a moving body).
    /// Every zone knows what it is (part + index), so damage (Stage 3) can hang hit points on it.
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public class ShipHitZones : MonoBehaviour
    {
        [Header("Hull (measured by the scene builder, ship local space)")]
        public int hullSlices;
        public int hullLevels;
        public float hullZMin, hullZMax;
        [Tooltip("Height of each level (local Y), keel to the highest rail")]
        public float[] hullLevelY = new float[0];
        [Tooltip("Hull top (rail) per slice, local Y")]
        public float[] hullTopY = new float[0];
        [Tooltip("Half-width per slice and level: index = slice * hullLevels + level")]
        public float[] hullHalfWidths = new float[0];

        [Header("Masts and yards")]
        public float mastRadius = 0.35f;
        [Tooltip("The mast goes up this far above its highest yard")]
        public float mastAboveTopYard = 2.5f;
        public float yardRadius = 0.18f;
        [Tooltip("A ball this low over the rail (m) flies through the people on deck")]
        public float deckSweepHeight = 1.2f;

        public static readonly List<ShipHitZones> All = new List<ShipHitZones>();
        static readonly Dictionary<Collider, (ShipHitZones ship, HitPart part, int index)> zoneOf =
            new Dictionary<Collider, (ShipHitZones, HitPart, int)>();

        public ShipHull Hull { get; private set; }
        public ShipSails Sails { get; private set; }
        public Rigidbody Body { get; private set; }
        public Collider HullCollider { get; private set; }
        /// <summary>The object the colliders are on (it follows the ship).</summary>
        public Transform ZoneRoot => zoneRoot;
        /// <summary>Masts, bow first (index = the Mast zone index): position along the ship and top, ship space.</summary>
        public IReadOnlyList<(float z, float top)> Masts => mastList;
        /// <summary>Which mast a yard (Yard zone index) is on.</summary>
        readonly List<Collider> mastColliders = new List<Collider>(), yardColliders = new List<Collider>();

        /// <summary>A mast (and its yards) can be hit or not (it went over the side).</summary>
        public void SetMastActive(int mast, bool on)
        {
            if (mast >= 0 && mast < mastColliders.Count && mastColliders[mast] != null) mastColliders[mast].enabled = on;
            for (int i = 0; i < yardColliders.Count; i++)
                if (YardMast(i) == mast && yardColliders[i] != null) yardColliders[i].enabled = on;
        }

        /// <summary>The yard (its pivot, as in ShipSails.yards) can be hit or not (its part of the mast was shot away).</summary>
        public void SetYardActive(Transform yard, bool on)
        {
            for (int i = 0; i < yardZones.Count; i++)
                if (yardZones[i].source == yard && i < yardColliders.Count && yardColliders[i] != null)
                    yardColliders[i].enabled = on && (YardMast(i) < 0 || YardMast(i) >= mastColliders.Count || mastColliders[YardMast(i)] == null || mastColliders[YardMast(i)].enabled);
        }

        readonly List<float> mastTop = new List<float>();
        readonly List<(Transform pivot, Quaternion tilt)> mastPose = new List<(Transform, Quaternion)>();
        CapsuleCollider bowspritCollider;

        public void AddBowsprit(Vector3 heel, Vector3 tip)
        {
            if (zoneRoot == null || bowspritCollider != null) return;
            var go = new GameObject("Bowsprit");
            go.transform.SetParent(zoneRoot, false);
            go.transform.localPosition = (heel + tip) * 0.5f;
            go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, tip - heel);
            bowspritCollider = go.AddComponent<CapsuleCollider>();
            bowspritCollider.radius = Mathf.Max(0.25f, mastRadius);
            bowspritCollider.height = Vector3.Distance(heel, tip);
            zoneOf[bowspritCollider] = (this, HitPart.Bowsprit, 0);
        }

        public void SetBowspritActive(bool on)
        {
            if (bowspritCollider != null) bowspritCollider.enabled = on;
        }

        public void SetMastTilt(int mast, Transform pivot, Quaternion lean)
        {
            if (mast < 0 || mast >= mastPose.Count || pivot == null) return;
            var parent = pivot.parent;
            Quaternion parentRotation = parent != null ? Quaternion.Inverse(transform.rotation) * parent.rotation : Quaternion.identity;
            mastPose[mast] = (pivot, parentRotation * lean * Quaternion.Inverse(parentRotation));
        }

        public void SetMastTop(int mast, float top)
        {
            if (mast < 0 || mast >= mastTop.Count) return;
            mastTop[mast] = float.IsNaN(top) ? mastList[mast].top : Mathf.Clamp(top, Hull.deckY + 1f, mastList[mast].top);
        }

        public float MastTopNow(int mast) => mast >= 0 && mast < mastTop.Count ? mastTop[mast] : float.NaN;

        /// <summary>The yard pivot (as in ShipSails.yards) of a Yard zone index.</summary>
        public Transform YardSource(int yardIndex) => yardIndex >= 0 && yardIndex < yardZones.Count ? yardZones[yardIndex].source : null;
        public int YardMast(int yardIndex) => yardIndex >= 0 && yardIndex < yardMast.Count ? yardMast[yardIndex] : -1;
        /// <summary>The mast nearest to a point along the ship (ship-space Z), or -1 if there are none.</summary>
        public int NearestMast(float z)
        {
            int best = -1;
            for (int i = 0; i < mastList.Count; i++)
                if (best < 0 || Mathf.Abs(mastList[i].z - z) < Mathf.Abs(mastList[best].z - z)) best = i;
            return best;
        }

        Transform zoneRoot;
        readonly List<(Transform zone, Transform source)> yardZones = new List<(Transform, Transform)>();
        readonly List<(float z, float top)> mastList = new List<(float, float)>();
        readonly List<int> yardMast = new List<int>();
        Mesh hullMesh;

        void Awake()
        {
            Hull = GetComponent<ShipHull>();
            Sails = GetComponent<ShipSails>();
            Body = GetComponent<Rigidbody>();
            Build();
        }

        void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
            if (zoneRoot != null) zoneRoot.gameObject.SetActive(true);
        }

        void OnDisable()
        {
            All.Remove(this);
            if (zoneRoot != null) zoneRoot.gameObject.SetActive(false);
        }

        void OnDestroy()
        {
            if (zoneRoot == null) return;
            foreach (var c in zoneRoot.GetComponentsInChildren<Collider>(true)) zoneOf.Remove(c);
            Destroy(zoneRoot.gameObject);
            if (hullMesh != null) Destroy(hullMesh);
        }

        int syncedFrame = -1;

        /// <summary>Moves every ship's zones to where the ship is now (call before testing anything against them).</summary>
        public static void SyncAll()
        {
            bool moved = false;
            foreach (var z in All) moved |= z.SyncOnce();
            if (moved) Physics.SyncTransforms();
        }

        /// <summary>
        /// Moves this ship's zones to where she is now; false if that was done this frame already. Outside the physics step
        /// the ships do not move again within a frame: the aim (ShipAiming) and the balls (CannonballSystem) sync a ship once.
        /// The caller then calls Physics.SyncTransforms, once for all the ships it moved.
        /// </summary>
        public bool SyncOnce()
        {
            bool step = Time.inFixedTimeStep;
            if (!step && syncedFrame == Time.frameCount) return false;
            syncedFrame = step ? -1 : Time.frameCount;
            Sync();
            return true;
        }

        /// <summary>Her zones are where she is. If not, they stand where she was when something was last near her (#250):
        /// a ray that meets them there has met nothing.</summary>
        public bool SyncedNow => syncedFrame == Time.frameCount;

        /// <summary>No part of her (hull, spars, canvas) is farther than this from her transform, m, with room to spare (#250).</summary>
        public float Reach { get; private set; }

        public static bool Lookup(Collider c, out ShipHitZones ship, out HitPart part, out int index)
        {
            if (c != null && zoneOf.TryGetValue(c, out var z)) { ship = z.ship; part = z.part; index = z.index; return true; }
            ship = null; part = HitPart.Hull; index = -1;
            return false;
        }

        /// <summary>
        /// Does a ball's move from <paramref name="a"/> to <paramref name="b"/> (world) cross the space just above the rail,
        /// over the deck, where the crew stands? <paramref name="point"/> = where (world).
        /// </summary>
        public bool CrossesDeck(Vector3 a, Vector3 b, out Vector3 point)
        {
            point = default;
            int S = hullSlices;
            if (S < 2 || hullTopY.Length != S || Hull == null) return false;
            var t = transform;
            Vector3 la = t.InverseTransformPoint(a), lb = t.InverseTransformPoint(b);
            float zLo = Mathf.Min(hullZMin, hullZMax), zHi = Mathf.Max(hullZMin, hullZMax);
            if (Mathf.Max(la.z, lb.z) < zLo || Mathf.Min(la.z, lb.z) > zHi) return false;
            float maxHalf = 0f;
            foreach (float w in Hull.halfWidths) maxHalf = Mathf.Max(maxHalf, w);
            float cx = Hull.centerX;
            if (Mathf.Max(la.x, lb.x) < cx - maxHalf || Mathf.Min(la.x, lb.x) > cx + maxHalf) return false;
            if (Mathf.Max(la.y, lb.y) < hullMinTop || Mathf.Min(la.y, lb.y) > hullMaxTop + deckSweepHeight) return false;
            int steps = Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(la, lb) / 0.5f), 1, 16);
            for (int k = 0; k <= steps; k++)
            {
                Vector3 p = Vector3.Lerp(la, lb, k / (float)steps);
                if (p.z < zLo || p.z > zHi) continue;
                int si = Mathf.Clamp(Mathf.RoundToInt(Mathf.InverseLerp(hullZMin, hullZMax, p.z) * (S - 1)), 0, S - 1);
                float top = hullTopY[si];
                if (p.y < top || p.y > top + deckSweepHeight) continue;
                if (Mathf.Abs(p.x - cx) > Hull.HalfWidthAt(p.z)) continue;
                point = t.TransformPoint(p);
                return true;
            }
            return false;
        }

        /// <summary>
        /// The top of the side (rail, bulwark) at a point along the ship, ship space; NaN if the hull wasn't measured.
        /// </summary>
        public float RailTopAt(float z)
        {
            int S = hullSlices;
            if (S < 2 || hullTopY.Length != S) return float.NaN;
            float t = Mathf.Clamp01(Mathf.InverseLerp(hullZMin, hullZMax, z)) * (S - 1);
            int i = Mathf.Min((int)t, S - 2);
            return Mathf.Lerp(hullTopY[i], hullTopY[i + 1], t - i);
        }

        float hullMinTop = float.MaxValue, hullMaxTop = float.MinValue;

        void Sync()
        {
            if (zoneRoot == null) return;
            var t = transform;
            zoneRoot.SetPositionAndRotation(t.position, t.rotation);
            Quaternion inv = Quaternion.Inverse(t.rotation);
            for (int i = 0; i < mastColliders.Count; i++)
            {
                if (!(mastColliders[i] is CapsuleCollider cap) || !cap.enabled) continue;
                cap.height = mastTop[i] - Hull.deckY;
                var (pivot, tilt) = mastPose[i];
                Vector3 centre = new Vector3(Hull.centerX, Hull.deckY + cap.height * 0.5f, mastList[i].z);
                if (pivot != null)
                {
                    Vector3 heel = t.InverseTransformPoint(pivot.position);
                    centre = heel + tilt * (centre - heel);
                }
                cap.transform.localPosition = centre;
                cap.transform.localRotation = tilt;
            }
            foreach (var (zone, source) in yardZones)
            {
                if (source == null) continue;
                zone.localPosition = t.InverseTransformPoint(source.position);
                zone.localRotation = inv * source.rotation;
            }
        }

        void Build()
        {
            var rootGo = new GameObject($"{name} Hit Zones");
            zoneRoot = rootGo.transform;
            zoneRoot.SetPositionAndRotation(transform.position, transform.rotation);
            var rb = rootGo.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.useGravity = false;
            rb.detectCollisions = true;

            // Hull
            foreach (float top in hullTopY) { hullMinTop = Mathf.Min(hullMinTop, top); hullMaxTop = Mathf.Max(hullMaxTop, top); }
            hullMesh = BuildHullMesh();
            if (hullMesh != null)
            {
                var go = new GameObject("Hull");
                go.transform.SetParent(zoneRoot, false);
                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = hullMesh;
                HullCollider = mc;
                zoneOf[mc] = (this, HitPart.Hull, 0);
            }
            else Debug.LogWarning($"{name}: no hull measurement for hit zones (rebuild the scene).", this);

            // Masts (yards grouped by where they are along the ship) and yards
            if (Sails != null && Sails.yards != null && Sails.yards.Length > 0)
            {
                var masts = new List<(float z, float top, List<Transform> yards)>();
                foreach (var y in Sails.yards)
                {
                    if (y == null) continue;
                    Vector3 p = transform.InverseTransformPoint(y.position);
                    int m = masts.FindIndex(e => Mathf.Abs(e.z - p.z) < 2.5f);
                    if (m < 0) { masts.Add((p.z, p.y, new List<Transform> { y })); continue; }
                    var e2 = masts[m];
                    e2.yards.Add(y);
                    masts[m] = (e2.z, Mathf.Max(e2.top, p.y), e2.yards);
                }
                masts.Sort((a, b) => (b.z * Hull.bowSign).CompareTo(a.z * Hull.bowSign)); // bow first
                int yardIndex = 0;
                for (int i = 0; i < masts.Count; i++)
                {
                    var go = new GameObject($"Mast{i + 1}");
                    go.transform.SetParent(zoneRoot, false);
                    float bottom = Hull.deckY, top = masts[i].top + mastAboveTopYard;
                    go.transform.localPosition = new Vector3(Hull.centerX, (bottom + top) * 0.5f, masts[i].z);
                    var cap = go.AddComponent<CapsuleCollider>();
                    cap.direction = 1;
                    cap.radius = mastRadius;
                    cap.height = top - bottom;
                    zoneOf[cap] = (this, HitPart.Mast, i);
                    mastColliders.Add(cap);
                    mastList.Add((masts[i].z, top));
                    mastTop.Add(top);
                    mastPose.Add((null, Quaternion.identity));

                    foreach (var y in masts[i].yards)
                    {
                        var spar = y.Find("Spar");
                        var mf = spar != null ? spar.GetComponent<MeshFilter>() : null;
                        if (mf == null || mf.sharedMesh == null) continue;
                        Bounds b = mf.sharedMesh.bounds;
                        var yg = new GameObject($"Mast{i + 1}_{y.name}");
                        yg.transform.SetParent(zoneRoot, false);
                        var yc = yg.AddComponent<CapsuleCollider>();
                        yc.direction = 0;
                        yc.center = spar.localPosition + b.center;
                        yc.radius = yardRadius;
                        yc.height = b.size.x;
                        zoneOf[yc] = (this, HitPart.Yard, yardIndex++);
                        yardColliders.Add(yc);
                        yardMast.Add(i);
                        yardZones.Add((yg.transform, y));
                    }
                }
            }
            float tall = Hull.deckY;
            foreach (var m in mastList) tall = Mathf.Max(tall, m.top);
            if (hullTopY.Length > 0) tall = Mathf.Max(tall, hullMaxTop);
            // Half as long again as the hull for the jib-boom and the spanker's boom; lengths added, not squared
            Reach = 1.5f * Mathf.Max(Mathf.Abs(Hull.zMin), Mathf.Abs(Hull.zMax)) + Mathf.Max(tall, 0f) + 10f;
            Sync();
        }

        /// <summary>A closed tube through the measured cross-sections: each ring runs up the starboard side and down the port side.</summary>
        Mesh BuildHullMesh()
        {
            int S = hullSlices, L = hullLevels;
            if (S < 2 || L < 2 || hullLevelY.Length != L || hullTopY.Length != S || hullHalfWidths.Length != S * L) return null;
            float cx = Hull.centerX;
            var verts = new List<Vector3>(S * L * 2 + 2);
            for (int s = 0; s < S; s++)
            {
                float z = Mathf.Lerp(hullZMin, hullZMax, s / (float)(S - 1));
                float top = hullTopY[s];
                float lastW = 0f;
                var ring = new Vector3[L * 2];
                for (int l = 0; l < L; l++)
                {
                    float y = Mathf.Min(hullLevelY[l], top);
                    float w = hullHalfWidths[s * L + l];
                    if (hullLevelY[l] > top) w = lastW; // above the rail: the side stops at the rail
                    w = Mathf.Max(w, 0.05f);
                    lastW = w;
                    ring[l] = new Vector3(cx + w, y, z);
                    ring[L * 2 - 1 - l] = new Vector3(cx - w, y, z);
                }
                verts.AddRange(ring);
            }
            int R = L * 2;
            var tris = new List<int>(S * R * 6 + R * 6);
            for (int s = 0; s < S - 1; s++)
            {
                int a = s * R, b = (s + 1) * R;
                for (int k = 0; k < R; k++)
                {
                    int k1 = (k + 1) % R;
                    tris.Add(a + k); tris.Add(a + k1); tris.Add(b + k);
                    tris.Add(b + k); tris.Add(a + k1); tris.Add(b + k1);
                }
            }
            // End caps (fans around the ring centre)
            for (int e = 0; e < 2; e++)
            {
                int start = e == 0 ? 0 : (S - 1) * R;
                Vector3 c = Vector3.zero;
                for (int k = 0; k < R; k++) c += verts[start + k];
                verts.Add(c / R);
                int ci = verts.Count - 1;
                for (int k = 0; k < R; k++)
                {
                    int k1 = (k + 1) % R;
                    if (e == 0) { tris.Add(ci); tris.Add(start + k1); tris.Add(start + k); }
                    else { tris.Add(ci); tris.Add(start + k); tris.Add(start + k1); }
                }
            }
            var mesh = new Mesh { name = $"{name} Hull Hit" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            // Winding: normals must point out of the hull (MeshCollider raycasts only hit front faces)
            if (Vector3.Dot(mesh.normals[0], verts[0] - new Vector3(cx, verts[0].y, verts[0].z)) < 0f)
            {
                for (int i = 0; i < tris.Count; i += 3) (tris[i + 1], tris[i + 2]) = (tris[i + 2], tris[i + 1]);
                mesh.SetTriangles(tris, 0);
                mesh.RecalculateNormals();
            }
            return mesh;
        }

        void OnDrawGizmosSelected()
        {
            if (hullMesh == null || zoneRoot == null) return;
            Gizmos.color = new Color(1f, 0.4f, 0.1f, 0.6f);
            Gizmos.matrix = zoneRoot.localToWorldMatrix;
            Gizmos.DrawWireMesh(hullMesh);
        }
    }
}
