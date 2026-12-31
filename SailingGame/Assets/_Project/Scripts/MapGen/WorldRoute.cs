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
        const byte Free = 0, Near = 1, Shoal = 2, Shut = 3, Unseen = 4;
        /// <summary>A metre beside the shore costs as many in the open.</summary>
        const float NearCost = 4f;
        /// <summary>A metre over water too shallow for her: only where there is no other way, as into a port she is too deep for.</summary>
        const float ShoalCost = 40f;

        readonly int n;
        readonly byte[] cells;
        // squares of Wide × Wide cells: the best of them
        const int Wide = 4;
        readonly int m;
        readonly byte[] wide;
        readonly byte[] east, north;   // the best cells by which a ship can go over to the next square
        /// <summary>Of the cells looked at in this search: the cost, and the step that led here.</summary>
        readonly Dictionary<int, (float cost, byte from)> seen = new Dictionary<int, (float, byte)>();
        static readonly int[] StepX = { 1, -1, 0, 0, 1, 1, -1, -1 }, StepY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        /// <param name="depth">she grounds in water shallower than this, m (ShipCollisions.SafeDepth); 0 — nowhere</param>
        public WorldRoute(WorldData w, float depth = 0f)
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
            if (depth > 0f && WorldFloor.Of(w) is WorldFloor floor)
            {
                float by = floor.n / (float)n;
                System.Threading.Tasks.Parallel.For(0, n, MapThreads.Options, y =>
                {
                    for (int x = 0; x < n; x++)
                        if (cells[y * n + x] < Shoal && floor.At((x + 0.5f) * by, (y + 0.5f) * by, out float water, out _, out _) && water < depth) cells[y * n + x] = Shoal;
                });
                OneSea();
            }
            m = (n + Wide - 1) / Wide;
            wide = new byte[m * m];
            Array.Fill(wide, Shut);
            for (int k = 0; k < cells.Length; k++)
            {
                int q = k / n / Wide * m + k % n / Wide;
                if (cells[k] < wide[q]) wide[q] = cells[k];
            }
            east = new byte[m * m];
            north = new byte[m * m];
            Array.Fill(east, Shut);
            Array.Fill(north, Shut);
            for (int k = 0; k < cells.Length; k++)
            {
                if (cells[k] >= Shut) continue;   // (the map's rim is shut: the neighbours are there)
                int x = k % n, y = k / n, q = y / Wide * m + x / Wide;
                if (x % Wide == Wide - 1) east[q] = Math.Min(east[q], Math.Max(cells[k], cells[k + 1]));
                if (y % Wide == Wide - 1) north[q] = Math.Min(north[q], Math.Max(cells[k], cells[k + n]));
            }
        }

        /// <summary>The largest water she is afloat in stays; the pools among the shoals count as shoals. So in what stays there is
        /// a way from anywhere to anywhere, and the search never looks among the shoals.</summary>
        void OneSea()
        {
            const byte Seen = 16;
            var line = new int[cells.Length];
            int Fill(int from, Func<byte, bool> suits, Func<byte, byte> made)
            {
                int put = 0, got = 0;
                line[put++] = from;
                cells[from] = made(cells[from]);
                while (got < put)
                {
                    int k = line[got++];
                    for (int s = 0; s < 4; s++)
                    {
                        int o = k + StepX[s] + StepY[s] * n;   // (the map's rim is shut)
                        if (!suits(cells[o])) continue;
                        cells[o] = made(cells[o]);
                        line[put++] = o;
                    }
                }
                return put;
            }
            int best = -1, most = 0;
            for (int k = 0; k < cells.Length; k++)
            {
                if (cells[k] >= Shoal) continue;
                int size = Fill(k, c => c < Shoal, c => (byte)(c | Seen));
                if (size > most) { most = size; best = k; }
            }
            if (best >= 0) Fill(best, c => (c & Seen) != 0, c => (byte)(c & ~Seen));
            for (int k = 0; k < cells.Length; k++) if ((cells[k] & Seen) != 0) cells[k] = Shoal;
        }

        /// <summary>Out of the shoals by the least of them: the cells from this one to the first of the open water, or to
        /// <paramref name="other"/> if that is nearer. Null: there is no way out.</summary>
        List<int> Out(int from, int other)
        {
            seen.Clear();
            var heap = new Heap();
            seen[from] = (0f, 0);
            heap.Push(0f, from, 0f);
            while (heap.Count > 0)
            {
                heap.Pop(out int k, out float was);
                if (was > seen[k].cost) continue;
                if (cells[k] < Shoal || k == other)
                {
                    var way = new List<int> { k };
                    while (k != from) { int s = seen[k].from; way.Add(k -= StepX[s] + StepY[s] * n); }
                    way.Reverse();
                    return way;
                }
                for (int s = 0; s < 8; s++)
                {
                    int o = k + StepX[s] + StepY[s] * n;
                    if (cells[o] >= Shut || s >= 4 && (cells[k + StepX[s]] >= Shut || cells[k + StepY[s] * n] >= Shut)) continue;
                    float c = was + (s < 4 ? 1f : 1.41421356f);
                    if (seen.TryGetValue(o, out var old) && old.cost <= c) continue;
                    seen[o] = (c, (byte)s);
                    heap.Push(c, o, c);
                }
            }
            return null;
        }

        /// <summary>How much of a way goes over water too shallow for her, m.</summary>
        public float OverShoals(List<(float x, float z)> way)
        {
            double sum = 0;
            for (int i = 1; i < way.Count; i++)
                WorldRaster.Walk(G(way[i - 1].x), G(way[i - 1].z), G(way[i].x), G(way[i].z), (x, y, length) =>
                {
                    if (x >= 0 && y >= 0 && x < n && y < n && cells[y * n + x] == Shoal) sum += length;
                    return true;
                });
            return (float)(sum * Cell);
        }

        // ------------------------------------------------------------------ straits shut for a search (Detour, #386)

        readonly List<(int cell, byte was)> shutCells = new List<(int, byte)>(), shutWide = new List<(int, byte)>();
        const int MostSeen = 3000000;   // with a strait shut there may be no way at all: not the whole sea cell by cell

        /// <summary>Until <see cref="Reopen"/> no way crosses this line; its ends are carried on to the shore.</summary>
        public void Bar(float ax, float az, float bx, float bz)
        {
            float d = (float)Math.Sqrt(Sq(bx - ax) + Sq(bz - az)), ex = d > 1f ? (bx - ax) / d : 1f, ez = d > 1f ? (bz - az) / d : 0f;
            ToShore(ref ax, ref az, -ex, -ez);
            ToShore(ref bx, ref bz, ex, ez);
            WorldRaster.Walk(G(ax), G(az), G(bx), G(bz), (x, y, _) =>
            {
                if (x < 0 || y < 0 || x >= n || y >= n) return true;
                int k = y * n + x, q = y / Wide * m + x / Wide;
                if (cells[k] >= Shut) return true;
                shutCells.Add((k, cells[k]));
                cells[k] = Shut;
                if (wide[q] < Shut) { shutWide.Add((q, wide[q])); wide[q] = Shut; }
                return true;
            });

            void ToShore(ref float x, ref float z, float dx, float dz)
            {
                for (int i = 0; i < 12; i++)
                {
                    int k = Index(x, z);
                    if (k < 0 || cells[k] >= Shoal) return;
                    x += dx * Cell * 0.5f; z += dz * Cell * 0.5f;
                }
            }
        }

        public void Reopen()
        {
            for (int i = shutCells.Count - 1; i >= 0; i--) cells[shutCells[i].cell] = shutCells[i].was;
            for (int i = shutWide.Count - 1; i >= 0; i--) wide[shutWide[i].cell] = shutWide[i].was;
            shutCells.Clear();
            shutWide.Clear();
        }

        static float Sq(float v) => v * v;

        /// <summary>How far a point is off a way, m.</summary>
        public static float Off(List<(float x, float z)> way, float x, float z)
        {
            float best = float.MaxValue;
            for (int i = 1; i < way.Count; i++)
            {
                float dx = way[i].x - way[i - 1].x, dz = way[i].z - way[i - 1].z, l = dx * dx + dz * dz;
                float t = l > 0f ? Math.Max(0f, Math.Min(1f, ((x - way[i - 1].x) * dx + (z - way[i - 1].z) * dz) / l)) : 0f;
                best = Math.Min(best, Sq(x - way[i - 1].x - dx * t) + Sq(z - way[i - 1].z - dz * t));
            }
            return (float)Math.Sqrt(best);
        }

        /// <summary>The narrowest place of a way, from shore to shore, where it goes elsewhere than the other one.</summary>
        public bool Narrowest(List<(float x, float z)> way, List<(float x, float z)> other, out (float x, float z) a, out (float x, float z) b)
        {
            const float Reach = 20000f, Step = 200f;
            a = b = default;
            var at = WorldTacks.Lengths(way);
            float end = at[at.Length - 1], best = float.MaxValue;
            for (float s = 1500f; s < end - 1500f; s += Step)
            {
                var p = WorldTacks.On(way, at, s);
                if (Off(other, p.x, p.z) < 2000f) continue;
                var q = WorldTacks.On(way, at, s + 100f);
                var o = WorldTacks.On(way, at, s - 100f);
                double course = Math.Atan2(q.x - o.x, q.z - o.z);
                for (int t = -1; t <= 1; t++)
                {
                    double turn = course + Math.PI / 2 + t * Math.PI / 6;
                    float sx = (float)Math.Sin(turn), sz = (float)Math.Cos(turn), r = Shore(sx, sz), l = Shore(-sx, -sz);
                    if (r >= Reach || l >= Reach || r + l >= best) continue;
                    best = r + l;
                    a = (p.x + sx * r, p.z + sz * r);
                    b = (p.x - sx * l, p.z - sz * l);
                }

                float Shore(float dx, float dz)
                {
                    for (float d = 0f; d < Reach; d += Cell * 0.7f)
                    {
                        int k = Index(p.x + dx * d, p.z + dz * d);
                        if (k < 0 || cells[k] >= Shoal) return d;
                    }
                    return Reach;
                }
            }
            return best < float.MaxValue;
        }

        double G(double world) => world / Cell + n * 0.5;
        float W(int cell) => (cell + 0.5f - n * 0.5f) * Cell;

        int Index(double x, double z)
        {
            int i = (int)Math.Floor(G(x)), j = (int)Math.Floor(G(z));
            return i < 0 || j < 0 || i >= n || j >= n ? -1 : j * n + i;
        }

        /// <summary>The point itself if a ship can be there, or the nearest place where she can.</summary>
        /// <param name="afloat">nor on a shoal of hers</param>
        public (float x, float z) Water(float x, float z, bool afloat = false)
        {
            byte bar = afloat ? Shoal : Shut;
            int k = Index(x, z);
            if (k >= 0 && cells[k] < bar) return (x, z);
            int ci = Math.Min(n - 1, Math.Max(0, (int)Math.Floor(G(x)))), cj = Math.Min(n - 1, Math.Max(0, (int)Math.Floor(G(z))));
            double best = double.MaxValue;
            int at = -1;
            for (int r = 1; r < n && r * r <= best; r++)   // ring by ring; a cell of ring r is at least r away
                for (int j = Math.Max(0, cj - r); j <= Math.Min(n - 1, cj + r); j++)
                    for (int i = ci - r; i <= ci + r; i += Math.Abs(j - cj) == r ? 1 : 2 * r)
                    {
                        if (i < 0 || i >= n || cells[j * n + i] >= bar) continue;
                        double d = (double)(i - ci) * (i - ci) + (double)(j - cj) * (j - cj);
                        if (d < best) { best = d; at = j * n + i; }
                    }
            return at < 0 ? (x, z) : (W(at % n), W(at / n));
        }

        /// <summary>The way from one point to another, both ends included; an end no ship can be at is moved by
        /// <see cref="Water"/>. Null: there is no way.</summary>
        /// <param name="open">she is to stop in the open sea, not in a port: never on a shoal of hers</param>
        public List<(float x, float z)> Find(float x0, float z0, float x1, float z1, bool open = false)
        {
            var a = Water(x0, z0);
            var b = Water(x1, z1, open);
            var way = new List<(float x, float z)> { a };
            if (Line(a, b, out float direct, out bool clear) && clear) { way.Add(b); return way; }
            int start = Index(a.x, a.z), goal = Index(b.x, b.z);
            var leave = Out(start, goal);
            if (leave == null) return null;
            foreach (int k in leave) way.Add((W(k % n), W(k / n)));
            start = leave[leave.Count - 1];
            if (start != goal)
            {
                var come = Out(goal, start);
                if (come == null) return null;
                come.Reverse();
                if (!Search(start, come[0])) return null;
                var back = new List<int>();
                for (int k = come[0]; k != start; k -= StepX[seen[k].from] + StepY[seen[k].from] * n) back.Add(k);
                for (int i = back.Count - 1; i >= 0; i--) way.Add((W(back[i] % n), W(back[i] / n)));
                for (int i = 1; i < come.Count; i++) way.Add((W(come[i] % n), W(come[i] / n)));
            }
            way.Add(b);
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
                    if (a < 0 || b < 0 || a >= m || b >= m || wide[o] >= Shoal) continue;
                    byte side = s < 4 ? Side(k, s) : Math.Min(Math.Max(Side(k, StepX[s] > 0 ? 0 : 1), Side(k + StepX[s], StepY[s] > 0 ? 2 : 3)),
                                                              Math.Max(Side(k, StepY[s] > 0 ? 2 : 3), Side(k + StepY[s] * m, StepX[s] > 0 ? 0 : 1)));
                    if (side >= Shoal) continue;
                    float c = was + (s < 4 ? 1f : 1.41421356f) * Wide * 0.5f * (Price(wide[k]) + Price(wide[o]));
                    if (c >= d[o]) continue;
                    d[o] = c;
                    heap.Push(c, o, c);
                }
            }
            return d;

            byte Side(int k, int s) => s == 0 ? east[k] : s == 1 ? east[k - 1] : s == 2 ? north[k] : north[k - m];
        }

        bool Search(int start, int goal)
        {
            seen.Clear();
            var rough = Rough(start, goal, out float farthest);
            bool shut = shutCells.Count > 0;
            if (shut && rough[start / n / Wide * m + start % n / Wide] == float.MaxValue) return false;
            var heap = new Heap();
            seen[start] = (0f, 0);
            heap.Push(0f, start, 0f);
            while (heap.Count > 0)
            {
                heap.Pop(out int k, out float was);
                if (was > seen[k].cost) continue;   // reached cheaper since
                if (k == goal) return true;
                if (shut && seen.Count > MostSeen) return false;
                for (int s = 0; s < 8; s++)
                {
                    int o = k + StepX[s] + StepY[s] * n;
                    if (cells[o] >= Shoal) continue;
                    if (s >= 4 && (cells[k + StepX[s]] >= Shoal || cells[k + StepY[s] * n] >= Shoal)) continue;   // not over a corner of land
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

        static float Price(byte cell) => cell == Free ? 1f : cell == Near ? NearCost : ShoalCost;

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
                if (c != Free) clear = false;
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
