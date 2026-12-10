using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// The rainbow's colours by the angle from the point opposite the sun: light traced through a round drop (refraction,
    /// one inner reflection — the primary bow, ~42° — or two — the secondary, ~51°), so the angles, the order of colours,
    /// the dark band between the bows and the brighter sky inside come by themselves. Made once; Rain.shader (Blur) lays
    /// it on the rain. MECHANICS.md M17.12.
    /// </summary>
    public static class Rainbow
    {
        /// <summary>Above it the bow is wholly under the horizon: the red's angle, and half the sun's disc.</summary>
        public const float HighestSun = 42.6f;

        const int Width = 512;            // texels, linear in the cosine: 0.5 (60° from the antisolar point) … 1 (the point)
        const float Blur = 0.3f;          // the sun's disc and uneven drops, degrees (a Gaussian's sigma)
        const float Saturation = 1.25f;   // a little more vivid than the real one (the user, 2026-12-10)

        static Texture2D colours;

        /// <summary>The primary's brightest channel is 1.</summary>
        public static Texture2D Colours
        {
            get
            {
                if (colours == null) colours = Make();
                return colours;
            }
        }

        static Texture2D Make()
        {
            var light = new Vector3[Width];
            Vector3 white = Vector3.zero;
            for (int nm = 390; nm <= 700; nm += 10)
            {
                float l = nm, n = 1.31279f + 15.762f / l - 4382f / (l * l) + 1.1455e6f / (l * l * l);   // water's refractive index
                Vector3 rgb = Colour(l);
                white += rgb;
                const int Rays = 2000;
                for (int k = 0; k < Rays; k++)
                {
                    float b = (k + 0.5f) / Rays;   // how far from the drop's axis the ray enters
                    float i = Mathf.Asin(b), r = Mathf.Asin(b / n);
                    float s = Mathf.Sin(i - r) / Mathf.Sin(i + r), p = Mathf.Tan(i - r) / Mathf.Tan(i + r);
                    float back = 0.5f * (s * s + p * p), through = (1f - back) * (1f - back);   // Fresnel
                    Add(4f * r - 2f * i, rgb * (b * back * through));
                    Add(Mathf.PI + 2f * i - 6f * r, rgb * (b * back * back * through));
                }
            }

            var pixels = new Color[Width];
            float brightest = 0f;
            for (int x = 0; x < Width; x++)
            {
                Vector3 sum = Vector3.zero;
                float w = 0f, at = Angle(x);
                for (int y = 0; y < Width; y++)
                {
                    float d = (Angle(y) - at) / Blur;
                    if (d > 4f || d < -4f) continue;
                    float k = Mathf.Exp(-0.5f * d * d);
                    sum += light[y] * k;
                    w += k;
                }
                sum /= w;
                var c = new Vector3(sum.x / white.x, sum.y / white.y, sum.z / white.z);
                Vector3 grey = Vector3.one * Vector3.Dot(c, new Vector3(0.2126f, 0.7152f, 0.0722f));
                c = Vector3.Max(grey + (c - grey) * Saturation, Vector3.zero);
                brightest = Mathf.Max(brightest, Mathf.Max(c.x, Mathf.Max(c.y, c.z)));
                // Toward 60° (the table's end) to nothing; deep inside too: so faint there, it is not worth its pixels'
                // shadow lookups (Rain.shader)
                c *= Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(24f, 37f, at));
                c *= Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(54f, 59.5f, at));
                pixels[x] = new Color(c.x, c.y, c.z, 1f);
            }
            for (int x = 0; x < Width; x++) pixels[x] = new Color(pixels[x].r / brightest, pixels[x].g / brightest, pixels[x].b / brightest, 1f);

            var tex = new Texture2D(Width, 1, TextureFormat.RGBAHalf, false, true)
                { name = "Rainbow", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixels(pixels);
            tex.Apply(false, true);
            return tex;

            void Add(float angle, Vector3 c)
            {
                float x = (Mathf.Cos(angle) - 0.5f) * 2f * Width - 0.5f;
                if (x < 0f || x >= Width - 1) return;
                int i = (int)x;
                light[i] += c * (1f - (x - i));
                light[i + 1] += c * (x - i);
            }
        }

        static float Angle(int x) => Mathf.Acos(0.5f + 0.5f * (x + 0.5f) / Width) * Mathf.Rad2Deg;

        // Linear sRGB of one wavelength, nm (Wyman's fit of the CIE 1931 observer)
        static Vector3 Colour(float l)
        {
            float x = 0.362f * Bell(l, 442f, 0.0624f, 0.0374f) + 1.056f * Bell(l, 599.8f, 0.0264f, 0.0323f) - 0.065f * Bell(l, 501.1f, 0.0490f, 0.0382f);
            float y = 0.821f * Bell(l, 568.8f, 0.0213f, 0.0247f) + 0.286f * Bell(l, 530.9f, 0.0613f, 0.0322f);
            float z = 1.217f * Bell(l, 437f, 0.0845f, 0.0278f) + 0.681f * Bell(l, 459f, 0.0385f, 0.0725f);
            return new Vector3(3.2406f * x - 1.5372f * y - 0.4986f * z, -0.9689f * x + 1.8758f * y + 0.0415f * z, 0.0557f * x - 0.2040f * y + 1.0570f * z);
        }

        static float Bell(float l, float mean, float below, float above)
        {
            float t = (l - mean) * (l < mean ? below : above);
            return Mathf.Exp(-0.5f * t * t);
        }
    }
}
