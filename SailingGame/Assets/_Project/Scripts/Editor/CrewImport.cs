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
        const string Folder = "/Art/Crew/Resources/Crew/";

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
            mi.isReadable = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;
            mi.importNormals = ModelImporterNormals.Import;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
        }

        void OnPreprocessTexture()
        {
            if (!Ours(assetPath)) return;
            var ti = (TextureImporter)assetImporter;
            bool normal = assetPath.EndsWith("_normal.png");
            ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            ti.sRGBTexture = !normal;
            ti.mipmapEnabled = true;
            ti.maxTextureSize = 1024;       // a man is small on the screen; video memory is short on 4 GB cards (#130)
            ti.wrapMode = TextureWrapMode.Clamp;
        }

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            foreach (var path in imported)
            {
                string p = path.Replace('\\', '/');
                if (!p.Contains(Folder) || !p.EndsWith("_baseColor.png")) continue;
                string stem = p.Substring(0, p.Length - "_baseColor.png".Length);
                string matPath = stem + "_Mat.mat";
                var colour = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                var bump = AssetDatabase.LoadAssetAtPath<Texture2D>(stem + "_normal.png");
                var shader = Shader.Find("Universal Render Pipeline/Lit");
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
