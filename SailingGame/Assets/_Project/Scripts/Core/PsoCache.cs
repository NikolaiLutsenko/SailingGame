using SailingGame.UI.Toolkit;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace SailingGame.Core
{
    /// <summary>
    /// Pipeline states (PSO) made before they are needed, as big games do on their first start. On Direct3D 12 the
    /// driver turns a shader into the GPU's own code the first time a material is drawn with a given render state, and
    /// that frame stalls (FxWarmup covered only the battle's effects). The game ships a list of every state it draws
    /// (StreamingAssets/PSO/&lt;API&gt;.graphicsstate, a GraphicsStateCollection) and builds them on worker threads, 64 at a time with
    /// the count in the top right corner, at start, while the main menu's world is made; the driver's own disk cache then makes later starts quick.
    ///
    /// The list is recorded by playing a development build (PerfBuild -dev, Builds/GameDev: a release player records
    /// nothing, 2026-12-12) with -tracePso: every state drawn is added to &lt;build&gt;/PSO/&lt;API&gt;.graphicsstate on quit
    /// (the shipped list plus the new ones). PerfBuild copies the newest
    /// recording into StreamingAssets before it builds. -noPsoWarmup starts without the warm-up (A/B).
    /// Builds only; the arena (no graphics) skips it. MECHANICS.md → M15.8.
    /// </summary>
    public class PsoCache : MonoBehaviour
    {
        public const string Folder = "PSO";
        public const string Extension = ".graphicsstate";

        static PsoCache instance;
        GraphicsStateCollection tracing;
        JobHandle warming;
        GraphicsStateCollection warmed;
        long warmStart;
        bool warmingOn;
        int batches;
        GUIStyle style;

        /// <summary>States built per batch (one batch on worker threads at a time).</summary>
        const int Batch = 64;
        const int MaxBatches = 100000;

        /// <summary>The file for this graphics API, e.g. Direct3D12.graphicsstate.</summary>
        public static string FileName => SystemInfo.graphicsDeviceType + Extension;
        static string Shipped => Path.Combine(Application.streamingAssetsPath, Folder, FileName);
        static string Recorded => Path.Combine(Path.GetDirectoryName(Application.dataPath), Folder, FileName);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Create()
        {
            if (Application.isEditor || instance != null) return;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;   // the arena's -nographics runs
#if SAILINGGAME_SHADER_DIAGNOSTICS
            ShaderUsageCapture.StartCapture();
            GraphicsSettings.logWhenShaderIsCompiled = true;
            Debug.Log($"[Shader Diagnostics] build {Application.buildGUID}, API {SystemInfo.graphicsDeviceType}. Unity logs shader variants as they are used.");
            // Capture programs requested by the game, without the automatic PSO warm-up adding its own.
            if (!Has("-tracePso")) return;
#endif
            if (Has("-shaderLog"))
            {
                GraphicsSettings.logWhenShaderIsCompiled = true;
                Debug.Log("[Shaders] each variant is written to the log as it is first drawn; no warm-up");
                if (!Has("-tracePso")) return;   // the warm-up would add its own
            }
            var go = new GameObject("PSO Cache");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<PsoCache>();
        }

        void Start()
        {
            if (Has("-tracePso"))
            {
                tracing = new GraphicsStateCollection();
                bool ok = tracing.BeginTrace();
                Debug.Log(ok ? $"[PSO] tracing: every pipeline state drawn goes into {Recorded} on quit"
                             : "[PSO] tracing could not start");
                if (!ok) tracing = null;
                return;   // no warm-up: the record is of what the game itself draws
            }
            if (Has("-noPsoWarmup")) { Debug.Log("[PSO] warm-up off (-noPsoWarmup)"); return; }
            if (!File.Exists(Shipped)) { Debug.Log($"[PSO] no list for {SystemInfo.graphicsDeviceType} ({Shipped}): no warm-up"); return; }

            warmed = new GraphicsStateCollection();
            if (!warmed.LoadFromFile(Shipped)) { Debug.LogWarning($"[PSO] could not read {Shipped}"); warmed = null; return; }
            if (warmed.graphicsDeviceType != SystemInfo.graphicsDeviceType)
            {
                Debug.Log($"[PSO] the list is for {warmed.graphicsDeviceType}, this is {SystemInfo.graphicsDeviceType}: no warm-up");
                warmed = null;
                return;
            }
            int quality = GameSettings.BuildQuality;
            if (quality != GraphicsPresets.Free)
            {
                var variants = new List<GraphicsStateCollection.ShaderVariant>();
                warmed.GetVariants(variants);
                foreach (var variant in variants)
                {
                    if (variant.shader == null || variant.shader.name != GraphicsPresets.OceanShaderName) continue;
                    foreach (var keyword in variant.keywords)
                    {
                        if (GraphicsPresets.AllowsOceanKeyword(quality, keyword.name)) continue;
                        warmed.RemoveVariant(variant.shader, variant.passId, variant.keywords);
                        break;
                    }
                }
            }
            warmStart = Stopwatch.GetTimestamp();
            warming = warmed.WarmUpProgressively(Batch);
            warmingOn = true;
            HitchLog.Event("PSO warm-up started");
        }

        float nextTraceLog;

        void Update()
        {
            if (tracing != null && Time.unscaledTime >= nextTraceLog)
            {
                nextTraceLog = Time.unscaledTime + 10f;
                Debug.Log($"[PSO] tracing: {tracing.totalGraphicsStateCount} states, {tracing.variantCount} variants so far");
            }
            if (!warmingOn || !warming.IsCompleted) return;
            warming.Complete();
            // a batch at a time, so the count in the corner moves and no one frame takes them all
            if (!warmed.isWarmedUp && warmed.completedWarmupCount < warmed.totalGraphicsStateCount && ++batches < MaxBatches)
            {
                warming = warmed.WarmUpProgressively(Batch);
                return;
            }
            warmingOn = false;
            double s = (Stopwatch.GetTimestamp() - warmStart) / (double)Stopwatch.Frequency;
            Debug.Log($"[PSO] warm-up: {warmed.completedWarmupCount} of {warmed.totalGraphicsStateCount} pipeline states " +
                      $"({warmed.variantCount} shader variants) built in {s:F2} s, frame {Time.frameCount}");
            HitchLog.Event("PSO warm-up done");
        }

        /// <summary>While it warms: "Шейдери: built / all" in small white letters in the top right corner.</summary>
        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => warmingOn, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            if (!warmingOn || warmed == null) return;
            style ??= new GUIStyle(UiKitGui.Label(UiTextRole.Caption)) { fontSize = Mathf.Max(11, Screen.height / 90), alignment = TextAnchor.UpperRight, normal = { textColor = Color.white } };
            string text = $"Шейдери: {warmed.completedWarmupCount} / {warmed.totalGraphicsStateCount}";
            GUI.Label(new Rect(Screen.width - 412f, 6f, 400f, style.fontSize * 2f), text, style);
        }

        void OnApplicationQuit()
        {
            if (tracing == null) return;
            tracing.EndTrace();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Recorded));
                // Start from the last recording, or from what the build ships: the list only grows
                string from = File.Exists(Recorded) ? Recorded : File.Exists(Shipped) ? Shipped : null;
                var all = new GraphicsStateCollection();
                if (from == null || !all.LoadFromFile(from) || all.graphicsDeviceType != tracing.graphicsDeviceType)
                {
                    all = tracing;   // the first recording: it carries the API, platform and quality level
                    from = null;
                }
                int was = from == null ? 0 : all.totalGraphicsStateCount;
                if (from != null) Merge(tracing, all);
                bool saved = all.SaveToFile(Recorded);
                Debug.Log($"[PSO] trace: {tracing.totalGraphicsStateCount} states this run; the list {was} -> " +
                          $"{all.totalGraphicsStateCount} states, {all.variantCount} variants" +
                          (saved ? $" -> {Recorded}" : " — NOT SAVED"));
            }
            catch (Exception e) { Debug.LogWarning("[PSO] trace not saved: " + e.Message); }
        }

        /// <summary>Every variant of one collection and its states into another.</summary>
        public static void Merge(GraphicsStateCollection from, GraphicsStateCollection into)
        {
            var variants = new List<GraphicsStateCollection.ShaderVariant>();
            var states = new List<GraphicsStateCollection.GraphicsState>();
            from.GetVariants(variants);
            foreach (var v in variants)
            {
                if (v.shader == null) continue;
                into.AddVariant(v.shader, v.passId, v.keywords);
                states.Clear();
                from.GetGraphicsStatesForVariant(v, states);
                foreach (var s in states) into.AddGraphicsStateForVariant(v, s);
            }
        }

        static bool Has(string flag) => Array.IndexOf(Environment.GetCommandLineArgs(), flag) >= 0;
    }
}
