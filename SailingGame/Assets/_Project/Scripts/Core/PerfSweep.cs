using System;
using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Weather;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Core
{
    /// <summary>
    /// Performance sweep (Ctrl+F3): turns the heavy parts of the scene off one at a time, each for a few seconds, with
    /// the whole scene measured between them, and writes one perf.log line per step tagged "sweep &lt;step&gt;". The
    /// difference between a step and the full scene next to it is what that part costs. Added by PerfMonitor.
    /// Keep the camera still while it runs (~4.5 min; the time left is on the screen); any key in the menu does not stop it, Ctrl+F3 again does.
    /// </summary>
    public class PerfSweep : MonoBehaviour
    {
        [Tooltip("Seconds after a switch before measuring (the frame settles)")]
        public float settle = 1f;
        [Tooltip("Seconds measured per step")]
        public float measure = 4f;

        struct Step { public string name; public Action off, on; }

        PerfMonitor monitor;
        List<Step> steps;
        int index = -1;      // position in the run: even = the full scene, odd = steps[index / 2] off
        float phaseEnd;
        bool measuring;
        int wasSync;         // the player's VSync: off for the sweep, or every step would measure the monitor
        readonly List<Renderer> turnedOff = new List<Renderer>();
        // The game is paused for the sweep: a battle going on changed the picture between steps (smoke, fires, hits,
        // SetPass 360 -> 547 in one sweep, 2026-12-09), so neighbouring steps were not comparable. Paused, every step
        // draws the same frame; the per-frame scripts still run (their own cost stays in), the simulation stands

        public bool Running => index >= 0;

        void Awake() => monitor = GetComponent<PerfMonitor>();

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f3Key.wasPressedThisFrame && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed))
            {
                if (Running) Stop("stopped");
                else Begin();
            }
            if (!Running || Time.realtimeSinceStartup < phaseEnd) return;

            if (!measuring)
            {
                measuring = true;
                monitor.RestartWindow();
                phaseEnd = Time.realtimeSinceStartup + measure;
                return;
            }
            // A step measured: log it, turn the part back on, go on
            bool partOff = (index & 1) == 1;
            monitor.FlushNow("sweep " + (partOff ? steps[index / 2].name + " off" : "full"));
            if (partOff) steps[index / 2].on();
            index++;
            if (index > steps.Count * 2) { Stop("done"); return; }
            if ((index & 1) == 1) steps[index / 2].off();
            measuring = false;
            phaseEnd = Time.realtimeSinceStartup + settle;
        }

        // How long is left: the game stands paused for minutes, and it looked broken (2026-12-11, the user)
        void OnGUI()
        {
            if (!Running) return;
            float left = (steps.Count * 2 - index) * (settle + measure) + Mathf.Max(0f, phaseEnd - Time.realtimeSinceStartup) + (measuring ? 0f : measure);
            GUI.Box(new Rect(Screen.width * 0.5f - 150f, 8f, 300f, 26f), $"Замір, гра на паузі: ще {(int)left / 60}:{(int)left % 60:00}");
        }

        /// <summary>Starts the sweep (Ctrl+F3, or IslandViewCapture -capturePerf).</summary>
        public void Begin()
        {
            steps = BuildSteps();
            // -sweepOnly a,b (command line): only the parts whose names start so, for a short A/B run ("none" = the full
            // scene measured once)
            var args = Environment.GetCommandLineArgs();
            int k = Array.IndexOf(args, "-sweepOnly");
            if (k >= 0 && k + 1 < args.Length)
            {
                var only = args[k + 1].Split(',');
                steps.RemoveAll(st => Array.FindIndex(only, o => st.name.StartsWith(o, StringComparison.OrdinalIgnoreCase)) < 0);
            }
            // -sweepMeasure <s>: seconds measured per window (issue #58: a long steady run for the clouds' peaks)
            int km = Array.IndexOf(args, "-sweepMeasure");
            if (km >= 0 && km + 1 < args.Length && float.TryParse(args[km + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sm))
                measure = Mathf.Max(sm, 1f);
            Run();
        }

        void Run()
        {
            SailingGame.Core.GameTime.Hold(this);
            wasSync = QualitySettings.vSyncCount;
            QualitySettings.vSyncCount = 0;
            index = 0;
            measuring = false;
            phaseEnd = Time.realtimeSinceStartup + settle;
            NoteShips();
            monitor.Note($"=== sweep start: {steps.Count} parts, {settle + measure:F0} s each with the full scene between, game paused ===");
            Debug.Log("[Perf] sweep started (Ctrl+F3 stops it); keep the camera still");
        }

        /// <summary>
        /// What each ship draws (2026-12-10, PLAN_Perf step 2): renderers drawn in the camera view and their submeshes (a
        /// draw each), by name group, with the shadow casters. Written to perf.log as "[ships]" lines before the sweep.
        /// </summary>
        void NoteShips()
        {
            foreach (var h in FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
            {
                int drawn = 0, draws = 0, casters = 0, casterDraws = 0;
                long tris = 0;
                var groups = new SortedDictionary<string, int[]>();
                var mats = new HashSet<Material>();
                foreach (var r in h.GetComponentsInChildren<Renderer>())
                {
                    if (!r.enabled || r.forceRenderingOff || !r.isVisible || r is ParticleSystemRenderer) continue;
                    int subs = r.sharedMaterials.Length;
                    drawn++;
                    draws += subs;
                    foreach (var m in r.sharedMaterials) if (m != null) mats.Add(m);
                    bool cast = r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off;
                    if (cast) { casters++; casterDraws += subs; }
                    string g = r.name;
                    int cut = g.IndexOfAny(new[] { '_', ' ', '(' });
                    if (cut > 0) g = g.Substring(0, cut);
                    int t = 0;
                    var mf = r.GetComponent<MeshFilter>();
                    var mesh = mf != null ? mf.sharedMesh : (r as SkinnedMeshRenderer)?.sharedMesh;
                    if (mesh != null) for (int s = 0; s < mesh.subMeshCount; s++) t += (int)(mesh.GetIndexCount(s) / 3);
                    tris += t;
                    if (!groups.TryGetValue(g, out var c)) groups[g] = c = new int[4];
                    c[0]++; c[1] += subs; c[2] += cast ? subs : 0; c[3] += t;
                }
                var sb = new System.Text.StringBuilder();
                foreach (var kv in groups) sb.Append($" {kv.Key} {kv.Value[0]}/{kv.Value[1]}/{kv.Value[2]}/{kv.Value[3] / 1000}k");
                monitor.Note($"[ships] {h.name}: {drawn} renderers visible, {draws} submesh draws, {tris / 1000}k triangles, {mats.Count} materials, LOD group {(h.GetComponentInChildren<LODGroup>() != null ? "yes" : "no")}; " +
                             $"shadow casters {casters} ({casterDraws} draws) | name renderers/draws/shadow draws/triangles:{sb}");
            }
        }

        void Stop(string why)
        {
            if (index >= 0 && (index & 1) == 1 && index / 2 < steps.Count) steps[index / 2].on();
            index = -1;
            QualitySettings.vSyncCount = wasSync;
            SailingGame.Core.GameTime.Release(this);
            monitor.Note($"=== sweep {why} ===");
            Debug.Log("[Perf] sweep " + why);
        }

        void OnDisable() { if (Running) Stop("stopped"); }

        // ------------------------------------------------------------------ the parts

        List<Step> BuildSteps()
        {
            var list = new List<Step>();

            var clouds = WeatherClouds.Instance;
            if (clouds != null)
            {
                bool was = clouds.show;
                list.Add(new Step { name = "clouds", off = () => clouds.show = false, on = () => clouds.show = was });
                // Issue #58: the clouds part by part ("clouds off" also takes the rain, the shadows and the reflection away)
                void Cloud(string step, Action off, Action on) => list.Add(new Step { name = "clouds" + step, off = off, on = on });
                Cloud("Draw", () => clouds.sweepNoDraw = true, () => clouds.sweepNoDraw = false);
                Cloud("Shadow", () => clouds.sweepNoShadow = true, () => clouds.sweepNoShadow = false);
                Cloud("Reflect", () => clouds.sweepNoReflect = true, () => clouds.sweepNoReflect = false);
                Cloud("LightSimple", () => clouds.sweepLightSimple = true, () => clouds.sweepLightSimple = false);
                int le = clouds.lightEvery;
                Cloud("Light4", () => clouds.lightEvery = 4, () => clouds.lightEvery = le);
                float nl = clouds.nearLight, fl = clouds.farLight;
                Cloud("NearLight", () => { clouds.nearLight = 1f; clouds.farLight = 1f; }, () => { clouds.nearLight = nl; clouds.farLight = fl; });
                // 2a turned off (the detailed steps to 9 km, three of them): the Δ is what it saves, negative
                int ns = clouds.nearSteps;
                Cloud("Near2a", () => { clouds.nearLight = 9000f; clouds.nearSteps = 3; }, () => { clouds.nearLight = nl; clouds.nearSteps = ns; });
                // step 3 turned off: the Δ is what it saves, negative
                // the thin-cloud step turned off: the Δ is what it saves, negative
                float ts = clouds.thinStep;
                Cloud("Thin", () => clouds.thinStep = 1f, () => clouds.thinStep = ts);
                // the march cut at 15 / 25 km: the Δ is what the clouds past there cost; erosion back to 8 km: what 5 saves
                Cloud("Past15", () => clouds.sweepMaxT = 15000f, () => clouds.sweepMaxT = 0f);
                Cloud("Past25", () => clouds.sweepMaxT = 25000f, () => clouds.sweepMaxT = 0f);
                Cloud("Erosion8", () => clouds.erosionFade = 8000f, () => clouds.erosionFade = 5000f);
                Cloud("Pano", () => clouds.panorama = false, () => clouds.panorama = true);   // the far clouds marched every frame: what the panorama saves
                Cloud("Live", () => clouds.cloudsLive = true, () => clouds.cloudsLive = false);   // alive, maps rebuilt all the time: what static saves
                bool te = clouds.thinEmptyOnly;
                Cloud("ThinAll", () => clouds.thinEmptyOnly = false, () => clouds.thinEmptyOnly = te);   // in all thin cloud: more saved
                Cloud("DeepSkip", () => clouds.erosionDeepSkip = false, () => clouds.erosionDeepSkip = true);
                float stf = clouds.smallTowerFade, bf = clouds.billowFade;
                Cloud("Small", () => { clouds.smallTowerFade = 1f; clouds.billowFade = 1f; }, () => { clouds.smallTowerFade = stf; clouds.billowFade = bf; });
                float ef = clouds.erosionFade;
                Cloud("Erosion", () => clouds.erosionFade = 1f, () => clouds.erosionFade = ef);
                float fd = clouds.farDistance;
                Cloud("Far", () => clouds.farDistance = clouds.maxDistance, () => clouds.farDistance = fd);
                float st = 0f, an = 0f;
                Cloud("Storms", () => { st = clouds.look.storms; an = clouds.look.anvils; clouds.look.storms = 0f; clouds.look.anvils = 0f; },
                                () => { clouds.look.storms = st; clouds.look.anvils = an; });
                Cloud("Anvils", () => { an = clouds.look.anvils; clouds.look.anvils = 0f; }, () => clouds.look.anvils = an);
                Cloud("Quarter", () => clouds.marchDivisor = 4, () => clouds.marchDivisor = 2);
            }

            var ice = FindFirstObjectByType<SailingGame.World.IceRenderer>();
            if (ice != null && SailingGame.World.IceField.Instance != null && SailingGame.World.IceField.Instance.On)
            {
                list.Add(new Step { name = "ice", off = () => ice.Sweep(false, false), on = () => ice.Sweep(true, true) });
                list.Add(new Step { name = "iceSlush", off = () => ice.Sweep(true, false), on = () => ice.Sweep(true, true) });
            }

            var rain = RainEffect.Instance;
            if (rain != null && rain.On)
                list.Add(new Step { name = "rain", off = () => rain.show = false, on = () => rain.show = true });

            if (WetSurfaces.Frosted)
                list.Add(new Step { name = "shipFrost", off = () => WetSurfaces.SweepNoFrost = true, on = () => WetSurfaces.SweepNoFrost = false });

            var fog = FogEffect.Instance;
            if (fog != null && fog.On)
                list.Add(new Step { name = "seaFog", off = () => fog.show = false, on = () => fog.show = true });

            var camData = Camera.main != null ? Camera.main.GetUniversalAdditionalCameraData() : null;
            if (camData != null)
            {
                bool was = camData.renderPostProcessing;
                list.Add(new Step { name = "post", off = () => camData.renderPostProcessing = false, on = () => camData.renderPostProcessing = was });
            }

            var lights = new List<(Light l, LightShadows s)>();
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional && l.shadows != LightShadows.None) lights.Add((l, l.shadows));
            if (lights.Count > 0)
                list.Add(new Step
                {
                    name = "sunShadows",
                    off = () => { foreach (var x in lights) x.l.shadows = LightShadows.None; },
                    on = () => { foreach (var x in lights) x.l.shadows = x.s; },
                });

            // PLAN_Perf step 3: the sun's shadows in 2 cascades instead of 3 (the near one to 75 m), and at 2048
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                int wasCount = urp.shadowCascadeCount;
                float wasSplit2 = urp.cascade2Split;
                int wasRes = urp.mainLightShadowmapResolution;
                list.Add(new Step
                {
                    name = "cascades2",
                    off = () => { urp.shadowCascadeCount = 2; urp.cascade2Split = 0.25f; },
                    on = () => { urp.shadowCascadeCount = wasCount; urp.cascade2Split = wasSplit2; },
                });
                list.Add(new Step
                {
                    name = "shadowRes2048",
                    off = () => urp.mainLightShadowmapResolution = 2048,
                    on = () => urp.mainLightShadowmapResolution = wasRes,
                });
            }

            // PLAN_Perf step 5: SSAO (a renderer feature: needs its own depth-normals pass of the whole scene) off, at half
            // resolution, and MSAA 2× instead of 4× — read through reflection, a diagnostic only
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urpA)
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                var dataList = urpA.GetType().GetField("m_RendererDataList", flags)?.GetValue(urpA) as ScriptableRendererData[];
                ScriptableRendererFeature ssao = null;
                if (dataList != null)
                    foreach (var d in dataList)
                        if (d != null) foreach (var f in d.rendererFeatures) if (f != null && f.GetType().Name.Contains("AmbientOcclusion")) ssao = f;
                if (ssao != null && ssao.isActive)
                {
                    list.Add(new Step { name = "ssao", off = () => ssao.SetActive(false), on = () => ssao.SetActive(true) });
                    var settings = ssao.GetType().GetField("m_Settings", flags)?.GetValue(ssao);
                    var down = settings?.GetType().GetField("Downsample", flags);
                    if (down != null)
                    {
                        bool wasDown = (bool)down.GetValue(settings);
                        list.Add(new Step { name = "ssaoHalf", off = () => down.SetValue(settings, true), on = () => down.SetValue(settings, wasDown) });
                    }
                    // normals rebuilt from the depth instead of a depth-normals pass of the whole scene
                    var src = settings?.GetType().GetField("Source", flags);
                    if (src != null)
                    {
                        object wasSrc = src.GetValue(settings);
                        object depthOnly = System.Enum.ToObject(src.FieldType, 0);
                        list.Add(new Step { name = "ssaoFromDepth", off = () => { src.SetValue(settings, depthOnly); ssao.Create(); }, on = () => { src.SetValue(settings, wasSrc); ssao.Create(); } });
                        var after = settings.GetType().GetField("AfterOpaque", flags);
                        if (after != null)
                        {
                            bool wasAfter = (bool)after.GetValue(settings);
                            list.Add(new Step
                            {
                                name = "ssaoAfterOpaque",
                                off = () => { src.SetValue(settings, depthOnly); after.SetValue(settings, true); ssao.Create(); },
                                on = () => { src.SetValue(settings, wasSrc); after.SetValue(settings, wasAfter); ssao.Create(); },
                            });
                        }
                    }
                }
                int wasMsaa = urpA.msaaSampleCount;
                if (wasMsaa > 2)
                    list.Add(new Step { name = "msaa2", off = () => urpA.msaaSampleCount = 2, on = () => urpA.msaaSampleCount = wasMsaa });
                // the camera's HDR colour buffer the other way: 32 bits (R11G11B10) against 64 (RGBA16F)
                var wasHdr = urpA.hdrColorBufferPrecision;
                var otherHdr = wasHdr == HDRColorBufferPrecision._64Bits ? HDRColorBufferPrecision._32Bits : HDRColorBufferPrecision._64Bits;
                list.Add(new Step { name = otherHdr == HDRColorBufferPrecision._32Bits ? "hdr32" : "hdr64", off = () => urpA.hdrColorBufferPrecision = otherHdr, on = () => urpA.hdrColorBufferPrecision = wasHdr });
            }

            // the sun's soft shadows at Medium instead of the pipeline's High (fewer taps in every lit pixel)
            var sunData = new List<UniversalAdditionalLightData>();
            foreach (var x in lights)
            {
                var ad = x.l.GetComponent<UniversalAdditionalLightData>();
                if (ad != null) sunData.Add(ad);
            }
            if (sunData.Count > 0)
            {
                var wasQ = new SoftShadowQuality[sunData.Count];
                list.Add(new Step
                {
                    name = "softMedium",
                    off = () => { for (int i = 0; i < sunData.Count; i++) { wasQ[i] = sunData[i].softShadowQuality; sunData[i].softShadowQuality = SoftShadowQuality.Medium; } },
                    on = () => { for (int i = 0; i < sunData.Count; i++) sunData[i].softShadowQuality = wasQ[i]; },
                });
            }

            // Sails: their own renderers (Sail_* under each ShipSails)
            var sails = new List<Renderer>();
            foreach (var s in FindObjectsByType<ShipSails>(FindObjectsSortMode.None))
                foreach (var r in s.GetComponentsInChildren<Renderer>())
                    if (r.gameObject.name.StartsWith("Sail_", StringComparison.Ordinal)) sails.Add(r);
            AddRenderers(list, "sails", sails);

            list.Add(new Step { name = "guns", off = () => CannonInstancer.SweepHidden = true, on = () => CannonInstancer.SweepHidden = false });
            list.Add(new Step { name = "hullMarks", off = () => HitEffects.SweepHidden = true, on = () => HitEffects.SweepHidden = false });

            // Fires (flames, their smoke, embers, burn marks) and the guns' smoke: what grows as a battle goes on
            var fires = new List<Renderer>();
            foreach (var f in FindObjectsByType<ShipFire>(FindObjectsSortMode.None))
                foreach (var r in f.GetComponentsInChildren<Renderer>())
                    if (r.gameObject.name.StartsWith("Fire ", StringComparison.Ordinal) || r.gameObject.name == "Burn Mark") fires.Add(r);
            AddRenderers(list, "fires", fires);
            if (GunSmoke.Instance != null)
                AddRenderers(list, "gunSmoke", new List<Renderer>(GunSmoke.Instance.GetComponentsInChildren<Renderer>()));

            // The islands (2026-12-10: the 4097 heightmap, M19.17, and the flora — their share was not measured)
            var terrain = FindFirstObjectByType<Terrain>();
            if (terrain != null)
            {
                list.Add(new Step { name = "terrain", off = () => terrain.drawHeightmap = false, on = () => terrain.drawHeightmap = true });
                bool inst = terrain.drawInstanced;
                if (inst) list.Add(new Step { name = "terrainClassic", off = () => terrain.drawInstanced = false, on = () => terrain.drawInstanced = true });
                var sc = terrain.shadowCastingMode;
                list.Add(new Step { name = "terrainShadows", off = () => terrain.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, on = () => terrain.shadowCastingMode = sc });
                // M19.24 (2026-12-10): the terrain shader's new parts, each behind a branch on its material value
                var tm = terrain.materialTemplate;
                void Prop(string step, string prop, Vector4 offValue)
                {
                    if (tm == null || !tm.HasProperty(prop)) return;
                    Vector4 was = tm.GetVector(prop);
                    list.Add(new Step { name = step, off = () => tm.SetVector(prop, offValue), on = () => tm.SetVector(prop, was) });
                }
                if (tm != null && tm.HasProperty("_Parallax")) { var pw = tm.GetVector("_Parallax"); Prop("terrainParallax", "_Parallax", new Vector4(0f, 0f, pw.z, pw.w)); }
                Prop("terrainForeignRock", "_Foreign", Vector4.zero);
                Prop("terrainCanopyShade", "_CanopyShade", new Vector4(0f, 0f, 0f, 1e6f));
                Prop("terrainEco", "_Eco", Vector4.zero);   // M19.29: off = no dry / wet tint of the ground
                Prop("terrainFarCut", "_FarCut", Vector4.zero);   // off = all layers and projections at every distance
                // M19.26: off = the sea floor drawn everywhere, also where the sea hides it
                Vector4 cut = Shader.GetGlobalVector("_SeabedCut");
                if (cut.x > 0f)
                    list.Add(new Step { name = "terrainSeabedCut", off = () => Shader.SetGlobalVector("_SeabedCut", new Vector4(cut.x, cut.y, 0f, 0f)), on = () => Shader.SetGlobalVector("_SeabedCut", cut) });
            }
            list.Add(new Step { name = "flora", off = () => SailingGame.World.IslandFlora.SweepHidden = true, on = () => SailingGame.World.IslandFlora.SweepHidden = false });
            list.Add(new Step { name = "floraImpostors", off = () => SailingGame.World.IslandFlora.SweepImpostorsHidden = true, on = () => SailingGame.World.IslandFlora.SweepImpostorsHidden = false });
            list.Add(new Step { name = "floraShadows", off = () => SailingGame.World.IslandFlora.SweepNoShadows = true, on = () => SailingGame.World.IslandFlora.SweepNoShadows = false });

            // The ships themselves: every other renderer under a hull (hull, decks, rigging, props)
            var hulls = new List<Renderer>();
            foreach (var h in FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
                foreach (var r in h.GetComponentsInChildren<Renderer>())
                    if (!sails.Contains(r) && !fires.Contains(r) && !(r is ParticleSystemRenderer)) hulls.Add(r);
            AddRenderers(list, "shipModels", hulls);

            var ocean = new List<Renderer>();
            foreach (var o in FindObjectsByType<OceanSurface>(FindObjectsSortMode.None))
                ocean.AddRange(o.GetComponents<Renderer>()); // its pieces follow its renderer (OceanSurface.SyncPieces)
            AddRenderers(list, "ocean", ocean);
            // M8.5: off = every pixel of the sea takes the foam noises, the wake's taps and the shadow's taps again
            list.Add(new Step { name = "oceanSkips", off = () => Shader.SetGlobalFloat("_OceanNoSkip", 1f), on = () => Shader.SetGlobalFloat("_OceanNoSkip", 0f) });
            // The islands in the sea's mirror (Ocean.shader: up to 26 steps of a ray per pixel), PLAN_Perf step 4
            var mirrorMats = new List<Material>();
            foreach (var r in ocean)
                foreach (var m in r.sharedMaterials)
                    if (m != null && m.HasProperty("_MirrorSteps")) mirrorMats.Add(m);
            if (mirrorMats.Count > 0)
            {
                var was = new float[mirrorMats.Count];
                list.Add(new Step
                {
                    name = "oceanMirror",
                    off = () => { for (int i = 0; i < mirrorMats.Count; i++) { was[i] = mirrorMats[i].GetFloat("_MirrorSteps"); mirrorMats[i].SetFloat("_MirrorSteps", 0f); } },
                    on = () => { for (int i = 0; i < mirrorMats.Count; i++) mirrorMats[i].SetFloat("_MirrorSteps", was[i]); },
                });
            }

            var particles = new List<Renderer>();
            foreach (var r in FindObjectsByType<ParticleSystemRenderer>(FindObjectsSortMode.None))
                if (!fires.Contains(r) && (GunSmoke.Instance == null || !r.transform.IsChildOf(GunSmoke.Instance.transform))) particles.Add(r);
            AddRenderers(list, "particles", particles);
            return list;
        }

        void AddRenderers(List<Step> list, string name, List<Renderer> renderers)
        {
            if (renderers.Count == 0) return;
            list.Add(new Step
            {
                name = $"{name}({renderers.Count})",
                off = () =>
                {
                    turnedOff.Clear();
                    foreach (var r in renderers)
                        if (r != null && r.enabled) { r.enabled = false; turnedOff.Add(r); }
                },
                on = () =>
                {
                    foreach (var r in turnedOff) if (r != null) r.enabled = true;
                    turnedOff.Clear();
                },
            });
        }
    }
}
