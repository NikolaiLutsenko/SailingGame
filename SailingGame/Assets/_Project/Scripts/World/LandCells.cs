using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// The career's land (MECHANICS.md M22.15, #379), drawn by patches of our own, the same from the shore to the horizon; the heights are read from the
    /// window's texture on the video card (LandSkin), nothing else is brought there for it.
    /// Each patch has its level by the error it may make on the screen, a number with a fraction: between two levels the heights go over smoothly
    /// (IslandTerrain.shader, _LAND_CELLS). A side takes the coarser of its two patches' levels, a corner the coarsest of four, so the borders meet
    /// exactly. Past <see cref="DetailTo"/> only the island's own grid of 16 m is left, as from its file; the small relief grows on it nearer by.
    /// </summary>
    [DefaultExecutionOrder(2000)]   // after the camera has moved this frame: by the last one's view a fast turn showed the sky where the land was to be
    public sealed class LandCells : MonoBehaviour
    {
        const int Quads = LandPatches.Quads, Levels = LandPatches.Levels;
        /// <summary>How many times farther the patches the waterline runs through keep each level.</summary>
        const float ShoreFarther = 4f;
        const float Earth = 2f * 6360000f, EarthFrom = 4000f;   // as in the shader

        [StructLayout(LayoutKind.Sequential)]
        struct Cell { public Vector4 edge, corner, at; }   // edge: x−, x+, z−, z+; corner: −−, +−, −+, ++; at: the first sample x, z, the level

        public static LandCells Instance { get; private set; }
        /// <summary>For the sweeps and captures: no land drawn.</summary>
        public static bool Hidden;
        /// <summary>The land goes into the sun's shadow map (LandShade puts it out).</summary>
        public static bool Casts;
        /// <summary>The error allowed on the screen, pixels (IslandMap.ApplyPixelError).</summary>
        public static float PixelError = 5f;
        /// <summary>The small relief is whole nearer than the first, gone past the second, m.</summary>
        const float DetailFrom = 3000f, DetailTo = 4000f;   // the user, 2026-12-30
        LandGround land;
        MapGen.MapData map;
        Material material;
        MaterialPropertyBlock[] blocks;
        Mesh[] meshes;
        GraphicsBuffer buffer;
        Texture2D coarse;
        int side;   // patches
        float patch;   // m
        float[] errors, low, top, level;   // errors: (Levels + 1) a patch, m, growing
        bool[] seen;
        Cell[] cells;
        readonly Plane[] frustum = new Plane[6];
        internal int Drawn, Triangles;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Core.Looks.Off || Instance != null) return;
            var go = new GameObject("~Land cells");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<LandCells>();
        }

        void LateUpdate()
        {
            using var perf = Core.PerfTimer.Measure("Cells");
            var isles = IslandMap.Instance;
            if (isles == null || isles.Land == null || isles.Land.Patches == null) { if (material != null) Free(); land = null; return; }
            if (land != isles.Land) Begin(isles);
            if (!Hidden) Draw(isles);
        }

        /// <summary>Another window: in the same frame the heights on the video card are its own, so the patches are too.</summary>
        void Begin(IslandMap isles)
        {
            (land, map) = (isles.Land, isles.Map);
            var p = land.Patches;
            (errors, low, top) = (p.Errors, p.Low, p.Top);
            if (material == null || p.Side != side)
            {
                Free();
                side = p.Side;
                level = new float[side * side];
                seen = new bool[side * side];
                cells = new Cell[side * side];
                Finish();
            }
            patch = Quads * land.Step;
            Dress();
        }

        /// <summary>The window's own: the island's grid and what the land's material has now.</summary>
        void Dress()
        {
            int res = map.resolution;
            if (coarse == null || coarse.width != map.resolution)
            {
                if (coarse != null) Destroy(coarse);
                coarse = new Texture2D(res, res, TextureFormat.RFloat, false, true) { name = "Island grid", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            }
            var heights = coarse.GetPixelData<float>(0);
            float floor = land.Place.y;
            for (int i = 0; i < heights.Length; i++) heights[i] = map.height[i] - floor;
            coarse.Apply(false);
            material.CopyPropertiesFromMaterial(land.Material);
            material.EnableKeyword("_LAND_CELLS");
        }

        void Finish()
        {
            meshes = new Mesh[Levels + 1];
            for (int l = 0; l <= Levels; l++) meshes[l] = Grid(1 << l);
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, side * side, Marshal.SizeOf<Cell>());
            material = new Material(land.Material) { name = "Land cells", hideFlags = HideFlags.DontSave };
            material.EnableKeyword("_LAND_CELLS");
            Core.LandDepth.Take(material);
            blocks = new MaterialPropertyBlock[Levels + 1];
            for (int l = 0; l <= Levels; l++) blocks[l] = new MaterialPropertyBlock();
        }

        static Mesh Grid(int step)
        {
            int n = Quads / step;
            var at = new Vector3[(n + 1) * (n + 1)];
            for (int z = 0; z <= n; z++) for (int x = 0; x <= n; x++) at[z * (n + 1) + x] = new Vector3(x * step, 0f, z * step);
            var tris = new int[n * n * 6];
            for (int z = 0, k = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    int a = z * (n + 1) + x, b = a + n + 1;
                    tris[k++] = a; tris[k++] = b; tris[k++] = b + 1;
                    tris[k++] = a; tris[k++] = b + 1; tris[k++] = a + 1;
                }
            var mesh = new Mesh { name = $"Land patch {step}", hideFlags = HideFlags.DontSave };
            mesh.vertices = at;
            mesh.triangles = tris;
            mesh.UploadMeshData(true);
            return mesh;
        }

        void Draw(IslandMap isles)
        {
            var cam = Camera.main;
            if (cam == null) return;
            GeometryUtility.CalculateFrustumPlanes(cam, frustum);
            Vector3 eye = cam.transform.position, corner = land.Place;
            // the error allowed, m a metre of the way: the setting's share of the screen's height
            float allowed = PixelError / Screen.height * 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            Vector4 cut = Shader.GetGlobalVector("_SeabedCut");
            bool cuts = cut.x > 0f && cut.z > 0.5f && eye.y > cut.y;
            float spare = FarIslands.Forming ? 80f : 0f;   // m: in the far model's shape yet
            for (int k = 0; k < level.Length; k++)
            {
                float x0 = corner.x + k % side * patch, z0 = corner.z + k / side * patch, y0 = corner.y + low[k], y1 = corner.y + top[k];
                float dx = Mathf.Max(0f, Mathf.Abs(eye.x - x0 - patch * 0.5f) - patch * 0.5f), dz = Mathf.Max(0f, Mathf.Abs(eye.z - z0 - patch * 0.5f) - patch * 0.5f);
                float dy = Mathf.Max(0f, Mathf.Max(y0 - eye.y, eye.y - y1)), way = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
                // a beach is almost flat: a little off in height moves the waterline by metres, and the patches were seen as squares (the user, 2026-12-30: × 4)
                float may = way * allowed * (y0 < 4f && y1 > -1f ? 1f / ShoreFarther : 1f);
                int e = k * (Levels + 1), l = 0;
                while (l < Levels && errors[e + l + 1] <= may) l++;
                level[k] = l == Levels ? Levels : l + Mathf.Clamp01((may - errors[e + l]) / (errors[e + l + 1] - errors[e + l]));
                bool hidden = false;
                float depth = cut.y - y1;
                if (cuts && depth > 0f)   // the sea hides its floor (the shader: SeabedHiddenAt)
                {
                    float up = (eye.y - y1) / Mathf.Max(1f, Mathf.Sqrt(dx * dx + dz * dz + (eye.y - y1) * (eye.y - y1)));
                    hidden = depth / Mathf.Max(up, 0.25f) > cut.x * 1.15f;
                }
                float sunk = Mathf.Max(0f, way + patch * 1.5f - EarthFrom);
                sunk = sunk * sunk / Earth;
                var box = new Bounds();
                box.SetMinMax(new Vector3(x0, y0 - sunk - 12f - spare, z0), new Vector3(x0 + patch, y1 + 1f + spare, z0 + patch));
                seen[k] = !hidden && GeometryUtility.TestPlanesAABB(frustum, box);
            }

            float At(int x, int z) => x < 0 || z < 0 || x >= side || z >= side ? 0f : level[z * side + x];
            Span<int> from = stackalloc int[Levels + 2];
            from.Clear();
            for (int k = 0; k < level.Length; k++) if (seen[k]) from[(int)level[k] + 1]++;
            for (int l = 0; l <= Levels; l++) from[l + 1] += from[l];
            Span<int> next = stackalloc int[Levels + 1];
            for (int l = 0; l <= Levels; l++) next[l] = from[l];
            for (int k = 0; k < level.Length; k++)
            {
                if (!seen[k]) continue;
                int x = k % side, z = k / side;
                float own = level[k], w = Mathf.Max(own, At(x - 1, z)), e = Mathf.Max(own, At(x + 1, z)), s = Mathf.Max(own, At(x, z - 1)), n = Mathf.Max(own, At(x, z + 1));
                cells[next[(int)own]++] = new Cell
                {
                    edge = new Vector4(w, e, s, n),
                    corner = new Vector4(Mathf.Max(Mathf.Max(w, s), At(x - 1, z - 1)), Mathf.Max(Mathf.Max(e, s), At(x + 1, z - 1)),
                                         Mathf.Max(Mathf.Max(w, n), At(x - 1, z + 1)), Mathf.Max(Mathf.Max(e, n), At(x + 1, z + 1))),
                    at = new Vector4(x * Quads, z * Quads, own, 0f),
                };
            }
            Drawn = from[Levels + 1];
            Triangles = 0;
            if (Drawn == 0) return;
            buffer.SetData(cells, 0, 0, Drawn);
            var all = new Bounds(corner + land.Size * 0.5f, land.Size + Vector3.one * 1000f);
            for (int l = 0; l <= Levels; l++)
            {
                int count = from[l + 1] - from[l];
                if (count == 0) continue;
                var b = blocks[l];
                b.SetBuffer("_Cells", buffer);
                b.SetFloat("_CellFrom", from[l]);
                b.SetTexture("_CellCoarse", coarse);
                b.SetVector("_CellInfo", new Vector4(1f / map.cellSize, 1f / map.resolution, DetailFrom, DetailTo));
                var rp = new RenderParams(material) { layer = isles.gameObject.layer, worldBounds = all, matProps = b, receiveShadows = true, shadowCastingMode = Casts ? ShadowCastingMode.On : ShadowCastingMode.Off };
                Graphics.RenderMeshPrimitives(rp, meshes[l], 0, count);
                int q = Quads >> l;
                Triangles += count * q * q * 2;
            }
        }

        void Free()
        {
            buffer?.Release();
            buffer = null;
            if (coarse != null) Destroy(coarse);
            if (material != null) Destroy(material);
            if (meshes != null) foreach (var m in meshes) Destroy(m);
            meshes = null;
            (coarse, material) = (null, null);
        }

        void OnDestroy() { Free(); if (Instance == this) Instance = null; }
    }
}
