using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// The clouds' render pass (task E1), before the transparents (after the sky, before the sea): march at half
    /// resolution (with the checkerboard one pixel of each 2×2 a frame), resolve into a history that the frames add up
    /// in, lay the history over the sky at full resolution (Hidden/SailingGame/Clouds, passes 0–2). Enqueued by
    /// WeatherClouds for the game camera; the history is found again by the camera's turn only (clouds are far).
    /// </summary>
    public class CloudsRenderPass : ScriptableRenderPass
    {
        readonly Material material;
        RTHandle march, historyA, historyB;
        bool flip, havePrev;
        Matrix4x4 prevVP;
        int lastHistoryW, lastHistoryH;
        bool lastChecker;
        bool? loggedFlip;

        /// <summary>Set by WeatherClouds each frame before the camera renders.</summary>
        public bool checkerboard = true;
        public Vector3 cameraPosition;
        /// <summary>How far the clouds' air moved since last frame, m (WeatherClouds).</summary>
        public Vector3 airStep;
        Vector3 lastCamera;

        static readonly int InvVPId = Shader.PropertyToID("_CloudInvVP"), PrevVPId = Shader.PropertyToID("_CloudPrevVP"),
            HistorySizeId = Shader.PropertyToID("_CloudHistorySize"), MarchSizeId = Shader.PropertyToID("_CloudMarchSize"),
            FrameId = Shader.PropertyToID("_CloudFrame"), CamId = Shader.PropertyToID("_CloudCam"),
            ScreenId = Shader.PropertyToID("_CloudScreen"), MotionId = Shader.PropertyToID("_CloudMotion"), MarchTexId = Shader.PropertyToID("_CloudMarchTex"),
            HistoryTexId = Shader.PropertyToID("_CloudHistoryTex");

        // The 2×2 pixel marched on each of four frames: diagonal first, so a still picture fills evenly
        static readonly Vector2[] Order = { new Vector2(0, 0), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 1) };

        class PassData
        {
            public Material material;
            public int pass;
            public TextureHandle a, b;
            public MaterialPropertyBlock props;
        }

        readonly MaterialPropertyBlock resolveProps = new MaterialPropertyBlock(), compositeProps = new MaterialPropertyBlock();

        public CloudsRenderPass(Material material)
        {
            this.material = material;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
        }

        public void Dispose()
        {
            march?.Release();
            historyA?.Release();
            historyB?.Release();
            march = historyA = historyB = null;
        }

        static bool Ensure(ref RTHandle h, int w, int hgt, string name)
        {
            if (h != null && h.rt != null && h.rt.width == w && h.rt.height == hgt) return false;
            h?.Release();
            h = RTHandles.Alloc(w, hgt, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, filterMode: FilterMode.Bilinear,
                                wrapMode: TextureWrapMode.Clamp, name: name);
            return true;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var desc = cameraData.cameraTargetDescriptor;
            int hw = Mathf.Max(1, desc.width / 2), hh = Mathf.Max(1, desc.height / 2);
            int mw = checkerboard ? (hw + 1) / 2 : hw, mh = checkerboard ? (hh + 1) / 2 : hh;
            bool reset = Ensure(ref historyA, hw, hh, "Clouds History A") | Ensure(ref historyB, hw, hh, "Clouds History B");
            Ensure(ref march, mw, mh, "Clouds March");
            reset |= !havePrev || hw != lastHistoryW || hh != lastHistoryH || checkerboard != lastChecker;
            lastHistoryW = hw; lastHistoryH = hh; lastChecker = checkerboard;

            // The camera's turn only: the clouds are kilometres away, its move does not shift them
            var cam = cameraData.camera;
            Matrix4x4 view = cam.worldToCameraMatrix;
            view.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
            Matrix4x4 vp = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false) * view;
            material.SetMatrix(InvVPId, vp.inverse);
            material.SetMatrix(PrevVPId, reset ? vp : prevVP);
            prevVP = vp;
            havePrev = true;

            int frame = Time.frameCount;
            Vector2 cell = checkerboard ? Order[frame & 3] : Vector2.zero;
            material.SetVector(FrameId, new Vector4(cell.x, cell.y, checkerboard ? 1f : 0f, Mathf.Repeat(frame * 0.6180339f, 1f)));
            material.SetVector(HistorySizeId, new Vector4(hw, hh, 1f / hw, 1f / hh));
            material.SetVector(MarchSizeId, new Vector4(mw, mh, 1f / mw, 1f / mh));
            material.SetVector(CamId, new Vector4(cameraPosition.x, cameraPosition.y, cameraPosition.z, reset ? 0f : 1f));
            Vector3 motion = reset ? Vector3.zero : airStep - (cameraPosition - lastCamera);
            lastCamera = cameraPosition;
            material.SetVector(MotionId, motion);
            // Found in the game (D3D12, intermediate texture): our history goes onto the camera's target turned the other
            // way from what IsCameraProjectionMatrixFlipped says. Logged once so a different set-up can be told apart
            bool projFlipped = cameraData.IsCameraProjectionMatrixFlipped();
            if (projFlipped != loggedFlip) { loggedFlip = projFlipped; Debug.Log($"[Weather] clouds pass: camera projection flipped {projFlipped}, history turned {!projFlipped}"); }
            material.SetVector(ScreenId, new Vector4(desc.width, desc.height, projFlipped ? 0f : 1f, 0f));

            TextureHandle marchTex = renderGraph.ImportTexture(march);
            TextureHandle past = renderGraph.ImportTexture(flip ? historyB : historyA);
            TextureHandle next = renderGraph.ImportTexture(flip ? historyA : historyB);
            flip = !flip;

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Clouds March", out var data, CloudGpuTimers.March))
            {
                data.material = material;
                data.pass = 0;
                builder.SetRenderAttachment(marchTex, 0, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3));
            }

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Clouds Resolve", out var data, CloudGpuTimers.Resolve))
            {
                data.material = material;
                data.pass = 1;
                data.a = marchTex;
                data.b = past;
                data.props = resolveProps;
                builder.UseTexture(marchTex);
                builder.UseTexture(past);
                builder.SetRenderAttachment(next, 0, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                {
                    d.props.SetTexture(MarchTexId, d.a);
                    d.props.SetTexture(HistoryTexId, d.b);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
                });
            }

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Clouds Composite", out var data, CloudGpuTimers.Composite))
            {
                data.material = material;
                data.pass = 2;
                data.a = next;
                data.props = compositeProps;
                builder.UseTexture(next);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                {
                    d.props.SetTexture(HistoryTexId, d.a);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
                });
            }
        }
    }
}
