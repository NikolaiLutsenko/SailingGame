using System.IO;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Import settings of the crew figures (Art/Crew/Resources/Crew, MECHANICS.md -> M3.15): the rigged FBX from
    /// Tools/Blender/Crew/export_crew.py with its two textures, and the material the game loads (Crew/&lt;Name&gt;_Mat).
    /// The figure is posed by code (Ship/ShipHelmsman), so no clips, no avatar; its bones stay as transforms.
    /// </summary>
    public class CrewImport : AssetPostprocessor
    {
        const string Folder = "/Crew/Resources/Crew/";   // in Art, and in Art/Private (docs/private-assets.md)

        static bool Ours(string path) => path.Replace('\\', '/').Contains(Folder);

        void OnPreprocessModel()
        {
            if (!Ours(assetPath)) return;
            var mi = (ModelImporter)assetImporter;
            mi.animationType = ModelImporterAnimationType.Generic;
            mi.avatarSetup = ModelImporterAvatarSetup.NoAvatar;
            mi.importAnimation = false;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.importBlendShapes = false; mi.importCameras = false; mi.importLights = false; mi.importVisibility = false;
            mi.optimizeGameObjects = false;
            mi.isReadable = Path.GetFileName(assetPath).StartsWith("Sailor");   // for OnPostprocessModel alone, which closes them again: no second copy in memory
            mi.meshCompression = ModelImporterMeshCompression.Off;
            mi.importNormals = ModelImporterNormals.Import;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
        }

        /// <summary>The light copies of a figure of HumanBuilder (M3.18, 2027-01-01): from the third on no locks apart (a second draw a
        /// man; the scalp and the beard's shadow are painted under them), from the fourth on no finger bones, from the fifth no toes:
        /// 54 bones of a man 13 pixels tall were reckoned every frame.</summary>
        void OnPostprocessModel(GameObject root)
        {
            if (!Ours(assetPath) || !Path.GetFileName(assetPath).StartsWith("Sailor")) return;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                int at = skin.name.IndexOf("_LOD");
                if (at < 0 || !int.TryParse(skin.name.Substring(at + 4), out int copy)) copy = 0;
                if (copy >= 2) OneMaterial(skin);
                if (copy >= 3) FewBones(skin, copy >= 4);
                skin.sharedMesh.UploadMeshData(true);
            }
        }

        /// <summary>The first material's triangles alone, and no vertex the others used.</summary>
        static void OneMaterial(SkinnedMeshRenderer skin)
        {
            var m = skin.sharedMesh;
            if (m.subMeshCount < 2) return;
            var tris = m.GetTriangles(0); var to = new int[m.vertexCount]; var from = new System.Collections.Generic.List<int>();
            for (int i = 0; i < to.Length; i++) to[i] = -1;
            for (int i = 0; i < tris.Length; i++) { int v = tris[i]; if (to[v] < 0) { to[v] = from.Count; from.Add(v); } tris[i] = to[v]; }
            T[] Kept<T>(T[] all) { if (all == null || all.Length == 0) return null; var k = new T[from.Count]; for (int i = 0; i < k.Length; i++) k[i] = all[from[i]]; return k; }
            var v3 = Kept(m.vertices); var n = Kept(m.normals); var t = Kept(m.tangents); var uv = Kept(m.uv); var w = Kept(m.boneWeights); var bind = m.bindposes; var box = m.bounds;
            m.Clear();
            m.vertices = v3; m.normals = n; m.tangents = t; m.uv = uv; m.boneWeights = w; m.bindposes = bind; m.triangles = tris; m.bounds = box;
            skin.sharedMaterials = new[] { skin.sharedMaterials.Length > 0 ? skin.sharedMaterials[0] : null };
        }

        /// <summary>What followed a finger follows the hand (and a toe the foot), and the mesh asks only for the bones it uses.</summary>
        static void FewBones(SkinnedMeshRenderer skin, bool noToes)
        {
            var m = skin.sharedMesh; var bones = skin.bones; var bind = m.bindposes; var weights = m.boneWeights;
            bool Small(Transform b) => System.Text.RegularExpressions.Regex.IsMatch(b.name, "Hand(Thumb|Index|Middle|Ring|Pinky)") || (noToes && b.name.Contains("Toe"));
            var to = new int[bones.Length]; var kept = new System.Collections.Generic.List<int>(); var place = new int[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                var b = bones[i]; place[i] = -1;
                while (b.parent != null && Small(b)) b = b.parent;
                int k = System.Array.IndexOf(bones, b); to[i] = k < 0 ? i : k;
            }
            for (int v = 0; v < weights.Length; v++)
            {
                var w = weights[v]; var sum = new System.Collections.Generic.SortedDictionary<int, float>();
                void Put(int bone, float much) { if (much <= 0f) return; bone = to[bone]; sum.TryGetValue(bone, out float had); sum[bone] = had + much; }
                Put(w.boneIndex0, w.weight0); Put(w.boneIndex1, w.weight1); Put(w.boneIndex2, w.weight2); Put(w.boneIndex3, w.weight3);
                var order = new System.Collections.Generic.List<int>(sum.Keys); order.Sort((a, b) => sum[b].CompareTo(sum[a]));
                int At(int i) { if (i >= order.Count) return 0; int b = order[i]; if (place[b] < 0) { place[b] = kept.Count; kept.Add(b); } return place[b]; }
                float Of(int i) => i < order.Count ? sum[order[i]] : 0f;
                weights[v] = new BoneWeight { boneIndex0 = At(0), boneIndex1 = At(1), boneIndex2 = At(2), boneIndex3 = At(3), weight0 = Of(0), weight1 = Of(1), weight2 = Of(2), weight3 = Of(3) };
            }
            var fewer = new Transform[kept.Count]; var binds = new Matrix4x4[kept.Count];
            for (int i = 0; i < fewer.Length; i++) { fewer[i] = bones[kept[i]]; binds[i] = bind[kept[i]]; }
            m.boneWeights = weights; m.bindposes = binds; skin.bones = fewer;
        }

        public override uint GetVersion() => 3;   // the figures are imported anew when this changes

        void OnPreprocessTexture()
        {
            if (!Ours(assetPath)) return;
            var ti = (TextureImporter)assetImporter;
            bool normal = assetPath.EndsWith("_normal.png");
            ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            ti.sRGBTexture = !normal;
            ti.mipmapEnabled = true;
            ti.maxTextureSize = 1024;       // a man is small on the screen; video memory is short on 4 GB cards (#130)
            if (Path.GetFileName(assetPath).StartsWith("Sailor") && assetPath.EndsWith("_baseColor.png")) ti.maxTextureSize = 2048;   // the faces of the new men: at 1024 they are a blur close to
            ti.wrapMode = TextureWrapMode.Clamp;
            if (assetPath.EndsWith("_hair.png")) { ti.maxTextureSize = 512; ti.alphaIsTransparency = true; ti.mipMapsPreserveCoverage = true; ti.alphaTestReferenceValue = 0.42f; }   // else the locks thin out far off
        }

        /// <summary>The locks of a figure of HumanBuilder: cut out by the picture's alpha, seen from both sides.</summary>
        static void Hair(string picture)
        {
            string matPath = picture.Substring(0, picture.Length - "_hair.png".Length) + "_Hair_Mat.mat";
            var colour = AssetDatabase.LoadAssetAtPath<Texture2D>(picture); var shader = Shader.Find("SailingGame/Crew");
            if (colour == null || shader == null) return;
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            bool fresh = mat == null;
            if (fresh) mat = new Material(shader);
            if (!fresh && mat.GetTexture("_BaseMap") == colour) return;
            mat.SetTexture("_BaseMap", colour); mat.SetColor("_BaseColor", Color.white);
            mat.SetFloat("_Smoothness", 0.1f); mat.SetFloat("_Metallic", 0f); mat.SetFloat("_Cutoff", 0.42f); mat.SetFloat("_Cull", 0f); mat.SetFloat("_AlphaClip", 1f);
            mat.EnableKeyword("_ALPHATEST_ON"); mat.SetOverrideTag("RenderType", "TransparentCutout"); mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            mat.enableInstancing = true;
            if (fresh) AssetDatabase.CreateAsset(mat, matPath); else EditorUtility.SetDirty(mat);
        }

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            foreach (var path in imported)
            {
                string p = path.Replace('\\', '/');
                if (!p.Contains(Folder)) continue;
                if (p.EndsWith("_hair.png")) { Hair(p); continue; }
                if (!p.EndsWith("_baseColor.png")) continue;
                string stem = p.Substring(0, p.Length - "_baseColor.png".Length);
                string matPath = stem + "_Mat.mat";
                var colour = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                var bump = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_normal.png");
                var shader = Shader.Find("SailingGame/Crew");
                if (colour == null || shader == null) continue;
                var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                bool fresh = mat == null;
                if (fresh) mat = new Material(shader);
                if (!fresh && mat.GetTexture("_BaseMap") == colour && mat.GetTexture("_BumpMap") == bump) continue;
                mat.SetTexture("_BaseMap", colour); mat.SetColor("_BaseColor", Color.white);
                if (bump != null) { mat.SetTexture("_BumpMap", bump); mat.EnableKeyword("_NORMALMAP"); }
                mat.SetFloat("_Smoothness", 0.12f); mat.SetFloat("_Metallic", 0f);
                mat.enableInstancing = true;
                if (fresh) AssetDatabase.CreateAsset(mat, matPath); else EditorUtility.SetDirty(mat);
                Debug.Log($"[CrewImport] {Path.GetFileName(matPath)}: colour {colour.name}, normal {(bump != null ? bump.name : "none")}");
            }
        }
    }
}
