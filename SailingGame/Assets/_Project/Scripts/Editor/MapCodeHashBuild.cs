using System.IO;
using SailingGame.World;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// After every build: the hash of the map code (IslandMap.HashMapCode) into the game's data folder, MapCodeHash.txt.
    /// The game's map cache (MECHANICS.md M11.9) keys its files by it: a build with other map code never reads the maps
    /// an older one wrote. Without the file the game keeps no map cache.
    /// </summary>
    public class MapCodeHashBuild : IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report)
        {
            string exe = report.summary.outputPath;
            string dataDir = Path.Combine(Path.GetDirectoryName(exe) ?? ".", Path.GetFileNameWithoutExtension(exe) + "_Data");
            string hash = IslandMap.HashMapCode(Path.Combine(Application.dataPath, "_Project", "Scripts"));
            if (!Directory.Exists(dataDir) || hash == null)
            {
                Debug.LogWarning($"[Build] map code hash not written ({dataDir}): the game keeps no map cache");
                return;
            }
            File.WriteAllText(Path.Combine(dataDir, IslandMap.CodeHashFile), hash);
            Debug.Log($"[Build] map code hash {hash} → {IslandMap.CodeHashFile}");
        }
    }
}
