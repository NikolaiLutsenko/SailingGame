using System.Collections;
using SailingGame.Ship;
using SailingGame.Wind;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>What rain falls where there are clouds enough for it (it makes no clouds of its own).</summary>
    public enum RainMode { None, Weak, Heavy, Storm }

    /// <summary>
    /// The rain (task F): its mode and knobs (F11 → RAIN), and the pass that draws it (RainPass). Where it rains is one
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

        [Header("What of it is drawn (F11, to judge one without the others)")]
        public bool weakOn = true;
        public bool heavyOn = true, weakVirgaOn = true, streaksOn = true, dropsOn = true, seaOn = true;

        [Header("Showers")]
        [Tooltip("In dry weather: the cumulonimbus far off rain, for the view only; nearing the player they fade away")]
        public bool far = true;
        [Tooltip("... none nearer than x, whole from y, km")]
        public Vector2 farKm = new Vector2(5f, 8f);
        // By the mode (2026-12-10, the user): None, Weak, Heavy, Storm. Besides what falls from the cumulonimbus: dry
        // weather — strong, far off only; weak and heavy rain — strong; a thunderstorm — walls
        [Tooltip("The share of the map under strong showers of any clouds, by the mode")]
        public float[] showers = { 0f, 0f, 0.10f, 0.25f };

        [Header("Cheaper (F11, to compare): the march at a quarter of the resolution, dry stretches left out, 24 steps of 40")]
        public bool quarter = true;
        public bool skipDry = false, fewSteps = true;   // (under many clouds next to nothing is dry: it only costs)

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
                if (!On || probe > 0 && probe < 4) return Vector4.zero;
                Fall(out var d, out _, out float tilt);
                return new Vector4(shade, Mathf.Max(bend, 0f), d.x * tilt, d.z * tilt);
            }
        }
        public Vector4 ShadeSigma => new Vector4(weakOn ? Sigma(seeWeak) : 0f, heavyOn ? FullSigma : 0f, 0f, 0f);

        Material material;
        RainPass pass;
        float fallen;          // how far the streaks have slid down, m
        Vector3 dropsMoved;    // how far the drops have, m (within 420: a whole number of each of their cubes)

        /// <summary>Rain wanted now: the map is built and the pass drawn (with clouds in the sky).</summary>
        public bool On => show && (mode != RainMode.None || far) && probe != 0;
        /// <summary>Only the far showers: no heavy rain by the player.</summary>
        public bool FarOnly => far && mode == RainMode.None;

        static float Sigma(float seeKm) => 2.9f / (1000f * Mathf.Max(seeKm, 0.05f));
        /// <summary>The map keeps heavy rain as a share of this extinction, 1/m.</summary>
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
            SeaId = Shader.PropertyToID("_RainSea"), SeaLookId = Shader.PropertyToID("_RainSeaLook");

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

        /// <summary>The rain's pass is in the main camera's frame now: it lays the sun shafts over too.</summary>
        public bool Drawn { get; private set; }

        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (cam != Camera.main) return;
            Drawn = false;
            Shader.SetGlobalVector(SeaId, Vector4.zero);
            Shader.SetGlobalVector(OverShaftsId, Vector4.zero);   // no rain drawn: the sun shafts are as they were
            var clouds = WeatherClouds.Instance;
            if (!On || probe == 1 || clouds == null || !clouds.RainReady) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.scriptableRenderer == null) return;

            Fall(out Vector3 downwind, out float speed, out float tilt);
            float dt = Time.deltaTime;
            if (!clouds.probeFreeze) fallen = Mathf.Repeat(fallen + fallSpeed * dt, 1e6f);
            Vector3 drop = downwind * speed + Vector3.down * 9f;
            dropsMoved += drop * dt;
            for (int k = 0; k < 3; k++) dropsMoved[k] = Mathf.Repeat(dropsMoved[k], 420f);
            pass.divisor = (Cheaper & 1) != 0 ? 4 : 2;
            material.SetVector(StepsId, new Vector4((Cheaper & 4) != 0 ? 24f : 40f, (Cheaper & 2) != 0 ? 1f : 0f, mode == RainMode.Storm ? 1f : 0f, 0f));
            bool streaksNow = streaksOn && probe != 2;
            pass.dropAmount = dropAmount;
            pass.drops = dropsOn && dropAmount > 0f && (probe < 0 || probe == 4);
            Shader.SetGlobalVector(SeaLookId, new Vector4(seaDull, heavyOn ? FullSigma : 0f, weakOn ? Sigma(seeWeak) : 0f, 0f));
            material.SetVector(LookId, new Vector4(dark, virga, streaks, Mathf.Max(clouds.look.hazeDistance, 1f)));
            material.SetVector(SigmaId, new Vector4(Sigma(seeWeak), FullSigma, dropAmount, 0f));
            material.SetVector(WindId, new Vector4(downwind.x * tilt, downwind.z * tilt, Mathf.Max(bend, 0f), 0f));
            bool heavyNow = heavyOn, allNow = probe < 0 || probe == 4;
            Shader.SetGlobalVector(OverShaftsId, new Vector4(downwind.x * tilt, downwind.z * tilt, Mathf.Max(bend, 0f), heavyNow ? 1f : 0f));
            if (seaOn && allNow) Shader.SetGlobalVector(SeaId, new Vector4(downwind.x * tilt, downwind.z * tilt, weakOn ? 1f : 0f, heavyNow ? 1f : 0f));
            material.SetVector(StreakId, new Vector4(clouds.Drift.x, clouds.Drift.y, Mathf.Max(streakWidth, 0.1f), fallen));
            material.SetVector(KindsId, new Vector4(weakOn ? 1f : 0f, heavyOn ? 1f : 0f, weakVirgaOn ? 1f : 0f, streaksNow ? 1f : 0f));
            material.SetVector(DropMoveId, dropsMoved);
            material.SetVector(DropDirId, drop.normalized);
            data.scriptableRenderer.EnqueuePass(pass);
            Drawn = true;
        }

        // The perf log's lines say what rain there was
        void LateUpdate() => Core.PerfTimer.SetState("rain", show ? mode.ToString() : "hidden");

        // ------------------------------------------------------------------ what it is like now, for the overlay

        /// <summary>Read back from the map, a moment late (PollInfo). Shares 0..1; Nearest: km to the nearest heavy
        /// rain, −1 — none; HereKm: how far one sees in the rain at the camera, 0 — no rain there.</summary>
        public float CloudsWithRain { get; private set; }
        public float SeaWeak { get; private set; }
        public float SeaHeavy { get; private set; }
        public float Nearest { get; private set; } = -1f;
        public float NearestBearing { get; private set; }
        public float HereKm { get; private set; }
        public bool InfoReady { get; private set; }
        float nextPoll;

        /// <summary>Called while the overlay is open: twice a second asks the GPU for the map.</summary>
        public void PollInfo()
        {
            var clouds = WeatherClouds.Instance;
            var cam = Camera.main;
            if (!On || clouds == null || !clouds.RainReady || cam == null) { InfoReady = false; return; }
            if (Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + 0.5f;
            var map = clouds.RainMap;
            Vector4 rect = clouds.NearRect;
            Vector2 c = new Vector2(cam.transform.position.x, cam.transform.position.z);
            const int Mip = 3;
            int side = map.width >> Mip;
            AsyncGPUReadback.Request(map, Mip, TextureFormat.RGBAFloat, r =>
            {
                if (this != null && !r.hasError) ReadField(r.GetData<Color>(), side, rect, c);
            });
            int px = Mathf.Clamp((int)((c.x - rect.x) * rect.z * map.width), 0, map.width - 1);
            int py = Mathf.Clamp((int)((c.y - rect.y) * rect.z * map.width), 0, map.width - 1);
            AsyncGPUReadback.Request(map, 0, px, 1, py, 1, 0, 1, TextureFormat.RGBAFloat, r =>
            {
                if (this == null || r.hasError) return;
                Color m = r.GetData<Color>()[0];
                if (!weakOn) m.r = 0f;
                if (!heavyOn) m.g = 0f;
                float sigma = Mathf.Max(m.r * Sigma(seeWeak), m.g * FullSigma);
                HereKm = m.r < 0.05f && m.g < 0.02f ? 0f : 0.0029f / Mathf.Max(sigma, 1e-7f);
                InfoReady = true;
            });
        }

        void ReadField(NativeArray<Color> field, int side, Vector4 rect, Vector2 c)
        {
            float cloud = 0f, wet = 0f, weak = 0f, heavy = 0f, best = float.MaxValue;
            Vector2 at = default;
            for (int i = 0; i < field.Length; i++)
            {
                Color m = field[i];
                cloud += m.a;
                wet += Mathf.Min(m.r, m.a);
                weak += m.r;
                if (m.g < 0.15f) continue;
                heavy++;
                var p = new Vector2(rect.x, rect.y) + new Vector2(i % side + 0.5f, i / side + 0.5f) / (side * rect.z);
                float d = (p - c).sqrMagnitude;
                if (d < best) { best = d; at = p - c; }
            }
            CloudsWithRain = cloud > 0.01f ? wet / cloud : 0f;
            SeaWeak = weak / field.Length;
            SeaHeavy = heavy / field.Length;
            Nearest = best < float.MaxValue ? Mathf.Sqrt(best) / 1000f : -1f;
            NearestBearing = Mathf.Repeat(Mathf.Atan2(at.x, at.y) * Mathf.Rad2Deg, 360f);
        }

        // ------------------------------------------------------------------ what it costs

        // What is drawn while measuring: −1 — as it should be; 0 — no rain; 1 — its map only; 2 — the air without the
        // fine streaks; 3 — with them; 4 — with the drops too: all
        int probe = -1;
        static readonly string[] ProbeNames = { "no rain", "map only", "+ air", "+ streaks", "+ drops, sea" };

        // The other measurement: what each way to make it cheaper saves. Bits: 1 — quarter, 2 — skipDry, 4 — fewSteps
        static readonly string[] CheapNames = { "no rain", "as it was", "1/4 res", "skip dry", "24 steps", "all three" };
        static readonly int[] CheapBits = { 0, 0, 1, 2, 4, 7 };
        int cheapProbe = -1;   // the bits being measured; −1 — as set
        int Cheaper => cheapProbe >= 0 ? cheapProbe : (quarter ? 1 : 0) | (skipDry ? 2 : 0) | (fewSteps ? 4 : 0);

        /// <summary>The last measurement, line by line (the overlay shows it; perf.log keeps it).</summary>
        public readonly System.Collections.Generic.List<string> Report = new System.Collections.Generic.List<string>();
        public bool Measuring { get; private set; }

        /// <summary>The frame without the rain and with more and more of it, by turns, ~32 s, the game paused: every
        /// frame the same picture. The frame's rate, its GPU time, the slowest 1% of frames, and how far a difference
        /// can be trusted (its spread from round to round).</summary>
        public void MeasureCost() { if (!Measuring) StartCoroutine(Measure(false)); }

        /// <summary>The same of the ways to make it cheaper, ~39 s: none, each alone, all.</summary>
        public void MeasureCheaper() { if (!Measuring) StartCoroutine(Measure(true)); }

        IEnumerator Measure(bool cheaper)
        {
            const int Rounds = 4;
            const float Settle = 0.4f, Take = 1.2f;
            string[] names = cheaper ? CheapNames : ProbeNames;
            int kinds = names.Length;
            var timing = new FrameTiming[1];
            var all = new System.Collections.Generic.List<float>[kinds];
            for (int v = 0; v < kinds; v++) all[v] = new System.Collections.Generic.List<float>();
            var frame = new double[kinds, Rounds];   // ms, a round's mean
            var gpu = new double[kinds, Rounds];     // 0 — no GPU timer
            bool wasShow = show;
            int wasSync = QualitySettings.vSyncCount, wasCap = Application.targetFrameRate;
            Measuring = true;
            Report.Clear();
            Report.Add("");
            Core.GameTime.Hold(this);
            try
            {
                show = true;
                QualitySettings.vSyncCount = 0;   // a capped frame rate would hide the cost
                Application.targetFrameRate = -1;
                for (int r = 0; r < Rounds; r++)
                    for (int k = 0; k < kinds; k++)
                    {
                        int v = (r & 1) == 0 ? k : kinds - 1 - k;   // there and back: a warming GPU does not favour one
                        probe = !cheaper ? v : v == 0 ? 0 : -1;
                        cheapProbe = cheaper ? CheapBits[v] : -1;
                        Report[0] = $"measuring… {r * kinds + k + 1} / {Rounds * kinds}, hold the camera still";
                        float t0 = Time.unscaledTime;
                        double sum = 0, gsum = 0;
                        int n = 0, gn = 0;
                        while (Time.unscaledTime - t0 < Settle + Take)
                        {
                            yield return null;
                            FrameTimingManager.CaptureFrameTimings();
                            if (Time.unscaledTime - t0 < Settle) continue;   // the switch itself, and late timings
                            float ms = Time.unscaledDeltaTime * 1000f;
                            all[v].Add(ms);
                            sum += ms;
                            n++;
                            if (FrameTimingManager.GetLatestTimings(1, timing) == 0 || timing[0].gpuFrameTime <= 0) continue;
                            gsum += timing[0].gpuFrameTime;
                            gn++;
                        }
                        frame[v, r] = n > 0 ? sum / n : 0;
                        gpu[v, r] = gn > 0 ? gsum / gn : 0;
                    }
            }
            finally
            {
                probe = cheapProbe = -1;
                show = wasShow;
                QualitySettings.vSyncCount = wasSync;
                Application.targetFrameRate = wasCap;
                Core.GameTime.Release(this);
                Measuring = false;
            }

            Report.Clear();
            bool haveGpu = true;
            for (int v = 0; v < kinds; v++)
                for (int r = 0; r < Rounds; r++) haveGpu &= gpu[v, r] > 0;
            for (int v = 0; v < kinds; v++)
            {
                all[v].Sort();
                int n = all[v].Count;
                float mean = 0f, slow = 0f;
                for (int i = 0; i < n; i++) mean += all[v][i];
                mean /= Mathf.Max(n, 1);
                int worst = Mathf.Max(n / 100, 1);
                for (int i = Mathf.Max(n - worst, 0); i < n; i++) slow += all[v][i];
                slow /= worst;
                string line = System.FormattableString.Invariant(
                    $"{names[v]}: {1000f / Mathf.Max(mean, 0.01f):F0} fps · {mean:F2} ms · worst 1% {slow:F1}");
                if (haveGpu)
                {
                    double g = 0;
                    for (int r = 0; r < Rounds; r++) g += gpu[v, r] / Rounds;
                    line += System.FormattableString.Invariant($" · GPU {g:F2}");
                }
                Report.Add(line);
            }
            if (!cheaper) Report.Add("costs: frame " + Cost(frame, 0, kinds - 1, Rounds) + (haveGpu ? " · GPU " + Cost(gpu, 0, kinds - 1, Rounds) : ""));
            else
            {
                var ms = haveGpu ? gpu : frame;
                string of = haveGpu ? "GPU" : "frame";
                for (int v = 2; v < kinds; v++) Report.Add($"{names[v]} saves: {of} {Cost(ms, 1, v, Rounds)}");
                Report.Add($"rain costs: {of} was {Cost(ms, 0, 1, Rounds)}");
                Report.Add($"rain costs: {of} now {Cost(ms, 0, kinds - 1, Rounds)}");
            }
            string sky = WeatherClouds.Instance != null ? WeatherClouds.Instance.look.ToString() : "no clouds";
            string text = $"rain {(cheaper ? "savings" : "cost")} · {mode} · {Screen.width}×{Screen.height} · {SystemInfo.graphicsDeviceName} · {sky} · {string.Join(" | ", Report)}";
            Debug.Log("[Weather] " + text);
            var monitor = FindFirstObjectByType<Core.PerfMonitor>();
            if (monitor != null) monitor.Note(text);
        }

        /// <summary>One variant against another, ms: the rounds' mean ± their spread.</summary>
        static string Cost(double[,] ms, int from, int to, int rounds)
        {
            double mean = 0, vari = 0;
            for (int r = 0; r < rounds; r++) mean += (ms[to, r] - ms[from, r]) / rounds;
            for (int r = 0; r < rounds; r++) { double d = ms[to, r] - ms[from, r] - mean; vari += d * d / rounds; }
            double spread = System.Math.Sqrt(vari);
            return System.FormattableString.Invariant($"{mean:+0.00;-0.00} ±{spread:F2} ms") + (System.Math.Abs(mean) <= spread ? " (within noise)" : "");
        }
    }
}
