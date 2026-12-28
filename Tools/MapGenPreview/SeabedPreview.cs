using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using SailingGame.MapGen;

/// <summary>The career's world as the game makes it (#362), written for world.py, which checks and draws it: --world400.</summary>
static class SeabedPreview
{
    public static int Write(string dir, int[] seeds)
    {
        Directory.CreateDirectory(dir);
        foreach (int seed in seeds)
        {
            var timer = Stopwatch.StartNew();
            var p = WorldPlan.Make(seed);
            var w = p.seabed;
            double made = timer.Elapsed.TotalSeconds;
            using (var f = File.Create(Path.Combine(dir, $"world{seed}.raw")))
            {
                f.Write(MemoryMarshal.AsBytes(w.height.AsSpan()));
                f.Write(w.plateau); f.Write(w.zone); f.Write(w.mark);
                f.Write(p.waters.Select(q => (byte)q).ToArray());
            }
            float[] At(WorldPlan.Spot s) => new[] { s.i, s.j };
            File.WriteAllText(Path.Combine(dir, $"world{seed}.json"), JsonSerializer.Serialize(new
            {
                seed, p.attempt, seconds = made, wind = new[] { w.windX, w.windY }, p.start, p.faults, delta = At(p.delta), city = At(p.city), p.passage, p.passageWide,
                ports = p.ports.Select(q => new { q.i, q.j, q.role, place = q.place.ToString(), owner = (int)q.owner, q.land }),
                straits = p.straits.Select(s => new
                {
                    at = At(s.at), s.wide, best = s.Best, guard = s.guard.ToString(), owner = (int)s.owner, s.hidden, s.rank, s.share, gateway = s == p.gateway, s.door,
                    forts = s.forts.Select(At), gates = s.gates.Select(g => new { a = At(g.a), b = At(g.b), g.wide, g.from, g.to }),
                }),
            }));
            Console.WriteLine(FormattableString.Invariant($"seed {seed}: {made:0.0} s, try {p.attempt + 1}, {p.ports.Count} ports, {p.straits.Count} straits, passage {p.passageWide:0.0} km; ") + (p.faults.Count == 0 ? "ok" : "BAD") + string.Concat(p.tried.Select(t => "\n    thrown away: " + t)));
        }
        return 0;
    }

    /// <summary>The world a new career gets; WORLD=1 in the environment: the first generator's (version 1).</summary>
    public static WorldData World(int seed) => Environment.GetEnvironmentVariable("WORLD") == "1" ? WorldGenerator.Generate(seed, new WorldSettings()) : CareerWorld.Make(seed);

    /// <summary>The seabed's plan as islands with passports: are the ports reached, the New World's passage free, the names enough,
    /// no two islands grown together. --career seeds</summary>
    public static int Career(int[] seeds)
    {
        int bad = 0;
        foreach (int seed in seeds)
        {
            var plan = WorldPlan.Make(seed);
            var t = Stopwatch.StartNew();
            var w = CareerWorld.FromPlan(plan);
            double made = t.Elapsed.TotalSeconds;
            bool same = Print(w) == Print(CareerWorld.FromPlan(plan));
            t.Restart();
            var route = new WorldRoute(w);
            double grid = t.Elapsed.TotalSeconds;
            var from = w.ports[w.startPort].site;
            var faults = new List<string>();
            double slowest = 0;
            foreach (var p in w.ports)
            {
                t.Restart();
                var way = route.Find(from.anchorX, from.anchorZ, p.site.anchorX, p.site.anchorZ);
                slowest = Math.Max(slowest, t.Elapsed.TotalMilliseconds);
                if (way == null) { faults.Add($"no way to {p.name}"); continue; }
                float off = MathF.Sqrt(Sq(way[^1].x - p.site.anchorX) + Sq(way[^1].z - p.site.anchorZ));
                if (off > 300f) faults.Add($"{p.name} ({p.place}): ships stop {off:0} m off its anchorage");
                float shore = MathF.Sqrt(Sq(p.site.x - p.site.anchorX) + Sq(p.site.z - p.site.anchorZ));
                if (shore > (p.island < 0 ? 12000f : 2000f)) faults.Add($"{p.name} ({p.place}): the anchorage is {shore / 1000f:0.0} km off");
            }
            // by the ships' own draughts: a port of a size is to be reached by its ships afloat
            foreach (var (deep, role) in new[] { (8.1f, 3), (5.8f, 2), (3.6f, 1) })
            {
                t.Restart();
                var own = new WorldRoute(w, deep);
                double ready = t.Elapsed.TotalMilliseconds, longest = 0, sum = 0;
                int over = 0, count = 0;
                var told = new List<string>();
                foreach (var p in w.ports)
                {
                    t.Restart();
                    var way = own.Find(from.anchorX, from.anchorZ, p.site.anchorX, p.site.anchorZ);
                    longest = Math.Max(longest, t.Elapsed.TotalMilliseconds); sum += t.Elapsed.TotalMilliseconds;
                    if (way == null) { faults.Add($"no way to {p.name} at {deep} m"); continue; }
                    if (p.role < role) continue;
                    count++;
                    float shoal = own.OverShoals(way);
                    if (shoal > 1000f) { over++; told.Add($"{p.role}/{p.place} {shoal / 1000f:0.0}"); }
                }
                Console.WriteLine($"   draught to {deep} m: grid {ready:0} ms, a way {sum / w.ports.Count:0} ms, longest {longest:0}; ports of role {role}+ over more than 1 km of shoal: {over} of {count}  {string.Join(", ", told)}");
            }
            var lines = new List<(float x, float z, int who)>();
            foreach (var i in w.islands) foreach (var r in i.outline) Points(r, i.id);
            foreach (var r in w.shores.Prepend(w.mainland)) Points(r, -1);
            void Points(float[] r, int who)
            {
                for (int a = 0; a < r.Length; a += 2)
                {
                    int b = (a + 2) % r.Length, n = 1 + (int)(MathF.Sqrt(Sq(r[b] - r[a]) + Sq(r[b + 1] - r[a + 1])) / 50f);
                    for (int q = 0; q < n; q++) lines.Add((r[a] + (r[b] - r[a]) * q / n, r[a + 1] + (r[b + 1] - r[a + 1]) * q / n, who));
                }
            }
            var near = lines.GroupBy(q => ((int)MathF.Floor(q.x / 2000f), (int)MathF.Floor(q.z / 2000f))).ToDictionary(g => g.Key, g => g.ToList());
            IEnumerable<(float x, float z, int who)> About(float x, float z)
            {
                int a = (int)MathF.Floor(x / 2000f), b = (int)MathF.Floor(z / 2000f);
                for (int c = a - 1; c <= a + 1; c++) for (int d = b - 1; d <= b + 1; d++) if (near.TryGetValue((c, d), out var l)) foreach (var q in l) yield return q;
            }
            float slim = float.MaxValue;
            for (int k = 0; k < plan.passage.Count; k++)
            {
                float x = (plan.passage[k] % WorldPlan.M + 0.5f) * 500f - 200000f, z = 200000f - (plan.passage[k] / WorldPlan.M + 0.5f) * 500f;
                foreach (var q in About(x, z)) slim = Math.Min(slim, MathF.Sqrt(Sq(q.x - x) + Sq(q.z - z)));
            }
            float gap = float.MaxValue; int touch = 0;
            foreach (var group in near.Values)
                foreach (var q in group.Where((_, n) => n % 3 == 0))
                    foreach (var o in About(q.x, q.z)) if (o.who != q.who) { float d = Sq(q.x - o.x) + Sq(q.z - o.z); gap = Math.Min(gap, d); if (d < 900f) touch++; }
            if (touch > 0) faults.Add($"islands touch at {touch} points");
            if (slim < 700f) faults.Add($"a coast is {slim:0} m from the middle of the passage");
            if (!same) faults.Add("the same plan gives another world");
            int unnamed = w.islands.Count(i => i.name == "Безіменний"), twice = w.islands.Select(i => i.name).Concat(w.ports.Select(p => p.name)).GroupBy(n => n).Count(g => g.Count() > 1);
            if (unnamed + twice > 0) faults.Add($"{unnamed} without a name, {twice} names used twice");
            int noSite = w.ports.Count(p => p.island >= 0 && p.site.score == 0f);
            bad += faults.Count > 0 ? 1 : 0;
            Console.WriteLine(FormattableString.Invariant($"seed {seed}: plan's islands in {made:0.0} s, route grid {grid:0.0} s, slowest way {slowest:0} ms; {w.islands.Count} islands ({string.Join(", ", w.islands.GroupBy(i => i.type).Select(g => $"{g.Key} {g.Count()}"))}, volcanoes {w.islands.Count(i => i.volcano)}), longest {w.islands.Max(i => i.radius) * 2f / 1000f:0.0} km, {w.shores.Length} shores, {w.archipelagos.Count} archipelagos; coast points {w.islands.Sum(i => i.outline.Sum(r => r.Length / 2)) + w.shores.Append(w.mainland).Sum(r => r.Length / 2)}, foot {w.islands.Sum(i => i.foot.Length) >> 10} KB; ports without a good place {noSite}; passage's middle {slim:0} m from a coast, floor {w.floor.Length >> 10} KB, least gap {MathF.Sqrt(gap):0} m; start {w.ports[w.startPort].name}, wind from {w.windAng * 57.3f:0} deg") + (faults.Count == 0 ? "  ok" : "  BAD" + string.Concat(faults.Select(f => "\n    " + f))));
        }
        return bad == 0 ? 0 : 1;
    }

    static float Sq(float v) => v * v;

    static int Print(WorldData w)
    {
        var h = new HashCode();
        foreach (var i in w.islands) { h.Add(i.name); h.Add(i.seed); h.Add(i.x); h.Add(i.z); h.Add(i.radius); foreach (var r in i.outline) foreach (float v in r) h.Add(v); }
        foreach (var p in w.ports) { h.Add(p.name); h.Add(p.site.x); h.Add(p.site.anchorZ); h.Add(p.faction); }
        foreach (float v in w.mainland) h.Add(v);
        return h.ToHashCode();
    }
}
