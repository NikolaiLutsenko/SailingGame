using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Sharp rock relief by each island's geology (PLAN_TerrainAAA.md section 5, MECHANICS.md M19.7; generator v8).
    /// The base island is a noisy dome — gentle slopes everywhere and round tops, while a real rocky coast is flats
    /// plus walls (2026-12-09, the user: "all our cliffs are gentle while rock is sharp"). After erosion, before the
    /// biomes, in generator units (× worldScale 2.7 = game m; a cell is 6 u = 16 m in the game):
    /// - basalt: crests sharpened (unsharp mask) and the slopes fluted by gullies — knife-edge ridges;
    /// - limestone karst: towers with near-vertical walls, flat or domed tops, on the land and out of the shallows;
    /// - sandstone: terraces — flat treads and steep risers;
    /// - every rocky island: cliffs on the headlands (convex coast), the bays keep their beaches;
    /// - basalt and limestone: sea stacks in the shallows off the coast.
    /// </summary>
    public static class RockRelief
    {
        public const byte Limestone = 0, Basalt = 1, Sandstone = 2;

        /// <summary>Rock kind of island <paramref name="index"/>: the same choice the land's textures and the rock
        /// models use (World/IslandFlora.RockKindMap): mountain maps are more often volcanic, elsewhere mostly karst.</summary>
        public static byte Geology(int seed, MapTheme theme, int index)
        {
            float r = (MapHash.Hash((ulong)(uint)seed, 0xF10A, (ulong)index) & 0xFFFF) / 65535f;
            float basalt = theme == MapTheme.ForestMountains ? 0.45f : 0.25f;
            return (byte)(r < basalt ? Basalt : r < basalt + 0.15f ? Sandstone : Limestone);
        }

        /// <summary>Rock kind of the map's island <paramref name="index"/>: a volcano (v11, Island.crater) is always
        /// basalt, every other island as <see cref="Geology(int, MapTheme, int)"/>.</summary>
        public static byte Geology(MapData map, int index) =>
            map.islands[index].crater > 0f ? Basalt
            : map.islands[index].home ? Geology(map.islands[index].homeSeed, map.islands[index].homeTheme, 0)
            : Geology(map.seed, map.theme, index);

        /// <summary>
        /// v11 (PLAN_MapGen next step 1, the user's Skellig reference): half of the sandstone islands have their beds
        /// tilted — dipping 17…35° toward (dx, dz). Their terraces are then inclined planes: long dip slopes on one side,
        /// steep scarps on the other (cuestas, like Skellig Michael), instead of level steps. tanDip 0 = level beds.
        /// The same answer in generator units and in metres (a slope has no unit).
        /// </summary>
        public static void Strata(MapData map, int index, out float dx, out float dz, out float tanDip)
        {
            dx = 1f; dz = 0f; tanDip = 0f;
            if (index < 0 || index >= map.islands.Count || Geology(map, index) != Sandstone) return;
            var isl = map.islands[index];
            ulong hsh = isl.home ? MapHash.Hash((ulong)(uint)isl.homeSeed, 0x57A7A, 0UL) : MapHash.Hash((ulong)(uint)map.seed, 0x57A7A, (ulong)index);
            float r0 = (hsh & 0xFFFF) / 65535f, r1 = ((hsh >> 16) & 0xFFFF) / 65535f, r2 = ((hsh >> 32) & 0xFFFF) / 65535f;
            if (r0 >= 0.5f) return;
            float a = r1 * 6.2831853f;
            dx = (float)Math.Cos(a); dz = (float)Math.Sin(a);
            tanDip = 0.3f + 0.4f * r2;
        }

        /// <summary>Islands with rock of their own (towers, ridges, cliffs, beaches by geology); cays, atolls and banks are coral.</summary>
        public static bool Rocky(IslandArchetype t) =>
            t == IslandArchetype.Mountain || t == IslandArchetype.Ridge || t == IslandArchetype.Crescent ||
            t == IslandArchetype.Hills || t == IslandArchetype.Skerries || t == IslandArchetype.Mainland;

        // generator units
        const float TowerGrid = 85f;       // karst: one tower candidate per 85 u (≈ 230 m)
        const float StackGrid = 40f;       // sea stacks (≈ 110 m)
        const float TerraceStep = 7f;      // sandstone: ≈ 19 m a step
        // v19 (#222): sea stacks in groups — the chance inside a group (was 14 % anywhere), the group noise's scale
        // (≈ 600 m) and threshold (Fbm above it is a group, fully 0.2 higher; ≈ 40 % of the coast). Seeds 1–32: 312
        // stacks, 203 of them off a gentle shore → 45, none
        // v20 (#223): cliffs take half as much of the shore, so 0.2 → 0.3 inside a group (seeds 1–32: 24 stacks, none off a gentle shore)
        const float StackChance = 0.3f;
        const float StackGroupScale = 222f;
        const float StackGroupFrom = -0.05f;

        /// <param name="soft">v16: cells of wave-built sand (bars, necks): no rock on them; null = none</param>
        public static void Apply(MapData map, float[] h, int[] owner, ulong seed, bool[] soft = null)
        {
            int res = map.resolution, n = res * res;
            float cell = map.cellSize;
            int ni = map.islands.Count;
            if (ni == 0) return;
            var geo = new byte[ni];
            var rocky = new bool[ni];
            var sDx = new float[ni]; var sDz = new float[ni]; var sTan = new float[ni];
            for (int i = 0; i < ni; i++)
            {
                Strata(map, i, out sDx[i], out sDz[i], out sTan[i]);
                geo[i] = Geology(map, i);
                rocky[i] = Rocky(map.islands[i].type);
            }

            var h0 = (float[])h.Clone();   // read (map.Sample reads h, which stays untouched until the end)
            var outH = (float[])h.Clone();
            // distance inland (cells) and how much land is around (headland < 0.42 < bay)
            var water = new bool[n];
            bool anyWater = false;
            for (int k = 0; k < n; k++) { water[k] = h0[k] < 0f; anyWater |= water[k]; }
            var inland = new float[n];
            if (anyWater) DistanceField.Compute(water, res, inland, new int[n]);
            var landFrac = new float[n];
            for (int k = 0; k < n; k++) landFrac[k] = h0[k] >= 0f ? 1f : 0f;
            GridFilter.MeanHeld(landFrac, res, 7);
            // the highest ground within 12 cells (≈ 200 m): towers and stacks stand only by high rock (2026-12-09, late
            // night, the user: pillars beside the flattest island looked odd — by a tall mountain they would not)
            var nearHigh = (float[])h0.Clone();
            GridFilter.Extreme(nearHigh, res, 12);
            // the highest ground within 4 cells (≈ 65 m): how high a sea cliff here would stand (v11)
            var ahead = (float[])h0.Clone();
            GridFilter.Extreme(ahead, res, 4);
            // v19 (#222): the highest ground within 3 cells (≈ 50 m): a sea stack only off a shore that rises steeply
            var cliffNear = (float[])h0.Clone();
            GridFilter.Extreme(cliffNear, res, 3);
            var smooth = (float[])h0.Clone();
            GridFilter.MeanHeld(smooth, res, 4); GridFilter.MeanHeld(smooth, res, 4);
            // v18 (#76): the 3×3 mean, for the basalt crests (one cell standing alone is not a crest)
            var fine = new float[n];
            System.Threading.Tasks.Parallel.For(0, res, MapThreads.Options, j =>
            {
                for (int i = 0; i < res; i++)
                {
                    float acc = 0f;
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                            acc += h0[Math.Max(0, Math.Min(res - 1, j + dj)) * res + Math.Max(0, Math.Min(res - 1, i + di))];
                    fine[j * res + i] = acc / 9f;
                }
            });

            ulong sFlute = MapHash.Hash(seed, 0xB0C1), sTer = MapHash.Hash(seed, 0xB0C2), sCliff = MapHash.Hash(seed, 0xB0C3);
            ulong sTower = MapHash.Hash(seed, 0xB0C4), sStack = MapHash.Hash(seed, 0xB0C5), sWall = MapHash.Hash(seed, 0xB0C6);
            ulong sPlunge = MapHash.Hash(seed, 0xB0C7);

            // #356: which towers and stacks stand is settled once for the whole grid, not again for every cell near them
            var towers = new Standing(map, nearHigh, inland, cliffNear, TowerGrid, sTower, false, owner, geo, rocky);
            var stacksUp = new Standing(map, nearHigh, inland, cliffNear, StackGrid, sStack, true, owner, geo, rocky);
            // rows in parallel: each writes only its own cells of outH, reads h0 / h (untouched until the end)
            System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
            {
                float z = map.WorldZ(j);
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    int o = owner[k];
                    float x = map.WorldX(i);
                    float v = h0[k];
                    bool rockHere = o >= 0 && rocky[o] && (soft == null || !soft[k]);
                    byte g = rockHere ? geo[o] : (byte)255;

                    if (rockHere && v > 0f)
                    {
                        float inl = inland[k];
                        // headland cliffs: a wall at the sea, the land behind it sloping back gently over 6…14 cells
                        float hf = MapMath.Smoothstep(0.46f, 0.32f, landFrac[k]);
                        // v20 (#223): only where the island's own coast is hard rock. A small island is a "headland"
                        // all round by this measure, and got a wall 22–49 m high right round it, beach coast or not
                        if (hf > 0f) hf *= MapMath.Smoothstep(0.15f, 0.6f, map.islands[o].CliffFactor(x, z));
                        if (hf > 0f)
                        {
                            float top = 8f + 10f * (Noise2D.Fbm(sCliff, x / 160f, z / 160f, 2) * 0.5f + 0.5f);
                            float rise = top * MapMath.Smoothstep(0f, 1.6f, inl) * (1f - MapMath.Smoothstep(6f, 14f, inl));
                            v += hf * rise;
                        }
                        // v11 (PLAN_MapGen next step 2): sea cliffs where a mountain comes close to the shore —
                        // high ground (≥ 40 u ≈ 110 m, fully from 70 u) within ≈ 200 m: the coastal strip is lifted to
                        // ≈ 85 % of the ground behind it within 65 m, so the land falls straight into the sea instead
                        // of sloping down to a beach. In stretches (noise, ≈ 60 % of such coast) and not in bays.
                        float pl = MapMath.Smoothstep(40f, 70f, nearHigh[k]) * MapMath.Smoothstep(0.55f, 0.45f, landFrac[k])
                                 * MapMath.Smoothstep(-0.15f, 0.15f, Noise2D.Fbm(sPlunge, x / 260f, z / 260f, 2));
                        if (pl > 0f && inl < 6f)
                        {
                            float wall = 0.85f * ahead[k] * MapMath.Smoothstep(0f, 1.3f, inl);
                            v = MapMath.Lerp(v, Math.Max(v, wall), pl);
                        }
                        float m = MapMath.Smoothstep(3f, 15f, h0[k]);   // the shore keeps its shape
                        if (g == Basalt && m > 0f)
                        {
                            // crests up, valleys down. v18 (#76): the crest is read from the 3×3 mean, not the cell itself —
                            // h0 − smooth doubled every single-cell bump of the land shape into a needle (up to 26 u ≈ 70 m
                            // over all eight neighbours on seeds 3 and 4); a crest several cells wide is sharpened as before
                            v += 1.0f * (fine[k] - smooth[k]) * m;
                            int il = Math.Max(0, i - 1), ir = Math.Min(res - 1, i + 1), jd = Math.Max(0, j - 1), ju = Math.Min(res - 1, j + 1);
                            float gx = (h0[j * res + ir] - h0[j * res + il]) / ((ir - il) * cell);
                            float gz = (h0[ju * res + i] - h0[jd * res + i]) / ((ju - jd) * cell);
                            float slope = (float)Math.Sqrt(gx * gx + gz * gz);
                            float rg = Noise2D.Ridged(sFlute, x / 40f, z / 40f, 3);
                            v -= 4.5f * (1f - rg) * MapMath.Saturate(slope / 0.5f) * m;   // gullies between knife crests
                        }
                        else if (g == Sandstone && h0[k] > 5f)
                        {
                            float warp = 2.5f * Noise2D.Fbm(sTer, x / 90f, z / 90f, 2);
                            // tilted beds (v11): step the height above the dipping bed plane, not the height itself
                            float tilt = sTan[o] * ((x - map.islands[o].x) * sDx[o] + (z - map.islands[o].z) * sDz[o]);
                            float stepH = sTan[o] > 0f ? TerraceStep * 1.4f : TerraceStep;
                            float q = (v + warp - tilt) / stepH, f = q - (float)Math.Floor(q);
                            float stepped = ((float)Math.Floor(q) + MapMath.Smoothstep(0.55f, 0.92f, f)) * stepH - warp + tilt;
                            v = MapMath.Lerp(v, stepped, MapMath.Smoothstep(5f, 12f, h0[k]) * (sTan[o] > 0f ? 0.95f : 0.85f));
                        }
                        v = Math.Max(0.05f, v);
                    }

                    // karst towers (land and shallows) and sea stacks (limestone and basalt, shallows only).
                    // v12 (2026-12-10, the user: a sea stack "perfectly flat on one side"): whether a tower may stand is
                    // decided by its centre's island (Towers); it is drawn on every cell it covers — it was only drawn
                    // where this cell was ≤ 5 u deep and owned by a rocky limestone island, so its foot was cut by a
                    // vertical plane along the isobath or the line between two islands
                    v = Math.Max(v, towers.Over(map, x, z, sWall));
                    v = Math.Max(v, stacksUp.Over(map, x, z, sWall));
                    outH[k] = v;
                }
            });
            // #222: count the stacks for MapGenPreview — how many, how many off a gentle shore (before h changes: map.Sample reads it)
            stacksUp.Count(map, cliffNear);
            Array.Copy(outH, h, n);
        }

        /// <summary>Whether the jittered grid cell (gx, gz) holds a tower (or a sea stack): its centre, ground and draws.</summary>
        static bool Candidate(MapData map, float[] nearHigh, float[] inland, float[] cliffNear, int gx, int gz, float grid, ulong seed, bool stacks,
                              int[] owner, byte[] geo, bool[] rocky, out ulong hsh, out float cx, out float cz, out float baseH, out float p,
                              out float r2, out float r3, out int ck)
        {
            hsh = MapHash.Hash(seed, (ulong)(uint)gx, (ulong)(uint)gz);
            float r0 = (hsh & 0xFFFF) / 65535f, r1 = ((hsh >> 16) & 0xFFFF) / 65535f;
            r2 = ((hsh >> 32) & 0xFFFF) / 65535f; r3 = ((hsh >> 48) & 0xFFFF) / 65535f;
            cx = (gx + 0.15f + 0.7f * r0) * grid; cz = (gz + 0.15f + 0.7f * r1) * grid;
            baseH = map.Sample(cx, cz);
            p = 0f;
            int ci = Math.Max(0, Math.Min(map.resolution - 1, (int)Math.Round((cx - map.origin) / map.cellSize)));
            int cj = Math.Max(0, Math.Min(map.resolution - 1, (int)Math.Round((cz - map.origin) / map.cellSize)));
            ck = cj * map.resolution + ci;
            // where a tower may stand: karst — in water down to 5 u and on the low land by the sea;
            // stacks — only in the shallows 0.5…5 u deep, near the coast
            // v12: the tower's own island decides (karst: limestone; stacks: limestone or basalt)
            int co = owner[ck];
            if (co < 0 || !rocky[co] || (stacks ? geo[co] == Sandstone : geo[co] != Limestone)) return false;
            if (stacks)
            {
                if (!(baseH < -0.5f && baseH > -5f)) return false;
                // v19 (#222, the user: spikes "along the sea very often, nearly everywhere" — a row of them in the
                // lagoon before a beach under a tall hill): a stack is what the sea left of a cliff, so only where the
                // land within ≈ 50 m (3 cells) rises steeply — over 8 u (≈ 22 m), fully from 16 u (≈ 43 m) — and in
                // groups: a slow noise (≈ 600 m) leaves most of the coast without any, 20 % inside a group. Was 14 % on
                // any shallows by high ground (2026-12-09 §8: 30 % → 14 %)
                float group = MapMath.Smoothstep(StackGroupFrom, StackGroupFrom + 0.2f,
                    Noise2D.Fbm(MapHash.Hash(seed, 0x6A0), cx / StackGroupScale, cz / StackGroupScale, 2));
                p = StackChance * group * MapMath.Smoothstep(8f, 16f, cliffNear[ck]);
            }
            else if (baseH < 0f) p = baseH > -5f ? 0.55f : 0f;
            // v10 (2026-12-09, the user: "towers in the middle of nearly flat islands look odd"): on land only
            // within ≈ 8 cells (≈ 130 m) of the water, as on the references (Phi Phi, El Nido: the karst rises
            // from the sea and the shore), no longer anywhere below 12 u
            else p = baseH < 12f ? 0.35f * MapMath.Smoothstep(8f, 3f, inland[ck]) : 0f;
            // only by high ground: none if nothing within ≈ 200 m rises over 12 u (≈ 32 m), all from 30 u (≈ 80 m);
            // v10: towers on the land need a real massif — from 30 u, all from 55 u (≈ 150 m)
            p *= stacks || baseH < 0f ? MapMath.Smoothstep(12f, 30f, nearHigh[ck]) : MapMath.Smoothstep(30f, 55f, nearHigh[ck]);
            return r2 < p;
        }

        /// <summary>The towers (or the stacks) that stand on the map: the jittered grid, one cell more on every side.</summary>
        sealed class Standing
        {
            sealed class Tower
            {
                public ulong hsh;
                public float cx, cz, ca, sa, root, rad, top, q3;   // root: √ of how far the outline is stretched
                public int form, ck;
            }

            readonly float grid;
            readonly int x0, z0, wide, high;
            readonly Tower[] all;
            readonly bool[] near;   // one stands in the grid cell or in the eight round it

            public Standing(MapData map, float[] nearHigh, float[] inland, float[] cliffNear, float grid, ulong seed, bool stacks,
                            int[] owner, byte[] geo, bool[] rocky)
            {
                this.grid = grid;
                int last = map.resolution - 1;
                x0 = (int)Math.Floor(map.WorldX(0) / grid) - 1; z0 = (int)Math.Floor(map.WorldZ(0) / grid) - 1;
                wide = (int)Math.Floor(map.WorldX(last) / grid) + 2 - x0; high = (int)Math.Floor(map.WorldZ(last) / grid) + 2 - z0;
                all = new Tower[wide * high];
                near = new bool[wide * high];
                for (int gz = 0; gz < high; gz++)
                    for (int gx = 0; gx < wide; gx++)
                    {
                        if (!Candidate(map, nearHigh, inland, cliffNear, x0 + gx, z0 + gz, grid, seed, stacks, owner, geo, rocky,
                                       out ulong hsh, out float cx, out float cz, out float baseH, out float p, out float r2, out float r3, out int ck)) continue;
                        // v10: no two towers alike — an outline stretched up to 2.2× along a random direction, and one of
                        // four forms: dome, tilted block, crown of spires, fin (a long blade with a ragged crest)
                        ulong h2 = MapHash.Hash(hsh, 0x70E7);
                        float q0 = (h2 & 0xFFFF) / 65535f, q1 = ((h2 >> 16) & 0xFFFF) / 65535f,
                              q2 = ((h2 >> 32) & 0xFFFF) / 65535f, q3 = ((h2 >> 48) & 0xFFFF) / 65535f;
                        int form = stacks ? (q0 < 0.6f ? 0 : 2) : (int)(q0 * 3.999f);
                        float stretch = form == 3 ? 1.8f + 0.6f * q1 : 1f + 0.8f * q1;
                        float ang = q2 * 6.2831853f, ca = (float)Math.Cos(ang), sa = (float)Math.Sin(ang);
                        // a tower must be several heightmap samples (≈ 4 u) across, or it reads as a cone (first try: 6–15 u)
                        // v12 (2026-12-10, the user: the tower in the sea "somehow too big"): karst in the water 14–32 → 10–20 u
                        // across, 14–40 → 12–30 u tall (≈ 32–81 m); on the land as before
                        bool inSea = !stacks && baseH < 0f;
                        float rad = stacks ? 6f + 6f * r3 : inSea ? 10f + 10f * r3 : 14f + 18f * r3;
                        float tall = stacks ? 8f + 12f * r2 / Math.Max(p, 0.01f)
                                   : inSea ? 12f + 18f * r2 / Math.Max(p, 0.01f) : 14f + 26f * r2 / Math.Max(p, 0.01f);
                        if (form == 2) tall *= 1.2f;
                        all[gz * wide + gx] = new Tower
                        {
                            hsh = hsh, cx = cx, cz = cz, ca = ca, sa = sa, root = (float)Math.Sqrt(stretch),
                            rad = rad, top = Math.Max(baseH, 0f) + tall, q3 = q3, form = form, ck = ck,
                        };
                        for (int j = Math.Max(0, gz - 1); j <= Math.Min(high - 1, gz + 1); j++)
                            for (int i = Math.Max(0, gx - 1); i <= Math.Min(wide - 1, gx + 1); i++) near[j * wide + i] = true;
                    }
            }

            /// <summary>For MapGenPreview (#222): the stacks, and those off a gentle shore.</summary>
            public void Count(MapData map, float[] cliffNear)
            {
                for (int gz = 1; gz < high - 1; gz++)
                    for (int gx = 1; gx < wide - 1; gx++)
                    {
                        var t = all[gz * wide + gx];
                        if (t == null) continue;
                        map.seaStacks++;
                        if (cliffNear[t.ck] < 8f) map.seaStacksGentle++;
                    }
            }

            /// <summary>The highest tower over (x, z), a point of the map; float.MinValue if none.</summary>
            public float Over(MapData map, float x, float z, ulong sWall)
            {
                float best = float.MinValue;
                int at = ((int)Math.Floor(z / grid) - z0) * wide + (int)Math.Floor(x / grid) - x0;
                if (!near[at]) return best;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var t = all[at + dz * wide + dx];
                        if (t == null) continue;
                        float ex = x - t.cx, ez = z - t.cz, rad = t.rad, top = t.top, q3 = t.q3;
                        float lu = (ex * t.ca + ez * t.sa) / t.root, lv = (-ex * t.sa + ez * t.ca) * t.root;
                        // ragged outline, near-vertical wall (≈ 4 u wide)
                        float d = (float)Math.Sqrt(lu * lu + lv * lv);
                        if (d * 0.6f >= rad) continue;   // the noise takes off 0.3 of it, a little over at most
                        d *= 1f + 0.3f * Noise2D.Fbm(sWall + t.hsh, x / 14f, z / 14f, 2);
                        if (d >= rad) continue;
                        float wall = MapMath.Smoothstep(rad, rad - 5f, d);
                        float u = d / rad;
                        float rough = 1.5f * Noise2D.Fbm(sWall + 7UL, x / 9f, z / 9f, 2);
                        float hgt;
                        switch (t.form)
                        {
                            case 1:   // tilted block: a flat top dipping 25–50 % of its height across the tower
                                hgt = top * (1f - (0.25f + 0.25f * q3) * 0.5f * (1f + lu / (rad * t.root))) + rough;
                                break;
                            case 2:   // crown of spires: ridged noise cuts the top into pinnacles 30–45 % of the height deep
                                hgt = top * (1f - (0.3f + 0.15f * q3) * (1f - Noise2D.Ridged(sWall + t.hsh + 3UL, x / 7f, z / 7f, 2)) - 0.1f * u * u) + rough;
                                break;
                            case 3:   // fin: the crest falls toward both ends, ragged along its length
                                hgt = top * (1f - 0.35f * u * u + 0.08f * Noise2D.Fbm(sWall + t.hsh + 5UL, lu / 6f, 0.5f, 2)) + rough;
                                break;
                            default:  // dome
                                hgt = top * (1f - 0.15f * u * u) + rough;
                                break;
                        }
                        float ground = map.Sample(x, z);
                        float v = MapMath.Lerp(ground, Math.Max(ground, hgt), wall);
                        if (v > best) best = v;
                    }
                return best;
            }
        }
    }
}
