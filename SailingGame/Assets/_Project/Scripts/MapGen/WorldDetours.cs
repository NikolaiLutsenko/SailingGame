using System;
using System.Collections.Generic;
using System.Threading;

namespace SailingGame.MapGen
{
    /// <summary>Another way to the same place, round a strait the wind has shut (MECHANICS.md M22.7, #386).</summary>
    public sealed class Detour
    {
        public List<(float x, float z)> way;
        /// <summary>m, and seconds at ×1 in this wind.</summary>
        public float length, time;

        /// <summary>Up to two of them, the shortest first; each can be sailed in this wind to the end. The straits that turn out shut on
        /// the way are gone round too; every other stays open.</summary>
        public static List<Detour> Find(WorldRoute sea, WorldTacks tacks, List<(float x, float z)> old, float x, float z, float heading, bool port, Tacks gate, ShipWind w, CancellationToken stop)
        {
            var found = new List<Detour>();
            if (!gate.gate) return found;
            var goal = old[old.Count - 1];
            lock (sea)
            {
                sea.Bar(gate.ax, gate.az, gate.bx, gate.bz);
                try
                {
                    while (found.Count < 2)
                    {
                        Detour made = null;
                        for (int tries = 0; tries < 5 && made == null; tries++)
                        {
                            if (stop.IsCancellationRequested) return found;
                            var way = sea.Find(x, z, goal.x, goal.z, !port);
                            if (way == null || way.Count < 2 || way[way.Count - 1] != goal) return found;
                            var shut = Follow(tacks, way, heading, w, stop);
                            if (shut == null) made = new Detour { way = way, length = WorldTacks.Lengths(way)[way.Count - 1], time = Time(way, w) };
                            else if (shut.gate) sea.Bar(shut.ax, shut.az, shut.bx, shut.bz);
                            else return found;
                        }
                        if (made == null || stop.IsCancellationRequested) return found;
                        if (found.Count > 0 && !Apart(made.way, found[0].way)) return found;
                        found.Add(made);
                        if (!sea.Narrowest(made.way, old, out var a, out var b)) return found;
                        sea.Bar(a.x, a.z, b.x, b.z);
                    }
                }
                finally { sea.Reopen(); }
            }
            return found;
        }

        /// <summary>Sails the whole way in this wind; null — she comes through, else where she is stopped.</summary>
        static Tacks Follow(WorldTacks tacks, List<(float x, float z)> way, float heading, ShipWind w, CancellationToken stop)
        {
            float x = way[0].x, z = way[0].z, along = 0f;
            while (!stop.IsCancellationRequested)
            {
                var p = tacks.Plan(way, along, x, z, heading, Array.Empty<int>(), w);
                if (p.blocked || p.track.Count == 0 && !p.whole) return p;
                if (p.whole) return null;
                var end = p.track[p.track.Count - 1];
                (x, z, along) = (end.x, end.z, end.at);
            }
            return new Tacks();
        }

        /// <summary>Seconds at ×1, the tacks in it.</summary>
        public static float Time(List<(float x, float z)> way, ShipWind w)
        {
            float sum = 0f;
            for (int i = 1; i < way.Count; i++) sum += Time(way[i].x - way[i - 1].x, way[i].z - way[i - 1].z, w);
            return sum;
        }

        public static float Time(float dx, float dz, ShipWind w)
        {
            float a = w.Angle(dx, dz);
            return (float)Math.Sqrt(dx * dx + dz * dz) / Math.Max(w.Good(a) * (w.Close(a) ? 0.95f : 1f), 0.5f);   // (going about)
        }

        static bool Apart(List<(float x, float z)> a, List<(float x, float z)> b)
        {
            var at = WorldTacks.Lengths(a);
            for (float s = 0f; s < at[at.Length - 1]; s += 250f)
            {
                var p = WorldTacks.On(a, at, s);
                if (WorldRoute.Off(b, p.x, p.z) > 1000f) return true;
            }
            return false;
        }
    }
}
