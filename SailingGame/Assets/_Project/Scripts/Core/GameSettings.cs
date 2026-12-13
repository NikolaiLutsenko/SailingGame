using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Core
{
    /// <summary>
    /// The player's settings: sound volume, VSync, anti-aliasing, texture size, the next map made ahead. Kept in PlayerPrefs (the registry, by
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
        /// The islands' detail (#86): how many times coarser the terrain's mesh is than IslandMap.pixelError — low, medium,
        /// high. Bench by the volcano, GTX 1050 Ti: medium −9…−11 ms of the GPU; close up the same, far away the shore line
        /// and some rocks change (the user, 2026-12-13).
        /// </summary>
        public static readonly int[] IslandCoarseness = { 3, 2, 1 };

        const string VolumeKey = "Settings.Volume", VSyncKey = "Settings.VSync", AntiAliasingKey = "Settings.AntiAliasing",
            TextureKey = "Settings.TextureSize", PrepareMapKey = "Settings.PrepareNextMap", IslandKey = "Settings.IslandCoarseness",
            SeaAnisoKey = "Settings.SeaAniso", RestAnisoKey = "Settings.RestAniso", RippleKey = "Settings.RippleReach";

        static float volume = 1f;
        static bool vsync;
        static int antiAliasing = DefaultAntiAliasing, textureSize = 4096;
        static int seaAniso = 4, restAniso = 16;   // the sea 4x: the user's pick by eye (#118), ~0.6 ms under 16x
        static float rippleReach = 300f;
        static bool ignored, capture;
        static bool prepareNextMap = true;
        static int islandCoarseness = 1;

        public static float Volume
        {
            get => volume;
            set { volume = Mathf.Clamp01(value); PlayerPrefs.SetFloat(VolumeKey, volume); }
        }

        /// <summary>What the sound is multiplied by: the slider squared, the ear hears loudness so more evenly.</summary>
        public static float Loudness => volume * volume;

        public static bool VSync
        {
            get => vsync;
            set { vsync = value; PlayerPrefs.SetInt(VSyncKey, value ? 1 : 0); ApplyVSync(); }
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

        /// <summary>The islands' mesh: IslandMap.pixelError × this. At once on the terrain there is.</summary>
        public static int IslandDetail
        {
            get => islandCoarseness;
            set { islandCoarseness = value; PlayerPrefs.SetInt(IslandKey, value); World.IslandMap.Instance?.ApplyPixelError(); }
        }

        /// <summary>To the disk now, not at the game's exit (which a crash would skip).</summary>
        public static void Save()
        {
            PlayerPrefs.Save();
            Report();
        }

        // Into both logs: a frame time in perf.log means nothing without these
        static void Report()
        {
            string line = $"[settings] vsync {(vsync ? 1 : 0)} | anti-aliasing {(antiAliasing == SmaaOnly ? "SMAA" : antiAliasing + "x")} | textures {textureSize} | volume {volume * 100f:F0}% | next map ahead {(PrepareNextMap ? 1 : 0)} | islands coarser x{islandCoarseness}" +
                          $" | aniso sea {seaAniso}x rest {restAniso}x | ripples {(rippleReach == 0f ? "all" : rippleReach < 0f ? "off" : rippleReach.ToString("F0") + " m")}";
            Debug.Log(line);
            HitchLog.Write?.Invoke(line);
        }

        // Before the scene: its textures are loaded at their size at once
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Load()
        {
            var args = Environment.GetCommandLineArgs();
            // TEMPORARY, branch islands-bench (#116): -benchAA 1|2|4|smaa — the smoothing for a capture or bench run, set
            // with the scene (changing MSAA on the fly crashed the game at quit once): MSAA samples, SMAA with 2 and 4;
            // smaa = no MSAA, SMAA only
            int ai = Array.IndexOf(args, "-benchAA");
            if (ai >= 0 && ai + 1 < args.Length)
            {
                string v = args[ai + 1].ToLowerInvariant();
                benchSmaa = v == "smaa" || v == "2" || v == "4";
                benchMsaa = v == "smaa" ? 1 : int.TryParse(v, out int n) ? n : -1;
            }
            capture = Array.Exists(args, a => a.StartsWith("-capture"));
            ignored = capture || Array.Exists(args, a => a == "-arena");
            if (ignored) return;
            volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, 1f));
            vsync = PlayerPrefs.GetInt(VSyncKey, 0) != 0;
            antiAliasing = OneOf(AntiAliasingLevels, PlayerPrefs.GetInt(AntiAliasingKey, DefaultAntiAliasing), DefaultAntiAliasing);
            textureSize = OneOf(TextureSizes, PlayerPrefs.GetInt(TextureKey, 4096), 4096);
            prepareNextMap = PlayerPrefs.GetInt(PrepareMapKey, 1) != 0;
            islandCoarseness = OneOf(IslandCoarseness, PlayerPrefs.GetInt(IslandKey, 1), 1);
            seaAniso = OneOf(AnisoLevels, PlayerPrefs.GetInt(SeaAnisoKey, 4), 4);
            restAniso = OneOf(AnisoLevels, PlayerPrefs.GetInt(RestAnisoKey, 16), 16);
            rippleReach = PlayerPrefs.GetFloat(RippleKey, 300f);
            if (Array.IndexOf(RippleReaches, rippleReach) < 0) rippleReach = 300f;
#if UNITY_EDITOR
            RestoreOnExit();
#endif
            ApplyTextures();
        }

        static int benchMsaa = -1;   // TEMPORARY (-benchAA, #116)
        static bool benchSmaa;

        // After the scene: PerfMonitor has switched VSync off by then, the camera is there
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void ApplyToScene()
        {
            if (benchMsaa > 0)
            {
                if (UniversalRenderPipeline.asset != null) UniversalRenderPipeline.asset.msaaSampleCount = benchMsaa;
                var bc = Camera.main;
                if (bc != null) bc.GetUniversalAdditionalCameraData().antialiasing = benchSmaa ? AntialiasingMode.SubpixelMorphologicalAntiAliasing : AntialiasingMode.None;
                UnityEngine.Debug.Log($"[settings] bench anti-aliasing: MSAA {benchMsaa}x, SMAA {(benchSmaa ? "on" : "off")}");
            }
            // the sea's keyword must be set in every run, the arena and the captures too (their own defaults then):
            // without one the sea would take the texture's sampler
            ApplySeaAniso(seaAniso);
            ApplyRestAniso(restAniso);
            ApplyRipple(rippleReach);
            if (ignored)
            {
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
            ApplyVSync();
            ApplyAntiAliasing();
            Report();
        }

        static int OneOf(int[] allowed, int value, int fallback) => Array.IndexOf(allowed, value) >= 0 ? value : fallback;

        static readonly string[] SeaAnisoKeywords = { "OCEAN_ANISO_1", "OCEAN_ANISO_2", "OCEAN_ANISO_4", "OCEAN_ANISO_8", "OCEAN_ANISO_16" };

        /// <summary>Sets the sea's filtering now, not kept (PerfSweep's steps too). Its own sampler state, so the
        /// quality's forced level of the rest does not change it.</summary>
        public static void ApplySeaAniso(int level)
        {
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

        static void ApplyVSync()
        {
            if (!ignored) QualitySettings.vSyncCount = vsync ? 1 : 0;
        }

        static void ApplyTextures()
        {
            if (!ignored) QualitySettings.globalTextureMipmapLimit = textureSize >= 4096 ? 0 : textureSize >= 2048 ? 1 : 2;
        }

        static void ApplyAntiAliasing()
        {
            if (ignored) return;
            if (UniversalRenderPipeline.asset != null) UniversalRenderPipeline.asset.msaaSampleCount = Mathf.Max(1, antiAliasing);
            var cam = Camera.main;
            if (cam != null)
                cam.GetUniversalAdditionalCameraData().antialiasing =
                    antiAliasing != 1 ? AntialiasingMode.SubpixelMorphologicalAntiAliasing : AntialiasingMode.None;
        }

#if UNITY_EDITOR
        // In the editor these live in the project's own assets: put back, or Play mode would change the files in git
        static void RestoreOnExit()
        {
            int sync = QualitySettings.vSyncCount, limit = QualitySettings.globalTextureMipmapLimit;
            var urp = UniversalRenderPipeline.asset;
            int msaa = urp != null ? urp.msaaSampleCount : 1;
            var aniso = QualitySettings.anisotropicFiltering;
            void Restore()
            {
                Application.quitting -= Restore;
                QualitySettings.anisotropicFiltering = aniso;
                Texture.SetGlobalAnisotropicFilteringLimits(-1, -1);
                QualitySettings.vSyncCount = sync;
                QualitySettings.globalTextureMipmapLimit = limit;
                if (urp != null) urp.msaaSampleCount = msaa;
            }
            Application.quitting += Restore;
        }
#endif
    }
}
