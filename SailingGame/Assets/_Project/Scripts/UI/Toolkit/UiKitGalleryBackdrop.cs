using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    /// <summary>Composites the gallery camera and a shared low-resolution blur behind the glass samples.</summary>
    sealed class UiKitGalleryBackdrop : IDisposable
    {
        readonly Camera camera;
        readonly Camera output;
        readonly VisualElement viewport;
        readonly Image sharp;
        readonly PanelSettings backgroundSettings;
        readonly Material blurMaterial;
        readonly List<Image> windows = new List<Image>();
        RenderTexture scene, blurred, scratch;
        bool blurEnabled;
        float panelScale = 1f;
        float blurRadius = UiTheme.GlassBlurRadius;

        internal static UiKitGalleryBackdrop Active { get; private set; }
        public bool CanBlur => blurMaterial != null;
        bool ShowsBlur => blurEnabled && blurRadius > 0f;

        internal float BlurRadius
        {
            get => blurRadius;
            set
            {
                blurRadius = Mathf.Clamp(value, 0f, UiKitGlassBackdrop.MaxRadius);
                UiKitGlassBackdrop.SetKernel(blurMaterial, blurRadius);
                UpdateVisibility();
            }
        }

        public UiKitGalleryBackdrop(Camera camera, Shader blurShader, VisualElement viewport, PanelSettings foregroundSettings)
        {
            if (camera == null || blurShader == null || !blurShader.isSupported)
            {
                Debug.LogWarning("[UI kit] Glass blur is unavailable.");
                return;
            }

            this.camera = camera;
            this.viewport = viewport;
            blurMaterial = new Material(blurShader);
            UiKitGlassBackdrop.SetKernel(blurMaterial, blurRadius);

            // The sea camera renders once to a texture. A clear-only camera presents the screen and the overlay UI.
            var outputObject = new GameObject("UI Kit Output Camera");
            outputObject.transform.SetParent(camera.transform, false);
            output = outputObject.AddComponent<Camera>();
            output.depth = camera.depth + 1f;
            output.cullingMask = 0;
            output.clearFlags = CameraClearFlags.SolidColor;
            output.backgroundColor = Color.black;
            output.allowHDR = false;
            output.allowMSAA = false;

            backgroundSettings = UnityEngine.Object.Instantiate(foregroundSettings);
            backgroundSettings.name = "UI kit background";
            backgroundSettings.scale = 1f;
            backgroundSettings.sortingOrder = foregroundSettings.sortingOrder - 1f;
            var document = outputObject.AddComponent<UIDocument>();
            document.panelSettings = backgroundSettings;
            var background = document.rootVisualElement;
            background.pickingMode = PickingMode.Ignore;
            sharp = Ui.Picture(background, null);
            Resize();
            RenderPipelineManager.beginCameraRendering += RenderBlur;
            Active = this;
        }

        public void AddWindow(VisualElement container)
        {
            if (!CanBlur) return;
            var layer = Ui.Picture(parent: null, texture: blurred);
            layer.style.left = layer.style.top = layer.style.right = layer.style.bottom = 0f;
            layer.style.visibility = ShowsBlur ? Visibility.Visible : Visibility.Hidden;
            layer.style.opacity = UiKitGlassBackdrop.Blend(blurRadius);
            container.Insert(0, layer);
            layer.RegisterCallback<GeometryChangedEvent>(_ => AlignWindow(layer));
            windows.Add(layer);
        }

        public void SetBlur(bool enabled)
        {
            blurEnabled = enabled && CanBlur;
            UpdateVisibility();
        }

        void UpdateVisibility()
        {
            var visibility = ShowsBlur ? Visibility.Visible : Visibility.Hidden;
            float opacity = UiKitGlassBackdrop.Blend(blurRadius);
            foreach (var window in windows)
            {
                window.style.visibility = visibility;
                window.style.opacity = opacity;
            }
        }

        public void Update(float panelScale)
        {
            if (!CanBlur) return;
            this.panelScale = panelScale;
            Resize();
            foreach (var window in windows) AlignWindow(window);
        }

        void AlignWindow(Image window)
        {
            if (!ShowsBlur) return;
            float width = scene.width / panelScale;
            float height = scene.height / panelScale;
            var origin = viewport.worldBound.position;
            var rect = window.worldBound;
            if (rect.width <= 0f || rect.height <= 0f) return;
            var uv = new Rect((rect.xMin - origin.x) / width, 1f - (rect.yMax - origin.y) / height,
                rect.width / width, rect.height / height);
            if (window.uv != uv) window.uv = uv;
        }

        void Resize()
        {
            int width = Mathf.Max(1, Screen.width);
            int height = Mathf.Max(1, Screen.height);
            if (scene != null && scene.width == width && scene.height == height) return;

            camera.targetTexture = null;
            Release(scene);
            Release(blurred);
            Release(scratch);
            scene = MakeTexture(width, height, 24, "UI kit sea");
            blurred = MakeTexture(Mathf.Max(1, width / UiKitGlassBackdrop.Downsample),
                Mathf.Max(1, height / UiKitGlassBackdrop.Downsample), 0, "UI kit glass");
            scratch = MakeTexture(blurred.width, blurred.height, 0, "UI kit glass intermediate");
            camera.targetTexture = scene;
            sharp.image = scene;
            sharp.Place(0f, 0f, width, height);
            foreach (var window in windows) window.image = blurred;
        }

        void RenderBlur(ScriptableRenderContext context, Camera renderedCamera)
        {
            if (!ShowsBlur || renderedCamera != output) return;
            // The offscreen camera has finished; present the blur before the overlay samples it.
            var cmd = CommandBufferPool.Get("UI kit gallery glass");
            Blitter.BlitTexture(cmd, scene, blurred, blurMaterial, 0);
            Blitter.BlitTexture(cmd, blurred, scratch, blurMaterial, 1);
            Blitter.BlitTexture(cmd, scratch, blurred, blurMaterial, 2);
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }

        static RenderTexture MakeTexture(int width, int height, int depth, string name)
        {
            var texture = new RenderTexture(width, height, depth, RenderTextureFormat.ARGB32)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            texture.Create();
            return texture;
        }

        static void Release(RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            UnityEngine.Object.Destroy(texture);
        }

        public void Dispose()
        {
            if (!CanBlur) return;
            RenderPipelineManager.beginCameraRendering -= RenderBlur;
            if (Active == this) Active = null;
            if (camera != null) camera.targetTexture = null;
            Release(scene);
            Release(blurred);
            Release(scratch);
            if (output != null) UnityEngine.Object.Destroy(output.gameObject);
            UnityEngine.Object.Destroy(backgroundSettings);
            UnityEngine.Object.Destroy(blurMaterial);
        }
    }
}
