using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using static SailingGame.MapGen.SeabedFields;

namespace SailingGame.MapGen
{
    /// <summary>
    /// What a career's map knows of its world beside the ports (MECHANICS.md M22.19, #401): forts on the real coast, straits with
    /// the two places they are watched from, and whose waters are whose. Worked out from the world, not saved, so careers begun
    /// before it have it too; a world of version 1 has none. It is how things are when a career begins. Any thread.
    /// </summary>
    public sealed class WorldPlaces
    {
        /// <summary>How far from its islands, forts and straits a faction's waters go, m, and how far a fort's guns reach.</summary>
        public const float Reach = 15000f, FortReach = 2000f;
        /// <summary>The least circle before a strait, m across; a wider strait has a circle this much wider than itself.</summary>
        const float LeastWatch = 3000f, Wider = 1500f;
        /// <summary>A port this near decides whose an entrance is, m.</summary>
        const float PortHolds = 25000f;
        /// <summary>Cells a side of <see cref="holder"/>.</summary>
        public const int N = 1024;

        /// <summary>An entrance of a strait: from this circle ships catch those who go in. Straits one after another or side by side
        /// may have one between them: then it is the same object.</summary>
        public sealed class Mouth
        {
            public float x, z, radius;
            public Faction owner;
        }

        public sealed class Strait
        {
            /// <summary>Index in <see cref="WorldData.straits"/>; of one found here (<see cref="Sea.Narrows"/>) <see cref="Found"/> + its cell.</summary>
            public int id;
            public string name;
            /// <summary>The middle of its narrowest place; its width, all openings together, m.</summary>
            public float x, z, wide;
            /// <summary>Both its entrances, each held by itself: who goes through needs the leave of both.</summary>
            public Mouth one, other;
            public bool hidden, gateway;
            /// <summary>The least water on its deep way, m.</summary>
            public float depth;
            /// <summary>The deep way through, from one entrance to the other, and the edges of its deep water there
            /// : x, z, m.</summary>
            public List<(float x, float z)> fairway;
            public List<List<(float x, float z)>> banks;
        }
        public const int Found = 1000000;
        /// <summary>A strait's water, m: a deep one lets every ship through, a middling one those of the line that are not the
        /// largest, a small one frigates and the lightest of the line.</summary>
        public const float Deep = WorldPlan.Great, Middling = 7.1f, Small = 6.1f;

        public sealed class Fort
        {
            /// <summary>Index in <see cref="WorldData.straits"/> × 8 + which of its forts.</summary>
            public int id;
            public string name;
            public float x, z;
            public Faction owner;
        }

        /// <summary>Where a port is shut in: who holds all the circles lets nobody out. They lie out of reach of the port's guns and of its
        /// side's forts.</summary>
        public sealed class Blockade
        {
            /// <summary>One or two, a ship to each, at first the port's own side's; a strait's own circle if the way out goes through it. None:
            /// an open coast, for a squadron only.</summary>
            public List<Mouth> circles = new List<Mouth>();
            /// <summary>Those whose circles they are.</summary>
            public List<Strait> straits = new List<Strait>();
        }
        /// <summary>By the port's id. None for a port whose ways out are all too shallow here to be told.</summary>
        public readonly Dictionary<int, Blockade> blockades = new Dictionary<int, Blockade>();

        public readonly List<Strait> straits = new List<Strait>();
        public readonly List<Fort> forts = new List<Fort>();
        /// <summary>Whose waters, row 0 = south: 0 nobody's, else the faction + 1.</summary>
        public readonly byte[] holder = new byte[N * N];
        /// <summary>To the nearest cell held otherwise, m.</summary>
        public readonly float[] inside = new float[N * N];

        /// <summary>The edges of the waters, closed lines with the holder's side on the left; x, z, m.</summary>
        public readonly List<(byte who, List<(float x, float z)> line)> borders = new List<(byte, List<(float, float)>)>();
        /// <summary>The sheet's own frame, share of its side: nobody's.</summary>
        const float Frame = 0.016f;

        readonly WorldData world;
        readonly HashSet<string> named = new HashSet<string>();

        WorldPlaces(WorldData world) => this.world = world;

        public static WorldPlaces Of(WorldData world)
        {
            var w = new WorldPlaces(world);
            var floor = WorldFloor.Of(world);
            if (world.version < 2 || floor == null) return w;
            var sea = new Sea(floor, WorldPlan.Great);
            for (int k = 0; k < world.straits.Count; k++) w.Add(k, world.straits[k], sea);
            // on the plateaus few ways between the ports are deep
            var waters = new[] { sea, null, null };
            Parallel.For(1, 3, MapThreads.Options, k => waters[k] = new Sea(floor, k == 1 ? Middling : Small));
            foreach (var water in waters)
                foreach (var s in water.Narrows(w.straits, world.ports))
                {
                    s.one.owner = w.HolderBy(s.one, s, w.NearestHolder(s.x, s.z));
                    s.other.owner = w.HolderBy(s.other, s, w.NearestHolder(s.x, s.z));
                    s.name = "Протока " + w.NameBy(s.x, s.z);
                    w.straits.Add(s);
                }
            w.Join();
            var middle = new Sea(floor, WorldPlan.Middle);
            var shut = new Blockade[world.ports.Count];
            Parallel.For(0, shut.Length, MapThreads.Options, k =>
            {
                var p = world.ports[k];
                var guns = new List<(float x, float z)> { (p.site.x, p.site.z) };
                foreach (var f in w.forts) if (f.owner == p.faction) guns.Add((f.x, f.z));
                shut[k] = (p.role == 3 ? sea : middle).Shut(p, guns, w.straits);
            });
            for (int k = 0; k < shut.Length; k++) if (shut[k] != null) w.blockades[world.ports[k].id] = shut[k];
            w.ShareOut();
            return w;
        }

        void Add(int id, WorldStrait s, Sea sea)
        {
            bool whole = s.gateway || s.door || s.forts.Length > 0;
            var at = new Strait { id = id, x = s.x, z = s.z, wide = s.wide, hidden = s.hidden, gateway = s.gateway };
            float radius = Math.Max(LeastWatch, s.wide + Wider) * 0.5f;
            sea.Mouths(at, radius);
            at.one.owner = whole ? s.owner : HolderBy(at.one, at, s.owner);
            at.other.owner = whole ? s.owner : HolderBy(at.other, at, s.owner);
            at.name = s.gateway ? "Ворота Нового Світу" : "Протока " + NameBy(at.x, at.z);
            straits.Add(at);
            for (int f = 0; f + 1 < s.forts.Length; f += 2)
            {
                var (x, z) = Coast(s.forts[f], s.forts[f + 1]);
                forts.Add(new Fort { id = id * 8 + f / 2, x = x, z = z, owner = s.owner, name = "Форт " + NameBy(x, z) });
            }
        }

        static float Sq(float x, float z) => x * x + z * z;

        Faction NearestHolder(float x, float z)
        {
            float best = float.MaxValue;
            var who = Faction.FreeHavens;
            foreach (var p in world.ports)
            {
                float d = Sq(p.site.x - x, p.site.z - z);
                if (d < best && p.faction != Faction.Natives) { best = d; who = p.faction; }
            }
            return who;
        }

        /// <summary>Circles of different straits that lie over one another become one round both, its holder the larger one's.</summary>
        void Join()
        {
            for (bool again = true; again;)
            {
                again = false;
                foreach (var a in straits)
                    foreach (var b in straits)
                    {
                        if (a.id >= b.id || a.hidden || b.hidden) continue;   // it would tell of the hidden one
                        foreach (var (p, q) in new[] { (a.one, b.one), (a.one, b.other), (a.other, b.one), (a.other, b.other) })
                        {
                            if (p == q || Opposite(p, q)) continue;
                            float d = (float)Math.Sqrt(Sq(p.x - q.x, p.z - q.z)), small = Math.Min(p.radius, q.radius), large = Math.Max(p.radius, q.radius);
                            if (d > p.radius + q.radius - 0.4f * small) continue;
                            var big = p.radius >= q.radius ? p : q;
                            var little = big == p ? q : p;
                            var m = new Mouth { x = big.x, z = big.z, radius = large, owner = big.owner };
                            if (d + small > large)
                            {
                                m.radius = (d + small + large) * 0.5f;
                                float k = (m.radius - large) / d;
                                m.x += (little.x - big.x) * k; m.z += (little.z - big.z) * k;
                            }
                            foreach (var s in straits)
                            {
                                if (s.one == p || s.one == q) s.one = m;
                                if (s.other == p || s.other == q) s.other = m;
                            }
                            again = true;
                            break;
                        }
                    }
            }

            // both ends of one strait stay two
            bool Opposite(Mouth p, Mouth q)
            {
                foreach (var s in straits) if (s.one == p && s.other == q || s.one == q && s.other == p) return true;
                return false;
            }
        }

        /// <summary>Whose the nearest port on the entrance's own side of the strait is.</summary>
        Faction HolderBy(Mouth m, Strait s, Faction otherwise)
        {
            float best = PortHolds * PortHolds;
            foreach (var p in world.ports)
            {
                float d = Sq(p.site.x - m.x, p.site.z - m.z);
                bool there = (p.site.x - s.x) * (m.x - s.x) + (p.site.z - s.z) * (m.z - s.z) > 0f;
                if (d < best && there && p.faction != Faction.Natives) { best = d; otherwise = p.faction; }
            }
            return otherwise;
        }

        /// <summary>After the nearest island no other place here is called after.</summary>
        string NameBy(float x, float z)
        {
            string name = "";
            float best = float.MaxValue;
            foreach (var i in world.islands)
            {
                float d = (float)Math.Sqrt(Sq(i.x - x, i.z - z)) - i.radius;
                if (d < best && !named.Contains(i.name)) { best = d; name = i.name; }
            }
            named.Add(name);
            return name;
        }

        /// <summary>The plan's forts stand on cells of 500 m, the coast has moved since: onto it.</summary>
        (float x, float z) Coast(float x, float z)
        {
            float best = float.MaxValue, atX = x, atZ = z;
            void Near(float[] ring)
            {
                for (int k = 0; ring != null && k + 1 < ring.Length; k += 2)
                {
                    float d = Sq(ring[k] - x, ring[k + 1] - z);
                    if (d < best) { best = d; atX = ring[k]; atZ = ring[k + 1]; }
                }
            }
            foreach (var i in world.islands)
                if (Sq(i.x - x, i.z - z) < Sq(i.radius + 5000f, 0f)) foreach (var ring in i.outline) Near(ring);
            Near(world.mainland);
            foreach (var ring in world.shores) Near(ring);
            return (atX, atZ);
        }

        // ---------------------------------------------------------------- whose waters

        /// <summary>Every cell within <see cref="Reach"/> goes to the nearest holder, so two of them part half-way.</summary>
        void ShareOut()
        {
            float cell = world.size / N, half = world.size * 0.5f;
            var of = new byte[N * N];
            void Hold(float x, float z, Faction who)
            {
                int i = (int)((x + half) / cell), j = (int)((z + half) / cell);
                if (who != Faction.Natives && i >= 0 && j >= 0 && i < N && j < N) of[j * N + i] = (byte)(who + 1);
            }
            var home = new Dictionary<int, List<Port>>();
            foreach (var p in world.ports)
            {
                Hold(p.site.x, p.site.z, p.faction);
                if (p.island < 0) continue;
                if (!home.TryGetValue(p.island, out var all)) home[p.island] = all = new List<Port>();
                all.Add(p);
            }
            foreach (var h in home)   // a coast with ports of several is shared out among them
                foreach (var ring in world.islands[h.Key].outline)
                    for (int k = 0; k + 1 < ring.Length; k += 2)
                    {
                        Port by = null;
                        float best = float.MaxValue;
                        foreach (var p in h.Value)
                        {
                            float d = Sq(p.site.x - ring[k], p.site.z - ring[k + 1]);
                            if (d < best) { best = d; by = p; }
                        }
                        Hold(ring[k], ring[k + 1], by.faction);
                    }
            foreach (var s in straits)
            {
                if (s.hidden) continue;   // nobody watches it, and its waters would tell of it
                Hold(s.one.x, s.one.z, s.one.owner);
                Hold(s.other.x, s.other.z, s.other.owner);
            }
            foreach (var f in forts) Hold(f.x, f.z, f.owner);

            var site = new bool[N * N];
            for (int k = 0; k < site.Length; k++) site[k] = of[k] > 0;
            var far = new float[N * N];
            var nearest = new int[N * N];
            DistanceField.Compute(site, N, far, nearest);
            int edge = (int)Math.Ceiling(Frame * N);
            for (int j = edge; j < N - edge; j++)
                for (int k = j * N + edge; k < j * N + N - edge; k++) if (nearest[k] >= 0 && far[k] * cell <= Reach) holder[k] = of[nearest[k]];
            for (int k = 0; k < site.Length; k++)
            {
                int i = k % N, j = k / N;
                site[k] = i > 0 && holder[k - 1] != holder[k] || i < N - 1 && holder[k + 1] != holder[k] || j > 0 && holder[k - N] != holder[k] || j < N - 1 && holder[k + N] != holder[k];
            }
            DistanceField.Compute(site, N, inside);
            for (int k = 0; k < inside.Length; k++) inside[k] *= cell;
            Trace(cell, half);
        }

        /// <summary>The cells' edges as smooth lines. Neighbours trace their common edge alike, so their lines lie together.</summary>
        void Trace(float cell, float half)
        {
            const int W = N + 1;
            var next = new Dictionary<int, int>();
            for (byte who = 1; who <= 6; who++)
            {
                // sides of cells, the holder on the left; a corner where two cells touch is left by the second side to come there
                next.Clear();
                var second = new Dictionary<int, int>();
                void Side(int from, int to) { if (!next.TryAdd(from, to)) second[from] = to; }
                for (int k = 0; k < holder.Length; k++)
                {
                    if (holder[k] != who) continue;
                    int a = k / N * W + k % N;      // its south-western corner
                    if (holder[k - N] != who) Side(a, a + 1);
                    if (holder[k + 1] != who) Side(a + 1, a + 1 + W);
                    if (holder[k + N] != who) Side(a + 1 + W, a + W);
                    if (holder[k - 1] != who) Side(a + W, a);
                }
                while (next.Count > 0)
                {
                    int start = 0;
                    foreach (var n in next) { start = n.Key; break; }
                    var line = new List<(float x, float z)>();
                    for (int at = start; next.TryGetValue(at, out int to);)
                    {
                        if (second.TryGetValue(at, out int also)) { next[at] = also; second.Remove(at); } else next.Remove(at);
                        line.Add((at % W * cell - half, at / W * cell - half));
                        at = to;
                    }
                    if (line.Count >= 24) borders.Add((who, Smooth(line, 3, 3, 3, true)));
                }
            }
        }

        /// <summary>Every point the mean of <paramref name="reach"/> on either side, so many times; then every <paramref name="keep"/>th.</summary>
        static List<(float x, float z)> Smooth(List<(float x, float z)> line, int reach, int times, int keep, bool closed)
        {
            int n = line.Count;
            for (; times > 0; times--)
            {
                var to = new List<(float x, float z)>(n);
                for (int k = 0; k < n; k++)
                {
                    int w = closed ? reach : Math.Min(reach, Math.Min(k, n - 1 - k));
                    float x = 0f, z = 0f;
                    for (int q = k - w; q <= k + w; q++) { var p = line[(q + n) % n]; x += p.x; z += p.z; }
                    to.Add((x / (2 * w + 1), z / (2 * w + 1)));
                }
                line = to;
            }
            var some = new List<(float x, float z)>();
            for (int k = 0; k < n; k += keep) some.Add(line[k]);
            if (!closed && (n - 1) % keep != 0) some.Add(line[n - 1]);
            return some;
        }

        // ---------------------------------------------------------------- the straits' entrances

        /// <summary>The sea for ships that need so much water, cells of 500 m, row 0 = south.</summary>
        sealed class Sea
        {
            readonly int n;
            readonly float cell, half;
            readonly bool[] open;
            readonly float[] bank;     // to the nearest bank, cells
            readonly int[] nearest;
            readonly WorldFloor fine;
            readonly float depth;
            readonly float[] water;    // m

            public Sea(WorldFloor floor, float depth)
            {
                this.depth = depth;
                fine = floor;
                n = floor.n / 2; cell = floor.size / n; half = floor.size * 0.5f;
                var shut = new bool[n * n];
                water = new float[n * n];
                for (int k = 0; k < shut.Length; k++) 
                {
                    // the shallowest of four, as the plan that found the straits
                    int q = k / n * 2 * floor.n + k % n * 2;
                    int least = Math.Min(Math.Min(floor.cells[q], floor.cells[q + 1]), Math.Min(floor.cells[q + floor.n], floor.cells[q + floor.n + 1]));
                    water[k] = least * WorldFloor.Unit;
                    shut[k] = water[k] <= depth;
                }
                var size = Label(shut, n, n, true, out var which);   // a lone shoal makes no strait, as in WorldPlan
                open = new bool[n * n];
                for (int k = 0; k < open.Length; k++) { open[k] = !shut[k] || size[which[k]] * cell * cell < 5e6f; shut[k] = !open[k]; }
                bank = new float[n * n]; nearest = new int[n * n];
                DistanceField.Compute(shut, n, bank, nearest);
            }

            float X(float i) => (i + 0.5f) * cell - half;

            /// <summary>The shore nearest to a cell and the one opposite it, cells; the distance between them.</summary>
            float Across(int c, float most, out float ai, out float aj, out float bi, out float bj)
            {
                int ci = c % n, cj = c / n;
                ai = nearest[c] % n; aj = nearest[c] / n;
                float vi = ai - ci, vj = aj - cj, vl = (float)Math.Sqrt(Sq(vi, vj)), best = float.MaxValue;
                bi = ci - vi; bj = cj - vj;
                int reach = (int)(most / cell) + 2;
                for (int j = Math.Max(0, cj - reach); j <= Math.Min(n - 1, cj + reach); j++)
                    for (int i = Math.Max(0, ci - reach); i <= Math.Min(n - 1, ci + reach); i++)
                    {
                        if (open[j * n + i]) continue;
                        float l = (float)Math.Sqrt(Sq(i - ci, j - cj));
                        if (l < best && (i - ci) * vi + (j - cj) * vj < -0.5f * l * vl) { best = l; bi = i; bj = j; }
                    }
                return vl + best;
            }

            /// <summary>The widest opening looked for, the least way round it that makes it worth holding, how far from a port its
            /// ways are followed, and how near to one a narrow is its harbour's own, m.</summary>
            const float Widest = 7000f, LongRound = 6000f, Voyage = 50000f, Harbour = 3000f;
            /// <summary>So many ways go through a strait worth a name; there and back are two.</summary>
            const int Used = 2;

            /// <summary>
            /// The plan finds where two waters meet; narrows one behind another within one water, and those on the plateaus, it
            /// leaves out. Here they are: the narrow places on the ways from port to port and from a port to the open sea, open to
            /// both sides and long to sail round. The most used first.
            /// </summary>
            public List<Strait> Narrows(List<Strait> known, List<Port> ports)
            {
                // cells in the middle of an opening: their nearest banks are on opposite sides. That of the other side, by cell
                var middle = new Dictionary<int, int>();
                float most = Widest * 0.5f / cell + 0.5f;
                for (int j = 1; j < n - 1; j++)
                    for (int i = 1; i < n - 1; i++)
                    {
                        int c = j * n + i;
                        if (!open[c] || bank[c] > most) continue;
                        float far = Math.Max(1.7f * bank[c], 1.9f);
                        for (int dj = -1; dj <= 1; dj++)
                            for (int di = -1; di <= 1; di++)
                            {
                                int q = c + dj * n + di;
                                if (!open[q]) continue;
                                float d = (float)Math.Sqrt(Sq(nearest[q] % n - nearest[c] % n, nearest[q] / n - nearest[c] / n));
                                if (d >= far) { far = d; middle[c] = nearest[q]; }
                            }
                    }

                var at = ports.ConvertAll(Anchorage);
                var through = new List<int>[ports.Count];
                Parallel.For(0, ports.Count, MapThreads.Options, k => through[k] = Tight(k, at, most));
                var uses = new Dictionary<int, int>();
                foreach (var all in through)
                    foreach (int c in all)
                    {
                        int best = -1;
                        float least = float.MaxValue;
                        for (int dj = -3; dj <= 3; dj++)
                            for (int di = -3; di <= 3; di++)
                            {
                                int q = c + dj * n + di;
                                if (q < 0 || q >= bank.Length || !middle.ContainsKey(q)) continue;
                                float worth = bank[q] + 0.3f * (float)Math.Sqrt(Sq(di, dj));
                                if (worth < least) { least = worth; best = q; }
                            }
                        if (best >= 0) { uses.TryGetValue(best, out int had); uses[best] = had + 1; }
                    }
                // ways through one opening may mark neighbouring cells of it
                var some = new List<(int used, int at)>();
                foreach (var u in uses)
                {
                    int sum = 0;
                    for (int dj = -3; dj <= 3; dj++) for (int di = -3; di <= 3; di++) if (uses.TryGetValue(u.Key + dj * n + di, out int more)) sum += more;
                    if (sum >= Used) some.Add((sum, u.Key));
                }
                some.Sort((a, b) => a.used != b.used ? b.used.CompareTo(a.used) : bank[a.at] != bank[b.at] ? bank[a.at].CompareTo(bank[b.at]) : a.at.CompareTo(b.at));
                var found = new List<Strait>();
                foreach (var (_, c) in some)
                {
                    int a = nearest[c], b = middle[c];
                    float x = X(c % n), z = X(c / n), wide = Math.Max(cell, (float)Math.Sqrt(Sq(a % n - b % n, a / n - b / n)) * cell - cell);
                    if (Close(known, x, z, wide) || Close(found, x, z, wide) || ports.Exists(p => Sq(p.site.anchorX - x, p.site.anchorZ - z) < Harbour * Harbour) || !LongWay(c, a, b)) continue;
                    var s = new Strait { id = Found + c, x = x, z = z, wide = wide };
                    if (Mouths(s, c, a % n, a / n, b % n, b / n, Math.Max(LeastWatch, wide + Wider) * 0.5f) && s.depth > depth) found.Add(s);   // not over a lone shoal
                }
                return found;

                static bool Close(List<Strait> all, float x, float z, float wide)
                {
                    foreach (var s in all) { float d = 2500f + 0.4f * (wide + s.wide); if (Sq(s.x - x, s.z - z) < d * d) return true; }
                    return false;
                }
            }

            /// <summary>The water nearest to a port's anchorage; −1: these ships do not come there.</summary>
            int Anchorage(Port p)
            {
                int i = (int)((p.site.anchorX + half) / cell), j = (int)((p.site.anchorZ + half) / cell), best = -1;
                float least = float.MaxValue;
                for (int dj = -4; dj <= 4; dj++)
                    for (int di = -4; di <= 4; di++)
                    {
                        int x = i + di, z = j + dj;
                        if (x < 0 || z < 0 || x >= n || z >= n || !open[z * n + x] || Sq(di, dj) >= least) continue;
                        least = Sq(di, dj); best = z * n + x;
                    }
                return best;
            }

            /// <summary>The narrowest cells of the ways from one port to the others near by and out to the open sea on four sides.</summary>
            List<int> Tight(int port, List<int> at, float most)
            {
                var to = new List<int>();
                if (at[port] < 0) return to;
                const float Sea = 6000f;
                int r = (int)(Voyage / cell), ci = at[port] % n, cj = at[port] / n;
                int i0 = Math.Max(0, ci - r), j0 = Math.Max(0, cj - r), w = Math.Min(n - 1, ci + r) - i0 + 1, h = Math.Min(n - 1, cj + r) - j0 + 1;
                int Here(int c) => (c / n - j0) * w + c % n - i0;
                int There(int q) => (q / w + j0) * n + q % w + i0;
                var price = new float[w * h];
                for (int q = 0; q < price.Length; q++) { int c = There(q); price[q] = open[c] ? 1f + 3f / (bank[c] * bank[c]) : float.PositiveInfinity; }
                var ways = new Ways(price, h, w, new[] { Here(at[port]) });
                var ends = new List<int>();
                for (int k = 0; k < at.Count; k++)
                    if (k != port && at[k] >= 0 && at[k] % n >= i0 && at[k] / n >= j0 && at[k] % n < i0 + w && at[k] / n < j0 + h) ends.Add(Here(at[k]));
                var side = new[] { -1, -1, -1, -1 };
                for (int q = 0; q < price.Length; q++)
                {
                    int c = There(q), di = c % n - ci, dj = c / n - cj, k = Math.Abs(di) > Math.Abs(dj) ? di > 0 ? 0 : 1 : dj > 0 ? 2 : 3;
                    if (bank[c] * cell >= Sea && !float.IsInfinity(ways.far[q]) && (side[k] < 0 || ways.far[q] < ways.far[side[k]])) side[k] = q;
                }
                foreach (int q in side) if (q >= 0) ends.Add(q);
                var way = new List<int>();
                foreach (int end in ends)
                {
                    if (float.IsInfinity(ways.far[end])) continue;
                    way.Clear();
                    for (int q = end; q >= 0; q = ways.next[q]) way.Add(There(q));
                    for (int k = 3; k + 3 < way.Count; k++)
                    {
                        float here = bank[way[k]];
                        if (here > most) continue;
                        bool least = true;
                        for (int q = Math.Max(0, k - 6); q <= Math.Min(way.Count - 1, k + 6) && least; q++) least = bank[way[q]] > here || bank[way[q]] == here && q >= k;
                        if (least) to.Add(way[k]);
                    }
                }
                return to;
            }

            /// <summary>So wide a water one ship holds, m; of wider ones two may hold a port.</summary>
            const float OneHolds = 6000f;
            const int MostShips = 2;

            /// <summary>
            /// The narrowest water round a port, out of reach of the guns: the least number of cells that part its anchorage from
            /// what lies 15 km off (the greatest flow between them, a cell letting one through). Null: no way out at this depth.
            /// </summary>
            public Blockade Shut(Port p, List<(float x, float z)> guns, List<Strait> straits)
            {
                const int R = 30, W = 2 * R + 1, S = 2 * W * W, T = S + 1, Free = 1 << 20;
                int ci = (int)((p.site.anchorX + half) / cell), cj = (int)((p.site.anchorZ + half) / cell);
                int At(int q) { int i = ci - R + q % W, j = cj - R + q / W; return i < 0 || j < 0 || i >= n || j >= n || !open[j * n + i] ? -1 : j * n + i; }
                float Clear(float x, float z)
                {
                    float least = float.MaxValue;
                    foreach (var g in guns) least = Math.Min(least, Sq(g.x - x, g.z - z));
                    return (float)Math.Sqrt(least);
                }

                var head = new int[T + 1];
                for (int k = 0; k < head.Length; k++) head[k] = -1;
                List<int> to = new List<int>(), next = new List<int>(), cap = new List<int>();
                int Edge(int a, int b, int c)
                {
                    to.Add(b); cap.Add(c); next.Add(head[a]); head[a] = to.Count - 1;
                    to.Add(a); cap.Add(0); next.Add(head[b]); head[b] = to.Count - 1;
                    return to.Count - 2;
                }
                var through = new int[W * W];
                bool any = false;
                for (int q = 0; q < W * W; q++)
                {
                    if (At(q) < 0) { through[q] = -1; continue; }
                    int i = q % W, j = q / W;
                    float off = Sq(i - R, j - R);
                    through[q] = Edge(2 * q, 2 * q + 1, off <= 9f ? Free : 1);
                    if (off <= 9f) { Edge(S, 2 * q, Free); any = true; }
                    if (off >= (R - 1) * (R - 1)) { Edge(2 * q + 1, T, Free); continue; }
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                            if ((di != 0 || dj != 0) && At(q + dj * W + di) >= 0) Edge(2 * q + 1, 2 * (q + dj * W + di), Free);
                }
                if (!any) return null;

                var coast = new Blockade();
                int flow = 0, most = (int)((MostShips + 0.2f) * OneHolds / cell);
                float near = FortReach + LeastWatch * 0.5f;
                var from = new int[T + 1];
                var queue = new Queue<int>();
                for (int tries = 0; tries < 8; tries++)
                {
                    for (int q = 0; q < W * W; q++)
                        if (through[q] >= 0 && cap[through[q]] < Free / 2 && Clear(X(ci - R + q % W), X(cj - R + q / W)) < near) cap[through[q]] += Free;
                    while (Reach())
                    {
                        if (++flow > most) return coast;
                        for (int v = T; v != S; v = to[from[v] ^ 1]) { cap[from[v]]--; cap[from[v] ^ 1]++; }
                    }
                    if (flow == 0) return null;
                    var cut = new List<int>();
                    for (int q = 0; q < W * W; q++) if (through[q] >= 0 && from[2 * q] != -1 && from[2 * q + 1] == -1) cut.Add(At(q));
                    var shut = Circles(cut, p, straits);
                    if (shut == null) return coast;
                    float lack = 0f;
                    foreach (var e in shut.circles) lack = Math.Max(lack, FortReach + e.radius - Clear(e.x, e.z));
                    if (lack <= 1f) return shut;
                    near += Math.Max(lack, cell);
                }
                return coast;

                // −1 in from: not reached
                bool Reach()
                {
                    for (int k = 0; k < from.Length; k++) from[k] = -1;
                    from[S] = -2;
                    queue.Clear(); queue.Enqueue(S);
                    while (queue.Count > 0)
                    {
                        int a = queue.Dequeue();
                        for (int e = head[a]; e >= 0; e = next[e])
                        {
                            if (cap[e] <= 0 || from[to[e]] != -1) continue;
                            from[to[e]] = e;
                            if (to[e] == T) return true;
                            queue.Enqueue(to[e]);
                        }
                    }
                    return false;
                }
            }

            /// <summary>The circles over the cells that shut a port in; null: more than two.</summary>
            Blockade Circles(List<int> cut, Port p, List<Strait> straits)
            {
                float Apart(int a, int b) => (float)Math.Sqrt(Sq(a % n - b % n, a / n - b / n)) * cell;
                float Span(List<int> all, out int a, out int b)
                {
                    float far = -1f;
                    a = b = all[0];
                    foreach (int c in all) foreach (int d in all) if (Apart(c, d) > far) { far = Apart(c, d); a = c; b = d; }
                    return far + cell;
                }
                // openings that one ship holds together
                var groups = cut.ConvertAll(c => new List<int> { c });
                bool Merge(Func<List<int>, List<int>, bool> may)
                {
                    for (int a = 0; a < groups.Count; a++)
                        for (int b = a + 1; b < groups.Count; b++)
                            if (may(groups[a], groups[b])) { groups[a].AddRange(groups[b]); groups.RemoveAt(b); return true; }
                    return false;
                }
                while (Merge((a, b) => a.Exists(c => b.Exists(d => Apart(c, d) < 2.3f * cell)))) { }
                while (Merge((a, b) => { var both = new List<int>(a); both.AddRange(b); return Span(both, out _, out _) <= OneHolds; })) { }
                var shut = new Blockade();
                foreach (var g in groups)
                {
                    float span = Span(g, out int a, out int b);
                    int parts = (int)Math.Ceiling(span / OneHolds);
                    if (shut.circles.Count + parts > MostShips) return null;
                    float vi = b % n - a % n, vj = b / n - a / n, l = Math.Max(1e-3f, Sq(vi, vj));
                    for (int part = 0; part < parts; part++)
                    {
                        var own = g.FindAll(c => Math.Min(parts - 1, (int)(((c % n - a % n) * vi + (c / n - a / n) * vj) / l * parts)) == part);
                        if (own.Count == 0) continue;
                        float wide = Span(own, out int c0, out int c1), i = (c0 % n + c1 % n) * 0.5f, j = (c0 / n + c1 / n) * 0.5f;
                        int mid = own[0];
                        foreach (int c in own) if (Sq(c % n - i, c / n - j) < Sq(mid % n - i, mid / n - j)) mid = c;
                        var e = new Mouth { x = X(mid % n), z = X(mid / n), radius = Math.Max(LeastWatch, wide + Wider) * 0.5f, owner = p.faction };
                        foreach (var s in straits)
                        {
                            if (s.hidden || wide > s.wide + 2000f || Sq(s.x - e.x, s.z - e.z) > Sq(0.5f * s.wide + 2500f, 0f)) continue;
                            // of its two entrances the farther one: out of reach sooner
                            e = Sq(s.one.x - p.site.x, s.one.z - p.site.z) > Sq(s.other.x - p.site.x, s.other.z - p.site.z) ? s.one : s.other;
                            shut.straits.Add(s);
                            break;
                        }
                        if (!shut.circles.Contains(e)) shut.circles.Add(e);
                    }
                }
                return shut;
            }

            /// <summary>With the opening between two banks shut, from one side to the other it is <see cref="LongRound"/> at least.</summary>
            bool LongWay(int at, int a, int b)
            {
                float most = LongRound / cell;
                int r = (int)(most * 0.5f) + 4, w = 2 * r + 1, ox = at % n - r, oz = at / n - r;
                float ci = at % n, cj = at / n, wi = b % n - a % n, wj = b / n - a / n, wl = (float)Math.Sqrt(Sq(wi, wj));
                wi /= wl; wj /= wl;
                var far = new float[w * w];
                var next = new Queue<int>();
                for (int q = 0; q < far.Length; q++)
                {
                    far[q] = float.MaxValue;
                    int x = ox + q % w, z = oz + q / w;
                    if (x < 0 || z < 0 || x >= n || z >= n || !open[z * n + x]) { far[q] = -1f; continue; }
                    float along = (x - ci) * wi + (z - cj) * wj, ahead = (x - ci) * wj - (z - cj) * wi;
                    if (Math.Abs(along) > wl * 0.5f + 1.5f || Math.Abs(ahead) > 2.5f) continue;
                    if (Math.Abs(ahead) <= 1f) far[q] = -1f;
                    else if (ahead > 0f) { far[q] = 0f; next.Enqueue(q); }
                }
                while (next.Count > 0)
                {
                    int q = next.Dequeue(), i = q % w, j = q / w;
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            if (di == 0 && dj == 0 || i + di < 0 || j + dj < 0 || i + di >= w || j + dj >= w) continue;
                            int to = (j + dj) * w + i + di;
                            float d = far[q] + (di != 0 && dj != 0 ? 1.4142f : 1f);
                            if (d > most || d >= far[to] - 1e-3f) continue;
                            float ahead = (ox + i + di - ci) * wj - (oz + j + dj - cj) * wi, along = (ox + i + di - ci) * wi + (oz + j + dj - cj) * wj;
                            if (ahead < 0f && ahead >= -2.5f && Math.Abs(along) <= wl * 0.5f) return false;
                            far[to] = d; next.Enqueue(to);
                        }
                }
                return true;
            }

            /// <summary>The strait's narrowest place, its deep way to either side and a circle on it where it opens.</summary>
            public void Mouths(Strait s, float radius)
            {
                int at = Gate(s, out float ai, out float aj, out float bi, out float bj);
                Mouths(s, at, ai, aj, bi, bj, radius);
            }

            /// <summary>False: on one side it does not open to wider water.</summary>
            bool Mouths(Strait s, int at, float ai, float aj, float bi, float bj, float radius)
            {
                s.x = X(at % n); s.z = X(at / n);
                float need = radius / cell;
                var one = Way(at, ai, aj, bi, bj, 1f, need, out bool opens);
                var other = Way(at, ai, aj, bi, bj, -1f, need, out bool also);
                s.one = Stand(one, need); s.other = Stand(other, need);
                one.Reverse();
                one.AddRange(other.GetRange(1, other.Count - 1));
                s.depth = float.MaxValue;
                foreach (int c in one) s.depth = Math.Min(s.depth, water[c]);
                Banks(s, one);
                s.fairway = Smooth(one.ConvertAll(c => (X(c % n), X(c / n))), 3, 3, 2, false);
                return opens && also;
            }

            /// <summary>The middle cell of its opening and the banks on either side, cells.</summary>
            int Gate(Strait s, out float ai, out float aj, out float bi, out float bj)
            {
                int si = Math.Max(0, Math.Min(n - 1, (int)((s.x + half) / cell))), sj = Math.Max(0, Math.Min(n - 1, (int)((s.z + half) / cell)));
                int mid = sj * n + si;
                // the plan's own point is the middle of its opening; of several openings it is the mean, perhaps on an islet
                if (open[mid] && 2f * bank[mid] * cell >= 0.5f * s.wide) { Across(mid, s.wide + 4000f, out ai, out aj, out bi, out bj); return mid; }
                int at = -1, look = (int)(6000f / cell);
                float least = float.MaxValue;
                ai = si - 1; bi = si + 1; aj = bj = sj;
                for (int j = Math.Max(0, sj - look); j <= Math.Min(n - 1, sj + look); j++)
                    for (int i = Math.Max(0, si - look); i <= Math.Min(n - 1, si + look); i++)
                    {
                        int c = j * n + i;
                        float off = (float)Math.Sqrt(Sq(i - si, j - sj));
                        if (!open[c] || off > look || off + 2f * bank[c] >= least) continue;
                        float wide = Across(c, s.wide + 4000f, out float a, out float b, out float d, out float e);
                        if (wide - 2f * bank[c] > 2.5f || wide + off >= least) continue;   // only from the middle of the water
                        least = wide + off; at = c; ai = a; aj = b; bi = d; bj = e;
                    }
                return at < 0 ? mid : at;
            }

            /// <summary>From the opening to one side of the line between its banks a and b along the deepest water,
            /// keeping to its middle, to where it is clearly wider than the opening. Cells; the first is the opening's.</summary>
            List<int> Way(int at, float ai, float aj, float bi, float bj, float sign, float need, out bool opens)
            {
                opens = false;
                float ci = at % n, cj = at / n, al = (float)Math.Sqrt(Sq(ci - ai, cj - aj)), bl = (float)Math.Sqrt(Sq(bi - ci, bj - cj));
                float tight = Math.Max(1f, bank[at]), wanted = depth < WorldPlan.Great ? Math.Max(1.4f * tight, tight + 1.5f) : Math.Max(Math.Max(1.5f * tight, tight + 3f), 5f);
                int r = (int)(3f * need + 30f), w = 2 * r + 1, ox = at % n - r, oz = at / n - r;
                var cost = new float[w * w];
                var length = new float[w * w];
                var from = new int[w * w];
                var done = new bool[w * w];
                for (int q = 0; q < cost.Length; q++) { cost[q] = float.MaxValue; from[q] = -1; }
                int start = r * w + r, end = start;
                var queue = new SortedSet<(float, int)> { (0f, start) };
                cost[start] = 0f;
                float most = 0f;
                while (queue.Count > 0)
                {
                    var (_, q) = queue.Min;
                    queue.Remove(queue.Min);
                    done[q] = true;
                    int i = q % w, j = q / w;
                    float room = bank[(oz + j) * n + ox + i];
                    if (length[q] >= need)
                    {
                        if (room >= wanted) { end = q; opens = true; break; }
                        if (room > most) { most = room; end = q; }   // a close water: its widest place
                    }
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int a = i + di, b = j + dj, x = ox + a, z = oz + b;
                            if (di == 0 && dj == 0 || a < 0 || b < 0 || a >= w || b >= w || x < 0 || z < 0 || x >= n || z >= n) continue;
                            int to = b * w + a;
                            if (done[to] || !open[z * n + x]) continue;
                            // not back through the opening: its line goes from a by the middle to b
                            bool first = (x - ci) * (bi - ai) + (z - cj) * (bj - aj) < 0f;
                            float l = first ? al : bl, wi = (first ? ci - ai : bi - ci) / l, wj = (first ? cj - aj : bj - cj) / l;
                            float ahead = sign * ((x - ci) * wj - (z - cj) * wi);
                            if (ahead <= 0f && ahead > -2.5f && Math.Abs((x - ci) * wi + (z - cj) * wj) < l + 2f) continue;
                            float step = di != 0 && dj != 0 ? 1.4142f : 1f, k = tight / bank[z * n + x], price = cost[q] + step * (1f + 4f * k * k + (water[z * n + x] <= depth ? 30f : 0f));   // round a lone shoal
                            if (price >= cost[to]) continue;
                            queue.Remove((cost[to], to));
                            cost[to] = price; length[to] = length[q] + step; from[to] = q;
                            queue.Add((price, to));
                        }
                }
                var way = new List<int>();
                for (int q = end; q >= 0; q = from[q]) way.Add((oz + q / w) * n + ox + q % w);
                way.Reverse();
                return way;
            }

            /// <summary>The circle: on the deep way, clear of the opening, as large as its water there; the rest of the way is dropped.</summary>
            Mouth Stand(List<int> way, float need)
            {
                float gone = 0f;
                int k = 0;
                while (k + 1 < way.Count && (gone < need || bank[way[k]] < 0.8f * need))
                {
                    gone += way[k] % n != way[k + 1] % n && way[k] / n != way[k + 1] / n ? 1.4142f : 1f;
                    k++;
                }
                way.RemoveRange(k + 1, way.Count - k - 1);
                float radius = Math.Max(LeastWatch * 0.5f, Math.Min(need, bank[way[k]] + 1.5f) * cell);
                return new Mouth { x = X(way[k] % n), z = X(way[k] / n), radius = radius };
            }

            /// <summary>Where the water by the deep way gets too shallow for its ships: the line between the depths, as the map washes them.</summary>
            void Banks(Strait s, List<int> way)
            {
                var sides = new List<(float x, float z)>();
                const float Step = 0.5f;     // of the floor's own cells
                int i0 = n, i1 = 0, j0 = n, j1 = 0;
                foreach (int c in way)
                {
                    int reach = (int)(1.3f * bank[c]) + 3;
                    i0 = Math.Min(i0, c % n - reach); i1 = Math.Max(i1, c % n + reach); j0 = Math.Min(j0, c / n - reach); j1 = Math.Max(j1, c / n + reach);
                }
                i0 = Math.Max(1, i0); j0 = Math.Max(1, j0); i1 = Math.Min(n - 2, i1); j1 = Math.Min(n - 2, j1);
                int w = (int)((i1 - i0) * 2 / Step) + 1, h = (int)((j1 - j0) * 2 / Step) + 1;
                var deep = new float[w * h];
                for (int j = 0; j < h; j++)
                    for (int i = 0; i < w; i++) { fine.At(i0 * 2 + i * Step, j0 * 2 + j * Step, out float d, out _, out _); deep[j * w + i] = d - depth; }
                float fineCell = fine.size / fine.n;
                var ends = new (float x, float z)[4];
                for (int j = 0; j + 1 < h; j++)
                    for (int i = 0; i + 1 < w; i++)
                    {
                        float a = deep[j * w + i], b = deep[j * w + i + 1], c = deep[(j + 1) * w + i + 1], d = deep[(j + 1) * w + i];
                        if (a > 0f == b > 0f && b > 0f == c > 0f && c > 0f == d > 0f) continue;
                        float ci = i0 + (i + 0.5f) * Step * 0.5f - 0.5f, cj = j0 + (j + 0.5f) * Step * 0.5f - 0.5f;
                        if (!By(ci, cj)) continue;
                        int got = 0;
                        if (a > 0f != b > 0f) ends[got++] = (i + a / (a - b), j);
                        if (b > 0f != c > 0f) ends[got++] = (i + 1, j + b / (b - c));
                        if (c > 0f != d > 0f) ends[got++] = (i + 1 - c / (c - d), j + 1);
                        if (d > 0f != a > 0f) ends[got++] = (i, j + 1 - d / (d - a));
                        for (int e = 0; e + 1 < got; e += 2) { Put(ends[e]); Put(ends[e + 1]); }
                    }

                s.banks = Chain(sides);

                void Put((float x, float z) p) => sides.Add(((i0 * 2 + p.x * Step) * fineCell - half, (j0 * 2 + p.z * Step) * fineCell - half));

                // the cells' pieces end to end: a line of short pieces is drawn as dots
                static List<List<(float x, float z)>> Chain(List<(float x, float z)> sides)
                {
                    var at = new Dictionary<(int, int), List<int>>();
                    (int, int) Key((float x, float z) p) => ((int)Math.Round(p.x / 4f), (int)Math.Round(p.z / 4f));
                    for (int k = 0; k < sides.Count; k++) { var key = Key(sides[k]); if (!at.TryGetValue(key, out var l)) at[key] = l = new List<int>(); l.Add(k); }
                    var used = new bool[sides.Count / 2];
                    var all = new List<List<(float x, float z)>>();
                    for (int s0 = 0; s0 < used.Length; s0++)
                    {
                        if (used[s0]) continue;
                        used[s0] = true;
                        var line = new List<(float x, float z)> { sides[2 * s0], sides[2 * s0 + 1] };
                        for (int end = 0; end < 2; end++)
                        {
                            for (bool on = true; on;)
                            {
                                on = false;
                                foreach (int k in at[Key(line[line.Count - 1])])
                                    if (!used[k / 2]) { used[k / 2] = true; line.Add(sides[k ^ 1]); on = true; break; }
                            }
                            line.Reverse();
                        }
                        if (line.Count > 5) all.Add(Smooth(line, 2, 2, 3, false));
                    }
                    return all;
                }

                bool By(float i, float j)
                {
                    bool shoal = false;      // a lone one in the middle is no bank
                    for (int q = -1; q <= 1 && !shoal; q++) for (int p = -1; p <= 1; p++) if (!open[Math.Max(0, Math.Min(n - 1, (int)(j + 0.5f) + q)) * n + Math.Max(0, Math.Min(n - 1, (int)(i + 0.5f) + p))]) shoal = true;
                    if (!shoal) return false;
                    foreach (int c in way) { float most = 1.12f * bank[c] + 1f; if (Sq(c % n - i, c / n - j) < most * most) return true; }
                    return false;
                }
            }
        }
    }
}
