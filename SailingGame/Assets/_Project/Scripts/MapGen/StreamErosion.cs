using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// River incision (the stream-power law, E = K·A^m·S, solved implicitly after Braun &amp; Willett 2013): the water of
    /// every land cell runs to its lowest neighbour, the area draining through a cell (A) grows downstream, and each
    /// channel cuts toward the cell it drains into, faster the more water it carries. Large drainages incise deep, so a
    /// mountain gets a tree of valleys from its summit to the sea with sharp spurs between them (the user's Saba
    /// reference, PLAN_TerrainAAA.md 7.2, MECHANICS.md M19.8); slopes with little water above them barely change. A
    /// talus pass after each step keeps the valley sides under ≈ 42°, so a valley opens into a V instead of a slot one
    /// cell wide. Generator units (before ScaleUp); the sea (h ≤ 0) is the base level and never changes.
    /// </summary>
    public static class StreamErosion
    {
        public const int Iterations = 28;
        public const float K = 0.035f;       // per iteration, × √(area, units²); 0.0045 barely showed, 0.04 shaved the land 14 %;
                                             // v10: 0.025 → 0.035 to keep the valleys as deep with the channel threshold and blur below
        public const float Talus = 0.9f;     // steepest a valley side stays (rise / run, ≈ 42°)
        // 2026-12-09 (v10, the user's "staircase" on the beaches): a channel only where enough water gathers. Without it
        // every coast cell with a few cells of slope above it cut itself toward the sea (× 0.22 over 28 steps) along its
        // D8 line: a comb of one-cell grooves along every coast that the sand filled in rectangles
        public const float ChannelCells = 8f;    // a cell cuts from 4 cells of area draining through it, fully from 32 (24 left the slopes smooth)
        public const int SmoothRadius = 1;       // the cut is blurred over ±1 cell: no one-cell slots, V valleys stay

        public static void Run(float[] h, int res, float cell)
        {
            int n = res * res;
            var land = new System.Collections.Generic.List<int>();
            for (int k = 0; k < n; k++)
            {
                int i = k % res, j = k / res;
                if (h[k] > 0f && i > 0 && j > 0 && i < res - 1 && j < res - 1) land.Add(k);
            }
            if (land.Count == 0) return;
            int[] order = land.ToArray();
            float[] keys = new float[order.Length];
            var rcv = new int[n];
            var dist = new float[n];
            var area = new float[n];
            int[] off = { -1, 1, -res, res, -res - 1, -res + 1, res - 1, res + 1 };
            float diag = cell * 1.41421356f;
            float[] offD = { cell, cell, cell, cell, diag, diag, diag, diag };
            float cellA = cell * cell;
            var h0 = (float[])h.Clone();

            for (int it = 0; it < Iterations; it++)
            {
                // lowest first
                for (int q = 0; q < order.Length; q++) keys[q] = h[order[q]];
                Array.Sort(keys, order);
                // receivers: the steepest way down
                foreach (int k in order)
                {
                    int best = k;
                    float bestS = 0f, bd = cell;
                    for (int o = 0; o < 8; o++)
                    {
                        int nb = k + off[o];
                        float s = (h[k] - h[nb]) / offD[o];
                        if (s > bestS) { bestS = s; best = nb; bd = offD[o]; }
                    }
                    rcv[k] = best;
                    dist[k] = bd;
                    area[k] = cellA;
                }
                // drainage area, highest first
                for (int q = order.Length - 1; q >= 0; q--)
                {
                    int k = order[q], r = rcv[k];
                    if (r != k && h[r] > 0f) area[r] += area[k];
                }
                // implicit incision, lowest first (each cell's receiver is already done)
                foreach (int k in order)
                {
                    int r = rcv[k];
                    if (r == k) continue;
                    float ch = MapMath.Smoothstep(ChannelCells * 0.5f, ChannelCells * 4f, area[k] / cellA);
                    float f = K * (float)Math.Sqrt(area[k]) / dist[k] * ch;
                    float hr = Math.Max(0f, h[r]);
                    float nh = (h[k] + f * hr) / (1f + f);
                    h[k] = Math.Max(nh, 0.05f);   // land stays land: the coast is set before
                }
                // talus: a side steeper than Talus gives material down to its lowest neighbour
                foreach (int k in order)
                {
                    int r = rcv[k];
                    if (r == k || h[r] <= 0f) continue;
                    float lim = Talus * dist[k];
                    float d = h[k] - h[r] - lim;
                    if (d > 0f) { h[k] -= d * 0.5f; h[r] += d * 0.5f; }
                }
            }

            // the cut, blurred (land only; the coast stays where it was)
            var cut = new float[n];
            var tmp = new float[n];
            foreach (int k in land) cut[k] = h0[k] - h[k];
            for (int pass = 0; pass < 2; pass++)
                for (int j = 1; j < res - 1; j++)
                    for (int i = 1; i < res - 1; i++)
                    {
                        int k = j * res + i;
                        float acc = 0f;
                        for (int q = -SmoothRadius; q <= SmoothRadius; q++)
                            acc += pass == 0 ? cut[k + q] : tmp[k + q * res];
                        (pass == 0 ? tmp : cut)[k] = acc / (2 * SmoothRadius + 1);
                    }
            foreach (int k in land) h[k] = Math.Max(0.05f, h0[k] - cut[k]);
        }
    }
}
