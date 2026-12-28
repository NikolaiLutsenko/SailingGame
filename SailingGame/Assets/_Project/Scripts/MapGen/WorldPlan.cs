using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static SailingGame.MapGen.SeabedFields;

namespace SailingGame.MapGen
{
    /// <summary>Who holds the career's world (#364). Not a flag: which country sails for whom is chosen elsewhere.</summary>
    public enum Faction { Natives = 0, FirstEmpire = 1, SecondEmpire = 2, NewWorld = 3, FreeHavens = 4, Company = 5 }

    public enum PortPlace { Ring, StartPlateau, SecondPlateau, InnerPlateau, LoneIsland, City, Mine, Delta }

    /// <summary>What it takes to hold a strait.</summary>
    public enum Guard { Fort, Forts, Ship, ShipAndForts, TwoShips, Fleet }

    /// <summary>
    /// What stands on the career world's floor (#362, #364): ports with their fairways, the inner sea, the straits into
    /// it, forts, and whose all that is when a career begins. Cells here are of 500 m, row i is y.
    /// </summary>
    public sealed class WorldPlan
    {
        public const int M = WorldSeabed.N / 2;
        /// <summary>Side of a cell, km.</summary>
        public const float G = 2f * WorldSeabed.C;
        /// <summary>Water that a great and a middling ship needs, m.</summary>
        public const float Great = 8.1f, Middle = 5.8f;
        /// <summary>Numbers in <see cref="waters"/>; the lagoons follow.</summary>
        public const int Ocean = 1, Inner = 2;
        const int N = WorldSeabed.N;
        const float FortReach = 2f, ShipReach = 6f;        // km that a fort commands and one patrolling ship holds
        const int Attempts = 10;

        public sealed class Site
        {
            public int i, j;
            /// <summary>The largest ships it takes: 3 all, 2 middling, 1 small.</summary>
            public int role;
            public PortPlace place;
            public Faction owner;
            /// <summary>Of its island, km²; 0 on the mainland.</summary>
            public float land;
            internal bool inside;                          // a lone island of the inner sea
            internal float far, along;                     // km to deep water; angle along the ring, larger towards the start
        }

        public struct Spot
        {
            public float i, j;
            public Spot(float i, float j) { this.i = i; this.j = j; }
            public static float Km(Spot a, Spot b) => Hypot(a.i - b.i, a.j - b.j) * G;
        }

        /// <summary>One opening between two banks; <see cref="a"/> and <see cref="b"/> are its shores.</summary>
        public sealed class Gate
        {
            public Spot at, a, b;
            public float wide;
            public int from, to;                           // the two waters it joins
        }

        /// <summary>Neighbouring openings between the same waters: one place to hold.</summary>
        public sealed class Strait
        {
            public List<Gate> gates;
            public Spot at;
            public float wide;
            public Guard guard;
            public List<Spot> forts = new List<Spot>();
            public Faction owner;
            /// <summary>A narrow way that no chart shows when a career begins.</summary>
            public bool hidden;
            /// <summary>Into the inner sea: which to shut first (1…; 0: not such a strait), and the part of ways through it then.</summary>
            public int rank;
            public float share;
            internal float along;
            public float Best => gates.Max(g => g.wide);
            /// <summary>Not a way between two waters but a second narrow place on the New World's passage: who shuts it
            /// shuts the passage.</summary>
            public bool door;
            public bool Joins(int water) => !door && (gates[0].from == water || gates[0].to == water);
        }

        public int seed, attempt;
        public WorldSeabed seabed;
        public readonly List<Site> ports = new List<Site>();
        public List<Strait> straits;
        /// <summary>The New World's own great strait.</summary>
        public Strait gateway;
        /// <summary>From the city through <see cref="gateway"/> to the ocean, cells; every ship can go it.</summary>
        public List<int> passage = new List<int>();
        /// <summary>Its narrowest place, km of water deeper than <see cref="PassageDepth"/>.</summary>
        public float passageWide;
        public const float PassageDepth = 10f, PassageLeast = 2f;
        /// <summary>The water each cell belongs to; 0: land or too shallow for a great ship.</summary>
        public int[] waters;
        /// <summary>The outer plateau where a career begins, as in <see cref="WorldSeabed.plateau"/>.</summary>
        public byte start;
        public Spot delta, city, mine;
        /// <summary>What is wrong with this world; empty for a good one.</summary>
        public readonly List<string> faults = new List<string>();
        /// <summary>Why the worlds before this one were thrown away.</summary>
        public List<string> tried;

        MapRandom r;
        int[] land;
        float[] landFar;                                   // cells to the nearest land, and which it is
        int[] landNear;

        /// <summary>The first world of this seed that everybody can live in; the least bad one if there is none.</summary>
        /// <param name="trying">told the number of every try, from 1</param>
        public static WorldPlan Make(int seed, Action<int> trying = null)
        {
            WorldPlan best = null;
            var tried = new List<string>();
            // the next try's floor is made while this one is planned (a plan mostly takes one core); a good plan stops it
            var given = MapThreads.Options;
            var stop = CancellationTokenSource.CreateLinkedTokenSource(given.CancellationToken);
            Task<WorldSeabed> Floor(int k) => Task.Run(() =>
            {
                MapThreads.InBackground(new ParallelOptions { MaxDegreeOfParallelism = given.MaxDegreeOfParallelism, CancellationToken = stop.Token });
                return WorldSeabed.Make(seed, k);
            });
            Task<WorldSeabed> next = null;
            try
            {
                for (int k = 0; k < Attempts; k++)
                {
                    trying?.Invoke(k + 1);
                    var floor = next != null ? next.GetAwaiter().GetResult() : WorldSeabed.Make(seed, k);
                    next = k + 1 < Attempts ? Floor(k + 1) : null;
                    var p = new WorldPlan { seed = seed, attempt = k, seabed = floor };
                    p.Build(true);
                    if (p.faults.Count > 0) tried.Add(string.Join("; ", p.faults));
                    if (!p.dropped && (best == null || p.faults.Count < best.faults.Count)) best = p;
                    if (p.faults.Count == 0) break;
                }
            }
            finally
            {
                stop.Cancel();
                next?.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // seen: nobody waits for it
            }
            if (best == null)                              // not one was planned to its end
            {
                best = new WorldPlan { seed = seed, attempt = 0, seabed = WorldSeabed.Make(seed, 0) };
                best.Build(false);
            }
            best.tried = tried;
            return best;
        }

        bool dropped;                                      // a fault was seen early, the rest is not planned

        /// <param name="hasty">to stop at the first fault that nothing later can mend</param>
        void Build(bool hasty)
        {
            r = new MapRandom(MapHash.Hash((ulong)(uint)seed, 0x91A9UL + (ulong)attempt, MapStream.World));
            delta = Marked(WorldSeabed.Mouth); city = Marked(WorldSeabed.City); mine = Marked(WorldSeabed.Mine);
            Settle();
            int ring = ports.Count(q => q.place == PortPlace.Ring);
            if (ring < Sector + 2 * LeastRing) faults.Add($"{ring} ports in the ring");
            JudgePlaces();
            if (hasty && faults.Count > 0) { Drop(); return; }
            faults.Clear();                                // Judge says it all
            Fairways();
            Part();
            Straits();
            ShareOut(null);
            if (gateway != null && Hopeful())
            {
                var spot = gatewayAt;
                OpenPassage(spot);
                if (hasty && !JudgePassage(Pool(seabed.height))) { Drop(); return; }
                faults.Clear();
                Part();                                    // the floor is another now
                Straits();
                ShareOut(spot);
                Doors(spot, Inner);
                Doors(spot, Ocean);
            }
            Fortify();
            Judge();
            Forget();
        }

        void Drop() { dropped = true; Forget(); }

        void Forget()
        {
            r = default; land = null; landFar = null; landNear = null;
            passable = null; dist = null; nearest = null; cost = null;
        }

        Spot Marked(byte code)
        {
            float i = 0, j = 0; int n = 0;
            for (int k = 0; k < seabed.mark.Length; k++) if (seabed.mark[k] == code) { i += k / N; j += k % N; n++; }
            return n == 0 ? new Spot(M / 2, M / 2) : new Spot(i / n / 2f, j / n / 2f);
        }

        static Spot At(Site q) => new Spot(q.i, q.j);
        static float Km(Site a, Site b) => Spot.Km(At(a), At(b));

        /// <summary>The shallowest of every four cells.</summary>
        static float[] Pool(float[] h)
        {
            var g = new float[M * M];
            Rows(M, i =>
            {
                for (int j = 0; j < M; j++)
                {
                    int k = 2 * i * N + 2 * j;
                    g[i * M + j] = Math.Max(Math.Max(h[k], h[k + 1]), Math.Max(h[k + N], h[k + N + 1]));
                }
            });
            return g;
        }

        static bool[] Where(int n, Func<int, bool> f)
        {
            var b = new bool[n];
            if (n == M * M) Rows(M, i => { for (int k = i * M; k < i * M + M; k++) b[k] = f(k); });
            else for (int k = 0; k < n; k++) b[k] = f(k);
            return b;
        }

        static int Largest(int[] size)
        {
            int best = 1;
            for (int k = 2; k < size.Length; k++) if (size[k] > size[best]) best = k;
            return best;
        }

        // ---------------------------------------------------------------- ports

        void Settle()
        {
            float[] h = seabed.height;
            int Up(int k) => k / M * 2 * N + k % M * 2;
            var size = Label(Where(M * M, k => h[Up(k)] > 0f), M, M, false, out land);
            int n = size.Length;
            var coastal = new int[n]; var home = new int[n]; var on = new int[n, 4];
            for (int k = 0; k < land.Length; k++)
            {
                if (seabed.mark[Up(k)] >= WorldSeabed.Marsh) coastal[land[k]]++;
                on[land[k], seabed.plateau[Up(k)]]++;
            }
            for (int k = 1; k < n; k++) for (int w = 1; w <= 3; w++) if (on[k, w] > on[k, home[k]] || home[k] == 0 && on[k, w] > 0) home[k] = w;
            float Area(int k) => size[k] * G * G;
            var water = Label(Where(M * M, k => land[k] == 0), M, M, false, out var wet);
            int sea = Largest(water);
            var g = Pool(h);
            var far = Away(Where(M * M, k => g[k] < -Great), M);
            landFar = new float[M * M]; landNear = new int[M * M];
            DistanceField.Compute(Where(M * M, k => land[k] > 0), M, landFar, landNear);
            var coast = new List<int>[n];
            for (int i = 21; i < M - 20; i++)
                for (int j = 21; j < M - 20; j++)
                {
                    int k = i * M + j;
                    if (land[k] > 0 && (wet[k - 1] == sea || wet[k + 1] == sea || wet[k - M] == sea || wet[k + M] == sea)) (coast[land[k]] ??= new List<int>()).Add(k);
                }

            // the career begins on the outer plateau with the easier water
            var easy = new float[4]; var all = new float[4];
            for (int k = 0; k < h.Length; k++) if (h[k] < 0f) { int w = seabed.plateau[k]; all[w]++; if (h[k] < -Middle) easy[w]++; }
            start = (byte)(easy[2] / Math.Max(1f, all[2]) >= easy[3] / Math.Max(1f, all[3]) ? 2 : 3);
            int zone(int k) => seabed.zone[Up(k)];

            void Try(int k, int most)
            {
                if (coast[k] == null) return;
                float mi = 0, mj = 0;
                foreach (int c in coast[k]) { mi += c / M; mj += c % M; }
                mi /= coast[k].Count; mj /= coast[k].Count;
                var score = coast[k].Select(c => far[c] * G + 0.25f * G * ((c % M - mj) * seabed.windX + (c / M - mi) * seabed.windY) + r.Range(0f, 0.8f)).ToArray();
                for (int two = Area(k) > 60f ? 2 : 1; two > 0 && ports.Count < most; two--)
                {
                    int best = -1;
                    for (int q = 0; q < score.Length; q++)
                    {
                        var at = new Spot(coast[k][q] / M, coast[k][q] % M);
                        if ((best < 0 || score[q] < score[best]) && ports.TrueForAll(p => Spot.Km(At(p), at) >= 9f)) best = q;
                    }
                    if (best < 0) return;
                    int c = coast[k][best];
                    ports.Add(new Site
                    {
                        i = c / M, j = c % M, far = far[c] * G, land = Area(k),
                        place = home[k] == 1 ? PortPlace.InnerPlateau : home[k] == start ? PortPlace.StartPlateau : home[k] > 0 ? PortPlace.SecondPlateau
                              : zone(c) != 0 ? PortPlace.LoneIsland : PortPlace.Ring,
                        inside = zone(c) == 2,
                    });
                }
            }

            // every plateau first, then larger islands, never crowded; the large ones hold two
            var order = new List<(int k, float key)>();
            for (int k = 1; k < n; k++) if (coastal[k] * 2 < size[k]) order.Add((k, -(float)Math.Sqrt(Area(k)) * r.Range(0.6f, 1.4f)));
            order.Sort((a, b) => a.key != b.key ? a.key.CompareTo(b.key) : a.k.CompareTo(b.k));
            for (int w = 1; w <= 3; w++)
            {
                int had = ports.Count;
                foreach (float least in new[] { 1.5f, 0.7f, 0.3f })
                    foreach (var (k, _) in order)
                        if (home[k] == w && Area(k) >= least && ports.Count < had + (least > 1f ? 8 : 6) && !ports.Exists(q => land[q.i * M + q.j] == k)) Try(k, had + 8);
            }
            int alone = ports.Count + 6;                   // lone islands are few, and each is a stop on a long way
            foreach (var (k, _) in order) if (home[k] == 0 && Area(k) >= 1.2f && coast[k] != null && zone(coast[k][0]) != 0) Try(k, alone);
            foreach (var (k, _) in order) if (home[k] == 0 && Area(k) >= 3f && coast[k] != null && zone(coast[k][0]) == 0) Try(k, 56);

            // angle along the ring: larger towards the plateau of the start
            float cy = seabed.arcY / G, cx = seabed.arcX / G;
            var first = ports.Where(q => q.place == PortPlace.StartPlateau).ToList();
            turn = 1f;
            if (first.Count > 0 && Along(new Spot((float)first.Average(q => q.i), (float)first.Average(q => q.j))) < 0f) turn = -1f;
            foreach (var q in ports) q.along = Along(At(q));

            // the nearest to deep water in every region are its great ports
            void Roles(IEnumerable<Site> some)
            {
                var mine = some.OrderBy(q => q.far).ToList();
                for (int k = 0; k < mine.Count; k++) mine[k].role = k < Math.Max(2, mine.Count / 3) ? 3 : k < mine.Count * 0.75f ? 2 : 1;
            }
            foreach (var place in new[] { PortPlace.StartPlateau, PortPlace.SecondPlateau, PortPlace.InnerPlateau, PortPlace.LoneIsland }) Roles(ports.Where(q => q.place == place));
            var ring = ports.Where(q => q.place == PortPlace.Ring).OrderBy(q => q.along).ToList();
            for (int k = 0; k < 4; k++) Roles(ring.Skip(ring.Count * k / 4).Take(ring.Count * (k + 1) / 4 - ring.Count * k / 4));

            // the mainland's own: the city, the mine, the havens of the delta
            ports.Add(new Site { i = (int)city.i, j = (int)city.j, role = 3, place = PortPlace.City });
            ports.Add(new Site { i = (int)mine.i, j = (int)mine.j, role = 3, place = PortPlace.Mine });
            foreach (var (x, y) in seabed.havens) ports.Add(new Site { i = (int)Clamp(y / G, 1, M - 2), j = (int)Clamp(x / G, 1, M - 2), role = 2, place = PortPlace.Delta });
        }

        float turn = 1f;
        Spot gatewayAt;

        /// <summary>Angle about the ring's middle from the way out to the ocean, larger towards the start.</summary>
        float Along(Spot p)
        {
            float x = p.j * G - seabed.arcX, y = p.i * G - seabed.arcY;
            return turn * (float)Math.Atan2(seabed.outX * y - seabed.outY * x, seabed.outX * x + seabed.outY * y);
        }

        /// <summary>Each port of an island keeps a way to the open water; it follows what deep there is.</summary>
        void Fairways()
        {
            var wander = Noise(r.NextULong(), M, G, 9f, 1.4f);
            Rows(M, i => { for (int k = i * M; k < i * M + M; k++) wander[k] = Exp(0.55f * wander[k]); });
            for (int role = 3; role >= 2; role--)
            {
                float dug = role == 3 ? 9.4f : 6.6f, need = dug - 0.9f;
                var g = Pool(seabed.height);
                int big = Largest(Label(Where(M * M, k => g[k] < -need), M, M, false, out var lab));
                var cost = new float[M * M];
                for (int k = 0; k < cost.Length; k++)
                    cost[k] = (lab[k] == big ? 0.05f : g[k] < -need ? 0.6f : g[k] < 0f ? 1.6f + 0.25f * Clamp(need + g[k], 0f, 9f) : 60f) * wander[k];
                var rim = new List<int>();
                for (int k = 0; k < lab.Length; k++)
                    if (lab[k] == big && (k < M || k >= M * M - M || k % M == 0 || k % M == M - 1 || lab[k - 1] != big || lab[k + 1] != big || lab[k - M] != big || lab[k + M] != big)) rim.Add(k);
                var ways = new Ways(cost, M, M, rim);
                foreach (var q in ports)
                {
                    if (q.role != role || q.place >= PortPlace.City) continue;
                    var way = new List<int>();
                    for (int k = q.i * M + q.j; k >= 0; k = ways.next[k]) way.Add(k);
                    Dredge(way, dug, role == 3 ? 1.05f : 0.8f);
                }
            }
        }

        void Dredge(List<int> way, float depth, float wide, float least = 0.7f, float most = 1.7f, float cuts = 3.5f)
        {
            var white = new float[way.Count];
            for (int k = 0; k < white.Length; k++) white[k] = Normal(ref r);
            var fat = Blur(white, 1, white.Length, 5f);
            for (int k = 0; k < way.Count; k++)
            {
                float rad = Clamp(wide + 1.5f * fat[k], least, most) / WorldSeabed.C;
                int ci = way[k] / M * 2 + 1, cj = way[k] % M * 2 + 1, m = (int)rad + 1;
                for (int i = Math.Max(0, ci - m); i <= Math.Min(N - 1, ci + m); i++)
                    for (int j = Math.Max(0, cj - m); j <= Math.Min(N - 1, cj + m); j++)
                        if ((i - ci) * (i - ci) + (j - cj) * (j - cj) <= rad * rad && seabed.height[i * N + j] < cuts) seabed.height[i * N + j] = Math.Min(seabed.height[i * N + j], -depth);
            }
        }

        // ---------------------------------------------------------------- waters and straits

        /// <summary>
        /// Divides the sea into waters. All straits narrower than w are shut, for w from small to large: what parts then
        /// is a water of its own, if somebody lives there or it is large. Every cell goes to the water it is most openly
        /// joined with, so the bounds run through the narrows and have no holes.
        /// </summary>
        void Part()
        {
            var g = Pool(seabed.height);
            var free = Where(M * M, k => g[k] < -Great);
            var size = Label(Where(M * M, k => !free[k]), M, M, true, out var bank);
            for (int k = 0; k < bank.Length; k++) if (bank[k] > 0 && size[bank[k]] * G * G < 5f) bank[k] = 0;   // lone shoals make no strait
            passable = Where(M * M, k => bank[k] == 0);
            dist = new float[M * M]; nearest = new int[M * M];
            DistanceField.Compute(Where(M * M, k => bank[k] > 0), M, dist, nearest);
            cost = new float[M * M];
            for (int k = 0; k < cost.Length; k++) cost[k] = passable[k] ? (float)Math.Pow(dist[k] + 0.5f, -4.0) : float.PositiveInfinity;

            var seeds = new int[M * M];
            for (int k = 0; k < seeds.Length; k++) seeds[k] = passable[k] ? seabed.zone[k / M * 2 * N + k % M * 2] : 0;
            waters = Spread(seeds);
            int count = 2;
            var bits = new int[M * M];
            foreach (float w in new[] { 1f, 1.5f, 2f, 3f, 4.5f, 6f, 8f, 10f, 13f, 16f, 20f, 25f, 30f, 36f, 44f })
            {
                int last = w <= 16f ? count : 1;                         // a water already found is parted only by a real strait
                var cells = new List<int>[last + 1];                     // of every water; only its own are changed when it is parted
                for (int k = 1; k <= last; k++) cells[k] = new List<int>();
                for (int c = 0; c < waters.Length; c++) if (waters[c] > 0 && waters[c] <= last) cells[waters[c]].Add(c);
                for (int k = 1; k <= last; k++)
                {
                    if (k > 1) foreach (int c in cells[k - 1]) bits[c] = 0;
                    var part = Pieces(cells[k], k, w / 2f, bits);
                    int m = part.Length;
                    if (m < 3) continue;
                    var area = new float[m];
                    if (w <= 2f) for (int b = 1; b < m; b++) area[b] = part[b] * G * G;
                    else                                   // with the margins that the narrowing took
                    {
                        var away = new float[M * M]; var to = new int[M * M];
                        DistanceField.Compute(Where(M * M, c => bits[c] > 0), M, away, to);
                        for (int c = 0; c < away.Length; c++) if (free[c] && away[c] * G <= w / 2f + G) area[bits[to[c]]] += G * G;
                    }
                    var edge = new HashSet<int>();
                    if (k == Ocean) for (int c = 0; c < M; c++) { edge.Add(bits[c]); edge.Add(bits[(M - 1) * M + c]); edge.Add(bits[c * M]); edge.Add(bits[c * M + M - 1]); }
                    edge.Remove(0);
                    var homes = new int[m];
                    int reach = (int)((w / 2f + 3f) / G);
                    foreach (var q in ports)
                    {
                        var seen = new HashSet<int>();
                        for (int i = Math.Max(0, q.i - reach); i <= Math.Min(M - 1, q.i + reach); i++)
                            for (int j = Math.Max(0, q.j - reach); j <= Math.Min(M - 1, q.j + reach); j++) if (seen.Add(bits[i * M + j])) homes[bits[i * M + j]]++;
                    }
                    var good = new List<int>();
                    for (int b = 1; b < m; b++)
                        if (!edge.Contains(b) && area[b] >= 100f && (homes[b] > 0 || area[b] > 3000f) && w < Math.Max(0.24f * Math.Sqrt(area[b]), area[b] > 8000f ? 30.5f : 0f)) good.Add(b);
                    if (good.Count == 0 || k > 1 && good.Count < 2) continue;
                    good.Sort((a, b) => area[a] != area[b] ? area[b].CompareTo(area[a]) : a.CompareTo(b));
                    var rest = k == Ocean ? good : good.Skip(1).ToList();
                    if (k == Inner) rest = rest.FindAll(b => area[b] < 1500f);    // one sea: only its lagoons are waters of their own
                    var name = new int[m];                 // of every part: its new number, 0 to be shared out by Spread
                    if (k == Inner) for (int b = 0; b < m; b++) name[b] = k;
                    else if (k == Ocean) foreach (int b in edge) name[b] = k;
                    else name[good[0]] = k;
                    foreach (int b in rest) name[b] = ++count;
                    foreach (int c in cells[k]) waters[c] = name[bits[c]];
                }
                foreach (int c in cells[last]) bits[c] = 0;
            }
            waters = Spread(waters);
        }

        /// <summary>As <see cref="Label"/>, of one water's cells farther than <paramref name="off"/> km from the banks, side by side.</summary>
        int[] Pieces(List<int> cells, int water, float off, int[] label)
        {
            var size = new List<int> { 0 };
            var stack = new Stack<int>();
            foreach (int s in cells)
            {
                if (label[s] != 0 || !(dist[s] * G > off)) continue;
                int id = size.Count, count = 0;
                label[s] = id; stack.Push(s);
                while (stack.Count > 0)
                {
                    int k = stack.Pop(), j = k % M;
                    count++;
                    if (k >= M) Visit(k - M);
                    if (j > 0) Visit(k - 1);
                    if (j < M - 1) Visit(k + 1);
                    if (k < M * M - M) Visit(k + M);
                }
                size.Add(count);

                void Visit(int q)
                {
                    if (label[q] != 0 || waters[q] != water || !(dist[q] * G > off)) return;
                    label[q] = id; stack.Push(q);
                }
            }
            return size.ToArray();
        }

        // cells that no bank fills, km/G to the nearest bank and which cell of it, and what a step through a narrow costs
        bool[] passable;
        float[] dist, cost;
        int[] nearest;

        /// <summary>Every cell goes to the water it is most openly joined with.</summary>
        int[] Spread(int[] core)
        {
            var from = new List<int>();
            for (int k = 0; k < core.Length; k++)
            {
                if (core[k] <= 0 || !passable[k]) continue;
                bool edge = false;
                for (int di = -1; di <= 1 && !edge; di++)
                    for (int dj = -1; dj <= 1; dj++)
                    {
                        int i = k / M + di, j = k % M + dj;
                        if (i >= 0 && j >= 0 && i < M && j < M && core[i * M + j] != core[k]) { edge = true; break; }
                    }
                if (edge) from.Add(k);
            }
            var ways = new Ways(cost, M, M, from);
            var to = new int[core.Length];
            foreach (int k in ways.order) to[k] = core[k] > 0 ? core[k] : to[ways.next[k]];
            for (int k = 0; k < to.Length; k++) if (core[k] > 0 && passable[k]) to[k] = core[k];
            return to;
        }

        void Straits() { straits = Group(Bounds()); Rank(); }

        /// <summary>The bounds between the waters are the straits.</summary>
        List<Gate> Bounds()
        {
            var gates = new List<Gate>();
            var pair = new int[M * M];                     // both waters that meet within a cell of here
            for (int k = 0; k < pair.Length; k++)
            {
                if (waters[k] == 0) continue;
                int low = int.MaxValue, high = 0;
                foreach (int q in Round(k)) if (waters[q] > 0) { low = Math.Min(low, waters[q]); high = Math.Max(high, waters[q]); }
                if (low != high) pair[k] = low * 1000 + high;
            }
            foreach (int p in pair.Where(v => v > 0).Distinct().OrderBy(v => v).ToArray())
            {
                Label(Where(M * M, k => pair[k] == p), M, M, true, out var line);
                foreach (var bound in Enumerable.Range(0, M * M).Where(k => line[k] > 0).GroupBy(k => line[k]))
                    foreach (var (a, b, mid) in Openings(bound.ToList(), line))
                        gates.Add(new Gate { at = new Spot(mid / M, mid % M), a = a, b = b, wide = Math.Max(G, Spot.Km(a, b) - G), from = p / 1000, to = p % 1000 });
            }
            return gates;
        }

        static IEnumerable<int> Round(int k)
        {
            for (int i = Math.Max(0, k / M - 1); i <= Math.Min(M - 1, k / M + 1); i++)
                for (int j = Math.Max(0, k % M - 1); j <= Math.Min(M - 1, k % M + 1); j++) if (i * M + j != k) yield return i * M + j;
        }

        /// <summary>A bound between two waters goes from shore to shore, and may touch islets on its way: every stretch
        /// between two shores is an opening of its own. Its shores and its middle cell.</summary>
        List<(Spot a, Spot b, int mid)> Openings(List<int> bound, int[] line)
        {
            List<int> Walk(int from, out Dictionary<int, int> steps)
            {
                var order = new List<int> { from };
                steps = new Dictionary<int, int> { [from] = 0 };
                for (int q = 0; q < order.Count; q++)
                    foreach (int k in Round(order[q])) if (line[k] == line[from] && !steps.ContainsKey(k)) { steps[k] = steps[order[q]] + 1; order.Add(k); }
                return order;
            }
            Spot At(int k) => new Spot(k / M, k % M);
            var one = Walk(bound[0], out _);
            var way = Walk(one[one.Count - 1], out var along);       // from one end to the other
            var to = new List<(Spot, Spot, int)>();
            var shores = way.FindAll(k => dist[k] <= 1.5f);
            for (int s = 1; s < shores.Count; s++)
            {
                int from = along[shores[s - 1]], end = along[shores[s]];
                if (end - from <= 3) continue;                       // still the same shore
                var part = way.FindAll(k => along[k] >= from && along[k] <= end);
                int mid = part.OrderByDescending(k => dist[k]).First();
                Spot a = At(nearest[shores[s - 1]]), b = At(nearest[shores[s]]);
                // the bound may run a little aside of the narrowest place
                var (c, d) = Across(mid);
                if (Math.Min(Math.Max(Spot.Km(a, c), Spot.Km(b, d)), Math.Max(Spot.Km(a, d), Spot.Km(b, c))) < 3f && Spot.Km(c, d) < Spot.Km(a, b)) { a = c; b = d; }
                to.Add((a, b, mid));
            }
            if (to.Count == 0)                                       // a gap of a cell or two, or a bound that ends at the map's edge
            {
                int mid = way.OrderByDescending(k => dist[k]).First();
                var (a, b) = Across(mid);
                to.Add((a, b, mid));
            }
            return to;
        }

        /// <summary>The nearest shore and the one opposite it.</summary>
        (Spot, Spot) Across(int mid)
        {
            int ci = mid / M, cj = mid % M, one = nearest[mid];
            float vi = one / M - ci, vj = one % M - cj, vl = Hypot(vi, vj), best = float.MaxValue;
            var two = new Spot(Clamp(2 * ci - one / M, 0, M - 1), Clamp(2 * cj - one % M, 0, M - 1));
            for (int i = Math.Max(0, ci - 90); i <= Math.Min(M - 1, ci + 90); i++)
                for (int j = Math.Max(0, cj - 90); j <= Math.Min(M - 1, cj + 90); j++)
                {
                    if (passable[i * M + j]) continue;
                    float ui = i - ci, uj = j - cj, l = Hypot(ui, uj);
                    if (l < best && ui * vi + uj * vj < -0.5f * l * vl) { best = l; two = new Spot(i, j); }
                }
            return (new Spot(one / M, one % M), two);
        }

        /// <summary>The cheapest way to hold these openings together, and where its forts stand.</summary>
        Guard Hold(List<Gate> gates, bool withForts, out List<Spot> forts, out float total)
        {
            total = gates.Sum(g => Math.Max(G, Spot.Km(g.a, g.b) - G));
            var dots = new List<Spot>();
            foreach (var g in gates) for (int k = 0; k < 9; k++) { float t = 0.08f + 0.105f * k; dots.Add(new Spot(g.a.i + (g.b.i - g.a.i) * t, g.a.j + (g.b.j - g.a.j) * t)); }
int Cell(Spot s) => (int)Clamp(s.i, 0, M - 1) * M + (int)Clamp(s.j, 0, M - 1);
            float Shore(Spot s) => landFar[Cell(s)];
            var ends = gates.SelectMany(g => new[] { g.a, g.b }).ToList();
            var spots = new List<Spot>();
            if (withForts)
                foreach (var end in ends)
                {
                    var e = end;                           // a shore of reefs bears no fort: it stands on the land behind
                    if (Shore(e) > 1.5f && Shore(e) <= 4f) { int k = landNear[Cell(e)]; e = new Spot(k / M, k % M); }
                    if (Shore(e) <= 1.5f && spots.TrueForAll(s => Spot.Km(e, s) > 0.8f)) spots.Add(e);
                }
            for (int a = 0, n = spots.Count; a < n; a++)   // between two openings one fort in the middle serves both
                for (int b = a + 1; b < n; b++)
                {
                    var mid = new Spot((spots[a].i + spots[b].i) / 2f, (spots[a].j + spots[b].j) / 2f);
                    if (Spot.Km(spots[a], spots[b]) < 2.5f && Shore(mid) <= 0.5f) spots.Add(mid);
                }
            var open = new List<Spot>(dots);
            forts = new List<Spot>();
            while (open.Count > 0 && spots.Count > 0)
            {
                var best = spots.OrderByDescending(s => open.Count(d => Spot.Km(d, s) <= FortReach)).First();
                if (open.RemoveAll(d => Spot.Km(d, best) <= FortReach) == 0) break;
                forts.Add(best);
            }
            float rest = total * open.Count / dots.Count, span = ends.Max(p => ends.Max(q => Spot.Km(p, q)));
            if (rest == 0f && forts.Count == 1) return Guard.Fort;
            Guard guard = rest == 0f && forts.Count <= 2 ? Guard.Forts
                        : rest <= ShipReach && forts.Count > 0 && forts.Count <= 2 && span <= ShipReach + 2f * FortReach + 2f ? Guard.ShipAndForts
                        : span <= ShipReach ? Guard.Ship
                        : span <= 2f * ShipReach ? Guard.TwoShips : Guard.Fleet;
            if (guard != Guard.Forts && guard != Guard.ShipAndForts) forts.Clear();
            return guard;
        }

        List<Strait> Group(List<Gate> gates)
        {
            var all = new List<Strait>();
            var left = gates.OrderBy(g => g.wide).ToList();
            while (left.Count > 0)
            {
                var now = new List<Gate> { left[0] };
                left.RemoveAt(0);
                for (bool grown = true; grown;)
                {
                    grown = false;
                    for (int k = 0; k < left.Count; k++)
                    {
                        var g = left[k];
                        if (g.from != now[0].from || g.to != now[0].to || g.wide > ShipReach || now[0].wide > ShipReach) continue;
                        if (!now.Exists(t => Math.Min(Math.Min(Spot.Km(g.a, t.a), Spot.Km(g.a, t.b)), Math.Min(Spot.Km(g.b, t.a), Spot.Km(g.b, t.b))) < 3f)) continue;
                        var pts = now.Append(g).SelectMany(t => new[] { t.a, t.b }).ToList();
                        if (pts.Max(p => pts.Max(q => Spot.Km(p, q))) > 10f) continue;
                        now.Add(g); left.RemoveAt(k--); grown = true;
                    }
                }
                var s = new Strait { gates = now, at = new Spot(now.Average(g => g.at.i), now.Average(g => g.at.j)) };
                s.guard = Hold(now, true, out s.forts, out s.wide);
                s.along = Along(s.at);
                all.Add(s);
            }
            return all;
        }

        // ---------------------------------------------------------------- the New World's passage

        /// <summary>
        /// The New World's strait is of use only if every ship can go on from it, to its city and to the ocean. The way
        /// is searched on both sides, off the land; where reefs or a bank pinch it, the floor is lowered.
        /// </summary>
        void OpenPassage(Spot spot)
        {
            var h = seabed.height;
            var g = Pool(h);
            float[] room = Away(Where(M * M, k => g[k] >= -PassageDepth), M), shore = Away(Where(M * M, k => g[k] >= 3.5f), M);
            List<int> Leg(int water, Func<int, float, float> last)
            {
                var price = new float[M * M];
                for (int k = 0; k < price.Length; k++)
                    price[k] = waters[k] != water ? float.PositiveInfinity : 1f + 6f / (room[k] + 1f) + (room[k] < 3f ? 6f : 0f) + 25f * Math.Max(0f, 4f - shore[k]);
                var from = new List<int>();
                for (int k = 0; k < price.Length; k++) if (waters[k] == water && Hypot(k / M - spot.i, k % M - spot.j) <= 3f) from.Add(k);
                var ways = new Ways(price, M, M, from);
                int end = -1; float best = float.PositiveInfinity;
                for (int k = 0; k < price.Length; k++) { float v = last(k, ways.far[k]); if (v < best) { best = v; end = k; } }
                var leg = new List<int>();
                for (; end >= 0; end = ways.next[end]) leg.Add(end);
                return leg;
            }
            passage = Leg(Inner, (k, far) => float.IsInfinity(far) ? far : 1000f * Hypot(k / M - city.i, k % M - city.j) + far);
            passage.Add((int)spot.i * M + (int)spot.j);
            var outer = Leg(Ocean, (k, far) => k < M || k >= M * M - M || k % M == 0 || k % M == M - 1 ? far : float.PositiveInfinity);
            outer.Reverse();
            passage.AddRange(outer);
            bool Bay(int k) => Hypot(k / M - city.i, k % M - city.j) * G < 14f;
            Dredge(passage.FindAll(k => room[k] < 4f && !Bay(k)), 11f, 1.8f, 1.6f, 2.2f);
            Dredge(passage.FindAll(k => room[k] < 4f && Bay(k)), 11f, 1.5f, 1.4f, 1.7f, 25f);   // the city's valley is wide enough for fleets
        }

        /// <summary>
        /// A second narrow place on the passage, on one side of the strait: isles before it may leave only a few openings
        /// to the open sea. If they can be held together, they are a place of blockade as good as the strait itself.
        /// </summary>
        void Doors(Spot spot, int water)
        {
            var leg = passage.FindAll(k => waters[k] == water);
            if (water == Inner) leg.Reverse();             // from the strait on
            var kept = waters;
            foreach (float w in new[] { 1f, 1.5f, 2f, 3f, 4.5f, 6f, 8f, 10f, 12f })
            {
                var size = Label(Where(M * M, k => kept[k] == water && dist[k] * G > w / 2f), M, M, false, out var part);
                int sea = Largest(size), pocket = 0;
                foreach (int k in leg)
                {
                    if (part[k] == 0) continue;
                    if (part[k] == sea) break;
                    if (size[part[k]] * G * G >= 8f) pocket = part[k];
                }
                if (pocket == 0) continue;
                const int own = 900;
                var split = new int[M * M];
                for (int k = 0; k < split.Length; k++) split[k] = kept[k] != water ? kept[k] : part[k] == pocket ? own : part[k] == sea ? water : 0;
                waters = Spread(split);
                var mouths = Bounds().FindAll(g => g.from == water && g.to == own);
                waters = kept;
                if (mouths.Count == 0 || mouths.Count > 4 || mouths.Sum(g => g.wide) > 2f * ShipReach - G || mouths.Exists(g => Spot.Km(g.at, spot) < 4f || water == Inner && Spot.Km(g.at, city) < 20f)) continue;
                foreach (var s in Group(mouths)) { s.door = true; s.owner = Faction.NewWorld; straits.Add(s); }
                return;
            }

            // or one gap that is long to sail round
            if (leg.Count < 2) return;
            float Length(List<int> shut)
            {
                var price = new float[M * M];
                for (int k = 0; k < price.Length; k++) price[k] = waters[k] == water ? 0.5f : float.PositiveInfinity;
                foreach (int k in shut) price[k] = float.PositiveInfinity;
                return new Ways(price, M, M, new[] { leg[0] }).far[leg[leg.Count - 1]] * G;
            }
            var gaps = new List<Gate>();
            for (int q = 0; q < leg.Count; q++)
            {
                var at = new Spot(leg[q] / M, leg[q] % M);
                if (dist[leg[q]] * G > ShipReach || Spot.Km(at, spot) < 4f || water == Inner && Spot.Km(at, city) < 20f) continue;
                bool least = true;
                for (int c = Math.Max(0, q - 8); c <= Math.Min(leg.Count - 1, q + 8); c++) if (dist[leg[c]] < dist[leg[q]] || dist[leg[c]] == dist[leg[q]] && c < q) least = false;
                if (!least) continue;
                var (a, b) = Across(leg[q]);
                float wide = Math.Max(G, Spot.Km(a, b) - G);
                if (wide <= 2f * ShipReach - G) gaps.Add(new Gate { at = at, a = a, b = b, wide = wide, from = water, to = water });
            }
            if (gaps.Count == 0) return;
            float straight = Length(new List<int>());
            foreach (var g in gaps.OrderBy(g => g.wide).Take(4))
            {
                var shut = new List<int>();
                for (int c = 0; c <= 60; c++)
                {
                    int i = (int)(g.a.i + (g.b.i - g.a.i) * c / 60f + 0.5f), j = (int)(g.a.j + (g.b.j - g.a.j) * c / 60f + 0.5f);
                    shut.Add(i * M + j); shut.AddRange(Round(i * M + j));
                }
                if (Length(shut) - straight < LongWay) continue;
                foreach (var s in Group(new List<Gate> { g })) { s.door = true; s.owner = Faction.NewWorld; straits.Add(s); }
                return;
            }
        }

        const float LongWay = 12f;                         // km that make a gap worth shutting

        /// <summary>Is this world worth the rest of the work: has every power its ports in the ring and straits for forts.</summary>
        bool Hopeful()
        {
            foreach (var who in new[] { Faction.FirstEmpire, Faction.SecondEmpire })
            {
                if (ports.Count(q => q.place == PortPlace.Ring && q.owner == who) < LeastRing) return false;
                if (straits.Where(s => s.owner == who && s.Joins(Inner) && s.Best >= 0.8f).Sum(s => s.forts.Count) < LeastForts) return false;
            }
            return true;
        }

        const int LeastRing = 7;
        int LeastForts => attempt < 4 ? 2 : 1;

        /// <summary>Which straits of the ring to shut first: ships from outside take the shortest way to the three places.</summary>
        void Rank()
        {
            var ring = straits.FindAll(s => s.Joins(Inner));
            if (ring.Count == 0) return;
            const int K = M / 2;                           // cells of 1 km are enough for lengths
            float[][] Field(Func<int, bool> on, List<Spot> starts)
            {
                var ok = Where(K * K, k => on(waters[k / K * 2 * M + k % K * 2]));
                var near = new int[K * K];
                DistanceField.Compute(ok, K, new float[K * K], near);
                var cost = new float[K * K];
                for (int k = 0; k < cost.Length; k++) cost[k] = ok[k] ? 0.5f : float.PositiveInfinity;
                int Cell(Spot s) => near[(int)Clamp(s.i / 2f, 0, K - 1) * K + (int)Clamp(s.j / 2f, 0, K - 1)];
                var to = new float[starts.Count][];
                Parallel.For(0, starts.Count, MapThreads.Options, q =>
                {
                    int s = Cell(starts[q]);
                    var far = s < 0 ? null : new Ways(cost, K, K, new[] { s }).far;
                    to[q] = ring.Select(t => { int c = Cell(t.at); return far == null || c < 0 ? float.PositiveInfinity : far[c]; }).ToArray();
                });
                return to;
            }
            var from = new List<Spot>();
            foreach (int i in new[] { 4, M / 2, M - 6 }) foreach (int j in new[] { 4, M / 2, M - 6 }) if (waters[i * M + j] == Ocean) from.Add(new Spot(i, j));
            foreach (var q in ports) if (q.role == 3 && !q.inside && (q.place == PortPlace.StartPlateau || q.place == PortPlace.SecondPlateau || q.place == PortPlace.LoneIsland)) from.Add(At(q));
            var inside = Field(w => w == Inner, new List<Spot> { delta, city, mine });
            var outside = Field(w => w > 0 && w != Inner, from);
            var alive = new HashSet<int>(Enumerable.Range(0, ring.Count));
            for (int turnNo = 1; alive.Count > 0; turnNo++)
            {
                var hits = new int[ring.Count];
                foreach (var a in inside)
                    foreach (var b in outside)
                    {
                        int first = -1;
                        foreach (int s in alive) if (!float.IsInfinity(a[s] + b[s]) && (first < 0 || a[s] + b[s] < a[first] + b[first] || a[s] + b[s] == a[first] + b[first] && s < first)) first = s;
                        if (first >= 0) hits[first]++;
                    }
                int top = alive.OrderByDescending(s => hits[s]).ThenBy(s => s).First();
                ring[top].rank = turnNo; ring[top].share = hits[top] / (float)Math.Max(1, inside.Length * outside.Length);
                alive.Remove(top);
            }
        }

        // ---------------------------------------------------------------- whose it is

        /// <summary>Who shares a place and in what parts (#364).</summary>
        static readonly Dictionary<PortPlace, (Faction who, int part)[]> Parts = new Dictionary<PortPlace, (Faction, int)[]>
        {
            [PortPlace.StartPlateau] = new[] { (Faction.FirstEmpire, 3), (Faction.NewWorld, 3), (Faction.FreeHavens, 2) },
            [PortPlace.SecondPlateau] = new[] { (Faction.Company, 2), (Faction.FreeHavens, 6) },
            [PortPlace.InnerPlateau] = new[] { (Faction.NewWorld, 2), (Faction.FreeHavens, 2), (Faction.Company, 4) },
        };
        const int Sector = 6;                              // the New World's ports in the ring

        /// <summary>Whole numbers of ports by parts, everybody at least one while there are enough.</summary>
        static int[] Quota((Faction who, int part)[] parts, int n)
        {
            float all = parts.Sum(p => p.part);
            var to = parts.Select(p => Math.Max(1, (int)(n * p.part / all))).ToArray();
            while (to.Sum() < n) to[Enumerable.Range(0, to.Length).OrderByDescending(k => n * parts[k].part / all - to[k]).First()]++;
            while (to.Sum() > n) to[Array.IndexOf(to, to.Max())]--;
            return to;
        }

        /// <param name="chosen">where the New World's strait is, when it has been chosen already</param>
        void ShareOut(Spot? chosen)
        {
            foreach (var place in Parts.Keys)
            {
                var left = ports.FindAll(q => q.place == place);
                var quota = Quota(Parts[place], left.Count);
                for (int f = 0; f < quota.Length; f++)
                {
                    var who = Parts[place][f].who;
                    Site heart = null;
                    for (int k = 0; k < quota[f]; k++)
                    {
                        // the empire sits by its best harbour, settlers on the largest land or by their city, the
                        // Company where the land is rich; the free havens have what the others do not want
                        float Want(Site q)
                        {
                            float near = heart == null ? 0f : Km(q, heart);
                            if (who == Faction.FirstEmpire) return near + q.far - 20f * q.role;
                            if (who == Faction.NewWorld) return place == PortPlace.InnerPlateau ? Spot.Km(At(q), city) : near - 0.5f * q.land;
                            if (who == Faction.Company) return -q.land;
                            return 20f * q.role - q.far;
                        }
                        var best = left.OrderBy(Want).First();
                        heart = heart ?? best;
                        best.owner = who;
                        left.Remove(best);
                    }
                }
            }

            foreach (var q in ports) if (q.place == PortPlace.City) q.owner = Faction.NewWorld; else if (q.place == PortPlace.Mine) q.owner = Faction.Company;
            var havens = ports.FindAll(q => q.place == PortPlace.Delta);       // the first lies farthest up the river
            var three = new List<Faction> { Faction.Company, Faction.FreeHavens, Faction.NewWorld };
            for (int k = 1; k < havens.Count && three.Count > 0; k++) { int c = r.Range(0, three.Count); havens[k].owner = three[c]; three.RemoveAt(c); }

            // the ring: the New World about one good deep strait, an empire on either side of it
            var ring = ports.Where(q => q.place == PortPlace.Ring).OrderBy(q => q.along).ToList();
            int from = Math.Max(0, (ring.Count - Sector) / 2);
            float top = float.MinValue;
            gateway = null;
            var floor = Pool(seabed.height);
            var shore = Away(Where(M * M, k => floor[k] >= 3.5f), M);
            float Apart(Gate g) => 2f * shore[(int)g.at.i * M + (int)g.at.j] * G - G;
            foreach (var s in straits)
            {
                if (!s.Joins(Inner) || !s.Joins(Ocean)) continue;
                if (chosen == null ? s.Best < 0.8f || s.forts.Count == 0 || s.gates.Max(Apart) < PassageLeast + 0.5f : !s.gates.Exists(g => Spot.Km(g.at, chosen.Value) < 2.5f)) continue;
                int before = ring.Count(q => q.along < s.along), even = (ring.Count - Sector) / 2;
                int at = Math.Max(0, Math.Min(ring.Count - Sector, (int)Clamp(even, before - Sector + 1, before - 1)));
                float worth = 0.5f * Math.Min(s.Best, 3f) - 0.3f * Math.Max(0f, s.wide - 6f) + 2f * s.share - 0.8f * Math.Abs(at - even);
                if (worth > top) { top = worth; gateway = s; from = at; gatewayAt = s.gates.OrderByDescending(Apart).First().at; }
            }
            for (int k = 0; k < ring.Count; k++) ring[k].owner = k < from ? Faction.SecondEmpire : k < from + Sector ? Faction.NewWorld : Faction.FirstEmpire;

            // lone islands: mostly free havens; the largest is the Company's, those on an empire's way are the empire's
            var lone = ports.FindAll(q => q.place == PortPlace.LoneIsland);
            int others = lone.Count / 2;
            foreach (var q in lone) q.owner = Faction.FreeHavens;
            var rich = lone.OrderByDescending(q => q.land).FirstOrDefault();
            if (others > 0 && rich.land >= 8f) { rich.owner = Faction.Company; others--; }
            foreach (var (who, place) in new[] { (Faction.FirstEmpire, PortPlace.StartPlateau), (Faction.SecondEmpire, PortPlace.SecondPlateau) })
            {
                Spot Heart(List<Site> of) => new Spot((float)of.Average(q => q.i), (float)of.Average(q => q.j));
                var mine = ring.FindAll(q => q.owner == who); var outer = ports.FindAll(q => q.place == place);
                if (others == 0 || mine.Count == 0 || outer.Count == 0) continue;
                Spot a = Heart(mine), b = Heart(outer);
                float Round(Site q) => Spot.Km(a, At(q)) + Spot.Km(At(q), b) - Spot.Km(a, b);
                var way = lone.Where(q => q.owner == Faction.FreeHavens && !q.inside).OrderBy(Round).FirstOrDefault();
                if (way != null && Round(way) < 25f) { way.owner = who; others--; }
            }

            // a strait is the nearest port's, but the New World has only one great strait
            foreach (var s in straits)
            {
                var pool = s.Joins(Inner) && ring.Count > 0 ? ring : ports;
                s.owner = pool.OrderBy(q => Spot.Km(At(q), s.at)).First().owner;
                if (s != gateway && s.owner == Faction.NewWorld && s.Joins(Inner) && (s.Best >= 0.8f && s.wide > 2f))
                    s.owner = s.along > (gateway?.along ?? 0f) ? Faction.FirstEmpire : Faction.SecondEmpire;
            }
            if (gateway != null) gateway.owner = Faction.NewWorld;
        }

        /// <summary>A fort is a huge investment: the empires have two or three each, the New World's stand at its one
        /// great strait. Elsewhere ships keep watch, or nobody.</summary>
        void Fortify()
        {
            var keep = new HashSet<Strait>();
            if (gateway != null) keep.Add(gateway);
            foreach (var who in new[] { Faction.FirstEmpire, Faction.SecondEmpire })
            {
                int have = 0;
                float Worth(Strait s) => 2f * s.share + (s.rank > 0 && s.rank <= 10 ? 1f : 0f) + (s.rank > 0 ? 0.5f : 0f) + 0.4f * Math.Min(s.Best, 2f) - 0.1f * s.wide;
                foreach (var s in straits.Where(s => s.owner == who && s.Joins(Inner) && s.forts.Count > 0 && s != gateway && s.Best >= 0.8f).OrderByDescending(Worth))
                {
                    if (have + s.forts.Count > 3 || have >= 2 && !(s.rank > 0 && s.rank <= 10)) continue;
                    keep.Add(s); have += s.forts.Count;
                }
            }
            foreach (var s in straits)
            {
                if (keep.Contains(s)) continue;
                s.guard = Hold(s.gates, false, out s.forts, out s.wide);
                s.hidden = s.wide <= 2f && !s.door;                   // a narrow way that nobody has marked
            }
        }

        // ---------------------------------------------------------------- is it a good world

        void JudgePlaces()
        {
            foreach (var place in Parts.Keys) if (ports.Count(q => q.place == place) < 6) faults.Add($"{place}: few ports");
        }

        /// <summary>Is the way from the city to the ocean wide enough everywhere?</summary>
        bool JudgePassage(float[] g)
        {
            float[] room = Away(Where(M * M, k => g[k] >= -PassageDepth), M);
            int slim = passage.Where(k => Hypot(k / M - city.i, k % M - city.j) * G > 2f).OrderBy(k => room[k]).DefaultIfEmpty(-1).First();
            passageWide = slim < 0 ? 0f : 2f * room[slim] * G - G;
            if (gateway == null || slim < 0 || passageWide >= PassageLeast) return true;
            faults.Add($"the way from the city to the ocean is {passageWide:0.0} km wide {Spot.Km(new Spot(slim / M, slim % M), city):0} km from the city, {Spot.Km(new Spot(slim / M, slim % M), gatewayAt):0} km from the strait");
            return false;
        }

        void Judge()
        {
            var g = Pool(seabed.height);
            JudgePlaces();
            if (gateway == null) faults.Add("the New World has no great strait");
            foreach (var who in new[] { Faction.FirstEmpire, Faction.SecondEmpire }) 
            {
                int n = ports.Count(q => q.place == PortPlace.Ring && q.owner == who), forts = straits.Where(s => s.owner == who).Sum(s => s.forts.Count);
                if (n < LeastRing) faults.Add($"{who}: {n} ports in the ring");
                if (forts < LeastForts) faults.Add($"{who}: {forts} forts");
            }
            if (straits.Sum(s => s.forts.Count) < 4) faults.Add("few forts");
            JudgePassage(g);
            if (gateway != null && gateway.forts.Count == 0) faults.Add($"the New World's strait has no fort: {gateway.wide:0.0} km, {gateway.gates.Count} openings");
            for (int role = 3; role >= 2; role--)          // every port has a way to the ocean for its ships
            {
                float need = role == 3 ? Great : Middle;
                int sea = Largest(Label(Where(M * M, k => g[k] < -need), M, M, true, out var lab));
                bool ocean = false;
                for (int k = 0; k < waters.Length && !ocean; k++) ocean = lab[k] == sea && waters[k] == Ocean;
                if (!ocean) faults.Add("the largest sea is not the ocean");
                foreach (var q in ports)
                {
                    if (q.role != role) continue;
                    bool near = false;
                    for (int i = Math.Max(0, q.i - 4); i <= Math.Min(M - 1, q.i + 4) && !near; i++)
                        for (int j = Math.Max(0, q.j - 4); j <= Math.Min(M - 1, q.j + 4); j++) if (lab[i * M + j] == sea) { near = true; break; }
                    if (!near) faults.Add($"{q.place} port of {q.owner} at {q.j * G:0},{q.i * G:0} km has no way out");
                }
            }
        }
    }
}
