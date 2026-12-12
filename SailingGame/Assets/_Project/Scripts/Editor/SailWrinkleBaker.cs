using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Bakes the wrinkles of a furled sail into a tiling texture (MECHANICS.md -> M7.4): the frigate model's furled
    /// bundles are sculpted cloth, too heavy for the game (11..38k vertices each). Each is unwrapped round its own axis
    /// (local Z runs along a bundle) into a map of how far its outer cloth stands from the axis; the big shape (the bunt,
    /// the sag) is taken away, the wrinkles stay. A piece of three bundles side by side makes one seamless strip,
    /// TileMetres along the yard by one turn round the roll. The sail shader lays it on the canvas rolled up on its yard.
    /// Out: R = slope along (dh/dx, m/m), G = slope round (dh per turn), B = height (creases dark), A unused.
    /// </summary>
    public static class SailWrinkleBaker
    {
        const string SourceDir = "Assets/_Project/Art/Ships/AleksandrFrigate/Generated/Rig/";
        static readonly string[] Bundles = { "Mast1_Yard2_Furled", "Mast2_Yard2_Furled", "Mast3_Yard2_Furled" };
        public const string Output = "Assets/_Project/Art/SailSets/Resources/SailSets/Sailcloth_Furled.png";

        /// <summary>Metres of yard one tile covers (SailCanvas.shader: furlTile).</summary>
        public const float TileMetres = 6f;
        /// <summary>Slopes stored: along ±SlopeAlong (m/m), round ±SlopeRound (m per turn); height ±HeightRange (m). As in the shader.</summary>
        public const float SlopeAlong = 1f, SlopeRound = 12f, HeightRange = 0.1f;

        const int Width = 1024, Height = 256;          // along x round
        const float Cell = 0.006f;                     // m along, while unwrapping
        const int Around = 256;                        // cells round
        const float Overlap = 0.5f;                    // m: one piece fades into the next over this much

        [MenuItem("SailingGame/Bake Furled Sail Wrinkles")]
        public static void Menu() => Bake();

        /// <summary>-batchmode -executeMethod SailingGame.EditorTools.SailWrinkleBaker.Batch</summary>
        public static void Batch()
        {
            Bake();
            EditorApplication.Exit(0);
        }

        sealed class Unwrapped
        {
            public float[] h;       // wrinkles, m (cells: along * Around + round)
            public int along;
            public float zMin, radius;
        }

        static void Bake()
        {
            var pieces = new List<Unwrapped>();
            foreach (var name in Bundles)
            {
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(SourceDir + name + ".asset");
                if (mesh == null) { Debug.LogWarning($"[Wrinkles] {name}: no mesh"); continue; }
                pieces.Add(Unwrap(mesh, name));
            }
            if (pieces.Count == 0) { Debug.LogError("[Wrinkles] nothing to bake"); return; }

            float piece = TileMetres / pieces.Count;
            var hgt = new float[Width * Height];
            for (int x = 0; x < Width; x++)
            {
                float X = (x + 0.5f) / Width * TileMetres;
                int k = Mathf.Min((int)(X / piece), pieces.Count - 1);
                float local = X - k * piece;
                var cur = pieces[k];
                var prev = pieces[(k + pieces.Count - 1) % pieces.Count];
                float w = Mathf.SmoothStep(0f, 1f, local / Overlap);
                for (int y = 0; y < Height; y++)
                {
                    float round = (y + 0.5f) / Height;
                    float a = Sample(cur, Start(cur) + local, round);
                    if (w < 1f) a = Mathf.Lerp(Sample(prev, Start(prev) + piece + local, round), a, w);
                    hgt[y * Width + x] = a;
                }
            }

            var tex = new Texture2D(Width, Height, TextureFormat.RGBA32, false, true);
            var px = new Color32[Width * Height];
            float dx = TileMetres / Width;
            var slopes = new List<float>();
            var rounds = new List<float>();
            var heights = new List<float>();
            var preview = new Texture2D(Width, Height, TextureFormat.RGBA32, false, true);
            var pv = new Color32[Width * Height];
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                float h = hgt[y * Width + x];
                float sx = (hgt[y * Width + (x + 1) % Width] - hgt[y * Width + (x + Width - 1) % Width]) / (2f * dx);
                float sy = (hgt[((y + 1) % Height) * Width + x] - hgt[((y + Height - 1) % Height) * Width + x]) * Height / 2f;
                if ((x & 3) == 0 && (y & 3) == 0) { slopes.Add(Mathf.Abs(sx)); rounds.Add(Mathf.Abs(sy)); heights.Add(Mathf.Abs(h)); }
                byte g = Enc(h / HeightRange);
                pv[y * Width + x] = new Color32(g, g, g, 255);
                px[y * Width + x] = new Color32(Enc(sx / SlopeAlong), Enc(sy / SlopeRound), Enc(h / HeightRange), 255);
            }
            slopes.Sort(); rounds.Sort(); heights.Sort();
            preview.SetPixels32(pv);
            File.WriteAllBytes("Logs/wrinkles_height.png", preview.EncodeToPNG());
            Object.DestroyImmediate(preview);
            float P(List<float> l, float q) => l[Mathf.Min(l.Count - 1, (int)(l.Count * q))];
            Debug.Log($"[Wrinkles] |slope along| 50/95/99%: {P(slopes, .5f):F2}/{P(slopes, .95f):F2}/{P(slopes, .99f):F2} m/m; |slope round| {P(rounds, .5f):F2}/{P(rounds, .95f):F2}/{P(rounds, .99f):F2} m/turn; |height| {P(heights, .5f):F3}/{P(heights, .95f):F3}/{P(heights, .99f):F3} m");
            tex.SetPixels32(px);
            tex.Apply(false);
            File.WriteAllBytes(Output, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(Output);
            if (AssetImporter.GetAtPath(Output) is TextureImporter ti)
            {
                ti.sRGBTexture = false;
                ti.textureType = TextureImporterType.Default;
                ti.wrapMode = TextureWrapMode.Repeat;
                ti.mipmapEnabled = true;
                ti.filterMode = FilterMode.Trilinear;
                ti.anisoLevel = 4;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
                ti.SaveAndReimport();
            }
            Debug.Log($"[Wrinkles] baked {pieces.Count} bundles into {Output}: {TileMetres} m a tile, slope along median {slopes[slopes.Count / 2]:F2}, 95% {slopes[(int)(slopes.Count * 0.95f)]:F2} m/m");
        }

        static byte Enc(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(0.5f + 0.5f * v) * 255f);

        /// <summary>Where in a bundle its piece starts, m along: in the middle part, clear of its ends.</summary>
        static float Start(Unwrapped u) => Mathf.Max(0f, 0.5f * (u.along * Cell) - 0.5f * (TileMetres / Bundles.Length + Overlap));

        static float Sample(Unwrapped u, float z, float round)
        {
            float fz = Mathf.Clamp(z / Cell, 0f, u.along - 1.001f);
            int z0 = (int)fz;
            float tz = fz - z0;
            float fr = round * Around - 0.5f;
            int r0 = Mathf.FloorToInt(fr);
            float tr = fr - r0;
            int ra = ((r0 % Around) + Around) % Around, rb = (ra + 1) % Around;
            float a = Mathf.Lerp(u.h[z0 * Around + ra], u.h[z0 * Around + rb], tr);
            float b = Mathf.Lerp(u.h[(z0 + 1) * Around + ra], u.h[(z0 + 1) * Around + rb], tr);
            return Mathf.Lerp(a, b, tz);
        }

        static Unwrapped Unwrap(Mesh mesh, string name)
        {
            var verts = mesh.vertices;
            // The canvas: the biggest submesh (the other is the gaskets)
            int best = 0;
            for (int s = 1; s < mesh.subMeshCount; s++)
                if (mesh.GetSubMesh(s).indexCount > mesh.GetSubMesh(best).indexCount) best = s;
            var tris = mesh.GetTriangles(best);

            float zMin = float.MaxValue, zMax = float.MinValue;
            foreach (int i in tris) { zMin = Mathf.Min(zMin, verts[i].z); zMax = Mathf.Max(zMax, verts[i].z); }
            int along = Mathf.Max(8, Mathf.CeilToInt((zMax - zMin) / Cell));

            // The bundle's own axis: the middle of its cloth at each place along it (it sags and is fatter in the bunt)
            const int Slices = 64;
            var sum = new Vector2[Slices];
            var cnt = new int[Slices];
            foreach (int i in tris)
            {
                int s = Mathf.Clamp((int)((verts[i].z - zMin) / (zMax - zMin) * Slices), 0, Slices - 1);
                sum[s] += new Vector2(verts[i].x, verts[i].y);
                cnt[s]++;
            }
            var centre = new Vector2[Slices];
            for (int s = 0; s < Slices; s++)
            {
                Vector2 c = Vector2.zero;
                float wsum = 0f;
                for (int j = Mathf.Max(0, s - 3); j <= Mathf.Min(Slices - 1, s + 3); j++)
                    if (cnt[j] > 0) { c += sum[j] / cnt[j]; wsum += 1f; }
                centre[s] = wsum > 0f ? c / wsum : Vector2.zero;
            }
            Vector2 Centre(float z)
            {
                float f = Mathf.Clamp((z - zMin) / (zMax - zMin) * Slices - 0.5f, 0f, Slices - 1.001f);
                int s = (int)f;
                return Vector2.Lerp(centre[s], centre[s + 1], f - s);
            }

            // Unwrap: for every cell (along, round), how far the outermost cloth stands from the axis
            var r = new float[along * Around];
            for (int i = 0; i < r.Length; i++) r[i] = -1f;
            var pz = new float[3];
            var pa = new float[3];
            var pr = new float[3];
            const float TwoPi = Mathf.PI * 2f;
            for (int t = 0; t < tris.Length; t += 3)
            {
                for (int k = 0; k < 3; k++)
                {
                    var v = verts[tris[t + k]];
                    var d = new Vector2(v.x, v.y) - Centre(v.z);
                    pz[k] = (v.z - zMin) / Cell;
                    pa[k] = Mathf.Atan2(d.y, d.x) / TwoPi * Around;
                    pr[k] = d.magnitude;
                }
                // Keep the triangle in one piece round the seam at -pi
                for (int k = 1; k < 3; k++)
                {
                    if (pa[k] - pa[0] > Around * 0.5f) pa[k] -= Around;
                    else if (pa[0] - pa[k] > Around * 0.5f) pa[k] += Around;
                }
                int z0 = Mathf.FloorToInt(Mathf.Min(pz[0], Mathf.Min(pz[1], pz[2])));
                int z1 = Mathf.CeilToInt(Mathf.Max(pz[0], Mathf.Max(pz[1], pz[2])));
                int a0 = Mathf.FloorToInt(Mathf.Min(pa[0], Mathf.Min(pa[1], pa[2])));
                int a1 = Mathf.CeilToInt(Mathf.Max(pa[0], Mathf.Max(pa[1], pa[2])));
                if (a1 - a0 > Around / 4) continue;         // round the axis itself (an end cap): no wrinkle to see
                float den = (pa[1] - pa[2]) * (pz[0] - pz[2]) + (pz[2] - pz[1]) * (pa[0] - pa[2]);
                if (Mathf.Abs(den) < 1e-9f) continue;
                for (int zi = Mathf.Max(z0, 0); zi <= Mathf.Min(z1, along - 1); zi++)
                for (int ai = a0; ai <= a1; ai++)
                {
                    float cz = zi + 0.5f, ca = ai + 0.5f;
                    float w0 = ((pa[1] - pa[2]) * (cz - pz[2]) + (pz[2] - pz[1]) * (ca - pa[2])) / den;
                    float w1 = ((pa[2] - pa[0]) * (cz - pz[2]) + (pz[0] - pz[2]) * (ca - pa[2])) / den;
                    float w2 = 1f - w0 - w1;
                    if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;
                    int idx = zi * Around + ((ai % Around) + Around) % Around;
                    float rad = w0 * pr[0] + w1 * pr[1] + w2 * pr[2];
                    if (rad > r[idx]) r[idx] = rad;
                }
            }

            // Cells no cloth covered (between the triangles, under the yard): from their neighbours
            int empty = 0;
            for (int pass = 0; pass < 64; pass++)
            {
                empty = 0;
                var next = (float[])r.Clone();
                for (int zi = 0; zi < along; zi++)
                for (int ai = 0; ai < Around; ai++)
                {
                    int idx = zi * Around + ai;
                    if (r[idx] >= 0f) continue;
                    float s = 0f; int n = 0;
                    void Add(int z, int a) { if (z < 0 || z >= along) return; float q = r[z * Around + (a + Around) % Around]; if (q >= 0f) { s += q; n++; } }
                    Add(zi - 1, ai); Add(zi + 1, ai); Add(zi, ai - 1); Add(zi, ai + 1);
                    if (n > 0) next[idx] = s / n; else empty++;
                }
                r = next;
                if (empty == 0) break;
            }
            float mean = 0f; int m = 0;
            foreach (float q in r) if (q >= 0f) { mean += q; m++; }
            mean = m > 0 ? mean / m : 0.3f;
            for (int i = 0; i < r.Length; i++) if (r[i] < 0f) r[i] = mean;

            // The big shape away (box blur three times: about a gaussian), the wrinkles stay
            var low = (float[])r.Clone();
            int ra = Mathf.RoundToInt(0.25f / Cell), rr = Around / 12;
            for (int it = 0; it < 3; it++)
            {
                low = BlurAlong(low, along, ra);
                low = BlurRound(low, along, rr);
            }
            var h = new float[r.Length];
            for (int i = 0; i < r.Length; i++) h[i] = r[i] - low[i];
            Debug.Log($"[Wrinkles] {name}: {tris.Length / 3} triangles, {zMax - zMin:F2} m long, radius {mean:F2} m, {empty} cells left empty");
            return new Unwrapped { h = h, along = along, zMin = zMin, radius = mean };
        }

        static float[] BlurAlong(float[] src, int along, int rad)
        {
            var dst = new float[src.Length];
            for (int a = 0; a < Around; a++)
            {
                float s = 0f; int n = 0;
                for (int z = -rad; z <= rad; z++) if (z >= 0 && z < along) { s += src[z * Around + a]; n++; }
                for (int z = 0; z < along; z++)
                {
                    dst[z * Around + a] = s / n;
                    int o = z - rad, i = z + rad + 1;
                    if (o >= 0) { s -= src[o * Around + a]; n--; }
                    if (i < along) { s += src[i * Around + a]; n++; }
                }
            }
            return dst;
        }

        static float[] BlurRound(float[] src, int along, int rad)
        {
            var dst = new float[src.Length];
            for (int z = 0; z < along; z++)
            {
                int row = z * Around;
                float s = 0f;
                for (int a = -rad; a <= rad; a++) s += src[row + (a + Around) % Around];
                for (int a = 0; a < Around; a++)
                {
                    dst[row + a] = s / (2 * rad + 1);
                    s -= src[row + (a - rad + Around) % Around];
                    s += src[row + (a + rad + 1) % Around];
                }
            }
            return dst;
        }
    }
}
