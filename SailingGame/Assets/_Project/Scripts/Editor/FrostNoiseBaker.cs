using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Bakes the ships' frost noise (MECHANICS.md M14.8) into five 3D textures, one picked at random each session
    /// (Weather/WetSurfaces): the shader's value noise (ShipSurfaceInput.hlsl, ShipNoise3, same hash), its lattice repeating
    /// every 16 cells so the texture tiles, 4 texels a cell (the smooth fade between lattice points baked in; the hardware
    /// blends texels linearly). Each texture its own seed. A sample read three times a pixel instead of three procedural
    /// noises: 0.5 ms GPU in a blizzard was 5x the task's budget (2026-12-12).
    /// </summary>
    public static class FrostNoiseBaker
    {
        public const int Count = 5, Cells = 16, PerCell = 4, Size = Cells * PerCell;
        const string Folder = "Assets/_Project/Shaders/Resources/FrostNoise";

        [MenuItem("SailingGame/Bake Frost Noise")]
        public static void Bake()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/_Project/Shaders/Resources", "FrostNoise");
            for (int k = 0; k < Count; k++)
            {
                var seed = new Vector3(k * 37.13f, k * 11.71f + 3f, k * 23.37f + 7f);
                var lattice = new float[Cells * Cells * Cells];
                for (int z = 0; z < Cells; z++)
                    for (int y = 0; y < Cells; y++)
                        for (int x = 0; x < Cells; x++)
                            lattice[x + Cells * (y + Cells * z)] = Hash(new Vector3(x, y, z) + seed);
                var values = new float[Size * Size * Size];
                double sum = 0;
                for (int z = 0; z < Size; z++)
                    for (int y = 0; y < Size; y++)
                        for (int x = 0; x < Size; x++)
                        {
                            // The texel's centre, in lattice cells
                            float v = Noise(lattice, (x + 0.5f) / PerCell, (y + 0.5f) / PerCell, (z + 0.5f) / PerCell);
                            values[x + Size * (y + Size * z)] = v;
                            sum += v;
                        }
                // Each one's mean exactly 0.5: the shader's thresholds give the same share of the area with any of them
                // (unshifted, one of them gave 62% where 60% was asked)
                float shift = 0.5f - (float)(sum / values.Length);
                var data = new byte[values.Length];
                for (int i = 0; i < values.Length; i++) data[i] = (byte)Mathf.Clamp(Mathf.RoundToInt((values[i] + shift) * 255f), 0, 255);
                var tex = new Texture3D(Size, Size, Size, TextureFormat.R8, false)
                {
                    name = "FrostNoise" + k, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, anisoLevel = 0,
                };
                tex.SetPixelData(data, 0);
                tex.Apply(false, true);
                string path = $"{Folder}/FrostNoise{k}.asset";
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.CreateAsset(tex, path);
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[FrostNoise] baked {Count} textures {Size}^3 R8 into {Folder}");
        }

        // ShipHash3 of ShipSurfaceInput.hlsl
        static float Hash(Vector3 p)
        {
            p = new Vector3(Frac(p.x * 0.3183099f + 0.1f), Frac(p.y * 0.3183099f + 0.1f), Frac(p.z * 0.3183099f + 0.1f)) * 17f;
            return Frac(p.x * p.y * p.z * (p.x + p.y + p.z));
        }

        static float Frac(float v) => v - Mathf.Floor(v);

        // ShipNoise3 of ShipSurfaceInput.hlsl over a lattice that repeats every Cells
        static float Noise(float[] lat, float px, float py, float pz)
        {
            int ix = Mathf.FloorToInt(px), iy = Mathf.FloorToInt(py), iz = Mathf.FloorToInt(pz);
            float fx = S(px - ix), fy = S(py - iy), fz = S(pz - iz);
            float L(int x, int y, int z) => lat[W(ix + x) + Cells * (W(iy + y) + Cells * W(iz + z))];
            float a = Mathf.Lerp(Mathf.Lerp(L(0, 0, 0), L(1, 0, 0), fx), Mathf.Lerp(L(0, 1, 0), L(1, 1, 0), fx), fy);
            float b = Mathf.Lerp(Mathf.Lerp(L(0, 0, 1), L(1, 0, 1), fx), Mathf.Lerp(L(0, 1, 1), L(1, 1, 1), fx), fy);
            return Mathf.Lerp(a, b, fz);
        }

        static float S(float f) => f * f * (3f - 2f * f);
        static int W(int i) => ((i % Cells) + Cells) % Cells;

        /// <summary>Batch: Unity.exe -batchmode -quit -executeMethod SailingGame.EditorTools.FrostNoiseBaker.BakeBatch</summary>
        public static void BakeBatch() => Bake();
    }
}
