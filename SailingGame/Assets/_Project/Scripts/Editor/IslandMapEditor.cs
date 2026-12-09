using SailingGame.World;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>The "Regenerate" button of <see cref="IslandMap"/> (PLAN_MapGen.md, step 2).</summary>
    [CustomEditor(typeof(IslandMap))]
    public class IslandMapEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var map = (IslandMap)target;
            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(Application.isPlaying
                ? "Regenerate: a new map around the player's ship (the seed above, if set). A new battle (F6…F8) also makes a new map."
                : "Regenerate: a preview map around this object (not saved with the scene).", MessageType.None);
            if (GUILayout.Button("Regenerate"))
            {
                Vector3 around = map.transform.position;
                if (Application.isPlaying)
                {
                    var battle = Object.FindFirstObjectByType<SailingGame.AI.BattleManager>();
                    if (battle != null && battle.player != null) around = battle.player.transform.position;
                }
                map.Regenerate(around);
            }
            if (map.Map != null)
                EditorGUILayout.LabelField("Now", $"seed {map.lastSeed}: {map.Map.theme}, {map.Map.style}, {map.Map.islands.Count} islands");
        }
    }
}
