using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// The sea fog's render pass (Hidden/SailingGame/SeaFog): the march at a quarter of the resolution, its smoothing,
    /// then laid over the picture — after the sea, the rain and the sun shafts, before the post-processing. Enqueued by
    /// FogEffect.
    /// </summary>
    public class FogPass : ScriptableRenderPass
    {
        readonly Material material;
        readonly MaterialPropertyBlock[] props = { new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock() };

        static readonly int TexId = Shader.PropertyToID("_FogTex"), EndId = Shader.PropertyToID("_FogEndTex"), SizeId = Shader.PropertyToID("_FogSize");

        class PassData
        {
            public Material material;
            public int pass;
            public TextureHandle tex, end;
            public MaterialPropertyBlock props;
        }

        public FogPass(Material material)
        {
            this.material = material;
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;   // over the rain (RainPass: − 1)
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            var desc = frameData.Get<UniversalCameraData>().cameraTargetDescriptor;
            TextureHandle depth = resources.cameraDepthTexture, none = TextureHandle.nullHandle;
            if (!depth.IsValid()) return;
            int w = Mathf.Max(1, desc.width / 4), h = Mathf.Max(1, desc.height / 4);
            material.SetVector(SizeId, new Vector4(w, h, 1f / w, 1f / h));

            TextureHandle march = Make(renderGraph, w, h, GraphicsFormat.R16G16B16A16_SFloat, "Sea Fog March");
            TextureHandle end = Make(renderGraph, w, h, GraphicsFormat.R16_SFloat, "Sea Fog Ray End");
            TextureHandle blur = Make(renderGraph, w, h, GraphicsFormat.R16G16B16A16_SFloat, "Sea Fog Blur");
            Draw(renderGraph, "Sea Fog March", 0, march, end, none, none, depth);
            Draw(renderGraph, "Sea Fog Blur", 1, blur, none, march, end, none);
            Draw(renderGraph, "Sea Fog Composite", 2, resources.activeColorTexture, none, blur, end, depth);
        }

        static TextureHandle Make(RenderGraph graph, int w, int h, GraphicsFormat format, string name) =>
            graph.CreateTexture(new TextureDesc(w, h)
            {
                format = format, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = name,
            });

        /// <summary>One full-screen pass; target2 — its second output; tex, end — what it reads of ours, depth — the scene's.</summary>
        void Draw(RenderGraph graph, string name, int pass, TextureHandle target, TextureHandle target2, TextureHandle tex, TextureHandle end, TextureHandle depth)
        {
            using var builder = graph.AddRasterRenderPass<PassData>(name, out var data);
            data.material = material;
            data.pass = pass;
            data.tex = tex;
            data.end = end;
            data.props = props[pass];
            if (tex.IsValid()) builder.UseTexture(tex);
            if (end.IsValid()) builder.UseTexture(end);
            if (depth.IsValid()) builder.UseTexture(depth);
            builder.SetRenderAttachment(target, 0, pass == 2 ? AccessFlags.ReadWrite : AccessFlags.WriteAll);
            if (target2.IsValid()) builder.SetRenderAttachment(target2, 1, AccessFlags.WriteAll);
            builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
            {
                if (d.tex.IsValid()) d.props.SetTexture(TexId, d.tex);
                if (d.end.IsValid()) d.props.SetTexture(EndId, d.end);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
            });
        }
    }
}
