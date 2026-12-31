using System;
using System.Collections.Generic;
using System.IO;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SailingGame.EditorTools
{
    public static partial class SailRopeLeadsBuilder
    {
        public static void Batch()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            Build();
        }

        [MenuItem("SailingGame/Find Sail Rope Leads")]
        public static void Build()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.path != GraphicsTestSceneBuilder.GameScenePath)
                throw new InvalidOperationException("Open the game scene to update sail rope leads.");
            GraphicsTestSceneBuilder.UpdateSavedRopeLeads(scene);
        }

        // A null selection means that the editor must regenerate every entry.
        internal static void BuildFor(UI.ShipSelectWindow window, HashSet<string> selection)
        {
            string previous = File.Exists(OutputPath) ? File.ReadAllText(OutputPath) : "";
            var blocks = ReadBlocks(previous);
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            int updated = 0;
            foreach (var ship in window.ships)
            {
                var hull = ship.player.GetComponent<ShipHull>();
                if (selection != null && !selection.Contains(hull.shipClass))
                {
                    if (!blocks.TryGetValue(hull.shipClass, out var existing) || existing.Input != hull.ropeLeadsInput)
                        throw new InvalidDataException($"{hull.shipClass}: saved rope leads do not match the unchanged ship.");
                    result.Add(hull.shipClass, existing.Raw);
                    continue;
                }
                var entry = Bake(hull);
                result[hull.shipClass] = Serialize(entry);
                updated++;
                var model = Resources.Load<UI.ShipModel>(UI.ShipModel.Folder + ship.shipClass);
                foreach (var prefab in new[] { model.player, model.bot })
                {
                    var own = prefab.GetComponent<ShipHull>();
                    if (own.ropeLeadsInput == entry.input) continue;
                    own.ropeLeadsInput = entry.input;
                    PrefabUtility.SavePrefabAsset(prefab);
                }
            }

            Write(result.Values);
            Debug.Log($"[RopeLeads] {updated} updated, {result.Count} ship models");
        }
    }
}
