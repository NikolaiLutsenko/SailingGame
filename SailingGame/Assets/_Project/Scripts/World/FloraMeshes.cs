using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// Procedural meshes of the islands' plants and rocks (PLAN_MapGen step 5, MECHANICS.md M19.6), each in three
    /// levels of detail: palm (trunk + fronds), broadleaf tree (trunk, boughs, a crown of leaf cards), bush (leaf cards)
    /// and rock (a noisy, cut icosphere). Made once at start, at a nominal size; instances scale them. Submesh 0 is
    /// bark or rock, submesh 1 leaves (bushes: leaves only, in submesh 0). Leaf normals point out of the crown, so a
    /// crown of flat cards is lit like one soft mass.
    /// </summary>
    public static class FloraMeshes
    {
        /// <summary>Nominal sizes: the scatter scales from these.</summary>
        public const float PalmHeight = 12f, TreeHeight = 14f, BushHeight = 2.2f;

        // ------------------------------------------------------------------ builder

        sealed class Builder
        {
            public readonly List<Vector3> v = new List<Vector3>();
            public readonly List<Vector3> n = new List<Vector3>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<int>[] tris = { new List<int>(), new List<int>() };
            public readonly List<Color> col = new List<Color>();   // only if every vertex has one (ground patches)

            public int Vert(Vector3 p, Vector3 normal, Vector2 t)
            {
                v.Add(p); n.Add(normal.normalized); uv.Add(t);
                return v.Count - 1;
            }

            public int Vert(Vector3 p, Vector3 normal, Vector2 t, Color c)
            {
                col.Add(c);
                return Vert(p, normal, t);
            }

            /// <summary>#295 (SpeedTree's and the big forests' baked crown shade; read by FloraFoliage.shader): COLOR.r the
            /// plant's own shade — a leaf deep in the crown (its bounds as an ellipsoid) and low in it darker, down to
            /// ≈ 0.4; the trunk under the crown ≈ 0.5 at the ground to ≈ 0.7 below the leaves, the boughs in it 0.45.
            /// COLOR.g the vertex's height in the plant (0 ground, 1 top): the forest's shade falls on the low parts.</summary>
            void Shade(int leafSub)
            {
                int count = v.Count;
                var leaf = new bool[count];
                foreach (int i in tris[leafSub]) leaf[i] = true;
                Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
                float top = 0.1f;
                for (int i = 0; i < count; i++)
                {
                    top = Mathf.Max(top, v[i].y);
                    if (!leaf[i]) continue;
                    lo = Vector3.Min(lo, v[i]); hi = Vector3.Max(hi, v[i]);
                }
                col.Clear();
                bool any = hi.x >= lo.x;
                Vector3 c = any ? (lo + hi) * 0.5f : Vector3.zero;
                Vector3 r = any ? Vector3.Max((hi - lo) * 0.5f, Vector3.one * 0.3f) : Vector3.one;
                for (int i = 0; i < count; i++)
                {
                    Vector3 p = v[i];
                    float ao;
                    if (!any) ao = 1f;
                    else if (leaf[i])
                    {
                        Vector3 q = new Vector3((p.x - c.x) / r.x, (p.y - c.y) / r.y, (p.z - c.z) / r.z);
                        float depth = Mathf.Clamp01(q.magnitude);              // 0 the crown's middle, 1 its skin
                        float h = Mathf.Clamp01((p.y - lo.y) / Mathf.Max(0.1f, hi.y - lo.y));
                        ao = Mathf.Lerp(0.4f, 1f, depth * depth * (3f - 2f * depth)) * Mathf.Lerp(0.72f, 1f, h);
                    }
                    else ao = p.y < lo.y ? Mathf.Lerp(0.5f, 0.7f, Mathf.Clamp01(p.y / Mathf.Max(0.1f, lo.y))) : 0.45f;
                    col.Add(new Color(ao, Mathf.Clamp01(p.y / top), 0f, 1f));
                }
            }

            public void Tri(int sub, int a, int b, int c) { tris[sub].Add(a); tris[sub].Add(b); tris[sub].Add(c); }
            public void Quad(int sub, int a, int b, int c, int d) { Tri(sub, a, b, c); Tri(sub, a, c, d); }

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            struct Packed { public Vector3 p; public uint n, t, c; public ushort u, v; }

            static uint Signed(float x, float y, float z, float w)
            {
                uint B(float a) => (uint)(byte)(sbyte)Mathf.RoundToInt(Mathf.Clamp(a, -1f, 1f) * 127f);
                return B(x) | B(y) << 8 | B(z) << 16 | B(w) << 24;
            }

            /// <summary>#333: 28 bytes a vertex, not 64: the woods by the shore are held by their vertices (measured, 2026-12-25).</summary>
            void Pack(Mesh m)
            {
                var tan = m.tangents;
                var o = new Packed[v.Count];
                for (int i = 0; i < o.Length; i++)
                {
                    Color32 c = col[i];
                    o[i] = new Packed
                    {
                        p = v[i], n = Signed(n[i].x, n[i].y, n[i].z, 0f), t = Signed(tan[i].x, tan[i].y, tan[i].z, tan[i].w),
                        c = c.r | (uint)c.g << 8 | (uint)c.b << 16 | (uint)c.a << 24,
                        u = Mathf.FloatToHalf(uv[i].x), v = Mathf.FloatToHalf(uv[i].y),
                    };
                }
                m.SetVertexBufferParams(o.Length,
                    new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.Position),
                    new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.Normal, UnityEngine.Rendering.VertexAttributeFormat.SNorm8, 4),
                    new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.Tangent, UnityEngine.Rendering.VertexAttributeFormat.SNorm8, 4),
                    new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.Color, UnityEngine.Rendering.VertexAttributeFormat.UNorm8, 4),
                    new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.TexCoord0, UnityEngine.Rendering.VertexAttributeFormat.Float16, 2));
                m.SetVertexBufferData(o, 0, 0, o.Length);
            }

            public Mesh Build(string name, int leafSub = -1, bool packed = false, bool readable = false)
            {
                if (leafSub >= 0) Shade(leafSub);
                int subs = tris[1].Count > 0 ? 2 : 1;
                var m = new Mesh { name = name, hideFlags = HideFlags.DontSave };
                if (v.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                m.SetVertices(v);
                m.SetNormals(n);
                m.SetUVs(0, uv);
                if (col.Count == v.Count) m.SetColors(col);
                m.subMeshCount = subs;
                for (int s = 0; s < subs; s++) m.SetTriangles(tris[s], s, false);
                m.RecalculateBounds();
                m.RecalculateTangents();
                m.OptimizeIndexBuffers();
                if (packed && col.Count == v.Count) Pack(m);
                m.UploadMeshData(!readable);
                return m;
            }
        }

        static Random.State Seed(int seed)
        {
            var old = Random.state;
            Random.InitState(seed);
            return old;
        }

        // ------------------------------------------------------------------ trunk

        /// <summary>A tapered tube along a curve: <paramref name="path"/>(t) for t in 0…1, radius r(t).</summary>
        static void Tube(Builder b, int sub, System.Func<float, Vector3> path, System.Func<float, float> radius, int sides, int rings,
                         float vTile, float uTiles)
        {
            int start = b.v.Count;
            float len = 0f;
            Vector3 prev = path(0f);
            for (int r = 0; r <= rings; r++)
            {
                float t = r / (float)rings;
                Vector3 c = path(t);
                len += (c - prev).magnitude;
                prev = c;
                Vector3 fwd = (path(Mathf.Min(1f, t + 0.01f)) - path(Mathf.Max(0f, t - 0.01f))).normalized;
                Vector3 side = Vector3.Cross(fwd, Vector3.forward).sqrMagnitude > 1e-4f ? Vector3.Cross(fwd, Vector3.forward).normalized : Vector3.right;
                Vector3 up = Vector3.Cross(side, fwd);
                float rad = radius(t);
                for (int s = 0; s <= sides; s++)
                {
                    float a = s / (float)sides * Mathf.PI * 2f;
                    Vector3 dir = side * Mathf.Cos(a) + up * Mathf.Sin(a);
                    b.Vert(c + dir * rad, dir, new Vector2(s / (float)sides * uTiles, len / vTile));
                }
            }
            for (int r = 0; r < rings; r++)
                for (int s = 0; s < sides; s++)
                {
                    int i0 = start + r * (sides + 1) + s, i1 = i0 + 1, i2 = i0 + sides + 1, i3 = i2 + 1;
                    b.Quad(sub, i0, i2, i3, i1);
                }
        }

        // ------------------------------------------------------------------ palm

        /// <param name="lod">0 near … 2 far</param>
        public static Mesh Palm(int variant, int lod)
        {
            var old = Seed(1000 + variant);
            var b = new Builder();
            float H = PalmHeight * Random.Range(0.85f, 1.1f);
            float lean = Random.Range(0.08f, 0.3f);                 // top off the base, × H
            float bow = Random.Range(0.3f, 0.7f);
            Vector3 Path(float t) => new Vector3(lean * H * Mathf.Pow(t, 1f + bow), H * t, 0f);
            float Rad(float t) => Mathf.Lerp(0.26f, 0.15f, t) * (1f + 0.6f * Mathf.Pow(1f - t, 8f));
            // #295 (the near trees 3 × as many): 6 sides, 8 rings near (was 8 / 12): 96 triangles instead of 192
            int sides = lod == 0 ? 6 : lod == 1 ? 5 : 3, rings = lod == 0 ? 8 : lod == 1 ? 4 : 1;
            Tube(b, 0, Path, Rad, sides, rings, 1.6f, 1f);
            // M19.15 (the user's reference: roots and other ground under a palm on the sand): a flare of short roots
            // from the foot, arching down into the sand (the palm stands 0.4 m deep: they leave it at 0.45–0.9)
            if (lod < 2)
            {
                int roots = lod == 0 ? Random.Range(7, 11) : 5;
                float ra0 = Random.Range(0f, 6.2832f);
                for (int q = 0; q < roots; q++)
                {
                    float az = ra0 + q * 6.2832f / roots + Random.Range(-0.25f, 0.25f);
                    Vector3 d = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                    float L = Random.Range(0.55f, 1.1f), y0 = Random.Range(0.55f, 0.9f), r0 = Random.Range(0.05f, 0.085f);
                    Vector3 RootPath(float t) => d * (0.2f + L * t) + Vector3.up * (y0 * (1f - t * t) + 0.05f - 0.25f * t);
                    float RootRad(float t) => Mathf.Lerp(r0, r0 * 0.3f, t);
                    // #295 (the user: «a third of the triangles in the roots»): 3 sides, 2 rings (was 5 / 3 near): ≈ 85
                    // triangles a palm instead of ≈ 255; the same random draws, so the fronds keep their shapes
                    Tube(b, 0, RootPath, RootRad, 3, lod == 0 ? 2 : 1, 0.6f, 0.5f);
                }
            }

            Vector3 top = Path(1f);
            int fronds = lod == 0 ? Random.Range(10, 14) : lod == 1 ? 8 : 5;
            int segs = lod == 0 ? 5 : lod == 1 ? 3 : 1;   // #295: 5 near (was 7): 20 triangles a frond instead of 28
            float a0 = Random.Range(0f, 360f);
            for (int f = 0; f < fronds; f++)
            {
                float az = (a0 + f * 360f / fronds + Random.Range(-12f, 12f)) * Mathf.Deg2Rad;
                Vector3 dir = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                Vector3 across = Vector3.Cross(Vector3.up, dir);
                float L = Random.Range(4.2f, 5.8f) * (lod == 2 ? 1.1f : 1f);
                float rise = Random.Range(0.25f, 0.9f);                  // initial slope up
                float droop = Random.Range(0.8f, 1.4f);
                float W = L * 0.62f;                                     // the frond's leaflets span ±0.31 of the card
                float fold = lod == 2 ? 0f : W * 0.18f;                  // V-fold along the midrib
                int prevL = -1, prevC = -1, prevR = -1;
                for (int s = 0; s <= segs; s++)
                {
                    float t = s / (float)segs;
                    Vector3 c = top + dir * (L * t) + Vector3.up * (L * (rise * t - droop * t * t));
                    float w = W * 0.5f;
                    Vector3 slope = (dir * L + Vector3.up * L * (rise - 2f * droop * t)).normalized;
                    Vector3 nrm = Vector3.Cross(slope, across).normalized;
                    if (nrm.y < 0f) nrm = -nrm;
                    Vector3 outward = (dir * 0.6f + nrm).normalized;
                    float v = t * 0.96f + 0.02f;
                    int l = b.Vert(c - across * w - nrm * fold, outward, new Vector2(0f, v));
                    int cc = b.Vert(c, outward, new Vector2(0.5f, v));
                    int r = b.Vert(c + across * w - nrm * fold, outward, new Vector2(1f, v));
                    if (s > 0)
                    {
                        b.Quad(1, prevL, l, cc, prevC);
                        b.Quad(1, prevC, cc, r, prevR);
                    }
                    prevL = l; prevC = cc; prevR = r;
                }
            }
            Random.state = old;
            return b.Build($"Palm {variant} LOD{lod}", 1);
        }

        // ------------------------------------------------------------------ scanned trees

        /// <summary>#333: a tree out of a Poly Haven model (CC0; Tools/Blender/Trees/bake_tree.py): its real trunk, its twigs as
        /// cards where they grew. lod 0 many small cards, 1 and 2 few big ones. stretch: another shape of the same tree
        /// (x &lt; 0 — mirrored). Null: not in Resources.</summary>
        /// <remarks>#351, lod 1: the wood's triangles share their corners, ≈ a third of the vertices less; the crown whole
        /// (half as many twigs, each grown, was refused by the user: the crowns changed visibly at 100 and 200 m).</remarks>
        public static Mesh Scanned(string name, int lod, Vector3 stretch)
        {
            // a lighter level stays readable: branches are cut out of it (FarBranches.Cut), then IslandFlora frees the copy
            var file = Resources.Load<TextAsset>("Trees/" + name);
            if (file == null) return null;
            var b = new Builder();
            using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(file.bytes)))
            {
                r.ReadInt32();
                int levels = r.ReadInt32();
                for (int l = 0; l < levels; l++)
                {
                    int verts = r.ReadInt32(), wood = r.ReadInt32(), leaves = r.ReadInt32();
                    if (l != Mathf.Min(lod, levels - 1)) { r.BaseStream.Seek(verts * 36L + (wood + leaves) * 4L, System.IO.SeekOrigin.Current); continue; }
                    var inv = new Vector3(1f / stretch.x, 1f / stretch.y, 1f / stretch.z);
                    float top = 0.1f;
                    for (int i = 0; i < verts; i++)
                    {
                        var p = Vector3.Scale(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), stretch);
                        var n = Vector3.Scale(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), inv);
                        var t = new Vector2(r.ReadSingle(), r.ReadSingle());
                        b.Vert(p, n, t, new Color(r.ReadSingle(), 0f, 0f, 1f));
                        top = Mathf.Max(top, p.y);
                    }
                    for (int i = 0; i < verts; i++) { var c = b.col[i]; c.g = Mathf.Clamp01(b.v[i].y / top); b.col[i] = c; }
                    bool flip = stretch.x < 0f;
                    if (lod > 0)
                    {
                        var all = new int[wood + leaves];
                        for (int i = 0; i < all.Length; i++) all[i] = r.ReadInt32();
                        return ShareWood(b, all, wood, flip).Build($"{name} LOD{lod}", packed: true, readable: true);
                    }
                    for (int s = 0; s < 2; s++)
                        for (int i = 0, n = s == 0 ? wood : leaves; i < n; i += 3)
                        {
                            int x = r.ReadInt32(), y = r.ReadInt32(), z = r.ReadInt32();
                            if (flip) b.Tri(s, x, z, y); else b.Tri(s, x, y, z);
                        }
                }
            }
            return b.Build($"{name} LOD{lod}", packed: true);
        }

        static Builder ShareWood(Builder from, int[] tris, int wood, bool flip)
        {
            var b = new Builder();
            var at = new Dictionary<Vector3Int, int>();
            var to = new int[from.v.Count];
            void Put(int s, int x, int y, int z) { if (x == y || y == z || z == x) return; if (flip) b.Tri(s, x, z, y); else b.Tri(s, x, y, z); }
            for (int i = 0; i < wood; i++)
            {
                int k = tris[i];
                var key = Vector3Int.RoundToInt(from.v[k] * 1000f);
                if (!at.TryGetValue(key, out int v)) at[key] = v = b.Vert(from.v[k], from.n[k], from.uv[k], from.col[k]);
                else b.n[v] += from.n[k];
                to[k] = v;
            }
            for (int v = 0; v < b.n.Count; v++) b.n[v] = b.n[v].normalized;
            for (int i = 0; i < wood; i += 3) Put(0, to[tris[i]], to[tris[i + 1]], to[tris[i + 2]]);
            for (int i = wood; i < tris.Length; i++)
            {
                int k = tris[i];
                if (to[k] == 0) to[k] = 1 + b.Vert(from.v[k], from.n[k], from.uv[k], from.col[k]);
            }
            for (int i = wood; i < tris.Length; i += 3) Put(1, to[tris[i]] - 1, to[tris[i + 1]] - 1, to[tris[i + 2]] - 1);
            return b;
        }

        /// <summary>#333: a bush of a scanned tree's crown (its coarse level, no wood): every <paramref name="every"/>-th twig,
        /// grown <paramref name="grow"/> times about its middle, the crown pressed to wide × high m and set on the ground.</summary>
        public static Mesh Shrub(string name, float wide, float high, int every, float grow)
        {
            var file = Resources.Load<TextAsset>("Trees/" + name);
            if (file == null) return null;
            var b = new Builder();
            using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(file.bytes)))
            {
                r.ReadInt32();
                int levels = r.ReadInt32(), verts = 0, wood = 0, leaves = 0;
                for (int l = 0; l < levels; l++)
                {
                    verts = r.ReadInt32(); wood = r.ReadInt32(); leaves = r.ReadInt32();
                    if (l < levels - 1) r.BaseStream.Seek(verts * 36L + (wood + leaves) * 4L, System.IO.SeekOrigin.Current);
                }
                var pos = new Vector3[verts]; var nrm = new Vector3[verts]; var uv = new Vector2[verts]; var shade = new float[verts];
                for (int i = 0; i < verts; i++)
                {
                    pos[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    nrm[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                    shade[i] = r.ReadSingle();
                }
                r.BaseStream.Seek(wood * 4L, System.IO.SeekOrigin.Current);
                var tri = new int[leaves];
                Vector3 lo = Vector3.one * 1e9f, hi = -lo;
                for (int i = 0; i < leaves; i++) { tri[i] = r.ReadInt32(); lo = Vector3.Min(lo, pos[tri[i]]); hi = Vector3.Max(hi, pos[tri[i]]); }
                var mid = new Vector3((lo.x + hi.x) * 0.5f, lo.y, (lo.z + hi.z) * 0.5f);
                var k = new Vector3(wide / (hi.x - lo.x), high / (hi.y - lo.y), wide / (hi.z - lo.z));
                var inv = new Vector3(1f / k.x, 1f / k.y, 1f / k.z);
                // a twig: a run of triangles that share vertices
                var seen = new Dictionary<int, int>();
                for (int i = 0, twig = 0; i < leaves; twig++)
                {
                    seen.Clear();
                    int e = i;
                    Vector3 c = Vector3.zero;
                    while (e < leaves && (e == i || seen.ContainsKey(tri[e]) || seen.ContainsKey(tri[e + 1]) || seen.ContainsKey(tri[e + 2])))
                    {
                        for (int q = 0; q < 3; q++) if (!seen.ContainsKey(tri[e + q])) { seen[tri[e + q]] = -1; c += pos[tri[e + q]]; }
                        e += 3;
                    }
                    c /= seen.Count;
                    if (twig % every == 0)
                        for (int t = i; t < e; t++)
                        {
                            int from = tri[t];
                            if (seen[from] < 0)
                            {
                                Vector3 p = Vector3.Scale(c + (pos[from] - c) * grow - mid, k);
                                seen[from] = b.Vert(p, Vector3.Scale(nrm[from], inv).normalized, uv[from], new Color(shade[from], Mathf.Clamp01(p.y / high), 0f, 1f));
                            }
                            tri[t] = seen[from];
                            if ((t - i) % 3 == 2) b.Tri(0, tri[t - 2], tri[t - 1], tri[t]);
                        }
                    i = e;
                }
            }
            return b.Build($"Shrub {name} /{every}", packed: true);
        }

        // ------------------------------------------------------------------ broadleaf tree

        public static Mesh Tree(int variant, int lod)
        {
            var old = Seed(2000 + variant);
            var b = new Builder();
            float H = TreeHeight * Random.Range(0.85f, 1.15f);
            float trunkH = H * Random.Range(0.38f, 0.5f);
            Vector3 lean = new Vector3(Random.Range(-0.6f, 0.6f), 0f, Random.Range(-0.6f, 0.6f));
            Vector3 TrunkPath(float t) => new Vector3(0f, trunkH * t, 0f) + lean * t * t;
            float r0 = Random.Range(0.3f, 0.42f);
            int sides = lod == 0 ? 6 : lod == 1 ? 5 : 3;   // #295: 6 near (was 8)
            Tube(b, 0, TrunkPath, t => r0 * Mathf.Lerp(1f, 0.7f, t) * (1f + 0.5f * Mathf.Pow(1f - t, 6f)), sides, lod == 0 ? 5 : 1, 2.5f, 1f);

            // crown: clumps on an ellipsoid above the trunk, each a ball of leaf cards
            Vector3 fork = TrunkPath(1f);
            float crownR = H * Random.Range(0.3f, 0.4f), crownH = (H - trunkH) * 0.5f;
            Vector3 crownC = fork + Vector3.up * crownH * 0.9f;
            int clumps = Random.Range(4, 7);
            var centres = new List<Vector3>();
            for (int c = 0; c < clumps; c++)
            {
                float az = (c + Random.Range(0f, 0.6f)) / clumps * Mathf.PI * 2f;
                float el = Random.Range(-0.1f, 0.8f);
                Vector3 p = crownC + new Vector3(Mathf.Cos(az) * crownR * (1f - el * 0.5f), el * crownH, Mathf.Sin(az) * crownR * (1f - el * 0.5f));
                centres.Add(p);
                if (lod < 2)   // a bough to each clump
                {
                    Vector3 from = fork, to = Vector3.Lerp(fork, p, 0.85f);
                    Tube(b, 0, t => Vector3.Lerp(from, to, t) + Vector3.up * Mathf.Sin(t * Mathf.PI) * 0.6f,
                         t => Mathf.Lerp(r0 * 0.55f, r0 * 0.18f, t), lod == 0 ? 4 : 3, lod == 0 ? 2 : 1, 2.5f, 0.5f);   // #295: 4 sides, 2 rings near (was 5 / 3)
                }
            }
            centres.Add(crownC + Vector3.up * crownH * 0.7f);   // the top
            int cardsPer = lod == 0 ? 9 : lod == 1 ? 4 : 2;
            float cardSize = lod == 0 ? 4.2f : lod == 1 ? 6.3f : 8.9f;   // #295: the lower levels carry the same leaf area as LOD0 (fewer, bigger cards — was −21…−29 %: the crowns thinned with distance)
            foreach (var cc in centres)
            {
                float clumpR = crownR * Random.Range(0.45f, 0.65f);
                for (int k = 0; k < cardsPer; k++)
                    Card(b, 1, cc + Random.insideUnitSphere * clumpR * 0.7f, cardSize * Random.Range(0.8f, 1.15f), crownC, cc);
            }
            Random.state = old;
            return b.Build($"Tree {variant} LOD{lod}", 1);
        }

        /// <summary>A leaf card at <paramref name="p"/>, facing a random way biased upward; normals out of the crown.</summary>
        static void Card(Builder b, int sub, Vector3 p, float size, Vector3 crownCentre, Vector3 clumpCentre)
        {
            Vector3 face = (Random.onUnitSphere + Vector3.up * 0.8f).normalized;
            Vector3 a = Vector3.Cross(face, Random.onUnitSphere).normalized;
            if (a.sqrMagnitude < 1e-4f) a = Vector3.right;
            Vector3 c = Vector3.Cross(face, a);
            float h = size * 0.5f;
            Vector3 Out(Vector3 q) => ((q - crownCentre).normalized * 0.6f + (q - clumpCentre).normalized * 0.4f + Vector3.up * 0.25f).normalized;
            Vector3 p0 = p - a * h - c * h, p1 = p + a * h - c * h, p2 = p + a * h + c * h, p3 = p - a * h + c * h;
            int i0 = b.Vert(p0, Out(p0), new Vector2(0f, 0f));
            int i1 = b.Vert(p1, Out(p1), new Vector2(1f, 0f));
            int i2 = b.Vert(p2, Out(p2), new Vector2(1f, 1f));
            int i3 = b.Vert(p3, Out(p3), new Vector2(0f, 1f));
            b.Quad(sub, i0, i1, i2, i3);
        }

        // ------------------------------------------------------------------ bush

        /// <summary>Undergrowth kinds (M19.13; the user: "few kinds of bushes"): 0 round leafy bush, 1 a bigger wider one,
        /// 2 fern, 3 tall narrow shrub, 4 large upright fern, 5 low wide mound. Ferns are fronds (the palm's leaf texture,
        /// IslandFlora), the rest leaf cards (the bush's).</summary>
        public static bool BushIsFern(int variant) => variant == 2 || variant == 4;

        public static Mesh Bush(int variant, int lod)
        {
            var old = Seed(3000 + variant);
            var b = new Builder();
            if (BushIsFern(variant))
            {
                // a rosette of fronds from the ground: rising, then arching over
                bool big = variant == 4;
                int fronds = lod == 0 ? (big ? 14 : 11) : lod == 1 ? 7 : 4;
                int segs = lod == 0 ? 5 : lod == 1 ? 3 : 1;
                float a0 = Random.Range(0f, 360f);
                for (int f = 0; f < fronds; f++)
                {
                    float az = (a0 + f * 360f / fronds + Random.Range(-15f, 15f)) * Mathf.Deg2Rad;
                    Vector3 dir = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                    Vector3 across = Vector3.Cross(Vector3.up, dir);
                    float L = (big ? Random.Range(1.9f, 2.6f) : Random.Range(1.1f, 1.6f)) * (lod == 2 ? 1.15f : 1f);
                    float rise = big ? Random.Range(1.4f, 2.0f) : Random.Range(0.9f, 1.5f);
                    float droop = rise * Random.Range(0.75f, 1.0f);
                    float W = L * 0.42f;
                    int prevL = -1, prevC = -1, prevR = -1;
                    for (int sg = 0; sg <= segs; sg++)
                    {
                        float t = sg / (float)segs;
                        Vector3 c = dir * (L * t) + Vector3.up * (L * (rise * t - droop * t * t) + 0.05f);
                        float w = W * 0.5f * Mathf.Sin(Mathf.Lerp(0.25f, 1f, t) * Mathf.PI * 0.95f + 0.1f);
                        Vector3 slope = (dir + Vector3.up * (rise - 2f * droop * t)).normalized;
                        Vector3 nrm = Vector3.Cross(slope, across).normalized;
                        if (nrm.y < 0f) nrm = -nrm;
                        Vector3 outward = (dir * 0.5f + nrm).normalized;
                        float v = t * 0.96f + 0.02f;
                        int l = b.Vert(c - across * w - nrm * w * 0.25f, outward, new Vector2(0f, v));
                        int cc = b.Vert(c, outward, new Vector2(0.5f, v));
                        int r = b.Vert(c + across * w - nrm * w * 0.25f, outward, new Vector2(1f, v));
                        if (sg > 0)
                        {
                            b.Quad(0, prevL, l, cc, prevC);
                            b.Quad(0, prevC, cc, r, prevR);
                        }
                        prevL = l; prevC = cc; prevR = r;
                    }
                }
                Random.state = old;
                return b.Build($"Fern {variant} LOD{lod}", 0);
            }
            // leaf-card shrubs of different builds
            float hMul = variant == 3 ? 1.6f : variant == 5 ? 0.55f : variant == 1 ? 1.15f : 1f;
            float rMul = variant == 3 ? 0.55f : variant == 5 ? 1.5f : variant == 1 ? 1.25f : 1f;
            float H = BushHeight * hMul;
            float R = BushHeight * Random.Range(0.6f, 0.85f) * rMul;
            Vector3 centre = new Vector3(0f, H * 0.35f, 0f);
            int cards = (lod == 0 ? 14 : lod == 1 ? 6 : 3) * (variant == 5 || variant == 1 ? 2 : 1) / (lod == 2 ? 1 : 1);
            float size = (lod == 0 ? 2f : lod == 1 ? 3.05f : 4.3f) * (variant == 5 ? 0.85f : 1f);   // #295: the lower levels carry the same leaf area as LOD0 (fewer, bigger cards — was −21…−29 %: the crowns thinned with distance)
            for (int k = 0; k < cards; k++)
            {
                Vector3 p = centre + Vector3.Scale(Random.insideUnitSphere, new Vector3(R * 0.7f, H * 0.3f, R * 0.7f));
                p.y = Mathf.Max(p.y, size * 0.25f);
                Card(b, 0, p, size * Random.Range(0.8f, 1.2f), centre - Vector3.up * H * 0.4f, centre);
            }
            Random.state = old;
            return b.Build($"Bush {variant} LOD{lod}", 0);
        }

        // ------------------------------------------------------------------ ground under palms (M19.15)

        public const int GroundPatchVariants = 6, DryFrondVariants = 6;

        /// <summary>
        /// The ground under a palm on the sand (the user's reference: roots, dry leaves and darker earth round the foot;
        /// "not the same each time"): a flat disc of ragged outline (three lobes of random phase), radius ≈ 1 (scaled 2–4
        /// m), a little domed. Vertex alpha fades it out toward the edge; GroundPatch.shader draws litter, dark earth and
        /// roots over the sand in it, each by a hash of its place.
        /// </summary>
        public static Mesh GroundPatch(int variant, int lod)
        {
            var old = Seed(5000 + variant);
            var b = new Builder();
            int seg = lod == 0 ? 24 : lod == 1 ? 14 : 8, rings = lod == 0 ? 5 : lod == 1 ? 3 : 2;
            float p1 = Random.Range(0f, 6.28f), p2 = Random.Range(0f, 6.28f), p3 = Random.Range(0f, 6.28f);
            float a1 = Random.Range(0.12f, 0.25f), a2 = Random.Range(0.08f, 0.18f), a3 = Random.Range(0.04f, 0.1f);
            float sx = Random.Range(0.75f, 1.25f);
            float R(float th) => 1f + a1 * Mathf.Sin(2f * th + p1) + a2 * Mathf.Sin(3f * th + p2) + a3 * Mathf.Sin(5f * th + p3);
            int centre = b.Vert(new Vector3(0f, 0.05f, 0f), Vector3.up, new Vector2(0.5f, 0.5f), Color.white);
            int prevRing = -1;
            for (int r = 1; r <= rings; r++)
            {
                float t = r / (float)rings;
                int ringStart = b.v.Count;
                for (int q = 0; q < seg; q++)
                {
                    float th = q * 6.2832f / seg;
                    float rr = R(th) * t;
                    Vector3 p = new Vector3(Mathf.Cos(th) * rr * sx, 0.05f * (1f - t * t), Mathf.Sin(th) * rr / sx);
                    float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 0.4f) / 0.6f));
                    b.Vert(p, Vector3.up, new Vector2(p.x * 0.5f + 0.5f, p.z * 0.5f + 0.5f), new Color(1f, 1f, 1f, a));
                }
                for (int q = 0; q < seg; q++)
                {
                    int q1 = (q + 1) % seg;
                    if (r == 1) b.Tri(0, centre, ringStart + q1, ringStart + q);
                    else b.Quad(0, prevRing + q, prevRing + q1, ringStart + q1, ringStart + q);
                }
                prevRing = ringStart;
            }
            Random.state = old;
            return b.Build($"Palm ground {variant} LOD{lod}");
        }

        /// <summary>A dead palm frond lying on the ground (M19.15): the frond of Palm, flattened, its tip on the sand,
        /// a little twisted; length ≈ 3–4.5 m. The palm's leaf texture, tinted dry (IslandFlora).</summary>
        public static Mesh DryFrond(int variant, int lod)
        {
            var old = Seed(6000 + variant);
            var b = new Builder();
            float L = Random.Range(3f, 4.5f), W = L * Random.Range(0.45f, 0.6f);
            float arch = Random.Range(0.08f, 0.25f), bend = Random.Range(-0.35f, 0.35f), twist = Random.Range(-0.4f, 0.4f);
            int segs = lod == 0 ? 6 : lod == 1 ? 3 : 1;
            int pl = -1, pc = -1, pr = -1;
            for (int s = 0; s <= segs; s++)
            {
                float t = s / (float)segs;
                Vector3 c = new Vector3(L * (t - 0.4f), 0.04f + arch * Mathf.Sin(Mathf.PI * t), bend * L * t * t);
                Vector3 across = new Vector3(-bend * 2f * t, Mathf.Sin(twist * t), 1f).normalized;
                float w = W * 0.5f * Mathf.Lerp(0.6f, 1f, Mathf.Sin(Mathf.PI * Mathf.Lerp(0.15f, 1f, t)));
                float v = t * 0.96f + 0.02f;
                // the leaflets droop to the ground on both sides of the midrib
                int l = b.Vert(c - across * w - Vector3.up * (c.y - 0.02f), Vector3.up, new Vector2(0f, v));
                int cc = b.Vert(c, Vector3.up, new Vector2(0.5f, v));
                int r = b.Vert(c + across * w - Vector3.up * (c.y - 0.02f), Vector3.up, new Vector2(1f, v));
                if (s > 0) { b.Quad(0, pl, l, cc, pc); b.Quad(0, pc, cc, r, pr); }
                pl = l; pc = cc; pr = r;
            }
            Random.state = old;
            return b.Build($"Dry frond {variant} LOD{lod}");
        }

        // ------------------------------------------------------------------ more kinds of trees (M19.24, PLAN_TerrainAAA 10.2)

        /// <summary>Nominal heights of the new kinds (the scatter scales from them; IslandMap.AddCanopy, chunk bounds).</summary>
        public const float FanPalmHeight = 9f, PandanusHeight = 7f, UmbrellaHeight = 13f, CloudTreeHeight = 9f, CasuarinaHeight = 18f;

        /// <summary>
        /// A bent card: <paramref name="at"/> is the middle of its bottom edge (the texture's bottom centre, where a
        /// leaf's stalk is), it runs <paramref name="h"/> along <paramref name="up"/> and ±w/2 along <paramref name="side"/>,
        /// cupped along its width (the middle column pushed out along <paramref name="face"/> by <paramref name="cup"/> × w)
        /// and drooping along its length (down by <paramref name="droop"/> × h × t²). Normals out of the crown.
        /// </summary>
        static void CardGrid(Builder b, int sub, Vector3 at, Vector3 up, Vector3 side, Vector3 face, float w, float h,
                             int nu, int nv, float cup, float droop, Vector3 crownCentre)
        {
            int start = b.v.Count;
            for (int j = 0; j <= nv; j++)
            {
                float t = j / (float)nv;
                for (int i = 0; i <= nu; i++)
                {
                    float s = i / (float)nu;
                    float c = 1f - (2f * s - 1f) * (2f * s - 1f);   // 1 in the middle column, 0 at the edges
                    Vector3 p = at + up * (h * t) + side * (w * (s - 0.5f)) + face * (cup * w * c * Mathf.Min(1f, t * 3f))
                              - Vector3.up * (droop * h * t * t);
                    Vector3 nrm = ((p - crownCentre).normalized * 0.6f + face * 0.4f + Vector3.up * 0.2f).normalized;
                    b.Vert(p, nrm, new Vector2(s, t * 0.98f + 0.01f));
                }
            }
            for (int j = 0; j < nv; j++)
                for (int i = 0; i < nu; i++)
                {
                    int a = start + j * (nu + 1) + i;
                    b.Quad(sub, a, a + 1, a + nu + 2, a + nu + 1);
                }
        }

        /// <summary>A fan palm (Livistona, Pritchardia): a slender straight trunk and a round head of 14–22 pleated fans
        /// on long stalks, the fan leaf texture (FloraLeafFan) on cupped cards.</summary>
        public static Mesh FanPalm(int variant, int lod)
        {
            var old = Seed(7000 + variant);
            var b = new Builder();
            float H = FanPalmHeight * Random.Range(0.8f, 1.15f);
            Vector3 lean = new Vector3(Random.Range(-0.08f, 0.08f), 0f, Random.Range(-0.08f, 0.08f)) * H;
            Vector3 Path(float t) => new Vector3(0f, H * t, 0f) + lean * (t * t);
            int sides = lod == 0 ? 7 : lod == 1 ? 5 : 3;
            Tube(b, 0, Path, t => Mathf.Lerp(0.2f, 0.15f, t) * (1f + 0.4f * Mathf.Pow(1f - t, 6f)), sides, lod == 0 ? 6 : 1, 1.4f, 1f);
            Vector3 top = Path(1f);
            int fans = lod == 0 ? Random.Range(14, 23) : lod == 1 ? 10 : 6;
            for (int f = 0; f < fans; f++)
            {
                float az = Random.Range(0f, Mathf.PI * 2f), el = Random.Range(-0.45f, 0.95f);
                Vector3 dir = new Vector3(Mathf.Cos(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Sin(az) * Mathf.Cos(el));
                float stalk = Random.Range(0.9f, 1.9f), R = Random.Range(1.2f, 1.7f) * (lod == 2 ? 1.2f : 1f);
                Vector3 end = top + dir * stalk;
                if (lod < 2) Tube(b, 0, t => Vector3.Lerp(top, end, t) + Vector3.up * Mathf.Sin(t * Mathf.PI) * 0.15f, t => 0.035f, 3, 1, 1f, 0.3f);
                // the fan's plane: its length along the stalk's way out, turned up a little; its face toward the sky-side
                Vector3 upv = (dir + Vector3.up * 0.25f).normalized;
                Vector3 side = Vector3.Cross(upv, Vector3.up).sqrMagnitude > 1e-3f ? Vector3.Cross(upv, Vector3.up).normalized : Vector3.right;
                side = Quaternion.AngleAxis(Random.Range(-25f, 25f), upv) * side;
                Vector3 face = Vector3.Cross(side, upv).normalized;
                if (face.y < 0f) face = -face;
                CardGrid(b, 1, end, upv, side, face, 2f * R, 2f * R, lod == 0 ? 2 : 1, lod == 0 ? 2 : 1, lod == 2 ? 0f : 0.12f, 0.15f, top);
            }
            Random.state = old;
            return b.Build($"FanPalm {variant} LOD{lod}", 1);
        }

        /// <summary>A pandanus (screw pine): a short trunk on a cone of stilt roots, forking into 2–4 bare boughs, each with a
        /// fountain tuft of long strap leaves (three crossed cards of the tuft texture, FloraLeafPandanus).</summary>
        public static Mesh Pandanus(int variant, int lod)
        {
            var old = Seed(7100 + variant);
            var b = new Builder();
            float H = PandanusHeight * Random.Range(0.8f, 1.2f);
            float rootTop = Random.Range(1.0f, 1.8f), trunkH = H * Random.Range(0.45f, 0.6f);
            Vector3 lean = new Vector3(Random.Range(-0.6f, 0.6f), 0f, Random.Range(-0.6f, 0.6f));
            Vector3 Trunk(float t) => new Vector3(0f, Mathf.Lerp(rootTop * 0.6f, trunkH, t), 0f) + lean * t;
            int sides = lod == 0 ? 6 : lod == 1 ? 4 : 3;
            Tube(b, 0, Trunk, t => Mathf.Lerp(0.2f, 0.14f, t), sides, lod == 0 ? 4 : 1, 1.2f, 1f);
            if (lod < 2)
            {
                int roots = lod == 0 ? Random.Range(6, 10) : 4;
                for (int q = 0; q < roots; q++)
                {
                    float az = q * Mathf.PI * 2f / roots + Random.Range(-0.3f, 0.3f);
                    Vector3 d = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                    float y0 = rootTop * Random.Range(0.6f, 1.1f), reach = Random.Range(0.7f, 1.5f);
                    Vector3 from = new Vector3(0f, y0, 0f) + d * 0.12f, to = d * reach - Vector3.up * 0.3f;
                    Tube(b, 0, t => Vector3.Lerp(from, to, t) + d * Mathf.Sin(t * Mathf.PI) * 0.15f, t => Mathf.Lerp(0.07f, 0.05f, t),
                         3, lod == 0 ? 2 : 1, 0.8f, 0.4f);   // #295: 3 sides, 2 rings (was 4 / 3 near): half the triangles
                }
            }
            Vector3 fork = Trunk(1f);
            int boughs = Random.Range(2, 5);
            for (int k = 0; k < boughs; k++)
            {
                float az = (k + Random.Range(0f, 0.5f)) / boughs * Mathf.PI * 2f;
                Vector3 d = new Vector3(Mathf.Cos(az), Random.Range(0.7f, 1.3f), Mathf.Sin(az)).normalized;
                Vector3 end = fork + d * Random.Range(1.2f, 2.4f);
                Tube(b, 0, t => Vector3.Lerp(fork, end, t), t => Mathf.Lerp(0.12f, 0.08f, t), lod == 0 ? 5 : 3, 1, 1.2f, 0.5f);
                Tuft(b, 1, end - Vector3.up * 0.2f, Random.Range(2.3f, 3.2f), lod == 2 ? 2 : 3, fork + Vector3.up);
            }
            Random.state = old;
            return b.Build($"Pandanus {variant} LOD{lod}", 1);
        }

        /// <summary>A tuft: <paramref name="cards"/> crossed cards of a whole-tuft texture standing on <paramref name="at"/>,
        /// leaning out a little.</summary>
        static void Tuft(Builder b, int sub, Vector3 at, float size, int cards, Vector3 crownCentre)
        {
            float a0 = Random.Range(0f, 180f);
            for (int c = 0; c < cards; c++)
            {
                float az = (a0 + c * 180f / cards) * Mathf.Deg2Rad;
                Vector3 side = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                Vector3 face = Vector3.Cross(side, Vector3.up);
                Vector3 up = (Vector3.up + face * Random.Range(-0.2f, 0.2f)).normalized;
                CardGrid(b, sub, at, up, side, face, size * 0.95f, size, 1, 1, 0f, 0f, crownCentre);
            }
        }

        /// <summary>An umbrella tree (Terminalia, the open lowland and dry hillside kind): a trunk forking into 3–5 limbs
        /// that spread wide, and a flat broad crown of leaf clumps turned to the sky (the broadleaf texture).</summary>
        public static Mesh Umbrella(int variant, int lod)
        {
            var old = Seed(7200 + variant);
            var b = new Builder();
            float H = UmbrellaHeight * Random.Range(0.85f, 1.1f);
            float trunkH = H * Random.Range(0.4f, 0.5f);
            Vector3 lean = new Vector3(Random.Range(-0.5f, 0.5f), 0f, Random.Range(-0.5f, 0.5f));
            Vector3 TrunkPath(float t) => new Vector3(0f, trunkH * t, 0f) + lean * t * t;
            float r0 = Random.Range(0.32f, 0.45f);
            int sides = lod == 0 ? 8 : lod == 1 ? 5 : 3;
            Tube(b, 0, TrunkPath, t => r0 * Mathf.Lerp(1f, 0.75f, t) * (1f + 0.5f * Mathf.Pow(1f - t, 6f)), sides, lod == 0 ? 5 : 1, 2.5f, 1f);
            Vector3 fork = TrunkPath(1f);
            float crownR = H * Random.Range(0.5f, 0.62f), crownY = H * 0.85f;
            int limbs = Random.Range(3, 6);
            var centres = new List<Vector3>();
            for (int k = 0; k < limbs; k++)
            {
                float az = (k + Random.Range(0f, 0.6f)) / limbs * Mathf.PI * 2f;
                Vector3 end = new Vector3(Mathf.Cos(az) * crownR * Random.Range(0.55f, 0.8f), crownY - Random.Range(0.5f, 1.5f), Mathf.Sin(az) * crownR * Random.Range(0.55f, 0.8f));
                if (lod < 2)
                    Tube(b, 0, t => Vector3.Lerp(fork, end, t) + Vector3.up * Mathf.Sin(t * Mathf.PI) * 0.8f,
                         t => Mathf.Lerp(r0 * 0.55f, r0 * 0.2f, t), lod == 0 ? 5 : 3, lod == 0 ? 3 : 1, 2.5f, 0.5f);
                centres.Add(end + Vector3.up * 0.6f);
            }
            int extra = Random.Range(4, 7);
            for (int k = 0; k < extra; k++)
            {
                float az = Random.Range(0f, Mathf.PI * 2f), rr = Mathf.Sqrt(Random.value) * crownR * 0.9f;
                centres.Add(new Vector3(Mathf.Cos(az) * rr, crownY + Random.Range(-0.3f, 0.6f), Mathf.Sin(az) * rr));
            }
            Vector3 crownC = new Vector3(0f, crownY - 1.5f, 0f);
            int cardsPer = lod == 0 ? 7 : lod == 1 ? 3 : 2;
            float cardSize = lod == 0 ? 4.4f : lod == 1 ? 6.7f : 8.2f;   // #295: the lower levels carry the same leaf area as LOD0 (fewer, bigger cards — was −21…−29 %: the crowns thinned with distance)
            foreach (var cc in centres)
                for (int k = 0; k < cardsPer; k++)
                {
                    Vector3 p = cc + Vector3.Scale(Random.insideUnitSphere, new Vector3(2.4f, 0.6f, 2.4f));
                    FlatCard(b, 1, p, cardSize * Random.Range(0.8f, 1.15f), crownC);
                }
            Random.state = old;
            return b.Build($"Umbrella {variant} LOD{lod}", 1);
        }

        /// <summary>A leaf card turned mostly to the sky (a flat crown's layer).</summary>
        static void FlatCard(Builder b, int sub, Vector3 p, float size, Vector3 crownCentre)
        {
            Vector3 face = (Random.onUnitSphere * 0.45f + Vector3.up).normalized;
            Vector3 a = Vector3.Cross(face, Random.onUnitSphere).normalized;
            if (a.sqrMagnitude < 1e-4f) a = Vector3.right;
            Vector3 c = Vector3.Cross(face, a);
            float h = size * 0.5f;
            Vector3 Out(Vector3 q) => ((q - crownCentre).normalized * 0.5f + Vector3.up * 0.5f).normalized;
            Vector3 p0 = p - a * h - c * h, p1 = p + a * h - c * h, p2 = p + a * h + c * h, p3 = p - a * h + c * h;
            int i0 = b.Vert(p0, Out(p0), new Vector2(0f, 0f)), i1 = b.Vert(p1, Out(p1), new Vector2(1f, 0f));
            int i2 = b.Vert(p2, Out(p2), new Vector2(1f, 1f)), i3 = b.Vert(p3, Out(p3), new Vector2(0f, 1f));
            b.Quad(sub, i0, i1, i2, i3);
        }

        /// <summary>A cloud-forest tree (the island tops, PLAN_TerrainAAA 9.4): low, gnarled, a crooked trunk with thick
        /// twisting limbs and a dense rounded crown of small leaves (the bush texture), darker and mossy (IslandFlora tints).</summary>
        public static Mesh CloudTree(int variant, int lod)
        {
            var old = Seed(7300 + variant);
            var b = new Builder();
            float H = CloudTreeHeight * Random.Range(0.8f, 1.15f);
            float trunkH = H * Random.Range(0.3f, 0.4f);
            float ph1 = Random.Range(0f, 6.28f), ph2 = Random.Range(0f, 6.28f);
            Vector3 TrunkPath(float t) => new Vector3(Mathf.Sin(t * 4f + ph1) * 0.35f * t, trunkH * t, Mathf.Sin(t * 3.3f + ph2) * 0.35f * t);
            float r0 = Random.Range(0.3f, 0.42f);
            int sides = lod == 0 ? 7 : lod == 1 ? 5 : 3;
            Tube(b, 0, TrunkPath, t => r0 * Mathf.Lerp(1f, 0.7f, t) * (1f + 0.7f * Mathf.Pow(1f - t, 5f)), sides, lod == 0 ? 6 : 1, 2f, 1f);
            Vector3 fork = TrunkPath(1f);
            float crownR = H * Random.Range(0.38f, 0.48f);
            Vector3 crownC = fork + Vector3.up * (H - trunkH) * 0.45f;
            int clumps = Random.Range(6, 10);
            var centres = new List<Vector3>();
            for (int c = 0; c < clumps; c++)
            {
                float az = (c + Random.Range(0f, 0.7f)) / clumps * Mathf.PI * 2f, el = Random.Range(-0.3f, 0.7f);
                Vector3 p = crownC + new Vector3(Mathf.Cos(az) * crownR * (1f - el * 0.4f), el * crownR * 0.7f, Mathf.Sin(az) * crownR * (1f - el * 0.4f));
                centres.Add(p);
                if (lod < 2)
                {
                    Vector3 from = fork, to = Vector3.Lerp(fork, p, 0.8f);
                    float w = Random.Range(0.5f, 1.1f);
                    Tube(b, 0, t => Vector3.Lerp(from, to, t) + new Vector3(Mathf.Sin(t * 5f + c) * 0.3f, Mathf.Sin(t * Mathf.PI) * w, Mathf.Cos(t * 4f + c) * 0.3f),
                         t => Mathf.Lerp(r0 * 0.6f, r0 * 0.2f, t), lod == 0 ? 5 : 3, lod == 0 ? 4 : 1, 2f, 0.5f);
                }
            }
            centres.Add(crownC + Vector3.up * crownR * 0.5f);
            int cardsPer = lod == 0 ? 9 : lod == 1 ? 4 : 2;
            float cardSize = lod == 0 ? 3.2f : lod == 1 ? 4.8f : 6.8f;   // #295: the lower levels carry the same leaf area as LOD0 (fewer, bigger cards — was −21…−29 %: the crowns thinned with distance)
            foreach (var cc in centres)
            {
                float clumpR = crownR * Random.Range(0.4f, 0.55f);
                for (int k = 0; k < cardsPer; k++)
                    Card(b, 1, cc + Random.insideUnitSphere * clumpR * 0.7f, cardSize * Random.Range(0.8f, 1.15f), crownC, cc);
            }
            Random.state = old;
            return b.Build($"CloudTree {variant} LOD{lod}", 1);
        }

        /// <summary>A casuarina (she-oak, ironwood: windswept ridges, dry slopes and sandy backshores): a tall straight
        /// slender trunk and an airy, ragged conical crown of drooping wispy tufts (FloraLeafCasuarina).</summary>
        public static Mesh Casuarina(int variant, int lod)
        {
            var old = Seed(7400 + variant);
            var b = new Builder();
            float H = CasuarinaHeight * Random.Range(0.85f, 1.15f);
            Vector3 lean = new Vector3(Random.Range(-0.12f, 0.12f), 0f, Random.Range(-0.12f, 0.12f)) * H;
            Vector3 Path(float t) => new Vector3(0f, H * 0.95f * t, 0f) + lean * (t * t);
            int sides = lod == 0 ? 7 : lod == 1 ? 5 : 3;
            Tube(b, 0, Path, t => Mathf.Lerp(0.3f, 0.06f, t) * (1f + 0.4f * Mathf.Pow(1f - t, 6f)), sides, lod == 0 ? 6 : 1, 2f, 1f);
            Vector3 crownC = Path(0.65f);
            int tiers = lod == 0 ? Random.Range(7, 10) : lod == 1 ? 5 : 3;
            for (int k = 0; k < tiers; k++)
            {
                float t = Mathf.Lerp(0.3f, 0.97f, (k + Random.Range(0f, 0.5f)) / tiers);
                Vector3 c = Path(t);
                int per = lod == 0 ? Random.Range(3, 6) : 2;
                float reach = (1f - t) * H * 0.3f + 1f;
                for (int q = 0; q < per; q++)
                {
                    float az = Random.Range(0f, Mathf.PI * 2f);
                    Vector3 d = new Vector3(Mathf.Cos(az), Random.Range(-0.05f, 0.25f), Mathf.Sin(az)).normalized;
                    Vector3 end = c + d * reach * Random.Range(0.6f, 1.05f);
                    if (lod == 0) Tube(b, 0, s => Vector3.Lerp(c, end, s), s => Mathf.Lerp(0.07f, 0.03f, s), 3, 1, 1f, 0.3f);
                    // the tuft hangs from the branch's end: a card turned to face out, its top a little above the tip
                    float size = Random.Range(2.6f, 3.6f) * (lod == 2 ? 1.3f : 1f);
                    Vector3 side = Vector3.Cross(Vector3.up, d).normalized;
                    Vector3 face = Vector3.Cross(side, Vector3.up);
                    CardGrid(b, 1, end - Vector3.up * size * 0.6f, (Vector3.up + d * 0.25f).normalized, side, face, size, size,
                             1, lod == 0 ? 2 : 1, 0f, -0.1f, crownC);
                }
            }
            Random.state = old;
            return b.Build($"Casuarina {variant} LOD{lod}", 1);
        }

        /// <summary>A grass tuft for the ground near the camera (M19.24, PLAN_TerrainAAA 9.5): three crossed cards of the
        /// tuft texture (FloraGrassTuft), ≈ 0.8 m high.</summary>
        public static Mesh GrassTuft(int variant, int lod)
        {
            var old = Seed(7500 + variant);
            var b = new Builder();
            int cards = lod == 0 ? 3 : 2;
            float a0 = Random.Range(0f, 180f);
            for (int c = 0; c < cards; c++)
            {
                float az = (a0 + c * 180f / cards + Random.Range(-15f, 15f)) * Mathf.Deg2Rad;
                Vector3 side = new Vector3(Mathf.Cos(az), 0f, Mathf.Sin(az));
                Vector3 face = Vector3.Cross(side, Vector3.up);
                Vector3 up = (Vector3.up + face * Random.Range(-0.25f, 0.25f)).normalized;
                float hh = Random.Range(0.65f, 0.95f);
                int s0 = b.v.Count;
                CardGrid(b, 0, -Vector3.up * 0.05f, up, side, face, hh * 1.1f, hh, 1, lod == 0 ? 2 : 1, 0f, 0f, Vector3.up * -1.5f);
                for (int q = s0; q < b.n.Count; q++) b.n[q] = Vector3.Lerp(b.n[q], Vector3.up, 0.6f).normalized;   // lit like the ground under it
            }
            Random.state = old;
            return b.Build($"Grass {variant} LOD{lod}");
        }

        // ------------------------------------------------------------------ coral (M19.24, PLAN_TerrainAAA 10.5)

        public const int ReefShapes = 5;

        /// <summary>
        /// Coral for the reefs: 0 a brain-coral head (a lumpy dome), 1 a table coral (a wide flat plate on a short stalk),
        /// 2 a ridge of fused heads, 3 a cluster of knobs, 4 a flat broken platform (reef flat). Radius ≈ 1, the foot at
        /// y ≈ −0.3 (buried). Textured by the terrain's reef layer (IslandCliff shader, triplanar: no UVs needed).
        /// </summary>
        public static Mesh Reef(int shape, bool far)
        {
            var old = Seed(7600 + shape);
            // #355: the main mass 162 vertices, 42 from afar; the small ones 42 and 12 (they were 642 and 162)
            int subdiv = far ? 1 : 2, small = subdiv - 1;
            var b = new Builder();
            switch (shape)
            {
                case 0:
                    CoralPiece(b, subdiv, 801, new Vector3(1f, 0.62f, 0.95f), Vector3.zero, 1f, 0.16f);
                    break;
                case 1:
                    CoralPiece(b, small, 811, new Vector3(0.28f, 0.5f, 0.28f), Vector3.up * 0.1f, 1f, 0.05f);   // stalk
                    CoralPiece(b, subdiv, 812, new Vector3(1.35f, 0.16f, 1.2f), Vector3.up * 0.48f, 1f, 0.05f);                  // plate
                    break;
                case 2:
                    for (int p = 0; p < 4; p++)
                        CoralPiece(b, p == 0 ? subdiv : small, 821 + p, new Vector3(Random.Range(0.6f, 0.85f), Random.Range(0.45f, 0.65f), 0.6f),
                                   new Vector3((p - 1.5f) * 0.7f, 0f, Random.Range(-0.15f, 0.15f)), 1f, 0.12f);
                    break;
                case 3:
                    for (int p = 0; p < 6; p++)
                    {
                        float ang = p * 1.05f + Random.Range(-0.3f, 0.3f), rr = p == 0 ? 0f : Random.Range(0.45f, 0.8f);
                        CoralPiece(b, small, 831 + p, Vector3.one * Random.Range(0.3f, 0.45f) + Vector3.up * Random.Range(0f, 0.25f),
                                   new Vector3(Mathf.Cos(ang) * rr, Random.Range(-0.05f, 0.25f), Mathf.Sin(ang) * rr), 1f, 0.1f);
                    }
                    break;
                default:
                    CoralPiece(b, subdiv, 841, new Vector3(1.5f, 0.3f, 1.25f), Vector3.zero, 1f, 0.08f, true);
                    break;
            }
            Random.state = old;
            return b.Build($"Coral {shape}{(far ? " far" : "")}");
        }

        /// <summary>One coral mass: a noisy icosphere with a fine bumpy surface (<paramref name="bumps"/>: polyps, brain
        /// grooves), squashed, the foot flattened.</summary>
        static void CoralPiece(Builder b, int subdiv, int seed, Vector3 squash, Vector3 offset, float scale, float bumps, bool flatTop = false)
        {
            Icosphere(subdiv, out var pos, out var tris);
            for (int i = 0; i < pos.Count; i++)
            {
                Vector3 d = pos[i];
                float r = 1f + 0.18f * Noise3(seed, d * 1.6f) + bumps * Noise3(seed + 1, d * 7f) + bumps * 0.5f * Mathf.Abs(Noise3(seed + 2, d * 15f));
                Vector3 p = Vector3.Scale(d * r, squash);
                if (flatTop && p.y > squash.y * 0.55f) p.y = squash.y * 0.55f + (p.y - squash.y * 0.55f) * 0.2f;
                float foot = -0.3f * squash.y / 0.6f;
                if (p.y < foot) p.y = foot + (p.y - foot) * 0.25f;
                pos[i] = p * scale + offset;
            }
            var nrm = new Vector3[pos.Count];
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 fn = Vector3.Cross(pos[tris[t + 1]] - pos[tris[t]], pos[tris[t + 2]] - pos[tris[t]]);
                nrm[tris[t]] += fn; nrm[tris[t + 1]] += fn; nrm[tris[t + 2]] += fn;
            }
            int s0 = b.v.Count;
            for (int i = 0; i < pos.Count; i++) b.Vert(pos[i], nrm[i], new Vector2(pos[i].x, pos[i].z));
            for (int t = 0; t < tris.Count; t += 3) b.Tri(0, s0 + tris[t], s0 + tris[t + 1], s0 + tris[t + 2]);
        }

        // ------------------------------------------------------------------ rock

        /// <param name="variant">0–3 a single broken stone; 4 a flat slab; 5 three stones grown into each other; 6 five
        /// (2026-12-09, the user: flat ones, chunky ones, "several stones one in another for a strange shape")</param>
        /// <param name="far">a cluster without its two last stones; a single stone is the same at every distance</param>
        /// <param name="uvPerUnit">texture tiles per unit of the mesh (radius 1): small rocks tile less, big ones more</param>
        public static Mesh Rock(int variant, bool far, float uvPerUnit)
        {
            var old = Seed(4000 + variant);
            var b = new Builder();
            if (variant < 4)
                RockPiece(b, 13, new Vector3(Random.Range(0.8f, 1.3f), Random.Range(0.55f, 0.9f), Random.Range(0.8f, 1.3f)), Vector3.zero, 1f, uvPerUnit);
            else if (variant == 4)
                // a slab: wide, low, a flat broken top
                RockPiece(b, 9, new Vector3(Random.Range(1.3f, 1.6f), 0.32f, Random.Range(0.9f, 1.2f)), Vector3.zero, 1f, uvPerUnit, true);
            else
            {
                // a cluster: a main stone and smaller ones pushed into it (they overlap, so it reads as one odd rock)
                int pieces = variant == 5 || far ? 3 : 5;
                for (int p = 0; p < pieces; p++)
                {
                    float sc = p == 0 ? 0.8f : Random.Range(0.4f, 0.65f);
                    float ang = Random.Range(0f, Mathf.PI * 2f);
                    Vector3 off = p == 0 ? Vector3.zero : new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * Random.Range(0.55f, 0.85f)
                                                         + Vector3.up * Random.Range(-0.15f, 0.25f);
                    bool slab = p > 0 && Random.value < 0.35f;
                    Vector3 sq = slab ? new Vector3(1.4f, 0.35f, 1f) : new Vector3(Random.Range(0.75f, 1.25f), Random.Range(0.6f, 1.1f), Random.Range(0.75f, 1.25f));
                    RockPiece(b, p == 0 ? 11 : 8, sq, off, sc, uvPerUnit, slab);
                }
            }
            Random.state = old;
            return b.Build($"Rock {variant}{(far ? " far" : "")}");
        }

        /// <summary>#355 (the user: "a stone is faceted: as the icebergs, the fewest faces"): one stone into <paramref name="b"/>, a ball
        /// cut by <paramref name="cuts"/> planes and a flat base: each face flat, of its own corners — ≈ 6 vertices a face (it was a
        /// noisy ball of 240–3840).</summary>
        static void RockPiece(Builder b, int cuts, Vector3 squash, Vector3 offset, float scale, float uvPerUnit, bool flatTop = false)
        {
            var planes = new List<(Vector3 n, float d)> { (Vector3.down, 0.5f) };
            if (flatTop) planes.Add((new Vector3(Random.Range(-0.05f, 0.05f), 1f, Random.Range(-0.05f, 0.05f)).normalized, 0.75f));
            float turn = Random.Range(0f, Mathf.PI * 2f);
            for (int c = 0; c < cuts; c++)
            {
                // even over the ball above the base, each pushed off its place
                float y = Mathf.Lerp(0.95f, -0.45f, (c + 0.5f) / cuts), r = Mathf.Sqrt(1f - y * y), at = turn + c * 2.39996f;
                var n = (new Vector3(Mathf.Cos(at) * r, y, Mathf.Sin(at) * r) + Random.insideUnitSphere * 0.4f).normalized;
                planes.Add((n, Random.Range(0.72f, 1f)));
            }
            var face = new List<Vector3>();
            var kept = new List<Vector3>();
            for (int f = 0; f < planes.Count; f++)
            {
                // the plane as a wide square, cut by all the others
                var (n, d) = planes[f];
                Vector3 u = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized * 4f, w = Vector3.Cross(n, u);
                face.Clear();
                face.Add(n * d - u - w); face.Add(n * d - u + w); face.Add(n * d + u + w); face.Add(n * d + u - w);
                for (int g = 0; g < planes.Count && face.Count > 2; g++)
                {
                    if (g == f) continue;
                    kept.Clear();
                    for (int i = 0; i < face.Count; i++)
                    {
                        Vector3 p = face[i], q = face[(i + 1) % face.Count];
                        float a = Vector3.Dot(p, planes[g].n) - planes[g].d, e = Vector3.Dot(q, planes[g].n) - planes[g].d;
                        if (a <= 0f) kept.Add(p);
                        if (a < 0f != e < 0f && a != e) kept.Add(Vector3.Lerp(p, q, a / (a - e)));
                    }
                    (face, kept) = (kept, face);
                }
                for (int i = face.Count - 1; i >= 0 && face.Count > 2; i--)
                    if ((face[i] - face[(i + 1) % face.Count]).sqrMagnitude < 1e-4f) face.RemoveAt(i);
                if (face.Count < 3) continue;
                var out_ = new Vector3(n.x / squash.x, n.y / squash.y, n.z / squash.z).normalized;   // the face's normal once squashed
                Vector3 an = new Vector3(Mathf.Abs(out_.x), Mathf.Abs(out_.y), Mathf.Abs(out_.z));
                int first = b.v.Count;
                foreach (var p in face)
                {
                    Vector3 q = Vector3.Scale(p, squash) * scale + offset;
                    b.Vert(q, out_, (an.x >= an.y && an.x >= an.z ? new Vector2(q.z, q.y) : an.y >= an.z ? new Vector2(q.x, q.z) : new Vector2(q.x, q.y)) * uvPerUnit);
                }
                bool turned = Vector3.Dot(Vector3.Cross(b.v[first + 1] - b.v[first], b.v[first + 2] - b.v[first]), out_) < 0f;
                for (int i = 2; i < face.Count; i++)
                    if (turned) b.Tri(0, first, first + i, first + i - 1); else b.Tri(0, first, first + i - 1, first + i);
            }
        }

        // ------------------------------------------------------------------ cliff masses (PLAN_TerrainAAA §8)

        public const int CliffShapes = 4;

        /// <summary>
        /// A piece of a cliff: a fractured rock mass with flat broken faces and sharp edges, the thing a heightmap cannot
        /// hold (vertical faces, overhangs). Shapes: 0 wall slab, 1 block, 2 column / spire, 3 low ledge. Per geology
        /// (<paramref name="kind"/>, RockRelief): basalt — hexagonal joint columns; karst limestone — vertical flutes and
        /// a rounded crest; sandstone — horizontal beds standing out as ledges. Radius ≈ 1 at nominal size; local +z is the
        /// face (turned downhill when placed), +y up.
        /// </summary>
        public static Mesh Cliff(int shape, int kind, int lod)
        {
            var old = Seed(5000 + shape * 7 + kind * 31);
            // 2026-12-09 (the user: "could be good with more polygons, then LODs"): 20480 / 1280 / 320 triangles (was
            // 5120 / 1280 / 320); the same shape at every level, so the switch is not seen
            int subdiv = lod == 0 ? 5 : lod == 1 ? 3 : 2;
            Icosphere(subdiv, out var pos, out var tris);
            Vector3 squash = shape switch
            {
                // a wall slab, wide along the cliff (its x runs along the contour): neighbours join into one ledge band
                0 => kind == 0 ? new Vector3(1.1f, 1.75f, 0.55f) : new Vector3(1.75f, 1.2f, 0.6f),   // karst: taller
                1 => new Vector3(1.0f, 0.85f, 0.9f),
                2 => new Vector3(0.55f, 1.8f, 0.55f),
                _ => new Vector3(1.35f, 0.55f, 1.0f),
            };
            int seed = 191 + shape * 17 + kind * 5;

            // the fracture planes: mostly near-vertical (walls), a couple tilted (ledges, the broken top)
            var pn = new List<Vector3>();
            var pd = new List<float>();
            if (kind == 1)
            {
                // basalt: joint columns — six vertical faces 60° apart, then a tilted top
                float a0 = Random.Range(0f, 60f);
                for (int c = 0; c < 6; c++)
                {
                    float a = (a0 + c * 60f + Random.Range(-6f, 6f)) * Mathf.Deg2Rad;
                    pn.Add(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)));
                    pd.Add(Random.Range(0.62f, 0.85f));
                }
            }
            int cuts = kind == 1 ? 3 : kind == 0 ? 10 + Random.Range(0, 4) : 7 + Random.Range(0, 4);
            for (int c = 0; c < cuts; c++)
            {
                bool flat = c < 2;
                Vector3 n = flat ? new Vector3(Random.Range(-0.5f, 0.5f), 1f, Random.Range(-0.5f, 0.5f))
                                 : new Vector3(Random.Range(-1f, 1f), Random.Range(-0.35f, 0.35f), Random.Range(-1f, 1f));
                if (c == 1) n.y = -0.25f;   // an undercut: some faces lean out over the foot
                pn.Add(n.normalized);
                pd.Add(Random.Range(0.55f, 0.85f));
            }
            // chips: many small planes just under the surface — the edges and corners break into small facets and steps
            // (the fine geometry the extra triangles are for)
            int chips = 18 + Random.Range(0, 8);
            for (int c = 0; c < chips; c++)
            {
                Vector3 n = Random.onUnitSphere;
                if (n.y < -0.3f) n.y = -n.y;   // not on the buried foot
                pn.Add(n.normalized);
                pd.Add(Random.Range(0.8f, 0.95f));
            }

            var onPlane = new int[pos.Count];
            for (int i = 0; i < pos.Count; i++)
            {
                Vector3 d = pos[i];
                // karst less lumpy (its relief is the flutes), so the faces stay broken, not rounded
                float lump = kind == 0 ? 0.12f : 0.22f;
                float r = 1f + lump * Noise3(seed, d * 1.3f) + 0.08f * Noise3(seed + 1, d * 3.3f);
                Vector3 p = Vector3.Scale(d * r, squash);
                onPlane[i] = -1;
                for (int c = 0; c < pn.Count; c++)
                {
                    // planes scale with the shape's own extent along them
                    float ext = Vector3.Scale(pn[c], squash).magnitude;
                    float over = Vector3.Dot(p, pn[c]) - pd[c] * ext;
                    if (over > 0f) { p -= pn[c] * over; onPlane[i] = c; }
                }
                if (kind == 0)
                {
                    // karst flutes: vertical grooves cut into the faces
                    float ang = Mathf.Atan2(p.z, p.x);
                    float g = Mathf.Abs(Mathf.Sin(ang * 9f + 1.5f * Noise3(seed + 2, p * 0.8f)));
                    float k = 1f - 0.11f * (1f - g * g);
                    p.x *= k; p.z *= k;
                }
                else if (kind == 2)
                {
                    // sandstone beds: alternating hard (out) and soft (in) layers
                    float bed = p.y * 4.5f + 0.4f * Noise3(seed + 3, p * 0.6f);
                    float f = bed - Mathf.Floor(bed);
                    float k = 1f + 0.06f * (f < 0.65f ? 1f : -1.4f);
                    p.x *= k; p.z *= k;
                }
                // fine roughness, small enough to keep the broken faces flat; a ridged octave makes cracks and small ribs
                p += d * (0.018f * Noise3(seed + 4, d * 11f) - 0.022f * Mathf.Abs(Noise3(seed + 5, d * 6.5f)));
                float foot = -0.55f * squash.y;
                if (p.y < foot) p.y = foot + (p.y - foot) * 0.25f;
                pos[i] = p;
            }

            var nrm = new Vector3[pos.Count];
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 fn = Vector3.Cross(pos[tris[t + 1]] - pos[tris[t]], pos[tris[t + 2]] - pos[tris[t]]);
                nrm[tris[t]] += fn; nrm[tris[t + 1]] += fn; nrm[tris[t + 2]] += fn;
            }
            var b = new Builder();
            const float uvPerUnit = 2f;
            for (int t = 0; t < tris.Count; t += 3)
            {
                int ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                Vector3 a = pos[ia], bb = pos[ib], c = pos[ic];
                Vector3 fn = Vector3.Cross(bb - a, c - a);
                // a triangle on one fracture plane is flat-shaded: a crisp edge where two planes meet
                int pl = onPlane[ia];
                bool hard = pl >= 0 && onPlane[ib] == pl && onPlane[ic] == pl;
                Vector3 na = hard ? fn : nrm[ia], nb = hard ? fn : nrm[ib], nc = hard ? fn : nrm[ic];
                Vector3 an = new Vector3(Mathf.Abs(fn.x), Mathf.Abs(fn.y), Mathf.Abs(fn.z));
                System.Func<Vector3, Vector2> proj = an.x >= an.y && an.x >= an.z ? (q => new Vector2(q.z, q.y))
                                                   : an.y >= an.z ? (q => new Vector2(q.x, q.z)) : (q => new Vector2(q.x, q.y));
                int i0 = b.Vert(a, na, proj(a) * uvPerUnit);
                int i1 = b.Vert(bb, nb, proj(bb) * uvPerUnit);
                int i2 = b.Vert(c, nc, proj(c) * uvPerUnit);
                b.Tri(0, i0, i1, i2);
            }
            Random.state = old;
            return b.Build($"Cliff {shape}.{kind} LOD{lod}");
        }

        static void Icosphere(int subdiv, out List<Vector3> pos, out List<int> tris)
        {
            float t = (1f + Mathf.Sqrt(5f)) / 2f;
            pos = new List<Vector3>
            {
                new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0),
                new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t),
                new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1),
            };
            for (int i = 0; i < pos.Count; i++) pos[i] = pos[i].normalized;
            tris = new List<int>
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
            };
            for (int s = 0; s < subdiv; s++)
            {
                var mid = new Dictionary<long, int>();
                var next = new List<int>(tris.Count * 4);
                var p = pos;
                int Mid(int a, int c)
                {
                    long key = a < c ? ((long)a << 32) | (uint)c : ((long)c << 32) | (uint)a;
                    if (mid.TryGetValue(key, out int m)) return m;
                    p.Add(((p[a] + p[c]) * 0.5f).normalized);
                    mid[key] = p.Count - 1;
                    return p.Count - 1;
                }
                for (int i = 0; i < tris.Count; i += 3)
                {
                    int a = tris[i], bb = tris[i + 1], c = tris[i + 2];
                    int ab = Mid(a, bb), bc = Mid(bb, c), ca = Mid(c, a);
                    next.AddRange(new[] { a, ab, ca, bb, bc, ab, c, ca, bc, ab, bc, ca });
                }
                tris = next;
            }
        }

        /// <summary>Smooth 3D value noise, −1…1.</summary>
        static float Noise3(int seed, Vector3 p)
        {
            int x0 = Mathf.FloorToInt(p.x), y0 = Mathf.FloorToInt(p.y), z0 = Mathf.FloorToInt(p.z);
            float fx = p.x - x0, fy = p.y - y0, fz = p.z - z0;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy); fz = fz * fz * (3f - 2f * fz);
            float L(int x, int y, int z)
            {
                uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791 ^ seed * 2654435761u);
                h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
                return (h & 0xFFFF) / 32767.5f - 1f;
            }
            float X(int y, int z) => Mathf.Lerp(L(x0, y, z), L(x0 + 1, y, z), fx);
            float Y(int z) => Mathf.Lerp(X(y0, z), X(y0 + 1, z), fy);
            return Mathf.Lerp(Y(z0), Y(z0 + 1), fz);
        }
    }
}
