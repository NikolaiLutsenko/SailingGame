using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// The bolts' render pass (Hidden/SailingGame/Lightning): after the rain (it would hide them: one sees 3–6 km through
    /// it), before the post-processing (the bloom makes their glow). Enqueued by Lightning only while a bolt is seen.
    /// </summary>
    public class LightningPass : ScriptableRenderPass
    {
        readonly Material material;
        readonly Mesh[] meshes = new Mesh[Lightning.MaxFlashes];
        readonly MaterialPropertyBlock[] props = new MaterialPropertyBlock[Lightning.MaxFlashes];

        static readonly int LookId = Shader.PropertyToID("_BoltLook");

        public int Count { get; private set; }

        class PassData
        {
            public LightningPass owner;
        }

        public LightningPass(Material material)
        {
            this.material = material;
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            for (int i = 0; i < props.Length; i++) props[i] = new MaterialPropertyBlock();
        }

        public void Clear() => Count = 0;

        public void Add(Mesh mesh, float light, float branches, float distance, float width)
        {
            if (Count >= meshes.Length || mesh == null) return;
            meshes[Count] = mesh;
            // (the air on the way dims it)
            props[Count].SetVector(LookId, new Vector4(light * Mathf.Exp(-distance / 25000f), branches, width, 0f));
            Count++;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            using var builder = renderGraph.AddRasterRenderPass<PassData>("Lightning", out var data);
            data.owner = this;
            builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
            builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
            {
                for (int i = 0; i < d.owner.Count; i++)
                    ctx.cmd.DrawMesh(d.owner.meshes[i], Matrix4x4.identity, d.owner.material, 0, 0, d.owner.props[i]);
            });
        }
    }
}
