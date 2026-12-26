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
            float fade = Smooth(0.8f, 3f, lin);
            int nq = near[k];
            float Tilt(byte g) => g == RockRelief.Sandstone && nq < stTan.Length && stTan[nq] > 0f
                ? stTan[nq] * ((x - m.islands[nq].x) * stDx[nq] + (z - m.islands[nq].z) * stDz[nq]) : 0f;
            if (kind == null) return baseH + fade * r * Detail(x + m.noiseX, z + m.noiseZ, RockRelief.Limestone, baseH, 0f, r);
            // M19.17: the geology of the four corners, blended bilinearly where they differ — taking the nearest corner's
            // made the detail jump along the grid lines between two islands' rocks (straight steps 16 m apart)
            byte g00 = kind[k], g10 = kind[k + 1], g01 = kind[k + res], g11 = kind[k + res + 1];
            if (g00 == g10 && g00 == g01 && g00 == g11) return baseH + fade * r * Detail(x + m.noiseX, z + m.noiseZ, g00, baseH, Tilt(g00), r);
            float sum = 0f;
            for (byte g = 0; g <= 2; g++)
            {
                float w = (g00 == g ? (1f - tx) * (1f - tz) : 0f) + (g10 == g ? tx * (1f - tz) : 0f)
                        + (g01 == g ? (1f - tx) * tz : 0f) + (g11 == g ? tx * tz : 0f);
                if (w > 0.001f) sum += w * Detail(x + m.noiseX, z + m.noiseZ, g, baseH, Tilt(g), r);
            }
            return baseH + fade * r * sum;
        }

        /// <summary>
        /// How far (x, z) stands over the highest of eight points <paramref name="r"/> m round it (v18, GitHub #76): a
        /// pointed top or a needle of the rock detail when large, ≤ 0 on a slope, a ridge or a flat. Plants and stones
        /// are not put where it is over ≈ 0.6 r: a stone on a needle's tip stood on a point (IslandFlora). Only the rocky
        /// ground has needles (the grid's own are cut, ArchipelagoGenerator.Despike): elsewhere 0 at once, no samples.
        /// </summary>
        public float Peak(float x, float z, float r)
        {
            float fx = (x - m.origin) / m.cellSize, fz = (z - m.origin) / m.cellSize;
            int res = m.resolution;
            fx = Math.Max(1f, Math.Min(res - 2.001f, fx));
            fz = Math.Max(1f, Math.Min(res - 2.001f, fz));
            int i = (int)fx, j = (int)fz;
            if (Bilerp(rock, i, j, fx - i, fz - j, res) < 0.02f) return 0f;
            float y = Height(x, z), top = float.MinValue;
            for (int a = 0; a < 8; a++)
            {
                double ang = a * Math.PI / 4.0;
                top = Math.Max(top, Height(x + r * (float)Math.Cos(ang), z + r * (float)Math.Sin(ang)));
            }
            return y - top;
        }

        /// <summary>
        /// v18 (GitHub #76): needles of the rock detail on the terrain's own samples cut down — a sample more than
        /// <paramref name="rise"/> (in the array's units) over all eight neighbours is set to the highest of them +
        /// rise. Only above <paramref name="floor"/> (the shore and what a hull can touch stay as TerrainDetail gives them,
        /// the same as the arena's grid). Only lowers. Rows in order, with the previous and the current row's values
        /// kept as they were, so one cut does not move another.
        /// </summary>
        public static int Despike(float[,] a, float rise, float floor)
        {
            int nz = a.GetLength(0), nx = a.GetLength(1), cut = 0;
            if (nz < 3 || nx < 3) return 0;
            var prev = new float[nx];
            var cur = new float[nx];
            for (int x = 0; x < nx; x++) { prev[x] = a[0, x]; cur[x] = a[1, x]; }
            for (int z = 1; z < nz - 1; z++)
            {
                for (int x = 1; x < nx - 1; x++)
                {
                    float v = cur[x];
                    if (v <= floor) continue;
                    float mx = Math.Max(Math.Max(Math.Max(prev[x - 1], prev[x]), Math.Max(prev[x + 1], cur[x - 1])),
                                        Math.Max(Math.Max(cur[x + 1], a[z + 1, x - 1]), Math.Max(a[z + 1, x], a[z + 1, x + 1])));
                    if (v - mx > rise) { a[z, x] = mx + rise; cut++; }
                }
                var t = prev; prev = cur; cur = t;
                for (int x = 0; x < nx; x++) cur[x] = a[z + 1, x];
            }
            return cut;
        }

        float Detail(float x, float z, byte g, float h, float tilt, float r)   // r: how rocky, 0 soft ground … 1 cliff
        {
            // domain warp: no straight noise rows
            float wx = x + 10f * Noise2D.Simplex(seed + 11, x / 50f, z / 50f);
            float wz = z + 10f * Noise2D.Simplex(seed + 12, x / 50f, z / 50f);

            // M19.16 (the user: walls read as "low-poly slopes with stone objects stuck in"; the square slabs of the old
            // Blocks grid cut dark square pits into the walls): fractured plates are irregular polygons (Voronoi), lifted
            // or dropped a little, with soft cracks between — no square steps
            // M19.17 (the user: rocks of "different heights, different angles, sharp and gentle, with a different amount of
            // sharpness and stones on them"; heightmap 4097, 2.7 m a sample): every stretch of rock gets its own character
            // from slow noises, so no two walls are cut the same way:
            //   sharp  (≈ 350 m): smooth weathered faces … jagged crests and deep gullies;
            //   rubble (≈ 200 m): clean faces … faces broken into small plates (6 m) and chips
            float sharp = Smooth(-0.45f, 0.45f, Noise2D.Simplex(seed + 31, x / 350f, z / 350f));
            float rubble = Smooth(-0.4f, 0.5f, Noise2D.Simplex(seed + 33, x / 200f, z / 200f));
            // fractured plates (Voronoi polygons, never squares), the fine ones only where the stretch is broken
            float blocks = Plates(wx / 14f, wz / 14f, 1) * 1.8f
                         + rubble * (Plates(wx / 6f + 31f, wz / 6f, 2) * 1.1f + Plates(wx / 3.5f - 17f, wz / 3.5f, 4) * 0.35f);
            float wallShare = Smooth(0.75f, 1f, r);
            // sharp stretches: ridged noise raised to a power (thin crests, wide gullies) and stronger
            float Crest(float p) => (float)Math.Pow(p, 1f + 1.6f * sharp);
            float crestAmp = 0.55f + 1.1f * sharp;
            float d;
            switch (g)
            {
                case RockRelief.Basalt:
                {
                    // Signed simplex gives separate outcrops instead of ridges along the noise's zero contours.
                    float CoastalShape() => Crest(Noise2D.Ridged(seed + 1, wx / 30f, wz / 30f, 4)) - 0.4f;
                    float shape;
                    if (h <= 16f)
                        shape = CoastalShape();
                    else
                    {
                        float noise = Noise2D.Fbm(seed + 1, x / 30f, z / 30f, 2);
                        shape = Crest(Smooth(-0.58f, 0.72f, noise)) - 0.45f;
                        if (h < 26f) shape = MapMath.Lerp(CoastalShape(), shape, Smooth(16f, 26f, h));
                    }
                    d = 6f * crestAmp * shape + blocks + RockLedge(x, z, wx, wz, h, r, 0.9f, 21);
                    break;
                }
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
                    float p = Noise2D.Ridged(seed + 3, wx / 18f, wz / 18f, 4);
                    d = 6.5f * crestAmp * (Crest(p * p) - 0.25f) + blocks * 0.8f
                      + RockLedge(x, z, wx, wz, h, r, 0.8f, 22);
                    break;
                }
            }
            // M19.15 (the user: rather than blocks set on a wall, "generate the terrain in that shape at once"): walls
            // get buttresses and gullies ≈ 35 m apart — on a steep face a height step is a step out of the face, so the
            // wall itself is broken rock. M19.16: the broken pieces ≈ 12 m are polygons now (were 9 m square slabs).
            // M19.17: sharper and deeper on the sharp stretches
            float wallRelief = 7f * crestAmp * (Crest(Noise2D.Ridged(seed + 5, wx / 35f, wz / 35f, 4)) - 0.4f)
                             + 2f * Plates(wx / 12f + 57f, wz / 12f - 13f, 3);
            return d + wallRelief * wallShare;
        }

        float RockLedge(float x, float z, float wx, float wz, float height, float rockiness, float strength, ulong salt)
        {
            float rocky = Smooth(0.5f, 0.9f, rockiness);
            if (rocky <= 0f) return 0f;

            // Keep the existing detail by the water and blend into local ledges farther up the slope.
            float inland = Smooth(12f, 24f, height);
            float coastal = 0f;
            if (inland < 1f)
            {
                float tiers = Smooth(-0.4f, 0.4f, Noise2D.Simplex(seed + 32, x / 300f, z / 300f));
                float ledgeK = 0.25f + 0.75f * Smooth(-0.35f, 0.35f, Noise2D.Simplex(seed + 23, x / 250f, z / 250f));
                float dip = 55f * Noise2D.Simplex(seed + 34, x / 420f, z / 420f);
                float hh = height + dip + (salt == 21 ? 8f : 9f) * Noise2D.Fbm(seed + salt, wx / 70f, wz / 70f, 2);
                coastal = rocky * ledgeK * strength * ((1f - tiers) * Ledges(hh, 14f) + tiers * Ledges(hh, 28f));
                if (inland == 0f) return coastal;
            }

            // The interval only locates a candidate. Its centre and width vary, and its height offset
            // and slope return to zero before either edge of the interval.
            const float interval = 52f;
            float warped = height + 34f * Noise2D.Simplex(seed + 34, x / 170f, z / 170f);
            int band = (int)Math.Floor(warped / interval);
            ulong hash = MapHash.Hash(seed + salt, (ulong)(uint)band);
            float center = 12f + 28f * ((hash & 0xFFFF) / 65535f);
            float width = 5f + 6f * (((hash >> 16) & 0xFFFF) / 65535f);
            float delta = warped - band * interval - center;
            float ledge = 0f;
            if (Math.Abs(delta) < width)
            {
                float shiftX = ((hash >> 32) & 0xFFFF) / 2048f;
                float shiftZ = ((hash >> 48) & 0xFFFF) / 2048f;
                float patch = Smooth(0.03f, 0.46f, Noise2D.Simplex(seed + 23, wx / 95f + shiftX, wz / 95f + shiftZ));
                float depth = 4f + 5f * (((hash >> 32) & 0xFFFF) / 65535f);
                ledge = patch * depth * (Smooth(-0.22f * width, 0.22f * width, delta) - Smooth(-width, width, delta));
            }

            return MapMath.Lerp(coastal, strength * rocky * ledge, inland);
        }

        /// <summary>Coastal benches and risers: the height offset that turns a slope into ledges `step` m high
        /// (flat for 55 % of each step, a steep riser over the rest), centred so the slope keeps its mean height.</summary>
        static float Ledges(float hh, float step)
        {
            float q = (float)Math.Floor(hh / step) * step, f = (hh - q) / step;
            return step * (Smooth(0.55f, 0.9f, f) - f + 0.225f);
        }

        /// <summary>Fractured plates: Voronoi cells round jittered points, each a plate at its own height (−1…1), drawn
        /// in to 0 along the cracks between them. Irregular polygons — never squares in rows.</summary>
        float Plates(float x, float z, ulong salt)
        {
            int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z);
            float best = float.MaxValue, second = float.MaxValue, v = 0f;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    int cx = ix + di, cz = iz + dj;
                    ulong hsh = MapHash.Hash(seed + 99 + salt, (ulong)(uint)cx * 73856093UL ^ (ulong)(uint)cz * 19349663UL);
                    float px = cx + 0.1f + 0.8f * ((hsh & 0xFFFF) / 65535f) - x;
                    float pz = cz + 0.1f + 0.8f * (((hsh >> 16) & 0xFFFF) / 65535f) - z;
                    float d2 = px * px + pz * pz;
                    if (d2 < best) { second = best; best = d2; v = ((hsh >> 32) & 0xFFFF) / 32767.5f - 1f; }
                    else if (d2 < second) second = d2;
                }
            float edge = (float)(Math.Sqrt(second) - Math.Sqrt(best));   // 0 on the crack
            return v * Smooth(0f, 0.2f, edge);
        }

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
