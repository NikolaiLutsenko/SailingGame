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
}
