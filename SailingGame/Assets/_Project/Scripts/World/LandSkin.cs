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

        /// <summary>A window is up: the strips it took are let go, near 100 MB of the card's memory lay in them till the next one (#379).</summary>
        public static void TrimStrips()
        {
            foreach (var list in strips.Values)
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (Time.frameCount - list[i].frame <= 2 * InFlight) continue;
                    Object.Destroy(list[i].tex);
                    list.RemoveAt(i);
                }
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

        /// <summary>The new tiles from <paramref name="from"/>, the others by the card from the textures shown now.</summary>
        static IEnumerator PutTiles<T>(RenderTexture to, RenderTexture was, T[] from, int side, int per, bool[] fresh, Cloth c, int start, int slice, int mip) where T : struct
        {
            int a = c.across, tile = side / a, more = side - tile * a;   // more: the maps of one point over
            int Wide(int x) => tile + (x == a - 1 ? more : 0);
            for (int z = 0; z < a; z++)
                for (int x = 0; x < a;)
                {
                    int x1 = x, w = 0;
                    bool isNew = fresh[z * a + x];
                    while (x1 < a && fresh[z * a + x1] == isNew) w += Wide(x1++);
                    if (!isNew) Graphics.CopyTexture(was, slice, mip, (x + c.shiftX) * tile, (z + c.shiftZ) * tile, w, Wide(z), to, slice, mip, x * tile, z * tile);
                    else if (x1 - x == a)   // a whole row of them
                    {
                        var s = Free(to.graphicsFormat, side, Wide(z));
                        NativeArray<T>.Copy(from, start + z * tile * side * per, s.GetRawTextureData<T>(), 0, Wide(z) * side * per);
                        s.Apply(false, false);
                        Graphics.CopyTexture(s, 0, 0, 0, 0, side, Wide(z), to, slice, mip, 0, z * tile);
                    }
                    else
                        for (int k = x; k < x1; k++)
                        {
                            var s = Free(to.graphicsFormat, Wide(k), Wide(z));
                            var into = s.GetRawTextureData<T>();
                            for (int j = 0; j < Wide(z); j++)
                                NativeArray<T>.Copy(from, start + ((z * tile + j) * side + k * tile) * per, into, j * Wide(k) * per, Wide(k) * per);
                            s.Apply(false, false);
                            Graphics.CopyTexture(s, 0, 0, 0, 0, Wide(k), Wide(z), to, slice, mip, k * tile, z * tile);
                            yield return null;
                        }
                    x = x1;
                    yield return null;
                }
        }

        Cloth made;   // what these textures were filled with: the next window is compared with it
        public Cloth Made => made;

        /// <summary>Which tiles of a map are not as in the one shown (worker). One that is but for the sums' last digits takes the shown one's numbers,
        /// so the difference does not grow from window to window.</summary>
        /// <param name="same">are the two values of channel <c>c</c> the same to the eye</param>
        public static bool[] Fresh<T>(T[] now, T[] was, int side, int per, int planes, int across, int shiftX, int shiftZ, Func<T, T, int, bool> same) where T : struct
        {
            if (now == null || was == null || now.Length != was.Length) return null;
            var fresh = new bool[across * across];
            int tile = side / across, more = side - tile * across;
            System.Threading.Tasks.Parallel.For(0, across * across, MapGen.MapThreads.Options, k =>
            {
                int x = k % across, z = k / across, ox = x + shiftX, oz = z + shiftZ;
                if (ox < 0 || oz < 0 || ox >= across || oz >= across) { fresh[k] = true; return; }
                int w = (tile + (x == across - 1 ? more : 0)) * per, h = tile + (z == across - 1 ? more : 0);
                for (int p = 0; p < planes; p++)
                    for (int j = 0; j < h; j++)
                    {
                        int a = ((p * side + z * tile + j) * side + x * tile) * per, b = ((p * side + oz * tile + j) * side + ox * tile) * per;
                        for (int i = 0; i < w; i++)
                            if (!same(now[a + i], was[b + i], i % per)) { fresh[k] = true; return; }
                    }
                for (int p = 0; p < planes; p++)
                    for (int j = 0; j < h; j++)
                        Array.Copy(was, ((p * side + oz * tile + j) * side + ox * tile) * per, now, ((p * side + z * tile + j) * side + x * tile) * per, w);
            });
            return fresh;
        }

        /// <summary>Blocks of a tile's side, in which the baked ground is told to be baked anew.</summary>
        public const int Blocks = 8;
        /// <summary>Marks the blocks of the new tiles in which a map differs from the shown one so that it is seen (worker): the ground baked there is
        /// old, though the land is the same (#379, the user, 2026-12-30: squares of other ground on the beach).</summary>
        /// <param name="skip">a channel that does not count, −1: none</param>
        public static void Differ(byte[] now, byte[] was, int side, int planes, int across, int shiftX, int shiftZ, bool[] fresh, int skip, bool[] into)
        {
            const int Seen = 6;   // of 255
            int tile = side / across, wide = across * Blocks;
            if (now == null || was == null || now.Length != was.Length) { Array.Fill(into, true); return; }
            System.Threading.Tasks.Parallel.For(0, across * across, MapGen.MapThreads.Options, k =>
            {
                int x = k % across, z = k / across, ox = x + shiftX, oz = z + shiftZ;
                if (fresh != null && !fresh[k]) return;
                bool beyond = ox < 0 || oz < 0 || ox >= across || oz >= across;
                for (int j = 0; j < tile; j++)
                    for (int i = 0; i < tile; i++)
                    {
                        int block = (z * Blocks + j * Blocks / tile) * wide + x * Blocks + i * Blocks / tile;
                        if (into[block]) continue;
                        for (int p = 0; p < planes && !into[block]; p++)
                        {
                            if (beyond) { into[block] = true; break; }
                            int a = ((p * side + z * tile + j) * side + x * tile + i) * 4, b = ((p * side + oz * tile + j) * side + ox * tile + i) * 4;
                            for (int c = 0; c < 4; c++)
                                if (c != skip && Math.Abs(now[a + c] - was[b + c]) > Seen) { into[block] = true; break; }
                        }
                    }
            });
        }

        /// <summary>What the worker has made of a window for its textures.</summary>
        public sealed class Cloth
        {
            public ushort[] heights, water, tops;
            public byte[] control, normals, shade, spots, zones;
            public byte[][] shadeMips;
            public Color32[] chart;
            // the tiles that are not as in the window shown now (across × across, null: all), and how far on this one lies, tiles
            public bool[] land, controlNew, shadeNew, spotsNew, waterNew;
            public int across, shiftX, shiftZ;
            public bool own;   // nobody else reads its arrays (the first window's are still being written to the disk)
            public int samples, controlSide, normalsSide, shadeSide, spotsSide, waterSide, topsSide, zonesSide, chartSide, slices;
        }

        /// <param name="old">the textures shown now: what is the same in them is copied on the card (#379)</param>
        public IEnumerator Fill(Cloth c, bool whole, LandSkin old = null)
        {
            // only the new tiles: whole, the maps are 150 MB, and the card had them all again for each window
            IEnumerator Some<T>(RenderTexture to, RenderTexture was, T[] from, int side, int per, bool[] fresh, int start = 0, int slice = 0, int mip = 0) where T : struct =>
                fresh == null || was == null || was.width != to.width ? Put(to, from, side, per, whole, start, slice, mip) : PutTiles(to, was, from, side, per, fresh, c, start, slice, mip);
            IEnumerator Each(params IEnumerator[] parts)
            {
                foreach (var p in parts) while (p.MoveNext()) yield return null;
            }
            heights = New("Land heights", c.samples, GraphicsFormat.R16_UNorm, FilterMode.Bilinear);
            yield return null;
            var e = Each(Some(heights, old?.heights, c.heights, c.samples, 1, c.land));
            while (e.MoveNext()) yield return null;

            control = New("Land control", c.controlSide, GraphicsFormat.R8G8B8A8_UNorm, FilterMode.Bilinear, true, c.slices);
            yield return null;
            for (int s = 0; s < c.slices; s++)
            {
                e = Some(control, old?.control, c.control, c.controlSide, 4, c.controlNew, s * c.controlSide * c.controlSide * 4, s);
                while (e.MoveNext()) yield return null;
            }
            control.GenerateMips();

            normals = New("Land normals", c.normalsSide, GraphicsFormat.R8G8_UNorm, FilterMode.Trilinear, true, 1, 4);
            yield return null;
            e = Some(normals, old?.normals, c.normals, c.normalsSide, 2, c.land);
            while (e.MoveNext()) yield return null;
            normals.GenerateMips();

            // its side is no power of two: the smaller ones are made on the worker
            shade = New("Land occlusion", c.shadeSide, GraphicsFormat.R8G8B8A8_UNorm, FilterMode.Bilinear, true);
            yield return null;
            e = Some(shade, old?.shade, c.shade, c.shadeSide, 4, c.shadeNew);
            while (e.MoveNext()) yield return null;
            for (int m = 1, n = c.shadeSide / 2; m < shade.mipmapCount && m <= c.shadeMips.Length; m++, n = Mathf.Max(1, n / 2))
            {
                bool big = n >= 256 && !whole;
                e = big ? Some(shade, old?.shade, c.shadeMips[m - 1], n, 4, c.shadeNew, 0, 0, m) : Put(shade, c.shadeMips[m - 1], n, 4, true, 0, 0, m);
                while (e.MoveNext()) if (big) yield return null;
            }
            yield return null;

            if (c.spots != null)
            {
                spots = New("Tree spots", c.spotsSide, GraphicsFormat.R8_UNorm, FilterMode.Trilinear, true);
                yield return null;
                e = Some(spots, old?.spots, c.spots, c.spotsSide, 1, c.spotsNew);
                while (e.MoveNext()) yield return null;
                spots.GenerateMips();
            }

            water = New("Island water map", c.waterSide, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Bilinear);
            yield return null;
            e = Some(water, old?.water, c.water, c.waterSide, 4, c.waterNew);
            while (e.MoveNext()) yield return null;

            if (c.tops != null)
            {
                bool[] topsNew = null;
                if (c.waterNew != null)
                {
                    int a = c.across;
                    topsNew = new bool[a * a];
                    for (int z = 0; z < a; z++)
                        for (int x = 0; x < a; x++)
                        {
                            int x1 = Mathf.Min(x + 1, a - 1), z1 = Mathf.Min(z + 1, a - 1);
                            topsNew[z * a + x] = c.waterNew[z * a + x] || c.waterNew[z * a + x1] || c.waterNew[z1 * a + x] || c.waterNew[z1 * a + x1];
                        }
                }
                tops = New("Sea mirror tops", c.topsSide, GraphicsFormat.R16_SFloat, FilterMode.Point, true);
                yield return null;
                for (int m = 0, n = c.topsSide, at = 0; m < tops.mipmapCount; at += n * n, m++, n >>= 1)
                {
                    // a cell's top reads the tiles beside it too
                    e = whole || n <= 256 ? Put(tops, c.tops, n, 1, true, at, 0, m) : Some(tops, old?.tops, c.tops, n, 1, topsNew, at, 0, m);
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
            made = c;
        }

        static void Now(IEnumerator e) { while (e.MoveNext()) { } }
        public void PutSpots(byte[] s) { if (spots == null) return; Now(Put(spots, s, spots.width, 1, true)); spots.GenerateMips(); if (made != null) made.spots = null; }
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
                var from = rgba;
                int side0 = n;
                System.Threading.Tasks.Parallel.For(0, h, MapGen.MapThreads.Options, j =>
                {
                    for (int i = 0; i < h; i++)
                        for (int c = 0; c < 4; c++)
                        {
                            int k = (j * 2 * side0 + i * 2) * 4 + c;
                            to[(j * h + i) * 4 + c] = (byte)((from[k] + from[k + 4] + from[k + side0 * 4] + from[k + side0 * 4 + 4] + 2) >> 2);
                        }
                });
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
