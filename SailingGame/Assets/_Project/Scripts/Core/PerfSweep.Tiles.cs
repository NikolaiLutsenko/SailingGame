using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SailingGame.MapGen;
using SailingGame.World;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace SailingGame.Core
{
    /// <summary>
    /// #353, a trial. -captureIslands -voyageSeed 1 -voyageAt big|group -tileBench -flatLand: the land of the square cut into
    /// tiles of 513² and 257², sailed past at the fastest a ship goes at 4×; tiles come ahead band by band and go behind,
    /// others are written again to keep the worst pace. All land in one colour (FlatLand): only the meshes and the processor's
    /// work differ. Lines "[Tiles]" in Player.log and perf.log.
    /// </summary>
    public partial class PerfSweep
    {
        const float TileSpeed = 84f, TileFlight = 20f, TileRange = 3000f, TileDeep = -60f, TileEye = 22f;
        /// <summary>Tiles of 513² a second, sailing across them at 4× (#347); of 257² four times as many.</summary>
        const float TilePace = 0.74f;
        const int TileRows = 32;

        sealed class Tile { public Terrain terrain; public Vector2 middle; public int x, z; public bool deep, shown, asked; }

        void Tell(string line)
        {
            line = "[Tiles] " + line;
            Debug.Log(line);
            monitor.Note(line);
        }

        public IEnumerator TileBench(Terrain land, MapData map, bool group)
        {
            var cam = FindFirstObjectByType<CameraControl.ShipCamera>();
            if (cam == null || land == null || map == null) { Tell("no camera or land"); yield break; }
            var source = land.terrainData;
            int whole = source.heightmapResolution;
            var heights = source.GetHeights(0, 0, whole, whole);
            float sample = source.size.x / (whole - 1), spanY = source.size.y, baseY = land.transform.position.y;
            Vector3 corner = land.transform.position;

            if (!Route(map, group, out Vector2 from, out Vector2 way, out float side, out float score)) { Tell("no way over the water"); yield break; }
            var look = Quaternion.Euler(2f, Mathf.Atan2(way.x, way.y) * Mathf.Rad2Deg + side * 40f, 0f);
            float gone = 0f;
            Vector2 At() => from + way * gone;
            cam.Director = _ => new CameraControl.CameraPose(new Vector3(At().x, TileEye, At().y), look, 60f);

            IslandFlora.SweepBareLand = true;
            var clouds = Weather.WeatherClouds.Instance;
            if (clouds != null) clouds.probeFreeze = true;
            int sync = QualitySettings.vSyncCount, rate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            GameTime.Hold(land);
            live = true;
            liveEnd = Time.realtimeSinceStartup + 600f;
            GroundBake.On = false;
            Shader.SetGlobalVector(LitCutId, new Vector4(0f, 0f, -1f));
            FlatLand.On = true;
            string shots = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "tiles", group ? "group" : "big"));
            Directory.CreateDirectory(shots);
            Tell(FormattableString.Invariant($"{(group ? "small islands" : "big island")}: {map.islands.Count} islands in the square, from {from.x:F0}, {from.y:F0} toward {Mathf.Atan2(way.x, way.y) * Mathf.Rad2Deg:F0}°, score {score:F2}; {SystemInfo.graphicsDeviceName}, {Screen.width}x{Screen.height}, pixel error {land.heightmapPixelError:F1}, height step {spanY / 32766f * 100f:F1} cm"));
            yield return Wait(4f);

            var frame = new List<float>();
            var work = new List<float>();
            void Report(string name, string more = "")
            {
                var f = new List<float>(frame);
                f.Sort();
                float sum = 0f;
                foreach (float x in f) sum += x;
                float mid = f[f.Count / 2];
                string w = "";
                if (work.Count > 0)
                {
                    work.Sort();
                    int over = work.FindAll(x => x > 2f).Count;
                    w = FormattableString.Invariant($"; tile steps {work.Count}: median {work[work.Count / 2]:F2}, 99% {work[(int)(work.Count * 0.99f)]:F2}, max {work[work.Count - 1]:F2} ms, over 2 ms {over}");
                }
                Tell(FormattableString.Invariant($"{name}: {f.Count} frames, mean {sum / f.Count:F2}, median {mid:F2}, 99% {f[(int)(f.Count * 0.99f)]:F2}, max {f[f.Count - 1]:F2} ms, over median + 4 ms {f.FindAll(x => x > mid + 4f).Count}{w}{more}"));
                monitor.FlushNow("tiles " + name);
                frame.Clear();
                work.Clear();
            }
            IEnumerator Stand(string name)
            {
                gone = 0f;
                yield return Wait(1f);
                frame.Clear(); work.Clear();
                monitor.RestartWindow();
                for (float t = Time.realtimeSinceStartup; Time.realtimeSinceStartup - t < 3f;) { yield return null; frame.Add(Time.unscaledDeltaTime * 1000f); }
                Report(name);
                ScreenCapture.CaptureScreenshot(Path.Combine(shots, name.Replace(' ', '_') + ".png"));
                for (int k = 0; k < 3; k++) yield return null;
            }
            // each frame after the camera has moved; the frame that shows its cost is the next
            IEnumerator Sail(string name, Action each = null, Func<string> more = null)
            {
                gone = 0f;
                each?.Invoke();
                yield return Wait(1f);
                frame.Clear(); work.Clear();
                monitor.RestartWindow();
                float t = Time.realtimeSinceStartup;
                while (gone < TileSpeed * TileFlight)
                {
                    each?.Invoke();
                    yield return null;
                    frame.Add(Time.unscaledDeltaTime * 1000f);
                    gone = (Time.realtimeSinceStartup - t) * TileSpeed;
                }
                Report(name, more != null ? more() : "");
            }

            yield return Stand("whole stand");
            yield return Sail("whole sail");
            foreach (int across in new[] { 8, 16 })
            {
                int cells = (whole - 1) / across, res = cells + 1;
                string tag = res + "²";
                var tiles = new List<Tile>();
                var root = new GameObject("Tiles " + res);
                TerrainData New()
                {
                    var d = new TerrainData { name = "Tile", hideFlags = HideFlags.DontSave };
                    d.heightmapResolution = res;
                    d.alphamapResolution = 16;
                    d.baseMapResolution = 16;
                    d.size = new Vector3(cells * sample, spanY, cells * sample);
                    return d;
                }
                var all = new List<TerrainData>();
                var first = new float[res, res];
                for (int z = 0; z < across; z++)
                {
                    for (int x = 0; x < across; x++)
                    {
                        float top = 0f;
                        for (int j = 0; j < res; j++)
                            for (int i = 0; i < res; i++) top = Mathf.Max(top, first[j, i] = heights[z * cells + j, x * cells + i]);
                        var d = New();
                        all.Add(d);
                        d.SetHeights(0, 0, first);
                        var go = new GameObject($"Tile {x} {z}");
                        go.transform.SetParent(root.transform, false);
                        go.transform.position = corner + new Vector3(x * cells * sample, 0f, z * cells * sample);
                        var t = go.AddComponent<Terrain>();
                        t.groupingID = 7;
                        t.allowAutoConnect = true;
                        t.terrainData = d;
                        t.materialTemplate = land.materialTemplate;
                        t.heightmapPixelError = land.heightmapPixelError;
                        t.basemapDistance = 100000f;
                        t.drawInstanced = true;
                        t.drawTreesAndFoliage = false;
                        t.shadowCastingMode = ShadowCastingMode.Off;
                        tiles.Add(new Tile
                        {
                            terrain = t, x = x, z = z, shown = true, deep = top * spanY + baseY < TileDeep,
                            middle = new Vector2(corner.x + (x + 0.5f) * cells * sample, corner.z + (z + 0.5f) * cells * sample),
                        });
                    }
                    yield return null;
                }
                land.drawHeightmap = false;
                Tell(FormattableString.Invariant($"{tag}: {tiles.Count} tiles of {cells * sample:F0} m, {tiles.FindAll(v => v.deep).Count} of them deep sea"));
                yield return Stand(tag + " stand, all tiles");
                foreach (var v in tiles) if (v.deep) v.terrain.enabled = v.shown = false;
                yield return Stand(tag + " stand, no deep ones");
                yield return Sail(tag + " sail, nothing written");

                // the tiles in reach come, the others go; what is written goes to a spare and is changed for the tile's own
                foreach (int times in new[] { 1, 2 })
                {
                    var spare = New();
                    all.Add(spare);
                    var band = new float[TileRows, res];
                    var last = new float[res - (res / TileRows - 1) * TileRows, res];
                    int bands = res / TileRows, step = 0, came = 0, again = 0, went = 0, worstLine = 0;
                    var line = new List<Tile>();
                    float owed = 0f, pace = TilePace * (across / 8) * (across / 8) * times;
                    var dice = new System.Random(5);
                    bool begun = false;
                    void Each()
                    {
                        Vector2 at = At();
                        foreach (var v in tiles)
                        {
                            if (v.deep) continue;
                            bool near = Mathf.Max(Mathf.Abs(v.middle.x - at.x), Mathf.Abs(v.middle.y - at.y)) < TileRange;
                            if (!near && v.shown) { v.terrain.enabled = v.shown = false; if (begun) went++; }
                            else if (near && !v.shown && !v.asked)
                            {
                                if (begun) { v.asked = true; line.Add(v); }
                                else v.terrain.enabled = v.shown = true;
                            }
                        }
                        if (!begun) { begun = true; return; }
                        owed += pace * Time.unscaledDeltaTime;
                        if (owed >= 1f && line.Count == 0)
                        {
                            // one ahead, in the view
                            var seen = tiles.FindAll(v => v.shown && Vector2.Dot((v.middle - at).normalized, way) > 0.5f);
                            if (seen.Count > 0) line.Add(seen[dice.Next(seen.Count)]);
                        }
                        worstLine = Mathf.Max(worstLine, line.Count);
                        if (line.Count == 0) return;
                        var tile = line[0];
                        if (step < bands)   // on a worker in the game: the band is only copied here
                        {
                            var b = step == bands - 1 ? last : band;
                            int rows = b.GetLength(0);
                            for (int j = 0; j < rows; j++)
                                Buffer.BlockCopy(heights, ((tile.z * cells + step * TileRows + j) * whole + tile.x * cells) * 4, b, j * res * 4, res * 4);
                        }
                        long t0 = Stopwatch.GetTimestamp();
                        if (step < bands) spare.SetHeightsDelayLOD(0, step * TileRows, step == bands - 1 ? last : band);
                        else
                        {
                            spare.SyncHeightmap();
                            var old = tile.terrain.terrainData;
                            tile.terrain.terrainData = spare;
                            spare = old;
                            if (tile.shown) again++; else came++;
                            tile.terrain.enabled = tile.shown = true;
                            tile.asked = false;
                            line.RemoveAt(0);
                            owed = Mathf.Max(owed - 1f, -1f);
                        }
                        work.Add((float)((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency));
                        step = step < bands ? step + 1 : 0;
                    }
                    yield return Sail($"{tag} sail, written ×{times}", Each, () => $"; came {came}, written again {again}, went {went}, waiting at most {worstLine}, owed at the end {owed:F1}");
                    foreach (var v in tiles) { v.asked = false; v.terrain.enabled = v.shown = !v.deep; }
                }
                yield return Stand(tag + " stand, after");   // the picture must be as before
                land.drawHeightmap = true;
                Destroy(root);
                foreach (var d in all) Destroy(d);
                yield return Wait(1f);
            }
            yield return Sail("whole sail again");

            FlatLand.On = false;
            Shader.SetGlobalVector(LitCutId, Vector4.zero);
            GroundBake.On = true;
            IslandFlora.SweepBareLand = false;
            live = false;
            QualitySettings.vSyncCount = sync;
            Application.targetFrameRate = rate;
            GameTime.Release(land);
            cam.Director = null;
            Tell("done");
        }

        /// <summary>A straight way over deep enough water: along the most land on one side of it, or by the most islands.</summary>
        static bool Route(MapData map, bool group, out Vector2 from, out Vector2 way, out float side, out float best)
        {
            from = way = Vector2.zero;
            side = 0f;
            best = 0f;
            const float Edge = 3600f;
            float length = TileSpeed * TileFlight;
            for (float z = -Edge; z <= Edge; z += 300f)
                for (float x = -Edge; x <= Edge; x += 300f)
                    for (int a = 0; a < 16; a++)
                    {
                        float yaw = a * Mathf.PI / 8f;
                        Vector2 w = new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw)), p = new Vector2(x, z), end = p + w * length, across = new Vector2(w.y, -w.x);
                        if (Mathf.Abs(end.x) > Edge || Mathf.Abs(end.y) > Edge) continue;
                        bool wet = true;
                        for (float d = 0f; d <= length && wet; d += 40f) { var q = p + w * d; wet = map.Sample(q.x, q.y) < -8f; }
                        if (!wet) continue;
                        float right = 0f, left = 0f;
                        if (group)
                            foreach (var isle in map.islands)
                            {
                                var to = new Vector2(isle.x, isle.z) - p;
                                float along = Mathf.Clamp(Vector2.Dot(to, w), 0f, length + 1500f), off = (to - w * along).magnitude;
                                right += Mathf.Clamp01(1f - (off - isle.radius) / 2500f);
                            }
                        else
                            for (float d = 100f; d <= length + 800f; d += 200f)
                                foreach (float o in new[] { 250f, 400f, 700f, 1100f })
                                {
                                    Vector2 r = p + w * d + across * o, l = p + w * d - across * o;
                                    if (map.Sample(r.x, r.y) > 1f) right += 1f / o;
                                    if (map.Sample(l.x, l.y) > 1f) left += 1f / o;
                                }
                        float score = Mathf.Max(right, left);
                        if (score <= best) continue;
                        best = score;
                        from = p;
                        way = w;
                        side = group ? 0f : right > left ? 1f : -1f;
                    }
            return best > 0f;
        }
    }
}
