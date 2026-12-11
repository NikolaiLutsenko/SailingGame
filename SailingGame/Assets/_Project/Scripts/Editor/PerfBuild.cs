using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Menu: SailingGame → Build Game. Builds the game scene as a Windows .exe (release, not development, so the
    /// numbers are what a player gets) into SailingGame/Builds/Game; the perf log goes to Builds/Game/Logs/perf.log.
    /// </summary>
    public static class PerfBuild
    {
        const string ExeName = "SailingGame.exe";

        /// <summary>The game (Game scene: ship choice at the start) into Builds/Game.</summary>
        [MenuItem("SailingGame/Build Game")]
        public static void Build() =>
            Build(GraphicsTestSceneBuilder.GameScenePath, "Builds/Game", "SailingGame → Create Game Scene", false);

        /// <summary>
        /// From the command line (editor closed): Unity.exe -batchmode -quit -projectPath … -executeMethod
        /// SailingGame.EditorTools.PerfBuild.BuildBatch [-dev]. -dev builds a development build into Builds/GameDev (the
        /// GPU timers of CloudGpuTimers work only there). Exits with 1 on failure.
        /// </summary>
        public static void BuildBatch()
        {
            bool dev = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-dev") >= 0;
            bool ok = Build(GraphicsTestSceneBuilder.GameScenePath, dev ? "Builds/GameDev" : "Builds/Game", "SailingGame → Create Game Scene", dev);
            EditorApplication.Exit(ok ? 0 : 1);
        }

        static bool Build(string scenePath, string outputDir, string createMenu, bool dev)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play mode first, then build.");
                return false;
            }
            if (!File.Exists(scenePath))
            {
                if (Application.isBatchMode) Debug.LogError($"Build Game: no scene {scenePath}");
                else EditorUtility.DisplayDialog("Build Game", $"Create the game scene first ({createMenu}).", "OK");
                return false;
            }

            // the terrain's texture arrays are not in git (~110 MB): made from the PNGs if missing or stale
            IslandArtBuilder.EnsureFloraExtras();
            IslandArtBuilder.EnsureSliceMeans();    // the beds of another rock: mean colours read once   // M19.24: new trees' leaves, grass tufts
            if (IslandArtBuilder.EnsureTerrainArrays(false) == null) Debug.LogWarning("Build Game: no terrain texture arrays — the islands fall back to URP Terrain/Lit");

            DialArtBaker.Ensure();   // the weather dials' pictures
            SoundBankBuilder.Rebuild();   // new WAVs into the bank: its import hook runs on a delayCall, too late in batch mode

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projectRoot, outputDir);
            Directory.CreateDirectory(outDir);
            // Fresh log for every build; the last build's is kept beside it (perf_<its date>.log) to compare with
            string oldLog = Path.Combine(outDir, "Logs", "perf.log");
            if (File.Exists(oldLog))
            {
                string kept = Path.Combine(outDir, "Logs", "perf_" + File.GetLastWriteTime(oldLog).ToString("yyyyMMdd_HHmmss") + ".log");
                if (File.Exists(kept)) File.Delete(oldLog);
                else File.Move(oldLog, kept);
            }

            var options = new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = Path.Combine(outDir, ExeName),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = dev ? BuildOptions.Development : BuildOptions.None,
            };
            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            if (summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"Game built in {summary.totalTime.TotalSeconds:F0} s: {options.locationPathName}");
                if (!Application.isBatchMode) EditorUtility.RevealInFinder(options.locationPathName);
                return true;
            }
            Debug.LogError($"Game build failed: {summary.result}, {summary.totalErrors} errors (see the console).");
            return false;
        }
    }
}
