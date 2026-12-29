using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SailingGame.Ocean;
using SailingGame.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace SailingGame.EditorTools
{
    public static partial class GraphicsTestSceneBuilder
    {
        internal static readonly string[] GameScenePaths = { GameScenePath, WorldSceneLoader.ScenePath };
        const string WorldRecordPath = "Library/GameWorldBuild.json";

        [Serializable]
        sealed class WorldRecord
        {
            public string inputs, scene;
            public BuildAsset[] assets;
        }

        internal static void EnsureGameScenes() => CreateIncrementally();

        static void RegisterGameScenes()
        {
            if (EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).SequenceEqual(GameScenePaths))
                return;
            EditorBuildSettings.scenes = Array.ConvertAll(GameScenePaths, path => new EditorBuildSettingsScene(path, true));
        }

        public static void BuildWorldBatch()
        {
            try
            {
                EnsureWorldScene();
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        internal static void EnsureWorldScene(bool force = false)
        {
            string path = WorldSceneLoader.ScenePath;
            string inputs = WorldInputs();
            WorldRecord previous = null;
            if (File.Exists(WorldRecordPath))
            {
                try { previous = JsonUtility.FromJson<WorldRecord>(File.ReadAllText(WorldRecordPath)); }
                catch (ArgumentException) { }
            }
            if (!force && previous != null && previous.inputs == inputs && File.Exists(path) &&
                previous.scene == FileStamp(path) && DependenciesExist(previous.assets))
            {
                Debug.Log("[WorldBuild] Unchanged");
                return;
            }

            File.Delete(WorldRecordPath);
            var timer = Stopwatch.StartNew();
            Debug.Log($"[WorldBuild] Rebuilding ({(force ? "requested" : previous == null ? "record missing" : previous.inputs != inputs ? "inputs changed" : "output changed")})");
            var existing = SceneManager.GetSceneByPath(path);
            if (existing.IsValid() && existing.isLoaded)
            {
                if (existing.isDirty) throw new InvalidOperationException($"Close or save {path} before rebuilding it.");
                EditorSceneManager.CloseScene(existing, true);
            }
            var scene = NewBuildScene(out var previousScene);
            try
            {
                GeneratedAssets.EnsureFolder(Path.GetDirectoryName(path).Replace('\\', '/'));
                GeneratedAssets.EnsureFolder("Assets/_Project/Materials");
                var shader = Shader.Find("SailingGame/Ocean");
                if (shader == null) throw new InvalidOperationException("Shader 'SailingGame/Ocean' not found.");
                FillWorld(shader);
                if (!EditorSceneManager.SaveScene(scene, path)) throw new IOException($"Could not save {path}");
                EnsureWorldSceneGuid(path);
                var record = new WorldRecord
                {
                    inputs = WorldInputs(),
                    scene = FileStamp(path),
                    assets = BuildDependencies(path),
                };
                File.WriteAllText(WorldRecordPath + ".tmp", JsonUtility.ToJson(record));
                File.Move(WorldRecordPath + ".tmp", WorldRecordPath);
                Debug.Log($"[WorldBuild] Built in {timer.Elapsed.TotalSeconds:F2} s");
            }
            finally
            {
                CloseBuildScene(scene, previousScene);
            }
        }

        // Unity can discard an orphaned .meta on a clean checkout. Assign the scene's
        // deterministic GUID after the scene file exists, before registering it with the editor.
        static void EnsureWorldSceneGuid(string path)
        {
            string guid = GeneratedAssets.GuidFor(path);
            if (AssetDatabase.AssetPathToGUID(path) == guid) return;
            File.WriteAllText(path + ".meta",
                $"fileFormatVersion: 2\nguid: {guid}\nDefaultImporter:\n  externalObjects: {{}}\n");
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            if (AssetDatabase.AssetPathToGUID(path) != guid)
                throw new IOException($"Could not assign the generated scene GUID for {path}");
        }

        static string WorldInputs()
        {
            var hash = new Hash128();
            hash.Append(Application.unityVersion);
            const string project = "Assets/_Project/";
            foreach (string file in new[]
            {
                "Scripts/Editor/GraphicsTestSceneBuilder.World.cs", "Scripts/Editor/IslandArtBuilder.cs",
                "Scripts/World/IslandMap.cs", "Shaders/Ocean.shader", "Shaders/IslandTerrain.shader",
                "Art/Ports/StoneAndTimberQuayL.glb",
                "Art/Ports/StoneQuaySegment.glb", "Art/Ports/TimberPierSegment.glb",
                "Art/Ports/HarborFittings.glb",
                "Art/Ports/PolyHavenTimberBay.glb", "Art/Ports/FaluBoathouse.glb",
                "Art/Ports/PolyHavenBarrels.glb", "Art/Ports/PolyHavenCrate.glb",
            })
                hash.Append(FileStamp(project + file, true));
            AppendDirectory(ref hash, project + "Art/Islands/Textures");
            return hash.ToString();
        }

        static Material SaveWorldMaterial(Material desired, string path)
        {
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(desired, path);
                return desired;
            }
            EditorUtility.CopySerialized(desired, existing);
            EditorUtility.SetDirty(existing);
            Object.DestroyImmediate(desired);
            return existing;
        }

        static void FillWorld(Shader oceanShader)
        {
            // --- Ocean ---
            // Always recreate the material so it picks up the shader's current defaults
            var oceanMat = SaveWorldMaterial(new Material(oceanShader), OceanMaterialPath);

            var ocean = new GameObject("Ocean");
            var fft = ocean.AddComponent<OceanFFT>();
            fft.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(OceanComputePath);
            if (fft.compute == null) Debug.LogError($"Ocean compute shader not found at {OceanComputePath}");
            fft.heightScale = 0.85f;   // 2026-12-07: waves 15% lower
            fft.windSpeed = WindSpeed; // fresh breeze: ~1 m waves, right for a low-freeboard rowing frigate
            ocean.AddComponent<OceanSurface>();
            var oceanRenderer = ocean.GetComponent<MeshRenderer>();
            oceanRenderer.sharedMaterial = oceanMat;
            oceanRenderer.shadowCastingMode = ShadowCastingMode.Off;

            // --- Islands: a new map each battle, placed around the ships (World/IslandMap, MECHANICS.md M19) ---
            const string TerrainMaterialPath = "Assets/_Project/Materials/IslandTerrain.mat";
            var islandsGo = new GameObject("Islands");
            var islandMap = islandsGo.AddComponent<SailingGame.World.IslandMap>();
            islandMap.quayPreviewModel = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/_Project/Art/Ports/StoneAndTimberQuayL.glb");
            islandMap.stoneQuaySegment = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Ports/StoneQuaySegment.glb");
            islandMap.timberPierSegment = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Ports/TimberPierSegment.glb");
            islandMap.harborFittings = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Ports/HarborFittings.glb");
            islandMap.harborTimberBay = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Ports/PolyHavenTimberBay.glb");
            islandMap.harborBoathouse = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Ports/FaluBoathouse.glb");
            islandMap.harborBarrels = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Ports/PolyHavenBarrels.glb");
            islandMap.harborCrate = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Art/Ports/PolyHavenCrate.glb");
            var terrainShader = Shader.Find("Universal Render Pipeline/Terrain/Lit");
            if (terrainShader != null)
            {
                // Instancing variants on: the terrain is drawn instanced (IslandMap: drawInstanced) and the project strips
                // instancing variants no material uses — without this the build drew the land flat at the sea floor,
                // only the water's shallow colour showed where the islands were (2026-12-09)
                var terrainMat = new Material(terrainShader) { enableInstancing = true };
                // The slopes' light from the terrain's own normal map, per pixel: the inspector sets this keyword from
                // _EnableInstancedPerPixelNormal, a material made by script did not get it (2026-12-09, the user: "the
                // sunny and the shaded side of a high island are exactly the same colour")
                terrainMat.SetFloat("_EnableInstancedPerPixelNormal", 1f);
                terrainMat.EnableKeyword("_TERRAIN_INSTANCED_PERPIXEL_NORMAL");
                islandMap.terrainMaterial = SaveWorldMaterial(terrainMat, TerrainMaterialPath);
            }
            else Debug.LogWarning("Shader 'Universal Render Pipeline/Terrain/Lit' not found: the islands use Unity's default terrain material");
            // Textures, terrain layers, trees, bushes and rocks (MECHANICS.md M19.6)
            IslandArtBuilder.Setup(islandsGo, islandMap, islandMap.terrainMaterial);
        }
    }
}
