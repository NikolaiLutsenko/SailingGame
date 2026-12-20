using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Combat
{
    /// <summary>
    /// Draws a ship's guns with GPU instancing: every gun shares a few meshes and materials, so instead of one draw call per gun
    /// and material (98 guns × 4 materials on a first rate, again for the shadows) there is one per mesh part and material.
    /// The gun renderers stay in place (bounds, hit tests, LOD membership) but are not drawn themselves; their transforms are
    /// read every frame, so recoil, a gun knocked askew and the ship's motion all show. Guns whose meshes or materials are not
    /// shared are simply batched among themselves. Added by <see cref="ShipCannons"/> on any ship (instancedGuns).
    /// </summary>
    [DefaultExecutionOrder(100)]   // after ShipCannons has moved the guns this frame
    public class CannonInstancer : MonoBehaviour
    {
        class Batch
        {
            public Mesh mesh;
            public int subMesh;
            public Material material;
            public ShadowCastingMode shadows;
            public bool receiveShadows;
            public int layer;
            public uint renderingLayers;
            public readonly List<Transform> parts = new List<Transform>();
            public int[] index;                     // parts[i] in the instancer's list of distinct guns
            public Matrix4x4[] matrices;
        }

        // A gun is in 5-7 batches (one per submesh); its matrix is read once a frame here and copied to each
        // (it was read per batch: ~1100 reads a ship a frame instead of ~114; GunDraw ~0.16 ms, perf.log 2026-12-09)
        readonly List<Transform> guns = new List<Transform>();
        Matrix4x4[] gunMatrices;

        readonly List<Batch> batches = new List<Batch>();
        // The same guns with their simple meshes, drawn from where the rest of the ship goes to its LOD1 (M15.12)
        readonly List<Batch> farBatches = new List<Batch>();
        // A ship without a LODGroup (the frigates): the heights of VictoryRigBuilder.LodFull / LodMid, and the size her group
        // would have by her hull's length (the rig reaches past it)
        const float FarBelow = 0.75f, GoneBelow = 0.2f, SizeOfLength = 1.4f;
        float farBelow = FarBelow, ownSize;
        Vector3 ownCentre;
        readonly List<MeshRenderer> hidden = new List<MeshRenderer>();
        static readonly Dictionary<Material, Material> instancedCopies = new Dictionary<Material, Material>();
        MaterialPropertyBlock shipSpace;   // the ship's world-to-local for ShipSurface: the shared gun mesh has no ship space of its own
        static readonly int WorldToShipId = Shader.PropertyToID("_WorldToShip"), FromWorldId = Shader.PropertyToID("_ShipSpaceFromWorld");
        GunThaw thaw;
        LODGroup lodGroup;
        float cullBelow;   // the guns' last LOD ends at this screen height (0 = always drawn)

        void Start()
        {
            var cannons = GetComponent<ShipCannons>();
            if (cannons == null) { enabled = false; return; }
            var renderers = new List<MeshRenderer>();
            foreach (var c in cannons.cannons)
                if (c.gun != null) renderers.AddRange(c.gun.GetComponentsInChildren<MeshRenderer>(true));

            // The guns vanish where their last LOD ends (as their own renderers would)
            lodGroup = GetComponentInChildren<LODGroup>();
            if (lodGroup == null) lodGroup = GetComponentInParent<LODGroup>();
            if (lodGroup != null && renderers.Count > 0)
            {
                var lods = lodGroup.GetLODs();
                int last = -1;
                for (int l = 0; l < lods.Length; l++)
                    foreach (var r in lods[l].renderers)
                        if (r == renderers[0]) { last = l; break; }
                cullBelow = last >= 0 ? lods[last].screenRelativeTransitionHeight : 0f;
                if (last < 0) lodGroup = null;
                else if (last > 0) farBelow = lods[0].screenRelativeTransitionHeight;
            }
            var hull = GetComponentInParent<ShipHull>();
            if (lodGroup == null && hull != null)
            {
                ownSize = hull.Length * SizeOfLength;
                ownCentre = new Vector3(hull.centerX, hull.deckY, (hull.zMin + hull.zMax) * 0.5f);
                cullBelow = GoneBelow;
            }

            var byKey = new Dictionary<(Mesh, int, Material, ShadowCastingMode, int), Batch>();
            var farByKey = new Dictionary<(Mesh, int, Material, ShadowCastingMode, int), Batch>();
            void Put(Dictionary<(Mesh, int, Material, ShadowCastingMode, int), Batch> keys, List<Batch> list, MeshRenderer r,
                     Mesh mesh, int sub, Material mat, ShadowCastingMode shadows)
            {
                var key = (mesh, sub, mat, shadows, r.gameObject.layer);
                if (!keys.TryGetValue(key, out var b))
                {
                    b = new Batch
                    {
                        mesh = mesh, subMesh = sub, material = Instanced(mat), shadows = shadows,
                        receiveShadows = r.receiveShadows, layer = r.gameObject.layer, renderingLayers = r.renderingLayerMask,
                    };
                    keys[key] = b;
                    list.Add(b);
                }
                b.parts.Add(r.transform);
            }
            var twins = new GunTwins();
            foreach (var r in renderers)
            {
                var f = r.GetComponent<MeshFilter>();
                if (!r.name.Contains("_LOD") && f != null && f.sharedMesh != null) twins.Add(f.sharedMesh, r.sharedMaterials);
            }
            twins.Resolve();
            foreach (var r in renderers)
            {
                if (r.name.Contains("_LOD")) continue;   // a lower LOD of its own: left to the LOD group
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var mats = r.sharedMaterials;
                int subs = Mathf.Min(mats.Length, mf.sharedMesh.subMeshCount);
                bool all = true;
                for (int s = 0; s < subs; s++) if (Instanced(mats[s]) == null) all = false;
                if (!all || subs == 0) continue;   // a shader without instancing: draw it the normal way
                // A gun cut out of a one-mesh model (the frigates, SailRigBuilder) has a mesh of its own, though it is the
                // same gun as the rest: drawn with its kind's fullest mesh, 34 guns are 5 batches, not 170 (MECHANICS.md -> M15.3)
                var (drawMesh, subOf) = twins.Find(mf.sharedMesh, mats, subs);
                // The lite gun stands on a closed deck, inside the hull: the sun never reaches it, its shadow is
                // only a draw per cascade (MECHANICS.md -> M15.2)
                var shadows = mf.sharedMesh.name.Contains("Lite") ? ShadowCastingMode.Off : r.shadowCastingMode;
                for (int s = 0; s < subs; s++) Put(byKey, batches, r, drawMesh, subOf[s], mats[s], shadows);
                var simple = FarOf(cannons, drawMesh);
                if (simple != null)
                    for (int s = 0; s < simple.slots.Length; s++)
                    {
                        int own = System.Array.IndexOf(subOf, simple.slots[s]);   // the slot is the drawn mesh's, the material this gun's
                        Put(farByKey, farBatches, r, simple.far, s, mats[Mathf.Max(0, own)], shadows);
                    }
                else   // no simple mesh: the full one at any distance
                    for (int s = 0; s < subs; s++) Put(farByKey, farBatches, r, drawMesh, subOf[s], mats[s], shadows);
                r.forceRenderingOff = true;
                hidden.Add(r);
            }
            var gunIndex = new Dictionary<Transform, int>();
            foreach (var list in new[] { batches, farBatches })
            foreach (var b in list)
            {
                b.matrices = new Matrix4x4[b.parts.Count];
                b.index = new int[b.parts.Count];
                for (int i = 0; i < b.parts.Count; i++)
                {
                    if (!gunIndex.TryGetValue(b.parts[i], out int k)) { gunIndex[b.parts[i]] = k = guns.Count; guns.Add(b.parts[i]); }
                    b.index[i] = k;
                }
            }
            gunMatrices = new Matrix4x4[guns.Count];
            if (batches.Count == 0) enabled = false;
            Debug.Log($"[Guns] {name}: {hidden.Count} gun renderers drawn instanced in {batches.Count} batches" +
                      (twins.merged > 0 ? $" ({twins.merged} guns drawn with the mesh of another of their kind, {twins.Count} kinds)" : "") +
                      $"; far {farBatches.Count} batches, {Triangles(batches) / 1000f:F1}k -> {Triangles(farBatches) / 1000f:F1}k triangles below {farBelow:F2} of the screen" +
                      $", hidden below {cullBelow:F3}");
        }

        static ShipCannons.FarGun FarOf(ShipCannons cannons, Mesh full)
        {
            if (cannons.farGuns != null)
                foreach (var f in cannons.farGuns)
                    if (f != null && f.full == full && f.far != null && f.slots != null && f.slots.Length == f.far.subMeshCount) return f;
            return null;
        }

        static long Triangles(List<Batch> list)
        {
            long t = 0;
            foreach (var b in list) t += b.mesh.GetIndexCount(b.subMesh) / 3 * b.parts.Count;
            return t;
        }

        /// <summary>
        /// Groups guns of one kind. A gun cut out of a one-mesh model (the frigates, SailRigBuilder) has a mesh of its own, and
        /// the cut takes a few more or fewer bolts each time (AleksandrFrigate: 3655-3704 vertices, the same size to 1-2 cm),
        /// so no two are exactly equal and each was a batch of its own. One kind = the same materials, bounds within
        /// <see cref="Tolerance"/> and vertex counts within <see cref="VertexSpread"/>; the whole kind is drawn with its
        /// fullest mesh (most vertices: none of its pieces missing). Each gun keeps its own mesh on its renderer (bounds,
        /// hit tests). The ship-space position ShipSurface needs comes from world space for instanced guns
        /// (_ShipSpaceFromWorld), not from the mesh. MECHANICS.md -> M15.3
        /// </summary>
        public class GunTwins
        {
            const float Tolerance = 0.05f;      // m, bounds centre and size
            const float VertexSpread = 0.03f;   // of the vertex count
            class Kind { public Mesh best; public Material[] bestMats; public readonly List<Mesh> members = new List<Mesh>(); }
            readonly List<Kind> kinds = new List<Kind>();
            readonly Dictionary<Mesh, (Mesh mesh, Material[] mats)> seen = new Dictionary<Mesh, (Mesh, Material[])>();
            readonly Dictionary<Mesh, Kind> kindOf = new Dictionary<Mesh, Kind>();
            public int merged;
            public int Count => kinds.Count;

            public void Add(Mesh mesh, Material[] mats)
            {
                if (seen.ContainsKey(mesh)) return;
                int subs = Mathf.Min(mats.Length, mesh.subMeshCount);
                var own = new Material[subs];
                System.Array.Copy(mats, own, subs);
                seen[mesh] = (mesh, own);
                foreach (var k in kinds)
                {
                    if (!Alike(k.members[0], seen[k.members[0]].mats, mesh, own)) continue;
                    k.members.Add(mesh);
                    kindOf[mesh] = k;
                    return;
                }
                var nk = new Kind();
                nk.members.Add(mesh);
                kinds.Add(nk);
                kindOf[mesh] = nk;
            }

            public void Resolve()
            {
                foreach (var k in kinds)
                {
                    foreach (var m in k.members) if (k.best == null || m.vertexCount > k.best.vertexCount) k.best = m;
                    k.bestMats = seen[k.best].mats;
                    merged += k.members.Count - 1;
                }
            }

            /// <summary>The mesh to draw for this gun and, per submesh of its own, the drawn mesh's submesh with that material.</summary>
            public (Mesh, int[]) Find(Mesh mesh, Material[] mats, int subs)
            {
                var map = new int[subs];
                for (int s = 0; s < subs; s++) map[s] = s;
                if (!kindOf.TryGetValue(mesh, out var k) || k.best == mesh) return (mesh, map);
                for (int s = 0; s < subs; s++) map[s] = System.Array.IndexOf(k.bestMats, mats[s]);
                return (k.best, map);
            }

            static bool Alike(Mesh a, Material[] am, Mesh b, Material[] bm)
            {
                if (am.Length != bm.Length) return false;
                foreach (var m in bm) if (m == null || System.Array.IndexOf(am, m) < 0) return false;
                foreach (var m in am) if (System.Array.IndexOf(bm, m) < 0) return false;
                // a material twice in one mesh: which submesh is which cannot be told
                for (int i = 0; i < am.Length; i++) for (int j = i + 1; j < am.Length; j++) if (am[i] == am[j]) return false;
                if (Mathf.Abs(a.vertexCount - b.vertexCount) > VertexSpread * Mathf.Max(a.vertexCount, b.vertexCount)) return false;
                Bounds x = a.bounds, y = b.bounds;
                return (x.center - y.center).sqrMagnitude <= Tolerance * Tolerance && (x.size - y.size).sqrMagnitude <= Tolerance * Tolerance;
            }
        }

        /// <summary>The material itself if it already instances, else a shared copy that does (null = its shader cannot).</summary>
        static Material Instanced(Material m)
        {
            if (m == null || m.shader == null || !m.shader.isSupported) return null;
            if (m.enableInstancing) return m;
            if (!instancedCopies.TryGetValue(m, out var copy))
            {
                copy = new Material(m) { name = m.name + " (instanced)", enableInstancing = true };
                if (!copy.enableInstancing) copy = null;   // the shader has no instancing variant
                instancedCopies[m] = copy;
            }
            return copy;
        }

        void OnDisable()
        {
            foreach (var r in hidden) if (r != null) r.forceRenderingOff = false;
        }

        void OnEnable()
        {
            foreach (var r in hidden) if (r != null) r.forceRenderingOff = true;
        }

        /// <summary>The performance sweep (Core/PerfSweep) turns the guns' drawing off for a few seconds.</summary>
        public static bool SweepHidden;

        void LateUpdate()
        {
            if (Looks.Off) return;   // the arena draws nothing (M20.2); a ship woken after the arena's switch-off still got here: 0.05 ms a frame
            using var _ = PerfTimer.Measure("GunDraw");
            if (SweepHidden) return;
            float h = ScreenHeight();
            if (cullBelow > 0f && h < cullBelow) return;
            var drawn = h < farBelow ? farBatches : batches;
            Bounds bounds = default;
            bool any = false;
            for (int k = 0; k < guns.Count; k++)
            {
                var t = guns[k];
                if (t == null) continue;
                var m = gunMatrices[k] = t.localToWorldMatrix;
                var p = new Vector3(m.m03, m.m13, m.m23);
                if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                else bounds.Encapsulate(p);
            }
            if (!any) return;
            foreach (var b in drawn)
            {
                for (int i = 0; i < b.index.Length; i++) b.matrices[i] = gunMatrices[b.index[i]];
            }
            bounds.Expand(6f);   // the guns' own size, askew ones too
            if (shipSpace == null) { shipSpace = new MaterialPropertyBlock(); shipSpace.SetFloat(FromWorldId, 1f); }
            shipSpace.SetMatrix(WorldToShipId, transform.worldToLocalMatrix);
            if (thaw != null || TryGetComponent(out thaw)) thaw.Apply(shipSpace);   // M14.8
            foreach (var b in drawn)
            {
                var rp = new RenderParams(b.material)
                {
                    worldBounds = bounds,
                    shadowCastingMode = b.shadows,
                    receiveShadows = b.receiveShadows,
                    layer = b.layer,
                    renderingLayerMask = b.renderingLayers,
                    // Off = the scene's ambient probe, as the guns' own renderers get it with no baked probes. BlendProbes
                    // would interpolate a probe per gun per draw on the CPU
                    lightProbeUsage = LightProbeUsage.Off,
                    matProps = shipSpace,
                };
                Graphics.RenderMeshInstanced(rp, b.mesh, b.subMesh, b.matrices, b.matrices.Length);
            }
        }

        /// <summary>The ship's height on the main camera's screen, as its LOD group measures it (or would, without one).</summary>
        float ScreenHeight()
        {
            var cam = Camera.main;
            if (cam == null || cam.orthographic) return 1f;
            if (lodGroup == null && ownSize <= 0f) return 1f;
            var t = lodGroup != null ? lodGroup.transform : transform;
            Vector3 s = t.lossyScale;
            float size = (lodGroup != null ? lodGroup.size : ownSize) * Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
            float dist = Vector3.Distance(cam.transform.position, t.TransformPoint(lodGroup != null ? lodGroup.localReferencePoint : ownCentre));
            float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            return size * 0.5f / Mathf.Max(dist * tanHalf, 1e-4f) * QualitySettings.lodBias;
        }
    }
}
