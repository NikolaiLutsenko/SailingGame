using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Sharp rock relief by each island's geology (PLAN_TerrainAAA.md section 5, MECHANICS.md M19.7; generator v8).
    /// The base island is a noisy dome — gentle slopes everywhere and round tops, while a real rocky coast is flats
    /// plus walls (2026-12-09, the user: "all our cliffs are gentle while rock is sharp"). After erosion, before the
    /// biomes, in generator units (× worldScale 2.7 = game m; a cell is 6 u = 16 m in the game):
    /// - basalt: crests sharpened (unsharp mask) and the slopes fluted by gullies — knife-edge ridges;
    /// - limestone karst: towers with near-vertical walls, flat or domed tops, on the land and out of the shallows;
    /// - sandstone: terraces — flat treads and steep risers;
    /// - every rocky island: cliffs on the headlands (convex coast), the bays keep their beaches;
    /// - basalt and limestone: sea stacks in the shallows off the coast.
    /// </summary>
    public static class RockRelief
    {
        public const byte Limestone = 0, Basalt = 1, Sandstone = 2;

        /// <summary>Rock kind of island <paramref name="index"/>: the same choice the land's textures and the rock
        /// models use (World/IslandFlora.RockKindMap): mountain maps are more often volcanic, elsewhere mostly karst.</summary>
        public static byte Geology(int seed, MapTheme theme, int index)
        {
            float r = (MapHash.Hash((ulong)(uint)seed, 0xF10A, (ulong)index) & 0xFFFF) / 65535f;
            float basalt = theme == MapTheme.ForestMountains ? 0.45f : 0.25f;
            return (byte)(r < basalt ? Basalt : r < basalt + 0.15f ? Sandstone : Limestone);
        }

        /// <summary>Islands with rock of their own (towers, ridges, cliffs, beaches by geology); cays, atolls and banks are coral.</summary>
        public static bool Rocky(IslandArchetype t) =>
            t == IslandArchetype.Mountain || t == IslandArchetype.Ridge || t == IslandArchetype.Crescent ||
            t == IslandArchetype.Hills || t == IslandArchetype.Skerries;

        // generator units
        const float TowerGrid = 85f;       // karst: one tower candidate per 85 u (≈ 230 m)
        const float StackGrid = 40f;       // sea stacks (≈ 110 m)
        const float TerraceStep = 7f;      // sandstone: ≈ 19 m a step

        public static void Apply(MapData map, float[] h, int[] owner, ulong seed)
        {
            int res = map.resolution, n = res * res;
            float cell = map.cellSize;
            int ni = map.islands.Count;
            if (ni == 0) return;
            var geo = new byte[ni];
            var rocky = new bool[ni];
            for (int i = 0; i < ni; i++)
            {
                geo[i] = Geology(map.seed, map.theme, i);
                rocky[i] = Rocky(map.islands[i].type);
            }

            var h0 = (float[])h.Clone();   // read (map.Sample reads h, which stays untouched until the end)
            var outH = (float[])h.Clone();
            // distance inland (cells) and how much land is around (headland < 0.42 < bay)
            var water = new bool[n];
            bool anyWater = false;
            for (int k = 0; k < n; k++) { water[k] = h0[k] < 0f; anyWater |= water[k]; }
            var inland = new float[n];
            if (anyWater) DistanceField.Compute(water, res, inland, new int[n]);
            var landFrac = new float[n];
            for (int k = 0; k < n; k++) landFrac[k] = h0[k] >= 0f ? 1f : 0f;
            Blur(landFrac, res, 7);
            // the highest ground within 12 cells (≈ 200 m): towers and stacks stand only by high rock (2026-12-09, late
            // night, the user: pillars beside the flattest island looked odd — by a tall mountain they would not)
            var nearHigh = (float[])h0.Clone();
            MaxFilter(nearHigh, res, 12);
            var smooth = (float[])h0.Clone();
            Blur(smooth, res, 4); Blur(smooth, res, 4);

            ulong sFlute = MapHash.Hash(seed, 0xB0C1), sTer = MapHash.Hash(seed, 0xB0C2), sCliff = MapHash.Hash(seed, 0xB0C3);
            ulong sTower = MapHash.Hash(seed, 0xB0C4), sStack = MapHash.Hash(seed, 0xB0C5), sWall = MapHash.Hash(seed, 0xB0C6);

            for (int j = 0; j < res; j++)
            {
                float z = map.WorldZ(j);
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    int o = owner[k];
                    if (o < 0 || !rocky[o]) continue;
                    float x = map.WorldX(i);
                    float v = h0[k];
                    byte g = geo[o];

                    if (v > 0f)
                    {
                        float inl = inland[k];
                        // headland cliffs: a wall at the sea, the land behind it sloping back gently over 6…14 cells
                        float hf = MapMath.Smoothstep(0.46f, 0.32f, landFrac[k]);
                        if (hf > 0f)
                        {
                            float top = 8f + 10f * (Noise2D.Fbm(sCliff, x / 160f, z / 160f, 2) * 0.5f + 0.5f);
                            float rise = top * MapMath.Smoothstep(0f, 1.6f, inl) * (1f - MapMath.Smoothstep(6f, 14f, inl));
                            v += hf * rise;
                        }
                        float m = MapMath.Smoothstep(3f, 15f, h0[k]);   // the shore keeps its shape
                        if (g == Basalt && m > 0f)
                        {
                            v += 1.0f * (h0[k] - smooth[k]) * m;   // crests up, valleys down
                            int il = Math.Max(0, i - 1), ir = Math.Min(res - 1, i + 1), jd = Math.Max(0, j - 1), ju = Math.Min(res - 1, j + 1);
                            float gx = (h0[j * res + ir] - h0[j * res + il]) / ((ir - il) * cell);
                            float gz = (h0[ju * res + i] - h0[jd * res + i]) / ((ju - jd) * cell);
                            float slope = (float)Math.Sqrt(gx * gx + gz * gz);
                            float rg = Noise2D.Ridged(sFlute, x / 40f, z / 40f, 3);
                            v -= 4.5f * (1f - rg) * MapMath.Saturate(slope / 0.5f) * m;   // gullies between knife crests
                        }
                        else if (g == Sandstone && h0[k] > 5f)
                        {
                            float warp = 2.5f * Noise2D.Fbm(sTer, x / 90f, z / 90f, 2);
                            float q = (v + warp) / TerraceStep, f = q - (float)Math.Floor(q);
                            float stepped = ((float)Math.Floor(q) + MapMath.Smoothstep(0.55f, 0.92f, f)) * TerraceStep - warp;
                            v = MapMath.Lerp(v, stepped, MapMath.Smoothstep(5f, 12f, h0[k]) * 0.85f);
                        }
                        v = Math.Max(0.05f, v);
                    }

                    // karst towers (land and shallows) and sea stacks (limestone and basalt, shallows only)
                    if (g == Limestone && v > -5f)
                        v = Math.Max(v, Towers(map, h0, nearHigh, x, z, TowerGrid, sTower, sWall, false));
                    if (g != Sandstone && v < 0f && v > -5f)
                        v = Math.Max(v, Towers(map, h0, nearHigh, x, z, StackGrid, sStack, sWall, true));
                    outH[k] = v;
                }
            }
            Array.Copy(outH, h, n);
        }

        /// <summary>The highest tower over (x, z) from the jittered grid around it; float.MinValue if none.</summary>
        static float Towers(MapData map, float[] h0, float[] nearHigh, float x, float z, float grid, ulong seed, ulong sWall, bool stacks)
        {
            float best = float.MinValue;
            int gx0 = (int)Math.Floor(x / grid), gz0 = (int)Math.Floor(z / grid);
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int gx = gx0 + dx, gz = gz0 + dz;
                    ulong hsh = MapHash.Hash(seed, (ulong)(uint)gx, (ulong)(uint)gz);
                    float r0 = (hsh & 0xFFFF) / 65535f, r1 = ((hsh >> 16) & 0xFFFF) / 65535f,
                          r2 = ((hsh >> 32) & 0xFFFF) / 65535f, r3 = ((hsh >> 48) & 0xFFFF) / 65535f;
                    float cx = (gx + 0.15f + 0.7f * r0) * grid, cz = (gz + 0.15f + 0.7f * r1) * grid;
                    float baseH = map.Sample(cx, cz);
                    // where a tower may stand: karst — on the land (fewer high up) and in water down to 5 u;
                    // stacks — only in the shallows 0.5…5 u deep, near the coast
                    float p;
                    if (stacks) p = baseH < -0.5f && baseH > -5f ? 0.14f : 0f;   // 2026-12-09 (§8): was 0.3 — a ring of spikes round every basalt island
                    else p = baseH > -5f ? (baseH < 0f ? 0.55f : baseH < 12f ? 0.35f : 0f) : 0f;   // the shallows and the low land by the sea
                    // only by high ground: none if nothing within ≈ 200 m rises over 12 u (≈ 32 m), all from 30 u (≈ 80 m)
                    int ci = Math.Max(0, Math.Min(map.resolution - 1, (int)Math.Round((cx - map.origin) / map.cellSize)));
                    int cj = Math.Max(0, Math.Min(map.resolution - 1, (int)Math.Round((cz - map.origin) / map.cellSize)));
                    p *= MapMath.Smoothstep(12f, 30f, nearHigh[cj * map.resolution + ci]);
                    if (r2 >= p) continue;
                    // a tower must be several heightmap samples (≈ 4 u) across, or it reads as a cone (first try: 6–15 u)
                    float rad = stacks ? 6f + 6f * r3 : 14f + 18f * r3;
                    float tall = stacks ? 8f + 12f * r2 / Math.Max(p, 0.01f) : 14f + 26f * r2 / Math.Max(p, 0.01f);
                    float top = Math.Max(baseH, 0f) + tall;
                    // ragged outline, near-vertical wall (≈ 4 u wide), domed top with a little roughness
                    float d = (float)Math.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
                    d *= 1f + 0.3f * Noise2D.Fbm(sWall + hsh, x / 14f, z / 14f, 2);
                    if (d >= rad) continue;
                    float wall = MapMath.Smoothstep(rad, rad - 5f, d);
                    float u = d / rad;
                    float hgt = top * (1f - 0.15f * u * u) + 1.5f * Noise2D.Fbm(sWall + 7UL, x / 9f, z / 9f, 2);
                    float ground = map.Sample(x, z);
                    float v = MapMath.Lerp(ground, hgt, wall);
                    if (v > best) best = v;
                }
            return best;
        }

        /// <summary>Each cell becomes the highest value within r cells (square, two passes).</summary>
        public static void MaxFilter(float[] a, int res, int r)
        {
            var tmp = new float[a.Length];
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    float m = float.MinValue;
                    for (int q = Math.Max(0, i - r); q <= Math.Min(res - 1, i + r); q++) m = Math.Max(m, a[j * res + q]);
                    tmp[j * res + i] = m;
                }
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    float m = float.MinValue;
                    for (int q = Math.Max(0, j - r); q <= Math.Min(res - 1, j + r); q++) m = Math.Max(m, tmp[q * res + i]);
                    a[j * res + i] = m;
                }
        }

        static void Blur(float[] a, int res, int r)
        {
            var tmp = new float[a.Length];
            float inv = 1f / (2 * r + 1);
            for (int pass = 0; pass < 2; pass++)
            {
                var src = pass == 0 ? a : tmp;
                var dst = pass == 0 ? tmp : a;
                for (int line = 0; line < res; line++)
                {
                    float acc = 0f;
                    for (int q = -r; q <= r; q++) acc += src[Idx(line, Math.Min(res - 1, Math.Max(0, q)), pass)];
                    for (int p = 0; p < res; p++)
                    {
                        dst[Idx(line, p, pass)] = acc * inv;
                        acc += src[Idx(line, Math.Min(res - 1, p + r + 1), pass)] - src[Idx(line, Math.Max(0, p - r), pass)];
                    }
                }
            }
            int Idx(int line, int p, int pass) => pass == 0 ? line * res + p : p * res + line;
        }
    }
}
