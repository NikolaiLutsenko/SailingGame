using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The career sea's depths (MECHANICS.md M22.16, #362) as its world keeps them: a square of cells of 250 m, row 0 = south,
    /// a tenth of a metre a step down to 25 m; what is deeper is only "deep". Kept in the save as a packed line of text.
    /// </summary>
    public sealed class WorldFloor
    {
        /// <summary>A cell's value: 0 — it dries or is land; × <see cref="Unit"/> m of water; <see cref="Deep"/> — more than any ship needs.</summary>
        public const byte Deep = 255;
        public const float Unit = 0.1f;

        public readonly int n;
        public readonly float size;   // of the world, m
        public readonly byte[] cells;

        WorldFloor(int n, float size, byte[] cells) { this.n = n; this.size = size; this.cells = cells; }

        public static string Pack(WorldSeabed floor)
        {
            const int N = WorldSeabed.N;
            var to = new byte[N * N];
            for (int i = 0; i < N; i++)
                for (int j = 0; j < N; j++)
                    to[(N - 1 - i) * N + j] = (byte)Math.Max(0, Math.Min(Deep, (int)Math.Round(-floor.height[i * N + j] / Unit)));
            // the difference from the cell before packs better
            for (int k = to.Length - 1; k > 0; k--) to[k] -= to[k - 1];
            using var all = new MemoryStream();
            using (var z = new DeflateStream(all, CompressionLevel.Optimal, true)) z.Write(to, 0, to.Length);
            return Convert.ToBase64String(all.ToArray());
        }

        /// <summary>Null: a world without one (made before 2026-12-28), or a spoilt one.</summary>
        public static WorldFloor Of(WorldData w) =>
            string.IsNullOrEmpty(w.floor) ? null : read.GetValue(w.floor, text => Read(text, w.size));

        /// <summary>Unpacked once for each world held.</summary>
        static readonly ConditionalWeakTable<string, WorldFloor> read = new ConditionalWeakTable<string, WorldFloor>();

        static WorldFloor Read(string text, float size)
        {
            const int N = WorldSeabed.N;
            var cells = new byte[N * N];
            try
            {
                using var z = new DeflateStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
                for (int had = 0; had < cells.Length;)
                {
                    int got = z.Read(cells, had, cells.Length - had);
                    if (got == 0) return null;
                    had += got;
                }
            }
            catch (Exception e) when (e is FormatException || e is InvalidDataException || e is IOException) { return null; }
            for (int k = 1; k < cells.Length; k++) cells[k] += cells[k - 1];
            return new WorldFloor(N, size, cells);
        }

        /// <summary>Half as many cells a side, each the mean of four.</summary>
        public WorldFloor Half()
        {
            int m = n / 2;
            var to = new byte[m * m];
            for (int j = 0; j < m; j++)
                for (int i = 0; i < m; i++)
                {
                    int q = 2 * j * n + 2 * i;
                    to[j * m + i] = (byte)((cells[q] + cells[q + 1] + cells[q + n] + cells[q + n + 1] + 2) >> 2);
                }
            return new WorldFloor(m, size, to);
        }

        /// <summary>The depth, m, evened out between the cells, and its slope, m a cell east and north. False: deep all round.
        /// x, z — cells from the south-western corner.</summary>
        public bool At(float x, float z, out float depth, out float east, out float north)
        {
            int i = Math.Max(1, Math.Min(n - 2, (int)x)), j = Math.Max(1, Math.Min(n - 2, (int)z)), q = j * n + i;
            depth = Deep * Unit; east = north = 0f;
            int a0 = cells[q - n - 1], a1 = cells[q - n], a2 = cells[q - n + 1], b0 = cells[q - 1], b1 = cells[q], b2 = cells[q + 1],
                c0 = cells[q + n - 1], c1 = cells[q + n], c2 = cells[q + n + 1];
            if ((a0 & a1 & a2 & b0 & b1 & b2 & c0 & c1 & c2) == Deep) return false;
            // a parabola over every three cells: no facets
            float u = Math.Max(0f, Math.Min(1f, x - i)), v = Math.Max(0f, Math.Min(1f, z - j));
            float u0 = 0.5f * (1f - u) * (1f - u), u2 = 0.5f * u * u, u1 = 1f - u0 - u2;
            float v0 = 0.5f * (1f - v) * (1f - v), v2 = 0.5f * v * v, v1 = 1f - v0 - v2;
            float a = a0 * u0 + a1 * u1 + a2 * u2, b = b0 * u0 + b1 * u1 + b2 * u2, c = c0 * u0 + c1 * u1 + c2 * u2;
            depth = (a * v0 + b * v1 + c * v2) * Unit;
            north = ((b - a) * (1f - v) + (c - b) * v) * Unit;
            float w = a0 * v0 + b0 * v1 + c0 * v2, m = a1 * v0 + b1 * v1 + c1 * v2, e = a2 * v0 + b2 * v1 + c2 * v2;
            east = ((m - w) * (1f - u) + (e - m) * u) * Unit;
            return true;
        }
    }
}
