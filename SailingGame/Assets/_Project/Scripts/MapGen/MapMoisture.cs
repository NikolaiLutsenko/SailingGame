using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// How wet the land is, 0 (dry: straw grass, open woods of umbrella trees and casuarinas) … 0.5 (as before) … 1
    /// (wet: dark lush ground, dense broadleaf forest and fan palms), per map cell (MECHANICS.md M19.29). Looks only:
    /// IslandMap tints the ground and thins or thickens the forest by it, the minimap shows it. Not part of the
    /// generator's result — made on first use (<see cref="MapData.Moisture"/>), so the arena never pays for it.
    ///
    /// What makes it: the island's own climate (each island a little drier or wetter than the next), the side of the
    /// island the weather comes from (rain falls on the windward slopes of a high island, the lee lies in its rain
    /// shadow; a low island has none), height (the tops of high islands stand in cloud) and a slow noise.
    /// #333 (the user: "high islands wetter, moisture always falls in the mountains; the low ones as now"): from LowIsland to
    /// HighIsland the island's own climate goes over to a wet one, and its lee side is never quite dry.
    /// </summary>
    public static class MapMoisture
    {
        public const float Climate = 0.2f;     // an island's own offset, ±
        public const float RainShadow = 0.36f; // windward + … lee −, on an island high enough
        public const float LowTop = 30f, HighTop = 160f;   // m: no rain shadow below, the full one from
        public const float Cloud = 0.22f;      // the upper slopes of an island over 120…300 m
        public const float Noise = 0.13f;      // slow patches, ≈ 900 m
        public const float LowIsland = 80f, HighIsland = 250f;   // m, the top: below — dry or wet by chance, above — always wet
        const float HighWet = 0.18f, HighLee = 0.2f, HighDriest = 0.35f;   // a high island: wetter by, its rain shadow, its driest spot

        /// <summary>How wet a spot is, 0…1: one rule for the terrain and for the far islands' models (FarLand).</summary>
        /// <param name="top">the island's highest point, m</param>
        /// <param name="side">−1 the lee coast … +1 the windward one</param>
        public static float At(ulong islandSeed, float exposure, float top, float h, float side, float noise)
        {
            float high = MapMath.Smoothstep(LowIsland, HighIsland, top);
            float climate = Climate * (2f * ((MapHash.Hash(islandSeed, 0xEC0UL) & 0xFFFF) / 65535f) - 1f);
            float shadow = (side < 0f ? MapMath.Lerp(RainShadow, HighLee, high) : RainShadow) * exposure * MapMath.Smoothstep(LowTop, HighTop, top);
            float cloud = Cloud * MapMath.Smoothstep(0.35f, 0.85f, h / Math.Max(top, 1f)) * MapMath.Smoothstep(120f, 300f, top);
            float v = 0.5f + HighWet * high + climate * (1f - 0.5f * high) + shadow * side + cloud + Noise * noise;
            return MapMath.Saturate(Math.Max(v, HighDriest * high));
        }

        /// <summary>No moisture at all (IslandMap -noEco): everything looks as before M19.29.</summary>
        public static bool Off;

        public static float[] Compute(MapData m)
        {
            if (Off || m.owner == null || m.islands == null) return null;
            int res = m.resolution, n = res * res;
            var top = new float[m.islands.Count];
            for (int k = 0; k < n; k++)
            {
                int o = m.owner[k];
                if (o >= 0 && m.height[k] > top[o]) top[o] = m.height[k];
            }
            for (int o = 0; o < top.Length; o++) if (m.islands[o].top > 0f) top[o] = m.islands[o].top;
            var wx = new float[m.islands.Count];
            var wz = new float[m.islands.Count];
            for (int o = 0; o < wx.Length; o++)
            {
                var isl = m.islands[o];
                wx[o] = (float)Math.Cos(isl.windAng); wz[o] = (float)Math.Sin(isl.windAng);
            }
            ulong sN = MapHash.Hash((ulong)m.seed, 0xEC1UL);
            var moist = new float[n];
            System.Threading.Tasks.Parallel.For(0, res, SailingGame.MapGen.MapThreads.Options, j =>
            {
                float z = m.WorldZ(j);
                for (int i = 0; i < res; i++)
                {
                    int k = j * res + i, o = m.owner[k];
                    if (o < 0 || m.height[k] <= 0f) { moist[k] = 0.5f; continue; }
                    var isl = m.islands[o];
                    float x = m.WorldX(i);
                    // across the island along the weather: −1 the lee coast … +1 the windward one (a mainland is one
                    // coast: all of it faces the weather or all of it lies behind its own mountains)
                    float side = isl.type == IslandArchetype.Mainland
                        ? (float)Math.Cos(isl.angle - isl.windAng)
                        : Math.Max(-1f, Math.Min(1f, ((x - isl.x) * wx[o] + (z - isl.z) * wz[o]) / Math.Max(isl.radius * 0.6f, 1f)));
                    moist[k] = At(isl.noiseSeed, isl.exposure, top[o], m.height[k], side, Noise2D.Fbm(sN, (x + m.noiseX) / 900f, (z + m.noiseZ) / 900f, 2));
                }
            });
            return moist;
        }

        /// <summary>How dense the forest stands for this moisture: 1 … 1.25 in the wet; in the dry they stand in groves
        /// (IslandFlora.ForestCover, #333; was 0.3 of the usual everywhere).</summary>
        public static float Cover(float moist)
            => MapMath.Lerp(1f, 1.25f, MapMath.Smoothstep(0.5f, 0.85f, moist));
    }
}
