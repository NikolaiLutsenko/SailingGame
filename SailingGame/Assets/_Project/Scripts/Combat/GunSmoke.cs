using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Combat
{
    [System.Flags]
    internal enum SmokeOptimization
    {
        None = 0,
        LocalReflection = 1,
        SpriteLighting = 2,
        FewerLayers = 4,
        ReflectionSource = 8,
        DistantResolution = 32,
        VeilResolution = 64,
        CompositeFastPath = 128,
        LowDetail = 256,
        DistanceLod = 512,
        MediumDetail = 1024,
        Quality = LocalReflection | SpriteLighting | FewerLayers | ReflectionSource | DistantResolution | VeilResolution
            | CompositeFastPath | DistanceLod,
        Low = LocalReflection | LowDetail | ReflectionSource | DistanceLod,
        Medium = LocalReflection | MediumDetail | SpriteLighting | FewerLayers | ReflectionSource
            | DistantResolution | CompositeFastPath | DistanceLod,
    }

    /// <summary>
    /// What a gun throws out of its muzzle (one system for every ship): the flash (fireball + tongue of flame + sparks + a blink
    /// of light) and a thick cloud of powder smoke. The smoke is blown out of the muzzle, the air brakes it quickly,
    /// then the wind carries it away while it swells and thins out; a broadside leaves the ship's side hidden in it.
    /// </summary>
    public class GunSmoke : MonoBehaviour
    {
        const float JetHeadAlong = 0.90f;
        const float SingleJetSpreadScale = 1.18f;
        const float CloudLifetimeMultiplier = 3f;
        const float JetLifetimeScale = 10f * CloudLifetimeMultiplier;
        const float JetGrowth = 10f;
        const float JetGrowthEasing = 3.7f;
        const float JetCloudGrowth = 50f;
        const float JetCloudGrowthStart = 0.06f;
        const float JetCloudGrowthEnd = 0.48f;
        static readonly int SingleJetId = Shader.PropertyToID("_SingleJet");
        static readonly int SingleJetExpansionId = Shader.PropertyToID("_SingleJetExpansion");

        public static GunSmoke Instance { get; private set; }

        public Material smokeMaterial;
        public Material flashMaterial;

        [Header("Smoke")]
        [Tooltip("Puffs blown out of the muzzle per shot: together they make one jet of smoke")]
        public int puffsPerShot = 14;
        [Tooltip("Frames across / down in the smoke flipbook (must match the baked atlas)")]
        public int flipbookGrid = 8;
        [Tooltip("How much of a flipbook frame the fully grown puff fills: sprite size = wanted width / this")]
        public float puffFill = 0.5f;
        [Tooltip("How far the jet reaches from the muzzle, m (its head)")]
        public float jetLength = 8.25f;
        [Tooltip("Width of the jet at the muzzle and at its head, m")]
        public Vector2 jetWidth = new Vector2(0.83f, 3.6f);
        [Tooltip("Speed of the blast front, m/s: puffs appear along the jet as it passes")]
        public float blastFrontSpeed = 90f;
        [Tooltip("Outward drift of the puffs after they appear, m/s (muzzle end, head)")]
        public Vector2 puffDrift = new Vector2(1.5f, 6f);
        [Tooltip("How fast the air stops the smoke, 1/s: the jet forms in about 1/drag seconds, then the smoke moves with the wind")]
        public float airDrag = 3f;
        [Tooltip("Seconds the smoke drifts with the wind and fades after the jet has formed (min, max)")]
        public Vector2 lifetime = new Vector2(1.5f, 2.5f);
        [Tooltip("Seconds the jet holds together before it starts to drift and dissolve (added to the lifetime)")]
        public float jetTime = 0.3f;
        [Tooltip("Gun smoke puffs: size times this (2026-12-07: +15%, then +15% again)")]
        public float smokeScale = 1.32f;
        [Tooltip("Gun smoke puffs: lifetime times this (2026-12-07: x1.7, it lingers and spreads)")]
        public float smokeLifetimeScale = 1.7f;
        [Tooltip("How much a puff has grown by the end of its life (it spreads out as it thins)")]
        public float smokeGrowth = 6f;
        [Tooltip("Smoke drifts with the wind times this")]
        public float windScale = 1f;
        [Tooltip("Slow swirling of the cloud")]
        public float turbulence = 0.3f;

        [Header("Flash")]
        public float flashSize = 2.6f;
        [Tooltip("Length of the tongue of flame out of the muzzle, m")]
        public float flameLength = 3f;
        [Tooltip("Glowing patches of fire inside the smoke near the muzzle, per shot")]
        public int firePuffsPerShot = 6;
        public int sparksPerShot = 14;
        [Tooltip("Peak intensity of the light blink")]
        public float lightIntensity = 40f;
        public float lightRange = 14f;
        public float lightTime = 0.12f;
        [Tooltip("At most this many lights blink at once (the rest of a broadside reuses them)")]
        public int maxLights = 6;

        ParticleSystem smoke, jetSmoke, flash, flame, sparks;
        Material jetMaterial;
        ParticleSystemRenderer jetRenderer;
        ForegroundSmokePass foregroundSmoke;
        ForegroundSmokePass reflectionSmoke;
        bool distantResolution;
        bool veilResolution;
        float lastJetTime = float.NegativeInfinity;
        static readonly int ScreenSmokeEnabledId = Shader.PropertyToID("_PowderScreenSmokeEnabled");
        static readonly int SeaLevelId = Shader.PropertyToID("_GunSmokeSeaLevel");
        GunSmokeWindShear jetWindShear;
        PowderSmoke powderSmoke;
        public bool ShowPowderSmoke { get; set; } = true;
        public bool ShowJetSprites { get; set; } = true;
        public bool HalfResolutionJets { get; set; } = true;
        static readonly int OptimizationId = Shader.PropertyToID("_GunSmokeOptimization");
        static readonly int SmokeMirrorId = Shader.PropertyToID("_PowderSmokeMirrorMode");
        static readonly int LodRangeId = Shader.PropertyToID("_GunSmokeLodRangeSq");
        static readonly int LowTintId = Shader.PropertyToID("_PowderSmokeLowTint");
        static readonly int LowLightId = Shader.PropertyToID("_PowderSmokeLowLight");
        internal const float DistantLodStart = 120f;
        internal const float DistantLodEnd = 200f;
        internal SmokeOptimization Optimization { get; private set; }
        bool LowDetail => (Optimization & SmokeOptimization.LowDetail) != 0;
        bool MediumDetail => (Optimization & SmokeOptimization.MediumDetail) != 0;
        internal bool HasVolumeDetail => !LowDetail && !MediumDetail;
        int SmokeMirror => GameSettings.SmokeMirror;

        internal void ApplySmokeQuality() => SetOptimization(GameSettings.SmokeQuality switch
        {
            GameSettings.LowSmoke => SmokeOptimization.Low,
            GameSettings.MediumSmoke => SmokeOptimization.Medium,
            _ => SmokeOptimization.Quality,
        });

        internal void ApplySmokeMirror() => Shader.SetGlobalInteger(SmokeMirrorId, SmokeMirror);

        void SetOptimization(SmokeOptimization value)
        {
            Optimization = value;
            Shader.SetGlobalInteger(OptimizationId, (int)value);
            Shader.SetGlobalVector(LodRangeId, new Vector4(DistantLodStart * DistantLodStart, DistantLodEnd * DistantLodEnd, 0f, 0f));
            ApplySmokeMirror();
        }

        struct Puff
        {
            public float shotTime, time, size, lifetime, heat, powder, opacity, rotation;
            public Vector3 position, velocity, shipVelocity;
            public bool jet, upperLayer, distantLayer;
            public int mirrorGroup;
        }
        uint mirrorSequence;
        readonly List<Puff> pendingPuffs = new List<Puff>(256);
        ParticleSystem.ForceOverLifetimeModule smokeWind;

        class Blink { public Light light; public float start; public Vector3 toward; }
        readonly List<Blink> lights = new List<Blink>();
        int nextLight;

        void OnEnable()
        {
            Instance = this;
            ApplySmokeQuality();
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-smokeFullResolution") >= 0)
                HalfResolutionJets = false;
            if (!Looks.Off) powderSmoke = new PowderSmoke();
            smoke = CreateSystem("Gun Smoke", 2000, smokeMaterial, false, ParticleSystemSortMode.Distance, SmokeStreams);
            if (smoke != null)
            {
                smokeWind = ConfigureSmoke(smoke, new AnimationCurve(
                    new Keyframe(0f, 0.14f, 2.5f, 2.5f), new Keyframe(0.12f, 0.35f, 1.1f, 1.1f), new Keyframe(1f, 0.999f, 0.6f, 0.6f)),
                    new AnimationCurve(new Keyframe(0f, 1f, 3f, 3f),
                        new Keyframe(0.3f, Mathf.Lerp(1f, smokeGrowth, 0.42f), 1.3f, 1.3f), new Keyframe(1f, smokeGrowth, 1f, 1f)));
            }
            if (!Looks.Off && smokeMaterial != null)
            {
                if (jetSmoke == null)
                {
                    // Gun ripples can overlap across ships and both sides; keep their live layers in one sorted system.
                    jetMaterial = new Material(smokeMaterial) { renderQueue = ForegroundSmokePass.Queue };
                    jetMaterial.SetShaderPassEnabled("UniversalForward", false);
                    // Finish TEXCOORD1 before Center, so the centre is passed in TEXCOORD2 as a complete vector.
                    var streams = new List<ParticleSystemVertexStream>(SmokeStreams)
                    {
                        ParticleSystemVertexStream.SizeX,
                        ParticleSystemVertexStream.Center,
                    };
                    jetSmoke = CreateSystem("Gun Smoke Jets", 4096, jetMaterial, false, ParticleSystemSortMode.Distance, streams);
                    if (JetsInstanced) InstanceJets(jetSmoke.GetComponent<ParticleSystemRenderer>(), jetMaterial);
                    var properties = new MaterialPropertyBlock();
                    properties.SetFloat(SingleJetId, 1f);
                    float growthScale = (JetGrowth - 1f) / (1f - Mathf.Exp(-JetGrowthEasing));
                    properties.SetVector(SingleJetExpansionId, new Vector4(growthScale, JetGrowthEasing, CloudLifetimeMultiplier, 0f));
                    jetRenderer = jetSmoke.GetComponent<ParticleSystemRenderer>();
                    jetRenderer.SetPropertyBlock(properties);
                }
                ConfigureSmoke(jetSmoke, TaperedGrowth(0.14f, 0.997f, 5.5f), JetSizeCurve());
                Shader.SetGlobalColor(LowTintId, jetMaterial.GetColor("_Tint"));
                Shader.SetGlobalVector(LowLightId, new Vector4(0.55f * jetMaterial.GetFloat("_SkyScale"),
                    0.28f * jetMaterial.GetFloat("_SunScale"), 0f, 0f));
                var jetMain = jetSmoke.main;
                jetMain.simulationSpace = ParticleSystemSimulationSpace.Local;
                jetWindShear = jetSmoke.GetComponent<GunSmokeWindShear>();
                if (jetWindShear == null) jetWindShear = jetSmoke.gameObject.AddComponent<GunSmokeWindShear>();
                foregroundSmoke ??= new ForegroundSmokePass(jetMaterial);
                reflectionSmoke ??= new ForegroundSmokePass(jetMaterial, captureReflection: true);
                RenderPipelineManager.beginCameraRendering += DrawForegroundSmoke;
            }

            flash = CreateSystem("Muzzle Fireball", 300, flashMaterial, false, ParticleSystemSortMode.None);
            if (flash != null)
            {
                var size = flash.sizeOverLifetime;
                size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.5f), new Keyframe(0.3f, 1f), new Keyframe(1f, 0.7f)));
                FadeOut(flash);
            }
            flame = CreateSystem("Muzzle Flame", 300, flashMaterial, true, ParticleSystemSortMode.None);
            if (flame != null)
            {
                FadeOut(flame);
                flame.GetComponent<ParticleSystemRenderer>().velocityScale = 0.15f;   // long tongue from a modest speed
            }
            sparks = CreateSystem("Muzzle Sparks", 1500, flashMaterial, true, ParticleSystemSortMode.None);
            if (sparks != null)
            {
                var main = sparks.main;
                main.gravityModifier = 1f;
                var limit = sparks.limitVelocityOverLifetime;
                limit.enabled = true;
                limit.drag = 1.2f;
                limit.multiplyDragByParticleSize = false;
                limit.multiplyDragByParticleVelocity = false;
                FadeOut(sparks);
            }

            for (int i = 0; i < maxLights; i++)
            {
                var go = new GameObject("Gun Light " + i);
                go.transform.SetParent(transform, false);
                var l = go.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = new Color(1f, 0.72f, 0.4f);
                l.range = lightRange;
                l.intensity = 0f;
                l.shadows = LightShadows.None;
                l.enabled = false;
                lights.Add(new Blink { light = l, start = -1f });
            }
        }

        void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= DrawForegroundSmoke;
            if (Instance == this) Instance = null;
            powderSmoke?.Dispose();
            powderSmoke = null;
        }

        void OnDestroy()
        {
            if (jetMaterial != null) Destroy(jetMaterial);
        }

        void DrawForegroundSmoke(ScriptableRenderContext context, Camera camera)
        {
            Shader.SetGlobalInt(ScreenSmokeEnabledId, 0);
            if (camera == Camera.main) PerfTimer.SetValue("smokeSsrSource", 0f);
            if (Looks.Off || !ShowJetSprites || jetRenderer == null || !jetRenderer.enabled || jetSmoke.particleCount == 0) return;
            if (camera != Camera.main && camera.cameraType != CameraType.SceneView) return;
            Bounds bounds = jetRenderer.bounds;
            Rect screenRect = SmokeViewport(camera, bounds);
            if (screenRect.width <= 0f || screenRect.height <= 0f) return;
            foregroundSmoke.HalfResolution = HalfResolutionJets;
            // Growing billboards can extend past the camera even from a broadside view. Use the firing position
            // to retain detail near the jets, and let the close density pass carry the detail inside detached smoke.
            float switchDistance = distantResolution ? 16f : 20f;
            distantResolution = (Optimization & SmokeOptimization.DistantResolution) != 0
                && powderSmoke != null && !powderSmoke.HasMuzzleNear(camera.transform.position, switchDistance);
            // A screen-filling mature veil has little fine sprite detail. Keep the local volume at its usual
            // resolution, and return to the detailed sprite target on the next shot.
            float veilCoverage = veilResolution ? 0.63f : 0.78f;
            bool canUseVeilResolution = LowDetail || ((Optimization & SmokeOptimization.VeilResolution) != 0
                && powderSmoke?.HasCloseVolume == true);
            veilResolution = canUseVeilResolution && camera == Camera.main && Time.time - lastJetTime > 0.55f
                && screenRect.width * screenRect.height >= veilCoverage;
            foregroundSmoke.LowDetail = LowDetail;
            foregroundSmoke.UseResolvedMsaaDepth = LowDetail || MediumDetail;
            foregroundSmoke.SpriteDivisor = LowDetail ? (veilResolution ? 10 : 8)
                : MediumDetail ? (distantResolution ? 4 : 3)
                : veilResolution ? 5 : distantResolution ? 3 : 2;
            if (camera == Camera.main)
            {
                PerfTimer.SetValue("smokeScreenShare", screenRect.width * screenRect.height);   // #291: of the frame, the sprites' box
                PerfTimer.SetValue("smokeDivisor", foregroundSmoke.SpriteDivisor);
            }
            var renderer = camera.GetUniversalAdditionalCameraData().scriptableRenderer;
            if (renderer == null) return;
            if (SmokeMirror == GameSettings.SmokeMirrorFull && camera == Camera.main
                && ((Optimization & SmokeOptimization.LocalReflection) == 0
                    || powderSmoke?.CanSeeMirrorWater(camera, (Optimization & SmokeOptimization.DistanceLod) != 0) == true))
            {
                reflectionSmoke.CompactReflection = (Optimization & SmokeOptimization.ReflectionSource) != 0;
                renderer.EnqueuePass(reflectionSmoke);
            }
            renderer.EnqueuePass(foregroundSmoke);
        }

        static Rect SmokeViewport(Camera camera, Bounds bounds)
        {
            if (bounds.size.sqrMagnitude < 1e-4f) return new Rect(0f, 0f, 1f, 1f);
            Vector3 low = bounds.min, high = bounds.max;
            Vector2 left = Vector2.one, right = Vector2.zero;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3((i & 1) == 0 ? low.x : high.x,
                    (i & 2) == 0 ? low.y : high.y, (i & 4) == 0 ? low.z : high.z);
                Vector3 point = camera.WorldToViewportPoint(corner);
                // A box that crosses the near plane can project beyond its corner positions.
                if (point.z <= camera.nearClipPlane) return new Rect(0f, 0f, 1f, 1f);
                left = Vector2.Min(left, point);
                right = Vector2.Max(right, point);
            }
            return Rect.MinMaxRect(Mathf.Clamp01(left.x), Mathf.Clamp01(left.y), Mathf.Clamp01(right.x), Mathf.Clamp01(right.y));
        }

        sealed class ForegroundSmokePass : ScriptableRenderPass
        {
            public const int Queue = (int)RenderQueue.Transparent + 15;
            static readonly ShaderTagId Tag = new ShaderTagId("GunSmokeForeground");
            static readonly ShaderTagId WeightedDepthTag = new ShaderTagId("GunSmokeWeightedDepth");
            static readonly ProfilingSampler Sampler = new ProfilingSampler("Cannon Smoke Sprites") { enableRecording = true };
            static readonly ProfilingSampler UpsampleSampler = new ProfilingSampler("Cannon Smoke Upsample") { enableRecording = true };
            static readonly int LowSizeId = Shader.PropertyToID("_GunSmokeLowSize");
            static readonly int ConservativeDepthId = Shader.PropertyToID("_GunSmokeConservativeDepth");
            static readonly int DepthReductionDivisorId = Shader.PropertyToID("_GunSmokeDepthReductionDivisor");
            static readonly int SceneDepthId = Shader.PropertyToID("_GunSmokeSceneDepth");
            static readonly int LowColorId = Shader.PropertyToID("_GunSmokeLowColor");
            static readonly int LowDepthId = Shader.PropertyToID("_GunSmokeLowDepth");
            static readonly int ScreenSmokeId = Shader.PropertyToID("_PowderScreenSmoke");
            readonly Material material;
            readonly bool captureReflection;
            public bool CompactReflection { get; set; }
            public int SpriteDivisor { get; set; } = 2;
            public bool LowDetail { get; set; }
            public bool UseResolvedMsaaDepth { get; set; }
            readonly MaterialPropertyBlock compositeProperties = new MaterialPropertyBlock();
            readonly MaterialPropertyBlock depthProperties = new MaterialPropertyBlock();
            readonly int upsample, reduceDepth;
            public bool HalfResolution;

            class PassData { public RendererListHandle list; public TextureHandle depth; public Vector4 lowSize; public bool captureReflection; public int depthMode; }
            class CompositeData { public TextureHandle smoke, smokeDepth, depth; public Material material; public MaterialPropertyBlock props; public Vector4 lowSize; public int pass, divisor; }

            public ForegroundSmokePass(Material material, bool captureReflection = false)
            {
                this.material = material;
                this.captureReflection = captureReflection;
                upsample = material.FindPass("GunSmokeUpsample");
                reduceDepth = material.FindPass("GunSmokeReduceDepth");
                renderPassEvent = captureReflection ? RenderPassEvent.BeforeRenderingTransparents - 1 : RenderPassEvent.BeforeRenderingPostProcessing - 2;
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var rendering = frameData.Get<UniversalRenderingData>();
                var camera = frameData.Get<UniversalCameraData>();
                var lights = frameData.Get<UniversalLightData>();
                var target = camera.cameraTargetDescriptor;
                bool resolvedDepth = captureReflection || (UseResolvedMsaaDepth && target.msaaSamples > 1
                    && resources.cameraDepthTexture.IsValid() && !resources.isActiveTargetBackBuffer);
                var sceneDepth = resolvedDepth ? resources.cameraDepthTexture : resources.activeDepthTexture;
                if (captureReflection && !sceneDepth.IsValid()) return;
                bool sampleSceneDepth = (target.msaaSamples == 1 || resolvedDepth) && sceneDepth.IsValid() && !resources.isActiveTargetBackBuffer;
                bool low = captureReflection || (HalfResolution && upsample >= 0 && reduceDepth >= 0 && sampleSceneDepth);
                var tag = low && !captureReflection ? WeightedDepthTag : Tag;
                var draw = RenderingUtils.CreateDrawingSettings(tag, rendering, camera, lights, SortingCriteria.CommonTransparent);
                var queue = new RenderQueueRange(Queue, Queue);
                var list = graph.CreateRendererList(new RendererListParams(rendering.cullResults, draw, new FilteringSettings(queue)));
                int divisor = captureReflection ? (CompactReflection ? 8 : 4) : SpriteDivisor;
                int width = Mathf.Max(1, (target.width + divisor - 1) / divisor);
                int height = Mathf.Max(1, (target.height + divisor - 1) / divisor);
                if (captureReflection) PerfTimer.SetValue("smokeSsrSource", width);
                if (!captureReflection)
                {
                    PerfTimer.SetValue("smokeTargetWidth", low ? width : target.width);
                    PerfTimer.SetValue("smokeSpritesGpuMs", Sampler.gpuElapsedTime);
                    PerfTimer.SetValue("smokeUpsampleGpuMs", low ? UpsampleSampler.gpuElapsedTime : 0f);
                }
                Vector4 size = low ? new Vector4(width, height, 1f / width, 1f / height) : Vector4.zero;
                TextureHandle color = low ? graph.CreateTexture(new TextureDesc(width, height)
                {
                    name = captureReflection ? "Gun Smoke Reflection Source" : "Gun Smoke Reduced Resolution",
                    format = GraphicsFormat.R16G16B16A16_SFloat, clearBuffer = true, clearColor = Color.clear,
                    filterMode = captureReflection || LowDetail ? FilterMode.Bilinear : FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                }) : resources.activeColorTexture;
                TextureHandle smokeDepth = low && !captureReflection ? graph.CreateTexture(new TextureDesc(width, height)
                {
                    name = "Gun Smoke Weighted Depth", format = GraphicsFormat.R16G16_SFloat,
                    clearBuffer = true, clearColor = Color.clear, filterMode = LowDetail ? FilterMode.Bilinear : FilterMode.Point,
                }) : TextureHandle.nullHandle;
                TextureHandle rasterDepth = sceneDepth;
                if (low && !captureReflection)
                {
                    rasterDepth = graph.CreateTexture(new TextureDesc(width, height)
                    {
                        name = "Gun Smoke Conservative Scene Depth", format = GraphicsFormat.R32_SFloat,
                        filterMode = FilterMode.Point,
                    });
                    using var depthPass = graph.AddRasterRenderPass<CompositeData>("Reduce scene depth for cannon smoke", out var reduction);
                    reduction.depth = sceneDepth;
                    reduction.material = material;
                    reduction.props = depthProperties;
                    reduction.pass = reduceDepth;
                    reduction.lowSize = size;
                    reduction.divisor = divisor;
                    depthPass.UseTexture(sceneDepth);
                    depthPass.SetRenderAttachment(rasterDepth, 0, AccessFlags.WriteAll);
                    depthPass.SetRenderFunc((CompositeData pass, RasterGraphContext context) =>
                    {
                        pass.props.SetTexture(SceneDepthId, pass.depth);
                        pass.props.SetVector(LowSizeId, pass.lowSize);
                        pass.props.SetFloat(DepthReductionDivisorId, pass.divisor);
                        context.cmd.DrawProcedural(Matrix4x4.identity, pass.material, pass.pass, MeshTopology.Triangles, 3, 1, pass.props);
                    });
                }

                string passName = captureReflection ? "Screen-space cannon smoke reflection" : "Gun smoke after distant rain";
                using (var builder = graph.AddRasterRenderPass<PassData>(passName, out var data, captureReflection ? null : Sampler))
                {
                    data.list = list;
                    data.lowSize = size;
                    data.depth = low || sampleSceneDepth ? rasterDepth : TextureHandle.nullHandle;
                    data.captureReflection = captureReflection;
                    data.depthMode = captureReflection ? 0 : low ? 1 : sampleSceneDepth ? 2 : 0;
                    builder.UseRendererList(list);
                    builder.AllowGlobalStateModification(true);
                    if (data.depth.IsValid()) builder.UseTexture(rasterDepth);
                    else
                    {
                        if (resources.cameraDepthTexture.IsValid()) builder.UseTexture(resources.cameraDepthTexture);
                        builder.SetRenderAttachmentDepth(sceneDepth, AccessFlags.Read);
                    }
                    builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                    if (smokeDepth.IsValid()) builder.SetRenderAttachment(smokeDepth, 1, AccessFlags.ReadWrite);
                    if (captureReflection) builder.SetGlobalTextureAfterPass(color, ScreenSmokeId);
                    builder.SetRenderFunc((PassData pass, RasterGraphContext context) =>
                    {
                        context.cmd.SetGlobalVector(LowSizeId, pass.lowSize);
                        context.cmd.SetGlobalInt(ConservativeDepthId, pass.depthMode);
                        if (pass.depth.IsValid()) context.cmd.SetGlobalTexture(SceneDepthId, pass.depth);
                        context.cmd.DrawRendererList(pass.list);
                        if (pass.captureReflection) context.cmd.SetGlobalInt(ScreenSmokeEnabledId, 1);
                    });
                }
                if (captureReflection || !low) return;

                using var composite = graph.AddRasterRenderPass<CompositeData>("Upsample cannon smoke", out var result, UpsampleSampler);
                result.smoke = color;
                result.smokeDepth = smokeDepth;
                result.depth = sceneDepth;
                result.material = material;
                result.props = compositeProperties;
                result.lowSize = size;
                result.pass = upsample;
                composite.UseTexture(color);
                composite.UseTexture(smokeDepth);
                composite.UseTexture(sceneDepth);
                composite.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                composite.SetRenderFunc((CompositeData pass, RasterGraphContext context) =>
                {
                    pass.props.SetTexture(LowColorId, pass.smoke);
                    pass.props.SetTexture(LowDepthId, pass.smokeDepth);
                    pass.props.SetTexture(SceneDepthId, pass.depth);
                    pass.props.SetVector(LowSizeId, pass.lowSize);
                    // The upsample rejects empty texels. A CPU rectangle can clip a growing, camera-facing billboard.
                    context.cmd.DrawProcedural(Matrix4x4.identity, pass.material, pass.pass, MeshTopology.Triangles, 3, 1, pass.props);
                });
            }

        }

        ParticleSystem.ForceOverLifetimeModule ConfigureSmoke(ParticleSystem system, AnimationCurve animation, AnimationCurve growth)
        {
            var main = system.main;
            main.gravityModifier = system == jetSmoke ? 0f : -0.012f;
            var sheet = system.textureSheetAnimation;
            sheet.enabled = true;
            sheet.mode = ParticleSystemAnimationMode.Grid;
            sheet.numTilesX = flipbookGrid;
            sheet.numTilesY = flipbookGrid;
            sheet.animation = ParticleSystemAnimationType.WholeSheet;
            sheet.cycleCount = 1;
            sheet.frameOverTime = new ParticleSystem.MinMaxCurve(1f, animation);
            var size = system.sizeOverLifetime;
            size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, growth);
            var color = system.colorOverLifetime;
            color.enabled = true;
            var gradient = new Gradient();
            var alpha = system == jetSmoke
                ? new[] { new GradientAlphaKey(0f, 0f),
                          new GradientAlphaKey(1f, 0.005f / CloudLifetimeMultiplier),
                          new GradientAlphaKey(1f, 0.015f / CloudLifetimeMultiplier),
                          new GradientAlphaKey(0.33f, 0.095f / CloudLifetimeMultiplier),
                          new GradientAlphaKey(0.17f, 0.10f), new GradientAlphaKey(0.11f, 0.24f),
                          new GradientAlphaKey(0.038f, 0.48f), new GradientAlphaKey(0f, 1f) }
                : new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.8f), new GradientAlphaKey(0f, 1f) };
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) }, alpha);
            color.color = gradient;
            var limit = system.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.drag = airDrag;
            limit.multiplyDragByParticleSize = false;
            limit.multiplyDragByParticleVelocity = false;
            var force = system.forceOverLifetime;
            force.enabled = system != jetSmoke;
            force.space = ParticleSystemSimulationSpace.World;
            var noise = system.noise;
            noise.enabled = turbulence > 0f;
            noise.strength = turbulence;
            noise.frequency = 0.08f;
            noise.scrollSpeed = 0.1f;
            noise.damping = false;
            noise.quality = ParticleSystemNoiseQuality.Medium;
            if (system == jetSmoke && turbulence > 0f)
            {
                // Let the existing noise move maturing billows independently after the muzzle jet forms.
                var drift = new AnimationCurve(new Keyframe(0f, turbulence),
                    new Keyframe(JetCloudGrowthStart, turbulence),
                    new Keyframe(JetCloudGrowthEnd, turbulence * 40f), new Keyframe(1f, turbulence * 40f));
                noise.strength = new ParticleSystem.MinMaxCurve(1f, drift);
            }
            return force;
        }

        static AnimationCurve TaperedGrowth(float start, float end, float easing)
        {
            var keys = new Keyframe[7];
            float scale = (end - start) / (1f - Mathf.Exp(-easing));
            for (int i = 0; i < keys.Length; i++)
            {
                float t = i / (keys.Length - 1f);
                float rate = Mathf.Exp(-easing * t);
                float value = start + scale * (1f - rate);
                float tangent = scale * easing * rate;
                keys[i] = new Keyframe(t, value, tangent, tangent);
            }
            return new AnimationCurve(keys);
        }

        static AnimationCurve JetSizeCurve()
        {
            // Preserve the muzzle expansion in seconds. Ease in the extra spread over the cloud phase.
            float easing = JetGrowthEasing * CloudLifetimeMultiplier;
            float scale = (JetGrowth - 1f) / (1f - Mathf.Exp(-JetGrowthEasing));
            float spreadDuration = JetCloudGrowthEnd - JetCloudGrowthStart;
            float growthAtEnd = 1f + scale * (1f - Mathf.Exp(-easing * JetCloudGrowthEnd));
            float cloudGrowth = JetCloudGrowth - growthAtEnd;
            var curve = new AnimationCurve();
            foreach (float age in new[] { 0f, 0.025f, JetCloudGrowthStart, 0.12f, 0.24f, 0.36f, JetCloudGrowthEnd })
            {
                float rate = Mathf.Exp(-easing * age);
                float spread = Mathf.Clamp01((age - JetCloudGrowthStart) / spreadDuration);
                float size = 1f + scale * (1f - rate) + cloudGrowth * Mathf.SmoothStep(0f, 1f, spread);
                float tangent = scale * easing * rate + cloudGrowth * 6f * spread * (1f - spread) / spreadDuration;
                curve.AddKey(new Keyframe(age, size, tangent, age < JetCloudGrowthEnd ? tangent : 0f));
            }
            curve.AddKey(new Keyframe(1f, JetCloudGrowth));
            return curve;
        }

        /// <summary>A new battle (#75): the last battle's powder smoke, flashes and blinks are gone at once.</summary>
        public void ClearAll()
        {
            powderSmoke?.Clear();
            pendingPuffs.Clear();
            if (smoke != null) smoke.Clear();
            if (jetSmoke != null) jetSmoke.Clear();
            PerfTimer.SetValue("smoke", 0);
            PerfTimer.SetValue("smokeTargetWidth", 0);
            if (flash != null) flash.Clear();
            if (flame != null) flame.Clear();
            if (sparks != null) sparks.Clear();
            foreach (var b in lights) { b.start = -1f; if (b.light != null) { b.light.intensity = 0f; b.light.enabled = false; } }
        }

        static void FadeOut(ParticleSystem ps)
        {
            var color = ps.colorOverLifetime;
            color.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.8f, 0.4f), new GradientAlphaKey(0f, 1f) });
            color.color = g;
        }

        /// <summary>
        /// Dust and smoke thrown out where a ball smashed into wood or canvas: <paramref name="count"/> puffs
        /// around <paramref name="at"/>, blown out along <paramref name="dir"/>; <paramref name="powder"/> 0 = brown wood dust, 1 = white.
        /// <paramref name="carrier"/> is the velocity of the ship that was hit (the dust starts moving with it).
        /// </summary>
        public void Dust(Vector3 at, Vector3 dir, Vector3 carrier, float size, int count, float powder = 0f)
        {
            if (SailingGame.Core.Looks.Off) return;
            float now = Time.time;
            for (int i = 0; i < count; i++)
            {
                float t = (i + Random.value) / Mathf.Max(count, 1);
                Vector3 axis = (dir + Random.insideUnitSphere * 0.6f).normalized;
                pendingPuffs.Add(new Puff
                {
                    shotTime = now,
                    time = now + t * 0.06f,
                    position = at + axis * Mathf.Lerp(0.2f, 1.6f, t) * size,
                    shipVelocity = carrier,
                    velocity = axis * Mathf.Lerp(6f, 2f, t) + Vector3.up * 0.5f,
                    size = size * Random.Range(0.7f, 1.3f) / Mathf.Max(puffFill, 0.05f),
                    lifetime = Random.Range(lifetime.x, lifetime.y) * 0.8f,
                    heat = 0f,
                    powder = powder,
                    opacity = 1f,
                });
            }
        }

        /// <summary>
        /// A ball smashing into timber: a short hot flash (iron on oak, the burning wad that came with it) and a spray
        /// of sparks off the hole. Not realistic in strength, but it is what makes each hit of a broadside readable.
        /// </summary>
        public void Impact(Vector3 at, Vector3 outward, Vector3 carrier, float scale, int sparkCount)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            var ep = new ParticleSystem.EmitParams { rotation = 0f };
            if (flash != null)
            {
                ep.position = at + outward * 0.4f;
                ep.velocity = carrier + outward * 2f;
                ep.startSize = flashSize * 0.75f * scale * Random.Range(0.8f, 1.2f);
                ep.startLifetime = Random.Range(0.07f, 0.12f);
                ep.startColor = Color.white;
                flash.Emit(ep, 1);
            }
            if (sparks != null)
            {
                for (int i = 0; i < sparkCount; i++)
                {
                    ep.position = at + outward * 0.15f;
                    ep.velocity = carrier + (outward + Random.insideUnitSphere * 0.9f + Vector3.up * 0.3f).normalized * Random.Range(6f, 22f);
                    ep.startSize = Random.Range(0.04f, 0.08f);
                    ep.startLifetime = Random.Range(0.25f, 0.7f);
                    ep.startColor = Color.white;
                    sparks.Emit(ep, 1);
                }
            }
        }

        /// <summary>A gun fired: muzzle position, bore direction, the ship's velocity at the muzzle, muzzle radius.</summary>
        public void Shot(Vector3 muzzle, Vector3 dir, Vector3 shipVelocity, float muzzleRadius, ShipHull hull)
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            using var _ = PerfTimer.Measure("GunSmoke");
            var ep = new ParticleSystem.EmitParams();
            float bore = Mathf.Clamp(muzzleRadius / 0.15f, 0.5f, 2f);   // bigger guns, bigger blast

            float scale = Mathf.Sqrt(bore);
            EmitShotSmoke(muzzle, dir, shipVelocity, muzzleRadius, hull, bore, scale);
            EmitShotFlash(muzzle, dir, shipVelocity, bore, ep);
        }

        void EmitShotSmoke(Vector3 muzzle, Vector3 dir, Vector3 shipVelocity, float muzzleRadius, ShipHull hull, float bore, float scale)
        {
            if (jetSmoke != null)
            {
                float heavy = Mathf.InverseLerp(0.15f, 0.20f, muzzleRadius);
                float headDistance = Random.Range(6f + heavy, 9f + heavy);
                float reach = headDistance / JetHeadAlong;
                float reachScale = reach / Mathf.Max(jetLength * scale, 0.01f);
                QueueJet(muzzle, dir, shipVelocity, scale, reach, hull);
                if (powderSmoke?.Ready == true)
                    powderSmoke.Shot(muzzle, dir, shipVelocity, scale, reach,
                                    blastFrontSpeed * SingleJetSpreadScale, hull, closeView: true,
                                    axialScale: reachScale / SingleJetSpreadScale);
            }
            else if (powderSmoke != null && powderSmoke.Ready)
            {
                powderSmoke.Shot(muzzle, dir, shipVelocity, scale, jetLength * scale, blastFrontSpeed, hull, closeView: false);
            }
            else if (smoke != null)
            {
                // A jet along the bore (like the reference photo): narrow at the muzzle, a big billowing head at the far end.
                // Each puff is placed at its spot in the jet when the blast front gets there (so the jet shoots out of the
                // muzzle in a tenth of a second), then drifts on slowly while the air stops it and the wind takes over.
                float reach = jetLength * Mathf.Sqrt(bore);
                for (int i = 0; i < puffsPerShot; i++)
                {
                    float t = (i + Random.Range(0.15f, 0.85f)) / puffsPerShot;
                    float dist = Mathf.Lerp(0.5f, reach, Mathf.Pow(t, 0.9f));
                    float width = Mathf.Lerp(jetWidth.x, jetWidth.y, t * t * (3f - 2f * t)) * Mathf.Sqrt(bore) * Random.Range(0.85f, 1.15f);
                    // The jet fans out a little; the head rolls over and spreads more
                    Vector3 side = Random.insideUnitSphere * Mathf.Lerp(0.03f, 0.1f, t);
                    Vector3 axis = (dir + side).normalized;
                    pendingPuffs.Add(new Puff
                    {
                        shotTime = Time.time,
                        time = Time.time + dist / Mathf.Max(blastFrontSpeed, 1f),
                        position = muzzle + axis * dist + Vector3.up * Random.Range(-0.1f, 0.3f) * width,
                        shipVelocity = shipVelocity,
                        velocity = axis * Mathf.Lerp(puffDrift.x, puffDrift.y, t),
                        size = width / Mathf.Max(puffFill, 0.05f) * smokeScale,
                        lifetime = (jetTime + Random.Range(lifetime.x, lifetime.y)) * smokeLifetimeScale,
                        heat = Mathf.Clamp01(1f - t * 1.7f),   // the first part of the jet is still burning
                        powder = 1f,
                        opacity = 1f,
                    });
                }
            }
        }

        void EmitShotFlash(Vector3 muzzle, Vector3 dir, Vector3 shipVelocity, float bore, ParticleSystem.EmitParams ep)
        {
            ep.rotation = 0f;
            if (flash != null)
            {
                for (int i = 0; i < 3; i++)
                {
                    ep.position = muzzle + dir * Random.Range(0.3f, 1.5f) * bore;
                    ep.velocity = shipVelocity + dir * Random.Range(2f, 6f);
                    ep.startSize = flashSize * Random.Range(0.7f, 1.2f) * bore;
                    ep.startLifetime = Random.Range(0.08f, 0.15f);
                    ep.startColor = Color.white;
                    flash.Emit(ep, 1);
                }
            }
            if (flame != null)
            {
                for (int i = 0; i < 3; i++)
                {
                    // A stretched billboard centred on its position, length = speed × velocityScale (0.15)
                    float len = flameLength * bore * Random.Range(0.8f, 1.15f);
                    Vector3 fdir = (dir + Random.insideUnitSphere * 0.08f).normalized;
                    ep.position = muzzle + fdir * (len * 0.5f);
                    ep.velocity = shipVelocity + fdir * (len / 0.15f);
                    ep.startSize = flashSize * 0.55f * bore;
                    ep.startLifetime = Random.Range(0.08f, 0.13f);
                    ep.startColor = Color.white;
                    flame.Emit(ep, 1);
                }
                // Fire glowing inside the first metres of the smoke
                for (int i = 0; i < firePuffsPerShot; i++)
                {
                    float t = (i + Random.value) / Mathf.Max(firePuffsPerShot, 1);
                    ep.position = muzzle + dir * Mathf.Lerp(0.5f, 3.8f, t) * bore + Random.insideUnitSphere * 0.25f;
                    ep.velocity = shipVelocity + dir * Random.Range(1f, 4f);
                    ep.startSize = Mathf.Lerp(0.9f, 1.9f, t) * bore;
                    ep.startLifetime = Random.Range(0.16f, 0.3f);
                    ep.startColor = new Color(1f, 1f, 1f, Mathf.Lerp(0.85f, 0.45f, t));
                    flame.Emit(ep, 1);
                }
            }
            if (sparks != null)
            {
                for (int i = 0; i < sparksPerShot; i++)
                {
                    ep.position = muzzle + dir * 0.3f;
                    ep.velocity = shipVelocity + (dir + Random.insideUnitSphere * 0.5f).normalized * Random.Range(10f, 35f);
                    ep.startSize = Random.Range(0.04f, 0.09f);
                    ep.startLifetime = Random.Range(0.3f, 0.9f);
                    ep.startColor = Color.white;
                    sparks.Emit(ep, 1);
                }
            }
            if (lights.Count > 0)
            {
                var b = lights[nextLight];
                nextLight = (nextLight + 1) % lights.Count;
                b.light.transform.position = muzzle + dir * 1.5f;
                b.start = Time.time;
                b.toward = dir;
                b.light.enabled = true;
            }
        }

        void QueueJet(Vector3 muzzle, Vector3 axis, Vector3 carrier, float scale, float reach, ShipHull hull)
        {
            float now = Time.time;
            lastJetTime = now;
            Vector3 reference = Mathf.Abs(axis.y) < 0.95f ? Vector3.up : Vector3.forward;
            Vector3 side = Vector3.Cross(reference, axis).normalized * (Random.value < 0.5f ? -1f : 1f);
            Vector3 up = Vector3.ProjectOnPlane(Vector3.up, axis).normalized;
            float frontTime = jetLength * scale / Mathf.Max(blastFrontSpeed, 1f);
            int mirrorGroup = powderSmoke?.SpriteMirrorGroupId(hull, muzzle, axis) ?? 0;
            bool distanceLod = (Optimization & SmokeOptimization.DistanceLod) != 0;
            Camera view = distanceLod ? Camera.main : null;
            // Reserve room for a jet aimed toward the camera before dropping its detail layers at emission.
            float emissionCutoff = DistantLodEnd + 10f * scale;
            bool onlyDistantLayers = view != null
                && (muzzle - view.transform.position).sqrMagnitude >= emissionCutoff * emissionCutoff;
            if (LowDetail)
            {
                Layer(0.15f, 0.38f, 0.85f, 0.46f, Vector3.zero);
                Layer(0.54f, 0.92f, 0.96f, 1.02f, side * 0.14f - up * 0.10f, distantLayer: true);
                Layer(JetHeadAlong, 0.68f, 0.91f, 0.72f, -side * 0.22f + up * 0.20f);
                return;
            }
            // Short pockets thin between the layers that keep the main cloud growing.
            Layer(0.04f, 0.20f, 0.69f, 0.45f, Vector3.zero);
            Layer(0.085f, 0.25f, 0.77f, 0.58f, -up * 0.03f, shared: true);
            Layer(0.14f, 0.29f, 0.80f, 0.46f, up * 0.04f, highOnly: true);
            Layer(0.19f, 0.33f, 0.82f, 0.73f, -up * 0.04f);
            Layer(0.235f, 0.36f, 0.81f, 0.49f, up * 0.07f, shared: true);
            Layer(0.28f, 0.39f, 0.81f, 0.64f, up * 0.09f, highOnly: true);
            Layer(0.35f, 0.44f, 0.80f, 0.54f, -side * 0.08f - up * 0.05f, shared: true);
            Layer(0.44f, 0.52f, 0.80f, 0.82f, side * 0.10f);
            Layer(0.53f, 0.60f, 0.82f, 0.60f, -side * 0.13f - up * 0.12f, shared: true);
            Layer(0.62f, 0.71f, 0.87f, 0.92f, -up * 0.14f);
            Layer(0.71f, 0.87f, 0.95f, 1.02f, up * 0.22f, distantLayer: true);
            Layer(0.81f, 0.71f, 0.82f, 0.79f, side * 0.37f - up * 0.12f, highOnly: true);
            Layer(JetHeadAlong, 0.49f, 0.68f, 0.66f, -side * 0.30f + up * 0.25f, distantLayer: true);

            void Layer(float along, float width, float opacity, float life, Vector3 offset,
                bool shared = false, bool distantLayer = false, bool highOnly = false)
            {
                float distance = along * reach;
                float rollRange = Mathf.Lerp(38f, 65f, along);
                float variation = life * Random.Range(0.90f, 1.10f);
                float rotation = Random.Range(-rollRange, rollRange);
                // These short layers sit between wider neighbours; keep the main folds and rolling head.
                if ((shared && (Optimization & SmokeOptimization.FewerLayers) != 0) || (onlyDistantLayers && !distantLayer)
                    || (MediumDetail && highOnly)) return;
                pendingPuffs.Add(new Puff
                {
                    shotTime = now,
                    time = now + along * frontTime,
                    position = muzzle + axis * distance + offset * scale,
                    shipVelocity = carrier,
                    velocity = axis * Mathf.Lerp(1.25f, 4.2f, along) + offset * 0.57f,
                    size = width * jetWidth.y * scale / Mathf.Max(puffFill, 0.05f) * smokeScale,
                    lifetime = Mathf.Lerp(lifetime.x, lifetime.y, along) * smokeLifetimeScale * JetLifetimeScale
                        * variation,
                    heat = 1f - Mathf.SmoothStep(0f, 1f, along / 0.55f),
                    powder = 1f,
                    opacity = opacity,
                    rotation = rotation,
                    jet = true,
                    upperLayer = Vector3.Dot(offset, up) >= 0f,
                    distantLayer = distantLayer,
                    mirrorGroup = mirrorGroup,
                });
            }
        }

        void Update()
        {
            if (SailingGame.Core.Looks.Off) return;   // the arena: looks only (M20.2)
            var wind = WindSystem.Instance;
            Vector3 windVelocity = wind != null ? wind.Velocity * windScale : Vector3.zero;
            Vector3 horizontalWind = new Vector3(windVelocity.x, 0f, windVelocity.z);
            float seaLevel = OceanFFT.Instance != null ? OceanFFT.Instance.SeaLevel : 0f;
            Shader.SetGlobalFloat(SeaLevelId, OceanFFT.Instance != null ? seaLevel : -10000f);
            Vector3 extraWind = jetSmoke != null && (jetSmoke.particleCount > 0 || pendingPuffs.Count > 0)
                ? UpperWindExtra(horizontalWind) : Vector3.zero;
            powderSmoke?.Advance(horizontalWind, extraWind, seaLevel, Time.deltaTime);
            if (jetSmoke != null)
            {
                // Move the air once for the whole system. Particle drag only damps motion relative to that air.
                if (jetSmoke.particleCount == 0) jetSmoke.transform.localPosition = Vector3.zero;
                else jetSmoke.transform.position += horizontalWind * Time.deltaTime;
                jetWindShear.LocalSeaLevel = seaLevel - jetSmoke.transform.position.y;
                jetWindShear.ExtraWind = jetSmoke.transform.InverseTransformVector(extraWind);
                jetWindShear.SurfaceWind = jetSmoke.transform.InverseTransformVector(horizontalWind);
                jetWindShear.Up = jetSmoke.transform.InverseTransformVector(Vector3.up);
                if (jetSmoke.particleCount > 0 || pendingPuffs.Count > 0) jetWindShear.ReadHulls();
            }
            if (pendingPuffs.Count > 0)
            {
                float now = Time.time;
                var ep = new ParticleSystem.EmitParams();
                for (int i = pendingPuffs.Count - 1; i >= 0; i--)
                {
                    var p = pendingPuffs[i];
                    if (p.time > now) continue;
                    // The muzzle moved with the ship since the shot: so did the blast
                    ep.position = p.position + p.shipVelocity * (now - p.shotTime);
                    ep.velocity = p.velocity + p.shipVelocity * 0.3f;
                    ep.startSize = p.size;
                    ep.startLifetime = p.lifetime;
                    ep.rotation = p.jet ? p.rotation : Random.Range(0f, 360f);
                    ep.angularVelocity = p.jet ? 0f : Random.Range(-12f, 12f);
                    // The blue channel keeps the roll direction on either side of 0.5; interior codes mark the detail layers.
                    float rollAndLod = p.upperLayer || !p.jet ? 1f : 0f;
                    if (p.jet && !p.distantLayer) rollAndLod = (rollAndLod + 1f) / 3f;
                    ep.startColor = new Color(p.heat, p.powder, rollAndLod, p.opacity);
                    var target = p.jet ? jetSmoke : smoke;
                    if (p.jet && target != null)
                    {
                        float height = GunSmokeWindShear.HeightFraction(ep.position.y - seaLevel);
                        ep.position = target.transform.InverseTransformPoint(ep.position);
                        ep.velocity = target.transform.InverseTransformVector(ep.velocity - horizontalWind - extraWind * height);
                    }
                    if (target != null)
                    {
                        var emission = ep;
                        // Keep the group in the seed's upper bits and vary the rest for the flipbook and roll.
                        if (p.mirrorGroup != 0)
                            emission.randomSeed = ((uint)p.mirrorGroup << 16) | (unchecked(++mirrorSequence * 0x9E3779B9u) & 0xFFFFu);
                        target.Emit(emission, 1);
                    }
                    pendingPuffs.RemoveAt(i);
                }
            }
            Vector3 w = windVelocity * airDrag;
            if (smoke != null)
            {
                smokeWind.x = w.x;
                smokeWind.y = 0f;
                smokeWind.z = w.z;
            }
            PerfTimer.SetValue("smoke", (smoke != null ? smoke.particleCount : 0) + (jetSmoke != null ? jetSmoke.particleCount : 0));
            // #250: the smoke's mirror in the water is its clouds as wholes (each one's middle and spread, from every live jet
            // particle: 0.3 ms with 4000 of them). Worked out 50 times a second, not every frame: a cloud drifts a few
            // centimetres in that time. At once when a setting changes; -smokeMirrorEveryFrame: as before
            int mirrorKey = SmokeMirror * 4 + ((Optimization & SmokeOptimization.LocalReflection) != 0 ? 2 : 0) + ((Optimization & SmokeOptimization.DistanceLod) != 0 ? 1 : 0);
            if (MirrorEveryFrame || mirrorKey != mirrorKeyWas || Time.unscaledTime - mirrorAt >= 0.02f)
            {
                mirrorAt = Time.unscaledTime;
                mirrorKeyWas = mirrorKey;
                using (PerfTimer.Measure("Smoke.Mirror")) powderSmoke?.PublishMirror(jetSmoke, seaLevel,
                    SmokeMirror != GameSettings.SmokeMirrorOff,
                    (Optimization & SmokeOptimization.LocalReflection) != 0,
                    (Optimization & SmokeOptimization.DistanceLod) != 0);
            }
            foreach (var b in lights)
            {
                if (!b.light.enabled) continue;
                float u = (Time.time - b.start) / Mathf.Max(lightTime, 0.01f);
                if (u >= 1f) { b.light.enabled = false; continue; }
                b.light.intensity = lightIntensity * (1f - u) * (1f - u) * Random.Range(0.8f, 1f);
                AddPowderLight(b.light, 0.20f);
                SailingGame.Weather.NightGlow.Add(b.light, 1.5f, 50f, 1f, b.toward);   // sails, sea and smoke at night (M17.16)
            }
        }

        static readonly bool MirrorEveryFrame = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-smokeMirrorEveryFrame") >= 0;
        float mirrorAt = -1f;
        int mirrorKeyWas = -1;

        static Vector3 UpperWindExtra(Vector3 surfaceWind)
        {
            float surfaceSpeed = surfaceWind.magnitude;
            if (surfaceSpeed < 0.001f) return Vector3.zero;
            float fastest = 0f;
            foreach (var ship in ShipTeam.All)
            {
                if (ship != null && ship.TryGetComponent<ShipHelmControl>(out var helm) && helm.polar != null)
                    fastest = Mathf.Max(fastest, helm.polar.maxSpeed * helm.polar.gameSpeedMultiplier * helm.ClassSpeed);
            }
            return surfaceWind * (Mathf.Max(0f, 1.5f * fastest - surfaceSpeed) / surfaceSpeed);
        }

        public void AddPowderLight(Light light, float strength)
        {
            powderSmoke?.AddLight(light, strength);
        }

        static readonly List<ParticleSystemVertexStream> DefaultStreams = new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV,
            ParticleSystemVertexStream.StableRandomX,
            ParticleSystemVertexStream.AgePercent,
        };

        // GunSmoke shader: TEXCOORD0 = uv (xy) + next frame uv (zw), TEXCOORD1 = blend, random, age
        static readonly List<ParticleSystemVertexStream> SmokeStreams = new List<ParticleSystemVertexStream>
        {
            ParticleSystemVertexStream.Position,
            ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV,
            ParticleSystemVertexStream.UV2,
            ParticleSystemVertexStream.AnimBlend,
            ParticleSystemVertexStream.StableRandomX,
            ParticleSystemVertexStream.AgePercent,
        };

        /// <summary>#250: the jets as GPU-instanced quads (-jetBillboards: as billboards, as before, to compare). A jet particle is then 64 bytes of
        /// instance data instead of four 60-byte vertices: the frame's particle vertices stay under the size past which
        /// the driver makes a new video-memory resource every frame (about 1 ms of the main thread).</summary>
        static readonly bool JetsInstanced = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-jetBillboards") < 0;
        static Mesh jetQuad;

        static void InstanceJets(ParticleSystemRenderer renderer, Material material)
        {
            if (jetQuad == null)
            {
                jetQuad = new Mesh { name = "Jet Quad" };
                jetQuad.SetVertices(new List<Vector3> { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) });
                jetQuad.SetUVs(0, new List<Vector2> { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) });
                jetQuad.SetTriangles(new[] { 0, 2, 1, 2, 3, 1 }, 0);
                jetQuad.RecalculateBounds();
            }
            material.enableInstancing = true;
            renderer.renderMode = ParticleSystemRenderMode.Mesh;
            renderer.mesh = jetQuad;
            renderer.alignment = ParticleSystemRenderSpace.View;
            renderer.enableGPUInstancing = true;
            // the instance: transform, then these in order (GunSmoke.shader, SmokeInstanceData)
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position,
                ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV,
                ParticleSystemVertexStream.AnimFrame,
                ParticleSystemVertexStream.StableRandomX,
                ParticleSystemVertexStream.AgePercent,
            });
            Debug.Log("[GunSmoke] the jets are drawn as GPU-instanced quads");
        }

        ParticleSystem CreateSystem(string systemName, int maxParticles, Material material, bool stretched, ParticleSystemSortMode sort,
                                    List<ParticleSystemVertexStream> streams = null)
        {
            if (material == null) return null;
            var go = new GameObject(systemName);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = maxParticles;
            main.gravityModifier = 0f;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.enabled = false;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            if (stretched)
            {
                renderer.renderMode = ParticleSystemRenderMode.Stretch;
                renderer.velocityScale = 0.025f;
                renderer.lengthScale = 1f;
            }
            else
            {
                renderer.renderMode = ParticleSystemRenderMode.Billboard;
            }
            renderer.sortMode = sort;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.SetActiveVertexStreams(streams ?? DefaultStreams);
            ps.Play();
            return ps;
        }
    }
}
