using System.IO;
using SailingGame.Ocean;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Menu: SailingGame → Create Graphics Test Scene.
    /// Builds the Stage 0 test scene from scratch: sun, sky, light fog, ocean, ship, camera.
    /// </summary>
    public static class GraphicsTestSceneBuilder
    {
        const string ScenePath = "Assets/_Project/Scenes/GraphicsTest.unity";
        const string OceanMaterialPath = "Assets/_Project/Materials/Ocean.mat";
        const string ShipPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf";
        const string OceanComputePath = "Assets/_Project/Shaders/OceanFFT.compute";
        const float ShipWaterlineOffset = -1.5f;

        [MenuItem("SailingGame/Create Graphics Test Scene")]
        public static void Create()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (File.Exists(ScenePath) &&
                !EditorUtility.DisplayDialog("Graphics Test Scene",
                    "Scene already exists. Recreate it from scratch?", "Recreate", "Cancel"))
                return;

            var shader = Shader.Find("SailingGame/Ocean");
            if (shader == null)
            {
                EditorUtility.DisplayDialog("Graphics Test Scene", "Shader 'SailingGame/Ocean' not found.", "OK");
                return;
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // --- Sun & environment ---
            var sunGo = new GameObject("Sun");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.3f;
            sun.color = new Color(1f, 0.95f, 0.86f);
            sun.shadows = LightShadows.Soft;
            sunGo.transform.rotation = Quaternion.Euler(28f, -35f, 0f);

            RenderSettings.sun = sun;
            RenderSettings.skybox = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Skybox.mat");
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = 0.00035f;
            RenderSettings.fogColor = new Color(0.62f, 0.72f, 0.80f);

            // --- Ocean ---
            // Always recreate the material so it picks up the shader's current defaults
            AssetDatabase.DeleteAsset(OceanMaterialPath);
            var oceanMat = new Material(shader);
            AssetDatabase.CreateAsset(oceanMat, OceanMaterialPath);

            var ocean = new GameObject("Ocean");
            var fft = ocean.AddComponent<OceanFFT>();
            fft.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(OceanComputePath);
            if (fft.compute == null) Debug.LogError($"Ocean compute shader not found at {OceanComputePath}");
            ocean.AddComponent<OceanSurface>();
            var oceanRenderer = ocean.GetComponent<MeshRenderer>();
            oceanRenderer.sharedMaterial = oceanMat;
            oceanRenderer.shadowCastingMode = ShadowCastingMode.Off;

            // --- Ship ---
            Bounds shipBounds = new Bounds(new Vector3(0f, 8f, 0f), new Vector3(20f, 40f, 55f));
            var shipAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ShipPath);
            if (shipAsset != null)
            {
                var ship = (GameObject)PrefabUtility.InstantiatePrefab(shipAsset);
                ship.name = "AleksandrFrigate";
                ship.transform.position = new Vector3(0f, ShipWaterlineOffset, 0f);
                var renderers = ship.GetComponentsInChildren<Renderer>();
                if (renderers.Length > 0)
                {
                    shipBounds = renderers[0].bounds;
                    foreach (var r in renderers) shipBounds.Encapsulate(r.bounds);
                }
            }
            else
            {
                Debug.LogWarning($"Ship model not found at {ShipPath}");
            }

            // --- Camera: high, ~45 degrees, looking at the ship ---
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 8000f;
            cam.fieldOfView = 40f;
            camGo.AddComponent<AudioListener>();
            var camData = camGo.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;
            camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;

            Vector3 target = shipBounds.center;
            float size = shipBounds.extents.magnitude;
            camGo.transform.position = target + new Vector3(-0.75f, 0.8f, -0.9f).normalized * size * 2.6f;
            camGo.transform.LookAt(target);

            EditorSceneManager.SaveScene(scene, ScenePath);
            Selection.activeGameObject = ocean;
            Debug.Log($"Graphics test scene created: {ScenePath}");
        }
    }
}
