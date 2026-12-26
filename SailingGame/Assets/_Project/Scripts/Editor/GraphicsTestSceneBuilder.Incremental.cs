using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
            public string common, scene;
            public string[] shipClasses, ships;
            public BuildAsset[] assets;
        }

        [Serializable]
        struct BuildAsset
        {
            public string path, guid;
        }

        static BuildAsset[] BuildDependencies(params string[] outputs) =>
            AssetDatabase.GetDependencies(outputs).Where(path => path.StartsWith("Assets/", StringComparison.Ordinal))
                .Select(path => new BuildAsset { path = path, guid = AssetDatabase.AssetPathToGUID(path) }).ToArray();

        static bool DependenciesExist(BuildAsset[] assets) =>
            assets != null && assets.All(asset => !string.IsNullOrEmpty(asset.guid) &&
                File.Exists(asset.path) && AssetDatabase.AssetPathToGUID(asset.path) == asset.guid);

        static Scene NewBuildScene(out Scene previous)
        {
            previous = SceneManager.GetActiveScene();
            bool replace = Application.isBatchMode ||
                (SceneManager.sceneCount == 1 && string.IsNullOrEmpty(previous.path) && !previous.isDirty);
            if (replace) previous = default;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                replace ? NewSceneMode.Single : NewSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            return scene;
        }

        static void CloseBuildScene(Scene scene, Scene previous)
        {
            if (previous.IsValid() && previous.isLoaded)
            {
                SceneManager.SetActiveScene(previous);
                EditorSceneManager.CloseScene(scene, true);
            }
            else if (!Application.isBatchMode && string.IsNullOrEmpty(scene.path))
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        static void CreateIncrementally(bool force = false, bool ask = false)
        {
            if (EditorApplication.isPlaying) return;
            if (ask)
            {
                if (!SaveOtherModifiedScenes()) return;
                if (File.Exists(ScenePath) && !EditorUtility.DisplayDialog("Game Scene",
                    "Reassemble the game scene from the generated assets?", "Reassemble", "Cancel")) return;
            }

            var watch = Stopwatch.StartNew();
            var profiles = AllShips;
            ValidateShipInputs(profiles);
            string[] roster = profiles.Select(profile => profile.name).ToArray();
            var previous = ReadSceneCache();
            string shared = SharedShipInputs();
            var textures = new Dictionary<string, string>(StringComparer.Ordinal);
            var records = profiles.Select(profile => EnsureShipPrefab(profile, shared, textures)).ToArray();
            string[] inputs = records.Select(record => record.revision).ToArray();
            SailRopeLeadsBuilder.Write(records.OrderBy(record => record.shipClass, StringComparer.Ordinal)
                .Select(record => record.ropeBlock));
            EnsureWorldScene();
            if (File.Exists(ScenePath)) RegisterGameScenes();
            var weather = WeatherDataBuilder.Ensure();
            string common = BattleInputs();
            var changed = new HashSet<string>(StringComparer.Ordinal);
            string reason = null;
            if (force) reason = "requested from menu";
            else if (!File.Exists(ScenePath)) reason = "scene missing";
            else if (!HasRoster(previous)) reason = "cache missing or invalid";
            else if (previous.common != common) reason = "battle inputs changed";
            else if (previous.shipClasses[0] != roster[0]) reason = "default ship changed";
            else if (previous.scene != FileStamp(ScenePath)) reason = "saved scene changed";
            else if (!DependenciesExist(previous.assets)) reason = "scene assets missing";
            else
            {
                var stamps = previous.shipClasses.Zip(previous.ships, (name, stamp) => (name, stamp))
                    .ToDictionary(ship => ship.name, ship => ship.stamp, StringComparer.Ordinal);
                for (int i = 0; i < profiles.Length; i++)
                    if (!stamps.TryGetValue(roster[i], out string stamp) || stamp != inputs[i]) changed.Add(roster[i]);
            }

            bool rosterChanged = !roster.SequenceEqual(previous?.shipClasses ?? Array.Empty<string>());
            if (reason == null && changed.Count == 0 && !rosterChanged)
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
                if (!MatchesRoster(window, previous.shipClasses) || !SharedShipMaterialsExist())
                    reason = "scene ship references or shared materials missing";
            }

            if (reason != null)
            {
                Debug.Log($"[CreateBatch] Reassembling game scene ({reason})");
                CreateScene(weather);
                scene = SceneManager.GetActiveScene();
            }
            else if (changed.Count != 0 || rosterChanged)
            {
                File.Delete(SceneCachePath);
                Debug.Log($"[CreateBatch] Updating ship instances: {string.Join(", ", roster.Where(changed.Contains))}");
                ReplaceShips(scene, window, profiles, previous.shipClasses, changed, rosterChanged);
                if (scene.isDirty && !EditorSceneManager.SaveScene(scene))
                    throw new IOException($"Could not save {ScenePath}");
            }
            if (!MatchesRoster(SceneWindow(scene), roster))
                throw new InvalidOperationException("The scene does not contain the expected ship entries.");
            SaveSceneCache(BattleInputs(), roster, inputs);
            Debug.Log($"[CreateBatch] Complete; {watch.Elapsed.TotalSeconds:F2} s");
        }

        static ShipSelectWindow SceneWindow(Scene scene) =>
            scene.GetRootGameObjects().Select(go => go.GetComponent<ShipSelectWindow>()).FirstOrDefault(window => window != null);

        static bool HasRoster(SceneCache cache) =>
            cache?.shipClasses != null && cache.ships != null && cache.ships.Length == cache.shipClasses.Length &&
            cache.shipClasses.Length > 0 && cache.shipClasses.All(name => !string.IsNullOrEmpty(name)) &&
            cache.shipClasses.Distinct(StringComparer.Ordinal).Count() == cache.shipClasses.Length;

        static bool MatchesRoster(ShipSelectWindow window, string[] roster) =>
            window != null && window.battle != null && window.battle.dummy != null && window.shipCamera != null &&
            window.ships.Length == roster.Length &&
            window.ships.Select((entry, i) => entry != null && entry.player != null && entry.enemy1 != null &&
                entry.enemy2 != null && entry.ally != null && entry.player.GetComponent<ShipHull>()?.shipClass == roster[i])
                .All(matches => matches);

        static void ValidateShipInputs(ShipProfile[] profiles)
        {
            if (profiles.Length == 0) throw new InvalidOperationException("No ships are registered.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var profile in profiles)
            {
                if (string.IsNullOrEmpty(profile.name) || !names.Add(profile.name))
                    throw new InvalidOperationException($"Invalid or duplicate ship class '{profile.name}'.");
                RequireShipInput(profile, profile.modelPath);
                if (!string.IsNullOrEmpty(profile.rigPath)) RequireShipInput(profile, profile.rigPath);
                if (!string.IsNullOrEmpty(profile.lodModelPath)) RequireShipInput(profile, profile.lodModelPath);
            }
        }

        static void RequireShipInput(ShipProfile profile, string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"{profile.name}: missing ship input '{path}'.", path);
        }

        static bool SharedShipMaterialsExist() => AssetDatabase.LoadAssetAtPath<Material>(AimOverlayMaterialPath) != null &&
            AssetDatabase.LoadAssetAtPath<Material>(DropletMaterialPath) != null &&
            AssetDatabase.LoadAssetAtPath<Material>(MistMaterialPath) != null;

        static void ReplaceShips(Scene scene, ShipSelectWindow window, ShipProfile[] profiles, string[] oldRoster,
            HashSet<string> changed, bool rosterChanged)
        {
            if (changed.Count == 0 && !rosterChanged) return;
            var previous = oldRoster.Select((name, index) => (name, index))
                .ToDictionary(ship => ship.name, ship => ship.index, StringComparer.Ordinal);
            var entries = new ShipSelectWindow.Entry[profiles.Length];
            var wind = scene.GetRootGameObjects().Select(go => go.GetComponent<WindSystem>()).First(system => system != null);
            bool firstChanged = changed.Contains(profiles[0].name);
            var firstHull = window.ships[0].player.GetComponent<ShipHull>();
            Vector3 bow = firstHull.transform.forward * firstHull.bowSign;
            for (int i = 0; i < profiles.Length; i++)
            {
                var profile = profiles[i];
                bool wasBuilt = previous.Remove(profile.name, out int oldIndex);
                var existing = wasBuilt ? window.ships[oldIndex] : null;
                if (changed.Contains(profiles[i].name))
                {
                    var stage = Stopwatch.StartNew();
                    var ship = InstantiateShip(profile);
                    Vector3 shipBow = ShipBow(ship);
                    if (i == 0) bow = shipBow;
                    var park = (i == 0 ? ship.transform.position : entries[0].player.transform.position) -
                        bow * 2000f + Vector3.right * (600f * i);
                    var enemy1 = CreateAIShip(ship, "Enemy1", park, 1);
                    var enemy2 = CreateAIShip(ship, "Enemy2", park + Vector3.right * 200f, 1);
                    var ally = CreateAIShip(ship, "Ally", park + Vector3.right * 400f, ShipTeam.PlayerTeam);
                    ReplaceRoot(existing?.player.gameObject, ship);
                    ReplaceRoot(existing?.enemy1.gameObject, enemy1);
                    ReplaceRoot(existing?.enemy2.gameObject, enemy2);
                    ReplaceRoot(existing?.ally.gameObject, ally);
                    existing = new ShipSelectWindow.Entry
                    {
                        title = profile.title,
                        note = profile.note,
                        player = ship.GetComponent<ShipTeam>(),
                        enemy1 = enemy1.GetComponent<AI.ShipAI>(),
                        enemy2 = enemy2.GetComponent<AI.ShipAI>(),
                        ally = ally.GetComponent<AI.ShipAI>(),
                    };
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
                        wind.baseDirection = WaveDirection(bow);
                    }
                    Debug.Log($"[CreateBatch] {(wasBuilt ? "Rebuilt" : "Added")} {profile.name}: {stage.Elapsed.TotalSeconds:F2} s");
                }
                else if (firstChanged || oldIndex != i)
                {
                    // Their parking spots are defined relative to the default ship.
                    var park = entries[0].player.transform.position - bow * 2000f + Vector3.right * (600f * i);
                    existing.enemy1.transform.position = park;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(existing.enemy1.transform);
                    existing.enemy2.transform.position = park + Vector3.right * 200f;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(existing.enemy2.transform);
                    existing.ally.transform.position = park + Vector3.right * 400f;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(existing.ally.transform);
                }
                entries[i] = existing;
            }
            foreach (var removed in previous)
            {
                var entry = window.ships[removed.Value];
                Object.DestroyImmediate(entry.player.gameObject);
                Object.DestroyImmediate(entry.enemy1.gameObject);
                Object.DestroyImmediate(entry.enemy2.gameObject);
                Object.DestroyImmediate(entry.ally.gameObject);
                Debug.Log($"[CreateBatch] Removed {removed.Key}");
            }
            window.ships = entries;
            window.playerIndex = 0;
            window.enemyIndex = entries.Length > 1 ? 1 : 0;
            EditorSceneManager.MarkSceneDirty(scene);
        }

        static void ReplaceRoot(GameObject old, GameObject replacement)
        {
            if (old == null)
            {
                SetSceneShipActive(replacement, false);
                return;
            }
            SetSceneShipActive(replacement, old.activeSelf);
            replacement.transform.SetSiblingIndex(old.transform.GetSiblingIndex());
            Object.DestroyImmediate(old);
        }

        internal static void UpdateSavedRopeLeads(Scene scene)
        {
            var profiles = AllShips;
            string[] roster = profiles.Select(profile => profile.name).ToArray();
            var window = SceneWindow(scene);
            var cached = ReadSceneCache();
            string common = BattleInputs();
            string[] inputs = profiles.Select(profile => ReadShipRecord(profile)?.revision).ToArray();
            if (!MatchesRoster(window, roster) || !HasRoster(cached) || cached.common != common ||
                !cached.shipClasses.SequenceEqual(roster) ||
                !cached.ships.SequenceEqual(inputs) || cached.scene != FileStamp(ScenePath) || scene.isDirty)
            {
                if (Application.isBatchMode)
                {
                    CreateIncrementally();
                    return;
                }
                throw new InvalidOperationException("Generate the current game scene with CreateBatch before updating rope leads.");
            }
            SailRopeLeadsBuilder.BuildFor(window, null);
            if (scene.isDirty && !EditorSceneManager.SaveScene(scene)) throw new IOException($"Could not save {ScenePath}");
            SaveSceneCache(common, roster, inputs);
        }

        static SceneCache ReadSceneCache()
        {
            if (!File.Exists(SceneCachePath)) return null;
            try { return JsonUtility.FromJson<SceneCache>(File.ReadAllText(SceneCachePath)); }
            catch (ArgumentException) { return null; }
        }

        static void SaveSceneCache(string common, string[] roster, string[] inputs)
        {
            var state = new SceneCache
            {
                common = common,
                shipClasses = roster,
                ships = inputs,
                scene = FileStamp(ScenePath),
                assets = BuildDependencies(ScenePath),
            };
            File.WriteAllText(SceneCachePath, JsonUtility.ToJson(state, true));
        }

        static string ShipInputs(ShipProfile profile, string shared, Dictionary<string, string> textures)
        {
            var hash = new Hash128();
            hash.Append(shared);
            hash.Append(JsonUtility.ToJson(profile));
            AppendDirectory(ref hash, Path.GetDirectoryName(profile.modelPath));
            if (!string.IsNullOrEmpty(profile.texturesModelPath))
            {
                string folder = Path.GetDirectoryName(profile.texturesModelPath).Replace('\\', '/');
                if (!textures.TryGetValue(folder, out string stamp))
                    textures[folder] = stamp = TextureInputs(folder);
                hash.Append(stamp);
            }
            return hash.ToString();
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

        static string BattleInputs()
        {
            var hash = new Hash128();
            hash.Append(Application.unityVersion);
            const string project = "Assets/_Project/";
            foreach (string file in new[]
            {
                "Scripts/Editor/GraphicsTestSceneBuilder.cs",
                "Scripts/Editor/BotKnowledgeBuilder.cs",
            })
                hash.Append(FileStamp(project + file, true));
            AppendDirectory(ref hash, project + "Art/VFX");
            AppendDirectory(ref hash, project + "Settings");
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
                    path == "Assets/_Project/Scripts/Editor/GraphicsTestSceneBuilder.Ships.cs" ||
                    path == "Assets/_Project/Scripts/Editor/GraphicsTestSceneBuilder.Ships.cs.meta" ||
                    path == SailRopeLeadsBuilder.OutputPath || path == SailRopeLeadsBuilder.OutputPath + ".meta" ||
                    path.Contains("/GraphicsTestPost.asset") || path.Contains("/DialArtBaked.asset") ||
                    path.Contains("/IslandSliceMeans.txt") || path.Contains("/Shaders/Resources/Flora"))
                    continue;
                hash.Append(path);
                bool normalizeText = IsSceneInputText(path);
                if (normalizeText || new FileInfo(path).Length < 1024 * 1024 || path.EndsWith(".bin", StringComparison.Ordinal) ||
                    !path.StartsWith("Assets/", StringComparison.Ordinal))
                    hash.Append(FileStamp(path, normalizeText));
                else
                    hash.Append(AssetDatabase.GetAssetDependencyHash(path).ToString());
            }
            foreach (string entry in Directory.GetDirectories(folder).OrderBy(path => path, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(entry);
                // Ship icons are loaded independently from Resources by the selection window.
                if (name == "Generated" || excludeShips && (name == "Ships" || name == "ShipIcons")) continue;
                AppendDirectory(ref hash, entry);
            }
        }

        static bool IsSceneInputText(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cs" or ".meta" or ".json" or ".gltf" or ".shader" or ".compute" or ".hlsl" or ".cginc" or
            ".shadergraph" or ".shadersubgraph" or ".unity" or ".prefab" or ".mat" or ".asset" or ".anim" or
            ".controller" or ".overridecontroller" or ".vfx" or ".inputactions" or ".terrainlayer" or
            ".physicmaterial" or ".txt" or ".md" or ".xml" or ".uss" or ".uxml" or ".asmdef" or ".asmref" => true,
            _ => false,
        };

        static string FileStamp(string path, bool normalizeText = false)
        {
            if (!File.Exists(path)) return "";
            byte[] bytes = File.ReadAllBytes(path);
            int length = bytes.Length;
            // Some Unity asset extensions can also contain binary data.
            if (normalizeText && Array.IndexOf(bytes, (byte)0) < 0 && Array.IndexOf(bytes, (byte)'\r') >= 0)
            {
                length = 0;
                for (int i = 0; i < bytes.Length; i++)
                {
                    byte b = bytes[i];
                    if (b == '\r' && i + 1 < bytes.Length && bytes[i + 1] == '\n') continue;
                    bytes[length++] = b;
                }
            }
            var hash = new Hash128();
            hash.Append(bytes, 0, length);
            return hash.ToString();
        }
    }
}
