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

            // ---- what to place
            var units = new List<Unit>();
            int count = rng.Range(theme.islandMin, theme.islandMax + 1);
            if (s.islandCountMin > 0) count = rng.Range(s.islandCountMin, Math.Max(s.islandCountMin, s.islandCountMax) + 1);   // v7: fewer, bigger
            // every repeat of an archetype makes it less likely (user 2026-12-09: "all islands elongated" on one map);
            // atolls get rare after the first
            var weights = (float[])theme.archetypeWeights.Clone();
            // v7: with only 3–4 islands a slot is not spent on a skerry group (they come small)
            if (s.islandCountMin > 0) weights[(int)IslandArchetype.Skerries] = 0f;
            bool bigOne = map.style != MapStyle.MainIsland && rng.Chance(s.bigIslandChance);
            for (int k = 0; k < count; k++)
            {
                var u = new Unit { index = k };
                float sizeScale = s.islandSizeScale;
                if (k == 0 && (map.style == MapStyle.MainIsland || bigOne))
                {
                    u.type = theme.mainArchetypes[rng.Range(0, theme.mainArchetypes.Length)];
                    sizeScale = (map.style == MapStyle.MainIsland ? s.mainIslandScale : s.bigIslandScale) * s.islandSizeScale;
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
            bool mainFirst = map.style == MapStyle.MainIsland || bigOne;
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
                        SampleCandidate(map.style, u, main, s, ref rng, chainAngle, chainOffset, chainBend, out float cx, out float cz);
                        if (!Fits(u, cx, cz, placed, s, s.minChannel)) continue;
                        u.x = cx; u.z = cz; ok = true;
                    }
                }
                if (!ok) continue;   // map is full: drop it
                placed.Add(u);
                if (main == null && map.style == MapStyle.MainIsland && u.index == 0) main = u;
            }

            // ---- islands from units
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
                    if (!Fits(u, cx, cz, placed, s, 120f)) continue;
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
            var lands = map.islands.FindAll(i => i.HasLand && i.type != IslandArchetype.Skerries);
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
                    if (!Fits(u, cx, cz, placed, s, 120f)) continue;
                    u.x = cx; u.z = cz; bank.x = cx; bank.z = cz;
                    placed.Add(u);
                    map.islands.Add(bank);
                    break;
                }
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
            ulong sb = MapHash.Hash(useed, MapStream.Seabed, 0), sb2 = MapHash.Hash(useed, MapStream.Seabed, 1);
            var seabed = new float[n];
            // PLAN_Perf step 6: the per-cell loops run by rows in parallel (each row writes only its own cells; the
            // result is the same to the bit). In the game's Mono they were 1.2–1.7 s each on the worker thread
            System.Threading.Tasks.Parallel.For(0, res, j =>
            {
                float z = map.WorldZ(j);
                for (int i = 0; i < res; i++)
                {
                    float x = map.WorldX(i);
                    float depth = s.seabedDepth + s.seabedVariation * Noise2D.Fbm(sb, x / 1800f, z / 1800f, 4);
                    seabed[j * res + i] = -depth + 1.2f * Noise2D.Fbm(sb2, x / 140f, z / 140f, 2);
                }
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
                System.Threading.Tasks.Parallel.For(j0, j1 + 1, j =>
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
            // 1a. no specks: a piece of land smaller than minIslandArea becomes sea (atoll islets, skerry stacks, lobe tips)
            RemoveSmallLand(h, res, s.cellSize, s.minIslandArea);

            MapGenTimes.Mark("small land");
            // 1b. land height from the real distance inland (to the nearest water)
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
                for (int j = 0; j < res; j++)
                {
                    float z = map.WorldZ(j);
                    for (int i = 0; i < res; i++)
                    {
                        int k = j * res + i;
                        if (h[k] < 0f || owner[k] < 0) continue;
                        // distance to the water's edge, not to the center of the first water cell
                        float d = Math.Max(0f, (inland[k] - 0.5f) * s.cellSize);
                        h[k] = map.islands[owner[k]].LandHeight(map.WorldX(i), z, d, inlandMax[owner[k]], cliff[k]);
                    }
                }
            }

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
                BoxBlur(shW, res, blurR); BoxBlur(shD, res, blurR); BoxBlur(shDrop, res, blurR); BoxBlur(shCurve, res, blurR);
                BoxBlur(reefP, res, blurR); BoxBlur(reefD, res, blurR); BoxBlur(reefW, res, blurR); BoxBlur(reefC, res, blurR);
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
                System.Threading.Tasks.Parallel.For(j0, j1 + 1, j =>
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

            // 4. underwater features: sandbanks, hidden rocks, atoll rims and lagoons
            float deepest = s.seabedDepth + s.seabedVariation;
            foreach (var isl in map.islands)
            {
                if (!isl.HasSubmerged) continue;
                bool atoll = isl.type == IslandArchetype.Atoll;
                Box(map, isl, isl.SubmergedReach(deepest), out int i0, out int i1, out int j0, out int j1);
                System.Threading.Tasks.Parallel.For(j0, j1 + 1, j =>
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
            if (Environment.GetEnvironmentVariable("NO_RELIEF") != "1") RockRelief.Apply(map, h, owner, MapHash.Hash(useed, MapStream.Relief));

            MapGenTimes.Mark("relief");
            map.biome = MapBiomes.Classify(map, owner, anyCoast ? dist : null, reef, seaRock, seaSand, MapHash.Hash(useed, MapStream.Biome));
            MapGenTimes.Mark("biomes");
            ScaleUp(map, s.worldScale, s.peakKnee, s.peakSoften);
            SmoothCoast(map.height, res);
            // v14 (PLAN_TerrainAAA 9.2, MECHANICS.md M19.24): scree fans at the foot of the walls; NO_TALUS=1 leaves it out
            if (Environment.GetEnvironmentVariable("NO_TALUS") != "1") Talus.Apply(map, MapHash.Hash(useed, MapStream.Relief, 7));
            map.FindStarts(s.startSeparation, s.startOpenRadius, s.startMinDepth, MapHash.Hash(useed, MapStream.Layout, 99));

            MapGenTimes.Mark("scale+coast+starts");
            map.generationSeconds = (float)timer.Elapsed.TotalSeconds;
            return map;
        }

        static float Sq(float x) => x * x;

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
            foreach (var isl in map.islands) { isl.x *= k; isl.z *= k; isl.radius *= k; isl.extent *= k; }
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

        static bool Fits(Unit u, float x, float z, List<Unit> placed, MapGenSettings s, float channel)
        {
            float edge = s.mapSize * 0.5f - s.edgeMargin - u.Bound;
            if (Math.Abs(x) > edge || Math.Abs(z) > edge) return false;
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
