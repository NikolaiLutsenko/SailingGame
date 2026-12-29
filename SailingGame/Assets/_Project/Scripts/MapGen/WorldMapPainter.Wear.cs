using System;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    // The wear of the sheet (MECHANICS.md M22.14): folds rubbed pale, tide marks, foxing, the rings of a mug, drops of ink.
    // Every world has its own. Sizes are px of a sheet of 8192, as everywhere × its size.
    public static partial class WorldMapPainter
    {
        static void Wear(Sheet s, int seed)
        {
            float px = s.n / 8192f;
            ulong of = MapHash.Hash((ulong)(uint)seed, 0x3EA4UL);
            int drawn = 0;
            float Rnd(float from, float to) => from + (to - from) * ((MapHash.Hash(of, (ulong)drawn++) >> 40) / 16777216f);

            Stains(s, px, (int)Rnd(0f, 1023f));

            // folded in six
            Fold(s, px, true, s.n / 3f, of);
            Fold(s, px, true, s.n * 2f / 3f, of + 1);
            Fold(s, px, false, s.n * 0.5f, of + 2);

            // a wet mug stood on it, and once more a little aside
            float mx = Rnd(0.15f, 0.85f) * s.n, my = Rnd(0.15f, 0.8f) * s.n, turn = Rnd(0f, 6.28f);
            Ring(s, px, mx, my, 380f * px, 0.30f, of + 3);
            Ring(s, px, mx + (float)Math.Cos(turn) * 210f * px, my + (float)Math.Sin(turn) * 210f * px, 380f * px, 0.13f, of + 4);

            for (int i = 0; i < 320; i++)   // the brown specks of old paper
                Spot(s, px, Rnd(0f, 1f) * s.n, Rnd(0f, 1f) * s.n, Rnd(3f, 14f) * Rnd(0.4f, 1f), 0.9f, Rnd(0.12f, 0.38f), 128f, 86f, 44f, of + 10 + (ulong)i);
            for (int c = 0; c < 2; c++)     // drops of ink
            {
                float x = Rnd(0.1f, 0.9f) * s.n, y = Rnd(0.1f, 0.85f) * s.n;
                Spot(s, px, x, y, Rnd(18f, 30f), 0.12f, 0.88f, 44f, 30f, 22f, of + 500 + (ulong)c);
                for (int i = 0; i < 5; i++) Spot(s, px, x + Rnd(-130f, 130f) * px, y + Rnd(-90f, 90f) * px, Rnd(2.5f, 8f), 0.2f, 0.85f, 44f, 30f, 22f, of + 510 + (ulong)(c * 10 + i));
            }
        }

        /// <summary>The smooth noise (it repeats) at any place, 0..1.</summary>
        static float Smooth(byte[] noise, float x, float y)
        {
            int i = (int)Math.Floor(x), j = (int)Math.Floor(y);
            x -= i; y -= j;
            int a = (j & Noise - 1) * Noise, b = (j + 1 & Noise - 1) * Noise, l = i & Noise - 1, r = i + 1 & Noise - 1;
            return ((noise[a + l] * (1f - x) + noise[a + r] * x) * (1f - y) + (noise[b + l] * (1f - x) + noise[b + r] * x) * y) / 255f;
        }

        /// <summary>The paper's own fibre: patches of about a cell, px, 0..1.</summary>
        static float Fibre(ulong seed, float x, float y)
        {
            int i = (int)Math.Floor(x), j = (int)Math.Floor(y);
            float u = x - i, v = y - j;
            u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v);
            float H(int a, int b) => (MapHash.Hash(seed, (ulong)(uint)a << 32 | (uint)b) >> 40) / 16777216f;
            float p = H(i, j) + (H(i + 1, j) - H(i, j)) * u, q = H(i, j + 1) + (H(i + 1, j + 1) - H(i, j + 1)) * u;
            return p + (q - p) * v;
        }

        /// <summary>Grime from hands, more at the edges, and the lines where water once dried.</summary>
        static void Stains(Sheet s, float px, int shift)
        {
            int n = s.n;
            float to = 1024f / n;
            Parallel.For(s.bottom, s.Top, MapThreads.Options, y =>
            {
                for (int x = s.left; x < s.Right; x++)
                {
                    float big = Smooth(s.noise, x * to * 0.9f + shift, y * to * 0.9f + shift * 2), small = Smooth(s.noise, x * to * 4f + 77, y * to * 4f + shift);
                    float edge = Math.Min(Math.Min(x, n - 1 - x), Math.Min(y, n - 1 - y)) / (0.10f * n);
                    float grime = 0.26f * MapMath.Saturate((big - 0.50f) * 3.5f) * (0.35f + small) + (edge < 1f ? 0.15f * (1f - edge) * (1f - edge) * (0.4f + 1.2f * small) : 0f);
                    float tide = Math.Abs(big + 0.05f * small - 0.47f) * 900f;   // px of 8192 from the line, about
                    if (tide < 14f) grime += 0.20f * (1f - tide / 14f) * MapMath.Saturate((small - 0.30f) * 4f);
                    s.Blend(x, y, 139f, 101f, 58f, grime);
                }
            });
        }

        static void Fold(Sheet s, float px, bool upright, float at, ulong seed)
        {
            int wide = (int)Math.Ceiling(46f * px) + 1;
            if (at + wide + 12f * px < (upright ? s.left : s.bottom) || at - wide - 12f * px >= (upright ? s.Right : s.Top)) return;
            Parallel.For(upright ? s.bottom : s.left, upright ? s.Top : s.Right, MapThreads.Options, t =>
            {
                float along = t / px, mid = at + (Smooth(s.noise, along * 0.11f, seed % 1000) - 0.5f) * 16f * px + (Fibre(seed, along * 0.09f, 0.5f) - 0.5f) * 3f * px;
                float worn = MapMath.Saturate((Smooth(s.noise, along * 0.16f, seed % 777) - 0.22f) * 2.6f);   // here more, there less
                for (int c = (int)mid - wide; c <= (int)mid + wide; c++)
                {
                    float d = Math.Abs(c - mid) / px, over = c / px;
                    // askew to the pixels, or its cells are seen as squares
                    float fibre = Fibre(seed + 9, (along * 0.8f + over * 0.6f) / 7f, (over * 0.8f - along * 0.6f) / 7f) * 0.45f
                                + Fibre(seed + 8, (along * 0.6f - over * 0.8f) / 19f, (over * 0.6f + along * 0.8f) / 19f) * 0.55f;
                    // the ink and the colour rubbed off beside it, then the crease itself
                    float bare = worn * MapMath.Saturate((fibre - 0.24f - d / 95f) * 2.6f) * (1f - MapMath.Saturate(d / 46f));
                    float crease = MapMath.Saturate((1.5f + 1.6f * worn) * Math.Max(1f, 0.75f / px) - d) * (0.30f + 0.45f * fibre);
                    int x = upright ? c : t, y = upright ? t : c;
                    s.Blend(x, y, 240f, 226f, 190f, bare * 0.55f);
                    s.Blend(x, y, 96f, 66f, 38f, crease * Math.Min(1f, 0.35f + px));
                }
            });
        }

        static void Ring(Sheet s, float px, float x0, float y0, float radius, float much, ulong seed)
        {
            int reach = (int)(radius + 40f * px) + 2;
            int bottom = Math.Max(s.bottom, (int)y0 - reach), top = Math.Min(s.Top, (int)y0 + reach + 1);
            if (bottom >= top || x0 + reach < s.left || x0 - reach >= s.Right) return;
            Parallel.For(bottom, top, MapThreads.Options, y =>
            {
                for (int x = Math.Max(s.left, (int)x0 - reach); x < s.Right && x <= (int)x0 + reach; x++)
                {
                    float ex = x - x0, ey = y - y0, d = (float)Math.Sqrt(ex * ex + ey * ey);
                    if (Math.Abs(d - radius) > 40f * px) continue;
                    float fibre = Fibre(seed, x / px / 9f, y / px / 9f), patch = Smooth(s.noise, x / px * 0.22f + seed % 900, y / px * 0.22f);
                    float off = (d - radius) / px + (patch - 0.4f) * 16f + (fibre - 0.5f) * 3f;
                    // dried darkest at its outer edge
                    float a = off > 0f ? MapMath.Saturate(1f - off / 3f) : 0.35f + 0.65f * (float)Math.Exp(off / 4f);
                    if (off < -14f) a *= MapMath.Saturate(1f + (off + 14f) / 12f);
                    s.Blend(x, y, 112f, 66f, 40f, much * a * MapMath.Saturate((patch - 0.16f) * 4f));
                }
            });
        }

        /// <param name="soft">how much of the radius its edge takes</param>
        static void Spot(Sheet s, float px, float x0, float y0, float radius, float soft, float much, float r, float g, float b, ulong seed)
        {
            float size = Math.Max(radius * px, 0.6f);
            int reach = (int)(size * 1.6f) + 2;
            for (int y = Math.Max(s.bottom, (int)y0 - reach); y < s.Top && y <= (int)y0 + reach; y++)
                for (int x = Math.Max(s.left, (int)x0 - reach); x < s.Right && x <= (int)x0 + reach; x++)
                {
                    float ex = x - x0, ey = y - y0, d = (float)Math.Sqrt(ex * ex + ey * ey);
                    float edge = size * (0.80f + 0.45f * Fibre(seed, ex / size * 1.6f + 50f, ey / size * 1.6f + 50f));
                    s.Blend(x, y, r, g, b, much * MapMath.Saturate((edge - d) / Math.Max(1f, soft * size) + 0.5f));
                }
        }
    }
}
