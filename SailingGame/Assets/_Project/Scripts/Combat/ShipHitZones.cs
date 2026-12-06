using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.Combat
{
    public enum HitPart { Hull, Mast, Yard, Sail }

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

        public static readonly List<ShipHitZones> All = new List<ShipHitZones>();
        static readonly Dictionary<Collider, (ShipHitZones ship, HitPart part, int index)> zoneOf =
            new Dictionary<Collider, (ShipHitZones, HitPart, int)>();

        public ShipHull Hull { get; private set; }
        public ShipSails Sails { get; private set; }
        public Rigidbody Body { get; private set; }
        public Collider HullCollider { get; private set; }
        /// <summary>The object the colliders are on (it follows the ship).</summary>
        public Transform ZoneRoot => zoneRoot;

        Transform zoneRoot;
        readonly List<(Transform zone, Transform source)> yardZones = new List<(Transform, Transform)>();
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

        /// <summary>Moves every ship's zones to where the ship is now (call before testing balls against them).</summary>
        public static void SyncAll()
        {
            foreach (var z in All) z.Sync();
            Physics.SyncTransforms();
        }

        public static bool Lookup(Collider c, out ShipHitZones ship, out HitPart part, out int index)
        {
            if (c != null && zoneOf.TryGetValue(c, out var z)) { ship = z.ship; part = z.part; index = z.index; return true; }
            ship = null; part = HitPart.Hull; index = -1;
            return false;
        }

        void Sync()
        {
            if (zoneRoot == null) return;
            var t = transform;
            zoneRoot.SetPositionAndRotation(t.position, t.rotation);
            Quaternion inv = Quaternion.Inverse(t.rotation);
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
                        yardZones.Add((yg.transform, y));
                    }
                }
            }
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
