using System;
using System.Threading.Tasks;
using SailingGame.MapGen;

namespace SailingGame.World
{
    /// <summary>The career's land by tiles of 257² heights (≈ 632 m): which of them another window has the same (#354).</summary>
    static class LandTiles
    {
        public const int Cells = 256;
        /// <summary>The same land from another window may come out a step or two off (its coordinates are rounded otherwise), ≈ 3 cm each.</summary>
        const int Rounding = 2;

        /// <summary>A window's land cut into tiles, made on the worker.</summary>
        public sealed class Sheet
        {
            public int across;
            public int shiftX, shiftZ;
            /// <summary>Of the tile's land every sample is as in the window shown.</summary>
            public bool[] same;
        }

        /// <param name="was">the heights shown now, null: none</param>
        public static Sheet Cut(ushort[] fine, int samples, ushort[] was, int shiftX, int shiftZ)
        {
            var s = new Sheet { across = (samples - 1) / Cells, shiftX = shiftX, shiftZ = shiftZ };
            int across = s.across;
            s.same = new bool[across * across];
            if (was == null) return s;
            Parallel.For(0, across * across, MapThreads.Options, k =>
            {
                int x = k % across, z = k / across, ox = x + shiftX, oz = z + shiftZ;
                if (ox < 0 || oz < 0 || ox >= across || oz >= across) return;
                int off = 0;
                for (int j = 0; j <= Cells; j++)
                {
                    int at = (z * Cells + j) * samples + x * Cells, old = (oz * Cells + j) * samples + ox * Cells;
                    for (int i = 0; i <= Cells; i++) off = Math.Max(off, Math.Abs(was[old + i] - fine[at + i]));
                }
                s.same[k] = off <= Rounding;
            });
            return s;
        }
    }

    /// <summary>What LandCells draws a window's land by, made on the worker: how far each level of each patch is off the true ground.</summary>
    sealed class LandPatches
    {
        public const int Quads = 64, Levels = 6;   // a patch's side at level 0; one quad at the last
        /// <summary>Under the rocks a surface over the true one counts so many times: it came out through them, its edge moving as the camera did (the user, 2026-12-30).</summary>
        const float OverRock = 6f;

        public readonly int Side;        // patches
        public readonly float[] Errors;  // (Levels + 1) a patch, m, growing
        public readonly float[] Low, Top;   // m over the lowest ground

        LandPatches(int side) => (Side, Errors, Low, Top) = (side, new float[side * side * (Levels + 1)], new float[side * side], new float[side * side]);

        /// <param name="high">m of the heights' whole range</param>
        /// <param name="rocks">by the island's grid of <paramref name="res"/> a side, 255: all under a rock; null: none</param>
        /// <param name="before">of the window shown: the tiles that are the same keep its numbers; null: none</param>
        public static LandPatches Make(ushort[] fine, int samples, float high, byte[] rocks, int res, LandTiles.Sheet sheet, LandPatches before)
        {
            const int Per = LandTiles.Cells / Quads, Many = Levels + 1, Row = Quads + 1;
            var p = new LandPatches((samples - 1) / Quads);
            float unit = high / IslandMap.FineMax, cells = (res - 1f) / (samples - 1f);
            Parallel.For(0, p.Side * p.Side, MapThreads.Options, () => new float[Row * Row], (k, _, h) =>
            {
                int px = k % p.Side, pz = k / p.Side;
                if (before != null && sheet.same[pz / Per * sheet.across + px / Per])
                {
                    int old = (pz + sheet.shiftZ * Per) * p.Side + px + sheet.shiftX * Per;
                    Array.Copy(before.Errors, old * Many, p.Errors, k * Many, Many);
                    (p.Low[k], p.Top[k]) = (before.Low[old], before.Top[old]);
                    return h;
                }
                int x0 = px * Quads, z0 = pz * Quads;
                float lo = float.MaxValue, hi = float.MinValue;
                for (int z = 0; z <= Quads; z++)
                    for (int x = 0, at = (z0 + z) * samples + x0; x <= Quads; x++)
                    {
                        float y = h[z * Row + x] = fine[at + x] * unit;
                        if (y < lo) lo = y;
                        if (y > hi) hi = y;
                    }
                (p.Low[k], p.Top[k]) = (lo, hi);
                for (int l = 1; l <= Levels; l++)
                {
                    int s = 1 << l;
                    float part = 1f / s, worst = 0f;
                    for (int z = 0; z <= Quads; z++)
                    {
                        int az = Math.Min(z >> l, (Quads >> l) - 1) << l;
                        float v = (z - az) * part;
                        for (int x = 0; x <= Quads; x++)
                        {
                            int ax = Math.Min(x >> l, (Quads >> l) - 1) << l, from = az * Row + ax;
                            float u = (x - ax) * part, a = h[from], d = h[from + s * Row + s], on;
                            // the quad's diagonal goes from − − to + +
                            if (u > v) { float m = h[from + s]; on = a + (m - a) * u + (d - m) * v; }
                            else { float m = h[from + s * Row]; on = a + (m - a) * v + (d - m) * u; }
                            float over = on - h[z * Row + x], abs = over < 0f ? -over : over;
                            if (abs > worst) worst = abs;
                            if (rocks == null || over * OverRock <= worst) continue;
                            int cx = Math.Min((int)((x0 + x) * cells + 0.5f), res - 1), cz = Math.Min((int)((z0 + z) * cells + 0.5f), res - 1);
                            if (rocks[cz * res + cx] > 127) worst = over * OverRock;
                        }
                    }
                    int e = k * Many + l;
                    p.Errors[e] = Math.Max(worst, p.Errors[e - 1] + 0.001f);
                }
                return h;
            }, _ => { });
            return p;
        }
    }
}
