using System;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Where the water of every land cell goes (generator v16, MECHANICS.md M19.27). Plain "steepest neighbour"
    /// drainage stops in every pit of the height field: on seed 16 only 52 % of the land reached the sea and the
    /// largest catchment was 28 ha of a 1980 ha island, so there were no trunk valleys, only a comb of short gullies.
    /// Here the pits are filled first (Priority-Flood with a tiny slope, Barnes et al. 2014): the land is flooded from
    /// the sea upward, lowest cell first, and a cell lower than the way it was reached is raised to just above it. On
    /// that filled surface every land cell has a lower neighbour, so its water runs to the sea whatever the pits.
    /// #356: Unity's Mono works an expression out in 64 bits and rounds it to a float only where it is put in a variable, so
    /// a variable taken out or added gives another last bit, and the erosion another gully: here and in StreamErosion the
    /// variables of the arithmetic are part of the map.
    /// Pure C#; used by the stream erosion, the river mouths and the game's river-course map.
    /// </summary>
    public sealed class Drainage
    {
        /// <summary>Land cells, lowest (filled height) first: a cell's receiver always comes before it.</summary>
        public int[] order;
        /// <summary>Per map cell: the cell its water runs to (a land cell or a sea cell); −1 for sea cells.</summary>
        public int[] rcv;
        /// <summary>Per map cell: distance to the receiver, in cells (1 or √2).</summary>
        public float[] dist;
        /// <summary>Per map cell: the pit-free surface (≥ the height); sea cells keep their height.</summary>
        public float[] filled;
        /// <summary>Per map cell: how many land cells drain through it, itself included (0 for the sea).</summary>
        public float[] area;

        /// <param name="h">heights, row-major; land is h &gt; 0, anything else (and the map's edge) is the sea</param>
        /// <param name="eps">rise per cell given to a filled pit, in height units (so that it still drains)</param>
        public static Drainage Compute(float[] h, int res, float eps)
        {
            int n = res * res;
            var d = new Drainage { rcv = new int[n], dist = new float[n], filled = (float[])h.Clone(), area = new float[n] };
            for (int k = 0; k < n; k++) d.rcv[k] = -1;
            var flow = new Flow(h, res);
            var land = new float[flow.cell.Length];
            for (int c = 0; c < land.Length; c++) land[c] = h[flow.cell[c]];
            flow.Run(land, eps);
            d.order = new int[flow.done];
            for (int q = 0; q < flow.done; q++)
            {
                int c = flow.order[q], k = flow.cell[c], r = flow.rcv[c];
                d.order[q] = k;
                d.rcv[k] = r >= 0 ? flow.cell[r] : r == Flow.None ? -1 : ~r;
                d.dist[k] = flow.dist[c];
                d.filled[k] = flow.filled[c];
                d.area[k] = flow.area[c];
            }
            return d;
        }

        /// <summary>
        /// The same over the land cells alone (#356): they have numbers of their own, in the grid's order, and their
        /// neighbours are found once. For heights that change many times while the coast stays (StreamErosion).
        /// </summary>
        public sealed class Flow
        {
            public const int None = int.MinValue;
            /// <summary>Per land cell: its cell of the map.</summary>
            public readonly int[] cell;
            /// <summary>By the last <see cref="Run"/>, as in Drainage but by land cells; a receiver in the sea is ~(its cell of the map).</summary>
            public readonly int[] order, rcv;
            public readonly float[] dist, filled, area;
            /// <summary>How many of <see cref="order"/> are set.</summary>
            public int done;

            struct Node { public float key; public int val; }

            readonly int[] near;      // 8 per land cell: a land cell, or ~(cell of the map) in the sea
            readonly float[] sea;     // 8 per land cell: the height of that sea, 0 at most
            readonly int[] shore;     // land cells that touch the sea
            readonly bool[] queued;
            readonly Node[] heap;

            public Flow(float[] h, int res)
            {
                var id = new int[res * res];
                int count = 0;
                for (int j = 1; j < res - 1; j++)
                    for (int k = j * res + 1, end = j * res + res - 1; k < end; k++)
                        if (h[k] > 0f) id[k] = ++count;   // 0: the sea
                cell = new int[count]; order = new int[count]; rcv = new int[count];
                dist = new float[count]; filled = new float[count]; area = new float[count];
                near = new int[count * 8];
                sea = new float[count * 8];
                queued = new bool[count];
                heap = new Node[count];
                int[] step = { -1, 1, -res, res, -res - 1, -res + 1, res - 1, res + 1 };   // straight ones first
                var touch = new int[count];
                int touching = 0;
                for (int k = 0; k < id.Length; k++)
                {
                    int c = id[k] - 1;
                    if (c < 0) continue;
                    cell[c] = k;
                    bool wet = false;
                    for (int o = 0; o < 8; o++)
                    {
                        int nb = k + step[o];
                        if (id[nb] > 0) { near[c * 8 + o] = id[nb] - 1; continue; }
                        near[c * 8 + o] = ~nb;
                        sea[c * 8 + o] = Math.Min(0f, h[nb]);
                        wet = true;
                    }
                    if (wet) touch[touching++] = c;
                }
                Array.Resize(ref touch, touching);
                shore = touch;
            }

            /// <param name="land">heights of the land cells, all over 0</param>
            public void Run(float[] land, float eps)
            {
                var heap = this.heap; var filled = this.filled; var near = this.near; var queued = this.queued; var order = this.order;
                Array.Copy(land, filled, filled.Length);
                Array.Clear(queued, 0, queued.Length);
                int heapN = 0;
                done = 0;
                foreach (int c in shore) { queued[c] = true; Push(heap, heapN++, filled[c], c); }
                float diagonal = eps * 1.41421356f;
                while (heapN > 0)
                {
                    int c = heap[0].val;
                    heapN--;
                    // the last one goes down from the top
                    var last = heap[heapN];
                    int at = 0;
                    while (true)
                    {
                        int l = 2 * at + 1;
                        if (l >= heapN) break;
                        var child = heap[l];
                        if (l + 1 < heapN)
                        {
                            var other = heap[l + 1];
                            if (other.key < child.key) { child = other; l++; }
                        }
                        if (child.key >= last.key) break;
                        heap[at] = child;
                        at = l;
                    }
                    heap[at] = last;

                    order[done++] = c;
                    float fc = filled[c];
                    for (int o = 0, q = c * 8; o < 8; o++, q++)
                    {
                        int nb = near[q];
                        if (nb < 0 || queued[nb]) continue;
                        queued[nb] = true;
                        float step = o < 4 ? eps : diagonal;
                        if (filled[nb] < fc + step) filled[nb] = fc + step;
                        Push(heap, heapN++, filled[nb], nb);
                    }
                }

                // receivers: the steepest way down the filled surface (the sea counts as 0)
                const int Piece = 8192;
                Parallel.For(0, (cell.Length + Piece - 1) / Piece, MapThreads.Options, p =>
                {
                    for (int c = p * Piece, end = Math.Min(cell.Length, c + Piece); c < end; c++)
                    {
                        float fk = filled[c], bestS = 0f, bd = 1f;
                        int best = None;
                        for (int o = 0, q = c * 8; o < 8; o++, q++)
                        {
                            int nb = near[q];
                            float low = nb < 0 ? sea[q] : filled[nb];
                            if (fk - low <= bestS) continue;
                            float len = o < 4 ? 1f : 1.41421356f;
                            float s = (fk - low) / len;
                            if (s > bestS) { bestS = s; best = nb; bd = len; }
                        }
                        rcv[c] = best;
                        dist[c] = bd;
                        area[c] = 1f;
                    }
                });
                // drainage area, highest first
                for (int q = done - 1; q >= 0; q--)
                {
                    int c = order[q], r = rcv[c];
                    if (r >= 0) area[r] += area[c];
                }
            }

            static void Push(Node[] heap, int c, float key, int val)
            {
                while (c > 0)
                {
                    int p = (c - 1) >> 1;
                    var up = heap[p];
                    if (up.key <= key) break;
                    heap[c] = up;
                    c = p;
                }
                heap[c].key = key; heap[c].val = val;
            }
        }

        /// <summary>True if the cell is a land cell of this drainage (has a receiver).</summary>
        public bool IsLand(int k) => rcv[k] >= 0;
    }
}
