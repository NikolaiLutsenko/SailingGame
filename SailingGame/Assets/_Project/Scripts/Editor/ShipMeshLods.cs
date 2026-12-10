using System.Collections.Generic;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Mesh LODs (Unity 6 MeshLodUtility) for a ship that has no LODGroup of its own (the frigates: one solid model, no
    /// decimated copies). The simpler levels go into the same mesh's index buffer, and each renderer picks its level by its
    /// size on screen, for the camera and the shadow cascades alike. Before: the player's frigate drew its whole 414k
    /// triangles at any distance, in the view and again in each of 3 shadow cascades (PerfSweep "[ships]", 2026-12-10).
    /// Skipped: meshes the game rewrites (sails, pennants, yard ropes are made at runtime anyway), guns (drawn instanced
    /// by CannonInstancer), meshes inside a model file (they cannot be saved). MECHANICS.md -> M15.4
    /// Called by GraphicsTestSceneBuilder after a ship is built; for an existing scene: menu SailingGame → Ship Mesh LODs,
    /// or batch -executeMethod SailingGame.EditorTools.ShipMeshLods.Batch.
    /// </summary>
    public static class ShipMeshLods
    {
        /// <summary>How many levels at most (LOD0 = the mesh itself)</summary>
        public const int MaxLods = 4;
        /// <summary>Meshes smaller than this many triangles are not worth it</summary>
        const int MinTriangles = 600;

        [MenuItem("SailingGame/Ship Mesh LODs (ships without a LODGroup)")]
        public static void Menu()
        {
            int n = 0;
            foreach (var hull in Object.FindObjectsByType<ShipHull>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                n += Generate(hull.gameObject);
            AssetDatabase.SaveAssets();
            Debug.Log($"[MeshLod] {n} meshes given LODs");
        }

        public static void Batch()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            Menu();
            EditorApplication.Exit(0);
        }

        /// <summary>Gives the ship's own meshes LODs if it has no LODGroup. Returns how many meshes got them.</summary>
        public static int Generate(GameObject ship)
        {
            if (ship.GetComponentInChildren<LODGroup>(true) != null) return 0;   // decimated copies of its own (Victory, Trinidad)
            var cannons = ship.GetComponentInChildren<SailingGame.Combat.ShipCannons>(true);
            var done = new HashSet<Mesh>();
            int count = 0;
            long before = 0, lod1 = 0;
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null || done.Contains(mesh)) continue;
                done.Add(mesh);
                string n = mf.name;
                if (n.StartsWith("Sail") || n.StartsWith("Pennant") || n.StartsWith("YardRopes")) continue;
                if (cannons != null && IsGun(cannons, mf.transform)) continue;
                string path = AssetDatabase.GetAssetPath(mesh);
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".asset")) continue;
                int tris = Triangles(mesh, 0);
                if (tris < MinTriangles) continue;
                MeshLodUtility.GenerateMeshLods(mesh, MaxLods);
                EditorUtility.SetDirty(mesh);
                count++;
                before += tris;
                lod1 += mesh.lodCount > 1 ? Triangles(mesh, 1) : tris;
            }
            Debug.Log($"[MeshLod] {ship.name}: {count} meshes, {before / 1000}k triangles at LOD0, {lod1 / 1000}k at LOD1");
            return count;
        }

        static bool IsGun(SailingGame.Combat.ShipCannons cannons, Transform t)
        {
            foreach (var c in cannons.cannons)
                if (c.gun != null && t.IsChildOf(c.gun)) return true;
            return false;
        }

        static int Triangles(Mesh m, int lod)
        {
            int t = 0;
            for (int s = 0; s < m.subMeshCount; s++)
                t += lod == 0 ? (int)(m.GetIndexCount(s) / 3) : (int)(m.GetLod(s, lod).indexCount / 3);
            return t;
        }
    }
}
