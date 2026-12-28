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
        // squares of Wide × Wide cells: 0 — a ship can pass there, 1 — only beside a shore, 2 — not at all
        const int Wide = 4;
        readonly int m;
        readonly byte[] wide;
        readonly bool[] east, north;   // a ship can go over to the next square
        /// <summary>Of the cells looked at in this search: the cost, and the step that led here.</summary>
        readonly Dictionary<int, (float cost, byte from)> seen = new Dictionary<int, (float, byte)>();
        static readonly int[] StepX = { 1, -1, 0, 0, 1, 1, -1, -1 }, StepY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        public WorldRoute(WorldData w)
        {
            n = (int)Math.Ceiling(w.size / Cell);
            cells = new byte[n * n];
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
            m = (n + Wide - 1) / Wide;
            wide = new byte[m * m];
            Array.Fill(wide, Shut);
            for (int k = 0; k < cells.Length; k++)
            {
                int q = k / n / Wide * m + k % n / Wide;
                if (cells[k] < wide[q]) wide[q] = cells[k];
            }
            east = new bool[m * m];
            north = new bool[m * m];
            for (int k = 0; k < cells.Length; k++)
            {
                if (cells[k] >= Shut) continue;   // (the map's rim is shut: the neighbours are there)
                int x = k % n, y = k / n, q = y / Wide * m + x / Wide;
                if (x % Wide == Wide - 1 && cells[k + 1] < Shut) east[q] = true;
                if (y % Wide == Wide - 1 && cells[k + n] < Shut) north[q] = true;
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
            for (int k = goal; ; k -= StepX[seen[k].from] + StepY[seen[k].from] * n)
            {
                back.Add((W(k % n), W(k / n)));
                if (k == start) break;
            }
            for (int i = back.Count - 1; i >= 0; i--) way.Add(back[i]);
            // straight wherever a straight line is no dearer than the steps; twice: the first pass stops at every bend
            return Straighten(Straighten(way));
        }

        /// <summary>How far the goal is from every square, in cells: a rough way round the lands, so that the search among
        /// the cells looks only along it. Squares dearer than the start by a margin are not reckoned.</summary>
        float[] Rough(int start, int goal, out float farthest)
        {
            var d = new float[m * m];
            Array.Fill(d, float.MaxValue);
            int from = start / n / Wide * m + start % n / Wide, to = goal / n / Wide * m + goal % n / Wide;
            var heap = new Heap();
            d[to] = 0f;
            heap.Push(0f, to, 0f);
            farthest = 0f;
            float stop = float.MaxValue;
            while (heap.Count > 0)
            {
                heap.Pop(out int k, out float was);
                if (was > d[k]) continue;
                farthest = was;
                if (was > stop) break;
                if (k == from) stop = was + 400f;
                int x = k % m, y = k / m;
                for (int s = 0; s < 8; s++)
                {
                    int a = x + StepX[s], b = y + StepY[s], o = b * m + a;
                    if (a < 0 || b < 0 || a >= m || b >= m || wide[o] >= Shut) continue;
                    if (s < 4 ? !Side(k, s) : !(Side(k, StepX[s] > 0 ? 0 : 1) && Side(k + StepX[s], StepY[s] > 0 ? 2 : 3)
                                             || Side(k, StepY[s] > 0 ? 2 : 3) && Side(k + StepY[s] * m, StepX[s] > 0 ? 0 : 1))) continue;
                    float c = was + (s < 4 ? 1f : 1.41421356f) * Wide * 0.5f * (Price(wide[k]) + Price(wide[o]));
                    if (c >= d[o]) continue;
                    d[o] = c;
                    heap.Push(c, o, c);
                }
            }
            return d;

            bool Side(int k, int s) => s == 0 ? east[k] : s == 1 ? east[k - 1] : s == 2 ? north[k] : north[k - m];
        }

        bool Search(int start, int goal)
        {
            seen.Clear();
            var rough = Rough(start, goal, out float farthest);
            var heap = new Heap();
            seen[start] = (0f, 0);
            heap.Push(0f, start, 0f);
            while (heap.Count > 0)
            {
                heap.Pop(out int k, out float was);
                if (was > seen[k].cost) continue;   // reached cheaper since
                if (k == goal) return true;
                for (int s = 0; s < 8; s++)
                {
                    int o = k + StepX[s] + StepY[s] * n;
                    if (cells[o] >= Shut) continue;
                    if (s >= 4 && (cells[k + StepX[s]] >= Shut || cells[k + StepY[s] * n] >= Shut)) continue;   // not over a corner of land
                    float c = was + (s < 4 ? 1f : 1.41421356f) * 0.5f * (Price(cells[k]) + Price(cells[o]));
                    if (seen.TryGetValue(o, out var old) && old.cost <= c + 0.5f) continue;   // (not again for next to nothing)
                    seen[o] = (c, (byte)s);
                    heap.Push(c + Left(o), o, c);
                }
            }
            return false;

            // more than it is: of many ways nearly as good the search follows one (0.6 % longer, 10 times sooner)
            float Left(int o)
            {
                float fx = (o % n + 0.5f) / Wide - 0.5f, fy = (o / n + 0.5f) / Wide - 0.5f;
                int x = Math.Max(0, Math.Min(m - 2, (int)fx)), y = Math.Max(0, Math.Min(m - 2, (int)fy));
                float u = Math.Max(0f, Math.Min(1f, fx - x)), v = Math.Max(0f, Math.Min(1f, fy - y));
                float here = Math.Min(farthest, rough[o / n / Wide * m + o % n / Wide]);
                float At(int q) => rough[q] < float.MaxValue ? Math.Min(farthest, rough[q]) : here;   // over land: as here
                float d = (At(y * m + x) * (1f - u) + At(y * m + x + 1) * u) * (1f - v) + (At((y + 1) * m + x) * (1f - u) + At((y + 1) * m + x + 1) * u) * v;
                return d * 1.1f;
            }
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
