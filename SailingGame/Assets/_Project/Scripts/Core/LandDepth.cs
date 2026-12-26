using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace SailingGame.Core
{
    /// <summary>
    /// #351. The ambient occlusion (SSAO) is for the ships: the land, its plants and stones are not drawn into its depth-normals
    /// pass. That pass also filled the depth texture (the sea's mirror, fog, smoke read it), so the frame's own depth is
    /// copied there after the opaques. The materials that stay out are given by <see cref="Take"/>.
    /// </summary>
    public static class LandDepth
    {
        static readonly HashSet<Material> taken = new HashSet<Material>();
        static Pass pass;
        static bool on = true;

        /// <summary>Off: the land in the depth-normals pass too, as before #351.</summary>
        public static bool On
        {
            get => on;
            set
            {
                on = value;
                taken.RemoveWhere(m => m == null);
                foreach (var m in taken) Set(m);
            }
        }

        /// <summary>A runtime material (not an asset: its passes are switched) of the land.</summary>
        public static void Take(Material m)
        {
            if (m != null && taken.Add(m)) Set(m);
        }

        static void Set(Material m) => m.SetShaderPassEnabled("DepthNormals", !on || pass == null);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Init()
        {
            if (Looks.Off || pass != null) return;
            var copy = Shader.Find("Hidden/Universal Render Pipeline/CopyDepth");
            if (copy == null) { Debug.LogWarning("[LandDepth] no CopyDepth shader: the land stays in the depth-normals pass"); return; }
            pass = new Pass(copy);
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        static void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (!on || cam.cameraType != CameraType.Game) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data != null && data.scriptableRenderer != null) data.scriptableRenderer.EnqueuePass(pass);
        }

        sealed class Pass : ScriptableRenderPass
        {
            readonly CopyDepthPass copy;

            public Pass(Shader shader)
            {
                renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
                copy = new CopyDepthPass(renderPassEvent, shader, copyToDepth: true);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                // without the depth-normals pass URP copies the depth itself
                if (!resources.cameraNormalsTexture.IsValid() || !resources.cameraDepthTexture.IsValid() || resources.isActiveTargetBackBuffer) return;
                copy.Render(renderGraph, frameData, resources.cameraDepthTexture, resources.activeDepthTexture, true, "Land into the depth texture");
            }
        }
    }
}
