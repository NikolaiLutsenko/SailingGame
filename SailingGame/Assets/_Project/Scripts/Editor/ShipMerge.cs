using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// 2026-12-10 (PLAN_Perf; the user: "yes, and describe it in CLAUDE.md for the next ships"; MECHANICS.md -> M15.5):
    /// a ship's parts that never move or hide on their own (the hull, decks, fittings, props) are merged into one mesh
    /// per kind of drawing (shadow on/off, …) with one sub-mesh per material: dozens of renderers become a few, and their
    /// draw calls a handful. The merged mesh gets mesh LODs again (MeshLodUtility), so it still simplifies far away, and
    /// ShipHull.ShadowsFromLod makes its shadow twin at run time as for any part.
    ///
    /// What stays separate is found by itself, so a new ship needs nothing written for it:
    /// - every object any component of the ship refers to (serialized references: guns, the rudder, mast pivots, rigging,
    ///   yards, sails, furled sails, pennants, ropes, …) with everything under it: scripts move, turn, hide or swap them;
    /// - members of a LODGroup (Victory, Trinidad: their own decimated copies), inactive or disabled renderers, sails,
    ///   pennants, yard ropes, wrecks, objects with components of their own, renderers whose material count does not
    ///   match their sub-meshes.
    /// The parts merged lose only their MeshFilter and MeshRenderer; their GameObjects stay.
    /// Called by GraphicsTestSceneBuilder after ShipMeshLods; for the existing scene: menu SailingGame → Merge Ship Parts,
    /// or batch -executeMethod SailingGame.EditorTools.ShipMerge.Batch (ShipMerge.DryRun only logs what it would do).
    /// </summary>
    public static class ShipMerge
    {
        const string Folder = "Assets/_Project/Art/Ships/Merged";
        /// <summary>Components whose references only read where a part is (they do not move or hide it).</summary>
        static readonly HashSet<string> ReadOnlyRefs = new HashSet<string> { "ShipHitZones", "ShipHull", "ShipBuoyancy", "ShipWake", "ShipTrail" };
        static readonly string[] SkipNames = { "Sail", "Pennant", "YardRopes", "Wreck", "ShadowLod", "Merged_" };

        [MenuItem("SailingGame/Merge Ship Parts (static parts → one mesh per material)")]
        public static void Menu() { MergeAll(true); EditorSceneManager.MarkAllScenesDirty(); }

        public static void Batch()
        {
            var scene = EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            MergeAll(true);
            EditorSceneManager.SaveScene(scene);
            EditorApplication.Exit(0);
        }

        public static void DryRun()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            MergeAll(false);
            EditorApplication.Exit(0);
        }

        static void MergeAll(bool apply)
        {
            var cache = new Dictionary<string, Mesh>();
            foreach (var hull in Object.FindObjectsByType<ShipHull>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                Merge(hull.gameObject, apply, cache);
            if (apply) AssetDatabase.SaveAssets();
        }

        /// <summary>Merges the ship's static parts. Returns how many renderers were merged away.</summary>
        public static int Merge(GameObject ship, bool apply, Dictionary<string, Mesh> cache = null)
        {
            cache ??= new Dictionary<string, Mesh>();
            var root = ship.transform;
            if (root.Find("Merged_0") != null) { Debug.Log($"[ShipMerge] {ship.name}: already merged"); return 0; }

            // 1. what scripts refer to: kept apart with all under it
            var kept = new Dictionary<Transform, string>();
            foreach (var c in ship.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c is Transform || c is MeshFilter || c is MeshRenderer || c is LODGroup) continue;
                string type = c.GetType().Name;
                if (ReadOnlyRefs.Contains(type)) continue;
                var so = new SerializedObject(c);
                var p = so.GetIterator();
                while (p.Next(true))
                {
                    if (p.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var o = p.objectReferenceValue;
                    Transform t = o is GameObject g ? g.transform : o is Component cc ? cc.transform : null;
                    if (t == null || t == root || !t.IsChildOf(root)) continue;
                    if (!kept.ContainsKey(t)) kept[t] = type + "." + p.propertyPath;
                }
            }
            var lodMembers = new HashSet<Renderer>();
            foreach (var group in ship.GetComponentsInChildren<LODGroup>(true))
                foreach (var lod in group.GetLODs())
                    foreach (var r in lod.renderers) if (r != null) lodMembers.Add(r);

            bool Kept(Transform t)
            {
                for (var x = t; x != null && x != root; x = x.parent) if (kept.ContainsKey(x)) return true;
                return false;
            }

            // 2. the parts that can be merged, by how they are drawn
            var buckets = new Dictionary<string, List<MeshRenderer>>();
            var why = new Dictionary<string, int>();
            void Skip(string reason) { why.TryGetValue(reason, out int n); why[reason] = n + 1; }
            int all = 0;
            foreach (var r in ship.GetComponentsInChildren<MeshRenderer>(true))
            {
                all++;
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                string n = r.gameObject.name;
                if (mesh == null) { Skip("no mesh"); continue; }
                // hidden inside the ship (the ship itself may be off in the scene until it is chosen)
                bool hidden = !r.enabled;
                for (var x = r.transform; x != null && x != root && !hidden; x = x.parent) hidden = !x.gameObject.activeSelf;
                if (hidden) { Skip("hidden"); continue; }
                if (lodMembers.Contains(r)) { Skip("LODGroup"); continue; }
                if (SkipNames.Any(s => n.StartsWith(s, System.StringComparison.Ordinal))) { Skip("sail/pennant/rope/wreck"); continue; }
                if (Kept(r.transform)) { Skip("moved by a script"); continue; }
                if (r.GetComponents<Component>().Length != 3) { Skip("own components"); continue; }
                var mats = r.sharedMaterials;
                if (mats.Length != mesh.subMeshCount || mats.Any(m => m == null)) { Skip("materials ≠ sub-meshes"); continue; }
                if (mesh.GetTopology(0) != MeshTopology.Triangles) { Skip("not triangles"); continue; }
                var shadow = r.shadowCastingMode;
                if (shadow == ShadowCastingMode.On && ShipHull.NoShadowParts.Any(s => n.StartsWith(s, System.StringComparison.Ordinal)))
                    shadow = ShadowCastingMode.Off;   // ShipHull.Awake would turn it off by its name: merged with those
                string key = $"{shadow}|{r.receiveShadows}|{r.gameObject.layer}|{r.renderingLayerMask}|{r.lightProbeUsage}|{r.reflectionProbeUsage}|{r.motionVectorGenerationMode}";
                if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<MeshRenderer>();
                list.Add(r);
            }

            var log = new StringBuilder($"[ShipMerge] {ship.name}: {all} mesh renderers; ");
            int merged = 0, made = 0, drawsBefore = 0, drawsAfter = 0;
            int bi = 0;
            foreach (var kv in buckets.OrderBy(k => k.Key))
            {
                var parts = kv.Value;
                if (parts.Count < 2) { Skip("alone in its kind"); continue; }
                drawsBefore += parts.Sum(r => r.sharedMaterials.Length);
                var mats = parts.SelectMany(r => r.sharedMaterials).Distinct().ToList();
                drawsAfter += mats.Count;
                merged += parts.Count;
                if (!apply) { bi++; continue; }

                // identical ships (the AI copies of the player's) share the merged mesh
                var sig = new StringBuilder();
                foreach (var r in parts)
                {
                    var m = root.worldToLocalMatrix * r.transform.localToWorldMatrix;
                    sig.Append(r.GetComponent<MeshFilter>().sharedMesh.GetInstanceID()).Append(':');
                    for (int i = 0; i < 16; i++) sig.Append(Mathf.Round(m[i] * 1000f)).Append(',');
                    foreach (var mt in r.sharedMaterials) sig.Append(mt.GetInstanceID()).Append(';');
                }
                string sigKey = sig.ToString();
                if (!cache.TryGetValue(sigKey, out var mergedMesh))
                {
                    mergedMesh = Build(root, parts, mats, $"{ship.name}_Merged_{bi}");
                    if (ship.GetComponentInChildren<LODGroup>(true) == null && Triangles(mergedMesh) >= 600)
                        MeshLodUtility.GenerateMeshLods(mergedMesh, ShipMeshLods.MaxLods);
                    Directory.CreateDirectory(Folder);
                    string path = AssetDatabase.GenerateUniqueAssetPath($"{Folder}/{Safe(ship.name)}_Merged_{bi}.asset");
                    AssetDatabase.CreateAsset(mergedMesh, path);
                    cache[sigKey] = mergedMesh;
                }
                var first = parts[0];
                var go = new GameObject($"Merged_{bi}");
                go.layer = first.gameObject.layer;
                go.transform.SetParent(root, false);
                go.AddComponent<MeshFilter>().sharedMesh = mergedMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = mats.ToArray();
                mr.shadowCastingMode = kv.Key.StartsWith("Off") ? ShadowCastingMode.Off : first.shadowCastingMode;
                mr.receiveShadows = first.receiveShadows;
                mr.renderingLayerMask = first.renderingLayerMask;
                mr.lightProbeUsage = first.lightProbeUsage;
                mr.reflectionProbeUsage = first.reflectionProbeUsage;
                mr.motionVectorGenerationMode = first.motionVectorGenerationMode;
                foreach (var r in parts)
                {
                    var f = r.GetComponent<MeshFilter>();
                    Undo.DestroyObjectImmediate(r);
                    Undo.DestroyObjectImmediate(f);
                }
                made++;
                bi++;
            }
            log.Append($"{merged} merged into {(apply ? made : bi)} ({drawsBefore} → {drawsAfter} draws a view); kept apart: ");
            log.Append(string.Join(", ", why.Select(w => $"{w.Key} {w.Value}")));
            if (kept.Count > 0)
                log.Append(" | moved by scripts: " + string.Join(", ", kept.GroupBy(k => k.Value.Split('.')[0]).Select(g => $"{g.Key} {g.Count()}")));
            Debug.Log(log.ToString());
            return merged;
        }

        static string Safe(string s) { foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s; }

        static int Triangles(Mesh m)
        {
            int t = 0;
            for (int s = 0; s < m.subMeshCount; s++) t += (int)(m.GetIndexCount(s) / 3);
            return t;
        }

        /// <summary>One mesh in the ship's space: the parts' vertices moved there, one sub-mesh per material.</summary>
        static Mesh Build(Transform root, List<MeshRenderer> parts, List<Material> mats, string name)
        {
            bool hasN = false, hasT = false, hasC = false;
            var uvDim = new int[4];
            foreach (var r in parts)
            {
                var m = r.GetComponent<MeshFilter>().sharedMesh;
                hasN |= m.HasVertexAttribute(VertexAttribute.Normal);
                hasT |= m.HasVertexAttribute(VertexAttribute.Tangent);
                hasC |= m.HasVertexAttribute(VertexAttribute.Color);
                for (int u = 0; u < 4; u++)
                    if (m.HasVertexAttribute(VertexAttribute.TexCoord0 + u))
                        uvDim[u] = Mathf.Max(uvDim[u], m.GetVertexAttributeDimension(VertexAttribute.TexCoord0 + u));
            }
            var pos = new List<Vector3>(); var nrm = new List<Vector3>(); var tan = new List<Vector4>(); var col = new List<Color>();
            var uvs = new List<Vector4>[4];
            for (int u = 0; u < 4; u++) if (uvDim[u] > 0) uvs[u] = new List<Vector4>();
            var tris = mats.Select(_ => new List<int>()).ToList();
            var tmp3 = new List<Vector3>(); var tmp4 = new List<Vector4>(); var tmpC = new List<Color>(); var tmpI = new List<int>();
            foreach (var r in parts)
            {
                var m = r.GetComponent<MeshFilter>().sharedMesh;
                var M = root.worldToLocalMatrix * r.transform.localToWorldMatrix;
                var N = M.inverse.transpose;
                bool flip = M.determinant < 0f;
                int baseV = pos.Count, n = m.vertexCount;
                m.GetVertices(tmp3);
                foreach (var v in tmp3) pos.Add(M.MultiplyPoint3x4(v));
                if (hasN)
                {
                    if (m.HasVertexAttribute(VertexAttribute.Normal)) { m.GetNormals(tmp3); foreach (var v in tmp3) nrm.Add(N.MultiplyVector(v).normalized); }
                    else for (int i = 0; i < n; i++) nrm.Add(M.MultiplyVector(Vector3.up).normalized);
                }
                if (hasT)
                {
                    if (m.HasVertexAttribute(VertexAttribute.Tangent))
                    {
                        m.GetTangents(tmp4);
                        foreach (var t in tmp4)
                        {
                            var d = M.MultiplyVector(new Vector3(t.x, t.y, t.z)).normalized;
                            tan.Add(new Vector4(d.x, d.y, d.z, flip ? -t.w : t.w));
                        }
                    }
                    else for (int i = 0; i < n; i++) tan.Add(new Vector4(1, 0, 0, 1));
                }
                if (hasC)
                {
                    if (m.HasVertexAttribute(VertexAttribute.Color)) { m.GetColors(tmpC); col.AddRange(tmpC); }
                    else for (int i = 0; i < n; i++) col.Add(Color.white);
                }
                for (int u = 0; u < 4; u++)
                {
                    if (uvs[u] == null) continue;
                    if (m.HasVertexAttribute(VertexAttribute.TexCoord0 + u)) { m.GetUVs(u, tmp4); uvs[u].AddRange(tmp4); }
                    else for (int i = 0; i < n; i++) uvs[u].Add(Vector4.zero);
                }
                var rm = r.sharedMaterials;
                for (int s = 0; s < m.subMeshCount; s++)
                {
                    var dst = tris[mats.IndexOf(rm[s])];
                    m.GetTriangles(tmpI, s);
                    for (int i = 0; i + 2 < tmpI.Count; i += 3)
                    {
                        int a = tmpI[i] + baseV, b = tmpI[i + 1] + baseV, c = tmpI[i + 2] + baseV;
                        if (flip) { dst.Add(a); dst.Add(c); dst.Add(b); } else { dst.Add(a); dst.Add(b); dst.Add(c); }
                    }
                }
            }
            var mesh = new Mesh { name = name };
            if (pos.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(pos);
            if (hasN) mesh.SetNormals(nrm);
            if (hasT) mesh.SetTangents(tan);
            if (hasC) mesh.SetColors(col);
            for (int u = 0; u < 4; u++)
                if (uvs[u] != null)
                {
                    if (uvDim[u] <= 2) mesh.SetUVs(u, uvs[u].Select(v => new Vector2(v.x, v.y)).ToList());
                    else if (uvDim[u] == 3) mesh.SetUVs(u, uvs[u].Select(v => new Vector3(v.x, v.y, v.z)).ToList());
                    else mesh.SetUVs(u, uvs[u]);
                }
            mesh.subMeshCount = mats.Count;
            for (int s = 0; s < mats.Count; s++) mesh.SetTriangles(tris[s], s, false);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
