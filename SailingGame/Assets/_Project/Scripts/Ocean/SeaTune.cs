using UnityEngine;

namespace SailingGame.Ocean
{
    /// <summary>
    /// The sea's live knobs (#164; the F11 sea window, UI/SeaOverlay): the swell's height, period, direction and spread,
    /// the wind sea's height. Defaults are the game's (Core/RealSea); the arena never touches them. A change rebuilds the
    /// spectrum (OceanFFT sees <see cref="Version"/> move).
    /// </summary>
    public static class SeaTune
    {
        /// <summary>× the swell's height (RealSea.SwellBase + SwellPerWind × wind).</summary>
        public static float SwellHeight = 1f;
        /// <summary>× the swell's period (RealSea.SwellPeriodBase + SwellPeriodPerWind × wind).</summary>
        public static float SwellPeriod = 1f;
        public static float SwellOffset = SailingGame.Core.RealSea.SwellOffset;
        public static float SwellSpread = SailingGame.Core.RealSea.SwellSpread;
        /// <summary>× the wind sea's height (JONSWAP).</summary>
        public static float WindSea = 1f;
        /// <summary>The hulls' roll from the waves, every ship (ShipBuoyancy).</summary>
        public static float RollFromWaves = SailingGame.Core.RealSea.WaveRollResponse;
        /// <summary>The hulls' added mass in heave (× 1 + this) and heave damping (share of critical), every ship (ShipBuoyancy).</summary>
        public static float AddedHeave = SailingGame.Core.RealSea.AddedHeave;
        public static float HeaveDamping = SailingGame.Core.RealSea.HeaveDamping;

        /// <summary>The sea's zones by the map (IslandMap.Zones, M8.11): closed water, shoaling gain, shoaling foam.</summary>
        public static float Shelter = SailingGame.Core.RealSea.ZoneShelter;
        public static float ShoalGain = SailingGame.Core.RealSea.ShoalGain;
        public static float ShoalFoam = SailingGame.Core.RealSea.ShoalFoam;
        /// <summary>The zones' knobs moved: the map bakes them again.</summary>
        public static event System.Action ZonesChanged;
        public static void TouchZones() => ZonesChanged?.Invoke();

        public static int Version { get; private set; }
        public static void Touch() => Version++;

        public static void Reset()
        {
            SwellHeight = 1f; WindSea = 1f; SwellPeriod = 1f;
            RollFromWaves = SailingGame.Core.RealSea.WaveRollResponse;
            AddedHeave = SailingGame.Core.RealSea.AddedHeave;
            HeaveDamping = SailingGame.Core.RealSea.HeaveDamping;
            SwellOffset = SailingGame.Core.RealSea.SwellOffset;
            SwellSpread = SailingGame.Core.RealSea.SwellSpread;
            bool zones = Shelter != SailingGame.Core.RealSea.ZoneShelter || ShoalGain != SailingGame.Core.RealSea.ShoalGain || ShoalFoam != SailingGame.Core.RealSea.ShoalFoam;
            Shelter = SailingGame.Core.RealSea.ZoneShelter; ShoalGain = SailingGame.Core.RealSea.ShoalGain; ShoalFoam = SailingGame.Core.RealSea.ShoalFoam;
            Touch();
            if (zones) TouchZones();
        }

        public static bool IsDefault =>
            SwellHeight == 1f && WindSea == 1f && SwellPeriod == 1f && RollFromWaves == SailingGame.Core.RealSea.WaveRollResponse &&
            AddedHeave == SailingGame.Core.RealSea.AddedHeave && HeaveDamping == SailingGame.Core.RealSea.HeaveDamping &&
            Shelter == SailingGame.Core.RealSea.ZoneShelter && ShoalGain == SailingGame.Core.RealSea.ShoalGain && ShoalFoam == SailingGame.Core.RealSea.ShoalFoam &&
            SwellOffset == SailingGame.Core.RealSea.SwellOffset && SwellSpread == SailingGame.Core.RealSea.SwellSpread;
    }

    /// <summary>
    /// The swell's numbers for one spectrum (M8.10): it lives in the longest cascade's spectrum, beside the wind sea, with
    /// a set amplitude per wave (random phase only), so its height is the one asked for whatever the seed.
    /// The same weight on the card (OceanFFT.compute SwellWeight) and the processor (OceanCpu).
    /// </summary>
    public struct Swell
    {
        public float angle;   // rad, atan2(kz, kx) of the direction it travels toward
        public float k;       // peak wave number, rad/m
        public float s;       // directional power: cos^(2s) of half the angle
        public float band;    // σ of ln k
        public float norm;    // |h0|² per unit weight, m²; 0 = no swell
        public float height;  // significant height asked, m (the log, the window)
        public float period;  // peak period, s

        public float Weight(float kLength, float kAngle)
        {
            float r = Mathf.Log(kLength / k) / band;
            return Mathf.Exp(-0.5f * r * r) * Mathf.Pow(Mathf.Abs(Mathf.Cos(0.5f * (kAngle - angle))), 2f * s);
        }

        /// <summary>
        /// The swell for the battle's mean wind: toward <paramref name="towardDeg"/> (the wind's base direction + the
        /// offset), height from <paramref name="windSpeed"/>. norm makes Σ over the tile's cells of 2|h0|² = (Hs / 4)²:
        /// each cell's h0(k) e^{-iωt} has its mirror conj(h0(k)) e^{iωt} at −k, a wave of amplitude 2|h0|.
        /// </summary>
        public static Swell For(float towardDeg, float windSpeed, float fetchShare, float tileLength, float cut)
        {
            float period = (SailingGame.Core.RealSea.SwellPeriodBase + SailingGame.Core.RealSea.SwellPeriodPerWind * windSpeed) * SeaTune.SwellPeriod;
            var sw = new Swell
            {
                period = period,
                angle = (90f - towardDeg) * Mathf.Deg2Rad,
                k = 2f * Mathf.PI / Mathf.Max(9.81f * period * period / (2f * Mathf.PI), 1f),
                s = 2f / Mathf.Pow(Mathf.Max(SeaTune.SwellSpread, 2f) * Mathf.Deg2Rad, 2f),
                band = SailingGame.Core.RealSea.SwellBand,
                height = (SailingGame.Core.RealSea.SwellBase + SailingGame.Core.RealSea.SwellPerWind * windSpeed) *
                         SeaTune.SwellHeight * (fetchShare < 0.999f ? SailingGame.Core.RealSea.SwellInIce : 1f),
            };
            float dk = 2f * Mathf.PI / tileLength, sum = 0f;
            for (int nz = -63; nz <= 63; nz++)
                for (int nx = -63; nx <= 63; nx++)
                {
                    float kx = nx * dk, kz = nz * dk, kl = Mathf.Sqrt(kx * kx + kz * kz);
                    if (kl < 0.0001f || kl > cut) continue;
                    sum += sw.Weight(kl, Mathf.Atan2(kz, kx));
                }
            sw.norm = sum > 1e-6f && sw.height > 0f ? sw.height * sw.height / 32f / sum : 0f;
            return sw;
        }

        public const int MaxWaves = 16;

        /// <summary>
        /// The swell's own waves as the FFT makes them (#164: the shader takes its height off the crests' glow): each cell's
        /// swell part A·g/|g| (g — the card's Gaussian of that cell, cascade 0) and its mirror make the wave
        /// 2A cos(k·x − ωt + arg g − δ), δ = π (nx + nz) / 256 — the card's texel centre. The strongest
        /// <see cref="MaxWaves"/>: xyzw = kx, kz, ω, 2A; phase = arg g − δ. Returns how many.
        /// </summary>
        public int Waves(uint seed, float tileLength, float cut, float depth, Vector4[] waves, float[] phase)
        {
            if (norm <= 0f) return 0;
            float dk = 2f * Mathf.PI / tileLength;
            var list = new System.Collections.Generic.List<(float a, Vector4 w, float p)>();
            for (int nz = -63; nz <= 63; nz++)
                for (int nx = -63; nx <= 63; nx++)
                {
                    float kx = nx * dk, kz = nz * dk, kl = Mathf.Sqrt(kx * kx + kz * kz);
                    if (kl < 0.0001f || kl > cut) continue;
                    float a = Mathf.Sqrt(norm * Weight(kl, Mathf.Atan2(kz, kx)));
                    if (a < 1e-3f) continue;
                    Vector2 g = Gaussian(seed, (uint)(nx + 128), (uint)(nz + 128), 0u);
                    float omega = Mathf.Sqrt(9.81f * kl * (float)System.Math.Tanh(Mathf.Min(kl * depth, 20f)));
                    list.Add((a, new Vector4(kx, kz, omega, 2f * a), Mathf.Atan2(g.y, g.x) - Mathf.PI * (nx + nz) / 256f));
                }
            list.Sort((p, q) => q.a.CompareTo(p.a));
            int n = Mathf.Min(list.Count, MaxWaves);
            for (int i = 0; i < n; i++) { waves[i] = list[i].w; phase[i] = list[i].p; }
            return n;
        }

        static uint Pcg(uint v)
        {
            unchecked
            {
                uint state = v * 747796405u + 2891336453u;
                uint word = ((state >> (int)((state >> 28) + 4u)) ^ state) * 277803737u;
                return (word >> 22) ^ word;
            }
        }

        /// <summary>The card's Gaussian of a cell (OceanFFT.compute Gaussian, OceanCpu.Gaussian).</summary>
        static Vector2 Gaussian(uint seed, uint x, uint y, uint z)
        {
            uint s;
            unchecked { s = Pcg(x + Pcg(y + Pcg(z + Pcg(seed)))); }
            s = Pcg(s); float u1 = Mathf.Max((s & 0x00FFFFFFu) / 16777216f, 1e-7f);
            s = Pcg(s); float u2 = (s & 0x00FFFFFFu) / 16777216f;
            float r = Mathf.Sqrt(-2f * Mathf.Log(u1));
            return new Vector2(r * Mathf.Cos(2f * Mathf.PI * u2), r * Mathf.Sin(2f * Mathf.PI * u2));
        }
    }
}
