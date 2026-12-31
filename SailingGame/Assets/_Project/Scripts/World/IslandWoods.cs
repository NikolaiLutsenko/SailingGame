using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SailingGame.MapGen;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The trees of the career's islands (#382, MECHANICS.md M22.15): set out once for a whole island by its own terrain, with the rules of
    /// a battle's map (IslandFlora.Scatter). The window over the world and the woods past its edge take the same list, so a tree is the same
    /// one — its place, kind, size and turn in the queue — whatever window shows it, and nothing changes as the window moves.
    /// </summary>
    internal static class IslandWoods
    {
        internal sealed class Grove
        {
            /// <summary>The island's middle in the world, m; the trees are counted from it.</summary>
            public float x, z;
            public IslandFlora.Instance[] trees;
        }

        static readonly object gate = new object();
        static readonly Dictionary<int, object> making = new Dictionary<int, object>();
        static readonly Dictionary<int, Grove> made = new Dictionary<int, Grove>();
        static WorldData of;

        /// <summary>Any worker: an island's trees, made when first asked for.</summary>
        /// <param name="terrain">the island's own map; not changed</param>
        /// <param name="file">where they are kept, so that the largest island's million are not set out at each start; null: nowhere</param>
        internal static Grove Of(WorldData world, int index, MapGenSettings st, IslandFlora.Settings plants, string file, Func<MapData> terrain)
        {
            object mine;
            lock (gate)
            {
                if (of != world) { made.Clear(); making.Clear(); of = world; }
                if (made.TryGetValue(index, out var there)) return there;
                if (!making.TryGetValue(index, out mine)) making[index] = mine = new object();
            }
            lock (mine)
            {
                lock (gate) if (of == world && made.TryGetValue(index, out var there)) return there;
                var grove = Read(file, world, index, st) ?? Make(world, index, st, plants, file, terrain());
                lock (gate) if (of == world) made[index] = grove;
                return grove;
            }
        }

        /// <summary>The trees of these islands about a place of the world.</summary>
        internal static List<IslandFlora.Instance> Within(IEnumerable<int> islands, float x, float z, Func<int, Grove> of)
        {
            var list = new List<IslandFlora.Instance>();
            foreach (int i in islands)
            {
                var g = of(i);
                foreach (var t in g.trees) { var tree = t; tree.x += g.x - x; tree.z += g.z - z; list.Add(tree); }
            }
            return list;
        }

        /// <summary>The others are forgotten.</summary>
        internal static void Keep(HashSet<int> near)
        {
            lock (gate)
                foreach (int i in new List<int>(made.Keys)) if (!near.Contains(i)) made.Remove(i);
        }

        static Grove Make(WorldData world, int index, MapGenSettings st, IslandFlora.Settings plants, string file, MapData own)
        {
            var t = Stopwatch.StartNew();
            var p = world.islands[index];
            float cell = WorldTerrain.Cell(st);
            // the island as a window has it (WorldTerrain.Compose): the world's seed and numbers of the cells, the one owner of its land
            var map = new MapData
            {
                seed = WorldTerrain.SeedOf(world), theme = own.theme, style = MapStyle.MainIsland, windAng = world.windAng, resolution = own.resolution, cellSize = cell,
                size = (own.resolution - 1) * cell, origin = -((own.resolution - 1) / 2) * cell, noiseX = WorldTerrain.Node(p.x, st) * cell, noiseZ = WorldTerrain.Node(p.z, st) * cell, world = true,
                height = own.height, biome = (byte[])own.biome.Clone(), talus = own.talus, channel = own.channel, owner = Array.ConvertAll(own.owner, o => o >= 0 ? 0 : -1),
            };
            map.islands.AddRange(own.islands);
            var trees = IslandMap.TreesOf(map, plants);
            if (file != null)
                try
                {
                    string temp = $"{file}.{Guid.NewGuid():N}.tmp";
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using (var s = File.Create(temp)) s.Write(MemoryMarshal.AsBytes(trees.AsSpan()));
                    if (File.Exists(file)) File.Delete(temp); else File.Move(temp, file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"[Woods] island {index} not kept: {e.Message}"); }
            Debug.Log(FormattableString.Invariant($"[Woods] island {index}: {trees.Length} trees in {t.ElapsedMilliseconds} ms"));
            return new Grove { x = map.noiseX, z = map.noiseZ, trees = trees };
        }

        /// <summary>As written by <see cref="Make"/>, by the same code (its version is in the file's name); null: not there, or not whole.</summary>
        static Grove Read(string file, WorldData world, int index, MapGenSettings st)
        {
            if (file == null || !File.Exists(file)) return null;
            try
            {
                using var s = File.OpenRead(file);
                int one = Marshal.SizeOf<IslandFlora.Instance>();
                if (s.Length % one != 0) return null;
                var trees = new IslandFlora.Instance[s.Length / one];
                var left = MemoryMarshal.AsBytes(trees.AsSpan());
                while (left.Length > 0)
                {
                    int got = s.Read(left);
                    if (got <= 0) return null;
                    left = left.Slice(got);
                }
                IslandMap.PlaceUsed(file);
                var p = world.islands[index];
                float cell = WorldTerrain.Cell(st);
                return new Grove { x = WorldTerrain.Node(p.x, st) * cell, z = WorldTerrain.Node(p.z, st) * cell, trees = trees };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }
    }
}
