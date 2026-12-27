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
        /// <summary>The march and its history at 1/divisor of the screen (2: half; a quarter was turned down, #58).</summary>
        public int divisor = 2;
        public Vector3 cameraPosition;
        /// <summary>How far the clouds' air moved since last frame, m (WeatherClouds).</summary>
        public Vector3 airStep;
        /// <summary>How far the clouds' air has drifted in all, m (WeatherClouds.Drift): the panorama's reprojection.</summary>
        public Vector2 airDrift;
        Vector2 lastAirDrift;
        Vector3 lastCamera;
        /// <summary>The scene's zero has moved: neither the camera nor the air has.</summary>
        public void Carry(Vector3 by)
        {
            lastCamera += by;
            lastAirDrift += new Vector2(by.x, by.z);
        }
        bool havePrevCamera;

        // The far clouds' panorama (issue #58): past panoDistance the clouds are marched into a 360° texture round the
        // camera, a slice of it a frame (the whole in PanoSlices frames), and the screen's march takes them from there
        /// <summary>Set by WeatherClouds each frame: the panorama on, its distance, m, and its top, radians up.</summary>
        public bool pano;
        public float panoDistance = 15000f, panoTop = 0.6f;
        public int panoSlices = 64;
        /// <summary>How bright the clouds are lit now (WeatherClouds): a slice marched under another light is shown by the share of the two.</summary>
        public float light = 1f;
        readonly float[] panoLight = new float[PanoMaxSlices];
        /// <summary>Set by WeatherClouds: the clouds or their light changed — drawn whole next frame.</summary>
        public bool panoRedraw;
        /// <summary>Why, for the log (WeatherClouds.PanoRedraw).</summary>
        public string panoWhy;
        const int PanoW = 2048, PanoH = 256;
        // (the shader's _CloudPanoShift[256]; WeatherClouds.panoSlices is [Range(8, 256)])
        const int PanoMaxSlices = 256;
        // A move in one frame past which the panorama is drawn whole: a teleport, where it has nothing of the new view.
        // Smaller ones the reprojection takes (2026-12-12: was 300 m — the 20 ms redraw, the user: worse than the
        // distortion); the slices marched from afar are marched again within a turn
        const float PanoJump = 5000f;
        RTHandle panoA, panoDepth;
        int panoSlice, panoDone, panoSlicesWas;
        bool panoWas;
        // Each slice's origin when marched (issue #58, the reprojection, 2026-12-12): the camera, and the air's drift then
        readonly Vector3[] panoCam = new Vector3[PanoMaxSlices];
        readonly Vector2[] panoDrift = new Vector2[PanoMaxSlices];
        readonly Vector4[] panoShift = new Vector4[PanoMaxSlices];
        static readonly int PanoId = Shader.PropertyToID("_CloudPano"), PanoSizeId = Shader.PropertyToID("_CloudPanoSize"),
            PanoTexId = Shader.PropertyToID("_CloudPanoTex"), PanoDepthId = Shader.PropertyToID("_CloudPanoDepth"),
            PanoSlicesId = Shader.PropertyToID("_CloudPanoSlices"), PanoShiftId = Shader.PropertyToID("_CloudPanoShift");
        readonly MaterialPropertyBlock marchProps = new MaterialPropertyBlock();
        class PanoData { public Material material; public int pass; public Rect view; }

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
            panoA?.Release();
            panoDepth?.Release();
            march = marchDepth = historyA = historyB = panoA = panoDepth = null;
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
            // (2026-12-12: it was taken after lastCamera was set below — never true, the panorama not redrawn on a jump)
            // ... or the air's (a reseed sets it anew)
            bool camJump = havePrevCamera && ((cameraPosition - lastCamera).sqrMagnitude > PanoJump * PanoJump
                                              || (airDrift - lastAirDrift).sqrMagnitude > PanoJump * PanoJump);
            lastCamera = cameraPosition;
            lastAirDrift = airDrift;
            havePrevCamera = true;
            material.SetVector(MotionId, motion);
            // Found in the game (D3D12, intermediate texture): our history goes onto the camera's target turned the other
            // way from what IsCameraProjectionMatrixFlipped says. Logged once so a different set-up can be told apart
            bool projFlipped = cameraData.IsCameraProjectionMatrixFlipped();
            if (projFlipped != loggedFlip) { loggedFlip = projFlipped; Debug.Log($"[Weather] clouds pass: camera projection flipped {projFlipped}, history turned {!projFlipped}"); }
            material.SetVector(ScreenId, new Vector4(desc.width, desc.height, projFlipped ? 0f : 1f, 0f));

            // The panorama: a slice marched a frame (all of it after a reset: made, turned on, the camera teleported, the
            // clouds or their light changed); the screen's march finds its clouds again from where the camera is now
            TextureHandle panoTex = TextureHandle.nullHandle, panoDepthTex = TextureHandle.nullHandle;
            if (pano)
            {
                bool fresh = Ensure(ref panoA, PanoW, PanoH, "Clouds Panorama")
                           | Ensure(ref panoDepth, PanoW, PanoH, "Clouds Panorama Depth", GraphicsFormat.R16_SFloat);
                int slices = Mathf.Clamp(panoSlices, 1, PanoMaxSlices);
                // (another count of slices: the columns' slices are not those their origins were kept for)
                bool jump = camJump || slices != panoSlicesWas;
                panoSlicesWas = slices;
                // (the user, 2026-12-12: still ~4 s round at the start — drawn whole on frame 1, before the battle's weather;
                // the new clouds then mixed in by halves took four turns to show)
                if (fresh || !panoWas || jump || panoRedraw)
                {
                    panoDone = 0;
                    Debug.Log($"[Weather] clouds panorama drawn whole: {(fresh ? "made" : !panoWas ? "turned on" : jump ? (camJump ? "camera teleported" : "slices changed") : panoWhy ?? "clouds built anew")} (frame {Time.frameCount})");
                }
                panoRedraw = false; panoWhy = null;
                int w = PanoW / slices;
                // After a reset all of it in this frame (one dear frame, ~20 ms on a 1050 Ti), in use at once: gone round a
                // slice a frame, the far clouds were missing for a second after each of the camera's jumps at the start
                // (the user, 2026-12-12: four turns, ~4 s); then a slice a frame, half of each new march mixed in
                bool all = panoDone == 0;
                // (the last slice takes the columns left over when the slices do not divide the width: they were only
                // ever drawn whole before)
                var slab = all ? new Rect(0, 0, PanoW, PanoH)
                         : new Rect(panoSlice * w, 0, panoSlice == slices - 1 ? PanoW - panoSlice * w : w, PanoH);
                // Where this march starts from: the camera now, in the air as it lies now
                for (int i = all ? 0 : panoSlice, end = all ? slices : panoSlice + 1; i < end; i++)
                {
                    panoCam[i] = cameraPosition;
                    panoDrift[i] = airDrift;
                    panoLight[i] = light;
                }
                if (!all) panoSlice = (panoSlice + 1) % slices;
                // Each slice's origin moved on with the air since, less the camera now (small numbers for the GPU)
                for (int i = 0; i < slices; i++)
                {
                    Vector3 o = panoCam[i] - cameraPosition;
                    Vector2 dd = airDrift - panoDrift[i];
                    panoShift[i] = new Vector4(o.x + dd.x, o.y, o.z + dd.y, Mathf.Clamp(light / Mathf.Max(panoLight[i], 1e-6f), 0.5f, 2f));
                }
                material.SetVectorArray(PanoShiftId, panoShift);
                material.SetVector(PanoSlicesId, new Vector4(w, slices, 0f, 0f));
                material.SetVector(PanoSizeId, new Vector4(PanoW, PanoH, 1f / PanoW, 1f / PanoH));
                material.SetVector(PanoId, new Vector4(panoDistance, panoTop, 1f, 1f));
                panoDone = 1;
                TextureHandle a = renderGraph.ImportTexture(panoA);
                TextureHandle ad = renderGraph.ImportTexture(panoDepth);
                using (var builder = renderGraph.AddRasterRenderPass<PanoData>("Clouds Pano", out var data, CloudGpuTimers.Pano))
                {
                    data.material = material; data.pass = 3; data.view = slab;
                    builder.SetRenderAttachment(a, 0, AccessFlags.Write);
                    builder.SetRenderAttachment(ad, 1, AccessFlags.Write);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc((PanoData d, RasterGraphContext ctx) =>
                    {
                        ctx.cmd.SetViewport(d.view);
                        ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3);
                    });
                }
                panoTex = a;
                panoDepthTex = ad;
            }
            else
            {
                panoDone = 0;
                material.SetVector(PanoId, Vector4.zero);
            }
            panoWas = pano;

            TextureHandle marchTex = renderGraph.ImportTexture(march);
            TextureHandle depthTex = renderGraph.ImportTexture(marchDepth);
            TextureHandle past = renderGraph.ImportTexture(flip ? historyB : historyA);
            TextureHandle next = renderGraph.ImportTexture(flip ? historyA : historyB);
            flip = !flip;

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("Clouds March", out var data, CloudGpuTimers.March))
            {
                data.material = material;
                data.pass = 0;
                data.a = panoTex;
                data.b = panoDepthTex;
                data.props = marchProps;
                if (panoTex.IsValid()) builder.UseTexture(panoTex);
                if (panoDepthTex.IsValid()) builder.UseTexture(panoDepthTex);
                builder.SetRenderAttachment(marchTex, 0, AccessFlags.WriteAll);
                builder.SetRenderAttachment(depthTex, 1, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) =>
                {
                    if (d.a.IsValid()) d.props.SetTexture(PanoTexId, d.a); else d.props.SetTexture(PanoTexId, Texture2D.blackTexture);
                    if (d.b.IsValid()) d.props.SetTexture(PanoDepthId, d.b); else d.props.SetTexture(PanoDepthId, Texture2D.blackTexture);
                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
                });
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
