using System.IO;
using SailingGame.World;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// The career's islands as battle maps (MECHANICS.md M22.8): made, stored, read back and compared; times and sizes in the log.
    /// Unity.exe -batchmode -quit -projectPath … -executeMethod SailingGame.EditorTools.PlaceCacheCheck.Run
    /// </summary>
    public static class PlaceCacheCheck
    {
        /// <summary>The same land from two windows compared, layer by layer (#375).</summary>
        [MenuItem("SailingGame/Check Career Seams")]
        public static void Seams()
        {
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "PlaceSeams");
            Directory.CreateDirectory(dir);
            Debug.Log("[PlaceSeams] " + IslandMap.PlaceSeams(1, dir));
            Directory.Delete(dir, true);
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>A window of kept tiles against the same one made whole (#375).</summary>
        [MenuItem("SailingGame/Check Career Tiles")]
        public static void Tiles()
        {
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "PlaceTiles");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            Debug.Log("[PlaceTiles] " + IslandMap.PlaceTiles(1, dir));
            Directory.Delete(dir, true);
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        [MenuItem("SailingGame/Check Career Places")]
        public static void Run()
        {
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "PlaceCacheCheck");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            string r = IslandMap.PlaceSelfTest(1, dir);
            Debug.Log("[PlaceCacheCheck] " + r);
            Directory.Delete(dir, true);
            if (Application.isBatchMode) EditorApplication.Exit(r.StartsWith("OK") ? 0 : 1);
        }
    }
}
