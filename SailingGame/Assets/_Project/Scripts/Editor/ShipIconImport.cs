using UnityEditor;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Import settings of the main menu's ship pictures (Art/ShipIcons/Resources/ShipIcons, MECHANICS.md -> M11.8): small
    /// pictures for the menu with a transparent background — no mips, no compression, clamped.
    /// </summary>
    public class ShipIconImport : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            if (!assetPath.Replace('\\', '/').Contains("/Resources/ShipIcons/")) return;
            var ti = (TextureImporter)assetImporter;
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = true;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = true;
            ti.mipmapEnabled = false;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.wrapMode = UnityEngine.TextureWrapMode.Clamp;
            ti.filterMode = UnityEngine.FilterMode.Bilinear;
            ti.maxTextureSize = 256;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
        }
    }
}
