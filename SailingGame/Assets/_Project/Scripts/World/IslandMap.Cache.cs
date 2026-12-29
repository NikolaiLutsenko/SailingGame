using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// The arena's map pool (MECHANICS.md M20.10, issue 96): a map asked for by seed is read from a file on disk when one
    /// is there, else made as always and written for the next copy. Only the arena's rules-only mode (LogicOnly) and only
    /// when the arena sets <see cref="CacheDir"/>: the game never reads or writes these files.
    ///
    /// The file keeps exactly what a battle reads in LogicOnly (Apply): the 16 m map (heights, biomes, its numbers), the
    /// bots' sea chart and the arena's grid of heights — raw bits, so a map read gives the same battle as a map made.
    /// Arrays are split into byte planes (and the grid's heights into differences) before Deflate: lossless.
    /// </summary>
    public partial class IslandMap
    {
        /// <summary>Folder of the arena's map files (ArenaData/_maps); null = no cache, as in the game.</summary>
        public static string CacheDir;

        /// <summary>Raise when the file's layout or what goes into it changes: old files are then never read.</summary>
        const int CacheFormat = 3;   // #341: the sea chart samples the updated TerrainDetail heights.
        static readonly byte[] CacheMagic = Encoding.ASCII.GetBytes("SGMAPC\r\n");
        const int CacheEnd = 0x454E4421;

        static uint settingsHash;
        static MapGenSettings hashedSettings;

        /// <summary>
        /// The file for this map, or null when there is no cache. The name holds everything that changes what is made:
        /// the generator's version, this file's layout, the grid's resolution, the generator's settings (hashed) and
        /// -noEco. Main thread (JsonUtility).
        /// </summary>
        string CachePath(int s, MapGenSettings st, int hr)
        {
            if (CacheDir == null || !LogicOnly || KeepFine || nextIce) return null;
            if (!ReferenceEquals(st, hashedSettings) || settingsHash == 0)
            {
                ulong h = Fnv(Encoding.UTF8.GetBytes(JsonUtility.ToJson(st)), 0, -1);
                settingsHash = (uint)(h ^ (h >> 32)) | 1u;
                hashedSettings = st;
            }
            return Path.Combine(CacheDir, $"v{MapData.GeneratorVersion}_f{CacheFormat}_hr{hr}_s{settingsHash:x8}{(noEco ? "_noeco" : "")}_{s}.bin");
        }

        /// <summary>Worker thread: the map from its file, or made and written (24 copies may want one map at once).</summary>
        static Built BuildCached(string path, int seed, MapGenSettings s, int hr, int ar, int blur, IslandFlora.Settings? flora, BuildProgress p)
        {
            var t = Stopwatch.StartNew();
            bool had = File.Exists(path);
            string why = had ? "bad file" : "none yet";
            Built b = null;
            try { if (had) b = ReadCache(path, seed, hr); }
            catch (System.Exception e) { why = "bad file, " + e.GetType().Name + ": " + e.Message; }
            if (b != null)
            {
                b.seconds = (float)t.Elapsed.TotalSeconds;
                b.stages = $"read from the arena's map cache in {t.ElapsedMilliseconds} ms ({Path.GetFileName(path)})";
                p.Step("", 1f);
                return b;
            }
            b = Build(seed, s, hr, ar, blur, flora, p);
            string wrote;
            try { wrote = WriteCache(path, seed, hr, b, had); }
            catch (System.Exception e) { wrote = "not written: " + e.GetType().Name + ": " + e.Message; }
            b.stages += $" cache ({why}): {wrote}";
            return b;
        }

        // ------------------------------------------------------------------ the file

        static string WriteCache(string path, int seed, int hr, Built b, bool replaceBad)
        {
            var map = b.map;
            byte[] payload;
            using (var ms = new MemoryStream())
            {
                using (var z = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
                using (var w = new BinaryWriter(z))
                {
                    w.Write(map.seed); w.Write(map.version); w.Write((int)map.style); w.Write((int)map.theme);
                    w.Write(map.resolution); w.Write(map.cellSize); w.Write(map.size); w.Write(map.origin);
                    w.Write(map.generationSeconds); w.Write(map.windAng); w.Write(map.startNear);
                    w.Write(map.rias); w.Write(map.necks); w.Write(map.bars);
                    w.Write(map.playerX); w.Write(map.playerZ); w.Write(map.enemyX); w.Write(map.enemyZ); w.Write(map.startsFound);
                    // the islands only as far as the logs and the arena read them (their count, kind, place, size)
                    w.Write(map.islands.Count);
                    foreach (var isl in map.islands)
                    {
                        w.Write(isl.id); w.Write((int)isl.type); w.Write(isl.x); w.Write(isl.z);
                        w.Write(isl.radius); w.Write(isl.peak); w.Write(isl.crater);
                    }
                    WriteArray(w, map.height, 4);
                    WriteArray(w, map.biome, 1);
                    w.Write(b.minH); w.Write(b.maxH);
                    w.Write(b.navRes); w.Write(b.navCell);
                    WriteArray(w, b.nav, 4);
                    w.Write(b.fineRes);
                    WriteFine(w, b.fine);
                    w.Write(b.needles);
                    w.Write(CacheEnd);
                }
                payload = ms.ToArray();
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = $"{path}.{System.Diagnostics.Process.GetCurrentProcess().Id}.{System.Guid.NewGuid():N}.tmp";
            using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            using (var w = new BinaryWriter(f))
            {
                w.Write(CacheMagic); w.Write(CacheFormat); w.Write(MapData.GeneratorVersion); w.Write(seed); w.Write(hr);
                w.Write((long)payload.Length); w.Write(Fnv(payload, 0, payload.Length));
                w.Write(payload);
            }
            if (replaceBad) { try { File.Delete(path); } catch (IOException) { } }
            try { File.Move(tmp, path); }   // whole or not at all: a reader never sees a half-written file
            catch (IOException)
            {
                try { File.Delete(tmp); } catch (IOException) { }
                return File.Exists(path) ? "another copy wrote it first" : "not written (the move failed)";
            }
            return $"written, {payload.Length / 1048576f:F1} MB";
        }

        static Built ReadCache(string path, int seed, int hr)
        {
            byte[] all = File.ReadAllBytes(path);
            int head = CacheMagic.Length + 4 * 4 + 8 + 8;
            if (all.Length < head) return null;
            for (int i = 0; i < CacheMagic.Length; i++) if (all[i] != CacheMagic[i]) return null;
            int at = CacheMagic.Length;
            int format = System.BitConverter.ToInt32(all, at), version = System.BitConverter.ToInt32(all, at + 4);
            int fSeed = System.BitConverter.ToInt32(all, at + 8), fHr = System.BitConverter.ToInt32(all, at + 12);
            long length = System.BitConverter.ToInt64(all, at + 16);
            ulong hash = System.BitConverter.ToUInt64(all, at + 24);
            if (format != CacheFormat || version != MapData.GeneratorVersion || fSeed != seed || fHr != hr) return null;
            if (length != all.Length - head || Fnv(all, head, (int)length) != hash) return null;
            using (var z = new DeflateStream(new MemoryStream(all, head, (int)length), CompressionMode.Decompress))
            using (var r = new BinaryReader(z))
            {
                var map = new MapData
                {
                    seed = r.ReadInt32(), version = r.ReadInt32(), style = (MapStyle)r.ReadInt32(), theme = (MapTheme)r.ReadInt32(),
                    resolution = r.ReadInt32(), cellSize = r.ReadSingle(), size = r.ReadSingle(), origin = r.ReadSingle(),
                    generationSeconds = r.ReadSingle(), windAng = r.ReadSingle(), startNear = r.ReadSingle(),
                    rias = r.ReadInt32(), necks = r.ReadInt32(), bars = r.ReadInt32(),
                    playerX = r.ReadSingle(), playerZ = r.ReadSingle(), enemyX = r.ReadSingle(), enemyZ = r.ReadSingle(), startsFound = r.ReadBoolean(),
                };
                int islands = r.ReadInt32();
                for (int i = 0; i < islands; i++)
                    map.islands.Add(new Island
                    {
                        id = r.ReadInt32(), type = (IslandArchetype)r.ReadInt32(), x = r.ReadSingle(), z = r.ReadSingle(),
                        radius = r.ReadSingle(), peak = r.ReadSingle(), crater = r.ReadSingle(),
                    });
                map.height = ReadArray<float>(r, 4);
                map.biome = ReadArray<byte>(r, 1);
                var b = new Built { map = map };
                b.minH = r.ReadSingle(); b.maxH = r.ReadSingle();
                b.navRes = r.ReadInt32(); b.navCell = r.ReadSingle();
                b.nav = ReadArray<float>(r, 4);
                b.fineRes = r.ReadInt32();
                b.fine = ReadFine(r);
                b.needles = r.ReadInt32();
                if (r.ReadInt32() != CacheEnd || map.seed != seed || map.height.Length != map.resolution * map.resolution
                    || b.fine.Length != b.fineRes * b.fineRes || b.nav.Length != b.navRes * b.navRes) return null;
                return b;
            }
        }

        /// <summary>An array as its byte planes (every element's byte 0, then every byte 1, …): smooth numbers pack far better.</summary>
        static void WriteArray(BinaryWriter w, System.Array a, int size)
        {
            if (a == null) { w.Write(-1); return; }
            int n = a.Length;
            w.Write(n);
            var raw = new byte[n * size];
            System.Buffer.BlockCopy(a, 0, raw, 0, raw.Length);
            if (size > 1)
            {
                var planes = new byte[raw.Length];
                for (int k = 0; k < size; k++)
                {
                    int o = k * n;
                    for (int i = 0; i < n; i++) planes[o + i] = raw[i * size + k];
                }
                raw = planes;
            }
            w.Write(raw);
        }

        static T[] ReadArray<T>(BinaryReader r, int size) where T : struct
        {
            int n = r.ReadInt32();
            if (n < 0) return null;
            byte[] raw = ReadExactly(r, n * size);
            if (size > 1)
            {
                var back = new byte[raw.Length];
                for (int k = 0; k < size; k++)
                {
                    int o = k * n;
                    for (int i = 0; i < n; i++) back[i * size + k] = raw[o + i];
                }
                raw = back;
            }
            var a = new T[n];
            System.Buffer.BlockCopy(raw, 0, a, 0, raw.Length);
            return a;
        }

        /// <summary>The grid of heights (0…32766): each value as the difference from the one before (wrapping, exact), in byte planes.</summary>
        static void WriteFine(BinaryWriter w, ushort[] fine)
        {
            if (fine == null) { w.Write(-1); return; }
            var d = new ushort[fine.Length];
            ushort prev = 0;
            for (int i = 0; i < fine.Length; i++) { d[i] = unchecked((ushort)(fine[i] - prev)); prev = fine[i]; }
            WriteArray(w, d, 2);
        }

        static ushort[] ReadFine(BinaryReader r)
        {
            var d = ReadArray<ushort>(r, 2);
            if (d == null) return null;
            ushort prev = 0;
            for (int i = 0; i < d.Length; i++) { prev = unchecked((ushort)(prev + d[i])); d[i] = prev; }
            return d;
        }

        static byte[] ReadExactly(BinaryReader r, int count)
        {
            byte[] buf = r.ReadBytes(count);
            if (buf.Length != count) throw new EndOfStreamException("the map file ends early");
            return buf;
        }

        /// <summary>FNV-1a, 64 bits (count −1 = to the end).</summary>
        internal static ulong Fnv(byte[] data, int from, int count)
        {
            ulong h = 14695981039346656037UL;
            int end = count < 0 ? data.Length : from + count;
            for (int i = from; i < end; i++) { h ^= data[i]; h *= 1099511628211UL; }
            return h;
        }
    }
}
