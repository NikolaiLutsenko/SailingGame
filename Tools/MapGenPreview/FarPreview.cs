using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SailingGame.MapGen;

namespace MapGenPreview
{
    /// <summary>The far islands (MECHANICS.md M22.10, #307): the horizon as a picture, their shadow, the coarse heights
    /// against the real terrain's, the times.</summary>
    static class FarPreview
    {
        static string Folder => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen/Far"));

        /// <summary>The horizon's columns between two bearings as text: to look for what is wrong in a place of the game.</summary>
        public static int Columns(int seed, int island, int nodeX, int nodeZ, float x, float z, float from, float to)
        {
            var s = new MapGenSettings();
            var w = WorldGenerator.Generate(seed, new WorldSettings());
            var hole = FarLand.Hole.Of(new WorldPlace(island, nodeX, nodeZ), s);
            var land = new FarLand(w, s);
            land.Gather(hole);
            // the islands along the bearing between the two
            double mid = (from + to) * 0.5 * Math.PI / 180.0;
            foreach (var i in land.Isles)
            {
                double dx = i.x - hole.x - x, dz = i.z - hole.z - z, d = Math.Sqrt(dx * dx + dz * dz);
                if (Math.Cos(Math.Atan2(dx, dz) - mid) < Math.Cos((to - from) * 0.5 * Math.PI / 180.0) && d > i.radius) continue;
                var p = w.islands[i.index];
                Console.WriteLine($"# {p.name} {p.type} {d / 1000:F1} km, radius {p.radius:F0}, peak {p.peak:F0}, rock {i.kind}, {i.From(hole):F0} m from the hole");
            }
            var o = land.Bake(hole.x + x, hole.z + z, 350f, hole, 0.9f, 0.4f, 0f, out _, out _);
            for (int c = (int)((from / 360f + 0.5f) * FarLand.Columns); c < (to / 360f + 0.5f) * FarLand.Columns; c++)
            {
                var line = $"{c} {(c + 0.5f) / FarLand.Columns * 360f - 180f:F2}:";
                for (int r = 0; r < FarLand.Rows; r++)
                {
                    int q = (r * FarLand.Columns + c) * FarLand.Channels;
                    if (o[q] > FarLand.Nothing) line += $"  [{r}] {o[q] * 1000f:F1} at {o[q + 1]:F1} shore {o[q + 3]:F1}";
                }
                Console.WriteLine(line);
            }
            return 0;
        }

        /// <summary>The sea mirror's march (FarIslands.hlsl FarInMirror) against a walk by 25 m: how many rays that must meet
        /// an island miss it, and why. A change of the march there is repeated here first.</summary>
        public static int Mirror(int seed, int island, int nodeX, int nodeZ)
        {
            var s = new MapGenSettings();
            var w = WorldGenerator.Generate(seed, new WorldSettings());
            var hole = FarLand.Hole.Of(new WorldPlace(island, nodeX, nodeZ), s);
            var land = new FarLand(w, s);
            land.Gather(hole);
            foreach (int c in land.Cut(hole)) land.Refine(c, WorldTerrain.MakeIsland(w, c, s));
            const int size = FarLand.LandSize;
            List<float[]> Mips(float[] m)
            {
                var all = new List<float[]> { m };
                for (int k = size / 2; k >= 1; k /= 2)
                {
                    var from = all[^1]; var to = new float[k * k * 2];
                    for (int j = 0; j < k; j++) for (int i = 0; i < k; i++) for (int c = 0; c < 2; c++)
                        to[(j * k + i) * 2 + c] = 0.25f * (from[(j * 4 * k + i * 2) * 2 + c] + from[(j * 4 * k + i * 2 + 1) * 2 + c] + from[(j * 4 * k + 2 * k + i * 2) * 2 + c] + from[(j * 4 * k + 2 * k + i * 2 + 1) * 2 + c]);
                    all.Add(to);
                }
                return all;
            }
            var wideMap = land.LandMap(hole, null, out float top);
            var wide = Mips(wideMap);
            var nearMap = land.LandMap(hole, wideMap, out float top2);
            var near = Mips(nearMap);
            var nearTop = FarLand.Levels(nearMap); var wideTop = FarLand.Levels(wideMap);
            top = Math.Max(top, top2);
            (float h, float d) One(List<float[]> m, float u, float v, int l)
            {
                int k = size >> l; float x = Math.Clamp(u * k - 0.5f, 0, k - 1), y = Math.Clamp(v * k - 0.5f, 0, k - 1);
                int i = Math.Min((int)x, k - 1), j = Math.Min((int)y, k - 1), i1 = Math.Min(i + 1, k - 1), j1 = Math.Min(j + 1, k - 1); float f = x - i, g = y - j;
                float A(int c) => (m[l][(j * k + i) * 2 + c] * (1 - f) + m[l][(j * k + i1) * 2 + c] * f) * (1 - g) + (m[l][(j1 * k + i) * 2 + c] * (1 - f) + m[l][(j1 * k + i1) * 2 + c] * f) * g;
                return (A(0), A(1));
            }
            (float h, float d) Read(List<float[]> m, float u, float v, float lod)
            {
                lod = Math.Clamp(lod, 0, 9); int l = (int)lod; float f = lod - l;
                var a = One(m, u, v, l); if (f < 1e-3f) return a;
                var b = One(m, u, v, l + 1); return (a.h + (b.h - a.h) * f, a.d + (b.d - a.d) * f);
            }
            float side = FarLand.LandSide(hole);
            // the ways of the march: 0 as it was; the growth of a step, how far down to look at once by the height left, tops or means
            var ways = new (float grow, float rise, bool tops, int limit, float lodBy)[] { (0.07f, 0.7f, true, 64, -2) };
            var lines = new string[ways.Length * 4];
            var slopes = new[] { 0.002f, 0.01f, 0.04f, 0.1f };
            System.Threading.Tasks.Parallel.For(0, lines.Length, job =>
            {
                float slope = slopes[job % 4]; var way = ways[job / 4];
                var rnd = new Random(1);
                int must = 0, miss = 0, spent = 0, steps = 0, rays = 0, most = 0, ghost = 0;
                for (int n = 0; n < 4000; n++)
                {
                    float px = (float)(rnd.NextDouble() - 0.5) * 2 * hole.half, pz = (float)(rnd.NextDouble() - 0.5) * 2 * hole.half;
                    if (Read(near, px / side + 0.5f, pz / side + 0.5f, 0).h > 0) continue;
                    double turn = rnd.NextDouble() * Math.PI * 2; float dx = (float)Math.Sin(turn), dz = (float)Math.Cos(turn);
                    (float h, float d, bool near, bool any) At(float t, float lod)
                    {
                        float x = px + dx * t, z = pz + dz * t, u = x / side + 0.5f, v = z / side + 0.5f, a = x / FarLand.WideSide + 0.5f, b = z / FarLand.WideSide + 0.5f;
                        if (Math.Abs(u - 0.5f) < 0.499f && Math.Abs(v - 0.5f) < 0.499f) { var m = Read(way.tops ? nearTop : near, u, v, lod); return (m.h, m.d, true, true); }
                        if (Math.Abs(a - 0.5f) > 0.499f || Math.Abs(b - 0.5f) > 0.499f) return (0, 0, false, false);
                        var q = Read(way.tops ? wideTop : wide, a, b, Math.Max(lod - 2, 0)); return (q.h, q.d, false, true);
                    }
                    float truth = -1f;
                    for (float t = 0; ; t += 25f)
                    {
                        float y = t * (slope + t / 12720000f); var m = At(t, 0);
                        if (y > top || !m.any) break;
                        if (m.h > 0.5f) truth = Math.Max(truth, (m.h - y) / Math.Max(t, 60f));
                    }
                    float at = 0, lodNow = 0, best = -1f; int i = 0; bool ended = false;
                    for (; i < way.limit; i++)
                    {
                        float y = at * (slope + at / 12720000f); var m = At(at, lodNow);
                        if (y > top || !m.any) { ended = true; break; }
                        float cell = m.near ? 21.6f : 86f;
                        if (way.lodBy == 0 && m.d > cell * 2f) { at += m.d * 0.95f - cell * 0.7f; lodNow = 0; continue; }
                        if (m.h > 0.5f) best = Math.Max(best, (m.h - y) / Math.Max(at, 60f));
                        if (best > 0.004f) { ended = true; break; }
                        float walk = Math.Max(cell, at * way.grow), step = Math.Max(walk, (y - m.h) * way.rise);
                        if (way.lodBy < 0 && m.d * 0.95f - cell * 0.7f > step) { step = m.d * 0.95f - cell * 0.7f; walk = Math.Max(cell, Math.Min(step, (at + step) * way.grow)); }
                        at += step; lodNow = (float)Math.Log2(Math.Max(walk / 21.6f, 1f));
                        if (way.lodBy == -2) lodNow = Math.Max(0, lodNow - 1);
                    }
                    rays++; steps += i; most = Math.Max(most, i);
                    if (truth > 0.006f) { must++; if (best < 0.002f) { miss++; if (!ended) spent++; } }
                    else if (truth < -0.006f && best > 0.002f) ghost++;
                }
                lines[job] = ($"{way} slope {slope}: {rays} rays, {(float)steps / rays:F1} steps (most {most}); must meet {must}, missed {miss} ({100f * miss / Math.Max(must, 1):F1} %), out of steps {spent}, ghosts {ghost}");
            });
            foreach (var l in lines) Console.WriteLine(l);
            return 0;
        }

        public static int Horizons(int first, int count)
        {
            var s = new MapGenSettings();
            var ws = new WorldSettings();
            Directory.CreateDirectory(Folder);
            for (int seed = first; seed < first + count; seed++)
            {
                var w = WorldGenerator.Generate(seed, ws);
                var p = seed % 2 == 1 ? w.islands.OrderByDescending(q => q.radius).First() : w.islands.OrderBy(q => q.x * q.x + q.z * q.z).First();
                var place = WorldTerrain.PlaceFor(w, p.id, p.x - 9000f, p.z, s);
                var hole = FarLand.Hole.Of(place, s);
                var c = Stopwatch.StartNew();
                var land = new FarLand(w, s);
                land.Gather(hole);
                double make = c.Elapsed.TotalMilliseconds;
                var cut = land.Cut(hole);
                foreach (int n in cut) land.Refine(n, WorldTerrain.MakeIsland(w, n, s));
                double sun = 10.0 * Math.PI / 180.0;
                float sx = (float)Math.Cos(sun), sy = (float)Math.Sin(sun);
                land.Bake(hole.x, hole.z, 20f, hole, sx, sy, 0f, out _, out _);
                c.Restart();
                var o = land.Bake(hole.x + 3000f, hole.z - 3000f, 20f, hole, sx, sy, 0f, out float top, out _);
                double bake = c.Elapsed.TotalMilliseconds;
                c.Restart();
                var shade = land.Shade(hole, sx, sy, 0f);
                Console.WriteLine($"seed {seed} at {p.name} ({p.type}, {p.radius * 2f / 1000f:F1} km): {land.Count} islands in {make:F0} ms, cut {cut.Count}, horizon {bake:F0} ms, top {Math.Atan(top) * 57.3:F1}°, shadow {c.Elapsed.TotalMilliseconds:F0} ms");
                foreach (var m in land.Isles.Where(q => !q.Inside(hole) && q.From(hole) < FarLand.ModelReach))
                { m.Model(out var v, out var cov, out _, out var ix); int Share(int c) { long sum = 0; for (int n = c; n < cov.Length; n += 4) sum += cov[n]; return (int)(sum * 400 / 255 / cov.Length); } Console.WriteLine($"   model {w.islands[m.index].type} {(m.real ? "real" : "coarse")} {m.From(hole):F0} m off: {v.Length / 6} vertices, {ix.Length / 3} triangles; rock {Share(0)} %, sand {Share(1)} %, grass {Share(2)} %"); }
                // the horizon in four rows, a pixel = a column across, twice as fine up
                const int wide = FarLand.Columns / 4, high = 170;
                var pic = new Image(wide, high * 4, 150, 180, 205);
                for (int x = 0; x < FarLand.Columns; x++)
                    for (int y = 0; y < high; y++)
                    {
                        float t = (high - 8 - y) * 2f * (float)Math.PI / FarLand.Columns;
                        int px = x % wide, py = x / wide * high + y;
                        if (t < 0f) { pic.Set(px, py, 40, 70, 90); continue; }
                        for (int r = 0; r < FarLand.Rows; r++)
                        {
                            int q = (r * FarLand.Columns + x) * FarLand.Channels;
                            if (o[q] < t) continue;
                            float haze = (float)Math.Exp(-o[q + 1] * 0.056f), lit = 0.35f + 0.9f * o[q + 2], rock = 0.15f;
                            float C(float wood, float stone, float air) => air + ((wood + (stone - wood) * rock) * lit - air) * haze;
                            pic.Set(px, py, C(60, 135, 150), C(85, 125, 180), C(38, 105, 205));
                            break;
                        }
                    }
                pic.Save(Path.Combine(Folder, $"horizon_{seed}.png"));
                var sh = new Image(FarLand.ShadeSize, FarLand.ShadeSize);
                for (int j = 0; j < FarLand.ShadeSize; j++)
                    for (int i = 0; i < FarLand.ShadeSize; i++)
                    { byte b = shade == null ? (byte)255 : shade[(FarLand.ShadeSize - 1 - j) * FarLand.ShadeSize + i]; sh.Set(i, j, b, b, b); }
                sh.Save(Path.Combine(Folder, $"shade_{seed}.png"));

                var all = new FarLand(w, s);
                foreach (var q in w.islands.OrderBy(v => v.radius).Where((_, n) => n % 9 == 4))
                {
                    all.Gather(new FarLand.Hole(q.x, q.z, 1f));
                    float High() { float h = 0f; all.Isles.First(v => v.index == q.id).Model(out var v3, out _, out _, out _); for (int n = 1; n < v3.Length; n += 6) h = Math.Max(h, v3[n]); return h; }
                    float coarse = High();
                    all.Refine(q.id, WorldTerrain.MakeIsland(w, q.id, s));
                    Console.WriteLine($"   {q.type} {q.radius * 2f / 1000f:F1} km: top by the passport alone {coarse:F0} m, by the terrain {High():F0} m");
                }
            }
            return 0;
        }
    }
}
