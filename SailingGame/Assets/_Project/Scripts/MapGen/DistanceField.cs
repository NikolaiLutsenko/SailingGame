using System;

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

        /// <param name="site">true for site cells (distance 0)</param>
        /// <param name="dist">out: distance to the nearest site, in cells</param>
        /// <param name="nearest">out: index of the nearest site, −1 if there are no sites</param>
        public static void Compute(bool[] site, int res, float[] dist, int[] nearest)
        {
            int n = res * res;
            var colD = new double[n];
            var colRow = new int[n];
            var f = new double[res];
            var d = new double[res];
            var arg = new int[res];
            var v = new int[res];
            var z = new double[res + 1];

            // pass 1: along each column (fixed i, varying j)
            for (int i = 0; i < res; i++)
            {
                for (int j = 0; j < res; j++) f[j] = site[j * res + i] ? 0.0 : Inf;
                Transform1D(f, res, d, arg, v, z);
                for (int j = 0; j < res; j++)
                {
                    colD[j * res + i] = d[j];
                    colRow[j * res + i] = arg[j];
                }
            }

            // pass 2: along each row, on top of the column result
            for (int j = 0; j < res; j++)
            {
                int row = j * res;
                for (int i = 0; i < res; i++) f[i] = colD[row + i];
                Transform1D(f, res, d, arg, v, z);
                for (int i = 0; i < res; i++)
                {
                    int c = arg[i];
                    if (d[i] >= Inf * 0.5)
                    {
                        dist[row + i] = float.MaxValue;
                        nearest[row + i] = -1;
                        continue;
                    }
                    dist[row + i] = (float)Math.Sqrt(d[i]);
                    nearest[row + i] = colRow[row + c] * res + c;
                }
            }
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
