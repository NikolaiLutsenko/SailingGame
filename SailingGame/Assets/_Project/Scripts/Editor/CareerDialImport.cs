using UnityEditor;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Import settings of the layers of the career map's weather dial (Art/CareerDial, MECHANICS.md M22.12): plain
    /// numbers for the CareerDial shader, which mixes them as paints on paper — no sRGB, always at full size.
    /// </summary>
    public class CareerDialImport : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            string path = assetPath.Replace('\\', '/');
            if (!path.Contains("/Resources/CareerDial/")) return;
            var ti = (TextureImporter)assetImporter;
            ti.textureType = TextureImporterType.Default;
            // the bronze compass and ship are plain pictures on the map, not layers of the shader's
            bool picture = path.EndsWith("/Compass.png") || path.EndsWith("/Ship.png");
            ti.sRGBTexture = picture;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = picture;
            ti.mipmapEnabled = true;
            ti.ignoreMipmapLimit = true;
            ti.mipMapBias = picture ? -0.5f : 0f;   // small on the screen: a little crisper
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.wrapMode = UnityEngine.TextureWrapMode.Clamp;
            ti.filterMode = UnityEngine.FilterMode.Trilinear;
            ti.maxTextureSize = 2048;
            // four pictures that have nothing to do with one another in its channels: compressed, they would show through
            ti.textureCompression = path.EndsWith("/Canvas.png") ? TextureImporterCompression.Uncompressed : TextureImporterCompression.CompressedHQ;
        }
    }
}
