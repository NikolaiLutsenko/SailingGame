using System.Collections.Generic;
using System.IO;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// UV-safe decimated copies for the ships with a LODGroup of their own (Victory, Trinidad; GitHub #73, 2026-12-11).
    /// Their "_LOD1" / "_LOD2" copies came from Blender's Decimate (Collapse), which knows nothing of the UVs: from 130 m
    /// the painted bands along Victory's gun decks went wavy and torn. Each copy is made again here from its LOD0 part with
    /// Unity's mesh simplifier (MeshLodUtility, which keeps the UV seams and attributes): the level nearest the old copy's
    /// share of triangles (about 30% and 8%), in the part's own space. The copy's GameObject, its name, materials, shadow
    /// mode and its place in the LODGroup stay, so the LOD switch, shadows from LOD1 (M15.4) and falling masts are as
    /// before. Called by GraphicsTestSceneBuilder after the surface pass; for the current scene: menu SailingGame →
    /// Ship LODs: UV-safe copies, or batch -executeMethod SailingGame.EditorTools.ShipLodRemesh.Batch. MECHANICS.md -> M15
    /// </summary>
    public static class ShipLodRemesh
    {
        const int Levels = 8;

        [MenuItem("SailingGame/Ship LODs: UV-safe copies (Victory, Trinidad)")]
        public static void Menu()
        {
            int n = 0;
            foreach (var hull in Object.FindObjectsByType<ShipHull>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                string folder = FolderOf(hull.gameObject);
                if (folder != null) n += Apply(hull.gameObject, folder);
            }
            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();
            AssetDatabase.SaveAssets();
            Debug.Log($"[LodRemesh] {n} copies made again");
        }

        public static void Batch()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            Menu();
            EditorApplication.Exit(0);
        }

        /// <summary>
        /// Batch check of the copies (2026-12-12): per submesh, triangles and surface area against the LOD0 part. A copy
        /// that lost whole panels (bulwarks, the upper hull) keeps its triangles elsewhere but loses area: "[LodCheck]" lines.
        /// </summary>
        public static void Report()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            foreach (var hull in Object.FindObjectsByType<ShipHull>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                foreach (var g in hull.GetComponentsInChildren<LODGroup>(true))
                {
                    var lods = g.GetLODs();
                    var sb = new System.Text.StringBuilder($"[LodCheck] {hull.name} / {g.name}: heights");
                    foreach (var l in lods) sb.Append($" {l.screenRelativeTransitionHeight:F3}");
                    Debug.Log(sb.ToString());
                }
                foreach (var mf in hull.GetComponentsInChildren<MeshFilter>(true))
                {
                    string n = mf.name;
                    int k = n.LastIndexOf("_LOD", System.StringComparison.Ordinal);
                    if (k < 0 || k + 5 != n.Length || mf.transform.parent == null) continue;
                    var orig = mf.transform.parent.GetComponent<MeshFilter>();
                    if (orig == null || orig.sharedMesh == null || mf.sharedMesh == null) continue;
                    var a = Areas(orig.sharedMesh); var b = Areas(mf.sharedMesh);
                    var sb = new System.Text.StringBuilder($"[LodCheck] {hull.name} {n}: tris {Triangles(mf.sharedMesh)}/{Triangles(orig.sharedMesh)}; area by submesh");
                    for (int s = 0; s < Mathf.Max(a.Length, b.Length); s++)
                    {
                        float ra = s < a.Length ? a[s] : 0f, rb = s < b.Length ? b[s] : 0f;
                        sb.Append($" {s}:{(ra > 0f ? rb / ra : 0f):F2}({ra:F0}m2)");
                    }
                    Debug.Log(sb.ToString());
                }
            }
            EditorApplication.Exit(0);
        }

        static float[] Areas(Mesh m)
        {
            var v = m.vertices;
            var r = new float[m.subMeshCount];
            for (int s = 0; s < m.subMeshCount; s++)
            {
                var idx = m.GetIndices(s);
                double t = 0;
                for (int i = 0; i + 2 < idx.Length; i += 3) t += Vector3.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]).magnitude * 0.5;
                r[s] = (float)t;
            }
            return r;
        }

        /// <summary>The ship's generated folder: next to her model's meshes ("…/Generated").</summary>
        static string FolderOf(GameObject ship)
        {
            if (ship.GetComponentInChildren<LODGroup>(true) == null) return null;
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>(true))
            {
                string p = mf.sharedMesh != null ? AssetDatabase.GetAssetPath(mf.sharedMesh) : null;
                int k = p != null ? p.IndexOf("/Generated/", System.StringComparison.Ordinal) : -1;
                if (k > 0) return p.Substring(0, k) + "/Generated";
            }
            return null;
        }

        /// <summary>Remakes every "_LOD1" / "_LOD2" copy under the ship from its LOD0 part. Returns how many.</summary>
        public static int Apply(GameObject ship, string generatedFolder, bool reuse = false)
        {
            if (ship.GetComponentInChildren<LODGroup>(true) == null) return 0;
            string indexPath = "Library/ShipLods-" + GeneratedAssets.GuidFor(generatedFolder) + ".json";
            var previous = reuse ? ReadCache(indexPath) : new Dictionary<string, string>();
            File.Delete(indexPath);
            var made = new List<Mesh>();
            var filters = new List<MeshFilter>();
            var keys = new Dictionary<Mesh, string>();
            var sources = new Dictionary<Mesh, string>();
            long before = 0, after = 0;
            int reused = 0;
            var cache = new Dictionary<(Mesh, bool), Mesh>();   // (LOD0 mesh, is LOD1) -> the copy; a file for each level, also when both are whole (one file shared by both lost Hull_LOD2)
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>(true))
            {
                string n = mf.name;
                int k = n.LastIndexOf("_LOD", System.StringComparison.Ordinal);
                if (k < 0 || k + 5 != n.Length || mf.transform.parent == null) continue;
                var orig = mf.transform.parent.GetComponent<MeshFilter>();
                var old = mf.sharedMesh;
                if (orig == null || orig.sharedMesh == null || mf.transform.parent.name != n.Substring(0, k)) continue;
                var src = orig.sharedMesh;
                // the copy's share of triangles: from its level (LOD1 ~30%, LOD2 ~8%), not from the mesh it has now
                // (a second run would read its own copies)
                bool first = n.EndsWith("_LOD1");
                float share = ShareOf(n.Substring(0, k), first, Triangles(src));
                var identity = (src, first);
                if (!cache.TryGetValue(identity, out var mesh))
                {
                    if (!sources.TryGetValue(src, out string fingerprint))
                        sources[src] = fingerprint = MeshInput(src);
                    string key = n + ":" + System.BitConverter.SingleToInt32Bits(share) + ":" + fingerprint;
                    if (previous.TryGetValue(key, out string path) &&
                        Path.GetFileNameWithoutExtension(path) == n &&
                        path.StartsWith(generatedFolder + "/Lods/", System.StringComparison.Ordinal))
                        mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    if (mesh != null) reused++;
                    else mesh = Simplified(src, share, n);
                    cache[identity] = mesh;
                    if (mesh != null) keys[mesh] = key;
                }
                if (mesh == null) continue;
                if (old != null) before += Triangles(old);   // (a copy whose file is gone is made again too)
                after += Triangles(mesh);
                // the copy's materials are its part's (the same submeshes now)
                var cr = mf.GetComponent<MeshRenderer>();
                var or = orig.GetComponent<MeshRenderer>();
                if (cr != null && or != null) cr.sharedMaterials = or.sharedMaterials;
                // the copy now sits in its part's own space
                mf.transform.localPosition = Vector3.zero;
                mf.transform.localRotation = Quaternion.identity;
                mf.transform.localScale = Vector3.one;
                made.Add(mesh);
                filters.Add(mf);
            }
            if (made.Count == 0) return 0;
            // one mesh may serve several copies (two ships of a kind): saved once each
            var unique = new List<Mesh>();
            foreach (var m in made) if (!unique.Contains(m)) unique.Add(m);
            var savedList = new List<Mesh>(unique);
            GeneratedAssets.SaveMeshes(savedList, generatedFolder + "/Lods");
            var index = new LodIndex();
            for (int i = 0; i < unique.Count; i++)
                index.entries.Add(new LodEntry { key = keys[unique[i]], path = AssetDatabase.GetAssetPath(savedList[i]) });
            File.WriteAllText(indexPath, JsonUtility.ToJson(index));
            for (int i = 0; i < made.Count; i++) filters[i].sharedMesh = savedList[unique.IndexOf(made[i])];
            foreach (var g in ship.GetComponentsInChildren<LODGroup>(true)) g.RecalculateBounds();
            Debug.Log($"[LodRemesh] {ship.name}: {made.Count} copies, {reused} cached meshes, {before / 1000}k -> {after / 1000}k triangles (UV-safe)");
            return made.Count;
        }

        [System.Serializable] sealed class LodIndex { public List<LodEntry> entries = new List<LodEntry>(); }
        [System.Serializable] sealed class LodEntry { public string key, path; }

        static Dictionary<string, string> ReadCache(string path)
        {
            var result = new Dictionary<string, string>();
            if (!File.Exists(path)) return result;
            try
            {
                var index = JsonUtility.FromJson<LodIndex>(File.ReadAllText(path));
                if (index?.entries != null)
                    foreach (var entry in index.entries)
                        if (!string.IsNullOrEmpty(entry.key) && !string.IsNullOrEmpty(entry.path))
                            result[entry.key] = entry.path;
            }
            catch (System.ArgumentException) { result.Clear(); }
            return result;
        }

        static string MeshInput(Mesh mesh)
        {
            var hash = new Hash128();
            hash.Append(mesh.vertices);
            hash.Append(mesh.normals);
            hash.Append(mesh.tangents);
            hash.Append(mesh.colors32);
            var uvs = new List<Vector4>();
            for (int channel = 0; channel < 4; channel++)
            {
                mesh.GetUVs(channel, uvs);
                hash.Append(uvs.Count);
                if (uvs.Count > 0) hash.Append(uvs);
            }
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                var indices = mesh.GetIndices(i);
                hash.Append(indices.Length);
                if (indices.Length > 0) hash.Append(indices);
            }
            return hash.ToString();
        }

        const float Lod1Share = 0.3f, Lod2Share = 0.08f;
        // No copy of a painted part is coarser than the first Victory's (#273, 2026-12-20). The finished models have hulls of
        // 13-14k triangles against her 80k, their bands are in the pictures: at 30% the bands bent and tore along the side.
        // Part, triangles at LOD1, at LOD2; a lighter part is kept whole.
        static readonly (string part, int lod1, int lod2)[] Floors =
        {
            ("Hull", 24000, 6400), ("HullDetails", 26000, 7000), ("DeckFittings", 14800, 3900), ("Figurehead", 4400, 1100),
        };

        const int LightHull = 15000;   // a hull this light is whole at LOD2 too: at 6k it lost the bulwarks and the port lids

        static float ShareOf(string part, bool first, int triangles)
        {
            float share = first ? Lod1Share : Lod2Share;
            if (part == "Hull" && triangles <= LightHull) return 1f;
            foreach (var f in Floors)
                if (f.part == part) return Mathf.Clamp((first ? f.lod1 : f.lod2) / (float)Mathf.Max(1, triangles), share, 1f);
            return share;
        }

        const int MinTriangles = 12;   // a submesh this small is kept whole

        /// <summary>
        /// The part simplified submesh by submesh (2026-12-12): each submesh on its own (its own vertices, base vertex 0)
        /// through Unity's simplifier, to about <paramref name="share"/> of its triangles. Taking all submeshes' indices
        /// from one simplified chain (2026-12-11) went wrong: whole submeshes came out empty and others as triangles
        /// stretched across the ship (a grey sheet over the deck, the upper hull gone, from 130 m). Each submesh must keep
        /// its surface: if the chosen level's area is off by more than ×0.6…1.5, a finer level is taken, at worst the whole
        /// submesh. <paramref name="budget"/>: triangles wanted per submesh instead of the share (GunLodBuilder).
        /// </summary>
        internal static Mesh Simplified(Mesh src, float share, string name, int[] budget = null)
        {
            var pos = src.vertices; var nrm = src.normals; var tan = src.tangents; var col = src.colors32;
            var uvs = new List<Vector4>[4];
            for (int u = 0; u < 4; u++) { uvs[u] = new List<Vector4>(); src.GetUVs(u, uvs[u]); }
            var remap = new Dictionary<int, int>();
            var order = new List<int>();
            var subs = new List<int[]>();
            for (int s = 0; s < src.subMeshCount; s++)
            {
                int[] full = src.GetIndices(s);   // absolute vertex indices
                int[] idx = SimplifySubmesh(src, full, budget != null ? budget[s] * 3f / full.Length : share, $"{name} #{s}");
                // back to the part's vertices, then into the copy's own (only those used)
                for (int i = 0; i < idx.Length; i++)
                {
                    if (!remap.TryGetValue(idx[i], out int j)) { j = order.Count; remap[idx[i]] = j; order.Add(idx[i]); }
                    idx[i] = j;
                }
                subs.Add(idx);
            }
            var m = new Mesh { name = name, indexFormat = order.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            m.SetVertices(Pick(pos, order));
            if (nrm.Length == pos.Length) m.SetNormals(Pick(nrm, order));
            if (tan.Length == pos.Length) m.SetTangents(Pick(tan, order));
            if (col.Length == pos.Length) m.SetColors(Pick(col, order));
            for (int u = 0; u < 4; u++) if (uvs[u].Count == pos.Length) m.SetUVs(u, Pick(uvs[u].ToArray(), order));
            m.subMeshCount = subs.Count;
            for (int s = 0; s < subs.Count; s++) m.SetIndices(subs[s], MeshTopology.Triangles, s);
            m.RecalculateBounds();
            return m;
        }

        /// <summary>One submesh's triangles simplified (indices into the part's vertices); the submesh whole if that fails.</summary>
        static int[] SimplifySubmesh(Mesh src, int[] full, float share, string label)
        {
            if (full.Length / 3 <= MinTriangles || share > 0.7f) return full;   // (the levels halve: the nearest to 0.98 may be a half)
            var pos = src.vertices; var nrm = src.normals; var tan = src.tangents; var col = src.colors32;
            var uvs = new List<Vector4>[4];
            for (int u = 0; u < 4; u++) { uvs[u] = new List<Vector4>(); src.GetUVs(u, uvs[u]); }
            // the submesh as a mesh of its own: only its vertices, one submesh, base vertex 0
            var local = new Dictionary<int, int>();
            var back = new List<int>();
            var tri = new int[full.Length];
            for (int i = 0; i < full.Length; i++)
            {
                if (!local.TryGetValue(full[i], out int j)) { j = back.Count; local[full[i]] = j; back.Add(full[i]); }
                tri[i] = j;
            }
            var one = new Mesh { indexFormat = back.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            one.SetVertices(Pick(pos, back));
            if (nrm.Length == pos.Length) one.SetNormals(Pick(nrm, back));
            if (tan.Length == pos.Length) one.SetTangents(Pick(tan, back));
            if (col.Length == pos.Length) one.SetColors(Pick(col, back));
            for (int u = 0; u < 4; u++) if (uvs[u].Count == pos.Length) one.SetUVs(u, Pick(uvs[u].ToArray(), back));
            one.SetIndices(tri, MeshTopology.Triangles, 0);
            float area = Area(one.vertices, tri);
            int[] result = full;
            var surface = new Surface(one.vertices, tri);
            try
            {
                MeshLodUtility.GenerateMeshLods(one, Levels);
                var v = one.vertices;
                int target = Mathf.Max(MinTriangles, Mathf.RoundToInt(full.Length / 3 * share));
                // the level nearest the target; finer ones while its surface doesn't hold. Stretched (area × > 1.5: a
                // triangle across the ship) never; lost surface (small things gone from afar: rope coils, barrels) — a
                // level that keeps ≥ 0.6 of it, else the coarsest that keeps ≥ 0.3, else the submesh whole
                int start = 0; float best = float.MaxValue;
                for (int l = 1; l < one.lodCount; l++)
                {
                    float e = Mathf.Abs(Mathf.Log(Mathf.Max(1f, one.GetLod(0, l).indexCount / 3f) / target));
                    if (e < best) { best = e; start = l; }
                }
                int[] fallback = null;
                for (int l = start; l >= 1; l--)
                {
                    var idx = one.GetIndices(0, l, false);
                    if (idx.Length == 0) continue;
                    float ratio = area > 1e-6f ? Area(v, idx) / area : 1f;
                    if (ratio > 1.5f) continue;
                    float stray = surface.WorstStray(v, idx);
                    if (stray > StrayArea)
                    {
                        Debug.Log($"[LodRemesh] {label}: level {l} ({idx.Length / 3} triangles) refused, {stray:F1} m2 of one triangle off the surface");
                        continue;
                    }
                    if (ratio < 0.6f) { if (ratio >= 0.3f && fallback == null) fallback = idx; continue; }
                    fallback = idx;
                    break;
                }
                if (fallback != null)
                {
                    result = new int[fallback.Length];
                    for (int i = 0; i < fallback.Length; i++) result[i] = back[fallback[i]];
                }
                else if (start > 0) Debug.Log($"[LodRemesh] {label}: no level keeps its surface, kept whole ({full.Length / 3} triangles)");
            }
            finally { Object.DestroyImmediate(one); }
            return result;
        }

        // A level may keep its area and still lay one triangle across the waist: a dark wedge from afar (#281, 2026-12-20).
        // Off the surface by more than this (under a pixel at LOD2's 500 m), over more of one triangle than StrayArea
        const float StrayFrom = 0.3f, StrayArea = 1f;

        /// <summary>The real surface in a grid: is there any of it within StrayFrom of a point?</summary>
        sealed class Surface
        {
            const float Cell = 0.6f;
            const int Steps = 8;   // samples along a triangle's side
            readonly Vector3[] v;
            readonly int[] idx;
            readonly Dictionary<Vector3Int, List<int>> cells = new Dictionary<Vector3Int, List<int>>();

            public Surface(Vector3[] v, int[] idx)
            {
                this.v = v; this.idx = idx;
                var pad = Vector3.one * StrayFrom;
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    Vector3 a = v[idx[i]], b = v[idx[i + 1]], c = v[idx[i + 2]];
                    var lo = CellOf(Vector3.Min(a, Vector3.Min(b, c)) - pad);
                    var hi = CellOf(Vector3.Max(a, Vector3.Max(b, c)) + pad);
                    for (int x = lo.x; x <= hi.x; x++)
                        for (int y = lo.y; y <= hi.y; y++)
                            for (int z = lo.z; z <= hi.z; z++)
                            {
                                var k = new Vector3Int(x, y, z);
                                if (!cells.TryGetValue(k, out var list)) cells[k] = list = new List<int>();
                                list.Add(i);
                            }
                }
            }

            static Vector3Int CellOf(Vector3 p) => Vector3Int.FloorToInt(p / Cell);

            /// <summary>The largest area (m2) of one triangle that lies off the surface.</summary>
            public float WorstStray(Vector3[] w, int[] tris)
            {
                float worst = 0f;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    Vector3 a = w[tris[i]], ab = w[tris[i + 1]] - a, ac = w[tris[i + 2]] - a;
                    float area = Vector3.Cross(ab, ac).magnitude * 0.5f;
                    if (area <= StrayArea || area <= worst) continue;
                    int off = 0, all = 0;
                    for (int p = 0; p < Steps; p++)
                        for (int q = 0; p + q < Steps; q++, all++)
                            if (!Near(a + ab * ((p + 1f / 3f) / Steps) + ac * ((q + 1f / 3f) / Steps))) off++;
                    worst = Mathf.Max(worst, area * off / all);
                }
                return worst;
            }

            bool Near(Vector3 p)
            {
                if (!cells.TryGetValue(CellOf(p), out var list)) return false;
                foreach (int i in list)
                    if ((Closest(p, v[idx[i]], v[idx[i + 1]], v[idx[i + 2]]) - p).sqrMagnitude <= StrayFrom * StrayFrom) return true;
                return false;
            }

            // the nearest point of a triangle (Ericson, Real-Time Collision Detection, 5.1.5)
            static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 ab = b - a, ac = c - a, ap = p - a;
                float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
                if (d1 <= 0f && d2 <= 0f) return a;
                Vector3 bp = p - b;
                float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
                if (d3 >= 0f && d4 <= d3) return b;
                float vc = d1 * d4 - d3 * d2;
                if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / Mathf.Max(d1 - d3, 1e-12f));
                Vector3 cp = p - c;
                float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
                if (d6 >= 0f && d5 <= d6) return c;
                float vb = d5 * d2 - d1 * d6;
                if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / Mathf.Max(d2 - d6, 1e-12f));
                float va = d3 * d6 - d5 * d4;
                if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / Mathf.Max(d4 - d3 + (d5 - d6), 1e-12f));
                float sum = va + vb + vc;
                return sum > 1e-12f ? a + ab * (vb / sum) + ac * (vc / sum) : a;
            }
        }

        static float Area(Vector3[] v, int[] idx)
        {
            double t = 0;
            for (int i = 0; i + 2 < idx.Length; i += 3) t += Vector3.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]).magnitude * 0.5;
            return (float)t;
        }

        static List<T> Pick<T>(T[] a, List<int> order)
        {
            var r = new List<T>(order.Count);
            foreach (int i in order) r.Add(a[i]);
            return r;
        }

        internal static int Triangles(Mesh m)
        {
            int t = 0;
            for (int s = 0; s < m.subMeshCount; s++) t += (int)(m.GetIndexCount(s) / 3);
            return t;
        }
    }
}
