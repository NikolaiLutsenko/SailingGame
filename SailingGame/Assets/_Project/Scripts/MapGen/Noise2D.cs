using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Seeded 2D simplex noise and its sums (fBm, ridged). Lattice gradients come from a hash of
    /// (seed, cell), so there is no permutation table and any seed costs nothing to set up.
    /// Output of <see cref="Simplex"/> is roughly [-1, 1]. Pure C#, thread-safe.
    /// </summary>
    public static class Noise2D
    {
        const float F2 = 0.3660254037844386f;   // (sqrt(3) - 1) / 2
        const float G2 = 0.2113248654051871f;   // (3 - sqrt(3)) / 6

        static readonly float[] GradX = { 1f, -1f, 1f, -1f, 1f, -1f, 0f, 0f };
        static readonly float[] GradY = { 1f, 1f, -1f, -1f, 0f, 0f, 1f, -1f };

        static int FastFloor(float x)
        {
            int i = (int)x;
            return x < i ? i - 1 : i;
        }

        static float Corner(ulong seed, int i, int j, float x, float y)
        {
            float t = 0.5f - x * x - y * y;
            if (t <= 0f) return 0f;
            ulong h = MapHash.Mix(seed ^ ((ulong)(uint)i * 0x9E3779B97F4A7C15UL) ^ ((ulong)(uint)j * 0xC2B2AE3D27D4EB4FUL));
            int g = (int)(h & 7);
            t *= t;
            return t * t * (GradX[g] * x + GradY[g] * y);
        }

        /// <summary>Single octave of simplex noise, about [-1, 1].</summary>
        public static float Simplex(ulong seed, float x, float y)
        {
            float s = (x + y) * F2;
            int i = FastFloor(x + s);
            int j = FastFloor(y + s);
            float t = (i + j) * G2;
            float x0 = x - (i - t);
            float y0 = y - (j - t);
            int i1, j1;
            if (x0 > y0) { i1 = 1; j1 = 0; } else { i1 = 0; j1 = 1; }
            float x1 = x0 - i1 + G2, y1 = y0 - j1 + G2;
            float x2 = x0 - 1f + 2f * G2, y2 = y0 - 1f + 2f * G2;
            float n = Corner(seed, i, j, x0, y0) + Corner(seed, i + i1, j + j1, x1, y1) + Corner(seed, i + 1, j + 1, x2, y2);
            return 70f * n;
        }

        static ulong OctaveSeed(ulong seed, int octave) => seed + (ulong)octave * 0x632BE59BD9B4E019UL;

        /// <summary>Fractal sum, normalized to about [-1, 1]. Each octave has its own seed (no lattice alignment).</summary>
        public static float Fbm(ulong seed, float x, float y, int octaves, float lacunarity = 2f, float gain = 0.5f)
        {
            float sum = 0f, amp = 1f, norm = 0f, freq = 1f;
            for (int o = 0; o < octaves; o++)
            {
                sum += amp * Simplex(OctaveSeed(seed, o), x * freq, y * freq);
                norm += amp;
                amp *= gain;
                freq *= lacunarity;
            }
            return sum / norm;
        }

        /// <summary>Ridged multifractal, [0, 1]: sharp crests where the noise crosses zero (mountain ridges, gullies between).</summary>
        public static float Ridged(ulong seed, float x, float y, int octaves, float lacunarity = 2f, float gain = 0.5f)
        {
            float sum = 0f, amp = 1f, norm = 0f, freq = 1f, weight = 1f;
            for (int o = 0; o < octaves; o++)
            {
                float n = 1f - Math.Abs(Simplex(OctaveSeed(seed, o), x * freq, y * freq));
                n *= n;
                n *= weight;
                weight = Math.Min(1f, Math.Max(0f, n * 2f));
                sum += amp * n;
                norm += amp;
                amp *= gain;
                freq *= lacunarity;
            }
            return sum / norm;
        }
    }
}
