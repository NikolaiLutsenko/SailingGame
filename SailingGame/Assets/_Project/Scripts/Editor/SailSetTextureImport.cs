using UnityEditor;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Import settings of the sail weathering maps (Art/SailSets/Resources/SailSets, MECHANICS.md -> M2.4): they hold a
    /// change around 0.5, not a colour, so they are linear (no sRGB), tiling, high-quality compression, 2048 px.
    /// </summary>
    public class SailSetTextureImport : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            if (!assetPath.Replace('\\', '/').Contains("/Resources/SailSets/")) return;
            var ti = (TextureImporter)assetImporter;
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = false;
            ti.alphaSource = TextureImporterAlphaSource.None;
            ti.mipmapEnabled = true;
            ti.wrapMode = UnityEngine.TextureWrapMode.Repeat;
            ti.filterMode = UnityEngine.FilterMode.Trilinear;
            ti.anisoLevel = 4;
            ti.maxTextureSize = 2048;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
        }
    }
}
