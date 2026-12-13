using System;
using System.Collections.Generic;
using V3 = System.Numerics.Vector3;
using V4 = System.Numerics.Vector4;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The shapes of the icebergs, ordinary and giant (MECHANICS.md M21.2), after the real classes: tabular, tilted tabular, dry-dock (a
    /// slot between two walls), pinnacles, blocky, wedge, dome. Straight-faced pieces put together and cut out of each
    /// other as a field of distances, then a mesh round it; the waterline may go in as well as out. Unit size as
    /// World/BergShape: the waterline reaches 1 from the centre, y = 0 is the sea. Pure C#, any thread.
    /// </summary>
    public sealed class BergForge
    {
        /// <summary>The ordinary ones first (their meshes are light: there are thousands), then the giants.</summary>
        public const int Ordinary = 16, Count = 32;
        static readonly int[] Kinds =
        {
            0, 0, 1, 2, 2, 3, 3, 3, 1, 4, 4, 4, 5, 5, 6, 6,
            0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 1, 4, 4, 5, 5, 6,
        };
        /// <summary>Levels of detail.</summary>
        public const int Lods = 3;
        /// <summary>Only the finest level is made: the battle needs no more (balls, outline, mass). Set by the arena before the first shape (M20.2).</summary>
        public static bool FinestOnly;
        static readonly float[] OrdinarySteps = { 0.1f, 0.18f, 0.29f }, GiantSteps = { 0.05f, 0.072f, 0.17f };

        /// <summary>The triangles' corners (three a triangle, Unity's winding) and a normal for each triangle: a list for each level of detail.</summary>
        public readonly List<V3>[] corners = new List<V3>[Lods], normals = new List<V3>[Lods];
        /// <summary>The outline at the sea, x and z (as Vector3, y = 0).</summary>
        public List<V3> waterline;
        public float top, volumeAbove;

        const float Reach = 1.4f, Below = 0.25f, Above = 1.1f, Deep = 2f;

        readonly List<V4[]> adds = new List<V4[]>(), cuts = new List<V4[]>();
        ulong seed;
        Field solid;        // the finest one: what a ball strikes
        float scale = 1f;
        V3 middle;          // of the waterline, before it is moved to the centre

        static readonly Lazy<BergForge[]> all = new Lazy<BergForge[]>(() =>
        {
            var made = new BergForge[Count];
            System.Threading.Tasks.Parallel.For(0, Count, SailingGame.MapGen.MapThreads.Options, i => made[i] = Make(i));
            return made;
        });
        /// <summary>All of them, made once (≈ 0.4 s: the map's worker thread asks first).</summary>
        public static BergForge[] All => all.Value;

        sealed class Field
        {
            public float step;
            public int n, ny, sea;      // along x and z; along y; the layer at the sea
            public float[] d;           // < 0 inside
            public int At(int i, int j, int k) => (k * ny + j) * n + i;
            public V3 Place(int i, int j, int k) => new V3(i * step - Reach, (j - sea) * step, k * step - Reach);
        }

        /// <summary>Is the spot (unit space) in the ice?</summary>
        public bool Inside(float x, float y, float z)
        {
            int i = (int)Math.Floor((x / scale + middle.X + Reach) / solid.step + 0.5f), j = (int)Math.Floor(y / scale / solid.step + 0.5f) + solid.sea,
                k = (int)Math.Floor((z / scale + middle.Z + Reach) / solid.step + 0.5f);
            return i >= 0 && j >= 0 && k >= 0 && i < solid.n && j < solid.ny && k < solid.n && solid.d[solid.At(i, j, k)] < 0f;
        }

        public static BergForge Make(int index)
        {
            var b = new BergForge { seed = MapHash.Hash(0x61A27BE2UL, (ulong)index) };
            var rng = new MapRandom(b.seed);
            b.Design(Kinds[index % Count], ref rng);
            int levels = FinestOnly ? 1 : Lods;
            var fields = new Field[levels];
            for (int i = 0; i < levels; i++) fields[i] = b.Sample((index < Ordinary ? OrdinarySteps : GiantSteps)[i]);
            var fine = fields[0];
            b.solid = fine;
            b.waterline = Outline(fine);
            V3 lo = b.waterline[0], hi = lo;
            foreach (var p in b.waterline) { lo = V3.Min(lo, p); hi = V3.Max(hi, p); }
            b.middle = (lo + hi) * 0.5f;
            float r = 0.01f;
            for (int i = 0; i < b.waterline.Count; i++)
            {
                b.waterline[i] -= b.middle;
                r = Math.Max(r, b.waterline[i].Length());
            }
            b.scale = 1f / r;
            for (int i = 0; i < b.waterline.Count; i++) b.waterline[i] *= b.scale;
            int inside = 0;
            for (int k = 0; k < fine.n; k++)
                for (int j = fine.sea; j < fine.ny; j++)
                    for (int i = 0; i < fine.n; i++)
                        if (fine.d[fine.At(i, j, k)] < 0f) inside++;
            float cell = fine.step * b.scale;
            b.volumeAbove = inside * cell * cell * cell;
            for (int i = 0; i < levels; i++) Skin(fields[i], b.scale, b.middle, b.corners[i] = new List<V3>(), b.normals[i] = new List<V3>());
            if (!FinestOnly) b.Keel(index < Ordinary ? 12 : 20);
            foreach (var p in b.corners[0]) b.top = Math.Max(b.top, p.Y);
            b.tops = new float[fine.n * fine.n];
            for (int k = 0; k < fine.n; k++)
                for (int i = 0; i < fine.n; i++)
                {
                    float y = -1f;
                    for (int j = fine.ny - 1; j >= fine.sea; j--)
                        if (fine.d[fine.At(i, j, k)] < 0f) { y = (j - fine.sea) * fine.step * b.scale; break; }
                    b.tops[k * fine.n + i] = y;
                }
            return b;
        }

        /// <summary>How many times deeper than the fine field (<see cref="Below"/>) the ice goes under the sea, as the keel's facets.</summary>
        const float KeelDepth = 5f;

        /// <summary>
        /// The ice under the sea (2026-12-12, the user: carry the bergs on down, low-poly, five times deeper; the first try,
        /// rings round the waterline, sat inside the shape and left a flat step at the field's end). Each level's mesh is
        /// open at the bottom, <see cref="Below"/> under the sea: its open edge is followed round, and the same outline goes
        /// on down from there — first the edge itself, then <paramref name="sides"/> of its corners a little wider, then
        /// narrowing, and a blunt bottom. Flat facets; holes of loose bits are closed. Looks only: balls, ships, the mass and
        /// the mirror keep to the field.
        /// </summary>
        void Keel(int sides)
        {
            float deep = Below * scale * KeelDepth;
            for (int lod = 0; lod < Lods; lod++)
            {
                var cs = corners[lod];
                var ns = normals[lod];
                var g = new MapRandom(MapHash.Hash(seed, 0x4B33AUL));   // the same in every level: they match
                // the winding comes from the open edge itself: a side a → b of it is closed by a face with b → a, so the
                // keel is the same way round as the mesh (Skin: Cross(b − a, c − a) points out)
                void Face(V3 a, V3 b, V3 c)
                {
                    var n = V3.Cross(b - a, c - a);
                    cs.Add(a); cs.Add(b); cs.Add(c);
                    ns.Add(n.LengthSquared() > 1e-20f ? V3.Normalize(n) : new V3(0f, -1f, 0f));
                }

                // the open edge: the triangles' sides that no other triangle has the other way round
                var have = new HashSet<(V3, V3)>();
                for (int t = 0; t + 2 < cs.Count; t += 3)
                    for (int e = 0; e < 3; e++) have.Add((cs[t + e], cs[t + (e + 1) % 3]));
                // followed side by side, not corner by corner: where the edge touches itself a corner has two ways on
                var next = new Dictionary<V3, List<V3>>();
                var open = new List<(V3, V3)>();
                foreach (var (a, b) in have)
                    if (!have.Contains((b, a)))
                    {
                        open.Add((a, b));
                        if (!next.TryGetValue(a, out var l)) next[a] = l = new List<V3>();
                        l.Add(b);
                    }
                var loops = new List<List<V3>>();
                var walked = new HashSet<(V3, V3)>();
                foreach (var (a0, b0) in open)
                {
                    if (!walked.Add((a0, b0))) continue;
                    var loop = new List<V3> { a0 };
                    for (V3 at = b0; at != a0;)
                    {
                        loop.Add(at);
                        V3 to = at;
                        bool found = false;
                        foreach (var o in next[at]) if (walked.Add((at, o))) { to = o; found = true; break; }
                        if (!found) break;
                        at = to;
                    }
                    if (loop.Count >= 3) loops.Add(loop);
                }
                if (loops.Count == 0) continue;
                float Area(List<V3> l)
                {
                    float sum = 0f;
                    for (int a = 0, b = l.Count - 1; a < l.Count; b = a++) sum += l[b].X * l[a].Z - l[a].X * l[b].Z;
                    return sum;
                }
                int main = 0;
                for (int k = 1; k < loops.Count; k++) if (Math.Abs(Area(loops[k])) > Math.Abs(Area(loops[main]))) main = k;
                // the small ones closed flat with a fan
                for (int k = 0; k < loops.Count; k++)
                {
                    if (k == main) continue;
                    V3 mid = default;
                    foreach (var p in loops[k]) mid += p;
                    mid /= loops[k].Count;
                    for (int a = 0; a < loops[k].Count; a++) Face(loops[k][(a + 1) % loops[k].Count], loops[k][a], mid);
                }

                var edge = loops[main];
                int m = edge.Count, sd = Math.Min(sides, m);
                // corners of the edge, even along its length: their indices
                var length = new float[m + 1];
                for (int a = 0; a < m; a++) length[a + 1] = length[a] + V3.Distance(edge[a], edge[(a + 1) % m]);
                var pick = new int[sd];
                for (int c = 0, a = 0; c < sd; c++)
                {
                    while (a < m - 1 && length[a] < length[m] * c / sd) a++;
                    pick[c] = Math.Min(Math.Max(a, c > 0 ? pick[c - 1] + 1 : 0), m - sd + c);
                }
                float y0 = 0f;
                foreach (var p in edge) y0 += p.Y;
                y0 /= m;
                V3 mid0 = default;
                foreach (var p in edge) mid0 += p;
                mid0 /= m;
                // the rings below: the picked corners about the edge's middle, wider then narrower, each its own
                float drop = deep + y0;   // y0 < 0: what is left under the edge
                var rings = new List<V3[]>();
                foreach (var (share, lo, hi) in new[] { (0.3f, 1.0f, 1.12f), (0.62f, 0.78f, 0.95f), (0.88f, 0.4f, 0.55f) })
                {
                    var r = new V3[sd];
                    for (int c = 0; c < sd; c++)
                    {
                        var p = edge[pick[c]];
                        float w = g.Range(lo, hi);
                        r[c] = new V3(mid0.X + (p.X - mid0.X) * w, y0 - drop * (share + g.Range(-0.05f, 0.05f)), mid0.Z + (p.Z - mid0.Z) * w);
                    }
                    rings.Add(r);
                }
                // the edge to the first ring: each side of the edge to the ring's corner it belongs to
                var first = rings[0];
                for (int c = 0; c < sd; c++)
                {
                    int from = pick[c], to = c + 1 < sd ? pick[c + 1] : pick[0] + m;
                    for (int a = from; a < to; a++)
                    {
                        Face(edge[(a + 1) % m], edge[a % m], first[c]);
                    }
                    Face(edge[to % m], first[c], first[(c + 1) % sd]);
                }
                for (int r = 0; r + 1 < rings.Count; r++)
                    for (int c = 0; c < sd; c++)
                    {
                        int c1 = (c + 1) % sd;
                        Face(rings[r][c1], rings[r][c], rings[r + 1][c]);
                        Face(rings[r][c1], rings[r + 1][c], rings[r + 1][c1]);
                    }
                var last = rings[rings.Count - 1];
                var bottom = new V3(mid0.X + g.Range(-0.15f, 0.15f), y0 - drop, mid0.Z + g.Range(-0.15f, 0.15f));
                for (int c = 0; c < sd; c++)
                {
                    Face(last[(c + 1) % sd], last[c], bottom);
                }
            }
        }

        float[] tops;   // the finest field's columns: the highest ice in each (unit space), −1 = none

        /// <summary>The top of the ice above a spot (unit space), −1 where there is none: the sea's mirror (IslandMap.IceMirror).</summary>
        public float TopAt(float x, float z)
        {
            int i = (int)Math.Floor((x / scale + middle.X + Reach) / solid.step + 0.5f), k = (int)Math.Floor((z / scale + middle.Z + Reach) / solid.step + 0.5f);
            return i >= 0 && k >= 0 && i < solid.n && k < solid.n ? tops[k * solid.n + i] : -1f;
        }

        // ------------------------------------------------------------------ the pieces

        static V3 Dir(float yaw, float up)
        {
            double a = yaw * Math.PI / 180.0, e = up * Math.PI / 180.0;
            return new V3((float)(Math.Cos(a) * Math.Cos(e)), (float)Math.Sin(e), (float)(Math.Sin(a) * Math.Cos(e)));
        }

        static V4 Plane(V3 n, V3 through) => new V4(n, V3.Dot(n, through));

        /// <summary>
        /// A block: four uneven sides (half length and half width, the length along the yaw), leaning in by up to lean
        /// degrees, some corners broken off, a top.
        /// </summary>
        static V4[] Block(ref MapRandom g, float x, float z, float len, float wid, float yaw, float height, float lean, float topTilt, int corners)
        {
            var p = new List<V4>();
            var c = new V3(x, 0f, z);
            for (int k = 0; k < 4; k++)
            {
                float a = yaw + 90f * k;
                p.Add(Plane(Dir(a + g.Range(-11f, 11f), lean * g.Range(0.2f, 1f)), c + Dir(a, 0f) * (k % 2 == 0 ? len : wid)));
            }
            int first = g.Range(0, 4);
            for (int k = 0; k < corners; k++)
            {
                float q = 90f * (first + k) + 45f + g.Range(-24f, 24f);
                float reach = len * (float)Math.Abs(Math.Cos(q * Math.PI / 180.0)) + wid * (float)Math.Abs(Math.Sin(q * Math.PI / 180.0));
                p.Add(Plane(Dir(yaw + q, lean * g.Range(0.2f, 1.2f)), c + Dir(yaw + q, 0f) * (reach * g.Range(0.66f, 0.9f))));
            }
            p.Add(Plane(Dir(g.Range(0f, 360f), 90f - topTilt * g.Range(0.4f, 1f)), c + new V3(0f, height, 0f)));
            p.Add(new V4(0f, -1f, 0f, Deep));
            return p.ToArray();
        }

        /// <summary>A peak: steep uneven faces from the radius at the sea up to the height, its tip broken off.</summary>
        static V4[] Peak(ref MapRandom g, float x, float z, float radius, float height, int faces)
        {
            var p = new List<V4>();
            var c = new V3(x, 0f, z);
            var tip = c + Dir(g.Range(0f, 360f), 0f) * (radius * g.Range(0f, 0.4f));
            float up = (float)(Math.Atan2(radius, height * 1.25f) * 180.0 / Math.PI), turn = g.Range(0f, 360f);
            for (int k = 0; k < faces; k++)
            {
                float a = turn + (k + g.Range(-0.3f, 0.3f)) * 360f / faces;
                // one face in three is a cliff
                p.Add(Plane(Dir(a, g.Chance(0.33f) ? up * 0.3f : up * g.Range(0.8f, 1.15f)), c + Dir(a, 0f) * (radius * g.Range(0.75f, 1.1f))));
            }
            p.Add(Plane(Dir(g.Range(0f, 360f), 90f - g.Range(15f, 45f)), new V3(tip.X, height, tip.Z)));
            p.Add(new V4(0f, -1f, 0f, Deep));
            return p.ToArray();
        }

        /// <summary>Turned about the level axis at right angles to the yaw (that end goes up), then moved up.</summary>
        static V4[] Tilted(V4[] planes, float yaw, float degrees, float lift)
        {
            V3 axis = Dir(yaw + 90f, 0f);
            // the sign is tried, not reasoned about: the end along the yaw must go up
            float a = degrees * (float)Math.PI / 180f;
            var q = System.Numerics.Quaternion.CreateFromAxisAngle(axis, a);
            if (V3.Transform(Dir(yaw, 0f), q).Y < 0f) q = System.Numerics.Quaternion.CreateFromAxisAngle(axis, -a);
            var r = new V4[planes.Length];
            for (int i = 0; i < r.Length; i++)
            {
                var n = V3.Transform(new V3(planes[i].X, planes[i].Y, planes[i].Z), q);
                r[i] = new V4(n, planes[i].W + n.Y * lift);
            }
            return r;
        }

        /// <summary>Bites out of the edge: straight-sided bays, open to the sea.</summary>
        void Bites(ref MapRandom g, int count, float wid, float yaw)
        {
            for (int k = 0; k < count; k++)
            {
                float q = g.Range(0f, 360f), a = yaw + q;
                double rad = q * Math.PI / 180.0;
                float edge = 1f / (float)Math.Sqrt(Math.Cos(rad) * Math.Cos(rad) + Math.Sin(rad) * Math.Sin(rad) / (wid * wid));
                var at = Dir(a, 0f) * (edge * g.Range(0.95f, 1.1f));
                cuts.Add(Block(ref g, at.X, at.Z, g.Range(0.14f, 0.34f), g.Range(0.07f, 0.17f), a + g.Range(-45f, 45f), 9f, 0f, 0f, 2));
            }
        }

        void Design(int kind, ref MapRandom g)
        {
            float yaw = g.Range(0f, 360f);
            V3 along = Dir(yaw, 0f), across = Dir(yaw + 90f, 0f);
            V3 On(float a, float c) => along * a + across * c;
            switch (kind)
            {
                case 0:     // tabular: long, flat, straight breaks; a second slab at an angle, a lower shelf, bays, a rift
                {
                    float wid = g.Range(0.32f, 0.62f), h = g.Range(0.24f, 0.34f);
                    adds.Add(Block(ref g, 0f, 0f, 1f, wid, yaw, h, 5f, 1.5f, g.Range(1, 4)));
                    if (g.Chance(0.75f))
                    {
                        var c = On(g.Range(-0.6f, 0.6f), wid * (g.Chance(0.5f) ? 0.8f : -0.8f));
                        adds.Add(Block(ref g, c.X, c.Z, g.Range(0.35f, 0.6f), g.Range(0.22f, 0.36f), yaw + g.Range(20f, 70f), h * g.Range(0.8f, 1f), 5f, 1.5f, 2));
                    }
                    var s = On(g.Chance(0.5f) ? 0.75f : -0.75f, g.Range(-0.2f, 0.2f));
                    adds.Add(Block(ref g, s.X, s.Z, 0.42f, wid * 0.8f, yaw + g.Range(-25f, 25f), h * g.Range(0.25f, 0.5f), 10f, 5f, 3));
                    Bites(ref g, g.Range(3, 6), wid, yaw);
                    var r = On(g.Range(-0.4f, 0.4f), wid);
                    cuts.Add(Block(ref g, r.X, r.Z, wid * 1.1f, 0.05f, yaw + 90f + g.Range(-30f, 30f), 9f, 0f, 0f, 0));
                    break;
                }
                case 1:     // tabular, tipped over: a cliff at one end, the other goes down into the sea
                {
                    float wid = g.Range(0.45f, 0.7f);
                    adds.Add(Tilted(Block(ref g, 0f, 0f, 1f, wid, yaw, 0.28f, 6f, 1f, 3), yaw, g.Range(11f, 18f), g.Range(-0.04f, 0.04f)));
                    var s = On(g.Range(-0.5f, 0.1f), wid * 0.6f);
                    adds.Add(Block(ref g, s.X, s.Z, 0.45f, 0.3f, yaw + g.Range(-30f, 30f), g.Range(0.06f, 0.14f), 14f, 6f, 3));
                    Bites(ref g, 3, wid, yaw);
                    break;
                }
                case 2:     // dry-dock: two uneven walls and a slot of sea between them
                {
                    adds.Add(Block(ref g, 0f, 0f, 1f, 0.72f, yaw, g.Range(0.1f, 0.18f), 16f, 5f, 3));
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float tall = side < 0 ? g.Range(0.5f, 0.72f) : g.Range(0.28f, 0.48f);
                        var w = On(g.Range(-0.25f, 0.1f), side * 0.48f);
                        adds.Add(Block(ref g, w.X, w.Z, g.Range(0.5f, 0.72f), g.Range(0.2f, 0.28f), yaw + g.Range(-12f, 12f), tall * 0.8f, 16f, 22f, 3));
                        var t = On(g.Range(-0.5f, 0.2f), side * 0.46f);
                        adds.Add(Peak(ref g, t.X, t.Z, g.Range(0.26f, 0.36f), tall, g.Range(5, 8)));
                    }
                    var b = On(-0.62f, 0f);
                    adds.Add(Block(ref g, b.X, b.Z, 0.28f, 0.5f, yaw, g.Range(0.2f, 0.34f), 18f, 16f, 2));
                    var slot = On(0.55f, 0f);
                    cuts.Add(Block(ref g, slot.X, slot.Z, g.Range(0.75f, 0.95f), g.Range(0.13f, 0.2f), yaw + g.Range(-8f, 8f), 9f, -12f, 0f, 0));
                    Bites(ref g, 2, 0.72f, yaw);
                    break;
                }
                case 3:     // pinnacles: a crooked ridge of peaks on a low foot
                {
                    adds.Add(Block(ref g, 0f, 0f, 0.95f, 0.45f, yaw, g.Range(0.07f, 0.12f), 22f, 5f, 4));
                    int n = g.Range(4, 7), main = g.Range(0, n);
                    float bend = g.Range(-0.4f, 0.4f);
                    for (int k = 0; k < n; k++)
                    {
                        float t = n == 1 ? 0f : 2f * k / (n - 1f) - 1f;
                        var c = On(t * 0.66f, bend * (1f - t * t) + g.Range(-0.12f, 0.12f));
                        adds.Add(Peak(ref g, c.X, c.Z, g.Range(0.26f, 0.42f), k == main ? g.Range(0.8f, 0.98f) : g.Range(0.28f, 0.62f), g.Range(5, 8)));
                    }
                    Bites(ref g, 3, 0.5f, yaw);
                    break;
                }
                case 4:     // blocky: several blocks run together — an L, a T, a horseshoe
                {
                    int n = g.Range(3, 6);
                    float a = 0f, x = 0f, c = 0f;
                    V3 mean = default;
                    for (int k = 0; k < n; k++)
                    {
                        var at = On(x, c);
                        mean += at / n;
                        adds.Add(Block(ref g, at.X, at.Z, g.Range(0.34f, 0.56f), g.Range(0.2f, 0.32f), yaw + a, g.Range(0.22f, 0.58f), 9f, 13f, 3));
                        // the next one from its end, turned
                        double rad = a * Math.PI / 180.0;
                        x += (float)Math.Cos(rad) * 0.34f;
                        c += (float)Math.Sin(rad) * 0.34f;
                        a += g.Range(40f, 85f);
                        x += (float)Math.Cos(a * Math.PI / 180.0) * 0.3f;
                        c += (float)Math.Sin(a * Math.PI / 180.0) * 0.3f;
                    }
                    // about the middle again
                    foreach (var block in adds)
                        for (int k = 0; k < block.Length; k++) block[k].W -= V3.Dot(new V3(block[k].X, block[k].Y, block[k].Z), mean);
                    break;
                }
                case 5:     // wedge: a cliff on one side, a long slope on the other, ribs along it
                {
                    float wid = g.Range(0.45f, 0.65f), slope = g.Range(20f, 27f);
                    var main = new List<V4>(Block(ref g, 0f, 0f, 0.95f, wid, yaw, 9f, 9f, 0f, 2));
                    var crest = On(0.55f, 0f);
                    crest.Y = g.Range(0.55f, 0.7f);
                    main.Add(Plane(Dir(yaw + 180f, 90f - slope), crest));
                    main.Add(Plane(Dir(yaw + g.Range(-25f, 25f), 35f), crest));
                    adds.Add(main.ToArray());
                    for (int k = 0; k < 2; k++)
                    {
                        var c = On(g.Range(0.1f, 0.5f), (k == 0 ? -0.7f : 0.7f) * wid);
                        adds.Add(Peak(ref g, c.X, c.Z, g.Range(0.2f, 0.34f), g.Range(0.25f, 0.5f), 6));
                    }
                    var gully = On(-0.3f, g.Range(-0.2f, 0.2f));
                    cuts.Add(Tilted(Block(ref g, gully.X, gully.Z, 0.9f, 0.07f, yaw + g.Range(-14f, 14f), 9f, -25f, 0f, 0), yaw, slope, 2.12f));
                    Bites(ref g, 3, wid, yaw);
                    break;
                }
                default:    // dome: worn round and low, lobes of it
                {
                    for (int k = 0; k < 3; k++)
                    {
                        var c = On(k * 0.55f - 0.5f, g.Range(-0.22f, 0.22f));
                        float r = g.Range(0.45f, 0.62f), ry = g.Range(0.28f, 0.5f);
                        var p = new List<V4>();
                        for (int i = 0; i < 34; i++)
                        {
                            var n = Dir(i * 137.5f, (float)(Math.Asin((i + 0.5) / 34.0) * 180.0 / Math.PI));
                            p.Add(Plane(n, c + n * (float)Math.Sqrt(r * r * (n.X * n.X + n.Z * n.Z) + ry * ry * n.Y * n.Y)));
                        }
                        adds.Add(p.ToArray());
                    }
                    Bites(ref g, 2, 0.6f, yaw);
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ the field

        static float Convex(V4[] planes, in V3 p, float enough)
        {
            float d = float.MinValue;
            foreach (var q in planes)
            {
                float e = q.X * p.X + q.Y * p.Y + q.Z * p.Z - q.W;
                if (e > d && (d = e) >= enough) break;
            }
            return d;
        }

        Field Sample(float step)
        {
            var f = new Field { step = step, n = (int)(2f * Reach / step) + 2, sea = (int)Math.Ceiling(Below / step) };
            f.ny = f.sea + (int)(Above / step) + 2;
            f.d = new float[f.n * f.n * f.ny];
            for (int k = 0; k < f.n; k++)
                for (int i = 0; i < f.n; i++)
                {
                    var at = f.Place(i, f.sea, k);
                    // the straight faces made uneven: upright flutes in the cliffs, humps on the top
                    float wx = 0.05f * Noise2D.Fbm(seed + 1, at.X * 2.4f, at.Z * 2.4f, 2) + 0.022f * Noise2D.Fbm(seed + 2, at.X * 8f, at.Z * 8f, 2);
                    float wz = 0.05f * Noise2D.Fbm(seed + 3, at.X * 2.4f, at.Z * 2.4f, 2) + 0.022f * Noise2D.Fbm(seed + 4, at.X * 8f, at.Z * 8f, 2);
                    float wy = 0.022f * Noise2D.Fbm(seed + 5, at.X * 3.5f, at.Z * 3.5f, 3);
                    for (int j = 0; j < f.ny; j++)
                    {
                        var p = f.Place(i, j, k) + new V3(wx, 0f, wz);
                        p.Y += wy * Math.Min(1f, Math.Max(0f, p.Y / 0.08f));
                        float d = float.MaxValue;
                        foreach (var a in adds) d = Math.Min(d, Convex(a, p, d));
                        if (d < step * 2f)
                            foreach (var c in cuts) d = Math.Max(d, -Convex(c, p, float.MaxValue));
                        // closed at the field's walls, whatever reaches past them
                        if (i == 0 || k == 0 || i == f.n - 1 || k == f.n - 1) d = Math.Max(d, step * 0.5f);
                        f.d[f.At(i, j, k)] = d;
                    }
                }
            Whole(f);
            return f;
        }

        /// <summary>Only what hangs together with the largest piece at the sea stays: one outline, nothing in the air.</summary>
        static void Whole(Field f)
        {
            var mark = new byte[f.d.Length];
            var stack = new Stack<(int i, int j, int k)>();
            (int i, int k) largest = (0, 0);
            int most = 0, layer = f.sea;
            void Fill(int i0, int j0, int k0, int lo, int hi, byte value, ref int size)
            {
                stack.Push((i0, j0, k0));
                mark[f.At(i0, j0, k0)] = value;
                while (stack.Count > 0)
                {
                    var (i, j, k) = stack.Pop();
                    size++;
                    for (int s = 0; s < 6; s++)
                    {
                        int a = i + (s == 0 ? 1 : s == 1 ? -1 : 0), b = j + (s == 2 ? 1 : s == 3 ? -1 : 0), c = k + (s == 4 ? 1 : s == 5 ? -1 : 0);
                        if (a < 0 || c < 0 || b < lo || b > hi || a >= f.n || c >= f.n) continue;
                        int at = f.At(a, b, c);
                        if (mark[at] == value || f.d[at] >= 0f) continue;
                        mark[at] = value;
                        stack.Push((a, b, c));
                    }
                }
            }
            for (int k = 0; k < f.n; k++)
                for (int i = 0; i < f.n; i++)
                {
                    int at = f.At(i, layer, k), size = 0;
                    if (f.d[at] >= 0f || mark[at] != 0) continue;
                    Fill(i, layer, k, layer, layer, 1, ref size);
                    if (size > most) { most = size; largest = (i, k); }
                }
            if (most == 0) return;
            // what joins the largest at the sea only, then everything above that
            int count = 0;
            Fill(largest.i, layer, largest.k, layer, layer, 2, ref count);
            for (int k = 0; k < f.n; k++)
                for (int i = 0; i < f.n; i++)
                    if (mark[f.At(i, layer, k)] == 1) f.d[f.At(i, layer, k)] = f.step * 0.3f;
            Fill(largest.i, layer, largest.k, layer, f.ny - 1, 3, ref count);
            for (int k = 0; k < f.n; k++)
                for (int j = layer; j < f.ny; j++)
                    for (int i = 0; i < f.n; i++)
                    {
                        int at = f.At(i, j, k);
                        if (f.d[at] < 0f && mark[at] != 3) f.d[at] = f.step * 0.3f;
                    }
        }

        /// <summary>A mesh round the field (surface nets): a corner in every cell the surface passes, a face across every edge it cuts.</summary>
        static void Skin(Field f, float scale, V3 middle, List<V3> corners, List<V3> normals)
        {
            var at = new V3[f.d.Length];
            for (int k = 0; k + 1 < f.n; k++)
                for (int j = 0; j + 1 < f.ny; j++)
                    for (int i = 0; i + 1 < f.n; i++)
                    {
                        V3 sum = default;
                        int n = 0;
                        for (int e = 0; e < 12; e++)
                        {
                            // the cell's edge e: along axis e / 4, at the corner e % 4 of the other two
                            int axis = e / 4, u = e & 1, v = (e >> 1) & 1;
                            int ax = axis == 0 ? 0 : u, ay = axis == 1 ? 0 : axis == 0 ? u : v, az = axis == 2 ? 0 : v;
                            float d0 = f.d[f.At(i + ax, j + ay, k + az)];
                            float d1 = f.d[f.At(i + ax + (axis == 0 ? 1 : 0), j + ay + (axis == 1 ? 1 : 0), k + az + (axis == 2 ? 1 : 0))];
                            if (d0 < 0f == d1 < 0f) continue;
                            float t = d0 / (d0 - d1);
                            sum += new V3(ax + (axis == 0 ? t : 0f), ay + (axis == 1 ? t : 0f), az + (axis == 2 ? t : 0f));
                            n++;
                        }
                        if (n > 0) at[f.At(i, j, k)] = (f.Place(i, j, k) + sum * (f.step / n) - middle) * scale;
                    }
            void Face(V3 a, V3 b, V3 c, V3 outward)
            {
                var n = V3.Cross(b - a, c - a);
                if (n.LengthSquared() < 1e-14f) return;
                n = V3.Normalize(n);
                // Unity draws the side its corners go round clockwise on
                if (V3.Dot(n, outward) < 0f) { n = -n; (b, c) = (c, b); }
                corners.Add(a); corners.Add(b); corners.Add(c);
                normals.Add(n);
            }
            for (int k = 1; k + 1 < f.n; k++)
                for (int j = 1; j + 1 < f.ny; j++)
                    for (int i = 1; i + 1 < f.n; i++)
                        for (int axis = 0; axis < 3; axis++)
                        {
                            float d0 = f.d[f.At(i, j, k)], d1 = f.d[f.At(i + (axis == 0 ? 1 : 0), j + (axis == 1 ? 1 : 0), k + (axis == 2 ? 1 : 0))];
                            if (d0 < 0f == d1 < 0f) continue;
                            V3 a, b, c, d;
                            if (axis == 0) { a = at[f.At(i, j - 1, k - 1)]; b = at[f.At(i, j, k - 1)]; c = at[f.At(i, j, k)]; d = at[f.At(i, j - 1, k)]; }
                            else if (axis == 1) { a = at[f.At(i - 1, j, k - 1)]; b = at[f.At(i, j, k - 1)]; c = at[f.At(i, j, k)]; d = at[f.At(i - 1, j, k)]; }
                            else { a = at[f.At(i - 1, j - 1, k)]; b = at[f.At(i, j - 1, k)]; c = at[f.At(i, j, k)]; d = at[f.At(i - 1, j, k)]; }
                            var o = new V3(axis == 0 ? 1f : 0f, axis == 1 ? 1f : 0f, axis == 2 ? 1f : 0f) * (d0 < 0f ? 1f : -1f);
                            // along the shorter diagonal
                            if ((a - c).LengthSquared() < (b - d).LengthSquared()) { Face(a, b, c, o); Face(a, c, d, o); }
                            else { Face(a, b, d, o); Face(b, c, d, o); }
                        }
        }

        /// <summary>The outline at the sea: the longest loop round the field's layer there, its nearly straight runs made straight.</summary>
        static List<V3> Outline(Field f)
        {
            // an edge of the grid the line crosses: 2 · (k · n + i), + 1 when along z
            var next = new Dictionary<int, List<int>>();
            void Link(int a, int b)
            {
                if (!next.TryGetValue(a, out var la)) next[a] = la = new List<int>();
                if (!next.TryGetValue(b, out var lb)) next[b] = lb = new List<int>();
                la.Add(b);
                lb.Add(a);
            }
            float D(int i, int k) => f.d[f.At(i, f.sea, k)];
            for (int k = 0; k + 1 < f.n; k++)
                for (int i = 0; i + 1 < f.n; i++)
                {
                    bool c0 = D(i, k) < 0f, c1 = D(i + 1, k) < 0f, c2 = D(i + 1, k + 1) < 0f, c3 = D(i, k + 1) < 0f;
                    int low = 2 * (k * f.n + i), high = 2 * ((k + 1) * f.n + i), left = low + 1, right = 2 * (k * f.n + i + 1) + 1;
                    var cut = new List<int>();
                    if (c0 != c1) cut.Add(low);
                    if (c1 != c2) cut.Add(right);
                    if (c2 != c3) cut.Add(high);
                    if (c3 != c0) cut.Add(left);
                    if (cut.Count == 2) Link(cut[0], cut[1]);
                    else if (cut.Count == 4)
                    {
                        // two corners of ice touch: kept apart
                        if (c0) { Link(low, left); Link(right, high); }
                        else { Link(low, right); Link(left, high); }
                    }
                }
            V3 Spot(int e)
            {
                int k = e / 2 / f.n, i = e / 2 % f.n;
                bool z = (e & 1) == 1;
                float d0 = D(i, k), d1 = z ? D(i, k + 1) : D(i + 1, k), t = d0 / (d0 - d1);
                var p = f.Place(i, f.sea, k);
                return p + new V3(z ? 0f : t * f.step, 0f, z ? t * f.step : 0f);
            }
            var best = new List<V3>();
            float bestArea = 0f;
            var done = new HashSet<int>();
            foreach (int start in next.Keys)
            {
                if (!done.Add(start)) continue;
                var loop = new List<V3> { Spot(start) };
                int at = start;
                while (true)
                {
                    int go = -1;
                    foreach (int o in next[at]) if (done.Add(o)) { go = o; break; }
                    if (go < 0) break;
                    loop.Add(Spot(go));
                    at = go;
                }
                float area = 0f;
                for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++) area += loop[j].X * loop[i].Z - loop[i].X * loop[j].Z;
                if (Math.Abs(area) <= bestArea) continue;
                bestArea = Math.Abs(area);
                best = loop;
            }
            for (bool again = true; again && best.Count > 8;)
            {
                again = false;
                for (int i = 0; i < best.Count && best.Count > 8; i++)
                {
                    V3 a = best[(i + best.Count - 1) % best.Count], b = best[(i + 1) % best.Count], e = b - a;
                    float len = e.Length();
                    if (len > 0.16f || len < 1e-5f) continue;
                    V3 q = best[i] - a;
                    if (Math.Abs(e.X * q.Z - e.Z * q.X) / len > 0.012f) continue;
                    best.RemoveAt(i);
                    again = true;
                }
            }
            return best;
        }
    }
}
