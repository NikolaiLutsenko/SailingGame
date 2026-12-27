using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>What rain falls where there are clouds enough for it (it makes no clouds of its own); in the north also
    /// light snow, and a blizzard over all the map (WeatherBiome.snow, M17.13).</summary>
    public enum RainMode { None, Weak, Heavy, Storm, Snow, Blizzard }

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
        /// <summary>× the strength: this weather's own force (the career, M22.11); 1 — the usual rain of its mode.</summary>
        [System.NonSerialized] public float force = 1f;
        public float Power => strength * force;

        // One rain into another (the career, M17.19): mode is the heavier of the two, under — the lighter, share — how much of
        // the heavier there is. Set by hand, a mode is whole
        RainMode under;
        float share = 1f;
        /// <summary>One rain is going over into another: its map changes fast.</summary>
        public bool Turning => share < 1f;

        /// <summary>A step toward this rain: part — the share of the whole way.</summary>
        public void Step(RainMode to, float toForce, float part)
        {
            if (part <= 0f) return;
            force = Mathf.MoveTowards(force, toForce, part);
            if (share >= 1f)
            {
                if (to == mode) return;
                if (to > mode) { under = mode; mode = to; share = 0f; }
                else under = to;
            }
            share = Mathf.MoveTowards(share, to >= mode ? 1f : 0f, part);
            if (share <= 0f) { mode = under; share = 1f; }
        }

        /// <summary>This rain at once.</summary>
        public void Put(RainMode to, float toForce)
        {
            mode = to;
            force = toForce;
            share = 1f;
        }

        [Header("Showers")]
        [Tooltip("In dry weather: the cumulonimbus far off rain, for the view only; nearing the player they fade away")]
        public bool far = true;
        [Tooltip("... none nearer than x, whole from y, km")]
        public Vector2 farKm = new Vector2(5f, 8f);
        // By the mode (2026-12-10, the user): None, Weak, Heavy, Storm. Besides what falls from the cumulonimbus: dry
        // weather — strong, far off only; weak and heavy rain — strong; a thunderstorm — walls
        [Tooltip("The share of the map under strong showers of any clouds, by the mode")]
        public float[] showers = { 0f, 0f, 0.10f, 0.25f, 0f, 0f };

        [Header("Look")]
        [Tooltip("The share of the map under weak rain, by the mode (a black and white noise over the clouds: no more than there are)")]
        public float[] weakShare = { 0f, 0.4f, 0.4f, 0.6f, 0f, 0f };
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

        [Header("Snow (M17.13)")]
        public SnowLook snow = new SnowLook();

        /// <summary>It snows: no rainbow, no rings on the sea, flakes instead of drops.</summary>
        public bool Snows => mode == RainMode.Snow || mode == RainMode.Blizzard;

        [Header("Rainbow (M17.12)")]
        [Tooltip("How bright it is; 0 — none")]
        [Range(0f, 3f)] public float rainbow = 1f;
        const float RainbowLight = 0.1f;   // the bow's brightest colour in solid rain, × the sun's light

        /// <summary>The rainbow now, 0..: none with the sun too high for it or under an overcast (its light, fading and
        /// reddening as it sets, does the rest).</summary>
        float RainbowNow(Vector3 toSun, WeatherClouds clouds)
        {
            float height = Mathf.Asin(Mathf.Clamp(toSun.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (Snows || rainbow <= 0f || height >= Rainbow.HighestSun) return 0f;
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
            tilt = Mathf.Tan(Mathf.Deg2Rad * Mathf.Min(Snows ? snow.slant : slant, 80f) * Mathf.Lerp(0.35f, 1f, speed / 12f));
        }

        /// <summary>For the map: xy — downwind, z — 1 in a thunderstorm: its lee front is a wall.</summary>
        public Vector4 WallParams
        {
            get
            {
                Fall(out var d, out _, out _);
                return new Vector4(d.x, d.z, Stormy, 0f);
            }
        }

        /// <summary>How much of a thunderstorm it is, 0..1.</summary>
        float Stormy => mode == RainMode.Storm ? share : 0f;

        /// <summary>For the map: x — how uneven; y — how far off the lee the heavy side may be, rad; z — the weakest
        /// storm's strength.</summary>
        public Vector4 UnevenParams => Vector4.Lerp(new Vector4(uneven, 1.2f, 0.4f, 0f), new Vector4(uneven, 0.45f, 0.7f, 0f), Stormy);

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
        public Vector4 ShadeSigma => new Vector4(Sigma(seeWeak) * Power, FullSigma * Power, 0f, 0f);

        Material material;
        RainPass pass;
        float fallen;          // how far the streaks have slid down, m
        Vector3 dropsMoved;    // how far the drops have, m (within 420: a whole number of each of their cubes)

        /// <summary>Rain wanted now: the map is built and the pass drawn (with clouds in the sky).</summary>
        public bool On => show && Power > 0f && (mode != RainMode.None || far);
        /// <summary>Only the far showers: no heavy rain by the player.</summary>
        public bool FarOnly => far && mode == RainMode.None;

        static float Sigma(float seeKm) => 2.9f / (1000f * Mathf.Max(seeKm, 0.05f));
        /// <summary>The map keeps heavy rain as a share of this extinction, 1/m (at strength 1).</summary>
        float FullSigma => mode switch
        {
            RainMode.Snow => Sigma(snow.seeSnow),
            RainMode.Blizzard => Sigma(snow.seeBlizzard),
            _ => Sigma(Mathf.Min(seeWall, Mathf.Min(seeStrong, seeMedium))),
        };

        /// <summary>For the map: x — light snow's noise threshold; y — its strength; z — the blizzard's noise threshold;
        /// w — 0 rain, 1 light snow, 2 a blizzard.</summary>
        public Vector4 SnowParams(float coverage) => !Snows ? Vector4.zero : new Vector4(
            Threshold(OfClouds(snow.snowShare, coverage)), Mathf.Min(Sigma(snow.seeSnow) / FullSigma, 1f), Threshold(snow.blizzardShare), mode == RainMode.Blizzard ? 2f : 1f);

        // The noise's threshold that leaves this share of the area (quantiles of the compute's Fbm, share 0, 0.1 … 1)
        static readonly float[] ShareThreshold = { 1.1f, 0.682f, 0.623f, 0.577f, 0.538f, 0.5f, 0.462f, 0.422f, 0.377f, 0.318f, -0.1f };

        /// <summary>For the map: x — the noise's threshold; y, z — heavy rain from … to (shares of FullSigma); w — how
        /// broken into columns the mass is (0.9 — with gaps, 0.35 — a wall).</summary>
        public Vector4 MapParams(float coverage) => Turning ? Vector4.Lerp(MapOf(under, coverage), MapOf(mode, coverage), share) : MapOf(mode, coverage);
        Vector4 MapOf(RainMode mode, float coverage)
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
        public Vector4 ShowersParams(float coverage) =>
            Turning ? Vector4.Lerp(ShowersOf(under, coverage), ShowersOf(mode, coverage), share) : ShowersOf(mode, coverage);
        Vector4 ShowersOf(RainMode mode, float coverage)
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
                bool coming = Turning && far && under == RainMode.None;
                if (!FarOnly && !coming) return Vector4.zero;
                if (player == null && Time.unscaledTime > nextSearch)
                {
                    nextSearch = Time.unscaledTime + 1f;
                    var input = FindFirstObjectByType<PlayerShipInput>();
                    player = input != null ? input.transform : null;
                }
                var cam = Camera.main;
                var at = player != null ? player : cam != null ? cam.transform : null;
                if (at == null) return Vector4.zero;
                float left = coming ? 1f - share : 1f, from = farKm.x * 1000f * left;   // the rain comes on: nearer and nearer
                return new Vector4(at.position.x, at.position.z, from, Mathf.Max(farKm.y * 1000f * left, from + 100f));
            }
        }
        Transform player;
        float nextSearch;

        static readonly int LookId = Shader.PropertyToID("_RainLook"), SigmaId = Shader.PropertyToID("_RainSigma"),
            WindId = Shader.PropertyToID("_RainWind"), StreakId = Shader.PropertyToID("_RainStreak"),
            KindsId = Shader.PropertyToID("_RainKinds"), DropMoveId = Shader.PropertyToID("_RainDropMove"), DropDirId = Shader.PropertyToID("_RainDropDir"),
            StepsId = Shader.PropertyToID("_RainSteps"), OverShaftsId = Shader.PropertyToID("_RainOverShafts"),
            SeaId = Shader.PropertyToID("_RainSea"), SeaLookId = Shader.PropertyToID("_RainSeaLook"),
            SnowId = Shader.PropertyToID("_SnowAir"), FlakeMoveId = Shader.PropertyToID("_FlakeMove"), FlakeTexId = Shader.PropertyToID("_FlakeTex"), FlakeStepId = Shader.PropertyToID("_FlakeStep"),
            FlakeLookId = Shader.PropertyToID("_FlakeLook"), FlakeLightId = Shader.PropertyToID("_FlakeLight"), FlakeSwirlId = Shader.PropertyToID("_FlakeSwirl"),
            GustMoveId = Shader.PropertyToID("_GustMove"), GustFarId = Shader.PropertyToID("_GustFar"),
            SunDirId = Shader.PropertyToID("_WeatherSunDir"), BowId = Shader.PropertyToID("_Rainbow"),
            BowTexId = Shader.PropertyToID("_RainbowTex");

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

        const string SeaRainKeyword = "OCEAN_RAIN";
        static bool seaRainOn;

        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (cam != Camera.main) return;
            // #118: the sea's rain (rings, dull mirror, rain in the mirror) only while the setting has rain — far
            // showers alone gave the sea little, and its code cost the whole sea ≈ 2 ms on a weak card
            bool seaRain = show && Power > 0f && mode != RainMode.None;
            if (seaRain != seaRainOn)
            {
                seaRainOn = seaRain;
                if (seaRain) Shader.EnableKeyword(SeaRainKeyword); else Shader.DisableKeyword(SeaRainKeyword);
            }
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
            // (snow: smooth, so fewer; and a blizzard hides all past 8 km)
            material.SetVector(StepsId, new Vector4(Snows ? 16f : 24f, 0f, Stormy, mode == RainMode.Blizzard ? 8000f : 40000f));
            float weakSigma = Sigma(seeWeak) * Power, heavySigma = FullSigma * Power, amount = dropAmount * Power;
            // The camera's own bow: round the point opposite the sun, so it goes with the camera
            Vector3 toSun = Shader.GetGlobalVector(SunDirId);
            float bow = RainbowNow(toSun, clouds);
            material.SetVector(BowId, new Vector4(-toSun.x, -toSun.y, -toSun.z, bow));
            if (bow > 0f) material.SetTexture(BowTexId, Rainbow.Colours);
            pass.dropAmount = amount;
            pass.drops = amount > 0f;
            pass.snow = mode == RainMode.Snow;
            pass.blizzard = mode == RainMode.Blizzard;
            pass.calmFlakes = (int)(RainPass.CalmFlakes * amount * snow.calmCount);
            pass.blizzardFlakes = (int)(RainPass.BlizzardFlakes * amount * snow.stormCount);
            if (Snows) Flakes(cam, downwind, speed);
            else camKnown = false;
            material.SetVector(SnowId, new Vector4(Snows ? 1f : 0f, mode == RainMode.Blizzard ? 1f : 0f, snow.gusts * Power, pass.calmFlakes));
            Shader.SetGlobalVector(SeaLookId, new Vector4(seaDull, heavySigma, weakSigma, Snows ? 1f : 0f));
            material.SetVector(LookId, new Vector4(Snows ? 0f : dark, virga, Snows ? 0f : streaks, Mathf.Max(clouds.look.hazeDistance, 1f)));
            material.SetVector(SigmaId, new Vector4(weakSigma, heavySigma, amount, 0f));
            material.SetVector(WindId, new Vector4(downwind.x * tilt, downwind.z * tilt, Mathf.Max(bend, 0f), 0f));
            Shader.SetGlobalVector(OverShaftsId, new Vector4(downwind.x * tilt, downwind.z * tilt, Mathf.Max(bend, 0f), 1f));
            Shader.SetGlobalVector(SeaId, new Vector4(downwind.x * tilt, downwind.z * tilt, 1f, 1f));
            material.SetVector(StreakId, new Vector4(clouds.Drift.x, clouds.Drift.y, Mathf.Max(streakWidth, 0.1f), fallen));
            material.SetVector(KindsId, Vector4.one);
            material.SetVector(DropMoveId, dropsMoved);
            material.SetVector(DropDirId, drop.normalized);
            data.scriptableRenderer.EnqueuePass(pass);
            if (pass.drops) data.scriptableRenderer.EnqueuePass(pass.ForegroundDrops);
            Drawn = true;
        }

        // The flakes round the camera: two kinds — light snow's, and a blizzard's in its patches — in three streams each, every
        // stream with its own way (m, within 420: a whole number of each of their cubes)
        readonly Vector4[] flakeMove = new Vector4[6], flakeStep = new Vector4[3];   // (a blizzard's way in this frame, as the camera sees it)
        static readonly float[] CalmFall = { 0.12f, 0.18f, 0.25f }, CalmDrift = { 0.05f, 0.07f, 0.1f };
        Vector3 gustNear, gustFar, camAt;
        float flakeClock;
        bool camKnown;

        void Flakes(Camera cam, Vector3 downwind, float speed)
        {
            float dt = Time.deltaTime;
            flakeClock = Mathf.Repeat(flakeClock + dt, 3600f);
            Vector3 at = cam.transform.position, went = camKnown ? at - camAt : Vector3.zero;
            if (went.sqrMagnitude > 900f) went = Vector3.zero;   // the camera jumped
            camAt = at;
            camKnown = true;
            float gust = 1f + snow.stormGust * Mathf.Sin(flakeClock * 0.9f) * Mathf.Sin(flakeClock * 0.37f + 1f), wind = Mathf.Max(speed * 1.15f, 10f), blow = wind * snow.stormBlow;
            for (int i = 0; i < 6; i++)
            {
                int k = i % 3;
                Vector3 v;
                if (i < 3) v = Turn(downwind, (k - 1) * 12f) * (speed * CalmDrift[k] * snow.calmBlow) + Vector3.down * (CalmFall[k] * snow.calmFall);
                else
                {
                    // The main blow, two slanting across it; one of them is thrown up now and then
                    float turn = k == 0 ? 0f : k == 1 ? 24f : -19f;
                    turn += 13f * Mathf.Sin(flakeClock * (0.5f + 0.23f * k) + k * 2.1f);
                    float fall = k == 0 ? -0.9f : k == 1 ? -0.3f + 0.8f * Mathf.Sin(flakeClock * 0.8f) : -1.4f;
                    v = Turn(downwind, turn) * (blow * gust * (k == 0 ? 1.1f : k == 1 ? 0.85f : 1.35f)) + Vector3.up * (fall * snow.stormFall);
                }
                float carried = i < 3 ? snow.calmCarried : snow.stormCarried;
                Vector3 m = (Vector3)flakeMove[i] + v * dt + went * carried;
                for (int a = 0; a < 3; a++) m[a] = Mathf.Repeat(m[a], 420f * snow.spread);
                flakeMove[i] = m;
                if (i >= 3) flakeStep[k] = v * dt - went * (1f - carried);
            }
            // The veils are drawn 35 and 130 m off, but go by as fast as the wind does 2 and 4 m from the eye (2026-12-11, the user)
            Vector3 veil = (downwind * (wind * gust) + Vector3.down * 0.8f) * (snow.gustSpeed * dt);
            gustNear += veil * (35f / 2f);
            gustFar += veil * (130f / 4f);
            for (int a = 0; a < 3; a++)
            {
                gustNear[a] = Mathf.Repeat(gustNear[a], 110f);   // the noise's own size (Rain.shader)
                gustFar[a] = Mathf.Repeat(gustFar[a], 330f);
            }
            material.SetVectorArray(FlakeMoveId, flakeMove);
            material.SetVectorArray(FlakeStepId, flakeStep);
            material.SetVector(GustMoveId, new Vector4(gustNear.x, gustNear.y, gustNear.z, flakeClock));
            material.SetVector(GustFarId, gustFar);
            material.SetTexture(FlakeTexId, SnowflakeArt.Flakes);
            material.SetVector(FlakeLookId, new Vector4(snow.size, snow.nearSize, Mathf.Max(snow.spread, 0.1f), snow.spin));
            material.SetVector(FlakeLightId, new Vector4(snow.opacity, snow.bright, snow.nearest, 0f));
            material.SetVector(FlakeSwirlId, new Vector4(snow.calmSwirl, snow.stormSwirl, snow.stormSwirlUp, snow.stormSmear));
        }

        static Vector3 Turn(Vector3 v, float degrees) => Quaternion.AngleAxis(degrees, Vector3.up) * v;

        // The perf log's lines say what rain there was
        void LateUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("Rain");
            Core.PerfTimer.SetState("rain", show ? mode.ToString() : "hidden");
            SunShadows();
            var now = show && Power > 0f ? mode : RainMode.None;
            if (graded == now) return;
            graded = now;
            var sky = FindFirstObjectByType<WeatherSky>();
            if (sky != null) sky.Regrade();
        }
        RainMode graded;   // what the colour grade is made for

        /// <summary>No sun shadows in a blizzard: hardly any sun gets through to cast them, and they took ~7 ms of the
        /// frame (2026-12-11, the user). By the mode alone, not "show": the perf sweep's rain step measures the snow only.
        /// (In light snow simpler soft edges were tried: 1.3–1.8 ms less, but jagged and flickering — the user.)</summary>
        void SunShadows()
        {
            if (mode == RainMode.Blizzard)
            {
                if (unshadowed != null) return;
                var sky = FindFirstObjectByType<WeatherSky>();
                if (sky == null || sky.sun == null) return;
                unshadowed = sky.sun;
                hadShadows = unshadowed.shadows;
                unshadowed.shadows = LightShadows.None;
            }
            else if (unshadowed != null)
            {
                unshadowed.shadows = hadShadows;
                unshadowed = null;
            }
        }
        Light unshadowed;          // the sun whose shadows the blizzard turned off
        LightShadows hadShadows;

        /// <summary>The snow's part of the colour grade (WeatherSky adds it): colder and greyer, the more the lower the sun,
        /// whose yellow the snow would take (2026-12-11, the user). M17.13.</summary>
        public PostGrade Grade
        {
            get
            {
                if (!Snows || !show || Power <= 0f) return default;
                var w = WeatherSystem.Instance;
                float low = w != null ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(8f, 30f, w.Snapshot.sunElevation)) : 0f;
                return mode == RainMode.Blizzard
                    ? new PostGrade { temperature = -5f - 12f * low, saturation = -12f - 12f * low, contrast = -4f }
                    : new PostGrade { temperature = -3f - 11f * low, saturation = -6f - 10f * low };
            }
        }
    }
}
