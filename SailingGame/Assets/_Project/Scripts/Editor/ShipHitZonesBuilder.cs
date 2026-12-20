using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Measures a ship's hull for <see cref="ShipHitZones"/> (editor, at scene build time, before the rig is cut out):
    /// cross-sections of the hull planking, keel to rail, along the ship. Works on any model: only the hull's
    /// materials are named per model (planks, wales), so guns, rigging and boats sticking out don't widen it.
    /// </summary>
    public static class ShipHitZonesBuilder
    {
        [System.Serializable]
        public class HullSpec
        {
            public string[] materials = { "Plank", "WoodBrown", "WoodPlain_02" };
            public int slices = 24;
            public int levels = 10;
            [Tooltip("Nothing higher than this above the deck counts as hull (tops, platforms)")]
            public float maxAboveDeck = 5f;
        }

        public static ShipHitZones Build(GameObject ship, ShipHull hull, HullSpec spec = null)
        {
            spec ??= new HullSpec();
            var zones = ship.GetComponent<ShipHitZones>();
            if (zones == null) zones = ship.AddComponent<ShipHitZones>();
            var root = ship.transform;

            float maxY = hull.deckY + spec.maxAboveDeck;
            var pts = new List<Vector3>(50000);
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>())
            {
                var mr = mf.GetComponent<MeshRenderer>();
                if (mf.sharedMesh == null || mr == null || mr.sharedMaterial == null) continue;
                string mat = mr.sharedMaterial.name;
                bool isHull = false;
                foreach (var m in spec.materials) if (mat.Contains(m)) { isHull = true; break; }
                if (!isHull) continue;
                Matrix4x4 toShip = root.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                foreach (var v in mf.sharedMesh.vertices)
                {
                    Vector3 p = toShip.MultiplyPoint3x4(v);
                    if (p.y <= maxY) pts.Add(p);
                }
            }
            if (pts.Count == 0)
            {
                Debug.LogWarning($"Hit zones: no hull planking found on {ship.name} (materials {string.Join(", ", spec.materials)}).");
                return zones;
            }

            float zMin = float.MaxValue, zMax = float.MinValue, keel = float.MaxValue, top = float.MinValue;
            foreach (var p in pts)
            {
                zMin = Mathf.Min(zMin, p.z); zMax = Mathf.Max(zMax, p.z);
                keel = Mathf.Min(keel, p.y); top = Mathf.Max(top, p.y);
            }
            int S = spec.slices, L = spec.levels;
            float sliceStep = (zMax - zMin) / (S - 1), levelStep = (top - keel) / (L - 1);
            var levelY = new float[L];
            for (int l = 0; l < L; l++) levelY[l] = keel + levelStep * l;
            var widths = new float[S * L];
            var topY = new float[S];
            for (int s = 0; s < S; s++) topY[s] = float.MinValue;
            float cx = hull.centerX;
            foreach (var p in pts)
            {
                int s = Mathf.Clamp(Mathf.RoundToInt((p.z - zMin) / sliceStep), 0, S - 1);
                topY[s] = Mathf.Max(topY[s], p.y);
                // Each point widens the level(s) within reach of it
                float lf = (p.y - keel) / levelStep;
                int l0 = Mathf.Clamp(Mathf.FloorToInt(lf - 0.6f), 0, L - 1), l1 = Mathf.Clamp(Mathf.CeilToInt(lf + 0.6f), 0, L - 1);
                float w = Mathf.Abs(p.x - cx);
                for (int l = l0; l <= l1; l++)
                    if (Mathf.Abs(levelY[l] - p.y) <= levelStep * 0.6f)
                        widths[s * L + l] = Mathf.Max(widths[s * L + l], w);
            }
            // Gaps (gun ports, open waist): take the width from the nearest measured level of the same slice
            for (int s = 0; s < S; s++)
            {
                if (topY[s] == float.MinValue) topY[s] = keel + 0.1f;
                for (int l = 0; l < L; l++)
                {
                    if (widths[s * L + l] > 0f || levelY[l] > topY[s]) continue;
                    for (int d = 1; d < L; d++)
                    {
                        float a = l - d >= 0 ? widths[s * L + l - d] : 0f, b = l + d < L ? widths[s * L + l + d] : 0f;
                        if (a > 0f || b > 0f) { widths[s * L + l] = Mathf.Max(a, b); break; }
                    }
                }
            }
            zones.hullSlices = S;
            zones.hullLevels = L;
            zones.hullZMin = zMin;
            zones.hullZMax = zMax;
            zones.hullLevelY = levelY;
            zones.hullTopY = topY;
            zones.hullHalfWidths = widths;
            Debug.Log($"Hit zones: hull {zMax - zMin:F1} m long, keel {keel:F2} to rail {top:F2} ({pts.Count} points)");
            return zones;
        }
    }
}
