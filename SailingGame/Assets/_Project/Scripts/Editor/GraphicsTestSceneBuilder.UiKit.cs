using System.IO;
using SailingGame.Ocean;
using SailingGame.UI.Toolkit;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailingGame.EditorTools
{
    public static partial class GraphicsTestSceneBuilder
    {
        [MenuItem("SailingGame/Open UI Kit Scene")]
        static void OpenUiKitScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EnsureWorldScene();
            HudPanelBuilder.Ensure();
            BuildUiKitScene();
            EditorSceneManager.OpenScene(UiKitGallery.ScenePath);
        }

        internal static void BuildUiKitScene()
        {
            var existing = SceneManager.GetSceneByPath(UiKitGallery.ScenePath);
            if (existing.IsValid() && existing.isLoaded)
            {
                if (existing.isDirty) throw new IOException("Save or close the UI kit scene before regenerating it.");
                EditorSceneManager.CloseScene(existing, true);
            }
            var scene = NewBuildScene(out var previous);
            try
            {
                var cameraObject = new GameObject("Preview Camera") { tag = "MainCamera" };
                cameraObject.transform.SetPositionAndRotation(new Vector3(0f, 9f, 0f), Quaternion.Euler(26f, 0f, 0f));
                var camera = cameraObject.AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.farClipPlane = 1500f;

                var light = new GameObject("Sun").AddComponent<Light>();
                light.type = LightType.Directional;
                light.transform.rotation = Quaternion.Euler(30f, 160f, 0f);
                RenderSettings.sun = light;

                var ocean = new GameObject("Preview Ocean");
                var fft = ocean.AddComponent<OceanFFT>();
                fft.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(OceanComputePath);
                fft.heightScale = 0.85f;
                fft.windSpeed = WindSpeed;
                ocean.AddComponent<OceanSurface>().targetCamera = camera;
                ocean.GetComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(OceanMaterialPath);

                var gallery = new GameObject("UI Kit Gallery").AddComponent<UiKitGallery>();
                gallery.previewCamera = camera;
                gallery.glassBlurShader = Resources.Load<Shader>("UiKitGlassBlur");
                if (gallery.glassBlurShader == null) throw new IOException("Could not load the UI kit glass blur shader.");
                GeneratedAssets.EnsureFolder("Assets/_Project/Scenes/Generated");
                if (!EditorSceneManager.SaveScene(scene, UiKitGallery.ScenePath))
                    throw new IOException($"Could not save {UiKitGallery.ScenePath}");
            }
            finally
            {
                CloseBuildScene(scene, previous);
            }
        }
    }
}
