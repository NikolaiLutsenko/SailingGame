using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.UI.Toolkit
{
    /// <summary>Captures the main camera before the UI so a glass panel can sample its backdrop.</summary>
    internal sealed class UiKitGlassBackdrop
    {
        const string ShaderResource = "UiKitGlassBlur";
        internal const int Downsample = 4;
        internal const float MaxRadius = 16f;
        const float BlendRadius = 2.7f;
        static readonly int Gaussian = Shader.PropertyToID("_Gaussian");
        static readonly int Offsets = Shader.PropertyToID("_Offsets");

        readonly HashSet<Func<bool>> windows = new();
        BlurPass pass;
        bool shaderMissing;
        float radius = UiTheme.GlassBlurRadius;

        internal static UiKitGlassBackdrop Active { get; private set; }
        internal float? VisibleRadius => IsVisible() ? radius : null;
        internal RenderTexture Texture => pass?.CurrentTexture;
        internal float Opacity => Blend(radius);

        internal float Radius
        {
            set
            {
                radius = Mathf.Clamp(value, 0f, MaxRadius);
                if (pass != null) SetKernel(pass.Material, radius);
            }
        }

        UiKitGlassBackdrop()
        {
            RenderPipelineManager.beginCameraRendering += QueueBlur;
        }

        internal static void Register(Func<bool> window)
        {
            Active ??= new UiKitGlassBackdrop();
            Active.windows.Add(window);
        }

        internal static void Unregister(Func<bool> window)
        {
            var backdrop = Active;
            if (backdrop == null || !backdrop.windows.Remove(window) || backdrop.windows.Count > 0) return;
            RenderPipelineManager.beginCameraRendering -= backdrop.QueueBlur;
            backdrop.pass?.Dispose();
            Active = null;
        }

        bool IsVisible()
        {
            foreach (var window in windows)
                if (window()) return true;
            return false;
        }

        internal static float Blend(float radius) => Mathf.Min(1f, radius / BlendRadius);

        internal static void SetKernel(Material material, float radius)
        {
            // A Gaussian over the downsampled pixels. Bilinear taps combine neighbours 1+2 and 3+4.
            float sigma = Mathf.Max(0.25f, radius / (2f * Downsample));
            float exponent = -0.5f / (sigma * sigma);
            float w1 = Mathf.Exp(exponent), w2 = Mathf.Exp(4f * exponent);
            float w3 = Mathf.Exp(9f * exponent), w4 = Mathf.Exp(16f * exponent);
            float near = w1 + w2, far = w3 + w4;
            float sum = 1f + 2f * (near + far);
            material.SetVector(Gaussian, new Vector4(1f / sum, near / sum, far / sum, 0f));
            material.SetVector(Offsets, new Vector4(1f + w2 / near, far > 0f ? 3f + w4 / far : 3f, 0f, 0f));
        }

        void QueueBlur(ScriptableRenderContext context, Camera camera)
        {
            if (shaderMissing || radius <= 0f || !IsVisible() || camera != Camera.main ||
                !camera.TryGetComponent<UniversalAdditionalCameraData>(out var cameraData)) return;
            if (pass == null)
            {
                var shader = Resources.Load<Shader>(ShaderResource);
                if (shader == null || !shader.isSupported)
                {
                    shaderMissing = true;
                    Debug.LogWarning("[UI kit] Glass blur is unavailable.");
                    return;
                }

                pass = new BlurPass(shader);
                SetKernel(pass.Material, radius);
            }

            cameraData.scriptableRenderer?.EnqueuePass(pass);
        }

        sealed class BlurPass : ScriptableRenderPass, IDisposable
        {
            sealed class BlitData
            {
                public TextureHandle source, destination;
                public Material material;
                public int shaderPass;
            }

            RTHandle blurred;
            int capturedFrame = -1;
            internal Material Material { get; }
            internal RenderTexture CurrentTexture => capturedFrame == Time.frameCount ? blurred?.rt : null;

            internal BlurPass(Shader shader)
            {
                Material = CoreUtils.CreateEngineMaterial(shader);
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
                requiresIntermediateTexture = true;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                if (resources.isActiveTargetBackBuffer) return;

                var camera = frameData.Get<UniversalCameraData>().camera;
                var descriptor = new RenderTextureDescriptor(Mathf.Max(1, camera.pixelWidth / Downsample),
                    Mathf.Max(1, camera.pixelHeight / Downsample), RenderTextureFormat.ARGB32, 0);
                RenderingUtils.ReAllocateHandleIfNeeded(ref blurred, descriptor, FilterMode.Bilinear,
                    TextureWrapMode.Clamp, name: "UI kit glass");
                var result = graph.ImportTexture(blurred);
                var scratch = graph.CreateTexture(result, "UI kit glass intermediate");
                Blit(graph, resources.activeColorTexture, result, 0, "UI Glass Downsample");
                Blit(graph, result, scratch, 1, "UI Glass Horizontal");
                Blit(graph, scratch, result, 2, "UI Glass Vertical");
                capturedFrame = Time.frameCount;
            }

            void Blit(RenderGraph graph, TextureHandle source, TextureHandle destination, int shaderPass, string name)
            {
                using var builder = graph.AddRasterRenderPass<BlitData>(name, out var data);
                data.source = source;
                data.destination = destination;
                data.material = Material;
                data.shaderPass = shaderPass;
                builder.UseTexture(source);
                builder.SetRenderAttachment(destination, 0, AccessFlags.WriteAll);
                builder.SetRenderFunc(static (BlitData d, RasterGraphContext context) =>
                {
                    RTHandle input = d.source;
                    Vector2 scale = input.useScaling ? input.rtHandleProperties.rtHandleScale : Vector4.one;
                    bool flip = context.GetTextureUVOrigin(d.source) != context.GetTextureUVOrigin(d.destination);
                    var scaleBias = new Vector4(scale.x, flip ? -scale.y : scale.y, 0f, flip ? scale.y : 0f);
                    Blitter.BlitTexture(context.cmd, input, scaleBias, d.material, d.shaderPass);
                });
            }

            public void Dispose()
            {
                blurred?.Release();
                CoreUtils.Destroy(Material);
            }
        }
    }
}
