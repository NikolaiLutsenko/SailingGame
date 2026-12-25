using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>#333: import settings of the scanned trees' pictures (Art/Islands/Resources/Trees, Tools/Blender/Trees): the
    /// leaves keep their cover in the far mips, else the crowns thin out with distance.</summary>
    public class TreeTextures : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            if (!assetPath.Contains("/Resources/Trees/")) return;
            var t = (TextureImporter)assetImporter;
            bool leaf = assetPath.EndsWith("_leaf.png"), normal = assetPath.EndsWith("_normal.png");
            t.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            t.sRGBTexture = !normal;
            t.alphaSource = leaf ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            t.alphaIsTransparency = leaf;
            t.mipmapEnabled = true;
            t.mipMapsPreserveCoverage = leaf;
            t.alphaTestReferenceValue = 0.45f;
            t.wrapMode = leaf || normal ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
            t.anisoLevel = 2;
            t.maxTextureSize = 1024;
            t.textureCompression = TextureImporterCompression.CompressedHQ;
        }
    }
}
