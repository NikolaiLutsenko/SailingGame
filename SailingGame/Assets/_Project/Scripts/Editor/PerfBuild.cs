using System.IO;
using SailingGame.Core;
using SailingGame.UI.Toolkit;
using UnityEditor;
using UnityEditor.Build;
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
        const string ShaderDiagnosticsDir = "Builds/ShaderDiagnostics";
        const string ShaderPresetCheckDir = "Builds/ShaderPresetCheck";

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

        [MenuItem("SailingGame/Build Game (Mono)")]
        public static void BuildMono() =>
            Build(GraphicsTestSceneBuilder.GameScenePath, "Builds/GameMono", "SailingGame → Create Game Scene", false, false, mono: true);

        [MenuItem("SailingGame/Build Scripts Only (Mono)")]
        public static void BuildMonoScripts() =>
            Build(GraphicsTestSceneBuilder.GameScenePath, "Builds/GameMono", "SailingGame → Create Game Scene", false, true, mono: true);

        [MenuItem("SailingGame/Build Shader Diagnostics")]
        public static void BuildShaderDiagnostics() =>
            Build(GraphicsTestSceneBuilder.GameScenePath, ShaderDiagnosticsDir, "SailingGame → Create Game Scene", true, false, true);

        /// <summary>
        /// From the command line (editor closed): Unity.exe -batchmode -quit -projectPath … -executeMethod
        /// SailingGame.EditorTools.PerfBuild.BuildBatch [-mono | -il2cpp] [-dev] [-scripts]
        /// [-quality medium|above-medium|high|low|presets] [-usedShaders &lt;list&gt;: a test build]
        /// [-shaderDiagnostics | -shaderPresetCheck]. Quality restrictions apply to data builds.
        /// -shaderDiagnostics builds a development player and exports its shader variant matrix.
        /// -dev builds a development build into Builds/GameDev (the
        /// GPU timers of CloudGpuTimers work only there). Exits with 1 on failure.
        /// IL2CPP is the default. Mono puts its player in Builds/GameMono or Builds/GameDevMono.
        /// </summary>
        public static void BuildBatch()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            bool shaderPresetCheck = System.Array.IndexOf(args, "-shaderPresetCheck") >= 0;
            bool shaderDiagnostics = shaderPresetCheck || System.Array.IndexOf(args, "-shaderDiagnostics") >= 0;
            bool dev = shaderDiagnostics || System.Array.IndexOf(args, "-dev") >= 0;
            bool scriptsOnly = System.Array.IndexOf(args, "-scripts") >= 0;
            bool mono = System.Array.IndexOf(args, "-mono") >= 0;
            if (mono && System.Array.IndexOf(args, "-il2cpp") >= 0)
            {
                Debug.LogError("Choose either -mono or -il2cpp.");
                EditorApplication.Exit(1);
                return;
            }
            int qualityArg = System.Array.IndexOf(args, "-quality");
            int buildQuality = GraphicsPresets.Free;
            if (qualityArg >= 0)
            {
                if (qualityArg + 1 < args.Length)
                    buildQuality = GraphicsPresets.ParseBuildQuality(args[qualityArg + 1]);
                if (buildQuality == GraphicsPresets.Free || scriptsOnly || shaderDiagnostics ||
                    System.Array.LastIndexOf(args, "-quality") != qualityArg)
                {
                    Debug.LogError("Use one -quality medium|above-medium|high|low|presets on a data build.");
                    EditorApplication.Exit(1);
                    return;
                }
            }
            if (shaderDiagnostics && scriptsOnly)
            {
                Debug.LogError("Shader diagnostics and preset checks need a player data build and cannot be used with -scripts.");
                EditorApplication.Exit(1);
                return;
            }

            int usedArg = System.Array.IndexOf(args, "-usedShaders");
            if (usedArg >= 0 && (scriptsOnly || shaderDiagnostics || usedArg + 1 >= args.Length || !File.Exists(args[usedArg + 1])))
            {
                Debug.LogError("-usedShaders takes the list's file and goes with a data build.");
                EditorApplication.Exit(1);
                return;
            }
            usedShaders = usedArg >= 0 ? args[usedArg + 1] : null;

            string outputDir = shaderPresetCheck ? ShaderPresetCheckDir : shaderDiagnostics ? ShaderDiagnosticsDir : dev ? "Builds/GameDev" : "Builds/Game";
            if (mono) outputDir += "Mono";
            bool ok = Build(GraphicsTestSceneBuilder.GameScenePath, outputDir, "SailingGame → Create Game Scene", dev, scriptsOnly,
                shaderDiagnostics, shaderPresetCheck, buildQuality, mono);
            EditorApplication.Exit(ok ? 0 : 1);
        }

        static string usedShaders;   // -usedShaders: a test build (UsedShaders)

        static bool Build(string scenePath, string outputDir, string createMenu, bool dev, bool scriptsOnly,
            bool shaderDiagnostics = false, bool shaderPresetCheck = false, int buildQuality = GraphicsPresets.Free,
            bool mono = false)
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
            if (!scriptsOnly && scenePath == GraphicsTestSceneBuilder.GameScenePath)
            {
                if (!Application.isBatchMode && !UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                    return false;
                GraphicsTestSceneBuilder.EnsureGameScenes();
                GraphicsTestSceneBuilder.BuildUiKitScene();
            }
            if (!File.Exists(scenePath))
            {
                if (Application.isBatchMode) Debug.LogError($"Build Game: no scene {scenePath}");
                else EditorUtility.DisplayDialog("Build Game", $"Create the game scene first ({createMenu}).", "OK");
                return false;
            }

            // A Mono build of before #250 in the folder: its code cannot be patched, and its files must not stay beside the new ones
            string playerDir = Path.GetDirectoryName(exe);
            string monoRuntime = Path.Combine(playerDir, "MonoBleedingEdge");
            string playerData = Path.Combine(playerDir, Path.GetFileNameWithoutExtension(ExeName) + "_Data");
            if (!mono && Directory.Exists(monoRuntime))
            {
                if (scriptsOnly)
                {
                    string msg = $"Build Scripts Only: {Path.GetDirectoryName(exe)} holds an old Mono build. Run Build Game first.";
                    if (Application.isBatchMode) Debug.LogError(msg);
                    else EditorUtility.DisplayDialog("Build Scripts Only", msg, "OK");
                    return false;
                }
                // the player only: battles, replays, captains, quick starts and logs lie beside it and stay
                if (Directory.Exists(playerData)) Directory.Delete(playerData, true);
                Directory.Delete(monoRuntime, true);
                Debug.Log($"Build Game: the old Mono player in {Path.GetDirectoryName(exe)} is removed");
            }

            string playerCode = mono ? Path.Combine(playerData, "Managed", "Assembly-CSharp.dll")
                : Path.Combine(playerDir, "GameAssembly.dll");
            if (mono && File.Exists(Path.Combine(playerDir, "GameAssembly.dll")))
            {
                Debug.LogError($"Build Game (Mono): {playerDir} contains an IL2CPP player. Use a separate Mono output folder.");
                return false;
            }
            if (scriptsOnly && (!File.Exists(exe) || !File.Exists(playerCode)))
            {
                string msg = $"Build Scripts Only: no complete player in {playerDir}. Run a data build with the same backend first.";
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
                IslandArtBuilder.EnsureFarWoods();
                IslandArtBuilder.EnsureSliceMeans();    // the beds of another rock: mean colours read once   // M19.24: new trees' leaves, grass tufts
                if (IslandArtBuilder.EnsureTerrainArrays(false) == null) Debug.LogWarning("Build Game: no terrain texture arrays — the islands fall back to URP Terrain/Lit");

                DialArtBaker.Ensure();   // the weather dials' pictures
                HudPanelBuilder.Ensure();   // the HUD's panel (UI Toolkit, #293): holds its shaders for the build
                SoundBankBuilder.Rebuild();   // new WAVs into the bank: its import hook runs on a delayCall, too late in batch mode

                ShipPsoList(projectRoot);
                SetBuildQualityAsset(buildQuality);
                UsedShaders.Take(usedShaders);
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
                scenes = scenePath == GraphicsTestSceneBuilder.GameScenePath
                    ? new[] { scenePath, SailingGame.World.WorldSceneLoader.ScenePath, UiKitGallery.ScenePath }
                    : new[] { scenePath },
                locationPathName = Path.Combine(outDir, ExeName),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = dev ? BuildOptions.Development : BuildOptions.None,
            };
            if (scriptsOnly) options.options |= BuildOptions.BuildScriptsOnly;
            if (shaderDiagnostics)
            {
                // Re-run the content callbacks even when Unity could reuse the previous player data.
                options.options |= BuildOptions.CleanBuildCache;
                options.extraScriptingDefines = shaderPresetCheck
                    ? new[] { "SAILINGGAME_SHADER_DIAGNOSTICS", "SAILINGGAME_SHADER_PRESET_CHECK" }
                    : new[] { "SAILINGGAME_SHADER_DIAGNOSTICS" };
            }
            var target = NamedBuildTarget.Standalone;
            var backend = mono ? ScriptingImplementation.Mono2x : ScriptingImplementation.IL2CPP;
            var previousBackend = PlayerSettings.GetScriptingBackend(target);
            BuildReport report;
            try
            {
                if (previousBackend != backend) PlayerSettings.SetScriptingBackend(target, backend);
                Debug.Log($"[Build Backend] {backend}: {options.locationPathName}");
                report = shaderDiagnostics ? ShaderVariantBuildReport.Build(options, shaderPresetCheck)
                    : ShaderVariantBuildReport.BuildQualityPlayer(options, buildQuality);
            }
            finally
            {
                if (previousBackend != backend) PlayerSettings.SetScriptingBackend(target, previousBackend);
                UsedShaders.Done();
            }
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

        // This Resources dependency invalidates cached player data when the stripping rules change.
        static void SetBuildQualityAsset(int quality)
        {
            if (SetDataMark(GraphicsPresets.ResourceName, quality.ToString(System.Globalization.CultureInfo.InvariantCulture), quality == GraphicsPresets.Free))
                Debug.Log($"[Build Quality] Player data profile: {quality}");
        }

        /// <summary>A small text in the player's data: with another one the data is packed, and its shaders sorted out, anew.</summary>
        /// <returns>it is another one than before</returns>
        internal static bool SetDataMark(string name, string content, bool usual)
        {
            const string generated = "Assets/_Project/Generated";
            const string folder = generated + "/BuildQuality";
            const string resources = folder + "/Resources";
            string path = resources + "/" + name + ".txt";
            if (File.Exists(path) ? File.ReadAllText(path) == content : usual) return false;

            if (!AssetDatabase.IsValidFolder(generated)) AssetDatabase.CreateFolder("Assets/_Project", "Generated");
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(generated, "BuildQuality");
            if (!AssetDatabase.IsValidFolder(resources)) AssetDatabase.CreateFolder(folder, "Resources");
            File.WriteAllText(path, content);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return true;
        }

        /// <summary>
        /// The newest pipeline-state list recorded with -tracePso in a game build into
        /// StreamingAssets/PSO, if newer than the one there: the build warms those states up at start (PsoCache, M15.8).
        /// </summary>
        static void ShipPsoList(string projectRoot)
        {
            string shipDir = Path.Combine(Application.dataPath, "StreamingAssets", Core.PsoCache.Folder);
            foreach (string build in new[] { "Builds/Game", "Builds/GameDev", "Builds/GameMono", "Builds/GameDevMono" })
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
