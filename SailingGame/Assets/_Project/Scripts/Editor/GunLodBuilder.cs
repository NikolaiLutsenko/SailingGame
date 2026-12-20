using System.Collections.Generic;
using System.IO;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// The guns' simple meshes for a distance (#275, MECHANICS.md -> M15.12): for every kind of gun CannonInstancer draws, a
    /// copy of about <see cref="WoodBudget"/> + <see cref="MetalBudget"/> triangles with two materials, wood and metal. The
    /// parts of a group take the material of its largest part; where a part's own picture was another, its UVs go to the one
    /// spot of that material's picture nearest to the part's mean colour, so the gun keeps its colours when the meshes
    /// switch. Called by GraphicsTestSceneBuilder; for the current scene: batch -executeMethod
    /// SailingGame.EditorTools.GunLodBuilder.Batch (also writes Screenshots/auto/gun_lods: full above, simple below).
    /// </summary>
    public static class GunLodBuilder
    {
        const int WoodBudget = 280, MetalBudget = 250;
        // A denser gun (the frigate's, 3000 triangles) keeps at least this share: at 110 of metal its barrel came out crumpled
        const float MinShare = 0.3f;

        public static void Batch()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            foreach (var hull in Object.FindObjectsByType<ShipHull>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
            {
                string folder = FolderOf(hull.gameObject);
                if (folder != null) Apply(hull.gameObject, folder);
            }
            EditorSceneManager.MarkAllScenesDirty();
            EditorSceneManager.SaveOpenScenes();
            AssetDatabase.SaveAssets();
            Sheets();
            EditorApplication.Exit(0);
        }

        static string FolderOf(GameObject ship)
        {
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>(true))
            {
                string p = mf.sharedMesh != null ? AssetDatabase.GetAssetPath(mf.sharedMesh) : "";
                int k = p.IndexOf("/Generated/", System.StringComparison.Ordinal);
                if (k > 0 && p.Contains("/Ships/")) return p.Substring(0, k) + "/Generated";
            }
            return null;
        }

        static List<MeshRenderer> Guns(ShipCannons cannons)
        {
            var list = new List<MeshRenderer>();
            foreach (var c in cannons.cannons)
                if (c.gun != null)
                    foreach (var r in c.gun.GetComponentsInChildren<MeshRenderer>(true))
                        if (!r.name.Contains("_LOD") && r.TryGetComponent<MeshFilter>(out var f) && f.sharedMesh != null) list.Add(r);
            return list;
        }

        public static void Apply(GameObject ship, string generatedFolder)
        {
            var cannons = ship.GetComponentInChildren<ShipCannons>(true);
            if (cannons == null || cannons.cannons == null || !cannons.instancedGuns) return;
            var guns = Guns(cannons);
            var twins = new CannonInstancer.GunTwins();   // the same choice of the drawn mesh as in the game
            foreach (var r in guns) twins.Add(r.GetComponent<MeshFilter>().sharedMesh, r.sharedMaterials);
            twins.Resolve();
            var made = new List<CannonShape>();
            foreach (var r in guns)
            {
                var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                var (drawn, _) = twins.Find(mesh, r.sharedMaterials, Mathf.Min(r.sharedMaterials.Length, mesh.subMeshCount));
                if (drawn != mesh || made.Exists(m => m.full == mesh)) continue;
                var shape = Make(mesh, r.sharedMaterials);
                if (shape != null) made.Add(shape);
            }
            if (made.Count == 0) return;
            var far = made.ConvertAll(m => m.far);
            foreach (var m in made)
                Debug.Log($"[GunLod] {ship.name} {m.full.name}: {ShipLodRemesh.Triangles(m.full)} -> {ShipLodRemesh.Triangles(m.far)} triangles, " +
                          $"{m.full.subMeshCount} -> {m.far.subMeshCount} materials, size {m.full.bounds.size:F2} -> {m.far.bounds.size:F2}");
            GeneratedAssets.SaveMeshes(far, generatedFolder + "/GunLods");
            cannons.farGuns = new ShipCannons.FarGun[made.Count];
            for (int i = 0; i < made.Count; i++)
                cannons.farGuns[i] = new ShipCannons.FarGun { full = made[i].full, far = far[i], slots = made[i].slots };
            EditorUtility.SetDirty(cannons);
        }

        class CannonShape { public Mesh full, far; public int[] slots; }

        static bool IsMetal(Material m) => m.name.Contains("Metal") || m.name.Contains("GunBore");

        static CannonShape Make(Mesh mesh, Material[] mats)
        {
            int subs = Mathf.Min(mats.Length, mesh.subMeshCount);
            var pos = mesh.vertices;
            var uv = mesh.uv;
            if (uv.Length != pos.Length) return null;
            var area = new float[subs];
            for (int s = 0; s < subs; s++)
            {
                if (mats[s] == null) return null;
                area[s] = Area(pos, mesh.GetIndices(s));
            }
            var slots = new List<int>();
            var tris = new List<List<int>>();
            var outPos = new List<Vector3>(); var outN = new List<Vector3>(); var outT = new List<Vector4>(); var outUv = new List<Vector2>();
            var nrm = mesh.normals; var tan = mesh.tangents;
            foreach (bool metal in new[] { false, true })
            {
                int host = -1;
                for (int s = 0; s < subs; s++)
                    if (IsMetal(mats[s]) == metal && (host < 0 || area[s] > area[host])) host = s;
                if (host < 0) continue;
                var list = new List<int>();
                var hostPicture = new Picture(mats[host]);
                for (int s = 0; s < subs; s++)
                {
                    if (IsMetal(mats[s]) != metal) continue;
                    var idx = mesh.GetIndices(s);
                    Vector2? spot = null;
                    if (s != host) spot = hostPicture.Nearest(new Picture(mats[s]).Mean(pos, uv, idx));
                    var map = new Dictionary<int, int>();
                    foreach (int i in idx)
                    {
                        if (!map.TryGetValue(i, out int j))
                        {
                            map[i] = j = outPos.Count;
                            outPos.Add(pos[i]); outUv.Add(spot ?? uv[i]);
                            if (nrm.Length == pos.Length) outN.Add(nrm[i]);
                            if (tan.Length == pos.Length) outT.Add(tan[i]);
                        }
                        list.Add(j);
                    }
                }
                slots.Add(host);
                tris.Add(list);
            }
            var whole = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            whole.SetVertices(outPos); whole.SetUVs(0, outUv);
            if (outN.Count == outPos.Count) whole.SetNormals(outN);
            if (outT.Count == outPos.Count) whole.SetTangents(outT);
            whole.subMeshCount = tris.Count;
            var budget = new int[tris.Count];
            for (int s = 0; s < tris.Count; s++)
            {
                whole.SetIndices(tris[s], MeshTopology.Triangles, s);
                budget[s] = Mathf.Max(IsMetal(mats[slots[s]]) ? MetalBudget : WoodBudget, Mathf.RoundToInt(tris[s].Count / 3 * MinShare));
            }
            var far = ShipLodRemesh.Simplified(whole, 1f, mesh.name + "_Far", budget);
            Object.DestroyImmediate(whole);
            return new CannonShape { full = mesh, far = far, slots = slots.ToArray() };
        }

        static float Area(Vector3[] v, int[] idx)
        {
            double t = 0;
            for (int i = 0; i + 2 < idx.Length; i += 3) t += Vector3.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]).magnitude;
            return (float)t;
        }

        /// <summary>A material's base colour over its picture: single texels, linear.</summary>
        class Picture
        {
            const int N = 512;
            readonly Color[] px;
            readonly Color tint;
            readonly Vector2 scale = Vector2.one, offset;

            public Picture(Material m)
            {
                tint = (m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white).linear;
                var tex = m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : null;
                if (tex == null) return;
                scale = m.GetTextureScale("_BaseMap"); offset = m.GetTextureOffset("_BaseMap");
                var filter = tex.filterMode;
                tex.filterMode = FilterMode.Point;
                var rt = RenderTexture.GetTemporary(N, N, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
                Graphics.Blit(tex, rt);
                tex.filterMode = filter;
                var was = RenderTexture.active;
                RenderTexture.active = rt;
                var t = new Texture2D(N, N, TextureFormat.RGBAFloat, false, true);
                t.ReadPixels(new Rect(0, 0, N, N), 0, 0);
                RenderTexture.active = was;
                RenderTexture.ReleaseTemporary(rt);
                px = t.GetPixels();
                Object.DestroyImmediate(t);
            }

            Color At(Vector2 uv)
            {
                if (px == null) return tint;
                uv = uv * scale + offset;
                int x = Mathf.Min(N - 1, (int)(Mathf.Repeat(uv.x, 1f) * N)), y = Mathf.Min(N - 1, (int)(Mathf.Repeat(uv.y, 1f) * N));
                return px[y * N + x] * tint;
            }

            /// <summary>The mean colour over the triangles, by their area.</summary>
            public Color Mean(Vector3[] v, Vector2[] uv, int[] idx)
            {
                Color sum = Color.clear; float all = 0f;
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    int a = idx[i], b = idx[i + 1], c = idx[i + 2];
                    float w = Vector3.Cross(v[b] - v[a], v[c] - v[a]).magnitude;
                    sum += (At((uv[a] + uv[b] + uv[c]) / 3f) + At(uv[a] * 0.6f + (uv[b] + uv[c]) * 0.2f) + At(uv[b] * 0.6f + (uv[a] + uv[c]) * 0.2f) + At(uv[c] * 0.6f + (uv[a] + uv[b]) * 0.2f)) * (w / 4f);
                    all += w;
                }
                return all > 0f ? sum / all : tint;
            }

            /// <summary>The mesh UV whose colour is nearest to the wanted one.</summary>
            public Vector2 Nearest(Color want)
            {
                if (px == null) return Vector2.zero;
                int best = 0; float d = float.MaxValue;
                for (int i = 0; i < px.Length; i++)
                {
                    var c = px[i] * tint;
                    float e = (c.r - want.r) * (c.r - want.r) + (c.g - want.g) * (c.g - want.g) + (c.b - want.b) * (c.b - want.b);
                    if (e < d) { d = e; best = i; }
                }
                var at = new Vector2((best % N + 0.5f) / N, (best / N + 0.5f) / N) - offset;
                return new Vector2(at.x / scale.x, at.y / scale.y);
            }
        }

        // ------------------------------------------------------------------ the check: the switch, side by side

        const int W = 1600, H = 500;

        /// <summary>
        /// Per player's ship, at the distance of the switch (the closest the simple guns are ever seen) and at 3440x1440's
        /// pixel size: full guns, simple guns; then the same two 3x closer. Screenshots/auto/gun_lods.
        /// </summary>
        static void Sheets()
        {
            var ships = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include).ships;
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "gun_lods"));
            Directory.CreateDirectory(dir);
            foreach (var e in ships) if (e.player != null) e.player.gameObject.SetActive(false);
            foreach (var e in ships)
            {
                if (e.player == null) continue;
                var ship = e.player.gameObject;
                var cannons = ship.GetComponentInChildren<ShipCannons>(true);
                var hull = ship.GetComponent<ShipHull>();
                if (cannons == null || hull == null || cannons.farGuns == null || cannons.farGuns.Length == 0) continue;
                ship.SetActive(true);
                var group = ship.GetComponentInChildren<LODGroup>(true);
                if (group != null) group.ForceLOD(1);
                float size = group != null ? group.size : hull.Length * 1.4f;
                float dist = size * 0.5f / (0.75f * Mathf.Tan(20f * Mathf.Deg2Rad));
                var sheet = new Texture2D(W, H * 4, TextureFormat.RGB24, false);
                void Row(int row, float zoom) => sheet.SetPixels32(0, H * (3 - row), W, H, Shot(hull, dist, zoom));
                Shot(hull, dist, 1f);   // the first frame of a ship may still be compiling her shaders (black guns)
                Row(0, 1f); Row(2, 3f);
                var guns = Guns(cannons);
                var twins = new CannonInstancer.GunTwins();
                foreach (var r in guns) twins.Add(r.GetComponent<MeshFilter>().sharedMesh, r.sharedMaterials);
                twins.Resolve();
                var undo = new List<(MeshRenderer r, Mesh mesh, Material[] mats)>();
                foreach (var r in guns)
                {
                    var f = r.GetComponent<MeshFilter>();
                    var mats = r.sharedMaterials;
                    var (drawn, subOf) = twins.Find(f.sharedMesh, mats, Mathf.Min(mats.Length, f.sharedMesh.subMeshCount));
                    var far = System.Array.Find(cannons.farGuns, g => g.full == drawn);
                    if (far == null) { Debug.LogError($"[GunLod] {ship.name}: no simple mesh for {drawn.name}"); continue; }
                    undo.Add((r, f.sharedMesh, mats));
                    f.sharedMesh = far.far;
                    r.sharedMaterials = System.Array.ConvertAll(far.slots, s => mats[Mathf.Max(0, System.Array.IndexOf(subOf, s))]);
                }
                Row(1, 1f); Row(3, 3f);
                foreach (var (r, mesh, mats) in undo) { r.GetComponent<MeshFilter>().sharedMesh = mesh; r.sharedMaterials = mats; }
                if (group != null) group.ForceLOD(-1);
                ship.SetActive(false);
                File.WriteAllBytes(Path.Combine(dir, ship.name + ".png"), sheet.EncodeToPNG());
                Object.DestroyImmediate(sheet);
            }
            Debug.Log($"[GunLod] sheets written to {dir}");
        }

        static Color32[] Shot(ShipHull hull, float dist, float zoom)
        {
            var go = new GameObject("~CaptureCam") { hideFlags = HideFlags.DontSave };
            var cam = go.AddComponent<Camera>();
            if (Camera.main != null) cam.CopyFrom(Camera.main);
            cam.nearClipPlane = 0.5f;
            // 1440 lines over 40 degrees: H lines of the same pixel size
            cam.fieldOfView = 2f * Mathf.Atan(Mathf.Tan(20f * Mathf.Deg2Rad) * H / 1440f / zoom) * Mathf.Rad2Deg;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32) { antiAliasing = 2 };
            cam.targetTexture = rt;
            Vector3 at = hull.transform.TransformPoint(new Vector3(hull.centerX, hull.deckY, (hull.zMin + hull.zMax) * 0.5f));
            // from above the side: the open decks' carriages and the muzzles in the ports both show
            Vector3 dir = hull.transform.TransformDirection(new Vector3(1f, 0.5f, 0.25f)).normalized;
            go.transform.position = at + dir * dist;
            go.transform.rotation = Quaternion.LookRotation(-dir, Vector3.up);
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            RenderTexture.active = null;
            var px = tex.GetPixels32();
            cam.targetTexture = null;
            Object.DestroyImmediate(tex); Object.DestroyImmediate(go); rt.Release(); Object.DestroyImmediate(rt);
            return px;
        }
    }
}
