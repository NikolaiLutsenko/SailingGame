using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// The sun shafts' render pass (Hidden/SailingGame/SunShafts): the gaps' mean, the march at half resolution, its
    /// smoothing, then added to the picture (in rain: by RainPass) — after the transparents (sea, smoke), before the
    /// post-processing (bloom).
    /// Enqueued by SunShafts.
    /// </summary>
    public class SunShaftsPass : ScriptableRenderPass
    {
        const int MeanSize = 32;

        readonly Material material;
        readonly MaterialPropertyBlock[] props = { new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock() };

        static readonly int MeanTexId = Shader.PropertyToID("_ShaftMeanTex"), TexId = Shader.PropertyToID("_ShaftTex"),
            SizeId = Shader.PropertyToID("_ShaftSize"), ParamsId = Shader.PropertyToID("_ShaftParams");

        /// <summary>The shafts left for the rain's pass to lay over together with the rain (RainPass).</summary>
        public class ForRain : ContextItem
        {
            public TextureHandle tex;
            public Vector4 size;
            public Vector4 look;   // _ShaftParams
            public override void Reset() => tex = TextureHandle.nullHandle;
        }

        class PassData
        {
            public Material material;
            public int pass, texId;
            public TextureHandle tex;
            public MaterialPropertyBlock props;
        }

        public SunShaftsPass(Material material)
        {
            this.material = material;
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing - 4;   // before the rain (RainPass)
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            var desc = frameData.Get<UniversalCameraData>().cameraTargetDescriptor;
            TextureHandle depth = resources.cameraDepthTexture;
            if (!depth.IsValid()) return;
            int w = Mathf.Max(1, desc.width / 2), h = Mathf.Max(1, desc.height / 2);
            material.SetVector(SizeId, new Vector4(w, h, 1f / w, 1f / h));

            TextureHandle mean = Make(renderGraph, MeanSize, MeanSize, GraphicsFormat.R16_SFloat, "Sun Shafts Mean");
            TextureHandle march = Make(renderGraph, w, h, GraphicsFormat.R16G16_SFloat, "Sun Shafts March");
            TextureHandle blur = Make(renderGraph, w, h, GraphicsFormat.R16G16_SFloat, "Sun Shafts Blur");

            Draw(renderGraph, "Sun Shafts Mean", 0, mean, TextureHandle.nullHandle, 0, TextureHandle.nullHandle);
            Draw(renderGraph, "Sun Shafts March", 1, march, mean, MeanTexId, depth);
            Draw(renderGraph, "Sun Shafts Blur", 2, blur, march, TexId, TextureHandle.nullHandle);
            var rain = RainEffect.Instance;
            if (rain != null && rain.Drawn)
            {
                var left = frameData.GetOrCreate<ForRain>();
                left.tex = blur;
                left.size = material.GetVector(SizeId);
                left.look = material.GetVector(ParamsId);
                return;
            }
            Draw(renderGraph, "Sun Shafts Composite", 3, resources.activeColorTexture, blur, TexId, depth);
        }

        static TextureHandle Make(RenderGraph graph, int w, int h, GraphicsFormat format, string name) =>
            graph.CreateTexture(new TextureDesc(w, h)
            {
                format = format, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = name,
            });

        /// <summary>One full-screen pass of the shader into a texture; tex — what it reads of ours, depth — the scene's.</summary>
        void Draw(RenderGraph graph, string name, int pass, TextureHandle target, TextureHandle tex, int texId, TextureHandle depth)
        {
            using var builder = graph.AddRasterRenderPass<PassData>(name, out var data, CloudGpuTimers.Get(name));   // its GPU time (issue #58)
            data.material = material;
            data.pass = pass;
            data.tex = tex;
            data.texId = texId;
            data.props = props[pass];
            if (tex.IsValid()) builder.UseTexture(tex);
            if (depth.IsValid()) builder.UseTexture(depth);
            builder.SetRenderAttachment(target, 0, pass == 3 ? AccessFlags.ReadWrite : AccessFlags.WriteAll);
            builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
            {
                if (d.tex.IsValid()) d.props.SetTexture(d.texId, d.tex);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
            });
        }
    }
}
