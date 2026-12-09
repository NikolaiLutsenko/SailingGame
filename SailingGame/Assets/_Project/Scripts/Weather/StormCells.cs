using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// The cumulonimbus (E2R round 2, 2026-12-09): big tall clouds over the base ones, set by two knobs of their own
    /// (how many, how big), apart from the coverage. They stand still in the air, which drifts with the wind as the base
    /// clouds' air does; the pattern repeats every <see cref="Period"/>. Places, sizes and heights come from a fixed
    /// seed, so a knob moved adds or takes away clouds, it does not reshuffle them. Shapes: WeatherClouds.compute →
    /// Storms. MECHANICS.md M17.7.
    /// </summary>
    public sealed class StormCells
    {
        public const int Max = 48;
        /// <summary>The air's tile, m: twice the clouds' near field (±40 km).</summary>
        public const float Period = 160000f;
        /// <summary>The count knob counts clouds on this area (the near field, 80 × 80 km), m².</summary>
        const float FieldArea = 80000f * 80000f;

        struct Cell { public Vector2 air; public float size, height, seed; }

        readonly Cell[] cells = new Cell[Max];
        readonly Vector4[] gpuA = new Vector4[Max], gpuB = new Vector4[Max];

        /// <summary>Clouds drawn now (the last may be fading in).</summary>
        public int Count { get; private set; }
        /// <summary>The tallest top above the base now, m (at least the layer's thickness).</summary>
        public float Tallest { get; private set; }

        /// <summary>Places spread out (no two closer than they must be), each its own size, height and seed.</summary>
        public StormCells(int seed)
        {
            var rng = new System.Random(seed * 31337 + 7);
            float R() => (float)rng.NextDouble();
            for (int i = 0; i < Max; i++)
            {
                Vector2 p = default;
                float best = -1f;   // the farthest of a few tries from the cells made
                for (int k = 0; k < 12; k++)
                {
                    var q = new Vector2(R() * Period, R() * Period);
                    float near = float.MaxValue;
                    for (int j = 0; j < i; j++) near = Mathf.Min(near, Wrap(q - cells[j].air).magnitude);
                    if (near > best) { best = near; p = q; }
                }
                cells[i] = new Cell { air = p, size = R(), height = R(), seed = R() * 1000f };
            }
        }

        /// <summary>
        /// The clouds now. count: per 80 × 80 km (the last one fades in by the fraction); size 0..1: from showers'
        /// (radius 1.2–6.5 km, tops to 5 km) to thunderstorms' (8–12 km, to 10 km) — the first round's two levels.
        /// airCentre: the camera's place in the drifted air (the copy of the tile nearest it is taken).
        /// </summary>
        public void Update(float count, float size, Vector2 airCentre, float layerBase, float layerHeight)
        {
            float want = Mathf.Clamp(count * (Period * Period / FieldArea), 0f, Max);
            Count = Mathf.CeilToInt(want);
            Tallest = layerHeight;
            size = Mathf.Clamp01(size);
            Vector2 radiusRange = Vector2.Lerp(new Vector2(1200f, 6500f), new Vector2(8000f, 12000f), size);
            float topMax = Mathf.Lerp(5000f, 10000f, size);
            for (int i = 0; i < Max; i++)
            {
                if (i >= Count) { gpuA[i] = gpuB[i] = Vector4.zero; continue; }
                var c = cells[i];
                Vector2 air = airCentre + Wrap(c.air - airCentre);
                // Many small, a few big (size²); tops from under half the most to all of it
                float radius = Mathf.Lerp(radiusRange.x, radiusRange.y, c.size * c.size);
                float top = Mathf.Lerp(topMax * 0.45f, topMax, c.height);
                // No taller than it is wide: in this 2.5D a cloud's sides are its map outline stood up, so a narrow tall
                // one was a block with vertical walls (first round, the user's screenshot: small cells 4 km tall)
                top = Mathf.Min(top, layerBase + radius * 1.2f);
                float height = Mathf.Max(top - layerBase, layerHeight);
                Tallest = Mathf.Max(Tallest, height);
                gpuA[i] = new Vector4(air.x, air.y, radius, height);
                gpuB[i] = new Vector4(Mathf.Clamp01(want - i), c.seed, 0f, 0f);
            }
        }

        /// <summary>Gives the clouds to the map's compute.</summary>
        public void Bind(ComputeShader cs)
        {
            cs.SetVectorArray(AId, gpuA);
            cs.SetVectorArray(BId, gpuB);
            cs.SetInt(CountId, Count);
        }

        static Vector2 Wrap(Vector2 d) => new Vector2(d.x - Period * Mathf.Round(d.x / Period), d.y - Period * Mathf.Round(d.y / Period));

        static readonly int AId = Shader.PropertyToID("_StormA"), BId = Shader.PropertyToID("_StormB"),
            CountId = Shader.PropertyToID("_StormCount");
    }
}
