using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SailingGame.MapGen;

namespace MapGenPreview
{
    /// <summary>
    /// Renders maps from the game's generator (Scripts/MapGen) into PNG files, without Unity.
    ///   dotnet run -c Release -- --start 1 --count 16          contact sheet of seeds 1…16
    ///   dotnet run -c Release -- --big 7                       one seed, large
    /// Options: --tile px (sheet tile), --cols n, --cell m (grid step), --out path, --noerosion
    /// Colors: sand / green / rock on land with hill shading; water bands by depth for ship drafts:
    ///   0–3.5 m every ship grounds · 3.5–8.5 m frigate passes, ships of the line ground · 8.5–20 m all pass · 20+ m open sea.
    ///   --world 1 10     career worlds (M22) of seeds 1…10, with their checks   --outline 1 24   outline against the finished coast
    ///   --places 1 2     islands of those worlds as battle maps (M22.8), with their checks
    ///   --chart 1 2      the career's paper map of seeds 1…2   --routes 1 5   the ways by sea on it
    /// White dot = player start, red dot = enemy start (550 m apart); the white bar is 1 km.
    /// </summary>
    static class Program
    {
        /// <summary>--detail seed: the game's heightmap (TerrainDetail, the 4097² terrain's 2.7 m step) round the highest
        /// peak, 1.6 km square, hill-shaded; ground flatter than ≈ 37° tinted green (where the terrain shader greens rock
        /// ledges, M19.16), steeper grey. Saves Screenshots/MapGen/detail_seedN.png.</summary>
        static int Detail(int seed, MapGenSettings settings, bool volcano = false)
        {
            var map = ArchipelagoGenerator.Generate(seed, settings);
            int res = map.resolution;
            // geology of the nearest island, as IslandFlora.RockKindMap does in the game
            var kind = new byte[res * res];
            var geo = new byte[map.islands.Count];
            for (int q = 0; q < geo.Length; q++) geo[q] = RockRelief.Geology(map, q);
            int top = 0;
            for (int k = 0; k < res * res; k++)
            {
                if (map.height[k] > map.height[top]) top = k;
                float x = map.WorldX(k % res), z = map.WorldZ(k / res), best = float.MaxValue;
                for (int q = 0; q < geo.Length; q++)
                {
                    float dx = x - map.islands[q].x, dz = z - map.islands[q].z, d = (dx * dx + dz * dz) / Math.Max(1f, map.islands[q].radius * map.islands[q].radius);
                    if (d < best) { best = d; kind[k] = geo[q]; }
                }
            }
            if (volcano)
            {
                // centre on the first volcano's highest cell instead of the map's highest point
                var vi = map.islands.FindIndex(q => q.crater > 0f);
                if (vi < 0) { Console.WriteLine($"seed {seed}: no volcano"); return 1; }
                float vx = map.islands[vi].x, vz = map.islands[vi].z, br = float.MaxValue;
                for (int k = 0; k < res * res; k++)
                {
                    float dx = map.WorldX(k % res) - vx, dz = map.WorldZ(k / res) - vz, d = dx * dx + dz * dz;
                    if (d < br) { br = d; top = k; }
                }
            }
            var detail = new TerrainDetail(map, kind);
            float step = map.size / 4096f, cx = map.WorldX(top % res), cz = map.WorldZ(top / res);
            const int n = 600, px = 2;
            var h = new float[n, n];
            var t0 = DateTime.Now;
            Parallel.For(0, n, j => { for (int i = 0; i < n; i++) h[j, i] = detail.Height(cx + (i - n / 2) * step, cz + (j - n / 2) * step); });
            Console.WriteLine($"seed {seed}: peak {map.height[top]:F0} m, geology {kind[top]}, {n}² samples in {(DateTime.Now - t0).TotalMilliseconds:F0} ms");
            var img = new Image(n * px, n * px);
            for (int j = 1; j < n - 1; j++)
                for (int i = 1; i < n - 1; i++)
                {
                    float gx = (h[j, i + 1] - h[j, i - 1]) / (2f * step), gz = (h[j + 1, i] - h[j - 1, i]) / (2f * step);
                    float nx = -gx, ny = 1f, nz = -gz, l = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    float shade = Math.Max(0.15f, (nx * -0.5f + ny * 0.7f + nz * 0.5f) / l / 0.99f);
                    float slope = (float)Math.Sqrt(gx * gx + gz * gz);
                    float r, g, b;
                    if (h[j, i] <= 0f) { r = 40; g = 90; b = 140; }
                    else if (slope < 0.75f) { r = 110; g = 150; b = 80; }
                    else { r = 165; g = 160; b = 150; }
                    for (int yy = 0; yy < px; yy++)
                        for (int xx = 0; xx < px; xx++)
                            img.Set(i * px + xx, (n - 1 - j) * px + yy, r * shade, g * shade, b * shade);
                }
            string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"detail_seed{seed}{Environment.GetEnvironmentVariable("DETAIL_TAG")}.png");
            img.Save(path);
            Console.WriteLine("saved " + path);
            return 0;
        }

        static int Main(string[] args)
        {
            int start = 1, count = 16, tile = 440, cols = 4, big = -1;
            string outPath = null, dumpPath = null;
            var settings = new MapGenSettings();
            for (int a = 0; a < args.Length; a++)
            {
                string Next() => args[++a];
                switch (args[a])
                {
                    case "--start": start = int.Parse(Next()); break;
                    case "--count": count = int.Parse(Next()); break;
                    case "--tile": tile = int.Parse(Next()); break;
                    case "--cols": cols = int.Parse(Next()); break;
                    case "--big": big = int.Parse(Next()); break;
                    case "--cell": settings.cellSize = float.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--out": outPath = Next(); break;
                    case "--dump": dumpPath = Next(); break;
                    case "--noerosion": settings.erosion = false; break;
                    case "--detail": return Detail(int.Parse(Next()), settings);
                    case "--volcano": return Detail(int.Parse(Next()), settings, true);
                    case "--volcanoes":
                    {
                        // 2026-12-10 (the user: "I have never seen a volcano"): how many maps have one, and how high
                        int vs = int.Parse(Next()), vc = int.Parse(Next()), withV = 0;
                        for (int sd = vs; sd < vs + vc; sd++)
                        {
                            var m = ArchipelagoGenerator.Generate(sd, settings);
                            var v = m.islands.Where(q => q.crater > 0f).ToList();
                            int mountains = m.islands.Count(q => q.type == IslandArchetype.Mountain);
                            if (v.Count > 0) withV++;
                            Console.WriteLine($"seed {sd}: theme {m.theme}, {m.islands.Count} islands, {mountains} mountains, volcanoes: " +
                                string.Join(", ", v.Select(q => $"r {q.radius:F0} m peak {q.peak:F0} crater {q.crater:F2}/{q.craterDepth:F2}")));
                        }
                        Console.WriteLine($"{withV} of {vc} maps have a volcano");
                        return 0;
                    }
                    case "--minimaps":
                    {
                        // the game's own minimaps (World/MapMinimap, as the "New battle" window and the HUD show them):
                        // --minimaps <first seed> <count> <folder> — one PNG per seed (HUD size) and a sheet of them all
                        int ms = int.Parse(Next()), mc = int.Parse(Next());
                        string mdir = Next();
                        Directory.CreateDirectory(mdir);
                        const int small = 384, hud = 1024;
                        var mtiles = new Image[mc];
                        var dtiles = new Image[mc];   // v16: the same with the shoals marked, as a big ship sees it
                        float shoal = SailingGame.World.MapMinimap.ShoalDepth;
                        Parallel.For(0, mc, q =>
                        {
                            var m = ArchipelagoGenerator.Generate(ms + q, settings);
                            mtiles[q] = Minimap(m, small);
                            dtiles[q] = Minimap(m, small, shoal);
                            Minimap(m, hud).Save(Path.Combine(mdir, $"minimap_seed{ms + q}.png"));
                            Minimap(m, hud, shoal).Save(Path.Combine(mdir, $"minimap_bigship_seed{ms + q}.png"));
                        });
                        int mcols = Math.Min(cols, mc), mrows = (mc + mcols - 1) / mcols, mgap = 6;
                        var msheet = new Image(mcols * small + (mcols + 1) * mgap, mrows * small + (mrows + 1) * mgap, 24, 26, 30);
                        for (int q = 0; q < mc; q++)
                        {
                            mtiles[q].Text(6, 6, "#" + (ms + q), 2, 255, 255, 255);
                            msheet.Paste(mtiles[q], mgap + (q % mcols) * (small + mgap), mgap + (q / mcols) * (small + mgap));
                        }
                        string mpath = Path.Combine(mdir, $"minimaps_{ms}-{ms + mc - 1}.png");
                        msheet.Save(mpath);
                        var dsheet = new Image(mcols * small + (mcols + 1) * mgap, mrows * small + (mrows + 1) * mgap, 24, 26, 30);
                        for (int q = 0; q < mc; q++)
                        {
                            dtiles[q].Text(6, 6, "#" + (ms + q), 2, 255, 255, 255);
                            dsheet.Paste(dtiles[q], mgap + (q % mcols) * (small + mgap), mgap + (q / mcols) * (small + mgap));
                        }
                        dsheet.Save(Path.Combine(mdir, $"minimaps_bigship_{ms}-{ms + mc - 1}.png"));
                        Console.WriteLine("saved " + mpath);
                        return 0;
                    }
                    case "--coast":
                    {
                        // #223 (the user: every island walled by a cliff of one height all round): per island, what its
                        // shore is. For every shore cell (water beside land) the highest ground within 3 cells (≈ 50 m):
                        // under 6 m a beach, 6…20 m a slope, over 20 m a wall. --coast <first seed> <count>
                        int cs = int.Parse(Next()), cc = int.Parse(Next());
                        var lines = new string[cc];
                        var tot = new float[cc, 4];   // shore cells: all, beach, wall; islands walled over 70 %
                        Parallel.For(0, cc, q =>
                        {
                            var m = ArchipelagoGenerator.Generate(cs + q, settings);
                            int res = m.resolution, ni = m.islands.Count;
                            var near = (float[])m.height.Clone();
                            RockRelief.MaxFilter(near, res, 3);
                            var all = new int[ni]; var beach = new int[ni]; var wall = new int[ni];
                            var hs = new List<float>[ni];
                            for (int i = 0; i < ni; i++) hs[i] = new List<float>();
                            for (int j = 1; j < res - 1; j++)
                                for (int i = 1; i < res - 1; i++)
                                {
                                    int k = j * res + i;
                                    if (m.height[k] >= 0f) continue;
                                    int o = -1;
                                    foreach (int nb in new[] { k - 1, k + 1, k - res, k + res })
                                        if (m.height[nb] >= 0f && m.owner != null && m.owner[nb] >= 0) o = m.owner[nb];
                                    if (o < 0) continue;
                                    all[o]++;
                                    if (near[k] < 6f) beach[o]++;
                                    else if (near[k] > 20f) { wall[o]++; hs[o].Add(near[k]); }
                                }
                            var sb = new System.Text.StringBuilder($"seed {cs + q} {m.theme} {m.style}\n");
                            for (int i = 0; i < ni; i++)
                            {
                                if (all[i] < 20) continue;
                                var isl = m.islands[i];
                                hs[i].Sort();
                                float P(float p) => hs[i].Count == 0 ? 0f : hs[i][(int)(p * (hs[i].Count - 1))];
                                float w = 100f * wall[i] / all[i], b = 100f * beach[i] / all[i];
                                sb.Append($"   {isl.type,-9} {isl.form,-12} r {isl.radius * settings.worldScale,4:F0} m a {isl.aspect:F2} peak {isl.peak * settings.worldScale,3:F0} m geo {RockRelief.Geology(m, i)} cliffiness {isl.cliffiness,5:F2} cliffH {isl.cliffHeight * settings.worldScale,4:F0} m  " +
                                          $"shore {all[i] * m.cellSize / 1000f,4:F1} km: beach {b,3:F0}%  wall {w,3:F0}%  wall height p10/50/90 {P(0.1f),3:F0}/{P(0.5f),3:F0}/{P(0.9f),3:F0} m{(w > 70f ? "  <<< WALLED" : "")}\n");
                                tot[q, 0] += all[i]; tot[q, 1] += beach[i]; tot[q, 2] += wall[i];
                                if (w > 70f) tot[q, 3]++;
                            }
                            lines[q] = sb.ToString();
                        });
                        float ta = 0f, tb = 0f, tw = 0f, tn = 0f;
                        for (int q = 0; q < cc; q++) { Console.Write(lines[q]); ta += tot[q, 0]; tb += tot[q, 1]; tw += tot[q, 2]; tn += tot[q, 3]; }
                        Console.WriteLine($"all shores: beach {100f * tb / ta:F0}%  wall {100f * tw / ta:F0}%  islands walled over 70 %: {tn:F0}");
                        return 0;
                    }
                    case "--biomes":
                    {
                        // #295: how much of each island's land is forest, grass, rock, sand — and where the grass lies
                        // (height over the island's peak, slope), to see why wooded slopes read as lawns
                        int bs = int.Parse(Next());
                        var m = ArchipelagoGenerator.Generate(bs, settings);
                        int res = m.resolution, n = m.islands.Count;
                        var cnt = new int[n + 1, 8];
                        var hist = new int[n + 1, 2, 5];   // grass / forest by height band (share of peak, fifths)
                        for (int j = 1; j < res - 1; j++)
                            for (int i = 1; i < res - 1; i++)
                            {
                                int k = j * res + i;
                                if (m.height[k] <= 0f) continue;
                                int o = m.owner != null && m.owner[k] >= 0 ? m.owner[k] : n;
                                var b = (Biome)m.biome[k];
                                int c = b == Biome.Forest ? 0 : b == Biome.Grass ? 1 : b == Biome.Rock ? 2 : b == Biome.Cliff ? 3 : b == Biome.Sand ? 4 : 5;
                                cnt[o, c]++;
                                if (c <= 1 && o < n)
                                {
                                    float pk = Math.Max(1f, m.islands[o].peak);
                                    hist[o, c, Math.Min(4, (int)(m.height[k] / pk * 5f))]++;
                                }
                            }
                        float ha = m.cellSize * m.cellSize / 10000f;
                        Console.WriteLine($"seed {bs}: cell {m.cellSize:F1} m");
                        // the forest biome's own thinning (IslandFlora.ForestCover × MapMoisture.Cover, copied here: the
                        // World code is not in this tool): the glades turn its floor to grass where this is under 0.85
                        {
                            ulong fs = MapHash.Hash((ulong)(uint)m.seed, 0xF10A), s4 = MapHash.Hash(fs, 4);
                            var moist = m.Moisture;
                            var band = new int[6]; var mband = new int[5]; int tot = 0;
                            double sumCover = 0;
                            for (int j = 1; j < res - 1; j++)
                                for (int i = 1; i < res - 1; i++)
                                {
                                    int k = j * res + i;
                                    if (m.height[k] <= 0f || (Biome)m.biome[k] != Biome.Forest) continue;
                                    float x = m.WorldX(i), z = m.WorldZ(j);
                                    float nn = 0.6f * Noise2D.Fbm(s4, x / 320f, z / 320f, 2) + 0.3f * Noise2D.Fbm(s4 + 1, x / 90f, z / 90f, 2) + 0.1f * Noise2D.Fbm(s4 + 2, x / 28f, z / 28f, 1);
                                    float S(float v) => v <= 0f ? 0f : v >= 1f ? 1f : v * v * (3f - 2f * v);
                                    float open = S((nn + 0.3f) / 0.12f);
                                    float fc = open * (1f + 0.45f * S((nn - 0.1f) / 0.2f));
                                    float mo = moist != null ? moist[k] : 0.5f;
                                    float c = fc * MapMoisture.Cover(mo);
                                    sumCover += c; tot++;
                                    band[c < 0.25f ? 0 : c < 0.5f ? 1 : c < 0.85f ? 2 : c < 1.1f ? 3 : c < 1.4f ? 4 : 5]++;
                                    mband[Math.Min(4, (int)(mo * 5f))]++;
                                }
                            string B(int[] a, int q) => $"{100f * a[q] / Math.Max(1, tot):F0}%";
                            Console.WriteLine($"forest biome {tot * ha:F0} ha: density mask × moisture mean {sumCover / Math.Max(1, tot):F2}; " +
                                              $"<0.25 {B(band, 0)}, 0.25-0.5 {B(band, 1)}, 0.5-0.85 {B(band, 2)} (floor partly grass), 0.85-1.1 {B(band, 3)}, 1.1-1.4 {B(band, 4)}, >1.4 {B(band, 5)}");
                            Console.WriteLine($"   moisture 0-0.2 {B(mband, 0)}, 0.2-0.4 {B(mband, 1)}, 0.4-0.6 {B(mband, 2)}, 0.6-0.8 {B(mband, 3)}, 0.8-1 {B(mband, 4)}");
                        }
                        for (int o = 0; o < n; o++)
                        {
                            var isl = m.islands[o];
                            int land = 0; for (int c = 0; c < 6; c++) land += cnt[o, c];
                            if (land == 0) continue;
                            string P(int c) => $"{100f * cnt[o, c] / land:F0}%";
                            Console.WriteLine($"island {o} {isl.type}: land {land * ha:F0} ha, peak {isl.peak:F0}, forest param {isl.forest:F2}, rockLine {isl.rockLine:F0} | forest {P(0)} grass {P(1)} rock {P(2)} cliff {P(3)} sand {P(4)}");
                            var sb = new System.Text.StringBuilder("   grass share of green by height (0-20..80-100% of peak): ");
                            for (int q = 0; q < 5; q++) { int g = hist[o, 1, q], f = hist[o, 0, q]; sb.Append(g + f > 0 ? $"{100f * g / (g + f):F0}% ({(g + f) * ha:F0} ha)  " : "-  "); }
                            Console.WriteLine(sb);
                        }
                        return 0;
                    }
                    case "--world": return WorldPreview.Worlds(int.Parse(Next()), int.Parse(Next()), a + 1 < args.Length ? int.Parse(Next()) : 0);
                    case "--world400": return SeabedPreview.Write(Next(), args.Skip(a + 1).Select(int.Parse).ToArray());
                    case "--career": return SeabedPreview.Career(args.Skip(a + 1).Select(int.Parse).ToArray());
                    case "--banks": return BankPreview.Banks(int.Parse(Next()), int.Parse(Next()), Next());
                    case "--harbors": return WorldPreview.Harbors(int.Parse(Next()), int.Parse(Next()));
                    case "--outline": return WorldPreview.OutlineError(int.Parse(Next()), int.Parse(Next()));
                    case "--chart": return ChartPreview.Charts(int.Parse(Next()), int.Parse(Next()));
                    case "--routes": return ChartPreview.Routes(int.Parse(Next()), int.Parse(Next()));
                    case "--places": return PlacePreview.Places(int.Parse(Next()), int.Parse(Next()));
                    case "--anchors": return PlacePreview.Anchorages(int.Parse(Next()), int.Parse(Next()), int.Parse(Next()));
                    case "--far": return FarPreview.Horizons(int.Parse(Next()), int.Parse(Next()));
                    case "--farcolumns":
                    {
                        // seed, the place (island, node x, node z), the camera in the scene, two bearings
                        float N() => float.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture);
                        return FarPreview.Columns((int)N(), (int)N(), (int)N(), (int)N(), N(), N(), N(), N());
                    }
                    case "--time":
                    {
                        // where the generator spends its time (PLAN_Perf step 6): the same seed 3 times, marks of the last
                        int ts = int.Parse(Next());
                        for (int r = 0; r < 3; r++)
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            ArchipelagoGenerator.Generate(ts, settings);
                            Console.WriteLine($"seed {ts}: {sw.Elapsed.TotalMilliseconds:F0} ms | {MapGenTimes.Report()}");
                        }
                        return 0;
                    }
                    default: Console.Error.WriteLine("unknown option " + args[a]); return 2;
                }
            }

            string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Screenshots/MapGen"));
            if (big >= 0)
            {
                var map = ArchipelagoGenerator.Generate(big, settings);
                PrintStats(map);
                if (dumpPath != null)
                {
                    // raw heights (float32, row-major, resolution² values) and a header line: resolution cellSize origin
                    using (var w = new BinaryWriter(File.Create(dumpPath)))
                        foreach (float v in map.height) w.Write(v);
                    File.WriteAllText(dumpPath + ".txt", $"{map.resolution} {map.cellSize.ToString(CultureInfo.InvariantCulture)} {map.origin.ToString(CultureInfo.InvariantCulture)}");
                }
                var img = Render(map, 1400);
                outPath ??= Path.Combine(dir, $"map_v{MapData.GeneratorVersion}_seed{big}.png");
                img.Save(outPath);
                Console.WriteLine("saved " + outPath);
                return 0;
            }

            var seeds = Enumerable.Range(start, count).ToArray();
            var maps = new MapData[seeds.Length];
            var tiles = new Image[seeds.Length];
            var t0 = DateTime.Now;
            Parallel.For(0, seeds.Length, k =>
            {
                maps[k] = ArchipelagoGenerator.Generate(seeds[k], settings);
                tiles[k] = Render(maps[k], tile);
            });
            foreach (var m in maps) PrintStats(m);
            Console.WriteLine($"total {(DateTime.Now - t0).TotalSeconds:F1} s");

            int rows = (seeds.Length + cols - 1) / cols;
            int gap = 6, legendH = 40;
            var sheet = new Image(cols * tile + (cols + 1) * gap, rows * tile + (rows + 1) * gap + legendH, 24, 26, 30);
            for (int k = 0; k < seeds.Length; k++)
                sheet.Paste(tiles[k], gap + (k % cols) * (tile + gap), gap + (k / cols) * (tile + gap));
            DrawLegend(sheet, gap, sheet.H - legendH + 6);
            outPath ??= Path.Combine(dir, $"sheet_v{MapData.GeneratorVersion}_{seeds[0]}-{seeds[^1]}.png");
            sheet.Save(outPath);
            Console.WriteLine("saved " + outPath);
            return 0;
        }

        /// <summary>The game's minimap of a map (World/MapMinimap.Pixels), north up.</summary>
        static Image Minimap(MapData m, int px, float danger = 0f)
        {
            var pix = SailingGame.World.MapMinimap.Pixels(m, px, danger);
            var img = new Image(px, px);
            for (int y = 0; y < px; y++)
                for (int x = 0; x < px; x++)
                {
                    var c = pix[(px - 1 - y) * px + x];   // row 0 = south
                    img.Set(x, y, c.r, c.g, c.b);
                }
            return img;
        }

        static void PrintStats(MapData m)
        {
            int land = 0, g = 0, l = 0, nav = 0;
            foreach (var h in m.height)
            {
                if (h >= 0f) land++;
                else if (h > -3.5f) g++;
                else if (h > -8.5f) l++;
                else if (h > -20f) nav++;
            }
            float n = m.height.Length / 100f;
            var types = m.islands.GroupBy(i => (i.calderaR > 0f ? "Caldera" : i.crater > 0f ? "Volcano" : i.type.ToString()) + (i.form != IslandForm.Plain ? "/" + i.form : "") + (i.drowned ? "/Drowned" : "")).OrderBy(x => x.Key)
                                 .Select(x => $"{x.Key}×{x.Count()}");
            Console.WriteLine($"seed {m.seed,5}  {m.theme,-15} {m.style,-10} land {land / n,4:F1}%  <3.5m {g / n,4:F1}%  3.5–8.5m {l / n,4:F1}%  " +
                              $"8.5–20m {nav / n,4:F1}%  {m.generationSeconds,4:F1}s{(m.startsFound ? "" : "  NO START")}  [{string.Join(", ", types)}]");
            float near = float.MaxValue;
            for (int j = 0; j < m.resolution; j += 2)
                for (int i = 0; i < m.resolution; i += 2)
                    if (m.height[j * m.resolution + i] >= 0f)
                    {
                        float dx = m.WorldX(i) - m.playerX, dz = m.WorldZ(j) - m.playerZ;
                        near = MathF.Min(near, dx * dx + dz * dz);
                    }
            Console.WriteLine($"           map {m.size / 1000f:F1} km, highest {m.height.Max():F0} m, start → nearest land {MathF.Sqrt(near):F0} m, rias {m.rias} necks {m.necks} bars {m.bars} stacks {m.seaStacks} (gentle {m.seaStacksGentle}) channels {m.islands.Count(i => i.HasChannel)}");
            var pieces = LandPieces(m);
            Console.WriteLine($"           land pieces (ha, ≈ size m): {string.Join(", ", pieces.Select(a => $"{a / 1e4:F0} ({MathF.Sqrt(a):F0})"))}");
        }

        /// <summary>Areas of the separate pieces of land, m², largest first.</summary>
        static List<float> LandPieces(MapData m)
        {
            int res = m.resolution;
            var seen = new bool[m.height.Length];
            var areas = new List<float>();
            var stack = new Stack<int>();
            for (int s = 0; s < m.height.Length; s++)
            {
                if (seen[s] || m.height[s] < 0f) continue;
                int cnt = 0;
                stack.Push(s); seen[s] = true;
                while (stack.Count > 0)
                {
                    int k = stack.Pop(); cnt++;
                    int i = k % res, j = k / res;
                    void V(int q) { if (!seen[q] && m.height[q] >= 0f) { seen[q] = true; stack.Push(q); } }
                    if (i > 0) V(k - 1); if (i < res - 1) V(k + 1); if (j > 0) V(k - res); if (j < res - 1) V(k + res);
                }
                areas.Add(cnt * m.cellSize * m.cellSize);
            }
            areas.Sort((a, b) => b.CompareTo(a));
            return areas;
        }

        // ------------------------------------------------------------ rendering

        static readonly (float depth, float r, float g, float b)[] WaterBands =
        {
            (3.5f, 176, 234, 222),   // everyone grounds
            (8.5f, 104, 204, 206),   // frigate passes, ships of the line ground
            (20f, 52, 158, 192),     // navigable shallow water
        };

        internal static Image Render(MapData m, int px)
        {
            var img = new Image(px, px);
            float step = m.size / px;
            float e = m.cellSize;
            // heights per pixel first (contours need the neighbors)
            var hp = new float[px * px];
            for (int y = 0; y < px; y++)
            {
                float z = m.origin + m.size - (y + 0.5f) * step;   // image top = north (+z)
                for (int x = 0; x < px; x++) hp[y * px + x] = m.Sample(m.origin + (x + 0.5f) * step, z);
            }
            for (int y = 0; y < px; y++)
            {
                float z = m.origin + m.size - (y + 0.5f) * step;
                for (int x = 0; x < px; x++)
                {
                    float wx = m.origin + (x + 0.5f) * step;
                    float h = hp[y * px + x];
                    float gx = (m.Sample(wx + e, z) - m.Sample(wx - e, z)) / (2f * e);
                    float gz = (m.Sample(wx, z + e) - m.Sample(wx, z - e)) / (2f * e);
                    // light from the north-west, 35° up, relief exaggerated ×1.5 so heights read on a map
                    float nx = -gx * 1.5f, ny = 1f, nz = -gz * 1.5f;
                    float inv = 1f / MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    float lit = (nx * -0.58f + ny * 0.57f + nz * 0.58f) * inv;
                    float shade = 0.35f + 0.95f * MathF.Max(0f, lit);

                    int ci = Math.Clamp((int)((wx - m.origin) / m.cellSize + 0.5f), 0, m.resolution - 1);
                    int cj = Math.Clamp((int)((z - m.origin) / m.cellSize + 0.5f), 0, m.resolution - 1);
                    var biome = (Biome)m.biome[cj * m.resolution + ci];

                    float r, g, b;
                    if (h >= 0f)
                    {
                        if (!SailingGame.World.MapMinimap.LandColor(m, wx, z, out r, out g, out b)) { r = 226; g = 208; b = 156; }
                        // higher ground a little lighter and browner (reads as altitude)
                        float t = MathF.Min(1f, h / 220f);
                        r += 40 * t; g += 18 * t; b += 10 * t;
                        r *= shade; g *= shade; b *= shade;
                        // contour every 25 m
                        int band = (int)MathF.Floor(h / 25f);
                        bool contour = (x + 1 < px && (int)MathF.Floor(hp[y * px + x + 1] / 25f) != band) ||
                                       (y + 1 < px && (int)MathF.Floor(hp[(y + 1) * px + x] / 25f) != band);
                        if (contour && h > 12f) { r *= 0.72f; g *= 0.72f; b *= 0.72f; }
                        if (h < 0.25f) { r = 70; g = 62; b = 50; }   // waterline
                    }
                    else
                    {
                        float d = -h;
                        r = g = b = -1;
                        foreach (var band in WaterBands)
                            if (d < band.depth) { r = band.r; g = band.g; b = band.b; break; }
                        if (r < 0)
                        {
                            float t = MathF.Min(1f, (d - 20f) / 45f);
                            r = 34 - 22 * t; g = 118 - 58 * t; b = 168 - 62 * t;
                        }
                        if (biome == Biome.Reef) { r = r * 0.3f + 214 * 0.7f; g = g * 0.3f + 112 * 0.7f; b = b * 0.3f + 104 * 0.7f; }
                        else
                        {
                            // sea floor showing through the water: clearer in the shallows
                            float vis = 0.12f + 0.38f * MathF.Exp(-d / 9f);
                            (float br, float bg, float bb) = biome switch
                            {
                                Biome.SeabedSand => (236f, 222f, 168f),
                                Biome.SeabedRock => (60f, 58f, 62f),
                                Biome.SeabedMud => (96f, 92f, 52f),
                                _ => (r, g, b),
                            };
                            r += (br - r) * vis; g += (bg - g) * vis; b += (bb - b) * vis;
                        }
                        float ws = 0.88f + 0.12f * MathF.Min(1.2f, shade);
                        r *= ws; g *= ws; b *= ws;
                    }
                    img.Set(x, y, r, g, b);
                }
            }

            // optional open zone in the center
            var s = new MapGenSettings();
            int c = px / 2;
            if (s.clearZoneRadius > 0f)
            {
                float cr = s.clearZoneRadius / step;
                for (int a = 0; a < 720; a++)
                {
                    float ang = a * MathF.PI / 360f;
                    if ((a / 6) % 2 == 0)
                        img.Blend(c + (int)(MathF.Cos(ang) * cr), c + (int)(MathF.Sin(ang) * cr), 255, 255, 255, 0.55f);
                }
            }
            // battle start: player (white) and enemy (red), dotted line between
            int Px(float wx) => (int)((wx - m.origin) / step);
            int Py(float wz) => (int)((m.origin + m.size - wz) / step);
            int x0 = Px(m.playerX), y0 = Py(m.playerZ), x1 = Px(m.enemyX), y1 = Py(m.enemyZ);
            for (int k = 0; k <= 60; k++)
                if (k % 2 == 0) img.Blend(x0 + (x1 - x0) * k / 60, y0 + (y1 - y0) * k / 60, 255, 255, 255, 0.7f);
            int rad = Math.Max(3, px / 140);
            for (int dy = -rad - 1; dy <= rad + 1; dy++)
                for (int dx = -rad - 1; dx <= rad + 1; dx++)
                {
                    int d2 = dx * dx + dy * dy;
                    if (d2 > (rad + 1) * (rad + 1)) continue;
                    bool rim = d2 > rad * rad;
                    img.Set(x0 + dx, y0 + dy, rim ? 0 : 255, rim ? 0 : 255, rim ? 0 : 255);
                    img.Set(x1 + dx, y1 + dy, rim ? 0 : 235, rim ? 0 : 50, rim ? 0 : 40);
                }
            // 1 km scale bar
            int bar = (int)(1000f / step);
            img.Fill(8, px - 14, bar + 2, 6, 0, 0, 0);
            img.Fill(9, px - 13, bar, 4, 255, 255, 255);
            // label: seed and style initial
            int scale = Math.Max(2, px / 170);
            img.Text(8, 8, "#" + m.seed, scale, 255, 255, 255);
            // what kind of map it is and how high it stands (v16: the sheet said only the seed)
            int small = Math.Max(2, scale / 2 + 1);
            img.Text(8, 8 + 8 * scale, $"{m.theme} {m.style} {m.height.Max():F0}M".ToUpperInvariant(), small, 255, 255, 255);
            return img;
        }

        static void DrawLegend(Image sheet, int x, int y)
        {
            var items = new List<(string label, float r, float g, float b)>
            {
                ("0-3.5", 176, 234, 222), ("3.5-8.5", 104, 204, 206), ("8.5-20", 52, 158, 192),
                ("20-40", 30, 105, 155), ("40-65", 12, 60, 106), ("", 214, 112, 104),
            };
            foreach (var it in items)
            {
                sheet.Fill(x, y, 26, 18, it.r, it.g, it.b);
                if (it.label.Length > 0) sheet.Text(x + 32, y + 2, it.label + "m", 3, 230, 230, 230, false);
                x += 32 + (it.label.Length + 2) * 12 + 18;
            }
        }
    }
}
