using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// #354: the career's land drawn by tiles of 257² heights (≈ 632 m) with the islands' own material. The
    /// whole Terrain stays, not drawn: the baked ground, the hills' shade and SampleHeight read it till the tiles are streamed (#347).
    /// </summary>
    sealed class LandTiles
    {
        /// <summary>-landTiles: a trial, off without it.</summary>
        public static readonly bool Asked = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-landTiles") >= 0;

        const int Cells = 256, Group = 354;
        /// <summary>How far the camera may go before the next Tick, m.</summary>
        const float Slack = 20f;

        readonly Terrain whole;
        readonly GameObject root;
        readonly List<Terrain> tiles = new List<Terrain>();
        readonly List<float> tops = new List<float>();   // each one's highest ground over the map's corner, m
        readonly float side;

        public LandTiles(Terrain whole, float[,] heights)
        {
            this.whole = whole;
            var from = whole.terrainData;
            int across = (from.heightmapResolution - 1) / Cells;
            side = from.size.x / across;
            float high = from.size.y;
            root = new GameObject("Land tiles");
            root.transform.SetParent(whole.transform, false);   // at the map's corner, wherever it goes
            var part = new float[Cells + 1, Cells + 1];
            for (int z = 0; z < across; z++)
                for (int x = 0; x < across; x++)
                {
                    float top = 0f;
                    for (int j = 0; j <= Cells; j++)
                        for (int i = 0; i <= Cells; i++) top = Mathf.Max(top, part[j, i] = heights[z * Cells + j, x * Cells + i]);
                    var data = new TerrainData { name = "Land tile", hideFlags = HideFlags.DontSave };
                    data.heightmapResolution = Cells + 1;
                    data.alphamapResolution = 16;
                    data.baseMapResolution = 16;
                    data.size = new Vector3(side, high, side);
                    data.SetHeights(0, 0, part);
                    var go = new GameObject($"Land {x} {z}") { layer = whole.gameObject.layer };
                    go.transform.SetParent(root.transform, false);
                    go.transform.localPosition = new Vector3(x * side, 0f, z * side);
                    var t = go.AddComponent<Terrain>();
                    t.groupingID = Group;
                    t.allowAutoConnect = true;
                    t.terrainData = data;
                    t.materialTemplate = whole.materialTemplate;
                    t.heightmapPixelError = whole.heightmapPixelError;
                    t.basemapDistance = whole.basemapDistance;
                    t.drawInstanced = true;
                    t.drawTreesAndFoliage = false;
                    t.shadowCastingMode = whole.shadowCastingMode;
                    t.renderingLayerMask = whole.renderingLayerMask;
                    tiles.Add(t);
                    tops.Add(top * high);
                }
            Debug.Log($"[Land] {tiles.Count} tiles of {side:F0} m");
        }

        /// <summary>Once a frame: shadows as the whole's (LandShade), and no tile whose whole floor the sea hides from here: the
        /// shader's own test (IslandTerrain, SeabedHiddenAt) for the tile's highest ground at its nearest edge.</summary>
        public void Tick(Vector3 eye)
        {
            Vector4 cut = Shader.GetGlobalVector("_SeabedCut");
            bool cuts = cut.x > 0f && cut.z > 0.5f && eye.y > cut.y, easy = ((int)Shader.GetGlobalFloat("_SeabedEasy") & 1) != 0;
            float waves = 1f + 0.15f * Shader.GetGlobalVector("_OceanWindDir").z;
            for (int k = 0; k < tiles.Count; k++)
            {
                var t = tiles[k];
                Vector3 at = t.transform.position;
                float ground = at.y + tops[k], depth = cut.y - ground;
                bool hidden = false;
                if (cuts && depth > 0f)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs(eye.x - at.x - side * 0.5f) - side * 0.5f - Slack);
                    float dz = Mathf.Max(0f, Mathf.Abs(eye.z - at.z - side * 0.5f) - side * 0.5f - Slack), up = eye.y - ground;
                    up /= Mathf.Sqrt(dx * dx + dz * dz + up * up);
                    float path = depth / Mathf.Max(up, 0.25f);
                    if (easy) path = Mathf.Max(path, (depth - waves) / Mathf.Max(up, 0.01f));
                    hidden = path > cut.x * 1.15f;
                }
                if (t.drawHeightmap == hidden) t.drawHeightmap = !hidden;
                if (t.shadowCastingMode != whole.shadowCastingMode) t.shadowCastingMode = whole.shadowCastingMode;
            }
        }

        public void PixelError(float error)
        {
            foreach (var t in tiles) if (t != null) t.heightmapPixelError = error;
        }

        public void Drop()
        {
            foreach (var t in tiles)
                if (t != null) Object.DestroyImmediate(t.terrainData);
            tiles.Clear();
            if (root != null) Object.DestroyImmediate(root);
        }
    }
}
