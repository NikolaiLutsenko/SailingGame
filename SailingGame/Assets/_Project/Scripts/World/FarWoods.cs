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

        // trees a hectare by kind (IslandFlora.KCoconut …), and shrubs
        static readonly float[][] Trees =
        {
            new[] { 14f, 95f, 22f, 5f, 16f, 14f, 10f },
            new[] { 7f, 13f, 5f, 2f, 4f, 2f, 2f },
            new[] { 17f, 0f, 0f, 3f, 0f, 0f, 0f },
        };
        static readonly float[] Shrubs = { 25f, 45f, 9f };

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

        /// <param name="mesh">a plant's nearest mesh by its prototype</param>
        public static void Bake(System.Func<int, Mesh> mesh, System.Func<int, Material[]> mats, string folder)
        {
            const int big = Size * 2;
            var capture = new Material(Resources.Load<Shader>("FarWoodsCapture"));
            var c = new RenderTexture(new RenderTextureDescriptor(big, big, GraphicsFormat.R16G16B16A16_SFloat, 32) { useMipMap = true, autoGenerateMips = false });
            var n = new RenderTexture(new RenderTextureDescriptor(big, big, GraphicsFormat.R8G8B8A8_UNorm, 0) { useMipMap = true, autoGenerateMips = false });
            c.Create();
            n.Create();
            Directory.CreateDirectory(folder);
            var props = new MaterialPropertyBlock();
            for (int s = 0; s < Names.Length; s++)
            {
                var rnd = new System.Random(307 + s);
                float R(float a, float b) => a + (b - a) * (float)rnd.NextDouble();
                var cmd = new CommandBuffer { name = "Far woods" };
                cmd.SetRenderTarget(new RenderTargetIdentifier[] { c, n }, c);
                cmd.ClearRenderTarget(true, true, Color.clear);
                // looking straight down from 60 m: x to the right, z up
                var view = new Matrix4x4(new Vector4(1f, 0f, 0f, 0f), new Vector4(0f, 0f, 1f, 0f), new Vector4(0f, 1f, 0f, 0f), new Vector4(0f, 0f, -60f, 1f));
                cmd.SetViewProjectionMatrices(view, Matrix4x4.Ortho(0f, Side, 0f, Side, 1f, 80f));
                int drawn = 0;
                void Put(int proto, float scale, float tilt)
                {
                    var m = mesh(proto);
                    var mt = mats(proto);
                    if (m == null) return;
                    float x = R(0f, Side), z = R(0f, Side), reach = m.bounds.extents.magnitude * scale + 1f;
                    var turn = Quaternion.Euler(R(-tilt, tilt), R(0f, 360f), R(-tilt, tilt));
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
                                bool map = src.HasProperty("_BaseMap");
                                var tex = map ? src.GetTexture("_BaseMap") : null;
                                props.SetTexture("_BaseMap", tex != null ? tex : Texture2D.whiteTexture);
                                Vector2 sc = map ? src.GetTextureScale("_BaseMap") : Vector2.one, of = map ? src.GetTextureOffset("_BaseMap") : Vector2.zero;
                                props.SetVector("_BaseMap_ST", new Vector4(sc.x, sc.y, of.x, of.y));
                                props.SetColor("_BaseColor", src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : Color.white);
                                props.SetFloat("_Cutoff", src.HasProperty("_Cutoff") ? src.GetFloat("_Cutoff") : 0.5f);
                                props.SetFloat("_Clip", src.IsKeywordEnabled("_ALPHATEST_ON") || (src.HasProperty("_Leaf") && src.GetFloat("_Leaf") > 0.5f) ? 1f : 0f);
                                cmd.DrawMesh(m, Matrix4x4.TRS(new Vector3(px, -0.3f, pz), turn, Vector3.one * scale), capture, sub, 0, props);
                            }
                        }
                }
                const float hectares = Side * Side / 10000f;
                for (int kind = 0; kind < Trees[s].Length; kind++)
                    for (int t = (int)(Trees[s][kind] * hectares); t > 0; t--)
                        Put(IslandFlora.KindBase(kind) + rnd.Next(IslandFlora.KindShapes(kind)), R(0.6f, 1.45f), 3f);
                for (int t = (int)(Shrubs[s] * hectares); t > 0; t--)
                    Put(IslandFlora.BushBase + rnd.Next(IslandFlora.Variants), R(0.5f, 1.8f), 6f);
                cmd.GenerateMips(c);
                cmd.GenerateMips(n);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Release();

                var colour = AsyncGPUReadback.Request(c, 1, TextureFormat.RGBAFloat);
                colour.WaitForCompletion();
                var shape = AsyncGPUReadback.Request(n, 1, TextureFormat.RGBA32);
                shape.WaitForCompletion();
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
                Debug.Log($"[FarWoods] {Names[s]}: {drawn} plants, {cover / px32.Length:P0} covered, {folder}");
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
