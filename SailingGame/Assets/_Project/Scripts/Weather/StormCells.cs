using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// The cumulonimbus (E2R round 2, 2026-12-09): big tall clouds over the base ones, set by two knobs of their own
    /// (how many, how big), apart from the coverage. They stand still in the air, which drifts with the wind as the base
    /// clouds' air does; the pattern repeats every <see cref="Period"/>, far past what is seen (the copy nearest the
    /// camera is drawn: with a 160 km tile a cloud ~80 km out jumped to the other side of the sky as the air drifted —
    /// the user: big pieces popped in and out, not when frozen). Only the ones the far map can reach go to the GPU.
    /// Places, sizes and heights come from a fixed
    /// seed, so a knob moved adds or takes away clouds, it does not reshuffle them. Shapes: WeatherClouds.compute →
    /// Storms. MECHANICS.md M17.7.
    /// </summary>
    public sealed class StormCells
    {
        public const int Max = 128;
        /// <summary>The air's tile, m: the far map (±100 km) and the biggest cloud's reach (~30 km) inside its half.</summary>
        public const float Period = 320000f;
        /// <summary>The count knob counts clouds on this area (the near field, 80 × 80 km), m².</summary>
        const float FieldArea = 80000f * 80000f;

        struct Cell { public Vector2 air; public float size, height, seed; }

        readonly Cell[] cells = new Cell[Max];
        readonly Vector4[] gpuA = new Vector4[Max], gpuB = new Vector4[Max];
        readonly int[] bySize = new int[Max];
        readonly float[] anvilOf = new float[Max];

        /// <summary>Clouds there now (the last may be fading in); of them, <see cref="Sent"/> go to the GPU.</summary>
        public int Count { get; private set; }
        public int Sent { get; private set; }
        /// <summary>The tallest top above the base now, m (at least the layer's thickness).</summary>
        public float Tallest { get; private set; }
        /// <summary>Clouds with an anvil now (the last may be fading in), and the lowest an anvil's slab reaches, m above
        /// the sea (with its lumps; the march reads the anvils' map only above it).</summary>
        public float Anvils { get; private set; }
        public float AnvilLow { get; private set; }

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
        /// airCentre: the camera's place in the drifted air (the copy of the tile nearest it is taken); range: half the
        /// far map's side, m (farther ones are not sent). anvils: per 80 × 80 km too (2026-12-09, the user): the biggest
        /// clouds get them (by their own size, so a knob moved does not hand an anvil to another cloud); if there are
        /// fewer clouds, more come, and a cloud too small for one grows to an anvil's size (radius ≥ 7 km, top ≥ 9 km).
        /// </summary>
        public void Update(float count, float size, float anvils, Vector2 airCentre, float layerBase, float layerHeight, float range)
        {
            const float PerField = Period * Period / FieldArea;
            float wantA = Mathf.Clamp(anvils * PerField, 0f, Max);
            float want = Mathf.Max(Mathf.Clamp(count * PerField, 0f, Max), wantA);
            Count = Mathf.CeilToInt(want);
            Anvils = wantA;
            Tallest = layerHeight;
            AnvilLow = float.MaxValue;
            // The anvils' order: the clouds there, biggest first (insertion sort, no garbage)
            for (int i = 0; i < Count; i++)
            {
                int j = i;
                for (; j > 0 && cells[bySize[j - 1]].size < cells[i].size; j--) bySize[j] = bySize[j - 1];
                bySize[j] = i;
            }
            for (int r = 0; r < Count; r++) anvilOf[bySize[r]] = Mathf.Clamp01(wantA - r);
            size = Mathf.Clamp01(size);
            Vector2 radiusRange = Vector2.Lerp(new Vector2(1200f, 6500f), new Vector2(8000f, 12000f), size);
            float topMax = Mathf.Lerp(5000f, 10000f, size);
            int n = 0;
            for (int i = 0; i < Count; i++)
            {
                var c = cells[i];
                Vector2 d = Wrap(c.air - airCentre), air = airCentre + d;
                // Many small, a few big (size²); tops from under half the most to all of it
                float radius = Mathf.Lerp(radiusRange.x, radiusRange.y, c.size * c.size);
                float top = Mathf.Lerp(topMax * 0.45f, topMax, c.height);
                // With an anvil: at least an anvil's size (as much as it has one: the last fades in)
                float anvil = anvilOf[i];
                radius = Mathf.Lerp(radius, Mathf.Max(radius, Mathf.Lerp(7000f, 12000f, c.size)), anvil);
                top = Mathf.Lerp(top, Mathf.Max(top, Mathf.Lerp(9000f, 11000f, c.height)), anvil);
                // No taller than it is wide: in this 2.5D a cloud's sides are its map outline stood up, so a narrow tall
                // one was a block with vertical walls (first round, the user's screenshot: small cells 4 km tall)
                top = Mathf.Min(top, layerBase + radius * 1.2f);
                float height = Mathf.Max(top - layerBase, layerHeight);
                Tallest = Mathf.Max(Tallest, height + (anvil > 0f ? 200f : 0f));   // an anvil's top swells ±150 m   // of all, not only the sent: the ceiling does not jump
                // The anvil's slab: at the top, 0.5–2.5 km thick, down 0.4 of the height into its tower; lumps ±0.9 km
                if (anvil > 0f) AnvilLow = Mathf.Min(AnvilLow, layerBase + height * 0.6f - 2500f - 900f - 1500f);
                // lobed and bent it reaches ~2.2 radii; its anvil ~5 (2.8 downwind from 0.9 off, lobed)
                float reach = range + radius * (anvil > 0f ? 5.5f : 2.3f) + 1500f;
                if (Mathf.Abs(d.x) > reach || Mathf.Abs(d.y) > reach) continue;
                gpuA[n] = new Vector4(air.x, air.y, radius, height);
                float presence = Mathf.Clamp01(want - i);
                gpuB[n] = new Vector4(presence, c.seed, anvil * presence, 0f);
                n++;
            }
            Sent = n;
            for (int i = n; i < Max; i++) gpuA[i] = gpuB[i] = Vector4.zero;
        }

        /// <summary>Gives the clouds to the map's compute.</summary>
        public void Bind(ComputeShader cs)
        {
            cs.SetVectorArray(AId, gpuA);
            cs.SetVectorArray(BId, gpuB);
            cs.SetInt(CountId, Sent);
        }

        /// <summary>One of the <see cref="Sent"/>: where it stands in the drifted air, its radius, m, and how much of it
        /// there is, 0..1 (fading in).</summary>
        public void ReadCell(int i, out Vector2 air, out float radius, out float presence)
        {
            air = new Vector2(gpuA[i].x, gpuA[i].y);
            radius = gpuA[i].z;
            presence = gpuB[i].x;
        }

        static Vector2 Wrap(Vector2 d) => new Vector2(d.x - Period * Mathf.Round(d.x / Period), d.y - Period * Mathf.Round(d.y / Period));

        static readonly int AId = Shader.PropertyToID("_StormA"), BId = Shader.PropertyToID("_StormB"),
            CountId = Shader.PropertyToID("_StormCount");
    }
}
