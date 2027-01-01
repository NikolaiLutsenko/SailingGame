using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    public enum UiIcon { Gun, RoundShot, ChainShot, Grapeshot, Crew, Fire, Repair, Anchor, Leak, Drop, Delete }

    /// <summary>Shared game icons. Detailed artwork is used in controls, white silhouettes where the caller supplies a status colour.</summary>
    public static class HudIcons
    {
        const string ResourceFolder = "HudIcons/";
        const string VectorFolder = "HudIconVectors/";
        static readonly string[] Names =
        {
            "cannon", "round-shot", "chain-shot", "grapeshot", "crew", "fire",
            "repair", "anchor", "leak", "water", "delete",
        };
        static readonly Texture2D[] detailed = new Texture2D[Names.Length];
        static readonly Texture2D[] silhouettes = new Texture2D[Names.Length];
        static readonly VectorImage[] detailedVectors = new VectorImage[Names.Length];
        static readonly VectorImage[] silhouetteVectors = new VectorImage[Names.Length];
        static readonly bool[] triedDetailedVectors = new bool[Names.Length];
        static readonly bool[] triedSilhouetteVectors = new bool[Names.Length];

        static Texture2D rename, cancel, confirm;
        internal static Texture2D Rename => rename ??= DrawActionIcon(RenameLines);
        internal static Texture2D Cancel => cancel ??= DrawActionIcon(CancelLines);
        internal static Texture2D Confirm => confirm ??= DrawActionIcon(ConfirmLines);

        static readonly float[] RenameLines =
        {
            27, 6, 17, 16,   25, 4, 15, 14,   25, 4, 27, 6,   15, 14, 17, 16,                              // the handle
            15, 14, 10, 16,   10, 16, 8, 20,   8, 20, 5, 27,   5, 27, 12, 24,   12, 24, 16, 21,   16, 21, 17, 16,   // the hairs
        };
        static readonly float[] CancelLines = { 9, 9, 23, 23,   23, 9, 9, 23 };
        static readonly float[] ConfirmLines = { 7, 17, 13, 24,   13, 24, 25, 9 };

        static Texture2D DrawActionIcon(float[] lines)
        {
            const int n = 32;
            const float half = 1.1f;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float near = float.MaxValue;
                    for (int k = 0; k + 3 < lines.Length; k += 4)
                    {
                        Vector2 a = new Vector2(lines[k], lines[k + 1]), b = new Vector2(lines[k + 2], lines[k + 3]), ab = b - a;
                        float f = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
                        near = Mathf.Min(near, (p - (a + ab * f)).magnitude);
                    }
                    px[(n - 1 - y) * n + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(half + 0.5f - near));
                }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }


        public static Texture2D White => Texture2D.whiteTexture;
        public static Texture2D RoundShot => Get(UiIcon.RoundShot);
        public static Texture2D ChainShot => Get(UiIcon.ChainShot);
        public static Texture2D Grapeshot => Get(UiIcon.Grapeshot);
        public static Texture2D Flame => Get(UiIcon.Fire);
        public static Texture2D Hammer => Get(UiIcon.Repair);
        public static Texture2D Anchor => Get(UiIcon.Anchor);
        public static Texture2D Trash => Get(UiIcon.Delete, silhouette: true);

        static Texture2D Get(UiIcon icon, bool silhouette = false)
        {
            int index = (int)icon;
            if ((uint)index >= (uint)Names.Length) return null;
            var cache = silhouette ? silhouettes : detailed;
            if (cache[index] == null)
            {
                string suffix = silhouette ? "-silhouette" : "";
                cache[index] = Resources.Load<Texture2D>(ResourceFolder + Names[index] + suffix);
            }
            return cache[index];
        }

        public static UiIcon Ammo(int kind) => kind switch { 1 => UiIcon.ChainShot, 2 => UiIcon.Grapeshot, _ => UiIcon.RoundShot };

        internal static void SetVector(Image image, UiIcon icon, bool silhouette = false)
        {
            int index = (int)icon;
            if ((uint)index >= (uint)Names.Length) return;
            var cache = silhouette ? silhouetteVectors : detailedVectors;
            var tried = silhouette ? triedSilhouetteVectors : triedDetailedVectors;
            if (!tried[index])
            {
                tried[index] = true;
                string suffix = silhouette ? "-silhouette" : "";
                string path = VectorFolder + Names[index] + suffix;
                cache[index] = Resources.Load<VectorImage>(path);
                if (cache[index] == null) Debug.LogWarning($"[HUD icons] Missing vector {path}; using its texture.");
            }
            if (cache[index] != null)
            {
                if (image.vectorImage != cache[index]) image.vectorImage = cache[index];
            }
            else
            {
                var fallback = Get(icon, silhouette);
                if (image.image != fallback) image.image = fallback;
            }
        }
    }
}
