using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Menu: SailingGame → Build Perf Test. Builds the graphics test scene as a Windows .exe (release, not development,
    /// so the numbers are what a player gets) into SailingGame/Builds/PerfTest. Run it, sail around ~30 s, press Esc;
    /// the perf log is written to Builds/PerfTest/Logs/perf.log.
    /// </summary>
    public static class PerfBuild
    {
        const string ScenePath = "Assets/_Project/Scenes/GraphicsTest.unity";
        const string OutputDir = "Builds/PerfTest";
        const string ExeName = "SailingGame.exe";

        [MenuItem("SailingGame/Build Perf Test")]
        public static void Build()
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play mode first, then build.");
                return;
            }
            if (!File.Exists(ScenePath))
            {
                EditorUtility.DisplayDialog("Build Perf Test", "Create the graphics test scene first (SailingGame → Create Graphics Test Scene).", "OK");
                return;
            }

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string outDir = Path.Combine(projectRoot, OutputDir);
            Directory.CreateDirectory(outDir);
            // Fresh log for every build
            string oldLog = Path.Combine(outDir, "Logs", "perf.log");
            if (File.Exists(oldLog)) File.Delete(oldLog);

            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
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
