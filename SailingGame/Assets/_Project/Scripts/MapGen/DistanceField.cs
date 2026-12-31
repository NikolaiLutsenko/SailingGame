using System;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Exact Euclidean distance transform on a square grid (Felzenszwalb &amp; Huttenlocher, separable, linear time),
    /// which also reports the nearest site of every cell. Used to build the sea floor from the distance to the
    /// nearest coast and that coast's type.
    /// </summary>
    public static class DistanceField
    {
        const double Inf = 1e20;

        /// <summary>The distances alone.</summary>
        public static void Compute(bool[] site, int res, float[] dist)
        {
            var nearest = Reuse.Take<int>(res * res);
            Compute(site, res, dist, nearest);
            Reuse.Give(ref nearest);
        }

        /// <param name="site">true for site cells (distance 0)</param>
        /// <param name="dist">out: distance to the nearest site, in cells</param>
        /// <param name="nearest">out: index of the nearest site, −1 if there are no sites</param>
        public static void Compute(bool[] site, int res, float[] dist, int[] nearest)
        {
            var colRow = Reuse.Take<int>(res * res);   // the nearest site in the cell's own column (of two as near the lower), −1: none

            // pass 1: the columns, swept row by row (the grid lies by rows in memory); in parallel by strips of columns
            const int Strip = 64;
            Parallel.For(0, (res + Strip - 1) / Strip, MapThreads.Options, s =>
            {
                int i0 = s * Strip, i1 = Math.Min(res, i0 + Strip);
                for (int i = i0; i < i1; i++) colRow[i] = site[i] ? 0 : -1;
                for (int j = 1; j < res; j++)
                    for (int k = j * res + i0, end = j * res + i1; k < end; k++) colRow[k] = site[k] ? j : colRow[k - res];
                var below = new int[i1 - i0];
                for (int i = 0; i < below.Length; i++) below[i] = -1;
                for (int j = res - 1; j >= 0; j--)
                    for (int i = 0, k = j * res + i0; i < below.Length; i++, k++)
                    {
                        int up = colRow[k];
                        if (up == j) { below[i] = j; continue; }
                        int down = below[i];
                        if (down >= 0 && (up < 0 || down - j < j - up)) colRow[k] = down;
                    }
            });

            // pass 2: along each row, on top of the column result; each row writes only its own cells
            Parallel.For(0, res, MapThreads.Options, () => new Line(res), (j, _, line) =>
            {
                double[] f = line.f, d = line.d; int[] arg = line.arg;
                int row = j * res;
                for (int i = 0; i < res; i++)
                {
                    int r = colRow[row + i];
                    f[i] = r >= 0 ? (double)(j - r) * (j - r) : Inf;
                }
                Transform1D(f, res, d, arg, line.v, line.z);
                for (int i = 0; i < res; i++)
                {
                    if (d[i] >= Inf * 0.5)
                    {
                        dist[row + i] = float.MaxValue;
                        nearest[row + i] = -1;
                        continue;
                    }
                    int c = arg[i];
                    dist[row + i] = (float)Math.Sqrt(d[i]);
                    nearest[row + i] = colRow[row + c] * res + c;
                }
                return line;
            }, _ => { });
            Reuse.Give(ref colRow);
        }

        /// <summary>One thread's scratch for a line of the grid.</summary>
        sealed class Line
        {
            public readonly double[] f, d, z;
            public readonly int[] arg, v;
            public Line(int n) { f = new double[n]; d = new double[n]; z = new double[n + 1]; arg = new int[n]; v = new int[n]; }
        }

        /// <summary>1D squared distance transform of f (lower envelope of parabolas), with the argmin.</summary>
        static void Transform1D(double[] f, int n, double[] d, int[] arg, int[] v, double[] z)
        {
            int k = 0;
            // start the envelope at the first finite sample; if none, everything is infinite
            int first = -1;
            for (int q = 0; q < n; q++) if (f[q] < Inf * 0.5) { first = q; break; }
            if (first < 0)
            {
                for (int q = 0; q < n; q++) { d[q] = Inf; arg[q] = 0; }
                return;
            }
            v[0] = first;
            z[0] = double.NegativeInfinity;
            z[1] = double.PositiveInfinity;
            for (int q = first + 1; q < n; q++)
            {
                if (f[q] >= Inf * 0.5) continue;
                double s = ((f[q] + (double)q * q) - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                while (s <= z[k])
                {
                    k--;
                    s = ((f[q] + (double)q * q) - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                }
                k++;
                v[k] = q;
                z[k] = s;
                z[k + 1] = double.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < n; q++)
            {
                while (z[k + 1] < q) k++;
                double dq = q - v[k];
                d[q] = dq * dq + f[v[k]];
                arg[q] = v[k];
            }
        }
    }
}
