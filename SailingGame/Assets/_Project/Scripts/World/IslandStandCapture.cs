using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SailingGame.CameraControl;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.Weather;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.World
{
    /// <summary>
    /// The stand for the islands far off (#358; Tools/IslandStand/stand.py starts it and lays the pictures out). -captureIslands -voyageSeed n
    /// -voyageAt i -islandStand "bearing km km …": the ship stays by the island, only the camera goes off along the bearing. For each
    /// distance: the land whole (full), its model (model), and what the game shows there itself (game: a model or a silhouette). Then it waits:
    /// a file "again" by the pictures starts another round. Its lines: "km 10 20", "material _Name x y z w", "global _Name x y z w", "time Dawn", "quit".
    /// </summary>
    public static class IslandStandCapture
    {
        const float Eye = 45f, Fov = 40f;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static bool Wanted => Array.IndexOf(Environment.GetCommandLineArgs(), "-islandStand") >= 0;

        internal static IEnumerator Run(IslandPassport isle, string arg, string dir)
        {
            Directory.CreateDirectory(dir);
            string again = Path.Combine(dir, "again"), done = Path.Combine(dir, "done");
            File.Delete(again);
            var n = Array.ConvertAll(arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), v => float.Parse(v, Inv));
            float bearing = n[0];
            var ways = new List<float>(n).GetRange(1, n.Length - 1);
            var map = IslandMap.Instance;
            var cam = Camera.main;
            foreach (var b in UnityEngine.Object.FindObjectsByType<ShipCamera>(FindObjectsSortMode.None)) b.enabled = false;
            Bare();
            var woods = new Vector2(IslandFlora.WoodsFrom, IslandFlora.WoodsFull);   // the game's own
            FarIslands.SeeFar = 70000f;
            IslandMap.MeshErrorTry = 0.1f;   // 1 px
            map.ApplyPixelError();
            var weather = WeatherSystem.Instance;
            var sel = weather.Selection;
            sel.time = IslandViewCapture.Find(weather.database.times, "Day") ?? sel.time;
            sel.state = IslandViewCapture.Find(weather.database.states, "Light") ?? sel.state;
            sel.cloudiness = IslandViewCapture.Find(weather.database.cloudiness, "Clear") ?? sel.cloudiness;
            weather.Apply(sel, weather.Seed);
            weather.TuneClouds(weather.Snapshot.clouds);
            for (float until = Time.realtimeSinceStartup + 12f; Time.realtimeSinceStartup < until;) yield return null;   // the rocks, the woods, the clouds

            var along = Quaternion.Euler(0f, bearing, 0f) * Vector3.forward;
            Vector3 Place(float km) => new Vector3(isle.x, 0f, isle.z) + along * (isle.radius + km * 1000f);
            while (true)
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                File.Delete(done);
                // the island's own land first, without its model: after the last round's windows the model lay over it
                yield return Far(map, null, false);
                yield return new WaitForSecondsRealtime(1f);
                foreach (float km in ways)
                {
                    Land(map, true);
                    (IslandFlora.WoodsFrom, IslandFlora.WoodsFull, FarBranches.SweepHidden) = (1e6f, 9e5f, true);
                    yield return Shot(km, "full");
                    (IslandFlora.WoodsFrom, IslandFlora.WoodsFull, FarBranches.SweepHidden) = (woods.x, woods.y, true);
                }
                yield return Far(map, null, true);
                foreach (float km in ways)
                {
                    Land(map, false);
                    FarIslands.SweepOver = true;
                    yield return Shot(km, "model");
                    FarIslands.SweepOver = false;
                }
                foreach (float km in ways)
                {
                    var at = Place(km);
                    // the window reaches the island: its own land is there
                    bool near = map.settings.mapSize * map.settings.worldScale * 0.5f > km * 1000f;
                    Land(map, near);
                    yield return Far(map, near ? (Vector3?)null : at, false);
                    yield return Shot(km, "game");
                }
                Land(map, true);
                File.WriteAllText(done, t.Elapsed.TotalSeconds.ToString("F0", Inv));
                Debug.Log($"[Stand] a round in {t.Elapsed.TotalSeconds:F0} s");

                for (float until = Time.realtimeSinceStartup + 1200f; !File.Exists(again);)
                {
                    if (Time.realtimeSinceStartup > until) { Application.Quit(); yield break; }   // forgotten
                    yield return new WaitForSecondsRealtime(0.3f);
                }
                yield return new WaitForSecondsRealtime(0.2f);   // it is written whole
                var lines = File.ReadAllLines(again);
                File.Delete(again);
                foreach (string line in lines)
                {
                    var f = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (f.Length == 0) continue;
                    if (f[0] == "quit") { Application.Quit(); yield break; }
                    float N(int k) => f.Length > k ? float.Parse(f[k], Inv) : 0f;
                    if (f[0] == "km") { ways.Clear(); for (int k = 1; k < f.Length; k++) ways.Add(N(k)); }
                    else if (f[0] == "material") FarIslands.Tune(f[1], new Vector4(N(2), N(3), N(4), N(5)));
                    else if (f[0] == "branches") (FarBranches.Wide, FarBranches.Thick, FarBranches.Most, FarBranches.Edge) = (N(1), N(2), Mathf.Max(N(3), 1f), N(4));
                    else if (f[0] == "time")   // of Data/Weather/Times
                    {
                        sel.time = IslandViewCapture.Find(weather.database.times, f[1]) ?? sel.time;
                        weather.Apply(sel, weather.Seed);
                        weather.TuneClouds(weather.Snapshot.clouds);
                        yield return new WaitForSecondsRealtime(4f);
                    }
                    else if (f[0] == "measure") yield return Measure();
                    else if (f[0] == "global") Shader.SetGlobalVector(f[1], new Vector4(N(2), N(3), N(4), N(5)));
                    else Debug.LogWarning("[Stand] not known: " + line);
                }
            }

            // #379: the bare land four ways from each distance, by the player's own mesh error; twice, by turns
            IEnumerator Measure()
            {
                float keep = IslandMap.MeshErrorTry;
                int sync = QualitySettings.vSyncCount;
                QualitySettings.vSyncCount = 0;
                IslandMap.MeshErrorTry = 0f;
                map.ApplyPixelError();
                yield return Far(map, null, true);
                foreach (float km in ways)
                {
                    var sum = new Dictionary<string, (double gpu, double cpu, int n)>();
                    int tris = 0, patches = 0;
                    for (int round = 0; round < 2; round++)
                        foreach (string kind in new[] { "none", "cells", "model" })
                        {
                            FarIslands.SweepNoModels = kind != "model";
                            FarIslands.SweepOver = kind == "model";
                            yield return null;
                            Land(map, false);
                            if (kind == "cells") map.Land.Drawn = true;
                            var world = Place(km);
                            cam.fieldOfView = Fov;
                            cam.transform.SetPositionAndRotation(new Vector3((float)(world.x - map.Map.noiseX) + map.Offset.x, Eye, (float)(world.z - map.Map.noiseZ) + map.Offset.z), Quaternion.Euler(0f, bearing + 180f, 0f));
                            yield return new WaitForSecondsRealtime(1.5f);   // the frames before are still in the queue
                            var last = new FrameTiming[1];
                            (double gpu, double cpu, int n) = (0, 0, 0);
                            for (float until = Time.realtimeSinceStartup + 2.5f; Time.realtimeSinceStartup < until;)
                            {
                                FrameTimingManager.CaptureFrameTimings();
                                if (FrameTimingManager.GetLatestTimings(1, last) > 0 && last[0].gpuFrameTime > 0.0)
                                    { gpu += last[0].gpuFrameTime; cpu += last[0].cpuMainThreadFrameTime + last[0].cpuRenderThreadFrameTime; n++; }
                                yield return null;
                            }
                            sum.TryGetValue(kind, out var was);
                            sum[kind] = (was.gpu + gpu, was.cpu + cpu, was.n + n);
                            if (kind == "cells" && LandCells.Instance != null) (tris, patches) = (LandCells.Instance.Triangles, LandCells.Instance.Drawn);
                        }
                    string line = "";
                    foreach (var e in sum) line += FormattableString.Invariant($"; {e.Key} gpu {e.Value.gpu / Math.Max(1, e.Value.n):F2} cpu {e.Value.cpu / Math.Max(1, e.Value.n):F2} ms ({e.Value.n})");
                    Debug.Log(FormattableString.Invariant($"[Stand] {km} km: cells {patches} patches, {tris / 1000}k triangles{line}"));
                }
                (FarIslands.SweepNoModels, FarIslands.SweepOver, IslandMap.MeshErrorTry, QualitySettings.vSyncCount) = (false, false, keep, sync);
                map.ApplyPixelError();
                Land(map, true);
                File.WriteAllText(done, "measured");
            }

            IEnumerator Shot(float km, string kind)
            {
                var world = Place(km);
                var here = new Vector3((float)(world.x - map.Map.noiseX) + map.Offset.x, Eye, (float)(world.z - map.Map.noiseZ) + map.Offset.z);
                var look = Quaternion.Euler(0f, bearing + 180f, 0f);
                cam.fieldOfView = Fov;
                cam.transform.SetPositionAndRotation(here, look);
                FarIslands.Jump();
                yield return null;
                // the horizon for the new place, the old models' going, the coarse grounds' turning fine
                for (float from = Time.realtimeSinceStartup; Time.realtimeSinceStartup < from + 1.2f || !FarIslands.Settled && Time.realtimeSinceStartup < from + 15f;)
                {
                    cam.transform.SetPositionAndRotation(here, look);
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                var shot = ScreenCapture.CaptureScreenshotAsTexture();
                File.WriteAllBytes(Path.Combine(dir, FormattableString.Invariant($"{km:00}_{kind}.png")), shot.EncodeToPNG());
                UnityEngine.Object.Destroy(shot);
            }
        }

        static void Land(IslandMap map, bool drawn)
        {
            map.Land.Drawn = drawn;
            IslandFlora.SweepHidden = RockSkin.Hidden = !drawn;
        }

        /// <param name="at">as with a window round this place of the world; null: with the one that is there</param>
        static IEnumerator Far(IslandMap map, Vector3? at, bool all)
        {
            FarLand.All = all;
            FarIslands.MeltFor = 0.01f;
            var next = map.FarFrom(at);
            if (next == null) { Debug.LogWarning("[Stand] no far islands"); yield break; }
            for (var e = next.Bring(); e.MoveNext();) yield return null;
            next.Show(FarIslands.MeltFor);
            FarIslands.NoMelt();
        }

        /// <summary>The frame without the panels, the marks and the ship.</summary>
        static void Bare()
        {
            foreach (var d in UnityEngine.Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None))
                if (d.rootVisualElement != null) d.rootVisualElement.style.display = DisplayStyle.None;
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var m in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (m.GetType().Assembly == typeof(IslandStandCapture).Assembly && m.GetType().GetMethod("OnGUI", any) != null && !(m is IslandViewCapture) || m.GetType().DeclaringType == typeof(GuiPainter)) m.enabled = false;
            foreach (var body in UnityEngine.Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
                foreach (var r in body.GetComponentsInChildren<Renderer>()) r.enabled = false;
        }
    }
}
