using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// #347 A.1, a trial: what each way of giving a terrain tile its heights holds the main thread for. Batch mode with a
    /// graphics card (no -nographics): -executeMethod SailingGame.EditorTools.TileUploadBench.Run; the table is in the log.
    /// </summary>
    public static class TileUploadBench
    {
        const int Repeats = 24, Warm = 4;
        const float CellM = 1296f / 512f, SpanM = 1300f;

        public static void Run()
        {
            var report = new StringBuilder();
            report.AppendLine($"[TileBench] {SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, {SystemInfo.processorType}, heightmap {Terrain.heightmapFormat}");
            foreach (int res in new[] { 257, 513, 1025 }) Size(res, report);
            Debug.Log(report.ToString());
        }

        static float[,] Heights(int res, int seed)
        {
            var h = new float[res, res];
            for (int z = 0; z < res; z++)
                for (int x = 0; x < res; x++)
                {
                    float wx = (x + seed * 977) * CellM, wz = z * CellM;
                    h[z, x] = 0.2f + 0.3f * Mathf.PerlinNoise(wx / 700f, wz / 700f) + 0.03f * Mathf.PerlinNoise(wx / 40f, wz / 40f) + 0.004f * Mathf.PerlinNoise(wx / 6f, wz / 6f);
                }
            return h;
        }

        static TerrainData NewData(int res)
        {
            var d = new TerrainData { hideFlags = HideFlags.HideAndDontSave };
            d.heightmapResolution = res;
            d.alphamapResolution = 16;
            d.baseMapResolution = 16;
            d.size = new Vector3((res - 1) * CellM, SpanM, (res - 1) * CellM);
            return d;
        }

        static void Size(int res, StringBuilder report)
        {
            var sources = new List<float[,]>();
            for (int i = 0; i < 4; i++) sources.Add(Heights(res, i));
            report.AppendLine($"[TileBench] {res}² ({(res - 1) * CellM:F0} m)");
            var made = new List<Object>();
            void Line(string name, List<double> ms, string more = "")
            {
                ms.RemoveRange(0, Math.Min(Warm, ms.Count - 1));
                ms.Sort();
                report.AppendLine(FormattableString.Invariant($"[TileBench]   {name,-44} median {ms[ms.Count / 2],7:F2}  max {ms[ms.Count - 1],7:F2} ms {more}"));
            }
            double Time(Action a)
            {
                long t = Stopwatch.GetTimestamp();
                a();
                return (Stopwatch.GetTimestamp() - t) * 1000.0 / Stopwatch.Frequency;
            }
            List<double> Many(Action<int> a, Action<int> before = null)
            {
                var l = new List<double>();
                for (int i = 0; i < Repeats; i++) { before?.Invoke(i); int n = i; l.Add(Time(() => a(n))); }
                return l;
            }

            // a fresh tile
            Line("new TerrainData + resolution + size", Many(_ => made.Add(NewData(res))));
            foreach (var o in made) Object.DestroyImmediate(o);
            made.Clear();

            var data = NewData(res);
            var go = new GameObject("Tile bench") { hideFlags = HideFlags.HideAndDontSave };
            var terrain = go.AddComponent<Terrain>();
            terrain.terrainData = data;
            terrain.drawInstanced = true;
            var other = NewData(res);
            Line("terrain.terrainData = another", Many(i => terrain.terrainData = i % 2 == 0 ? other : data));
            terrain.terrainData = data;

            // the whole at once
            Line("SetHeights, whole", Many(i => data.SetHeights(0, 0, sources[i % 4])));

            // by bands, the LOD after
            foreach (int rows in new[] { 32, 64, 128 })
            {
                var bands = new List<float[,]>();
                for (int z = 0; z < res; z += rows)
                {
                    int n = Math.Min(rows, res - z);
                    var b = new float[n, res];
                    for (int j = 0; j < n; j++) for (int x = 0; x < res; x++) b[j, x] = sources[1][z + j, x];
                    bands.Add(b);
                }
                var one = new List<double>();
                var sync = new List<double>();
                for (int r = 0; r < Repeats / 3; r++)
                {
                    for (int b = 0; b < bands.Count; b++) { int at = b; one.Add(Time(() => data.SetHeightsDelayLOD(0, at * rows, bands[at]))); }
                    sync.Add(Time(() => data.SyncHeightmap()));
                }
                Line($"SetHeightsDelayLOD, a band of {rows}", one, $"× {bands.Count}");
                Line($"  then SyncHeightmap", sync);
                var small = new List<double>();
                for (int r = 0; r < Repeats / 3; r++)
                    for (int b = 0; b < bands.Count; b++) { int at = b; small.Add(Time(() => data.SetHeights(0, at * rows, bands[at]))); }
                Line($"SetHeights, a band of {rows}", small, $"× {bands.Count}");
            }

            // on the card
            var tex = new Texture2D(res, res, Terrain.heightmapFormat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            var raw = new ushort[res * res];
            for (int z = 0; z < res; z++) for (int x = 0; x < res; x++) raw[z * res + x] = (ushort)(sources[2][z, x] * 32766f);
            Line("texture: SetPixelData + Apply", Many(_ => { tex.SetPixelData(raw, 0); tex.Apply(false, false); }));
            Line("texture: CopyTexture into the heightmap", Many(_ => Graphics.CopyTexture(tex, 0, 0, data.heightmapTexture, 0, 0)));
            var all = new RectInt(0, 0, res, res);
            foreach (TerrainHeightmapSyncControl how in Enum.GetValues(typeof(TerrainHeightmapSyncControl)))
            {
                Line($"DirtyHeightmapRegion {how}", Many(_ => data.DirtyHeightmapRegion(all, how), _ => Graphics.CopyTexture(tex, 0, 0, data.heightmapTexture, 0, 0)));
                if (how != TerrainHeightmapSyncControl.HeightAndLod)
                    Line("  then SyncHeightmap", Many(_ => data.SyncHeightmap(), _ => { Graphics.CopyTexture(tex, 0, 0, data.heightmapTexture, 0, 0); data.DirtyHeightmapRegion(all, how); }));
            }
            // do the heights arrive on the processor's side
            Graphics.CopyTexture(tex, 0, 0, data.heightmapTexture, 0, 0);
            data.DirtyHeightmapRegion(all, TerrainHeightmapSyncControl.HeightAndLod);
            float worst = 0f;
            var back = data.GetHeights(0, 0, res, res);
            for (int z = 0; z < res; z += 7) for (int x = 0; x < res; x += 7) worst = Mathf.Max(worst, Mathf.Abs(back[z, x] - sources[2][z, x]) * SpanM);
            report.AppendLine(FormattableString.Invariant($"[TileBench]   by the card, read back: off by {worst * 100f:F1} cm at most (span {SpanM:F0} m)"));

            Object.DestroyImmediate(go);
            Object.DestroyImmediate(tex);
            Object.DestroyImmediate(data);
            Object.DestroyImmediate(other);
        }
    }
}
