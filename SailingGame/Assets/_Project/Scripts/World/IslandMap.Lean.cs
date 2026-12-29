using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// How a window of the world is kept on the disk (MECHANICS.md M22.8): the heights and the water map as whole
    /// numbers, each less what its neighbours foretell, and nothing that can be made again from them in no time (the
    /// normals, the bots' chart, the mirror's tops). Lossless: the window's heights are rounded when it is made
    /// (<see cref="Round"/>), so a window read is the window made, to the bit. Battle maps are kept as they were.
    /// </summary>
    public partial class IslandMap
    {
        /// <summary>Steps of a height over the world's range: ≈ 1.5 cm, half of what the tiles are drawn by (<see cref="FineMax"/>).</summary>
        internal const float LeanSteps = 65532f;
        /// <summary>Rows packed together; the bands go on all cores.</summary>
        const int LeanBand = 256;
        /// <summary>The first byte of a lean field; any other begins with Deflate's own, which is never this (a reserved block).</summary>
        const byte LeanMark = 0xFF;

        internal static ushort Step(float height01) => (ushort)(int)(height01 * LeanSteps + 0.5f);

        static void Round(float[,] heights)
        {
            int n = heights.GetLength(0);
            Parallel.For(0, n, MapThreads.Options, z => { for (int x = 0; x < n; x++) heights[z, x] = Step(heights[z, x]) / LeanSteps; });
        }

        static bool Lean(Built b) => b.map != null && b.map.world && b.heights != null && b.water != null && b.nrm != null && b.nav != null && b.mirrorMax != null;

        static bool IsLean(byte[] all, int at, int length) => length > 0 && all[at] == LeanMark;

        static bool LeanWrite(Built b, string field, out byte[] chunk)
        {
            chunk = null;
            switch (field)
            {
                case nameof(Built.nrm):
                case nameof(Built.nav):
                case nameof(Built.mirrorMax):
                    chunk = new[] { LeanMark };
                    return true;
                case nameof(Built.heights):
                {
                    int n = b.heights.GetLength(0);
                    var h = b.heights;
                    chunk = PackPlanes(n, 1, (_, z, x) => Step(h[z, x]));
                    return true;
                }
                case nameof(Built.water):
                {
                    // the ground is the heights'; the plants' tops lie at the ground wherever nothing grows
                    int n = b.waterRes;
                    var w = b.water;
                    chunk = PackPlanes(n, 3, (c, z, x) =>
                    {
                        int k = (z * n + x) * 4;
                        return c < 2 ? w[k + 1 + c] : unchecked((ushort)(w[k + 3] - w[k]));
                    });
                    return true;
                }
            }
            return false;
        }

        /// <summary>The lean fields of a window whose other fields are read.</summary>
        static void LeanRead(Built b, byte[] all, List<(string name, int at, int length)> parts)
        {
            (string name, int at, int length) Part(string name)
            {
                int i = parts.FindIndex(p => p.name == name);
                if (i < 0) throw new InvalidDataException($"{name} is not kept lean");
                return parts[i];
            }
            var part = Part(nameof(Built.heights));
            UnpackPlanes(all, part.at, part.length, 1, (n, _) =>
            {
                var h = b.heights = new float[n, n];
                return (c, z, x, v) => h[z, x] = v / LeanSteps;
            });
            float span = b.maxH - b.minH;
            Parallel.Invoke(MapThreads.Options,
                () => b.nrm = Normals(b.heights, span, b.map.size, out b.nrmRes),
                () => NavChart(b, b.heights, b.minH, span, b.map.size),
                () =>
                {
                    int n = b.waterRes, step = (b.heights.GetLength(0) - 1) / (n - 1);
                    var h = b.heights;
                    var w = new ushort[n * n * 4];
                    Parallel.For(0, n, MapThreads.Options, z =>
                    {
                        for (int x = 0; x < n; x++) w[(z * n + x) * 4] = FloatToHalf(h[z * step, x * step] * span + b.minH);   // as FineWater
                    });
                    var from = Part(nameof(Built.water));
                    UnpackPlanes(all, from.at, from.length, 3, (_, __) => (c, z, x, v) =>
                    {
                        int k = (z * n + x) * 4;
                        w[k + 1 + c] = c < 2 ? v : unchecked((ushort)(v + w[k]));
                    });
                    b.water = w;
                    b.mirrorMax = MirrorPyramid(w, n, 4, 3);
                });
        }

        delegate ushort LeanGet(int channel, int z, int x);
        delegate void LeanSet(int channel, int z, int x, ushort value);

        /// <summary>Square grids of whole numbers, by bands of rows: each number less the plane through its three neighbours
        /// before it (left + under − between), the low bytes apart from the high ones.</summary>
        static byte[] PackPlanes(int n, int channels, LeanGet get)
        {
            int bands = (n + LeanBand - 1) / LeanBand;
            var packed = new byte[bands * channels][];
            Parallel.For(0, packed.Length, MapThreads.Options, q =>
            {
                int c = q / bands, from = q % bands * LeanBand, rows = Math.Min(LeanBand, n - from), size = rows * n;
                var bytes = new byte[size * 2];
                var row = new ushort[n];
                var under = new ushort[n];
                for (int z = 0, at = 0; z < rows; z++)
                {
                    for (int x = 0; x < n; x++) row[x] = get(c, from + z, x);
                    int left = 0, corner = 0;
                    for (int x = 0; x < n; x++, at++)
                    {
                        int d = (short)(row[x] - (left + under[x] - corner));
                        int v = (d << 1) ^ (d >> 31);   // small numbers of either sign: small
                        bytes[at] = (byte)v; bytes[size + at] = (byte)(v >> 8);
                        left = row[x]; corner = under[x];
                    }
                    (row, under) = (under, row);
                }
                using (var ms = new MemoryStream())
                {
                    using (var z = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, true)) z.Write(bytes, 0, bytes.Length);
                    packed[q] = ms.ToArray();
                }
            });
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(LeanMark); w.Write(n); w.Write(channels);
                foreach (var p in packed) w.Write(p.Length);
                foreach (var p in packed) w.Write(p);
                return ms.ToArray();
            }
        }

        static void UnpackPlanes(byte[] all, int start, int length, int channels, Func<int, int, LeanSet> into)
        {
            using var r = new BinaryReader(new MemoryStream(all, start, length, false));
            r.ReadByte();
            int n = r.ReadInt32();
            if (r.ReadInt32() != channels || n < 2 || n > 1 << 14) throw new InvalidDataException("not the planes expected");
            int bands = (n + LeanBand - 1) / LeanBand;
            var at = new int[bands * channels];
            var len = new int[at.Length];
            for (int q = 0; q < len.Length; q++) len[q] = r.ReadInt32();
            int pos = start + (int)r.BaseStream.Position;
            for (int q = 0; q < len.Length; q++) { at[q] = pos; pos += len[q]; }
            if (pos != start + length) throw new InvalidDataException("the planes end early");
            var set = into(n, channels);
            Parallel.For(0, at.Length, MapThreads.Options, q =>
            {
                int c = q / bands, from = q % bands * LeanBand, rows = Math.Min(LeanBand, n - from), size = rows * n;
                var bytes = new byte[size * 2];
                using (var z = new DeflateStream(new MemoryStream(all, at[q], len[q], false), CompressionMode.Decompress))
                    for (int got = 0; got < bytes.Length;)
                    {
                        int more = z.Read(bytes, got, bytes.Length - got);
                        if (more <= 0) throw new EndOfStreamException("the map file ends early");
                        got += more;
                    }
                var under = new ushort[n];
                for (int z = 0, k = 0; z < rows; z++)
                {
                    int left = 0, corner = 0;
                    for (int x = 0; x < n; x++, k++)
                    {
                        int v = bytes[k] | bytes[size + k] << 8, d = (v >> 1) ^ -(v & 1);
                        var value = unchecked((ushort)(d + left + under[x] - corner));
                        corner = under[x]; left = under[x] = value;
                        set(c, from + z, x, value);
                    }
                }
            });
        }
    }
}
