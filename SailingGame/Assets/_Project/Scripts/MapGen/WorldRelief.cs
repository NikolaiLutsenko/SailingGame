using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The islands for the career's paper map (MECHANICS.md M22.7, #327): land, heights, depths and woods by their passports,
    /// without erosion, right on the pixels of a sheet n × n — a sheet half as large takes them halved. Pure C#, any thread.
    /// </summary>
    static class WorldRelief
    {
        const float Shore = 900f;      // water kept round an island, m: its shoals
        const int Align = 16;          // px: a patch can be halved four times
        const float FarSea = 1000f;    // the mask where no coast is near
        const float Eroded = 0.8f;     // as FarLand: what erosion leaves of a mountain's height
        const float AtollIslet = 40000f;

        /// <summary>One island's square of the sheet; row 0 = south.</summary>
        public sealed class Patch
        {
            public int x0, y0, res;
            /// <summary>Share of land, 0…1; its height, m, 0 at sea; its woods, 0…1; the sea's height, m, 0 on land.</summary>
            public float[] land, high, wood, deep;

            /// <summary>Keep the part a tile can draw, plus the samples its blur reads.</summary>
            public Patch Window(int left, int bottom, int right, int top, int halo)
            {
                int x = Math.Max(0, left - x0 - halo), y = Math.Max(0, bottom - y0 - halo);
                int side = Math.Min(res, Math.Max(Math.Min(res, right - x0 + halo) - x, Math.Min(res, top - y0 + halo) - y));
                if (side == res) return this;
                x = Math.Min(x, res - side);
                y = Math.Min(y, res - side);
                return new Patch { x0 = x0 + x, y0 = y0 + y, res = side, land = Copy(land), high = Copy(high), wood = Copy(wood), deep = Copy(deep) };

                float[] Copy(float[] values)
                {
                    var result = new float[side * side];
                    for (int row = 0; row < side; row++)
                        Array.Copy(values, (row + y) * res + x, result, row * side, side);
                    return result;
                }
            }

            /// <summary>The same for a sheet half as large.</summary>
            public Patch Half() => new Patch { x0 = x0 / 2, y0 = y0 / 2, res = res / 2, land = Half(land), high = Half(high), wood = Half(wood), deep = Half(deep) };

            /// <summary>The same for a sheet twice as large.</summary>
            public Patch Twice() => new Patch { x0 = x0 * 2, y0 = y0 * 2, res = res * 2, land = Twice(land), high = Twice(high), wood = Twice(wood), deep = Twice(deep) };

            float[] Half(float[] a)
            {
                int m = res / 2;
                var to = new float[m * m];
                for (int j = 0; j < m; j++)
                    for (int i = 0; i < m; i++)
                    {
                        int q = 2 * j * res + 2 * i;
                        to[j * m + i] = (a[q] + a[q + 1] + a[q + res] + a[q + res + 1]) * 0.25f;
                    }
                return to;
            }

            float[] Twice(float[] a)
            {
                int m = res * 2, last = res - 1;
                var to = new float[m * m];
                for (int j = 0; j < m; j++)
                {
                    int v = j >> 1, near = v * res, far = Math.Max(0, Math.Min(last, (j & 1) == 0 ? v - 1 : v + 1)) * res;
                    for (int i = 0; i < m; i++)
                    {
                        int u = i >> 1, w = Math.Max(0, Math.Min(last, (i & 1) == 0 ? u - 1 : u + 1));
                        to[j * m + i] = 0.5625f * a[near + u] + 0.1875f * (a[near + w] + a[far + u]) + 0.0625f * a[far + w];
                    }
                }
                return to;
            }
        }

        /// <summary>Every island of the world for a sheet <paramref name="n"/> × n.</summary>
        public static Patch[] Raise(WorldData w, int n)
        {
            var s = new WorldSettings().terrain;
            // the large ones first: the last to be done are small
            var order = new int[w.islands.Count];
            var size = new float[order.Length];
            for (int i = 0; i < order.Length; i++) { order[i] = i; size[i] = -w.islands[i].radius; }
            Array.Sort(size, order);
            var all = new Patch[order.Length];
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(order, true), MapThreads.Options, i =>
            {
                var source = new Source(w.islands[i], s);
                all[i] = source.Raise(w.size, n, source.Area(w.size, n));
            });
            return all;
        }

        public sealed class Source
        {
            readonly IslandPassport p;
            readonly Island isl;
            readonly MapGenSettings settings;

            public Source(IslandPassport passport, MapGenSettings settings)
            {
                p = passport;
                isl = p.CreateIsland();
                this.settings = settings;
            }

            public (int x, int y, int side) Area(float size, int n)
            {
                float cell = size / n, reach = isl.BoundRadius * settings.worldScale + Shore;
                int x = Floor((p.x - reach) / cell + n * 0.5f), y = Floor((p.z - reach) / cell + n * 0.5f);
                return (x, y, ((int)Math.Ceiling(2f * reach / cell) / Align + 2) * Align);
            }

            public Patch Raise(float size, int n, (int x, int y, int side) area) => WorldRelief.Raise(p, isl, size, n, settings, area);
        }

        static Patch Raise(IslandPassport p, Island isl, float size, int n, MapGenSettings s, (int x, int y, int side) area)
        {
            float k = s.worldScale, cell = size / n;
            var (x0, y0, res) = area;
            int count = res * res;
            float ox = (x0 + 0.5f - n * 0.5f) * cell - p.x, oz = (y0 + 0.5f - n * 0.5f) * cell - p.z;   // the first pixel's middle from the island's
            var mask = new float[count];
            var cliff = new float[count];
            Parallel.For(0, res, MapThreads.Options, j =>
            {
                for (int i = 0; i < res; i++)
                {
                    int q = j * res + i;
                    float x = (ox + i * cell) / k, z = (oz + j * cell) / k;
                    // (the land needs its cliffs everywhere, the sea only as far as their blur below reaches)
                    bool sea = i == 0 || j == 0 || i == res - 1 || j == res - 1 || isl.Surely(x, z, (3f * cell + 250f) / k) < 0;
                    mask[q] = sea ? -FarSea : isl.LandMask(x, z, out cliff[q]);
                }
            });
            bool atoll = p.type == IslandArchetype.Atoll;
            IslandOutline.DropSmallLand(mask, res, (atoll ? AtollIslet : s.minIslandArea * k * k) / (cell * cell));   // as the outline

            cliff = Blur(cliff, res, Math.Max(0.8f, 80f / cell));   // else a shoal ends in a cut where another piece of the coast is nearest

            var land = new bool[count];
            var water = new bool[count];
            for (int q = 0; q < count; q++) { land[q] = mask[q] >= 0f; water[q] = !land[q]; }
            var off = new float[count];
            var near = new int[count];
            var inland = new float[count];
            DistanceField.Compute(land, res, off, near);
            DistanceField.Compute(water, res, inland, new int[count]);
            float most = 0f;
            for (int q = 0; q < count; q++) most = Math.Max(most, land[q] ? inland[q] * cell / k : 0f);

            var to = new Patch { x0 = x0, y0 = y0, res = res, land = new float[count], high = new float[count], wood = new float[count], deep = new float[count] };
            Parallel.For(0, res, MapThreads.Options, j =>
            {
                for (int i = 0; i < res; i++)
                {
                    int q = j * res + i;
                    float x = (ox + i * cell) / k, z = (oz + j * cell) / k;
                    // (off: an islet that was sunk must not show its rim)
                    to.land[q] = atoll ? (land[q] ? 1f : 0f) : off[q] > 1.5f ? 0f : MapMath.Saturate(0.5f + mask[q] * k / cell);
                    if (land[q])
                    {
                        float v = k * isl.LandHeight(x, z, Math.Max(0f, (inland[q] - 0.5f) * cell / k), most, cliff[q]);
                        if (v > s.peakKnee) v = s.peakKnee + (v - s.peakKnee) * s.peakSoften;
                        if (v > 60f) v = 60f + (v - 60f) * Eroded;
                        to.high[q] = Math.Max(0f, v);
                        float veg = 0.5f + 0.5f * Noise2D.Fbm(p.seed, (p.x + x * k) / 260f, (p.z + z * k) / 260f, 3);   // as FarLand
                        to.wood[q] = (1f - MapMath.Smoothstep(isl.forest - 0.05f, isl.forest + 0.05f, veg)) * MapMath.Smoothstep(3f, 9f, v);
                    }
                    else to.deep[q] = near[q] < 0 ? -60f : Depth(isl, atoll, x, z, off[q] * cell / k, cliff[near[q]]);
                }
            });
            return to;
        }

        /// <summary>The sea's floor off a coast: the shelf, the reef on it, an atoll's rim.</summary>
        static float Depth(Island isl, bool atoll, float x, float z, float off, float cliff)
        {
            isl.Shelf(cliff, out float width, out float depth, out float drop, out float curve);
            float v = Island.SeaFloor(off, width, depth, drop, curve);
            if (isl.reefWidth > 0f && isl.reefCrest > 0f)
            {
                float on = 1f - MapMath.Saturate((Math.Abs(off - isl.reefDist) - isl.reefWidth * 0.5f) / 10f);
                on *= isl.ReefArc((float)Math.Atan2(z, x)) * (1f - cliff);
                v = Math.Max(v, v + (-isl.reefCrest - v) * on);
            }
            return atoll ? Math.Max(v, isl.Submerged(x, z)) : v;
        }

        static int Floor(float px) => (int)Math.Floor(px / Align) * Align;

        /// <summary>A soft copy, by a bell <paramref name="sigma"/> px wide.</summary>
        public static float[] Blur(float[] a, int res, float sigma)
        {
            int r = (int)Math.Ceiling(sigma * 2.5f);
            var bell = new float[r + 1];
            float sum = 0f;
            for (int i = 0; i <= r; i++) { bell[i] = (float)Math.Exp(-i * i / (2f * sigma * sigma)); sum += i == 0 ? bell[i] : 2f * bell[i]; }
            for (int i = 0; i <= r; i++) bell[i] /= sum;
            var mid = new float[a.Length];
            var to = new float[a.Length];
            for (int j = 0; j < res; j++)
            {
                int row = j * res;
                for (int i = 0; i < res; i++)
                {
                    float v = a[row + i] * bell[0];
                    if (i >= r && i < res - r) for (int d = 1; d <= r; d++) v += (a[row + i - d] + a[row + i + d]) * bell[d];
                    else for (int d = 1; d <= r; d++) v += (a[row + Math.Max(0, i - d)] + a[row + Math.Min(res - 1, i + d)]) * bell[d];
                    mid[row + i] = v;
                }
            }
            for (int j = 0; j < res; j++)
            {
                int row = j * res;
                for (int i = 0; i < res; i++) to[row + i] = mid[row + i] * bell[0];
                for (int d = 1; d <= r; d++)
                {
                    int up = Math.Max(0, j - d) * res, down = Math.Min(res - 1, j + d) * res;
                    float b = bell[d];
                    for (int i = 0; i < res; i++) to[row + i] += (mid[up + i] + mid[down + i]) * b;
                }
            }
            return to;
        }
    }
}
