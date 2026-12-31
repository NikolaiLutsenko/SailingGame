using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The career's world kept on the disk by tiles of 39 × 39 cells (≈ 632 m, a sixteenth of a window; MECHANICS.md M22.17, #375).
    /// A window (IslandMap.Places) takes the tiles there are and makes only the rest, whatever window they were made for.
    /// Kept is what cannot be told from the rest in no time: the fine heights (with the harbours dug), the ground's layers, the
    /// plants, the rocks' meshes and the harbours' plans. The water, the shade and the normals come of those.
    ///
    /// Every window writes its new tiles as one file, under another name and then renamed: several copies of the game
    /// may play one world. Where two files hold the same tile, either will do.
    /// </summary>
    public sealed class WorldTiles
    {
        public const int Across = 16, Nodes = WorldTerrain.TileNodes, Fine = 256, Soil = 64, Layers = 16;

        public sealed class Tile
        {
            public ushort[] heights;                 // Fine², IslandMap.Step
            public byte[] soil;                      // Layers planes of Soil²
            public IslandFlora.Instance[] plants;    // from the tile's corner
        }

        /// <summary>What a window is made with: the tiles already there (null: to be made), and what is made for the others.</summary>
        public sealed class Window
        {
            public readonly Tile[] tiles = new Tile[Across * Across];
            /// <summary>The ground's layers are wanted here: a tile to be made or one beside it (the sea floor's blur).</summary>
            public readonly bool[] soil = new bool[Across * Across];
            public readonly List<IslandFlora.Instance>[] plants = new List<IslandFlora.Instance>[Across * Across];
            public int had;
            public bool Has(int fineZ, int fineX) => fineZ < Across * Fine && fineX < Across * Fine && tiles[fineZ / Fine * Across + fineX / Fine] != null;
        }

        const int Format = 1;
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("SGTILE\r\n");
        enum Kind : byte { Tile, Rock, Port }

        struct Entry { public string file; public long at; public int length; public ulong hash; }

        readonly string dir, start;   // the files of this world and this version of the code begin so
        readonly Dictionary<(Kind kind, int a, int b, int c), Entry> index = new Dictionary<(Kind, int, int, int), Entry>();
        readonly HashSet<string> seen = new HashSet<string>();
        Task saving = Task.CompletedTask;

        static readonly object openLock = new object();
        static WorldTiles open;

        /// <summary>The store of a world (any thread); one is open at a time.</summary>
        public static WorldTiles Of(string dir, string start)
        {
            lock (openLock) return open != null && open.dir == dir && open.start == start ? open : open = new WorldTiles(dir, start);
        }

        WorldTiles(string dir, string start) { this.dir = dir; this.start = start; }

        // ------------------------------------------------------------------ reading

        /// <summary>The files written since, by this copy or another.</summary>
        void Look()
        {
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.GetFiles(dir, start + "*.map"))
            {
                if (!seen.Add(file)) continue;
                try
                {
                    using var f = Open(file);
                    using var r = new BinaryReader(f);
                    var magic = r.ReadBytes(Magic.Length);
                    if (magic.Length != Magic.Length) continue;
                    bool ours = true;
                    for (int i = 0; i < Magic.Length; i++) ours &= magic[i] == Magic[i];
                    if (!ours || r.ReadInt32() != Format) continue;
                    int n = r.ReadInt32();
                    var got = new List<((Kind, int, int, int) key, int length, ulong hash)>(n);
                    for (int i = 0; i < n; i++) got.Add((((Kind)r.ReadByte(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32()), r.ReadInt32(), r.ReadUInt64()));
                    long at = f.Position;
                    foreach (var g in got)
                    {
                        if (g.length < 0 || at + g.length > f.Length) break;
                        if (!index.ContainsKey(g.key)) index[g.key] = new Entry { file = file, at = at, length = g.length, hash = g.hash };
                        at += g.length;
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }

        static FileStream Open(string file) => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

        /// <summary>The records there are, unpacked side by side; one that is gone or spoilt is as if it had never been.</summary>
        Dictionary<(Kind kind, int a, int b, int c), T> Read<T>(List<(Kind kind, int a, int b, int c)> keys, Func<BinaryReader, T> unpack)
        {
            var found = new ConcurrentDictionary<(Kind, int, int, int), T>();
            var from = new List<((Kind, int, int, int) key, Entry entry)>();
            foreach (var key in keys) if (index.TryGetValue(key, out var e)) from.Add((key, e));
            var bytes = new byte[from.Count][];
            var files = new Dictionary<string, List<int>>();
            for (int i = 0; i < from.Count; i++)
            {
                if (!files.TryGetValue(from[i].entry.file, out var list)) files[from[i].entry.file] = list = new List<int>();
                list.Add(i);
            }
            foreach (var file in files)
                try
                {
                    file.Value.Sort((p, q) => from[p].entry.at.CompareTo(from[q].entry.at));
                    using (var f = Open(file.Key))
                        foreach (int i in file.Value)
                        {
                            var b = new byte[from[i].entry.length];
                            f.Position = from[i].entry.at;
                            for (int got = 0; got < b.Length;)
                            {
                                int more = f.Read(b, got, b.Length - got);
                                if (more <= 0) throw new EndOfStreamException();
                                got += more;
                            }
                            bytes[i] = b;
                        }
                    IslandMap.PlaceUsed(file.Key);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            Parallel.For(0, from.Count, MapThreads.Options, i =>
            {
                if (bytes[i] == null || IslandMap.Fnv(bytes[i], 0, -1) != from[i].entry.hash) return;
                try
                {
                    using var r = new BinaryReader(new BufferedStream(new DeflateStream(new MemoryStream(bytes[i], false), CompressionMode.Decompress), 1 << 16));
                    found[from[i].key] = unpack(r);
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException) { }
            });
            foreach (var f in from) if (!found.ContainsKey(f.key)) index.Remove(f.key);
            return new Dictionary<(Kind, int, int, int), T>(found);
        }

        /// <summary>The window's tiles, rocks and harbours that are kept. A harbour in <paramref name="plans"/> stands already: where
        /// the kept land was dug for another plan of it, nothing within <paramref name="reach"/> is taken. Worker thread.</summary>
        public Window Take(int tileX, int tileZ, MapData at, IEnumerable<Port> ports, Dictionary<int, HarborDistrict> plans, float reach)
        {
            var w = new Window();
            lock (this)
            {
                try { saving.Wait(); } catch (AggregateException) { }
                Look();
                var keys = new List<(Kind kind, int a, int b, int c)>();
                foreach (var port in ports) keys.Add((Kind.Port, port.id, 0, 0));
                var kept = Read(keys, r => (HarborDistrict)MapBlob.Read(r, typeof(HarborDistrict)));
                var other = new List<Port>();
                foreach (var port in ports)
                {
                    if (!kept.TryGetValue((Kind.Port, port.id, 0, 0), out var plan)) continue;
                    if (!plans.TryGetValue(port.id, out var stands)) plans[port.id] = plan;
                    else if (!Bytes(plan).AsSpan().SequenceEqual(Bytes(stands))) other.Add(port);
                }
                bool Fits(float x, float z, float side)
                {
                    foreach (var port in other)
                        if (port.site.x > x - reach && port.site.x < x + side + reach && port.site.z > z - reach && port.site.z < z + side + reach) return false;
                    return true;
                }
                float tileSide = Nodes * at.cellSize;
                keys.Clear();
                for (int k = 0; k < w.tiles.Length; k++) if (Fits((tileX + k % Across) * tileSide, (tileZ + k / Across) * tileSide, tileSide)) keys.Add((Kind.Tile, tileX + k % Across, tileZ + k / Across, 0));
                foreach (var t in Read(keys, UnpackTile))
                {
                    w.tiles[(t.Key.b - tileZ) * Across + t.Key.a - tileX] = t.Value;
                    w.had++;
                }
                keys.Clear();
                foreach (var key in index.Keys) if (key.kind == Kind.Rock && RockSkin.Wanted(at, key.a, key.b, key.c) && Fits(key.b * RockSkin.TileSide, key.c * RockSkin.TileSide, RockSkin.TileSide)) keys.Add(key);
                foreach (var r in Read(keys, r => (List<Rock>)MapBlob.Read(r, typeof(List<Rock>)))) RockSkin.Put(at, r.Key.a, r.Key.b, r.Key.c, r.Value);
            }
            for (int z = 0; z < Across; z++)
                for (int x = 0; x < Across; x++)
                {
                    bool make = false;
                    for (int j = Math.Max(0, z - 1); j <= Math.Min(Across - 1, z + 1); j++)
                        for (int i = Math.Max(0, x - 1); i <= Math.Min(Across - 1, x + 1); i++) make |= w.tiles[j * Across + i] == null;
                    w.soil[z * Across + x] = make;
                }
            for (int k = 0; k < w.plants.Length; k++) if (w.tiles[k] == null) w.plants[k] = new List<IslandFlora.Instance>();
            return w;
        }

        static byte[] Bytes(HarborDistrict plan)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true)) MapBlob.Write(w, plan, typeof(HarborDistrict));
            return ms.ToArray();
        }

        // ------------------------------------------------------------------ writing

        /// <summary>What the window made goes to the disk, in the background. Not its outermost tiles: there the land sinks and
        /// the ground past the edge is not known; nor the squares <paramref name="leave"/> names (a corner and the side, world m).</summary>
        public void Keep(Window w, int tileX, int tileZ, MapData at, float[,] heights, byte[] control, int controlSide, IEnumerable<HarborDistrict> districts, Func<float, float, float, bool> leave)
        {
            HashSet<(Kind, int, int, int)> had;   // a tile not taken for its harbour's sake stays as it is there
            lock (this) had = new HashSet<(Kind, int, int, int)>(index.Keys);
            var parts = new List<((Kind kind, int a, int b, int c) key, Action<BinaryWriter> pack)>();
            float side = Nodes * at.cellSize;
            for (int z = 1; z < Across - 1; z++)
                for (int x = 1; x < Across - 1; x++)
                {
                    int k = z * Across + x;
                    if (w.tiles[k] != null || had.Contains((Kind.Tile, tileX + x, tileZ + z, 0)) || leave((tileX + x) * side, (tileZ + z) * side, side)) continue;
                    var tile = new Tile { heights = new ushort[Fine * Fine], soil = new byte[Layers * Soil * Soil], plants = w.plants[k].ToArray() };
                    for (int j = 0; j < Fine; j++) for (int i = 0; i < Fine; i++) tile.heights[j * Fine + i] = IslandMap.Step(heights[z * Fine + j, x * Fine + i]);
                    for (int l = 0; l < Layers; l++)
                        for (int j = 0; j < Soil; j++)
                            for (int i = 0; i < Soil; i++)
                                tile.soil[(l * Soil + j) * Soil + i] = control[(l >> 2) * controlSide * controlSide * 4 + ((z * Soil + j) * controlSide + x * Soil + i) * 4 + (l & 3)];
                    float cx = at.origin + x * Nodes * at.cellSize, cz = at.origin + z * Nodes * at.cellSize;
                    for (int q = 0; q < tile.plants.Length; q++) { tile.plants[q].x -= cx; tile.plants[q].z -= cz; }
                    parts.Add(((Kind.Tile, tileX + x, tileZ + z, 0), o => PackTile(o, tile)));
                }
            lock (this)
            {
                foreach (var r in RockSkin.Kept(at))
                    if (!index.ContainsKey((Kind.Rock, r.kind, r.x, r.z)) && !leave(r.x * RockSkin.TileSide, r.z * RockSkin.TileSide, RockSkin.TileSide)) parts.Add(((Kind.Rock, r.kind, r.x, r.z), o => MapBlob.Write(o, r.rocks, typeof(List<Rock>))));
                if (parts.Count == 0) return;
                foreach (var d in districts) if (!had.Contains((Kind.Port, d.portId, 0, 0))) parts.Add(((Kind.Port, d.portId, 0, 0), o => MapBlob.Write(o, d, typeof(HarborDistrict))));
                saving = saving.ContinueWith(_ =>
                {
                    MapThreads.InBackground();
                    try { Write(parts); }
                    catch (Exception e) { Debug.LogWarning($"[Tiles] not written: {e.GetType().Name}: {e.Message}"); }
                }, TaskScheduler.Default);
            }
        }

        void Write(List<((Kind kind, int a, int b, int c) key, Action<BinaryWriter> pack)> parts)
        {
            var t = System.Diagnostics.Stopwatch.StartNew();
            var packed = new byte[parts.Count][];
            Parallel.For(0, parts.Count, MapThreads.Options, i =>
            {
                using var ms = new MemoryStream();
                using (var z = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
                using (var o = new BinaryWriter(new BufferedStream(z, 1 << 16))) parts[i].pack(o);
                packed[i] = ms.ToArray();
            });
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, $"{start}{Guid.NewGuid():N}.map"), tmp = file + ".tmp";
            long size;
            using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            using (var o = new BinaryWriter(f))
            {
                o.Write(Magic); o.Write(Format); o.Write(parts.Count);
                for (int i = 0; i < packed.Length; i++)
                {
                    var key = parts[i].key;
                    o.Write((byte)key.kind); o.Write(key.a); o.Write(key.b); o.Write(key.c);
                    o.Write(packed[i].Length); o.Write(IslandMap.Fnv(packed[i], 0, -1));
                }
                foreach (var p in packed) o.Write(p);
                size = f.Length;
            }
            File.Move(tmp, file);
            int tiles = 0, rocks = 0;
            foreach (var p in parts) { if (p.key.kind == Kind.Tile) tiles++; else if (p.key.kind == Kind.Rock) rocks++; }
            Debug.Log(FormattableString.Invariant($"[Tiles] {tiles} tiles and {rocks} of rock written, {size / 1048576f:F1} MB in {t.ElapsedMilliseconds} ms ({Path.GetFileName(file)})"));
            IslandMap.TrimPlaces(dir);
        }

        /// <summary>The writing begun is done (the checks).</summary>
        public void Finish() { Task t; lock (this) t = saving; t.Wait(); }

        // ------------------------------------------------------------------ a tile

        static void PackTile(BinaryWriter w, Tile t)
        {
            // each height less the plane through its three neighbours before it, the low bytes apart from the high ones
            var bytes = new byte[Fine * Fine * 2];
            for (int z = 0, at = 0; z < Fine; z++)
                for (int x = 0; x < Fine; x++, at++)
                {
                    int left = x > 0 ? t.heights[at - 1] : 0, under = z > 0 ? t.heights[at - Fine] : 0, corner = x > 0 && z > 0 ? t.heights[at - Fine - 1] : 0;
                    int d = (short)(t.heights[at] - (left + under - corner)), v = (d << 1) ^ (d >> 31);
                    bytes[at] = (byte)v; bytes[Fine * Fine + at] = (byte)(v >> 8);
                }
            w.Write(bytes);
            w.Write(t.soil);
            MapBlob.Write(w, t.plants, typeof(IslandFlora.Instance[]));
        }

        static void Fill(BinaryReader r, byte[] to)
        {
            for (int got = 0; got < to.Length;)
            {
                int more = r.Read(to, got, to.Length - got);
                if (more <= 0) throw new EndOfStreamException("a tile ends early");
                got += more;
            }
        }

        /// <summary>The window is made: its tiles' arrays go to the next one (that a tile was kept can still be asked).</summary>
        internal static void Done(Window w)
        {
            foreach (var t in w.tiles) if (t != null) { Reuse.Give(ref t.heights); Reuse.Give(ref t.soil); }
        }

        static Tile UnpackTile(BinaryReader r)
        {
            var t = new Tile { heights = Reuse.Take<ushort>(Fine * Fine), soil = Reuse.Take<byte>(Layers * Soil * Soil) };
            var bytes = Reuse.Take<byte>(Fine * Fine * 2);
            Fill(r, bytes);
            Fill(r, t.soil);
            for (int z = 0, at = 0; z < Fine; z++)
                for (int x = 0; x < Fine; x++, at++)
                {
                    int left = x > 0 ? t.heights[at - 1] : 0, under = z > 0 ? t.heights[at - Fine] : 0, corner = x > 0 && z > 0 ? t.heights[at - Fine - 1] : 0;
                    int v = bytes[at] | bytes[Fine * Fine + at] << 8;
                    t.heights[at] = unchecked((ushort)(((v >> 1) ^ -(v & 1)) + left + under - corner));
                }
            Reuse.Give(ref bytes);
            t.plants = (IslandFlora.Instance[])MapBlob.Read(r, typeof(IslandFlora.Instance[]));
            return t;
        }

        // ------------------------------------------------------------------ into a window

        /// <summary>The kept heights over those of the window. <paramref name="sink"/>: under water at its edge, as WorldTerrain.Compose has it.</summary>
        internal static void Lay(Window w, float[,] heights, float minH, float span, bool sink)
        {
            float rim = WorldTerrain.Rim * (float)Fine / Nodes;
            int last = Across * Fine;
            Parallel.For(0, Across * Across, MapThreads.Options, k =>
            {
                var t = w.tiles[k];
                if (t == null) return;
                int z0 = k / Across * Fine, x0 = k % Across * Fine;
                bool edge = sink && (z0 == 0 || x0 == 0 || z0 == last - Fine || x0 == last - Fine);
                for (int j = 0, at = 0; j < Fine; j++)
                    for (int i = 0; i < Fine; i++, at++)
                    {
                        float h = t.heights[at] / IslandMap.LeanSteps;
                        if (edge)
                        {
                            int off = Math.Min(Math.Min(x0 + i, z0 + j), Math.Min(last - x0 - i, last - z0 - j));
                            if (off < rim) h = IslandMap.Step((Math.Min(h * span + minH, WorldTerrain.Sunk(h * span + minH, off / rim)) - minH) / span) / IslandMap.LeanSteps;
                        }
                        heights[z0 + j, x0 + i] = h;
                    }
            });
        }

        internal static void LaySoil(Window w, byte[] control, int side)
        {
            if (side != Across * Soil) throw new InvalidOperationException("the ground's layers are not by the tiles");
            Parallel.For(0, Across * Across, MapThreads.Options, k =>
            {
                var t = w.tiles[k];
                if (t == null) return;
                int z0 = k / Across * Soil, x0 = k % Across * Soil;
                for (int l = 0; l < Layers; l++)
                    for (int j = 0; j < Soil; j++)
                        for (int i = 0; i < Soil; i++)
                            control[(l >> 2) * side * side * 4 + ((z0 + j) * side + x0 + i) * 4 + (l & 3)] = t.soil[(l * Soil + j) * Soil + i];
            });
        }

        /// <summary>The kept plants join the window's; none where its land is sunk.</summary>
        internal static void LayPlants(Window w, MapData m, List<IslandFlora.Instance> to)
        {
            float most = m.size * 0.5f - (WorldTerrain.Rim + 1) * m.cellSize;
            for (int k = 0; k < w.tiles.Length; k++)
            {
                if (w.tiles[k] == null) continue;
                float cx = m.origin + k % Across * Nodes * m.cellSize, cz = m.origin + k / Across * Nodes * m.cellSize;
                foreach (var kept in w.tiles[k].plants)
                {
                    var p = kept;
                    p.x += cx; p.z += cz;
                    if (Math.Abs(p.x) < most && Math.Abs(p.z) < most) to.Add(p);
                }
            }
        }
    }
}
