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
        /// <summary>MSAA samples; 1 = no smoothing at all (the camera's SMAA is off too).</summary>
        public static readonly int[] AntiAliasingLevels = { 1, 2, 4 };
        /// <summary>The largest textures' size (the ships' are 4096): the smaller ones shrink as many times.</summary>
        public static readonly int[] TextureSizes = { 1024, 2048, 4096 };

        const string VolumeKey = "Settings.Volume", VSyncKey = "Settings.VSync", AntiAliasingKey = "Settings.AntiAliasing",
            TextureKey = "Settings.TextureSize", PrepareMapKey = "Settings.PrepareNextMap";

        static float volume = 1f;
        static bool vsync;
        static int antiAliasing = 4, textureSize = 4096;
        static bool ignored, capture;
        static bool prepareNextMap = true;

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

        /// <summary>To the disk now, not at the game's exit (which a crash would skip).</summary>
        public static void Save()
        {
            PlayerPrefs.Save();
            Report();
        }

        // Into both logs: a frame time in perf.log means nothing without these
        static void Report()
        {
            string line = $"[settings] vsync {(vsync ? 1 : 0)} | anti-aliasing {antiAliasing}x | textures {textureSize} | volume {volume * 100f:F0}% | next map ahead {(PrepareNextMap ? 1 : 0)}";
            Debug.Log(line);
            HitchLog.Write?.Invoke(line);
        }

        // Before the scene: its textures are loaded at their size at once
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Load()
        {
            var args = Environment.GetCommandLineArgs();
            capture = Array.Exists(args, a => a.StartsWith("-capture"));
            ignored = capture || Array.Exists(args, a => a == "-arena");
            if (ignored) return;
            volume = Mathf.Clamp01(PlayerPrefs.GetFloat(VolumeKey, 1f));
            vsync = PlayerPrefs.GetInt(VSyncKey, 0) != 0;
            antiAliasing = OneOf(AntiAliasingLevels, PlayerPrefs.GetInt(AntiAliasingKey, 4), 4);
            textureSize = OneOf(TextureSizes, PlayerPrefs.GetInt(TextureKey, 4096), 4096);
            prepareNextMap = PlayerPrefs.GetInt(PrepareMapKey, 1) != 0;
#if UNITY_EDITOR
            RestoreOnExit();
#endif
            ApplyTextures();
        }

        // After the scene: PerfMonitor has switched VSync off by then, the camera is there
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void ApplyToScene()
        {
            if (ignored) return;
            ApplyVSync();
            ApplyAntiAliasing();
            Report();
        }

        static int OneOf(int[] allowed, int value, int fallback) => Array.IndexOf(allowed, value) >= 0 ? value : fallback;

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
            if (UniversalRenderPipeline.asset != null) UniversalRenderPipeline.asset.msaaSampleCount = antiAliasing;
            var cam = Camera.main;
            if (cam != null)
                cam.GetUniversalAdditionalCameraData().antialiasing =
                    antiAliasing > 1 ? AntialiasingMode.SubpixelMorphologicalAntiAliasing : AntialiasingMode.None;
        }

#if UNITY_EDITOR
        // In the editor these live in the project's own assets: put back, or Play mode would change the files in git
        static void RestoreOnExit()
        {
            int sync = QualitySettings.vSyncCount, limit = QualitySettings.globalTextureMipmapLimit;
            var urp = UniversalRenderPipeline.asset;
            int msaa = urp != null ? urp.msaaSampleCount : 1;
            void Restore()
            {
                Application.quitting -= Restore;
                QualitySettings.vSyncCount = sync;
                QualitySettings.globalTextureMipmapLimit = limit;
                if (urp != null) urp.msaaSampleCount = msaa;
            }
            Application.quitting += Restore;
        }
#endif
    }
}
