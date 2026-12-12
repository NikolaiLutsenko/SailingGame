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
        public float erosionFade = 5000f, erosionWarp = 0.25f;   // 8 → 5 km (issue #58, 2026-12-12)
        [Tooltip("Issue #58, step 3: the edges' noise is not read deep inside a cloud, where it changes nothing (off to compare)")]
        public bool erosionDeepSkip = true;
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
        [Tooltip("Issue #58: × the step inside a cloud where it is thin (density 0 → this, 0.3 and up → 1); 1 = off")]
        [Range(1f, 4f)] public float thinStep = 1.6f;   // 2 → 1.6 (2026-12-12, the user: stripes on the clouds at 2, gone at 1.6)
        [Tooltip("Issue #58: the longer step only where the density is 0 (no light error there), not in all thin cloud")]
        public bool thinEmptyOnly = true;
        [Tooltip("Issue #58: false — the clouds are not born and do not dissolve, they only drift with the air: the maps are built again only when needed (the camera or the air moved on, the weather changed, every few seconds), in 16 / 32 slices. true — as before: alive, rebuilt all the time in 4 / 8")]
        public bool cloudsLive = false;
        [Tooltip("Issue #58: the clouds past panoDistance from a 360° panorama round the camera, marched a slice a frame (all of it in about a second), not every frame")]
        public bool panorama = true;
        public float panoDistance = 15000f;
        Vector3 panoSunDir; Vector4 panoSun, panoAmb; float panoTopDrawn;   // what the panorama was last drawn whole under
        float farReach; bool thriftNow;   // this frame's march end, m, and the snow's thrift (the panorama off in it)
        [Range(8, 256)] public int panoSlices = 128;   // 64 → 128 (2026-12-13, #58): all of it in ~2 s, half the cost a frame (reprojected, the age does not show)
        [System.NonSerialized] public float sweepMaxT;   // PerfSweep (issue #58): the march stops this far, m (0 off) — what the clouds past it cost
        const float NearMove = 2000f, FarMove = 6000f;    // static: the map moved this far off the camera — build it again, m
        const float RainRefresh = 1f;   // static: raining, the rain map alone built again from the shown near map this often, s (its strength changes)
        float rainBuiltAt;
        [Tooltip("Inside a cloud the light toward the sun is measured on every n-th step, reused between (1 = every step)")]
        [Range(1, 4)] public int lightEvery = 2;
        // Debug (F11 → Frozen): every cloud motion (life, drift, rising billows) stopped, for A/B in one view
        [System.NonSerialized] public bool probeFreeze;
        // The perf sweep's cloud steps (PerfSweep "clouds…", issue #58): one part off at a time, the rest as it is.
        // sweepNoDraw — no march / resolve / composite (the maps and the shadow stay); sweepNoShadow — no shadow map
        // and nothing reads it (sea, ships, islands, rain, shafts); sweepNoReflect — the sea mirrors no clouds;
        // sweepLightSimple — the light toward the sun from the map alone (as in the snow)
        [System.NonSerialized] public bool sweepNoDraw, sweepNoShadow, sweepNoReflect, sweepLightSimple;
        // The march and its history at 1/n of the screen (2 = half). A quarter was tried (#58, 2026-12-12: 2.5–3.9 ms
        // cheaper on a GTX 1050 Ti) and turned down by the user: too blurred, and a disaster when the camera moves.
        // Kept for the sweep's "cloudsQuarter" step only
        [System.NonSerialized] public int marchDivisor = 2;
        /// <summary>The march's heat map instead of the clouds (F11 → CLOUDS → Heat, -cloudHeat n; issue #58): 1 steps
        /// a ray took (of 256), 2 density samples (of 128), 3 light toward the sun measured (of 48), 4 why the ray ended
        /// (red opaque, green sunk in haze, blue went through, white out of steps).</summary>
        [System.NonSerialized] public int heat = HeatArg();
        public static readonly string[] HeatNames = { "off", "steps", "density", "light", "ray end" };
        static int HeatArg()
        {
            var a = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(a, "-cloudHeat");
            return i >= 0 && i + 1 < a.Length && int.TryParse(a[i + 1], out int n) ? Mathf.Clamp(n, 0, HeatNames.Length - 1) : 0;
        }
        [Tooltip("Up to here the light toward the sun takes three short steps with every detail: towers shade each other, m")]
        public float nearLight = 4500f;   // was 9000 (issue #58, 2a: −1.0…1.3 ms on broken clouds, the user saw no change)
        [Tooltip("From here the light toward the sun reads the map alone, m")]
        public float farLight = 16000f;
        [Tooltip("The near light's detailed steps toward the sun: 3 (20 / 60 / 130 m) or 2 (40 / 130 m) — issue #58, 2a")]
        [Range(2, 3)] public int nearSteps = 2;
        [Tooltip("How much less of the sky's light reaches the crevices")]
        [Range(0f, 1f)] public float creviceDark = 0.6f;
        [Tooltip("× the optical depth of the near detailed steps toward the sun: the balls' own shade (3 was grey and dirty)")]
        public float detailShadow = 2.4f;   // 1.8 → 2.4 (issue #58, 2026-12-12: with 2a's two near steps the balls' shade was thinner)
        [Tooltip("Issue #58: × the middle light's depth toward the sun (past nearLight, where the detailed one was up to 9 km): its shade as dense as the near")]
        public float midShadow = 1.4f;
        [Tooltip("× the second and third scattering orders: how much they fill the shade in (0.6 was dirty)")]
        [Range(0f, 1f)] public float multiScatter = 0.85f;

        [Header("Shadow")]
        [Tooltip("Half the side of the shadow map round the camera, m")]
        public float shadowRange = 30000f;
        [Tooltip("× the clouds' optical depth: thinner shadows, the sky's light still gets through")]
        public float shadowStrength = 0.2016f;   // 0.12 × 1.4 × 1.2 (2026-12-09, the user, twice); 0.15 tried on 2026-12-10: the shadows faded

        const int DetailSize = 64, MapSize = 512, ShadowSize = 384;

        ComputeShader cs;
        Material material;
        Vector4 shadowRect;   // the shadow map's place as last built
        RenderTexture detail, erosionTex, map, nearBack, farMap, farBack, shadow, anvilMap;
        CloudsRenderPass pass;
        readonly StormCells storms = new StormCells(1);
        static readonly Vector3[] Up = { Vector3.up };
        readonly Color[] probe = new Color[1];
        Light sunLight;
        int kDetail, kErosion, kMap, kShadow, kGrid, kAnvils, kRain;
        float clock;
        Vector2 drift;
        Vector3 billowShift;

        /// <summary>Where it rains (RainEffect), over <see cref="NearRect"/>; only while <see cref="RainReady"/>.</summary>
        public RenderTexture RainMap { get; private set; }
        public bool RainReady { get; private set; }
        /// <summary>The clouds as drawn last, and the direction → its place there (CloudsRenderPass).</summary>
        public Texture Picture => pass?.Picture;
        public Matrix4x4 PictureVP => pass.PictureVP;
        /// <summary>How far the clouds' air has drifted, m.</summary>
        public Vector2 Drift => drift;
        /// <summary>The cumulonimbus now (Lightning).</summary>
        public StormCells Storms => storms;
        /// <summary>The near map's square now: xy — its corner, z — 1 / its side, m.</summary>
        public Vector4 NearRect { get; private set; }
        static readonly int RainWallId = Shader.PropertyToID("_RainWall"), RainUnevenId = Shader.PropertyToID("_RainUneven"),
            RainShowersId = Shader.PropertyToID("_RainShowers"), RainNearId = Shader.PropertyToID("_RainNear"),
            RainShadeId = Shader.PropertyToID("_RainShade"), RainShadeSigmaId = Shader.PropertyToID("_RainShadeSigma");
        static readonly int SnowParamsId = Shader.PropertyToID("_SnowParams"), SnowRegionId = Shader.PropertyToID("_SnowRegion");
        static readonly int RainOutId = Shader.PropertyToID("_RainOut"), RainMapId = Shader.PropertyToID("_RainMap"),
            RainParamsId = Shader.PropertyToID("_RainParams");

        static readonly int MapId = Shader.PropertyToID("_CloudMap"), DetailId = Shader.PropertyToID("_CloudDetail"),
            MapRow0Id = Shader.PropertyToID("_MapRow0"), GridOutId = Shader.PropertyToID("_GridOut"), GridId = Shader.PropertyToID("_Grid"), GridOriginId = Shader.PropertyToID("_GridOrigin"),
            MapRectId = Shader.PropertyToID("_CloudMapRect"), LayerId = Shader.PropertyToID("_CloudLayer"),
            SunColorId = Shader.PropertyToID("_CloudSunColor"), CloudSunDirId = Shader.PropertyToID("_CloudSunDir"),
            AmbientId = Shader.PropertyToID("_CloudAmbient"),
            HeatId = Shader.PropertyToID("_CloudHeat"),
            ShadowMapId = Shader.PropertyToID("_CloudShadowMap"), ShadowRectId = Shader.PropertyToID("_CloudShadowRect"),
            RayId = Shader.PropertyToID("_CloudRay"), LodId = Shader.PropertyToID("_CloudLod"),
            LightEveryId = Shader.PropertyToID("_CloudLightEvery"), LightSimpleId = Shader.PropertyToID("_CloudLightSimple"), BaseId = Shader.PropertyToID("_CloudBase"),
            ReflectId = Shader.PropertyToID("_CloudReflect"), SkyLookId = Shader.PropertyToID("_WeatherSkyLook"),
            ErosionId = Shader.PropertyToID("_CloudErosion"), ErodeId = Shader.PropertyToID("_CloudErode"), ThinStepId = Shader.PropertyToID("_CloudThinStep"), ThinEmptyId = Shader.PropertyToID("_CloudThinEmpty"), DeepSkipId = Shader.PropertyToID("_CloudDeepSkip"), WispId = Shader.PropertyToID("_CloudWisp"),
            ErosionOutId = Shader.PropertyToID("_ErosionOut"),
            FarMapId = Shader.PropertyToID("_CloudMapFar"), FarRectId = Shader.PropertyToID("_CloudMapFarRect"), FarId = Shader.PropertyToID("_CloudFar"), DetailLightId = Shader.PropertyToID("_CloudDetailLight"), LightId = Shader.PropertyToID("_CloudLight"),
            DetailOutId = Shader.PropertyToID("_DetailOut"), MapOutId = Shader.PropertyToID("_MapOut"),
            ShadowOutId = Shader.PropertyToID("_ShadowOut"), MapParamsId = Shader.PropertyToID("_MapParams"),
            MapDriftId = Shader.PropertyToID("_MapDrift"), CsShadowRectId = Shader.PropertyToID("_ShadowRect"),
            NoiseScaleId = Shader.PropertyToID("_CloudNoiseScale"), NoiseAmountId = Shader.PropertyToID("_CloudNoiseAmount"),
            NoiseFadeId = Shader.PropertyToID("_CloudNoiseFade"), NoiseOffsetId = Shader.PropertyToID("_CloudNoiseOffset"),
            AnvilOutId = Shader.PropertyToID("_AnvilOut"), AnvilWindId = Shader.PropertyToID("_AnvilWind"),
            AnvilMapId = Shader.PropertyToID("_CloudAnvil"), AnvilRectId = Shader.PropertyToID("_CloudAnvilRect"),
            AnvilInfoId = Shader.PropertyToID("_CloudAnvilInfo"),
            SunDirId = Shader.PropertyToID("_SunDir"), StormId = Shader.PropertyToID("_CloudStorm"), WeatherSunId = Shader.PropertyToID("_WeatherSunDir");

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
            kGrid = cs.FindKernel("ClusterGrid");
            kAnvils = cs.FindKernel("Anvils");
            kRain = cs.FindKernel("Rain");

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
            map = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Map");
            nearBack = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Map (building)");
            farMap = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Map Far");
            farBack = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Map Far (building)");
            shadow = Map2D(ShadowSize, RenderTextureFormat.RGHalf, TextureWrapMode.Clamp, "Cloud Shadow", true);   // its last mip: the mean, for past the map
            anvilMap = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Cloud Anvils");
            grid = Grid2D("Cloud Cluster Grid");
            farGrid = Grid2D("Cloud Cluster Grid Far");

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
                look = from = target = WeatherSystem.Instance.Snapshot.clouds;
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
            void Kill(Object o) { if (o != null) Destroy(o); }
            if (rainProbePending) AsyncGPUReadback.WaitAllRequests();   // none may outlive the map it reads
            Kill(material); Kill(detail); Kill(erosionTex); Kill(map); Kill(nearBack); Kill(farMap); Kill(farBack); Kill(shadow); Kill(anvilMap); Kill(RainMap); Kill(grid); Kill(farGrid);
        }

        void OnScene(Scene s, LoadSceneMode m) { skyChecked = false; blend = 1f; nearBuilt = farFront = anvilBuilt = default; nearSlice = 0; farSlice = 0; }

        CloudLook from, target;
        float blend = 1f;

        /// <summary>The clouds as the weather wants them now, without the blend over <see cref="transition"/> (a
        /// capture: the same weather already set leaves its blend running, and a sweep measured the change).</summary>
        public void Settle() { look = from = target; blend = 1f; }
        /// <summary>A look of its own at once (capture runs, issue #58: a cumulonimbus scene of its own coverage).</summary>
        public void SetLook(CloudLook l) { look = from = target = l; blend = 1f; }

        // Issue #58, to compare by eye (F11, capture): the clouds as before the task's optimisations — the near light's
        // reach and steps, the thin step, the erosion's reach, its skip deep inside, the panorama, the clouds alive
        struct Opts { public float nearLight, thinStep, erosionFade, detailShadow, midShadow; public int nearSteps; public bool deepSkip, panorama, live; }
        Opts saved;
        public bool AsBefore { get; private set; }
        public bool NearLight2a { get => nearSteps == 2 && nearLight < 9000f; set { nearSteps = value ? 2 : 3; nearLight = value ? 4500f : 9000f; } }
        public void SetAsBefore(bool on)
        {
            if (on == AsBefore) return;
            AsBefore = on;
            if (on)
            {
                saved = new Opts { nearLight = nearLight, thinStep = thinStep, erosionFade = erosionFade, nearSteps = nearSteps,
                                   deepSkip = erosionDeepSkip, panorama = panorama, live = cloudsLive, detailShadow = detailShadow, midShadow = midShadow };
                NearLight2a = false; thinStep = 1f; erosionFade = 8000f; erosionDeepSkip = false; panorama = false; cloudsLive = true;
                detailShadow = 1.8f; midShadow = 1f;
            }
            else
            {
                nearLight = saved.nearLight; thinStep = saved.thinStep; erosionFade = saved.erosionFade; nearSteps = saved.nearSteps;
                erosionDeepSkip = saved.deepSkip; panorama = saved.panorama; cloudsLive = saved.live;
                detailShadow = saved.detailShadow; midShadow = saved.midShadow;
            }
        }

        /// <summary>New weather: a battle's (the first in a while) comes at once, a change in the overlay blends.</summary>
        void OnWeather(WeatherSystem w)
        {
            var next = w.Snapshot.clouds;
            if (next.ToString() == target.ToString()) return;   // the sun or the time of day moved, not the clouds
            target = next;
            if (w.BattleStart || w.Instant || transition <= 0f)
            {
                look = from = target; blend = 1f;
                // The maps built whole on the next frame, the panorama with them (2026-12-12, the user: after the battle
                // loaded the far clouds still went round once — the maps, valid from the menu, took the battle's clouds
                // in slices, the near one 16 frames on, the far one 32; the panorama took each new map a slice a frame)
                nearBuilt = farFront = anvilBuilt = default; nearSlice = 0; farSlice = 0;
            }
            else { from = look; blend = 0f; }
            Debug.Log($"[Weather] clouds → {w.Selection}: {target}" + (blend < 1f ? $" (over {transition:F0} s)" : ""));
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
            pass.airDrift = drift;   // the panorama's slices found again where the air took their clouds
            pass.divisor = Mathf.Max(marchDivisor, 1);
            // the panorama (issue #58): up to the angle the tallest top shows at past its distance (no clouds above it there)
            pass.pano = panorama && !thriftNow && panoDistance < farReach;
            pass.panoDistance = panoDistance;
            pass.panoSlices = panoSlices;   // (its top: LateUpdate)
            if (!sweepNoDraw) data.scriptableRenderer.EnqueuePass(pass);
        }

        // The dispatches in a named sample so the GPU time of each is known (CloudGpuTimers); mips — its texture's mip
        // chain made inside the same sample. Run at once: the compute's parameters are set on it just before
        CommandBuffer timedCmd;
        // What the compute dispatched last frame (issue #58: the spike log, CloudGpuTimers)
        readonly System.Text.StringBuilder built = new System.Text.StringBuilder();
        public string BuiltNow => built.Length > 0 ? built.ToString() : "-";

        void TimedDispatch(ProfilingSampler sampler, int kernel, int gx, int gy, RenderTexture mips = null)
        {
            built.Append(built.Length > 0 ? "+" : "").Append(sampler.name.Replace("Clouds ", "").Replace(" ", ""));
            timedCmd ??= new CommandBuffer { name = "Clouds Compute" };
            timedCmd.Clear();
            using (new ProfilingScope(timedCmd, sampler))
            {
                timedCmd.DispatchCompute(cs, kernel, gx, gy, 1);
                if (mips != null) timedCmd.GenerateMips(mips);
            }
            Graphics.ExecuteCommandBuffer(timedCmd);
        }

        /// <summary>The cumulonimbus round the camera to the log (issue #58: a perf view pointed at one): distance and
        /// the -captureView angle from the sun's bearing.</summary>
        public void LogStorms(Vector3 eye, float sunBearing) { stormLog = (eye, sunBearing); stormLogFrame = Time.frameCount + 2; }
        (Vector3 eye, float bearing)? stormLog;
        int stormLogFrame;   // a frame or two on: the cumulonimbus placed for a reseed done this frame

        void WriteStormLog(Vector3 eye, float sunBearing)
        {
            var list = new System.Collections.Generic.List<(float dist, string text)>();
            for (int i = 0; i < storms.Sent; i++)
            {
                storms.ReadCell(i, out var air, out float radius, out float presence);
                if (presence <= 0f) continue;
                var d = air + drift - new Vector2(eye.x, eye.z);
                float view = Mathf.DeltaAngle(0f, Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg - sunBearing);
                list.Add((d.magnitude, $"{d.magnitude / 1000f:F0} km at view {view:F0}° (r {radius / 1000f:F1} km)"));
            }
            list.Sort((a, b) => a.dist.CompareTo(b.dist));
            var sb = new System.Text.StringBuilder($"[Weather] cumulonimbus nearest the camera ({list.Count}):");
            for (int i = 0; i < Mathf.Min(6, list.Count); i++) sb.Append(i == 0 ? " " : "; ").Append(list[i].text);
            Debug.Log(sb.ToString());
        }

        /// <summary>
        /// The clouds from a seed (-captureCloudSeed, issue #58): their clock and the point of the air over the camera,
        /// so a perf scene meets the same clouds in every run, whatever the map; another seed, other clouds. The maps are
        /// built afresh on the next frame.
        /// </summary>
        public void Reseed(int seed, Vector3 camera)
        {
            var rng = new System.Random(seed * 7919 + 13);
            clock = (float)rng.NextDouble() * life * 8f;
            // the cumulonimbus' pattern repeats every 320 km (StormCells): any point of one tile
            var air = new Vector2((float)rng.NextDouble(), (float)rng.NextDouble()) * 320000f;
            drift = new Vector2(camera.x, camera.z) - air;
            billowShift = new Vector3(-drift.x, -rise * clock, -drift.y);
            nearBuilt = farFront = anvilBuilt = default; nearSlice = 0;
            farSlice = 0;
            Debug.Log($"[Weather] clouds seed {seed}: clock {clock:F0} s, air over the camera {air.x:F0}, {air.y:F0} m");
        }

        void LateUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Clouds");
            CloudGpuTimers.Tick(this);
            built.Clear();
            if (!skyChecked)
            {
                var sky = FindAnyObjectByType<WeatherSky>();
                haveSky = sky != null;
                sunLight = sky != null ? sky.sun : null;
                skyChecked = true;
            }
            var cam = Camera.main;
            on = show && haveSky && cam != null;
            if (!on) { RainReady = false; Shader.SetGlobalVector(ShadowRectId, Vector4.zero); Shader.SetGlobalVector(ReflectId, Vector4.zero); return; }

            float dt = probeFreeze ? 0f : Time.deltaTime;
            if (blend < 1f)
            {
                blend = Mathf.Min(1f, blend + Time.unscaledDeltaTime / Mathf.Max(transition, 0.01f));
                look = CloudLook.Lerp(from, target, Mathf.SmoothStep(0f, 1f, blend));
            }
            if (cloudsLive) clock += dt * lifeSpeed;   // static clouds: their clock stands, the air still drifts
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                Vector3 v = WindSystem.DirToVector(wind.MeanDirection) * (wind.baseSpeed * driftWind * driftSpeed);
                drift += new Vector2(v.x, v.z) * dt;
                pass.airStep = new Vector3(v.x, 0f, v.z) * dt;
                billowShift -= new Vector3(v.x, 0f, v.z) * dt;
            }
            billowShift.y -= rise * lifeSpeed * dt;

            // A clear sky (no coverage, no cumulonimbus, no anvils): no maps, no march (2026-12-09: ~1.3 ms for an empty
            // sky — the maps 0.85, the march 0.5). The clock and the drift go on; the maps are built whole when clouds
            // come back
            if (look.coverage <= 0.001f && look.storms <= 0f && look.anvils <= 0f)
            {
                on = RainReady = false;
                nearBuilt = farFront = anvilBuilt = default; nearSlice = 0;
                farSlice = 0;
                Shader.SetGlobalVector(ShadowRectId, Vector4.zero);
                Shader.SetGlobalVector(ReflectId, Vector4.zero);
                return;
            }

            Vector3 c = cam.transform.position;
            // The maps follow the camera in whole texels of the drifting air (2026-12-09, the user: on the cumulonimbus
            // noise balls popped in and out over a few frames as the air drifted, only then): whole texels of the world
            // set each build's texels on other points of the air, the coverage there changed a little — and on a tall
            // cloud the 3D levels' threshold takes that × 1/k (~6–7). Now a texel stays on its point of the air
            float range = maxDistance;
            float texel = 2f * range / MapSize;
            var mapCorner = AirSnap(new Vector2(c.x, c.z), texel, range);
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
            // The cumulonimbus: in the air (it drifts), the copy of their tile nearest the camera; the march's and the
            // shadow's ceiling at the tallest of them
            storms.Update(look.storms, look.stormSize, look.anvils, new Vector2(c.x, c.z) - drift, look.baseHeight, layer.y, Mathf.Max(farDistance, maxDistance));
            storms.Bind(cs);
            if (stormLog.HasValue && Time.frameCount >= stormLogFrame) { WriteStormLog(stormLog.Value.eye, stormLog.Value.bearing); stormLog = null; }
            var storm = new Vector4(storms.Tallest, 0f, 1f, 0f);   // z 1: the cumulonimbus with the coarse 3D level
            cs.SetVector(StormId, storm);
            Shader.SetGlobalVector(StormId, storm);
            var mapParams = new Vector4(look.coverage, Mathf.Max(look.cellSize, 100f), clock, Mathf.Max(life, 1f));
            // The maps cheaper (2026-12-09, ~2.4 ms for both every frame): the near one every 4th frame (was every 2nd;
            // the user's measurement: the maps ~0.85–1.3 ms, a steady share of every frame), the far one a
            // slice (1/8) a frame into a second texture, shown once whole. A map shown between its builds drifts with
            // the air: its corner moves by the air's drift since it was built (under half a texel a frame)
            int gm = MapSize / 8;
            var rain = RainEffect.Instance;
            bool raining = rain != null && rain.On;
            // In the snow the clouds are hardly seen (2026-12-11, the user): the maps built half as often, the far one not
            // at all once it is there (nothing is marched that far), the march shorter and coarser, its light simpler
            bool thrift = rain != null && rain.Snows;
            if (raining && !RainReady) nearBuilt = default;   // just begun: its map at once
            if (builtLive != cloudsLive) { builtLive = cloudsLive; nearBuilt = farFront = default; }
            if (!raining) RainReady = false;
            // ... in slices too (issue #58, 2026-12-12: built whole every 4th frame it was +1.4–1.7 ms in that frame, up
            // to 3–5 in the snow — the frame time shook): a quarter a frame into nearBack, shown once whole — the same
            // 4 frames a build, the cost spread evenly. The first time (or after a reset) all of it at once
            if (!nearBuilt.valid)
            {
                PanoRedraw("near map built whole");   // new clouds (a battle's weather, a seed): the panorama drawn again whole
                nearSlice = 0;
                do NearSlice(mapRect, mapParams, gm, raining ? rain : null); while (nearSlice != 0);
            }
            else if (cloudsLive ? !thrift || (Time.frameCount & 1) == 0   // the snow: every 2nd frame, a build in 8
                     : nearSlice != 0 || blend < 1f || mapParams != nearCycleParams
                       || (new Vector2(c.x, c.z) - nearBuilt.CentreNow(drift)).sqrMagnitude > NearMove * NearMove)
                NearSlice(mapRect, mapParams, gm, raining ? rain : null);
            else if (!cloudsLive && raining && Time.time - rainBuiltAt > RainRefresh)
            {   // the rain map alone, from the shown near map (its cycle's square and drift: no cycle is under way)
                cs.SetVector(MapParamsId, nearCycleParams);
                cs.SetVector(MapDriftId, nearCycleDrift);
                cs.SetVector(MapRectId, nearCycleRect);
                BuildRain(rain, gm);
            }
            mapRect = NearRect = nearBuilt.Now(drift);
            // static, the map off the camera by up to NearMove: the near band ends that much sooner (inside the map)
            float nearOff = (new Vector2(c.x, c.z) - nearBuilt.CentreNow(drift)).magnitude;
            cs.SetVector(MapRectId, mapRect);

            // The far map: the same clouds over a wider square, for the clouds past the near one
            float fRange = Mathf.Max(farDistance, range);
            float fTexel = 2f * fRange / MapSize;
            var farCorner = AirSnap(new Vector2(c.x, c.z), fTexel, fRange);
            var farRect = new Vector4(farCorner.x, farCorner.y, 1f / (2f * fRange), 0f);
            {   // the far map
                // The first time (or after a long jump of the camera) all of it at once, else a slice
                bool whole = !farFront.valid || (new Vector2(c.x, c.z) - farFront.Centre).sqrMagnitude > FarJump * FarJump;
                if (whole) { farSlice = 0; PanoRedraw("far map built whole"); }
                // (while the look changes or a cycle is begun it goes on: an old weather's map is not to stay)
                bool farDue = cloudsLive ? !thrift : mapParams != farCycleParams
                              || (new Vector2(c.x, c.z) - farFront.CentreNow(drift)).sqrMagnitude > FarMove * FarMove;
                if (whole || farDue || blend < 1f || farSlice != 0)
                    do FarSlice(farRect, mapParams, gm); while (whole && farSlice != 0);
            }
            farRect = farFront.Now(drift);

            // The anvils' map: over the far square, in the air. They do not change with time, only drift: rebuilt whole
            // every 8th frame (the wind's turn, the knobs, the camera moved on) and shown drifted between
            bool anyAnvil = storms.Anvils > 0f && storms.Sent > 0;
            if (anyAnvil && ((Time.frameCount & 7) == 0 || !anvilBuilt.valid))
            {
                // (their first map, not the rebuilds every 8th frame: those only drift them, the slices take that)
                if (!anvilBuilt.valid) PanoRedraw("anvils' map made");
                Vector3 w3 = wind != null ? WindSystem.DirToVector(wind.MeanDirection) : Vector3.right;   // the drift's way
                var wd = new Vector2(w3.x, w3.z);
                cs.SetVector(AnvilWindId, wd.sqrMagnitude > 1e-6f ? wd.normalized : Vector2.right);
                cs.SetVector(MapDriftId, drift);
                cs.SetVector(MapRectId, new Vector4(farCorner.x, farCorner.y, 1f / (2f * fRange), 0f));
                cs.SetTexture(kAnvils, AnvilOutId, anvilMap);
                TimedDispatch(CloudGpuTimers.Anvils, kAnvils, gm, gm);
                anvilBuilt = new BuiltMap(new Vector4(farCorner.x, farCorner.y, 1f / (2f * fRange), 0f), drift);
            }
            if (!anyAnvil && anvilBuilt.valid) { anvilBuilt = default; PanoRedraw("anvils gone"); }
            Shader.SetGlobalTexture(AnvilMapId, anvilMap);
            var anvilRect = anvilBuilt.valid ? anvilBuilt.Now(drift) : Vector4.zero;
            float anvilTop = look.baseHeight + storms.Tallest;
            var anvilInfo = new Vector4(anvilBuilt.valid ? 1f : 0f, storms.AnvilLow, anvilTop, anvilTop - 1500f);
            Shader.SetGlobalVector(AnvilRectId, anvilRect);
            Shader.SetGlobalVector(AnvilInfoId, anvilInfo);

            // The shadow on the sea: the clouds', and the anvils' (after their map)
            cs.SetVector(MapRectId, mapRect);
            // Every 2nd frame (2026-12-10): pays for the wider map, the clouds drift under a metre a frame
            if (!sweepNoShadow && ((Time.frameCount & (thrift ? 3 : 1)) == (thrift ? 2 : 0) || shadowRect.w < 0.5f))   // (not the near map's frame)
            {
                cs.SetVector(CsShadowRectId, new Vector4(shadowCorner.x, shadowCorner.y, sTexel, shadowStrength));
                cs.SetVector(SunDirId, toSun);
                cs.SetVector(AnvilRectId, anvilRect);
                cs.SetVector(AnvilInfoId, anvilInfo);
                cs.SetTexture(kShadow, MapId, map);
                cs.SetTexture(kShadow, FarMapId, farMap);   // a low sun's slant reaches past the near map
                cs.SetVector(FarRectId, farRect);
                cs.SetTexture(kShadow, AnvilMapId, anvilMap);
                cs.SetTexture(kShadow, ShadowOutId, shadow);
                bool rainShade = RainReady && RainMap != null && rain != null;
                cs.SetTexture(kShadow, RainMapId, rainShade ? RainMap : Texture2D.blackTexture);
                cs.SetVector(RainShadeId, rainShade ? rain.ShadeParams : Vector4.zero);
                cs.SetVector(RainShadeSigmaId, rainShade ? rain.ShadeSigma : Vector4.zero);
                int gs = ShadowSize / 8;
                TimedDispatch(CloudGpuTimers.Shadow, kShadow, gs, gs, shadow);
                shadowRect = new Vector4(shadowCorner.x, shadowCorner.y, 1f / (2f * shadowRange), 1f);
            }

            Shader.SetGlobalTexture(MapId, map);
            Shader.SetGlobalTexture(FarMapId, farMap);
            Shader.SetGlobalVector(FarRectId, farRect);
            farReach = Mathf.Min(thrift ? Mathf.Min(fRange, 1000f * (rain.mode == RainMode.Blizzard ? rain.snow.cloudsBlizzard : rain.snow.cloudsSnow)) : fRange,
                                 sweepMaxT > 0f ? sweepMaxT : float.MaxValue);
            thriftNow = thrift;
            Shader.SetGlobalVector(FarId, new Vector4(range * 0.8f - nearOff, range * 0.98f - nearOff, farReach, 0f));
            Shader.SetGlobalTexture(DetailId, detail);
            Shader.SetGlobalTexture(ErosionId, erosionTex);
            Shader.SetGlobalVector(WispId, new Vector4(Mathf.Max(wispReach, 0.001f), wispDensity, 0f, 0f));
            Shader.SetGlobalFloat(DeepSkipId, erosionDeepSkip ? 1f : 0f);
            Shader.SetGlobalVector(ErodeId, new Vector4(1f / Mathf.Max(erosionTile, 1f), erosion, Mathf.Max(erosionFade, 1f), erosionWarp));
            Shader.SetGlobalVector(MapRectId, mapRect);
            Shader.SetGlobalVector(LayerId, layer);
            Shader.SetGlobalVector(BaseId, cloudBase);
            Shader.SetGlobalVector(NoiseScaleId, new Vector4(1f / Mathf.Max(towerTile, 1f), 1f / Mathf.Max(smallTowerTile, 1f), 1f / Mathf.Max(billowTile, 1f), 0f));
            Shader.SetGlobalVector(NoiseAmountId, new Vector4(look.towers, look.smallTowers, look.billows, baseRounding));
            Shader.SetGlobalVector(NoiseFadeId, new Vector4(Mathf.Max(smallTowerFade, 1f), Mathf.Max(billowFade, 1f), Mathf.Max(nearSharpness, edgeSharpness), Mathf.Max(sharpnessFade, 1f)));
            Shader.SetGlobalVector(NoiseOffsetId, billowShift);
            Shader.SetGlobalTexture(ShadowMapId, shadow);
            Shader.SetGlobalVector(ShadowRectId, sweepNoShadow ? Vector4.zero : shadowRect);
            material.SetVector(RayId, new Vector4(maxDistance, Mathf.Max(look.hazeDistance, 1f), brightness, Mathf.Clamp(stepShare * (thrift ? 1.5f : 1f), 0.005f, 0.2f)));
            material.SetVector(LightId, new Vector4(forwardG, backG, backShare, ambient));
            material.SetVector(DetailLightId, new Vector4(Mathf.Max(detailShadow, 0f), multiScatter, nearSteps, Mathf.Max(midShadow, 0f)));
            material.SetFloat(LightEveryId, thrift ? 4f : Mathf.Max(lightEvery, 1));
            material.SetFloat(LightSimpleId, thrift || sweepLightSimple ? 1f : 0f);
            material.SetFloat(ThinStepId, Mathf.Max(thinStep, 1f));
            material.SetFloat(ThinEmptyId, thinEmptyOnly ? 1f : 0f);
            if (heat > 0) material.EnableKeyword("CLOUD_HEAT"); else material.DisableKeyword("CLOUD_HEAT");
            material.SetFloat(HeatId, heat);
            material.SetVector(LodId, new Vector4(Mathf.Max(nearLight, 1f), Mathf.Max(farLight, nearLight), Mathf.Clamp(fineStepShare * (thrift ? 1.6f : 1f), 0.001f, 0.05f), creviceDark));

            // The light, given straight (a full-screen draw has no per-object probe or light setup of its own)
            if (sunLight != null)
            {
                Color sc = sunLight.color.linear * sunLight.intensity;
                material.SetVector(SunColorId, new Vector4(sc.r, sc.g, sc.b, 0f));
                material.SetVector(CloudSunDirId, -sunLight.transform.forward);
            }
            RenderSettings.ambientProbe.Evaluate(Up, probe);
            material.SetVector(AmbientId, new Vector4(probe[0].r, probe[0].g, probe[0].b, 0f));
            // The panorama drawn again whole when what lights it or where its rows lie has changed (2026-12-12, the user:
            // at the start it was drawn under the menu's sun and another height, its slices then laid side by side
            // with the old ones — a seam and white far clouds at dusk for ~4 s)
            {
                var sunNow = sunLight != null ? (Vector4)(sunLight.color.linear * sunLight.intensity) : Vector4.zero;
                var dirNow = sunLight != null ? -sunLight.transform.forward : Vector3.up;
                var ambNow = (Vector4)probe[0];
                float Rel(Vector4 a, Vector4 b) => (a - b).magnitude / Mathf.Max(b.magnitude, 1e-3f);
                // Its top here, not in OnCamera (2026-12-12: compared here, it was the last frame's — a second whole draw a
                // frame late): this frame's look and cumulonimbus
                pass.panoTop = Mathf.Atan2(look.baseHeight + storms.Tallest + 500f, panoDistance);   // (from the sea: the camera's height would move its rows)
                // (not while the weather blends: it changes every frame then, each new march taken whole; once it ends, here)
                bool lit = Vector3.Angle(dirNow, panoSunDir) > 0.5f || Rel(sunNow, panoSun) > 0.03f || Rel(ambNow, panoAmb) > 0.03f;
                bool top = Mathf.Abs(pass.panoTop - panoTopDrawn) > 0.002f;
                if (blend >= 1f && (lit || top))
                {
                    PanoRedraw(lit ? "light changed" : "its top moved");
                    panoSunDir = dirNow; panoSun = sunNow; panoAmb = ambNow; panoTopDrawn = pass.panoTop;
                }
            }

            // The undersides as the sea mirrors them: what the march gives a base — the sky's light from below (× 0.6),
            // dimmed by the cloud above, and the sun deep through it (its weakest scattering order) — in the sky's units
            float depth = look.thickness * look.extinction;
            Color under = probe[0] * (0.6f * ambient * Mathf.Exp(-depth * 0.06f));
            if (sunLight != null) under += sunLight.color.linear * sunLight.intensity * (0.25f * Mathf.Exp(-depth * 0.06f));
            under *= Shader.GetGlobalFloat(SkyLookId) * brightness;
            Shader.SetGlobalVector(ReflectId, sweepNoReflect ? Vector4.zero : new Vector4(under.r, under.g, under.b, 1f / Mathf.Max(look.hazeDistance, 1f)));
        }

        /// <summary>The rain's map from the near map just built (its square and drift are set on the compute).</summary>
        void BuildRain(RainEffect rain, int gm)
        {
            if (RainMap == null)
            {
                RainMap = Map2D(MapSize, RenderTextureFormat.ARGBHalf, TextureWrapMode.Clamp, "Rain Map", true);
                Shader.SetGlobalTexture(RainMapId, RainMap);
            }
            cs.SetVector(RainParamsId, rain.MapParams(look.coverage));
            cs.SetVector(RainWallId, rain.WallParams);
            cs.SetVector(RainUnevenId, rain.UnevenParams);
            cs.SetVector(RainShowersId, rain.ShowersParams(look.coverage));
            cs.SetVector(RainNearId, rain.NearParams);
            cs.SetFloat(SnowRegionId, Mathf.Max(rain.snow.region, 100f));
            cs.SetVector(SnowParamsId, rain.SnowParams(look.coverage));
            cs.SetTexture(kRain, MapId, map);
            cs.SetTexture(kRain, RainOutId, RainMap);
            TimedDispatch(CloudGpuTimers.RainMap, kRain, gm, gm, RainMap);
            RainReady = true;
            rainBuiltAt = Time.time;
            // Is there any rain on the map at all? Read back a 32 px level of it (a few frames late; a new shower comes in
            // at the map's far edge). Without rain RainEffect skips its pass: in dry weather it marched 24 steps over
            // the screen every frame for far showers that were not there (PerfSweep 2026-12-10: 0.25 ms of GPU)
            if (!rainProbePending && SystemInfo.supportsAsyncGPUReadback && !SailingGame.Core.Looks.Off)
            {
                rainProbePending = true;
                rainProbeAsked = nearBuilt;
                rainProbeDone ??= OnRainProbe;
                AsyncGPUReadback.Request(RainMap, Mathf.Max(0, RainMap.mipmapCount - 6), TextureFormat.RGBAFloat, rainProbeDone);
            }
        }

        /// <summary>The rain map has rain somewhere (true until its first read-back: draw rather than miss).</summary>
        public bool RainAny { get; private set; } = true;
        bool rainProbePending, rainProbeLogged;
        System.Action<AsyncGPUReadbackRequest> rainProbeDone;
        // The probe's coarse copy of the rain map (r weak, g heavy; its square as built) for RainAt: the sound of the rain
        Vector2[] rainProbe;
        int rainProbeSize;
        BuiltMap rainProbeAsked, rainProbeMap;

        /// <summary>
        /// How hard it rains round a world point (x weak, y heavy, 0..1): the share of rain over ~2.5 km about it, from the
        /// probe's coarse copy of the rain map (a few frames late). Zero without rain or off the map. GameAudio's rain.
        /// </summary>
        public Vector2 RainAt(Vector3 world)
        {
            if (!RainReady || rainProbe == null || !rainProbeMap.valid) return Vector2.zero;
            Vector4 r = rainProbeMap.Now(drift);
            float u = (world.x - r.x) * r.z * rainProbeSize - 0.5f, v = (world.z - r.y) * r.z * rainProbeSize - 0.5f;
            int x0 = Mathf.FloorToInt(u), y0 = Mathf.FloorToInt(v);
            float fx = u - x0, fy = v - y0;
            Vector2 Px(int x, int y) => x < 0 || y < 0 || x >= rainProbeSize || y >= rainProbeSize ? Vector2.zero : rainProbe[y * rainProbeSize + x];
            return Vector2.Lerp(Vector2.Lerp(Px(x0, y0), Px(x0 + 1, y0), fx), Vector2.Lerp(Px(x0, y0 + 1), Px(x0 + 1, y0 + 1), fx), fy);
        }

        void OnRainProbe(AsyncGPUReadbackRequest req)
        {
            rainProbePending = false;
            if (req.hasError) { RainAny = true; return; }
            var px = req.GetData<Vector4>();
            if (rainProbe == null || rainProbe.Length != px.Length) rainProbe = new Vector2[px.Length];
            rainProbeSize = req.width;
            rainProbeMap = rainProbeAsked;
            float most = 0f;
            for (int i = 0; i < px.Length; i++)
            {
                most = Mathf.Max(most, Mathf.Max(px[i].x, px[i].y));   // r weak, g heavy
                rainProbe[i] = new Vector2(Mathf.Clamp01(px[i].x), Mathf.Clamp01(px[i].y));
            }
            bool any = most > 1e-5f;
            if (any != RainAny || !rainProbeLogged)
                Debug.Log(any ? "[Rain] rain on the map: the rain pass draws" : "[Rain] no rain anywhere on the map: the rain pass is skipped while it is dry");
            rainProbeLogged = true;
            RainAny = any;
        }

        /// <summary>A map's corner round the camera, on whole texels of the air as it has drifted now.</summary>
        Vector2 AirSnap(Vector2 cam, float texel, float range)
        {
            Vector2 a = cam - drift;
            return new Vector2(Mathf.Floor(a.x / texel) * texel, Mathf.Floor(a.y / texel) * texel) + drift - Vector2.one * range;
        }

        // A map as last built: its square and the air's drift then
        readonly struct BuiltMap
        {
            readonly Vector4 rect;
            readonly Vector2 drift;
            public readonly bool valid;
            public BuiltMap(Vector4 rect, Vector2 drift) { this.rect = rect; this.drift = drift; valid = true; }
            /// <summary>The centre of its square as built, world xz.</summary>
            public Vector2 Centre => new Vector2(rect.x, rect.y) + Vector2.one * (0.5f / rect.z);
            public Vector2 CentreNow(Vector2 driftNow) => Centre + driftNow - drift;   // drifted with the air since
            /// <summary>Its square now: moved with the air since it was built.</summary>
            public Vector4 Now(Vector2 driftNow) => new Vector4(rect.x + driftNow.x - drift.x, rect.y + driftNow.y - drift.y, rect.z, rect.w);
        }
        BuiltMap nearBuilt, farFront, anvilBuilt;

        // The far map in slices: a cycle of FarSlices frames builds it into farBack from one snapshot (its square, the
        // air's drift, the clock, the look, taken at the cycle's start, so the slices fit), then it is shown
        int FarSlices => cloudsLive ? 8 : 32;
        float farBuiltAt, nearBuiltAt;
        bool builtLive;   // the mode the maps were built in: flipped (F11, a dev knob) — both built whole at once
        const float FarJump = 20000f;   // the camera moved this far from the shown far map: build it whole, m
        int farSlice, farCycleSlices;
        Vector4 farCycleRect, farCycleParams, farCycleGrid;
        Vector2 farCycleDrift;

        int NearSlices => cloudsLive ? 4 : 16;
        int nearSlice, nearCycleSlices;   // the cycle's slice count, kept to its end (the toggle flipped mid-cycle)
        Vector4 nearCycleRect, nearCycleParams, nearCycleGrid;
        Vector2 nearCycleDrift;

        // The panorama drawn again whole when a map built in slices shows other clouds than the one before it (2026-12-12):
        // a weather's blend ended (its last cycle begun after it), not the routine builds as the camera moves on (the same
        // clouds; the slices take those). Coverage, cell size, life — not the clock: alive, it runs every frame
        Vector4 nearShownParams, farShownParams;
        bool nearCycleFinal, farCycleFinal;   // the cycle begun with the weather settled (no blend)
        static bool NewClouds(Vector4 a, Vector4 b) => a.x != b.x || a.y != b.y || a.w != b.w;

        /// <summary>The panorama drawn whole on the next pass (CloudsRenderPass), the reasons to its log line.</summary>
        void PanoRedraw(string why)
        {
            pass.panoWhy = pass.panoRedraw && pass.panoWhy != null ? pass.panoWhy + ", " + why : why;
            pass.panoRedraw = true;
        }

        void NearSlice(Vector4 rect, Vector4 mapParams, int gm, RainEffect rain)
        {
            if (nearSlice == 0)
            {
                nearCycleRect = rect; nearCycleParams = mapParams; nearCycleDrift = drift; nearCycleSlices = NearSlices; nearCycleFinal = blend >= 1f;
                nearCycleGrid = BuildGrid(grid, new Vector2(rect.x, rect.y), mapParams, drift);
            }
            cs.SetVector(MapParamsId, nearCycleParams);
            cs.SetVector(MapDriftId, nearCycleDrift);
            cs.SetVector(MapRectId, nearCycleRect);
            cs.SetVector(GridOriginId, nearCycleGrid);
            cs.SetTexture(kMap, GridId, grid);
            int rows = MapSize / nearCycleSlices;
            cs.SetInt(MapRow0Id, nearSlice * rows);
            cs.SetTexture(kMap, MapOutId, nearBack);
            TimedDispatch(CloudGpuTimers.MapNear, kMap, gm, rows / 8);
            if (++nearSlice < nearCycleSlices) return;
            nearSlice = 0;
            if (nearBuilt.valid && nearCycleFinal && NewClouds(nearCycleParams, nearShownParams)) PanoRedraw("near map: new clouds");
            nearShownParams = nearCycleParams;
            (map, nearBack) = (nearBack, map);
            nearBuilt = new BuiltMap(nearCycleRect, nearCycleDrift);
            nearBuiltAt = Time.time;
            if (rain != null) BuildRain(rain, gm);   // from the new map, with its square and drift (set above)
        }

        void FarSlice(Vector4 rect, Vector4 mapParams, int gm)
        {
            if (farSlice == 0)
            {
                farCycleRect = rect; farCycleParams = mapParams; farCycleDrift = drift; farCycleSlices = FarSlices; farCycleFinal = blend >= 1f;
                farCycleGrid = BuildGrid(farGrid, new Vector2(rect.x, rect.y), mapParams, drift);
            }
            cs.SetVector(MapParamsId, farCycleParams);
            cs.SetVector(MapDriftId, farCycleDrift);
            cs.SetVector(MapRectId, farCycleRect);
            cs.SetVector(GridOriginId, farCycleGrid);
            cs.SetTexture(kMap, GridId, farGrid);
            int rows = MapSize / farCycleSlices;
            cs.SetInt(MapRow0Id, farSlice * rows);
            cs.SetTexture(kMap, MapOutId, farBack);
            TimedDispatch(CloudGpuTimers.MapFar, kMap, gm, rows / 8);
            if (++farSlice < farCycleSlices) return;
            farSlice = 0;
            if (farFront.valid && farCycleFinal && NewClouds(farCycleParams, farShownParams)) PanoRedraw("far map: new clouds");
            farShownParams = farCycleParams;
            (farMap, farBack) = (farBack, farMap);
            farFront = new BuiltMap(farCycleRect, farCycleDrift);
            farBuiltAt = Time.time;
        }

        // The clusters at the cells' corners for a map's square (the compute's ClusterGrid): the cells its texels can
        // reach — the air drifted, the outlines bent up to ±1.26 km, the 3×3 search one cell further
        const int GridSide = 256;
        const float GridBend = 1260f + 200f;
        RenderTexture grid, farGrid;   // the near map's and the far one's (the far one lives through a cycle)

        /// <summary>Builds a map's cluster grid and binds it for the map; gives the grid's origin.</summary>
        Vector4 BuildGrid(RenderTexture target, Vector2 corner, Vector4 mapParams, Vector2 airDrift)
        {
            float size = mapParams.y, small = size * 0.45f;
            Vector2 lo = corner - airDrift - Vector2.one * GridBend;
            var origin = new Vector4(
                Mathf.Floor(lo.x / size) - 1f, Mathf.Floor(lo.y / size) - 1f,
                Mathf.Floor((lo.x + 333f) / small) - 1f, Mathf.Floor((lo.y + 333f) / small) - 1f);
            cs.SetVector(GridOriginId, origin);
            cs.SetVector(MapParamsId, mapParams);
            cs.SetTexture(kGrid, GridOutId, target);
            cs.SetTexture(kMap, GridId, target);
            // Cells past the grid's side (very small cells) are worked out in the map itself, as before
            TimedDispatch(CloudGpuTimers.Grid, kGrid, GridSide * 2 / 8, GridSide / 8);
            return origin;
        }

        static RenderTexture Grid2D(string name)
        {
            var t = new RenderTexture(GridSide * 2, GridSide, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = true, filterMode = FilterMode.Point, name = name,
            };
            t.Create();
            return t;
        }

        static RenderTexture Map2D(int size, RenderTextureFormat format, TextureWrapMode wrap, string name, bool mips = false)
        {
            var t = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = true, wrapMode = wrap, filterMode = FilterMode.Bilinear, name = name,
                useMipMap = mips, autoGenerateMips = false,
            };
            t.Create();
            return t;
        }
    }
}
