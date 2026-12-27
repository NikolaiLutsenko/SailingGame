using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// The far islands' woods (MECHANICS.md M22.10): the game's own plants, set out on a square and photographed from above into
    /// tiles that repeat. A run of its own (-bakeFarWoods, <see cref="Bake"/>) writes them as PNGs, which are kept in the
    /// project (Art/Islands/Textures/FarWoods_*.png) and packed by IslandArtBuilder.EnsureFarWoods; the game only loads them.
    /// To be made again when the plants change.
    /// </summary>
    public static class FarWoods
    {
        /// <summary>The tile's side, m, as in FarIsland.shader, and its texels.</summary>
        public const float Side = 256f;
        public const int Size = 512;
        /// <summary>The tiles: thick woods, trees far apart on grass, palms on sand.</summary>
        public static readonly string[] Names = { "Dense", "Sparse", "Palms" };

        public static bool Asked => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-bakeFarWoods") >= 0;

        // trees a hectare by kind (IslandFlora.KCoconut …), for the lone trees past the terrain's edge; as the bake's log counts them
        static readonly float[][] Trees =
        {
            new[] { 9f, 159f, 56f, 2f, 12f, 3f, 3f },
            new[] { 1f, 10f, 3f, 1f, 1f, 1f, 1f },
            new[] { 5f, 0f, 0f, 3f, 0f, 0f, 0f },
        };
        /// <summary>The mean of <see cref="Thick"/> over the ground the thick tile was taken from.</summary>
        public const float TileThick = 1.37f;

        /// <summary>How thick the woods stand at a place, 0…≈1.8 (1: the usual): the plants' own mask and the moisture, as IslandFlora.Scatter.</summary>
        public static float Thick(ulong seed, float x, float z, float moist) =>
            IslandFlora.ForestCover(seed, x, z, moist) * (1f + 0.35f * Mathf.Clamp01((moist - 0.5f) * 1.3f)) * (1f - 0.35f * Mathf.Clamp01((0.5f - moist) * 1.5f));

        /// <summary>A tree of the tile's mixture by a number.</summary>
        internal static int Pick(int tile, uint dice)
        {
            float sum = 0f;
            foreach (float t in Trees[tile]) sum += t;
            float r = (dice & 1023) / 1024f * sum;
            int kind = 0;
            while (kind < Trees[tile].Length - 1 && (r -= Trees[tile][kind]) > 0f) kind++;
            return IslandFlora.KindBase(kind) + (int)((dice >> 10) % (uint)IslandFlora.KindShapes(kind));
        }

        const float Block = 32f;

        /// <summary>#333 (the user: "by the real density"): a tile is laid of squares of the real woods, 32 m each, taken at random
        /// from all the like ground of the map open now: its trees, their sizes, places and kinds. The third picture holds each
        /// plant's place in the queue (Instance.share): with fewer trees whole crowns go, the same share as on the terrain. The
        /// plants first in the queue are drawn on top, so what is left covers as much as so many trees do.</summary>
        /// <param name="mesh">a plant's nearest mesh by its prototype</param>
        public static void Bake(System.Func<int, Mesh> mesh, System.Func<int, Material[]> mats, IslandFlora.Data plants, MapGen.MapData map, string folder)
        {
            int side = Mathf.FloorToInt(map.resolution * map.cellSize / Block), per = Mathf.RoundToInt(Side / Block);
            var items = new System.Collections.Generic.List<int>[side * side];
            for (int q = 0; q < plants.items.Length; q++)
            {
                var it = plants.items[q];
                if (it.proto >= IslandFlora.RockBase) continue;
                int bi = Mathf.FloorToInt((it.x - map.origin) / Block), bj = Mathf.FloorToInt((it.z - map.origin) / Block);
                if (bi < 0 || bj < 0 || bi >= side || bj >= side) continue;
                (items[bj * side + bi] ??= new System.Collections.Generic.List<int>()).Add(q);
            }
            var moist = map.Moisture;
            // what a square is: its share of woods, grass and sand, how thick the woods, by its cells and (thick only) those round it
            bool Like(int b, int kind, out float thick)
            {
                float x0 = b % side * Block, z0 = b / side * Block, rim = kind == 0 ? 24f : kind == 2 ? 32f : 0f;
                int all = 0, on = 0;
                bool green = false;
                thick = 0f;
                for (float z = z0 - rim; z <= z0 + Block + rim; z += map.cellSize * 0.5f)
                    for (float x = x0 - rim; x <= x0 + Block + rim; x += map.cellSize * 0.5f)
                    {
                        int i = Mathf.RoundToInt(x / map.cellSize), j = Mathf.RoundToInt(z / map.cellSize);
                        if (i < 0 || j < 0 || i >= map.resolution || j >= map.resolution) return false;
                        int k = j * map.resolution + i;
                        var g = (MapGen.Biome)map.biome[k];
                        // palms stand at the back of a beach, and there alone the shader puts them: squares with green beside them
                        if (kind == 2 && (x < x0 || z < z0 || x > x0 + Block || z > z0 + Block)) { green |= g is MapGen.Biome.Forest or MapGen.Biome.Grass; continue; }
                        all++;
                        if (map.height[k] > 0f && (kind == 0 ? g == MapGen.Biome.Forest : kind == 1 ? g == MapGen.Biome.Grass : g == MapGen.Biome.Sand)) on++;
                        thick += Thick(plants.seed, map.WorldX(i) + map.noiseX, map.WorldZ(j) + map.noiseZ, moist != null ? moist[k] : 0.5f);
                    }
                thick /= all;
                return on >= all * (kind == 0 ? 0.999f : 0.75f) && (kind != 0 || thick > 1.1f) && (kind != 2 || green);
            }

            const int big = Size * 2;
            var capture = new Material(Resources.Load<Shader>("FarWoodsCapture"));
            var c = new RenderTexture(new RenderTextureDescriptor(big, big, GraphicsFormat.R16G16B16A16_SFloat, 32) { useMipMap = true, autoGenerateMips = false });
            var n = new RenderTexture(new RenderTextureDescriptor(big, big, GraphicsFormat.R8G8B8A8_UNorm, 0) { useMipMap = true, autoGenerateMips = false });
            var age = new RenderTexture(new RenderTextureDescriptor(big, big, GraphicsFormat.R8G8B8A8_UNorm, 0) { useMipMap = true, autoGenerateMips = false });
            c.Create();
            n.Create();
            age.Create();
            Directory.CreateDirectory(folder);
            var props = new MaterialPropertyBlock();
            for (int s = 0; s < Names.Length; s++)
            {
                var rnd = new System.Random(307 + s);
                var like = new System.Collections.Generic.List<int>();
                for (int b = 0; b < side * side; b++) if (Like(b, s, out _)) like.Add(b);
                if (like.Count < 4) { Debug.LogWarning($"[FarWoods] {Names[s]}: only {like.Count} squares of it on this map, not made"); continue; }
                var kinds = new int[IslandFlora.KindCount];
                int shrubs = 0;
                float thickAll = 0f;
                var cmd = new CommandBuffer { name = "Far woods" };
                cmd.SetRenderTarget(new RenderTargetIdentifier[] { c, n, age }, c);
                cmd.ClearRenderTarget(true, true, Color.clear);
                // looking straight down from 90 m: x to the right, z up
                var view = new Matrix4x4(new Vector4(1f, 0f, 0f, 0f), new Vector4(0f, 0f, 1f, 0f), new Vector4(0f, 1f, 0f, 0f), new Vector4(0f, 0f, -90f, 1f));
                cmd.SetViewProjectionMatrices(view, Matrix4x4.Ortho(0f, Side, 0f, Side, 1f, 100f));
                int drawn = 0;
                void Put(int proto, float x, float z, float sunk, float scale, Quaternion turn, float place)
                {
                    var m = mesh(proto);
                    var mt = mats(proto);
                    if (m == null) return;
                    float reach = m.bounds.extents.magnitude * scale + 1f;
                    drawn++;
                    // over an edge: once more on the other side
                    for (int j = -1; j <= 1; j++)
                        for (int i = -1; i <= 1; i++)
                        {
                            float px = x + i * Side, pz = z + j * Side;
                            if (px < -reach || pz < -reach || px > Side + reach || pz > Side + reach) continue;
                            for (int sub = 0; sub < m.subMeshCount && sub < mt.Length; sub++)
                            {
                                var src = mt[sub];
                                if (src == null) continue;
                                props.Clear();
                                bool pic = src.HasProperty("_BaseMap");
                                var tex = pic ? src.GetTexture("_BaseMap") : null;
                                props.SetTexture("_BaseMap", tex != null ? tex : Texture2D.whiteTexture);
                                Vector2 sc = pic ? src.GetTextureScale("_BaseMap") : Vector2.one, of = pic ? src.GetTextureOffset("_BaseMap") : Vector2.zero;
                                props.SetVector("_BaseMap_ST", new Vector4(sc.x, sc.y, of.x, of.y));
                                props.SetColor("_BaseColor", src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : Color.white);
                                props.SetFloat("_Cutoff", src.HasProperty("_Cutoff") ? src.GetFloat("_Cutoff") : 0.5f);
                                props.SetFloat("_Place", place);
                                props.SetFloat("_Clip", src.IsKeywordEnabled("_ALPHATEST_ON") || (src.HasProperty("_Leaf") && src.GetFloat("_Leaf") > 0.5f) ? 1f : 0f);
                                cmd.DrawMesh(m, Matrix4x4.TRS(new Vector3(px, -sunk, pz), turn, Vector3.one * scale), capture, sub, 0, props);
                            }
                        }
                }
                for (int bj = 0; bj < per; bj++)
                    for (int bi = 0; bi < per; bi++)
                    {
                        int b = like[rnd.Next(like.Count)];
                        Like(b, s, out float thick);
                        thickAll += thick;
                        if (items[b] == null) continue;
                        foreach (int q in items[b])
                        {
                            var it = plants.items[q];
                            bool bush = it.proto >= IslandFlora.BushBase;
                            if (bush) shrubs++; else kinds[IslandFlora.KindOf(it.proto)]++;
                            // the bushes of a wood lie under it: last, seen only where no tree covers them
                            float place = it.share > 0 ? it.share / 256f : bush && s == 0 ? 0.985f : (float)rnd.NextDouble() * 0.95f;
                            Put(it.proto, it.x - map.origin - b % side * Block + bi * Block, it.z - map.origin - b / side * Block + bj * Block, 0.4f,
                                it.scale * IslandFlora.SizeOf(it.id, it.proto), Quaternion.Euler(it.tiltX, it.yaw, it.tiltZ), place);
                        }
                    }
                cmd.GenerateMips(age);
                cmd.GenerateMips(c);
                cmd.GenerateMips(n);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Release();

                var colour = AsyncGPUReadback.Request(c, 1, TextureFormat.RGBAFloat);
                colour.WaitForCompletion();
                var shape = AsyncGPUReadback.Request(n, 1, TextureFormat.RGBA32);
                shape.WaitForCompletion();
                var queue = AsyncGPUReadback.Request(age, 1, TextureFormat.RGBA32);
                queue.WaitForCompletion();
                var from = colour.GetData<Color>();
                var px32 = new Color32[Size * Size];
                double cover = 0;
                for (int k = 0; k < px32.Length; k++)
                {
                    cover += from[k].a;
                    var g = from[k].gamma;
                    px32[k] = new Color(g.r, g.g, g.b, from[k].a);
                }
                Write(px32, Path.Combine(folder, "FarWoods_" + Names[s] + "_baseColor.png"));
                Write(shape.GetData<Color32>().ToArray(), Path.Combine(folder, "FarWoods_" + Names[s] + "_shape.png"));
                Write(queue.GetData<Color32>().ToArray(), Path.Combine(folder, "FarWoods_" + Names[s] + "_queue.png"));
                float hectares = Side * Side / 10000f;
                Debug.Log($"[FarWoods] {Names[s]}: {like.Count} squares, {drawn} plants, {cover / px32.Length:P0} covered, thick {thickAll / (per * per):F2}, a hectare: {string.Join(" ", System.Array.ConvertAll(kinds, v => (v / hectares).ToString("F0")))} + {shrubs / hectares:F0} shrubs, {folder}");
            }
        }

        static void Write(Color32[] px, string path)
        {
            var t = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            t.SetPixels32(px);
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.Destroy(t);
        }
    }
}
