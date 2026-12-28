using System;
using System.IO;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The career map's fine picture, kept beside the saves (MECHANICS.md M22.7, #327), so it is painted once. The name holds
    /// the world, the engravings and the hash of the map's code: changed ones are painted anew. The last <see cref="Kept"/> stay.
    /// </summary>
    static class CareerChartFile
    {
        const int Kept = 5;      // as many as the save slots; 43 MB each
        const int Magic = 0x31544843;
        const int Head = 4 * 4;

        /// <summary>Of the map's code and the engravings.</summary>
        public static ulong Hash(string code, byte[][] engravings)
        {
            ulong h = 14695981039346656037UL;
            foreach (char c in code ?? "") Add(ref h, c);
            foreach (var e in engravings) { Add(ref h, e.Length); foreach (byte b in e) Add(ref h, b); }
            return h;
        }

        static void Add(ref ulong h, int v) { h ^= (uint)v; h *= 1099511628211UL; }
        static void Add(ref ulong h, float v) => Add(ref h, BitConverter.SingleToInt32Bits(v));

        public static string PathFor(string folder, WorldData w, int size, ulong hash)
        {
            ulong h = hash;
            Add(ref h, w.seed); Add(ref h, size); Add(ref h, w.size);
            foreach (var i in w.islands) { Add(ref h, (int)i.type); Add(ref h, (int)i.seed); Add(ref h, (int)((ulong)i.seed >> 32)); Add(ref h, i.x); Add(ref h, i.z); Add(ref h, i.radius); }
            foreach (float v in w.mainland) Add(ref h, v);
            if (w.shores != null) foreach (var r in w.shores) foreach (float v in r) Add(ref h, v);
            foreach (var i in w.islands) if (i.foot != null) foreach (byte b in i.foot) Add(ref h, b);
            if (w.floor != null) foreach (char c in w.floor) Add(ref h, c);
            return Path.Combine(folder, $"{w.seed}_{h:x16}.chart");
        }

        /// <summary>Null: none, or a bad one. Any thread.</summary>
        public static byte[] Read(string path, int size, out WorldMapPainter.Rose rose)
        {
            rose = default;
            if (path == null || !File.Exists(path)) return null;
            try
            {
                byte[] packed;
                using (var f = new BinaryReader(File.OpenRead(path)))
                {
                    int length = Bc1.Length(size);
                    if (f.BaseStream.Length != Head + length || f.ReadInt32() != Magic) return null;
                    rose = new WorldMapPainter.Rose { x = f.ReadSingle(), z = f.ReadSingle(), radius = f.ReadSingle() };
                    packed = f.ReadBytes(length);
                    if (packed.Length != length) return null;
                }
                try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                return packed;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Career] the kept map: {e.Message}");
                return null;
            }
        }

        /// <summary>Written aside and then named, so a half of it is never read. Any thread.</summary>
        public static void Write(string path, byte[] packed, WorldMapPainter.Rose rose)
        {
            if (path == null) return;
            try
            {
                var dir = Directory.CreateDirectory(Path.GetDirectoryName(path));
                string part = $"{path}.{Guid.NewGuid():N}.tmp";
                using (var f = new BinaryWriter(File.Create(part)))
                {
                    f.Write(Magic); f.Write(rose.x); f.Write(rose.z); f.Write(rose.radius);
                    f.Write(packed);
                }
                if (File.Exists(path)) File.Delete(part);   // another copy of the game was sooner
                else File.Move(part, path);
                foreach (var f in dir.GetFiles("*.tmp")) if (DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromHours(1)) f.Delete();
                var all = dir.GetFiles("*.chart");
                Array.Sort(all, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                for (int i = Kept; i < all.Length; i++) all[i].Delete();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"[Career] the map is not kept: {e.Message}"); }
        }
    }
}
