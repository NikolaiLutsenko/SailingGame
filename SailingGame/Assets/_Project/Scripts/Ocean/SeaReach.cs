using System;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.Ocean
{
    /// <summary>
    /// The career's waves by the land about (#328, MECHANICS.md M8.16): higher far from any island, lower in the lee of one.
    /// One coarse map of the whole world: how far each place is from the nearest shore (once a world) and how much land lies
    /// up the wind of it (again as the wind turns, in the background). The sea shader (OceanCommon.hlsl, OceanReach) and the
    /// hulls (<see cref="OceanFFT"/>) read the same numbers, on top of the terrain's own zones (M8.12). Off outside the career.
    /// </summary>
    public static class SeaReach
    {
        const int Side = 400;
        /// <summary>The waves are at their highest this far from the nearest shore, and whole again this far behind an island, m.</summary>
        const float Far = 10000f, LeeEnds = 12500f;
        /// <summary>The wind turned by this: the lee is worked out again, deg; one lee goes over into the next in this long, s of the game.</summary>
        const float Turn = 4f, LeeTurns = 20f;

        static readonly int MapId = Shader.PropertyToID("_OceanReachTex"), PlaceId = Shader.PropertyToID("_OceanReach"),
            GainId = Shader.PropertyToID("_OceanReachGain");

        static WorldData world;
        static float cell;
        static float[] shore, land;   // m to the nearest shore; the share of land in a cell
        static byte[] far, was, next, texels;   // 0..255: how far from land; how much of the waves' way the land shuts, before and now
        static float mix, leeOf;
        static Task<byte[]> making;
        static float makingOf;
        static Texture2D texture;
        static double midX, midZ;
        static bool on;
        internal static bool SweepOff;   // PerfSweep: the waves as if there were no land

        /// <summary>The most it raises the waves (for <see cref="OceanFFT.CrestTop"/>).</summary>
        public static float Top => on ? Mathf.Max(1f, SeaTune.FarLong, SeaTune.FarShort) : 1f;

        /// <summary>The career's sea begins, the wind blowing toward this, deg: worked out at once, the loading screen is still up.</summary>
        public static void Begin(WorldData w, float toward)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (!ReferenceEquals(world, w))
            {
                world = w;
                cell = w.size / Side;
                Measure(w);
            }
            making = null;
            was = next = Lee(shore, land, cell, toward, -1);
            leeOf = toward;
            mix = 1f;
            on = true;
            Upload();
            Debug.Log($"[Ocean] the waves by the land (M8.16): {Side}² of {cell:F0} m in {clock.ElapsedMilliseconds} ms");
        }

        public static void End()
        {
            on = false;
            making = null;
            Shader.SetGlobalVector(PlaceId, Vector4.zero);
        }

        /// <summary>Every frame of the voyage: where in the world the scene's zero is, m, and where the waves go now, deg.</summary>
        public static void Tick(double x, double z, float toward, float seconds)
        {
            if (!on) return;
            midX = x;
            midZ = z;
            mix = Mathf.Min(1f, mix + seconds / LeeTurns);
            if (making != null && making.IsCompleted && mix >= 1f)
            {
                if (making.Status == TaskStatus.RanToCompletion) { was = next; next = making.Result; leeOf = makingOf; mix = 0f; Upload(); }
                else { Debug.LogException(making.Exception); leeOf = makingOf; }
                making = null;
            }
            if (making == null && Mathf.Abs(Mathf.DeltaAngle(toward, leeOf)) > Turn)
            {
                float[] s = shore, l = land;
                float c = cell;
                makingOf = toward;
                making = Task.Run(() => Lee(s, l, c, toward, 2));
            }
            Shader.SetGlobalTexture(MapId, texture);
            Shader.SetGlobalVector(PlaceId, new Vector4((float)midX, (float)midZ, 1f / world.size, SweepOff ? 0f : 1f));
            Shader.SetGlobalVector(GainId, new Vector4(SeaTune.FarLong - 1f, SeaTune.FarShort - 1f, 1f - SeaTune.Lee, mix));
        }

        /// <summary>× the waves' height at a point of the scene: x — the long ones, y — the shorter. The same as the shader's OceanReach.</summary>
        public static Vector2 At(float x, float z)
        {
            if (!on || SweepOff) return Vector2.one;
            float fx = Mathf.Clamp((float)(x + midX) / cell + Side * 0.5f - 0.5f, 0f, Side - 1.001f), fz = Mathf.Clamp((float)(z + midZ) / cell + Side * 0.5f - 0.5f, 0f, Side - 1.001f);
            int i = (int)fx, j = (int)fz, k = j * Side + i;
            float tx = fx - i, tz = fz - j;
            float Bi(byte[] a) => ((a[k] * (1f - tx) + a[k + 1] * tx) * (1f - tz) + (a[k + Side] * (1f - tx) + a[k + Side + 1] * tx) * tz) / 255f;
            float f = Bi(far), lee = 1f - (1f - SeaTune.Lee) * (mix < 1f ? Mathf.Lerp(Bi(was), Bi(next), mix) : Bi(next));
            return new Vector2((1f + (SeaTune.FarLong - 1f) * f) * lee, (1f + (SeaTune.FarShort - 1f) * f) * lee);
        }

        static void Upload()
        {
            texels ??= new byte[Side * Side * 4];
            for (int k = 0; k < Side * Side; k++) { texels[k * 4] = far[k]; texels[k * 4 + 1] = was[k]; texels[k * 4 + 2] = next[k]; }
            if (texture == null)
                texture = new Texture2D(Side, Side, TextureFormat.RGBA32, false, true)
                {
                    name = "Sea Reach", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave,
                };
            texture.SetPixelData(texels, 0);
            texture.Apply(false, false);
        }

        // ------------------------------------------------------------------ the world's shores

        static void Measure(WorldData w)
        {
            const int n = Side * Side, Fine = 4;   // the land is counted on a grid 4 times finer
            var sx = new float[n];
            var sz = new float[n];
            shore = new float[n];
            land = new float[n];
            far = new byte[n];
            Array.Fill(shore, float.MaxValue);
            float half = w.size * 0.5f;
            float Mid(int i) => (i + 0.5f) * cell - half;

            // the nearest point of a shore, by the cells the shores go through, handed on from cell to cell
            void Offer(int i, int j, float x, float z)
            {
                if (i < 0 || j < 0 || i >= Side || j >= Side) return;
                float dx = Mid(i) - x, dz = Mid(j) - z, d = Mathf.Sqrt(dx * dx + dz * dz);
                int k = j * Side + i;
                if (d < shore[k]) { shore[k] = d; sx[k] = x; sz[k] = z; }
            }
            void Take(int i, int j, int di, int dj)
            {
                int a = i + di, b = j + dj;
                if (a < 0 || b < 0 || a >= Side || b >= Side) return;
                int k = b * Side + a;
                if (shore[k] < float.MaxValue) Offer(i, j, sx[k], sz[k]);
            }
            void Ring(float[] r)
            {
                for (int i = 0; i + 1 < r.Length; i += 2)
                {
                    int q = (i + 2) % r.Length;
                    float ax = r[i], az = r[i + 1], ex = r[q] - ax, ez = r[q + 1] - az;
                    int steps = 1 + (int)(Mathf.Sqrt(ex * ex + ez * ez) / (cell * 0.25f));
                    for (int s = 0; s < steps; s++)
                    {
                        float x = ax + ex * s / steps, z = az + ez * s / steps;
                        int ci = Mathf.FloorToInt((x + half) / cell), cj = Mathf.FloorToInt((z + half) / cell);
                        for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++) Offer(ci + di, cj + dj, x, z);
                    }
                }
                Fill(r);
            }
            // + inside, − in the water inside it: a ring's own way round tells which, so its cells are flipped, not counted
            var inside = new bool[n * Fine * Fine];
            void Fill(float[] r)
            {
                const int m = Side * Fine;
                float step = cell / Fine, z0 = float.MaxValue, z1 = float.MinValue;
                for (int i = 1; i < r.Length; i += 2) { z0 = Mathf.Min(z0, r[i]); z1 = Mathf.Max(z1, r[i]); }
                int from = Mathf.Max(0, Mathf.FloorToInt((z0 + half) / step)), to = Mathf.Min(m - 1, Mathf.CeilToInt((z1 + half) / step));
                var cuts = new System.Collections.Generic.List<float>();
                for (int j = from; j <= to; j++)
                {
                    float z = (j + 0.5f) * step - half;
                    cuts.Clear();
                    for (int i = 0; i + 1 < r.Length; i += 2)
                    {
                        int q = (i + 2) % r.Length;
                        if (r[i + 1] > z != r[q + 1] > z) cuts.Add(r[i] + (z - r[i + 1]) / (r[q + 1] - r[i + 1]) * (r[q] - r[i]));
                    }
                    cuts.Sort();
                    for (int c = 0; c + 1 < cuts.Count; c += 2)
                        for (int i = Mathf.Max(0, Mathf.CeilToInt((cuts[c] + half) / step - 0.5f)); i < m && (i + 0.5f) * step - half < cuts[c + 1]; i++)
                            inside[j * m + i] ^= true;
                }
            }

            foreach (var p in w.islands) if (p.outline != null) foreach (var r in p.outline) Ring(r);
            if (w.mainland != null && w.mainland.Length >= 6) Ring(w.mainland);
            if (w.shores != null) foreach (var r in w.shores) Ring(r);
            for (int j = 0; j < Side * Fine; j++)
                for (int i = 0; i < Side * Fine; i++)
                    if (inside[j * Side * Fine + i]) land[j / Fine * Side + i / Fine] += 1f / (Fine * Fine);

            for (int j = 0; j < Side; j++)
            {
                for (int i = 0; i < Side; i++) { Take(i, j, -1, 0); Take(i, j, 0, -1); Take(i, j, -1, -1); Take(i, j, 1, -1); }
                for (int i = Side - 1; i >= 0; i--) Take(i, j, 1, 0);
            }
            for (int j = Side - 1; j >= 0; j--)
            {
                for (int i = Side - 1; i >= 0; i--) { Take(i, j, 1, 0); Take(i, j, 0, 1); Take(i, j, 1, 1); Take(i, j, -1, 1); }
                for (int i = 0; i < Side; i++) Take(i, j, -1, 0);
            }
            for (int k = 0; k < n; k++) far[k] = (byte)Mathf.RoundToInt(255f * Mathf.SmoothStep(0f, 1f, land[k] > 0.5f ? 0f : shore[k] / Far));
        }

        /// <summary>
        /// How much of the waves' way the land up the wind shuts, 0..255: looked for along seven ways within 45° of it, each
        /// shut by the land on it the less the farther it lies. So a big island shelters more and longer than a small one.
        /// </summary>
        static byte[] Lee(float[] shore, float[] land, float cell, float toward, int threads)
        {
            const int Ways = 7;
            var dx = new float[Ways];
            var dz = new float[Ways];
            var share = new float[Ways];
            float all = 0f;
            for (int w = 0; w < Ways; w++)
            {
                float off = (w - Ways / 2) * 15f, a = (toward + 180f + off) * Mathf.Deg2Rad;
                dx[w] = Mathf.Sin(a);
                dz[w] = Mathf.Cos(a);
                all += share[w] = Mathf.Cos(off * Mathf.Deg2Rad) * Mathf.Cos(off * Mathf.Deg2Rad);
            }
            int steps = (int)(LeeEnds / cell);
            var shut = new float[Side * Side];
            var options = new ParallelOptions { MaxDegreeOfParallelism = threads };
            Parallel.For(0, Side, options, j =>
            {
                for (int i = 0; i < Side; i++)
                {
                    int k = j * Side + i;
                    if (shore[k] > LeeEnds) continue;
                    float sum = 0f;
                    for (int w = 0; w < Ways; w++)
                    {
                        float met = 0f, most = 0f;
                        for (int s = 1; s <= steps; s++)
                        {
                            int a = (int)(i + dx[w] * s + 0.5f), b = (int)(j + dz[w] * s + 0.5f);
                            if (a < 0 || b < 0 || a >= Side || b >= Side) break;
                            float here = land[b * Side + a];
                            if (here <= 0f) continue;
                            met = Mathf.Min(1f, met + here);
                            most = Mathf.Max(most, met * (1f - Mathf.SmoothStep(0f, 1f, s * cell / LeeEnds)));
                        }
                        sum += share[w] * most;
                    }
                    shut[k] = sum / all;
                }
            });
            var made = new byte[Side * Side];
            Parallel.For(0, Side, options, j =>
            {
                for (int i = 0; i < Side; i++)
                {
                    float sum = 0f;
                    for (int b = -1; b <= 1; b++)
                        for (int a = -1; a <= 1; a++)
                            sum += shut[Mathf.Clamp(j + b, 0, Side - 1) * Side + Mathf.Clamp(i + a, 0, Side - 1)];
                    made[j * Side + i] = (byte)Mathf.RoundToInt(255f * sum / 9f);
                }
            });
            return made;
        }
    }
}
