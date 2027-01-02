using System;
using System.Collections.Generic;
using SailingGame.MapGen;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// The large floes as meshes (MECHANICS.md M21.8, #402): every outline is its own, so they are baked once a battle into
    /// tiles, each drawn by one call — whole near the camera, without the deep end of the foot farther off. Made and drawn by IceRenderer.
    /// </summary>
    sealed class IceSheets : IDisposable
    {
        const float TileSize = 800f;        // m
        /// <summary>A tile nearer than this has the deep end of its foot too, m.</summary>
        const float WholeReach = 500f;

        struct Vertex { public Vector3 at; public uint normal; public Color32 kind; public uint floe; }

        struct Tile { public Mesh mesh; public Bounds bounds; public Vector3 at; }

        static readonly VertexAttributeDescriptor[] Layout =
        {
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4),
            new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.UInt32, 1),
        };

        readonly List<Tile> tiles = new List<Tile>();
        /// <summary>Where a floe is now: as IceSheets.shader. A field's radius is 0: it neither drifts nor rides the waves.</summary>
        struct Pose { public Vector2 rest; public float radius, yaw; public Vector2 moved, lean; }
        Pose[] poses = new Pose[0];
        int[] tileOf = new int[0];
        ComputeBuffer poseBuffer;
        readonly Material material;

        public IceSheets(Shader shader) { material = new Material(shader); }

        public void Dispose()
        {
            Clear();
            poseBuffer?.Release();
            UnityEngine.Object.Destroy(material);
        }

        void Clear()
        {
            foreach (var t in tiles) UnityEngine.Object.Destroy(t.mesh);
            tiles.Clear();
        }

        /// <param name="corner">world x, z of the map's corner</param>
        public void Make(IceMap map, Vector2 corner, float sea)
        {
            Clear();
            material.SetFloat("_IceSea", sea);
            int side = Mathf.CeilToInt(map.size / TileSize);
            var of = new List<int>[side * side];
            for (int k = 0; k < map.floes.Count; k++)
            {
                int i = Mathf.Clamp((int)((map.floes[k].x - map.origin) / TileSize), 0, side - 1), j = Mathf.Clamp((int)((map.floes[k].z - map.origin) / TileSize), 0, side - 1);
                (of[j * side + i] ??= new List<int>()).Add(k);
            }
            int count = Mathf.Max(map.floes.Count, 1);
            if (poses.Length != count)
            {
                poses = new Pose[count];
                tileOf = new int[count];
                poseBuffer?.Release();
                poseBuffer = new ComputeBuffer(count, 8 * 4);
            }
            for (int k = 0; k < map.floes.Count; k++)
            {
                var f = map.floes[k];
                poses[k] = new Pose { rest = new Vector2(f.x - map.origin, f.z - map.origin) + corner, radius = f.field ? 0f : f.radius };
            }
            poseBuffer.SetData(poses);
            material.SetBuffer("_IcePoses", poseBuffer);
            var verts = new List<Vertex>();
            var near = new List<ushort>();
            var far = new List<ushort>();
            for (int t = 0; t < of.Length; t++)
            {
                if (of[t] == null) continue;
                var middle = new Vector2((t % side + 0.5f) * TileSize, (t / side + 0.5f) * TileSize);   // from the map's corner
                verts.Clear(); near.Clear(); far.Clear();
                foreach (int k in of[t])
                {
                    int from = verts.Count;
                    tileOf[k] = tiles.Count;
                    Floe(map, map.floes[k], middle, verts, near, far);
                    if (map.floes[k].berg > 0) Frozen(map, map.floes[k], middle, verts, near, far);
                    for (int v = from; v < verts.Count; v++) { var at_ = verts[v]; at_.floe = (uint)k; verts[v] = at_; }
                }
                var at = new Vector3(corner.x + middle.x, sea, corner.y + middle.y);
                var mesh = new Mesh { name = "Ice sheets", hideFlags = HideFlags.DontSave };
                const MeshUpdateFlags quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
                mesh.SetVertexBufferParams(verts.Count, Layout);
                mesh.SetVertexBufferData(verts, 0, 0, verts.Count, 0, quiet);
                mesh.SetIndexBufferParams(near.Count + far.Count, IndexFormat.UInt16);
                mesh.SetIndexBufferData(near, 0, 0, near.Count, quiet);
                mesh.SetIndexBufferData(far, 0, near.Count, far.Count, quiet);
                var box = new Bounds(verts[0].at, Vector3.zero);
                foreach (var v in verts) box.Encapsulate(v.at);
                box.Expand(new Vector3(0f, 6f, 0f));       // they ride the waves
                mesh.subMeshCount = 2;
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, near.Count) { bounds = box, vertexCount = verts.Count }, quiet);
                mesh.SetSubMesh(1, new SubMeshDescriptor(near.Count, far.Count) { bounds = box, vertexCount = verts.Count }, quiet);
                mesh.bounds = box;
                mesh.UploadMeshData(true);
                box.center += at;
                tiles.Add(new Tile { mesh = mesh, bounds = box, at = at });
            }
        }

        /// <summary>A floe a ship has moved, as it is to be drawn now.</summary>
        public void Move(IceDrift d, Vector2 at, float yaw, Vector2 lean)
        {
            ref var p = ref poses[d.index];
            p.moved = at - p.rest; p.yaw = yaw; p.lean = lean;
            poseBuffer.SetData(poses, d.index, d.index, 1);
            var t = tiles[tileOf[d.index]];
            t.bounds.Encapsulate(new Bounds(new Vector3(at.x, t.at.y, at.y), new Vector3(2f * d.radius, 6f, 2f * d.radius)));
            tiles[tileOf[d.index]] = t;
        }

        /// <summary>Its middle, then five rings: on top near the rim, the rim, the side at the sea, the shelf under it, the foot drawn in below.</summary>
        static void Floe(IceMap map, in IceMap.Floe f, Vector2 middle, List<Vertex> verts, List<ushort> near, List<ushort> far)
        {
            const int Rings = 5;
            int n = f.count, from = f.first, first = verts.Count;
            if (first + 1 + Rings * n > 65535) return;      // never in an 800 m tile
            byte shade = (byte)(f.shade * 255f), field = (byte)(f.field ? 255 : 0);
            var c = new Vector2(f.x - map.origin - middle.x, f.z - map.origin - middle.y);
            Vector2 P(int i) { int k = from + (i + n) % n; return new Vector2(map.outlines[2 * k], map.outlines[2 * k + 1]); }

            verts.Add(new Vertex { at = new Vector3(c.x, f.high + (f.field ? 0.35f : 0.1f), c.y), normal = Packed(Vector3.up), kind = new Color32(0, 0, shade, field) });
            float rim = f.field ? 4f : 1.8f;
            for (int r = 0; r < Rings; r++)
                for (int i = 0; i < n; i++)
                {
                    Vector2 p = P(i), e = P(i + 1) - P(i - 1);
                    Vector2 o = new Vector2(e.y, -e.x).normalized;      // out of it: the outline goes anticlockwise
                    // uneven along the rim, the same in every ring
                    float own = Mathf.Repeat(Mathf.Sin((f.first + i) * 12.9898f) * 43758.5453f, 1f);
                    float out_, y;
                    Vector3 normal;
                    byte edge = 255, below = 255;
                    switch (r)
                    {
                        case 0: out_ = -rim * (0.7f + 0.6f * own); y = f.high + 0.04f; normal = Vector3.up; edge = below = 0; break;
                        case 1: out_ = 0f; y = f.high - 0.1f - 0.15f * own; normal = new Vector3(o.x * 0.5f, 1f, o.y * 0.5f); below = 0; break;
                        case 2: out_ = 0.25f; y = -0.35f; normal = new Vector3(o.x, 0.35f, o.y); break;
                        case 3: out_ = (f.field ? 2.6f : 1.2f) * (0.6f + 0.9f * own); y = -1.1f - 0.5f * own; normal = new Vector3(o.x * 0.5f, 1f, o.y * 0.5f); break;
                        default: out_ = -1.5f; y = -5f; normal = new Vector3(o.x, -0.3f, o.y); break;
                    }
                    verts.Add(new Vertex
                    {
                        at = new Vector3(c.x + p.x + o.x * out_, y, c.y + p.y + o.y * out_),
                        normal = Packed(normal.normalized), kind = new Color32(edge, below, shade, field),
                    });
                }
            int At(int r, int i) => first + 1 + r * n + i % n;
            for (int i = 0; i < n; i++)
            {
                Add(near, first, At(0, i + 1), At(0, i));
                for (int r = 0; r + 1 < Rings; r++) Wall(near, r, i);
                // the same but for the foot's deep end, which the sea hides: what is seen may not change with the distance
                Add(far, first, At(0, i + 1), At(0, i));
                for (int r = 0; r + 2 < Rings; r++) Wall(far, r, i);
            }
            void Wall(List<ushort> into, int r, int i)
            {
                Add(into, At(r, i), At(r, i + 1), At(r + 1, i));
                Add(into, At(r, i + 1), At(r + 1, i + 1), At(r + 1, i));
            }
            static void Add(List<ushort> into, int a, int b, int c) { into.Add((ushort)a); into.Add((ushort)b); into.Add((ushort)c); }
        }

        /// <summary>A giant iceberg frozen into the field (#402, the user): snow drifted up against its walls, and cracks in
        /// the ice round it — one broken line along the walls, others running out from it.</summary>
        static void Frozen(IceMap map, in IceMap.Floe f, Vector2 middle, List<Vertex> verts, List<ushort> near, List<ushort> far)
        {
            var b = map.bergs[f.berg - 1];
            var line = BergForge.All[b.shape].waterline;
            int n = line.Count, first = verts.Count;
            if (first + 3 * n + 1500 > 65535) return;
            var rng = new MapRandom(MapHash.Hash((ulong)(f.berg + 402), (ulong)(b.Radius * 1000f)));
            float yaw = b.yaw * Mathf.Deg2Rad, cos = Mathf.Cos(yaw), sin = Mathf.Sin(yaw), high = f.high;
            var wall = new Vector2[n];      // its waterline, from the map's middle
            float turn = 0f;
            for (int i = 0; i < n; i++)
            {
                float x = line[i].X * b.rx, z = line[i].Z * b.rz;
                wall[i] = new Vector2(b.x + x * cos + z * sin, b.z + z * cos - x * sin);
            }
            for (int i = 0, j = n - 1; i < n; j = i++) turn += (wall[j].x - b.x) * (wall[i].y - b.z) - (wall[i].x - b.x) * (wall[j].y - b.z);
            if (turn < 0f) Array.Reverse(wall);
            byte shade = (byte)(f.shade * 255f);
            void Put(Vector2 at, float y, Vector3 normal, Color32 kind) =>
                verts.Add(new Vertex { at = new Vector3(at.x - map.origin - middle.x, y, at.y - map.origin - middle.y), normal = Packed(normal.normalized), kind = kind });

            float seed = rng.Range(0f, 100f);
            for (int r = 0; r < 3; r++)
                for (int i = 0; i < n; i++)
                {
                    Vector2 e = wall[(i + 1) % n] - wall[(i + n - 1) % n], o = new Vector2(e.y, -e.x).normalized;
                    // here deep, there blown away
                    float deep = Mathf.PerlinNoise(wall[i].x / 38f + seed, wall[i].y / 38f);
                    float out_ = r == 0 ? -5f : r == 1 ? 3.5f + 3f * deep : 9f + 15f * deep;
                    float y = r == 0 ? 2f + 5f * deep : r == 1 ? 0.5f + 1.3f * deep : -0.15f;
                    // where the wall stands over the field's edge: no drift, its rings drawn into the berg under the sea
                    Vector2 far_ = wall[i] + o * (9f + 15f * deep);
                    if (!map.FloeAt(far_.x, far_.y, -1f)) { out_ = -5f - r; y = -high - 2f - r; }
                    Put(wall[i] + o * out_, high + y, new Vector3(o.x * 0.5f, 1f, o.y * 0.5f) * (r < 2 ? 1f : 0f) + (r == 2 ? Vector3.up : Vector3.zero), new Color32(0, 0, shade, 255));
                }
            for (int r = 0; r < 2; r++)
                for (int i = 0; i < n; i++)
                {
                    int p = first + r * n + i, q = first + r * n + (i + 1) % n;
                    foreach (var into in new[] { near, far })
                    {
                        into.Add((ushort)p); into.Add((ushort)q); into.Add((ushort)(p + n));
                        into.Add((ushort)q); into.Add((ushort)(q + n)); into.Add((ushort)(p + n));
                    }
                }

            // the cracks: thin strips on the ice; the shader fades them out far off
            void Crack(List<Vector2> way, float wide)
            {
                int from = verts.Count;
                for (int i = 0; i < way.Count; i++)
                {
                    Vector2 along = (way[Mathf.Min(i + 1, way.Count - 1)] - way[Mathf.Max(i - 1, 0)]).normalized, left = new Vector2(-along.y, along.x);
                    float w = wide * Mathf.Sin(Mathf.PI * Mathf.Clamp01((i + 0.15f) / (way.Count - 0.7f)));
                    Put(way[i] + left * w, high + 0.3f, Vector3.up, new Color32(0, 0, shade, 128));
                    Put(way[i] - left * w, high + 0.3f, Vector3.up, new Color32(0, 0, shade, 128));
                    if (i == 0) continue;
                    int k = from + 2 * i;
                    foreach (var into in new[] { near, far })
                    {
                        into.Add((ushort)(k - 2)); into.Add((ushort)k); into.Add((ushort)(k - 1));
                        into.Add((ushort)k); into.Add((ushort)(k + 1)); into.Add((ushort)(k - 1));
                    }
                }
            }
            var path = new List<Vector2>();
            var centre = new Vector2(b.x, b.z);
            // along the walls, in arcs
            for (float a = rng.Range(0f, 1f), end = a + 2f * Mathf.PI - 0.4f; a < end;)
            {
                float stop = Mathf.Min(a + rng.Range(0.5f, 1.3f), end), away = b.Radius + rng.Range(22f, 34f);
                path.Clear();
                for (; a < stop; a += 6f / away)
                {
                    var p = centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (away + 5f * Mathf.PerlinNoise(a * 9f, seed) + rng.Range(-0.6f, 0.6f));
                    if (!map.FloeAt(p.x, p.y, -3f)) break;
                    path.Add(p);
                }
                if (path.Count > 3) Crack(path, rng.Range(0.3f, 0.7f));
                a = Mathf.Max(a, stop) + rng.Range(0.15f, 0.5f);
            }
            // and out toward the field's edge
            for (int k = rng.Range(6, 11); k > 0; k--)
            {
                float a = rng.Range(0f, 2f * Mathf.PI), run = rng.Range(40f, 140f);
                var p = centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (b.Radius + rng.Range(8f, 24f));
                path.Clear();
                for (float gone = 0f; gone < run; gone += 5f)
                {
                    if (!map.FloeAt(p.x, p.y, -1f)) break;
                    path.Add(p);
                    a += rng.Range(-0.28f, 0.28f);
                    p += new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 5f;
                }
                if (path.Count > 3) Crack(path, rng.Range(0.3f, 0.8f));
            }
        }

        static uint Packed(Vector3 n)
        {
            uint B(float v) => (byte)(sbyte)Mathf.RoundToInt(Mathf.Clamp(v, -1f, 1f) * 127f);
            return B(n.x) | B(n.y) << 8 | B(n.z) << 16;
        }

        public void Draw(Plane[] planes, Vector3 eye)
        {
            var rp = new RenderParams(material) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };
            foreach (var t in tiles)
            {
                if (!GeometryUtility.TestPlanesAABB(planes, t.bounds)) continue;
                rp.worldBounds = t.bounds;
                Graphics.RenderMesh(rp, t.mesh, t.bounds.SqrDistance(eye) < WholeReach * WholeReach ? 0 : 1, Matrix4x4.Translate(t.at));
            }
        }
    }
}
