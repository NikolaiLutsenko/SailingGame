using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The terrain's height at finer than the generator grid (MECHANICS.md M19.7, PLAN_TerrainAAA.md §8). The 6-unit grid,
    /// sampled bilinearly, made every rock a smooth cone or dome with a rock texture painted on (the user, 2026-12-09:
    /// "you are fixing with textures what is wrong with the meshes"). Here the grid is read with a cubic spline (no creases
    /// along the cell lines) and rocky ground gets detail the grid cannot hold, per geology: fractured blocks and ledges
    /// (all rock), knife ridges and gullies (basalt), pinnacles (karst limestone), strata steps (sandstone). The detail
    /// fades out below +1.5 units, so coasts, depths and the ships' grounding (MapData.Sample) stay as generated.
    /// Pure C#: runs on the map worker thread; the terrain heights and the plants on them use the same function.
    /// </summary>
    public sealed class TerrainDetail
    {
        readonly MapData m;
        readonly float[] rock;    // per grid corner: how rocky (0 soft ground … 1 cliff)
        readonly byte[] kind;     // geology per corner (RockRelief.Limestone/Basalt/Sandstone)
        readonly ulong seed;
        // tilted sandstone beds (v11, RockRelief.Strata) of the island nearest each corner: direction and tan(dip)
        readonly short[] near;
        readonly float[] stDx, stDz, stTan;

        public TerrainDetail(MapData map, byte[] rockKind)
        {
            m = map;
            kind = rockKind;
            seed = MapHash.Hash((ulong)(uint)map.seed, 0xDE7A11);
            int res = map.resolution;
            var h = map.height;
            var raw = new float[res * res];
            float cell = map.cellSize;
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    if (h[k] < 0.5f) continue;
                    float gx = (h[k + 1] - h[k - 1]) / (2f * cell), gz = (h[k + res] - h[k - res]) / (2f * cell);
                    float slope = (float)Math.Sqrt(gx * gx + gz * gz);
                    var b = (Biome)map.biome[k];
                    float r = b == Biome.Cliff ? 1f : b == Biome.Rock ? 0.75f : b == Biome.Sand ? 0f : 0.12f;
                    r = Math.Max(r, 0.9f * Smooth(0.45f, 1.1f, slope));   // any steep slope is rock showing through
                    raw[k] = r;
                }
            // the nearest island of each corner (as IslandFlora.RockKindMap) and its strata
            int ni = map.islands.Count;
            near = new short[res * res];
            stDx = new float[ni]; stDz = new float[ni]; stTan = new float[ni];
            for (int q = 0; q < ni; q++) RockRelief.Strata(map, q, out stDx[q], out stDz[q], out stTan[q]);
            bool anyTilt = false;
            foreach (float t in stTan) anyTilt |= t > 0f;
            if (anyTilt)
                for (int j = 0; j < res; j++)
                    for (int i = 0; i < res; i++)
                    {
                        int k = j * res + i;
                        if (h[k] < 0.5f) continue;
                        float x = map.WorldX(i), z = map.WorldZ(j), best = float.MaxValue;
                        for (int q = 0; q < ni; q++)
                        {
                            var isl = map.islands[q];
                            float ddx = x - isl.x, ddz = z - isl.z;
                            float d = (ddx * ddx + ddz * ddz) / Math.Max(1f, isl.radius * isl.radius);
                            if (d < best) { best = d; near[k] = (short)q; }
                        }
                    }
            // a little blur so the detail does not stop at cell edges
            rock = new float[res * res];
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    rock[k] = 0.4f * raw[k] + 0.15f * (raw[k - 1] + raw[k + 1] + raw[k - res] + raw[k + res]);
                }
        }

        static float Smooth(float a, float b, float x)
        {
            float t = Math.Max(0f, Math.Min(1f, (x - a) / (b - a)));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Height at a map point: the grid by cubic spline plus the rock detail.</summary>
        public float Height(float x, float z)
        {
            float lin = m.Sample(x, z);
            if (lin < -0.5f) return lin;   // all lengths here in metres: the map is scaled up (ArchipelagoGenerator.ScaleUp)   // the sea floor as generated
            float fx = (x - m.origin) / m.cellSize, fz = (z - m.origin) / m.cellSize;
            int res = m.resolution;
            fx = Math.Max(1f, Math.Min(res - 2.001f, fx));
            fz = Math.Max(1f, Math.Min(res - 2.001f, fz));
            int i = (int)fx, j = (int)fz;
            float tx = fx - i, tz = fz - j;
            float cub = Cubic(i, j, tx, tz);
            // the spline overshoots a little at steep breaks; near the waterline keep the generated coast
            float baseH = lin + (cub - lin) * Smooth(0.5f, 3f, lin);

            float r = Bilerp(rock, i, j, tx, tz, res);
            if (r < 0.02f) return baseH;
            int k = j * res + i;
            byte g = kind != null ? kind[k + (tx > 0.5f ? 1 : 0) + (tz > 0.5f ? res : 0)] : RockRelief.Limestone;
            float fade = Smooth(0.8f, 3f, lin);
            int nq = near[k];
            float tilt = g == RockRelief.Sandstone && nq < stTan.Length && stTan[nq] > 0f
                ? stTan[nq] * ((x - m.islands[nq].x) * stDx[nq] + (z - m.islands[nq].z) * stDz[nq]) : 0f;
            return baseH + fade * r * Detail(x, z, g, baseH, tilt, Smooth(0.75f, 1f, r));
        }

        float Detail(float x, float z, byte g, float h, float tilt, float wallShare)   // wallShare: rock 0.75 → 1, how much of a wall
        {
            // domain warp: no straight noise rows
            float wx = x + 10f * Noise2D.Simplex(seed + 11, x / 50f, z / 50f);
            float wz = z + 10f * Noise2D.Simplex(seed + 12, x / 50f, z / 50f);

            // fractured blocks: an irregular grid of slabs, each lifted or dropped, with steep steps between
            float blocks = Blocks(wx / 12f, wz / 12f) * 3f + Blocks(wx / 5f + 31f, wz / 5f) * 1f;   // m (the map is in metres here)
            float d;
            switch (g)
            {
                case RockRelief.Basalt:
                    // knife ridges and gullies ≈ 50 m apart, jointed blocks on them
                    d = 6f * (Noise2D.Ridged(seed + 1, wx / 30f, wz / 30f, 3) - 0.45f) + blocks;
                    break;
                case RockRelief.Sandstone:
                {
                    // strata: the slope as steps (≈ 3 units a bed) with blocky ledges
                    float n = 2.5f * Noise2D.Fbm(seed + 2, wx / 30f, wz / 30f, 3) + blocks;
                    // tilted beds (v11): the steps follow the dipping bed plane
                    float hh = h + n - tilt, step = tilt != 0f ? 7f : 5f;
                    float q = (float)Math.Floor(hh / step) * step, f = (hh - q) / step;
                    float terr = q + step * Smooth(0.6f, 0.95f, f);
                    d = n + (terr - hh) * (tilt != 0f ? 0.95f : 0.85f);
                    break;
                }
                default:
                {
                    // karst: pinnacles and fluted crests ≈ 25 m apart, sharp dissolution pits between
                    float p = Noise2D.Ridged(seed + 3, wx / 18f, wz / 18f, 3);
                    d = 6.5f * (p * p - 0.3f) + blocks * 0.8f;
                    break;
                }
            }
            // M19.15 (the user: rather than blocks set on a wall, "generate the terrain in that shape at once"): walls
            // get buttresses and gullies ≈ 35 m apart and broken ledges ≈ 12 m — on a steep face a height step is a step
            // out of the face, so the wall itself is broken rock, not a smooth slope with masses stuck on
            float wallRelief = 7f * (Noise2D.Ridged(seed + 5, wx / 35f, wz / 35f, 3) - 0.45f)
                             + 2.5f * Blocks(wx / 9f + 57f, wz / 9f - 13f);
            return d + wallRelief * wallShare;
        }

        /// <summary>Jittered cells, each a flat slab at its own height, with steep but not vertical edges between: −1…1.</summary>
        float Blocks(float x, float z)
        {
            int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
            float tx = x - ix, tz = z - iz;
            // sharpened interpolation: plateaus with steps
            tx = Sharp(tx); tz = Sharp(tz);
            float a = H(ix, iz), b = H(ix + 1, iz), c = H(ix, iz + 1), d = H(ix + 1, iz + 1);
            return (a + (b - a) * tx) * (1f - tz) + (c + (d - c) * tx) * tz;
        }

        static float Sharp(float t)
        {
            t = Math.Max(0f, Math.Min(1f, (t - 0.35f) / 0.3f));
            return t * t * (3f - 2f * t);
        }

        float H(int x, int z) => (MapHash.Hash(seed + 99, (ulong)(uint)x * 73856093UL ^ (ulong)(uint)z * 19349663UL) & 0xFFFF) / 32767.5f - 1f;

        float Cubic(int i, int j, float tx, float tz)
        {
            int res = m.resolution;
            var h = m.height;
            float Row(int jj)
            {
                int k = jj * res + i;
                return CR(h[k - 1], h[k], h[k + 1], h[Math.Min(k + 2, jj * res + res - 1)], tx);
            }
            int j0 = Math.Max(0, j - 1), j3 = Math.Min(res - 1, j + 2);
            return CR(Row(j0), Row(j), Row(j + 1), Row(j3), tz);
        }

        static float CR(float p0, float p1, float p2, float p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (3f * p1 - p0 - 3f * p2 + p3) * t3);
        }

        static float Bilerp(float[] a, int i, int j, float tx, float tz, int res)
        {
            int k = j * res + i;
            return (a[k] * (1f - tx) + a[k + 1] * tx) * (1f - tz) + (a[k + res] * (1f - tx) + a[k + res + 1] * tx) * tz;
        }
    }
}
