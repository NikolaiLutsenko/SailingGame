using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using SailingGame.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Core
{
    /// <summary>
    /// #336. -capturePerf -terrainBench (with -slotFile; IslandViewCapture finds the island): what the islands' land costs,
    /// the plants away. First the same flight with whole parts of it gone, then its features one by one from points of that way.
    /// -terrainOnly flight|parts: one of the two; baked: what is left of the baked land, part by part; total: the flight with the land and without it. Numbers in perf.log, frames in Screenshots/terrain/&lt;tag&gt;.
    /// </summary>
    public partial class PerfSweep
    {
        const float FlightSpeed = 200f, FlightHeight = 50f, FlightPitch = 10f;
        /// <summary>Along the way, m from the shore: before it −, over the land +.</summary>
        static readonly float[] WayMarks = { -2000f, -1500f, -1000f, -500f, 0f, 300f, 600f };
        static readonly float[] WayStops = { -300f, 0f, 200f };

        static readonly int CutId = Shader.PropertyToID("_TerrainCut"), LitCutId = Shader.PropertyToID("_TerrainLitCut"),
            FlatCutId = Shader.PropertyToID("_TerrainFlatCut"), OffId = Shader.PropertyToID("_TerrainOff");

        public IEnumerator TerrainBench(Terrain land, Vector3 shore, Vector3 centre, string tag)
        {
            var cam = FindFirstObjectByType<CameraControl.ShipCamera>();
            if (cam == null) { Debug.Log("[Perf] terrain bench: no camera"); yield break; }
            string only = ArgList("-terrainOnly", "all")[0];
            string shots = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "terrain", tag));
            Directory.CreateDirectory(shots);

            Vector3 inland = Vector3.ProjectOnPlane(centre - shore, Vector3.up).normalized;
            float sea = 0f;
            var surface = FindFirstObjectByType<Ocean.OceanSurface>();
            if (surface != null) sea = surface.transform.position.y;
            var way = Heights(land, shore, inland, sea);
            var look = Quaternion.LookRotation(inland, Vector3.up) * Quaternion.Euler(FlightPitch, 0f, 0f);
            float at = WayMarks[0];
            CameraControl.CameraPose Pose()
            {
                Vector3 p = shore + inland * at;
                float k = Mathf.Clamp(at - WayMarks[0], 0f, way.Length - 2);
                p.y = Mathf.Lerp(way[(int)k], way[(int)k + 1], k - (int)k);
                return new CameraControl.CameraPose(p, look, 60f);
            }

            IslandFlora.SweepBareLand = true;
            var clouds = Weather.WeatherClouds.Instance;
            if (clouds != null) clouds.probeFreeze = true;
            GameTime.Hold(land);   // not this: the sweep holds and releases by itself
            live = true;
            int sync = QualitySettings.vSyncCount, rate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            cam.Director = _ => Pose();
            liveEnd = Time.realtimeSinceStartup + 8f;
            yield return Wait(8f);   // the sky and the textures settle
            var w = Weather.WeatherSystem.Instance;
            monitor.Note(FormattableString.Invariant($"=== terrain bench {tag}: {SystemInfo.graphicsDeviceType}, {Screen.width}x{Screen.height}, preset aa {QualitySettings.antiAliasing}, pixel error {land.heightmapPixelError:F0}, trees {GameSettings.TreeDensity}, sun {(w != null ? w.Snapshot.sunElevation : 0f):F0} deg, clouds {(w != null && w.Selection.cloudiness != null ? w.Selection.cloudiness.name : "?")}, shore {shore.x:F0},{shore.z:F0}, inland {inland.x:F2},{inland.z:F2} ==="));

            if (only == "turn")
            {
                yield return Turns(v => at = v, v => look = Quaternion.LookRotation(inland, Vector3.up) * Quaternion.Euler(FlightPitch, v, 0f));
                live = false;
                QualitySettings.vSyncCount = sync;
                Application.targetFrameRate = rate;
                GameTime.Release(land);
                cam.Director = null;
                monitor.Note("=== terrain bench done ===");
                yield break;
            }
            if (only == "sail")   // at a ship's pace, as before and baked
            {
                foreach (float stop in new[] { -1750f, -1000f, -300f, 200f })
                    foreach (bool bake in new[] { false, true })
                    {
                        GroundBake.On = LandShade.On = bake;
                        GroundBake.SeabedEasy = bake ? 7 : 0;
                        liveEnd = Time.realtimeSinceStartup + 10f;
                        at = stop;
                        yield return Wait(bake ? 4f : 1f);
                        int before = GroundBake.Baked, frames = Time.frameCount;
                        monitor.RestartWindow();
                        for (float from = Time.realtimeSinceStartup; Time.realtimeSinceStartup - from < 3f;)
                        {
                            at = stop + (Time.realtimeSinceStartup - from) * 15f;
                            yield return null;
                        }
                        monitor.FlushNow($"sail {(bake ? "baked" : "full")} {stop:F0}");
                        monitor.Note(FormattableString.Invariant($"sail {(bake ? "baked" : "full")} {stop:F0}: {(GroundBake.Baked - before) / (float)(Time.frameCount - frames):F2} pages a frame, in sight {GroundBake.Sight}, coarser {GroundBake.CoarserBy:F2}"));
                    }
                live = false;
                GroundBake.On = LandShade.On = true;
                GroundBake.SeabedEasy = 7;
                QualitySettings.vSyncCount = sync;
                Application.targetFrameRate = rate;
                GameTime.Release(land);
                cam.Director = null;
                monitor.Note("=== terrain bench done ===");
                yield break;
            }
            var whole = Whole(land, sea);
            if (only == "total") GroundBake.SeabedEasy = 0;   // as before #336 but for the step "baked": that is all of it
            if (only == "total") whole.RemoveAll(v => v.name != "noLand" && v.name != "baked" && !v.name.StartsWith("full"));
            if (only == "pace")   // the flight baked at several paces: what the baking itself costs, what the ground without it
            {
                whole.Clear();
                foreach (var (name, pace, soft) in new[] { ("16", 16, true), ("8", 8, true), ("4", 4, true), ("0", 0, true), ("0hard", 0, false) })
                    whole.Add(new Step
                    {
                        name = "baked" + name,
                        off = () => { GroundBake.On = LandShade.On = true; GroundBake.SeabedEasy = 7; GroundBake.PerFrame = pace; GroundBake.HardEdges = !soft; },
                        on = () => { GroundBake.PerFrame = 16; GroundBake.HardEdges = false; }
                    });
            }
            if (only != "parts" && only != "baked")
            {
                foreach (float stop in only == "pace" ? new float[0] : new[] { -1000f, -300f, 200f })
                    foreach (var v in whole)
                    {
                        at = stop;
                        v.off();
                        yield return Wait(v.name == "baked" ? 5f : 0.7f);
                        ScreenCapture.CaptureScreenshot(Path.Combine(shots, $"{stop:F0}_{v.name}.png"));
                        for (int k = 0; k < 3; k++) yield return null;
                        v.on();
                    }
                float length = (WayMarks[WayMarks.Length - 1] - WayMarks[0]) / FlightSpeed + 2f;
                liveEnd = Time.realtimeSinceStartup + whole.Count * length + 5f;
                foreach (var v in whole)
                {
                    at = WayMarks[0];
                    v.off();
                    yield return Wait(v.name == "baked" ? 5f : 2f);   // the first pages
                    monitor.RestartWindow();
                    float start = Time.realtimeSinceStartup;
                    int bakedBefore = GroundBake.Baked, frameBefore = Time.frameCount;
                    for (int mark = 1; mark < WayMarks.Length;)
                    {
                        yield return null;
                        at = Mathf.Min(WayMarks[WayMarks.Length - 1], WayMarks[0] + (Time.realtimeSinceStartup - start) * FlightSpeed);
                        if (at < WayMarks[mark]) continue;
                        monitor.FlushNow($"land {v.name} {WayMarks[mark - 1]:F0}..{WayMarks[mark]:F0}");
                        if (only == "pace")
                            monitor.Note(FormattableString.Invariant($"pace {v.name} {WayMarks[mark - 1]:F0}: {(GroundBake.Baked - bakedBefore) / (float)Mathf.Max(1, Time.frameCount - frameBefore):F1} pages baked a frame, lacking {GroundBake.Lacking}, in sight {GroundBake.Sight}, coarser {GroundBake.CoarserBy:F2}"));
                        bakedBefore = GroundBake.Baked;
                        frameBefore = Time.frameCount;
                        monitor.RestartWindow();
                        mark++;
                    }
                    v.on();
                }
            }
            live = false;
            if (only != "flight" && only != "total" && only != "pace")
            {
                float wasSettle = settle, wasMeasure = measure;
                settle = 0.4f; measure = 1.5f;
                bool baked = only == "baked";   // what is left of the baked land's cost, above the water and under it
                if (baked) { settle = 0.4f; measure = 0.8f; GroundBake.On = LandShade.On = true; }
                foreach (float stop in baked ? new[] { -1750f, -1000f, -300f, 200f } : WayStops)
                {
                    at = stop;
                    yield return Wait(baked ? 4f : 2f);
                    viewTag = $"at{stop:F0} ";
                    steps = baked ? BakedParts(land, sea) : Parts(land);
                    Run();
                    while (Running) yield return null;
                }
                viewTag = "";
                if (baked)
                {
                    // the same frame with the hills' flat shade and with the shadow map's, for the difference
                    foreach (var (stop, pitch) in new[] { (-1000f, 10f), (-300f, 10f), (200f, 10f), (200f, 35f), (-150f, 80f) })
                    {
                        at = stop;
                        look = Quaternion.LookRotation(inland, Vector3.up) * Quaternion.Euler(pitch, 0f, 0f);
                        foreach (var (name, flat, bake) in new[] { ("flat", true, true), ("map", false, true), ("live", false, false) })
                        {
                            LandShade.On = flat;
                            GroundBake.On = bake;
                            yield return Wait(name == "flat" ? 5f : 2f);   // baked anew after "live"
                            ScreenCapture.CaptureScreenshot(Path.Combine(shots, $"{stop:F0}_{pitch:F0}_{name}.png"));
                            for (int k = 0; k < 3; k++) yield return null;
                        }
                    }
                    LandShade.On = GroundBake.On = true;
                }
                settle = wasSettle; measure = wasMeasure;
            }
            QualitySettings.vSyncCount = sync;
            Application.targetFrameRate = rate;
            GameTime.Release(land);
            cam.Director = null;
            monitor.Note("=== terrain bench done ===");
        }

        /// <summary>The view turned half round in half a second, from the sea to the land: the frames' times, and how soon the ground is all there.</summary>
        IEnumerator Turns(Action<float> place, Action<float> yaw)
        {
            GroundBake.On = LandShade.On = true;
            foreach (float stop in new[] { -1000f, -300f, 200f })
            {
                place(stop);
                yaw(180f);
                yield return Wait(4f);
                float start = Time.realtimeSinceStartup, worst = 0f, sum = 0f;
                int n = 0;
                for (float t = 0f; t < 0.5f; t = Time.realtimeSinceStartup - start)
                {
                    yaw(180f * (1f - t / 0.5f));
                    yield return null;
                    worst = Mathf.Max(worst, Time.unscaledDeltaTime); sum += Time.unscaledDeltaTime; n++;
                }
                yaw(0f);
                float doneAt = 0f, turnedAt = Time.realtimeSinceStartup;
                for (int f = 0; f < 60; f++)
                {
                    if (GroundBake.Lacking > 0) doneAt = Time.realtimeSinceStartup;
                    yield return null;
                    worst = Mathf.Max(worst, Time.unscaledDeltaTime); sum += Time.unscaledDeltaTime; n++;
                }
                float turned = sum / n;
                for (float from = Time.realtimeSinceStartup; Time.realtimeSinceStartup - from < 6f;)
                {
                    if (GroundBake.Lacking > 0) doneAt = Time.realtimeSinceStartup;
                    yield return null;
                }
                float still = Time.realtimeSinceStartup;
                int baked = GroundBake.Baked;
                for (int f = 0; f < 60; f++) yield return null;
                still = (Time.realtimeSinceStartup - still) / 60f;
                monitor.Note(FormattableString.Invariant($"turn at {stop:F0}: mean {turned * 1000f:F1} worst {worst * 1000f:F1} ms, still {still * 1000f:F1} ms, all there {Mathf.Max(0f, doneAt - turnedAt):F2} s after the turn; standing: {(GroundBake.Baked - baked) / 60f:F2} pages baked a frame, lacking {GroundBake.Lacking}, in sight {GroundBake.Sight}, coarser {GroundBake.CoarserBy:F2}"));
            }
        }

        static IEnumerator Wait(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        /// <summary>The camera's height at each metre of the way: over the highest ground within 60 m, smoothed.</summary>
        static float[] Heights(Terrain land, Vector3 shore, Vector3 inland, float sea)
        {
            const int Reach = 60;
            int n = (int)(WayMarks[WayMarks.Length - 1] - WayMarks[0]) + 2;
            var ground = new float[n + 4 * Reach];
            for (int i = 0; i < ground.Length; i++)
                ground[i] = Mathf.Max(sea, land.SampleHeight(shore + inland * (WayMarks[0] + i - 2 * Reach)) + land.transform.position.y);
            var top = new float[n + 2 * Reach];
            for (int i = 0; i < top.Length; i++)
                for (int k = 0; k <= 2 * Reach; k++) top[i] = Mathf.Max(k == 0 ? float.MinValue : top[i], ground[i + k]);
            var way = new float[n];
            for (int i = 0; i < n; i++)
            {
                float sum = 0f;
                for (int k = 0; k <= 2 * Reach; k++) sum += top[i + k];
                way[i] = sum / (2 * Reach + 1) + FlightHeight;
            }
            return way;
        }

        /// <summary>#351, -flatLand (with -sweepIsland): the land in one colour, no textures, baking or shadows of its own, so the
        /// ground seen where a plant is left out costs next to nothing. It still hides what is behind it.</summary>
        static bool FlatLandAsked => Array.IndexOf(Environment.GetCommandLineArgs(), "-flatLand") >= 0;

        Action MakeLandFlat()
        {
            var land = Terrain.activeTerrain;
            if (!FlatLandAsked || land == null) return null;
            bool bake = GroundBake.On;
            var cast = land.shadowCastingMode;
            GroundBake.On = false;
            land.shadowCastingMode = ShadowCastingMode.Off;
            Shader.SetGlobalVector(LitCutId, new Vector4(0f, 0f, -1f));
            FlatLand.On = true;
            monitor.Note($"=== flat land: one colour, no baking, casts no shadow (before: {cast}) ===");
            return () =>
            {
                GroundBake.On = bake;
                land.shadowCastingMode = cast;
                Shader.SetGlobalVector(LitCutId, Vector4.zero);
                FlatLand.On = false;
            };
        }

        static List<Step> Whole(Terrain land, float sea)
        {
            // which part is cut from a pass: x × (height − sea) + z under zero is not drawn
            Vector4 above = new Vector4(1f, sea), below = new Vector4(-1f, sea), none = new Vector4(0f, 0f, -1f);
            void Back()
            {
                foreach (int id in new[] { CutId, LitCutId, FlatCutId }) Shader.SetGlobalVector(id, Vector4.zero);
                Shader.SetGlobalFloat(OffId, 0f);
                FlatLand.On = false;
                land.drawHeightmap = true;
            }
            Step Flat(string name, Vector4 lit, Vector4 flat) => new Step
            {
                name = name,
                off = () => { Shader.SetGlobalVector(LitCutId, lit); Shader.SetGlobalVector(FlatCutId, flat); FlatLand.On = true; },
                on = Back,
            };
            var full = new Step { name = "full", off = Back, on = Back };
            return new List<Step>
            {
                full,
                new Step { name = "noLand", off = () => land.drawHeightmap = false, on = Back },
                new Step { name = "noAbove", off = () => Shader.SetGlobalVector(CutId, below), on = Back },
                new Step { name = "noBelow", off = () => Shader.SetGlobalVector(CutId, above), on = Back },
                Flat("flatAbove", below, above),
                Flat("flatBelow", above, below),
                Flat("flatAll", none, Vector4.zero),
                new Step { name = "baked", off = () => { GroundBake.On = LandShade.On = true; GroundBake.SeabedEasy = 7; }, on = () => { GroundBake.On = LandShade.On = false; GroundBake.SeabedEasy = 0; Back(); } },
                new Step { name = "fullAgain", off = Back, on = Back },
            };
        }

        static List<Step> BakedParts(Terrain land, float sea)
        {
            var list = Whole(land, sea);
            list.RemoveAll(v => v.name == "baked" || v.name.StartsWith("full"));
            void Bit(string name, int bits) => list.Add(new Step { name = name, off = () => Shader.SetGlobalFloat(OffId, bits), on = () => Shader.SetGlobalFloat(OffId, 0f) });
            Bit("wallCheck", 1);
            Bit("pagesRead", 2);
            Bit("treeSpots", 128);
            Bit("lightFog", 256);
            Bit("fog", 8);
            list.Add(new Step { name = "needPass", off = () => GroundBake.NoNeed = true, on = () => GroundBake.NoNeed = false });
            // off: the hills in the shadow map again
            list.Add(new Step { name = "flatShade", off = () => LandShade.On = false, on = () => LandShade.On = true });
            foreach (var (name, bits) in new[] { ("bedSlantCut", 6), ("bedSimpleLight", 5), ("bedNoShadow", 3), ("bedAll", 0) })
                list.Add(new Step { name = name, off = () => GroundBake.SeabedEasy = bits, on = () => GroundBake.SeabedEasy = 7 });
            foreach (int level in new[] { 4, 2 })
                list.Add(new Step { name = "aniso" + level, off = () => GroundBake.Aniso = level, on = () => GroundBake.Aniso = 8 });
            var keep = new[] { "land", "prepass", "castShadows", "mesh3xCoarser", "seabedCut", "islandMirror" };
            list.AddRange(Parts(land).FindAll(v => Array.IndexOf(keep, v.name) > 0));   // the land itself is noLand
            // measured once already, under 0.5 ms each (or, as the prepass, a gain): the run stays short
            var known = new[] { "noAbove", "wallCheck", "treeSpots", "fog", "needPass", "prepass", "mesh3xCoarser", "islandMirror", "noBelow", "flatAbove", "flatBelow", "flatAll", "pagesRead", "lightFog", "aniso4", "aniso2", "seabedCut", "castShadows" };
            list.RemoveAll(v => Array.IndexOf(known, v.name) >= 0);
            var m = land.materialTemplate;
            foreach (var pass in new string[0])
                list.Add(new Step { name = pass, off = () => m.SetShaderPassEnabled(pass, false), on = () => m.SetShaderPassEnabled(pass, true) });
            return list;
        }

        static List<Step> Parts(Terrain land)
        {
            var list = new List<Step>();
            void Bit(string name, int bits) => list.Add(new Step { name = name, off = () => Shader.SetGlobalFloat(OffId, bits), on = () => Shader.SetGlobalFloat(OffId, 0f) });
            var m = land.materialTemplate;
            Bit("sideProjections", 1);
            Bit("thirdLayer", 2);
            Bit("tileVariants", 4);
            Bit("farCopy", 8);
            Bit("flattenMips", 2048);
            Bit("parallaxDetail", 32);
            Bit("colourNoises", 64);
            Bit("farCrownsSpots", 128);
            Bit("borderWarp", 1024);
            Bit("lightAll", 256);
            Bit("shaderAllThese", 1 | 2 | 4 | 8 | 32 | 64 | 128 | 256 | 1024 | 2048);
            list.Add(new Step { name = "baked", off = () => GroundBake.On = true, on = () => GroundBake.On = false });
            if (m != null && m.HasProperty("_Foreign"))
            {
                Vector4 was = m.GetVector("_Foreign");
                list.Add(new Step { name = "foreignRock", off = () => m.SetVector("_Foreign", Vector4.zero), on = () => m.SetVector("_Foreign", was) });
            }
            list.Add(new Step { name = "land", off = () => land.drawHeightmap = false, on = () => land.drawHeightmap = true });
            list.Add(new Step { name = "prepass", off = () => TerrainPrepass.On = false, on = () => TerrainPrepass.On = true });
            var cast = land.shadowCastingMode;
            list.Add(new Step { name = "castShadows", off = () => land.shadowCastingMode = ShadowCastingMode.Off, on = () => land.shadowCastingMode = cast });
            float error = land.heightmapPixelError;
            list.Add(new Step { name = "mesh3xCoarser", off = () => land.heightmapPixelError = error * 3f, on = () => land.heightmapPixelError = error });
            Vector4 seabed = Shader.GetGlobalVector("_SeabedCut");
            list.Add(new Step { name = "seabedCut", off = () => Shader.SetGlobalVector("_SeabedCut", new Vector4(seabed.x, seabed.y, 0f, 0f)), on = () => Shader.SetGlobalVector("_SeabedCut", seabed) });
            list.Add(new Step { name = "islandMirror", off = () => GameSettings.ApplyIslandMirror(0), on = () => GameSettings.ApplyIslandMirror(GameSettings.IslandMirror) });
            // the other way round: with the step the stones and cliffs are drawn
            list.Add(new Step { name = "rocksShown", off = () => IslandFlora.SweepRocks = true, on = () => IslandFlora.SweepRocks = false });
            return list;
        }

        /// <summary>Draws the terrain's "TerrainFlat" pass: the land in one colour.</summary>
        static class FlatLand
        {
            public static bool On;
            static Pass pass;

            [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
            static void Init()
            {
                if (pass != null || Array.IndexOf(Environment.GetCommandLineArgs(), "-terrainBench") < 0 && !FlatLandAsked) return;
                pass = new Pass();
                RenderPipelineManager.beginCameraRendering += (_, cam) =>
                {
                    if (!On || cam != Camera.main) return;
                    cam.GetUniversalAdditionalCameraData()?.scriptableRenderer?.EnqueuePass(pass);
                };
            }

            sealed class Pass : ScriptableRenderPass
            {
                static readonly ShaderTagId Tag = new ShaderTagId("TerrainFlat");
                class PassData { public RendererListHandle list; }

                public Pass() => renderPassEvent = RenderPassEvent.BeforeRenderingOpaques + 1;   // after TerrainPrepass

                public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
                {
                    var resources = frameData.Get<UniversalResourceData>();
                    var rendering = frameData.Get<UniversalRenderingData>();
                    var draw = RenderingUtils.CreateDrawingSettings(Tag, rendering, frameData.Get<UniversalCameraData>(), frameData.Get<UniversalLightData>(), SortingCriteria.CommonOpaque);
                    using var builder = renderGraph.AddRasterRenderPass<PassData>("Terrain flat", out var d);
                    d.list = renderGraph.CreateRendererList(new RendererListParams(rendering.cullResults, draw, new FilteringSettings(RenderQueueRange.opaque)));
                    builder.UseRendererList(d.list);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                    builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                    builder.SetRenderFunc((PassData p, RasterGraphContext ctx) => ctx.cmd.DrawRendererList(p.list));
                }
            }
        }
    }
}
