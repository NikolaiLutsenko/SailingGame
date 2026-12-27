using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Core
{
    /// <summary>
    /// The player's settings: sound volume, frame-rate limit, VSync, anti-aliasing, texture size, the next map made ahead. Kept in PlayerPrefs (the registry, by
    /// company and product name), so a rebuild or a new version does not reset them. Set in UI/SettingsWindow, in force
    /// at once. The arena and the capture runs ignore them: their numbers must not depend on them. MECHANICS.md → M11.7.
    /// </summary>
    public static class GameSettings
    {
        /// <summary>
        /// MSAA samples, with the camera's SMAA; 1 = no smoothing at all (SMAA off too), 0 = SMAA only, no MSAA (#116,
        /// 2026-12-13: MSAA 4× cost ≈ 22 ms of the GPU by an island on a GTX 1050 Ti, SMAA ≈ 1 ms; the look nearly the same).
        /// </summary>
        public static readonly int[] AntiAliasingLevels = { 1, 0, 2, 4 };
        public const int SmaaOnly = 0, DefaultAntiAliasing = 2;
        /// <summary>The largest textures' size (the ships' are 4096): the smaller ones shrink as many times.</summary>
        public static readonly int[] TextureSizes = { 1024, 2048, 4096 };
        /// <summary>Anisotropic filtering levels (#118): 1 = off. The sea and the rest each have their own.</summary>
        public static readonly int[] AnisoLevels = { 1, 2, 4, 8, 16 };
        /// <summary>How far from the camera the sea's ripples (the 12 m waves' normals) are drawn, m (#118): on = 300 m
        /// (farther they cost and barely show), off = none (-1). Past it the sea's pixel takes one texture read less.</summary>
        public static readonly float[] RippleReaches = { 300f, -1f };

        /// <summary>
        /// The islands' detail (#86, #336): how far the terrain's mesh may be off its true shape on the screen, thousandths of
        /// the screen's height — one for each graphics preset, low to high (the user, 2026-12-26; 4 and 12 px before). Close up
        /// the same, far away the outlines and the shore line change, at once when a patch changes its mesh.
        /// </summary>
        public static readonly int[] IslandMeshErrors = { 10, 8, 6, 4 };
        /// <summary>The islands' baked ground: the memory of its pages, MB (World/GroundBake).</summary>
        public static readonly int[] GroundPools = { 160, 320 };

        /// <summary>
        /// The ships in the sea's mirror (#165): 0 = none (the sky under them, as before), 2 = SSR: the real ship read from the
        /// screen, her shape (hull, masts, the sails set — Ship/ShipMirror) where she is off it. 1, the shape alone, is no
        /// setting since #294 (a saved 1 reads as SSR): only the benches ask for it (<see cref="ApplyShipMirror"/>).
        /// </summary>
        public static readonly int[] ShipMirrorLevels = { 0, 2 };
        public const int DefaultShipMirror = 2;
        /// <summary>The islands (and icebergs) in the sea's mirror (#169): the same levels — none (the sky), SSR:
        /// their own colour from the screen, their shape lit as the land where they are off it.</summary>
        public const int DefaultIslandMirror = 2;
        public static readonly int[] SmokeQualityLevels = { 0, 1, 2 };
        public const int LowSmoke = 0, MediumSmoke = 1, HighSmoke = 2;
        /// <summary>The powder smoke in the sea's mirror: none or its clouds (#294, SeaMirrorPass).</summary>
        public static readonly int[] SmokeMirrorLevels = { SmokeMirrorOff, SmokeMirrorShape };
        public const int SmokeMirrorOff = 0, SmokeMirrorShape = 1;

        /// <summary>The sun's shadow (#265): the atlas of the global map and whether the sails take it. 0 low: 1024, the sails take
        /// no shadow; 1 medium: 2048; 2 high: 4096. The cascades (4, to 1200 m) are the project's.</summary>
        public static readonly int[] ShadowQualityLevels = { 0, 1, 2 };
        public const int DefaultShadowQuality = 1;
        static readonly int[] ShadowAtlas = { 1024, 2048, 4096 };

        public const int DefaultFrameRateLimit = -1;   // no limit until the player sets one (the user, 2026-12-18; was 30)
        public static readonly int[] FrameRateLimits = { 30, 60, 90, 120, -1 };

        const string VolumeKey = "Settings.Volume", VSyncKey = "Settings.VSync", FrameRateKey = "Settings.FrameRate",
            AntiAliasingKey = "Settings.AntiAliasing",
            TextureKey = "Settings.TextureSize", PrepareMapKey = "Settings.PrepareNextMap", IslandKey = "Settings.IslandMeshError", GroundKey = "Settings.GroundPool",
            SeaAnisoKey = "Settings.SeaAniso", RestAnisoKey = "Settings.RestAniso", RippleKey = "Settings.RippleReach",
            ShipMirrorKey = "Settings.ShipMirror", IslandMirrorKey = "Settings.IslandMirror",
            SmokeQualityKey = "Settings.SmokeQuality", ShadowQualityKey = "Settings.ShadowQuality", SmokeMirrorKey = "Settings.SmokeMirror",
            ShipPanelKey = "Settings.ShipPanelScale", MinimapKey = "Settings.MinimapScale", EnemyPanelKey = "Settings.EnemyPanelScale", ShowCrewKey = "Settings.ShowCrew",
            TreesKey = "Settings.TreeDensity", OldTreesKey = "Settings.Trees";

        static float volume = 1f, shipPanelScale = 1f, minimapScale = 1f, enemyPanelScale = 1f;
        static bool vsync;
        static int frameRateLimit = DefaultFrameRateLimit;
        static int antiAliasing = DefaultAntiAliasing, textureSize = 4096;
        static int seaAniso = 4, restAniso = 16;   // the sea 4x: the user's pick by eye (#118), ~0.6 ms under 16x
        static float rippleReach = 300f;
        static bool ignored, capture;
        static int capturePreset;   // #333: -capturePreset 1..4, 0 = none
        static bool prepareNextMap = true, showCrew = true;
        static int islandMesh = 4, groundPool = 320;
        static int trees = MostTrees;
        static int? treesOverride;
        static int shipMirror = DefaultShipMirror, islandMirror = DefaultIslandMirror;
        static int smokeQuality = HighSmoke, smokeMirror = SmokeMirrorShape, shadowQuality = DefaultShadowQuality;
        const string BuildPresetKey = "Settings.BuildGraphicsPreset";
        public static int BuildQuality { get; private set; }
        public static bool AllowsGraphicsPreset(int number) => GraphicsPresets.IsPreset(number) &&
            (!GraphicsPresets.IsPreset(BuildQuality) || BuildQuality == number);

        public static float Volume
        {
            get => volume;
            set { volume = Mathf.Clamp01(value); PlayerPrefs.SetFloat(VolumeKey, volume); }
        }

        /// <summary>What the sound is multiplied by: the slider squared, the ear hears loudness so more evenly.</summary>
        public static float Loudness => volume * volume;

        internal static bool AudioMutedForRun { get; private set; }

        public static int FrameRateLimit
        {
            get => frameRateLimit;
            set
            {
                frameRateLimit = OneOf(FrameRateLimits, value, DefaultFrameRateLimit);
                PlayerPrefs.SetInt(FrameRateKey, frameRateLimit);
                ApplyFramePacing();
            }
        }

        public static bool VSync
        {
            get => vsync;
            set { vsync = value; PlayerPrefs.SetInt(VSyncKey, value ? 1 : 0); ApplyFramePacing(); }
        }

        public static int AntiAliasing
        {
            get => antiAliasing;
            set { antiAliasing = value; PlayerPrefs.SetInt(AntiAliasingKey, value); ApplyAntiAliasing(); }
        }

        public static int TextureSize
        {
            get => textureSize;
            set { textureSize = value; PlayerPrefs.SetInt(TextureKey, value); ApplyTextures(); }
        }

        /// <summary>The sea's anisotropic filtering (its waves' maps, Ocean.shader OCEAN_ANISO_n), 1 = off.</summary>
        public static int SeaAniso
        {
            get => seaAniso;
            set { seaAniso = value; PlayerPrefs.SetInt(SeaAnisoKey, value); ApplySeaAniso(value); }
        }

        /// <summary>Anisotropic filtering of every other texture (the quality's forced level), 1 = off.</summary>
        public static int RestAniso
        {
            get => restAniso;
            set { restAniso = value; PlayerPrefs.SetInt(RestAnisoKey, value); ApplyRestAniso(value); }
        }

        /// <summary>The sea's ripples drawn this far, m: one of <see cref="RippleReaches"/>.</summary>
        public static float RippleReach
        {
            get => rippleReach;
            set { rippleReach = value; PlayerPrefs.SetFloat(RippleKey, value); ApplyRipple(value); }
        }

        /// <summary>
        /// The next battle's map made on a worker ahead of time — during a battle and while the main menu shows — so the new
        /// battle window has it at once (issue 108). Off: it is begun when the window opens, which then waits for it.
        /// Always off in the capture runs (their measured window has no map being made behind it); the arena keeps it.
        /// </summary>
        public static bool PrepareNextMap
        {
            get => prepareNextMap && !capture;
            set { prepareNextMap = value; PlayerPrefs.SetInt(PrepareMapKey, value ? 1 : 0); }
        }

        /// <summary>The men on the ships' decks (M3.18, #243): looks only, the crew of the battle's rules stays. At once.</summary>
        public static bool ShowCrew
        {
            get => showCrew;
            set { showCrew = value; PlayerPrefs.SetInt(ShowCrewKey, value ? 1 : 0); }
        }

        /// <summary>The ships in the sea's mirror: one of <see cref="ShipMirrorLevels"/>. At once.</summary>
        public static int ShipMirror
        {
            get => shipMirror;
            set { shipMirror = value; PlayerPrefs.SetInt(ShipMirrorKey, value); ApplyShipMirror(value); }
        }

        /// <summary>The islands in the sea's mirror: one of <see cref="ShipMirrorLevels"/>. At once.</summary>
        public static int IslandMirror
        {
            get => islandMirror;
            set { islandMirror = value; PlayerPrefs.SetInt(IslandMirrorKey, value); ApplyIslandMirror(value); }
        }

        /// <summary>The sun's shadow quality: one of <see cref="ShadowQualityLevels"/>. At once.</summary>
        public static int ShadowQuality
        {
            get => shadowQuality;
            set { shadowQuality = OneOf(ShadowQualityLevels, value, DefaultShadowQuality); PlayerPrefs.SetInt(ShadowQualityKey, shadowQuality); ApplyShadowQuality(); }
        }

        static void ApplyShadowQuality()
        {
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
                urp.mainLightShadowmapResolution = ShadowAtlas[Mathf.Clamp(shadowQuality, 0, ShadowAtlas.Length - 1)];
            Ship.SailSunShadow.SailsTakeShadow = shadowQuality > 0;
        }

        public static int SmokeQuality
        {
            get => smokeQuality;
            set
            {
                smokeQuality = OneOf(SmokeQualityLevels, value, HighSmoke);
                PlayerPrefs.SetInt(SmokeQualityKey, smokeQuality);
                if (Combat.GunSmoke.Instance != null) Combat.GunSmoke.Instance.ApplySmokeQuality();
            }
        }

        /// <summary>The smoke's mirror for a step of the perf sweep (#291): applied, not kept as the player's choice.</summary>
        internal static void SmokeMirrorForSweep(int level)
        {
            smokeMirror = OneOf(SmokeMirrorLevels, level, SmokeMirrorShape);
            if (Combat.GunSmoke.Instance != null) Combat.GunSmoke.Instance.ApplySmokeMirror();
        }

        public static int SmokeMirror
        {
            get => smokeMirror;
            set
            {
                smokeMirror = OneOf(SmokeMirrorLevels, value, SmokeMirrorShape);
                PlayerPrefs.SetInt(SmokeMirrorKey, smokeMirror);
                if (Combat.GunSmoke.Instance != null) Combat.GunSmoke.Instance.ApplySmokeMirror();
            }
        }

        public const int MostTrees = 3;

        /// <summary>#333, #351: how dense the islands' trees and palms stand: 0 — none, their picture on the ground in their place
        /// (IslandTerrain.shader), 1 — half, 2 — three quarters, 3 — all (IslandFlora.TreesDrawn). At once. A preset sets it, in
        /// every build the player may set it apart. -trees 0…3 for the bench.</summary>
        public static int TreeDensity
        {
            get => trees;
            set
            {
                trees = Mathf.Clamp(value, 0, MostTrees);
                PlayerPrefs.SetInt(TreesKey, trees);
            }
        }

        public static bool Trees => trees > 0;

        /// <summary>The islands' mesh, one of IslandMeshErrors. At once on the terrain there is.</summary>
        public static int IslandDetail
        {
            get => islandMesh;
            set { islandMesh = value; PlayerPrefs.SetInt(IslandKey, value); World.IslandMap.Instance?.ApplyPixelError(); }
        }

        /// <summary>One of GroundPools: the bigger keeps all a view asks for sharp and the last view for a turn back. At once, the ground is baked anew.</summary>
        public static int GroundPool
        {
            get => groundPool;
            set { groundPool = value; PlayerPrefs.SetInt(GroundKey, value); }
        }

        /// <summary>To the disk now, not at the game's exit (which a crash would skip).</summary>
        /// <summary>The size of the ship's status panel (#189): times its own size, 4.5%-of-the-screen plan and all; in
        /// steps of 5%.</summary>
        public const float ShipPanelMin = 0.6f, ShipPanelMax = 1.6f;
        public static float ShipPanelScale
        {
            get => shipPanelScale;
            set { shipPanelScale = Mathf.Clamp(Mathf.Round(value * 20f) / 20f, ShipPanelMin, ShipPanelMax); PlayerPrefs.SetFloat(ShipPanelKey, shipPanelScale); }
        }

        /// <summary>The size of the panel under the picked enemy (#193), apart from the own ship's: times its own size
        /// (the own panel's ÷ 1.4, shrinking with the distance), in the same range and steps.</summary>
        public static float EnemyPanelScale
        {
            get => enemyPanelScale;
            set { enemyPanelScale = Mathf.Clamp(Mathf.Round(value * 20f) / 20f, ShipPanelMin, ShipPanelMax); PlayerPrefs.SetFloat(EnemyPanelKey, enemyPanelScale); }
        }

        /// <summary>The size of the battle minimap (#190): times its own size, in the same range and steps as the ship's panel.</summary>
        public static float MinimapScale
        {
            get => minimapScale;
            set { minimapScale = Mathf.Clamp(Mathf.Round(value * 20f) / 20f, ShipPanelMin, ShipPanelMax); PlayerPrefs.SetFloat(MinimapKey, minimapScale); }
        }

        public static void Save()
        {
            PlayerPrefs.Save();
            Report();
        }

        public static int CurrentGraphicsPreset
        {
            get
            {
                for (int number = GraphicsPresets.Medium; number <= GraphicsPresets.Low; number++)
                {
                    var preset = GraphicsPresets.Get(number);
                    bool low = number == GraphicsPresets.Low;
                    int mirror = low ? 0 : 2;
                    if (antiAliasing == preset.Aa && textureSize == preset.Textures && seaAniso == preset.Sea &&
                        restAniso == preset.OtherAniso && shadowQuality == preset.Shadows && smokeMirror == preset.SmokeReflection &&
                        rippleReach == 300f && shipMirror == mirror && islandMirror == mirror &&
                        smokeQuality == (low ? LowSmoke : HighSmoke) && showCrew == !low &&
                        islandMesh == preset.IslandMesh && groundPool == preset.GroundPool)
                        return number;
                }
                return GraphicsPresets.Free;
            }
        }

        public static void SelectGraphicsPreset(int number)
        {
            if (!AllowsGraphicsPreset(number)) return;
            SetGraphicsPresetValues(number);
            TreeDensity = GraphicsPresets.Get(number).Trees;
            if (BuildQuality == GraphicsPresets.Free)
            {
                PlayerPrefs.SetInt(AntiAliasingKey, antiAliasing);
                PlayerPrefs.SetInt(TextureKey, textureSize);
                PlayerPrefs.SetInt(SeaAnisoKey, seaAniso);
                PlayerPrefs.SetInt(RestAnisoKey, restAniso);
                PlayerPrefs.SetInt(ShadowQualityKey, shadowQuality);
                PlayerPrefs.SetInt(SmokeQualityKey, smokeQuality);
                PlayerPrefs.SetInt(SmokeMirrorKey, smokeMirror);
                PlayerPrefs.SetInt(ShipMirrorKey, shipMirror);
                PlayerPrefs.SetInt(IslandMirrorKey, islandMirror);
                PlayerPrefs.SetInt(IslandKey, islandMesh);
                PlayerPrefs.SetInt(GroundKey, groundPool);
                PlayerPrefs.SetInt(ShowCrewKey, showCrew ? 1 : 0);
                PlayerPrefs.SetFloat(RippleKey, rippleReach);
            }
            else if (BuildQuality == GraphicsPresets.PresetsOnly)
                PlayerPrefs.SetInt(BuildPresetKey, number);

            ApplyTextures();
            ApplyToScene();
            World.IslandMap.Instance?.ApplyPixelError();
            Combat.GunSmoke.Instance?.ApplySmokeQuality();
            Combat.GunSmoke.Instance?.ApplySmokeMirror();
        }

        /// <summary>#333: a preset for the captures in one launch (IslandViewCapture, -capturePresets): nothing is saved.</summary>
        public static void ApplyCapturePreset(int number)
        {
            if (!ignored || !GraphicsPresets.IsPreset(number)) return;
            SetGraphicsPresetValues(number);
            ApplyTextures();
            ApplyToScene();
            World.IslandMap.Instance?.ApplyPixelError();
        }

        static void SetGraphicsPresetValues(int number)
        {
            var preset = GraphicsPresets.Get(number);
            bool low = number == GraphicsPresets.Low;
            antiAliasing = preset.Aa;
            textureSize = preset.Textures;
            seaAniso = preset.Sea;
            restAniso = preset.OtherAniso;
            rippleReach = 300f;
            shipMirror = islandMirror = low ? 0 : 2;
            shadowQuality = preset.Shadows;
            smokeQuality = low ? LowSmoke : HighSmoke;
            smokeMirror = preset.SmokeReflection;
            islandMesh = preset.IslandMesh;
            groundPool = preset.GroundPool;
            showCrew = !low;
            if (ignored) trees = treesOverride ?? preset.Trees;   // the player's own choice stays when the game starts (SelectGraphicsPreset)
        }

        static int InitialBuildPreset()
        {
            if (GraphicsPresets.IsPreset(BuildQuality)) return BuildQuality;
            int saved = PlayerPrefs.GetInt(BuildPresetKey, GraphicsPresets.Medium);
            return GraphicsPresets.IsPreset(saved) ? saved : GraphicsPresets.Medium;
        }

        // Into both logs: a frame time in perf.log means nothing without these
        static void Report()
        {
            string cap = capture || Array.Exists(Environment.GetCommandLineArgs(), a => a == "-arena")
                ? "ignored" : frameRateLimit < 0 ? "unlimited" : frameRateLimit + " FPS";
            string line = $"[settings] fps limit {cap} | vsync {QualitySettings.vSyncCount} | anti-aliasing {(antiAliasing == SmaaOnly ? "SMAA" : antiAliasing + "x")} | textures {textureSize} | volume {volume * 100f:F0}% | next map ahead {(PrepareNextMap ? 1 : 0)} | islands mesh error {islandMesh * 0.1f:F1}% ground {groundPool} MB" +
                          $" | aniso sea {seaAniso}x rest {restAniso}x | ripples {(rippleReach == 0f ? "all" : rippleReach < 0f ? "off" : rippleReach.ToString("F0") + " m")}" +
                          $" | mirror ships {MirrorName(shipMirror)} islands {MirrorName(islandMirror)}" +
                          $" | ship panel {shipPanelScale * 100f:F0}% enemy panel {enemyPanelScale * 100f:F0}% minimap {minimapScale * 100f:F0}%" +
                          $" | smoke {smokeQuality} mirror {MirrorName(smokeMirror)} | crew {(showCrew ? "on" : "off")} | trees {trees}";
            Debug.Log(line);
            HitchLog.Write?.Invoke(line);
        }

        /// <summary>
        /// Frames the main thread may run ahead of the ones the video card has finished (M15.9, #250). With the engine's 2
        /// a frame is never shorter than the render thread's time plus the video card's: the main thread waits for the
        /// last frame shown (DXGI.WaitOnSwapChain), 0.4-1.5 ms a frame in a fleet battle. -queuedFrames n to compare.
        /// </summary>
        public const int QueuedFrames = 4;

        // Before the scene: its textures are loaded at their size at once
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Load()
        {
            var args = Environment.GetCommandLineArgs();
            int queueArg = Array.IndexOf(args, "-queuedFrames");
            QualitySettings.maxQueuedFrames = queueArg >= 0 && queueArg + 1 < args.Length && int.TryParse(args[queueArg + 1], out int queue) ? queue : QueuedFrames;
            BuildQuality = GraphicsPresets.Free;
            var buildQuality = Application.isEditor ? null : Resources.Load<TextAsset>(GraphicsPresets.ResourceName);
            if (buildQuality != null && int.TryParse(buildQuality.text, out int mode) &&
                (mode == GraphicsPresets.PresetsOnly || GraphicsPresets.IsPreset(mode)))
                BuildQuality = mode;
#if SAILINGGAME_SHADER_PRESET_CHECK
            BuildQuality = GraphicsPresets.Medium;
#endif
            capture = Array.Exists(args, a => a.StartsWith("-capture"));
            // #333: every capture run goes on without the focus, from its first frame: the user works in another window
            // (only the career's bench had it, the others stood still and gave up)
            if (capture)
            {
                Application.runInBackground = true;
                Debug.Log("[Capture] runs without the focus");   // looked for by the agents after the start (CLAUDE.local.md)
            }
            AudioMutedForRun = capture || Array.IndexOf(args, "-muteAudio") >= 0;
            if (AudioMutedForRun)
            {
                AudioListener.volume = 0f;
                AudioListener.pause = true;
                Debug.Log("[Audio] Disabled for this run");
            }
            int ta = Array.IndexOf(args, "-trees");
            treesOverride = ta >= 0 && ta + 1 < args.Length && int.TryParse(args[ta + 1], out int wanted) ? Mathf.Clamp(wanted, 0, MostTrees) : (int?)null;
            trees = treesOverride ?? MostTrees;
            ignored = capture || Array.Exists(args, a => a == "-arena");
            if (ignored)
            {
                if (BuildQuality != GraphicsPresets.Free) SetGraphicsPresetValues(InitialBuildPreset());
                // #333: -capturePreset 1..4 (GraphicsPresets' numbers): a capture run on that preset, whole, as the player
                // would have it; nothing is saved
                int pa = Array.IndexOf(args, "-capturePreset");
                if (capture && pa >= 0 && pa + 1 < args.Length && int.TryParse(args[pa + 1], out int preset) && AllowsGraphicsPreset(preset))
                {
                    capturePreset = preset;
                    SetGraphicsPresetValues(preset);
                    ignored = false;
                    ApplyTextures();
                    ignored = true;
                }
                ApplySmokeLaunchOptions(args);
                return;
            }
            volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, 1f));
            if (!AudioMutedForRun) AudioListener.volume = Loudness;
            vsync = PlayerPrefs.GetInt(VSyncKey, 0) != 0;
            frameRateLimit = OneOf(FrameRateLimits, PlayerPrefs.GetInt(FrameRateKey, DefaultFrameRateLimit), DefaultFrameRateLimit);
            antiAliasing = OneOf(AntiAliasingLevels, PlayerPrefs.GetInt(AntiAliasingKey, DefaultAntiAliasing), DefaultAntiAliasing);
            textureSize = OneOf(TextureSizes, PlayerPrefs.GetInt(TextureKey, 4096), 4096);
            prepareNextMap = PlayerPrefs.GetInt(PrepareMapKey, 1) != 0;
            showCrew = PlayerPrefs.GetInt(ShowCrewKey, 1) != 0;
            islandMesh = OneOf(IslandMeshErrors, PlayerPrefs.GetInt(IslandKey, 4), 4);
            groundPool = OneOf(GroundPools, PlayerPrefs.GetInt(GroundKey, 320), 320);
            // before the levels came back it was 0 or 1: who had the trees off keeps them off
            trees = treesOverride ?? Mathf.Clamp(PlayerPrefs.GetInt(TreesKey, PlayerPrefs.GetInt(OldTreesKey, 1) == 0 ? 0 : GraphicsPresets.Get(InitialBuildPreset()).Trees), 0, MostTrees);
            seaAniso = OneOf(AnisoLevels, PlayerPrefs.GetInt(SeaAnisoKey, 4), 4);
            restAniso = OneOf(AnisoLevels, PlayerPrefs.GetInt(RestAnisoKey, 16), 16);
            rippleReach = PlayerPrefs.GetFloat(RippleKey, 300f);
            if (Array.IndexOf(RippleReaches, rippleReach) < 0) rippleReach = 300f;
            shipMirror = OneOf(ShipMirrorLevels, PlayerPrefs.GetInt(ShipMirrorKey, DefaultShipMirror), DefaultShipMirror);
            islandMirror = OneOf(ShipMirrorLevels, PlayerPrefs.GetInt(IslandMirrorKey, DefaultIslandMirror), DefaultIslandMirror);
            smokeQuality = OneOf(SmokeQualityLevels, PlayerPrefs.GetInt(SmokeQualityKey, HighSmoke), HighSmoke);
            shadowQuality = OneOf(ShadowQualityLevels, PlayerPrefs.GetInt(ShadowQualityKey, DefaultShadowQuality), DefaultShadowQuality);
            smokeMirror = OneOf(SmokeMirrorLevels, PlayerPrefs.GetInt(SmokeMirrorKey, shipMirror), SmokeMirrorShape);   // a saved 2 (SSR) reads as the shape
            if (BuildQuality == GraphicsPresets.Free && !PlayerPrefs.HasKey(SmokeMirrorKey))
            {
                PlayerPrefs.SetInt(SmokeMirrorKey, smokeMirror);
                PlayerPrefs.Save();
            }
            ApplySmokeLaunchOptions(args);
            shipPanelScale = Mathf.Clamp(PlayerPrefs.GetFloat(ShipPanelKey, 1f), ShipPanelMin, ShipPanelMax);
            minimapScale = Mathf.Clamp(PlayerPrefs.GetFloat(MinimapKey, 1f), ShipPanelMin, ShipPanelMax);
            enemyPanelScale = Mathf.Clamp(PlayerPrefs.GetFloat(EnemyPanelKey, 1f), ShipPanelMin, ShipPanelMax);
            if (BuildQuality != GraphicsPresets.Free)
            {
                int number = InitialBuildPreset();
                SetGraphicsPresetValues(number);
                Debug.Log($"[Build Quality] mode {BuildQuality}, preset {number} ({GraphicsPresets.Get(number).Name})");
            }
#if SAILINGGAME_SHADER_DIAGNOSTICS
            if (!ApplyDiagnosticGraphicsPreset(args)) return;
#endif
#if UNITY_EDITOR
            RestoreOnExit();
#endif
            ApplyTextures();
        }

#if SAILINGGAME_SHADER_DIAGNOSTICS
        static bool ApplyDiagnosticGraphicsPreset(string[] args)
        {
            int at = Array.IndexOf(args, "-graphicsPreset");
#if SAILINGGAME_SHADER_PRESET_CHECK
            const int lastAvailablePreset = 1;
#else
            const int lastAvailablePreset = 4;
            if (at < 0) return true;
#endif
            int number = 1;
            if (at >= 0 && (at + 1 >= args.Length || !int.TryParse(args[at + 1], out number) ||
                number < 1 || number > lastAvailablePreset))
            {
                Debug.LogError($"[Shader Diagnostics] -graphicsPreset supports 1–{lastAvailablePreset} in this build.");
                Application.Quit(2);
                return false;
            }

            SetGraphicsPresetValues(number);
            vsync = false;
            Debug.Log($"[Shader Diagnostics] graphics preset {number} ({GraphicsPresets.Get(number).Name}), shadow atlas {ShadowAtlas[shadowQuality]}");
            return true;
        }
#endif

        static void ApplySmokeLaunchOptions(string[] args)
        {
            if (capture)
            {
                int at = Array.IndexOf(args, "-captureSmokeMirror");
                if (at < 0) at = Array.IndexOf(args, "-captureShipMirror");
                if (at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int level))
                    smokeMirror = OneOf(SmokeMirrorLevels, level, SmokeMirrorShape);
            }
            // #265: -captureMedium — a capture run on the middle settings, not the defaults' highest (those do not fit in the
            // 3.4 GB of video memory of the bench machine): textures 2048, the rest's anisotropy 8x, the ships' and islands'
            // mirror SSR (#294: their shape alone is no setting), the smoke at medium with its shape mirror. The player's saved settings stay untouched.
            if (capture && Array.IndexOf(args, "-captureMedium") >= 0)
            {
                QualitySettings.globalTextureMipmapLimit = 1;
                restAniso = 8;
                shipMirror = islandMirror = DefaultShipMirror;
                smokeQuality = MediumSmoke;
                smokeMirror = SmokeMirrorShape;
            }
            if (Array.IndexOf(args, "-smokeLowQuality") < 0) return;
            smokeQuality = LowSmoke;
            smokeMirror = Mathf.Min(smokeMirror, SmokeMirrorShape);
        }

        // After the scene: PerfMonitor has switched VSync off by then, the camera is there
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void ApplyToFirstScene()
        {
            // Every battle loads the scene anew (#218): its PerfMonitor takes the frame limit off again and its camera
            // comes without the player's smoothing (#124, #235: the battles ran without the limit, 4-36 ms a frame)
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
            ApplyToScene();
        }

        static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode) => ApplyToScene();

        static void ApplyToScene()
        {
            // the sea's keyword must be set in every run, the arena and the captures too (their own defaults then):
            // without one the sea would take the texture's sampler
            ApplySeaAniso(seaAniso);
            ApplyRestAniso(restAniso);
            ApplyRipple(rippleReach);
            if (ignored)
            {
                // #165: -captureShipMirror 0|2 — a capture run with that level (A/B of the ships in the sea's mirror)
                var a = Environment.GetCommandLineArgs();
                int m = Array.IndexOf(a, "-captureShipMirror");
                if (capture && m >= 0 && m + 1 < a.Length && int.TryParse(a[m + 1], out int level))
                    shipMirror = OneOf(ShipMirrorLevels, level, DefaultShipMirror);
                m = Array.IndexOf(a, "-captureIslandMirror");
                if (capture && m >= 0 && m + 1 < a.Length && int.TryParse(a[m + 1], out int isle))
                    islandMirror = OneOf(ShipMirrorLevels, isle, DefaultIslandMirror);
                ApplyIslandMirror(islandMirror);
                m = Array.IndexOf(a, "-captureShipMirrorCalm");
                if (capture && m >= 0 && m + 1 < a.Length && float.TryParse(a[m + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float calm))
                    ShipMirrorCalm = Mathf.Clamp01(calm);
                m = Array.IndexOf(a, "-captureShipMirrorBoost");
                if (capture && m >= 0 && m + 1 < a.Length && float.TryParse(a[m + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float boost))
                    ShipMirrorBoost = Mathf.Max(0f, boost);
                ApplyShipMirror(shipMirror);
                if (capturePreset > 0)
                {
                    ApplyShadowQuality();
                    ignored = false;   // ApplyAntiAliasing works only for the player's settings
                    ApplyAntiAliasing();
                    ignored = true;
                    Debug.Log($"[Capture] graphics preset {capturePreset} ({GraphicsPresets.Get(capturePreset).Name})");
                    Report();
                }
                // #118 (kept with the sea's bench): -captureMsaa 1|2|4 — a capture run with the player's smoothing, not the project's 4×
                var args = Environment.GetCommandLineArgs();
                int k = Array.IndexOf(args, "-captureMsaa");
                if (capture && k >= 0 && k + 1 < args.Length && int.TryParse(args[k + 1], out int msaa))
                {
                    antiAliasing = OneOf(AntiAliasingLevels, msaa, 4);
                    ignored = false;   // ApplyAntiAliasing works only for the player's settings
                    ApplyAntiAliasing();
                    ignored = true;
                    Report();
                }
                return;
            }
            ApplyShipMirror(shipMirror);
            ApplyIslandMirror(islandMirror);
            ApplyShadowQuality();
            ApplyFramePacing();
            ApplyAntiAliasing();
            Report();
        }

        static int OneOf(int[] allowed, int value, int fallback) => Array.IndexOf(allowed, value) >= 0 ? value : fallback;

        static readonly string[] SeaAnisoKeywords = { "OCEAN_ANISO_1", "OCEAN_ANISO_2", "OCEAN_ANISO_4", "OCEAN_ANISO_8", "OCEAN_ANISO_16" };

        /// <summary>Sets the sea's filtering now, not kept (PerfSweep's steps too). Its own sampler state, so the
        /// quality's forced level of the rest does not change it.</summary>
        public static void ApplySeaAniso(int level)
        {
            if (!GraphicsPresets.AllowsSeaAnisotropy(BuildQuality, level))
                level = GraphicsPresets.Get(InitialBuildPreset()).Sea;
            int k = Mathf.Max(0, Array.IndexOf(AnisoLevels, level));
            for (int i = 0; i < SeaAnisoKeywords.Length; i++)
                if (i == k) Shader.EnableKeyword(SeaAnisoKeywords[i]); else Shader.DisableKeyword(SeaAnisoKeywords[i]);
        }

        /// <summary>Every other texture: 1 = off; 16 = as it was (the quality's forced 9..16); else exactly that level.</summary>
        public static void ApplyRestAniso(int level)
        {
            if (level <= 1) { QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable; return; }
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            if (level >= 16) Texture.SetGlobalAnisotropicFilteringLimits(-1, -1);
            else Texture.SetGlobalAnisotropicFilteringLimits(level, level);
        }

        static readonly int RippleReachId = Shader.PropertyToID("_OceanRippleReach");

        /// <summary>The sea's ripples this far (0 everywhere, below 0 none), now, not kept.</summary>
        public static void ApplyRipple(float reach) => Shader.SetGlobalFloat(RippleReachId, reach < 0f ? 0.01f : reach);

        static readonly int ShipMirrorId = Shader.PropertyToID("_OceanShipMirror");

        static readonly int ShipMirrorCalmId = Shader.PropertyToID("_OceanShipMirrorCalm"),
            ShipMirrorBoostId = Shader.PropertyToID("_OceanShipMirrorBoost");

        /// <summary>
        /// How far toward up the ships' mirror takes the sea's normal, 0..1 (#165, 2026-12-14): with the full normal the
        /// ripples broke her into specks. And × her Fresnel. Picked by eye (-captureShipMirrorAB); a capture run may set
        /// them (-captureShipMirrorCalm, -captureShipMirrorBoost).
        /// </summary>
        public static float ShipMirrorCalm = 0.8f, ShipMirrorBoost = 1.5f;   // 0.6 × 1 read as specks still; 0.8 whole (A/B 2026-12-14)

        /// <summary>The ships in the sea's mirror at this level, now, not kept (none with Looks.Off: the arena).</summary>
        public static void ApplyShipMirror(int level)
        {
            Shader.SetGlobalFloat(ShipMirrorId, Looks.Off ? 0f : level);
            ApplyShipMirrorLook(ShipMirrorCalm, ShipMirrorBoost);
        }

        static readonly int IslandMirrorId = Shader.PropertyToID("_OceanIslandMirror");

        /// <summary>The islands in the sea's mirror at this level, now, not kept (none with Looks.Off: the arena).</summary>
        public static void ApplyIslandMirror(int level) => Shader.SetGlobalFloat(IslandMirrorId, Looks.Off ? 0f : level);

        static string MirrorName(int level) => level == 0 ? "off" : level == 1 ? "shape" : "ssr";

        /// <summary>The mirror's calm and Fresnel boost (the ships' and the islands'), now, not kept.</summary>
        public static void ApplyShipMirrorLook(float calm, float boost)
        {
            Shader.SetGlobalFloat(ShipMirrorCalmId, calm);
            Shader.SetGlobalFloat(ShipMirrorBoostId, boost);
        }

        static void ApplyFramePacing()
        {
            if (ignored) return;
            if (vsync)
            {
                QualitySettings.vSyncCount = frameRateLimit > 0 ? VSyncDivisor(frameRateLimit) : 1;
                Application.targetFrameRate = -1;  // VSync's divisor supplies the selected cap when possible
            }
            else
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = frameRateLimit;
            }
        }

        /// <summary>VSync displays once every N monitor refreshes. Round upward so the synchronized rate stays at or below the cap.</summary>
        static int VSyncDivisor(float targetFps)
        {
            double refreshRate = Screen.currentResolution.refreshRateRatio.value;
            if (refreshRate <= 0d) refreshRate = 60d;
            return Mathf.Clamp(Mathf.CeilToInt((float)(refreshRate / targetFps)), 1, 4);
        }

        static void ApplyTextures()
        {
            if (!ignored) QualitySettings.globalTextureMipmapLimit = textureSize >= 4096 ? 0 : textureSize >= 2048 ? 1 : 2;
        }

        static void ApplyAntiAliasing()
        {
            if (ignored) return;
            if (UniversalRenderPipeline.asset != null) UniversalRenderPipeline.asset.msaaSampleCount = Mathf.Max(1, antiAliasing);
            var cam = SceneCover.SceneCamera;   // the settings are opened over the career's map too
            if (cam != null)
                cam.GetUniversalAdditionalCameraData().antialiasing =
                    antiAliasing != 1 ? AntialiasingMode.SubpixelMorphologicalAntiAliasing : AntialiasingMode.None;
        }

#if UNITY_EDITOR
        // In the editor these live in the project's own assets: put back, or Play mode would change the files in git
        static void RestoreOnExit()
        {
            int sync = QualitySettings.vSyncCount, targetRate = Application.targetFrameRate, limit = QualitySettings.globalTextureMipmapLimit;
            var urp = UniversalRenderPipeline.asset;
            int msaa = urp != null ? urp.msaaSampleCount : 1;
            var aniso = QualitySettings.anisotropicFiltering;
            void Restore()
            {
                Application.quitting -= Restore;
                QualitySettings.anisotropicFiltering = aniso;
                Texture.SetGlobalAnisotropicFilteringLimits(-1, -1);
                QualitySettings.vSyncCount = sync;
                Application.targetFrameRate = targetRate;
                QualitySettings.globalTextureMipmapLimit = limit;
                if (urp != null) urp.msaaSampleCount = msaa;
            }
            Application.quitting += Restore;
        }
#endif
    }
}
