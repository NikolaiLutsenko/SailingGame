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
            Build(GraphicsTestSceneBuilder.GameScenePath, "Builds/Game", "SailingGame → Create Game Scene");

        static void Build(string scenePath, string outputDir, string createMenu)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play mode first, then build.");
                return;
            }
            if (!File.Exists(scenePath))
            {
                EditorUtility.DisplayDialog("Build Game", $"Create the game scene first ({createMenu}).", "OK");
                return;
            }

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
                options = BuildOptions.None,
            };
            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            if (summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"Game built in {summary.totalTime.TotalSeconds:F0} s: {options.locationPathName}");
                EditorUtility.RevealInFinder(options.locationPathName);
            }
            else
            {
                Debug.LogError($"Game build failed: {summary.result}, {summary.totalErrors} errors (see the console).");
            }
        }
    }
}
