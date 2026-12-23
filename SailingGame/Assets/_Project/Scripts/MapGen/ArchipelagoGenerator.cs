using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Builds a whole map from one seed: picks a map style and island archetypes, places them so that channels stay
    /// navigable and the center stays open for the battle start, then stamps every island into a shared height grid
    /// over a noisy sea floor and runs erosion. Same seed + same <see cref="MapData.GeneratorVersion"/> = same map.
    /// Pure C#, no UnityEngine.
    /// </summary>
    public static class ArchipelagoGenerator
    {
        /// <summary>A placement unit: one island, or a skerry cluster that is placed as a whole.</summary>
        class Unit
        {
            public IslandArchetype type;
            public Island island;           // null for a skerry cluster
            public float clusterRadius;     // skerry cluster
            public int index;
            public float sizeScale = 1f;   // v7: a unit that doesn't fit is rolled again smaller
            public float x, z;
            public float Bound => island != null ? island.BoundRadius : clusterRadius + 70f;
            /// <summary>Extra distance from the bound circle until the water is ≥ 20 m deep (for the clear zone).</summary>
            public float ShallowSkirt => island == null ? 60f
                : island.type == IslandArchetype.Cay ? island.shelfWidthBeach + 140f
                : island.type == IslandArchetype.Sandbank ? 180f
                : island.shelfWidthBeach + 100f;
        }

        public static MapData Generate(int seed, MapGenSettings s)
        {
            var timer = Stopwatch.StartNew();
            MapGenTimes.Begin();
            ulong useed = (ulong)(uint)seed;
            var rng = new MapRandom(MapHash.Hash(useed, MapStream.Layout));

            var map = new MapData { seed = seed };
            map.style = (MapStyle)rng.PickWeighted(s.styleWeights);
            map.theme = (MapTheme)rng.PickWeighted(s.themeWeights);
            var theme = s.themes[(int)map.theme];
            // v16 (MECHANICS.md M19.27): the two new styles and the swell come from their own hash, so the seeds that
            // keep their old style keep their old layout too. "layout" is the style the islands are placed by.
            var layout = map.style;
            ulong hv = MapHash.Hash(useed, MapStream.Layout, 777);
            float styleRoll = (hv & 0xFFFFFF) / 16777216f;
            map.windAng = ((hv >> 24) & 0xFFFFFF) / 16777216f * 6.2831853f;
            if (map.theme != MapTheme.SandyCays)
            {
                if (styleRoll < s.coastChance) map.style = MapStyle.Coast;
                else if (styleRoll < s.coastChance + s.straitChance) map.style = MapStyle.Strait;
            }
            var mains = new List<Island>();
            if (map.style == MapStyle.Coast || map.style == MapStyle.Strait)
            {
                var rm = new MapRandom(MapHash.Hash(useed, MapStream.Layout, 778));
                int edge = rm.Range(0, 4);
                if (map.style == MapStyle.Coast)
                    mains.Add(Island.RollMainland(4000, useed, theme, edge, s.mapSize, rm.Range(0.15f, 0.21f)));
                else
                {
                    edge &= 2;   // a pair of opposite edges: 0 and 1, or 2 and 3
                    mains.Add(Island.RollMainland(4000, useed, theme, edge, s.mapSize, rm.Range(0.12f, 0.16f)));
                    mains.Add(Island.RollMainland(4001, useed, theme, edge + 1, s.mapSize, rm.Range(0.12f, 0.16f)));
                }
                layout = MapStyle.Scattered;
            }

            // ---- what to place
            var units = new List<Unit>();
            int count = rng.Range(theme.islandMin, theme.islandMax + 1);
            if (s.islandCountMin > 0) count = rng.Range(s.islandCountMin, Math.Max(s.islandCountMin, s.islandCountMax) + 1);   // v7: fewer, bigger
            count = Math.Max(2, count - mains.Count);   // v16: the mainland takes an island's place
            // every repeat of an archetype makes it less likely (user 2026-12-09: "all islands elongated" on one map);
            // atolls get rare after the first
            var weights = (float[])theme.archetypeWeights.Clone();
            // v7: with only 3–4 islands a slot is not spent on a skerry group (they come small)
            if (s.islandCountMin > 0) weights[(int)IslandArchetype.Skerries] = 0f;
            bool bigOne = layout != MapStyle.MainIsland && rng.Chance(s.bigIslandChance);
            for (int k = 0; k < count; k++)
            {
                var u = new Unit { index = k };
                float sizeScale = s.islandSizeScale;
                if (k == 0 && (layout == MapStyle.MainIsland || bigOne))
                {
                    u.type = theme.mainArchetypes[rng.Range(0, theme.mainArchetypes.Length)];
                    sizeScale = (layout == MapStyle.MainIsland ? s.mainIslandScale : s.bigIslandScale) * s.islandSizeScale;
                }
                else
                {
                    u.type = (IslandArchetype)rng.PickWeighted(weights);
                    weights[(int)u.type] *= u.type == IslandArchetype.Atoll ? 0.25f : 0.6f;
                }

                // v7: an atoll ×2 filled half the map and left no room for land: atolls stay at most ×1.2
                if (u.type == IslandArchetype.Atoll) sizeScale = Math.Min(sizeScale, 1.2f);
                if (u.type == IslandArchetype.Skerries) u.clusterRadius = rng.Range(80f, 220f);
                else u.island = Island.Roll(u.type, k, useed, theme, sizeScale, s.islandSizeScale);
                // v11: no island wider than maxIslandBound — a main island 5 km in radius on the 11 km map left room for
                // nothing else, so the other islands (the mountains among them) were dropped on most maps
                for (int fit = 0; fit < 3 && u.island != null && u.Bound > s.maxIslandBound; fit++)
                {
                    sizeScale *= Math.Max(0.5f, s.maxIslandBound / u.Bound * 0.98f);
                    u.island = Island.Roll(u.type, k, useed, theme, sizeScale, s.islandSizeScale);
                }
                u.sizeScale = sizeScale;
                units.Add(u);
            }

            // Largest first: they are the hardest to fit. Stable order for equal sizes.
            var order = new List<Unit>(units);
            // v12 (2026-12-10, the user: "if something does not fit, take one island fewer"): the main island first, then
            // the mountains (the volcanoes among them) — on most maps they found no room left and were dropped
            bool mainFirst = layout == MapStyle.MainIsland || bigOne;
            int Rank(Unit q) => mainFirst && q.index == 0 ? 0 : q.type == IslandArchetype.Mountain ? 1 : 2;
            order.Sort((a, b) => Rank(a) != Rank(b) ? Rank(a).CompareTo(Rank(b))
                               : a.Bound != b.Bound ? b.Bound.CompareTo(a.Bound) : a.index.CompareTo(b.index));

            // ---- where
            var placed = new List<Unit>();
            Unit main = null;

            // chain style: a gently bent line that passes beside the open center
            float chainAngle = rng.Range(0f, 6.2831853f);
            float chainOffset = rng.Sign() * rng.Range(s.clearZoneRadius, s.clearZoneRadius + 1100f);
            float chainBend = rng.Range(-1f, 1f);

            foreach (var u in order)
            {
                bool ok = false;
                // v7: an island that finds no room is rolled again 20% smaller (up to 3 times) rather than dropped;
                // v11: up to 5 times (to 33 %) — on most maps only the main island fitted, the mountains were dropped
                // and every map was one ridge or one hill island (the user: "the islands went flat")
                for (int shrink = 0; shrink < 6 && !ok; shrink++)
                {
                    if (shrink > 0)
                    {
                        if (u.island == null) break;
                        u.sizeScale *= 0.8f;
                        u.island = Island.Roll(u.type, u.index, useed, theme, u.sizeScale, s.islandSizeScale);
                    }
                    for (int attempt = 0; attempt < (shrink < 4 ? 400 : 250) && !ok; attempt++)   // v6: 400 (was 120), the sea is smaller
                    {
                        SampleCandidate(layout, u, main, s, ref rng, chainAngle, chainOffset, chainBend, out float cx, out float cz);
                        if (!Fits(u, cx, cz, placed, s, s.minChannel, mains)) continue;
                        u.x = cx; u.z = cz; ok = true;
                    }
                }
                if (!ok) continue;   // map is full: drop it
                placed.Add(u);
                if (main == null && layout == MapStyle.MainIsland && u.index == 0) main = u;
            }

            // ---- islands from units
            map.islands.AddRange(mains);
            foreach (var u in placed)
            {
                if (u.island != null)
                {
                    u.island.x = u.x; u.island.z = u.z;
                    map.islands.Add(u.island);
                    continue;
                }
                // skerry cluster: stacks scattered in the cluster disc, not overlapping much
                var cr = new MapRandom(MapHash.Hash(useed, MapStream.Shape, 5000UL + (ulong)u.index));
                int stacks = cr.Range(3, 8);
                var members = new List<Island>();
                for (int m = 0; m < stacks; m++)
                {
                    var isl = Island.Roll(IslandArchetype.Skerries, 1000 + u.index * 16 + m, useed, theme);
                    for (int attempt = 0; attempt < 30; attempt++)
                    {
                        float a = cr.Range(0f, 6.2831853f);
                        float r = u.clusterRadius * (float)Math.Sqrt(cr.NextFloat());
                        float px = u.x + (float)Math.Cos(a) * r, pz = u.z + (float)Math.Sin(a) * r;
                        bool clash = false;
                        foreach (var o in members)
                        {
                            float dx = o.x - px, dz = o.z - pz;
                            if (dx * dx + dz * dz < Sq((o.radius + isl.radius) * 0.9f)) { clash = true; break; }
                        }
                        if (clash) continue;
                        isl.x = px; isl.z = pz;
                        members.Add(isl);
                        break;
                    }
                }
                map.islands.AddRange(members);
            }

            // ---- sandbanks: after the islands, with narrower channels
            int banks = rng.Range(theme.sandbankMin, theme.sandbankMax + 1);
            for (int k = 0; k < banks; k++)
            {
                var u = new Unit { index = 2000 + k, type = IslandArchetype.Sandbank };
                u.island = Island.Roll(IslandArchetype.Sandbank, 2000 + k, useed, theme);
                for (int attempt = 0; attempt < 60; attempt++)
                {
                    SampleCandidate(MapStyle.Scattered, u, null, s, ref rng, 0f, 0f, 0f, out float cx, out float cz);
                    if (!Fits(u, cx, cz, placed, s, 120f, mains)) continue;
                    u.x = cx; u.z = cz;
                    u.island.x = cx; u.island.z = cz;
                    placed.Add(u);
                    map.islands.Add(u.island);
                    break;
                }
            }

            // ---- frigate passes: flat banks 4.3–5.8 m deep (a frigate, draft 3.1 m, sails over; a ship of the line,
            //      6.6 m, does not), some as shallow necks between two close islands, the rest free-standing
            int passes = rng.Range(theme.passBankMin, theme.passBankMax + 1);
            var lands = map.islands.FindAll(i => i.HasLand && i.type != IslandArchetype.Skerries && i.type != IslandArchetype.Mainland);
            int pid = 3000;
            for (int tries = 0; tries < 40 && passes > 0 && lands.Count > 1; tries++)
            {
                if (!rng.Chance(0.6f)) break;   // not every map gets necks
                var a = lands[rng.Range(0, lands.Count)];
                var b = lands[rng.Range(0, lands.Count)];
                if (a == b) continue;
                float dx = b.x - a.x, dz = b.z - a.z, cd = (float)Math.Sqrt(dx * dx + dz * dz);
                float gap = cd - a.BoundRadius - b.BoundRadius;
                if (gap > 650f) continue;
                var neck = Island.Roll(IslandArchetype.Sandbank, pid, useed, theme);
                neck.id = pid++;
                neck.passBank = true;
                neck.peak = -rng.Range(4.3f, 5.8f);
                neck.x = (a.x + b.x) * 0.5f; neck.z = (a.z + b.z) * 0.5f;
                neck.angle = (float)Math.Atan2(dz, dx);
                neck.radius = cd * 0.5f;
                neck.aspect = Math.Min(0.6f, rng.Range(140f, 300f) / neck.radius);
                // an arc between the two islands, not a straight bar
                neck.bend = rng.Sign() * rng.Range(0.3f, 0.55f); neck.warp = rng.Range(0.2f, 0.32f); neck.coast = rng.Range(0.08f, 0.14f);
                neck.lobeU = neck.lobeV = neck.lobeR = neck.lobeA = neck.lobeH = new float[0];
                // the arc's tips are off its axis by bend·radius: shift it sideways so both tips land on the islands
                float mx = neck.x, mz = neck.z, px = -dz / cd, pz = dx / cd, shift = Math.Abs(neck.bend) * neck.radius;
                float bestFit = float.MinValue, bx = mx, bz = mz;
                for (int sgn = -1; sgn <= 1; sgn += 2)
                {
                    neck.x = mx + px * shift * sgn; neck.z = mz + pz * shift * sgn;
                    neck.Prepare();
                    float fit = neck.LandMask(a.x, a.z, out _) + neck.LandMask(b.x, b.z, out _);
                    if (fit > bestFit) { bestFit = fit; bx = neck.x; bz = neck.z; }
                }
                neck.x = bx; neck.z = bz;
                neck.Prepare(); neck.MeasureExtent();
                map.islands.Add(neck);
                passes--;
            }
            for (int k = 0; k < passes; k++)
            {
                var u = new Unit { index = pid, type = IslandArchetype.Sandbank };
                var bank = Island.Roll(IslandArchetype.Sandbank, pid, useed, theme);
                pid++;
                bank.passBank = true;
                bank.peak = -rng.Range(4.3f, 5.8f);
                bank.radius *= bank.variant == 1 ? 1.3f : 1.1f;   // keeps its arc / patch / group shape, a bit larger
                bank.Prepare(); bank.MeasureExtent();
                u.island = bank;
                for (int attempt = 0; attempt < 60; attempt++)
                {
                    SampleCandidate(MapStyle.Scattered, u, null, s, ref rng, 0f, 0f, 0f, out float cx, out float cz);
                    if (!Fits(u, cx, cz, placed, s, 120f, mains)) continue;
                    u.x = cx; u.z = cz; bank.x = cx; bank.z = cz;
                    placed.Add(u);
                    map.islands.Add(bank);
                    break;
                }
            }

            return Shape(map, s, theme, useed, useed, 0f, 0f, mains.Count > 0, (hv >> 48) & 0xFFFF, true, timer);
        }

        /// <summary>
        /// One island of the career world by itself (MECHANICS.md M22.8): <paramref name="island"/> stands at (0, 0) on a
        /// grid just large enough for its shallows. The open sea floor comes from the world's own noise at
        /// (<paramref name="seaX"/>, <paramref name="seaZ"/>) + the point, generator units, so that the grids of two
        /// neighbours agree where they meet. No battle starts.
        /// </summary>
        public static MapData GenerateIsland(Island island, MapTheme theme, int seed, float windAng, MapGenSettings s,
                                             ulong seabedSeed, float seaX, float seaZ)
        {
            var timer = Stopwatch.StartNew();
            MapGenTimes.Begin();
            var map = new MapData { seed = seed, theme = theme, style = MapStyle.MainIsland, windAng = windAng };
            map.islands.Add(island);
            return Shape(map, s, s.themes[(int)theme], (ulong)(uint)seed, seabedSeed, seaX, seaZ, false, 0, false, timer);
        }

        /// <summary>The noise of the open sea floor at a point, generator units: height (negative), m.</summary>
        internal static float Seabed(MapGenSettings s, ulong sb, ulong sb2, float x, float z)
        {
            float depth = s.seabedDepth + s.seabedVariation * Noise2D.Fbm(sb, x / 1800f, z / 1800f, 4);
            return -depth + 1.2f * Noise2D.Fbm(sb2, x / 140f, z / 140f, 2);
        }

        /// <summary>The islands are placed: from here their land, coast, sea floor, erosion, rock and ground.</summary>
        static MapData Shape(MapData map, MapGenSettings s, ThemeProfile theme, ulong useed, ulong seabedSeed, float seaX, float seaZ,
                             bool mainland, ulong startRoll, bool starts, Stopwatch timer)
        {
            // v16: one swell for the whole map; a fringing reef that is an arc lies in the island's lee
            foreach (var isl in map.islands)
            {
                isl.windAng = map.windAng;
                if (isl.reefCrest <= 0f || isl.type == IslandArchetype.Atoll || isl.type == IslandArchetype.Mainland || isl.reefSpan >= 3.14f) continue;
                var rr = new MapRandom(MapHash.Hash(isl.noiseSeed, 0x1EEUL));
                float second = isl.reefAng2 - isl.reefAng;
                isl.reefAng = map.windAng + 3.14159265f + rr.Range(-0.7f, 0.7f);
                isl.reefAng2 = isl.reefAng + second * 0.55f;
            }

            MapGenTimes.Mark("layout");
            // ---- height grid
            int res = (int)Math.Round(s.mapSize / s.cellSize) + 1;
            map.resolution = res;
            map.cellSize = s.cellSize;
            map.size = (res - 1) * s.cellSize;
            map.origin = -map.size * 0.5f;
            var h = new float[res * res];
            map.height = h;

            int n = res * res;
            ulong sb = MapHash.Hash(seabedSeed, MapStream.Seabed, 0), sb2 = MapHash.Hash(seabedSeed, MapStream.Seabed, 1);
            var seabed = new float[n];
            // PLAN_Perf step 6: the per-cell loops run by rows in parallel (each row writes only its own cells; the
            // result is the same to the bit). In the game's Mono they were 1.2–1.7 s each on the worker thread
            System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
            {
                float z = map.WorldZ(j) + seaZ;
                for (int i = 0; i < res; i++) seabed[j * res + i] = Seabed(s, sb, sb2, map.WorldX(i) + seaX, z);
            });

            MapGenTimes.Mark("seabed");
            // 1. land: every island stamps its land; the highest one owns the cell
            var owner = new int[n];
            var cliff = new float[n];
            for (int k = 0; k < n; k++) { h[k] = float.MinValue; owner[k] = -1; }
            for (int idx = 0; idx < map.islands.Count; idx++)
            {
                var isl = map.islands[idx];
                isl.Prepare();
                if (!isl.HasLand) continue;
                float reach = isl.BoundRadius + 3f * s.cellSize;
                Box(map, isl, reach, out int i0, out int i1, out int j0, out int j1);
                int own = idx;
                System.Threading.Tasks.Parallel.For(j0, j1 + 1, SailingGame.MapGen.MapThreads.Options, j =>
                {
                    float z = map.WorldZ(j);
                    for (int i = i0; i <= i1; i++)
                    {
                        int k = j * res + i;
                        float v = isl.LandMask(map.WorldX(i), z, out float cf);
                        if (v > h[k]) { h[k] = v; owner[k] = own; cliff[k] = cf; }
                    }
                });
            }

            MapGenTimes.Mark("land stamp");
            // v16: a mainland's far shore is the map's edge: the edge is water, the ground slopes down to it
            if (mainland)
                for (int j = 0; j < res; j++)
                    for (int i = 0; i < res; i++)
                        if ((i < 2 || j < 2 || i >= res - 2 || j >= res - 2) && h[j * res + i] >= 0f) h[j * res + i] = -1f;
            // v16: what the waves build — sand necks to the islets close by, bars across the mouths of the bays
            var soft = new bool[n];
            if (Environment.GetEnvironmentVariable("NO_BARS") != "1") WaveBars(map, h, owner, cliff, soft, useed);

            MapGenTimes.Mark("wave bars");
            // 1a. no specks: a piece of land smaller than minIslandArea becomes sea (atoll islets, skerry stacks, lobe tips)
            RemoveSmallLand(h, res, s.cellSize, s.minIslandArea);

            MapGenTimes.Mark("small land");
            // 1b. land height from the real distance inland (to the nearest water)
            void LandHeights()
            {
                var water = new bool[n];
                bool anyWater = false;
                for (int k = 0; k < n; k++) { water[k] = h[k] < 0f; anyWater |= water[k]; }
                var inland = new float[n];
                var nearW = new int[n];
                if (anyWater) DistanceField.Compute(water, res, inland, nearW);
                var inlandMax = new float[map.islands.Count];
                for (int k = 0; k < n; k++)
                    if (h[k] >= 0f && owner[k] >= 0) inlandMax[owner[k]] = Math.Max(inlandMax[owner[k]], inland[k] * s.cellSize);
                System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
                {
                    float z = map.WorldZ(j);
                    for (int i = 0; i < res; i++)
                    {
                        int k = j * res + i;
                        if (h[k] < 0f || owner[k] < 0) continue;
                        // distance to the water's edge, not to the center of the first water cell
                        float d = Math.Max(0f, (inland[k] - 0.5f) * s.cellSize);
                        // a wave-built bar is a low bank of sand whatever island it joins
                        if (soft[k]) h[k] = 0.35f + Math.Min(1.1f, d * 0.07f);
                        else h[k] = map.islands[owner[k]].LandHeight(map.WorldX(i), z, d, inlandMax[owner[k]], cliff[k]);
                    }
                });
            }
            LandHeights();

            // 1c. v16: the largest streams reach the sea in a drowned valley (a ria); the land is shaped again round it
            var ria = new bool[n];
            var riaS = new float[n];
            var riaW = new float[n];
            var mouths = Environment.GetEnvironmentVariable("NO_RIAS") == "1" ? new List<Mouth>()
                       : CarveRias(map, h, owner, cliff, soft, ria, riaS, riaW, useed);
            if (mouths.Count > 0) LandHeights();
            map.rias = mouths.Count;

            MapGenTimes.Mark("land height");
            // 2. coast = land cells touching water; distance from every cell to the nearest coast cell
            var coast = new bool[n];
            bool anyCoast = false;
            for (int j = 0; j < res; j++)
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    if (h[k] < 0f) continue;
                    bool c = (i > 0 && h[k - 1] < 0f) || (i < res - 1 && h[k + 1] < 0f) ||
                             (j > 0 && h[k - res] < 0f) || (j < res - 1 && h[k + res] < 0f);
                    coast[k] = c;
                    anyCoast |= c;
                }
            var dist = new float[n];
            var nearest = new int[n];
            if (anyCoast) DistanceField.Compute(coast, res, dist, nearest);

            MapGenTimes.Mark("coast field");
            // 3. sea floor off the nearest coast. The shelf parameters come from the nearest coast cell (its island,
            //    its beach/cliff type) and are then blurred: off a convex coast the "nearest point" regions are
            //    wedges, so unblurred parameters would draw rays out to sea. The distance gets a little noise so
            //    shelves are not perfect rings around small islands.
            //    A fringing reef (if the island has one) runs along its beaches at reefDist; its parameters are blurred
            //    the same way, weighted by "this coast has a reef" (reefP), and it is broken by passes.
            var shW = new float[n]; var shD = new float[n]; var shDrop = new float[n]; var shCurve = new float[n];
            var reefP = new float[n]; var reefD = new float[n]; var reefW = new float[n]; var reefC = new float[n];
            for (int k = 0; k < n; k++)
            {
                int c = anyCoast ? nearest[k] : -1;
                if (c < 0) { shW[k] = 100f; shD[k] = 8f; shDrop[k] = 0.2f; shCurve[k] = 1f; continue; }
                var isl = map.islands[owner[c]];
                isl.Shelf(cliff[c], out shW[k], out shD[k], out shDrop[k], out shCurve[k]);
                if (isl.reefCrest > 0f && isl.type != IslandArchetype.Atoll)
                {
                    float p = 1f - MapMath.Smoothstep(0.3f, 0.6f, cliff[c]);   // reefs grow off beaches, not under cliffs
                    p *= isl.ReefArc((float)Math.Atan2(map.WorldZ(c / res) - isl.z, map.WorldX(c % res) - isl.x));   // only along arcs
                    reefP[k] = p; reefD[k] = isl.reefDist * p; reefW[k] = isl.reefWidth * p; reefC[k] = isl.reefCrest * p;
                }
            }
            int blurR = Math.Max(2, (int)(150f / s.cellSize));
            for (int it = 0; it < 2; it++)
            {
                var fields = new[] { shW, shD, shDrop, shCurve, reefP, reefD, reefW, reefC };
                System.Threading.Tasks.Parallel.For(0, fields.Length, SailingGame.MapGen.MapThreads.Options, q => BoxBlur(fields[q], res, blurR));
            }
            MapGenTimes.Mark("shelf blur");
            var reef = new bool[n];
            var seaRock = new float[n];
            var seaSand = new bool[n];
            ulong sGap = MapHash.Hash(useed, MapStream.Reef, 0);
            ulong sd = MapHash.Hash(useed, MapStream.Seabed, 2);
            for (int j = 0; j < res; j++)
            {
                float z = map.WorldZ(j);
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    if (h[k] >= 0f) continue;
                    if (!anyCoast || nearest[k] < 0) { h[k] = seabed[k]; continue; }
                    float o = dist[k] * s.cellSize;
                    o *= 1f + 0.35f * Noise2D.Fbm(sd, map.WorldX(i) / 420f, z / 420f, 3) * MapMath.Saturate(o / 60f);
                    float f = Island.SeaFloor(o, shW[k], shD[k], shDrop[k], shCurve[k]);
                    {
                        // rocky sea floor off cliffs and skerries (blurred below: nearest-coast regions are wedges)
                        int c = nearest[k];
                        var ci = map.islands[owner[c]];
                        if (ci.type == IslandArchetype.Skerries) seaRock[k] = 1f - MapMath.Smoothstep(20f, 110f, o);
                        else seaRock[k] = cliff[c] * (1f - MapMath.Smoothstep(25f, 140f, o));
                    }
                    f = Math.Max(seabed[k], f);
                    if (reefP[k] > 0.5f)
                    {
                        float rd = reefD[k] / reefP[k], rw = reefW[k] / reefP[k], rc = reefC[k] / reefP[k];
                        float t = Math.Abs(o - rd) / rw;
                        if (t < 2f)
                        {
                            float x = map.WorldX(i);
                            float gap = MapMath.Smoothstep(0.12f, 0.32f, Noise2D.Fbm(sGap, x / 160f, z / 160f, 2));   // passes
                            // v16: a pass in the reef off every river mouth (fresh water and silt kill the coral)
                            foreach (var mo in mouths)
                            {
                                float ax = x - mo.x, az = z - mo.z, along = ax * mo.dx + az * mo.dz;
                                if (along < -30f || along > 700f) continue;
                                float lat = Math.Abs(-ax * mo.dz + az * mo.dx);
                                gap = Math.Max(gap, 1f - MapMath.Smoothstep(mo.pass * 0.7f, mo.pass * 1.4f, lat));
                            }
                            float rh = -rc - t * t * 3f - gap * 12f;
                            if (rh > f) { f = rh; if (t < 1f && rh > -3f) reef[k] = true; }
                        }
                    }
                    h[k] = Math.Min(-0.05f, f);
                }
            }

            MapGenTimes.Mark("sea floor");
            int rockBlur = Math.Max(2, (int)(45f / s.cellSize));
            BoxBlur(seaRock, res, rockBlur); BoxBlur(seaRock, res, rockBlur);

            MapGenTimes.Mark("rock blur");
            // 3b. channels cut through islands (v6): dredged to their depth along the whole cut and out across the shelf
            var noCoral = new bool[n];
            foreach (var isl in map.islands)
            {
                if (!isl.HasChannel) continue;
                Box(map, isl, isl.BoundRadius + 300f, out int i0, out int i1, out int j0, out int j1);
                System.Threading.Tasks.Parallel.For(j0, j1 + 1, SailingGame.MapGen.MapThreads.Options, j =>
                {
                    float z = map.WorldZ(j);
                    for (int i = i0; i <= i1; i++)
                    {
                        int k = j * res + i;
                        if (h[k] >= 0f) continue;
                        float bed = isl.ChannelBed(map.WorldX(i), z);
                        if (bed >= 0f) continue;
                        noCoral[k] = true;
                        if (bed < h[k]) { h[k] = bed; reef[k] = false; }
                    }
                });
            }

            // 3c. v16: the rias' floor — mud, deepest in the middle of the mouth (≈ 7 m: a frigate's water, not a ship
            //     of the line's), shoaling to the head; off each mouth a fan of sand with the stream's groove through it
            var seaMud = new bool[n];
            if (mouths.Count > 0)
            {
                for (int k = 0; k < n; k++)
                {
                    if (!ria[k] || h[k] >= 0f) continue;
                    float across = MapMath.Saturate((dist[k] - 0.5f) / Math.Max(1f, 0.6f * riaW[k]));
                    float bed = -(1f + (1.2f + 5f * (1f - riaS[k])) * across);
                    if (bed < h[k]) h[k] = bed;
                    reef[k] = false; noCoral[k] = true; seaMud[k] = true; seaRock[k] = 0f;
                }
                foreach (var mo in mouths)
                {
                    float rf = mo.pass * 3.2f;
                    int i0 = Math.Max(0, (int)((mo.x - rf - map.origin) / s.cellSize)), i1 = Math.Min(res - 1, (int)((mo.x + rf - map.origin) / s.cellSize) + 1);
                    int j0 = Math.Max(0, (int)((mo.z - rf - map.origin) / s.cellSize)), j1 = Math.Min(res - 1, (int)((mo.z + rf - map.origin) / s.cellSize) + 1);
                    for (int j = j0; j <= j1; j++)
                        for (int i = i0; i <= i1; i++)
                        {
                            int k = j * res + i;
                            if (h[k] >= 0f || ria[k]) continue;
                            float ax = map.WorldX(i) - mo.x, az = map.WorldZ(j) - mo.z;
                            float d = (float)Math.Sqrt(ax * ax + az * az);
                            if (d > rf) continue;
                            float along = ax * mo.dx + az * mo.dz, lat = Math.Abs(-ax * mo.dz + az * mo.dx);
                            float fan = -(1.3f + 6f * (float)Math.Pow(d / rf, 1.3f));
                            // the groove: the stream's bed runs on across the fan
                            float groove = along > 0f ? 1f - MapMath.Smoothstep(mo.pass * 0.25f, mo.pass * 0.6f, lat) : 0f;
                            fan = MapMath.Lerp(fan, Math.Min(fan, -6.5f), groove);
                            if (fan > h[k]) { h[k] = fan; seaSand[k] = true; reef[k] = false; }
                            else if (groove > 0.5f && h[k] > -6.5f) { h[k] = MapMath.Lerp(h[k], -6.5f, groove); reef[k] = false; }
                            if (groove > 0.3f) noCoral[k] = true;
                        }
                }
            }

            // 4. underwater features: sandbanks, hidden rocks, atoll rims and lagoons
            float deepest = s.seabedDepth + s.seabedVariation;
            foreach (var isl in map.islands)
            {
                if (!isl.HasSubmerged) continue;
                bool atoll = isl.type == IslandArchetype.Atoll;
                Box(map, isl, isl.SubmergedReach(deepest), out int i0, out int i1, out int j0, out int j1);
                System.Threading.Tasks.Parallel.For(j0, j1 + 1, SailingGame.MapGen.MapThreads.Options, j =>
                {
                    float z = map.WorldZ(j);
                    for (int i = i0; i <= i1; i++)
                    {
                        int k = j * res + i;
                        if (h[k] >= 0f) continue;
                        float v = Math.Min(-0.3f, isl.Submerged(map.WorldX(i), z));
                        if (v <= h[k]) continue;
                        h[k] = v;
                        if (atoll && v > -2f) reef[k] = true;
                        if (isl.passBank && v > isl.peak - 4f) noCoral[k] = true;   // keep the frigate pass clean
                        // sea-floor type only where this feature shapes the floor (its top and upper slopes)
                        if ((isl.type == IslandArchetype.Sandbank || atoll) && v > isl.peak - 10f) seaSand[k] = true;
                        if (isl.type == IslandArchetype.Skerries && v > isl.peak - 8f) seaRock[k] = 1f;   // hidden rock
                    }
                });
            }

            MapGenTimes.Mark("channels+features");
            // 5. corals on shallow ground (lagoons, banks, shelves), in clustered fields; every ship grounds on them.
            //    Two kinds, by area: scattered heads (spots) and curved walls (the zero line of a slow noise, broken
            //    into segments) — user 2026-12-09: "too many round corals, make some like a curved wall".
            if (theme.coral > 0f)
            {
                ulong sMask = MapHash.Hash(useed, MapStream.Reef, 1), sHead = MapHash.Hash(useed, MapStream.Reef, 2);
                ulong sKind = MapHash.Hash(useed, MapStream.Reef, 3), sWall = MapHash.Hash(useed, MapStream.Reef, 4);
                ulong sSeg = MapHash.Hash(useed, MapStream.Reef, 5);
                for (int j = 0; j < res; j++)
                {
                    float z = map.WorldZ(j);
                    for (int i = 0; i < res; i++)
                    {
                        int k = j * res + i;
                        if (h[k] >= -1.2f || h[k] < -14f || noCoral[k]) continue;
                        float x = map.WorldX(i);
                        float mask = MapMath.Smoothstep(0f, 0.3f, Noise2D.Fbm(sMask, x / 700f, z / 700f, 2) + theme.coral - 0.6f);
                        if (mask <= 0f) continue;
                        float kind = MapMath.Smoothstep(-0.1f, 0.1f, Noise2D.Fbm(sKind, x / 900f, z / 900f, 2));   // 0 heads … 1 walls
                        // heads: thresholded fBm spots, sparser than before
                        float head = MapMath.Smoothstep(0.45f, 0.65f, Noise2D.Fbm(sHead, x / 45f, z / 45f, 3)) * (1f - kind);
                        // walls: a band along the zero line of a slow, lightly warped noise, cut into segments
                        float wn = Noise2D.Fbm(sWall, x / 380f, z / 380f, 3);
                        float wall = (1f - MapMath.Smoothstep(0.018f, 0.042f, Math.Abs(wn)))
                                   * MapMath.Smoothstep(-0.05f, 0.12f, Noise2D.Fbm(sSeg, x / 220f, z / 220f, 2)) * kind;
                        head = Math.Max(head, wall) * mask;
                        if (head <= 0.02f) continue;
                        float target = -0.4f - 1.6f * (1f - head);
                        float nh = MapMath.Lerp(h[k], Math.Max(h[k], target), head);
                        h[k] = nh;
                        if (nh > -2.5f) reef[k] = true;
                    }
                }
            }

            MapGenTimes.Mark("corals");
            if (s.erosion)
                HydraulicErosion.Run(h, res, s.cellSize, s.erosionDroplets, MapHash.Hash(useed, MapStream.Erosion), s.erosionParams);

            MapGenTimes.Mark("erosion");
            // river valleys from the summits to the sea (v9, MECHANICS.md M19.8); NO_STREAM=1 leaves it out
            if (Environment.GetEnvironmentVariable("NO_STREAM") != "1") StreamErosion.Run(h, res, s.cellSize);

            MapGenTimes.Mark("streams");
            // sharp rock by geology: karst towers, basalt knife ridges, sandstone terraces, headland cliffs, stacks (v8)
            // NO_RELIEF=1 (environment) leaves it out: before/after slope measurements of a seed
            if (Environment.GetEnvironmentVariable("NO_RELIEF") != "1") RockRelief.Apply(map, h, owner, MapHash.Hash(useed, MapStream.Relief), soft);
            // v16: the gullies and terraces of the rock relief leave pits again: filled, so the streams run on
            {
                var fill = Drainage.Compute(h, res, StreamErosion.FillEps);
                foreach (int k in fill.order) if (fill.filled[k] > h[k]) h[k] = fill.filled[k];
            }

            MapGenTimes.Mark("relief");
            map.owner = owner;
            map.biome = MapBiomes.Classify(map, owner, anyCoast ? dist : null, reef, seaRock, seaSand, seaMud, MapHash.Hash(useed, MapStream.Biome));
            MapGenTimes.Mark("biomes");
            ScaleUp(map, s.worldScale, s.peakKnee, s.peakSoften);
            SmoothCoast(map.height, res);
            // v14 (PLAN_TerrainAAA 9.2, MECHANICS.md M19.24): scree fans at the foot of the walls; NO_TALUS=1 leaves it out
            if (Environment.GetEnvironmentVariable("NO_TALUS") != "1") Talus.Apply(map, MapHash.Hash(useed, MapStream.Relief, 7));
            // v18 (GitHub #76, MECHANICS.md M19.30): no needles — a single cell standing over all eight neighbours by more
            // than half a cell (the shape functions sampled on the 16 m grid, a distance field's isolated maxima on thin
            // land) is cut down to that; ridges and wide tops keep their height. NO_DESPIKE=1 leaves it out
            if (Environment.GetEnvironmentVariable("NO_DESPIKE") != "1") Despike(map.height, res, map.cellSize);
            // v16: how near the islands the battle starts differs from map to map: close under the land (≈ 350 m of
            // open water), as before (≈ 560 m) or out at sea (≈ 800 m)
            if (starts)
            {
                float sr = startRoll / 65535f;
                map.startNear = sr < 0.3f ? 90f : sr < 0.75f ? MapData.StartNearIslands : 540f;
            }
            if (starts) map.FindStarts(s.startSeparation, s.startOpenRadius, s.startMinDepth, MapHash.Hash(useed, MapStream.Layout, 99));

            MapGenTimes.Mark("scale+coast+starts");
            map.generationSeconds = (float)timer.Elapsed.TotalSeconds;
            return map;
        }

        static float Sq(float x) => x * x;

        /// <summary>A river mouth (v16): where a ria opens to the sea, which way it faces, and half the width of the pass it
        /// keeps open in a reef and of the groove across its fan. Generator units.</summary>
        struct Mouth { public float x, z, dx, dz, pass; }

        /// <summary>
        /// v16 (MECHANICS.md M19.27): what the waves build of sand. The "closing" of the land (grow it by r cells, shrink
        /// it back) is the water the swell cannot reach freely: the gaps to close islets and the insides of bays.
        /// Round 1 (r = 5 cells): such water between a large piece of land and an islet (20 cells or more, at most 40 %
        /// of the large piece) becomes a sand neck (a tombolo), 45 % of the time.
        /// Round 2 (r = 10): a bay at least 5 cells deep gets a bar across its mouth, more often in the lee — with an
        /// inlet at its down-swell end (70 %) or closed into a lagoon. Channels and caldera breaches stay open. The new
        /// cells are land of the nearest island, marked soft: a low bank of sand, no cliffs on it.
        /// </summary>
        static void WaveBars(MapData map, float[] h, int[] owner, float[] cliff, bool[] soft, ulong useed)
        {
            int res = map.resolution, n = res * res;
            float cell = map.cellSize;
            var cut = new bool[n];
            foreach (var isl in map.islands)
            {
                if (!isl.HasChannel && isl.calderaR <= 0f) continue;
                Box(map, isl, isl.BoundRadius + 60f, out int i0, out int i1, out int j0, out int j1);
                System.Threading.Tasks.Parallel.For(j0, j1 + 1, SailingGame.MapGen.MapThreads.Options, j =>
                {
                    for (int i = i0; i <= i1; i++)
                        if (h[j * res + i] < 0f && isl.CutWater(map.WorldX(i), map.WorldZ(j), 5f * cell)) cut[j * res + i] = true;
                });
            }
            float wx = (float)Math.Cos(map.windAng), wz = (float)Math.Sin(map.windAng);
            var land = new bool[n]; var grown = new bool[n]; var open = new bool[n];
            var dLand = new float[n]; var nearL = new int[n]; var dOut = new float[n]; var dOpen = new float[n];
            var scratch = new int[n];
            var label = new int[n];
            var comp = new int[n];
            var stack = new Stack<int>();
            var cells = new List<int>();
            for (int round = 0; round < 2; round++)
            {
                float r = round == 0 ? 5f : 10f;
                bool anyLand = false;
                for (int k = 0; k < n; k++) { land[k] = h[k] >= 0f; anyLand |= land[k]; label[k] = 0; comp[k] = 0; }
                if (!anyLand) return;
                // pieces of land, by size
                var pieceSize = new List<int> { 0 };
                for (int start = 0; start < n; start++)
                {
                    if (!land[start] || label[start] != 0) continue;
                    int id = pieceSize.Count, cnt = 0;
                    stack.Push(start); label[start] = id;
                    while (stack.Count > 0)
                    {
                        int k = stack.Pop(); cnt++;
                        int i = k % res, j = k / res;
                        if (i > 0 && land[k - 1] && label[k - 1] == 0) { label[k - 1] = id; stack.Push(k - 1); }
                        if (i < res - 1 && land[k + 1] && label[k + 1] == 0) { label[k + 1] = id; stack.Push(k + 1); }
                        if (j > 0 && land[k - res] && label[k - res] == 0) { label[k - res] = id; stack.Push(k - res); }
                        if (j < res - 1 && land[k + res] && label[k + res] == 0) { label[k + res] = id; stack.Push(k + res); }
                    }
                    pieceSize.Add(cnt);
                }
                DistanceField.Compute(land, res, dLand, nearL);
                bool anyOut = false;
                for (int k = 0; k < n; k++) { grown[k] = dLand[k] > r; anyOut |= grown[k]; }   // "grown" = outside the grown land
                if (!anyOut) return;
                DistanceField.Compute(grown, res, dOut, scratch);
                bool anyOpen = false;
                for (int k = 0; k < n; k++) { open[k] = !land[k] && (dOut[k] <= r || cut[k]); anyOpen |= open[k]; }
                if (!anyOpen) return;
                DistanceField.Compute(open, res, dOpen, scratch);

                for (int start = 0; start < n; start++)
                {
                    if (land[start] || open[start] || comp[start] != 0) continue;
                    // one piece of sheltered water
                    cells.Clear();
                    stack.Push(start); comp[start] = 1;
                    float maxD = 0f, sx = 0f, sz = 0f, mx = 0f, mz = 0f;
                    int mouthCells = 0, pieceA = 0, pieceB = 0;
                    while (stack.Count > 0)
                    {
                        int k = stack.Pop();
                        cells.Add(k);
                        int i = k % res, j = k / res;
                        maxD = Math.Max(maxD, dOpen[k]);
                        sx += i; sz += j;
                        if (dOpen[k] <= 1.5f) { mx += i; mz += j; mouthCells++; }
                        for (int o = 0; o < 4; o++)
                        {
                            if ((o == 0 && i == 0) || (o == 1 && i == res - 1) || (o == 2 && j == 0) || (o == 3 && j == res - 1)) continue;
                            int q = o == 0 ? k - 1 : o == 1 ? k + 1 : o == 2 ? k - res : k + res;
                            if (land[q])
                            {
                                int id = label[q];
                                if (pieceA == 0 || id == pieceA) pieceA = id;
                                else if (pieceB == 0 || id == pieceB) pieceB = id;
                            }
                            else if (!open[q] && comp[q] == 0) { comp[q] = 1; stack.Push(q); }
                        }
                    }
                    if (mouthCells == 0 || pieceA == 0) continue;   // a lake
                    ulong hsh = MapHash.Hash(useed, 0xBA25UL + (ulong)round, (ulong)start);
                    float roll = (hsh & 0xFFFF) / 65535f, roll2 = ((hsh >> 16) & 0xFFFF) / 65535f;
                    if (round == 0)
                    {
                        // a neck to an islet: two pieces, the smaller a real islet and much the smaller
                        if (pieceB == 0) continue;
                        int small = Math.Min(pieceSize[pieceA], pieceSize[pieceB]), big = Math.Max(pieceSize[pieceA], pieceSize[pieceB]);
                        if (small < 20 || small > big * 0.4f || roll > 0.45f) continue;
                        foreach (int k in cells) Sand(k);
                        map.necks++;
                        continue;
                    }
                    if (pieceB != 0 || cells.Count < 150 || maxD < 5f) continue;
                    // which way the bay opens, against the swell: + in the lee
                    float cx = sx / cells.Count, cz = sz / cells.Count;
                    float ox = mx / mouthCells - cx, oz = mz / mouthCells - cz, ol = (float)Math.Sqrt(ox * ox + oz * oz);
                    float lee = ol > 0.5f ? -(ox * wx + oz * wz) / ol : 0f;
                    if (roll > 0.32f + 0.22f * lee) continue;
                    // the inlet: at the bar's down-swell end
                    int gap = -1; float gapBest = float.MinValue;
                    foreach (int k in cells)
                    {
                        if (dOpen[k] > 3.2f) continue;
                        float proj = -((k % res) * wx + (k / res) * wz);
                        if (proj > gapBest) { gapBest = proj; gap = k; }
                    }
                    map.bars++;
                    bool inlet = roll2 < 0.7f;
                    float gapR = 4f + 3f * roll2;
                    foreach (int k in cells)
                    {
                        if (dOpen[k] > 3.2f) continue;
                        if (inlet && Sq(k % res - gap % res) + Sq(k / res - gap / res) < gapR * gapR) continue;
                        Sand(k);
                    }
                }
            }

            void Sand(int k)
            {
                int near = nearL[k];
                if (near < 0 || owner[near] < 0) return;
                int i = k % res, j = k / res;
                if (i < 2 || j < 2 || i >= res - 2 || j >= res - 2) return;
                h[k] = 0.5f; owner[k] = owner[near]; cliff[k] = 0f; soft[k] = true;
            }
        }

        /// <summary>
        /// v16 (MECHANICS.md M19.27): drowned river valleys. The water of the land is routed to the sea (Drainage); the
        /// largest outlets of each rocky island — a catchment of at least 260 cells and 1.5 % of the island, up to three
        /// on a large island, 45 cells apart, 65 % of them — become rias: the sea runs up the trunk valley for
        /// 0.8·√cells (12…42 cells), 0.1·√cells wide at the mouth (2.2…5 cells each side), narrowing to the head. Its
        /// banks are beaches. Returns the mouths (for the reef passes and the fans).
        /// </summary>
        static List<Mouth> CarveRias(MapData map, float[] h, int[] owner, float[] cliff, bool[] soft, bool[] ria, float[] riaS,
                                     float[] riaW, ulong useed)
        {
            int res = map.resolution, n = res * res;
            float cell = map.cellSize;
            var mouths = new List<Mouth>();
            var dr = Drainage.Compute(h, res, StreamErosion.FillEps);
            if (dr.order.Length == 0) return mouths;
            // the open sea: water joined to the map's edge (not a lake)
            var sea = new bool[n];
            var stack = new Stack<int>();
            for (int q = 0; q < res; q++)
                foreach (int k in new[] { q, (res - 1) * res + q, q * res, q * res + res - 1 })
                    if (h[k] < 0f && !sea[k]) { sea[k] = true; stack.Push(k); }
            while (stack.Count > 0)
            {
                int k = stack.Pop();
                int i = k % res, j = k / res;
                if (i > 0 && h[k - 1] < 0f && !sea[k - 1]) { sea[k - 1] = true; stack.Push(k - 1); }
                if (i < res - 1 && h[k + 1] < 0f && !sea[k + 1]) { sea[k + 1] = true; stack.Push(k + 1); }
                if (j > 0 && h[k - res] < 0f && !sea[k - res]) { sea[k - res] = true; stack.Push(k - res); }
                if (j < res - 1 && h[k + res] < 0f && !sea[k + res]) { sea[k + res] = true; stack.Push(k + res); }
            }
            var landOf = new int[map.islands.Count];
            var riasOf = new int[map.islands.Count];
            foreach (int k in dr.order) if (owner[k] >= 0) landOf[owner[k]]++;
            var cand = new List<int>();
            foreach (int k in dr.order)
            {
                int r = dr.rcv[k];
                if (r < 0 || h[r] >= 0f || !sea[r] || soft[k] || owner[k] < 0 || dr.area[k] < 260f) continue;
                var t = map.islands[owner[k]].type;
                if (t != IslandArchetype.Mountain && t != IslandArchetype.Ridge && t != IslandArchetype.Crescent
                    && t != IslandArchetype.Hills && t != IslandArchetype.Mainland) continue;
                cand.Add(k);
            }
            cand.Sort((p, q) => dr.area[q] != dr.area[p] ? dr.area[q].CompareTo(dr.area[p]) : p.CompareTo(q));
            int[] off = { -1, 1, -res, res, -res - 1, -res + 1, res - 1, res + 1 };
            var taken = new List<int>();
            var path = new List<int>();
            for (int k = 0; k < n; k++) riaS[k] = 1f;
            foreach (int k0 in cand)
            {
                int o = owner[k0];
                var isl = map.islands[o];
                float a0 = dr.area[k0];
                int most = 1 + (landOf[o] > 12000 ? 1 : 0) + (landOf[o] > 30000 ? 1 : 0) + (isl.type == IslandArchetype.Mainland ? 1 : 0);
                // v17: a drowned coast has three more, closer together, from smaller valleys, and they run further in
                float dro = isl.drowned ? 1f : 0f;
                most += isl.drowned ? 3 : 0;
                if (riasOf[o] >= most || a0 < (0.015f - 0.009f * dro) * landOf[o]) continue;
                int r0 = dr.rcv[k0];
                if (isl.CutWater(map.WorldX(r0 % res), map.WorldZ(r0 / res), 40f)) continue;
                bool close = false;
                foreach (int tk in taken)
                    if (Sq(tk % res - k0 % res) + Sq(tk / res - k0 / res) < (45f - 19f * dro) * (45f - 19f * dro)) { close = true; break; }
                if (close) continue;
                if ((MapHash.Hash(useed, 0x21A5UL, (ulong)k0) & 0xFFFF) / 65535f > 0.65f + 0.3f * dro) continue;
                // up the trunk: the donor with the most water, while it still carries a quarter of the mouth's
                float len = Math.Max(12f, Math.Min(42f + 18f * dro, (0.8f + 0.5f * dro) * (float)Math.Sqrt(a0)));
                path.Clear();
                int cur = k0;
                while (path.Count < len)
                {
                    path.Add(cur);
                    int best = -1; float bestA = 0.25f * a0;
                    for (int q = 0; q < 8; q++)
                    {
                        int nb = cur + off[q];
                        if (nb < 0 || nb >= n || dr.rcv[nb] != cur) continue;
                        if (dr.area[nb] > bestA) { bestA = dr.area[nb]; best = nb; }
                    }
                    if (best < 0) break;
                    cur = best;
                }
                if (path.Count < 8) continue;
                float w0 = Math.Max(2.2f, Math.Min(5f, 0.1f * (float)Math.Sqrt(a0)));
                ulong sW = MapHash.Hash(useed, 0x21A6UL, (ulong)k0);
                for (int q = 0; q < path.Count; q++)
                {
                    float sfr = q / (float)path.Count;
                    float w = w0 * (float)Math.Pow(1f - sfr, 0.75f) * (1f + 0.3f * Noise2D.Fbm(sW, q * 0.22f, 0.4f, 2));
                    w = Math.Max(w, 0.8f);
                    int ci = path[q] % res, cj = path[q] / res, rad = (int)Math.Ceiling(w);
                    for (int dj = -rad; dj <= rad; dj++)
                        for (int di = -rad; di <= rad; di++)
                        {
                            int i = ci + di, j = cj + dj;
                            if (i < 2 || j < 2 || i >= res - 2 || j >= res - 2 || di * di + dj * dj > w * w) continue;
                            int k = j * res + i;
                            if (h[k] >= 0f) h[k] = -1f;
                            ria[k] = true;
                            if (sfr < riaS[k]) { riaS[k] = sfr; riaW[k] = w; }
                        }
                }
                // the mouth: where the stream met the sea, facing down the valley
                int up = path[Math.Min(6, path.Count - 1)];
                float ddx = (k0 % res) - (up % res), ddz = (k0 / res) - (up / res), dl = (float)Math.Sqrt(ddx * ddx + ddz * ddz);
                if (dl < 0.5f) { ddx = (r0 % res) - (k0 % res); ddz = (r0 / res) - (k0 / res); dl = (float)Math.Sqrt(ddx * ddx + ddz * ddz); }
                mouths.Add(new Mouth { x = map.WorldX(r0 % res), z = map.WorldZ(r0 / res), dx = ddx / dl, dz = ddz / dl, pass = Math.Max(30f, w0 * cell * 1.6f) });
                taken.Add(k0);
                riasOf[o]++;
            }
            if (mouths.Count == 0) return mouths;
            // the banks of a ria are beaches and mud, not cliffs
            var toRia = new float[n];
            DistanceField.Compute(ria, res, toRia, new int[n]);
            for (int k = 0; k < n; k++)
                if (h[k] >= 0f && toRia[k] < 6f) cliff[k] *= MapMath.Smoothstep(1.5f, 6f, toRia[k]);
            return mouths;
        }

        /// <summary>
        /// v11 (2026-12-09, the user: "still a staircase, smaller"): the waterline is where the bilinear heights cross
        /// 0. A land cell 0.05…50 m high next to a water cell several metres deep (or the other way round) puts that
        /// crossing right at one of the cells, so the shore (and the surf, and grounding) followed the 16 m grid in steps —
        /// worst along the channels (steep banks) and on the flat sediment beaches the erosion leaves at 0.05 m. Here a
        /// smooth field — the signed distance to the shore (cells, + on land), blurred twice over 3×3 — says where the
        /// shore runs between cells, and each land/water pair gets heights that cross 0 there: the water cell deepens
        /// (to −25 m at most), or where it is already deeper than that needs, the land cell rises (by 6 m at most); two rounds.
        /// </summary>
        const int CoastRounds = 2;
        /// <summary>Highest a land cell may stand over the highest of its eight neighbours, × the cell (v18, #76): 0.5 =
        /// ≈ 8 m on the 16.2 m grid, a summit ≈ 27° on every side. A needle above that is cut to it.</summary>
        public const float SpikeRise = 0.5f;

        /// <summary>
        /// v18 (GitHub #76, the user: "sharp peaks on the terrain, with rocks standing on them"): single-cell needles
        /// cut down. A land cell more than <see cref="SpikeRise"/> × cell above all eight neighbours is set to the highest
        /// neighbour + that. Only lowers, never below a neighbour, so a ridge (a neighbour along it as high), a wide top
        /// or a wall keeps its shape and the coast stays where it is. Reads a copy: one cell's cut does not move another's.
        /// </summary>
        public static int Despike(float[] h, int res, float cell)
        {
            float rise = SpikeRise * cell;
            var src = (float[])h.Clone();
            int cut = 0;
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    float v = src[k];
                    if (v <= 1f) continue;
                    float mx = Math.Max(Math.Max(Math.Max(src[k - 1], src[k + 1]), Math.Max(src[k - res], src[k + res])),
                                        Math.Max(Math.Max(src[k - res - 1], src[k - res + 1]), Math.Max(src[k + res - 1], src[k + res + 1])));
                    if (v - mx > rise) { h[k] = mx + rise; cut++; }
                }
            return cut;
        }

        const float CoastMaxDeepen = -25f, CoastMaxRaise = 6f;   // m
        const float CoastFlatDeep = -0.3f;   // m: the deepest a waterline flat gets from the field (v15)

        static void SmoothCoast(float[] h, int res)
        {
            int n = res * res;
            var water = new bool[n];
            var land = new bool[n];
            bool anyW = false, anyL = false;
            for (int k = 0; k < n; k++) { water[k] = h[k] <= 0f; land[k] = !water[k]; anyW |= water[k]; anyL |= land[k]; }
            if (!anyW || !anyL) return;
            var toWater = new float[n]; var toLand = new float[n];
            DistanceField.Compute(water, res, toWater, new int[n]);
            DistanceField.Compute(land, res, toLand, new int[n]);
            var field = new float[n];
            for (int k = 0; k < n; k++) field[k] = land[k] ? toWater[k] - 0.5f : 0.5f - toLand[k];
            for (int pass = 0; pass < 2; pass++) BoxBlur(field, res, 1);
            // cells at the waterline itself (0, or the ±0.05 m floors of the erosion and the sea floor) put the crossing
            // exactly on the grid point: give them a height from the field (≈ 1 m a cell on land, 1.5 m at sea)
            // v15 (2026-12-10, the user's photo: "dirty" water round a sandy islet): at sea no deeper than CoastFlatDeep.
            // A flat bank the erosion left at ≈ 0 m went down 1.5 m a cell away from the shore (−4.5 m six cells out)
            // and jumped back up to the bank (−0.1 m) where the bank was deeper than 0.1 m: a trench round the island
            // with stepped walls along the 16 m grid
            for (int k = 0; k < n; k++)
                if (Math.Abs(h[k]) < 0.1f)
                    h[k] = field[k] > 0f ? Math.Max(0.06f, field[k]) : Math.Min(-0.06f, Math.Max(CoastFlatDeep, 1.5f * field[k]));
            int[] off = { -1, 1, -res, res };
            var wantW = new float[n]; var cntW = new int[n];
            var wantL = new float[n]; var cntL = new int[n];
            // twice: a cell moved for one neighbour shifts the crossing toward its others
            for (int round = 0; round < CoastRounds; round++)
            {
                System.Array.Clear(wantW, 0, n); System.Array.Clear(cntW, 0, n);
                System.Array.Clear(wantL, 0, n); System.Array.Clear(cntL, 0, n);
                for (int j = 1; j < res - 1; j++)
                    for (int i = 1; i < res - 1; i++)
                    {
                        int l = j * res + i;
                        if (h[l] <= 0f || field[l] <= 0f) continue;
                        foreach (int o in off)
                        {
                            int w = l + o;
                            if (h[w] > 0f || field[w] >= 0f) continue;
                            // the field crosses 0 at t = fl / (fl − fw) from the land cell: heights with the same t
                            float ratio = Math.Max(0.05f, Math.Min(20f, -field[w] / Math.Max(1e-3f, field[l])));   // = −hw / hl
                            wantW[w] += -h[l] * ratio; cntW[w]++;
                            wantL[l] += -h[w] / ratio; cntL[l]++;
                        }
                    }
                for (int k = 0; k < n; k++)
                {
                    if (cntW[k] > 0)
                    {
                        float want = Math.Max(CoastMaxDeepen, wantW[k] / cntW[k]);
                        if (want < h[k]) h[k] = Math.Min(-0.05f, want);
                    }
                    if (cntL[k] > 0)
                    {
                        float want = Math.Min(h[k] + CoastMaxRaise, wantL[k] / cntL[k]);
                        if (want > h[k]) h[k] = want;
                    }
                }
            }
        }

        /// <summary>
        /// v6: generator units → game meters. Distances ×k, land heights ×k, water depths unchanged (drafts).
        /// The grid keeps its cells (a cell is k times larger), so the map is the same picture, k times bigger.
        /// </summary>
        static void ScaleUp(MapData map, float k, float knee, float soften)
        {
            if (k <= 0f || k == 1f) return;
            map.cellSize *= k;
            map.size *= k;
            map.origin *= k;
            var h = map.height;
            for (int i = 0; i < h.Length; i++)
            {
                if (h[i] <= 0f) continue;
                float v = h[i] * k;
                h[i] = v > knee ? knee + (v - knee) * soften : v;   // high peaks rise slower: no Alps
            }
            foreach (var isl in map.islands)
            {
                isl.x *= k; isl.z *= k; isl.radius *= k; isl.extent *= k;
                isl.calderaR *= k; isl.breachHalfW *= k; isl.mainDepth *= k; isl.mainHalfLen *= k; isl.plainWidth *= k;
            }
        }

        static void Box(MapData map, Island isl, float reach, out int i0, out int i1, out int j0, out int j1)
        {
            int res = map.resolution;
            i0 = Math.Max(0, (int)((isl.x - reach - map.origin) / map.cellSize));
            i1 = Math.Min(res - 1, (int)((isl.x + reach - map.origin) / map.cellSize) + 1);
            j0 = Math.Max(0, (int)((isl.z - reach - map.origin) / map.cellSize));
            j1 = Math.Min(res - 1, (int)((isl.z + reach - map.origin) / map.cellSize) + 1);
        }

        /// <summary>Separable box blur (running sums, cost independent of the radius), radius in cells.</summary>
        /// <summary>Land pieces (4-connected cells with h ≥ 0) smaller than <paramref name="minArea"/> m² are sunk just under the water.</summary>
        static void RemoveSmallLand(float[] h, int res, float cell, float minArea)
        {
            int minCells = (int)Math.Ceiling(minArea / (cell * cell));
            if (minCells <= 1) return;
            var seen = new bool[h.Length];
            var piece = new List<int>();
            var stack = new Stack<int>();
            for (int start = 0; start < h.Length; start++)
            {
                if (seen[start] || h[start] < 0f) continue;
                piece.Clear();
                stack.Push(start); seen[start] = true;
                while (stack.Count > 0)
                {
                    int k = stack.Pop();
                    piece.Add(k);
                    int i = k % res, j = k / res;
                    if (i > 0) Visit(k - 1); if (i < res - 1) Visit(k + 1);
                    if (j > 0) Visit(k - res); if (j < res - 1) Visit(k + res);
                }
                if (piece.Count < minCells) foreach (int k in piece) h[k] = -0.5f;   // the sea floor pass shapes it next
            }

            void Visit(int k)
            {
                if (seen[k] || h[k] < 0f) return;
                seen[k] = true;
                stack.Push(k);
            }
        }

        static void BoxBlur(float[] a, int res, int r)
        {
            var tmp = new float[a.Length];
            for (int pass = 0; pass < 2; pass++)
            {
                var src = pass == 0 ? a : tmp;
                var dst = pass == 0 ? tmp : a;
                int stride = pass == 0 ? 1 : res, lineStep = pass == 0 ? res : 1;
                for (int line = 0; line < res; line++)
                {
                    int b = line * lineStep;
                    double sum = 0; int cnt = 0;
                    for (int q = 0; q <= Math.Min(r, res - 1); q++) { sum += src[b + q * stride]; cnt++; }
                    for (int p = 0; p < res; p++)
                    {
                        dst[b + p * stride] = (float)(sum / cnt);
                        int add = p + r + 1, rem = p - r;
                        if (add < res) { sum += src[b + add * stride]; cnt++; }
                        if (rem >= 0) { sum -= src[b + rem * stride]; cnt--; }
                    }
                }
            }
        }

        static void SampleCandidate(MapStyle style, Unit u, Unit main, MapGenSettings s, ref MapRandom rng,
                                    float chainAngle, float chainOffset, float chainBend, out float x, out float z)
        {
            float half = s.mapSize * 0.5f - s.edgeMargin - u.Bound;
            if (half < 0f) half = 0f;

            if (style == MapStyle.Chain && rng.Chance(0.8f))
            {
                float t = rng.Range(-1f, 1f);
                float L = s.mapSize * 0.45f;
                float dx = (float)Math.Cos(chainAngle), dz = (float)Math.Sin(chainAngle);
                float side = chainOffset + chainBend * t * t * 700f;
                x = dx * t * L - dz * side + rng.Range(-150f, 150f);
                z = dz * t * L + dx * side + rng.Range(-150f, 150f);
                return;
            }
            if (style == MapStyle.MainIsland)
            {
                if (main == null && u.index == 0)
                {
                    float a = rng.Range(0f, 6.2831853f);
                    float r = s.clearZoneRadius > 0f ? s.clearZoneRadius + u.Bound + u.ShallowSkirt + rng.Range(50f, 700f)
                                                     : rng.Range(0f, 1600f);
                    x = (float)Math.Cos(a) * r; z = (float)Math.Sin(a) * r;
                    return;
                }
                if (main != null && rng.Chance(0.7f))
                {
                    float a = rng.Range(0f, 6.2831853f);
                    float r = main.Bound + u.Bound + s.minChannel + rng.Range(0f, 800f);   // v7: was 1000 (map −20%), v6: 1300
                    x = main.x + (float)Math.Cos(a) * r; z = main.z + (float)Math.Sin(a) * r;
                    return;
                }
            }
            x = rng.Range(-half, half);
            z = rng.Range(-half, half);
        }

        static bool Fits(Unit u, float x, float z, List<Unit> placed, MapGenSettings s, float channel, List<Island> mains)
        {
            float edge = s.mapSize * 0.5f - s.edgeMargin - u.Bound;
            if (Math.Abs(x) > edge || Math.Abs(z) > edge) return false;
            // v16: clear of the mainland's deepest capes (its depth swings ± 45 %) by a channel
            foreach (var m in mains)
                if (m.MainlandInward(x, z) < m.mainDepth * 1.5f + u.Bound + channel) return false;
            if (s.clearZoneRadius > 0f)
            {
                float clear = s.clearZoneRadius + u.Bound + u.ShallowSkirt;
                if (x * x + z * z < clear * clear) return false;
            }
            foreach (var o in placed)
            {
                float min = o.Bound + u.Bound + channel;
                float dx = o.x - x, dz = o.z - z;
                if (dx * dx + dz * dz < min * min) return false;
            }
            return true;
        }
    }
}
