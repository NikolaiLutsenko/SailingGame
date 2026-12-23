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
                var w = WorldGenerator.Generate(seed, new WorldSettings());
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
                var pics = new List<Image>();
                var maps = new List<(WorldPlace at, MapData m)>();
                foreach (var (p, x, z) in show)
                {
                    var place = WorldTerrain.PlaceFor(w, p.id, x, z, s);
                    var clock = Stopwatch.StartNew();
                    var m = WorldTerrain.Compose(w, place, s, Fresh);
                    var ids = WorldTerrain.IslandsIn(w, place, s);
                    Console.WriteLine($"seed {seed} {p.name} ({p.type}, {p.radius * 2f / 1000f:F1} km): {clock.Elapsed.TotalSeconds:F2} s; islands " +
                        string.Join(", ", ids.Select(i => $"{w.islands[i].type} {made[i].map.resolution}² {made[i].s:F2} s")));
                    foreach (var port in w.ports.Where(q => q.island == p.id))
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
                for (int j = 12; j < res - 12; j++)
                    for (int i = 12; i < res - 12; i++)
                    {
                        int i0 = i + dx, j0 = j + dz;
                        if (i0 < 12 || j0 < 12 || i0 >= res - 12 || j0 >= res - 12) continue;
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
