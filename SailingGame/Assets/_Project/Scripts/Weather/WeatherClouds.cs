using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SailingGame.Weather
{
    /// <summary>
    /// Clouds, prototype E0 (.temp_weather_E.md): 2.5D cumulus — the body a 2D map, the cauliflower 3D balls on balls
    /// (Shaders/CloudsCommon.hlsl). Every frame the GPU draws a coverage map round the camera
    /// (cells that are born, grow and dissolve; their air drifts with the wind) and the shadow it throws on the sea
    /// (WeatherFog.hlsl → CloudShadow: the sea, hulls and sails dim the sun by it); a dome round the camera marches
    /// through the layer (Hidden/SailingGame/Clouds). Made by itself in a scene with a WeatherSky; F11 tunes it.
    /// </summary>
    public class WeatherClouds : MonoBehaviour
    {
        public static WeatherClouds Instance { get; private set; }

        public bool show = true;

        [Header("Layer")]
        [Tooltip("Cloud base above the sea, m (fair-weather cumulus: ~1 km)")]
        public float baseHeight = 1000f;
        [Tooltip("The tallest tops above the base, m (fair-weather cumulus: wider than tall, 300–800 m; towering ones come with task E2)")]
        public float thickness = 900f;
        [Tooltip("Light lost per metre inside a full cloud, 1/m")]
        public float extinction = 0.02f;
        [Tooltip("How sharp the edge of a cloud is (coverage over its threshold × this)")]
        public float edgeSharpness = 3f;

        [Header("Cells")]
        [Range(0f, 1f)] public float coverage = 0.4f;
        [Tooltip("Grid of the big clouds, m: one cloud per cell at most")]
        public float cellSize = 2200f;
        [Tooltip("One cloud's life, real seconds (fair-weather cumulus: 10–20 min)")]
        public float life = 900f;
        [Tooltip("The clouds live this many times faster than real ones (the user's choice: ×4)")]
        public float lifeSpeed = 4f;
        [Tooltip("The air at the clouds moves faster than at the sea: × the mean wind")]
        public float driftWind = 1.5f;

        [Header("Cauliflower: 3D balls on balls (levels 2–4)")]
        [Tooltip("Noise tile of the towers / towers on towers / billows, m (its balls are about a quarter of it)")]
        public float towerTile = 2000f, smallTowerTile = 600f, billowTile = 160f;
        [Tooltip("How far each level pushes the surface out and in (coverage)")]
        [Range(0f, 1f)] public float towers = 0.3f, smallTowers = 0.18f, billows = 0.08f;
        [Tooltip("The base's edge rounded off (coverage added near the base)")]
        [Range(0f, 0.5f)] public float baseRounding = 0.15f;
        [Tooltip("The towers on towers / billows are gone by this distance, m (smaller than a pixel they flicker)")]
        public float smallTowerFade = 25000f, billowFade = 10000f;
        [Tooltip("Billows rise this fast, m/s (× life speed)")]
        public float rise = 0.6f;

        [Header("Look")]
        [Tooltip("The farthest cloud, m")]
        public float maxDistance = 40000f;
        [Tooltip("Clouds this far are ~63% sunk into the sky behind them, m")]
        public float hazeDistance = 30000f;
        public float brightness = 0.8f;
        [Range(-0.2f, 0.95f)] public float forwardG = 0.6f;
        [Range(-0.9f, 0.2f)] public float backG = -0.25f;
        [Range(0f, 1f)] public float backShare = 0.3f;
        public float ambient = 1f;
        [Tooltip("Big step through clear air, share of the distance (the step inside a cloud is a quarter)")]
        public float stepShare = 0.03f;

        [Header("Shadow")]
        [Tooltip("Half the side of the shadow map round the camera, m")]
        public float shadowRange = 20000f;
        [Tooltip("× the clouds' optical depth: thinner shadows, the sky's light still gets through")]
        public float shadowStrength = 0.12f;

        const int DetailSize = 64, MapSize = 512, ShadowSize = 256;

        ComputeShader cs;
        Material material;
        RenderTexture detail, map, shadow;
        GameObject dome;
        int kDetail, kMap, kShadow;
        float clock;
        Vector2 drift;
        Vector3 billowShift;

        static readonly int MapId = Shader.PropertyToID("_CloudMap"), DetailId = Shader.PropertyToID("_CloudDetail"),
            MapRectId = Shader.PropertyToID("_CloudMapRect"), LayerId = Shader.PropertyToID("_CloudLayer"),
            ShadowMapId = Shader.PropertyToID("_CloudShadowMap"), ShadowRectId = Shader.PropertyToID("_CloudShadowRect"),
            RayId = Shader.PropertyToID("_CloudRay"), LightId = Shader.PropertyToID("_CloudLight"),
            DetailOutId = Shader.PropertyToID("_DetailOut"), MapOutId = Shader.PropertyToID("_MapOut"),
            ShadowOutId = Shader.PropertyToID("_ShadowOut"), MapParamsId = Shader.PropertyToID("_MapParams"),
            MapDriftId = Shader.PropertyToID("_MapDrift"), CsShadowRectId = Shader.PropertyToID("_ShadowRect"),
            NoiseScaleId = Shader.PropertyToID("_CloudNoiseScale"), NoiseAmountId = Shader.PropertyToID("_CloudNoiseAmount"),
            NoiseFadeId = Shader.PropertyToID("_CloudNoiseFade"), NoiseOffsetId = Shader.PropertyToID("_CloudNoiseOffset"),
            SunDirId = Shader.PropertyToID("_SunDir"), WeatherSunId = Shader.PropertyToID("_WeatherSunDir");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Instance != null) return;
            var go = new GameObject("Weather Clouds");
            DontDestroyOnLoad(go);
            go.AddComponent<WeatherClouds>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            cs = Resources.Load<ComputeShader>("WeatherClouds");
            var shader = Resources.Load<Shader>("WeatherClouds");
            if (cs == null || shader == null || !SystemInfo.supportsComputeShaders)
            {
                Debug.LogWarning("[Weather] clouds: no compute shader or cloud shader (Shaders/Resources), no clouds");
                enabled = false;
                return;
            }
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            kDetail = cs.FindKernel("Detail");
            kMap = cs.FindKernel("Map");
            kShadow = cs.FindKernel("Shadow");

            detail = new RenderTexture(DetailSize, DetailSize, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Tex3D, volumeDepth = DetailSize, enableRandomWrite = true,
                wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, name = "Cloud Billows",
            };
            detail.Create();
            map = Map2D(MapSize, RenderTextureFormat.RGHalf, TextureWrapMode.Clamp, "Cloud Map");
            shadow = Map2D(ShadowSize, RenderTextureFormat.RHalf, TextureWrapMode.Clamp, "Cloud Shadow");

            cs.SetInt("_DetailSize", DetailSize);
            cs.SetTexture(kDetail, DetailOutId, detail);
            int g = DetailSize / 4;
            cs.Dispatch(kDetail, g, g, g);

            dome = new GameObject("Cloud Dome") { hideFlags = HideFlags.DontSave };
            dome.transform.SetParent(transform, false);
            dome.AddComponent<MeshFilter>().sharedMesh = DomeMesh();
            var r = dome.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            SceneManager.sceneLoaded += OnScene;
            Debug.Log("[Weather] clouds: prototype E0 on (F11 → Clouds)");
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            Instance = null;
            SceneManager.sceneLoaded -= OnScene;
            Shader.SetGlobalVector(ShadowRectId, Vector4.zero);
            void Kill(Object o) { if (o != null) Destroy(o); }
            Kill(material); Kill(detail); Kill(map); Kill(shadow);
        }

        void OnScene(Scene s, LoadSceneMode m) => skyChecked = false;

        bool skyChecked, haveSky;

        void LateUpdate()
        {
            if (!skyChecked) { haveSky = FindAnyObjectByType<WeatherSky>() != null; skyChecked = true; }
            var cam = Camera.main;
            bool on = show && haveSky && cam != null;
            dome.SetActive(on);
            if (!on) { Shader.SetGlobalVector(ShadowRectId, Vector4.zero); return; }

            float dt = Time.deltaTime;
            clock += dt * lifeSpeed;
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                Vector3 v = WindSystem.DirToVector(wind.MeanDirection) * (wind.baseSpeed * driftWind);
                drift += new Vector2(v.x, v.z) * dt;
                billowShift -= new Vector3(v.x, 0f, v.z) * dt;
            }
            billowShift.y -= rise * lifeSpeed * dt;

            Vector3 c = cam.transform.position;
            // The maps follow the camera in whole texels (no shimmer)
            float range = maxDistance;
            float texel = 2f * range / MapSize;
            var mapCorner = new Vector2(Mathf.Floor(c.x / texel) * texel - range, Mathf.Floor(c.z / texel) * texel - range);
            var mapRect = new Vector4(mapCorner.x, mapCorner.y, 1f / (2f * range), 0f);
            float sTexel = 2f * shadowRange / ShadowSize;
            var shadowCorner = new Vector2(Mathf.Floor(c.x / sTexel) * sTexel - shadowRange, Mathf.Floor(c.z / sTexel) * sTexel - shadowRange);
            var layer = new Vector4(baseHeight, Mathf.Max(thickness, 10f), extinction, edgeSharpness);
            Vector3 toSun = Shader.GetGlobalVector(WeatherSunId);   // WeatherSky
            if (toSun.sqrMagnitude < 0.5f) toSun = Vector3.up;

            cs.SetVector(MapRectId, mapRect);
            cs.SetVector(LayerId, layer);
            cs.SetInt("_MapSize", MapSize);
            cs.SetInt("_ShadowSize", ShadowSize);
            cs.SetVector(MapParamsId, new Vector4(coverage, Mathf.Max(cellSize, 100f), clock, Mathf.Max(life, 1f)));
            cs.SetVector(MapDriftId, drift);
            cs.SetTexture(kMap, MapOutId, map);
            int gm = MapSize / 8;
            cs.Dispatch(kMap, gm, gm, 1);

            cs.SetVector(CsShadowRectId, new Vector4(shadowCorner.x, shadowCorner.y, sTexel, shadowStrength));
            cs.SetVector(SunDirId, toSun);
            cs.SetTexture(kShadow, MapId, map);
            cs.SetTexture(kShadow, ShadowOutId, shadow);
            int gs = ShadowSize / 8;
            cs.Dispatch(kShadow, gs, gs, 1);

            Shader.SetGlobalTexture(MapId, map);
            Shader.SetGlobalTexture(DetailId, detail);
            Shader.SetGlobalVector(MapRectId, mapRect);
            Shader.SetGlobalVector(LayerId, layer);
            Shader.SetGlobalVector(NoiseScaleId, new Vector4(1f / Mathf.Max(towerTile, 1f), 1f / Mathf.Max(smallTowerTile, 1f), 1f / Mathf.Max(billowTile, 1f), 0f));
            Shader.SetGlobalVector(NoiseAmountId, new Vector4(towers, smallTowers, billows, baseRounding));
            Shader.SetGlobalVector(NoiseFadeId, new Vector4(Mathf.Max(smallTowerFade, 1f), Mathf.Max(billowFade, 1f), 0f, 0f));
            Shader.SetGlobalVector(NoiseOffsetId, billowShift);
            Shader.SetGlobalTexture(ShadowMapId, shadow);
            Shader.SetGlobalVector(ShadowRectId, new Vector4(shadowCorner.x, shadowCorner.y, 1f / (2f * shadowRange), 1f));
            material.SetVector(RayId, new Vector4(maxDistance, Mathf.Max(hazeDistance, 1f), brightness, Mathf.Clamp(stepShare, 0.005f, 0.2f)));
            material.SetVector(LightId, new Vector4(forwardG, backG, backShare, ambient));

            // The dome: round the camera, inside its far plane
            dome.transform.position = c;
            dome.transform.localScale = Vector3.one * (cam.farClipPlane * 0.9f);
        }

        static RenderTexture Map2D(int size, RenderTextureFormat format, TextureWrapMode wrap, string name)
        {
            var t = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = true, wrapMode = wrap, filterMode = FilterMode.Bilinear, name = name,
            };
            t.Create();
            return t;
        }

        /// <summary>A unit dome from a little below the horizon to the zenith (the camera never looks at the rest).</summary>
        static Mesh DomeMesh()
        {
            const int seg = 48, rings = 16;
            const float low = -4f * Mathf.Deg2Rad;
            var verts = new Vector3[(seg + 1) * (rings + 1)];
            for (int r = 0; r <= rings; r++)
            {
                float el = Mathf.Lerp(low, Mathf.PI * 0.5f, r / (float)rings);
                for (int s = 0; s <= seg; s++)
                {
                    float az = s / (float)seg * Mathf.PI * 2f;
                    verts[r * (seg + 1) + s] = new Vector3(Mathf.Cos(el) * Mathf.Sin(az), Mathf.Sin(el), Mathf.Cos(el) * Mathf.Cos(az));
                }
            }
            var tris = new int[seg * rings * 6];
            int k = 0;
            for (int r = 0; r < rings; r++)
                for (int s = 0; s < seg; s++)
                {
                    int a = r * (seg + 1) + s, b = a + seg + 1;
                    tris[k++] = a; tris[k++] = b; tris[k++] = a + 1;
                    tris[k++] = a + 1; tris[k++] = b; tris[k++] = b + 1;
                }
            var m = new Mesh { name = "Cloud Dome", vertices = verts, triangles = tris, hideFlags = HideFlags.HideAndDontSave };
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            return m;
        }
    }
}
