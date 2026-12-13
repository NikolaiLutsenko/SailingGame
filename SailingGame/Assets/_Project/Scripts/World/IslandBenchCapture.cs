using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ship;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Profiling;

namespace SailingGame.World
{
    /// <summary>
    /// TEMPORARY, branch islands-bench only (#116): what the islands cost while the camera moves. The camera flies a fixed
    /// route — side-view circles round the largest island at several radii and heights, straight lines over the map from
    /// above — with the game paused, VSync off, the ships and the HUD hidden, and every frame measured. The islands are
    /// cold: no warm-up lap, every variant is its own launch. Writes SailingGame/IslandBench/&lt;time&gt;_&lt;tag&gt;/ (outside Builds: the dev build is cleaned up daily):
    /// frames.csv (every frame), summary.txt (per segment), markers.txt (the profiler markers found); and a perf.log
    /// line per segment tagged "bench &lt;segment&gt;".
    /// Command line: -islandBench (IslandViewCapture, with -slot N and the -capture* weather), -benchTag &lt;name&gt;,
    /// -benchOff flora,terrainShadows,… (PerfSweep's parts, by name start), -benchSegs orbit,line_h400 (only these
    /// segments, by name start), -benchShort (near, middle, far: 3 × 20 s), -benchPixelError k, -benchFarCut a,b, -benchShader variant,flat,far,cheap, -benchRaw (the profiler's binary .raw too: costs time itself). In a battle: Ctrl+F4.
    /// </summary>
    /// <summary>
    /// TEMPORARY (#116): the terrain's features on and off by hand in a running game (F11 → TERRAIN), to find which one
    /// an artifact comes from. Shader side: _TerrainBench4 (IslandTerrain.shader), the material's _FarCut and _Foreign.
    /// </summary>
    public static class TerrainCuts
    {
        public static Vector4 B4;   // x band, y walls' fade m, z cheap light bits, w bits: 1 triplanar, 2 mesh height
        static Vector4 farCutWas = new Vector4(-1, 0, 0, 0);
        static float foreignWas = -1f;

        static Material Mat => Terrain.activeTerrain != null ? Terrain.activeTerrain.materialTemplate : null;
        public static void Push() => Shader.SetGlobalVector("_TerrainBench4", B4);
        static bool Bit(float v, int b) => (((int)(v + 0.5f)) & b) != 0;
        static float Flip(float v, int b) => ((int)(v + 0.5f)) ^ b;

        public static bool Prepass { get => Core.TerrainPrepass.On; set => Core.TerrainPrepass.On = value; }
        public static bool Biplanar { get => !Bit(B4.w, 1); set { if (value != Biplanar) { B4.w = Flip(B4.w, 1); Push(); } } }
        public static bool TrueHeight { get => !Bit(B4.w, 2); set { if (value != TrueHeight) { B4.w = Flip(B4.w, 2); Push(); } } }
        /// <summary>One side projection on the walls: 0 two as is, 1 always one, 2 far away one side instead of the top one (over WallFade).</summary>
        public static int OneSide
        {
            get => Bit(B4.w, 4) ? 1 : Bit(B4.w, 8) ? 2 : 0;
            set { int w = ((int)(B4.w + 0.5f)) & ~12; B4.w = w | (value == 1 ? 4 : value == 2 ? 8 : 0); Push(); }
        }
        /// <summary>The narrow band (0.1, tried) or as is (0.2).</summary>
        public static bool Band { get => B4.x > 0f && B4.x < 0.15f; set { B4.x = value ? 0.1f : 0f; Push(); } }
        /// <summary>The walls from above only by this many metres; 0 = never. Default: the material's _FarCut.w.</summary>
        public static float WallFade
        {
            get => B4.y < 0f ? 0f : B4.y > 0f ? B4.y : FarCut.w;
            set { B4.y = value <= 0f ? -1f : value; Push(); }
        }
        public static bool CheapLight { get => B4.z > 0f; set { B4.z = value ? 3f : 0f; Push(); } }

        static Vector4 FarCut
        {
            get { var m = Mat; return m != null && m.HasProperty("_FarCut") ? m.GetVector("_FarCut") : Vector4.zero; }
            set { var m = Mat; if (m != null && m.HasProperty("_FarCut")) m.SetVector("_FarCut", value); }
        }
        static void KeepFarCut() { if (farCutWas.x < 0f) farCutWas = FarCut; }
        /// <summary>The third layer only over its share (_FarCut.z).</summary>
        public static bool ThirdCut
        {
            get => FarCut.z > 0f;
            set { KeepFarCut(); var f = FarCut; f.z = value ? (farCutWas.z > 0f ? farCutWas.z : 0.15f) : 0f; FarCut = f; }
        }
        /// <summary>Fewer layers from 300–600 m (as is) or 600–900 m (before #116).</summary>
        public static bool NearFarCut
        {
            get => FarCut.x < 450f;
            set { KeepFarCut(); var f = FarCut; f.x = value ? 300f : 600f; f.y = value ? 600f : 900f; FarCut = f; }
        }
        public static bool Foreign
        {
            get { var m = Mat; return m != null && m.HasProperty("_Foreign") && m.GetVector("_Foreign").x > 0f; }
            set
            {
                var m = Mat; if (m == null || !m.HasProperty("_Foreign")) return;
                var v = m.GetVector("_Foreign");
                if (foreignWas < 0f) foreignWas = v.x > 0f ? v.x : 0.75f;
                v.x = value ? foreignWas : 0f; m.SetVector("_Foreign", v);
            }
        }
    }

    public static class IslandBenchCapture
    {
        /// <summary>The first second of a segment (the camera jumped there): its frames are counted apart.</summary>
        const float EnterSeconds = 1f;
        /// <summary>The markers timed: every one of these categories (the render passes and the engine's render steps).
        /// 2026-12-13: the first run took the first 64 of all markers by name — jobs and AI, all zero; the passes were cut.</summary>
        static readonly string[] MarkerCategories = { "Render", "Scripts", "Internal", "Other", "PlayerLoop", "Gui" };
        const int TopRows = 25;

        public static bool Running { get; private set; }

        struct Segment
        {
            public string name;
            public float seconds;
            public Func<float, CameraPose> pose;   // 0..1 along the segment
        }

        struct Frame
        {
            public int seg;
            public float t, ms, cpuMain, cpuRender, gpu;
            public long batches, setPass, tris, casters;
            public Vector3 cam;
        }

        static Vector4 bench2;

        // TEMPORARY (#116): switches the bench and the screenshot runs share, set with the scene. -benchNoPrepass: no
        // terrain depth prepass (Core/TerrainPrepass); -benchThird c: the third layer's threshold (_FarCut.z, step 4a);
        // -benchFarOnly m: from m metres on the far copy alone (step 5). IslandTerrain.shader _TerrainBench2
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Switches()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-benchNoPrepass") >= 0) Core.TerrainPrepass.On = false;
            float.TryParse(IslandViewCapture.Arg("-benchFarOnly", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out bench2.y);
            // -benchSide second,cheap,biplanar (#116): the second layer only with a share, cheap wall projections, biplanar
            string sd = IslandViewCapture.Arg("-benchSide", "");
            bench2.x = sd.Contains("second") ? 1 : 0;
            bench2.z = sd.Contains("cheap") ? 23 : 0;
            // -benchWall 1,2,3,4 (#116): the wall projections' cuts one by one — 1 one tile variant, 2 no far copy,
            // 3 no detail normal and parallax, 4 the dominant layer only (IslandTerrain.shader gWall)
            foreach (var wv in IslandViewCapture.Arg("-benchWall", "").Split(','))
                if (int.TryParse(wv, out int wi) && wi >= 1 && wi <= 4) bench2.z = (int)bench2.z | (1 << (wi - 1));
            if (bench2.z != 0) Debug.Log($"[bench] wall cuts {bench2.z}");
            bench2.w = sd.Contains("biplanar") ? 1 : 0;
            if (sd.Length > 0) Debug.Log($"[bench] side {sd}");
            Shader.SetGlobalVector("_TerrainBench2", bench2);
            // -benchSplit light,noise,layers,top (#116, TEMPORARY _TerrainBench3): the rest of the terrain's cost apart
            string sp = IslandViewCapture.Arg("-benchSplit", "");
            var b3 = new Vector4(sp.Contains("light") ? 1 : 0, sp.Contains("noise") ? 1 : 0, sp.Contains("layers") ? 1 : 0, sp.Contains("top") ? 1 : 0);
            Shader.SetGlobalVector("_TerrainBench3", b3);
            // -benchBand w, -benchSideFade m, -benchLight 1|2|3 (#116): IslandTerrain.shader _TerrainBench4
            var b4 = Vector4.zero;
            float.TryParse(IslandViewCapture.Arg("-benchBand", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out b4.x);
            float.TryParse(IslandViewCapture.Arg("-benchSideFade", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out b4.y);
            float.TryParse(IslandViewCapture.Arg("-benchLight", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out b4.z);
            // -benchOneSide 1 (always) | 2 (far away instead of the top one): _TerrainBench4.w bits 4 / 8
            if (int.TryParse(IslandViewCapture.Arg("-benchOneSide", "0"), out int os) && os > 0) b4.w = os == 1 ? 4 : 8;
            TerrainCuts.B4 = b4;
            TerrainCuts.Push();
            if (b4 != Vector4.zero) Debug.Log($"[bench] band {b4.x}, side fade {b4.y} m, light {b4.z}");
            // -benchTex n (#116 two states): the textures' mip limit (0 = full, 1 = half...), as the "textures" setting; less VRAM
            if (int.TryParse(IslandViewCapture.Arg("-benchTex", "-1"), out int tl) && tl >= 0)
            {
                QualitySettings.globalTextureMipmapLimit = tl;
                Debug.Log($"[bench] texture mip limit {tl}");
            }
            if (b3 != Vector4.zero) Debug.Log($"[bench] split {sp}");
            if (bench2 != Vector4.zero || !Core.TerrainPrepass.On)
                Debug.Log($"[bench] switches: prepass {(Core.TerrainPrepass.On ? 1 : 0)}, farOnly {bench2.y}");
        }

        public static IEnumerator Run()
        {
            var terrain = UnityEngine.Object.FindFirstObjectByType<Terrain>();
            var main = Camera.main;
            var shipCam = main != null ? main.GetComponent<ShipCamera>() : null;
            if (terrain == null || shipCam == null) { Debug.LogWarning("[Bench] no terrain or ship camera"); yield break; }
            if (!IslandViewCapture.FindIsland(terrain, out Vector3 centre, out float radius, out _, out _))
            { Debug.LogWarning("[Bench] no land on the map"); yield break; }
            Running = true;

            string tag = IslandViewCapture.Arg("-benchTag", "");
            string seed = IslandMap.Instance != null && IslandMap.Instance.Map != null ? IslandMap.Instance.Map.seed.ToString() : "map";
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, Application.isEditor ? ".." : "../../..", "IslandBench",
                DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + (tag.Length > 0 ? "_" + tag : "")));
            Directory.CreateDirectory(dir);

            // The scene for the route: paused, no ships, no HUD, parts off as asked
            GameTime.Hold(typeof(IslandBenchCapture));
            int wasSync = QualitySettings.vSyncCount;
            QualitySettings.vSyncCount = 0;
            var hidden = new List<Renderer>();
            foreach (var h in UnityEngine.Object.FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
                foreach (var r in h.GetComponentsInChildren<Renderer>())
                    if (r.enabled) { r.enabled = false; hidden.Add(r); }
            if (GunSmoke.Instance != null)
                foreach (var r in GunSmoke.Instance.GetComponentsInChildren<Renderer>())
                    if (r.enabled) { r.enabled = false; hidden.Add(r); }
            CannonInstancer.SweepHidden = true;
            HitEffects.SweepHidden = true;
            var canvases = new List<Canvas>();
            foreach (var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                if (c.enabled && c.isRootCanvas) { c.enabled = false; canvases.Add(c); }
            var off = new List<string>();
            Action partsBack = null;
            var sweep = UnityEngine.Object.FindFirstObjectByType<PerfSweep>();
            string offArg = IslandViewCapture.Arg("-benchOff", "");
            if (sweep != null && offArg.Length > 0) partsBack = sweep.TurnOff(offArg.Split(','), off);

            // -benchPixelError ×k: the terrain's mesh coarser (#86: the heightmap's pixel error times k), put back after
            float wasPixelError = terrain.heightmapPixelError;
            if (float.TryParse(IslandViewCapture.Arg("-benchPixelError", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float pe) && pe > 0f)
            {
                terrain.heightmapPixelError = wasPixelError * pe;
                off.Add($"pixelError {wasPixelError:F1}x{pe:F1}={terrain.heightmapPixelError:F1}");
            }
            // -benchFarCut from,to (m): the terrain's third layer and its side projections gone nearer (_FarCut, M19.24)
            var tmat = terrain.materialTemplate;
            Vector4 wasFarCut = tmat != null && tmat.HasProperty("_FarCut") ? tmat.GetVector("_FarCut") : Vector4.zero;
            string fc = IslandViewCapture.Arg("-benchFarCut", "");
            if (fc.Length > 0 && tmat != null && tmat.HasProperty("_FarCut"))
            {
                var p = fc.Split(',');
                if (p.Length == 2 && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float a)
                    && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
                {
                    tmat.SetVector("_FarCut", new Vector4(a, b, wasFarCut.z, wasFarCut.w));
                    off.Add($"farCut {wasFarCut.x:F0}-{wasFarCut.y:F0}->{a:F0}-{b:F0}");
                }
            }
            // -benchShader variant,flat,far,cheap (TEMPORARY _TerrainBench in IslandTerrain.shader): parts of the terrain's
            // pixel work off — one tile variant, no flattening reads, no far copy, or a flat colour (the shading's whole cost)
            string sh = IslandViewCapture.Arg("-benchShader", "");
            if (sh.Length > 0)
            {
                var k = sh.ToLowerInvariant().Split(',');
                var v = new Vector4(Array.IndexOf(k, "variant") >= 0 ? 1 : 0, Array.IndexOf(k, "flat") >= 0 ? 1 : 0,
                                    Array.IndexOf(k, "far") >= 0 ? 1 : 0, Array.IndexOf(k, "cheap") >= 0 ? 1 : 0);
                Shader.SetGlobalVector("_TerrainBench", v);
                off.Add("shader " + sh);
            }
            // -benchMsaa n (#116): the pipeline's MSAA for the run (URP primes the depth only without MSAA)
            int wasMsaa = -1;
            if (int.TryParse(IslandViewCapture.Arg("-benchMsaa", ""), out int msaa)
                && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urpM)
            {
                wasMsaa = urpM.msaaSampleCount;
                urpM.msaaSampleCount = msaa;
                off.Add($"msaa {wasMsaa}->{msaa}");
                yield return null; yield return null;
            }
            // -benchDepthPriming (#116): URP's depth priming forced — a depth pass first, then the opaque pass shades only
            // the pixels that are seen (is the terrain's cost overdraw: hills behind hills, the sea floor?)
            UnityEngine.Rendering.Universal.UniversalRendererData primed = null;
            var wasPriming = UnityEngine.Rendering.Universal.DepthPrimingMode.Disabled;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-benchDepthPriming") >= 0
                && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urpP)
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var list = urpP.GetType().GetField("m_RendererDataList", flags)?.GetValue(urpP) as UnityEngine.Rendering.Universal.ScriptableRendererData[];
                if (list != null)
                    foreach (var d in list)
                        if (d is UnityEngine.Rendering.Universal.UniversalRendererData ud) { primed = ud; break; }
                if (primed != null)
                {
                    wasPriming = primed.depthPrimingMode;
                    primed.depthPrimingMode = UnityEngine.Rendering.Universal.DepthPrimingMode.Forced;
                    off.Add($"depthPriming {wasPriming}->Forced");
                    yield return null; yield return null;   // the renderer is made anew
                }
            }
            // -benchNoPrepass (#116): without the terrain's own depth prepass (Core/TerrainPrepass), for the A/B
            if (!Core.TerrainPrepass.On) off.Add("terrainPrepass");
            if (bench2.y != 0) off.Add($"farOnly {bench2.y:0}");
            string sideArg = IslandViewCapture.Arg("-benchSide", "");
            if (sideArg.Length > 0) off.Add("side " + sideArg);
            string wallArg = IslandViewCapture.Arg("-benchWall", "");
            if (wallArg.Length > 0) off.Add("wall " + wallArg);
            foreach (var k in new[] { "-benchBand", "-benchSideFade", "-benchLight", "-benchOneSide" })
            {
                string v = IslandViewCapture.Arg(k, "");
                if (v.Length > 0) off.Add(k.Substring(6).ToLowerInvariant() + " " + v);
            }
            string split = IslandViewCapture.Arg("-benchSplit", "");
            if (split.Length > 0) off.Add("split " + split);
            var segments = Route(terrain, centre, radius, main.fieldOfView);
            // -benchShort (2026-12-13, the user: the heaviest near, middle and far scene only, to make the A/B runs short):
            // s4 the shore circle at 150 m (93 ms GPU on the full route), s5 +700 m at 150 m (73), s2 +2 km at 15 m (43), 20 s each
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-benchShort") >= 0 && segments.Count >= 6)
            {
                segments = new List<Segment> { segments[4], segments[5], segments[2] };
                for (int i = 0; i < segments.Count; i++) { var sg = segments[i]; sg.seconds = 20f; segments[i] = sg; }
            }
            string only = IslandViewCapture.Arg("-benchSegs", "");
            if (only.Length > 0)
            {
                var keep = only.Split(',');
                segments.RemoveAll(s => Array.FindIndex(keep, k => s.name.StartsWith(k, StringComparison.OrdinalIgnoreCase)) < 0);
            }

            // What is measured: the frame (FrameTimingManager), the render counters, the engine's markers by name
            var batches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            var setPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            var tris = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            var casters = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Shadow Casters Count");
            // A Recorder per sampler, looked up now that the passes have run (one looked up by name before its sampler
            // exists stays at 0 — CloudGpuTimers, 17deb40): CPU and, for the passes in a command buffer, GPU time
            var markerNames = new List<string>();
            var markers = new List<Recorder>();
            var handles = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(handles);
            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var hd in handles)
            {
                var d = ProfilerRecorderHandle.GetDescription(hd);
                if (d.UnitType != ProfilerMarkerDataUnit.TimeNanoseconds || Array.IndexOf(MarkerCategories, d.Category.Name) < 0) continue;
                if (!found.Add(d.Name)) continue;
                var rec = Recorder.Get(d.Name);
                if (rec == null || !rec.isValid) continue;
                rec.enabled = true;
                markers.Add(rec);
                markerNames.Add(d.Name);
            }
            File.WriteAllLines(Path.Combine(dir, "markers.txt"), markerNames);

            bool raw = Array.IndexOf(Environment.GetCommandLineArgs(), "-benchRaw") >= 0 && Debug.isDebugBuild;
            if (raw)
            {
                Profiler.maxUsedMemory = 256 * 1024 * 1024;
                Profiler.logFile = Path.Combine(dir, "profile");
                Profiler.enableBinaryLog = true;
                Profiler.enabled = true;
            }

            var monitor = UnityEngine.Object.FindFirstObjectByType<PerfMonitor>();
            PerfMonitor.ExternalWindow = true;
            monitor?.Note($"=== island bench start: seed {seed}, tag '{tag}', island r {radius:F0} m, off [{string.Join(",", off)}], {segments.Count} segments ===");

            var frames = new List<Frame>(40000);
            var markerSums = new double[segments.Count, markers.Count];      // CPU ms
            var markerGpu = new double[segments.Count, markers.Count];       // GPU ms
            var markerFrames = new int[segments.Count];
            var timing = new FrameTiming[1];
            var started = DateTime.Now;
            // #116 two states (35 vs 44 ms by the shore, run to run): texture streaming and the terrain, at each segment's
            // start and end — state.txt next to summary.txt
            var state = new StringBuilder("when,t,texCurMB,texDesiredMB,texTargetMB,texNonStreamMB,loading,pending,mipBudgetMB,streamingOn,pixelError,basemapDist,drawInstanced\n");
            // #116 two states: a frame with the main thread over 9 ms or the GPU 5 ms off the frame before — its markers over
            // 0.3 ms (CPU and GPU) to spikes.txt: what ran in the frame the cheaper state began
            var spikes = new StringBuilder();
            float lastGpu = 0f;
            void Spike(string seg, Frame f)
            {
                spikes.AppendLine(string.Format(CultureInfo.InvariantCulture, "== {0} t {1:F3} | cpuMain {2:F2} gpu {3:F2} (was {4:F2}) | realtime {5:F2}",
                    seg, f.t, f.cpuMain, f.gpu, lastGpu, Time.realtimeSinceStartup));
                for (int m = 0; m < markers.Count; m++)
                {
                    double c = markers[m].elapsedNanoseconds * 1e-6, g = markers[m].gpuElapsedNanoseconds * 1e-6;
                    if (c > 0.3 || g > 0.3) spikes.AppendLine(string.Format(CultureInfo.InvariantCulture, "   {0,-60} cpu {1,7:F2} gpu {2,7:F2}", markerNames[m], c, g));
                }
            }
            void State(string when) => state.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0},{1:F1},{2:F0},{3:F0},{4:F0},{5:F0},{6},{7},{8:F0},{9},{10},{11},{12}",
                when, Time.realtimeSinceStartup, Texture.currentTextureMemory / 1048576.0, Texture.desiredTextureMemory / 1048576.0,
                Texture.targetTextureMemory / 1048576.0, Texture.nonStreamingTextureMemory / 1048576.0,
                Texture.streamingTextureLoadingCount, Texture.streamingTexturePendingLoadCount, QualitySettings.streamingMipmapsMemoryBudget,
                QualitySettings.streamingMipmapsActive, terrain.heightmapPixelError, terrain.basemapDistance, terrain.drawInstanced));
            for (int si = 0; si < segments.Count; si++)
            {
                var seg = segments[si];
                float t0 = Time.realtimeSinceStartup;
                shipCam.Director = _ => seg.pose(Mathf.Clamp01((Time.realtimeSinceStartup - t0) / seg.seconds));
                monitor?.RestartWindow();
                State("start " + seg.name);
                yield return null;   // the first frame drawn from the segment's start
                while (true)
                {
                    float t = Time.realtimeSinceStartup - t0;
                    if (t > seg.seconds) break;
                    FrameTimingManager.CaptureFrameTimings();
                    var fr = new Frame
                    {
                        seg = si, t = t, ms = Time.unscaledDeltaTime * 1000f, cam = main.transform.position,
                        batches = batches.LastValue, setPass = setPass.LastValue, tris = tris.LastValue, casters = casters.LastValue,
                    };
                    if (FrameTimingManager.GetLatestTimings(1, timing) > 0)
                    {
                        fr.cpuMain = (float)timing[0].cpuMainThreadFrameTime;
                        fr.cpuRender = (float)timing[0].cpuRenderThreadFrameTime;
                        fr.gpu = (float)timing[0].gpuFrameTime;
                    }
                    frames.Add(fr);
                    if (fr.gpu > 0f && (fr.cpuMain > 9f || (lastGpu > 0f && Mathf.Abs(fr.gpu - lastGpu) > 5f))) Spike(seg.name, fr);
                    if (fr.gpu > 0f) lastGpu = fr.gpu;
                    if (t >= EnterSeconds)
                    {
                        for (int m = 0; m < markers.Count; m++)
                        {
                            markerSums[si, m] += markers[m].elapsedNanoseconds * 1e-6;
                            markerGpu[si, m] += markers[m].gpuElapsedNanoseconds * 1e-6;
                        }
                        markerFrames[si]++;
                    }
                    yield return null;
                }
                State("end " + seg.name);
                monitor?.FlushNow("bench " + seg.name);
            }
            shipCam.Director = null;

            // Back as it was
            if (raw) { Profiler.enabled = false; Profiler.enableBinaryLog = false; Profiler.logFile = ""; }
            PerfMonitor.ExternalWindow = false;
            batches.Dispose(); setPass.Dispose(); tris.Dispose(); casters.Dispose();
            foreach (var m in markers) m.enabled = false;
            partsBack?.Invoke();
            terrain.heightmapPixelError = wasPixelError;
            if (primed != null) primed.depthPrimingMode = wasPriming;
            if (wasMsaa >= 0 && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urpB)
                urpB.msaaSampleCount = wasMsaa;
            Shader.SetGlobalVector("_TerrainBench", Vector4.zero);
            if (tmat != null && tmat.HasProperty("_FarCut")) tmat.SetVector("_FarCut", wasFarCut);
            foreach (var c in canvases) if (c != null) c.enabled = true;
            foreach (var r in hidden) if (r != null) r.enabled = true;
            CannonInstancer.SweepHidden = false;
            HitEffects.SweepHidden = false;
            QualitySettings.vSyncCount = wasSync;
            GameTime.Release(typeof(IslandBenchCapture));

            Write(dir, seed, tag, radius, off, segments, frames, markerNames, markerSums, markerGpu, markerFrames, started);
            File.WriteAllText(Path.Combine(dir, "state.txt"), state.ToString());
            File.WriteAllText(Path.Combine(dir, "spikes.txt"), spikes.ToString());
            monitor?.Note("=== island bench done → " + dir + " ===");
            Debug.Log("[Bench] done → " + dir);
            Running = false;
        }

        /// <summary>The route: circles round the island looking at it, then lines over the map looking ahead-down and down.</summary>
        static List<Segment> Route(Terrain terrain, Vector3 centre, float radius, float fov)
        {
            var list = new List<Segment>();
            Vector3 look = centre + Vector3.up * 20f;
            void Orbit(float r, float h)
            {
                float seconds = Mathf.Clamp(2f * Mathf.PI * r / 300f, 15f, 40f);
                list.Add(new Segment
                {
                    name = $"orbit_r{r:F0}_h{h:F0}", seconds = seconds,
                    pose = u =>
                    {
                        float a = u * 2f * Mathf.PI;
                        var p = centre + new Vector3(Mathf.Cos(a) * r, h, Mathf.Sin(a) * r);
                        return new CameraPose(p, Quaternion.LookRotation(look - p), fov);
                    },
                });
            }
            // from the shore out (2026-12-13: absolute 400 / 1000 m both fell on the shore of a 1.6 km island)
            float near = radius + 150f, mid = radius + 700f, far = radius + 2000f;
            Orbit(near, 15f);
            Orbit(mid, 15f);
            Orbit(far, 15f);
            Orbit(Mathf.Max(6000f, far + 1500f), 15f);
            Orbit(near, 150f);
            Orbit(mid, 150f);

            // lines across the whole terrain through the island, along x then z
            var tp = terrain.transform.position;
            var size = terrain.terrainData.size;
            int n = 0;
            void Line(float h, float pitch, float speed)
            {
                bool alongX = (n++ & 1) == 0;
                Vector3 dir = alongX ? Vector3.right : Vector3.forward;
                Vector3 a = alongX ? new Vector3(tp.x, h, centre.z) : new Vector3(centre.x, h, tp.z);
                float length = alongX ? size.x : size.z;
                Vector3 b = a + dir * length;
                float pr = pitch * Mathf.Deg2Rad;
                Quaternion rot = pitch >= 89f ? Quaternion.LookRotation(Vector3.down, dir)
                                              : Quaternion.LookRotation(dir * Mathf.Cos(pr) + Vector3.down * Mathf.Sin(pr), Vector3.up);
                list.Add(new Segment
                {
                    name = $"line_h{h:F0}_{(pitch >= 89f ? "down" : pitch.ToString("F0", CultureInfo.InvariantCulture))}",
                    seconds = Mathf.Clamp(length / speed, 12f, 40f),
                    pose = u => new CameraPose(Vector3.Lerp(a, b, u), rot, fov),
                });
            }
            Line(100f, 45f, 150f);
            Line(400f, 45f, 300f);
            Line(400f, 90f, 300f);
            Line(1500f, 90f, 600f);
            return list;
        }

        static void Write(string dir, string seed, string tag, float radius, List<string> off, List<Segment> segments,
            List<Frame> frames, List<string> markerNames, double[,] markerSums, double[,] markerGpu, int[] markerFrames, DateTime started)
        {
            var ci = CultureInfo.InvariantCulture;
            var csv = new StringBuilder("segment,t,ms,cpuMain,cpuRender,gpu,batches,setPass,tris,casters,camX,camY,camZ\n");
            foreach (var f in frames)
                csv.AppendFormat(ci, "{0},{1:F3},{2:F2},{3:F2},{4:F2},{5:F2},{6},{7},{8},{9},{10:F0},{11:F0},{12:F0}\n",
                    segments[f.seg].name, f.t, f.ms, f.cpuMain, f.cpuRender, f.gpu, f.batches, f.setPass, f.tris, f.casters, f.cam.x, f.cam.y, f.cam.z);
            File.WriteAllText(Path.Combine(dir, "frames.csv"), csv.ToString());

            var sb = new StringBuilder();
            sb.AppendLine($"island bench {started:yyyy-MM-dd HH:mm:ss} | seed {seed} | tag '{tag}' | island r {radius:F0} m | off [{string.Join(",", off)}]");
            sb.AppendLine($"{SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType}) | {Screen.width}x{Screen.height} | quality {QualitySettings.names[QualitySettings.GetQualityLevel()]} | dev {Debug.isDebugBuild} | far {Camera.main.farClipPlane:F0} m");
            sb.AppendLine("steady = after the first second of a segment; enter = its first second (the camera jumped there)");
            sb.AppendLine();
            sb.AppendLine(string.Format(ci, "{0,-24} {1,5} {2,6} {3,6} {4,6} {5,6} {6,7} {7,4} {8,4} | {9,6} {10,6} {11,6} {12,6} | {13,5} {14,5} {15,6} {16,5} | {17,5} {18,7} {19,4}",
                "segment", "n", "avg", "p50", "p95", "p99", "max", ">33", ">100", "main", "render", "gpu", "gpu95", "batch", "setp", "Mtris", "cast", "e.avg", "e.max", "e>33"));
            var all = new List<Frame>();
            for (int si = 0; si < segments.Count; si++)
            {
                var steady = new List<Frame>();
                var enter = new List<Frame>();
                foreach (var f in frames)
                    if (f.seg == si) (f.t < EnterSeconds ? enter : steady).Add(f);
                all.AddRange(steady);
                sb.AppendLine(Row("s" + si + " " + segments[si].name, steady, enter, ci));
            }
            sb.AppendLine(Row("ALL", all, new List<Frame>(), ci));

            Table(sb, "GPU", markerGpu, segments, markerNames, markerFrames, ci);
            Table(sb, "CPU", markerSums, segments, markerNames, markerFrames, ci);
            // every marker, every segment, for a closer look
            var mc = new StringBuilder("marker");
            foreach (var sg in segments) mc.Append(",cpu ").Append(sg.name).Append(",gpu ").Append(sg.name);
            mc.Append('\n');
            for (int m = 0; m < markerNames.Count; m++)
            {
                mc.Append('"').Append(markerNames[m].Replace("\"", "'")).Append('"');
                for (int si = 0; si < segments.Count; si++)
                {
                    double n = Math.Max(1, markerFrames[si]);
                    mc.AppendFormat(ci, ",{0:F3},{1:F3}", markerSums[si, m] / n, markerGpu[si, m] / n);
                }
                mc.Append('\n');
            }
            File.WriteAllText(Path.Combine(dir, "markers.csv"), mc.ToString());
            File.WriteAllText(Path.Combine(dir, "summary.txt"), sb.ToString());
        }

        /// <summary>The <see cref="TopRows"/> markers with the most time over the route, ms per frame by segment.</summary>
        static void Table(StringBuilder sb, string what, double[,] sums, List<Segment> segments, List<string> names, int[] frames, CultureInfo ci)
        {
            int total = 0; foreach (int f in frames) total += f;
            var avg = new double[names.Count];
            for (int m = 0; m < names.Count; m++)
            {
                double s = 0; for (int si = 0; si < segments.Count; si++) s += sums[si, m];
                avg[m] = total > 0 ? s / total : 0;
            }
            var order = new List<int>();
            for (int m = 0; m < names.Count; m++) if (avg[m] >= 0.01) order.Add(m);
            order.Sort((x, y) => avg[y].CompareTo(avg[x]));
            if (order.Count > TopRows) order.RemoveRange(TopRows, order.Count - TopRows);
            sb.AppendLine();
            sb.AppendLine($"{what} ms per frame (steady), the {order.Count} largest markers over the route; columns = segments:");
            sb.Append(string.Format(ci, "{0,-44} {1,6}", "marker", "route"));
            for (int si = 0; si < segments.Count; si++) sb.Append(string.Format(ci, " {0,6}", "s" + si));
            sb.AppendLine();
            foreach (int m in order)
            {
                string n = names[m].Length > 44 ? names[m].Substring(0, 44) : names[m];
                sb.Append(string.Format(ci, "{0,-44} {1,6:F2}", n, avg[m]));
                for (int si = 0; si < segments.Count; si++)
                    sb.Append(string.Format(ci, " {0,6:F2}", frames[si] > 0 ? sums[si, m] / frames[si] : 0));
                sb.AppendLine();
            }
        }

        static string Row(string name, List<Frame> s, List<Frame> e, CultureInfo ci)
        {
            if (s.Count == 0) return name + " (no frames)";
            var ms = new List<float>(s.Count);
            var gpu = new List<float>(s.Count);
            double main = 0, render = 0, g = 0, b = 0, sp = 0, tr = 0, ca = 0;
            int h33 = 0, h100 = 0;
            foreach (var f in s)
            {
                ms.Add(f.ms); gpu.Add(f.gpu);
                main += f.cpuMain; render += f.cpuRender; g += f.gpu; b += f.batches; sp += f.setPass; tr += f.tris; ca += f.casters;
                if (f.ms > 33.4f) h33++;
                if (f.ms > 100f) h100++;
            }
            ms.Sort(); gpu.Sort();
            float P(List<float> v, float q) => v[Mathf.Clamp((int)(q * (v.Count - 1) + 0.5f), 0, v.Count - 1)];
            double avg = 0; foreach (var v in ms) avg += v; avg /= ms.Count;
            int n = s.Count;
            double eAvg = 0, eMax = 0; int e33 = 0;
            foreach (var f in e) { eAvg += f.ms; eMax = Math.Max(eMax, f.ms); if (f.ms > 33.4f) e33++; }
            if (e.Count > 0) eAvg /= e.Count;
            return string.Format(ci, "{0,-24} {1,5} {2,6:F2} {3,6:F2} {4,6:F2} {5,6:F2} {6,7:F1} {7,4} {8,4} | {9,6:F2} {10,6:F2} {11,6:F2} {12,6:F2} | {13,5:F0} {14,5:F0} {15,6:F2} {16,5:F0} | {17,5:F1} {18,7:F1} {19,4}",
                name, n, avg, P(ms, 0.5f), P(ms, 0.95f), P(ms, 0.99f), ms[n - 1], h33, h100,
                main / n, render / n, g / n, P(gpu, 0.95f), b / n, sp / n, tr / n / 1e6, ca / n, eAvg, eMax, e33);
        }
    }
}
