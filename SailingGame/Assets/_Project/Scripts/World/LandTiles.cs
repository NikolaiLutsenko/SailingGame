using System;
using System.Collections;
using System.Collections.Generic;
using SailingGame.MapGen;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SailingGame.World
{
    /// <summary>
    /// The career's land drawn by tiles of 257² heights (≈ 632 m) with the islands' own material (#354). When the window over
    /// the world moves (IslandMap.Stream.cs) a tile whose land is the same stays as it is; others are filled a band of heights at a
    /// time, not drawn till all of them are there, and take the places of those left behind.
    /// </summary>
    sealed class LandTiles
    {
        public const int Cells = 256;
        const int Rows = 32, Group = 354;
        /// <summary>How far the camera may go before the next Tick, m.</summary>
        const float Slack = 20f;
        /// <summary>The same land from another window may come out a step or two off (its coordinates are rounded otherwise), ≈ 3 cm each.</summary>
        const int Rounding = 2;

        /// <summary>A window's land cut into tiles, made on the worker.</summary>
        public sealed class Sheet
        {
            public ushort[] fine;
            public int samples, across;
            /// <summary>Tiles the window has gone by since the one shown.</summary>
            public int shiftX, shiftZ;
            /// <summary>Of the tile's land every sample is as in the window shown: its tile stays.</summary>
            public bool[] same;
            public float[] top;   // the highest ground, 0…1
            /// <summary>Tiles both windows hold that are changed all the same: at an edge of either, where the land is sunk (WorldTerrain.Rim), and the rest,
            /// which should be none; the most a height of the rest is off by, steps.</summary>
            public int atEdge, inside, off;
        }

        /// <param name="was">the heights shown now, null: none</param>
        public static Sheet Cut(ushort[] fine, int samples, ushort[] was, int shiftX, int shiftZ)
        {
            var s = new Sheet { fine = fine, samples = samples, across = (samples - 1) / Cells, shiftX = shiftX, shiftZ = shiftZ };
            int across = s.across;
            s.same = new bool[across * across];
            s.top = new float[across * across];
            System.Threading.Tasks.Parallel.For(0, across * across, MapThreads.Options, k =>
            {
                int x = k % across, z = k / across, ox = x + shiftX, oz = z + shiftZ;
                bool same = was != null && ox >= 0 && oz >= 0 && ox < across && oz < across;
                int top = 0, off = 0;
                bool both = same;
                for (int j = 0; j <= Cells; j++)
                {
                    int at = (z * Cells + j) * samples + x * Cells, old = (oz * Cells + j) * samples + ox * Cells;
                    for (int i = 0; i <= Cells; i++)
                    {
                        int h = fine[at + i];
                        if (h > top) top = h;
                        if (both) off = Math.Max(off, Math.Abs(was[old + i] - h));
                    }
                }
                same = both && off <= Rounding;
                if (both && !same)
                    lock (s)
                    {
                        bool Edge(int a, int b) => a == 0 || b == 0 || a == across - 1 || b == across - 1;
                        if (Edge(x, z) || Edge(ox, oz)) s.atEdge++;
                        else { s.inside++; s.off = Math.Max(s.off, off); }
                    }
                s.same[k] = same;
                s.top[k] = top / IslandMap.FineMax;
            });
            return s;
        }

        sealed class Tile { public Terrain terrain; public float top; public Tile before; public int until; public float untilTime; }   // before: the one it takes the place of

        readonly GameObject root;
        readonly Vector3 size;       // a tile's
        readonly Material material;
        readonly List<Tile> all = new List<Tile>();
        readonly Stack<Tile> spare = new Stack<Tile>();
        readonly float[,] band = new float[Rows, Cells + 1], last = new float[Rows + 1, Cells + 1];
        Tile[] shown, coming;
        int across;
        float pixelError = 5f;

        /// <summary>For the sweeps and captures: no land drawn.</summary>
        public bool Hidden;
        public ShadowCastingMode Shadows = ShadowCastingMode.On;

        public LandTiles(Transform parent, Material material, float side, float high)
        {
            this.material = material;
            size = new Vector3(side, high, side);
            root = new GameObject("Land tiles") { layer = parent.gameObject.layer };
            root.transform.SetParent(parent, false);
        }

        Tile New()
        {
            var data = new TerrainData { name = "Land tile", hideFlags = HideFlags.DontSave };
            data.heightmapResolution = Cells + 1;
            data.alphamapResolution = 16;
            data.baseMapResolution = 16;
            data.size = size;
            var go = new GameObject("Land") { layer = root.layer };
            go.transform.SetParent(root.transform, false);
            var t = go.AddComponent<Terrain>();
            t.enabled = false;
            t.groupingID = Group;
            t.allowAutoConnect = false;
            t.terrainData = data;
            t.materialTemplate = material;
            t.heightmapPixelError = pixelError;
            t.basemapDistance = 100000f;
            t.drawInstanced = true;
            t.drawTreesAndFoliage = false;
            t.shadowCastingMode = Shadows;
            var tile = new Tile { terrain = t };
            all.Add(tile);
            return tile;
        }

        /// <summary>Fills the tiles the window needs, a short step at a time (each under ≈ 2 ms, #353); they are not drawn yet.</summary>
        /// <param name="corner">the window's corner and lowest ground in the scene</param>
        public IEnumerator Bring(Sheet s, Vector3 corner)
        {
            across = s.across;
            coming = new Tile[across * across];
            for (int k = 0; k < coming.Length; k++)
            {
                if (s.same[k]) continue;
                int x = k % across, z = k / across;
                if (spare.Count == 0) { spare.Push(New()); yield return null; }
                var tile = coming[k] = spare.Pop();
                tile.top = s.top[k] * size.y;
                tile.terrain.transform.position = corner + new Vector3(x * size.x, 0f, z * size.z);
                var data = tile.terrain.terrainData;
                for (int from = 0; from < Cells; from += Rows)
                {
                    var b = from + Rows == Cells ? last : band;
                    for (int j = 0; j < b.GetLength(0); j++)
                    {
                        int at = (z * Cells + from + j) * s.samples + x * Cells;
                        for (int i = 0; i <= Cells; i++) b[j, i] = s.fine[at + i] / IslandMap.FineMax;
                    }
                    data.SetHeightsDelayLOD(0, from, b);
                    yield return null;
                }
                data.SyncHeightmap();
                yield return null;
            }
        }

        /// <summary>Tiles that begin to be drawn in a frame: all at once were a stall of 0.2–0.8 s.</summary>
        internal static int RiseAFrame = 3;
        /// <summary>A tile stays under the one in its place for so long. After 3 frames, as it was, a detailed island was once gone for a frame, the sky
        /// in its place (the user, 2026-12-30); Unity does not tell when a terrain has been drawn.</summary>
        const int OverFrames = 30;
        const float OverFor = 0.5f;   // s
        readonly List<Tile> rising = new List<Tile>();   // the nearest last

        /// <summary>Some of the window's tiles are still to be drawn.</summary>
        public bool Rising => rising.Count > 0 || leaving.Count > 0;
        readonly List<Tile> leaving = new List<Tile>();   // still drawn: the new ones in their places are not on the screen yet

        void Rise(int most)
        {
            for (int k = leaving.Count - 1; k >= 0; k--)
                if (Time.frameCount >= leaving[k].until && Time.unscaledTime >= leaving[k].untilTime) { Leave(leaving[k]); leaving.RemoveAt(k); }
            for (int n = 0; n < most && rising.Count > 0; n++)
            {
                var t = rising[rising.Count - 1];
                rising.RemoveAt(rising.Count - 1);
                t.terrain.enabled = true;
                if (t.before == null) continue;
                t.before.until = Time.frameCount + OverFrames;
                t.before.untilTime = Time.unscaledTime + OverFor;
                leaving.Add(t.before);
                t.before = null;
            }
        }

        void Leave(Tile t)
        {
            t.terrain.enabled = false;
            spare.Push(t);
        }

        /// <summary>The tiles the window has left are not drawn from now on, those brought are.</summary>
        /// <param name="from">a few a frame, the nearest to this place of the scene first; null: all at once</param>
        public void Show(Sheet s, Vector3? from)
        {
            var now = coming;
            coming = null;
            for (int k = 0; k < now.Length; k++)
            {
                if (!s.same[k]) continue;
                int old = (k / across + s.shiftZ) * across + k % across + s.shiftX;
                now[k] = shown[old];
                shown[old] = null;
            }
            for (int old = 0; shown != null && old < shown.Length; old++)
            {
                if (shown[old] == null) continue;
                int x = old % across - s.shiftX, z = old / across - s.shiftZ;
                if (from != null && x >= 0 && z >= 0 && x < across && z < across) now[z * across + x].before = shown[old];
                else Leave(shown[old]);
            }
            shown = now;
            rising.Clear();
            foreach (var t in shown) if (!t.terrain.enabled) rising.Add(t);
            if (from is Vector3 ship)
            {
                float Off(Tile t)
                {
                    Vector3 d = t.terrain.transform.position + size * 0.5f - ship;
                    return d.x * d.x + d.z * d.z;
                }
                rising.Sort((a, b) => Off(b).CompareTo(Off(a)));
            }
            else Rise(int.MaxValue);
            Terrain At(int x, int z) => x < 0 || z < 0 || x >= across || z >= across ? null : shown[z * across + x].terrain;
            for (int z = 0; z < across; z++)
                for (int x = 0; x < across; x++) At(x, z).SetNeighbors(At(x - 1, z), At(x, z + 1), At(x + 1, z), At(x, z - 1));
        }

        /// <summary>Once a frame: no tile whose whole floor the sea hides from here: the shader's own test (IslandTerrain,
        /// SeabedHiddenAt) for the tile's highest ground at its nearest edge.</summary>
        public void Tick(Vector3 eye)
        {
            if (shown == null) return;
            Rise(RiseAFrame);
            Vector4 cut = Shader.GetGlobalVector("_SeabedCut");
            bool cuts = cut.x > 0f && cut.z > 0.5f && eye.y > cut.y, easy = ((int)Shader.GetGlobalFloat("_SeabedEasy") & 1) != 0;
            float waves = 1f + 0.15f * Shader.GetGlobalVector("_OceanWindDir").z, side = size.x;
            foreach (var tile in shown)
            {
                var t = tile.terrain;
                Vector3 at = t.transform.position;
                float ground = at.y + tile.top, depth = cut.y - ground;
                bool hidden = Hidden;
                if (cuts && depth > 0f && !hidden)
                {
                    float dx = Mathf.Max(0f, Mathf.Abs(eye.x - at.x - side * 0.5f) - side * 0.5f - Slack);
                    float dz = Mathf.Max(0f, Mathf.Abs(eye.z - at.z - side * 0.5f) - side * 0.5f - Slack), up = eye.y - ground;
                    up /= Mathf.Sqrt(dx * dx + dz * dz + up * up);
                    float path = depth / Mathf.Max(up, 0.25f);
                    if (easy) path = Mathf.Max(path, (depth - waves) / Mathf.Max(up, 0.01f));
                    hidden = path > cut.x * 1.15f;
                }
                if (t.drawHeightmap == hidden) t.drawHeightmap = !hidden;
                if (t.shadowCastingMode != Shadows) t.shadowCastingMode = Shadows;
            }
        }

        public float PixelError
        {
            get => pixelError;
            set { pixelError = value; foreach (var t in all) t.terrain.heightmapPixelError = value; }
        }

        /// <summary>The scene's zero has moved.</summary>
        public void Carry(Vector3 by) => root.transform.position += by;

        /// <summary>The tiles brought will not be shown.</summary>
        public void Forget()
        {
            if (coming == null) return;
            foreach (var t in coming) if (t != null) spare.Push(t);
            coming = null;
        }

        public void Drop()
        {
            foreach (var t in all)
                if (t.terrain != null) Object.DestroyImmediate(t.terrain.terrainData);
            all.Clear();
            if (root != null) Object.DestroyImmediate(root);
        }
    }
}
