using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Menu: SailingGame → Build Perf Test. Builds the graphics test scene as a Windows .exe (release, not development,
    /// so the numbers are what a player gets) into SailingGame/Builds/PerfTest. Run it, sail around ~30 s, press Esc;
    /// the perf log is written to Builds/PerfTest/Logs/perf.log. SailingGame → Build Perf Test (HMS Victory) does the same
    /// with the Victory test scene into Builds/PerfTest_Victory.
    /// </summary>
    public static class PerfBuild
    {
        const string ExeName = "SailingGame.exe";

        [MenuItem("SailingGame/Build Perf Test")]
        public static void Build() =>
            Build("Assets/_Project/Scenes/GraphicsTest.unity", "Builds/PerfTest", "SailingGame → Create Graphics Test Scene");

        /// <summary>The same perf build around HMS Victory, into Builds/PerfTest_Victory (its own perf.log).</summary>
        [MenuItem("SailingGame/Build Perf Test (HMS Victory)")]
        public static void BuildVictory() =>
            Build("Assets/_Project/Scenes/VictoryTest.unity", "Builds/PerfTest_Victory", "SailingGame → Create HMS Victory Test Scene");

        static void Build(string scenePath, string outputDir, string createMenu)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play mode first, then build.");
                return;
            }
            if (!File.Exists(scenePath))
            {
                EditorUtility.DisplayDialog("Build Perf Test", $"Create the test scene first ({createMenu}).", "OK");
                return;
            }

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projectRoot, outputDir);
            Directory.CreateDirectory(outDir);
            // Fresh log for every build
            string oldLog = Path.Combine(outDir, "Logs", "perf.log");
            if (File.Exists(oldLog)) File.Delete(oldLog);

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
                Debug.Log($"Perf test built in {summary.totalTime.TotalSeconds:F0} s: {options.locationPathName}");
                EditorUtility.RevealInFinder(options.locationPathName);
            }
            else
            {
                Debug.LogError($"Perf test build failed: {summary.result}, {summary.totalErrors} errors (see the console).");
            }
        }
    }
}
