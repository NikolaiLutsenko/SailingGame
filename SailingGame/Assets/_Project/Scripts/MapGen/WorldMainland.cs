using System;
using System.Collections.Generic;
using static SailingGame.MapGen.SeabedFields;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The mainland (#362): a plain cut by its own rivers, low ranges where the island arc runs ashore, a great river's
    /// delta. The land grows from a drainage net (the larger a river's catchment, the gentler its slope), then the sea
    /// rises and drowns the valleys: estuaries on the plain, rias in the hills. The harbours of the city and the mine are
    /// such valleys. Lengths in km; it lies along y = 0 and the world is turned afterwards.
    /// </summary>
    sealed class WorldMainland
    {
        const int N = WorldSeabed.N, H = 240, W = N / 2;    // the net: cells of 500 m, the back 120 km
        const float C = WorldSeabed.C, G = 2f * C;
        const float Rise = 13f;                            // metres that the sea has risen by
        const byte Marsh = WorldSeabed.Marsh, Spit = WorldSeabed.Spit, Land = WorldSeabed.Land;

        /// <summary>Way off the shore, km, below 0 on land; heights of the land and its drowned valleys, m (−99: none).</summary>
        public float[] off, ground;
        public byte[] mark;
        /// <summary>Where the delta begins.</summary>
        public Pt apex;
        public readonly List<Pt> havens = new List<Pt>();

        readonly float[] d, D, n8, n5, n45, n14;
        readonly bool[] marsh = new bool[N * N];
        readonly float[] outX = new float[H * W], outY = new float[H * W];
        readonly List<Pt> trunk, city, mine;
        float head;
        MapRandom r;

        struct Arm { public List<Pt> line; public float width; public int level; public bool main; }
        struct Tip { public Pt p; public float ang; public bool main; }
        readonly List<Arm> arms = new List<Arm>();
        readonly List<Tip> tips = new List<Tip>();

        // the net: for every cell the next one down to the sea, the cells from the sea up, the catchment in km²
        int[] down;
        List<int> order;

        static int Cell(float v, int n) => (int)Clamp(v, 0, n - 1);
        int At(Pt p) => Cell(p.y / G, H) * W + Cell(p.x / G, W);
        static int Fine(Pt p) => Cell(p.y / C, N) * N + Cell(p.x / C, N);

        /// <param name="rough">about how far off the shore a cell is, below 0 on land</param>
        /// <param name="crest">how far from the island arc's crest, below 0 inside it</param>
        public WorldMainland(ulong seed, float[] rough, float[] crest, float[] n8, float[] n5, float[] n45, float[] n14, float cx, float a)
        {
            r = new MapRandom(seed);
            d = rough; D = crest; this.n8 = n8; this.n5 = n5; this.n45 = n45; this.n14 = n14;
            float side = r.Sign();                         // the mine's end of the arc
            float Range(int i, int j, int k) { float q = D[k] / 8f; return Math.Abs(j * C - cx) > 0.6f * a ? Exp(-q * q) : 0f; }
            Rows(N, i => { if (i * C < 75f) for (int j = 0; j < N; j++) d[i * N + j] -= 8f * Range(i, j, i * N + j); });   // the ranges run out as capes to meet the arc

            // the shore's general run
            var wide = Finer(Blur(Thin(d, N, 4, N / 4), N / 4, N / 4, 14f), N / 4, N / 4, 2);
            Rows(H, i =>
            {
                for (int j = 0; j < W; j++)
                {
                    float gx = wide[i * W + Math.Min(W - 1, j + 1)] - wide[i * W + Math.Max(0, j - 1)], gy = wide[(i + 1) * W + j] - wide[Math.Max(0, i - 1) * W + j], l = Hypot(gx, gy) + 1e-6f;
                    outX[i * W + j] = gx / l; outY[i * W + j] = gy / l;
                }
            });
            float[] dq = Thin(d, N, 2, H), q8 = Thin(n8, N, 2, H), q5 = Thin(n5, N, 2, H), q45 = Thin(n45, N, 2, H), q14 = Thin(n14, N, 2, H), Dq = Thin(D, N, 2, H);
            float Ahead(int k, float far) => dq[Cell((k / W * G + far * outY[k]) / G, H) * W + Cell((k % W * G + far * outX[k]) / G, W)];

            var land = new bool[H * W];                    // up to the old shore, before the sea rose
            var stone = new float[H * W];
            for (int k = 0; k < land.Length; k++)
            {
                land[k] = dq[k] < 5f + 1.2f * q8[k];
                stone[k] = Exp(1.5f * (0.6f * q8[k] + 0.55f * q5[k] + 0.35f * Normal(ref r)));
            }
            var area = Drain(land, stone);

            // the great river comes over the back edge and leaves near the wanted place, with open sea before it
            float want = cx - side * 0.45f * a, best = float.MaxValue;
            int spring = -1, cut = 0;
            List<Pt> river = null;
            for (int j = (int)((want - 55f) / G); j < (int)((want + 55f) / G); j += 4)
            {
                if (j <= 4 || j >= W - 4 || !land[W + j]) continue;
                var w = Way(W + j);
                int k = w.FindIndex(p => dq[At(p)] > -4.5f);
                if (k < 0) continue;
                int c = At(w[k]);
                float miss = Math.Abs(w[k].x - want) + 0.4f * Math.Abs(w[0].x - want) + 4f * Math.Max(0f, -Math.Min(Ahead(c, 18f) - 13f, Ahead(c, 32f) - 24f));
                if (miss < best) { best = miss; spring = W + j; river = w; cut = k; }
            }
            trunk = Smooth(river.GetRange(0, cut + 1), 6); apex = river[cut];
            var own = new double[H * W];
            for (int k = 0; k < own.Length; k++) own[k] = G * G;
            own[spring] = 30000;
            area = Gather(own);

            // a plain, a few bluffs, and low ranges where the arc runs ashore; every river carries off what its land rises by
            var z = new float[H * W];
            foreach (int k in order)
            {
                int p = down[k];
                if (p < 0) continue;
                float y = k / W * G, x = k % W * G, far = Hypot(x - apex.x, y - apex.y);
                float hills = Range(0, k % W * 2, k / W * 2 * N + k % W * 2) * Clamp((78f - y) / 20f, 0f, 1f), bluff = far > 40f ? Clamp((q14[k] - 1.1f) * 2.2f, 0f, 1f) : 0f;
                float uplift = Math.Max(3f, (10f + 3f * q45[k] + 30f * bluff + 115f * hills) * (1f - 0.65f * Exp(-(far / 26f) * (far / 26f))));
                float run = k / W != p / W && k % W != p % W ? 1.414f * G : G;
                z[k] = z[p] + Math.Min(uplift * (float)Math.Pow(area[k], -0.45), 260f) * run;
            }

            // harbours: large drowned valleys, one amid the shore, one under the range on the inner sea's side
            List<Pt> Valley(Func<int, float> score, float inland, float sink, float width)
            {
                int m = -1;
                float top = float.MinValue;
                for (int k = 0; k < z.Length; k++)
                {
                    if (dq[k] <= -4f || dq[k] >= -1f || k / W * G <= 16f || !land[k]) continue;
                    float s = score(k) - 0.5f * Math.Max(0f, 11f - Ahead(k, 15f));
                    if (s > top) { top = s; m = k; }
                }
                for (float far = 0f; far < inland; far += G)        // up along the largest stream
                {
                    int next = -1;
                    for (int di = -1; di <= 1; di++) for (int dj = -1; dj <= 1; dj++)
                    {
                        int q = m + di * W + dj;
                        if (q >= 0 && q < down.Length && down[q] == m && (next < 0 || area[q] > area[next])) next = q;
                    }
                    if (next < 0 || next / W < 24 || area[next] < 1.5) break;
                    m = next;
                }
                var way = Smooth(Way(m), 4);
                var near = new Near(way, width * 4f, G, H, W);
                near.Each(W, (k, s, t) => { s *= (1f + 0.25f * q8[k]) / width; z[k] -= sink * Exp(-s * s); });
                return way;
            }
            float Far(int k) => Hypot(k % W * G - apex.x, k / W * G - apex.y);
            city = Valley(k => (float)Math.Log(area[k]) - Sq((k % W * G - cx) / 16f) - (Far(k) > 48f ? 0f : 1e6f), 9f, 21f, 6f);
            mine = Valley(k => { float s = (k % W * G - cx) * side > 0f ? Exp(-Sq((Dq[k] + 15f) / 5f)) : 0f; return (float)Math.Log(area[k]) + 9f * s - (s > 0.1f ? 0f : 1e5f); }, 5f, 34f, 1.7f);

            var up = Finer(Blur(z, H, W, 0.7f), H, W, 2);
            var solid = new float[H * W];
            for (int k = 0; k < solid.Length; k++) solid[k] = land[k] ? 1f : 0f;
            solid = Finer(solid, H, W, 2);
            ground = new float[N * N];
            Rows(N, i =>
            {
                for (int k = i * N; k < (i + 1) * N; k++)
                {
                    ground[k] = i < 2 * H && solid[k] > 0.5f ? up[k] + 0.9f * n5[k] + 1.2f * n8[k] - Rise : -99f;
                    if (i * C < 5f) ground[k] = Math.Max(ground[k], 4f);
                }
            });
            Delta();

            var dry = new bool[N * N]; var wet = new bool[N * N];
            for (int k = 0; k < dry.Length; k++) wet[k] = !(dry[k] = ground[k] > 0f);
            float[] sea = Away(dry, N), inland_ = Away(wet, N);
            off = new float[N * N]; mark = new byte[N * N];
            for (int k = 0; k < off.Length; k++)
            {
                off[k] = dry[k] ? -inland_[k] * C : sea[k] * C;
                mark[k] = !dry[k] ? (byte)0 : marsh[k] ? Marsh : Land;
            }
        }

        static float Sq(float v) => v * v;

        /// <summary>The net itself: ways to the sea over uneven ground, drawn together by the rivers already there.</summary>
        double[] Drain(bool[] land, float[] stone)
        {
            var shore = new List<int>();
            for (int k = 0; k < land.Length; k++)
                if (!land[k] && (k >= W && land[k - W] || k < land.Length - W && land[k + W] || k % W > 0 && land[k - 1] || k % W < W - 1 && land[k + 1])) shore.Add(k);
            var own = new double[H * W];
            for (int k = 0; k < own.Length; k++) own[k] = G * G;
            var area = new double[H * W];
            for (int k = 0; k < area.Length; k++) area[k] = 1;
            var cost = new float[H * W];
            for (int turn = 0; turn < 3; turn++)
            {
                for (int k = 0; k < cost.Length; k++) cost[k] = land[k] ? stone[k] / (float)Math.Pow(area[k], 0.3) : float.PositiveInfinity;
                foreach (int k in shore) cost[k] = stone[k] / (float)Math.Pow(area[k], 0.3);
                var ways = new Ways(cost, H, W, shore);
                down = ways.next; order = ways.order;
                area = Gather(own);
            }
            return area;
        }

        /// <summary>What flows through every cell when each gives its own.</summary>
        double[] Gather(double[] own)
        {
            var all = (double[])own.Clone();
            for (int q = order.Count - 1; q >= 0; q--) if (down[order[q]] >= 0) all[down[order[q]]] += all[order[q]];
            return all;
        }

        List<Pt> Way(int k)
        {
            var way = new List<Pt>();
            for (; k >= 0; k = down[k]) way.Add(new Pt((k % W + 0.5f) * G, (k / W + 0.5f) * G));
            return way;
        }

        /// <summary>The river's own plain, bulging out to sea and merged softly with the shore; its arms.</summary>
        void Delta()
        {
            int at = At(apex);
            float ax = outX[at], ay = outY[at];
            head = (float)Math.Atan2(ax, ay);
            var plain = new bool[N * N]; var rim = new float[N * N];
            Rows(N, i =>
            {
                for (int j = 0, k = i * N; j < N; j++, k++)
                {
                    float dx = j * C - apex.x, dy = i * C - apex.y, v = dx * ax + dy * ay, u = dx * ay - dy * ax;
                    if (Hypot(dx, dy) >= 48f) continue;
                    float body = (Hypot(u / 25f, (v - 1f) / 17f) - 1f) * 16f + 1.5f * n8[k] + 1.2f * n14[k];
                    if (body >= 16f) continue;
                    // a soft union of the shore and the delta's body
                    rim[k] = -4f * (float)Math.Log(Math.Exp(-Clamp(d[k], -60f, 60f) / 4.0) + Math.Exp(-Clamp(body, -60f, 60f) / 4.0));
                    plain[k] = rim[k] < 0f && ground[k] < 3.5f + 30f * Clamp((-1f - body) / 5f, 0f, 1f) * Clamp((v + 3f) / 5f, 0f, 1f);
                    marsh[k] = plain[k];
                }
            });
            new Near(trunk, 9f, C, N, N).Each(N, (k, s, t) => { if (s < 4.5f + 1.5f * n8[k] && ground[k] < 7f) marsh[k] = true; });
            for (int k = 0; k < ground.Length; k++)
                if (marsh[k]) ground[k] = plain[k] && rim[k] > -14f && n5[k] + 0.5f * n8[k] > 1.55f ? -1.2f : Math.Max(1.2f + 0.4f * n5[k], 0.4f);

            int lead = r.Range(0, 3);
            for (int k = 0; k < 3; k++)
                Grow(apex, k == 0 ? -0.7f : k == 2 ? 0.7f : r.Range(-0.15f, 0.15f), r.Range(9f, 13f), k == lead ? 0.95f : 0.5f, 0, k == lead);
        }

        void Grow(Pt p, float ang, float length, float width, int level, bool main)
        {
            var line = new List<Pt> { p };
            float bias = 0.03f * Normal(ref r);
            for (int k = 0; k < (int)length; k++)
            {
                ang = (main ? 0.9f : 0.965f) * ang + 0.1f * Normal(ref r) + bias;     // every arm seeks the sea
                p = new Pt(p.x + (float)Math.Sin(head + ang), p.y + (float)Math.Cos(head + ang));
                line.Add(p);
            }
            arms.Add(new Arm { line = Smooth(line, 3), width = width, main = main, level = level });
            if (level < 2 && (main || r.Chance(0.8f)))
            {
                float f = r.Range(0.25f, 0.5f), g = r.Range(0.25f, 0.5f);
                bool left = main && f < g, right = main && f >= g;
                Grow(p, ang - f, r.Range(9f, 15f), width * (left ? 1f : 0.72f), level + 1, left);
                Grow(p, ang + g, r.Range(9f, 15f), width * (right ? 1f : 0.72f), level + 1, right);
            }
            else tips.Add(new Tip { p = p, ang = ang, main = main });
        }

        /// <summary>A way into a harbour: its line, where on it the open sea begins, its depth and half-width.</summary>
        struct Road { public byte code; public List<Pt> line; public float mouth, deep, wide; }

        /// <summary>The cheapest way from every cell of 500 m to the deep inner sea: off the shore, round the plateau and
        /// not across the island arc. Searched, not steered: a bay or a bank before the harbour cannot trap it.</summary>
        Ways ToDeep(float[] h, byte[] plateau)
        {
            const int M = N / 2;
            var deep = new bool[M * M];
            var cost = new float[M * M];
            for (int i = 0; i < M; i++)
                for (int j = 0; j < M; j++)
                {
                    int k = i * 2 * N + j * 2, q = i * M + j;
                    deep[q] = h[k] < -28f && D[k] < -16f && plateau[k] == 0;
                    cost[q] = 1f + (off[k] < 0f ? 60f : 8f * Exp(-off[k] / 2f)) + (plateau[k] != 0 ? 10f : 0f) + 0.3f * Math.Max(0f, D[k] + 17f)
                              + (h[k] > -3f ? 1f : 0f) + 0.5f * Math.Abs(n8[k]);
                }
            var size = Label(deep, M, M, false, out var part);
            int sea = 1;
            for (int k = 2; k < size.Length; k++) if (size[k] > size[sea]) sea = k;
            var starts = new List<int>();
            for (int k = 0; k < part.Length; k++) if (part[k] == sea) starts.Add(k);
            return new Ways(cost, M, M, starts);
        }

        /// <summary>From a harbour's head down its valley and out to the open sea.</summary>
        Road Approach(List<Pt> way, Ways sea, byte code, float deep, float wide)
        {
            const int M = N / 2;
            var line = new List<Pt>(way);
            var p = line[line.Count - 1];
            for (int k = sea.next[Cell(p.y / G, M) * M + Cell(p.x / G, M)]; k >= 0; k = sea.next[k]) line.Add(new Pt(k % M * G, k / M * G));
            return new Road { code = code, line = Smooth(line, 7), mouth = way.Count / (float)line.Count, deep = deep, wide = wide };
        }

        /// <summary>Everything the river and the waves have laid on the sea's floor, and the ways into the harbours.</summary>
        public void Finish(float[] h, float[] shelf, byte[] plateau)
        {
            // the delta's front and its fingers of levees
            var net = new float[N * N];
            for (int k = 0; k < net.Length; k++) net[k] = 99f;
            var near = new List<Near>();
            foreach (var a in arms)
            {
                var on = new Near(a.line, 27f, C, N, N);
                near.Add(on);
                float fade = a.level == 2 ? 2.6f : 0f;
                on.Each(N, (k, s, t) => net[k] = Math.Min(net[k], s + fade * t));
            }
            var ax = new[] { 0f, 5f, 9f, 14f, 20f, 27f }; var ay = new[] { -1.5f, -3.5f, -9f, -26f, -300f, -2200f };
            var hill = new bool[N * N];
            Rows(N, i =>
            {
                for (int k = i * N; k < (i + 1) * N; k++)
                {
                    if (net[k] < 27f && h[k] < 0f && mark[k] == 0) h[k] = Math.Max(h[k], Interp(net[k], ax, ay));
                    if (net[k] < 2.6f + 1.2f * n8[k] && h[k] < 1.2f && mark[k] != Land) { h[k] = n5[k] + 0.4f * n8[k] > 0.8f ? -1.1f : 1.2f; mark[k] = Marsh; }
                    hill[k] = mark[k] == Land && h[k] > 4f;             // lesser arms do not cut through hills
                }
            });
            for (int q = 0; q < arms.Count; q++)
            {
                var a = arms[q];
                float fade = a.level == 2 ? 0.45f : 0f;
                near[q].Each(N, (k, s, t) => { if (s < a.width + 0.7f - fade * t) { h[k] = Math.Max(h[k], 2f); if (mark[k] != Land) mark[k] = Marsh; } });
            }
            for (int q = 0; q < arms.Count; q++)
            {
                var a = arms[q];
                near[q].Each(N, (k, s, t) => { if (s < a.width * (1f - 0.15f * t) && (a.main || !hill[k])) h[k] = Math.Min(h[k], a.main ? -7.2f : -4.3f); });
            }
            new Near(trunk, 3f, C, N, N).Each(N, (k, s, t) => { if (s < 1f + 0.12f * n8[k]) h[k] = -7.4f; });
            List<Pt> mouth = null;
            foreach (var tip in tips)                      // the bars before the mouths
            {
                var line = new List<Pt> { tip.p };
                float ang = tip.ang;
                for (int k = 0; k < (tip.main ? 45 : 5); k++)
                {
                    var p = line[k];
                    line.Add(new Pt(p.x + (float)Math.Sin(head + ang), p.y + (float)Math.Cos(head + ang)));
                    if (tip.main) ang *= 0.85f;
                }
                if (tip.main) mouth = line;
                bool main = tip.main;
                new Near(line, 3f, C, N, N).Each(N, (k, s, t) => { if (s < (main ? 0.8f : 0.5f)) h[k] = Math.Min(h[k], main ? -6.3f : -2.9f); });
            }

            var sea = ToDeep(h, plateau);
            var roads = new[] { Approach(city, sea, WorldSeabed.City, -11f, 1.25f), Approach(mine, sea, WorldSeabed.Mine, -9.8f, 1f) };
            Bars(h, shelf, net, roads, mouth);
            foreach (var q in roads) Open(q, h);
            Mark(apex, WorldSeabed.Mouth);

            // free havens along the great arm: up the river in the plain, then down to the mouth
            var great = new List<Pt>();
            foreach (var a in arms) if (a.main) great.AddRange(a.line);
            havens.Add(Along(trunk, 14f, true));
            foreach (float part in new[] { 0.28f, 0.62f, 0.95f }) havens.Add(Along(great, part, false));
        }

        /// <summary>Waves build bars along the low shore, smooth across its bays; quiet sounds lie behind.</summary>
        void Bars(float[] h, float[] shelf, float[] net, Road[] roads, List<Pt> mouth)
        {
            var dry = new float[N * N];
            for (int k = 0; k < dry.Length; k++) dry[k] = h[k] > 0f && mark[k] > 0 ? 1f : 0f;
            var soft = Blur(dry, N, N, 14f);
            var whole = new bool[N * N];
            for (int k = 0; k < whole.Length; k++) whole[k] = soft[k] > 0.42f;
            var ds = Away(whole, N);
            var ways = new float[N * N];
            for (int k = 0; k < ways.Length; k++) ways[k] = 99f;
            foreach (var q in roads) new Near(q.line, 14f, C, N, N).Each(N, (k, s, t) => ways[k] = Math.Min(ways[k], s * 1.25f / q.wide));
            new Near(mouth, 14f, C, N, N).Each(N, (k, s, t) => ways[k] = Math.Min(ways[k], s * 3f));     // no bar shuts the great mouth
            const int M = N / 4;
            var high = new float[M * M];
            for (int i = 0; i < M; i++) for (int j = 0; j < M; j++) { int k = i * 4 * N + j * 4; high[i * M + j] = mark[k] == Land ? h[k] : 0f; }
            high = Finer(Blur(Largest(high, M, 6), M, M, 5f), M, M, 4);
            Rows(N, i =>
            {
                if (i * C >= 110f) return;
                for (int k = i * N; k < (i + 1) * N; k++)
                {
                    if (h[k] >= 0f || high[k] * (1f + 0.2f * n8[k]) >= 90f || shelf[k] <= 8f || net[k] <= 5f || ways[k] <= 9f || n45[k] <= -0.9f) continue;
                    float s = ds[k] * C, bar = 3f + 1.1f * n45[k];
                    if (s > 0f && s < bar) h[k] = Math.Abs(n14[k] - 0.35f * n8[k]) < 0.12f ? -4.3f : Clamp(-2.4f + 0.8f * n5[k], -3.8f, -0.9f);
                    if (Math.Abs(s - bar) >= 0.38f + 0.2f * Clamp(n8[k] + 0.8f, 0f, 1.4f) || h[k] <= -40f) continue;
                    if (n14[k] > 1f) h[k] = -4.6f; else { h[k] = 2.5f; mark[k] = Spit; }
                }
            });
        }

        /// <summary>The way in: down the drowned valley, then a broad roadstead free of bars and reefs, wider towards the sea.</summary>
        void Open(Road q, float[] h)
        {
            new Near(q.line, 14f, C, N, N).Each(N, (k, s, t) =>
            {
                bool land = mark[k] == Land;
                float broad = q.wide * Math.Max(1f + 0.22f * n8[k], 0.95f);
                if (s < broad) h[k] = Math.Min(h[k], q.deep);
                else if (s < 2.6f * broad && h[k] < 0f && h[k] > q.deep)          // the sides slope up, not a trench
                    h[k] = Math.Min(h[k], q.deep + (-2.2f - q.deep) * (s - broad) / (1.6f * broad) + 0.8f * n5[k]);
                float fan = q.wide * (1.6f + 2.2f * Clamp((t - q.mouth) / Math.Max(0.05f, 1f - q.mouth) * 2f, 0f, 1f)) + 0.5f * n8[k];
                if (s < fan && t > q.mouth && !land && h[k] > -10f) { h[k] = -10f - 0.7f * Math.Abs(n8[k]); mark[k] = 0; }
            });
            Mark(q.line[3], q.code);
        }

        void Mark(Pt p, byte code)
        {
            int k = Fine(p);
            for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) mark[k + i * N + j] = code;
        }

        /// <summary>The point at a share of the line's length, or so many km before its end.</summary>
        static Pt Along(List<Pt> line, float at, bool back)
        {
            var run = new float[line.Count];
            for (int k = 1; k < run.Length; k++) run[k] = run[k - 1] + Hypot(line[k].x - line[k - 1].x, line[k].y - line[k - 1].y);
            float far = back ? Math.Max(0f, run[run.Length - 1] - at) : run[run.Length - 1] * at;
            int q = Array.FindIndex(run, v => v >= far);
            return line[q < 0 ? line.Count - 1 : q];
        }
    }
}
