using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>Import settings of the captain's table (Art/CareerCabin, MECHANICS.md M22.14): the picture with the map's hole in it, and its heights as plain numbers in one channel.</summary>
    public class CareerCabinImport : AssetPostprocessor
    {
        void OnPreprocessTexture()
        {
            string path = assetPath.Replace('\\', '/');
            if (!path.Contains("/Resources/CareerCabin/")) return;
            var ti = (TextureImporter)assetImporter;
            bool heights = path.EndsWith("/TableHeight.png");
            ti.textureType = heights ? TextureImporterType.SingleChannel : TextureImporterType.Default;
            if (heights)
            {
                var s = new TextureImporterSettings();
                ti.ReadTextureSettings(s);
                s.singleChannelComponent = TextureImporterSingleChannelComponent.Red;
                ti.SetTextureSettings(s);
            }
            ti.sRGBTexture = !heights;
            ti.alphaSource = heights ? TextureImporterAlphaSource.None : TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = !heights;
            ti.mipmapEnabled = true;   // the heights': for the soft edges of the shadows
            ti.ignoreMipmapLimit = true;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.filterMode = FilterMode.Trilinear;
            ti.maxTextureSize = 4096;
            ti.textureCompression = TextureImporterCompression.Compressed;
        }
    }
}
