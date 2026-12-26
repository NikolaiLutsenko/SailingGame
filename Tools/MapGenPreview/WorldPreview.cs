using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SailingGame.MapGen;
using SailingGame.Ship;

namespace MapGenPreview
{
    /// <summary>The career world (MECHANICS.md M22, #301) as pictures and numbers.</summary>
    static class WorldPreview
    {
        static string Folder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen/World"));

        // Spain, England, France, Russia, USA, Netherlands
        static readonly (int r, int g, int b)[] Flag =
            { (0, 0, 0), (226, 176, 30), (196, 36, 44), (40, 70, 190), (30, 130, 70), (110, 50, 140), (232, 110, 20) };

        /// <summary>One picture per seed, a sheet of them all, and the checks: repeats, open water between the islands, the way
        /// to every port, time.</summary>
        /// <param name="km">side of the world; 0 = the game's settings</param>
        public static int Worlds(int first, int count, int km = 0)
        {
            var s = new WorldSettings();
            string tag = "";
            if (km > 0)
            {
                s.size = km * 1000f; tag = "_" + km + "km";
            }
            WorldGenerator.Generate(first, s);   // warm-up: the times below are without the compiler
            var tiles = new Image[count];
            int bad = 0;
            // one after another for honest times; the checks and pictures together
            var worlds = new WorldData[count];
            for (int k = 0; k < count; k++) worlds[k] = WorldGenerator.Generate(first + k, s);
            var lines = new string[count];
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 5 }, k =>
            {
                var w = worlds[k];
                bool same = Print(w) == Print(WorldGenerator.Generate(first + k, s));
                Check(w, out float gap, out var cutOff);
                bool ok = same && gap >= s.minPassage && cutOff.Count == 0;
                if (!ok) System.Threading.Interlocked.Increment(ref bad);
                int Type(IslandArchetype t) => w.islands.Count(i => i.type == t);
                int Radius(float from, float to) => w.islands.Count(i => i.radius > from && i.radius <= to);
                lines[k] = $"seed {w.seed}: {w.islands.Count} islands ({Radius(6000f, 1e9f)} very big, {Radius(2500f, 6000f)} big, " +
                    $"{w.islands.Count(i => i.volcano)} volcanoes, {Type(IslandArchetype.Atoll)} atolls, {Type(IslandArchetype.Cay)} cays), " +
                    $"{w.archipelagos.Count} archipelagos, {w.ports.Count} ports ({string.Join("/", w.ports.GroupBy(p => p.firstOwner).Select(g => g.Count()))}), " +
                    $"to the nearest port {NearestPort(w):F0} km (median), narrowest passage {gap:F0} m, ports cut off: {(cutOff.Count == 0 ? "none" : string.Join(",", cutOff.Select(p => p.id)))}, repeat {(same ? "same" : "DIFFERS")}, {w.generationSeconds * 1000f:F0} ms{(ok ? "" : "   <-- BAD")}";
                if (count <= 3)
                    foreach (var p in w.ports)
                        lines[k] += $"\n   {p.id}: {p.name} ({p.firstOwner}), {w.islands[p.island].name}, shelter {p.site.shelter:F2}, anchorage {Dist(p.site):F0} m off";
                Render(w, 1400).Save(Path.Combine(Folder, $"world_v{WorldData.GeneratorVersion}_seed{w.seed}{tag}.png"));
                tiles[k] = Render(w, 640);
            });
            foreach (var l in lines) Console.WriteLine(l);
            int cols = Math.Min(count, 5), rows = (count + cols - 1) / cols;
            var sheet = new Image(cols * 648 + 8, rows * 648 + 8, 24, 26, 30);
            for (int k = 0; k < count; k++) sheet.Paste(tiles[k], 8 + k % cols * 648, 8 + k / cols * 648);
            string path = Path.Combine(Folder, $"sheet_v{WorldData.GeneratorVersion}_{first}-{first + count - 1}{tag}.png");
            sheet.Save(path);
            Console.WriteLine($"{bad} of {count} bad; saved {path}");
            return bad == 0 ? 0 : 1;
        }

        static float NearestPort(WorldData w)
        {
            var d = w.ports.Select(p => w.ports.Where(o => o != p).Min(o => MathF.Sqrt((o.site.x - p.site.x) * (o.site.x - p.site.x) + (o.site.z - p.site.z) * (o.site.z - p.site.z)))).OrderBy(v => v).ToList();
            return d[d.Count / 2] / 1000f;
        }

        static float Dist(PortSite p) => MathF.Sqrt((p.x - p.anchorX) * (p.x - p.anchorX) + (p.z - p.anchorZ) * (p.z - p.anchorZ));

        public static int Harbors(int first, int count)
        {
            var settings = new WorldSettings();
            var terrain = settings.terrain;
            int missing = 0;
            for (int seed = first; seed < first + count; seed++)
            {
                var world = WorldGenerator.Generate(seed, settings);
                int large = 0, compact = 0, landings = 0;
                // Reuse islands and squares shared by neighboring chart ports.
                var islands = new Dictionary<int, MapData>();
                var squares = new Dictionary<WorldPlace, MapData>();
                var details = new Dictionary<WorldPlace, TerrainDetail>();
                foreach (var port in world.ports)
                {
                    var place = WorldTerrain.PlaceFor(world, port.island, port.site.anchorX, port.site.anchorZ, terrain);
                    float x = WorldTerrain.X(place, terrain), z = WorldTerrain.Z(place, terrain);
                    if (!squares.TryGetValue(place, out var map))
                    {
                        map = WorldTerrain.Compose(world, place, terrain, i =>
                        {
                            if (!islands.TryGetValue(i, out var island)) islands.Add(i, island = WorldTerrain.MakeIsland(world, i, terrain));
                            return island;
                        });
                        squares.Add(place, map);
                        details.Add(place, new TerrainDetail(map, new byte[map.height.Length]));
                    }
                    var detail = details[place];
                    const int resolution = 4097;
                    float step = map.size / (resolution - 1);
                    float Grid(int i, int j) => detail.Height(map.origin + i * step, map.origin + j * step);
                    bool Safe(HarborDistrict plan) => plan.CanGrade(x, z, map.origin, step, resolution, Grid);
                    var district = HarborPlanner.WantsLarge(world, port) ? HarborPlanner.Fit(map, x, z, port, true, detail.Height, Safe) : null;
                    if (district != null) large++;
                    else
                    {
                        district = HarborPlanner.Fit(map, x, z, port, false, detail.Height, Safe);
                        if (district != null) compact++;
                        else
                        {
                            district = HarborPlanner.Fit(map, x, z, port, false, detail.Height, Safe, landingOnly: true);
                            if (district != null) landings++;
                        }
                    }
                    Console.WriteLine($"seed {seed} port {port.id}: {port.name}, island {port.island}, {(district == null ? "no fit" : district.navigation[0].width > 200f ? "large" : district.piers[0].timber ? "landing" : "compact")}");
                }
                int failed = world.ports.Count - large - compact - landings;
                missing += failed;
                Console.WriteLine($"seed {seed}: {large} large + {compact} compact + {landings} landings, {failed} without a fit, {world.ports.Count} chart ports");
            }
            return missing == 0 ? 0 : 1;
        }

        /// <summary>Everything about the world in one number.</summary>
        static ulong Print(WorldData w)
        {
            ulong h = 1;
            void F(float v) => h = MapHash.Hash(h, (ulong)(uint)BitConverter.SingleToInt32Bits(v));
            void S(string v) { foreach (char c in v) h = MapHash.Hash(h, c); }
            foreach (float v in w.mainland) F(v);
            foreach (var i in w.islands)
            {
                S(i.name); F(i.x); F(i.z); F(i.sizeScale); F(i.angle); F((int)i.type); h = MapHash.Hash(h, i.seed);
                foreach (var r in i.outline) foreach (float v in r) F(v);
            }
            foreach (var p in w.ports) { S(p.name); F(p.site.x); F(p.site.z); F((int)p.firstOwner); }
            return h;
        }

        /// <summary>The narrowest water between two islands (from the coasts), and the ports whose anchorage a ship cannot
        /// reach from the open sea keeping 100 m off every shore. On a 50 m raster of the outlines.</summary>
        static void Check(WorldData w, out float gap, out List<Port> cutOff)
        {
            const float cell = 50f;
            int res = (int)(w.size / cell);
            var owner = new int[res * res];
            Fill(w, res, (k, id) => owner[k] = id + 1);
            var land = owner.Select(o => o != 0).ToArray();
            var d = new float[land.Length];
            var near = new int[land.Length];
            DistanceField.Compute(land, res, d, near);
            gap = float.MaxValue;
            for (int k = 0; k < land.Length - res; k++)
                foreach (int o in new[] { k + 1, k + res })
                    if (near[k] >= 0 && near[o] >= 0 && owner[near[k]] != owner[near[o]]) gap = Math.Min(gap, (d[k] + d[o]) * cell);

            // the open sea: the water farthest from any land
            int start = 0;
            for (int k = 0; k < d.Length; k++) if (d[k] > d[start]) start = k;
            var seen = new bool[land.Length];
            var q = new Queue<int>();
            q.Enqueue(start); seen[start] = true;
            while (q.Count > 0)
            {
                int k = q.Dequeue(), i = k % res, j = k / res;
                void Visit(int o) { if (!seen[o] && d[o] * cell >= 100f) { seen[o] = true; q.Enqueue(o); } }
                if (i > 0) Visit(k - 1); if (i < res - 1) Visit(k + 1);
                if (j > 0) Visit(k - res); if (j < res - 1) Visit(k + res);
            }
            cutOff = w.ports.FindAll(p =>
            {
                int i = (int)((p.site.anchorX / w.size + 0.5f) * res), j = (int)((p.site.anchorZ / w.size + 0.5f) * res);
                for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) if (seen[(j + b) * res + i + a]) return false;   // a cell's rounding
                return true;
            });
        }

        /// <summary>Every land cell of a res² raster (row 0 = south) → its island, −2 for the mainland.</summary>
        static void Fill(WorldData w, int res, Action<int, int> land)
        {
            for (int id = 0; id < w.islands.Count; id++) FillRings(w.islands[id].outline, id);
            FillRings(new[] { w.mainland }, -2);

            void FillRings(float[][] rings, int id)
            {
                var cross = new Dictionary<int, List<float>>();
                foreach (var r in rings)
                    for (int a = 0; a < r.Length; a += 2)
                    {
                        int b = (a + 2) % r.Length;
                        float x0 = (r[a] / w.size + 0.5f) * res - 0.5f, y0 = (r[a + 1] / w.size + 0.5f) * res - 0.5f;
                        float x1 = (r[b] / w.size + 0.5f) * res - 0.5f, y1 = (r[b + 1] / w.size + 0.5f) * res - 0.5f;
                        if (y0 > y1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }
                        for (int y = Math.Max(0, (int)MathF.Ceiling(y0)); y < y1 && y < res; y++)
                        {
                            if (!cross.TryGetValue(y, out var l)) cross[y] = l = new List<float>();
                            l.Add(x0 + (x1 - x0) * (y - y0) / (y1 - y0));
                        }
                    }
                foreach (var (y, l) in cross)
                {
                    l.Sort();
                    for (int q = 0; q + 1 < l.Count; q += 2)
                        for (int x = Math.Max(0, (int)MathF.Ceiling(l[q])); x <= l[q + 1] && x < res; x++) land(y * res + x, id);
                }
            }
        }

        static Image Render(WorldData w, int px)
        {
            const int ss = 3;
            int res = px * ss;
            var owner = new int[res * res];
            Fill(w, res, (k, id) => owner[k] = id < 0 ? -1 : id + 1);
            var img = new Image(px, px);
            for (int y = 0; y < px; y++)
                for (int x = 0; x < px; x++)
                {
                    float r = 0, g = 0, b = 0;
                    for (int q = 0; q < ss * ss; q++)
                    {
                        int o = owner[((px - 1 - y) * ss + q / ss) * res + x * ss + q % ss];
                        var c = o == 0 ? (150f, 190f, 205f) : o < 0 ? (205f, 192f, 160f) : LandColor(w.islands[o - 1]);
                        r += c.Item1; g += c.Item2; b += c.Item3;
                    }
                    img.Set(x, y, r / (ss * ss), g / (ss * ss), b / (ss * ss));
                }
            float k = px / w.size;
            int PX(float v) => (int)((v + w.size * 0.5f) * k);
            int PY(float v) => px - 1 - PX(v);
            foreach (var i in w.islands)
                if (i.volcano) img.Fill(PX(i.x) - 1, PY(i.z) - 1, 3, 3, 170, 30, 20);
            int dot = Math.Max(2, px / 300);
            foreach (var p in w.ports)
            {
                var f = Flag[(int)p.firstOwner];
                img.Fill(PX(p.site.x) - dot - 1, PY(p.site.z) - dot - 1, 2 * dot + 3, 2 * dot + 3, 255, 255, 255);
                img.Fill(PX(p.site.x) - dot, PY(p.site.z) - dot, 2 * dot + 1, 2 * dot + 1, f.r, f.g, f.b);
                if (px > 1000) img.Text(PX(p.site.x) + dot + 4, PY(p.site.z) - 5, p.id.ToString(), 2, 255, 255, 255);
            }
            img.Fill(10, px - 14, (int)(20000f * k), 4, 255, 255, 255);   // 20 km: a day's sail
            img.Text(8, 8, "#" + w.seed, Math.Max(3, px / 300), 255, 255, 255);
            return img;
        }

        static (float, float, float) LandColor(IslandPassport i) => i.type switch
        {
            IslandArchetype.Cay or IslandArchetype.Atoll => (236f, 220f, 160f),
            IslandArchetype.Mountain => (112f, 122f, 92f),
            IslandArchetype.Ridge => (128f, 134f, 98f),
            _ => (110f, 150f, 84f),
        };

        /// <summary>
        /// How far the outline (<see cref="Island.LandMask"/>, small land dropped) is from the coast the terrain generator
        /// ends with, on the battle maps of these seeds. worldScale 1 keeps the islands' numbers as they were made; the
        /// distances are × 2.7 = game meters.
        /// </summary>
        public static int OutlineError(int first, int count)
        {
            float scale = new MapGenSettings().worldScale;
            var all = new List<float>[2] { new List<float>(), new List<float>() };
            var lines = new string[count];
            var gate = new object();
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, q =>
            {
                var settings = new MapGenSettings { worldScale = 1f };
                var map = ArchipelagoGenerator.Generate(first + q, settings);
                if (map.style == MapStyle.Coast || map.style == MapStyle.Strait) { lines[q] = $"seed {map.seed}: a mainland's map, left out"; return; }
                int res = map.resolution, n = res * res;
                float cell = map.cellSize * scale;
                var before = new bool[n];
                foreach (var isl in map.islands)
                {
                    if (!isl.HasLand) continue;
                    isl.Prepare();
                    Parallel.For(0, res, j =>
                    {
                        for (int i = 0; i < res; i++)
                            if (!before[j * res + i] && Math.Abs(map.WorldX(i) - isl.x) < isl.BoundRadius && Math.Abs(map.WorldZ(j) - isl.z) < isl.BoundRadius)
                                before[j * res + i] = isl.LandMask(map.WorldX(i), map.WorldZ(j), out _) >= 0f;
                    });
                }
                DropSmall(before, res, (int)(settings.minIslandArea / (map.cellSize * map.cellSize)));
                var after = map.height.Select(h => h > 0f).ToArray();
                DropSmall(after, res, (int)(settings.minIslandArea / (map.cellSize * map.cellSize)));   // sea stacks are not coast
                int both = 0, either = 0;
                for (int k = 0; k < n; k++) { if (before[k] && after[k]) both++; if (before[k] || after[k]) either++; }
                var a = CoastDistance(before, after, res, cell);
                var b = CoastDistance(after, before, res, cell);
                lock (gate) { all[0].AddRange(a); all[1].AddRange(b); }
                lines[q] = $"seed {map.seed}: {map.style}, common land {100f * both / either:F1}%, outline → coast {Spread(a)}, coast → outline {Spread(b)}, rias {map.rias}, necks {map.necks}, bars {map.bars}";
            });
            foreach (var l in lines) Console.WriteLine(l);
            Console.WriteLine($"all: outline → coast {Spread(all[0])}; coast → outline {Spread(all[1])}");
            return 0;
        }

        internal static string Spread(List<float> v)
        {
            if (v.Count == 0) return "—";
            v.Sort();
            float P(float p) => v[(int)((v.Count - 1) * p)];
            return $"median {P(0.5f):F0} m, 90% {P(0.9f):F0}, 95% {P(0.95f):F0}, 99% {P(0.99f):F0}, max {v[^1]:F0}";
        }

        /// <summary>From every coast cell of one land to the nearest coast cell of the other, m.</summary>
        static List<float> CoastDistance(bool[] from, bool[] to, int res, float cell)
        {
            var d = new float[to.Length];
            DistanceField.Compute(Coast(to, res), res, d, new int[to.Length]);
            var c = Coast(from, res);
            var l = new List<float>();
            for (int k = 0; k < c.Length; k++) if (c[k] && d[k] < res) l.Add(d[k] * cell);
            return l;
        }

        internal static bool[] Coast(bool[] land, int res)
        {
            var c = new bool[land.Length];
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    c[k] = land[k] && !(land[k - 1] && land[k + 1] && land[k - res] && land[k + res]);
                }
            return c;
        }

        internal static void DropSmall(bool[] land, int res, int min)
        {
            var seen = new bool[land.Length];
            var piece = new List<int>();
            for (int s = 0; s < land.Length; s++)
            {
                if (seen[s] || !land[s]) continue;
                piece.Clear(); piece.Add(s); seen[s] = true;
                for (int q = 0; q < piece.Count; q++)
                {
                    int k = piece[q], i = k % res;
                    foreach (int o in new[] { i > 0 ? k - 1 : -1, i < res - 1 ? k + 1 : -1, k - res, k + res })
                        if (o >= 0 && o < land.Length && !seen[o] && land[o]) { seen[o] = true; piece.Add(o); }
                }
                if (piece.Count < min) foreach (int k in piece) land[k] = false;
            }
        }
    }
}
