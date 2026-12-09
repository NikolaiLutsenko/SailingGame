using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace SailingGame.Weather
{
    /// <summary>
    /// Clouds, prototype E0 (.temp_weather_E.md): 2.5D cumulus — the body a 2D map, the cauliflower 3D balls on balls
    /// (Shaders/CloudsCommon.hlsl). Every frame the GPU draws a coverage map round the camera
    /// (cells that are born, grow and dissolve; their air drifts with the wind) and the shadow it throws on the sea
    /// (WeatherFog.hlsl → CloudShadow: the sea, hulls and sails dim the sun by it); CloudsRenderPass marches
    /// through the layer at half resolution with the checkerboard and adds the frames up (task E1). Made by itself in a
    /// scene with a WeatherSky; F11 tunes it.
    /// </summary>
    public class WeatherClouds : MonoBehaviour
    {
        public static WeatherClouds Instance { get; private set; }

        public bool show = true;
        [Tooltip("March one pixel of each 2×2 a frame, the rest from the past frames (×4 cheaper; a little blur on a quick turn)")]
        public bool checkerboard = true;

        [Header("Weather")]
        [Tooltip("The clouds drawn now: from the weather (its cloudiness level, Data/Weather/Clouds), blended over the " +
                 "transition when it changes. The overlay's Cover slider changes it until the next weather")]
        public CloudLook look = CloudLook.Default;
        [Tooltip("A change of weather (F11 Apply) blends the clouds over this, s; a battle's weather comes at once")]
        public float transition = 20f;
        [Tooltip("The rain cells drawn now: from the weather's rain layer (Data/Weather/Rain), blended like the clouds")]
        public RainLook rain;
        [Tooltip("How long a rain cell grows from the base layer to its full top, life seconds (÷ lifeSpeed in game)")]
        public float rainGrow = 1200f;
        [Tooltip("Wind shear: a cloud's upper part stands this far downwind per metre above its base (tall ones overhang)")]
        public float lean = 0.2f;
        [Tooltip("From this cloud coverage the anvils are drawn only roughly (no noise, big steps, their own light only)")]
        [Range(0f, 1f)] public float anvilCoarseFrom = 0.5f;

        [Header("Layer")]
        [Tooltip("How sharp the edge of a cloud is (coverage over its threshold × this)")]
        public float edgeSharpness = 4f;

        [Header("Cells")]
        [Tooltip("One cloud's life, real seconds (fair-weather cumulus: 10–20 min)")]
        public float life = 900f;
        [Tooltip("The clouds live this many times faster than real ones (the user's choice: ×4)")]
        public float lifeSpeed = 4f;
        [Tooltip("The air at the clouds moves faster than at the sea: × the mean wind")]
        public float driftWind = 1.5f;
        [Tooltip("The drift sped up like the clouds' life (the user: the move with the wind was not seen; real ~10 m/s at " +
                 "kilometres away barely moves in a battle)")]
        public float driftSpeed = 4f;

        [Header("Cauliflower: 3D balls on balls (levels 2–4)")]
        [Tooltip("Noise tile of the towers / towers on towers / billows, m (its balls are about a quarter of it)")]
        public float towerTile = 2000f, smallTowerTile = 600f, billowTile = 240f;
        [Tooltip("The base's edge rounded off (coverage added near the base)")]
        [Range(0f, 0.5f)] public float baseRounding = 0.15f;
        [Tooltip("A big cloud's base sags this far below a small one's, m")]
        public float baseSag = 50f;
        [Tooltip("Bases differ from cloud to cloud by up to this, m (a slow pattern over the sea, tile below)")]
        public float baseVary = 150f, baseVaryTile = 9000f;
        [Tooltip("The towers on towers / billows are gone by this distance, m (smaller than a pixel they flicker)")]
        public float smallTowerFade = 25000f, billowFade = 15000f;
        [Tooltip("Edge sharpness near the camera (the balls show on a crisp surface), back to the layer's by this distance, m")]
        public float nearSharpness = 9f, sharpnessFade = 20000f;
        [Tooltip("The edges' fine noise (after Nubis): its tile, m; how much of the outer band it thins; gone by, m; " +
                 "how far the billows bend it (tile shares)")]
        public float erosionTile = 150f;
        [Range(0f, 1f)] public float erosion = 0.45f;
        public float erosionFade = 8000f, erosionWarp = 0.25f;
        [Tooltip("Wisps past the surface: how far they reach out (coverage) and how dense they are")]
        public float wispReach = 0.07f;
        [Range(0f, 1f)] public float wispDensity = 0.3f;
        [Tooltip("Billows rise this fast, m/s (× life speed)")]
        public float rise = 0.6f;

        [Header("Look")]
        [Tooltip("Half the side of the near map, m: the detailed clouds")]
        public float maxDistance = 40000f;
        [Tooltip("The farthest cloud, m: past the near map a coarser one goes on toward the horizon")]
        public float farDistance = 100000f;
        public float brightness = 0.8f;
        [Range(-0.2f, 0.95f)] public float forwardG = 0.6f;
        [Range(-0.9f, 0.2f)] public float backG = -0.25f;
        [Range(0f, 1f)] public float backShare = 0.3f;
        public float ambient = 1f;
        [Tooltip("Big step through clear air, share of the distance")]
        public float stepShare = 0.03f;

        [Header("Detail by distance (E1)")]
        [Tooltip("Step inside a cloud, share of the distance (12…200 m)")]
        public float fineStepShare = 0.006f;
        [Tooltip("Inside a cloud the light toward the sun is measured on every n-th step, reused between (1 = every step)")]
        [Range(1, 4)] public int lightEvery = 2;
        // The optimisation probes, switched in the weather overlay (not saved): the anvils, the tall clouds' shadow on
        // other clouds, the cells' sideways bend
        [System.NonSerialized] public bool probeAnvils = true, probeTallShadow = true, probeCellWarp = true;
        [Tooltip("Up to here the light toward the sun takes three short steps with every detail: towers shade each other, m")]
        public float nearLight = 9000f;
        [Tooltip("From here the light toward the sun reads the map alone, m")]
        public float farLight = 16000f;
        [Tooltip("How much less of the sky's light reaches the crevices")]
        [Range(0f, 1f)] public float creviceDark = 0.6f;
        [Tooltip("× the optical depth of the near detailed steps toward the sun: the balls' own shade (3 was grey and dirty)")]
        public float detailShadow = 1.8f;
        [Tooltip("× the second and third scattering orders: how much they fill the shade in (0.6 was dirty)")]
        [Range(0f, 1f)] public float multiScatter = 0.85f;

        [Header("Shadow")]
        [Tooltip("Half the side of the shadow map round the camera, m")]
        public float shadowRange = 20000f;
        [Tooltip("× the clouds' optical depth: thinner shadows, the sky's light still gets through")]
        public float shadowStrength = 0.168f;   // 0.12 × 1.4 (2026-12-09, the user)

        const int DetailSize = 64, MapSize = 512, ShadowSize = 256;

        ComputeShader cs;
        Material material;
        RenderTexture detail, erosionTex, map, farMap, shadow, anvil, farAnvil;
        CloudsRenderPass pass;
        static readonly Vector3[] Up = { Vector3.up };
        readonly Color[] probe = new Color[1];
        Light sunLight;
        int kDetail, kErosion, kMap, kShadow;
        float clock;
        Vector2 drift;
        Vector3 billowShift;

        static readonly int MapId = Shader.PropertyToID("_CloudMap"), DetailId = Shader.PropertyToID("_CloudDetail"),
            MapRectId = Shader.PropertyToID("_CloudMapRect"), LayerId = Shader.PropertyToID("_CloudLayer"),
            SunColorId = Shader.PropertyToID("_CloudSunColor"), CloudSunDirId = Shader.PropertyToID("_CloudSunDir"),
            AmbientId = Shader.PropertyToID("_CloudAmbient"),
            ShadowMapId = Shader.PropertyToID("_CloudShadowMap"), ShadowRectId = Shader.PropertyToID("_CloudShadowRect"),
            RayId = Shader.PropertyToID("_CloudRay"), LodId = Shader.PropertyToID("_CloudLod"),
            LightEveryId = Shader.PropertyToID("_CloudLightEvery"),
            LeanId = Shader.PropertyToID("_CloudLean"),
            AnvilId = Shader.PropertyToID("_CloudAnvil"), FarAnvilId = Shader.PropertyToID("_CloudAnvilFar"),
            ProbeId = Shader.PropertyToID("_CloudProbe"), AnvilOutId = Shader.PropertyToID("_AnvilOut"), AnvilInfoId = Shader.PropertyToID("_CloudAnvilInfo"),
            RainAId = Shader.PropertyToID("_RainCellsA"), RainBId = Shader.PropertyToID("_RainCellsB"), RainCountId = Shader.PropertyToID("_RainCellCount"), BaseId = Shader.PropertyToID("_CloudBase"),
            ReflectId = Shader.PropertyToID("_CloudReflect"), SkyLookId = Shader.PropertyToID("_WeatherSkyLook"),
            ErosionId = Shader.PropertyToID("_CloudErosion"), ErodeId = Shader.PropertyToID("_CloudErode"), WispId = Shader.PropertyToID("_CloudWisp"),
            ErosionOutId = Shader.PropertyToID("_ErosionOut"),
            FarMapId = Shader.PropertyToID("_CloudMapFar"), FarRectId = Shader.PropertyToID("_CloudMapFarRect"), FarId = Shader.PropertyToID("_CloudFar"), DetailLightId = Shader.PropertyToID("_CloudDetailLight"), LightId = Shader.PropertyToID("_CloudLight"),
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
            kErosion = cs.FindKernel("Erosion");
            kMap = cs.FindKernel("Map");
            kShadow = cs.FindKernel("Shadow");

            detail = new RenderTexture(DetailSize, DetailSize, 0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Tex3D, volumeDepth = DetailSize, enableRandomWrite = true,
                wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, name = "Cloud Billows",
            };
            detail.Create();
            erosionTex = new RenderTexture(DetailSize, DetailSize, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Tex3D, volumeDepth = DetailSize, enableRandomWrite = true,
                wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, name = "Cloud Edges",
            };
            erosionTex.Create();
            // RGBA: coverage, age, how tall the clouds may grow here, rain cell share (E2R step 3)
            map = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Map");
            farMap = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Map Far");
            shadow = Map2D(ShadowSize, RenderTextureFormat.RHalf, TextureWrapMode.Clamp, "Cloud Shadow");
            // The anvils (E2R): how much, top
            anvil = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Anvil");
            farAnvil = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Anvil Far");

            cs.SetInt("_DetailSize", DetailSize);
            cs.SetTexture(kDetail, DetailOutId, detail);
            int g = DetailSize / 4;
            cs.Dispatch(kDetail, g, g, g);
            cs.SetInt("_ErosionSize", DetailSize);
            cs.SetTexture(kErosion, ErosionOutId, erosionTex);
            cs.Dispatch(kErosion, g, g, g);

            pass = new CloudsRenderPass(material);
            RenderPipelineManager.beginCameraRendering += OnCamera;
            SceneManager.sceneLoaded += OnScene;
            WeatherSystem.Changed += OnWeather;
            if (WeatherSystem.Instance != null && WeatherSystem.Instance.Selection.state != null)
            {
                look = from = target = WeatherSystem.Instance.Snapshot.clouds;
                rain = rainFrom = rainTarget = WeatherSystem.Instance.Snapshot.rain;
                cells.Build(WeatherSystem.Instance.Seed);
            }
            Debug.Log("[Weather] clouds: on, half resolution + checkerboard (F11 → Clouds)");
        }

#if UNITY_EDITOR
        /// <summary>Out of play mode (after a script reload too) no clouds are drawn: their globals off.</summary>
        [UnityEditor.InitializeOnLoadMethod]
        static void EditorReset()
        {
            if (Application.isPlaying) return;
            Shader.SetGlobalVector("_CloudReflect", Vector4.zero);
            Shader.SetGlobalVector("_CloudShadowRect", Vector4.zero);
            RainCells.Clear();
        }
#endif

        void OnDestroy()
        {
            timedCmd?.Release();
            if (Instance != this) return;
            Instance = null;
            SceneManager.sceneLoaded -= OnScene;
            WeatherSystem.Changed -= OnWeather;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            pass?.Dispose();
            // The globals outlive play mode in the editor: with the maps destroyed, the sea in the scene view read the
            // mirror of clouds from a missing (white) map — white blotches (2026-12-09)
            Shader.SetGlobalVector(ShadowRectId, Vector4.zero);
            Shader.SetGlobalVector(ReflectId, Vector4.zero);
            RainCells.Clear();
            void Kill(Object o) { if (o != null) Destroy(o); }
            Kill(material); Kill(detail); Kill(erosionTex); Kill(map); Kill(farMap); Kill(shadow); Kill(anvil); Kill(farAnvil);
        }

        void OnScene(Scene s, LoadSceneMode m) { skyChecked = false; blend = 1f; }

        CloudLook from, target;
        RainLook rainFrom, rainTarget;
        float blend = 1f;
        readonly RainCells cells = new RainCells();

        /// <summary>The rain cells now (task E2R): the drawing and, later, the squalls read them.</summary>
        public RainCells Cells => cells;

        /// <summary>New weather: a battle's (the first in a while) comes at once, a change in the overlay blends.</summary>
        void OnWeather(WeatherSystem w)
        {
            cells.Build(w.Seed);
            var next = w.Snapshot.clouds;
            var nextRain = w.Snapshot.rain;
            // The sun or the time of day moved, not the clouds
            if (next.ToString() == target.ToString() && nextRain.ToString() == rainTarget.ToString()) return;
            target = next;
            rainTarget = nextRain;
            if (w.BattleStart || transition <= 0f) { look = from = target; rain = rainFrom = rainTarget; blend = 1f; }
            else { from = look; rainFrom = rain; blend = 0f; }
            Debug.Log($"[Weather] clouds → {w.Selection}: {target}; rain cells {rainTarget}" + (blend < 1f ? $" (over {transition:F0} s)" : ""));
        }

        bool skyChecked, haveSky, on;

        /// <summary>The game camera gets the clouds' pass (the scene view and others do not).</summary>
        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (!on || cam != Camera.main) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.scriptableRenderer == null) return;
            pass.checkerboard = checkerboard;
            pass.cameraPosition = cam.transform.position;
            data.scriptableRenderer.EnqueuePass(pass);
        }

        /// <summary>The rain cells in the scene view (and the game view with gizmos on): base ring and top, until they are drawn.</summary>
        void OnDrawGizmos()
        {
            if (!Application.isPlaying || Instance != this) return;
            for (int i = 0; i < cells.Count; i++)
            {
                Vector4 p = cells.PlaceOf(i), sh = cells.ShapeOf(i);
                Gizmos.color = new Color(0.3f, 0.6f, 1f, 0.3f + 0.7f * sh.y);
                var b = new Vector3(p.x, look.baseHeight, p.y);
                Gizmos.DrawWireSphere(b, p.z);
                Gizmos.DrawLine(b, new Vector3(p.x, p.w, p.y));
            }
        }

        // TEMPORARY (the GPU timers, CloudGpuTimers): the dispatches in a named sample so the profiler times them
        CommandBuffer timedCmd;
        void TimedDispatch(string name, int kernel, int groups)
        {
            timedCmd ??= new CommandBuffer { name = name };
            timedCmd.Clear();
            timedCmd.BeginSample(name);
            timedCmd.DispatchCompute(cs, kernel, groups, groups, 1);
            timedCmd.EndSample(name);
            Graphics.ExecuteCommandBuffer(timedCmd);
        }

        void LateUpdate()
        {
            CloudGpuTimers.Tick(this);   // TEMPORARY
            if (!skyChecked)
            {
                var sky = FindAnyObjectByType<WeatherSky>();
                haveSky = sky != null;
                sunLight = sky != null ? sky.sun : null;
                skyChecked = true;
            }
            var cam = Camera.main;
            on = show && haveSky && cam != null;
            if (!on) { Shader.SetGlobalVector(ShadowRectId, Vector4.zero); Shader.SetGlobalVector(ReflectId, Vector4.zero); RainCells.Clear(); return; }

            float dt = Time.deltaTime;
            if (blend < 1f)
            {
                blend = Mathf.Min(1f, blend + Time.unscaledDeltaTime / Mathf.Max(transition, 0.01f));
                look = CloudLook.Lerp(from, target, Mathf.SmoothStep(0f, 1f, blend));
                rain = RainLook.Lerp(rainFrom, rainTarget, Mathf.SmoothStep(0f, 1f, blend));
            }
            clock += dt * lifeSpeed;
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                Vector3 v = WindSystem.DirToVector(wind.MeanDirection) * (wind.baseSpeed * driftWind * driftSpeed);
                drift += new Vector2(v.x, v.z) * dt;
                pass.airStep = new Vector3(v.x, 0f, v.z) * dt;
                billowShift -= new Vector3(v.x, 0f, v.z) * dt;
            }
            billowShift.y -= rise * lifeSpeed * dt;

            Vector3 c = cam.transform.position;
            cells.Update(rain, dt * lifeSpeed, rainGrow, drift, c, look.baseHeight);
            // The maps follow the camera in whole texels (no shimmer)
            float range = maxDistance;
            float texel = 2f * range / MapSize;
            var mapCorner = new Vector2(Mathf.Floor(c.x / texel) * texel - range, Mathf.Floor(c.z / texel) * texel - range);
            var mapRect = new Vector4(mapCorner.x, mapCorner.y, 1f / (2f * range), 0f);
            float sTexel = 2f * shadowRange / ShadowSize;
            var shadowCorner = new Vector2(Mathf.Floor(c.x / sTexel) * sTexel - shadowRange, Mathf.Floor(c.z / sTexel) * sTexel - shadowRange);
            var layer = new Vector4(look.baseHeight, Mathf.Max(look.thickness, 10f), look.extinction, edgeSharpness);
            Vector3 toSun = Shader.GetGlobalVector(WeatherSunId);   // WeatherSky
            if (toSun.sqrMagnitude < 0.5f) toSun = Vector3.up;

            cs.SetVector(MapRectId, mapRect);
            cs.SetVector(LayerId, layer);
            var cloudBase = new Vector4(Mathf.Max(baseSag, 0f), Mathf.Max(baseVary, 0f), 1f / Mathf.Max(baseVaryTile, 100f), 0f);
            cs.SetVector(BaseId, cloudBase);
            cs.SetInt("_MapSize", MapSize);
            cs.SetInt("_ShadowSize", ShadowSize);
            cs.SetVector(MapParamsId, new Vector4(look.coverage, Mathf.Max(look.cellSize, 100f), clock, Mathf.Max(life, 1f)));
            cs.SetVector(MapDriftId, drift);
            // The rain cells into the maps, and how tall the tallest stands (the march and the shadow reach up to it)
            cs.SetVectorArray(RainAId, cells.GpuA);
            cs.SetVectorArray(RainBId, cells.GpuB);
            cs.SetInt(RainCountId, cells.Count);
            float tallest = layer.y;
            for (int i = 0; i < cells.Count; i++) tallest = Mathf.Max(tallest, cells.PlaceOf(i).w * 1.05f - look.baseHeight);
            float range0 = maxDistance, fRange0 = Mathf.Max(farDistance, range0);
            var far = new Vector4(range0 * 0.8f, range0 * 0.98f, fRange0, tallest);
            cs.SetVector(FarId, far);
            Vector2 leanV = Vector2.zero;
            if (wind != null) { Vector3 wd = WindSystem.DirToVector(wind.MeanDirection); leanV = new Vector2(wd.x, wd.z) * lean; }
            cs.SetVector(LeanId, leanV);
            Shader.SetGlobalVector(LeanId, leanV);
            // The anvils: any, and where their middles stand (the light and the shadow read them there)
            float anvilMid = 0f;
            bool anyAnvil = false;
            for (int i = 0; i < cells.Count; i++)
                if (cells.ShapeOf(i).w > 0f)
                {
                    anyAnvil = true;   // its top at 90% of the cell's height (the compute's Map), the middle ~1 km under
                    float h = Mathf.Max(cells.PlaceOf(i).w - look.baseHeight, layer.y);
                    anvilMid = Mathf.Max(anvilMid, look.baseHeight + h * 0.9f - 1000f);
                }
            // z: under heavy clouds (Heavy, Overcast) the anvils are mostly hidden: drawn only roughly (2026-12-09, the user)
            Shader.SetGlobalVector(ProbeId, new Vector4(probeTallShadow ? 1f : 0f, probeCellWarp ? 1f : 0f, 0f, 0f));
            var anvilInfo = new Vector4(anyAnvil && probeAnvils ? 1f : 0f, anvilMid, look.coverage >= anvilCoarseFrom ? 1f : 0f, 0f);
            cs.SetVector(AnvilInfoId, anvilInfo);
            Shader.SetGlobalVector(AnvilInfoId, anvilInfo);
            cs.SetTexture(kMap, AnvilOutId, anvil);
            cs.SetTexture(kMap, MapOutId, map);
            int gm = MapSize / 8;
            TimedDispatch("Clouds Map", kMap, gm);

            cs.SetVector(CsShadowRectId, new Vector4(shadowCorner.x, shadowCorner.y, sTexel, shadowStrength));
            cs.SetVector(SunDirId, toSun);
            cs.SetTexture(kShadow, MapId, map);
            cs.SetTexture(kShadow, ShadowOutId, shadow);
            cs.SetTexture(kShadow, AnvilId, anvil);
            cs.SetTexture(kShadow, FarAnvilId, farAnvil);
            int gs = ShadowSize / 8;
            TimedDispatch("Clouds Shadow", kShadow, gs);

            // The far map: the same clouds over a wider square, for the clouds past the near one
            float fRange = Mathf.Max(farDistance, range);
            float fTexel = 2f * fRange / MapSize;
            var farRect = new Vector4(Mathf.Floor(c.x / fTexel) * fTexel - fRange, Mathf.Floor(c.z / fTexel) * fTexel - fRange, 1f / (2f * fRange), 0f);
            cs.SetVector(MapRectId, farRect);
            cs.SetTexture(kMap, MapOutId, farMap);
            cs.SetTexture(kMap, AnvilOutId, farAnvil);
            TimedDispatch("Clouds Map", kMap, gm);

            Shader.SetGlobalTexture(MapId, map);
            Shader.SetGlobalTexture(FarMapId, farMap);
            Shader.SetGlobalTexture(AnvilId, anvil);
            Shader.SetGlobalTexture(FarAnvilId, farAnvil);
            Shader.SetGlobalVector(FarRectId, farRect);
            Shader.SetGlobalVector(FarId, far);
            Shader.SetGlobalTexture(DetailId, detail);
            Shader.SetGlobalTexture(ErosionId, erosionTex);
            Shader.SetGlobalVector(WispId, new Vector4(Mathf.Max(wispReach, 0.001f), wispDensity, 0f, 0f));
            Shader.SetGlobalVector(ErodeId, new Vector4(1f / Mathf.Max(erosionTile, 1f), erosion, Mathf.Max(erosionFade, 1f), erosionWarp));
            Shader.SetGlobalVector(MapRectId, mapRect);
            Shader.SetGlobalVector(LayerId, layer);
            Shader.SetGlobalVector(BaseId, cloudBase);
            Shader.SetGlobalVector(NoiseScaleId, new Vector4(1f / Mathf.Max(towerTile, 1f), 1f / Mathf.Max(smallTowerTile, 1f), 1f / Mathf.Max(billowTile, 1f), 0f));
            Shader.SetGlobalVector(NoiseAmountId, new Vector4(look.towers, look.smallTowers, look.billows, baseRounding));
            Shader.SetGlobalVector(NoiseFadeId, new Vector4(Mathf.Max(smallTowerFade, 1f), Mathf.Max(billowFade, 1f), Mathf.Max(nearSharpness, edgeSharpness), Mathf.Max(sharpnessFade, 1f)));
            Shader.SetGlobalVector(NoiseOffsetId, billowShift);
            Shader.SetGlobalTexture(ShadowMapId, shadow);
            Shader.SetGlobalVector(ShadowRectId, new Vector4(shadowCorner.x, shadowCorner.y, 1f / (2f * shadowRange), 1f));
            material.SetVector(RayId, new Vector4(maxDistance, Mathf.Max(look.hazeDistance, 1f), brightness, Mathf.Clamp(stepShare, 0.005f, 0.2f)));
            material.SetVector(LightId, new Vector4(forwardG, backG, backShare, ambient));
            material.SetVector(DetailLightId, new Vector4(Mathf.Max(detailShadow, 0f), multiScatter, 0f, 0f));
            material.SetFloat(LightEveryId, Mathf.Max(lightEvery, 1));
            material.SetVector(LodId, new Vector4(Mathf.Max(nearLight, 1f), Mathf.Max(farLight, nearLight), Mathf.Clamp(fineStepShare, 0.001f, 0.05f), creviceDark));

            // The light, given straight (a full-screen draw has no per-object probe or light setup of its own)
            if (sunLight != null)
            {
                Color sc = sunLight.color.linear * sunLight.intensity;
                material.SetVector(SunColorId, new Vector4(sc.r, sc.g, sc.b, 0f));
                material.SetVector(CloudSunDirId, -sunLight.transform.forward);
            }
            RenderSettings.ambientProbe.Evaluate(Up, probe);
            material.SetVector(AmbientId, new Vector4(probe[0].r, probe[0].g, probe[0].b, 0f));

            // The undersides as the sea mirrors them: what the march gives a base — the sky's light from below (× 0.6),
            // dimmed by the cloud above, and the sun deep through it (its weakest scattering order) — in the sky's units
            float depth = look.thickness * look.extinction;
            Color under = probe[0] * (0.6f * ambient * Mathf.Exp(-depth * 0.06f));
            if (sunLight != null) under += sunLight.color.linear * sunLight.intensity * (0.25f * Mathf.Exp(-depth * 0.06f));
            under *= Shader.GetGlobalFloat(SkyLookId) * brightness;
            Shader.SetGlobalVector(ReflectId, new Vector4(under.r, under.g, under.b, 1f / Mathf.Max(look.hazeDistance, 1f)));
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
    }
}
