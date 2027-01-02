using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The large floes of the northern map (MECHANICS.md M21.8, issue #402): the ice broken twice. First into cells
    /// 150–450 m across with leads 30–70 m between them, which ships can use; then some of the cells stay whole (fields)
    /// and the rest are broken again into floes of 20–90 m. The cells are a power diagram, so neighbours fit each other
    /// and no two outlines are the same. Smaller floes are not here: a repeating pattern drawn by World/IceRenderer.
    /// </summary>
    static class FloeBreaker
    {
        /// <summary>How whole the ice is round a place, 0 … 1 (#402, the user: "vary the channels and the large floes by a
        /// big noise"): 1 — vast fields and narrow leads; 0 — broken ice and wide water. Regions ≈ 1–1.5 km across.</summary>
        static float Whole(ulong seed, float x, float z) =>
            IceGenerator.Smooth(-0.55f, 0.55f, Noise2D.Simplex(seed + 31, x / 1900f, z / 1900f) + 0.35f * Noise2D.Simplex(seed + 32, x / 700f, z / 700f));

        const float LostShare = 0.1f;       // of the middling floes: holes for the small ones

        struct Site { public float x, z, r; }
        struct P { public float x, z; public P(float x, float z) { this.x = x; this.z = z; } }

        /// <param name="into">how far into the ice a texel of the density map is, m (&lt; 0: open water)</param>
        /// <param name="way">m outside the nearest passage (&lt; 0: in it)</param>
        public static void Break(IceMap ice, float[] into, float[] way, ulong seed)
        {
            var rng = new MapRandom(seed);
            float half = ice.size * 0.5f;
            int At(float x, float z)
            {
                int i = (int)((x - ice.origin) / ice.cell), j = (int)((z - ice.origin) / ice.cell);
                return x < ice.origin || z < ice.origin || i >= ice.res || j >= ice.res ? -1 : j * ice.res + i;
            }
            // as the icebergs: ever fewer toward the map's edge, past which there are none
            float Edge(float x, float z) =>
                1f - IceGenerator.Smooth(-550f, -120f, IceGenerator.Round(x, z, half) - half + 300f * Noise2D.Fbm(seed + 1, x / 1100f, z / 1100f, 2));
            bool Clear(List<P> line, float deep)
            {
                foreach (var p in line)
                {
                    int c = At(p.x, p.z);
                    if (c < 0 || into[c] < deep || way[c] < 12f) return false;
                }
                return true;
            }

            // a giant iceberg in the ice stands frozen in a field of its own (#402, the user); all others keep off the large floes
            var frozen = new List<Site>();
            var bergOf = new List<int>();
            for (int k = 0; k < ice.bergs.Count; k++)
            {
                var b = ice.bergs[k];
                int c = At(b.x, b.z);
                if (b.shape < IceMap.OrdinaryShapes || c < 0 || into[c] < -b.Radius - 300f) continue;     // far out in the open water
                // off its middle and of any width, or every one wears the same white ring
                bool own = into[c] >= 40f;
                float turn = rng.Range(0f, 6.2831853f), off = own ? rng.Range(15f, 110f) : 0f;
                frozen.Add(new Site { x = b.x + off * (float)Math.Cos(turn), z = b.z + off * (float)Math.Sin(turn), r = b.Radius + 0.8f * off + (own ? rng.Range(35f, 90f) : 75f) });
                bergOf.Add(into[c] >= 40f ? k + 1 : 0);     // 0: no field of its own, but its room kept
            }
            var sites = Scatter(ref rng, frozen, -half, -half, half, half, (int)(ice.size * ice.size / 1700f), 75f, 260f, 1.5f, (x, z) => 0.45f + 0.75f * Whole(seed, x, z),
                                (x, z) => { int c = At(x, z); return c >= 0 && into[c] > -40f && way[c] > 0f; });
            var outlines = new List<float>();
            void Add(List<P> line, bool field, int berg = 0)
            {
                Middle(line, out float mx, out float mz, out float area);
                float reach = 0f;
                int first = outlines.Count / 2;
                foreach (var p in line)
                {
                    outlines.Add(p.x - mx);
                    outlines.Add(p.z - mz);
                    reach = Math.Max(reach, (float)Math.Sqrt((p.x - mx) * (p.x - mx) + (p.z - mz) * (p.z - mz)));
                }
                ice.floes.Add(new IceMap.Floe
                {
                    x = mx, z = mz, radius = reach, area = area, field = field, first = first, count = line.Count, berg = berg,
                    high = field ? rng.Range(1.1f, 1.9f) : rng.Range(0.65f, 1.15f), shade = rng.NextFloat(),
                });
            }

            var cells = Cells(sites, null, (a, b) =>
            {
                // half a lead: from ≈ 12 m where the ice is whole to ≈ 75 m where it is broken
                float loose = 1f - Whole(seed, 0.5f * (sites[a].x + sites[b].x), 0.5f * (sites[a].z + sites[b].z));
                return 12f + 9f * Pair(seed, a, b) + loose * loose * (18f + 36f * Pair(seed + 1, a, b));
            });
            var made = new bool[sites.Count];
            for (int k = 0; k < sites.Count; k++)
            {
                var cell = cells[k];
                if (cell.Count < 3) continue;
                var s = sites[k];
                bool giant = k < bergOf.Count;
                if (giant && bergOf[k] == 0) continue;
                bool whole = rng.Chance(0.12f + 0.85f * Whole(seed, s.x, s.z)), kept = rng.NextFloat() < Edge(s.x, s.z);
                if (giant || whole && kept)
                {
                    // near a passage or the open water a smaller one may still fit
                    bool done = false;
                    for (float size = 1f; size > (giant ? 0.85f : 0.6f) && !done; size -= 0.12f)
                    {
                        var line = Shaped(cell, s, size, 0.38f * s.r, 11f, 28, 90, seed, 0f);
                        if (!Clear(line, 15f) || Sliver(line, 1.25f)) continue;
                        Add(line, true, giant ? bergOf[k] : 0);
                        done = true;
                    }
                    made[k] = done;
                }
            }

            // no other iceberg stands in a field or against it; the middling floes then keep off the icebergs
            ice.outlines = outlines.ToArray();
            ice.MakeMask();
            ice.bergs.RemoveAll(b =>
            {
                if (b.shape >= IceMap.OrdinaryShapes) return false;
                bool met = ice.FloeAt(b.x, b.z, 8f);
                for (int a = 0; a < 12 && !met; a++)
                    met = ice.FloeAt(b.x + b.Radius * (float)Math.Cos(a * Math.PI / 6), b.z + b.Radius * (float)Math.Sin(a * Math.PI / 6), 8f);
                return met;
            });
            const float Square = 300f;      // ≥ a giant and a middling floe together
            int squares = (int)(ice.size / Square) + 1;
            var standing = new List<IceMap.Berg>[squares * squares];
            int On(float v) => Math.Max(0, Math.Min(squares - 1, (int)((v + half) / Square)));
            foreach (var b in ice.bergs) (standing[On(b.z) * squares + On(b.x)] ??= new List<IceMap.Berg>()).Add(b);
            bool Free(List<P> line)
            {
                Middle(line, out float x, out float z, out _);
                float reach = 0f;
                foreach (var p in line) reach = Math.Max(reach, (p.x - x) * (p.x - x) + (p.z - z) * (p.z - z));
                reach = (float)Math.Sqrt(reach);
                for (int j = Math.Max(0, On(z) - 1); j <= Math.Min(squares - 1, On(z) + 1); j++)
                    for (int i = Math.Max(0, On(x) - 1); i <= Math.Min(squares - 1, On(x) + 1); i++)
                        if (standing[j * squares + i] != null)
                            foreach (var b in standing[j * squares + i])
                            {
                                float dx = b.x - x, dz = b.z - z, need = b.Radius + 5f;
                                if (dx * dx + dz * dz > (reach + need) * (reach + need)) continue;
                                if (dx * dx + dz * dz < need * need) return false;
                                if (Holds(line, b.x, b.z)) return false;
                                foreach (var p in line) if ((p.x - b.x) * (p.x - b.x) + (p.z - b.z) * (p.z - b.z) < need * need) return false;
                            }
                return true;
            }

            for (int k = 0; k < sites.Count; k++)
            {
                var cell = cells[k];
                if (cell.Count < 3 || made[k]) continue;
                float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
                foreach (var p in cell) { x0 = Math.Min(x0, p.x); x1 = Math.Max(x1, p.x); z0 = Math.Min(z0, p.z); z1 = Math.Max(z1, p.z); }
                var bits = Scatter(ref rng, null, x0, z0, x1, z1, (int)((x1 - x0) * (z1 - z0) / 45f), 10f, 46f, 2.1f, null, (x, z) => Within(cell, x, z));
                ulong own = MapHash.Hash(seed, (ulong)k);
                var parts = Cells(bits, cell, (a, b) => 1.2f + 3.5f * Pair(own, a, b) * Pair(own, a, b));
                for (int b = 0; b < bits.Count; b++)
                {
                    var q = bits[b];
                    int c = At(q.x, q.z);
                    bool stays = c >= 0 && !rng.Chance(LostShare) && rng.NextFloat() < Edge(q.x, q.z) * IceGenerator.Smooth(0.15f, 0.6f, ice.density[c] / 255f);
                    if (!stays || parts[b].Count < 3) continue;
                    var line = Shaped(parts[b], q, 1f, 0.3f * q.r, 4.5f, 11, 30, seed, 0.9f);
                    Middle(line, out _, out _, out float area);
                    if (area > 240f && !Sliver(line, 1f) && Clear(line, -60f) && Free(line)) Add(line, false);
                }
            }
            ice.outlines = outlines.ToArray();
        }

        /// <summary>The same number for a and b as for b and a, 0 … 1.</summary>
        static float Pair(ulong seed, int a, int b) => (MapHash.Hash(seed, (ulong)Math.Min(a, b), (ulong)Math.Max(a, b)) >> 40) / 16777216f;

        /// <summary>Places of all sizes, none within another's radius: each at least 0.9 × the two radii from the rest.</summary>
        static List<Site> Scatter(ref MapRandom rng, List<Site> first, float x0, float z0, float x1, float z1, int tries, float least, float most, float power, Func<float, float, float> size, Func<float, float, bool> there)
        {
            var sites = new List<Site>();
            float g = most * 2f;
            if (first != null) foreach (var s in first) g = Math.Max(g, 2f * s.r);
            // the last site of each square, and the one before it: no dictionary, there are a million tries
            int wide = (int)((x1 - x0) / g) + 1, deep = (int)((z1 - z0) / g) + 1;
            var head = new int[wide * deep];
            var before = new List<int>();
            for (int k = 0; k < head.Length; k++) head[k] = -1;
            if (first != null)
                foreach (var s in first)
                {
                    int at = (int)((s.z - z0) / g) * wide + (int)((s.x - x0) / g);
                    before.Add(head[at]);
                    head[at] = sites.Count;
                    sites.Add(s);
                }
            for (int t = 0; t < tries; t++)
            {
                float x = rng.Range(x0, x1), z = rng.Range(z0, z1);
                // the large ones get the first tries, or there is no room for them any more
                float r = least + (most - least) * (float)Math.Pow(rng.NextFloat(), power) * (1f - 0.9f * t / tries);
                if (!there(x, z)) continue;
                if (size != null) r = Math.Max(least * 0.7f, r * size(x, z));
                int ci = (int)((x - x0) / g), cj = (int)((z - z0) / g);
                bool room = true;
                for (int j = Math.Max(0, cj - 1); j <= Math.Min(deep - 1, cj + 1) && room; j++)
                    for (int i = Math.Max(0, ci - 1); i <= Math.Min(wide - 1, ci + 1) && room; i++)
                        for (int k = head[j * wide + i]; k >= 0; k = before[k])
                        {
                            var o = sites[k];
                            float need = 0.9f * (r + o.r);
                            if ((o.x - x) * (o.x - x) + (o.z - z) * (o.z - z) < need * need) { room = false; break; }
                        }
                if (!room) continue;
                before.Add(head[cj * wide + ci]);
                head[cj * wide + ci] = sites.Count;
                sites.Add(new Site { x = x, z = z, r = r });
            }
            return sites;
        }

        /// <summary>Each site's cell of the power diagram, drawn in by <paramref name="gap"/> from each neighbour; inside
        /// <paramref name="within"/> (convex) or, without it, no farther than 1.5 radii.</summary>
        static List<P>[] Cells(List<Site> sites, List<P> within, Func<int, int, float> gap)
        {
            var cells = new List<P>[sites.Count];
            float most = 0f;
            foreach (var s in sites) most = Math.Max(most, s.r);
            float g = Math.Max(1f, most * 2f);
            var grid = new Dictionary<(int, int), List<int>>();
            for (int k = 0; k < sites.Count; k++)
            {
                var key = ((int)Math.Floor(sites[k].x / g), (int)Math.Floor(sites[k].z / g));
                if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<int>();
                l.Add(k);
            }
            System.Threading.Tasks.Parallel.For(0, sites.Count, MapThreads.Options, k =>
            {
                var s = sites[k];
                var cell = new List<P>();
                const int N = 12;
                for (int i = 0; i < N; i++)
                {
                    float a = i * 2f * (float)Math.PI / N;
                    cell.Add(new P(s.x + 1.5f * s.r * (float)Math.Cos(a), s.z + 1.5f * s.r * (float)Math.Sin(a)));
                }
                if (within != null)
                    for (int i = 0; i < within.Count; i++)
                    {
                        P a = within[i], b = within[(i + 1) % within.Count];
                        float nx = b.z - a.z, nz = a.x - b.x;      // out of it: the outlines go anticlockwise
                        cell = Cut(cell, nx, nz, nx * a.x + nz * a.z);
                    }
                int ci = (int)Math.Floor(s.x / g), cj = (int)Math.Floor(s.z / g);
                for (int j = cj - 2; j <= cj + 2; j++)
                    for (int i = ci - 2; i <= ci + 2; i++)
                        if (grid.TryGetValue((i, j), out var l))
                            foreach (int o in l)
                            {
                                if (o == k) continue;
                                var t = sites[o];
                                float dx = t.x - s.x, dz = t.z - s.z, d2 = dx * dx + dz * dz, d = (float)Math.Sqrt(d2);
                                if (d > 1.5f * (s.r + t.r) + 80f || d < 1e-3f) continue;
                                float at = (d2 + s.r * s.r - t.r * t.r) / (2f * d) - gap(k, o);
                                cell = Cut(cell, dx / d, dz / d, (dx * s.x + dz * s.z) / d + at);
                            }
                cells[k] = cell;
            });
            return cells;
        }

        /// <summary>What of a convex outline lies at n · p ≤ most.</summary>
        static List<P> Cut(List<P> line, float nx, float nz, float most)
        {
            bool all = true;
            foreach (var p in line) if (nx * p.x + nz * p.z > most) { all = false; break; }
            if (all) return line;
            var left = new List<P>(line.Count + 1);
            for (int i = 0; i < line.Count; i++)
            {
                P a = line[i], b = line[(i + 1) % line.Count];
                float da = nx * a.x + nz * a.z - most, db = nx * b.x + nz * b.z - most;
                if (da <= 0f) left.Add(a);
                if (da <= 0f != db <= 0f) left.Add(new P(a.x + (b.x - a.x) * da / (da - db), a.z + (b.z - a.z) * da / (da - db)));
            }
            return left;
        }

        /// <summary>A cell worn round: corners cut by up to <paramref name="corner"/> m, points about <paramref name="step"/> m
        /// apart, all bent by one slow noise — neighbours bend together and do not meet.</summary>
        static List<P> Shaped(List<P> cell, in Site s, float size, float corner, float step, int least, int most, ulong seed, float ragged)
        {
            var line = new List<P>(cell.Count);
            foreach (var p in cell) line.Add(new P(s.x + (p.x - s.x) * size, s.z + (p.z - s.z) * size));
            for (int pass = 0; pass < 3; pass++)
            {
                var cut = new List<P>(line.Count * 2);
                for (int i = 0; i < line.Count; i++)
                {
                    P a = line[i], b = line[(i + 1) % line.Count];
                    float len = (float)Math.Sqrt((b.x - a.x) * (b.x - a.x) + (b.z - a.z) * (b.z - a.z));
                    float t = pass == 0 ? Math.Min(0.33f, corner / Math.Max(len, 0.01f)) : 0.25f;
                    cut.Add(new P(a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t));
                    cut.Add(new P(b.x + (a.x - b.x) * t, b.z + (a.z - b.z) * t));
                }
                line = cut;
            }
            float round = 0f;
            for (int i = 0; i < line.Count; i++) round += Far(line[i], line[(i + 1) % line.Count]);
            int n = Math.Max(least, Math.Min(most, (int)(round / step)));
            var even = new List<P>(n);
            float walked = 0f, next = 0f;
            for (int i = 0; i < line.Count && even.Count < n; i++)
            {
                P a = line[i], b = line[(i + 1) % line.Count];
                float len = Far(a, b);
                while (even.Count < n && next <= walked + len)
                {
                    float t = len > 1e-4f ? (next - walked) / len : 0f;
                    even.Add(Bent(a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t, seed, ragged));
                    next += round / n;
                }
                walked += len;
            }
            return even;
        }

        static float Far(P a, P b) => (float)Math.Sqrt((b.x - a.x) * (b.x - a.x) + (b.z - a.z) * (b.z - a.z));

        static P Bent(float x, float z, ulong seed, float ragged)
        {
            float bx = 28f * Noise2D.Simplex(seed + 21, x / 300f, z / 300f) + 6f * Noise2D.Simplex(seed + 22, x / 75f, z / 75f);
            float bz = 28f * Noise2D.Simplex(seed + 23, x / 300f, z / 300f) + 6f * Noise2D.Simplex(seed + 24, x / 75f, z / 75f);
            if (ragged > 0f)
            {
                bx += ragged * Noise2D.Simplex(seed + 25, x / 15f, z / 15f);
                bz += ragged * Noise2D.Simplex(seed + 26, x / 15f, z / 15f);
            }
            return new P(x + bx, z + bz);
        }

        static void Middle(List<P> line, out float x, out float z, out float area)
        {
            double sum = 0, sx = 0, sz = 0;
            P o = line[0];      // near it: the map's coordinates are large
            for (int i = 0; i < line.Count; i++)
            {
                P a = line[i], b = line[(i + 1) % line.Count];
                double ax = a.x - o.x, az = a.z - o.z, bx = b.x - o.x, bz = b.z - o.z, c = ax * bz - bx * az;
                sum += c; sx += (ax + bx) * c; sz += (az + bz) * c;
            }
            area = (float)(sum * 0.5);
            x = o.x + (Math.Abs(sum) > 1e-6 ? (float)(sx / (3.0 * sum)) : 0f);
            z = o.z + (Math.Abs(sum) > 1e-6 ? (float)(sz / (3.0 * sum)) : 0f);
        }

        /// <summary>Is it thin or pointed: its area under <paramref name="least"/> × its reach² (a disc has π); or bent so far in that its middle does not see all of its edge (IceSheets draws a fan).</summary>
        static bool Sliver(List<P> line, float least)
        {
            Middle(line, out float x, out float z, out float area);
            float far = 0f;
            foreach (var p in line) far = Math.Max(far, (p.x - x) * (p.x - x) + (p.z - z) * (p.z - z));
            if (area < least * far) return true;
            for (int i = 0; i < line.Count; i++)
            {
                P a = line[i], b = line[(i + 1) % line.Count];
                if ((a.x - x) * (b.z - z) - (b.x - x) * (a.z - z) <= 0f) return true;
            }
            return false;
        }

        static bool Holds(List<P> line, float x, float z)
        {
            bool inside = false;
            for (int i = 0, j = line.Count - 1; i < line.Count; j = i++)
                if (line[i].z > z != line[j].z > z && x < line[i].x + (line[j].x - line[i].x) * (z - line[i].z) / (line[j].z - line[i].z)) inside = !inside;
            return inside;
        }

        static bool Within(List<P> line, float x, float z)
        {
            for (int i = 0; i < line.Count; i++)
            {
                P a = line[i], b = line[(i + 1) % line.Count];
                if ((b.x - a.x) * (z - a.z) - (b.z - a.z) * (x - a.x) < 0f) return false;
            }
            return true;
        }
    }
}
