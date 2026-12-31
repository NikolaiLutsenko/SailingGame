using System;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>Square filters over a grid (#356), in two passes: along the rows, then down the columns, which are taken
    /// by strips row after row, as the grid lies in memory. In parallel; the result does not depend on the threads.</summary>
    public static class GridFilter
    {
        const int Strip = 64;   // columns a thread takes at once

        static void Strips(int res, Action<int, int> strip) =>
            Parallel.For(0, (res + Strip - 1) / Strip, MapThreads.Options, s => strip(s * Strip, Math.Min(res, (s + 1) * Strip)));

        /// <summary>Each cell becomes the highest (<paramref name="low"/>: the lowest) value within r cells. The cost does
        /// not grow with r: the window is two pieces of blocks of its own length, their running maxima known (van Herk).</summary>
        public static void Extreme(float[] a, int res, int r, bool low = false)
        {
            float sign = low ? -1f : 1f;
            int w = 2 * r + 1, len = (res + 2 * r + w - 1) / w * w;   // the line with r cells of nothing at both ends
            var tmp = Reuse.Take<float>(a.Length);
            Parallel.For(0, res, MapThreads.Options, () => (to: new float[len], from: new float[len]), (j, _, buf) =>
            {
                float[] to = buf.to, from = buf.from;
                int row = j * res - r;
                for (int p = 0; p < len; p++)
                {
                    float v = p >= r && p < res + r ? a[row + p] * sign : float.MinValue;
                    from[p] = v;
                    to[p] = p % w != 0 && to[p - 1] > v ? to[p - 1] : v;
                }
                for (int p = len - 2; p >= 0; p--)
                    if (p % w != w - 1 && from[p + 1] > from[p]) from[p] = from[p + 1];
                for (int i = 0; i < res; i++)
                {
                    float x = from[i], y = to[i + 2 * r];
                    tmp[row + r + i] = x > y ? x : y;
                }
                return buf;
            }, _ => { });
            Strips(res, (i0, i1) =>
            {
                int m = i1 - i0;
                float[] to = new float[len * m], from = new float[len * m];
                for (int p = 0; p < len; p++)
                {
                    int at = p * m;
                    bool inside = p >= r && p < res + r, first = p % w == 0;
                    int src = (p - r) * res + i0;
                    for (int i = 0; i < m; i++)
                    {
                        float v = inside ? tmp[src + i] : float.MinValue;
                        from[at + i] = v;
                        if (!first) { float b = to[at - m + i]; if (b > v) v = b; }
                        to[at + i] = v;
                    }
                }
                for (int p = len - 2; p >= 0; p--)
                {
                    if (p % w == w - 1) continue;
                    int at = p * m;
                    for (int i = 0; i < m; i++) { float b = from[at + m + i]; if (b > from[at + i]) from[at + i] = b; }
                }
                for (int j = 0; j < res; j++)
                {
                    int x = j * m, y = (j + 2 * r) * m, dst = j * res + i0;
                    for (int i = 0; i < m; i++) { float p = from[x + i], q = to[y + i]; a[dst + i] = (p > q ? p : q) * sign; }
                }
            });
            Reuse.Give(ref tmp);
        }

        /// <summary>The mean within r cells; past the grid's edge there is nothing.</summary>
        public static void Mean(float[] a, int res, int r)
        {
            var tmp = Reuse.Take<float>(a.Length);
            Parallel.For(0, res, MapThreads.Options, j =>
            {
                int b = j * res, cnt = 0;
                double sum = 0;
                for (int q = 0; q <= Math.Min(r, res - 1); q++) { sum += a[b + q]; cnt++; }
                for (int p = 0; p < res; p++)
                {
                    tmp[b + p] = (float)(sum / cnt);
                    int add = p + r + 1, rem = p - r;
                    if (add < res) { sum += a[b + add]; cnt++; }
                    if (rem >= 0) { sum -= a[b + rem]; cnt--; }
                }
            });
            Strips(res, (i0, i1) =>
            {
                int m = i1 - i0, cnt = 0;
                var sum = new double[m];
                for (int q = 0; q <= Math.Min(r, res - 1); q++) { Add(q, 1); cnt++; }
                for (int p = 0; p < res; p++)
                {
                    int dst = p * res + i0, add = p + r + 1, rem = p - r;
                    for (int i = 0; i < m; i++) a[dst + i] = (float)(sum[i] / cnt);
                    if (add < res) { Add(add, 1); cnt++; }
                    if (rem >= 0) { Add(rem, -1); cnt--; }
                }
                void Add(int row, int s)
                {
                    int src = row * res + i0;
                    if (s > 0) for (int i = 0; i < m; i++) sum[i] += tmp[src + i];
                    else for (int i = 0; i < m; i++) sum[i] -= tmp[src + i];
                }
            });
            Reuse.Give(ref tmp);
        }

        /// <summary>The mean within r cells; past the edge its cell goes on.</summary>
        public static void MeanHeld(float[] a, int res, int r)
        {
            var tmp = Reuse.Take<float>(a.Length);
            float inv = 1f / (2 * r + 1);
            Parallel.For(0, res, MapThreads.Options, j =>
            {
                int b = j * res;
                float acc = 0f;
                for (int q = -r; q <= r; q++) acc += a[b + Math.Min(res - 1, Math.Max(0, q))];
                for (int p = 0; p < res; p++)
                {
                    tmp[b + p] = acc * inv;
                    acc += a[b + Math.Min(res - 1, p + r + 1)] - a[b + Math.Max(0, p - r)];
                }
            });
            Strips(res, (i0, i1) =>
            {
                int m = i1 - i0;
                var acc = new float[m];
                for (int q = -r; q <= r; q++)
                {
                    int src = Math.Min(res - 1, Math.Max(0, q)) * res + i0;
                    for (int i = 0; i < m; i++) acc[i] += tmp[src + i];
                }
                for (int p = 0; p < res; p++)
                {
                    int dst = p * res + i0, add = Math.Min(res - 1, p + r + 1) * res + i0, rem = Math.Max(0, p - r) * res + i0;
                    for (int i = 0; i < m; i++)
                    {
                        a[dst + i] = acc[i] * inv;
                        acc[i] += tmp[add + i] - tmp[rem + i];
                    }
                }
            });
            Reuse.Give(ref tmp);
        }
    }
}
