using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// The rain's render pass (Hidden/SailingGame/Rain): the march at a quarter (or half) of the resolution, its smoothing, then laid over the
    /// picture after the sea. Drops around the camera are drawn in a later pass over cannon smoke.
    /// </summary>
    public class RainPass : ScriptableRenderPass
    {
        readonly Material material;
        readonly MaterialPropertyBlock[] props = { new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock(), new MaterialPropertyBlock() };

        static readonly int TexId = Shader.PropertyToID("_RainTex"), EndId = Shader.PropertyToID("_RainEndTex"),
            SizeId = Shader.PropertyToID("_RainSize"), PictureId = Shader.PropertyToID("_RainCloudPicture"),
            PictureVPId = Shader.PropertyToID("_RainCloudVP");
        static readonly int TintId = Shader.PropertyToID("_RainTint"), TintPastId = Shader.PropertyToID("_RainTintPast"),
            TintRectId = Shader.PropertyToID("_RainTintRect"), TintKId = Shader.PropertyToID("_RainTintK"), AroundId = Shader.PropertyToID("_RainAround");
        static readonly int ShaftTexId = Shader.PropertyToID("_ShaftTex"), ShaftSizeId = Shader.PropertyToID("_ShaftSize"),
            ShaftParamsId = Shader.PropertyToID("_ShaftParams");
        const int DropCount = 8000, TintSide = 64;
        /// <summary>The flakes: light snow's first, then a blizzard's. The shader knows the first by their number.</summary>
        public const int CalmFlakes = 7000;
        public const int BlizzardFlakes = 9000;

        // The clouds' bases' colour over the rain's map, remembered from frame to frame
        RTHandle tintA, tintB;
        RTHandle withinA, withinB;   // one pixel: is the camera in heavy rain, followed slowly
        bool tintFlip;
        Vector4 tintRect;     // its square as made
        Vector2 tintDrift;    // ... and the air's drift then
        int tintFrame = -100;

        /// <summary>Set by RainEffect each frame.</summary>
        public bool drops;
        public bool snow, blizzard;   // flakes instead of drops
        public int calmFlakes, blizzardFlakes;   // how many
        public float dropAmount = 1f;   // × DropCount of them
        public int divisor = 4;   // the march's resolution: the screen's / this
        public ScriptableRenderPass ForegroundDrops { get; }

        class PassData
        {
            public Material material;
            public int pass, pass2, vertices;
            public TextureHandle tex, end, shafts;
            public int texId;
            public MaterialPropertyBlock props;
        }

        public RainPass(Material material)
        {
            this.material = material;
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing - 3;
            ForegroundDrops = new DropsPass(this);
        }

        public void Dispose()
        {
            tintA?.Release();
            tintB?.Release();
            withinA?.Release();
            withinB?.Release();
            tintA = tintB = withinA = withinB = null;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            var desc = frameData.Get<UniversalCameraData>().cameraTargetDescriptor;
            TextureHandle depth = resources.cameraDepthTexture;
            if (!depth.IsValid()) return;
            int w = Mathf.Max(1, desc.width / divisor), h = Mathf.Max(1, desc.height / divisor);
            material.SetVector(SizeId, new Vector4(w, h, 1f / w, 1f / h));

            // The clouds' picture of this very frame: their pass is recorded before this one
            var clouds = WeatherClouds.Instance;
            var picture = clouds != null ? clouds.Picture : null;
            material.SetTexture(PictureId, picture != null ? picture : Texture2D.blackTexture);
            material.SetMatrix(PictureVPId, picture != null ? clouds.PictureVP : Matrix4x4.zero);

            TextureHandle march = Make(renderGraph, w, h, GraphicsFormat.R16G16B16A16_SFloat, "Rain March");
            TextureHandle end = Make(renderGraph, w, h, GraphicsFormat.R16_SFloat, "Rain Ray End");
            TextureHandle blur = Make(renderGraph, w, h, GraphicsFormat.R16G16B16A16_SFloat, "Rain Blur");
            TextureHandle none = TextureHandle.nullHandle;

            tintA ??= RTHandles.Alloc(TintSide, TintSide, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "Rain Tint A");
            tintB ??= RTHandles.Alloc(TintSide, TintSide, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "Rain Tint B");
            withinA ??= RTHandles.Alloc(1, 1, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, filterMode: FilterMode.Point, name: "Rain Within A");
            withinB ??= RTHandles.Alloc(1, 1, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, filterMode: FilterMode.Point, name: "Rain Within B");
            Vector4 rect = clouds != null ? clouds.NearRect : default;
            Vector2 air = clouds != null ? clouds.Drift : default;
            bool good = Time.frameCount - tintFrame < 30 && tintRect.z > 0f;
            Vector2 moved = air - tintDrift;
            material.SetVector(TintRectId, new Vector4(tintRect.x + moved.x, tintRect.y + moved.y, tintRect.z, 0f));
            float dt = Time.unscaledDeltaTime;
            material.SetVector(TintKId, new Vector4(1f - Mathf.Exp(-dt / 1.5f), Mathf.Exp(-dt / 60f), good ? 1f : 0f, 1f - Mathf.Exp(-dt / 1.5f)));
            tintRect = rect; tintDrift = air; tintFrame = Time.frameCount;
            TextureHandle past = renderGraph.ImportTexture(tintFlip ? tintB : tintA);
            TextureHandle tint = renderGraph.ImportTexture(tintFlip ? tintA : tintB);
            TextureHandle withinPast = renderGraph.ImportTexture(tintFlip ? withinB : withinA);
            TextureHandle within = renderGraph.ImportTexture(tintFlip ? withinA : withinB);
            Shader.SetGlobalTexture(AroundId, tintFlip ? withinA : withinB);   // the sea, drawn before, reads the last one made
            tintFlip = !tintFlip;
            Draw(renderGraph, "Rain Within", 5, within, none, withinPast, none, none);
            Draw(renderGraph, "Rain Tint", 4, tint, none, past, none, none);

            Draw(renderGraph, "Rain March", 0, march, end, tint, within, depth);
            Draw(renderGraph, "Rain Blur", 1, blur, none, march, end, none);
            // With the sun shafts, if their pass has left them (SunShaftsPass): one full-screen blend instead of two
            var left = frameData.GetOrCreate<SunShaftsPass.ForRain>();
            if (left.tex.IsValid())
            {
                props[6].SetVector(ShaftSizeId, left.size);
                props[6].SetVector(ShaftParamsId, left.look);
                Draw(renderGraph, "Rain and Sun Shafts Composite", 6, resources.activeColorTexture, none, blur, end, depth, resources.activeDepthTexture, left.tex);
            }
            else Draw(renderGraph, "Rain Composite", 2, resources.activeColorTexture, none, blur, end, depth, resources.activeDepthTexture);
        }

        sealed class DropsPass : ScriptableRenderPass
        {
            readonly RainPass rain;

            public DropsPass(RainPass rain)
            {
                this.rain = rain;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                if (!rain.drops) return;
                var resources = frameData.Get<UniversalResourceData>();
                if (!resources.cameraDepthTexture.IsValid()) return;
                bool flakes = rain.snow || rain.blizzard;
                if (flakes && rain.calmFlakes + (rain.blizzard ? rain.blizzardFlakes : 0) == 0) return;
                TextureHandle none = TextureHandle.nullHandle;
                rain.Draw(graph, flakes ? "Snowflakes" : "Rain Drops", flakes ? 7 : 3,
                    resources.activeColorTexture, none, none, none, none, resources.activeDepthTexture);
            }
        }

        static TextureHandle Make(RenderGraph graph, int w, int h, GraphicsFormat format, string name) =>
            graph.CreateTexture(new TextureDesc(w, h)
            {
                format = format, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = name,
            });

        /// <summary>One full-screen pass of the shader; target2 — its second output; tex, end — what it reads of ours,
        /// depth — the scene's.</summary>
        void Draw(RenderGraph graph, string name, int pass, TextureHandle target, TextureHandle target2, TextureHandle tex, TextureHandle end, TextureHandle depth, TextureHandle test = default, TextureHandle shafts = default)
        {
            using var builder = graph.AddRasterRenderPass<PassData>(name, out var data, CloudGpuTimers.Get(name));   // its GPU time (issue #58)
            data.material = material;
            data.pass = pass;
            data.pass2 = pass == 2 ? 8 : pass == 6 ? 9 : -1;   // over the sky, then over what stands before it
            data.tex = tex;
            data.end = end;
            data.shafts = shafts;
            data.texId = pass == 0 ? TintId : pass == 4 || pass == 5 ? TintPastId : TexId;
            data.props = props[pass];
            data.vertices = pass == 3 ? (int)(DropCount * dropAmount) * 6
                : pass == 7 ? (calmFlakes + (blizzard ? blizzardFlakes : 0)) * 6 : 3;
            if (tex.IsValid()) builder.UseTexture(tex);
            if (end.IsValid()) builder.UseTexture(end);
            if (shafts.IsValid()) builder.UseTexture(shafts);
            if (depth.IsValid()) builder.UseTexture(depth);
            builder.SetRenderAttachment(target, 0, pass == 2 || pass == 3 || pass == 6 || pass == 7 ? AccessFlags.ReadWrite : AccessFlags.WriteAll);
            if (target2.IsValid()) builder.SetRenderAttachment(target2, 1, AccessFlags.WriteAll);
            if (test.IsValid()) builder.SetRenderAttachmentDepth(test, AccessFlags.Read);
            builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
            {
                if (d.tex.IsValid()) d.props.SetTexture(d.texId, d.tex);
                if (d.end.IsValid()) d.props.SetTexture(EndId, d.end);
                if (d.shafts.IsValid()) d.props.SetTexture(ShaftTexId, d.shafts);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, d.vertices, 1, d.props);
                if (d.pass2 >= 0) ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass2, MeshTopology.Triangles, d.vertices, 1, d.props);
            });
        }
    }
}
