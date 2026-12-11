using System.Collections.Generic;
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
        public static int Apply(GameObject ship, string generatedFolder)
        {
            if (ship.GetComponentInChildren<LODGroup>(true) == null) return 0;
            var made = new List<Mesh>();
            var filters = new List<MeshFilter>();
            long before = 0, after = 0;
            var chains = new Dictionary<Mesh, Mesh>();   // LOD0 mesh -> its copy with the generated levels
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>(true))
            {
                string n = mf.name;
                int k = n.LastIndexOf("_LOD", System.StringComparison.Ordinal);
                if (k < 0 || k + 5 != n.Length || mf.transform.parent == null) continue;
                var orig = mf.transform.parent.GetComponent<MeshFilter>();
                var old = mf.sharedMesh;
                if (orig == null || orig.sharedMesh == null || old == null || mf.transform.parent.name != n.Substring(0, k)) continue;
                var src = orig.sharedMesh;
                if (!chains.TryGetValue(src, out var chain))
                {
                    chain = Object.Instantiate(src);
                    MeshLodUtility.GenerateMeshLods(chain, Levels);
                    chains[src] = chain;
                }
                float share = Triangles(old) / (float)Mathf.Max(1, Triangles(src));
                var mesh = Level(chain, share, n);
                if (mesh == null) continue;
                before += Triangles(old);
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
            foreach (var c in chains.Values) Object.DestroyImmediate(c);
            if (made.Count == 0) return 0;
            for (int i = 0; i < made.Count; i++) filters[i].sharedMesh = made[i];
            GeneratedAssets.SaveMeshes(made, generatedFolder + "/Lods");
            for (int i = 0; i < made.Count; i++) filters[i].sharedMesh = made[i];
            foreach (var g in ship.GetComponentsInChildren<LODGroup>(true)) g.RecalculateBounds();
            Debug.Log($"[LodRemesh] {ship.name}: {made.Count} copies, {before / 1000}k -> {after / 1000}k triangles (UV-safe)");
            return made.Count;
        }

        /// <summary>A mesh of the chain's level whose share of triangles is nearest <paramref name="share"/>, unused vertices dropped.</summary>
        static Mesh Level(Mesh chain, float share, string name)
        {
            int lods = chain.lodCount, best = -1;
            float full = Triangles(chain), err = float.MaxValue;
            for (int l = 1; l < lods; l++)
            {
                float t = 0f;
                for (int s = 0; s < chain.subMeshCount; s++) t += chain.GetLod(s, l).indexCount / 3f;
                float e = Mathf.Abs(Mathf.Log(Mathf.Max(t, 1f) / Mathf.Max(full * share, 1f)));
                if (e < err) { err = e; best = l; }
            }
            if (best < 0) return null;

            var pos = chain.vertices; var nrm = chain.normals; var tan = chain.tangents; var col = chain.colors32;
            var uvs = new List<Vector4>[4];
            for (int u = 0; u < 4; u++) { uvs[u] = new List<Vector4>(); chain.GetUVs(u, uvs[u]); }
            var remap = new Dictionary<int, int>();
            var order = new List<int>();
            var subs = new List<int[]>();
            for (int s = 0; s < chain.subMeshCount; s++)
            {
                var idx = chain.GetIndices(s, best, true);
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

        static List<T> Pick<T>(T[] a, List<int> order)
        {
            var r = new List<T>(order.Count);
            foreach (int i in order) r.Add(a[i]);
            return r;
        }

        static int Triangles(Mesh m)
        {
            int t = 0;
            for (int s = 0; s < m.subMeshCount; s++) t += (int)(m.GetIndexCount(s) / 3);
            return t;
        }
    }
}
