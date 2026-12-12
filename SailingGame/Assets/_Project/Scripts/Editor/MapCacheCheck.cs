using System.IO;
using SailingGame.World;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// The game's map cache checked without the game (MECHANICS.md M11.9): an island map and an ice map made, written,
    /// read back and compared field by field; times and sizes in the log.
    /// Unity.exe -batchmode -quit -projectPath … -executeMethod SailingGame.EditorTools.MapCacheCheck.Run [-mapSeed N]
    /// </summary>
    public static class MapCacheCheck
    {
        [MenuItem("SailingGame/Check Map Cache")]
        public static void Run()
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, "-mapSeed");
            int seed = i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int s) ? s : 404;
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "MapCacheCheck");
            Directory.CreateDirectory(dir);
            bool ok = true;
            foreach (bool ice in new[] { false, true })
            {
                string r = IslandMap.GameCacheSelfTest(seed, ice, dir);
                Debug.Log("[MapCacheCheck] " + r);
                ok &= r.Contains("fields identical") && !r.Contains("DIFFER");
            }
            Debug.Log(ok ? "[MapCacheCheck] OK" : "[MapCacheCheck] FAILED");
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
