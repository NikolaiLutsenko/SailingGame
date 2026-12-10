using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>What rain falls where there are clouds enough for it (it makes no clouds of its own).</summary>
    public enum RainMode { None, Weak, Heavy, Storm }

    /// <summary>
    /// The rain (task F): its mode (the precipitation ring) and one knob (F11 → Rain strength), and the pass that draws it (RainPass). Where it rains is one
    /// map on the GPU (WeatherClouds.compute → Rain, built with the clouds' near map): everything reads that map. Only a
    /// look; made by itself at start. MECHANICS.md M17.9.
    /// </summary>
    public class RainEffect : MonoBehaviour
    {
        public static RainEffect Instance { get; private set; }

        public RainMode mode = RainMode.None;
        [Tooltip("Off: neither the map nor the pass (to compare the frame's time)")]
        public bool show = true;

        [Header("How far one sees through it, km (2.9 / extinction: 5.5% of the light is left)")]
        public float seeWeak = 30f;
        public float seeMedium = 8f, seeStrong = 6f, seeWall = 3f;

        [Tooltip("How strong all of it is: × the rain's density in the air and the drops round the camera (F11); 0 — no rain")]
        [Range(0f, 2f)] public float strength = 1f;

        [Header("Showers")]
        [Tooltip("In dry weather: the cumulonimbus far off rain, for the view only; nearing the player they fade away")]
        public bool far = true;
        [Tooltip("... none nearer than x, whole from y, km")]
        public Vector2 farKm = new Vector2(5f, 8f);
        // By the mode (2026-12-10, the user): None, Weak, Heavy, Storm. Besides what falls from the cumulonimbus: dry
        // weather — strong, far off only; weak and heavy rain — strong; a thunderstorm — walls
        [Tooltip("The share of the map under strong showers of any clouds, by the mode")]
        public float[] showers = { 0f, 0f, 0.10f, 0.25f };

        [Header("Look")]
        [Tooltip("The share of the map under weak rain, by the mode (a black and white noise over the clouds: no more than there are)")]
        public float[] weakShare = { 0f, 0.4f, 0.4f, 0.6f };
        [Tooltip("How much darker the rain is than the cloud it falls from: 0 — of its colour, 1 — black, −1 — twice as bright")]
        [Range(-1f, 1f)] public float dark = 0.2f;
        [Tooltip("Virga: how much the streaks thin out from the cloud down, where they do not reach the sea in full; below 0 — they thicken")]
        [Range(-1f, 1f)] public float virga = 0f;
        [Tooltip("The fine streaks: 0 — none, 1 — strong, 3 — the strongest")]
        [Range(0f, 3f)] public float streaks = 1f;
        [Tooltip("A streak's width, × ~1.1° of the view")]
        [Range(0.2f, 5f)] public float streakWidth = 1.6f;
        [Tooltip("How fast the streaks slide down, m/s (real rain falls at ~8; from kilometres away that barely moves)")]
        [Range(0f, 100f)] public float fallSpeed = 25f;
        [Tooltip("How many drops fall round the camera")]
        [Range(0f, 3f)] public float dropAmount = 1f;
        [Tooltip("How uneven a storm's rain is: 0 — the same all over, 1 — one side pours, the other is a thin virga")]
        [Range(0f, 1.5f)] public float uneven = 1f;
        [Tooltip("How dark the rain's shade on the sea and the ships is: under a downpour always, and along a low sun's way through the rain")]
        [Range(0f, 1f)] public float shade = 1f;
        [Tooltip("How much less the sea mirrors the sun in the heaviest rain (the sky — 0.45 of it); less in a lighter one")]
        [Range(0f, 1f)] public float seaDull = 0.9f;
        [Tooltip("How far the rain falls behind its cloud in a strong wind (12 m/s), as a mean slant, degrees")]
        [Range(0f, 70f)] public float slant = 30f;
        [Tooltip("The fall's shape: 0 — a straight slant, 1 — an arc (2, 3 — a sharper one), upright under the cloud and bent more and more below " +
                 "(the wind weakens toward the sea, so the drops fall behind faster there)")]
        [Range(0f, 3f)] public float bend = 1f;

        [Header("Rainbow (M17.12)")]
        [Tooltip("How bright it is; 0 — none")]
        [Range(0f, 3f)] public float rainbow = 1f;
        const float RainbowLight = 0.1f;   // the bow's brightest colour in solid rain, × the sun's light

        /// <summary>The rainbow now, 0..: none with the sun too high for it or under an overcast (its light, fading and
        /// reddening as it sets, does the rest).</summary>
        float RainbowNow(Vector3 toSun, WeatherClouds clouds)
        {
            float height = Mathf.Asin(Mathf.Clamp(toSun.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (rainbow <= 0f || height >= Rainbow.HighestSun) return 0f;
            float gaps = 1f - CloudLook.Overcastness(clouds.look.Grey());
            return rainbow * RainbowLight * gaps;
        }

        /// <summary>Downwind, the wind's speed, and the mean slant of the fall (m aside per m down).</summary>
        void Fall(out Vector3 downwind, out float speed, out float tilt)
        {
            downwind = Vector3.right;
            speed = 0f;
            var wind = WindSystem.Instance;
            if (wind != null) { downwind = WindSystem.DirToVector(wind.MeanDirection); speed = wind.baseSpeed; }
            // A third of the slant even in a light wind: the air higher up always moves faster than at the sea
            tilt = Mathf.Tan(Mathf.Deg2Rad * Mathf.Min(slant, 80f) * Mathf.Lerp(0.35f, 1f, speed / 12f));
        }

        /// <summary>For the map: xy — downwind, z — 1 in a thunderstorm: its lee front is a wall.</summary>
        public Vector4 WallParams
        {
            get
            {
                Fall(out var d, out _, out _);
                return new Vector4(d.x, d.z, mode == RainMode.Storm ? 1f : 0f, 0f);
            }
        }

        /// <summary>For the map: x — how uneven; y — how far off the lee the heavy side may be, rad; z — the weakest
        /// storm's strength.</summary>
        public Vector4 UnevenParams => mode == RainMode.Storm ? new Vector4(uneven, 0.45f, 0.7f, 0f) : new Vector4(uneven, 1.2f, 0.4f, 0f);

        /// <summary>For the shade on the sea (WeatherClouds.compute → Shadow).</summary>
        public Vector4 ShadeParams
        {
            get
            {
                if (!On) return Vector4.zero;
                Fall(out var d, out _, out float tilt);
                return new Vector4(shade, Mathf.Max(bend, 0f), d.x * tilt, d.z * tilt);
            }
        }
        public Vector4 ShadeSigma => new Vector4(Sigma(seeWeak) * strength, FullSigma * strength, 0f, 0f);

        Material material;
        RainPass pass;
        float fallen;          // how far the streaks have slid down, m
        Vector3 dropsMoved;    // how far the drops have, m (within 420: a whole number of each of their cubes)

        /// <summary>Rain wanted now: the map is built and the pass drawn (with clouds in the sky).</summary>
        public bool On => show && strength > 0f && (mode != RainMode.None || far);
        /// <summary>Only the far showers: no heavy rain by the player.</summary>
        public bool FarOnly => far && mode == RainMode.None;

        static float Sigma(float seeKm) => 2.9f / (1000f * Mathf.Max(seeKm, 0.05f));
        /// <summary>The map keeps heavy rain as a share of this extinction, 1/m (at strength 1).</summary>
        float FullSigma => Sigma(Mathf.Min(seeWall, Mathf.Min(seeStrong, seeMedium)));

        // The noise's threshold that leaves this share of the area (quantiles of the compute's Fbm, share 0, 0.1 … 1)
        static readonly float[] ShareThreshold = { 1.1f, 0.682f, 0.623f, 0.577f, 0.538f, 0.5f, 0.462f, 0.422f, 0.377f, 0.318f, -0.1f };

        /// <summary>For the map: x — the noise's threshold; y, z — heavy rain from … to (shares of FullSigma); w — how
        /// broken into columns the mass is (0.9 — with gaps, 0.35 — a wall).</summary>
        public Vector4 MapParams(float coverage)
        {
            float th = mode == RainMode.None ? 1.1f : Threshold(OfClouds(weakShare[(int)mode], coverage)), full = FullSigma;
            float strong = Sigma(seeStrong) / full, wall = Sigma(seeWall) / full;
            return mode == RainMode.Storm ? new Vector4(th, wall, wall, 0.35f) : new Vector4(th, 0.8f * strong, strong, 0.9f);
        }

        /// <summary>A share of the map as one of the clouds' area (they cover about this much at a coverage; their thin
        /// edges have no rain).</summary>
        static float OfClouds(float share, float coverage) =>
            Mathf.Min(1.2f * share / Mathf.Clamp(1.2f * coverage - 0.1f, 0.1f, 0.95f), 1f);

        static float Threshold(float share)
        {
            float f = Mathf.Clamp01(share) * 10f;
            int i = Mathf.Min((int)f, 9);
            return Mathf.Lerp(ShareThreshold[i], ShareThreshold[i + 1], f - i);
        }

        /// <summary>For the map: the showers' noise threshold and strength; z — dry weather.</summary>
        public Vector4 ShowersParams(float coverage)
        {
            float share = showers[(int)mode], dry = mode == RainMode.None ? 1f : 0f;
            return share <= 0f ? new Vector4(1.1f, 0f, dry, 0f)
                : new Vector4(Threshold(Mathf.Min(OfClouds(share, coverage), 0.9f)), Sigma(seeStrong) / FullSigma, dry, 0f);
        }

        /// <summary>For the map: where there is no heavy rain (round the player's ship; without one — the camera).</summary>
        public Vector4 NearParams
        {
            get
            {
                if (!FarOnly) return Vector4.zero;
                if (player == null && Time.unscaledTime > nextSearch)
                {
                    nextSearch = Time.unscaledTime + 1f;
                    var input = FindFirstObjectByType<PlayerShipInput>();
                    player = input != null ? input.transform : null;
                }
                var cam = Camera.main;
                var at = player != null ? player : cam != null ? cam.transform : null;
                if (at == null) return Vector4.zero;
                float from = farKm.x * 1000f;
                return new Vector4(at.position.x, at.position.z, from, Mathf.Max(farKm.y * 1000f, from + 100f));
            }
        }
        Transform player;
        float nextSearch;

        static readonly int LookId = Shader.PropertyToID("_RainLook"), SigmaId = Shader.PropertyToID("_RainSigma"),
            WindId = Shader.PropertyToID("_RainWind"), StreakId = Shader.PropertyToID("_RainStreak"),
            KindsId = Shader.PropertyToID("_RainKinds"), DropMoveId = Shader.PropertyToID("_RainDropMove"), DropDirId = Shader.PropertyToID("_RainDropDir"),
            StepsId = Shader.PropertyToID("_RainSteps"), OverShaftsId = Shader.PropertyToID("_RainOverShafts"),
            SeaId = Shader.PropertyToID("_RainSea"), SeaLookId = Shader.PropertyToID("_RainSeaLook"),
            SunDirId = Shader.PropertyToID("_WeatherSunDir"), BowId = Shader.PropertyToID("_Rainbow"),
            BowTexId = Shader.PropertyToID("_RainbowTex");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Instance != null) return;
            var go = new GameObject("Rain");
            DontDestroyOnLoad(go);
            go.AddComponent<RainEffect>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            var shader = Resources.Load<Shader>("Rain");
            if (shader == null)
            {
                Debug.LogWarning("[Weather] rain: no shader (Shaders/Resources/Rain)");
                enabled = false;
                return;
            }
            Instance = this;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            pass = new RainPass(material);
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            Instance = null;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            pass?.Dispose();
            if (material != null) Destroy(material);
        }

        /// <summary>-rainAlways: the pass also without any rain on the map, as before 2026-12-10 (A/B).</summary>
        static readonly bool KeepEmptyPass = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-rainAlways") >= 0;

        /// <summary>The rain's pass is in the main camera's frame now: it lays the sun shafts over too.</summary>
        public bool Drawn { get; private set; }

        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (cam != Camera.main) return;
            Drawn = false;
            Shader.SetGlobalVector(SeaId, Vector4.zero);
            Shader.SetGlobalVector(OverShaftsId, Vector4.zero);   // no rain drawn: the sun shafts are as they were
            var clouds = WeatherClouds.Instance;
            if (!On || clouds == null || !clouds.RainReady) return;
            // Dry weather and not one far shower on the map: nothing to draw (MECHANICS.md -> M17.9)
            if (FarOnly && !clouds.RainAny && !KeepEmptyPass) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.scriptableRenderer == null) return;

            Fall(out Vector3 downwind, out float speed, out float tilt);
            float dt = Time.deltaTime;
            if (!clouds.probeFreeze) fallen = Mathf.Repeat(fallen + fallSpeed * dt, 1e6f);
            Vector3 drop = downwind * speed + Vector3.down * 9f;
            dropsMoved += drop * dt;
            for (int k = 0; k < 3; k++) dropsMoved[k] = Mathf.Repeat(dropsMoved[k], 420f);
            // 24 steps at a quarter of the resolution (RainPass.divisor); no skipping of dry stretches: it only costs
            material.SetVector(StepsId, new Vector4(24f, 0f, mode == RainMode.Storm ? 1f : 0f, 0f));
            float weakSigma = Sigma(seeWeak) * strength, heavySigma = FullSigma * strength, amount = dropAmount * strength;
            // The camera's own bow: round the point opposite the sun, so it goes with the camera
            Vector3 toSun = Shader.GetGlobalVector(SunDirId);
            float bow = RainbowNow(toSun, clouds);
            material.SetVector(BowId, new Vector4(-toSun.x, -toSun.y, -toSun.z, bow));
            if (bow > 0f) material.SetTexture(BowTexId, Rainbow.Colours);
            pass.dropAmount = amount;
            pass.drops = amount > 0f;
            Shader.SetGlobalVector(SeaLookId, new Vector4(seaDull, heavySigma, weakSigma, 0f));
            material.SetVector(LookId, new Vector4(dark, virga, streaks, Mathf.Max(clouds.look.hazeDistance, 1f)));
            material.SetVector(SigmaId, new Vector4(weakSigma, heavySigma, amount, 0f));
            material.SetVector(WindId, new Vector4(downwind.x * tilt, downwind.z * tilt, Mathf.Max(bend, 0f), 0f));
            Shader.SetGlobalVector(OverShaftsId, new Vector4(downwind.x * tilt, downwind.z * tilt, Mathf.Max(bend, 0f), 1f));
            Shader.SetGlobalVector(SeaId, new Vector4(downwind.x * tilt, downwind.z * tilt, 1f, 1f));
            material.SetVector(StreakId, new Vector4(clouds.Drift.x, clouds.Drift.y, Mathf.Max(streakWidth, 0.1f), fallen));
            material.SetVector(KindsId, Vector4.one);
            material.SetVector(DropMoveId, dropsMoved);
            material.SetVector(DropDirId, drop.normalized);
            data.scriptableRenderer.EnqueuePass(pass);
            Drawn = true;
        }

        // The perf log's lines say what rain there was
        void LateUpdate() => Core.PerfTimer.SetState("rain", show ? mode.ToString() : "hidden");
    }
}
