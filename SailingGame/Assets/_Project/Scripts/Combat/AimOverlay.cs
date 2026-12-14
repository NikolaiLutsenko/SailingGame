using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Combat
{
    /// <summary>
    /// The aim's meshes (ShipAiming's fans and zones, GunLaying's marks and cones) drawn over the sea fog (user 2026-12-14:
    /// the fog covered them): queued each frame and drawn by one pass right after the fog's (FogPass, before the
    /// post-processing), into the main camera's picture with its depth — ships still hide what they cover.
    /// </summary>
    public static class AimOverlay
    {
        struct Item { public Mesh mesh; public Material material; public Matrix4x4 matrix; public MaterialPropertyBlock props; }

        static readonly List<Item> items = new List<Item>();
        static int frame = -1;
        static OverlayPass pass;

        /// <summary>Draws the mesh this frame over the fog (main camera only).</summary>
        public static void Draw(Mesh mesh, Material material, Matrix4x4 matrix, MaterialPropertyBlock props = null)
        {
            if (mesh == null || material == null) return;
            if (frame != Time.frameCount) { items.Clear(); frame = Time.frameCount; }
            items.Add(new Item { mesh = mesh, material = material, matrix = matrix, props = props });
            if (pass == null)
            {
                pass = new OverlayPass();
                RenderPipelineManager.beginCameraRendering += OnCamera;
            }
        }

        static void OnCamera(ScriptableRenderContext context, Camera camera)
        {
            if (frame != Time.frameCount || items.Count == 0 || camera != Camera.main) return;
            var data = camera.GetUniversalAdditionalCameraData();
            if (data != null && data.scriptableRenderer != null) data.scriptableRenderer.EnqueuePass(pass);
        }

        class OverlayPass : ScriptableRenderPass
        {
            class PassData { public readonly List<Item> items = new List<Item>(); }

            public OverlayPass() => renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing + 1;   // after FogPass

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                using var builder = renderGraph.AddRasterRenderPass<PassData>("Aim Overlay", out var data);
                data.items.Clear();
                data.items.AddRange(items);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                {
                    foreach (var it in d.items)
                        if (it.mesh != null && it.material != null)
                            ctx.cmd.DrawMesh(it.mesh, it.matrix, it.material, 0, -1, it.props);   // every pass (the covered one too)
                });
            }
        }
    }
}
