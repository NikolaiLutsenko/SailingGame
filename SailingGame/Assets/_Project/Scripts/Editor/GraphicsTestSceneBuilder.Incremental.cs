using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.UI;
using SailingGame.Wind;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace SailingGame.EditorTools
{
    public static partial class GraphicsTestSceneBuilder
    {
        const string SceneCachePath = "Library/GameSceneBuild.json";

        [Serializable]
        sealed class SceneCache
        {
            public string common, scene, ropes;
            public string[] ships, assets;
        }

        static void CreateIncrementally(bool force = false, bool ask = false)
        {
            var watch = Stopwatch.StartNew();
            var profiles = AllShips;
            var previous = ReadSceneCache();
            string common = CommonInputs();
            string[] inputs = ShipInputs(profiles);
            var changed = new HashSet<string>(StringComparer.Ordinal);
            string reason = null;
            if (force) reason = "requested from menu";
            else if (!File.Exists(ScenePath)) reason = "scene missing";
            else if (previous?.ships == null || previous.ships.Length != profiles.Length) reason = "cache missing or invalid";
            else if (previous.common != common) reason = "shared inputs changed";
            else if (previous.scene != FileStamp(ScenePath)) reason = "saved scene changed";
            else if (previous.assets == null || previous.assets.Any(path => !File.Exists(path))) reason = "scene assets missing";
            else
                for (int i = 0; i < profiles.Length; i++)
                    if (previous.ships[i] != inputs[i]) changed.Add(profiles[i].name);

            bool ropesChanged = previous?.ropes != FileStamp(SailRopeLeadsBuilder.OutputPath);
            if (reason == null && changed.Count == 0 && !ropesChanged)
            {
                Debug.Log($"[CreateBatch] Unchanged; {watch.Elapsed.TotalSeconds:F2} s");
                return;
            }

            Scene scene = default;
            ShipSelectWindow window = null;
            if (reason == null)
            {
                scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                window = SceneWindow(scene);
                if (!MatchesProfiles(window, profiles) || !SharedShipMaterialsExist())
                    reason = "scene ship references or shared materials missing";
            }

            var stage = Stopwatch.StartNew();
            bool baked = false;
            void BakeRopes(ShipSelectWindow selection, bool all)
            {
                if (!MatchesProfiles(selection, profiles))
                    throw new InvalidOperationException("The scene does not contain the expected ship entries.");
                Debug.Log($"[CreateBatch] Scene generation: {stage.Elapsed.TotalSeconds:F2} s");
                stage.Restart();
                common = CommonInputs();
                inputs = ShipInputs(profiles); // generators may have corrected import settings
                var sources = RopeSources(profiles, common, inputs, all ? null : changed);
                SailRopeLeadsBuilder.BuildFor(selection, sources, all);
                Debug.Log($"[CreateBatch] Rope inputs and points: {stage.Elapsed.TotalSeconds:F2} s");
                baked = true;
            }
            if (reason != null)
            {
                Debug.Log($"[CreateBatch] Full rebuild ({reason}): {string.Join(", ", profiles.Select(p => p.name))}");
                Create(ask, built => BakeRopes(SceneWindow(built), true));
                if (!baked) return; // the interactive scene builder can be cancelled
            }
            else
            {
                // A failure must leave the previous cache invalid even if the scene has not yet been saved.
                File.Delete(SceneCachePath);
                Debug.Log($"[CreateBatch] Incremental: {string.Join(", ", profiles.Where(p => changed.Contains(p.name)).Select(p => p.name))}");
                var references = new SceneAssetReferences();
                foreach (var root in scene.GetRootGameObjects())
                {
                    var hull = root.GetComponent<ShipHull>();
                    if (hull == null || !changed.Contains(hull.shipClass)) references.Capture(root);
                }
                ReplaceShips(scene, window, profiles, changed);
                references.Validate();
                BakeRopes(window, ropesChanged);
                if (scene.isDirty && !EditorSceneManager.SaveScene(scene))
                    throw new IOException($"Could not save {ScenePath}");
            }
            SaveSceneCache(common, inputs);
            Debug.Log($"[CreateBatch] Complete; {watch.Elapsed.TotalSeconds:F2} s");
        }

        static ShipSelectWindow SceneWindow(Scene scene) =>
            scene.GetRootGameObjects().Select(go => go.GetComponent<ShipSelectWindow>()).FirstOrDefault(window => window != null);

        static bool MatchesProfiles(ShipSelectWindow window, ShipProfile[] profiles) =>
            window != null && window.battle != null && window.battle.dummy != null && window.shipCamera != null &&
            window.ships.Length == profiles.Length &&
            window.ships.Select((entry, i) => entry != null && entry.player != null && entry.enemy1 != null &&
                entry.enemy2 != null && entry.ally != null && entry.player.GetComponent<ShipHull>()?.shipClass == profiles[i].name)
                .All(matches => matches);

        static bool SharedShipMaterialsExist() => AssetDatabase.LoadAssetAtPath<Material>(AimOverlayMaterialPath) != null &&
            AssetDatabase.LoadAssetAtPath<Material>(DropletMaterialPath) != null &&
            AssetDatabase.LoadAssetAtPath<Material>(MistMaterialPath) != null;

        static void ReplaceShips(Scene scene, ShipSelectWindow window, ShipProfile[] profiles, HashSet<string> changed)
        {
            if (changed.Count == 0) return;
            var fft = scene.GetRootGameObjects().Select(go => go.GetComponent<OceanFFT>()).First(ocean => ocean != null);
            var wind = scene.GetRootGameObjects().Select(go => go.GetComponent<WindSystem>()).First(system => system != null);
            bool firstChanged = changed.Contains(profiles[0].name);
            var firstHull = window.ships[0].player.GetComponent<ShipHull>();
            Vector3 bow = firstHull.transform.forward * firstHull.bowSign;
            var previousProfile = Profile;
            bool previousMaterials = sharedMaterialsMade;
            sharedMaterialsMade = true;
            try
            {
                for (int i = 0; i < profiles.Length; i++)
                {
                    var existing = window.ships[i];
                    if (changed.Contains(profiles[i].name))
                    {
                        var stage = Stopwatch.StartNew();
                        Profile = profiles[i];
                        SailPolar polar = null;
                        Vector3 shipBow = bow;
                        var ship = BuildShip(i == 0 ? fft : null, ref shipBow, ref polar, reuseLods: true);
                        if (ship == null) throw new InvalidOperationException($"{Profile.name} did not generate.");
                        if (i == 0) bow = shipBow;
                        ship.SetActive(existing.player.gameObject.activeSelf);
                        var park = (i == 0 ? ship.transform.position : window.ships[0].player.transform.position) -
                            bow * 2000f + Vector3.right * (600f * i);
                        var enemy1 = CreateAIShip(ship, "Enemy1", park, 1);
                        var enemy2 = CreateAIShip(ship, "Enemy2", park + Vector3.right * 200f, 1);
                        var ally = CreateAIShip(ship, "Ally", park + Vector3.right * 400f, ShipTeam.PlayerTeam);
                        ReplaceRoot(existing.player.gameObject, ship);
                        ReplaceRoot(existing.enemy1.gameObject, enemy1);
                        ReplaceRoot(existing.enemy2.gameObject, enemy2);
                        ReplaceRoot(existing.ally.gameObject, ally);
                        existing.player = ship.GetComponent<ShipTeam>();
                        existing.enemy1 = enemy1.GetComponent<AI.ShipAI>();
                        existing.enemy2 = enemy2.GetComponent<AI.ShipAI>();
                        existing.ally = ally.GetComponent<AI.ShipAI>();
                        if (i == 0)
                        {
                            var dummy = CreateTargetDummy(ship, bow);
                            ReplaceRoot(window.battle.dummy, dummy);
                            window.battle.dummy = dummy;
                            window.battle.player = existing.player;
                            window.battle.enemies = new[] { existing.enemy1, existing.enemy2 };
                            window.battle.ally = existing.ally;
                            window.shipCamera.target = ship.transform;
                            window.shipCamera.SnapToConfigured();
                            wind.baseDirection = fft.windDirection;
                        }
                        Debug.Log($"[CreateBatch] {Profile.name}: {stage.Elapsed.TotalSeconds:F2} s");
                    }
                    else if (firstChanged)
                    {
                        // Their parking spots are defined relative to the default ship.
                        var park = window.ships[0].player.transform.position - bow * 2000f + Vector3.right * (600f * i);
                        existing.enemy1.transform.position = park;
                        existing.enemy2.transform.position = park + Vector3.right * 200f;
                        existing.ally.transform.position = park + Vector3.right * 400f;
                    }
                }
                EditorSceneManager.MarkSceneDirty(scene);
            }
            finally
            {
                Profile = previousProfile;
                sharedMaterialsMade = previousMaterials;
            }
        }

        static void ReplaceRoot(GameObject old, GameObject replacement)
        {
            replacement.SetActive(old.activeSelf);
            replacement.transform.SetSiblingIndex(old.transform.GetSiblingIndex());
            Object.DestroyImmediate(old);
        }

        internal static void UpdateSavedRopeLeads(Scene scene)
        {
            var profiles = AllShips;
            var window = SceneWindow(scene);
            var cached = ReadSceneCache();
            string common = CommonInputs();
            string[] inputs = ShipInputs(profiles);
            if (!MatchesProfiles(window, profiles) || cached?.common != common || cached.ships == null ||
                !cached.ships.SequenceEqual(inputs) || cached.scene != FileStamp(ScenePath) || scene.isDirty)
            {
                if (Application.isBatchMode)
                {
                    CreateIncrementally();
                    return;
                }
                throw new InvalidOperationException("Generate the current game scene with CreateBatch before updating rope leads.");
            }
            SailRopeLeadsBuilder.BuildFor(window, RopeSources(profiles, common, inputs, null), true);
            if (scene.isDirty && !EditorSceneManager.SaveScene(scene)) throw new IOException($"Could not save {ScenePath}");
            SaveSceneCache(common, inputs);
        }

        static Dictionary<string, string> RopeSources(ShipProfile[] profiles, string common, string[] inputs, HashSet<string> selection) =>
            profiles.Select((profile, i) => (profile.name, input: common + inputs[i]))
                .Where(p => selection == null || selection.Contains(p.name))
                .ToDictionary(p => p.name, p => p.input, StringComparer.Ordinal);

        static SceneCache ReadSceneCache()
        {
            if (!File.Exists(SceneCachePath)) return null;
            try { return JsonUtility.FromJson<SceneCache>(File.ReadAllText(SceneCachePath)); }
            catch (ArgumentException) { return null; }
        }

        static void SaveSceneCache(string common, string[] inputs)
        {
            var state = new SceneCache
            {
                common = common,
                ships = inputs,
                scene = FileStamp(ScenePath),
                ropes = FileStamp(SailRopeLeadsBuilder.OutputPath),
                assets = AssetDatabase.GetDependencies(ScenePath).Where(path => path.StartsWith("Assets/", StringComparison.Ordinal)).ToArray(),
            };
            File.WriteAllText(SceneCachePath, JsonUtility.ToJson(state, true));
        }

        static string[] ShipInputs(ShipProfile[] profiles)
        {
            var textures = new Dictionary<string, string>(StringComparer.Ordinal);
            return profiles.Select(profile =>
            {
                var hash = new Hash128();
                AppendDirectory(ref hash, Path.GetDirectoryName(profile.modelPath));
                if (!string.IsNullOrEmpty(profile.texturesModelPath))
                {
                    string folder = Path.GetDirectoryName(profile.texturesModelPath).Replace('\\', '/');
                    if (!textures.TryGetValue(folder, out string stamp))
                        textures[folder] = stamp = TextureInputs(folder);
                    hash.Append(stamp);
                }
                return hash.ToString();
            }).ToArray();
        }

        static string TextureInputs(string folder)
        {
            var hash = new Hash128();
            foreach (string path in AssetDatabase.FindAssets("t:Texture2D", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath).OrderBy(path => path, StringComparer.Ordinal))
            {
                if (path.Contains("/Generated/") || !(AssetImporter.GetAtPath(path) is TextureImporter)) continue;
                hash.Append(path);
                hash.Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
            }
            return hash.ToString();
        }

        static string CommonInputs()
        {
            var hash = new Hash128();
            hash.Append(Application.unityVersion);
            foreach (string folder in new[] { "Scripts", "Shaders", "Art", "Data", "Prefabs", "Settings", "VFX" })
                AppendDirectory(ref hash, "Assets/_Project/" + folder, excludeShips: folder == "Art");
            AppendDirectory(ref hash, "Assets/_Project/Art/Ships/Shared");
            AppendDirectory(ref hash, "Packages");
            AppendDirectory(ref hash, "ProjectSettings");
            return hash.ToString();
        }

        static void AppendDirectory(ref Hash128 hash, string folder, bool excludeShips = false)
        {
            folder = folder.Replace('\\', '/');
            if (!Directory.Exists(folder)) return;
            foreach (string entry in Directory.GetFiles(folder).OrderBy(path => path, StringComparer.Ordinal))
            {
                string path = entry.Replace('\\', '/');
                if (path.EndsWith(".tmp", StringComparison.Ordinal) || path.EndsWith("/Generated.meta", StringComparison.Ordinal) ||
                    path == SailRopeLeadsBuilder.OutputPath || path == SailRopeLeadsBuilder.OutputPath + ".meta" ||
                    path.Contains("/GraphicsTestPost.asset") || path.Contains("/DialArtBaked.asset") ||
                    path.Contains("/IslandSliceMeans.txt") || path.Contains("/Shaders/Resources/Flora"))
                    continue;
                hash.Append(path);
                if (new FileInfo(path).Length < 1024 * 1024 || path.EndsWith(".bin", StringComparison.Ordinal) ||
                    !path.StartsWith("Assets/", StringComparison.Ordinal))
                    hash.Append(FileStamp(path));
                else
                    hash.Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
            }
            foreach (string entry in Directory.GetDirectories(folder).OrderBy(path => path, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(entry);
                if (name == "Generated" || excludeShips && name == "Ships") continue;
                AppendDirectory(ref hash, entry);
            }
        }

        static string FileStamp(string path)
        {
            if (!File.Exists(path)) return "";
            var hash = new Hash128();
            hash.Append(File.ReadAllBytes(path));
            return hash.ToString();
        }
    }
}
