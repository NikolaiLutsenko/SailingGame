using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>The career world's coasts on a square raster, row 0 = south (M22.7): for the painter and the routes.</summary>
    static class WorldRaster
    {
        /// <summary>The coasts of every island, then the mainland's.</summary>
        public static IEnumerable<float[][]> Lands(WorldData w)
        {
            foreach (var i in w.islands) yield return i.outline;
            yield return Mainland(w);
        }

        /// <summary>The mainland with its islets and the water inside it.</summary>
        public static float[][] Mainland(WorldData w)
        {
            int more = w.shores?.Length ?? 0;
            var all = new float[more + 1][];
            all[0] = w.mainland;
            for (int k = 0; k < more; k++) all[k + 1] = w.shores[k];
            return all;
        }

        /// <summary>Marks the cells whose middle is on the land inside these rings (even-odd: lakes and lagoons stay water).</summary>
        public static void Fill(float[][] rings, float size, int res, byte[] cells, byte value, int left = 0, int bottom = 0, int width = 0)
        {
            if (width == 0) width = res;
            int right = left + width, top = bottom + width;
            var cross = new Dictionary<int, List<float>>();
            float k = res / size, half = res * 0.5f - 0.5f;
            foreach (var r in rings)
                for (int a = 0; a < r.Length; a += 2)
                {
                    int b = a + 2 < r.Length ? a + 2 : 0;
                    float x0 = r[a] * k + half, y0 = r[a + 1] * k + half, x1 = r[b] * k + half, y1 = r[b + 1] * k + half;
                    if (y0 > y1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }
                    for (int y = Math.Max(bottom, (int)Math.Ceiling(y0)); y < y1 && y < top; y++)
                    {
                        if (!cross.TryGetValue(y, out var l)) cross[y] = l = new List<float>();
                        l.Add(x0 + (x1 - x0) * (y - y0) / (y1 - y0));
                    }
                }
            foreach (var row in cross)
            {
                var l = row.Value;
                l.Sort();
                for (int q = 0; q + 1 < l.Count; q += 2)
                    for (int x = Math.Max(left, (int)Math.Ceiling(l[q])); x <= l[q + 1] && x < right; x++) cells[(row.Key - bottom) * width + x - left] = value;
            }
        }

        /// <summary>Every cell a segment passes through, in raster units (a cell is 1 × 1), with the length inside it;
        /// stops when <paramref name="visit"/> returns false. Cells off the raster are passed as they are.</summary>
        public static bool Walk(double x0, double y0, double x1, double y1, Func<int, int, double, bool> visit)
        {
            int x = (int)Math.Floor(x0), y = (int)Math.Floor(y0), ex = (int)Math.Floor(x1), ey = (int)Math.Floor(y1);
            double dx = x1 - x0, dy = y1 - y0, length = Math.Sqrt(dx * dx + dy * dy);
            int sx = dx > 0 ? 1 : -1, sy = dy > 0 ? 1 : -1;
            double stepX = dx != 0 ? Math.Abs(1 / dx) : double.MaxValue, stepY = dy != 0 ? Math.Abs(1 / dy) : double.MaxValue;
            double nextX = dx != 0 ? (dx > 0 ? x + 1 - x0 : x0 - x) * stepX : double.MaxValue;
            double nextY = dy != 0 ? (dy > 0 ? y + 1 - y0 : y0 - y) * stepY : double.MaxValue;
            double t = 0;
            for (int left = Math.Abs(ex - x) + Math.Abs(ey - y); ; left--)
            {
                double to = left <= 0 ? 1 : Math.Min(1, Math.Min(nextX, nextY));
                if (!visit(x, y, Math.Max(0, to - t) * length)) return false;
                if (left <= 0) return true;
                t = to;
                if (nextX < nextY) { x += sx; nextX += stepX; } else { y += sy; nextY += stepY; }
            }
        }
    }
}
