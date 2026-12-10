using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Scree fans at the foot of rock walls (generator v14, PLAN_TerrainAAA 9.2 / 5.5, MECHANICS.md M19.24). Real
    /// cliffs stand on a cone of fallen rock at the angle of repose (≈ 34°); ours grew straight out of the ground.
    ///
    /// Deposit only (the walls keep their height): every wall cell (slope over ≈ 50°) is the apex of a cone whose top is
    /// a third of the way up the wall above the lowest ground within ≈ 50 m; the cones spread downhill at tan 34° per
    /// metre (a max-plus chamfer sweep, two rounds); where a cone stands above the ground, the ground rises toward it —
    /// by 60–100 % of the gap (a slow noise, so the fans are ragged), at most 14 m, never under 1 m above the sea (the
    /// coast stays), and only on ground gentler than ≈ 31° within ≈ 80 m of a wall. <see cref="MapData.talus"/> keeps how deep the fill is (0…1 over 6 m): the scatter strews boulders on
    /// it and the terrain turns its green to the island's rock (IslandFlora.ScreeMap).
    /// </summary>
    public static class Talus
    {
        const float WallSlope = 1.2f;        // rise per m: ≈ 50°
        const float Repose = 0.67f;          // tan 34°
        const float ApexShare = 0.22f;       // the cone's top: this share of the wall above its foot
        const float MaxFill = 14f;           // m
        const float MaxReach = 5f;           // cells (≈ 80 m) from the nearest wall
        const float MaxApex = 25f;           // m: the cone's top over the foot, however tall the wall (a 300 m tower: a skirt, not a hill)

        public static void Apply(MapData map, ulong seed)
        {
            int res = map.resolution, n = res * res;
            float cell = map.cellSize;
            var h = map.height;
            var low = (float[])h.Clone();
            MinFilter(low, res, 3);
            var cone = new float[n];
            var isWall = new bool[n];
            var slope = new float[n];
            for (int k = 0; k < n; k++) cone[k] = float.MinValue;
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    if (h[k] <= 2f) continue;
                    float gx = (h[k + 1] - h[k - 1]) / (2f * cell), gz = (h[k + res] - h[k - res]) / (2f * cell);
                    slope[k] = (float)Math.Sqrt(gx * gx + gz * gz);
                    if (slope[k] < WallSlope) continue;
                    isWall[k] = true;
                    float foot = Math.Max(low[k], 0f);
                    cone[k] = foot + Math.Min((h[k] - foot) * ApexShare, MaxApex);
                }
            float d1 = Repose * cell, d2 = Repose * cell * 1.41421f;
            for (int round = 0; round < 2; round++)
            {
                for (int j = 1; j < res; j++)
                    for (int i = 1; i < res - 1; i++)
                    {
                        int k = j * res + i;
                        float c = cone[k];
                        c = Math.Max(c, cone[k - 1] - d1);
                        c = Math.Max(c, cone[k - res] - d1);
                        c = Math.Max(c, cone[k - res - 1] - d2);
                        c = Math.Max(c, cone[k - res + 1] - d2);
                        cone[k] = c;
                    }
                for (int j = res - 2; j >= 0; j--)
                    for (int i = res - 2; i >= 1; i--)
                    {
                        int k = j * res + i;
                        float c = cone[k];
                        c = Math.Max(c, cone[k + 1] - d1);
                        c = Math.Max(c, cone[k + res] - d1);
                        c = Math.Max(c, cone[k + res + 1] - d2);
                        c = Math.Max(c, cone[k + res - 1] - d2);
                        cone[k] = c;
                    }
            }
            // only gentle ground (under the angle of repose) within ≈ 80 m of a wall: else the cones of the steep upper
            // cells of a long concave mountainside filled the whole flank to 34° (first try: 16 % of seed 16's land)
            var toWall = new float[n];
            DistanceField.Compute(isWall, res, toWall, new int[n]);
            var talus = new float[n];
            ulong sN = MapHash.Hash(seed, 0x7A1U);
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    if (h[k] < 1f || cone[k] <= h[k] || isWall[k] || toWall[k] > MaxReach || slope[k] > Repose * 0.9f) continue;
                    float x = map.WorldX(i), z = map.WorldZ(j);
                    float amt = 0.6f + 0.4f * MapMath.Smoothstep(-0.2f, 0.2f, Noise2D.Fbm(sN, x / 90f, z / 90f, 2));
                    float fill = Math.Min((cone[k] - h[k]) * amt, MaxFill);
                    h[k] += fill;
                    talus[k] = Math.Min(1f, fill / 6f);
                }
            map.talus = talus;
        }

        static void MinFilter(float[] a, int res, int r)
        {
            var tmp = new float[a.Length];
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    float m = float.MaxValue;
                    for (int d = -r; d <= r; d++) { int q = i + d; if (q >= 0 && q < res) m = Math.Min(m, a[j * res + q]); }
                    tmp[j * res + i] = m;
                }
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    float m = float.MaxValue;
                    for (int d = -r; d <= r; d++) { int q = j + d; if (q >= 0 && q < res) m = Math.Min(m, tmp[q * res + i]); }
                    a[j * res + i] = m;
                }
        }
    }
}
