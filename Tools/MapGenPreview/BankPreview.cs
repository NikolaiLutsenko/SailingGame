using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using SailingGame.MapGen;

/// <summary>
/// Prototype of the career's difficult waters: a common bank under an archipelago, a reef on its windward edge, tidal
/// channels, fairways the ports make for themselves. Writes raw heights and a json for banks.py to draw.
/// </summary>
static class BankPreview
{
    static int Sheet = 12288;      // the whole world in pixels: 16.3 m each
    const int Coarse = 6;          // pixels in a cell of the ways, ≈ 98 m
    const float Margin = 6000f;    // sea shown round the islands, m

    enum Kind { Volcanic, Wooded, Coral }

    /// <summary>What a bank is like: how far it goes from the coasts, m; how strong its windward reef is.</summary>
    static readonly (float width, float reef)[] Kinds = { (1000f, 0.35f), (2800f, 0.7f), (3100f, 1f) };

    /// <summary>The user's rule (2026-12-28): to small ships nearly all the water between the islands is open, to middling
    /// ones no less than half, to great ones only channels. Shares of a bank's floor up to each of <see cref="Steps"/>.</summary>
    static readonly float[][] Shares =
    {
        new[] { 0f, 0.02f, 0.05f, 0.18f, 0.74f, 1f },
        new[] { 0f, 0.03f, 0.07f, 0.29f, 0.965f, 1f },
        new[] { 0f, 0.05f, 0.10f, 0.33f, 0.97f, 1f },
    };
    static readonly float[] Steps = { 0.6f, 2f, 4.6f, 5.8f, 8.1f, 12f };

    /// <summary>Fairways by class: small, middle, deep. Depth and half-width, m.</summary>
    static readonly (float d0, float d1, float w0, float w1)[] Ways =
        { (5.2f, 6f, 90f, 170f), (6.8f, 7.6f, 170f, 290f), (10f, 14.5f, 210f, 720f) };

    /// <summary>Ships whose ways are checked: draught with cargo + 0.5 m under the keel.</summary>
    static readonly (string name, float need)[] Ships =
        { ("Pandora, 4.1 м", 4.6f), ("Leopard, 5.3 м", 5.8f), ("Santísima, 7.6 м", 8.1f) };

    enum End { Open, Dead, Sill }

    /// <summary>A channel: its cells, its class, and whether it leads anywhere. Dead: it narrows and shoals to its head.
    /// Sill: open at both ends, too shallow for great ships somewhere inside.</summary>
    sealed class Way
    {
        public List<int> cells;
        public int kind;
        public End end;
        public static implicit operator Way((List<int> cells, int kind) t) => new Way { cells = t.cells, kind = t.kind };
    }

    static readonly MethodInfo RaiseOne = typeof(WorldRelief).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
        .First(m => m.Name == "Raise" && m.GetParameters().Length == 4);

    public static int Banks(int seed, int most, string dir)
    {
        Directory.CreateDirectory(dir);
        var plan = new WorldSettings();
        Sheet = (int)(plan.size / 16.3f / 16f) * 16;
        var w = WorldGenerator.Generate(seed, plan);
        var picked = w.archipelagos.Select((a, i) => (a, i, ports: w.ports.Count(p => a.islands.Contains(p.island))))
            .Where(q => q.ports >= 2).OrderByDescending(q => q.ports * 10 + q.a.islands.Count).ToList();
        var kinds = new HashSet<Kind>();
        var list = new List<(Archipelago a, int i, Kind kind)>();
        foreach (var q in picked) if (kinds.Add(KindOf(w, q.a))) list.Add((q.a, q.i, KindOf(w, q.a)));
        foreach (var q in picked) if (list.All(l => l.i != q.i)) list.Add((q.a, q.i, KindOf(w, q.a)));
        foreach (var q in list.Take(most)) Make(w, q.a, q.kind, Path.Combine(dir, $"s{seed}_a{q.i}"));
        return 0;
    }

    static Kind KindOf(WorldData w, Archipelago a)
    {
        int low = 0, high = 0;
        foreach (int i in a.islands)
        {
            var t = w.islands[i].type;
            if (t == IslandArchetype.Cay || t == IslandArchetype.Atoll) low++;
            else if (t == IslandArchetype.Mountain || t == IslandArchetype.Ridge) high++;
        }
        return low * 2 >= a.islands.Count ? Kind.Coral : high * 5 >= a.islands.Count * 2 ? Kind.Volcanic : Kind.Wooded;
    }

    static void Make(WorldData w, Archipelago arch, Kind kind, string file)
    {
        var timer = Stopwatch.StartNew();
        float cell = w.size / Sheet, half = w.size * 0.5f;
        float x0 = arch.islands.Min(i => w.islands[i].x - w.islands[i].radius) - Margin, x1 = arch.islands.Max(i => w.islands[i].x + w.islands[i].radius) + Margin;
        float z0 = arch.islands.Min(i => w.islands[i].z - w.islands[i].radius) - Margin, z1 = arch.islands.Max(i => w.islands[i].z + w.islands[i].radius) + Margin;
        int res = (int)(Math.Min(Math.Max(x1 - x0, z1 - z0), 76000f) / cell) / Coarse * Coarse;
        int px = Math.Clamp((int)(((x0 + x1) / 2 + half) / cell) - res / 2, 0, Sheet - res), py = Math.Clamp((int)(((z0 + z1) / 2 + half) / cell) - res / 2, 0, Sheet - res);
        float ox = (px + 0.5f) * cell - half, oz = (py + 0.5f) * cell - half;   // the first pixel's middle
        int n = res * res;
        float X(int i) => ox + i * cell;
        float Z(int j) => oz + j * cell;
        ulong seed = MapHash.Hash((ulong)(uint)w.seed, 0xBA7CUL);

        // the islands as the paper map has them
        var h = new float[n];
        Array.Fill(h, -60f);
        var land = new bool[n];
        var ts = new WorldSettings().terrain;
        foreach (var p in w.islands)
        {
            float r = p.radius + 2000f;
            if (p.x + r < ox || p.x - r > X(res) || p.z + r < oz || p.z - r > Z(res)) continue;
            var t = (WorldRelief.Patch)RaiseOne.Invoke(null, new object[] { p, w.size, Sheet, ts });
            for (int j = Math.Max(0, py - t.y0); j < t.res && t.y0 + j < py + res; j++)
                for (int i = Math.Max(0, px - t.x0); i < t.res && t.x0 + i < px + res; i++)
                {
                    int a = j * t.res + i, b = (t.y0 + j - py) * res + t.x0 + i - px;
                    if (t.land[a] > 0.5f) { h[b] = Math.Max(1f, t.high[a]); land[b] = true; }
                    else if (!land[b] && p.type == IslandArchetype.Atoll) h[b] = Math.Max(h[b], Math.Min(-0.2f, t.deep[a]));
                }
        }
        var main = new byte[n];
        var ring = new float[w.mainland.Length];
        float cx = ox + (res - 1) * 0.5f * cell, cz = oz + (res - 1) * 0.5f * cell;
        for (int i = 0; i < ring.Length; i += 2) { ring[i] = w.mainland[i] - cx; ring[i + 1] = w.mainland[i + 1] - cz; }
        WorldRaster.Fill(new[] { ring }, res * cell, res, main, 1);
        for (int k = 0; k < n; k++) if (main[k] != 0) { land[k] = true; h[k] = 30f; }

        var off = new float[n];
        var near = new int[n];
        DistanceField.Compute(land, res, off, near);
        for (int k = 0; k < n; k++) off[k] *= cell;

        // the chain's own direction: sands and hollows are drawn out along it
        float mx = arch.islands.Average(i => w.islands[i].x), mz = arch.islands.Average(i => w.islands[i].z), sxx = 0f, sxz = 0f, szz = 0f;
        foreach (int i in arch.islands) { float dx = w.islands[i].x - mx, dz = w.islands[i].z - mz; sxx += dx * dx; sxz += dx * dz; szz += dz * dz; }
        float axis = 0.5f * (float)Math.Atan2(2f * sxz, sxx - szz), ax = (float)Math.Cos(axis), az = (float)Math.Sin(axis);

        // the bank: water within a ragged distance of any coast, drawn out to leeward; gaps between neighbours close
        var (width, reefs) = Kinds[(int)kind];
        float ux = (float)Math.Cos(w.windAng), uz = (float)Math.Sin(w.windAng);   // to windward
        var edge = new float[n];   // m inside the bank's edge
        Parallel.For(0, res, j =>
        {
            for (int i = 0; i < res; i++)
            {
                float x = X(i), z = Z(j), d = off[j * res + i];
                for (int q = 1; q <= 3; q++)
                {
                    int a = Math.Clamp(i + (int)(ux * width * 0.3f * q / cell), 0, res - 1), b = Math.Clamp(j + (int)(uz * width * 0.3f * q / cell), 0, res - 1);
                    d = Math.Min(d, off[b * res + a] + 0.12f * width * q);
                }
                edge[j * res + i] = width * (1f + 1.05f * Noise2D.Fbm(seed, x / 8000f, z / 8000f, 3) + 0.16f * Noise2D.Fbm(seed + 1, x / 1500f, z / 1500f, 4)) - d;
            }
        });
        // the lie of the floor in arbitrary units; its shares then give the depths
        var lie = new float[n];
        Parallel.For(0, res, j =>
        {
            for (int i = 0; i < res; i++)
            {
                int k = j * res + i;
                if (land[k] || edge[k] <= 0f) continue;
                float x = X(i), z = Z(j);
                float wx = x + 700f * Noise2D.Fbm(seed + 3, x / 2600f, z / 2600f, 3), wz = z + 700f * Noise2D.Fbm(seed + 4, x / 2600f, z / 2600f, 3);
                float lu = wx * ax + wz * az, lv = wz * ax - wx * az;   // along the chain and across it
                float belt = Noise2D.Fbm(seed + 7, lu / 5200f, lv / 1250f, 4);           // long banks beside the chain
                float bars = Noise2D.Fbm(seed + 13, lu / 750f, lv / 3400f, 3) - 0.1f;     // at the edge: bars along the tide, across the chain
                float sand = MapMath.Lerp(belt, bars, 1f - MapMath.Smoothstep(900f, 2000f, edge[k]));
                lie[k] = 0.8f * Noise2D.Fbm(seed + 5, lu / 8000f, lv / 3600f, 3) - 1.1f * Math.Max(0f, sand)
                       + 0.18f * MapMath.Smoothstep(0.75f, 0.97f, Noise2D.Ridged(seed + 8, wx / 3600f, wz / 3600f, 2))
                       + 0.03f * Noise2D.Fbm(seed + 6, wx / 420f, wz / 420f, 2);
            }
        });
        var sample = new List<float>();
        for (int k = 0; k < n; k += 37) if (!land[k] && edge[k] > 500f) sample.Add(lie[k]);
        sample.Sort();
        var marks = Shares[(int)kind].Select(q => sample[(int)(q * (sample.Count - 1))]).ToArray();
        float Floor(float v)
        {
            for (int q = 1; q < Steps.Length; q++)
                if (v <= marks[q]) return MapMath.Lerp(Steps[q - 1], Steps[q], MapMath.Saturate((v - marks[q - 1]) / Math.Max(1e-5f, marks[q] - marks[q - 1])));
            return Steps[Steps.Length - 1];
        }
        Parallel.For(0, res, j =>
        {
            int s = Math.Max(1, (int)(250f / cell));
            for (int i = 0; i < res; i++)
            {
                int k = j * res + i;
                if (land[k]) continue;
                float x = X(i), z = Z(j), e = edge[k];
                float sea = 48f + 14f * Noise2D.Fbm(seed + 2, x / 5000f, z / 5000f, 4);
                float b = e <= 0f ? 15f : Floor(lie[k]);
                b = MapMath.Lerp(b, 0.8f, MapMath.Smoothstep(0.42f, 0.55f, Noise2D.Fbm(seed + 14, x / 520f, z / 520f, 2))
                                          * MapMath.Smoothstep(0.34f, 0.46f, Noise2D.Fbm(seed + 15, x / 4200f, z / 4200f, 2)));   // fields of coral heads, few
                float v = e <= 0f ? 15f - e * 0.055f : MapMath.Lerp(15f, b, MapMath.Smoothstep(0f, 650f, e));
                float gx = edge[j * res + Math.Min(res - 1, i + s)] - edge[j * res + Math.Max(0, i - s)];
                float gz = edge[Math.Min(res - 1, j + s) * res + i] - edge[Math.Max(0, j - s) * res + i];
                float g = (float)Math.Sqrt(gx * gx + gz * gz) + 1e-3f, faces = -(gx * ux + gz * uz) / g;
                float reef = MapMath.Smoothstep(0.05f, 0.45f, faces) * (1f - MapMath.Saturate((Math.Abs(e - 420f) - 90f) / 110f))
                           * MapMath.Smoothstep(-0.12f, 0.06f, Noise2D.Fbm(seed + 9, x / 2100f, z / 2100f, 3) + reefs * 0.35f - 0.2f) * reefs;
                v = MapMath.Lerp(v, 0.8f + 0.5f * Noise2D.Fbm(seed + 10, x / 120f, z / 120f, 2), MapMath.Saturate(reef * 1.3f));
                // the coast's own shallows: here a bare step, there a spit half a kilometre long; no even ring
                float fx = x + 260f * Noise2D.Fbm(seed + 16, x / 900f, z / 900f, 3), fz = z + 260f * Noise2D.Fbm(seed + 17, x / 900f, z / 900f, 3);
                float fringe = 45f + 520f * (float)Math.Pow(MapMath.Saturate(0.42f + 0.95f * Noise2D.Fbm(seed + 18, fx / 1500f, fz / 1500f, 3)), 2.2f);
                float t0 = off[k] / fringe;
                if (t0 < 2.2f) v = Math.Min(v, MapMath.Lerp(0.3f + 2.6f * (float)Math.Pow(Math.Min(1f, t0), 1.3f), v, MapMath.Smoothstep(0.55f, 2.2f, t0)));
                h[k] = Math.Max(h[k], -Math.Min(sea, v));
            }
        });

        // ---- the ways, on cells of ≈ 98 m
        int m = res / Coarse;
        float step = Coarse * cell;
        var need = new float[m * m];    // the least depth in the cell
        var coast = new float[m * m];
        var rough = new float[m * m];
        void Sum() => Parallel.For(0, m, j =>
        {
            for (int i = 0; i < m; i++)
            {
                float low = 99f, d = 1e9f;
                for (int b = 0; b < Coarse; b++)
                    for (int a = 0; a < Coarse; a++)
                    {
                        int k = (j * Coarse + b) * res + i * Coarse + a;
                        low = Math.Min(low, -h[k]);
                        d = Math.Min(d, off[k]);
                    }
                need[j * m + i] = low; coast[j * m + i] = d;
                rough[j * m + i] = 1f + 5f * Math.Abs(Noise2D.Fbm(seed + 11, X(i * Coarse) / 2000f, Z(j * Coarse) / 2000f, 3));
            }
        });
        Sum();
        int At(float x, float z) => Math.Clamp((int)((z - oz) / step), 1, m - 2) * m + Math.Clamp((int)((x - ox) / step), 1, m - 2);

        // open sea: deep water joined to the picture's rim
        var open = new bool[m * m];
        var queue = new Queue<int>();
        void Sea(int k) { if (!open[k] && need[k] >= 20f) { open[k] = true; queue.Enqueue(k); } }
        for (int i = 0; i < m; i++) { Sea(i); Sea((m - 1) * m + i); Sea(i * m); Sea(i * m + m - 1); }
        while (queue.Count > 0)
        {
            int k = queue.Dequeue(), i = k % m, j = k / m;
            if (i > 0) Sea(k - 1); if (i < m - 1) Sea(k + 1); if (j > 0) Sea(k - m); if (j < m - 1) Sea(k + m);
        }

        List<int> Path(int from, Func<int, float> price, Func<int, bool> goal)
        {
            var cost = new float[m * m];
            Array.Fill(cost, float.MaxValue);
            var back = new int[m * m];
            var heap = new PriorityQueue<int, float>();
            cost[from] = 0f; back[from] = -1; heap.Enqueue(from, 0f);
            while (heap.TryDequeue(out int k, out float was))
            {
                if (was > cost[k]) continue;
                if (goal(k))
                {
                    var way = new List<int>();
                    for (int q = k; q >= 0; q = back[q]) way.Add(q);
                    way.Reverse();
                    return way;
                }
                int i = k % m, j = k / m;
                for (int b = -1; b <= 1; b++)
                    for (int a = -1; a <= 1; a++)
                    {
                        if (a == 0 && b == 0 || i + a < 0 || i + a >= m || j + b < 0 || j + b >= m) continue;
                        int o = (j + b) * m + i + a;
                        float c = price(o);
                        if (c <= 0f) continue;
                        if (a != 0 && b != 0 && (price(j * m + i + a) <= 0f || price((j + b) * m + i) <= 0f)) continue;
                        c = was + c * (a != 0 && b != 0 ? 1.41421f : 1f);
                        if (c >= cost[o]) continue;
                        cost[o] = c; back[o] = k; heap.Enqueue(o, c);
                    }
            }
            return null;
        }
        // where the tide would cut: by the deeper water, off the coasts
        float Dig(int k) => coast[k] <= 0f ? 0f : rough[k] * (1f + 5f * MapMath.Saturate((12f - need[k]) / 12f)) + (coast[k] < 160f ? 12f : coast[k] < 400f ? 4f : 0f);

        var cuts = new List<Way>();
        var ports = w.ports.Where(p => p.site.x > ox + 1500f && p.site.x < X(res) - 1500f && p.site.z > oz + 1500f && p.site.z < Z(res) - 1500f)
            .OrderByDescending(p => w.islands[p.island].radius).ToList();
        var rng = new MapRandom(MapHash.Hash(seed, 77, (ulong)arch.islands[0]));
        // two ports of three look into the archipelago, not out to sea
        if (kind != Kind.Volcanic)
            foreach (var p in ports)
            {
                var home = w.islands[p.island];
                if (home.archipelago < 0 || !w.archipelagos[home.archipelago].islands.SequenceEqual(arch.islands) || !rng.Chance(0.67f)) continue;
                float tx = mx - home.x, tz = mz - home.z;
                foreach (var q in home.sites)
                    if ((q.x - home.x) * tx + (q.z - home.z) * tz > (p.site.x - home.x) * tx + (p.site.z - home.z) * tz) p.site = q;
            }
        var berth = new Dictionary<int, int>();
        var size = new Dictionary<int, int>();
        foreach (var p in ports)
        {
            int k = At(p.site.anchorX, p.site.anchorZ);
            for (int r = 1; coast[k] < 120f && r < 12; r++)   // the outline's anchorage may lie too near this map's shore
                for (int b = -r; b <= r; b++) for (int a = -r; a <= r; a++)
                {
                    int o = At(p.site.anchorX + a * step, p.site.anchorZ + b * step);
                    if (coast[o] > coast[k]) k = o;
                }
            berth[p.id] = k;
            float rad = w.islands[p.island].radius;
            size[p.id] = p == ports[0] || ports.Count > 1 && p == ports[1] || rad >= 6000f ? 2 : rad >= 2500f ? (rng.Chance(0.45f) ? 2 : 1) : rng.Chance(0.45f) ? 1 : 0;
            var way = Path(k, Dig, q => open[q]);
            if (way == null) continue;
            cuts.Add((way, size[p.id]));
            if (size[p.id] == 0) continue;
            // another way in, poorer, from another side
            int last = way[way.Count - 1];
            var shut = new bool[m * m];
            foreach (int q in way.Skip(way.Count / 4))
                for (int b = -8; b <= 8; b++) for (int a = -8; a <= 8; a++)
                {
                    int i = q % m + a, j = q / m + b;
                    if (i >= 0 && j >= 0 && i < m && j < m) shut[j * m + i] = true;
                }
            var other = Path(k, q => { float c = Dig(q); return c <= 0f ? c : shut[q] ? c + 25f : c; },
                             q => open[q] && Far(q, last) > 7000f);
            if (other != null) cuts.Add((other, size[p.id] - 1));
        }
        float Far(int a, int b) { float dx = a % m - b % m, dz = a / m - b / m; return (float)Math.Sqrt(dx * dx + dz * dz) * step; }
        // through the archipelago between its islands: along it for middling ships, across it one deep and one middling
        int Rim(float dx, float dz)   // the open sea on that side of it
        {
            float far = arch.islands.Max(i => (w.islands[i].x - mx) * dx + (w.islands[i].z - mz) * dz);
            for (float r = far * 0.6f; r < res * cell; r += step)
            {
                int k = At(mx + dx * r, mz + dz * r);
                if (open[k] && Enumerable.Range(1, 25).All(q => open[At(mx + dx * (r + q * step), mz + dz * (r + q * step))])) return k;
            }
            return -1;
        }
        void Through(float a0, float a1, int kindOf)
        {
            int from = Rim((float)Math.Cos(axis + a0), (float)Math.Sin(axis + a0)), to = Rim((float)Math.Cos(axis + a1), (float)Math.Sin(axis + a1));
            if (from < 0 || to < 0) return;
            // the open sea is dear, so the way goes inside
            var way = Path(from, q => { float c = Dig(q); return c <= 0f ? c : open[q] ? 14f : 3f + c * 0.5f; }, q => q == to);
            if (way != null) cuts.Add((way, kindOf));
        }
        Through(0f, 3.14159f, 1);
        Through(1.9f, -1.25f, 2);
        Through(0.95f, -2.2f, 1);
        // from port to port over the bank: small craft
        for (int a = 0; a < ports.Count; a++)
        {
            int best = -1;
            for (int b = 0; b < ports.Count; b++)
                if (b != a && (best < 0 || Far(berth[ports[a].id], berth[ports[b].id]) < Far(berth[ports[a].id], berth[ports[best].id]))) best = b;
            if (best < 0 || Far(berth[ports[a].id], berth[ports[best].id]) > 26000f) continue;
            int to = berth[ports[best].id];
            var way = Path(berth[ports[a].id], q => { float c = Dig(q); return c <= 0f ? c : 2f + c * 0.35f; }, q => q == to);
            if (way != null) cuts.Add((way, 0));
        }
        // ---- the maze of the deep water: arms, loops, blind creeks and false entrances
        float Wild(int k, int id)   // each channel winds its own way
        {
            float c = Dig(k);
            return c <= 0f ? c : c + 9f * Math.Abs(Noise2D.Fbm(seed + 100 + (ulong)id, k % m * step / 1500f, k / m * step / 1500f, 3));
        }
        bool[] Round(IEnumerable<int> cells, int r)
        {
            var near = new bool[m * m];
            foreach (int q in cells)
                for (int b = -r; b <= r; b++) for (int a = -r; a <= r; a++)
                {
                    int i = q % m + a, j = q / m + b;
                    if (i >= 0 && j >= 0 && i < m && j < m) near[j * m + i] = true;
                }
            return near;
        }
        int Spot(int about, float from, float to)   // somewhere on the bank, off the coasts
        {
            for (int t = 0; t < 60; t++)
            {
                int k;
                if (about < 0) k = rng.Range(0, m * m);
                else
                {
                    float a = rng.Range(0f, 6.2831853f), d = rng.Range(from, to) / step;
                    int i = about % m + (int)(Math.Cos(a) * d), j = about / m + (int)(Math.Sin(a) * d);
                    if (i < 2 || j < 2 || i >= m - 2 || j >= m - 2) continue;
                    k = j * m + i;
                }
                if (coast[k] > 450f && need[k] < 8.5f) return k;
            }
            return -1;
        }
        if (kind != Kind.Volcanic)
        {
            int id = 0;
            var trunks = cuts.Where(q => q.kind == 2).ToList();
            void Branch(List<int> from, int depth)
            {
                var on = from.Where(k => need[k] < 9f && coast[k] > 250f).ToList();
                for (int q = Math.Min(5, on.Count / (depth == 0 ? 22 : 30)); q > 0; q--)
                {
                    int at = rng.Range(0, on.Count), k = on[at], mine = ++id;
                    var shut = Round(from, 4);
                    if (depth == 0 && at + 30 < on.Count && rng.Chance(0.4f))   // an arm that comes back
                    {
                        int back = on[Math.Min(on.Count - 1, at + rng.Range(30, 80))];
                        var arm = Path(k, o => { float c = Wild(o, mine); return c <= 0f ? c : shut[o] ? c + 14f : c; }, o => o == back);
                        if (arm != null && arm.Count > 18) cuts.Add(new Way { cells = arm, kind = 2, end = rng.Chance(0.4f) ? End.Sill : End.Open });
                        continue;
                    }
                    int to = Spot(k, 1800f, 6000f);
                    if (to < 0) continue;
                    var blind = Path(k, o => { float c = Wild(o, mine); return c <= 0f ? c : shut[o] ? c + 10f : c; }, o => o == to);
                    if (blind == null || blind.Count < 14 || blind.Count(o => open[o]) > 3) continue;
                    cuts.Add(new Way { cells = blind, kind = 2, end = End.Dead });
                    if (depth == 0) Branch(blind, 1);
                }
            }
            foreach (var t in trunks) Branch(t.cells, 0);
            // from the sea they look like the true one
            int lures = Math.Max(3, arch.islands.Count / 3), through = 0;
            for (int t = 0, made = 0; t < 40 && made < lures; t++)
            {
                int k = Spot(-1, 0f, 0f), mine = ++id;
                if (k < 0) continue;
                var shut = Round(cuts.Where(q => q.kind == 2).SelectMany(q => q.cells), 9);
                if (shut[k]) continue;
                var mouth = Path(k, o => { float c = Wild(o, mine); return c <= 0f ? c : shut[o] ? c + 12f : c; }, o => open[o]);
                if (mouth == null || mouth.Count < 28) continue;
                made++;
                mouth.Reverse();
                int first = mouth[0];
                var way = new Way { cells = mouth, kind = 2, end = End.Dead };
                if (made % 3 == 0)
                {
                    var on = Path(k, o => { float c = Wild(o, mine + 500); return c <= 0f ? c : shut[o] ? c + 12f : c; }, o => open[o] && Far(o, first) > 6000f);
                    if (on != null) { way.cells = mouth.Concat(on.Skip(1)).ToList(); way.end = End.Sill; through++; }
                }
                cuts.Add(way);
                if (way.end == End.Dead) Branch(way.cells, 1);
            }
        }
        string maze = $"deep channels {cuts.Count(q => q.kind == 2)}: open {cuts.Count(q => q.kind == 2 && q.end == End.Open)}, dead {cuts.Count(q => q.kind == 2 && q.end == End.Dead)}, with a sill {cuts.Count(q => q.kind == 2 && q.end == End.Sill)}";

        Carve(cuts);
        Sum();
        void Carve(List<Way> cuts)
        {
        for (int c = 0; c < 3; c++)
        {
            var line = new bool[n];
            var wide = new float[n];
            var deep = new float[n];
            bool any = false;
            var t = Ways[c];
            int order = 0;
            int cls0 = c;
            foreach (var cut in cuts.Where(q => q.kind == cls0))
            {
                var pts = Smooth(cut.cells.Select(k => ((k % m + 0.5f) * Coarse, (k / m + 0.5f) * Coarse)).ToList());
                order++;
                float sill = 0.35f + 0.3f * (order * 0.618f % 1f), run = 0f;
                for (int q = 0; q + 1 < pts.Count; q++)
                {
                    float s = q / (float)pts.Count, far = run / 1000f;
                    run += (float)Math.Sqrt((pts[q].Item1 - pts[q + 1].Item1) * (pts[q].Item1 - pts[q + 1].Item1) + (pts[q].Item2 - pts[q + 1].Item2) * (pts[q].Item2 - pts[q + 1].Item2)) * cell;
                    // pools and narrows
                    float hw = MapMath.Lerp(t.w0, t.w1, (float)Math.Pow(MapMath.Saturate(0.45f + 1.05f * Noise2D.Fbm(seed + 20 + (ulong)cls0, far / 1.7f, order * 7.3f, 3)), cls0 == 2 ? 1.25f : 1.6f));
                    float bed = MapMath.Lerp(t.d0, t.d1, MapMath.Saturate(0.5f + 0.9f * Noise2D.Fbm(seed + 30 + (ulong)cls0, far / 1.3f, order * 5.1f, 3)));
                    if (cut.end == End.Dead)
                    {
                        float on = 1f - MapMath.Smoothstep(0.6f, 1f, s);
                        hw *= MapMath.Lerp(0.4f, 1f, on); bed = MapMath.Lerp(5.6f, bed, (float)Math.Sqrt(on));
                    }
                    if (cut.end == End.Sill) bed = MapMath.Lerp(6.7f, bed, MapMath.Smoothstep(0.03f, 0.09f, Math.Abs(s - sill)));
                    WorldRaster.Walk(pts[q].Item1, pts[q].Item2, pts[q + 1].Item1, pts[q + 1].Item2, (x, y, _) =>
                    {
                        if (x < 0 || y < 0 || x >= res || y >= res) return true;
                        int k = y * res + x;
                        line[k] = any = true;
                        wide[k] = Math.Max(wide[k], hw); deep[k] = Math.Max(deep[k], bed);
                        return true;
                    });
                }
            }
            if (!any) continue;
            var d = new float[n];
            DistanceField.Compute(line, res, d, near);

            Parallel.For(0, res, j =>
            {
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i;
                    if (land[k] || d[k] * cell > t.w1 * 2.4f + 420f) continue;
                    float x = X(i), z = Z(j);
                    // the tide bends it, less near a shore
                    float bend = 330f * MapMath.Smoothstep(250f, 1300f, off[k]);
                    int a = Math.Clamp(i + (int)(bend * Noise2D.Fbm(seed + 41, x / 1500f, z / 1500f, 3) / cell), 0, res - 1);
                    int b = Math.Clamp(j + (int)(bend * Noise2D.Fbm(seed + 42, x / 1500f, z / 1500f, 3) / cell), 0, res - 1);
                    int from = near[b * res + a];
                    float hw = wide[from], floor = deep[from];
                    float u = d[b * res + a] * cell / hw + 0.22f * Noise2D.Fbm(seed + 40, x / 600f, z / 600f, 3);
                    // where it is broad, a bank grows in the middle and parts it in two arms
                    if (hw > 400f) floor = MapMath.Lerp(floor, 3f, MapMath.Smoothstep(0.34f, 0.2f, u) * MapMath.Smoothstep(0.05f, 0.25f, Noise2D.Fbm(seed + 43, x / 1300f, z / 1300f, 2)) * MapMath.Smoothstep(400f, 470f, hw));
                    float was = -h[k];
                    h[k] = -Math.Max(was, MapMath.Lerp(floor, was, MapMath.Smoothstep(0.6f, 1.9f, u)));
                }
            });
        }
        }

        // the rule checked: shares of the water over the bank; the middling ships' largest joined area
        long wet = 0;
        var fit = new long[Ships.Length];
        for (int k = 0; k < n; k++)
        {
            if (land[k] || edge[k] <= 0f) continue;
            wet++;
            for (int q = 0; q < fit.Length; q++) if (-h[k] >= Ships[q].need) fit[q]++;
        }
        long inside = 0, most = 0;
        var seen = new bool[m * m];
        for (int c = 0; c < m * m; c++)
        {
            if (seen[c] || need[c] < Ships[1].need) continue;
            long own = 0;
            seen[c] = true; queue.Enqueue(c);
            while (queue.Count > 0)
            {
                int k = queue.Dequeue(), i = k % m, j = k / m;
                if (edge[(j * Coarse + 3) * res + i * Coarse + 3] > 0f) own++;
                void Next(int o) { if (!seen[o] && need[o] >= Ships[1].need) { seen[o] = true; queue.Enqueue(o); } }
                if (i > 0) Next(k - 1); if (i < m - 1) Next(k + 1); if (j > 0) Next(k - m); if (j < m - 1) Next(k + m);
            }
            inside += own; most = Math.Max(most, own);
        }
        string rule = $"open to small/middling/great {100 * fit[0] / wet}/{100 * fit[1] / wet}/{100 * fit[2] / wet} %, middling joined {100 * most / Math.Max(1, inside)} %";

        // ---- three ships: from the greatest port to the far one
        var tests = new List<object>();
        var quay = new bool[m * m];   // the last 250 m to a berth are dug by the port
        foreach (int c in berth.Values)
            for (int b = -2; b <= 2; b++) for (int a = -2; a <= 2; a++) { int o = c + b * m + a; if (o >= 0 && o < m * m && coast[o] > 0f) quay[o] = true; }
        float[] Lengths(int from, float least)
        {
            var len = new float[m * m];
            Array.Fill(len, float.MaxValue);
            var heap = new PriorityQueue<int, float>();
            len[from] = 0f; heap.Enqueue(from, 0f);
            while (heap.TryDequeue(out int k, out float was))
            {
                if (was > len[k]) continue;
                int i = k % m, j = k / m;
                for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++)
                {
                    if (a == 0 && b == 0 || i + a < 0 || i + a >= m || j + b < 0 || j + b >= m) continue;
                    int o = (j + b) * m + i + a;
                    if (!(need[o] >= least || quay[o])) continue;
                    float c = was + (a != 0 && b != 0 ? 1.41421f : 1f);
                    if (c < len[o]) { len[o] = c; heap.Enqueue(o, c); }
                }
            }
            return len;
        }
        // where voyages begin and end: the ports and the open sea on four sides
        var ends = ports.Select(p => (at: berth[p.id], size: size[p.id])).ToList();
        for (int q = 0; q < 4; q++)
        {
            int k = Rim((float)Math.Cos(axis + q * 1.5708f), (float)Math.Sin(axis + q * 1.5708f));
            if (k >= 0) ends.Add((k, 3));
        }
        var all = new float[ends.Count * 3][];
        void Measure() => Parallel.For(0, all.Length, q => all[q] = Lengths(ends[q / 3].at, Ships[q % 3].need));
        Measure();
        // the rule: where a middling ship has a long way round, the tide has cut her a shorter one between the islands
        var wish = new List<(float saved, List<int> way, int a, int b)>();
        for (int a = 0; a < ends.Count; a++) for (int b = a + 1; b < ends.Count; b++)
        {
            int from = ends[a].at, to = ends[b].at;
            float l1 = all[a * 3 + 1][to];
            if (kind == Kind.Volcanic || ends[a].size == 0 || ends[b].size == 0 || l1 < 1.25f * Far(from, to) / step) continue;
            var way = Path(from, q => { float c = Dig(q); return c <= 0f ? c : coast[q] < 200f ? 6f : 2f + 0.25f * c; }, q => q == to);
            if (way == null) continue;
            float len = 0f;
            for (int q = 1; q < way.Count; q++) len += Far(way[q - 1], way[q]) / step;
            if (len < 0.85f * l1) wish.Add((Math.Min(l1, 2000f) - len, way, a, b));
        }
        var served = new int[ends.Count];
        var extra = new List<Way>();
        foreach (var q in wish.OrderByDescending(q => q.saved))
            if (extra.Count < 4 && served[q.a] < 2 && served[q.b] < 2) { served[q.a]++; served[q.b]++; extra.Add((q.way, 1)); }
        if (extra.Count > 0) { Carve(extra); Sum(); Measure(); }
        // the pair whose ways differ most from ship to ship
        int start = 0, goal = 0, pairs = 0, middling = 0, small = 0;
        float top = -1f;
        for (int a = 0; a < ports.Count; a++) for (int b = a + 1; b < ends.Count; b++)
        {
            int e = ends[b].at;
            float l0 = all[a * 3][e], l1 = all[a * 3 + 1][e], l2 = all[a * 3 + 2][e];
            if (l0 > 1e9f || l0 * step < 9000f) continue;
            float score = 1f + (l2 < 1e9f ? 10f + Math.Min(2f, l2 / l1) * 6f + Math.Min(2f, l1 / l0) * 2f + (l1 > l0 * 1.05f && l2 > l1 * 1.05f ? 3f : 0f) : l1 < 1e9f ? Math.Min(4f, l1 / l0) : 0f);
            pairs++;
            if (l1 < 1e9f && l2 > l1 * 1.15f) middling++;
            if (l1 > l0 * 1.15f) small++;
            if (score > top) { top = score; start = ends[a].at; goal = e; }
        }
        var report = new List<string>();
        foreach (var ship in Ships)
        {
            var way = top < 0f ? null : Path(start, k => need[k] >= ship.need || quay[k] ? 1f : 0f, k => k == goal);
            float km = 0f;
            if (way != null) for (int q = 1; q < way.Count; q++) km += Far(way[q - 1], way[q]) / 1000f;
            report.Add(way == null ? "-" : km.ToString("0.0", CultureInfo.InvariantCulture));
            tests.Add(new { ship.name, ship.need, km, way = way == null ? null : Smooth(way.Select(k => ((k % m + 0.5f) * Coarse, (k / m + 0.5f) * Coarse)).ToList()).Select(q => new[] { q.Item1, q.Item2 }) });
        }
        // which ships get into which port from the open sea
        int[] into = Ships.Select(s => ports.Count(p => Path(berth[p.id], k => need[k] >= s.need || quay[k] ? 1f : 0f, k => open[k]) != null)).ToArray();

        using (var f = new BinaryWriter(File.Create(file + ".raw"))) { var bytes = new byte[n * 4]; Buffer.BlockCopy(h, 0, bytes, 0, bytes.Length); f.Write(bytes); }
        File.WriteAllText(file + ".json", JsonSerializer.Serialize(new
        {
            res, cell, open = fit.Select(q => (double)q / wet), seed = w.seed, kind = kind.ToString(), name = arch.name, wind = w.windAng, tests,
            ports = ports.Select(p => new { p.name, x = (p.site.x - ox) / cell, y = (p.site.z - oz) / cell, size = size[p.id] }),
            islands = w.islands.Where(p => p.x > ox && p.x < X(res) && p.z > oz && p.z < Z(res)).Select(p => new { p.name, x = (p.x - ox) / cell, y = (p.z - oz) / cell, r = p.radius / cell }),
        }));
        Console.WriteLine($"{Path_(file)} {kind} {arch.name}: {res * cell / 1000f:0} km, {rule}, {maze}, ports small/middle/deep {ports.Count(p => size[p.id] == 0)}/{ports.Count(p => size[p.id] == 1)}/{ports.Count(p => size[p.id] == 2)}, into them {string.Join("/", into)}; {string.Join("; ", report)}; new inner ways {extra.Count}; of {pairs} pairs shorter for Leopard than for Santisima {middling}, still shorter for Pandora {small}; {timer.Elapsed.TotalSeconds:0.0} s");
    }

    static string Path_(string file) => System.IO.Path.GetFileName(file);

    /// <summary>Every fourth step of the way, its corners cut three times.</summary>
    static List<(float, float)> Smooth(List<(float, float)> way)
    {
        var p = way.Where((_, i) => i % 5 == 0 || i == way.Count - 1).ToList();
        for (int r = 0; r < 3; r++)
        {
            var q = new List<(float, float)> { p[0] };
            for (int i = 0; i + 1 < p.Count; i++)
            {
                q.Add((p[i].Item1 * 0.75f + p[i + 1].Item1 * 0.25f, p[i].Item2 * 0.75f + p[i + 1].Item2 * 0.25f));
                q.Add((p[i].Item1 * 0.25f + p[i + 1].Item1 * 0.75f, p[i].Item2 * 0.25f + p[i + 1].Item2 * 0.75f));
            }
            q.Add(p[p.Count - 1]);
            p = q;
        }
        return p;
    }
}
