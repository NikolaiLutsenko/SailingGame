using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using SailingGame.MapGen;

/// <summary>--tacks first count: the career ship's way by the wind (WorldTacks) between random ports in random winds.</summary>
static class TacksPreview
{
    static readonly (float a, float v)[] Fore = { (30, 0), (38, .3f), (45, .52f), (60, .8f), (75, .95f), (90, 1), (110, 1), (130, .88f), (155, .65f), (180, .5f) };
    static readonly (float a, float v)[] Square = { (42, 0), (50, .2f), (60, .5f), (75, .72f), (90, .86f), (110, .97f), (130, 1), (155, .93f), (180, .85f) };

    static float Of((float a, float v)[] c, float a)
    {
        if (a <= c[0].a) return 0f;
        int i = 1;
        while (i < c.Length - 1 && a > c[i].a) i++;
        return c[i - 1].v + (c[i].v - c[i - 1].v) * (a - c[i - 1].a) / (c[i].a - c[i - 1].a);
    }

    /// <summary>The game's law (Ship/SailLaw) with the default polar, the curve in straight lines.</summary>
    public static ShipWind Wind(float from, float wind, float length, float cls, float fore)
    {
        var v = new float[181];
        float Sat(float f) => 6f * MathF.Tanh(f * 0.7f * MathF.Max(wind, 1.5f) / 6f) * 3.2f;
        float Shift(float a, float f, float d) => a >= 90 ? a : d + (90 - d) * (a - f) / (90 - f);
        for (int a = 0; a <= 180; a++)
        {
            float f = a <= 45 ? 0 : Sat(Of(Fore, Shift(a, 45, 30))), s = a <= 55 ? 0 : Sat(Of(Square, Shift(a, 55, 42)));
            v[a] = MathF.Sqrt(fore * f * f + (1 - fore) * s * s) * cls * 10f;
        }
        return new ShipWind(from, wind, v, 9f * 1.15f * length, (5f - 5f * fore) * 1.15f * length, 2f * length);
    }

    static readonly (string name, float length, float cls, float fore, float depth)[] Ships =
        { ("DutchShip", 38, 1.1f, .12f, 4.6f), ("Frigate", 44, 1.1f, .25f, 3.6f), ("Victory", 59, .9f, .31f, 8.1f) };

    /// <summary>A world takes minutes to make: kept between the runs in the system's temporary folder.</summary>
    static WorldData World(int seed)
    {
        var by = new System.Text.Json.JsonSerializerOptions { IncludeFields = true };
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sailing_world_{WorldData.GeneratorVersion}_{seed}.json");
        if (System.IO.File.Exists(file)) return System.Text.Json.JsonSerializer.Deserialize<WorldData>(System.IO.File.ReadAllText(file), by);
        var w = SeabedPreview.World(seed);
        System.IO.File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(w, by));
        return w;
    }

    static readonly int Ways = int.Parse(Environment.GetEnvironmentVariable("WAYS") ?? "60");
    static readonly bool Told = Environment.GetEnvironmentVariable("TOLD") == "1";
    static readonly bool Two = Environment.GetEnvironmentVariable("TWO") == "1";
    static readonly string Only = Environment.GetEnvironmentVariable("SHIP");

    /// <summary>--strait: a straight channel 5 km long dead to windward, turned any way: the share of tries she passes, by its width.</summary>
    public static int Strait()
    {
        foreach (var ship in Ships)
        {
            var line = new List<string>();
            for (int wide = 300; wide <= 900; wide += 50)
            {
                int ok = 0;
                const int Tries = 40;
                Parallel.For(0, Tries, new ParallelOptions { MaxDegreeOfParallelism = 4 }, t =>
                {
                    var r = new Random(t);
                    double a = r.NextDouble() * Math.PI * 2;
                    float cx = (float)r.NextDouble() * 500f, cz = (float)r.NextDouble() * 500f, sx = (float)Math.Sin(a), sz = (float)Math.Cos(a);
                    (float x, float z) P(float along, float aside) => (cx + sx * along + sz * aside, cz + sz * along - sx * aside);
                    float[] Block(float from, float to)
                    {
                        var c = new[] { P(-2500, from), P(2500, from), P(2500, to), P(-2500, to) };
                        return c.SelectMany(q => new[] { q.x, q.z }).ToArray();
                    }
                    var w = new WorldData { size = 60000f, mainland = Block(wide / 2f, 20000f), shores = new[] { Block(-20000f, -wide / 2f) } };
                    var from = P(-6000, 0); var to = P(6000, 0);
                    var wind = Wind((float)(a * 180 / Math.PI), 8f, ship.length, ship.cls, ship.fore);
                    var p = new WorldTacks(w, 0f).Plan(new List<(float x, float z)> { from, to }, 0f, from.x, from.z, 0f, Array.Empty<int>(), wind);
                    if (p.whole) System.Threading.Interlocked.Increment(ref ok);
                });
                line.Add($"{wide}: {100 * ok / Tries}%");
            }
            Console.WriteLine($"{ship.name}: {string.Join("  ", line)}");
        }
        return 0;
    }

    /// <summary>--shifts seed: ports to ports in the career's own changing wind: how much longer than meant a tack comes out.</summary>
    public static int Shifts(int seed)
    {
        var world = World(seed);
        Parallel.ForEach(Ships.Where(s => Only == null || Only == s.name), new ParallelOptions { MaxDegreeOfParallelism = 3 }, ship =>
        {
            var route = new WorldRoute(world, ship.depth);
            var tacks = new WorldTacks(world, ship.depth);
            var r = new Random(seed);
            var coast = new MapGenPreview.ChartPreview.Coast(world);
            var longer = new List<float>(); var offs = new List<float>(); var ms = new List<double>();
            int ways = 0, came = 0, waits = 0, plans = 0, made = 0, crossed = 0, wrong = 0, early = 0, passed = 0, lost = 0; double lay = 0, days = 0, direct = 0;
            for (int t = 0; t < Ways; t++)
            {
                var a = world.ports[r.Next(world.ports.Count)].site;
                var b = world.ports[r.Next(world.ports.Count)].site;
                double time = r.NextDouble() * 200, began = time;
                var way = route.Find(a.anchorX, a.anchorZ, b.anchorX, b.anchorZ);
                if (way == null || way.Count < 2 || (a.anchorX == b.anchorX && a.anchorZ == b.anchorZ)) continue;
                // two places: there and back most of the way, the second leg by the first
                var stops = new List<int>();
                if (Two)
                {
                    var c = WorldTacks.On(way, WorldTacks.Lengths(way), WorldTacks.Lengths(way)[^1] * 0.3f);
                    var more = route.Find(b.anchorX, b.anchorZ, c.x + 1500f, c.z + 1500f, true);
                    if (more == null) continue;
                    stops.Add(way.Count - 1);
                    way.AddRange(more);
                }
                ways++;
                var at = WorldTacks.Lengths(way);
                ShipWind W() { var c = SailingGame.Career.CareerClimate.At(world.seed, world.windAng, time); return Wind(c.windFrom, c.windSpeed, ship.length, ship.cls, ship.fore); }
                var w = W();
                var on = new WorldTrack { x = way[0].x, z = way[0].z };
                int side = 0; float meant = 0, sailed = 0, offWas = 0;
                bool waited = false;
                for (int tick = 0; tick < 40000 && time < began + 40; tick++)
                {
                    if (tick % 4 == 0) w = W();
                    if (on.Waiting && !waited) waits++;
                    waited = on.Waiting;
                    if (on.Needs(w, 300f, 430f, out var ask))
                    {
                        var clock = Stopwatch.StartNew();
                        var p = tacks.Plan(way, ask.along, ask.x, ask.z, ask.heading, stops, ask.wind, ask.turn);
                        ms.Add(clock.Elapsed.TotalMilliseconds); plans++;
                        if (on.Take(p)) made++;
                    }
                    if (!on.Waiting && on.leg < on.track.Count)
                    {
                        int leg = on.leg;
                        float dx = on.track[leg].x - (float)on.x, dz = on.track[leg].z - (float)on.z, angle = w.Angle(dx, dz);
                        int now = angle >= 0 ? 1 : -1;
                        if (MathF.Abs(dx) + MathF.Abs(dz) > 1f && now != side)
                        {
                            if (meant > 1000 && MathF.Abs(angle) < 90) longer.Add(sailed / meant);
                            if (Told && meant > 1000 && MathF.Abs(angle) < 90 && sailed > meant * 1.5f)
                            {
                                var c = WorldTacks.On(way, at, on.along); var e = WorldTacks.On(way, at, on.along + 3000);
                                lock (Ships) Console.WriteLine($"  {ship.name} way {t} at {on.along / 1000:0.0} of {at[^1] / 1000:0}: meant {meant / 1000:0.0}, sailed {sailed / 1000:0.0} km; the course is now {w.Angle(e.x - c.x, e.z - c.z):0} off the wind, was {offWas:0}; wind {w.wind:0.0}, off by {WorldRoute.Off(way, (float)on.x, (float)on.z) / 1000:0.0}");
                            }
                            side = now; sailed = 0; meant = 0; { var c = WorldTacks.On(way, at, on.along); var e = WorldTacks.On(way, at, on.along + 3000); offWas = w.Angle(e.x - c.x, e.z - c.z); }
                            float fx = (float)on.x, fz = (float)on.z;
                            for (int k = leg; k < on.track.Count; k++)
                            {
                                float ex = on.track[k].x - fx, ez = on.track[k].z - fz, g = w.Angle(ex, ez);
                                if ((g >= 0 ? 1 : -1) != now) break;
                                if (MathF.Abs(g) > 90) { meant = 0; break; }
                                meant += MathF.Sqrt(ex * ex + ez * ez); (fx, fz) = (on.track[k].x, on.track[k].z);
                            }
                        }
                    }
                    double ox = on.x, oz = on.z;
                    if (on.Waiting) lay += 0.5 / 360;
                    time += on.Sail(0.5, w, 5f, out bool come) / 360;
                    sailed += (float)Math.Sqrt((on.x - ox) * (on.x - ox) + (on.z - oz) * (on.z - oz));
                    if (stops.Count > 0 && at[stops[0]] <= on.along + 1f)   // as CareerMap.Sail
                    {
                        var s = way[stops[0]];
                        // (after the place she sails on within the same half a second)
                        double miss = Math.Sqrt((on.x - s.x) * (on.x - s.x) + (on.z - s.z) * (on.z - s.z)), ran = 0.5 * w.speed.Max();
                        if (miss > ran + 1) { early++; Console.WriteLine($"  {ship.name} way {t}: {miss:0} m before the place, a step is {ran:0} m"); }
                        passed++;
                        on.Passed(at[stops[0]]);
                        way.RemoveRange(0, stops[0]); stops.Clear();
                        at = WorldTacks.Lengths(way);
                    }
                    if (WorldRoute.Off(way, (float)on.x, (float)on.z) > 5100f) lost++;
                    { var c = WorldTacks.On(way, at, on.along); if (Math.Abs(c.x - on.x) + Math.Abs(c.z - on.z) > 9000) lost++; }
                    if (coast.Crosses(((float)ox, (float)oz), ((float)on.x, (float)on.z))) crossed++;
                    if (tick % 20 == 0) offs.Add(WorldRoute.Off(way, (float)on.x, (float)on.z));
                    if (come) { came++; days += time - began; direct += at[^1]; if ((float)on.x != way[^1].x || (float)on.z != way[^1].z) wrong++; break; }
                }
            }
            longer.Sort(); offs.Sort(); ms.Sort();
            float Part(List<float> l, double q) => l.Count == 0 ? 0 : l[Math.Min(l.Count - 1, (int)(l.Count * q))];
            lock (Ships) Console.WriteLine($"seed {seed} {ship.name}: {ways} ways, came {came}, waits {waits}, in all {lay:0.0} of {days:0.0} days; tacks {longer.Count}, sailed/meant {Part(longer, .5):0.00}/{Part(longer, .9):0.00}/{Part(longer, 1):0.00} (median/90 %/max); off the course {Part(offs, .95) / 1000:0.0}/{Part(offs, 1) / 1000:0.0} km (95 %/max); {direct / 1000 / days:0} km a day; crossed {crossed}, wrong {wrong}, places passed {passed}, before she was there {early}, lost off the course {lost}; plans {plans}, taken {made}, ms {ms[ms.Count / 2]:0}/{ms[^1]:0}");
        });
        return 0;
    }

    public static int Run(int first, int count)
    {
        int bad = 0;
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, q =>
        {
            var world = World(first + q);
            Console.WriteLine($"seed {first + q}: world ready");
            var coast = new MapGenPreview.ChartPreview.Coast(world);
            foreach (var ship in Ships)
            {
                if (Only != null && Only != ship.name) continue;
                var route = new WorldRoute(world, ship.depth);
                var tacks = new WorldTacks(world, ship.depth);
                var r = new Random(first + q);
                var ms = new List<double>();
                int ways = 0, blocked = 0, atStart = 0, gates = 0, crossed = 0, stuck = 0, plans = 0, most = 0, legs = 0, wrong = 0;
                double sum = 0, straight = 0, slow = 0;
                var rounds = new int[3];
                for (int t = 0; t < Ways; t++)
                {
                    var a = world.ports[r.Next(world.ports.Count)].site;
                    var b = world.ports[r.Next(world.ports.Count)].site;
                    var way = route.Find(a.anchorX, a.anchorZ, b.anchorX, b.anchorZ);
                    if (way == null || way.Count < 2 || (a.anchorX == b.anchorX && a.anchorZ == b.anchorZ)) continue;
                    var w = Wind((float)r.NextDouble() * 360f, 4f + 8f * (float)r.NextDouble(), ship.length, ship.cls, ship.fore);
                    var at = WorldTacks.Lengths(way);
                    ways++;
                    float x = way[0].x, z = way[0].z, along = 0f, heading = 0f;
                    for (int step = 0; ; step++)
                    {
                        if (step > 40) { stuck++; break; }
                        var clock = Stopwatch.StartNew();
                        var p = tacks.Plan(way, along, x, z, heading, Array.Empty<int>(), w);
                        ms.Add(clock.Elapsed.TotalMilliseconds);
                        plans++;
                        if (Told) Console.WriteLine($"  way {t} {at[^1] / 1000:0} km along {along / 1000:0.0} wind {w.from:0} {w.wind:0.0}: {ms[^1]:0} ms, nodes {p.looked}, {p.track.Count} legs, {(p.blocked ? "blocked" : p.whole ? "whole" : "part")}");
                        most = Math.Max(most, p.looked);
                        legs += p.track.Count;
                        foreach (var k in p.track)
                        {
                            if (coast.Crosses((x, z), (k.x, k.z))) crossed++;
                            if (w.Speed(w.Angle(k.x - x, k.z - z)) <= 0f && MathF.Abs(k.x - x) + MathF.Abs(k.z - z) > 1f) wrong++;
                            heading = MathF.Atan2(k.x - x, k.z - z) * 180f / MathF.PI;
                            x = k.x; z = k.z; along = k.at;
                        }
                        sum += p.time;
                        if (p.whole || p.blocked)
                        {
                            if (p.whole && (x != way[^1].x || z != way[^1].z)) wrong++;
                            if (p.blocked) { blocked++; if (along < 1500f) atStart++; if (p.gate) gates++; Round(p); }
                            break;
                        }
                        if (p.track.Count == 0) { stuck++; break; }
                    }
                    void Round(Tacks p)
                    {
                        var clock = Stopwatch.StartNew();
                        var d = Detour.Find(route, tacks, way, x, z, heading, true, p, w, default);
                        double took = clock.Elapsed.TotalMilliseconds;
                        slow = Math.Max(slow, took); rounds[d.Count]++;
                        float rest = at[^1] - along, wide = MathF.Sqrt((p.ax - p.bx) * (p.ax - p.bx) + (p.az - p.bz) * (p.az - p.bz));
                        foreach (var o in d) for (int i = 1; i < o.way.Count; i++) if (coast.Crosses(o.way[i - 1], o.way[i])) crossed++;
                        if (Told) Console.WriteLine($"  way {t}: gate {wide:0} m at {p.gateAt / 1000:0.0} of {at[^1] / 1000:0.0} km, wind {w.from:0}; waits at {along / 1000:0.0}; round: {string.Join(", ", d.Select(o => $"{(o.length - rest) / 1000:+0.0;-0.0} km"))}  {took:0} ms");
                        if (Told && wide > 1500f)
                        {
                            var l = new List<string>();
                            for (float s = along - 1000f; s < Math.Min(at[^1], p.gateAt + 5000f); s += 250f)
                            {
                                var c = WorldTacks.On(way, at, Math.Max(0, s)); var e = WorldTacks.On(way, at, Math.Max(0, s) + 50f);
                                float hx = e.x - c.x, hz = e.z - c.z, h = MathF.Sqrt(hx * hx + hz * hz) + 1e-3f; hx /= h; hz /= h;
                                float Ray(float k) { float q = 0; while (q < 5000 && tacks.Water(c.x - hz * k * q, c.z + hx * k * q)) q += 25f; return q; }
                                l.Add($"{s / 1000:0.0}:{Ray(1):0}+{Ray(-1):0}@{w.Angle(hx, hz):0}");
                            }
                            Console.WriteLine("     looked " + p.looked + " far " + p.far / 1000 + " | " + string.Join(" ", l));
                        }
                    }
                    straight += at[^1] / w.Speed(130f);
                }
                ms.Sort();
                if (crossed + stuck + wrong > 0) System.Threading.Interlocked.Increment(ref bad);
                lock (Ships)
                    Console.WriteLine($"seed {first + q} size {world.size / 1000:0} km {ship.name}: {ways} ways, blocked {blocked} (by the start {atStart}, narrow place found {gates}), crossed {crossed}, stuck {stuck}, wrong {wrong}; {plans} plans, ms {ms[ms.Count / 2]:0}/{ms[(int)(ms.Count * .95)]:0}/{ms[^1]:0} (median/95 %/max), nodes to {most}, {legs / (double)plans:0.0} legs a plan; detours none/1/2 {rounds[0]}/{rounds[1]}/{rounds[2]}, slowest {slow:0} ms");
            }
        });
        return bad == 0 ? 0 : 1;
    }
}
