using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// The snowflakes' sprites: four ragged clumps of crystals (2 × 2 in one texture, their opacity), made once.
    /// Rain.shader (Snowflakes). MECHANICS.md M17.13.
    /// </summary>
    public static class SnowflakeArt
    {
        const int Cell = 64, Mips = 5;   // (the smallest — 8 px a flake: further down the four would run together)

        static Texture2D flakes;

        public static Texture2D Flakes
        {
            get
            {
                if (flakes == null) flakes = Make();
                return flakes;
            }
        }

        static Texture2D Make()
        {
            const int n = Cell * 2, Lumps = 16;
            var rng = new System.Random(7);
            float R(float lo, float hi) => Mathf.Lerp(lo, hi, (float)rng.NextDouble());
            var pixels = new Color32[n * n];
            for (int f = 0; f < 4; f++)
            {
                // Lumps that grow one on another from the middle, within the cell
                var lump = new Vector3[Lumps];   // xy: where; z: radius
                lump[0] = new Vector3(0f, 0f, 0.3f);
                for (int k = 1; k < Lumps;)
                {
                    Vector3 on = lump[rng.Next(k)];
                    float a = R(0f, 2f * Mathf.PI), d = R(0.14f, 0.28f), r = R(0.1f, 0.22f);
                    var p = new Vector2(on.x + Mathf.Cos(a) * d, on.y + Mathf.Sin(a) * d);
                    if (p.magnitude + r > 0.88f) continue;
                    lump[k++] = new Vector3(p.x, p.y, r);
                }
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        var p = new Vector2((x + 0.5f) / Cell * 2f - 1f, (y + 0.5f) / Cell * 2f - 1f);
                        float through = 1f;
                        foreach (var l in lump)
                        {
                            float k = Mathf.Clamp01(1f - Vector2.Distance(p, l) / l.z);
                            through *= 1f - 0.75f * k * (2f - k);
                        }
                        byte v = (byte)Mathf.RoundToInt(255f * (1f - through));
                        pixels[(y + f / 2 * Cell) * n + x + f % 2 * Cell] = new Color32(v, v, v, v);
                    }
            }
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, Mips, true)
                { name = "Snowflakes", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            return tex;
        }
    }
}
