using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Ways by sea over the career world (MECHANICS.md M22.7). The world in 100 m cells: a cell any coast passes through is
    /// land, so a way through the other cells cannot touch a shore. Cells beside land cost more: a way keeps off the coast
    /// where there is room. Not for two threads at once.
    /// </summary>
    public sealed class WorldRoute
    {
        public const float Cell = 100f;
        const byte Free = 0, Near = 1, Shut = 2, Unseen = 3;
        /// <summary>A metre beside the shore costs as many in the open.</summary>
        const float NearCost = 4f;

        readonly int n;
        readonly byte[] cells;
        readonly float[] cost;
        readonly byte[] from;       // the step that led here
        readonly ushort[] found;    // the search a cell's numbers belong to
        ushort search;
        static readonly int[] StepX = { 1, -1, 0, 0, 1, 1, -1, -1 }, StepY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        public WorldRoute(WorldData w)
        {
            n = (int)Math.Ceiling(w.size / Cell);
            cells = new byte[n * n];
            cost = new float[n * n];
            from = new byte[n * n];
            found = new ushort[n * n];
            var land = new byte[n * n];
            foreach (var rings in WorldRaster.Lands(w))
            {
                WorldRaster.Fill(rings, n * Cell, n, land, 1);
                foreach (var r in rings)
                    for (int a = 0; a < r.Length; a += 2)
                    {
                        int b = a + 2 < r.Length ? a + 2 : 0;
                        WorldRaster.Walk(G(r[a]), G(r[a + 1]), G(r[b]), G(r[b + 1]), (x, y, _) =>
                        {
                            if (x >= 0 && y >= 0 && x < n && y < n) land[y * n + x] = 1;
                            return true;
                        });
                    }
            }
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    byte c = Unseen;
                    if (land[y * n + x] != 0 || x == 0 || y == 0 || x == n - 1 || y == n - 1) c = Shut;   // the map's edge too
                    cells[y * n + x] = c;
                }
            // only the sea the ports lie on: not a lake, nor a lagoon without a way in
            var queue = new Queue<int>();
            foreach (var p in w.ports)
            {
                int k = Index(p.site.anchorX, p.site.anchorZ);
                if (k < 0 || cells[k] != Unseen || queue.Count > 0) continue;
                cells[k] = Free;
                queue.Enqueue(k);
                break;
            }
            while (queue.Count > 0)
            {
                int k = queue.Dequeue();
                for (int s = 0; s < 4; s++)
                {
                    int o = k + StepX[s] + StepY[s] * n;
                    if (cells[o] != Unseen) continue;
                    cells[o] = Free;
                    queue.Enqueue(o);
                }
            }
            for (int k = 0; k < cells.Length; k++)
            {
                if (cells[k] == Unseen) cells[k] = Shut;
                if (cells[k] != Free) continue;
                for (int s = 0; s < 8; s++)
                    if (land[k + StepX[s] + StepY[s] * n] != 0) { cells[k] = Near; break; }
            }
        }

        double G(double world) => world / Cell + n * 0.5;
        float W(int cell) => (cell + 0.5f - n * 0.5f) * Cell;

        int Index(double x, double z)
        {
            int i = (int)Math.Floor(G(x)), j = (int)Math.Floor(G(z));
            return i < 0 || j < 0 || i >= n || j >= n ? -1 : j * n + i;
        }

        /// <summary>The point itself if a ship can be there, or the nearest place where she can.</summary>
        public (float x, float z) Water(float x, float z)
        {
            int k = Index(x, z);
            if (k >= 0 && cells[k] < Shut) return (x, z);
            int ci = Math.Min(n - 1, Math.Max(0, (int)Math.Floor(G(x)))), cj = Math.Min(n - 1, Math.Max(0, (int)Math.Floor(G(z))));
            double best = double.MaxValue;
            int at = -1;
            for (int r = 1; r < n && r * r <= best; r++)   // ring by ring; a cell of ring r is at least r away
                for (int j = Math.Max(0, cj - r); j <= Math.Min(n - 1, cj + r); j++)
                    for (int i = ci - r; i <= ci + r; i += Math.Abs(j - cj) == r ? 1 : 2 * r)
                    {
                        if (i < 0 || i >= n || cells[j * n + i] >= Shut) continue;
                        double d = (double)(i - ci) * (i - ci) + (double)(j - cj) * (j - cj);
                        if (d < best) { best = d; at = j * n + i; }
                    }
            return at < 0 ? (x, z) : (W(at % n), W(at / n));
        }

        /// <summary>The way from one point to another, both ends included; an end no ship can be at is moved by
        /// <see cref="Water"/>. Null: there is no way.</summary>
        public List<(float x, float z)> Find(float x0, float z0, float x1, float z1)
        {
            var a = Water(x0, z0);
            var b = Water(x1, z1);
            var way = new List<(float x, float z)> { a };
            if (Line(a, b, out float direct, out bool open) && open) { way.Add(b); return way; }
            int start = Index(a.x, a.z), goal = Index(b.x, b.z);
            if (!Search(start, goal)) return null;
            var back = new List<(float x, float z)> { b };
            for (int k = goal; ; k -= StepX[from[k]] + StepY[from[k]] * n)
            {
                back.Add((W(k % n), W(k / n)));
                if (k == start) break;
            }
            for (int i = back.Count - 1; i >= 0; i--) way.Add(back[i]);
            // straight wherever a straight line is no dearer than the steps; twice: the first pass stops at every bend
            return Straighten(Straighten(way));
        }

        bool Search(int start, int goal)
        {
            if (++search == 0) { Array.Clear(found, 0, found.Length); search = 1; }
            int gx = goal % n, gy = goal / n;
            var heap = new Heap();
            found[start] = search;
            cost[start] = 0f;
            heap.Push(0f, start, 0f);
            while (heap.Count > 0)
            {
                heap.Pop(out int k, out float was);
                if (was > cost[k]) continue;   // reached cheaper since
                if (k == goal) return true;
                for (int s = 0; s < 8; s++)
                {
                    int o = k + StepX[s] + StepY[s] * n;
                    if (cells[o] >= Shut) continue;
                    if (s >= 4 && (cells[k + StepX[s]] >= Shut || cells[k + StepY[s] * n] >= Shut)) continue;   // not over a corner of land
                    float c = was + (s < 4 ? 1f : 1.41421356f) * 0.5f * (Price(cells[k]) + Price(cells[o]));
                    if (found[o] == search && cost[o] <= c) continue;
                    found[o] = search;
                    cost[o] = c;
                    from[o] = (byte)s;
                    int dx = Math.Abs(o % n - gx), dy = Math.Abs(o / n - gy);
                    heap.Push(c + Math.Max(dx, dy) + 0.41421356f * Math.Min(dx, dy), o, c);
                }
            }
            return false;
        }

        static float Price(byte cell) => cell == Near ? NearCost : 1f;

        /// <summary>The price of a straight line; false: it crosses land. Open: it keeps off the shore all the way.</summary>
        bool Line((float x, float z) a, (float x, float z) b, out float price, out bool open)
        {
            double sum = 0;
            bool clear = true;
            bool ok = WorldRaster.Walk(G(a.x), G(a.z), G(b.x), G(b.z), (x, y, length) =>
            {
                if (x < 0 || y < 0 || x >= n || y >= n) return false;
                byte c = cells[y * n + x];
                if (c >= Shut) return false;
                if (c == Near) clear = false;
                sum += length * Price(c);
                return true;
            });
            price = (float)sum;
            open = clear;
            return ok;
        }

        List<(float x, float z)> Straighten(List<(float x, float z)> way)
        {
            var result = new List<(float x, float z)> { way[0] };
            int at = 0;
            float along = 0f;   // the price of the steps from «at»
            for (int i = 1; i < way.Count; i++)
            {
                Line(way[i - 1], way[i], out float step, out _);
                along += step;
                if (i - at < 2) continue;
                if (Line(way[at], way[i], out float straight, out _) && straight <= along + 0.01f) continue;
                at = i - 1;
                result.Add(way[at]);
                along = step;
            }
            result.Add(way[way.Count - 1]);
            return result;
        }

        sealed class Heap
        {
            float[] key = new float[1024], cost = new float[1024];
            int[] cell = new int[1024];
            public int Count { get; private set; }

            public void Push(float k, int c, float g)
            {
                if (Count == key.Length)
                {
                    Array.Resize(ref key, Count * 2); Array.Resize(ref cell, Count * 2); Array.Resize(ref cost, Count * 2);
                }
                int i = Count++;
                while (i > 0)
                {
                    int up = (i - 1) / 2;
                    if (key[up] <= k) break;
                    key[i] = key[up]; cell[i] = cell[up]; cost[i] = cost[up];
                    i = up;
                }
                key[i] = k; cell[i] = c; cost[i] = g;
            }

            public void Pop(out int c, out float g)
            {
                c = cell[0]; g = cost[0];
                int last = --Count;
                float k = key[last];
                int lc = cell[last];
                float lg = cost[last];
                int i = 0;
                while (true)
                {
                    int down = 2 * i + 1;
                    if (down >= last) break;
                    if (down + 1 < last && key[down + 1] < key[down]) down++;
                    if (key[down] >= k) break;
                    key[i] = key[down]; cell[i] = cell[down]; cost[i] = cost[down];
                    i = down;
                }
                key[i] = k; cell[i] = lc; cost[i] = lg;
            }
        }
    }
}
