using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using SailingGame.Ship;
using static SailingGame.MapGen.SeabedFields;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The world of a new career (MECHANICS.md M22.1, #362): <see cref="WorldPlan"/> decides where land, ports and straits
    /// are, here its land becomes islands with passports and a mainland's coast. An island keeps the place and the coast it
    /// has on the sea floor; its heights, rocks, beaches and woods come from its archetype. x east, z north; the plan's
    /// rows go from north to south.
    /// </summary>
    public static class CareerWorld
    {
        const int N = WorldSeabed.N, M = WorldPlan.M;
        const float Cell = WorldSeabed.C * 1000f, Side = WorldSeabed.Side * 1000f;
        /// <summary>Smaller land without a port is not made, cells: the terrain sinks what is under 29 ha.</summary>
        const int LeastIsland = 8, LeastShore = 4;
        /// <summary>m; a grid of the terrain for more takes too long and too much memory.</summary>
        const float Longest = 18000f;
        /// <summary>The coast's own noise moves the shore by this at most, m.</summary>
        const float Rough = 200f;

        static float X(float j) => (j + 0.5f) * Cell - Side * 0.5f;
        static float Z(float i) => Side * 0.5f - (i + 0.5f) * Cell;
        // the plan's cells are twice as large
        static float X(WorldPlan.Spot s) => X(s.j * 2f + 0.5f);
        static float Z(WorldPlan.Spot s) => Z(s.i * 2f + 0.5f);

        sealed class Piece
        {
            public int id, count, i0 = int.MaxValue, i1, j0 = int.MaxValue, j1;
            public float peak;
            public readonly int[] plateau = new int[4];
            public List<Port> ports = new List<Port>();
            public IslandPassport p;
            public int group = -1;
        }

        /// <param name="trying">told the number of every try, from 1: a world nobody could live in is thrown away</param>
        public static WorldData Make(int seed, Action<int> trying = null)
        {
            var timer = Stopwatch.StartNew();
            var plan = WorldPlan.Make(seed, trying);
            var w = FromPlan(plan);
            w.generationSeconds = (float)timer.Elapsed.TotalSeconds;
            return w;
        }

        public static WorldData FromPlan(WorldPlan plan)
        {
            var floor = plan.seabed;
            ulong root = MapHash.Hash(MapHash.Hash((ulong)(uint)plan.seed, MapStream.World, 0x362UL), (ulong)plan.attempt);
            var s = new WorldSettings { size = Side };
            var w = new WorldData { seed = plan.seed, attempt = plan.attempt, size = Side, windAng = (float)Math.Atan2(-floor.windY, floor.windX) };

            var land = Where(k => floor.height[k] > 0f);
            var size = Label(land, N, N, true, out var label);
            // an island is made whole before it is seen, so a very long one is parted by narrow shallow channels
            for (int round = 0; round < 6 && Part(plan, land, size, label, root); round++) size = Label(land, N, N, true, out label);
            var pieces = Measure(floor, size, label);
            int main = 1;
            for (int k = 2; k < size.Length; k++) if (size[k] > size[main]) main = k;

            Ports(w, plan, pieces, label, main, root);
            var islands = new List<Piece>();
            var shore = new bool[size.Length];
            shore[main] = true;
            foreach (var q in pieces)
            {
                if (q == null || q.id == main) continue;
                if (IsShore(floor, label, q))
                {
                    shore[q.id] = q.count >= LeastShore;
                    foreach (var o in q.ports) Roadstead(floor, ref o.site, (int)((Side * 0.5f - o.site.z) / Cell), (int)((o.site.x + Side * 0.5f) / Cell), o.role);
                }
                else if (q.count >= LeastIsland || q.ports.Count > 0) islands.Add(q);
            }
            Mainland(w, floor, label, shore);
            // each on its own, so the order of the threads does not matter
            Parallel.For(0, islands.Count, MapThreads.Options, k => Raise(islands[k], floor, label, w.windAng, s, MapHash.Hash(root, 3, (ulong)islands[k].id)));
            islands.RemoveAll(q => q.p.outline.Length == 0 && q.ports.Count == 0);
            // west to east, so neighbours have neighbouring numbers
            islands.Sort((a, b) => a.p.x != b.p.x ? a.p.x.CompareTo(b.p.x) : a.p.z.CompareTo(b.p.z));
            for (int k = 0; k < islands.Count; k++)
            {
                islands[k].p.id = k;
                w.islands.Add(islands[k].p);
                foreach (var port in islands[k].ports) port.island = k;
            }
            Groups(w, plan, islands);
            Straits(w, plan);
            WorldNames.Give(w, MapHash.Hash(root, 4));
            w.floor = WorldFloor.Pack(floor);
            return w;
        }

        static bool[] Where(Func<int, bool> f)
        {
            var b = new bool[N * N];
            Rows(N, i => { for (int k = i * N; k < i * N + N; k++) b[k] = f(k); });
            return b;
        }

        static Piece[] Measure(WorldSeabed floor, int[] size, int[] label)
        {
            var all = new Piece[size.Length];
            for (int k = 0; k < label.Length; k++)
            {
                int l = label[k];
                if (l == 0) continue;
                var q = all[l] ??= new Piece { id = l, count = size[l] };
                int i = k / N, j = k % N;
                q.i0 = Math.Min(q.i0, i); q.i1 = Math.Max(q.i1, i);
                q.j0 = Math.Min(q.j0, j); q.j1 = Math.Max(q.j1, j);
                q.peak = Math.Max(q.peak, floor.height[k]);
                q.plateau[floor.plateau[k]]++;
            }
            return all;
        }

        /// <summary>Cuts every island longer than <see cref="Longest"/> across, where it is narrow, off its middle third at most and away
        /// from ports. False: there was none.</summary>
        static bool Part(WorldPlan plan, bool[] land, int[] size, int[] label, ulong root)
        {
            int main = 1;
            for (int k = 2; k < size.Length; k++) if (size[k] > size[main]) main = k;
            var cells = new Dictionary<int, List<int>>();
            for (int k = 0; k < label.Length; k++)
            {
                int l = label[k];
                if (l == 0 || l == main || size[l] * Cell < Longest) continue;
                if (!cells.TryGetValue(l, out var c)) cells[l] = c = new List<int>();
                c.Add(k);
            }
            bool any = false;
            foreach (var c in cells.Values)
            {
                double mi = c.Average(k => (double)(k / N)), mj = c.Average(k => (double)(k % N)), ii = 0, jj = 0, ij = 0;
                foreach (int k in c) { double a = k / N - mi, b = k % N - mj; ii += a * a; jj += b * b; ij += a * b; }
                double turn = 0.5 * Math.Atan2(2 * ij, jj - ii);
                float ax = (float)Math.Cos(turn), ay = (float)Math.Sin(turn);
                float lo = c.Min(k => Along(k, ax, ay)), hi = c.Max(k => Along(k, ax, ay));
                float Along(int k, float x, float y) => (float)(k % N - mj) * x + (float)(k / N - mi) * y;
                if ((hi - lo) * Cell < Longest || c.Count(k => plan.seabed.mark[k] >= WorldSeabed.Marsh) * 2 >= c.Count) continue;   // (the mainland has pieces of its own)
                ulong seed = MapHash.Hash(root, 9, (ulong)c[0]);
                float Wave(int k, float x, float y) => 3f * Noise2D.Fbm(seed, ((k / N - (float)mi) * x - (k % N - (float)mj) * y) / 14f, 0.5f, 2);
                var ports = plan.ports.Where(q => q.place < PortPlace.City).ToList();
                float best = float.MaxValue, bx = 0f, by = 0f, bo = 0f;
                for (int d = -3; d <= 3; d++)
                {
                    float x = (float)Math.Cos(turn + d * 0.15), y = (float)Math.Sin(turn + d * 0.15);
                    var across = new Dictionary<int, int>();
                    foreach (int k in c) { int o = (int)Math.Floor(Along(k, x, y) + Wave(k, x, y)); across.TryGetValue(o, out int had); across[o] = had + 1; }
                    for (int o = (int)(lo + (hi - lo) * 0.33f); o <= lo + (hi - lo) * 0.67f; o++)
                    {
                        across.TryGetValue(o, out int one); across.TryGetValue(o + 1, out int two);
                        float cost = one + two;
                        foreach (var q in ports)
                        {
                            float i = q.i * 2 - (float)mi, j = q.j * 2 - (float)mj;
                            if (Math.Abs(j * x + i * y - o) < 8f && Math.Abs(i * x - j * y) < 40f) cost += 1000f;
                        }
                        if (cost < best) { best = cost; bx = x; by = y; bo = o; }
                    }
                }
                foreach (int k in c)
                {
                    float o = Along(k, bx, by) + Wave(k, bx, by);
                    if (o >= bo - 0.25f && o < bo + 2f) land[k] = false;
                }
                any = true;
            }
            return any;
        }

        /// <summary>An islet of the delta or a spit: the mainland's, nobody goes ashore there.</summary>
        static bool IsShore(WorldSeabed floor, int[] label, Piece q)
        {
            int n = 0;
            for (int i = q.i0; i <= q.i1; i++)
                for (int j = q.j0; j <= q.j1; j++)
                    if (label[i * N + j] == q.id && floor.mark[i * N + j] >= WorldSeabed.Marsh) n++;
            return n * 2 >= q.count;
        }

        // ---------------------------------------------------------------- ports

        static void Ports(WorldData w, WorldPlan plan, Piece[] pieces, int[] label, int main, ulong root)
        {
            var flags = new List<Nation> { Nation.Spain, Nation.England, Nation.France };
            var r = new MapRandom(MapHash.Hash(root, 5));
            Nation Flag() { int k = r.Range(0, flags.Count); var n = flags[k]; flags.RemoveAt(k); return n; }
            var first = Flag();
            var second = Flag();
            float best = float.MaxValue;
            foreach (var q in plan.ports)
            {
                var port = new Port
                {
                    id = w.ports.Count, island = -1, faction = q.owner, place = q.place, role = q.role,
                    firstOwner = q.owner == Faction.FirstEmpire ? first : q.owner == Faction.SecondEmpire ? second
                               : q.owner == Faction.NewWorld ? Nation.USA : q.owner == Faction.Company ? Nation.Netherlands : Nation.None,
                    site = new PortSite { x = X(q.j * 2f), z = Z(q.i * 2f) },
                };
                w.ports.Add(port);
                int l = q.place >= PortPlace.City ? main : Nearest(label, q.i * 2, q.j * 2, 6, k => label[k] > 0 && label[k] != main);
                if (l != main && l >= 0) pieces[label[l]].ports.Add(port);
                else Roadstead(plan.seabed, ref port.site, q.i * 2, q.j * 2, q.role);
                // a career begins at the First Empire's best port of the outer plateau
                float far = 100f * (3 - q.role) + q.far;
                if (q.owner == Faction.FirstEmpire && q.place == PortPlace.StartPlateau && far < best) { best = far; w.startPort = port.id; }
            }
        }

        /// <summary>The nearest cell that suits, −1: none within <paramref name="reach"/>.</summary>
        static int Nearest(int[] label, int i, int j, int reach, Func<int, bool> suits)
        {
            int at = -1, best = int.MaxValue;
            for (int a = Math.Max(0, i - reach); a <= Math.Min(N - 1, i + reach); a++)
                for (int b = Math.Max(0, j - reach); b <= Math.Min(N - 1, j + reach); b++)
                {
                    int d = (a - i) * (a - i) + (b - j) * (b - j);
                    if (d < best && suits(a * N + b)) { best = d; at = a * N + b; }
                }
            return at;
        }

        /// <summary>Where ships stop off the mainland: by water from the port to the first that is deep enough and wide.</summary>
        static void Roadstead(WorldSeabed floor, ref PortSite site, int i, int j, int role)
        {
            float need = role == 3 ? WorldPlan.Great : WorldPlan.Middle;
            var h = floor.height;
            int from = Nearest(null, i, j, 8, k => h[k] < 0f), found = from;
            if (from < 0) from = i * N + j;
            var seen = new HashSet<int> { from };
            var queue = new Queue<int>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                int k = queue.Dequeue(), a = k / N, b = k % N;
                if (a < 3 || b < 3 || a > N - 4 || b > N - 4) continue;
                if (h[k] < -need && h[k - 1] < -2f && h[k + 1] < -2f && h[k - N] < -2f && h[k + N] < -2f) { found = k; break; }
                foreach (int o in new[] { k - 1, k + 1, k - N, k + N }) if (h[o] < 0f && seen.Add(o)) queue.Enqueue(o);
            }
            if (found < 0) found = from;
            site.anchorX = X(found % N); site.anchorZ = Z(found / N);
        }

        // ---------------------------------------------------------------- coasts

        /// <summary>The coast's lines of the chosen land, m; rows turned to go from south to north.</summary>
        static void Mainland(WorldData w, WorldSeabed floor, int[] label, bool[] shore)
        {
            var m = new float[N * N];
            Rows(N, i =>
            {
                for (int j = 0; j < N; j++)
                {
                    int k = i * N + j;
                    bool rim = i == 0 || j == 0 || i == N - 1 || j == N - 1;
                    m[(N - 1 - i) * N + j] = rim ? -1f : shore[label[k]] ? Clamp(floor.height[k], 0.1f, 6f) : Clamp(floor.height[k], -6f, -0.1f);
                }
            });
            var rings = IslandOutline.Rings(m, N, Cell, Side * 0.5f - Cell * 0.5f).ToList();
            int most = 0;
            for (int k = 1; k < rings.Count; k++) if (Math.Abs(Area(rings[k])) > Math.Abs(Area(rings[most]))) most = k;
            w.mainland = rings[most];
            rings.RemoveAt(most);
            w.shores = rings.ToArray();
        }

        static double Area(float[] r)
        {
            double twice = 0;
            for (int a = 0; a < r.Length; a += 2) { int b = (a + 2) % r.Length; twice += (double)r[a] * r[b + 1] - (double)r[b] * r[a + 1]; }
            return twice * 0.5;
        }

        static void Raise(Piece q, WorldSeabed floor, int[] label, float windAng, WorldSettings s, ulong seed)
        {
            const int rim = 5;
            int n = Math.Max(q.i1 - q.i0, q.j1 - q.j0) + 1 + 2 * rim;
            int i0 = (q.i0 + q.i1) / 2 - n / 2, j0 = (q.j0 + q.j1) / 2 - n / 2;
            var own = new bool[n * n]; var sea = new bool[n * n]; var other = new bool[n * n];
            double mi = 0, mj = 0, ii = 0, jj = 0, ij = 0;
            for (int a = 0; a < n; a++)
                for (int b = 0; b < n; b++)
                {
                    int i = i0 + n - 1 - a, j = j0 + b, k = a * n + b;     // from south to north
                    int l = i >= 0 && j >= 0 && i < N && j < N ? label[i * N + j] : 0;
                    own[k] = l == q.id; sea[k] = !own[k]; other[k] = l != 0 && l != q.id;
                    if (own[k]) { mi += a; mj += b; ii += (double)a * a; jj += (double)b * b; ij += (double)a * b; }
                }
            float[] to = Away(own, n), inside = Away(sea, n), them = Away(other, n);
            var d = new float[n * n];
            float deepest = 0f;
            for (int k = 0; k < d.Length; k++)
            {
                // where another shore is near, the sea floor falls away faster: the coasts' noise must not join them
                d[k] = own[k] ? (inside[k] - 0.5f) * Cell : -((to[k] - 0.5f) * Cell + Math.Max(0f, 1.6f * Cell - them[k] * Cell));
                deepest = Math.Max(deepest, d[k]);
            }
            var soft = new float[n * n];
            for (int a = 0; a < n; a++)
                for (int b = 0; b < n; b++)
                {
                    int k = a * n + b;
                    if (a == 0 || b == 0 || a == n - 1 || b == n - 1) { soft[k] = d[k]; continue; }
                    soft[k] = 0.5f * d[k] + 0.125f * (d[k - 1] + d[k + 1] + d[k - n] + d[k + n]);
                }

            // the long axis, and how round the land is
            double c = q.count, vii = ii / c - mi / c * (mi / c), vjj = jj / c - mj / c * (mj / c), vij = ij / c - mi / c * (mj / c);
            double mid = (vii + vjj) * 0.5, half = Math.Sqrt((vii - vjj) * (vii - vjj) * 0.25 + vij * vij);
            float length = 4f * (float)Math.Sqrt(mid + half) + 0.5f, width = 4f * (float)Math.Sqrt(Math.Max(0.02, mid - half)) + 0.5f;
            float area = q.count * WorldSeabed.C * WorldSeabed.C, fill = q.count / (0.7854f * length * width);

            var r = new MapRandom(MapHash.Hash(seed, 1));
            var p = q.p = new IslandPassport { windAng = windAng, footWide = n, foot = new byte[n * n] };
            p.angle = (float)(0.5 * Math.Atan2(2 * vij, vjj - vii));
            p.footRadius = (float)Math.Sqrt(q.count / Math.PI) * Cell;
            p.footRough = Math.Min(Rough, 0.4f * deepest);
            for (int k = 0; k < soft.Length; k++) p.foot[k] = (byte)Math.Round(Clamp(soft[k] / IslandPassport.FootStep, -127f, 127f) + 128f);

            Middle(own, n, out float ca, out float cb);
            p.footX = -cb * Cell; p.footZ = -ca * Cell;
            p.x = X(j0 + cb); p.z = Z(i0 + n - 1 - ca);

            bool round = length < 1.7f * width && fill > 0.72f, low = q.peak < 12f;
            p.theme = low && area < 6f ? MapTheme.SandyCays : Rock(X(j0 + cb), Z(i0 + n - 1 - ca), MapHash.Hash((ulong)floor.arcX.GetHashCode(), (ulong)floor.arcY.GetHashCode()));
            p.type = q.ports.Count == 0 && low && area < 6f ? IslandArchetype.Cay
                   : area > 12f ? (r.Chance(0.85f) ? IslandArchetype.Mountain : IslandArchetype.Crescent)   // hills so large are a flat slab
                   : low ? IslandArchetype.Hills
                   : length > 2.6f * width ? (r.Chance(0.7f) ? IslandArchetype.Ridge : IslandArchetype.Hills)
                   : (IslandArchetype)new[] { (int)IslandArchetype.Mountain, (int)IslandArchetype.Crescent, (int)IslandArchetype.Hills }[r.PickWeighted(new[] { 0.35f, 0.25f, 0.4f })];
            p.elaborate = area > 40f;
            p.volcano = round && p.type == IslandArchetype.Mountain && area < 60f;
            float scale = s.terrain.worldScale;
            // as large as the archetype's middle one: the size only sets the height, the coast is given
            float usual = (p.type == IslandArchetype.Mountain ? 485f : p.type == IslandArchetype.Ridge ? 635f : p.type == IslandArchetype.Crescent ? 460f : p.type == IslandArchetype.Hills ? 405f : 180f) * scale;
            p.sizeScale = Clamp(p.footRadius / usual, 0.5f, 6f);

            var wants = q.ports.Count == 0 ? null : q.ports.ConvertAll(o => (o.site.x - p.x, o.site.z - p.z));
            Island isl = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                p.seed = MapHash.Hash(seed, 2, (ulong)attempt);
                isl = p.CreateIsland();
                IslandOutline.Trace(p, isl, s, wants);
                if (p.outline.Length > 0) break;                   // a thin spit may have no piece large enough
                p.footRough *= 0.5f;
            }
            p.volcano = isl.crater > 0f;
            float far = 0f;
            foreach (var ring in p.outline)
                for (int k = 0; k < ring.Length; k += 2) far = Math.Max(far, ring[k] * ring[k] + ring[k + 1] * ring[k + 1]);
            p.radius = far > 0f ? (float)Math.Sqrt(far) : isl.BoundRadius * scale;
            float peak = isl.peak * scale;
            p.peak = peak > s.terrain.peakKnee ? s.terrain.peakKnee + (peak - s.terrain.peakKnee) * s.terrain.peakSoften : peak;
            for (int k = 0; k < q.ports.Count; k++)
            {
                if (k >= p.sites.Length || p.sites[k].score <= IslandOutline.None) q.ports[k].site = Shore(p, q.ports[k].site, floor, label);
                else
                {
                    var site = p.sites[k];
                    site.x += p.x; site.z += p.z; site.anchorX += p.x; site.anchorZ += p.z;
                    q.ports[k].site = site;
                }
            }
            p.sites = q.ports.ConvertAll(o => o.site).ToArray();
            foreach (var ring in p.outline)
                for (int k = 0; k < ring.Length; k += 2) { ring[k] += p.x; ring[k + 1] += p.z; }
        }

        /// <summary>No good place near by: the nearest point of the coast, and the plan's own fairway to stop in.</summary>
        static PortSite Shore(IslandPassport p, PortSite want, WorldSeabed floor, int[] label)
        {
            float best = float.MaxValue;
            var site = want;
            foreach (var ring in p.outline)
                for (int k = 0; k < ring.Length; k += 2)
                {
                    float d = Hypot(ring[k] + p.x - want.x, ring[k + 1] + p.z - want.z);
                    if (d < best) { best = d; site.x = ring[k] + p.x; site.z = ring[k + 1] + p.z; }
                }
            int i = (int)((Side * 0.5f - want.z) / Cell), j = (int)((want.x + Side * 0.5f) / Cell);
            Roadstead(floor, ref site, i, j, 2);
            site.score = 0f;
            return site;
        }

        /// <summary>The middle of a small circle that holds all the land, cells.</summary>
        static void Middle(bool[] own, int n, out float a, out float b)
        {
            var rim = new List<(int a, int b)>();
            for (int k = 0; k < own.Length; k++)
                if (own[k] && !(own[k - 1] && own[k + 1] && own[k - n] && own[k + n])) rim.Add((k / n, k % n));
            a = (float)rim.Average(q => q.a); b = (float)rim.Average(q => q.b);
            for (int t = 1; t < 200; t++)
            {
                (int a, int b) far = rim[0];
                float most = -1f;
                foreach (var q in rim) { float d = (q.a - a) * (q.a - a) + (q.b - b) * (q.b - b); if (d > most) { most = d; far = q; } }
                a += (far.a - a) / (t + 1f); b += (far.b - b) / (t + 1f);
            }
        }

        /// <summary>What the islands of a region are built of.</summary>
        static MapTheme Rock(float x, float z, ulong seed)
        {
            float v = Noise2D.Fbm(seed, x / 60000f, z / 60000f, 2);
            return v > 0.08f ? MapTheme.ForestMountains : v > -0.16f ? MapTheme.Mixed : MapTheme.SandForest;
        }

        // ---------------------------------------------------------------- archipelagos, straits

        /// <summary>The plateaus are archipelagos, and so is every 50 km of the ring.</summary>
        static void Groups(WorldData w, WorldPlan plan, List<Piece> islands)
        {
            var floor = plan.seabed;
            var groups = new SortedDictionary<int, Archipelago>();
            for (int k = 0; k < islands.Count; k++)
            {
                var q = islands[k];
                int home = 0;
                for (int g = 1; g < 4; g++) if (q.plateau[g] * 2 > q.count) home = g;
                if (home == 0)
                {
                    int i = (int)((Side * 0.5f - q.p.z) / Cell), j = (int)((q.p.x + Side * 0.5f) / Cell);
                    if (floor.zone[Math.Max(0, Math.Min(N - 1, i)) * N + Math.Max(0, Math.Min(N - 1, j))] != 0) continue;   // a lone one
                    float x = j * WorldSeabed.C - floor.arcX, y = i * WorldSeabed.C - floor.arcY;
                    home = 10 + (int)((Math.Atan2(floor.outX * y - floor.outY * x, floor.outX * x + floor.outY * y) + Math.PI) / 0.45);
                }
                if (!groups.TryGetValue(home, out var a)) groups[home] = a = new Archipelago();
                a.islands.Add(k);
            }
            foreach (var a in groups.Values)
            {
                if (a.islands.Count < 3) continue;
                foreach (int k in a.islands) w.islands[k].archipelago = w.archipelagos.Count;
                w.archipelagos.Add(a);
            }
        }

        static void Straits(WorldData w, WorldPlan plan)
        {
            foreach (var s in plan.straits)
                w.straits.Add(new WorldStrait
                {
                    x = X(s.at), z = Z(s.at), wide = s.wide * 1000f, guard = s.guard, owner = s.owner, rank = s.rank,
                    hidden = s.hidden, door = s.door, gateway = s == plan.gateway,
                    forts = s.forts.SelectMany(f => new[] { X(f), Z(f) }).ToArray(),
                });
        }
    }
}
