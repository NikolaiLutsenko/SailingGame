using System.IO;
using SailingGame.CameraControl;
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
    /// Builds the Stage 0 test scene from scratch: HDRI sky, sun matched to the HDRI, fog,
    /// post-processing, ocean, ship, camera. Also tunes the active URP asset (shadows, HDR).
    /// </summary>
    public static class GraphicsTestSceneBuilder
    {
        const string ScenePath = "Assets/_Project/Scenes/GraphicsTest.unity";
        const string OceanMaterialPath = "Assets/_Project/Materials/Ocean.mat";
        const string SkyMaterialPath = "Assets/_Project/Materials/Sky.mat";
        const string SkyTexturePath = "Assets/_Project/Art/Sky/Kloofendal48d_PartlyCloudy_PureSky_4k.hdr";
        const string PostProfilePath = "Assets/_Project/Settings/GraphicsTestPost.asset";
        const string ShipPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf";
        const string OceanComputePath = "Assets/_Project/Shaders/OceanFFT.compute";
        const float ShipWaterlineOffset = -1.5f;

        // Camera looks roughly toward the sun (backlit waves glow), offset by this many degrees.
        const float CameraAzimuthOffsetFromSun = 35f;

        [MenuItem("SailingGame/Create Graphics Test Scene")]
        public static void Create()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (File.Exists(ScenePath) &&
                !EditorUtility.DisplayDialog("Graphics Test Scene",
                    "Scene already exists. Recreate it from scratch?", "Recreate", "Cancel"))
                return;

            var oceanShader = Shader.Find("SailingGame/Ocean");
            if (oceanShader == null)
            {
                EditorUtility.DisplayDialog("Graphics Test Scene", "Shader 'SailingGame/Ocean' not found.", "OK");
                return;
            }

            ConfigureRenderPipeline();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // --- Sky (HDRI) ---
            var skyTex = PrepareSkyTexture();
            var sky = AnalyzeSky(skyTex);
            var skyMat = CreateSkyMaterial(skyTex);

            // --- Sun, matched to the HDRI ---
            var sunGo = new GameObject("Sun");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 2.2f;
            sun.color = sky.sunColor;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.9f;
            sunGo.transform.rotation = Quaternion.LookRotation(-sky.sunDirection);

            RenderSettings.sun = sun;
            RenderSettings.skybox = skyMat;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.defaultReflectionResolution = 512;
            RenderSettings.reflectionIntensity = 1f;

            // Haze: fog takes the colour of the sky just above the horizon
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = 0.00045f;
            RenderSettings.fogColor = sky.horizonColor;

            // --- Post-processing ---
            var volumeGo = new GameObject("Global Volume");
            var volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 1f;
            volume.sharedProfile = CreatePostProfile();

            // --- Ocean ---
            // Always recreate the material so it picks up the shader's current defaults
            AssetDatabase.DeleteAsset(OceanMaterialPath);
            var oceanMat = new Material(oceanShader);
            AssetDatabase.CreateAsset(oceanMat, OceanMaterialPath);

            var ocean = new GameObject("Ocean");
            var fft = ocean.AddComponent<OceanFFT>();
            fft.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(OceanComputePath);
            if (fft.compute == null) Debug.LogError($"Ocean compute shader not found at {OceanComputePath}");
            // Waves travel roughly away from the sun -> camera sees their backlit faces
            Vector3 sunFlat = new Vector3(sky.sunDirection.x, 0f, sky.sunDirection.z).normalized;
            fft.windDirection = Mathf.Repeat(Mathf.Atan2(-sunFlat.x, -sunFlat.z) * Mathf.Rad2Deg + 20f, 360f);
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

            // --- Camera: low cinematic angle (horizon visible), facing roughly toward the sun, orbitable in Play ---
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 8000f;
            cam.fieldOfView = 40f;
            cam.allowHDR = true;
            camGo.AddComponent<AudioListener>();
            var camData = camGo.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;
            camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            camData.antialiasingQuality = AntialiasingQuality.High;

            Vector3 lookDir = Quaternion.Euler(0f, CameraAzimuthOffsetFromSun, 0f) * sunFlat;
            var orbit = camGo.AddComponent<OrbitCamera>();
            orbit.target = GameObject.Find("AleksandrFrigate")?.transform;
            orbit.targetOffset = new Vector3(0f, shipBounds.center.y - ShipWaterlineOffset - 4f, 0f);
            orbit.yaw = Mathf.Atan2(lookDir.x, lookDir.z) * Mathf.Rad2Deg;
            orbit.pitch = 11f;
            orbit.distance = shipBounds.extents.magnitude * 2.2f;
            orbit.SnapToConfigured();

            DynamicGI.UpdateEnvironment();
            EditorSceneManager.SaveScene(scene, ScenePath);
            Selection.activeGameObject = ocean;
            Debug.Log($"Graphics test scene created: {ScenePath}. Sun elevation {sky.sunElevation:F1}°, " +
                      $"sun color {sky.sunColor}, horizon {sky.horizonColor}");
        }

        // ------------------------------------------------------------------ URP asset

        static void ConfigureRenderPipeline()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null)
            {
                Debug.LogWarning("Active render pipeline is not URP; skipping URP settings.");
                return;
            }

            var so = new SerializedObject(urp);
            void SetFloat(string name, float v) { var p = so.FindProperty(name); if (p != null) p.floatValue = v; else Debug.LogWarning($"URP field {name} not found"); }
            void SetInt(string name, int v) { var p = so.FindProperty(name); if (p != null) p.intValue = v; else Debug.LogWarning($"URP field {name} not found"); }

            SetFloat("m_ShadowDistance", 400f);
            SetInt("m_ShadowCascadeCount", 4);
            SetInt("m_MainLightShadowmapResolution", 4096);
            SetInt("m_HDRColorBufferPrecision", 1);  // 64-bit
            SetInt("m_ColorGradingMode", 1);         // HDR
            SetInt("m_ColorGradingLutSize", 64);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urp);
            AssetDatabase.SaveAssetIfDirty(urp);
            Debug.Log($"URP asset '{urp.name}' configured: shadows 400 m @ 4096, HDR 64-bit, HDR grading.");
        }

        // ------------------------------------------------------------------ sky

        static Texture2D PrepareSkyTexture()
        {
            var importer = AssetImporter.GetAtPath(SkyTexturePath) as TextureImporter;
            if (importer == null)
            {
                Debug.LogError($"Sky HDRI not found at {SkyTexturePath}");
                return null;
            }

            bool changed = importer.textureShape != TextureImporterShape.Texture2D
                           || importer.mipmapEnabled
                           || importer.maxTextureSize != 4096
                           || importer.wrapModeU != TextureWrapMode.Repeat
                           || importer.wrapModeV != TextureWrapMode.Clamp;
            if (changed)
            {
                importer.textureShape = TextureImporterShape.Texture2D;
                importer.mipmapEnabled = false; // lat-long panorama: mips create a seam
                importer.maxTextureSize = 4096;
                importer.wrapModeU = TextureWrapMode.Repeat;
                importer.wrapModeV = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(SkyTexturePath);
        }

        static Material CreateSkyMaterial(Texture2D tex)
        {
            AssetDatabase.DeleteAsset(SkyMaterialPath);
            var mat = new Material(Shader.Find("Skybox/Panoramic"));
            mat.SetTexture("_MainTex", tex);
            mat.SetFloat("_Mapping", 1f);   // Latitude Longitude
            mat.SetFloat("_ImageType", 0f); // 360
            mat.SetFloat("_Exposure", 1f);
            mat.SetFloat("_Rotation", 0f);
            mat.DisableKeyword("_MAPPING_6_FRAMES_LAYOUT");
            mat.EnableKeyword("_MAPPING_LATITUDE_LONGITUDE_LAYOUT");
            AssetDatabase.CreateAsset(mat, SkyMaterialPath);
            return mat;
        }

        struct SkyInfo
        {
            public Vector3 sunDirection; // direction toward the sun
            public float sunElevation;
            public Color sunColor;
            public Color horizonColor;
        }

        /// <summary>
        /// Finds the sun (brightest texel) and the horizon colour on the GPU-downsampled panorama.
        /// Mapping matches Unity's Skybox/Panoramic: u = 0.5 - atan2(z, x) / 2π, v = 1 - acos(y) / π.
        /// </summary>
        static SkyInfo AnalyzeSky(Texture2D tex)
        {
            var info = new SkyInfo
            {
                sunDirection = Quaternion.Euler(-30f, 145f, 0f) * Vector3.forward,
                sunElevation = 30f,
                sunColor = new Color(1f, 0.95f, 0.86f),
                horizonColor = new Color(0.65f, 0.75f, 0.85f),
            };
            if (tex == null) return info;

            const int w = 2048, h = 1024;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var read = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            read.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            read.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);

            Color[] px = read.GetPixels();
            Object.DestroyImmediate(read);

            float best = -1f;
            int bestIndex = 0;
            Vector3 horizon = Vector3.zero;
            int horizonCount = 0;
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;
                float latitudeDeg = 90f - (1f - v) * 180f;
                for (int x = 0; x < w; x++)
                {
                    Color c = px[y * w + x];
                    float lum = 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
                    if (lum > best) { best = lum; bestIndex = y * w + x; }
                    if (latitudeDeg > 0.5f && latitudeDeg < 5f)
                    {
                        horizon += new Vector3(c.r, c.g, c.b);
                        horizonCount++;
                    }
                }
            }

            int bx = bestIndex % w, by = bestIndex / w;
            float u = (bx + 0.5f) / w, vv = (by + 0.5f) / h;
            float lat = (1f - vv) * Mathf.PI;          // polar angle from +Y
            float lon = (0.5f - u) * 2f * Mathf.PI;    // atan2(z, x)
            info.sunDirection = new Vector3(Mathf.Sin(lat) * Mathf.Cos(lon), Mathf.Cos(lat), Mathf.Sin(lat) * Mathf.Sin(lon)).normalized;
            info.sunElevation = 90f - lat * Mathf.Rad2Deg;

            Color s = px[bestIndex];
            float m = Mathf.Max(s.r, Mathf.Max(s.g, s.b));
            if (m > 0f) info.sunColor = new Color(s.r / m, s.g / m, s.b / m);

            if (horizonCount > 0)
            {
                horizon /= horizonCount;
                float hm = Mathf.Max(horizon.x, Mathf.Max(horizon.y, horizon.z));
                if (hm > 1f) horizon /= hm;
                // Fog colour is specified in gamma space
                info.horizonColor = new Color(horizon.x, horizon.y, horizon.z).gamma;
            }
            return info;
        }

        // ------------------------------------------------------------------ post-processing

        static VolumeProfile CreatePostProfile()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PostProfilePath));
            AssetDatabase.DeleteAsset(PostProfilePath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, PostProfilePath);

            T Add<T>() where T : VolumeComponent
            {
                var c = profile.Add<T>(true);
                c.name = typeof(T).Name;
                AssetDatabase.AddObjectToAsset(c, profile);
                return c;
            }

            var tonemapping = Add<Tonemapping>();
            tonemapping.mode.Override(TonemappingMode.ACES);

            var bloom = Add<Bloom>();
            bloom.threshold.Override(1.0f);
            bloom.intensity.Override(0.6f);
            bloom.scatter.Override(0.65f);
            bloom.highQualityFiltering.Override(true);

            var color = Add<ColorAdjustments>();
            color.postExposure.Override(0.2f);
            color.contrast.Override(12f);
            color.saturation.Override(15f);

            var wb = Add<WhiteBalance>();
            wb.temperature.Override(-4f);

            var vignette = Add<Vignette>();
            vignette.intensity.Override(0.18f);
            vignette.smoothness.Override(0.4f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }
    }
}
