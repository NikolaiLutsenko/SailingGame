using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace SailingGame.Ocean
{
    /// <summary>
    /// FFT ocean simulation (Tessendorf) on the GPU.
    /// Produces displacement / derivative / turbulence textures for 3 cascades that the ocean shader samples,
    /// and reads the displacement back to the CPU so gameplay can ask for the water height.
    /// </summary>
    [ExecuteAlways]
    [DefaultExecutionOrder(-100)]
    public class OceanFFT : MonoBehaviour
    {
        public const int Size = 256;
        public const int Cascades = 3;
        const float Gravity = 9.81f;

        public ComputeShader compute;

        [Header("Wind")]
        [Tooltip("Direction the waves travel toward, degrees (0 = +Z, 90 = +X)")]
        [Range(0f, 360f)] public float windDirection = 30f;
        [Tooltip("Wind speed, m/s. ~5 calm, ~10 fresh breeze, ~20 storm")]
        [Range(0.5f, 30f)] public float windSpeed = 10f;
        [Tooltip("Distance over which the wind has been blowing, m. Bigger = longer, more developed waves")]
        [Min(1000f)] public float fetch = 150000f;
        [Tooltip("Dimensionless fetch g·F/U² at which a sea is fully developed (JONSWAP meets Pierson-Moskowitz, ~2.2e4). " +
                 "A weak wind's sea stops growing there, so the fetch above only matters for strong winds")]
        [Min(1000f)] public float fullyDevelopedFetch = 22000f;
        [Tooltip("0 = waves from all directions, 1 = aligned with the wind")]
        [Range(0f, 1f)] public float spreadBlend = 0.85f;
        [Tooltip("Narrows the spread of long waves (swell)")]
        [Range(0f, 1f)] public float swell = 0.5f;

        [Header("Shape")]
        [Tooltip("Overall wave height multiplier")]
        [Range(0f, 3f)] public float heightScale = 0.85f;

        /// <summary>
        /// Energy multiplier on top of <see cref="heightScale"/>, the same for the card's sea (look) and <see cref="OceanCpu"/> (hulls, arena).
        /// The h0(k) normalisation gives ~8–9× too much energy (~3× too high): the Gaussian's E|g|² = 2, h(k) + conj(h0(−k)) counts
        /// every wave twice, the spread integrates to ~1.15 — a 12.5 m/s storm made Hs ≈ 8.5 m (real ~2.3 m), ships pitched 20°.
        /// 2026-12-12 (user, #109): waves ÷1.5 in height = energy ×(1/1.5)² = 4/9. MECHANICS.md → M8.1.
        /// </summary>
        public const float SpectrumEnergyScale = 4f / 9f;
        /// <summary>2026-12-13 (M8.9, #134): the energy × RealSea.WaveEnergy more (height × 0.6), the same for both seas.</summary>
        float SpectrumScale => heightScale * SpectrumEnergyScale * SailingGame.Core.RealSea.WaveEnergy * SeaTune.WindSea * SeaTune.WindSea;
        [Tooltip("Horizontal displacement. Higher = sharper crests")]
        [Range(0f, 2f)] public float choppiness = 1.1f;
        /// <summary>The choppiness in use: RealSea's (M8.9, 0.8), over the scene's <see cref="choppiness"/>.</summary>
        float Lambda => SailingGame.Core.RealSea.Choppiness;
        [Tooltip("Suppresses very short waves")]
        [Range(0f, 0.2f)] public float shortWavesFade = 0.02f;
        [Range(1f, 7f)] public float peakEnhancement = 3.3f;
        [Min(1f)] public float depth = 500f;
        [Tooltip("Tile size of each cascade, meters (large, medium, small)")]
        public Vector3 lengthScales = new Vector3(500f, 85f, 12f);
        [Tooltip("Share of the smallest cascade (ripples) in the surface normal; 2026-12-10, the user: too much fine ripple (1 → 0.7 → 0.6)")]
        [Range(0f, 1f)] public float rippleNormal = 0.48f;
        public int seed = 1;

        [Header("Foam")]
        [Tooltip("How fast foam disappears. Lower = longer foam trails")]
        [Range(0.05f, 3f)] public float foamDecay = 0.5f;

        [Header("Editor")]
        public bool animateInEditMode = true;

        public static OceanFFT Instance { get; private set; }

        /// <summary>
        /// Share of the wave height at a world point (x, z), 1 = open sea; null = everywhere 1. Set by World/IslandMap:
        /// waves shrink over the shallows (MECHANICS.md M19.5). The sea shader scales its waves the same way, so the
        /// heights asked here match the surface that is seen.
        /// </summary>
        public static System.Func<float, float, Vector2> WaveScaleAt;

        /// <summary>x — the long waves' share here (cascade 0), y — the shorter ones' (#164, M8.12: the map's sea zones).</summary>
        static Vector2 WaveScale(Vector2 xz) => (WaveScaleAt != null ? WaveScaleAt(xz.x, xz.y) : Vector2.one) * SeaReach.At(xz.x, xz.y);
        public float OceanTime { get; private set; }
        public float SeaLevel => transform.position.y;
        public RenderTexture DisplacementTexture => displacement;
        public Vector3 LengthScales => lengthScales;

        RenderTexture h0k, h0, waveData, fieldA, fieldB, displacement, derivatives;
        int kInit, kConj, kTime, kFftH, kFftV, kAssemble;
        bool spectrumDirty = true;
        bool eased;   // the wind a small step on (Ease): the same waves a little higher or lower, the heights read before still hold
        bool firstFrame = true;
        float lastSimTime = -1f;

        // CPU copy of the displacement (raw half RGBA per texel, per cascade) for height queries.
        // Decoded lazily on sample: only a few points per frame are ever queried.
        readonly ushort[][] cpuDisp = new ushort[Cascades][];
        bool cpuValid;
        public bool HeightsReady => cpuValid && !spectrumDirty && (CpuSim || heightSpectrum == spectrumVersion);
        int heightSpectrum;
        bool readbackPending;

        static readonly int DisplacementId = Shader.PropertyToID("_OceanDisplacement");
        static readonly int DerivativesId = Shader.PropertyToID("_OceanDerivatives");
        static readonly int FoamNoiseId = Shader.PropertyToID("_OceanFoamNoiseTex");
        static Texture2D foamNoise;

        /// <summary>#118: the foam noise's lattice — 256² random values, one texel a cell, bilinear and repeating
        /// (OceanCommon.hlsl OceanValueNoise reads it in place of four hashes). Made once, the same every run.</summary>
        static Texture2D FoamNoise()
        {
            if (foamNoise != null) return foamNoise;
            const int n = 256;
            foamNoise = new Texture2D(n, n, TextureFormat.R8, false, true)
            {
                name = "OceanFoamNoise", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear,
                anisoLevel = 0, hideFlags = HideFlags.DontSave,
            };
            var rnd = new System.Random(118);
            var px = new byte[n * n];
            rnd.NextBytes(px);
            foamNoise.SetPixelData(px, 0);
            foamNoise.Apply(false, true);
            return foamNoise;
        }
        static readonly int LengthScalesId = Shader.PropertyToID("_OceanLengthScales");
        static readonly int RippleCutId = Shader.PropertyToID("_OceanRippleCut");
        /// <summary>-oceanRipple &lt;0…1&gt; overrides rippleNormal (A/B captures).</summary>
        float RippleNormal()
        {
            if (rippleArg == null)
            {
                var a = System.Environment.GetCommandLineArgs();
                int i = System.Array.IndexOf(a, "-oceanRipple");
                rippleArg = i >= 0 && i + 1 < a.Length && float.TryParse(a[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? Mathf.Clamp01(v) : -1f;
            }
            return rippleArg >= 0f ? rippleArg.Value : rippleNormal;
        }
        static float? rippleArg;
        static readonly int TimeId = Shader.PropertyToID("_OceanTime");
        static readonly int WindDirId = Shader.PropertyToID("_OceanWindDir");

        void OnEnable()
        {
            Instance = this;
            spectrumDirty = true;
            firstFrame = true;
            CreateResources();
#if UNITY_EDITOR
            EditorApplication.update += EditorTick;
#endif
        }

        void OnDisable()
        {
#if UNITY_EDITOR
            EditorApplication.update -= EditorTick;
#endif
            if (Instance == this) Instance = null;
            ReleaseResources();
            cpuValid = false;
            cpu?.Dispose();
            cpu = null;
        }

        void OnValidate() => spectrumDirty = true;

        /// <summary>
        /// Set the wind that shapes the waves (called by WindSystem). Rebuilds the spectrum,
        /// so call it only when the mean wind has changed noticeably.
        /// </summary>
        public void SetWind(float direction, float speed, float baseDirection = float.NaN)
        {
            if (!float.IsNaN(baseDirection) && !Mathf.Approximately(baseDirection, swellWind)) { swellWind = baseDirection; spectrumDirty = true; }
            if (Mathf.Approximately(direction, windDirection) && Mathf.Approximately(speed, windSpeed)) return;
            windDirection = direction;
            windSpeed = speed;
            spectrumDirty = true;
        }

        /// <summary>The career's wind (M8.16): the sea's own goes this share of the way to it. The waves' phases do not depend on the
        /// wind, so in small steps the surface goes over smoothly.</summary>
        public void Ease(float direction, float speed, float baseDirection, float share)
        {
            if (float.IsNaN(swellWind)) swellWind = windDirection;
            if (Mathf.Abs(Mathf.DeltaAngle(windDirection, direction)) < 0.1f && Mathf.Abs(windSpeed - speed) < 0.01f && Mathf.Abs(Mathf.DeltaAngle(swellWind, baseDirection)) < 0.1f) return;
            windDirection = Mathf.Repeat(Mathf.LerpAngle(windDirection, direction, share), 360f);
            swellWind = Mathf.Repeat(Mathf.LerpAngle(swellWind, baseDirection, share), 360f);
            windSpeed = Mathf.Lerp(windSpeed, speed, share);
            eased = true;
        }

        /// <summary>The battle's base wind direction (toward): the swell runs SeaTune.SwellOffset off it and does not follow
        /// the wind's drift (M8.11). NaN until WindSystem says it: the mean wind's then.</summary>
        float swellWind = float.NaN;
        int tuneVersion;

        /// <summary>The swell of the spectrum being built (M8.11; the F11 sea window shows it).</summary>
        public Swell CurrentSwell { get; private set; }

        Swell SwellNow()
        {
            float toward = (float.IsNaN(swellWind) ? windDirection : swellWind) + SeaTune.SwellOffset;
            var sw = Swell.For(toward, windSpeed, fetchShare, lengthScales.x, 2f * Mathf.PI / lengthScales.y * 6f, eased && !spectrumDirty);
            if (!eased && (!Mathf.Approximately(sw.height, CurrentSwell.height) || !Mathf.Approximately(sw.k, CurrentSwell.k) || !Mathf.Approximately(sw.angle, CurrentSwell.angle)))
                Debug.Log(System.FormattableString.Invariant(
                    $"[Ocean] swell (M8.11): Hs {sw.height:F2} m, period {sw.period:F1} s ({2f * Mathf.PI / sw.k:F0} m), toward {Mathf.Repeat(toward, 360f):F0}° (wind {windDirection:F0}°, {windSpeed:F1} m/s), spread ±{SeaTune.SwellSpread:F0}°, wind sea ×{SeaTune.WindSea:F2}"));
            CurrentSwell = sw;
            return sw;
        }

        float fetchShare = 1f;
        /// <summary>The wind has only this share of its open sea to raise waves over (the ice, MECHANICS.md M21.7): the waves are √ of it as high.</summary>
        public void SetFetchShare(float share)
        {
            if (Mathf.Approximately(share, fetchShare)) return;
            fetchShare = share;
            spectrumDirty = true;
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Ocean");
            if (!Application.isPlaying) return;
            // The arena's roll seed (M20.12, issue 96): the sea runs on the battle's own clock (BattleRng.Time / Frame), so
            // battle n has the same waves at the same moment whatever the copy played before; when that clock begins or
            // ends, the sea is worked out at once for the new clock. Off (the game): Time.time and Time.frameCount, as before
            bool newClock = ClockId != simClock;
            // The arena (MECHANICS.md M20.2): the sea every n-th frame, with the time that passed since
            if (!newClock && SimulateEvery > 1 && SailingGame.Core.BattleRng.Frame % SimulateEvery != 0) { skipped += Time.deltaTime; return; }
            simClock = ClockId;
            if (tuneVersion != SeaTune.Version) { tuneVersion = SeaTune.Version; spectrumDirty = true; }
            if (CpuSim) { SimulateCpu(newClock); return; }
            Simulate(SailingGame.Core.BattleRng.Time, Time.deltaTime + skipped);
            skipped = 0f;
        }

        /// <summary>Which clock the sea runs on: 0 = the game's (always, outside the arena's roll seed), else the frame the battle's began at.</summary>
        static int ClockId => Time.frameCount - SailingGame.Core.BattleRng.Frame;
        int simClock;

        /// <summary>Work the sea out every n-th frame only (1 = every frame, the game). Set by the arena, which draws nothing.</summary>
        public static int SimulateEvery = 1;
        float skipped;

        // ------------------------------------------------------------------ the sea on the processor (the arena, M20.8)

        /// <summary>The arena without a graphics card: the waves the hulls feel come from <see cref="OceanCpu"/>.</summary>
        public static bool CpuSim;
        /// <summary>-arenaSeaCheck: the card's sea stays, and every field read back from it is compared with the processor's.</summary>
        public static bool CpuCheck;
        OceanCpu cpu;

        OceanCpu.Spectrum CpuSpectrum()
        {
            SpectrumNumbers(out float alpha, out float peakOmega, out float windAngle, out float b1, out float b2);
            return new OceanCpu.Spectrum
            {
                lengthScales = lengthScales, cut1 = b1, cut2 = b2, seed = (uint)seed, scale = SpectrumScale, windAngle = windAngle,
                spreadBlend = spreadBlend, swell = swell, alpha = alpha, peakOmega = peakOmega, gamma = peakEnhancement,
                shortWavesFade = shortWavesFade, depth = depth, longSwell = SwellNow(),
            };
        }

        /// <summary>
        /// Every step the field worked out for this very time is taken (it was started a step ago on a worker thread),
        /// and the one for the next step is started. After a change of wind the first field is worked out on the spot.
        /// </summary>
        void SimulateCpu(bool newClock = false)
        {
            float now = SailingGame.Core.BattleRng.Time;   // Time.time outside the arena's roll seed
            cpu ??= new OceanCpu();
            if (spectrumDirty || newClock)
            {
                if (spectrumDirty) { spectrumDirty = false; cpu.Init(CpuSpectrum()); }
                ResetVelocity();
                // A new clock (M20.12): the field begun a step ago was for the other clock's time — dropped, this one's now
                cpu.Begin(now, Lambda);
            }
            if (cpu.Take()) { Readbacks++; NewField(cpu.FieldTime); }
            cpu.Begin(now + SimulateEvery * SailingGame.Core.BattleRng.Delta, Lambda);
            OceanTime = now;
            lastSimTime = now;
            cpuValid = true;
            Sims++;
        }

        float checkTime = -1f, checkWorst, checkHigh;
        int checks;

        /// <summary>The card's field of <see cref="checkTime"/> against the processor's at the same time, where both have a point.</summary>
        void CheckAgainstCpu()
        {
            cpu ??= new OceanCpu();
            cpu.Init(CpuSpectrum());
            cpu.Begin(checkTime, Lambda);
            cpu.Take();
            float worst = 0f, high = 0f;
            for (int c = 0; c < OceanCpu.Cascades; c++)
                for (int qy = 0; qy < OceanCpu.N; qy++)
                    for (int qx = 0; qx < OceanCpu.N; qx++)
                    {
                        int i = (qy * 2 * Size + qx * 2) * 4;
                        var g = new Vector3(Mathf.HalfToFloat(cpuDisp[c][i]), Mathf.HalfToFloat(cpuDisp[c][i + 1]), Mathf.HalfToFloat(cpuDisp[c][i + 2]));
                        worst = Mathf.Max(worst, (g - cpu.At(c, qx, qy)).magnitude);
                        high = Mathf.Max(high, Mathf.Abs(g.y));
                    }
            checkWorst = Mathf.Max(checkWorst, worst); checkHigh = Mathf.Max(checkHigh, high);
            if (++checks % 50 == 1)
                Debug.Log($"[Arena] sea check: {checks} fields compared, the processor's is at most {checkWorst * 100f:F2} cm from the card's (this one {worst * 100f:F2} cm; " +
                          $"waves up to {checkHigh:F2} m; {cpu.Waves} waves, wind {windSpeed:F1} m/s)");
        }

#if UNITY_EDITOR
        void EditorTick()
        {
            if (Application.isPlaying || !animateInEditMode || this == null) return;
            float t = (float)(EditorApplication.timeSinceStartup % 3600.0);
            if (lastSimTime >= 0f && t - lastSimTime < 1f / 60f && t >= lastSimTime) return; // edit mode: cap at 60 Hz
            float dt = lastSimTime < 0f ? 0.016f : Mathf.Clamp(t - lastSimTime, 0f, 0.1f);
            Simulate(t, dt);
            SceneView.RepaintAll();
        }
#endif

        // ------------------------------------------------------------------ resources

        RenderTexture CreateArray(RenderTextureFormat format, bool mips)
        {
            var rt = new RenderTexture(Size, Size, 0, format, RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = Cascades,
                enableRandomWrite = true,
                useMipMap = mips,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = mips ? FilterMode.Trilinear : FilterMode.Point,
                // M19.18: 8 → 2 — at a grazing view aniso 8 kept the finest ripples crisp to the horizon (a shimmering grain);
                // the far sea is their average
                anisoLevel = mips ? 2 : 0,
                hideFlags = HideFlags.DontSave,
            };
            rt.Create();
            return rt;
        }

        void CreateResources()
        {
            if (compute == null || !SystemInfo.supportsComputeShaders) return;
            h0k = CreateArray(RenderTextureFormat.RGFloat, false);
            h0 = CreateArray(RenderTextureFormat.ARGBFloat, false);
            waveData = CreateArray(RenderTextureFormat.ARGBFloat, false);
            fieldA = CreateArray(RenderTextureFormat.ARGBFloat, false);
            fieldB = CreateArray(RenderTextureFormat.ARGBFloat, false);
            displacement = CreateArray(RenderTextureFormat.ARGBHalf, true);
            derivatives = CreateArray(RenderTextureFormat.ARGBHalf, true);

            kInit = compute.FindKernel("InitSpectrum");
            kConj = compute.FindKernel("ConjugateSpectrum");
            kTime = compute.FindKernel("TimeSpectrum");
            kFftH = compute.FindKernel("FFTHorizontal");
            kFftV = compute.FindKernel("FFTVertical");
            kAssemble = compute.FindKernel("Assemble");
        }

        void ReleaseResources()
        {
            void Release(ref RenderTexture rt)
            {
                if (rt == null) return;
                rt.Release();
                DestroyImmediate(rt);
                rt = null;
            }
            Release(ref h0k); Release(ref h0); Release(ref waveData);
            Release(ref fieldA); Release(ref fieldB);
            Release(ref displacement); Release(ref derivatives);
        }

        // ------------------------------------------------------------------ simulation

        /// <summary>The spectrum's numbers from the wind — for the card's shader and for the processor's copy of it alike.</summary>
        void SpectrumNumbers(out float alpha, out float peakOmega, out float windAngle, out float b1, out float b2)
        {
            float ws = Mathf.Max(windSpeed, 0.1f);
            // A weak wind's sea is fully developed long before the fetch runs out: it grows no further (smaller, shorter waves)
            float f = Mathf.Min(fetch, fullyDevelopedFetch * ws * ws / Gravity) * fetchShare;
            alpha = 0.076f * Mathf.Pow(Gravity * f / ws / ws, -0.22f);
            peakOmega = 22f * Mathf.Pow(ws * f / Gravity / Gravity, -0.33f);

            // UI angle: 0 = +Z, 90 = +X. Spectrum angle: atan2(kz, kx).
            windAngle = (90f - windDirection) * Mathf.Deg2Rad;

            b1 = 2f * Mathf.PI / lengthScales.y * 6f;
            b2 = 2f * Mathf.PI / lengthScales.z * 6f;
        }

        void InitSpectrum()
        {
            if (spectrumDirty)
            {
                eased = false;
                spectrumVersion++;
                ResetVelocity();
            }
            SpectrumNumbers(out float alpha, out float peakOmega, out float windAngle, out float b1, out float b2);

            compute.SetVector("_LengthScales", new Vector4(lengthScales.x, lengthScales.y, lengthScales.z, 1f));
            compute.SetVector("_CutoffsLow", new Vector4(0.0001f, b1, b2, 0f));
            compute.SetVector("_CutoffsHigh", new Vector4(b1, b2, 9999f, 0f));
            compute.SetInt("_Seed", seed);
            compute.SetFloat("_Scale", SpectrumScale);
            compute.SetFloat("_WindAngle", windAngle);
            compute.SetFloat("_SpreadBlend", spreadBlend);
            compute.SetFloat("_Swell", swell);
            compute.SetFloat("_Alpha", alpha);
            compute.SetFloat("_PeakOmega", peakOmega);
            compute.SetFloat("_Gamma", peakEnhancement);
            compute.SetFloat("_ShortWavesFade", shortWavesFade);
            compute.SetFloat("_Depth", depth);
            var sw = SwellNow();
            compute.SetFloat("_SwellAngle", sw.angle);
            compute.SetFloat("_SwellK", sw.k);
            compute.SetFloat("_SwellS", sw.s);
            compute.SetFloat("_SwellBand", sw.band);
            compute.SetFloat("_SwellNorm", sw.norm);

            compute.SetTexture(kInit, "_H0K", h0k);
            compute.SetTexture(kInit, "_WaveData", waveData);
            compute.Dispatch(kInit, Size / 8, Size / 8, Cascades);

            compute.SetTexture(kConj, "_H0K", h0k);
            compute.SetTexture(kConj, "_H0", h0);
            compute.Dispatch(kConj, Size / 8, Size / 8, Cascades);
            spectrumDirty = eased = false;
        }

        void Simulate(float time, float deltaTime)
        {
            if (compute == null) return;
            if (displacement == null) CreateResources();
            if (displacement == null) return;
            if (spectrumDirty || eased) InitSpectrum();

            OceanTime = time;
            lastSimTime = time;

            compute.SetFloat("_SimTime", time);
            // On the first frame push turbulence straight to "calm" so the sea doesn't start fully foamed
            compute.SetFloat("_DeltaTime", firstFrame ? 100f : deltaTime);
            compute.SetFloat("_Lambda", Lambda);
            compute.SetFloat("_FoamDecay", foamDecay);
            firstFrame = false;

            compute.SetTexture(kTime, "_H0", h0);
            compute.SetTexture(kTime, "_WaveData", waveData);
            compute.SetTexture(kTime, "_FieldA", fieldA);
            compute.SetTexture(kTime, "_FieldB", fieldB);
            compute.Dispatch(kTime, Size / 8, Size / 8, Cascades);

            compute.SetTexture(kFftH, "_FieldA", fieldA);
            compute.SetTexture(kFftH, "_FieldB", fieldB);
            compute.Dispatch(kFftH, 1, Size, Cascades);

            compute.SetTexture(kFftV, "_FieldA", fieldA);
            compute.SetTexture(kFftV, "_FieldB", fieldB);
            compute.Dispatch(kFftV, 1, Size, Cascades);

            compute.SetTexture(kAssemble, "_FieldA", fieldA);
            compute.SetTexture(kAssemble, "_FieldB", fieldB);
            compute.SetTexture(kAssemble, "_Displacement", displacement);
            compute.SetTexture(kAssemble, "_Derivatives", derivatives);
            compute.Dispatch(kAssemble, Size / 8, Size / 8, Cascades);

            Sims++;
            // The smaller copies are for drawing the far sea only; the hulls read the full-size heights (M20.2)
            if (!HeightsOnly)
            {
                displacement.GenerateMips();
                derivatives.GenerateMips();
            }

            Shader.SetGlobalTexture(DisplacementId, displacement);
            Shader.SetGlobalTexture(DerivativesId, derivatives);
            Shader.SetGlobalTexture(FoamNoiseId, FoamNoise());
            Shader.SetGlobalVector(LengthScalesId, new Vector4(lengthScales.x, lengthScales.y, lengthScales.z, 1f));
            Shader.SetGlobalFloat(TimeId, time);
            Shader.SetGlobalFloat(RippleCutId, 1f - RippleNormal());
            float windRad = windDirection * Mathf.Deg2Rad;
            Shader.SetGlobalVector(WindDirId, new Vector4(Mathf.Sin(windRad), Mathf.Cos(windRad), windSpeed, 0f));

            RequestReadback();
        }

        // ------------------------------------------------------------------ CPU height queries

        void RequestReadback()
        {
            if (readbackPending || !SystemInfo.supportsAsyncGPUReadback) return;
            readbackPending = true;
            requestTime = lastSimTime;
            requestSpectrum = spectrumVersion;
            AsyncGPUReadback.Request(displacement, 0, 0, Size, 0, Size, 0, Cascades, TextureFormat.RGBAHalf, OnReadback);
            if (FlushAfter) GL.Flush();
        }

        /// <summary>The arena (M20.2): nothing is drawn, so the textures' smaller copies (mips) are not made.</summary>
        public static bool HeightsOnly;
        /// <summary>Arena test key -arenaFlush: the card is told to start on the sea at once, not at the next drawn frame.</summary>
        public static bool FlushAfter;
        /// <summary>How many times the sea was worked out and how many times its heights reached the hulls (-arenaPerf).</summary>
        public static int Sims, Readbacks;

        void OnReadback(AsyncGPUReadbackRequest req)
        {
            readbackPending = false;
            Readbacks++;
            if (req.hasError || this == null) return;
            for (int c = 0; c < Cascades; c++)
            {
                NativeArray<ushort> data = req.GetData<ushort>(c);
                if (cpuDisp[c] == null || cpuDisp[c].Length != data.Length) cpuDisp[c] = new ushort[data.Length];
                data.CopyTo(cpuDisp[c]);
            }
            cpuValid = true;
            heightSpectrum = requestSpectrum;
            if (requestSpectrum != spectrumVersion) crestAt = -1f;   // another sea: its highest point is looked for anew
            if (requestSpectrum != spectrumVersion) ResetVelocity();   // read before the sea changed: not with what comes next
            else NewField(requestTime);
            if (CpuCheck) { checkTime = requestTime; CheckAgainstCpu(); }
        }
        float requestTime;
        int spectrumVersion, requestSpectrum;

        Vector3 SampleCascade(int c, float u, float v)
        {
            if (CpuSim) return c < OceanCpu.Cascades ? cpu.Sample(c, u, v) : Vector3.zero;   // no ripples there (M20.8)
            return SampleHalf(cpuDisp[c], u, v);
        }

        static Vector3 SampleHalf(ushort[] d, float u, float v)
        {
            float fx = u * Size - 0.5f, fy = v * Size - 0.5f;
            int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
            float tx = fx - x0, ty = fy - y0;
            int Wrap(int i) => ((i % Size) + Size) % Size;
            int ax = Wrap(x0), bx = Wrap(x0 + 1), ay = Wrap(y0), by = Wrap(y0 + 1);
            Vector3 Get(int x, int y)
            {
                int i = (y * Size + x) * 4;
                // (Mathf.HalfToFloat is a call into the engine: 96 of them for one height)
                return new Vector3(Unity.Mathematics.math.f16tof32((uint)d[i]), Unity.Mathematics.math.f16tof32((uint)d[i + 1]), Unity.Mathematics.math.f16tof32((uint)d[i + 2]));
            }
            return Vector3.Lerp(Vector3.Lerp(Get(ax, ay), Get(bx, ay), tx),
                                Vector3.Lerp(Get(ax, by), Get(bx, by), tx), ty);
        }

        // ------------------------------------------------------------------ the water's velocity (#164)

        /// <summary>
        /// The water's velocity is the change of cascade 0's displacement (the swell and the long wind sea) between the field
        /// read now and one kept 0.2–0.4 s before, at the same place: the same point of the sea in both, so her own speed
        /// does not enter it. A kept field is taken every VelocityBaseline s into the older of two slots.
        /// </summary>
        const float VelocityBaseline = 0.2f;
        readonly ushort[][] keptDisp = new ushort[2][];
        readonly float[] keptTime = { -1f, -1f };
        float fieldTime = -1f;

        void ResetVelocity() { keptTime[0] = keptTime[1] = -1f; fieldTime = -1f; }

        /// <summary>A new field (of this sea time) is the one read now: keep it if the newer kept one is old enough.</summary>
        void NewField(float time)
        {
            if (time < fieldTime) ResetVelocity();   // the clock went back (a new battle's in the arena)
            fieldTime = time;
            int newer = keptTime[0] >= keptTime[1] ? 0 : 1;
            if (keptTime[newer] >= 0f && time - keptTime[newer] < VelocityBaseline) return;
            int slot = 1 - newer;
            if (CpuSim) cpu.Keep(slot);
            else
            {
                if (keptDisp[slot] == null || keptDisp[slot].Length != cpuDisp[0].Length) keptDisp[slot] = new ushort[cpuDisp[0].Length];
                System.Array.Copy(cpuDisp[0], keptDisp[slot], cpuDisp[0].Length);
            }
            keptTime[slot] = time;
        }

        /// <summary>
        /// #164: the velocity of the water at the surface here from the long waves (cascade 0: the swell and the wind
        /// sea's longer waves), m/s — x, z the orbital flow, y rising. About 0.1–0.2 s behind the field it is read from;
        /// zero until two fields are in, and for a moment after the sea changes.
        /// </summary>
        public Vector3 GetWaterVelocity(Vector3 worldPos)
        {
            if (!cpuValid) return Vector3.zero;
            int older = keptTime[0] <= keptTime[1] ? 0 : 1;
            if (keptTime[older] < 0f) older = 1 - older;
            float dt = fieldTime - keptTime[older];
            if (keptTime[older] < 0f || dt < VelocityBaseline * 0.5f) return Vector3.zero;
            // The water particle here: where its surface point rests (displacement of cascade 0 taken back)
            float l = lengthScales.x;
            var target = new Vector2(worldPos.x, worldPos.z);
            Vector2 p = target;
            for (int i = 0; i < 2; i++)
            {
                Vector3 d = SampleCascade(0, p.x / l, p.y / l) * WaveScale(p).x;
                p = target - new Vector2(d.x, d.z);
            }
            Vector3 now = SampleCascade(0, p.x / l, p.y / l);
            Vector3 was = CpuSim ? cpu.SampleKept(older, p.x / l, p.y / l) : SampleHalf(keptDisp[older], p.x / l, p.y / l);
            Vector3 v = (now - was) * (WaveScale(p).x / dt);
            // The horizontal displacement is the orbit's times the choppiness
            float chop = Mathf.Max(Lambda, 0.05f);
            return new Vector3(v.x / chop, v.y, v.z / chop);
        }

        /// <summary>Displacement of the undisplaced surface point at world (x, z), summing the first <paramref name="cascadeCount"/> cascades.</summary>
        public Vector3 GetDisplacement(Vector2 xz, int cascadeCount = Cascades)
        {
            if (!cpuValid) return Vector3.zero;
            Vector3 sum = Vector3.zero;
            Vector2 scale = WaveScale(xz);
            for (int c = 0; c < Mathf.Min(cascadeCount, Cascades); c++)
            {
                float l = lengthScales[c];
                sum += SampleCascade(c, xz.x / l, xz.y / l) * (c == 0 ? scale.x : scale.y);
            }
            return sum;
        }

        /// <summary>Displacement with the short-wave cascades (1, 2) scaled, matching the hull shelter in the shader.</summary>
        /// <remarks>
        /// The smallest cascade (ripples) is left out: the ocean mesh is too coarse to show it as height,
        /// it only appears in the shading.
        /// </remarks>
        public Vector3 GetDisplacementSheltered(Vector2 xz, float shortWaveScale)
        {
            if (!cpuValid) return Vector3.zero;
            Vector3 sum = SampleCascade(0, xz.x / lengthScales.x, xz.y / lengthScales.x);
            Vector3 shortWaves = SampleCascade(1, xz.x / lengthScales.y, xz.y / lengthScales.y);
            Vector2 scale = WaveScale(xz);
            return sum * scale.x + shortWaves * (shortWaveScale * scale.y);
        }

        /// <summary>
        /// Height of the visible water surface (with hull shelter applied) and the displacement of the surface point there.
        /// </summary>
        public float GetVisibleWaterHeight(Vector3 worldPos, float shortWaveScale, out Vector3 displacement)
        {
            var target = new Vector2(worldPos.x, worldPos.z);
            Vector2 p = target;
            for (int i = 0; i < 3; i++)
            {
                Vector3 d = GetDisplacementSheltered(p, shortWaveScale);
                p = target - new Vector2(d.x, d.z);
            }
            displacement = GetDisplacementSheltered(p, shortWaveScale);
            return SeaLevel + displacement.y;
        }

        /// <summary>Direction the waves travel toward (world, horizontal, unit).</summary>
        public Vector3 WindVector
        {
            get { float r = windDirection * Mathf.Deg2Rad; return new Vector3(Mathf.Sin(r), 0f, Mathf.Cos(r)); }
        }

        /// <summary>The most the sea's zones raise the waves (IslandMap.RebakeZones; 1 in the open sea).</summary>
        public static float WaveScaleTop = 1f;
        float crestTop, crestAt = -1f;
        int crestCascades;

        /// <summary>
        /// #250: no higher than this above <see cref="SeaLevel"/> does <see cref="GetWaterHeight"/> answer anywhere now — for
        /// the many (cannonballs) that fly clear of the sea and need not ask it. The highest point of the field read from
        /// the card, looked for four times a second, with half as much again and 0.5 m over for the fields until the next
        /// look. The arena's sea (CpuSim): no bound, every one asks as before.
        /// </summary>
        public float CrestTop(int cascadeCount = Cascades)
        {
            if (CpuSim) return float.PositiveInfinity;
            if (!cpuValid) return 0f;
            if (crestAt >= 0f && crestCascades == cascadeCount && Time.unscaledTime - crestAt < 0.25f) return crestTop;
            float sum = 0f;
            for (int c = 0; c < Mathf.Min(cascadeCount, Cascades); c++)
            {
                // half floats above zero sort as their bits do; a field with no number in it (infinity, NaN) sorts above all
                var d = cpuDisp[c];
                ushort top = 0;
                for (int i = 1; i < d.Length; i += 4)
                    if (d[i] < 0x8000 && d[i] > top) top = d[i];
                sum += top >= 0x7C00 ? float.PositiveInfinity : Unity.Mathematics.math.f16tof32((uint)top);
            }
            crestTop = sum * Mathf.Max(WaveScaleTop, 1f) * SeaReach.Top * 1.5f + 0.5f;
            crestAt = Time.unscaledTime;
            crestCascades = cascadeCount;
            return crestTop;
        }

        /// <summary>World-space height of the water surface at the given world position (about 1-2 frames late).</summary>
        public float GetWaterHeight(Vector3 worldPos, int cascadeCount = Cascades)
        {
            var target = new Vector2(worldPos.x, worldPos.z);
            Vector2 p = target;
            for (int i = 0; i < 3; i++)
            {
                Vector3 d = GetDisplacement(p, cascadeCount);
                p = target - new Vector2(d.x, d.z);
            }
            return SeaLevel + GetDisplacement(p, cascadeCount).y;
        }
    }
}
