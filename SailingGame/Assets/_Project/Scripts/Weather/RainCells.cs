using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// The rain cells (task E2R step 2): big tall clouds over the base ones, made from the battle's seed alone. They
    /// stand still in the air, which drifts with the wind as the base clouds' air does; the pattern repeats every
    /// <see cref="Period"/> (the far clouds see it, never twice: half the period is past their reach). They grow up from
    /// the base layer and then live on, breathing a little — they never break up (the user's decision 2026-12-09).
    /// The same list feeds the drawing (globals _RainCells*) and later the squalls. MECHANICS.md M17.6.
    /// </summary>
    public sealed class RainCells
    {
        public const int Max = 48;
        /// <summary>The air's tile, m: twice the clouds' near field (±40 km), so a level's count holds 4× here.</summary>
        public const float Period = 160000f;
        const float FieldArea = 80000f * 80000f;

        struct Cell { public Vector2 air; public float size, height, born, seed; }

        readonly Cell[] cells = new Cell[Max];
        readonly Vector4[] gpuA = new Vector4[Max], gpuB = new Vector4[Max];
        int seed = int.MinValue;
        float age;   // since the cells were made, in the clouds' life time (×4)

        /// <summary>Cells drawn now (some may still be fading in on a change of weather).</summary>
        public int Count { get; private set; }

        /// <summary>A cell: where it stands (world xz), base radius and top now, how grown (0..1), its presence (0..1).</summary>
        public Vector4 PlaceOf(int i) => gpuA[i];
        public Vector4 ShapeOf(int i) => gpuB[i];
        /// <summary>All the cells as the shaders take them (unused ones zero).</summary>
        public Vector4[] GpuA => gpuA;
        public Vector4[] GpuB => gpuB;

        /// <summary>
        /// The cells of a battle: places spread out (no two closer than their radii allow), each its own size, height and
        /// age — some grown already, some still growing. The same seed always gives the same cells.
        /// </summary>
        public void Build(int battleSeed)
        {
            if (battleSeed == seed) return;
            seed = battleSeed;
            age = 0f;
            var rng = new System.Random(battleSeed * 31337 + 7);
            float R() => (float)rng.NextDouble();
            for (int i = 0; i < Max; i++)
            {
                Vector2 p = default;
                // The farthest of a few tries from the cells made: spread out, never stacked
                float best = -1f;
                for (int k = 0; k < 12; k++)
                {
                    var q = new Vector2(R() * Period, R() * Period);
                    float near = float.MaxValue;
                    for (int j = 0; j < i; j++) near = Mathf.Min(near, Wrap(q - cells[j].air).magnitude);
                    if (near > best) { best = near; p = q; }
                }
                cells[i] = new Cell { air = p, size = R(), height = R(), born = -R() * 1.5f, seed = R() * 1000f };
            }
        }

        /// <summary>
        /// The cells now: how many the look asks for (the last one fading in by the fraction), grown by
        /// <paramref name="grow"/> (life time of growing, s), placed in the drifted air and brought to the copy nearest
        /// the camera. Sets the globals the shaders read.
        /// </summary>
        public void Update(in RainLook look, float lifeDt, float grow, Vector2 drift, Vector3 cam, float layerBase)
        {
            age += lifeDt;
            float want = Mathf.Min(look.count * (Period * Period / FieldArea), Max);
            Count = Mathf.Min(Mathf.CeilToInt(want), Max);
            for (int i = 0; i < Max; i++)
            {
                if (i >= Count) { gpuA[i] = Vector4.zero; gpuB[i] = Vector4.zero; continue; }
                var c = cells[i];
                Vector2 d = Wrap(c.air + drift - new Vector2(cam.x, cam.z));
                float g = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(age / Mathf.Max(grow, 1f) - c.born));
                float breathe = 1f + 0.06f * Mathf.Sin(age / 240f + c.seed);
                // Many small, a few big (size²); tops from under half the level's to all of it (2026-12-09, the user:
                // alike sizes and heights)
                float radius = Mathf.Lerp(look.radius.x, look.radius.y, c.size * c.size) * Mathf.Lerp(0.6f, 1f, g);
                float top = Mathf.Lerp(look.top * 0.45f, look.top, c.height) * breathe;
                top = Mathf.Lerp(layerBase, top, Mathf.Lerp(0.15f, 1f, g));
                // No taller than it is wide: in this 2.5D a cloud's sides are its map outline stood up, so a narrow tall
                // one was a block with vertical walls (2026-12-09, the user's screenshot: small cells 4 km tall)
                top = Mathf.Min(top, layerBase + radius * 1.2f);
                gpuA[i] = new Vector4(cam.x + d.x, cam.z + d.y, radius, top);
                // The anvil spreads once the tower is (nearly) grown
                gpuB[i] = new Vector4(g, Mathf.Clamp01(want - i), c.seed, look.anvil * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.7f, 1f, g)));
            }
            Shader.SetGlobalVectorArray(CellsAId, gpuA);
            Shader.SetGlobalVectorArray(CellsBId, gpuB);
            Shader.SetGlobalInt(CountId, Count);
        }

        /// <summary>No cells drawn (clouds off, play mode over).</summary>
        public static void Clear() => Shader.SetGlobalInt(CountId, 0);

        static Vector2 Wrap(Vector2 d) => new Vector2(d.x - Period * Mathf.Round(d.x / Period), d.y - Period * Mathf.Round(d.y / Period));

        static readonly int CellsAId = Shader.PropertyToID("_RainCellsA"), CellsBId = Shader.PropertyToID("_RainCellsB"),
            CountId = Shader.PropertyToID("_RainCellCount");
    }
}
