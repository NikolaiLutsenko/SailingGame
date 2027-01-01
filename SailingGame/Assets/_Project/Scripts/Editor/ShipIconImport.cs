using UnityEditor;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Import settings for ship pictures (M11.8) and shared HUD icons: transparent, uncompressed and clamped.
    /// </summary>
    public class ShipIconImport : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            string path = assetPath.Replace('\\', '/');
            bool hud = path.Contains("/Resources/HudIcons/");
            if (!hud && !path.Contains("/Resources/ShipIcons/")) return;
            var ti = (TextureImporter)assetImporter;
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = true;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = true;
            ti.mipmapEnabled = hud;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.wrapMode = UnityEngine.TextureWrapMode.Clamp;
            ti.filterMode = hud ? UnityEngine.FilterMode.Trilinear : UnityEngine.FilterMode.Bilinear;
            ti.maxTextureSize = hud ? 128 : 256;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
        }
    }
}
