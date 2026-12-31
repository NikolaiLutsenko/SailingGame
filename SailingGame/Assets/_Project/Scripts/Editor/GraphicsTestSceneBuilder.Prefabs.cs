using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SailingGame.Ship;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace SailingGame.EditorTools
{
    public static partial class GraphicsTestSceneBuilder
    {
        // Increment when a component's serialized layout or defaults require regenerating existing prefabs
        // and the change is outside the source files fingerprinted by SharedShipInputs.
        const int ShipPrefabDataVersion = 1;

        [Serializable]
        sealed class ShipRecord
        {
            public string shipClass, inputs, revision, ropeBlock;
            public BuildAsset[] assets;
        }

        static string PrefabPath(ShipProfile profile, bool ai = false)
        {
            string original = ShipSurfaceBuilder.Enabled ? "" : ".Original";
            return $"{profile.generatedFolder}/{profile.name}{original}{(ai ? ".AI" : "")}.prefab";
        }

        static string ShipRecordPath(ShipProfile profile) =>
            "Library/GeneratedShips/" + Path.GetFileNameWithoutExtension(PrefabPath(profile)) + ".json";

        static ShipRecord ReadShipRecord(ShipProfile profile)
        {
            string path = ShipRecordPath(profile);
            if (!File.Exists(path)) return null;
            try { return JsonUtility.FromJson<ShipRecord>(File.ReadAllText(path)); }
            catch (ArgumentException) { return null; }
        }

        /// <summary>Batch entry point for one ship: pass -shipClass HMSAjax.</summary>
        public static void BuildShipBatch()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                int option = Array.IndexOf(args, "-shipClass");
                string name = option >= 0 && option + 1 < args.Length ? args[option + 1] : "";
                var profile = Array.Find(AllShips, candidate => candidate.name == name)
                    ?? throw new ArgumentException($"Unknown -shipClass '{name}'. Available: {string.Join(", ", AllShips.Select(ship => ship.name))}");
                ValidateShipInputs(new[] { profile });
                var record = EnsureShipPrefab(profile, SharedShipInputs(), new Dictionary<string, string>(StringComparer.Ordinal));
                SailRopeLeadsBuilder.UpdateBlock(record.shipClass, record.ropeBlock);
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        static ShipRecord EnsureShipPrefab(ShipProfile profile, string shared, Dictionary<string, string> textures)
        {
            var existing = ReadShipRecord(profile);
            string inputs = ShipInputs(profile, shared, textures);
            if (existing != null && existing.inputs == inputs && !string.IsNullOrEmpty(existing.ropeBlock) &&
                DependenciesExist(existing.assets) &&
                File.Exists(PrefabPath(profile)) && File.Exists(PrefabPath(profile, ai: true)))
            {
                Debug.Log($"[ShipBuild] {profile.name}: unchanged");
                return existing;
            }

            var timer = Stopwatch.StartNew();
            string playerPath = PrefabPath(profile);
            string aiPath = PrefabPath(profile, ai: true);
            string recordPath = ShipRecordPath(profile);
            Directory.CreateDirectory(Path.GetDirectoryName(recordPath));
            File.Delete(recordPath);
            Debug.Log($"[ShipBuild] {profile.name}: {(existing == null ? "record missing" : existing.inputs != inputs ? "inputs changed" : "output missing")}");

            var previousProfile = Profile;
            var scene = NewBuildScene(out var previousScene);
            try
            {
                Profile = profile;
                EnsureShipMaterials();
                var player = BuildShip();
                PersistShipMeshes(player, profile.generatedFolder + "/PrefabMeshes");
                string ropes = SailRopeLeadsBuilder.BakeForPrefab(player.GetComponent<ShipHull>());
                var ai = Object.Instantiate(player);
                ConfigureAIShip(ai);

                Directory.CreateDirectory(profile.generatedFolder);
                SaveShipPrefab(player, playerPath);
                SaveShipPrefab(ai, aiPath);
                AssetDatabase.SaveAssets();
                textures.Clear(); // PrepareTextures may have corrected the shared imports.
                var record = new ShipRecord
                {
                    shipClass = profile.name,
                    inputs = ShipInputs(profile, shared, textures),
                    revision = Guid.NewGuid().ToString("N"),
                    ropeBlock = ropes,
                    assets = BuildDependencies(playerPath, aiPath),
                };
                File.WriteAllText(recordPath + ".tmp", JsonUtility.ToJson(record));
                File.Move(recordPath + ".tmp", recordPath);
                Debug.Log($"[ShipBuild] {profile.name}: built in {timer.Elapsed.TotalSeconds:F2} s");
                return record;
            }
            finally
            {
                Profile = previousProfile;
                CloseBuildScene(scene, previousScene);
            }
        }

        static void SaveShipPrefab(GameObject ship, string path)
        {
            PrefabUtility.SaveAsPrefabAsset(ship, path, out bool saved);
            if (!saved) throw new IOException($"Could not save {path}");
        }

        // A scene can embed baked meshes. A prefab must point to persistent mesh assets.
        static void PersistShipMeshes(GameObject ship, string folder)
        {
            var meshes = new List<Mesh>();
            var seen = new HashSet<Mesh>();
            foreach (var component in ship.GetComponentsInChildren<Component>(true))
            {
                if (component == null) continue;
                using var serialized = new SerializedObject(component);
                var property = serialized.GetIterator();
                bool enter = true;
                while (property.Next(enter))
                {
                    enter = GeneratedAssets.CanContainReferences(property);
                    if (property.propertyType == SerializedPropertyType.ObjectReference &&
                        property.objectReferenceValue is Mesh mesh && !EditorUtility.IsPersistent(mesh) && seen.Add(mesh))
                        meshes.Add(mesh);
                }
            }
            GeneratedAssets.SaveMeshes(meshes, folder);
        }

        static GameObject InstantiateShip(ShipProfile profile, bool ai = false)
        {
            string path = PrefabPath(profile, ai);
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null) throw new FileNotFoundException($"Ship prefab missing: {path}", path);
            var ship = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            ship.name = profile.name;
            // The prefab root's authored world position is the design waterline.
            ship.transform.position = new Vector3(0f, -ship.GetComponent<ShipHull>().waterlineY, 0f);
            return ship;
        }

        static Vector3 ShipBow(GameObject ship)
        {
            var hull = ship.GetComponent<ShipHull>();
            return ship.transform.forward * hull.bowSign;
        }

        static float WaveDirection(Vector3 bow)
        {
            Vector3 waveTravel = -(Quaternion.Euler(0f, WaveAngleFromBow, 0f) * bow);
            return Mathf.Repeat(Mathf.Atan2(waveTravel.x, waveTravel.z) * Mathf.Rad2Deg, 360f);
        }

        static void EnsureShipMaterials()
        {
            GeneratedAssets.EnsureFolder("Assets/_Project/Materials");
            if (AssetDatabase.LoadAssetAtPath<Material>(AimOverlayMaterialPath) == null)
                AssetDatabase.CreateAsset(new Material(Shader.Find("SailingGame/AimOverlay")), AimOverlayMaterialPath);
            EnsureSpray(DropletMaterialPath, 1f, 0f, 0.15f, 2f);
            EnsureSpray(MistMaterialPath, 0f, 0.7f, 1.2f, 2.5f);
        }

        static void EnsureSpray(string path, float sharpness, float breakup, float softness, float scatter)
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(path) != null) return;
            var material = new Material(Shader.Find("SailingGame/Spray"));
            material.SetFloat("_EdgeSharpness", sharpness);
            material.SetFloat("_Breakup", breakup);
            material.SetFloat("_Softness", softness);
            material.SetFloat("_ForwardScatter", scatter);
            AssetDatabase.CreateAsset(material, path);
        }

        static string SharedShipInputs()
        {
            var hash = new Hash128();
            hash.Append(Application.unityVersion);
            hash.Append(ShipPrefabDataVersion);
            hash.Append(ShipSurfaceBuilder.Enabled ? "ship surface" : "original surface");
            const string project = "Assets/_Project/";
            foreach (string file in new[]
            {
                "Editor/GraphicsTestSceneBuilder.ShipGeneration.cs", "Editor/GraphicsTestSceneBuilder.Prefabs.cs",
                "Editor/GeneratedAssets.cs", "Editor/VictoryRigBuilder.cs", "Editor/SailRigBuilder.cs",
                "Editor/SailRigBuilder.Masts.cs", "Editor/ShipSurfaceBuilder.cs", "Editor/SailRigBuilder.Yardarms.cs",
                "Editor/SailRigBuilder.Cannons.cs", "Editor/ShipMerge.cs", "Editor/ShipHitZonesBuilder.cs",
                "Editor/ShipMeshLods.cs", "Editor/ShipLodRemesh.cs", "Editor/GunLodBuilder.cs",
                "Editor/SailRopeLeadsBuilder.cs", "Editor/CapstanBarsBuilder.cs",
                // Runtime sources used by the editor to measure the hull, bake the rig and place rope leads.
                "Ship/ShipHull.cs", "Ship/ShipSails.cs", "Ship/ShipMasts.cs", "Ship/ShipMasts.Bowsprit.cs",
                "Ship/ShipMasts.Ropes.cs", "Ship/ShipYardRopes.cs", "Ship/SailRopeLeads.cs",
                "Combat/ShipCannons.cs", "Combat/ShipGunCrews.cs",
            })
            {
                hash.Append(file);
                hash.Append(FileStamp(project + "Scripts/" + file, true));
            }
            AppendDirectory(ref hash, project + "Art/Ships/Shared");
            hash.Append(FileStamp(SailPolarPath, true));
            hash.Append(FileStamp("Packages/packages-lock.json", true));
            hash.Append(EditorUserBuildSettings.activeBuildTarget.ToString());
            return hash.ToString();
        }
    }
}
