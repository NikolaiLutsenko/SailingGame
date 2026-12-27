using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace SailingGame.World
{
    /// <summary>
    /// The textures of one window over the career's world (#347): heights, the ground's layers, normals, shades, the sea's maps.
    /// Filled by strips, each a small upload copied into its place on the card, so the next window's come in while this one is shown.
    /// </summary>
    sealed class LandSkin
    {
        const int StripBytes = 512 * 1024;

        public RenderTexture heights, control, normals, shade, spots, water, tops, zones, chart;

        static RenderTexture New(string name, int side, GraphicsFormat format, FilterMode filter, bool mips = false, int slices = 1, int aniso = 1)
        {
            var d = new RenderTextureDescriptor(side, side, format, GraphicsFormat.None) { msaaSamples = 1, useMipMap = mips, autoGenerateMips = false, volumeDepth = slices };
            if (slices > 1) d.dimension = UnityEngine.Rendering.TextureDimension.Tex2DArray;
            var t = new RenderTexture(d) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = filter, anisoLevel = aniso, hideFlags = HideFlags.DontSave };
            t.Create();
            return t;
        }

        // ---- the strips: one is written once and left for the frames the card may still be reading it in
        sealed class Strip { public Texture2D tex; public int frame; }
        static readonly Dictionary<(GraphicsFormat, int, int), List<Strip>> strips = new Dictionary<(GraphicsFormat, int, int), List<Strip>>();
        const int InFlight = 4;

        static Texture2D Free(GraphicsFormat format, int width, int rows)
        {
            if (!strips.TryGetValue((format, width, rows), out var list)) strips[(format, width, rows)] = list = new List<Strip>();
            var s = list.Find(q => Time.frameCount - q.frame > InFlight);
            if (s == null) list.Add(s = new Strip { tex = new Texture2D(width, rows, format, TextureCreationFlags.DontInitializePixels) { name = "Land strip", hideFlags = HideFlags.DontSave } });
            s.frame = Time.frameCount;
            return s.tex;
        }

        /// <summary>The voyage is over: the strips go too.</summary>
        public static void DropStrips()
        {
            while (LetGo()) { }
            foreach (var list in strips.Values) foreach (var s in list) Object.DestroyImmediate(s.tex);
            strips.Clear();
        }

        /// <param name="per">values of <typeparamref name="T"/> a texel</param>
        /// <param name="whole">all of it in one step</param>
        static IEnumerator Put<T>(RenderTexture to, T[] from, int side, int per, bool whole = false, int start = 0, int slice = 0, int mip = 0) where T : struct
        {
            int bytes = side * per * System.Runtime.InteropServices.Marshal.SizeOf<T>();
            int rows = whole ? side : Mathf.Clamp(StripBytes / bytes, 1, side);
            for (int y = 0; y < side; y += rows)
            {
                int n = Mathf.Min(rows, side - y);
                var s = Free(to.graphicsFormat, side, rows);
                NativeArray<T>.Copy(from, start + y * side * per, s.GetRawTextureData<T>(), 0, n * side * per);
                s.Apply(false, false);
                Graphics.CopyTexture(s, 0, 0, 0, 0, side, n, to, slice, mip, 0, y);
                yield return null;
            }
        }

        /// <summary>What the worker has made of a window for its textures.</summary>
        public sealed class Cloth
        {
            public ushort[] heights, water, tops;
            public byte[] control, normals, shade, spots, zones;
            public byte[][] shadeMips;
            public Color32[] chart;
            public int samples, controlSide, normalsSide, shadeSide, spotsSide, waterSide, topsSide, zonesSide, chartSide, slices;
        }

        public IEnumerator Fill(Cloth c, bool whole)
        {
            IEnumerator Each(params IEnumerator[] parts)
            {
                foreach (var p in parts) while (p.MoveNext()) yield return null;
            }
            heights = New("Land heights", c.samples, GraphicsFormat.R16_UNorm, FilterMode.Bilinear);
            yield return null;
            var e = Each(Put(heights, c.heights, c.samples, 1, whole));
            while (e.MoveNext()) yield return null;

            control = New("Land control", c.controlSide, GraphicsFormat.R8G8B8A8_UNorm, FilterMode.Bilinear, true, c.slices);
            yield return null;
            for (int s = 0; s < c.slices; s++)
            {
                e = Put(control, c.control, c.controlSide, 4, whole, s * c.controlSide * c.controlSide * 4, s);
                while (e.MoveNext()) yield return null;
            }
            control.GenerateMips();

            normals = New("Land normals", c.normalsSide, GraphicsFormat.R8G8_UNorm, FilterMode.Trilinear, true, 1, 4);
            yield return null;
            e = Put(normals, c.normals, c.normalsSide, 2, whole);
            while (e.MoveNext()) yield return null;
            normals.GenerateMips();

            // its side is no power of two: the smaller ones are made on the worker
            shade = New("Land occlusion", c.shadeSide, GraphicsFormat.R8G8B8A8_UNorm, FilterMode.Bilinear, true);
            yield return null;
            e = Put(shade, c.shade, c.shadeSide, 4, whole);
            while (e.MoveNext()) yield return null;
            for (int m = 1, n = c.shadeSide / 2; m < shade.mipmapCount && m <= c.shadeMips.Length; m++, n = Mathf.Max(1, n / 2))
            {
                e = Put(shade, c.shadeMips[m - 1], n, 4, true, 0, 0, m);
                while (e.MoveNext()) { }
            }
            yield return null;

            if (c.spots != null)
            {
                spots = New("Tree spots", c.spotsSide, GraphicsFormat.R8_UNorm, FilterMode.Trilinear, true);
                yield return null;
                e = Put(spots, c.spots, c.spotsSide, 1, whole);
                while (e.MoveNext()) yield return null;
                spots.GenerateMips();
            }

            water = New("Island water map", c.waterSide, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Bilinear);
            yield return null;
            e = Put(water, c.water, c.waterSide, 4, whole);
            while (e.MoveNext()) yield return null;

            if (c.tops != null)
            {
                tops = New("Sea mirror tops", c.topsSide, GraphicsFormat.R16_SFloat, FilterMode.Point, true);
                yield return null;
                for (int m = 0, n = c.topsSide, at = 0; m < tops.mipmapCount; at += n * n, m++, n >>= 1)
                {
                    e = Put(tops, c.tops, n, 1, whole || n <= 256, at, 0, m);
                    while (e.MoveNext()) if (n > 256) yield return null;
                }
            }

            zones = New("Island sea zones", c.zonesSide, GraphicsFormat.R8G8B8A8_UNorm, FilterMode.Bilinear);
            e = Put(zones, c.zones, c.zonesSide, 4, whole);
            while (e.MoveNext()) yield return null;
            chart = New("Battle minimap", c.chartSide, GraphicsFormat.R8G8B8A8_SRGB, FilterMode.Trilinear, true, 1, 4);
            e = Put(chart, c.chart, c.chartSide, 1, whole);
            while (e.MoveNext()) yield return null;
            chart.GenerateMips();
        }

        static void Now(IEnumerator e) { while (e.MoveNext()) { } }
        public void PutSpots(byte[] s) { if (spots == null) return; Now(Put(spots, s, spots.width, 1, true)); spots.GenerateMips(); }
        public void PutZones(byte[] z) => Now(Put(zones, z, zones.width, 4, true));
        public void PutChart(Color32[] c) { Now(Put(chart, c, chart.width, 1, true)); chart.GenerateMips(); }

        /// <summary>The smaller pictures of a square of RGBA8, each a half of the one before.</summary>
        public static byte[][] Halves(byte[] rgba, int side)
        {
            var all = new List<byte[]>();
            for (int n = side; n > 1;)
            {
                int h = n / 2;
                var to = new byte[h * h * 4];
                for (int j = 0; j < h; j++)
                    for (int i = 0; i < h; i++)
                        for (int c = 0; c < 4; c++)
                        {
                            int k = (j * 2 * n + i * 2) * 4 + c;
                            to[(j * h + i) * 4 + c] = (byte)((rgba[k] + rgba[k + 4] + rgba[k + n * 4] + rgba[k + n * 4 + 4] + 2) >> 2);
                        }
                all.Add(to);
                rgba = to;
                n = h;
            }
            return all.ToArray();
        }

        RenderTexture[] All => new[] { heights, control, normals, shade, spots, water, tops, zones, chart };

        static void Free(RenderTexture t)
        {
            if (t == null) return;
            t.Release();
            Object.DestroyImmediate(t);
        }

        public void Drop() { foreach (var t in All) Free(t); }

        static readonly Queue<RenderTexture> leaving = new Queue<RenderTexture>();
        /// <summary>Not shown any more: its textures go one by one (<see cref="LetGo"/>).</summary>
        public void Leave() { foreach (var t in All) if (t != null) leaving.Enqueue(t); }
        /// <returns>there was one to let go</returns>
        public static bool LetGo()
        {
            if (leaving.Count == 0) return false;
            Free(leaving.Dequeue());
            return true;
        }
    }
}
