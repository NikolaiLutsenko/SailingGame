using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Ocean
{
    /// <summary>
    /// #294: what the sea mirrors besides the sky (islands, ships, smoke) traced into a buffer of its own before the sea is
    /// drawn: a sparser mesh of the same sea (OceanSurface.MirrorMesh; Ocean.shader, pass SeaMirror), one ray for several
    /// pixels, then steadied by the last frame's (pass SeaMirrorSteady), which also leaves the sea's pixels a hint of what is
    /// near. The sea's pixels only read it. Only the main camera: in any other the sea mirrors the sky alone.
    /// </summary>
    sealed class SeaMirrorPass : ScriptableRenderPass
    {
        static readonly int OnId = Shader.PropertyToID("_SeaMirrorOn"), DivisorId = Shader.PropertyToID("_SeaMirrorDivisor"),
            SceneId = Shader.PropertyToID("_SeaMirrorScene"), SmokeId = Shader.PropertyToID("_SeaMirrorSmoke"), WhereId = Shader.PropertyToID("_SeaMirrorWhere"),
            HintId = Shader.PropertyToID("_SeaMirrorHint");
        static readonly int Ray0Id = Shader.PropertyToID("_SeaMirrorRay0"), RayXId = Shader.PropertyToID("_SeaMirrorRayX"), RayYId = Shader.PropertyToID("_SeaMirrorRayY"),
            NowSceneId = Shader.PropertyToID("_MirrorNowScene"), NowSmokeId = Shader.PropertyToID("_MirrorNowSmoke"), NowWhereId = Shader.PropertyToID("_MirrorNowWhere"),
            PastSceneId = Shader.PropertyToID("_MirrorPastScene"), PastSmokeId = Shader.PropertyToID("_MirrorPastSmoke"),
            NowVpId = Shader.PropertyToID("_MirrorNowVP"), PastVpId = Shader.PropertyToID("_MirrorPastVP");
        /// <summary>The two passes' times (a development build; PerfSweep.MirrorProfile).</summary>
        internal static readonly ProfilingSampler TraceTime = new ProfilingSampler("SeaMirrorTrace"), SteadyTime = new ProfilingSampler("SeaMirrorSteady");
        static SeaMirrorPass pass;

        class PassData
        {
            public Material material;
            public int pass;
            public Matrix4x4 at;
            public Mesh mesh;
            public MaterialPropertyBlock props;
        }

        class SteadyData
        {
            public Material material;
            public int pass;
            public TextureHandle scene, smoke, where, pastScene, pastSmoke;
            public Matrix4x4 now, past;
            public MaterialPropertyBlock props;
        }

        // The steadied buffer of the last frame and of this one (they swap), [scene, smoke] each
        readonly RTHandle[,] kept = new RTHandle[2, 2];
        readonly MaterialPropertyBlock props = new MaterialPropertyBlock();
        int keptAt, keptFrame = -10;
        Matrix4x4 keptVp;
        Material material;
        int steadyPass = -1, tracePass = -1;
        OceanSurface sea;
        readonly MaterialPropertyBlock seaProps = new MaterialPropertyBlock();
        static readonly int CellId = Shader.PropertyToID("_OceanVertexCellFactor"), AmbientId = Shader.PropertyToID("_SeaMirrorAmbient"), SideId = Shader.PropertyToID("_SeaMirrorSide");
        static readonly Vector3[] Ways = { Vector3.up, Vector3.forward, Vector3.back, Vector3.left, Vector3.right };
        readonly Color[] ambient = new Color[5];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Begin()
        {
            Shader.SetGlobalInteger(OnId, 0);
            pass = new SeaMirrorPass();
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        static void OnCamera(ScriptableRenderContext context, Camera camera)
        {
            bool on = !Core.Looks.Off && SeaMirrorTuning.On && camera == Camera.main && OceanFFT.Instance != null && pass.FindMaterial();
            Shader.SetGlobalInteger(OnId, on ? 1 : 0);
            if (!on) return;
            Shader.SetGlobalInteger(DivisorId, SeaMirrorTuning.Divisor);
            // the view ray at one metre of depth over the screen, for the texels' places
            Matrix4x4 lens = camera.projectionMatrix;
            Transform eye = camera.transform;
            Vector3 x = eye.right / lens.m00, y = eye.up / lens.m11;
            Shader.SetGlobalVector(Ray0Id, eye.forward - x - y);
            Shader.SetGlobalVector(RayXId, 2f * x);
            Shader.SetGlobalVector(RayYId, 2f * y);
            camera.GetUniversalAdditionalCameraData().scriptableRenderer?.EnqueuePass(pass);
        }

        SeaMirrorPass()
        {
            // after the opaques' colour copy, before the sea (Transparent-10)
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            var camera = frame.Get<UniversalCameraData>();
            World.FarIslands.Flip(graph, camera);
            World.IceRenderer.Flip(graph, camera);
            int divisor = SeaMirrorTuning.Divisor;
            int w = (camera.cameraTargetDescriptor.width + divisor - 1) / divisor, h = (camera.cameraTargetDescriptor.height + divisor - 1) / divisor;

            TextureHandle scene = Make("Sea mirror scene", GraphicsFormat.R16G16B16A16_SFloat, Color.clear);
            TextureHandle smoke = Make("Sea mirror smoke", GraphicsFormat.R16G16B16A16_SFloat, Color.clear);
            TextureHandle where = Make("Sea mirror where", GraphicsFormat.R16G16B16A16_SFloat, new Color(-1f, 0f, 0f, 0f));
            TextureHandle depth = graph.CreateTexture(new TextureDesc(w, h) { name = "Sea mirror depth", format = GraphicsFormat.D32_SFloat, clearBuffer = true });

            using (var builder = graph.AddRasterRenderPass<PassData>("Sea mirror", out var data, TraceTime))
            {
                // from the camera out: a crest hides the water behind it before that is traced
                data.material = material;
                data.pass = tracePass;
                data.at = sea.transform.localToWorldMatrix;
                data.props = seaProps;
                seaProps.SetFloat(CellId, sea.CellFactor * SeaMirrorTuning.MeshStep);
                RenderSettings.ambientProbe.Evaluate(Ways, ambient);
                seaProps.SetVector(AmbientId, Vector4.Max(ambient[0], Vector4.zero));
                seaProps.SetVector(SideId, Vector4.Max((ambient[1] + ambient[2] + ambient[3] + ambient[4]) * 0.25f, Vector4.zero));
                data.mesh = sea.MirrorMesh(SeaMirrorTuning.MeshStep);
                if (resources.cameraDepthTexture.IsValid()) builder.UseTexture(resources.cameraDepthTexture);
                if (resources.cameraOpaqueTexture.IsValid()) builder.UseTexture(resources.cameraOpaqueTexture);
                builder.UseAllGlobalTextures(true);
                builder.SetRenderAttachment(scene, 0);
                builder.SetRenderAttachment(smoke, 1);
                builder.SetRenderAttachment(where, 2);
                builder.SetRenderAttachmentDepth(depth);
                builder.SetGlobalTextureAfterPass(where, WhereId);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, RasterGraphContext ctx) => ctx.cmd.DrawMesh(d.mesh, d.at, d.material, 0, d.pass, d.props));
            }
            Steady(graph, camera.camera, w, h, scene, smoke, where, Make("Sea mirror hint", GraphicsFormat.R16G16B16A16_SFloat, Color.clear));

            TextureHandle Make(string name, GraphicsFormat format, Color clear) => graph.CreateTexture(new TextureDesc(w, h)
            {
                name = name, format = format, clearBuffer = true, clearColor = clear, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            });
        }

        /// <summary>The sea's own material holds the steadying pass too.</summary>
        bool FindMaterial()
        {
            if (sea == null || material == null)
            {
                sea = Object.FindFirstObjectByType<OceanSurface>();
                material = sea != null && sea.TryGetComponent(out Renderer own) ? own.sharedMaterial : null;
                steadyPass = material != null ? material.FindPass("SeaMirrorSteady") : -1;
                tracePass = material != null ? material.FindPass("SeaMirror") : -1;
            }
            return steadyPass >= 0 && tracePass >= 0;
        }

        void Steady(RenderGraph graph, Camera camera, int w, int h, TextureHandle scene, TextureHandle smoke, TextureHandle where, TextureHandle hint)
        {
            bool follows = SeaMirrorTuning.Steady && Time.frameCount - keptFrame <= 1;
            for (int i = 0; i < 4; i++)
            {
                ref RTHandle rt = ref kept[i >> 1, i & 1];
                if (rt != null && rt.rt != null && rt.rt.width == w && rt.rt.height == h) continue;
                rt?.Release();
                rt = RTHandles.Alloc(w, h, colorFormat: GraphicsFormat.R16G16B16A16_SFloat, filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "Sea mirror kept " + i);
                follows = false;
            }
            keptAt ^= 1;
            Matrix4x4 vp = camera.projectionMatrix * camera.worldToCameraMatrix;

            using var builder = graph.AddRasterRenderPass<SteadyData>("Sea mirror steadied", out var data, SteadyTime);
            data.material = material;
            data.pass = steadyPass;
            data.props = props;
            data.scene = scene;
            data.smoke = smoke;
            data.where = where;
            data.pastScene = graph.ImportTexture(kept[keptAt ^ 1, 0]);
            data.pastSmoke = graph.ImportTexture(kept[keptAt ^ 1, 1]);
            data.now = vp;
            data.past = follows ? keptVp : Matrix4x4.zero;   // zero: nothing is found on the last frame
            keptVp = vp;
            keptFrame = Time.frameCount;
            TextureHandle outScene = graph.ImportTexture(kept[keptAt, 0]), outSmoke = graph.ImportTexture(kept[keptAt, 1]);
            builder.UseTexture(scene);
            builder.UseTexture(smoke);
            builder.UseTexture(where);
            builder.UseTexture(data.pastScene);
            builder.UseTexture(data.pastSmoke);
            builder.SetRenderAttachment(outScene, 0, AccessFlags.WriteAll);
            builder.SetRenderAttachment(outSmoke, 1, AccessFlags.WriteAll);
            builder.SetRenderAttachment(hint, 2, AccessFlags.WriteAll);
            builder.SetGlobalTextureAfterPass(hint, HintId);
            builder.SetGlobalTextureAfterPass(outScene, SceneId);
            builder.SetGlobalTextureAfterPass(outSmoke, SmokeId);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc((SteadyData d, RasterGraphContext ctx) =>
            {
                d.props.SetTexture(NowSceneId, d.scene);
                d.props.SetTexture(NowSmokeId, d.smoke);
                d.props.SetTexture(NowWhereId, d.where);
                d.props.SetTexture(PastSceneId, d.pastScene);
                d.props.SetTexture(PastSmokeId, d.pastSmoke);
                d.props.SetMatrix(NowVpId, d.now);
                d.props.SetMatrix(PastVpId, d.past);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, d.pass, MeshTopology.Triangles, 3, 1, d.props);
            });
        }
    }
}
