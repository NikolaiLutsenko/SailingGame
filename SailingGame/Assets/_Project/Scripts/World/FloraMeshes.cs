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

            public void Tri(int sub, int a, int b, int c) { tris[sub].Add(a); tris[sub].Add(b); tris[sub].Add(c); }
            public void Quad(int sub, int a, int b, int c, int d) { Tri(sub, a, b, c); Tri(sub, a, c, d); }

            public Mesh Build(string name)
            {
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
                m.UploadMeshData(true);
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
            int sides = lod == 0 ? 8 : lod == 1 ? 5 : 3, rings = lod == 0 ? 12 : lod == 1 ? 4 : 1;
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
                    Tube(b, 0, RootPath, RootRad, lod == 0 ? 5 : 3, lod == 0 ? 3 : 1, 0.6f, 0.5f);
                }
            }

            Vector3 top = Path(1f);
            int fronds = lod == 0 ? Random.Range(10, 14) : lod == 1 ? 8 : 5;
            int segs = lod == 0 ? 7 : lod == 1 ? 3 : 1;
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
            return b.Build($"Palm {variant} LOD{lod}");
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
            int sides = lod == 0 ? 8 : lod == 1 ? 5 : 3;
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
                         t => Mathf.Lerp(r0 * 0.55f, r0 * 0.18f, t), lod == 0 ? 5 : 3, lod == 0 ? 3 : 1, 2.5f, 0.5f);
                }
            }
            centres.Add(crownC + Vector3.up * crownH * 0.7f);   // the top
            int cardsPer = lod == 0 ? 9 : lod == 1 ? 4 : 2;
            float cardSize = lod == 0 ? 4.2f : lod == 1 ? 5.6f : 7.5f;
            foreach (var cc in centres)
            {
                float clumpR = crownR * Random.Range(0.45f, 0.65f);
                for (int k = 0; k < cardsPer; k++)
                    Card(b, 1, cc + Random.insideUnitSphere * clumpR * 0.7f, cardSize * Random.Range(0.8f, 1.15f), crownC, cc);
            }
            Random.state = old;
            return b.Build($"Tree {variant} LOD{lod}");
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
                return b.Build($"Fern {variant} LOD{lod}");
            }
            // leaf-card shrubs of different builds
            float hMul = variant == 3 ? 1.6f : variant == 5 ? 0.55f : variant == 1 ? 1.15f : 1f;
            float rMul = variant == 3 ? 0.55f : variant == 5 ? 1.5f : variant == 1 ? 1.25f : 1f;
            float H = BushHeight * hMul;
            float R = BushHeight * Random.Range(0.6f, 0.85f) * rMul;
            Vector3 centre = new Vector3(0f, H * 0.35f, 0f);
            int cards = (lod == 0 ? 14 : lod == 1 ? 6 : 3) * (variant == 5 || variant == 1 ? 2 : 1) / (lod == 2 ? 1 : 1);
            float size = (lod == 0 ? 2f : lod == 1 ? 2.6f : 3.2f) * (variant == 5 ? 0.85f : 1f);
            for (int k = 0; k < cards; k++)
            {
                Vector3 p = centre + Vector3.Scale(Random.insideUnitSphere, new Vector3(R * 0.7f, H * 0.3f, R * 0.7f));
                p.y = Mathf.Max(p.y, size * 0.25f);
                Card(b, 0, p, size * Random.Range(0.8f, 1.2f), centre - Vector3.up * H * 0.4f, centre);
            }
            Random.state = old;
            return b.Build($"Bush {variant} LOD{lod}");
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

        // ------------------------------------------------------------------ rock

        /// <param name="variant">0–3 a single broken stone; 4 a flat slab; 5 three stones grown into each other; 6 five
        /// (2026-12-09, the user: flat ones, chunky ones, "several stones one in another for a strange shape")</param>
        /// <param name="uvPerUnit">texture tiles per unit of the mesh (radius 1): small rocks tile less, big ones more</param>
        public static Mesh Rock(int variant, int lod, float uvPerUnit)
        {
            var old = Seed(4000 + variant);
            int subdiv = lod == 0 ? 3 : lod == 1 ? 2 : 1;
            var b = new Builder();
            if (variant < 4)
                RockPiece(b, subdiv, 77 + variant * 13, new Vector3(Random.Range(0.8f, 1.3f), Random.Range(0.55f, 0.9f), Random.Range(0.8f, 1.3f)),
                          Vector3.zero, 1f, uvPerUnit);
            else if (variant == 4)
                // a slab: wide, low, a flat broken top
                RockPiece(b, subdiv, 501, new Vector3(Random.Range(1.3f, 1.6f), 0.32f, Random.Range(0.9f, 1.2f)), Vector3.zero, 1f, uvPerUnit, true);
            else
            {
                // a cluster: a main stone and smaller ones pushed into it (they overlap, so it reads as one odd rock)
                int pieces = variant == 5 ? 3 : 5;
                for (int p = 0; p < pieces; p++)
                {
                    float sc = p == 0 ? 0.8f : Random.Range(0.4f, 0.65f);
                    float ang = Random.Range(0f, Mathf.PI * 2f);
                    Vector3 off = p == 0 ? Vector3.zero : new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * Random.Range(0.55f, 0.85f)
                                                         + Vector3.up * Random.Range(-0.15f, 0.25f);
                    bool slab = p > 0 && Random.value < 0.35f;
                    Vector3 sq = slab ? new Vector3(1.4f, 0.35f, 1f) : new Vector3(Random.Range(0.75f, 1.25f), Random.Range(0.6f, 1.1f), Random.Range(0.75f, 1.25f));
                    RockPiece(b, Mathf.Max(1, subdiv - (p == 0 ? 0 : 1)), 601 + variant * 37 + p * 11, sq, off, sc, uvPerUnit, slab);
                }
            }
            Random.state = old;
            return b.Build($"Rock {variant} LOD{lod}");
        }

        /// <summary>One stone into <paramref name="b"/>: a noisy icosphere squashed, cut by a few planes (flat broken faces),
        /// with a flatter base, at <paramref name="offset"/> × <paramref name="scale"/>.</summary>
        static void RockPiece(Builder b, int subdiv, int seed, Vector3 squash, Vector3 offset, float scale, float uvPerUnit, bool flatTop = false)
        {
            Icosphere(subdiv, out var pos, out var tris);
            int cuts = Random.Range(2, 5);
            var planeN = new Vector3[cuts + (flatTop ? 1 : 0)];
            var planeD = new float[planeN.Length];
            for (int c = 0; c < cuts; c++) { planeN[c] = Random.onUnitSphere; planeD[c] = Random.Range(0.72f, 0.92f); }
            if (flatTop) { planeN[cuts] = new Vector3(Random.Range(-0.15f, 0.15f), 1f, Random.Range(-0.15f, 0.15f)).normalized; planeD[cuts] = squash.y * 0.75f; }
            for (int i = 0; i < pos.Count; i++)
            {
                Vector3 d = pos[i];
                float r = 1f + 0.28f * Noise3(seed, d * 1.4f) + 0.1f * Noise3(seed + 1, d * 3.7f) + 0.035f * Noise3(seed + 2, d * 9f);
                Vector3 p = Vector3.Scale(d * r, squash);
                for (int c = 0; c < planeN.Length; c++)
                {
                    float over = Vector3.Dot(p, planeN[c]) - planeD[c];
                    if (over > 0f) p -= planeN[c] * over * 0.85f;
                }
                float baseY = -0.35f * squash.y / 0.7f;
                if (p.y < baseY) p.y = baseY + (p.y - baseY) * 0.3f;   // a flatter base (sits on the ground)
                pos[i] = p * scale + offset;
            }
            // smooth normals on the shared vertices, then each triangle gets its own vertices with a box-projected UV
            var nrm = new Vector3[pos.Count];
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 fn = Vector3.Cross(pos[tris[t + 1]] - pos[tris[t]], pos[tris[t + 2]] - pos[tris[t]]);
                nrm[tris[t]] += fn; nrm[tris[t + 1]] += fn; nrm[tris[t + 2]] += fn;
            }
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 a = pos[tris[t]], bb = pos[tris[t + 1]], c = pos[tris[t + 2]];
                Vector3 fn = Vector3.Cross(bb - a, c - a);
                Vector3 an = new Vector3(Mathf.Abs(fn.x), Mathf.Abs(fn.y), Mathf.Abs(fn.z));
                System.Func<Vector3, Vector2> proj = an.x >= an.y && an.x >= an.z ? (q => new Vector2(q.z, q.y))
                                                   : an.y >= an.z ? (q => new Vector2(q.x, q.z)) : (q => new Vector2(q.x, q.y));
                int i0 = b.Vert(a, nrm[tris[t]], proj(a) * uvPerUnit);
                int i1 = b.Vert(bb, nrm[tris[t + 1]], proj(bb) * uvPerUnit);
                int i2 = b.Vert(c, nrm[tris[t + 2]], proj(c) * uvPerUnit);
                b.Tri(0, i0, i1, i2);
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
