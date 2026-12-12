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
        RTHandle march, marchDepth, historyA, historyB;
        bool flip, havePrev;
        Matrix4x4 prevVP;
        int lastHistoryW, lastHistoryH;
        Quaternion lastRot = Quaternion.identity;
        static readonly int TurnId = Shader.PropertyToID("_CloudTurn");
        // -cloudNoTurn: without the turn's help (to compare in -captureSpin)
        static readonly bool NoTurnHelp = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-cloudNoTurn") >= 0;
        bool lastChecker;
        bool? loggedFlip;

        /// <summary>Set by WeatherClouds each frame before the camera renders.</summary>
        public bool checkerboard = true;
        /// <summary>The march and its history at 1/divisor of the screen (WeatherClouds.marchDivisor).</summary>
        public int divisor = 2;
        public Vector3 cameraPosition;
        /// <summary>How far the clouds' air moved since last frame, m (WeatherClouds).</summary>
        public Vector3 airStep;
        Vector3 lastCamera;

        /// <summary>The clouds as drawn last (premultiplied, half resolution, row 0 at the top), and what takes a
        /// direction from the camera to its place there — for the rain, to take its cloud's colour.</summary>
        public Texture Picture => (flip ? historyB : historyA)?.rt;
        public Matrix4x4 PictureVP => prevVP;

        static readonly int InvVPId = Shader.PropertyToID("_CloudInvVP"), PrevVPId = Shader.PropertyToID("_CloudPrevVP"),
            HistorySizeId = Shader.PropertyToID("_CloudHistorySize"), MarchSizeId = Shader.PropertyToID("_CloudMarchSize"),
            FrameId = Shader.PropertyToID("_CloudFrame"), CamId = Shader.PropertyToID("_CloudCam"),
            ScreenId = Shader.PropertyToID("_CloudScreen"), MotionId = Shader.PropertyToID("_CloudMotion"), MarchTexId = Shader.PropertyToID("_CloudMarchTex"),
            HistoryTexId = Shader.PropertyToID("_CloudHistoryTex"), MarchDepthId = Shader.PropertyToID("_CloudMarchDepth");

        // The 2×2 pixel marched on each of four frames: diagonal first, so a still picture fills evenly
        static readonly Vector2[] Order = { new Vector2(0, 0), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 1) };

        class PassData
        {
            public Material material;
            public int pass;
            public TextureHandle a, b, c;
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
            marchDepth?.Release();
            historyA?.Release();
            historyB?.Release();
            march = marchDepth = historyA = historyB = null;
        }

        static bool Ensure(ref RTHandle h, int w, int hgt, string name, GraphicsFormat format = GraphicsFormat.R16G16B16A16_SFloat)
        {
            if (h != null && h.rt != null && h.rt.width == w && h.rt.height == hgt) return false;
            h?.Release();
            h = RTHandles.Alloc(w, hgt, colorFormat: format, filterMode: FilterMode.Bilinear,
                                wrapMode: TextureWrapMode.Clamp, name: name);
            return true;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            var cameraData = frameData.Get<UniversalCameraData>();
            var desc = cameraData.cameraTargetDescriptor;
            int hw = Mathf.Max(1, desc.width / divisor), hh = Mathf.Max(1, desc.height / divisor);
            int mw = checkerboard ? (hw + 1) / 2 : hw, mh = checkerboard ? (hh + 1) / 2 : hh;
            bool reset = Ensure(ref historyA, hw, hh, "Clouds History A") | Ensure(ref historyB, hw, hh, "Clouds History B");
            Ensure(ref march, mw, mh, "Clouds March");
            // The march's first hit, km: the history is found at the cloud's own distance (a cumulonimbus 3–10 km up)
            Ensure(ref marchDepth, mw, mh, "Clouds March Depth", GraphicsFormat.R16_SFloat);
            reset |= !havePrev || hw != lastHistoryW || hh != lastHistoryH || checkerboard != lastChecker;
            lastHistoryW = hw; lastHistoryH = hh; lastChecker = checkerboard;

            // The camera's turn only: the clouds are kilometres away, its move does not shift them
            var cam = cameraData.camera;
            Matrix4x4 view = cam.worldToCameraMatrix;
            view.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
            Matrix4x4 vp = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false) * view;
            material.SetMatrix(InvVPId, vp.inverse);
            // M19.18 (the user: at sunset a turn of 10° or more and "everything flickers, as if the sun's rays went for a
            // split second"): after a quick turn the history put clouds where there were none (a ghost of a cloud over the
            // sun, gone 5–30 frames later). A turn of over 0.5° in a frame starts the history afresh (this frame's march,
            // smoothed, the grain settles in a few frames); slower turns get more of the new frame (Clouds.shader)
            float turnDeg = havePrev && !NoTurnHelp ? Quaternion.Angle(lastRot, cam.transform.rotation) : 0f;
            lastRot = cam.transform.rotation;
            if (turnDeg > 0.5f) reset = true;
            material.SetFloat(TurnId, reset ? 0f : turnDeg);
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
            TextureHandle depthTex = renderGraph.ImportTexture(marchDepth);
            TextureHandle past = renderGraph.ImportTexture(flip ? historyB : historyA);
            TextureHandle next = renderGraph.ImportTexture(flip ? historyA : historyB);
            flip = !flip;

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Clouds March", out var data, CloudGpuTimers.March))
            {
                data.material = material;
                data.pass = 0;
                builder.SetRenderAttachment(marchTex, 0, AccessFlags.WriteAll);
                builder.SetRenderAttachment(depthTex, 1, AccessFlags.WriteAll);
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
                data.c = depthTex;
                data.props = resolveProps;
                builder.UseTexture(marchTex);
                builder.UseTexture(depthTex);
                builder.UseTexture(past);
                builder.SetRenderAttachment(next, 0, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                {
                    d.props.SetTexture(MarchTexId, d.a);
                    d.props.SetTexture(HistoryTexId, d.b);
                    d.props.SetTexture(MarchDepthId, d.c);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
                });
            }

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Clouds Composite", out var data, CloudGpuTimers.Composite))
            {
                data.material = material;
                data.pass = 2;
                data.a = next;
                data.c = depthTex;   // where the clouds are, for the lightning's light on them
                data.props = compositeProps;
                builder.UseTexture(next);
                builder.UseTexture(depthTex);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                {
                    d.props.SetTexture(HistoryTexId, d.a);
                    d.props.SetTexture(MarchDepthId, d.c);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
                });
            }
        }
    }
}
