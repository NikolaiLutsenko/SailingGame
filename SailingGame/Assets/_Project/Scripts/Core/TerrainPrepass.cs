using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Core
{
    /// <summary>
    /// The islands' depth prepass (#116, 2026-12-13): before the opaques the terrain is drawn into the main camera's own
    /// depth by its "TerrainPrepass" pass (IslandTerrain.shader), so its lit pass shades only the pixels that are seen.
    /// URP's own depth priming does the same, but not with MSAA; this works with any. By the island the terrain shaded
    /// every hidden layer behind the seen one: ≈ 23 ms of 87 on a GTX 1050 Ti (bench, MSAA 1× + priming).
    /// </summary>
    public static class TerrainPrepass
    {
        /// <summary>Off: the terrain is shaded under every hidden layer again (for an A/B measure).</summary>
        public static bool On = true;

        static Pass pass;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        {
            if (pass != null) return;
            pass = new Pass();
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        static void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (!On || cam.cameraType != CameraType.Game || cam != Camera.main) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data != null && data.scriptableRenderer != null) data.scriptableRenderer.EnqueuePass(pass);
        }

        sealed class Pass : ScriptableRenderPass
        {
            static readonly ShaderTagId Tag = new ShaderTagId("TerrainPrepass");

            class PassData { public RendererListHandle list; }

            public Pass() => renderPassEvent = RenderPassEvent.BeforeRenderingOpaques;

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var rendering = frameData.Get<UniversalRenderingData>();
                var camera = frameData.Get<UniversalCameraData>();
                var lights = frameData.Get<UniversalLightData>();
                var draw = RenderingUtils.CreateDrawingSettings(Tag, rendering, camera, lights, SortingCriteria.CommonOpaque);
                var list = renderGraph.CreateRendererList(new RendererListParams(rendering.cullResults, draw, new FilteringSettings(RenderQueueRange.opaque)));

                using var builder = renderGraph.AddRasterRenderPass<PassData>("Terrain depth prepass", out var d);
                d.list = list;
                builder.UseRendererList(list);
                // The same attachments as the opaques' pass, so the two merge into one native pass (MSAA depth stays on chip)
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                builder.SetRenderFunc((PassData p, RasterGraphContext ctx) => ctx.cmd.DrawRendererList(p.list));
            }
        }
    }
}
