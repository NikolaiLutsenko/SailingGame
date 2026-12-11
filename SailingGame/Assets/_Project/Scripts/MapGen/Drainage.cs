using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Where the water of every land cell goes (generator v16, MECHANICS.md M19.27). Plain "steepest neighbour"
    /// drainage stops in every pit of the height field: on seed 16 only 52 % of the land reached the sea and the
    /// largest catchment was 28 ha of a 1980 ha island, so there were no trunk valleys, only a comb of short gullies.
    /// Here the pits are filled first (Priority-Flood with a tiny slope, Barnes et al. 2014): the land is flooded from
    /// the sea upward, lowest cell first, and a cell lower than the way it was reached is raised to just above it. On
    /// that filled surface every land cell has a lower neighbour, so its water runs to the sea whatever the pits.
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

        static readonly int[] Dx = { -1, 1, 0, 0, -1, 1, -1, 1 };
        static readonly int[] Dy = { 0, 0, -1, 1, -1, -1, 1, 1 };

        /// <param name="h">heights, row-major; land is h &gt; 0, anything else (and the map's edge) is the sea</param>
        /// <param name="eps">rise per cell given to a filled pit, in height units (so that it still drains)</param>
        public static Drainage Compute(float[] h, int res, float eps)
        {
            int n = res * res;
            var d = new Drainage { rcv = new int[n], dist = new float[n], filled = (float[])h.Clone(), area = new float[n] };
            var state = new byte[n];   // 0 sea, 1 land not reached, 2 queued or done
            int landCount = 0;
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                    if (h[j * res + i] > 0f) { state[j * res + i] = 1; landCount++; }
            for (int k = 0; k < n; k++) d.rcv[k] = -1;
            d.order = new int[landCount];
            if (landCount == 0) return d;

            var heapKey = new float[landCount];
            var heapVal = new int[landCount];
            int heapN = 0;
            void Push(float key, int val)
            {
                int c = heapN++;
                while (c > 0)
                {
                    int p = (c - 1) >> 1;
                    if (heapKey[p] <= key) break;
                    heapKey[c] = heapKey[p]; heapVal[c] = heapVal[p];
                    c = p;
                }
                heapKey[c] = key; heapVal[c] = val;
            }
            int Pop()
            {
                int top = heapVal[0];
                heapN--;
                float key = heapKey[heapN]; int val = heapVal[heapN];
                int c = 0;
                while (true)
                {
                    int l = 2 * c + 1;
                    if (l >= heapN) break;
                    if (l + 1 < heapN && heapKey[l + 1] < heapKey[l]) l++;
                    if (heapKey[l] >= key) break;
                    heapKey[c] = heapKey[l]; heapVal[c] = heapVal[l];
                    c = l;
                }
                heapKey[c] = key; heapVal[c] = val;
                return top;
            }

            // the shore: land cells that touch the sea
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    if (state[k] != 1) continue;
                    for (int o = 0; o < 8; o++)
                        if (state[k + Dy[o] * res + Dx[o]] == 0) { state[k] = 2; Push(h[k], k); break; }
                }
            int done = 0;
            while (heapN > 0)
            {
                int c = Pop();
                d.order[done++] = c;
                float fc = d.filled[c];
                for (int o = 0; o < 8; o++)
                {
                    int nb = c + Dy[o] * res + Dx[o];
                    if (state[nb] != 1) continue;
                    state[nb] = 2;
                    float step = o < 4 ? eps : eps * 1.41421356f;
                    if (d.filled[nb] < fc + step) d.filled[nb] = fc + step;
                    Push(d.filled[nb], nb);
                }
            }
            if (done < landCount) Array.Resize(ref d.order, done);   // land that touches no sea at all (never on a map)

            // receivers: the steepest way down the filled surface (the sea counts as 0)
            foreach (int k in d.order)
            {
                float fk = d.filled[k], bestS = 0f;
                int best = -1; float bd = 1f;
                for (int o = 0; o < 8; o++)
                {
                    int nb = k + Dy[o] * res + Dx[o];
                    float len = o < 4 ? 1f : 1.41421356f;
                    float low = state[nb] == 0 ? Math.Min(0f, d.filled[nb]) : d.filled[nb];
                    float s = (fk - low) / len;
                    if (s > bestS) { bestS = s; best = nb; bd = len; }
                }
                d.rcv[k] = best;
                d.dist[k] = bd;
                d.area[k] = 1f;
            }
            // drainage area, highest first
            for (int q = d.order.Length - 1; q >= 0; q--)
            {
                int k = d.order[q], r = d.rcv[k];
                if (r >= 0 && state[r] != 0) d.area[r] += d.area[k];
            }
            return d;
        }

        /// <summary>True if the cell is a land cell of this drainage (has a receiver).</summary>
        public bool IsLand(int k) => rcv[k] >= 0;
    }
}
