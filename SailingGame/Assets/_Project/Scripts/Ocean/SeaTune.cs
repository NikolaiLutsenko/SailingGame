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
        /// <summary>× the water's own velocity the hull's drag and keel work against (M8.13; 0 = against the world, as before).</summary>
        public static float WaterFlow = SailingGame.Core.RealSea.WaterFlow;
        /// <summary>× the waves' turning of the hulls (M8.14; 0 = none, as before).</summary>
        public static float WaveYaw = 1f;

        /// <summary>The sea's zones by the map (IslandMap.Zones, M8.12): closed water, shoaling gain, shoaling foam.</summary>
        public static float Shelter = SailingGame.Core.RealSea.ZoneShelter;
        public static float ShoalGain = SailingGame.Core.RealSea.ShoalGain;
        public static float ShoalFoam = SailingGame.Core.RealSea.ShoalFoam;
        /// <summary>× the waves 10 km from the nearest shore (the long ones, the shorter ones) and right behind a big island: the career's (<see cref="SeaReach"/>, M8.16).</summary>
        public static float FarLong = SailingGame.Core.RealSea.FarLong, FarShort = SailingGame.Core.RealSea.FarShort, Lee = SailingGame.Core.RealSea.Lee;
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
            WaterFlow = SailingGame.Core.RealSea.WaterFlow;
            WaveYaw = 1f;
            FarLong = SailingGame.Core.RealSea.FarLong; FarShort = SailingGame.Core.RealSea.FarShort; Lee = SailingGame.Core.RealSea.Lee;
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
            WaterFlow == SailingGame.Core.RealSea.WaterFlow && WaveYaw == 1f &&
            FarLong == SailingGame.Core.RealSea.FarLong && FarShort == SailingGame.Core.RealSea.FarShort && Lee == SailingGame.Core.RealSea.Lee &&
            Shelter == SailingGame.Core.RealSea.ZoneShelter && ShoalGain == SailingGame.Core.RealSea.ShoalGain && ShoalFoam == SailingGame.Core.RealSea.ShoalFoam &&
            SwellOffset == SailingGame.Core.RealSea.SwellOffset && SwellSpread == SailingGame.Core.RealSea.SwellSpread;
    }

    /// <summary>
    /// The swell's numbers for one spectrum (M8.11): it lives in the longest cascade's spectrum, beside the wind sea, with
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
        /// <paramref name="near"/>: only the waves near its peak are summed, the rest weigh nothing (40 times fewer, for every small step).
        /// each cell's h0(k) e^{-iωt} has its mirror conj(h0(k)) e^{iωt} at −k, a wave of amplitude 2|h0|.
        /// </summary>
        public static Swell For(float towardDeg, float windSpeed, float fetchShare, float tileLength, float cut, bool near = false)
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
            int most = near ? Mathf.Min(63, Mathf.CeilToInt(sw.k * Mathf.Exp(5f * sw.band) / dk)) : 63;
            for (int nz = -most; nz <= most; nz++)
                for (int nx = -most; nx <= most; nx++)
                {
                    float kx = nx * dk, kz = nz * dk, kl = Mathf.Sqrt(kx * kx + kz * kz);
                    if (kl < 0.0001f || kl > cut) continue;
                    sum += sw.Weight(kl, Mathf.Atan2(kz, kx));
                }
            sw.norm = sum > 1e-6f && sw.height > 0f ? sw.height * sw.height / 32f / sum : 0f;
            return sw;
        }
    }
}
