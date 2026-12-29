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
        public const float Talus = 0.75f;    // steepest a valley side stays (rise / run, 37 deg; 0.9 = 42 deg before v16)
        // 2026-12-09 (v10, the user's "staircase" on the beaches): a channel only where enough water gathers. Without it
        // every coast cell with a few cells of slope above it cut itself toward the sea (× 0.22 over 28 steps) along its
        // D8 line: a comb of one-cell grooves along every coast that the sand filled in rectangles
        public const float ChannelCells = 20f;   // a cell cuts from 10 cells of area draining through it, fully from 80.
        // v16: was 8 (from 4, fully from 32). With whole catchments the water gathers as it should, and 8 cut a gully
        // every 80 m or so: the whole flank was gully walls (seed 3: 36 % of the land steeper than 45 deg)
        public const int SmoothRadius = 1;       // the cut is blurred over ±1 cell: no one-cell slots, V valleys stay

        // v16 (2026-12-11, MECHANICS.md M19.27): the water is routed over a pit-free surface (Drainage), so the
        // catchments are whole and the trunk valleys reach the sea. Before, every pit ended a stream: half the land
        // never drained to the sea and the largest catchment was 1.4 % of its island
        public const float FillEps = 0.004f;     // rise per cell of a filled pit, units
        // valley floors (v16): a stream that gathers FloorCells of land gets a flat floor, FloorMaxCells wide on each
        // side from FloorFullCells — the alluvium a real river lays down; the incision alone leaves V slots to the sea
        public const float FloorCells = 350f, FloorFullCells = 4000f, FloorMaxCells = 2.6f;
        public const float FloorSlope = 0.03f;   // rise per unit of distance across the floor

        public static void Run(float[] h, int res, float cell)
        {
            int n = res * res;
            var flow = new Drainage.Flow(h, res);   // the coast never moves here: the land cells stay the same ones
            int count = flow.cell.Length;
            if (count == 0) return;
            float cellA = cell * cell;
            var v = new float[count];
            for (int c = 0; c < count; c++) v[c] = h[flow.cell[c]];
            var v0 = (float[])v.Clone();

            for (int it = 0; it < Iterations; it++)
            {
                flow.Run(v, FillEps);
                int[] order = flow.order, rcv = flow.rcv;
                float[] area = flow.area, dist = flow.dist;
                // implicit incision, lowest first (each cell's receiver is already done). A cell in a pit lies below
                // the way out: the same formula lifts it toward its receiver — the pit silts up
                for (int q = 0; q < flow.done; q++)
                {
                    int c = order[q], r = rcv[c];
                    float a = area[c];
                    if (a <= ChannelCells * 0.5f) { if (v[c] < 0.05f) v[c] = 0.05f; continue; }   // cuts nothing
                    float low = r >= 0 ? v[r] : h[~r];
                    float areaU = a * cellA;
                    float ch = MapMath.Smoothstep(ChannelCells * 0.5f, ChannelCells * 4f, a);
                    float f = K * (float)Math.Sqrt(areaU) / (dist[c] * cell) * ch;
                    float hr = Math.Max(0f, low);
                    float nh = (v[c] + f * hr) / (1f + f);
                    v[c] = Math.Max(nh, 0.05f);   // land stays land: the coast is set before
                }
                // talus: a side steeper than Talus gives material down to its lowest neighbour
                for (int q = 0; q < flow.done; q++)
                {
                    int c = order[q], r = rcv[c];
                    float low = r >= 0 ? v[r] : h[~r];
                    if (low <= 0f) continue;
                    float lim = Talus * dist[c] * cell;
                    float d = v[c] - low - lim;
                    if (d <= 0f) continue;
                    v[c] -= d * 0.5f;
                    if (r >= 0) v[r] += d * 0.5f; else h[~r] += d * 0.5f;
                }
            }

            // the cut, blurred (land only; the coast stays where it was)
            var cut = new float[n];
            var tmp = new float[n];
            for (int c = 0; c < count; c++) cut[flow.cell[c]] = v0[c] - v[c];
            for (int pass = 0; pass < 2; pass++)
            {
                float[] src = pass == 0 ? cut : tmp, dst = pass == 0 ? tmp : cut;
                int step = pass == 0 ? 1 : res;
                System.Threading.Tasks.Parallel.For(1, res - 1, MapThreads.Options, j =>
                {
                    for (int k = j * res + 1, end = j * res + res - 1; k < end; k++)
                    {
                        float acc = 0f;
                        for (int q = -SmoothRadius; q <= SmoothRadius; q++) acc += src[k + q * step];
                        dst[k] = acc / (2 * SmoothRadius + 1);
                    }
                });
            }
            for (int c = 0; c < count; c++) h[flow.cell[c]] = Math.Max(0.05f, v0[c] - cut[flow.cell[c]]);

            // the pits the talus and the blur left are filled: every stream runs on to the sea
            var fin = Drainage.Compute(h, res, FillEps);
            foreach (int k in fin.order) h[k] = Math.Max(h[k], fin.filled[k]);

            // valley floors: the ground beside a large stream comes down to the stream's level
            var trunk = new bool[n];
            bool any = false;
            foreach (int k in fin.order)
                if (fin.area[k] >= FloorCells) { trunk[k] = true; any = true; }
            if (any)
            {
                var toTrunk = new float[n];
                var nearTrunk = new int[n];
                DistanceField.Compute(trunk, res, toTrunk, nearTrunk);
                foreach (int k in fin.order)
                {
                    float d = toTrunk[k];
                    if (d <= 0f || d > FloorMaxCells + 2.5f) continue;
                    int t = nearTrunk[k];
                    float w = FloorMaxCells * MapMath.Smoothstep(FloorCells, FloorFullCells, fin.area[t]);
                    if (w <= 0f) continue;
                    // flat (a slight rise) across the floor, then back up to the old slope over two cells
                    float floor = h[t] + FloorSlope * d * cell + Math.Max(0f, d - w) * cell * 0.45f;
                    if (floor < h[k]) h[k] = MapMath.Lerp(h[k], floor, MapMath.Smoothstep(w + 2.5f, w, d));
                }
            }
        }
    }
}
