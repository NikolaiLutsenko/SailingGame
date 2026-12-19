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
            Build(GraphicsTestSceneBuilder.GameScenePath, "Builds/Game", "SailingGame → Create Game Scene", false, false);

        /// <summary>
        /// Recompiles the code into the existing Builds/Game, data left as it was: only for changes in code. Changed
        /// assets, scenes, shaders or serialized fields need Build Game.
        /// </summary>
        [MenuItem("SailingGame/Build Scripts Only")]
        public static void BuildScripts() =>
            Build(GraphicsTestSceneBuilder.GameScenePath, "Builds/Game", "SailingGame → Create Game Scene", false, true);

        /// <summary>
        /// From the command line (editor closed): Unity.exe -batchmode -quit -projectPath … -executeMethod
        /// SailingGame.EditorTools.PerfBuild.BuildBatch [-dev] [-scripts]. -scripts is Build Scripts Only.
        /// -dev builds a development build into Builds/GameDev (the
        /// GPU timers of CloudGpuTimers work only there). Exits with 1 on failure.
        /// #250, a trial: -il2cpp builds the same game with the IL2CPP scripting backend (needs the C++ build tools) into
        /// Builds/GameIl2cpp, to measure against the Mono build in Builds/Game; the project's own setting is put back.
        /// </summary>
        public static void BuildBatch()
        {
            bool dev = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-dev") >= 0;
            bool scriptsOnly = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-scripts") >= 0;
            bool il2cpp = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-il2cpp") >= 0;
            var standalone = UnityEditor.Build.NamedBuildTarget.Standalone;
            var wasBackend = PlayerSettings.GetScriptingBackend(standalone);
            var wasStripping = PlayerSettings.GetManagedStrippingLevel(standalone);
            var wasConfig = PlayerSettings.GetIl2CppCompilerConfiguration(standalone);
            bool ok;
            try
            {
                if (il2cpp)
                {
                    PlayerSettings.SetScriptingBackend(standalone, ScriptingImplementation.IL2CPP);
                    PlayerSettings.SetIl2CppCompilerConfiguration(standalone, Il2CppCompilerConfiguration.Release);
                    // nothing of the game's code cut away: types found by name and by reflection stay
                    PlayerSettings.SetManagedStrippingLevel(standalone, ManagedStrippingLevel.Minimal);
                }
                ok = Build(GraphicsTestSceneBuilder.GameScenePath, il2cpp ? "Builds/GameIl2cpp" : dev ? "Builds/GameDev" : "Builds/Game", "SailingGame → Create Game Scene", dev, scriptsOnly);
            }
            finally
            {
                if (il2cpp)
                {
                    PlayerSettings.SetScriptingBackend(standalone, wasBackend);
                    PlayerSettings.SetManagedStrippingLevel(standalone, wasStripping);
                    PlayerSettings.SetIl2CppCompilerConfiguration(standalone, wasConfig);
                }
            }
            EditorApplication.Exit(ok ? 0 : 1);
        }

        static bool Build(string scenePath, string outputDir, string createMenu, bool dev, bool scriptsOnly)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play mode first, then build.");
                return false;
            }
            // This copy's game (or an arena run) holds the .exe open: the build would fail only at its very end
            string exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Application.dataPath), outputDir, ExeName));
            if (IsRunning(exe))
            {
                string msg = $"Build Game: {exe} is running (the game or an arena run). Close it first: the build cannot overwrite it.";
                if (Application.isBatchMode) Debug.LogError(msg);
                else EditorUtility.DisplayDialog("Build Game", msg, "OK");
                return false;
            }
            if (!File.Exists(scenePath))
            {
                if (Application.isBatchMode) Debug.LogError($"Build Game: no scene {scenePath}");
                else EditorUtility.DisplayDialog("Build Game", $"Create the game scene first ({createMenu}).", "OK");
                return false;
            }

            if (scriptsOnly && !File.Exists(exe))
            {
                string msg = $"Build Scripts Only: no {exe}. Run Build Game first.";
                if (Application.isBatchMode) Debug.LogError(msg);
                else EditorUtility.DisplayDialog("Build Scripts Only", msg, "OK");
                return false;
            }

            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            // a scripts-only build does not repack data, so nothing to prepare
            if (!scriptsOnly)
            {
                // the terrain's texture arrays are not in git (~110 MB): made from the PNGs if missing or stale
                IslandArtBuilder.EnsureFloraExtras();
                IslandArtBuilder.EnsureSliceMeans();    // the beds of another rock: mean colours read once   // M19.24: new trees' leaves, grass tufts
                if (IslandArtBuilder.EnsureTerrainArrays(false) == null) Debug.LogWarning("Build Game: no terrain texture arrays — the islands fall back to URP Terrain/Lit");

                DialArtBaker.Ensure();   // the weather dials' pictures
                SoundBankBuilder.Rebuild();   // new WAVs into the bank: its import hook runs on a delayCall, too late in batch mode

                ShipPsoList(projectRoot);
            }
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
            if (scriptsOnly) options.options |= BuildOptions.BuildScriptsOnly;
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

        /// <summary>
        /// The newest pipeline-state list recorded with -tracePso (Builds/Game/PSO or Builds/GameDev/PSO) into
        /// StreamingAssets/PSO, if newer than the one there: the build warms those states up at start (PsoCache, M15.8).
        /// </summary>
        static void ShipPsoList(string projectRoot)
        {
            string shipDir = Path.Combine(Application.dataPath, "StreamingAssets", Core.PsoCache.Folder);
            foreach (string build in new[] { "Builds/Game", "Builds/GameDev" })
            {
                string dir = Path.Combine(projectRoot, build, Core.PsoCache.Folder);
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "*" + Core.PsoCache.Extension))
                {
                    string to = Path.Combine(shipDir, Path.GetFileName(file));
                    if (File.Exists(to) && File.GetLastWriteTimeUtc(to) >= File.GetLastWriteTimeUtc(file)) continue;
                    Directory.CreateDirectory(shipDir);
                    File.Copy(file, to, true);
                    Debug.Log($"[PSO] shipped list updated from {build}: {Path.GetFileName(file)} ({new FileInfo(file).Length / 1024} KB)");
                }
            }
            AssetDatabase.Refresh();
        }

        /// <summary>Whether a process runs from exactly this .exe; the game of another copy of the project does not count.</summary>
        static bool IsRunning(string exePath)
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
            {
                try
                {
                    if (string.Equals(Path.GetFullPath(p.MainModule.FileName), exePath, System.StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (System.Exception) { }   // exiting, or not ours to read: not this build's game
                finally { p.Dispose(); }
            }
            return false;
        }
    }
}
