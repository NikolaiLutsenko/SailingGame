using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    public partial class ShipSails
    {
        const int BakeTexelsPerMetre = 32;
        static readonly int BakedColorId = Shader.PropertyToID("_SailBakedColor");
        static readonly int BakedOpticsId = Shader.PropertyToID("_SailBakedOptics");
        static readonly int BakeSizeId = Shader.PropertyToID("_SailBakeSize");
        static readonly bool ProceduralCanvas = Array.IndexOf(Environment.GetCommandLineArgs(), "-proceduralSails") >= 0;

        struct CanvasBake
        {
            public RenderTexture color, optics;
            public Vector4 size;
        }

        CanvasBake[] canvasBakes;
        internal int BakedSailCount { get; private set; }
        internal long BakedSailBytes { get; private set; }

        void BakeCanvas()
        {
            ReleaseCanvasBakes();
            if (Core.Looks.Off || ProceduralCanvas || canvasMaterial == null || sails.Length == 0) return;
            int pass = canvasMaterial.FindPass("BakeCloth");
            const GraphicsFormat colorFormat = GraphicsFormat.R8G8B8A8_UNorm;
            const GraphicsFormat opticsFormat = GraphicsFormat.R8G8_UNorm;
            if (pass < 0 || SystemInfo.supportedRenderTargetCount < 2 ||
                !SystemInfo.IsFormatSupported(colorFormat, GraphicsFormatUsage.Render) ||
                !SystemInfo.IsFormatSupported(opticsFormat, GraphicsFormatUsage.Render)) return;

            canvasBakes = new CanvasBake[sails.Length];
            using var commands = new CommandBuffer { name = "Bake sailcloth" };
            var properties = new MaterialPropertyBlock();
            var targets = new RenderTargetIdentifier[2];
            for (int i = 0; i < sails.Length; i++)
            {
                Sail sail = sails[i];
                Vector4 edges, triangle = Vector4.zero;
                float width, height;
                if (sail.kind == SailKind.Square)
                {
                    height = Mathf.Max(sail.p0.y - sail.p1.y, 0.1f);
                    float foot = sail.w1 * (sail.footBelly > 0.5f ? CourseFootScale : 1f);
                    width = 2f * Mathf.Max(sail.w0, foot);
                    float side = Mathf.Sqrt(height * height + (foot - sail.w0) * (foot - sail.w0));
                    edges = new Vector4(2f * sail.w0, 2f * foot, side, side);
                }
                else
                {
                    float luff = Vector3.Distance(sail.p0, sail.p1);
                    if (sail.kind == SailKind.Staysail && sail.quad)
                    {
                        // Four-sided: as the spanker, by its four edges (ShipSails.StaysailFrame pushes the same size)
                        edges = sail.QuadEdges;
                        width = edges.x;
                        height = 0.5f * (edges.z + edges.w);
                    }
                    else if (sail.kind == SailKind.Staysail)
                    {
                        width = luff;
                        height = Vector3.Distance(sail.p0, sail.p2);
                        edges = Vector4.zero;
                        triangle = FlatStaysail(sail, luff, height);
                    }
                    else
                    {
                        width = Vector3.Distance(sail.p1, sail.p2);
                        height = luff;
                        edges = new Vector4(width, Vector3.Distance(sail.p0, sail.p3), luff, Vector3.Distance(sail.p2, sail.p3));
                    }
                }

                if (width < 0.1f || height < 0.1f) continue;
                int texWidth = BakeResolution(Mathf.Max(width, edges.y));
                int texHeight = BakeResolution(height);
                string label = name + " " + sail.name;
                var color = CreateCanvasMap(texWidth, texHeight, colorFormat, label + " color");
                var optics = CreateCanvasMap(texWidth, texHeight, opticsFormat, label + " transmission");
                if (!color.IsCreated() || !optics.IsCreated())
                {
                    Destroy(color);
                    Destroy(optics);
                    continue;
                }

                var size = new Vector4(width, height, ShaderKind(sail), 1f);
                properties.SetVector(SailSizeId, size);
                properties.SetVector(SailStateId, new Vector4(0f, 0f, i * 0.37f, 1f));
                properties.SetVector(SailCornerEdgesId, edges);
                properties.SetVector(SailTriangleId, triangle);
                targets[0] = color;
                targets[1] = optics;
                commands.SetRenderTarget(targets, BuiltinRenderTextureType.None);
                commands.SetViewport(new Rect(0f, 0f, texWidth, texHeight));
                commands.DrawProcedural(Matrix4x4.identity, canvasMaterial, pass, MeshTopology.Triangles, 3, 1, properties);
                commands.GenerateMips(color);
                commands.GenerateMips(optics);
                canvasBakes[i] = new CanvasBake { color = color, optics = optics, size = size };
                BakedSailCount++;
                for (int w = texWidth, h = texHeight; ; w = Mathf.Max(1, w / 2), h = Mathf.Max(1, h / 2))
                {
                    BakedSailBytes += w * h * 6L;
                    if (w == 1 && h == 1) break;
                }
            }

            if (BakedSailCount > 0) Graphics.ExecuteCommandBuffer(commands);
        }

        static int BakeResolution(float metres) => Mathf.Clamp(Mathf.CeilToInt(metres * BakeTexelsPerMetre / 16f) * 16, 64, 1024);

        static RenderTexture CreateCanvasMap(int width, int height, GraphicsFormat format, string mapName)
        {
            var descriptor = new RenderTextureDescriptor(width, height, format, 0)
            {
                useMipMap = true,
                autoGenerateMips = false,
            };
            var map = new RenderTexture(descriptor)
            {
                name = mapName,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 2,
            };
            map.Create();
            return map;
        }

        void BindCanvasBake(int i)
        {
            var bake = canvasBakes != null ? canvasBakes[i] : default;
            var block = blocks[i];
            if (bake.color != null)
            {
                block.SetTexture(BakedColorId, bake.color);
                block.SetTexture(BakedOpticsId, bake.optics);
            }
            block.SetVector(BakeSizeId, bake.size);
        }

        void ReleaseCanvasBakes()
        {
            if (canvasBakes == null) return;
            foreach (var bake in canvasBakes)
            {
                if (bake.color != null) Destroy(bake.color);
                if (bake.optics != null) Destroy(bake.optics);
            }
            canvasBakes = null;
            BakedSailCount = 0;
            BakedSailBytes = 0;
        }

        static Vector4 FlatStaysail(Sail sail, float luff, float foot)
        {
            Vector3 stay = (sail.p1 - sail.p0) / Mathf.Max(luff, 0.1f);
            float along = Vector3.Dot(sail.p2 - sail.p0, stay);
            float reach = Mathf.Max((sail.p2 - sail.p0 - along * stay).magnitude, 0.1f);
            float leech = Vector3.Distance(sail.p1, sail.p2);
            return new Vector4(along, reach, luff * reach / Mathf.Max(foot, 0.1f), luff * reach / Mathf.Max(leech, 0.1f));
        }
    }
}
