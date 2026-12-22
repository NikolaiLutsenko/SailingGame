using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ocean
{
    /// <summary>
    /// Generates the ocean mesh: a polar grid that is dense near the center and grows
    /// exponentially toward the horizon. In play mode it follows the main camera
    /// (snapped to a grid step to reduce vertex swimming).
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class OceanSurface : MonoBehaviour
    {
        /// <summary>
        /// Vertices per ring. Also defines how fast rings grow (keeps cells roughly square). 768 → 576 (#294, the user's:
        /// looks the same in any wind; at 384 the foam jumps and flickers). Not kept in the scene: the code's value holds.
        /// </summary>
        [System.NonSerialized] public int segments = 576;
        [Tooltip("Radius of the evenly spaced central disc, meters")]
        [Min(1f)] public float innerRadius = 8f;
        [Range(1, 128)] public int innerRings = 32;
        [Tooltip("Ocean extends to this distance, meters")]
        [Min(10f)] public float outerRadius = 6000f;
        [Tooltip("Past the dense mesh a few flat rings carry the sea on to this distance, the horizon, meters")]
        [Min(10f)] public float horizonRadius = 200000f;

        [Header("Follow")]
        [Tooltip("Camera to follow in play mode. Empty = Camera.main")]
        public Camera targetCamera;
        [Min(0.01f)] public float snapStep = 2f;

        Mesh mesh;
        bool dirty = true;

        void OnEnable()
        {
            dirty = true;
            Rebuild();
            var mr = GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
        }

        void OnDisable()
        {
            ClearPieces();
            ClearMirror();
            mirrorStep = 0;
            if (mesh != null) DestroyImmediate(mesh);
            mesh = null;
        }

        void OnValidate() => dirty = true;

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("OceanSurface");
            if (dirty) Rebuild();
        }

        void LateUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("OceanSurface");
            SyncPieces();
            if (!Application.isPlaying) return;
            Camera cam = targetCamera != null ? targetCamera : Camera.main;
            if (cam == null) return;
            Vector3 c = cam.transform.position;
            Vector3 pos = transform.position;
            pos.x = Mathf.Round(c.x / snapStep) * snapStep;
            pos.z = Mathf.Round(c.z / snapStep) * snapStep;
            transform.position = pos;
        }

        // 2026-12-10 (MECHANICS M8.x «Сітка океану»): the same polar grid, cut into pieces — sectors × distance bands —
        // so what lies behind the camera or off the sides is culled (the grid was drawn whole: ≈ 1.3 M triangles, half
        // of them behind). No piece ever changes its detail: nothing pops. Past 400 m the rings also step out faster
        // (up to ×2.5 by 3 km), smoothly with the distance, where the rings were far thinner on screen than wide.
        [Header("Pieces (culling)")]
        [Tooltip("Sectors the grid is cut into around the camera")]
        [Range(1, 64)] public int sectors = 24;
        [Tooltip("Where the distance bands of the pieces begin, meters")]
        public float[] bandStarts = { 24f, 140f, 900f };
        [Tooltip("Margin for the waves' push (sideways and up/down) round every piece's bounds, meters")]
        [Min(0f)] public float boundsMargin = 30f;

        [Header("Rings far away")]
        [Tooltip("The ring step is ×1 up to here, meters")]
        [Min(0f)] public float stretchFrom = 400f;
        [Tooltip("... and × radialStretch from here on, meters (smoothly in between)")]
        [Min(1f)] public float stretchTo = 3000f;
        [Range(1f, 4f)] public float radialStretch = 2.5f;

        // --- #294: a sparser grid of the same sea for the mirror's buffer (SeaMirrorPass): every step-th ring and vertex of
        // the grid above, from the camera out, one mesh. Not in pieces: every draw of the sea's shader costs the render
        // thread (its constants, tens of KB), and the few triangles behind the camera cost the video card nothing
        List<float> mirrorRadii;
        int mirrorStep;
        Mesh mirrorMesh;

        public Mesh MirrorMesh(int step)
        {
            if (mirrorStep == step || mirrorRadii == null) return mirrorMesh;
            mirrorStep = step;
            ClearMirror();
            int round = segments / step, cols = round + 1, rings = 0;
            var verts = new List<Vector3>();
            for (int k = 0; ; k = Mathf.Min(k + step, mirrorRadii.Count - 1))
            {
                for (int j = 0; j <= round; j++)
                {
                    float a = j * 2f * Mathf.PI / round, r = mirrorRadii[k];
                    verts.Add(new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r));
                }
                rings++;
                if (k == mirrorRadii.Count - 1) break;
            }
            var tris = new List<int>((rings - 1) * round * 6);
            for (int k = 0; k < rings - 1; k++)
                for (int j = 0; j < round; j++)
                {
                    int a0 = k * cols + j, b0 = a0 + 1, c0 = a0 + cols, d0 = c0 + 1;
                    if (k == 0) { tris.Add(a0); tris.Add(d0); tris.Add(c0); continue; }   // the centre: a fan
                    tris.Add(a0); tris.Add(b0); tris.Add(c0);
                    tris.Add(b0); tris.Add(d0); tris.Add(c0);
                }
            mirrorMesh = new Mesh { name = "OceanMirrorGrid", hideFlags = HideFlags.DontSave };
            if (verts.Count > 65000) mirrorMesh.indexFormat = IndexFormat.UInt32;
            mirrorMesh.SetVertices(verts);
            mirrorMesh.SetTriangles(tris, 0, true);
            mirrorMesh.UploadMeshData(true);
            return mirrorMesh;
        }

        void ClearMirror()
        {
            if (mirrorMesh != null) { if (Application.isPlaying) Destroy(mirrorMesh); else DestroyImmediate(mirrorMesh); }
            mirrorMesh = null;
        }

        /// <summary>The vertex cells' size over their distance, of the mesh above: the pass's own is × its step.</summary>
        public float CellFactor => 2f * Mathf.PI / segments;

        readonly List<MeshRenderer> pieces = new List<MeshRenderer>();
        readonly List<Mesh> pieceMeshes = new List<Mesh>();
        Material[] piecesMats;

        /// <summary>How much longer than wide a cell is at this distance (the shader's vertex LOD uses it too).</summary>
        public float StretchAt(float r)
        {
            float t = Mathf.Clamp01((r - stretchFrom) / Mathf.Max(1f, stretchTo - stretchFrom));
            return 1f + (radialStretch - 1f) * t * t * (3f - 2f * t);
        }

        void ClearPieces()
        {
            foreach (var r in pieces) if (r != null) DestroyImmediate(r.gameObject);
            foreach (var m in pieceMeshes) if (m != null) DestroyImmediate(m);
            pieces.Clear();
            pieceMeshes.Clear();
        }

        void SyncPieces()
        {
            var own = GetComponent<MeshRenderer>();
            if (own == null) return;
            var mats = own.sharedMaterials;
            bool same = piecesMats != null && piecesMats.Length == mats.Length;
            if (same) for (int i = 0; i < mats.Length; i++) same &= piecesMats[i] == mats[i];
            if (!same)
            {
                piecesMats = mats;
                foreach (var r in pieces) if (r != null) r.sharedMaterials = mats;
            }
            // the own renderer carries no mesh: its on/off switches the pieces (PerfSweep, -captureNoSea)
            bool on = own.enabled;
            foreach (var r in pieces) if (r != null && r.enabled != on) r.enabled = on;
        }

        void Rebuild()
        {
            dirty = false;
            ClearPieces();
            if (mesh == null)
                mesh = new Mesh { name = "OceanSurface (pieces in children)", hideFlags = HideFlags.DontSave };
            mesh.Clear();
            GetComponent<MeshFilter>().sharedMesh = mesh;

            var radii = new List<float> { 0f };
            for (int r = 1; r <= innerRings; r++) radii.Add(innerRadius * r / innerRings);
            float lnGrowth = 2f * Mathf.PI / segments;
            float radius = innerRadius;
            while (radius < outerRadius)
            {
                radius = Mathf.Min(radius * Mathf.Exp(lnGrowth * StretchAt(radius)), outerRadius);
                radii.Add(radius);
            }
            // To the horizon: a handful of rings. Past the far plane the shader pins their depth to it; the rings just
            // past it keep that depth close to the true one, so far islands are not cut at the waterline
            float reach = outerRadius;
            foreach (float scale in new[] { 1.33f, 1.6f, 2f, 2.7f })
                if (outerRadius * scale < horizonRadius) radii.Add(reach = outerRadius * scale);
            if (horizonRadius > reach) radii.Add(reach = horizonRadius);

            // ring index where each band begins (bands share their border ring: no cracks)
            var cuts = new List<int> { 0 };
            foreach (float b in bandStarts)
            {
                int k = radii.FindIndex(x => x >= b);
                if (k > cuts[cuts.Count - 1] && k < radii.Count - 1) cuts.Add(k);
            }
            cuts.Add(radii.Count - 1);

            int nSec = Mathf.Clamp(sectors, 1, segments);
            var own = GetComponent<MeshRenderer>();
            piecesMats = own != null ? own.sharedMaterials : null;
            int triangles = 0;
            var verts = new List<Vector3>();
            var tris = new List<int>();
            for (int b = 0; b + 1 < cuts.Count; b++)
                for (int sct = 0; sct < nSec; sct++)
                {
                    int j0 = sct * segments / nSec, j1 = (sct + 1) * segments / nSec, cols = j1 - j0 + 1;
                    verts.Clear(); tris.Clear();
                    int k0 = cuts[b], k1 = cuts[b + 1];
                    for (int k = k0; k <= k1; k++)
                        for (int j = j0; j <= j1; j++)
                        {
                            float a = j * 2f * Mathf.PI / segments;
                            verts.Add(new Vector3(Mathf.Cos(a) * radii[k], 0f, Mathf.Sin(a) * radii[k]));
                        }
                    for (int k = 0; k < k1 - k0; k++)
                        for (int c = 0; c < cols - 1; c++)
                        {
                            int a0 = k * cols + c, b0 = a0 + 1, c0 = a0 + cols, d0 = c0 + 1;
                            if (k0 + k == 0) { tris.Add(a0); tris.Add(d0); tris.Add(c0); continue; } // the centre: a fan
                            tris.Add(a0); tris.Add(b0); tris.Add(c0);
                            tris.Add(b0); tris.Add(d0); tris.Add(c0);
                        }
                    var m = new Mesh { name = $"OceanPiece b{b} s{sct}", hideFlags = HideFlags.DontSave };
                    if (verts.Count > 65000) m.indexFormat = IndexFormat.UInt32;
                    m.SetVertices(verts);
                    m.SetTriangles(tris, 0, false);
                    var normals = new Vector3[verts.Count];
                    for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
                    m.normals = normals;
                    // waves move the vertices in the shader (sideways too): the bounds carry a margin for that
                    Vector3 lo = verts[0], hi = verts[0];
                    foreach (var v in verts) { lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v); }
                    var bounds = new Bounds((lo + hi) * 0.5f, hi - lo);
                    bounds.Expand(new Vector3(boundsMargin * 2f, 0f, boundsMargin * 2f));
                    bounds.Expand(new Vector3(0f, 80f, 0f));
                    m.bounds = bounds;
                    triangles += tris.Count / 3;

                    var go = new GameObject(m.name) { hideFlags = HideFlags.DontSave | HideFlags.NotEditable };
                    go.layer = gameObject.layer;
                    go.transform.SetParent(transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = m;
                    var mr = go.AddComponent<MeshRenderer>();
                    if (piecesMats != null) mr.sharedMaterials = piecesMats;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    if (own != null)
                    {
                        mr.receiveShadows = own.receiveShadows;
                        mr.lightProbeUsage = own.lightProbeUsage;
                        mr.reflectionProbeUsage = own.reflectionProbeUsage;
                        mr.motionVectorGenerationMode = own.motionVectorGenerationMode;
                        mr.renderingLayerMask = own.renderingLayerMask;
                        mr.sortingOrder = own.sortingOrder;
                        mr.enabled = own.enabled;
                    }
                    pieces.Add(mr);
                    pieceMeshes.Add(m);
                }

            mirrorRadii = radii;
            mirrorStep = 0;

            // Lets the shader pick the displacement mip that the mesh can actually show
            Shader.SetGlobalFloat("_OceanVertexCellFactor", 2f * Mathf.PI / segments);
            Shader.SetGlobalVector("_OceanRadialStretch", new Vector4(stretchFrom, Mathf.Max(stretchFrom + 1f, stretchTo), radialStretch, 0f));
            if (Application.isPlaying)
                Debug.Log($"[Ocean] grid: {radii.Count} rings × {segments}, {triangles / 1000}k triangles in {pieces.Count} pieces ({nSec} sectors × {cuts.Count - 1} bands)");
        }
    }
}
