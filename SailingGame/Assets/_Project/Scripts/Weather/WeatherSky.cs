using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Weather
{
    /// <summary>
    /// The sky and the light of the weather, set once per change (a battle, Apply, the time of day or the sun in the
    /// overlay) — the time of day does not move during a battle, so nothing here runs per frame:
    /// the sun light (direction from the snapshot, colour and strength from the air it crosses); the sky baked into a
    /// cubemap (Hidden/SailingGame/SkyBake) that the skybox (SailingGame/Sky) shows and the sea reflects; the ambient
    /// light and the fog colour read back from a small map of the same sky; the colour grade (WeatherPost): the
    /// weather's grade and an exposure that lifts dawn and sunset.
    /// The career's weather goes by its clock (M17.19): the light every frame, the sky baked in parts over the frames and
    /// blended into the one shown (<see cref="Go"/>).
    /// Runs in the editor too (the battle biome at noon until a battle has weather).
    /// </summary>
    [ExecuteAlways]
    public class WeatherSky : MonoBehaviour
    {
        public Light sun;
        public Shader bakeShader;

        [Header("Calibration (2026-12-08, against the old HDRI sky)")]
        [Tooltip("Sky radiance → scene units: at noon-ish (48°) the light from the sky overhead is ~0.45 (the old, partly " +
                 "cloudy HDRI gave 0.63; a clear sky lights less and the shadows are deeper)")]
        public float skyExposure = 21f;
        [Tooltip("Light scattered more than once: the air is also lit by this × the sky's mean (Rayleigh) light. Keeps " +
                 "the sky away from a low sun blue-grey instead of yellow-black")]
        public float multipleScattering = 1.5f;
        [Tooltip("The haze glow around the sun is softly capped near this (scene units): near a low sun it would cover a " +
                 "quarter of the sky, brighter than the disc. 0.6: after the tone mapping the glow stays well below white " +
                 "and the disc stands out (2.5 drowned it; 0.6 still a little bright, 2026-12-08)")]
        public float mieGlowCap = 0.42f;
        [Tooltip("How bright the sky LOOKS (skybox, sea reflections, fog) against the light it gives (ambient, kept as " +
                 "calibrated). At 1 a low sun's sky came out near white on screen, painful (2026-12-08). The exposure " +
                 "boost for a dim sun lifts the scene, not the sky: the sky is dimmed by it too")]
        [Range(0.1f, 1f)] public float skyLook = 0.5f;
        [Tooltip("The fog against the horizon as it looks, away from the sun: darker, so the distant sea stays sea (at 1 " +
                 "it was too light, most under a high sun, 2026-12-08). The far edge of the sea meets the sky as a darker line")]
        [Range(0.3f, 1f)] public float fogLook = 0.7f;
        [Tooltip("... and toward the sun (the sea's fog there: the bright horizon under the sun; darker made the dawn sea grey)")]
        [Range(0.3f, 1.2f)] public float fogLookToSun = 1f;
        [Tooltip("Sun light intensity at 48° in the day's air (the old HDRI sun); lower and redder through more air")]
        public float sunIntensity = 2.6f;
        [Header("Under clouds")]
        [Tooltip("The sun's light turns grey and dims from this cloud coverage to the next (fast at first: 1 − (1 − t)²)")]
        [Range(0f, 1f)] public float cloudGreyFrom = 0.25f, cloudGreyTo = 0.85f;
        [Tooltip("How far toward grey the sun's colour goes under thick clouds")]
        [Range(0f, 1f)] public float cloudGrey = 1f;
        [Tooltip("× the sun's intensity under an overcast. Broken clouds (Heavy) do not dim it: each one's own shadow does, and the " +
                 "sun in the gaps stays bright (2026-12-10, the user)")]
        [Range(0f, 1f)] public float cloudDim = 0.55f;
        [Tooltip("How much of the clear sky's sun colour comes back in the gaps between broken clouds (the light in the shade " +
                 "stays grey; under an overcast it is OvercastGap instead)")]
        [Range(0f, 1f)] public float gapColor = 1f;
        [Tooltip("× the sun's intensity in an overcast's rare gaps (cloudDim elsewhere): a warm patch on a dull day")]
        [Range(0f, 1.5f)] public float overcastGapSun = 0.85f;
        // The light in an overcast's gaps: warm yellow whatever the hour (the low sun's own red read pink on the grey sea,
        // the noon's white would be no patch at all)
        static readonly Color OvercastGap = new Color(1f, 0.82f, 0.52f);
        // What the low sun's colour goes toward under clouds: under broken clouds a warm yellow (greying the red alone
        // left pink — 2026-12-09, the user: heavy yellower), under an overcast a grey a touch cool, no pink
        static readonly Color BrokenTint = new Color(1f, 0.88f, 0.66f), OvercastTint = new Color(0.94f, 0.96f, 1f);
        [Tooltip("The sun's disc in the sky: its radiance (× the colour that gets through the air). Enough to be white after " +
                 "the tone mapping; more only spreads the bloom into a blur around it")]
        public float discBrightness = 10f;
        [Tooltip("The disc's angular radius, degrees (the real sun: 0.27)")]
        [Range(0.1f, 2f)] public float discRadius = 0.4f;

        [Header("Colour grade (task D)")]
        [Tooltip("The neutral grade; each weather layer adds its own (Post grade in Data/Weather)")]
        public WeatherPost post = new WeatherPost();
        [Tooltip("A dim sun lifts the exposure: + this × log2(how many times dimmer than at 48°), stops")]
        public float exposureResponse = 0.35f;
        [Tooltip("... at most this many stops")]
        public float maxExposureBoost = 0.6f;

        [Header("Night (M17.14): dark by the light, not by the exposure, so gunfire and fires stay bright")]
        [ColorUsage(false)] public Color moonColor = new Color(0.88f, 0.93f, 1f);
        public float moonIntensity = 0.13f;
        [Tooltip("The low moon of the twilights: yellower")]
        [ColorUsage(false)] public Color lowMoonColor = new Color(1f, 0.84f, 0.60f);
        public float lowMoonIntensity = 0.095f;
        [Tooltip("× the low moon's glitter path on the sea")]
        [Range(0.5f, 12f)] public float lowMoonPath = 5f;
        [Range(0.5f, 12f)] public float highMoonPath = 2f;
        [Tooltip("The northern lights' light on the scene (bright ones; the faint ones' a little less)")]
        [ColorUsage(false)] public Color auroraColor = new Color(0.80f, 1f, 0.89f);
        public float auroraIntensity = 0.11f;
        [Range(0f, 1f)] public float faintAurora = 0.45f;
        [Tooltip("The lights in the sky: how bright the bright ones are")]
        public float auroraBrightness = 0.16f;
        [Tooltip("× all the night's light but the moon's disc, the stars and the northern lights themselves (F11)")]
        [Range(0.25f, 4f)] public float nightLight = 1f;
        [Tooltip("The sky behind the northern lights is darker: × this")]
        [Range(0.1f, 1f)] public float auroraSky = 0.75f;
        [Tooltip("The night sky's light, linear: overhead, at the horizon, the midnight twilight's in the north, round the moon, the northern lights' glow")]
        public Vector3 nightZenith = new Vector3(0.0072f, 0.0100f, 0.0158f), nightHorizon = new Vector3(0.0185f, 0.0245f, 0.0335f),
            nightTwilight = new Vector3(0.0075f, 0.011f, 0.014f), moonGlow = new Vector3(0.030f, 0.033f, 0.039f), auroraGlow = new Vector3(0.006f, 0.0125f, 0.009f);
        [Tooltip("The twilight nights, linear: overhead, at the horizon, the light sky over the sun, its low warm band; round the low moon")]
        public Vector3 duskZenith = new Vector3(0.0065f, 0.011f, 0.0225f), duskHorizon = new Vector3(0.015f, 0.021f, 0.033f),
            duskTwilight = new Vector3(0.038f, 0.050f, 0.060f), duskWarm = new Vector3(0.075f, 0.033f, 0.013f), lowMoonGlow = new Vector3(0.040f, 0.030f, 0.018f);
        [Tooltip("How bright the night sky looks against the light it gives (skyLook by day)")]
        [Range(0.1f, 1.5f)] public float nightLook = 0.7f;
        [Tooltip("The exposure by night, stops on top of the neutral one")]
        public float nightExposure = 0.1f;
        public float starBrightness = 0.8f;
        [Tooltip("The moon's disc: radiance, and its radius in degrees (the real one: 0.26)")]
        public float moonDisc = 1.1f;
        /// <summary>A new moon's light × the full one's (the user, 2026-12-25: a night must stay playable), and the midnight sky's.</summary>
        const float NewMoonLight = 0.2f, NewMoonSky = 0.6f;
        /// <summary>The dark side × the lit one, and how far the light on the moon leans down to the horizon, degrees.</summary>
        const float DarkSide = 0.015f, MoonLean = 26f;
        [Range(0.1f, 2f)] public float moonRadius = 0.55f;

        [Header("Quality")]
        [Tooltip("The northern lights' map of the northern sky, pixels")]
        public Vector2Int auroraMapSize = new Vector2Int(1536, 384);
        [Tooltip("Sky cubemap face, pixels. The sky is smooth (the disc is drawn on top), 256 is plenty")]
        public int cubeSize = 256;

        const int LatW = 64, LatH = 32;

        RenderTexture cube, latLong;
        Material bakeMat;
        CommandBuffer cmd;
        readonly MaterialPropertyBlock[] faces = new MaterialPropertyBlock[7];

        static readonly int LookId = Shader.PropertyToID("_WeatherSkyLook"), GreyId = Shader.PropertyToID("_SkyGrey"),
            GreyTintId = Shader.PropertyToID("_SkyGreyTint");
        static readonly int ScaleId = Shader.PropertyToID("_SkyScale"), FogId = Shader.PropertyToID("_WeatherFog");
        static readonly int MultipleId = Shader.PropertyToID("_SkyMultiple"), MieOnId = Shader.PropertyToID("_SkyMieOn"),
                            MieCapId = Shader.PropertyToID("_SkyMieCap");
        static readonly int SunDirId = Shader.PropertyToID("_SkySunDir"), MieId = Shader.PropertyToID("_SkyMie"),
                            ExposureId = Shader.PropertyToID("_SkyExposure"), FaceId = Shader.PropertyToID("_SkyFace"),
                            CubeId = Shader.PropertyToID("_WeatherSkyCube"), GapId = Shader.PropertyToID("_WeatherSunGap"), GapFromId = Shader.PropertyToID("_WeatherSunGapFrom"), WSunDirId = Shader.PropertyToID("_WeatherSunDir"),
                            DiscId = Shader.PropertyToID("_WeatherSunDisc"), DiscDirId = Shader.PropertyToID("_WeatherDiscDir"),
                            MoonDirId = Shader.PropertyToID("_SkyMoonDir"), WasId = Shader.PropertyToID("_SkyWas"),
                            NextId = Shader.PropertyToID("_SkyNext"), LowPathId = Shader.PropertyToID("_LowSunPath"), StarTurnId = Shader.PropertyToID("_StarTurn"), MixId = Shader.PropertyToID("_SkyMix");

        static readonly int NightId = Shader.PropertyToID("_NightSky"), MoonLightId = Shader.PropertyToID("_MoonLight"), SkyNightId = Shader.PropertyToID("_SkyNight"),
                            ZenithId = Shader.PropertyToID("_NightZenith"), HorizonId = Shader.PropertyToID("_NightHorizon"),
                            TwilightId = Shader.PropertyToID("_NightTwilight"), GlowId = Shader.PropertyToID("_NightGlow"),
                            WarmId = Shader.PropertyToID("_NightWarm"), NightSunId = Shader.PropertyToID("_NightSunDir"),
                            AuroraGlowId = Shader.PropertyToID("_NightAurora"), AuroraMapId = Shader.PropertyToID("_AuroraMap"),
                            AuroraParamsId = Shader.PropertyToID("_AuroraParams");
        static readonly int AuroraFootId = Shader.PropertyToID("_AuroraFoot");
        const int FootRows = 192;   // Aurora.shader → ROWS
        RenderTexture auroraMap, auroraFoot;
        Material auroraMat;
        CommandBuffer auroraCmd;
        float auroraNow;   // the northern lights tonight: 0 none, faintAurora, 1 bright

        /// <summary>What the last bake did, for the overlay and the log.</summary>
        public string Summary { get; private set; } = "";

        void OnEnable()
        {
            WeatherSystem.Changed += OnChanged;
            Refresh();
        }

        void OnDisable()
        {
            WeatherSystem.Changed -= OnChanged;
            Release();
            Shader.SetGlobalVector(FogId, Vector4.zero);   // the sea back on Unity's fog
            Shader.SetGlobalVector(GapId, Vector4.zero);
            Shader.SetGlobalVector(NightId, Vector4.zero);
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            UnityEditor.EditorApplication.delayCall += () => { if (this != null && isActiveAndEnabled) Refresh(); };
        }
#endif

        void OnChanged(WeatherSystem w)
        {
            if (w.Following && !w.BattleStart) return;   // Update goes after it
            Bake(w.Snapshot);
        }

        /// <summary>Bakes the weather now, or the preview (the battle biome at noon) if there is none yet.</summary>
        public void Refresh()
        {
            var w = WeatherSystem.Instance != null ? WeatherSystem.Instance : FindAnyObjectByType<WeatherSystem>();
            if (w != null && w.Selection.state != null) { Bake(w.Snapshot); return; }
            var db = w != null ? w.database : null;
            var sel = new WeatherSelection();
            if (db != null)
            {
                sel.biome = db.Biome != null ? db.Biome : (db.biomes.Length > 0 ? db.biomes[0] : null);
                foreach (var t in db.times) if (t != null && t.side == TimeOfDay.Side.Noon) sel.time = t;
            }
            var snap = new WeatherSnapshot();
            WeatherResolver.SetSun(ref snap, sel, SunPosition.BaseHour(sel.biome, sel.time));
            WeatherResolver.SetGrade(ref snap, sel);
            Bake(snap);
        }

        // ------------------------------------------------------------------ the northern lights

        /// <summary>PerfSweep: the sky stands as it is.</summary>
        internal static bool SweepStill;

        /// <summary>What runs per frame: the sky of a moving sun, and under the northern lights their map, every other frame.</summary>
        void Update()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("Sky");
            if (auroraNow > 0f && Application.isPlaying && (Time.frameCount & 1) == 0) DrawAurora();
            var weather = WeatherSystem.Instance;
            if (SweepStill) return;
            if (weather != null && weather.Following && bakeShader != null && !SailingGame.Core.Looks.Off) Go(weather.Snapshot);
            else Stop();
        }

        void DrawAurora()
        {
            if (SailingGame.Core.Looks.Off) return;
            if (auroraMat == null)
            {
                var sh = Resources.Load<Shader>("Aurora");
                if (sh == null) { Debug.LogWarning("[Weather] no Aurora shader"); auroraNow = 0f; Shader.SetGlobalVector(NightId, Vector4.zero); return; }
                auroraMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            }
            if (auroraMap == null)
            {
                var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float) ? RenderTextureFormat.RGB111110Float : RenderTextureFormat.ARGBHalf;
                auroraFoot = new RenderTexture(auroraMapSize.x, FootRows, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                    { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave, name = "Aurora Footprint" };
                auroraFoot.Create();
                auroraMat.SetTexture(AuroraFootId, auroraFoot);
                auroraMap = new RenderTexture(auroraMapSize.x, auroraMapSize.y, 0, format, RenderTextureReadWrite.Linear)
                {
                    useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave, name = "Aurora",
                };
                auroraMap.Create();
                Shader.SetGlobalTexture(AuroraMapId, auroraMap);
            }
            if (auroraCmd == null) auroraCmd = new CommandBuffer { name = "Aurora" };
            auroraMat.SetVector(AuroraParamsId, new Vector4(Time.timeSinceLevelLoad, auroraBrightness * auroraNow, auroraNow, 0f));
            auroraCmd.Clear();
            auroraCmd.SetRenderTarget(auroraFoot);
            auroraCmd.DrawProcedural(Matrix4x4.identity, auroraMat, 0, MeshTopology.Triangles, 3);
            auroraCmd.SetRenderTarget(auroraMap);
            auroraCmd.DrawProcedural(Matrix4x4.identity, auroraMat, 1, MeshTopology.Triangles, 3);
            auroraCmd.GenerateMips(auroraMap);
            Graphics.ExecuteCommandBuffer(auroraCmd);
        }

        // ------------------------------------------------------------------ the bake

        static readonly int ShadowlessId = Shader.PropertyToID("_Shadowless");
        LightShadows? dayShadows;   // as the scene has them

        void Bake(in WeatherSnapshot snap)
        {
            if (bakeShader == null) { Debug.LogWarning("[Weather] WeatherSky has no bake shader (rebuild the scene)"); return; }
            // The arena draws nothing and runs without a graphics card (M20.8): the bake only drew there and logged
            // "SkyBake: invalid pass index" once a battle (10 000 errors in ref1). Everything it sets is looks (the sun light,
            // the sky, reflections, ambient, fog, grade); its read-back was already skipped there (ReadSky)
            if (SailingGame.Core.Looks.Off) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Ensure();
            Stop();
            Light(snap);
            if (auroraNow > 0f && Application.isPlaying) DrawAurora();
            Paint(snap);
            DrawAir();
            var first = AsyncGPUReadback.Request(latLong, 0, TextureFormat.RGBAFloat);
            first.WaitForCompletion();
            AirLight(first);

            // The sky: six cube faces and the small latitude-longitude map, in one go on the GPU
            cmd.Clear();
            for (int f = 0; f < 6; f++) DrawFace(cube, f);
            cmd.GenerateMips(cube);
            DrawMap();
            Graphics.ExecuteCommandBuffer(cmd);
            Shader.SetGlobalTexture(CubeId, cube);
            // The sea's reflections: the sky without the disc (the sun's glint is the water shader's own)
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = cube;

            // Ambient light and fog from the same sky
            var map = AsyncGPUReadback.Request(latLong, 0, TextureFormat.RGBAFloat);
            map.WaitForCompletion();
            string ambient = "";
            if (ReadSky(map, out var px)) { ambient = Ambient(px, snap, out lightNext); Show(lightNext); }
            Regrade();

            Color lc = sun != null ? sun.color : Color.black;
            float li = sun != null ? sun.intensity : 0f;
            Debug.Log(System.FormattableString.Invariant(
                $"[Weather] sky: {Summary}; light {li:F2} ({lc.r:F2}, {lc.g:F2}, {lc.b:F2}), exposure +{exposureBoost:F2}; post {post.Weather}; {ambient}; baked in {clock.Elapsed.TotalMilliseconds:F1} ms"));
        }

        float cloudy, painted;   // how grey it is under the clouds, as Light had it; how bright the sky looks, as it was painted last

        /// <summary>The exposure (a dim sun lifts the scene) and how bright the sky looks under it.</summary>
        void Looks(in WeatherSnapshot snap, float rel, out float boost, out float look)
        {
            boost = Mathf.Clamp(-exposureResponse * Mathf.Log(Mathf.Max(rel, 1e-3f), 2f), 0f, maxExposureBoost);
            look = skyLook * Mathf.Pow(2f, -boost);
            boost = Mathf.Lerp(boost, nightExposure, snap.NightShare);
            look = Mathf.Lerp(look, nightLook, snap.NightShare);
        }

        const float DiscLow = 2f;   // deg: lower it is fainter than the sky round it

        /// <summary>All that is worked out at once: the light, its disc, the night's lights, how bright the sky looks.</summary>
        void Light(in WeatherSnapshot snap)
        {
            Vector3 toSun = snap.LightDirection;   // by night the moon, or the northern lights
            Shader.SetGlobalVector(DiscDirId, toSun);
            var biome = snap.byClock && WeatherSystem.Instance != null ? WeatherSystem.Instance.Selection.biome : null;
            Shader.SetGlobalMatrix(StarTurnId, biome == null ? Matrix4x4.identity   // a night that stands: its stars do
                : Matrix4x4.Rotate(Quaternion.AngleAxis(-15f * snap.solarHour, SunPosition.Direction(biome.latitude, 0f))));
            if (toSun.y < 0.01f && snap.byClock) toSun = new Vector3(toSun.x, 0.01f, toSun.z).normalized;   // under the horizon it gives next to nothing, and nothing is lit from below
            float high = snap.MoonHigh, shine = snap.MoonShine;
            bool night = snap.night != NightLight.None, low = TimeOfDay.IsTwilight(snap.night), young = snap.night == NightLight.FaintAurora, moon = low || young || snap.night == NightLight.Moon;
            auroraNow = snap.night == NightLight.BrightAurora ? 1f : snap.night == NightLight.FaintAurora ? faintAurora : 0f;
            // The moon's phase (the career's, #329): its light, the glow round it and its path on the sea; the aurora's young moon has its own
            float lit = moon && !young ? snap.MoonLit : 1f, moonlight = Mathf.Lerp(NewMoonLight, 1f, lit);
            float mie = Mie(snap.turbidity);

            // The sun light: the colour that gets through the air, dimmer the more air it crosses
            Vector3 t = Transmittance(snap.sunElevation, mie);
            float rel = Lum(t) / ReferenceLum;
            // Under thick clouds the sun's light, the sky and its glow are grey (the light also dimmer): what comes
            // through is scattered by the cloud, not the low sun's yellow and pink (2026-12-09, the user; thin clouds
            // keep it). Heavy (0.6) ~83% grey, overcast (0.88) all grey. The simple form for E2; under each cloud — E3
            cloudy = snap.clouds.Grey(cloudGreyFrom, cloudGreyTo);   // (less where the level keeps the sun: squall clouds)
            Color tint = Color.Lerp(BrokenTint, OvercastTint, CloudLook.Overcastness(cloudy));
            // No shadows by night (2026-12-11, the user): the dearest part of the frame after the sea. M17.14
            if (sun != null)
            {
                dayShadows ??= sun.shadows;
                sun.shadows = night ? LightShadows.None : dayShadows.Value;
                Shader.SetGlobalFloat(ShadowlessId, night ? 1f : 0f);
            }
            if (sun != null && night)
            {
                sun.transform.rotation = Quaternion.LookRotation(-toSun);
                sun.color = young ? Color.Lerp(moonColor, auroraColor, 0.4f) : moon ? Color.Lerp(lowMoonColor, moonColor, high) : auroraColor;
                sun.intensity = moon && !young ? Mathf.Lerp(lowMoonIntensity, moonIntensity, high) * shine : auroraIntensity * Mathf.Lerp(0.6f, 1f, auroraNow);
                sun.intensity *= moonlight * nightLight * Mathf.Lerp(1f, cloudDim, CloudLook.Overcastness(cloudy));   // clouds before the moon: only the career has thick ones by night
                Shader.SetGlobalVector(GapId, new Vector4(1f, 1f, 1f, 0f));
            }
            else if (sun != null)
            {
                sun.transform.rotation = Quaternion.LookRotation(-toSun);
                float m = Mathf.Max(t.x, Mathf.Max(t.y, t.z), 1e-4f);
                var clear = new Color(t.x / m, t.y / m, t.z / m);
                sun.color = Color.Lerp(clear, tint, cloudy * cloudGrey);
                sun.intensity = sunIntensity * rel * Mathf.Lerp(1f, cloudDim, CloudLook.Overcastness(cloudy));

                // In the gaps the sun keeps its own colour (2026-12-10, the user): what turns the greyed light into it, for
                // the shaders to multiply where no cloud stands before the sun (WeatherFog.hlsl → CloudGapTint). A deep
                // colour is darker than the grey one: half of that (in stops) is given back, the gaps are to be bright
                float over = CloudLook.Overcastness(cloudy);
                Color own = Color.Lerp(clear.linear, OvercastGap.linear, over), now = sun.color.linear;
                float lumOwn = Lum(new Vector3(own.r, own.g, own.b)), lumNow = Lum(new Vector3(now.r, now.g, now.b));
                float same = lumNow / Mathf.Max(lumOwn, 1e-4f);   // as bright as the greyed light
                float lift = Mathf.Lerp(Mathf.Sqrt(same), same * overcastGapSun / Mathf.Max(cloudDim, 0.05f), over);
                Shader.SetGlobalVector(GapId, new Vector4(
                    own.r * lift / Mathf.Max(now.r, 1e-3f), own.g * lift / Mathf.Max(now.g, 1e-3f), own.b * lift / Mathf.Max(now.b, 1e-3f),
                    gapColor));
                // From which shadow on it is a gap: under an overcast the thin places count too, clean holes are few
                Shader.SetGlobalVector(GapFromId, new Vector4(Mathf.Lerp(0.35f, 0.2f, over), Mathf.Lerp(0.95f, 0.65f, over)));
            }

            // The sun's path on the sea comes and goes with its disc (#328, the user): as bright as by a sun at DiscLow, by how
            // much of the disc is up; the light itself is next to nothing that low. What it lacks goes to the glint alone
            Vector4 path = Vector4.zero;
            float up = Mathf.InverseLerp(-discRadius, discRadius, snap.sunElevation);
            if (snap.byClock && !night && sun != null && snap.sunElevation < DiscLow && up > 0f)
            {
                Vector3 l = Transmittance(DiscLow, mie);
                float m = Mathf.Max(l.x, 1e-4f);
                Color c = Color.Lerp(new Color(l.x / m, l.y / m, l.z / m), tint, cloudy * cloudGrey).linear
                    * (sunIntensity * Lum(l) / ReferenceLum * Mathf.Lerp(1f, cloudDim, CloudLook.Overcastness(cloudy)) * up), has = sun.color.linear * sun.intensity;
                path = new Vector4(Mathf.Max(0f, c.r - has.r), Mathf.Max(0f, c.g - has.g), Mathf.Max(0f, c.b - has.b), 0f);
            }
            Shader.SetGlobalVector(LowPathId, path);

            Looks(snap, rel, out float boost, out float look);
            Shader.SetGlobalVector(NightId, night ? new Vector4(auroraNow, Mathf.Max(starBrightness * snap.StarShine * (moon ? Mathf.Lerp(0.4f, Mathf.Lerp(1f, 0.6f, lit), high) : 1f), 1e-5f),
                (moon ? Mathf.Lerp(lowMoonPath, highMoonPath, high) : 0f) * lit / moonlight, moon ? 1f : 0f) : Vector4.zero);
            if (moon) Shader.SetGlobalVector(MoonLightId, MoonLight(young ? 0.2985f : snap.moon, young ? 36.9f : MoonLean));
            Shader.SetGlobalFloat(LookId, look);   // the clouds look as bright as the sky behind them (WeatherClouds)

            // the sea's fog (Ocean shader); the brighter side goes round to the moon's when there is none
            float side = snap.byClock ? Mathf.Clamp01(Mathf.Abs(snap.sunElevation - WeatherSnapshot.LightsSwap) / 3f) : 1f;
            Shader.SetGlobalVector(FogId, new Vector4(1f, fogLook, Mathf.Lerp(fogLook, fogLookToSun, side), 0f));
            Shader.SetGlobalVector(WSunDirId, toSun);
            // The disc is no dimmer than just risen: by its middle's height its first edge would be black (#328, the user); all under the horizon — gone
            Vector3 through = snap.byClock && snap.sunElevation < DiscLow ? Transmittance(DiscLow, mie) * Mathf.InverseLerp(-discRadius - 0.2f, -discRadius, snap.sunElevation) : t;
            Vector3 disc = Vector3.Lerp(through, new Vector3(tint.r, tint.g, tint.b) * Lum(through), cloudy * cloudGrey);
            Shader.SetGlobalVector(DiscId, new Vector4(disc.x * discBrightness, disc.y * discBrightness, disc.z * discBrightness,
                                                       Mathf.Sin(discRadius * Mathf.Deg2Rad)));
            if (night)
            {
                Vector3 face = Vector3.Lerp(new Vector3(1f, 0.78f, 0.42f), new Vector3(0.92f, 0.96f, 1f), high) * (moonDisc * shine);
                Shader.SetGlobalVector(DiscId, moon ? new Vector4(face.x, face.y, face.z, Mathf.Sin(Mathf.Lerp(1.3f, 1f, high) * moonRadius * Mathf.Deg2Rad)) : Vector4.zero);
            }
            grade = snap.grade;
            exposureBoost = boost;
            Summary = System.FormattableString.Invariant(
                $"sun {snap.sunElevation:F0}° at {snap.sunAzimuth:F0}° ({SunPosition.Compass(snap.sunAzimuth)}), {SunPosition.Clock(snap.solarHour)} solar, haze {snap.turbidity:F1}{(night ? $", night: {snap.night}{(moon ? $", moon {snap.moon:+0.00;-0.00;0} ({lit * 100f:F0}% lit)" : "")}" : "")}");
        }

        /// <summary>What the sky is baked with.</summary>
        void Paint(in WeatherSnapshot snap)
        {
            Looks(snap, Lum(Transmittance(snap.sunElevation, Mie(snap.turbidity))) / ReferenceLum, out _, out painted);
            float high = snap.MoonHigh, lit = snap.night == NightLight.FaintAurora ? 1f : snap.MoonLit, mie = Mie(snap.turbidity);
            bool young = snap.night == NightLight.FaintAurora, moon = snap.byClock || young || snap.night == NightLight.Moon || TimeOfDay.IsTwilight(snap.night);
            Color tint = Color.Lerp(BrokenTint, OvercastTint, CloudLook.Overcastness(cloudy));
            bakeMat.SetVector(SkyNightId, new Vector4(snap.NightShare, 1f - high));
            float dark = nightLight * (auroraNow > 0f ? auroraSky : Mathf.Lerp(1f, moon ? Mathf.Lerp(NewMoonSky, 1f, lit) : 1f, high));   // a twilight's sky is the sun's
            bakeMat.SetVector(ZenithId, Vector3.Lerp(duskZenith, nightZenith, high) * dark);
            bakeMat.SetVector(HorizonId, Vector3.Lerp(duskHorizon, nightHorizon, high) * dark);
            bakeMat.SetVector(TwilightId, Vector3.Lerp(duskTwilight, nightTwilight, high) * dark);
            bakeMat.SetVector(WarmId, duskWarm * (dark * (1f - high)));
            bakeMat.SetVector(NightSunId, SunPosition.Direction(0f, snap.sunAzimuth));   // where the twilight is
            bakeMat.SetVector(GlowId, (young ? moonGlow * 0.35f : moon ? Vector3.Lerp(lowMoonGlow, moonGlow, high) * snap.MoonShine : Vector3.zero) * (lit * nightLight * (1f - cloudy)));
            bakeMat.SetVector(AuroraGlowId, auroraGlow * (auroraNow * nightLight));
            for (int f = 0; f < 6; f++) faces[f].SetFloat(ScaleId, painted);

            bakeMat.SetVector(SunDirId, snap.byClock ? snap.DaySun : snap.LightDirection);
            bakeMat.SetVector(MoonDirId, snap.LightDirection);
            bakeMat.SetFloat(GreyId, cloudy * cloudGrey);   // the sky, its glow, the ambient and fog read from it: grey too
            bakeMat.SetVector(GreyTintId, tint);
            bakeMat.SetFloat(MieId, mie);
            bakeMat.SetFloat(ExposureId, skyExposure);
            bakeMat.SetFloat(MieCapId, Mathf.Max(mieGlowCap, 0.01f));
        }

        /// <summary>First the light scattered once by the air itself (no haze glow), into the small map: its mean lights the air again.</summary>
        void DrawAir()
        {
            bakeMat.SetFloat(MieOnId, 0f);
            bakeMat.SetVector(MultipleId, Vector4.zero);
            cmd.Clear();
            DrawMap();
            Graphics.ExecuteCommandBuffer(cmd);
        }

        void DrawMap()
        {
            cmd.SetRenderTarget(latLong);
            cmd.DrawProcedural(Matrix4x4.identity, bakeMat, 0, MeshTopology.Triangles, 3, 1, faces[6]);
        }

        void DrawFace(RenderTexture to, int f, int pass = 0)
        {
            cmd.SetRenderTarget(to, 0, (CubemapFace)f);
            cmd.DrawProcedural(Matrix4x4.identity, bakeMat, pass, MeshTopology.Triangles, 3, 1, faces[f]);
        }

        /// <summary>The air's own light, read back, into the bake proper.</summary>
        void AirLight(AsyncGPUReadbackRequest req)
        {
            Vector3 airLight = Vector3.zero;
            if (ReadSky(req, out var first))
            {
                float wsum = 0f;
                for (int y = 0; y < LatH / 2; y++)   // the upper half: cos-weighted mean over the sky
                {
                    float w = Mathf.Cos((0.5f - (y + 0.5f) / LatH) * Mathf.PI);
                    for (int x = 0; x < LatW; x++) { var c = first[y * LatW + x]; airLight += new Vector3(c.r, c.g, c.b) * w; wsum += w; }
                }
                airLight *= multipleScattering / (wsum * skyExposure);
            }

            bakeMat.SetFloat(MieOnId, 1f);
            bakeMat.SetVector(MultipleId, airLight);
        }

        // ------------------------------------------------------------------ the moving sun (M17.19)

        // Each sky is baked for the moment it will be whole on the screen, so what is shown keeps up with the light.
        // The sky shown is blended, every other frame, between the last two baked ones; the next is baked meanwhile: its air
        // (read back when it is ready, nobody waits), a face a frame, its small map. All that is lit by it follows the blend
        RenderTexture was, next, ahead;
        struct SkyLight { public SphericalHarmonicsL2 ambient; public Color fog; }
        SkyLight lightWas, lightNext, lightAhead;
        enum Part { None, Air, Faces, Map, Ready }
        Part part;
        int face;
        AsyncGPUReadbackRequest reading;
        WeatherSnapshot baking, baked;
        float mix, over, overNext, said, hourWas, pace;   // pace: hours of the sun a second
        bool going;

        void Go(in WeatherSnapshot snap)
        {
            if (cube == null || lightNext.fog.a == 0f) return;   // nothing baked at once yet
            Light(snap);
            if (Time.unscaledDeltaTime > 0f)
            {
                float went = going ? Mathf.DeltaAngle(hourWas * 15f, snap.solarHour * 15f) / 15f / Time.unscaledDeltaTime : 0f;
                pace = went <= 0f ? 0f : pace <= 0f ? went : Mathf.Lerp(pace, went, 0.1f);
                hourWas = snap.solarHour;
            }
            if (!going)
            {
                going = true;
                was ??= Sky("Weather Sky A", false);
                next ??= Sky("Weather Sky B", false);
                ahead ??= Sky("Weather Sky C", false);
                for (int f = 0; f < 6; f++) Graphics.CopyTexture(cube, f, 0, next, f, 0);
                (lightWas, mix, part, baked, said) = (lightNext, 1f, Part.None, snap, Time.unscaledTime);
            }
            switch (part)
            {
                case Part.None:
                {
                    // a step of the sky, and how long it takes the sun; both the blend going on and the next one lie before it is whole
                    float height = Mathf.Abs(snap.sunElevation), step = height < 12f ? 0.2f : height < 20f ? 0.5f : 1f;
                    overNext = pace > 0f ? Mathf.Clamp(step / (15f * pace), 0.25f, 5f) : 1f;
                    var then = snap;
                    if (pace > 0f) WeatherResolver.SunByClock(ref then, WeatherSystem.Instance.Selection.biome, Mathf.Repeat(snap.solarHour + pace * ((1f - mix) * over + overNext), 24f));
                    if (!Another(baked, then)) break;
                    baking = then;
                    Paint(then);
                    DrawAir();
                    reading = AsyncGPUReadback.Request(latLong, 0, TextureFormat.RGBAFloat);
                    part = Part.Air;
                    break;
                }
                case Part.Air:
                    if (!reading.done) break;
                    AirLight(reading);
                    cmd.Clear();
                    DrawMap();
                    Graphics.ExecuteCommandBuffer(cmd);
                    reading = AsyncGPUReadback.Request(latLong, 0, TextureFormat.RGBAFloat);
                    face = 0;
                    part = Part.Faces;
                    // its small map is read as soon as it is there: the request does not outlive a few frames
                    mapRead = false;
                    break;
                case Part.Faces:
                    ReadMap();
                    cmd.Clear();
                    DrawFace(ahead, face);
                    Graphics.ExecuteCommandBuffer(cmd);
                    if (++face == 6) part = Part.Map;
                    break;
                case Part.Map:
                    if (ReadMap()) part = Part.Ready;
                    break;
            }
            if (part == Part.Ready && mix >= 1f)
            {
                (was, next, ahead) = (next, ahead, was);
                lightWas = lightNext;
                lightNext = lightAhead;
                baked = baking;
                mix = 0f;
                part = Part.None;
                over = overNext;
            }
            bool still = mix >= 1f;
            mix = Mathf.Min(1f, mix + Time.unscaledDeltaTime / Mathf.Max(over, 0.01f));
            if (!still && ((Time.frameCount & 1) == 0 || mix >= 1f))
            {
                bakeMat.SetTexture(WasId, was);
                bakeMat.SetTexture(NextId, next);
                bakeMat.SetFloat(MixId, mix);
                cmd.Clear();
                for (int f = 0; f < 6; f++) DrawFace(cube, f, 1);
                cmd.GenerateMips(cube);
                Graphics.ExecuteCommandBuffer(cmd);
                Show(new SkyLight { ambient = lightWas.ambient * (1f - mix) + lightNext.ambient * mix, fog = Color.Lerp(lightWas.fog, lightNext.fog, mix) });
            }
            if ((Time.frameCount & 1) == 0) Regrade();
            if (Time.unscaledTime - said < 60f) return;
            said = Time.unscaledTime;
            Debug.Log($"[Weather] sky by the clock: {Summary}");
        }

        void Stop()
        {
            if (!going) return;
            going = false;
            if (part == Part.Air || part == Part.Faces || part == Part.Map) reading.WaitForCompletion();   // the map is drawn over next
            part = Part.None;
        }

        bool mapRead;
        bool ReadMap()
        {
            if (mapRead) return true;
            if (!reading.done) return false;
            mapRead = true;
            if (ReadSky(reading, out var px)) Ambient(px, baking, out lightAhead);
            else lightAhead = lightNext;
            return true;
        }

        /// <summary>The sky has changed enough to be baked again: a low sun colours it fast.</summary>
        static bool Another(in WeatherSnapshot a, in WeatherSnapshot b)
        {
            return Vector3.Angle(a.SunDirection, b.SunDirection) > 0.02f
                || Mathf.Abs(a.clouds.coverage - b.clouds.coverage) > 0.01f || Mathf.Abs(a.clouds.sunKeep - b.clouds.sunKeep) > 0.02f || Mathf.Abs(a.turbidity - b.turbidity) > 0.03f;
        }

        /// <summary>Toward the sun from the moon, as it is seen: right, up, to us. It grows on its right side, wanes to its left (the northern half).</summary>
        static Vector4 MoonLight(float phase, float lean)
        {
            float a = 2f * Mathf.PI * phase, side = -Mathf.Sin(a);
            lean *= Mathf.Deg2Rad;
            return new Vector4(side * Mathf.Cos(lean), -Mathf.Abs(side) * Mathf.Sin(lean), Mathf.Cos(a), DarkSide);
        }

        PostGrade grade;        // the weather's, and the dim sun's exposure, as baked last
        float exposureBoost;

        /// <summary>The colour grade again: the weather's, the fog's and the snow's (FogEffect and RainEffect call it when theirs change).</summary>
        public void Regrade() => post.Apply(grade
            + (FogEffect.Instance != null ? FogEffect.Instance.Grade : default)
            + (RainEffect.Instance != null ? RainEffect.Instance.Grade : default), exposureBoost);

        readonly Color[][] skies = new Color[3][];   // the first pass's, and the last map read beside the one in skyRead
        int skyAt;

        /// <summary>The small sky map that was read back; rows top (up) first.</summary>
        bool ReadSky(AsyncGPUReadbackRequest req, out Color[] px)
        {
            px = null;
            if (req.hasError)
            {
                Debug.LogWarning("[Weather] could not read the sky back: the ambient light and fog are left as they were");
                return false;
            }
            NativeArray<Color> raw = req.GetData<Color>();
            // Which way up the rows came back: the alpha carries the direction's height
            bool topFirst = raw[0].a > raw[(LatH - 1) * LatW].a;
            skyAt = (skyAt + 1) % skies.Length;
            if (skies[skyAt] == skyRead && skyRead != null) skyAt = (skyAt + 1) % skies.Length;
            px = skies[skyAt] ??= new Color[LatW * LatH];
            for (int y = 0; y < LatH; y++)
                NativeArray<Color>.Copy(raw, (topFirst ? y : LatH - 1 - y) * LatW, px, y * LatW, LatW);
            return true;
        }

        Color[] skyRead;    // the sky the ambient light was last made of
        float skyMatch;
        /// <summary>Another one each time the ambient light is made anew.</summary>
        public int SkyVersion { get; private set; }

        /// <summary>#336. The part of the ambient light that comes from a side of the sky: weight (direction) 0…1.</summary>
        public SphericalHarmonicsL2 AmbientFrom(System.Func<Vector3, float> weight)
        {
            var sh = new SphericalHarmonicsL2();
            if (skyRead == null) return sh;
            float dEl = Mathf.PI / LatH, dAz = 2f * Mathf.PI / LatW;
            for (int y = 0; y < LatH; y++)
            {
                float el = (0.5f - (y + 0.5f) / LatH) * Mathf.PI, cos = Mathf.Cos(el), sin = Mathf.Sin(el);
                for (int x = 0; x < LatW; x++)
                {
                    float az = (x + 0.5f) / LatW * 2f * Mathf.PI;
                    var dir = new Vector3(cos * Mathf.Sin(az), sin, cos * Mathf.Cos(az));
                    float w = weight(dir);
                    if (w > 0f) sh.AddDirectionalLight(dir, skyRead[y * LatW + x], w * cos * dEl * dAz / Mathf.PI * skyMatch);
                }
            }
            return sh;
        }

        /// <summary>
        /// The ambient probe (each texel of the map as a light from its direction) and the fog colour: the horizon away
        /// from the sun (the glow around a low sun would tint all the fog).
        /// </summary>
        string Ambient(Color[] px, in WeatherSnapshot snap, out SkyLight light)
        {
            Vector3 toSun = snap.LightDirection;
            float sunAzimuth = Mathf.Atan2(toSun.x, toSun.z) * Mathf.Rad2Deg, look = painted;
            var sh = new SphericalHarmonicsL2();
            Vector3 horizon = Vector3.zero, upDirect = Vector3.zero;
            int horizonN = 0;
            float dEl = Mathf.PI / LatH, dAz = 2f * Mathf.PI / LatW;
            for (int y = 0; y < LatH; y++)
            {
                float el = (0.5f - (y + 0.5f) / LatH) * Mathf.PI;
                for (int x = 0; x < LatW; x++)
                {
                    float az = (x + 0.5f) / LatW * 2f * Mathf.PI;
                    var dir = new Vector3(Mathf.Cos(el) * Mathf.Sin(az), Mathf.Sin(el), Mathf.Cos(el) * Mathf.Cos(az));
                    var c = px[y * LatW + x];
                    float w = Mathf.Cos(el) * dEl * dAz / Mathf.PI;   // solid angle / π: a Lambert surface facing it
                    sh.AddDirectionalLight(dir, new Color(c.r, c.g, c.b), w);
                    if (dir.y > 0f) upDirect += new Vector3(c.r, c.g, c.b) * (w * dir.y);
                    if (el > 0f && el < 6f * Mathf.Deg2Rad && Mathf.Abs(Mathf.DeltaAngle(az * Mathf.Rad2Deg, sunAzimuth)) > 60f)
                    { horizon += new Vector3(c.r, c.g, c.b); horizonN++; }
                }
            }
            // Unity's AddDirectionalLight is scaled its own way (it came out 2× the sky's light, 2026-12-08): match the
            // probe to the light the sky really gives a surface facing up
            var probe = new Color[1];
            sh.Evaluate(new[] { Vector3.up }, probe);
            float probeUp = Lum(new Vector3(probe[0].r, probe[0].g, probe[0].b));
            float match = probeUp > 1e-6f ? Lum(upDirect) / probeUp : 1f;
            sh *= match;
            (skyRead, skyMatch) = (px, match);
            SkyVersion++;
            light = new SkyLight { ambient = sh, fog = RenderSettings.fogColor };
            light.fog.a = 1f;
            if (horizonN > 0)
            {
                horizon *= look * fogLook / horizonN;   // the horizon as it looks, a little darker
                float m = Mathf.Max(horizon.x, Mathf.Max(horizon.y, horizon.z));
                if (m > 1f) horizon /= m;
                light.fog = new Color(horizon.x, horizon.y, horizon.z).gamma;   // fog colour is in gamma space
            }
            sh.Evaluate(new[] { Vector3.up }, probe);
            return System.FormattableString.Invariant(
                $"ambient up {Lum(new Vector3(probe[0].r, probe[0].g, probe[0].b)):F2} (sky {Lum(upDirect):F2}, probe was {probeUp:F2}), fog {light.fog.r:F2} {light.fog.g:F2} {light.fog.b:F2}");
        }

        static void Show(in SkyLight light)
        {
            RenderSettings.ambientMode = AmbientMode.Custom;
            RenderSettings.ambientProbe = light.ambient;
            RenderSettings.fogColor = light.fog;
        }

        // ------------------------------------------------------------------ the air (the same model as SkyAtmosphereBake)

        const float R = 6360e3f, RA = 6420e3f, HR = 8000f, HM = 1200f, Cam = 10f, BM = 21e-6f, MieExt = 1.11f;
        static readonly Vector3 BR = new Vector3(5.802e-6f, 13.558e-6f, 33.1e-6f), BO = new Vector3(0.650e-6f, 1.881e-6f, 0.085e-6f);

        /// <summary>Mie density scale of a haze (turbidity): 2.5 → 1.</summary>
        static float Mie(float turbidity) => Mathf.Max(turbidity - 1f, 0f) / 1.5f;

        static float Lum(Vector3 c) => 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z;

        static float referenceLum = -1f;
        /// <summary>How much of the sun gets through at 48° in the day's air (where sunIntensity is set).</summary>
        static float ReferenceLum => referenceLum > 0f ? referenceLum : referenceLum = Lum(Transmittance(48f, Mie(2.5f)));

        /// <summary>The share of sunlight (per colour) that gets through the air to the sea at an elevation.</summary>
        public static Vector3 Transmittance(float elevation, float mie)
        {
            float e = elevation * Mathf.Deg2Rad;
            var d = new Vector3(Mathf.Cos(e), Mathf.Sin(e), 0f);
            var p = new Vector3(0f, R + Cam, 0f);
            // Exit from the top of the air: in doubles, the radii are large
            double b = (double)p.x * d.x + (double)p.y * d.y, c = (double)p.y * p.y - (double)RA * RA;
            float tmax = (float)(-b + System.Math.Sqrt(b * b - c));
            float odR = 0f, odM = 0f, odO = 0f, prev = 0f;
            const int steps = 64;
            for (int i = 0; i < steps; i++)
            {
                float f = (i + 1f) / steps, t = tmax * f * f;
                float tm = (prev + t) * 0.5f, ds = t - prev;
                prev = t;
                double qx = p.x + d.x * tm, qy = p.y + d.y * tm;
                float h = (float)(System.Math.Sqrt(qx * qx + qy * qy) - R);
                odR += Mathf.Exp(-h / HR) * ds;
                odM += Mathf.Exp(-h / HM) * ds;
                odO += Mathf.Max(0f, 1f - Mathf.Abs(h - 25e3f) / 15e3f) * ds;   // ozone
            }
            float m = BM * mie * MieExt * odM;
            return new Vector3(Mathf.Exp(-(BR.x * odR + m + BO.x * odO)), Mathf.Exp(-(BR.y * odR + m + BO.y * odO)),
                               Mathf.Exp(-(BR.z * odR + m + BO.z * odO)));
        }

        // ------------------------------------------------------------------ resources

        void Ensure()
        {
            if (bakeMat == null) bakeMat = new Material(bakeShader) { hideFlags = HideFlags.HideAndDontSave };
            if (cube == null || cube.width != cubeSize)
            {
                if (cube != null) { cube.Release(); DestroyImmediate(cube); }
                cube = Sky("Weather Sky", true);
            }
            if (latLong == null)
            {
                latLong = new RenderTexture(LatW, LatH, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
                    { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave, name = "Weather Sky Map" };
                latLong.Create();
            }
            if (cmd == null) cmd = new CommandBuffer { name = "Weather Sky Bake" };
            for (int i = 0; i < faces.Length; i++)
            {
                if (faces[i] == null) faces[i] = new MaterialPropertyBlock();
                faces[i].SetInt(FaceId, i);
                if (i == 6) faces[i].SetFloat(ScaleId, 1f);   // the light map: the sky's full light
            }
        }

        RenderTexture Sky(string name, bool mips)
        {
            var t = new RenderTexture(cubeSize, cubeSize, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Cube, useMipMap = mips, autoGenerateMips = false,
                filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave, name = name,
            };
            t.Create();
            return t;
        }

        void Release()
        {
            Stop();
            foreach (var t in new[] { was, next, ahead }) if (t != null) { t.Release(); DestroyImmediate(t); }
            was = next = ahead = null;
            void Kill(Object o) { if (o != null) DestroyImmediate(o); }
            if (cube != null) cube.Release();
            if (latLong != null) latLong.Release();
            if (auroraMap != null) auroraMap.Release();
            if (auroraFoot != null) auroraFoot.Release();
            Kill(auroraFoot);
            Kill(cube); Kill(latLong); Kill(bakeMat); Kill(auroraMap); Kill(auroraMat);
            auroraMap = auroraFoot = null;
            auroraMat = null;
            auroraCmd?.Release();
            auroraCmd = null;
            post.Release();
            cube = latLong = null;
            bakeMat = null;
            cmd?.Release();
            cmd = null;
        }
    }
}
