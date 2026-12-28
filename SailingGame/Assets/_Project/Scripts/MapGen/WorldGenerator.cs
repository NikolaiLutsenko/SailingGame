using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SailingGame.Ship;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The first career world (version 1): careers begun in it go on, benches and the port pilots stand in it; new careers get
    /// <see cref="CareerWorld"/>. Made from one seed (MECHANICS.md M22, #301): two or three roughly parallel island arcs with an
    /// oblique chain from one to the next, a few very big islands on them, seldom an island off the arcs, a mainland
    /// along one edge, ports held by six nations in zones. Islands get passports, not terrain. Pure C#, no UnityEngine.
    /// Same seed + same <see cref="WorldData.GeneratorVersion"/> = same world.
    /// </summary>
    public static class WorldGenerator
    {
        /// <summary>What an arc is built of: it decides the archetypes on it.</summary>
        enum Rock { Volcanic, Wooded, Coral }

        // by IslandArchetype: mountain, ridge, crescent, cay, skerries, sandbank, atoll, hills
        static readonly float[][] TypeWeights =
        {
            new[] { 1.7f, 0.7f, 0.6f, 0.35f, 0f, 0f, 0f, 0.6f },
            new[] { 0.4f, 0.6f, 0.7f, 0.7f, 0f, 0f, 0.1f, 1.2f },
            new[] { 0f, 0f, 0.2f, 1.5f, 0f, 0f, 0.7f, 0.45f },
        };
        static readonly float[][] BigTypeWeights =
        {
            new[] { 1.5f, 0.6f, 0.6f, 0f, 0f, 0f, 0f, 0.2f },
            new[] { 0.7f, 0.7f, 0.8f, 0f, 0f, 0f, 0f, 0.8f },
            new[] { 0f, 0f, 0.6f, 0f, 0f, 0f, 0.5f, 1f },
        };

        class Arc
        {
            public float across, slope, from, to;   // offset from the middle line, its drift, where it begins and ends
            public Rock rock;
        }

        /// <summary>An island before it has a place: which arc, where along it.</summary>
        class Spec
        {
            public int arc;           // −1: a stray; arc | chain: on the chain from this arc to the next
            public bool chain;
            public float along;
            public float spread;      // how far from its point it may go, m
            public float length;
            public int group;
            public IslandPassport p;
            public float skirt;       // width of the shallows off its coast, m
        }

        /// <summary>The bent frame all the arcs share, so they are parallel: "along" and "across" → world.</summary>
        class Frame
        {
            public float ax, az, cx, cz;   // unit vectors along and across (across points away from the mainland)
            public float bend, half;
            public float wavePhase, waveLength, waveHeight;
            public List<Arc> arcs = new List<Arc>();

            float Mid(float a) => -bend * (a * a - half * half / 3f) * 0.5f
                                  + waveHeight * (float)Math.Sin(a * 6.2831853f / waveLength + wavePhase);
            float Across(Arc arc, float a) => arc.across + arc.slope * a + Mid(a);

            public void Point(int arc, bool chain, float a, float side, out float x, out float z)
            {
                float t = Across(arcs[arc], a);
                if (chain) t = MapMath.Lerp(t, Across(arcs[arc + 1], a), MapMath.Smoothstep(ChainFrom(arc), ChainTo(arc), a));
                t += side;
                x = ax * a + cx * t; z = az * a + cz * t;
            }
            public float Direction(int arc, bool chain, float a)
            {
                Point(arc, chain, a - 500f, 0f, out float x0, out float z0);
                Point(arc, chain, a + 500f, 0f, out float x1, out float z1);
                return (float)Math.Atan2(z1 - z0, x1 - x0);
            }
            // the chain crosses to the next arc slowly enough to stay oblique: 45° to the arcs at the steepest
            public float ChainFrom(int arc) => chainMid[arc] - ChainLength(arc) * 0.5f;
            public float ChainTo(int arc) => chainMid[arc] + ChainLength(arc) * 0.5f;
            public float ChainLength(int arc) => 1.5f * Math.Abs(arcs[arc + 1].across - arcs[arc].across);
            public float[] chainMid;
        }

        public static WorldData Generate(int seed, WorldSettings s)
        {
            var timer = Stopwatch.StartNew();
            ulong root = MapHash.Hash((ulong)(uint)seed, MapStream.World);
            var world = new WorldData { seed = seed, version = 1, size = s.size };
            var rng = new MapRandom(MapHash.Hash(root, 1));
            world.windAng = rng.Range(0.1f, 0.8f);   // the trades blow from the north-east

            int edge = rng.Range(0, 4);
            var shore = MakeMainland(world, edge, s, MapHash.Hash(root, 2));
            var frame = MakeFrame(edge, s, ref rng);
            var specs = MakeSpecs(frame, s, root, world.windAng, ref rng);

            // every island is made on its own, so the order of the threads does not matter
            Parallel.For(0, specs.Count, MapThreads.Options, k => Make(specs[k], s, MapHash.Hash(root, 3, (ulong)k)));
            Place(world, specs, frame, shore, edge, s, ref rng);
            MakePorts(world, s, ref rng);
            WorldNames.Give(world, MapHash.Hash(root, 4));

            world.generationSeconds = (float)timer.Elapsed.TotalSeconds;
            return world;
        }

        // ---------------------------------------------------------------- the lie of the land

        /// <summary>Edge 0…3: −x, +x, −z, +z.</summary>
        static void EdgeNormal(int edge, out float nx, out float nz)
        {
            nx = edge == 0 ? 1f : edge == 1 ? -1f : 0f;
            nz = edge == 2 ? 1f : edge == 3 ? -1f : 0f;
        }

        /// <summary>A strip of land along the whole edge; returns how deep it is by the way along the edge.</summary>
        static Func<float, float> MakeMainland(WorldData world, int edge, WorldSettings s, ulong seed)
        {
            float half = s.size * 0.5f, deep = s.size * 0.07f;
            float Depth(float a)
            {
                float d = deep * (1f + 1.1f * Noise2D.Fbm(seed, a / (s.size * 0.25f), 0.37f, 2) + 0.35f * Noise2D.Fbm(seed + 1, a / (s.size * 0.09f), 0.71f, 5, 2f, 0.42f));
                return Math.Max(s.size * 0.02f, d);
            }
            EdgeNormal(edge, out float nx, out float nz);
            float lx = nz, lz = -nx;   // along the edge: going this way the land (outside) is on the right, so walk it backwards
            var pts = new List<float>();
            int steps = 800;
            for (int q = 0; q <= steps; q++)
            {
                float a = half - s.size * q / steps, d = Depth(a) - half;
                // pushed along the coast too: bays with overhanging capes, not a graph of a function
                a += s.size * 0.035f * Noise2D.Fbm(seed + 2, a / (s.size * 0.07f), 0.13f, 3) * MapMath.Saturate((half - Math.Abs(a)) / (s.size * 0.05f));
                pts.Add(lx * a + nx * d); pts.Add(lz * a + nz * d);
            }
            pts.Add(-lx * half - nx * half); pts.Add(-lz * half - nz * half);
            pts.Add(lx * half - nx * half); pts.Add(lz * half - nz * half);
            world.mainland = pts.ToArray();
            return Depth;
        }

        static Frame MakeFrame(int edge, WorldSettings s, ref MapRandom rng)
        {
            float half = s.size * 0.5f;
            var f = new Frame { half = half };
            EdgeNormal(edge, out float nx, out float nz);
            // the arcs follow the mainland's coast, give or take 25°
            float turn = rng.Range(-0.44f, 0.44f), c = (float)Math.Cos(turn), sn = (float)Math.Sin(turn);
            f.cx = nx * c - nz * sn; f.cz = nx * sn + nz * c;
            f.ax = f.cz; f.az = -f.cx;
            // mostly bulging out to the ocean, away from the mainland
            f.bend = (rng.Chance(0.75f) ? 1f : -1f) / (half * rng.Range(1.7f, 4f));
            f.waveHeight = half * rng.Range(0.02f, 0.07f);
            f.waveLength = half * rng.Range(1f, 1.8f);
            f.wavePhase = rng.Range(0f, 6.2831853f);

            int count = rng.Range(s.arcsMin, s.arcsMax + 1);
            // the coral arc is an outer one: old, sunken islands far from the young volcanoes
            var rocks = new List<Rock> { Rock.Volcanic, Rock.Wooded };
            if (rng.Chance(0.5f)) rocks.Reverse();
            if (count == 2 && rng.Chance(0.55f)) rocks.RemoveAt(1);
            if (rocks.Count < count) rocks.Insert(rng.Chance(0.75f) ? rocks.Count : 0, Rock.Coral);
            while (rocks.Count < count) rocks.Insert(1, Rock.Wooded);

            float first = half * (count == 2 ? -0.22f : -0.44f), last = half * (count == 2 ? 0.42f : 0.62f);
            bool forward = rng.Chance(0.5f);
            for (int k = 0; k < count; k++)
            {
                float t = count == 1 ? 0.5f : k / (count - 1f);
                float length = half * rng.Range(1.3f, 1.85f);
                // the arcs are staggered: one begins farther along than the one before it
                float mid = half * (forward ? 1f : -1f) * (t - 0.5f) * rng.Range(0.2f, 0.6f);
                f.arcs.Add(new Arc
                {
                    across = MapMath.Lerp(first, last, t) + half * rng.Range(-0.06f, 0.06f),
                    slope = rng.Range(-0.1f, 0.1f),
                    from = Math.Max(-0.93f * half, mid - length * 0.5f),
                    to = Math.Min(0.93f * half, mid + length * 0.5f),
                    rock = rocks[k],
                });
            }
            f.chainMid = new float[count];
            for (int k = 0; k + 1 < count; k++) f.chainMid[k] = half * rng.Range(-0.35f, 0.35f);
            return f;
        }

        // ---------------------------------------------------------------- which islands

        static List<Spec> MakeSpecs(Frame f, WorldSettings s, ulong root, float windAng, ref MapRandom rng)
        {
            var specs = new List<Spec>();
            int total = rng.Range(s.islandsMin, s.islandsMax + 1), groups = 0;

            // very big ones: on the high arcs, far apart
            int huge = rng.Range(s.hugeMin, s.hugeMax + 1);
            var high = new List<int>();
            for (int k = 0; k < f.arcs.Count; k++) if (f.arcs[k].rock != Rock.Coral) high.Add(k);
            for (int k = 0; k < huge && high.Count > 0; k++)
            {
                int arc = high[k % high.Count], here = (huge - k % high.Count + high.Count - 1) / high.Count, nth = k / high.Count;
                var a = f.arcs[arc];
                float t = (nth + rng.Range(0.25f, 0.75f)) / here;
                Add(arc, false, MapMath.Lerp(a.from, a.to, t), 4000f, rng.Range(s.hugeLengthMin, s.hugeLengthMax), BigTypeWeights[(int)a.rock], ref rng);
                specs[specs.Count - 1].p.type = IslandArchetype.Mountain;
                specs[specs.Count - 1].p.elaborate = true;
            }

            // archipelagos: stretches of an arc with wide passages between them
            var centers = new List<(int arc, bool chain, float along, float weight, int group)>();
            for (int k = 0; k < f.arcs.Count; k++)
            {
                var a = f.arcs[k];
                int count = Math.Max(2, (int)Math.Round((a.to - a.from) / (s.size * rng.Range(0.2f, 0.28f))));
                for (int q = 0; q < count; q++)
                    centers.Add((k, false, MapMath.Lerp(a.from, a.to, (q + 0.5f + rng.Range(-0.18f, 0.18f)) / count), rng.Range(0.6f, 1.6f), groups++));
            }
            for (int k = 0; k + 1 < f.arcs.Count; k++)
                centers.Add((k, true, f.chainMid[k], rng.Range(0.5f, 0.9f), groups++));
            var weights = new float[centers.Count];
            for (int q = 0; q < weights.Length; q++) weights[q] = centers[q].weight;

            int large = rng.Range(s.largeMin, s.largeMax + 1), strays = rng.Range(s.strayMin, s.strayMax + 1);
            while (specs.Count < total)
            {
                bool big = specs.Count < huge + large;
                if (specs.Count >= total - strays)
                {
                    Add(-1, false, 0f, 0f, 0f, TypeWeights[rng.Range(0, 3)], ref rng);
                    continue;
                }
                int pick = rng.PickWeighted(weights);
                var c = centers[pick];
                if (big) weights[pick] *= 0.35f;   // big islands spread over the archipelagos
                float off = c.chain ? rng.Range(-0.4f, 0.4f) * f.ChainLength(c.arc) : Gauss(ref rng) * s.size * 0.065f;
                float along = Math.Max(-0.93f * f.half, Math.Min(0.93f * f.half, c.along + off));
                int rock = (int)f.arcs[c.chain && rng.Chance(0.5f) ? c.arc + 1 : c.arc].rock;
                Add(c.arc, c.chain, along, s.size * 0.022f, big ? rng.Range(s.largeLengthMin, s.largeLengthMax) : 0f,
                    big ? BigTypeWeights[rock] : TypeWeights[rock], ref rng);
                specs[specs.Count - 1].group = c.group;
            }
            return specs;

            void Add(int arc, bool chain, float along, float spread, float length, float[] types, ref MapRandom r)
            {
                var type = (IslandArchetype)r.PickWeighted(types);
                if (length <= 0f)
                {
                    float q = r.NextFloat();
                    q *= q;   // many small, few middling
                    switch (type)
                    {
                        case IslandArchetype.Cay: length = MapMath.Lerp(1100f, 2800f, q); break;
                        case IslandArchetype.Atoll: length = MapMath.Lerp(3000f, 5500f, q); break;
                        default: length = MapMath.Lerp(1500f, 4800f, q); break;
                    }
                }
                float dir = arc < 0 ? r.Range(0f, 6.2831853f) : f.Direction(arc, chain, along) + 0.35f * Gauss(ref r);
                var p = new IslandPassport { type = type, angle = dir, windAng = windAng };
                bool sandy = type == IslandArchetype.Cay || type == IslandArchetype.Atoll;
                p.theme = sandy ? MapTheme.SandyCays
                        : arc >= 0 && f.arcs[arc].rock == Rock.Volcanic ? MapTheme.ForestMountains
                        : arc >= 0 && f.arcs[arc].rock == Rock.Coral ? MapTheme.SandForest : MapTheme.Mixed;
                specs.Add(new Spec { arc = arc, chain = chain, along = along, spread = spread, length = length, group = -1, p = p });
            }
        }

        /// <summary>Rolls an island until it has land and suits its size, scales it to its length, traces its coast.</summary>
        static void Make(Spec spec, WorldSettings s, ulong seed)
        {
            var p = spec.p;
            float scale = s.terrain.worldScale;
            Island isl = null;
            for (int attempt = 0; attempt < 12; attempt++)
            {
                p.seed = MapHash.Hash(seed, (ulong)attempt);
                p.sizeScale = 1f;
                for (int fit = 0; fit < 3; fit++)
                {
                    isl = p.CreateIsland();
                    if (fit < 2) p.sizeScale *= spec.length * 0.5f / (isl.extent * scale);
                }
                if (spec.length > s.largeLengthMax && isl.crater > 0f) continue;   // a crater is a share of the island: 4 km wide on a very big one
                IslandOutline.Trace(p, isl, s);
                if (p.outline.Length > 0) break;                                  // a thin spit or atoll may have no piece large enough
            }
            p.radius = isl.BoundRadius * scale;
            p.volcano = isl.crater > 0f;
            float peak = isl.peak * scale;
            p.peak = peak > s.terrain.peakKnee ? s.terrain.peakKnee + (peak - s.terrain.peakKnee) * s.terrain.peakSoften : peak;
            spec.skirt = (isl.shelfWidthBeach + Math.Max(0f, s.anchorDepth - isl.shelfDepthBeach) / isl.dropBeach) * scale;
        }

        // ---------------------------------------------------------------- where

        static void Place(WorldData world, List<Spec> specs, Frame f, Func<float, float> shore, int edge, WorldSettings s, ref MapRandom rng)
        {
            float half = s.size * 0.5f;
            EdgeNormal(edge, out float nx, out float nz);
            // the largest first: they are the hardest to fit; equal ones in their own order
            var order = new List<int>();
            for (int k = 0; k < specs.Count; k++) if (specs[k].p.outline.Length > 0) order.Add(k);
            order.Sort((a, b) => specs[a].length != specs[b].length ? specs[b].length.CompareTo(specs[a].length) : a.CompareTo(b));
            var placed = new List<Spec>();
            foreach (int k in order)
            {
                var spec = specs[k];
                var p = spec.p;
                const int tries = 300;
                for (int t = 0; t < tries; t++)
                {
                    if (spec.arc < 0)
                    {
                        p.x = rng.Range(-half, half); p.z = rng.Range(-half, half);
                        if (NearArc(f, p.x, p.z, s.size * 0.1f)) continue;
                    }
                    else
                    {
                        float loose = 1f + 3f * t / tries;
                        float a = spec.along + Gauss(ref rng) * spec.spread * loose * (t == 0 ? 0f : 1f);
                        f.Point(spec.arc, spec.chain, a, Gauss(ref rng) * spec.spread * 0.45f * loose, out p.x, out p.z);
                    }
                    if (!Fits(spec)) continue;
                    placed.Add(spec);
                    break;
                }
            }

            bool Fits(Spec q)
            {
                var p = q.p;
                float reach = p.radius + q.skirt + s.minPassage;
                if (Math.Abs(p.x) > half - reach || Math.Abs(p.z) > half - reach) return false;
                float a = p.x * nz - p.z * nx, d = p.x * nx + p.z * nz + half;
                for (float o = -reach; o <= reach; o += 500f) if (d - reach - s.size * 0.03f < shore(a + o)) return false;
                foreach (var o in placed)
                    if (Sq(o.p.x - p.x) + Sq(o.p.z - p.z) < Sq(reach + o.p.radius + o.skirt)) return false;
                return true;
            }

            // west to east, so neighbours have neighbouring numbers
            placed.Sort((a, b) => a.p.x != b.p.x ? a.p.x.CompareTo(b.p.x) : a.p.z.CompareTo(b.p.z));
            var groups = new SortedDictionary<int, Archipelago>();
            foreach (var spec in placed)
            {
                var p = spec.p;
                foreach (var ring in p.outline)
                    for (int q = 0; q < ring.Length; q += 2) { ring[q] += p.x; ring[q + 1] += p.z; }
                for (int q = 0; q < p.sites.Length; q++)
                {
                    p.sites[q].x += p.x; p.sites[q].z += p.z;
                    p.sites[q].anchorX += p.x; p.sites[q].anchorZ += p.z;
                }
                if (spec.group < 0 && spec.arc >= 0) spec.group = NearestGroup(spec);   // a very big island joins its neighbours
                if (spec.group >= 0)
                {
                    if (!groups.TryGetValue(spec.group, out var g)) groups[spec.group] = g = new Archipelago();
                    g.islands.Add(world.islands.Count);
                }
                p.id = world.islands.Count;
                world.islands.Add(p);
            }
            foreach (var g in groups.Values)
            {
                if (g.islands.Count < 3) continue;
                foreach (int i in g.islands) world.islands[i].archipelago = world.archipelagos.Count;
                world.archipelagos.Add(g);
            }

            int NearestGroup(Spec q)
            {
                float best = Sq(s.size * 0.18f);
                int group = -1;
                foreach (var o in placed)
                {
                    float d = Sq(o.p.x - q.p.x) + Sq(o.p.z - q.p.z);
                    if (o.group >= 0 && d < best) { best = d; group = o.group; }
                }
                return group;
            }
        }

        static bool NearArc(Frame f, float x, float z, float dist)
        {
            for (int k = 0; k < f.arcs.Count; k++)
                for (float a = f.arcs[k].from; a <= f.arcs[k].to; a += dist * 0.3f)
                {
                    f.Point(k, false, a, 0f, out float px, out float pz);
                    if (Sq(px - x) + Sq(pz - z) < dist * dist) return true;
                }
            return false;
        }

        // ---------------------------------------------------------------- ports

        static void MakePorts(WorldData world, WorldSettings s, ref MapRandom rng)
        {
            int want = rng.Range(s.portsMin, s.portsMax + 1);
            var count = new int[world.islands.Count];
            // the largest islands first, two on a very big one; then wherever the nearest port is farthest away
            var bySize = new List<int>();
            for (int i = 0; i < world.islands.Count; i++) if (world.islands[i].sites.Length > 0) bySize.Add(i);
            bySize.Sort((a, b) => world.islands[a].radius != world.islands[b].radius
                                ? world.islands[b].radius.CompareTo(world.islands[a].radius) : a.CompareTo(b));
            foreach (int i in bySize)
            {
                float r = world.islands[i].radius;
                int most = r > s.hugeLengthMin * 0.5f ? 2 : r > s.largeLengthMin * 0.5f ? 1 : 0;
                foreach (var site in world.islands[i].sites)
                    if (count[i] < most && world.ports.Count < want && Nearest(site) >= s.portSpacing) AddPort(i, site);
            }
            float least = s.portIslandLength * 0.5f;
            while (world.ports.Count < want)
            {
                float best = s.portSpacing;
                int bi = -1;
                PortSite bs = default;
                foreach (int i in bySize)
                {
                    if (world.islands[i].radius < least) continue;
                    if (count[i] >= (world.islands[i].radius > s.hugeLengthMin * 0.5f ? 3 : 1)) continue;
                    foreach (var site in world.islands[i].sites)
                    {
                        float d = Nearest(site) * (0.7f + 0.3f * site.shelter);
                        if (d > best) { best = d; bi = i; bs = site; }
                    }
                }
                if (bi < 0 && least == 0f) break;
                if (bi < 0) { least = 0f; continue; }
                AddPort(bi, bs);
            }
            ShareOut(world.ports, ref rng);

            float Nearest(PortSite q)
            {
                float d = float.MaxValue;
                foreach (var o in world.ports) d = Math.Min(d, Sq(o.site.x - q.x) + Sq(o.site.z - q.z));
                return (float)Math.Sqrt(d);
            }
            void AddPort(int i, PortSite site)
            {
                count[i]++;
                world.ports.Add(new Port { id = world.ports.Count, island = i, site = site });
            }
        }

        /// <summary>Six equal zones: the split with the least distances inside each, by swapping ports in pairs.</summary>
        static void ShareOut(List<Port> ports, ref MapRandom rng)
        {
            const int nations = 6;
            int n = ports.Count;
            var zone = new int[n];
            float[] best = null;
            var bestZone = new int[n];
            for (int start = 0; start < 8; start++)
            {
                for (int k = 0; k < n; k++) zone[k] = k % nations;
                for (int k = n - 1; k > 0; k--) { int o = rng.Range(0, k + 1); int t = zone[k]; zone[k] = zone[o]; zone[o] = t; }
                float cost = Cost();
                for (bool better = true; better;)
                {
                    better = false;
                    for (int a = 0; a < n; a++)
                        for (int b = a + 1; b < n; b++)
                        {
                            if (zone[a] == zone[b]) continue;
                            int t = zone[a]; zone[a] = zone[b]; zone[b] = t;
                            float c = Cost();
                            if (c < cost * 0.9999f) { cost = c; better = true; }
                            else { zone[b] = zone[a]; zone[a] = t; }
                        }
                }
                if (best != null && cost >= best[0]) continue;
                best = new[] { cost };
                Array.Copy(zone, bestZone, n);
            }
            var nation = new int[nations];
            for (int k = 0; k < nations; k++) nation[k] = k + 1;
            for (int k = nations - 1; k > 0; k--) { int o = rng.Range(0, k + 1); int t = nation[k]; nation[k] = nation[o]; nation[o] = t; }
            for (int k = 0; k < n; k++) ports[k].firstOwner = (Nation)nation[bestZone[k]];

            float Cost()
            {
                float sum = 0f;
                for (int a = 0; a < n; a++)
                    for (int b = a + 1; b < n; b++)
                        if (zone[a] == zone[b]) sum += (Sq(ports[a].site.x - ports[b].site.x) + Sq(ports[a].site.z - ports[b].site.z)) * 1e-6f;
                return sum;
            }
        }

        /// <summary>Roughly normal, within ±3.</summary>
        static float Gauss(ref MapRandom r) => (r.NextFloat() + r.NextFloat() + r.NextFloat() + r.NextFloat() - 2f) * 1.7f;
        static float Sq(float v) => v * v;
    }
}
