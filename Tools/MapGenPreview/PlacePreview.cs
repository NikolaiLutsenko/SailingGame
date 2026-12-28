using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SailingGame.MapGen;

namespace MapGenPreview
{
    /// <summary>Islands of the career world as battle maps (MECHANICS.md M22.8, #305).</summary>
    static class PlacePreview
    {
        static string Folder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen/Places"));

        /// <summary>Per world the biggest island from two sides, an atoll, a volcano and two more: the coast against the
        /// passport's outline, the open sea at the ports, the same land in both squares, the times.</summary>
        public static int Places(int first, int count)
        {
            var s = new MapGenSettings();
            Directory.CreateDirectory(Folder);
            var off = new List<float>(); var on = new List<float>();
            int bad = 0;
            for (int seed = first; seed < first + count; seed++)
            {
                var w = SeabedPreview.World(seed);
                var made = new Dictionary<int, (MapData map, double s)>();
                MapData Fresh(int i)
                {
                    if (!made.TryGetValue(i, out var t))
                    {
                        var clock = Stopwatch.StartNew();
                        var m = WorldTerrain.MakeIsland(w, i, s);
                        made[i] = t = (m, clock.Elapsed.TotalSeconds);
                        Against(w.islands[i], m, s, off, on);
                    }
                    // Compose moves the islands of what it is given
                    var c = t.map;
                    return new MapData { resolution = c.resolution, height = c.height, biome = c.biome, talus = c.talus, owner = c.owner,
                                         islands = c.islands.Select(q => new Island { x = 0f, z = 0f, type = q.type, radius = q.radius, home = true }).ToList() };
                }
                var bySize = w.islands.OrderByDescending(p => p.radius).ToList();
                var big = bySize[0];
                var show = new List<(IslandPassport p, float x, float z)> { (big, big.x - 9000f, big.z - 9000f), (big, big.x, big.z) };
                void Add(IslandPassport p) { if (p != null && !show.Any(q => q.p == p)) show.Add((p, p.x, p.z)); }
                Add(bySize.FirstOrDefault(p => p.type == IslandArchetype.Atoll));
                Add(bySize.FirstOrDefault(p => p.volcano));
                Add(bySize[20]); Add(bySize[60]);
                // the shoals: the squares of 10 km with the most water of 2–10 m, apart from one another
                var floor = WorldFloor.Of(w);
                var best = new List<(int n, float x, float z)>();
                for (int j = 0; floor != null && j + 40 <= floor.n; j += 10)
                    for (int i = 0; i + 40 <= floor.n; i += 10)
                    {
                        int shoal = 0;
                        for (int k = 0; k < 1600; k++) { byte c = floor.cells[(j + k / 40) * floor.n + i + k % 40]; if (c > 20 && c < 100) shoal++; }
                        best.Add((shoal, (i + 20) * 250f - floor.size / 2, (j + 20) * 250f - floor.size / 2));
                    }
                foreach (var b in best.OrderByDescending(b => b.n))
                    if (show.Count(q => q.p == null) < 5 && !show.Any(q => q.p == null && Math.Abs(q.x - b.x) + Math.Abs(q.z - b.z) < 40000f)) show.Add((null, b.x, b.z));
                var pics = new List<Image>();
                var maps = new List<(WorldPlace at, MapData m)>();
                foreach (var (p, x, z) in show)
                {
                    var place = p != null ? WorldTerrain.PlaceFor(w, p.id, x, z, s) : WorldTerrain.PlaceAtSea(w, x, z, s);
                    var clock = Stopwatch.StartNew();
                    var m = WorldTerrain.Compose(w, place, s, Fresh);
                    var ids = WorldTerrain.IslandsIn(w, place, s);
                    Console.WriteLine($"seed {seed} {(p != null ? $"{p.name} ({p.type}, {p.radius * 2f / 1000f:F1} km)" : $"shoals at {x:F0}, {z:F0}")}: {clock.Elapsed.TotalSeconds:F2} s; islands " +
                        string.Join(", ", ids.Select(i => $"{w.islands[i].type} {made[i].map.resolution}² {made[i].s:F2} s")));
                    foreach (var port in w.ports.Where(q => p != null && q.island == p.id))
                    {
                        float ax = port.site.anchorX - WorldTerrain.X(place, s), az = port.site.anchorZ - WorldTerrain.Z(place, s);
                        if (Math.Abs(ax) > 4500f || Math.Abs(az) > 4500f) continue;
                        Console.WriteLine($"   port {port.name}: {-m.Sample(ax, az):F1} m of water at the anchorage");
                    }
                    if (m.height.Any(float.IsNaN)) { bad++; Console.WriteLine("   NaN <-- BAD"); }
                    maps.Add((place, m));
                    pics.Add(Program.Render(m, 640));
                }
                // the same land from both sides of the biggest island
                int dx = maps[1].at.nodeX - maps[0].at.nodeX, dz = maps[1].at.nodeZ - maps[0].at.nodeZ, res = maps[0].m.resolution, same = 0, differ = 0;
                for (int j = 42; j < res - 42; j++)   // land just past the rim keeps the floor off (WorldTerrain.Shoals)
                    for (int i = 42; i < res - 42; i++)
                    {
                        int i0 = i + dx, j0 = j + dz;
                        if (i0 < 42 || j0 < 42 || i0 >= res - 42 || j0 >= res - 42) continue;
                        if (Math.Abs(maps[1].m.height[j * res + i] - maps[0].m.height[j0 * res + i0]) < 0.02f) same++; else differ++;
                    }
                if (differ > 0 || same == 0) bad++;
                Console.WriteLine($"   two squares of {big.name}, {dx}, {dz} cells apart: {same} common cells the same, {differ} differ{(differ > 0 || same == 0 ? "   <-- BAD" : "")}");
                var sheet = new Image(3 * 648 + 8, (pics.Count + 2) / 3 * 648 + 8, 24, 26, 30);
                for (int k = 0; k < pics.Count; k++) sheet.Paste(pics[k], 8 + k % 3 * 648, 8 + k / 3 * 648);
                sheet.Save(Path.Combine(Folder, $"places_seed{seed}.png"));
            }
            Console.WriteLine($"outline → coast {WorldPreview.Spread(off)}; coast → outline {WorldPreview.Spread(on)}");
            Console.WriteLine(bad == 0 ? $"OK, pictures in {Folder}" : $"{bad} BAD");
            return bad;
        }

        /// <summary>The ports of one part of the islands: the water at the anchorage and whether a harbour stands; if not — would it without the world's floor.</summary>
        public static int Anchorages(int seed, int part, int parts)
        {
            var s = new MapGenSettings();
            var w = SeabedPreview.World(seed);
            var isles = new Dictionary<int, MapData>();
            string floor = w.floor;
            var ports = w.ports.Where(p => p.island >= 0).OrderBy(p => p.site.x).ToList();
            ports = ports.Skip(ports.Count * part / parts).Take(ports.Count * (part + 1) / parts - ports.Count * part / parts).ToList();
            var dug = new[] { new List<float>(), new List<float>(), new List<float>(), new List<float>() };
            int landings = 0, lost = 0, never = 0, shallow = 0;
            foreach (var port in ports)
            {
                var place = WorldTerrain.PlaceFor(w, port.island, port.site.x, port.site.z, s);
                float mx = WorldTerrain.X(place, s), mz = WorldTerrain.Z(place, s);
                MapData Square(string f)
                {
                    w.floor = f;
                    return WorldTerrain.Compose(w, place, s, i =>
                    {
                        if (!isles.TryGetValue(i, out var c)) isles[i] = c = WorldTerrain.MakeIsland(w, i, s);
                        return new MapData { resolution = c.resolution, height = c.height, biome = c.biome, talus = c.talus, owner = c.owner,
                                             islands = c.islands.Select(q => new Island { x = 0f, z = 0f, type = q.type, radius = q.radius, home = true }).ToList() };
                    });
                }
                string Harbour(MapData m) => (HarborPlanner.WantsLarge(w, port) && HarborPlanner.Fit(m, mx, mz, port, true) is HarborDistrict big ? Told(big) : HarborPlanner.Fit(m, mx, mz, port, false) is HarborDistrict one ? Told(one) : null) is string t ? t :
                    HarborPlanner.Fit(m, mx, mz, port, false, landingOnly: true) != null ? "landing" : "none";
                string Told(HarborDistrict d) { if (w.floor != "") dug[Math.Max(0, port.role)].Add(d.depth); return "harbour"; }
                var map = Square(floor);
                float water = -map.Sample(port.site.anchorX - mx, port.site.anchorZ - mz);
                if (water < 8.5f) shallow++;
                string now = Harbour(map);
                if (now == "harbour") continue;
                string was = Harbour(Square(""));
                if (now == "landing") landings++;
                if (now == "none" && was == "none") never++;
                if (now != was) { lost++; Console.WriteLine($"   port {port.id} at {port.site.x:F0}, {port.site.z:F0}: {water:F1} m; {was} -> {now}"); }
            }
            Console.WriteLine($"seed {seed}, part {part}: {ports.Count} ports, worse by the floor {lost}, landings {landings}, none either way {never}, anchorage under 8.5 m {shallow}; dug by role: " + string.Join("; ", dug.Select((d, k) => $"{k}: " + string.Join(" ", d.OrderBy(v => v).Select(v => v.ToString("F1"))))));
            return 0;
        }

        /// <summary>Distances between the passport's outline and the finished coast, both ways, m.</summary>
        static void Against(IslandPassport p, MapData m, MapGenSettings s, List<float> off, List<float> on)
        {
            int res = m.resolution, n = res * res;
            float cell = m.cellSize;
            var after = m.height.Select(h => h > 0f).ToArray();
            float least = p.type == IslandArchetype.Atoll ? new WorldSettings().atollIsletArea : s.minIslandArea * s.worldScale * s.worldScale;
            WorldPreview.DropSmall(after, res, (int)(0.5f * least / (cell * cell)));   // sea stacks are not coast
            var before = new bool[n];
            foreach (var ring in p.outline)
                for (int i = 0; i < ring.Length; i += 2)
                {
                    int to = (i + 2) % ring.Length;
                    float ax = ring[i], az = ring[i + 1], bx = ring[to], bz = ring[to + 1];
                    int steps = 1 + (int)(Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az)) / (cell * 0.5f));
                    for (int q = 0; q < steps; q++)
                    {
                        float t = q / (float)steps;
                        int x = (int)Math.Round((ax + (bx - ax) * t - p.x - m.origin) / cell), z = (int)Math.Round((az + (bz - az) * t - p.z - m.origin) / cell);
                        if (x >= 0 && z >= 0 && x < res && z < res) before[z * res + x] = true;
                    }
                }
            var coast = WorldPreview.Coast(after, res);
            float worst = 0f;
            Measure(before, coast, off); Measure(coast, before, on);
            if (on.Count > 0 && worst > 1200f) Console.WriteLine($"   {p.type} {p.id}, {p.radius * 2f / 1000f:F1} km: the finished coast is up to {worst:F0} m off the outline");
            void Measure(bool[] from, bool[] to, List<float> into)
            {
                var d = new float[n];
                if (!to.Any(q => q)) { Console.WriteLine($"   {p.name} ({p.type}): no land left   <-- BAD"); return; }
                DistanceField.Compute(to, res, d, new int[n]);
                for (int k = 0; k < n; k++) if (from[k]) { into.Add(d[k] * cell); worst = Math.Max(worst, d[k] * cell); }
            }
        }
    }
}
