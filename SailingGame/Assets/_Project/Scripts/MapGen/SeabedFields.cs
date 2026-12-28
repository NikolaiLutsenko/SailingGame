using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>What the career's seabed is computed with (#362): smooth noise of a given size, blurs, shortest ways
    /// over a grid, distances to a line. Row-major square grids: row i is y, column j is x.</summary>
    static class SeabedFields
    {
        public static float Step(float a, float b, float x)
        {
            float t = Clamp((x - a) / (b - a), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        public static float Clamp(float x, float a, float b) => x < a ? a : x > b ? b : x;
        public static float Exp(float x) => (float)Math.Exp(x);
        public static float Hypot(float x, float y) => (float)Math.Sqrt(x * x + y * y);

        /// <summary>Straight lines through the points, flat beyond them.</summary>
        public static float Interp(float x, float[] xs, float[] ys)
        {
            if (x <= xs[0]) return ys[0];
            for (int k = 1; k < xs.Length; k++)
                if (x <= xs[k]) return ys[k - 1] + (ys[k] - ys[k - 1]) * (x - xs[k - 1]) / (xs[k] - xs[k - 1]);
            return ys[ys.Length - 1];
        }

        public static void Rows(int n, Action<int> row) => Parallel.For(0, n, MapThreads.Options, row);

        public static float Normal(ref MapRandom r)
        {
            double u = 1.0 - r.NextFloat() * 0.99999994, v = r.NextFloat() * 2.0 * Math.PI;
            return (float)(Math.Sqrt(-2.0 * Math.Log(u)) * Math.Cos(v));
        }

        // ---------------------------------------------------------------- noise

        const int Full = 2048;                             // the noise is made on a larger torus: its edges do not meet

        /// <summary>Smooth noise of deviation 1 whose largest features are about <paramref name="wave"/> km:
        /// white noise with a falling spectrum. A long wave has next to nothing small in it, so it is made on a coarser
        /// grid of the same span and drawn out smoothly.</summary>
        public static float[] Noise(ulong seed, int n, float cell, float wave, float beta = 1.9f)
        {
            int k = wave >= 160f * cell ? 4 : wave >= 80f * cell ? 2 : 1, f = Full / k;
            while (f / 2 >= n / k + 4) f /= 2;             // a coarse map needs no larger torus than twice itself
            var re = new float[f * f];
            var im = new float[f * f];
            float span = f * k * cell, power = -(beta + 1f) * 0.5f;
            var rng = new MapRandom(seed);
            var fall = new double[f / 2 + 1];              // the spectrum, the same to both sides of 0
            for (int i = 0; i < f; i++)
            {
                float fy = (i <= f / 2 ? i : i - f) / span;
                for (int j = 0; j <= f / 2; j++)
                {
                    float fx = j / span;
                    fall[j] = Math.Pow(1.0 + (fx * fx + fy * fy) * wave * wave, power);
                }
                for (int j = 0; j < f; j++)
                {
                    double u = 1.0 - rng.NextFloat() * 0.99999994, v = rng.NextFloat() * 2.0 * Math.PI;
                    double s = Math.Sqrt(-2.0 * Math.Log(u)) * fall[j <= f / 2 ? j : f - j];
                    re[i * f + j] = (float)(s * Math.Cos(v)); im[i * f + j] = (float)(s * Math.Sin(v));
                }
            }
            re[0] = im[0] = 0f;
            Transform(re, im, f, n / k + 2);
            var z = k == 1 ? Crop(re, f, n) : Draw(re, f, n, k);
            double sum = 0, squares = 0;
            for (int c = 0; c < z.Length; c++) { sum += z[c]; squares += (double)z[c] * z[c]; }
            double mean = sum / z.Length;
            // the mean of a large noise over the map is a part of it; only its scale is set
            float scale = (float)(1.0 / Math.Sqrt(Math.Max(1e-30, squares / z.Length - mean * mean)));
            for (int c = 0; c < z.Length; c++) z[c] = (float)(z[c] - mean) * scale;
            return z;
        }

        static float[] Crop(float[] src, int f, int n)
        {
            var z = new float[n * n];
            for (int i = 0; i < n; i++) Array.Copy(src, i * f, z, i * n, n);
            return z;
        }

        /// <summary>The first n / k rows and columns of a torus drawn out k times by a cubic curve: no facets on slopes.</summary>
        static float[] Draw(float[] src, int f, int n, int k)
        {
            var w = new float[k * 4];
            for (int q = 0; q < k; q++)
            {
                float t = q / (float)k, t2 = t * t, t3 = t2 * t;
                w[q * 4] = 0.5f * (-t3 + 2f * t2 - t); w[q * 4 + 1] = 0.5f * (3f * t3 - 5f * t2 + 2f);
                w[q * 4 + 2] = 0.5f * (-3f * t3 + 4f * t2 + t); w[q * 4 + 3] = 0.5f * (t3 - t2);
            }
            int rows = n / k + 3;                          // one before the first and two after the last
            var mid = new float[rows * n];
            for (int i = 0; i < rows; i++)
            {
                int row = (i - 1 + f) % f * f;
                for (int j = 0; j < n; j++)
                {
                    int c = j / k, q = j % k * 4;
                    mid[i * n + j] = src[row + (c - 1 + f) % f] * w[q] + src[row + c] * w[q + 1] + src[row + (c + 1) % f] * w[q + 2] + src[row + (c + 2) % f] * w[q + 3];
                }
            }
            var z = new float[n * n];
            for (int i = 0; i < n; i++)
            {
                int a = i / k * n, q = i % k * 4;
                for (int j = 0; j < n; j++) z[i * n + j] = mid[a + j] * w[q] + mid[a + n + j] * w[q + 1] + mid[a + 2 * n + j] * w[q + 2] + mid[a + 3 * n + j] * w[q + 3];
            }
            return z;
        }

        static readonly float[] cos = Table(true), sin = Table(false);

        static float[] Table(bool c)
        {
            var t = new float[Full / 2];
            for (int k = 0; k < t.Length; k++) { double a = 2.0 * Math.PI * k / Full; t[k] = (float)(c ? Math.Cos(a) : Math.Sin(a)); }
            return t;
        }

        /// <summary>The inverse Fourier transform of a square f × f, in place, without the scale: right in
        /// the first <paramref name="cols"/> columns and the last, the others are not asked for.</summary>
        static void Transform(float[] re, float[] im, int f, int cols)
        {
            for (int i = 0; i < f; i++) Line(re, im, i * f, f);
            const int block = 16;
            var br = new float[f * block];
            var bi = new float[f * block];
            for (int j0 = 0; j0 < f; j0 += block)
            {
                if (j0 >= cols && j0 + block < f) continue;
                for (int i = 0; i < f; i++)
                    for (int q = 0; q < block; q++) { br[q * f + i] = re[i * f + j0 + q]; bi[q * f + i] = im[i * f + j0 + q]; }
                for (int q = 0; q < block; q++) Line(br, bi, q * f, f);
                for (int i = 0; i < f; i++)
                    for (int q = 0; q < block; q++) { re[i * f + j0 + q] = br[q * f + i]; im[i * f + j0 + q] = bi[q * f + i]; }
            }
        }

        static void Line(float[] re, float[] im, int o, int f)
        {
            float[] cos = SeabedFields.cos, sin = SeabedFields.sin;   // Mono reads statics slowly
            for (int i = 1, j = 0; i < f; i++)
            {
                int bit = f >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    float t = re[o + i]; re[o + i] = re[o + j]; re[o + j] = t;
                    t = im[o + i]; im[o + i] = im[o + j]; im[o + j] = t;
                }
            }
            for (int len = 2; len <= f; len <<= 1)
            {
                int half = len >> 1, step = Full / len;
                for (int i = o; i < o + f; i += len)
                    for (int k = 0, w = 0; k < half; k++, w += step)
                    {
                        int a = i + k, b = a + half;
                        float xr = re[b] * cos[w] - im[b] * sin[w], xi = re[b] * sin[w] + im[b] * cos[w];
                        re[b] = re[a] - xr; im[b] = im[a] - xi;
                        re[a] += xr; im[a] += xi;
                    }
            }
        }

        // ---------------------------------------------------------------- blurs and sizes

        public static float[] Blur(float[] src, int h, int w, float sigma)
        {
            int r = (int)(4f * sigma + 0.5f);
            var g = new float[r + 1];
            float sum = 0f;
            for (int k = 0; k <= r; k++) { g[k] = Exp(-0.5f * k * k / (sigma * sigma)); sum += k == 0 ? g[k] : 2f * g[k]; }
            for (int k = 0; k <= r; k++) g[k] /= sum;
            var mid = new float[h * w];
            var dst = new float[h * w];
            Rows(h, i =>
            {
                for (int j = 0; j < w; j++)
                {
                    float s = src[i * w + j] * g[0];
                    for (int k = 1; k <= r; k++) s += g[k] * (src[i * w + Math.Max(0, j - k)] + src[i * w + Math.Min(w - 1, j + k)]);
                    mid[i * w + j] = s;
                }
            });
            Rows(h, i =>
            {
                for (int j = 0; j < w; j++) dst[i * w + j] = mid[i * w + j] * g[0];
                for (int k = 1; k <= r; k++)
                {
                    int a = Math.Max(0, i - k) * w, b = Math.Min(h - 1, i + k) * w, o = i * w;
                    for (int j = 0; j < w; j++) dst[o + j] += g[k] * (mid[a + j] + mid[b + j]);
                }
            });
            return dst;
        }

        /// <summary>The largest value within r cells each way (a square).</summary>
        public static float[] Largest(float[] src, int n, int r)
        {
            var mid = new float[n * n];
            var dst = new float[n * n];
            Rows(n, i =>
            {
                for (int j = 0; j < n; j++)
                {
                    float m = float.MinValue;
                    for (int q = Math.Max(0, j - r); q <= Math.Min(n - 1, j + r); q++) m = Math.Max(m, src[i * n + q]);
                    mid[i * n + j] = m;
                }
            });
            Rows(n, i =>
            {
                for (int j = 0; j < n; j++)
                {
                    float m = float.MinValue;
                    for (int q = Math.Max(0, i - r); q <= Math.Min(n - 1, i + r); q++) m = Math.Max(m, mid[q * n + j]);
                    dst[i * n + j] = m;
                }
            });
            return dst;
        }

        /// <summary>Every k-th cell of the first rows.</summary>
        public static float[] Thin(float[] src, int n, int k, int rows)
        {
            int w = n / k;
            var dst = new float[rows * w];
            for (int i = 0; i < rows; i++) for (int j = 0; j < w; j++) dst[i * w + j] = src[i * k * n + j * k];
            return dst;
        }

        /// <summary>k times finer, straight between the cells.</summary>
        public static float[] Finer(float[] src, int h, int w, int k)
        {
            int H = h * k, W = w * k;
            var dst = new float[H * W];
            Rows(H, i =>
            {
                float y = Clamp(i / (float)k, 0f, h - 1);
                int a = (int)y, b = Math.Min(h - 1, a + 1);
                y -= a;
                for (int j = 0; j < W; j++)
                {
                    float x = Clamp(j / (float)k, 0f, w - 1);
                    int c = (int)x, d = Math.Min(w - 1, c + 1);
                    x -= c;
                    dst[i * W + j] = (src[a * w + c] * (1f - x) + src[a * w + d] * x) * (1f - y) + (src[b * w + c] * (1f - x) + src[b * w + d] * x) * y;
                }
            });
            return dst;
        }

        /// <summary>Distance to the nearest true cell, in cells.</summary>
        public static float[] Away(bool[] site, int n)
        {
            var d = new float[n * n];
            DistanceField.Compute(site, n, d, new int[n * n]);
            return d;
        }

        /// <summary>Numbers the connected pieces from 1; returns their sizes in cells (index 0: the rest).</summary>
        public static int[] Label(bool[] on, int h, int w, bool diagonal, out int[] label)
        {
            label = new int[h * w];
            var size = new List<int> { 0 };
            var stack = new Stack<int>();
            for (int s = 0; s < on.Length; s++)
            {
                if (!on[s] || label[s] != 0) { if (!on[s]) size[0]++; continue; }
                int id = size.Count, count = 0;
                label[s] = id; stack.Push(s);
                while (stack.Count > 0)
                {
                    int k = stack.Pop(), i = k / w, j = k % w;
                    count++;
                    for (int di = -1; di <= 1; di++)
                        for (int dj = -1; dj <= 1; dj++)
                        {
                            if (di == 0 && dj == 0 || !diagonal && di != 0 && dj != 0) continue;
                            int a = i + di, b = j + dj;
                            if (a < 0 || b < 0 || a >= h || b >= w) continue;
                            int q = a * w + b;
                            if (on[q] && label[q] == 0) { label[q] = id; stack.Push(q); }
                        }
                }
                size.Add(count);
            }
            return size.ToArray();
        }

        // ---------------------------------------------------------------- shortest ways

        /// <summary>The cheapest way from every cell to the nearest start. An infinite cost shuts a cell.</summary>
        public sealed class Ways
        {
            public float[] far;
            /// <summary>The next cell towards the start; −1: a start itself, or no way.</summary>
            public int[] next;
            /// <summary>Cells reached, the nearest first.</summary>
            public List<int> order = new List<int>();

            public Ways(float[] cost, int h, int w, IEnumerable<int> starts)
            {
                float[] far = this.far = new float[h * w]; int[] next = this.next = new int[h * w];
                for (int k = 0; k < far.Length; k++) { far[k] = float.PositiveInfinity; next[k] = -1; }
                var heap = new Heap(4096);
                foreach (int s in starts) { far[s] = 0f; heap.Push(s, 0f); }
                var done = new bool[h * w];
                while (heap.Pop(out int k, out float d))
                {
                    if (done[k]) continue;
                    done[k] = true; order.Add(k);
                    int i = k / w, j = k % w;
                    int up = i > 0 ? -1 : 0, down = i < h - 1 ? 1 : 0, left = j > 0 ? -1 : 0, right = j < w - 1 ? 1 : 0;
                    float own = cost[k];
                    for (int di = up; di <= down; di++)
                        for (int dj = left, q = k + di * w + left; dj <= right; dj++, q++)
                        {
                            if (done[q]) continue;
                            float e = d + (own + cost[q]) * (di != 0 && dj != 0 ? 1.414f : 1f);
                            if (e < far[q]) { far[q] = e; next[q] = k; heap.Push(q, e); }
                        }
                }
            }
        }

        sealed class Heap
        {
            int[] item; float[] key; int count;
            public Heap(int n) { item = new int[n]; key = new float[n]; }

            public void Push(int k, float d)
            {
                if (count == item.Length) { Array.Resize(ref item, count * 2); Array.Resize(ref key, count * 2); }
                int i = count++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (key[p] < d || key[p] == d && item[p] <= k) break;
                    item[i] = item[p]; key[i] = key[p]; i = p;
                }
                item[i] = k; key[i] = d;
            }

            public bool Pop(out int k, out float d)
            {
                k = 0; d = 0f;
                if (count == 0) return false;
                k = item[0]; d = key[0];
                int last = item[--count]; float e = key[count];
                int i = 0;
                for (int c; (c = 2 * i + 1) < count; i = c)
                {
                    if (c + 1 < count && (key[c + 1] < key[c] || key[c + 1] == key[c] && item[c + 1] < item[c])) c++;
                    if (e < key[c] || e == key[c] && last <= item[c]) break;
                    item[i] = item[c]; key[i] = key[c];
                }
                item[i] = last; key[i] = e;
                return true;
            }
        }

        // ---------------------------------------------------------------- lines

        /// <summary>Distance to a polyline and the place along it, 0…1, in a window of the grid.</summary>
        public sealed class Near
        {
            public int i0, i1, j0, j1;
            public float[] s, t;
            public int Width => j1 - j0;

            /// <summary>Points in km; <paramref name="reach"/>: how far round the line the window goes, km.</summary>
            public Near(List<Pt> line, float reach, float cell, int rows, int cols)
            {
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                foreach (var p in line) { x0 = Math.Min(x0, p.x); x1 = Math.Max(x1, p.x); y0 = Math.Min(y0, p.y); y1 = Math.Max(y1, p.y); }
                i0 = (int)Clamp((y0 - reach) / cell, 0, rows); i1 = (int)Clamp((y1 + reach) / cell + 1, 0, rows);
                j0 = (int)Clamp((x0 - reach) / cell, 0, cols); j1 = (int)Clamp((x1 + reach) / cell + 1, 0, cols);
                int w = Width, n = line.Count - 1;
                s = new float[(i1 - i0) * w]; t = new float[(i1 - i0) * w];
                Parallel.For(i0, i1, MapThreads.Options, i =>
                {
                    for (int j = j0; j < j1; j++)
                    {
                        float x = j * cell, y = i * cell, best = float.MaxValue, at = 0f;
                        for (int k = 0; k < n; k++)
                        {
                            Pt a = line[k], b = line[k + 1];
                            float ex = b.x - a.x, ey = b.y - a.y;
                            float q = Clamp(((x - a.x) * ex + (y - a.y) * ey) / (ex * ex + ey * ey + 1e-9f), 0f, 1f);
                            float dx = x - a.x - q * ex, dy = y - a.y - q * ey, d = dx * dx + dy * dy;
                            if (d < best) { best = d; at = (k + q) / n; }
                        }
                        s[(i - i0) * w + j - j0] = (float)Math.Sqrt(best); t[(i - i0) * w + j - j0] = at;
                    }
                });
            }

            /// <summary>For every cell of the window: its index in the whole grid, the distance, the place along.</summary>
            public void Each(int cols, Action<int, float, float> cell)
            {
                int w = Width;
                Parallel.For(i0, i1, MapThreads.Options, i =>
                {
                    for (int j = j0; j < j1; j++) cell(i * cols + j, s[(i - i0) * w + j - j0], t[(i - i0) * w + j - j0]);
                });
            }
        }

        public readonly struct Pt
        {
            public readonly float x, y;
            public Pt(float x, float y) { this.x = x; this.y = y; }
        }

        /// <summary>A line without its small turns; the ends stay.</summary>
        public static List<Pt> Smooth(List<Pt> line, int k)
        {
            if (line.Count < 5) return line;
            var g = new float[2 * k + 1];
            float sum = 0f;
            for (int q = 0; q < g.Length; q++) sum += g[q] = 0.5f - 0.5f * (float)Math.Cos(2.0 * Math.PI * (q + 1) / (2 * k + 2));
            var to = new List<Pt> { line[0] };
            for (int m = 0; m < line.Count; m++)
            {
                float x = 0f, y = 0f;
                for (int q = -k; q <= k; q++)
                {
                    var p = line[Math.Max(0, Math.Min(line.Count - 1, m + q))];
                    x += p.x * g[q + k]; y += p.y * g[q + k];
                }
                to.Add(new Pt(x / sum, y / sum));
            }
            to.Add(line[line.Count - 1]);
            return to;
        }
    }
}
