using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// What falls or hangs in the air, left to right on the weather ring. Chosen on the dials: the battle's rain
    /// (RainEffect); no fog is drawn by it yet (2026-12-10, the user). MECHANICS.md M17.4.
    /// </summary>
    public enum Precipitation { HeavyFog, LightFog, None, LightRain, HeavyRain, Thunderstorm }

    /// <summary>Which precipitation goes with which time of day and clouds, and how often the dice give it.</summary>
    public static class PrecipitationRules
    {
        public const int Count = 6;
        /// <summary>The squall clouds' level: any rain needs these clouds or heavier.</summary>
        const int RainClouds = 3;
        /// <summary>The dice's weights, by the enum's order.</summary>
        static readonly float[] Weights = { 8f, 12f, 50f, 15f, 10f, 5f };

        public static bool IsFog(Precipitation p) => p <= Precipitation.LightFog;
        public static bool IsRain(Precipitation p) => p >= Precipitation.LightRain;
        /// <summary>The rain it brings; fog, nothing and not chosen — a dry battle.</summary>
        public static RainMode Rain(Precipitation? p) => p switch
        {
            Precipitation.LightRain => RainMode.Weak,
            Precipitation.HeavyRain => RainMode.Heavy,
            Precipitation.Thunderstorm => RainMode.Storm,
            _ => RainMode.None,
        };

        /// <summary>What the ring shows for a rain.</summary>
        public static Precipitation Of(RainMode r) => r switch
        {
            RainMode.Weak => Precipitation.LightRain,
            RainMode.Heavy => Precipitation.HeavyRain,
            RainMode.Storm => Precipitation.Thunderstorm,
            _ => Precipitation.None,
        };

        public static float Weight(Precipitation p) => Weights[(int)p];

        /// <summary>No fog at noon; heavy fog only by a low sun (a time of a fixed elevation: first light, dawn, sunset,
        /// dusk), not in the morning and the evening.</summary>
        public static bool Allows(Precipitation p, TimeOfDay t)
        {
            if (t == null || !IsFog(p)) return true;
            if (t.side == TimeOfDay.Side.Noon) return false;
            return p == Precipitation.LightFog || t.elevation > 0f;
        }

        public static bool Allows(Precipitation p, Cloudiness c) => c == null || !IsRain(p) || c.level >= RainClouds;
    }
}
