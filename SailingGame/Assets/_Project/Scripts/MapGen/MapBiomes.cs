using System;

namespace SailingGame.MapGen
{
    /// <summary>What covers a map cell. Never renumber (stored as bytes).</summary>
    /// Underwater cells get a sea-floor type (user 2026-12-09: "different bottom — earth, sand, rock: it shows through
    /// the water and play can use it"); Water is only a fallback.
    public enum Biome : byte
    {
        Water = 0, Reef = 1, Sand = 2, Grass = 3, Forest = 4, Rock = 5, Cliff = 6,
        SeabedSand = 7, SeabedMud = 8, SeabedRock = 9,
    }

    /// <summary>
    /// Surface cover from height, slope, distance to the coast and a slow "vegetation" noise, with the sand line,
    /// rock line and forest share of the island that owns the cell. Reef cells are marked by the generator (coral heads, reef crests, atoll rims).
    /// </summary>
    public static class MapBiomes
    {
        /// <param name="seaRock">0…1 per cell: rocky sea floor hint (off cliffs, around skerries, hidden rocks)</param>
        /// <param name="seaSand">sandy sea floor hint (off low sandy islands, sandbanks, atoll lagoons)</param>
        /// <param name="seaMud">v16: muddy sea floor whatever the depth (the rias)</param>
        public static byte[] Classify(MapData m, int[] owner, float[] coastDistCells, bool[] reef, float[] seaRock,
                                      bool[] seaSand, bool[] seaMud, ulong seed)
        {
            int res = m.resolution;
            float cell = m.cellSize;
            var biome = new byte[res * res];
            ulong sVeg = MapHash.Hash(seed, 1), sVeg2 = MapHash.Hash(seed, 2), sRock = MapHash.Hash(seed, 3);
            ulong sBed = MapHash.Hash(seed, 4), sBed2 = MapHash.Hash(seed, 5);
            var h = m.height;
            System.Threading.Tasks.Parallel.For(0, res, MapThreads.Options, j =>   // each row writes only its own cells
            {
                float z = m.WorldZ(j);
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    float hk = h[k];
                    if (hk < 0f)
                    {
                        if (seaMud != null && seaMud[k]) { biome[k] = (byte)Biome.SeabedMud; continue; }
                        biome[k] = (byte)SeaFloor(m, k, i, j, z, hk, reef, seaRock, seaSand, sBed, sBed2);
                        continue;
                    }
                    float x = m.WorldX(i);
                    int il = Math.Max(0, i - 1), ir = Math.Min(res - 1, i + 1);
                    int jd = Math.Max(0, j - 1), ju = Math.Min(res - 1, j + 1);
                    float gx = (h[j * res + ir] - h[j * res + il]) / ((ir - il) * cell);
                    float gz = (h[ju * res + i] - h[jd * res + i]) / ((ju - jd) * cell);
                    float slope = (float)Math.Sqrt(gx * gx + gz * gz);
                    float toCoast = coastDistCells != null ? coastDistCells[k] * cell : 999f;

                    var isl = owner[k] >= 0 ? m.islands[owner[k]] : null;
                    float sandLine = isl != null ? isl.sandLine : 2.5f;
                    float forest = isl != null ? isl.forest : 0.5f;
                    float rockLine0 = isl != null ? isl.rockLine : 999f;
                    Biome b;
                    float rockLine = rockLine0 + Math.Min(25f, rockLine0 * 0.2f) * Noise2D.Fbm(sRock, (x + m.noiseX) / 300f, (z + m.noiseZ) / 300f, 2);
                    // v11 (taller mountains, the user wants them green as on the references): cliff from 1.5 (≈ 56°,
                    // was 1.1 ≈ 48°), bare rock from 1.3 (≈ 52°, was 1.05) — high tropical islands keep their forest on
                    // slopes of 50–60°, the bare rock is the walls and crests
                    if (slope > 1.5f) b = Biome.Cliff;
                    else if ((hk < sandLine * (1f - slope * 2.5f)) || (toCoast < 20f && slope < 0.3f && hk < sandLine + 1f))
                        b = Biome.Sand;
                    // 2026-12-09 (late night, §8): bare rock from 46° (was 37°): the valley sides the stream erosion leaves at
                    // ≈ 40° are forest on the references; the rock shows on crests, cliffs and the walls of the masses
                    else if (hk > rockLine || slope > 1.3f) b = Biome.Rock;
                    else
                    {
                        float v = 0.5f + 0.5f * Noise2D.Fbm(sVeg, (x + m.noiseX) / 260f, (z + m.noiseZ) / 260f, 3) + 0.12f * Noise2D.Fbm(sVeg2, (x + m.noiseX) / 55f, (z + m.noiseZ) / 55f, 2);
                        // forest thins out toward the rock line and on steep ground
                        // v16: the thinning toward the rock line is a share of that line (the top 22 %, over 30 % of it),
                        // at most the old 50 and 60 units. Those fixed numbers began at the shore of a low island
                        // (seed 9, peak 64 u: grass over its whole middle)
                        float fadeFrom = Math.Max(rockLine - 50f, rockLine * 0.78f);
                        float fadeLen = Math.Min(60f, Math.Max(8f, rockLine * 0.3f));
                        float chance = forest - Math.Max(0f, hk - fadeFrom) / fadeLen - 0.8f * Math.Max(0f, slope - 1f);   // v11: thins from slope 1 (was 0.75)
                        b = v < chance ? Biome.Forest : Biome.Grass;
                    }
                    biome[k] = (byte)b;
                }
            });
            return biome;
        }

        /// <summary>
        /// Sea-floor type: reef where marked; rock on steep underwater slopes, off cliffs and skerries and in scattered
        /// outcrops; sand in the shallows, off sandy islands and on banks; mud (silt, "earth") in deep water and in
        /// sheltered spots. Slow noise breaks every boundary so there are no rings.
        /// </summary>
        static Biome SeaFloor(MapData m, int k, int i, int j, float z, float hk, bool[] reef, float[] seaRock, bool[] seaSand,
                              ulong sBed, ulong sBed2)
        {
            if (reef[k] && hk > -3f) return Biome.Reef;
            int res = m.resolution;
            float cell = m.cellSize, x = m.WorldX(i);
            var h = m.height;
            int il = Math.Max(0, i - 1), ir = Math.Min(res - 1, i + 1);
            int jd = Math.Max(0, j - 1), ju = Math.Min(res - 1, j + 1);
            float gx = (h[j * res + ir] - h[j * res + il]) / ((ir - il) * cell);
            float gz = (h[ju * res + i] - h[jd * res + i]) / ((ju - jd) * cell);
            float slope = (float)Math.Sqrt(gx * gx + gz * gz);
            float depth = -hk;
            float n1 = Noise2D.Fbm(sBed, (x + m.noiseX) / 260f, (z + m.noiseZ) / 260f, 3);     // large patches
            float n2 = Noise2D.Fbm(sBed2, (x + m.noiseX) / 90f, (z + m.noiseZ) / 90f, 2);      // ragged edges

            float rock = (seaRock != null ? seaRock[k] : 0f) + 0.25f * n2;
            if (slope > 0.45f || rock > 0.55f) return Biome.SeabedRock;
            if (n1 + 0.3f * n2 > 0.6f && depth > 6f) return Biome.SeabedRock;          // rare outcrops
            bool sandy = seaSand != null && seaSand[k];
            float sandDepth = 11f + 9f * n1 + 3f * n2;                                    // ≈ 2…23 m
            if (sandy || depth < sandDepth) return Biome.SeabedSand;
            if (n1 < -0.35f && depth < 30f) return Biome.SeabedSand;                      // sand patches in mid depth
            return Biome.SeabedMud;
        }
    }
}
