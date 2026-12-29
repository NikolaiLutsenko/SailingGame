using System;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// An RGB picture packed as BC1 (DXT1) with all its mips, on workers: Unity's own Compress holds the game still, and
    /// its rounding tints smooth paper in green and pink blotches. Here neighbouring blocks round differently, so the
    /// mean colour is right. Made for pictures whose blocks go from one colour to another, as ink on paper.
    /// </summary>
    public static class Bc1
    {
        /// <param name="level">the picture m × m, 3 bytes a pixel, n and its halves; null: halved from the one before</param>
        /// <param name="n">a power of two</param>
        public static byte[] Pack(Func<int, byte[]> level, int n)
        {
            byte[] rgb = null;
            int size = 0;
            for (int m = n; ; m /= 2) { size += Blocks(m) * Blocks(m) * 8; if (m == 1) break; }
            var to = new byte[size];
            int at = 0;
            for (int m = n; ; m /= 2)
            {
                var own = level(m);
                if (own != null) rgb = own;
                else Halve(rgb, m * 2);
                var p = rgb;
                int side = m, start = at, b = Blocks(m);
                Parallel.For(0, b, MapThreads.Options, y => { for (int x = 0; x < b; x++) Block(p, side, x, y, to, start + (y * b + x) * 8); });
                at += b * b * 8;
                if (m == 1) return to;
            }
        }

        /// <summary>One BC1 level, with size a multiple of four.</summary>
        public static byte[] PackBase(byte[] rgb, int size)
        {
            int blocks = Blocks(size);
            var packed = new byte[blocks * blocks * 8];
            Parallel.For(0, blocks, MapThreads.Options, y =>
            {
                for (int x = 0; x < blocks; x++) Block(rgb, size, x, y, packed, (y * blocks + x) * 8);
            });
            return packed;
        }

        static int Blocks(int m) => Math.Max(1, m / 4);

        /// <summary>Bytes of a packed picture n × n with its mips.</summary>
        public static int Length(int n)
        {
            int to = 0;
            for (int m = n; m >= 1; m /= 2) to += Blocks(m) * Blocks(m) * 8;
            return to;
        }

        /// <summary>In place, row after row: a row is written only over rows already read.</summary>
        static void Halve(byte[] p, int m)
        {
            int h = m / 2;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < h; x++)
                {
                    int a = (2 * y * m + 2 * x) * 3, b = a + m * 3, o = (y * h + x) * 3;
                    for (int c = 0; c < 3; c++) p[o + c] = (byte)((p[a + c] + p[a + 3 + c] + p[b + c] + p[b + 3 + c] + 2) >> 2);
                }
        }

        static void Block(byte[] p, int n, int bx, int by, byte[] to, int at)
        {
            // the ends: the block's darkest and lightest pixels
            int lo = 0, hi = 0, least = int.MaxValue, most = -1;
            for (int q = 0; q < 16; q++)
            {
                int i = Pixel(q), v = p[i] * 2 + p[i + 1] * 4 + p[i + 2];
                if (v < least) { least = v; lo = i; }
                if (v > most) { most = v; hi = i; }
            }
            float round = ((bx & 1) == 0 ? (by & 1) == 0 ? 1 : 7 : (by & 1) == 0 ? 5 : 3) / 8f;
            int c0 = To565(hi), c1 = To565(lo);
            if (c0 < c1) (c0, c1) = (c1, c0);
            uint bits = 0;
            if (c0 != c1)
            {
                int r1 = R(c1), g1 = G(c1), b1 = B(c1), dr = R(c0) - r1, dg = G(c0) - g1, db = B(c0) - b1;
                float k = 3f / (dr * dr + dg * dg + db * db);
                for (int q = 0; q < 16; q++)
                {
                    int i = Pixel(q);
                    float t = ((p[i] - r1) * dr + (p[i + 1] - g1) * dg + (p[i + 2] - b1) * db) * k;
                    uint code = t < 0.5f ? 1u : t < 1.5f ? 3u : t < 2.5f ? 2u : 0u;   // c1, a third from it, two thirds, c0
                    bits |= code << (q * 2);
                }
            }
            to[at] = (byte)c0; to[at + 1] = (byte)(c0 >> 8); to[at + 2] = (byte)c1; to[at + 3] = (byte)(c1 >> 8);
            for (int q = 0; q < 4; q++) to[at + 4 + q] = (byte)(bits >> (q * 8));

            int Pixel(int q) => (Math.Min(n - 1, by * 4 + q / 4) * n + Math.Min(n - 1, bx * 4 + q % 4)) * 3;
            int To565(int i) => (int)(p[i] * 31 / 255f + round) << 11 | (int)(p[i + 1] * 63 / 255f + round) << 5 | (int)(p[i + 2] * 31 / 255f + round);
        }

        static int R(int c) => (c >> 11) * 255 / 31;
        static int G(int c) => (c >> 5 & 63) * 255 / 63;
        static int B(int c) => (c & 31) * 255 / 31;

        /// <summary>One pixel of the largest mip back: for the preview tool.</summary>
        public static (float r, float g, float b) Read(byte[] packed, int n, int x, int y)
        {
            int at = (y / 4 * (n / 4) + x / 4) * 8, c0 = packed[at] | packed[at + 1] << 8, c1 = packed[at + 2] | packed[at + 3] << 8;
            int code = packed[at + 4 + y % 4] >> (x % 4 * 2) & 3;
            float t = code == 0 ? 1f : code == 1 ? 0f : code == 2 ? 2f / 3f : 1f / 3f;
            return (R(c1) + (R(c0) - R(c1)) * t, G(c1) + (G(c0) - G(c1)) * t, B(c1) + (B(c0) - B(c1)) * t);
        }
    }
}
