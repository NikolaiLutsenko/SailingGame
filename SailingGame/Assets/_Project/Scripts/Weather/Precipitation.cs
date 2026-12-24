using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// What falls or hangs in the air, left to right on the weather ring. Chosen on the dials: the battle's rain
    /// (RainEffect) or fog (FogEffect). MECHANICS.md M17.4.
    /// </summary>
    public enum Precipitation { HeavyFog, LightFog, None, LightRain, HeavyRain, Thunderstorm }

    /// <summary>Which precipitation goes with which time of day and clouds, and how often the dice give it.</summary>
    public static class PrecipitationRules
    {
        public const int Count = 6;
        /// <summary>The clouds' levels (0..5): any rain needs squall clouds or heavier, a thunderstorm heavy ones.</summary>
        const int RainClouds = 3, ThunderClouds = 4;
        /// <summary>Fog only up to this wind, Beaufort: the two weakest (Calm, Light).</summary>
        const int FogWind = 3;
        /// <summary>From this wind, Beaufort: heavy rain from the second (Light), a thunderstorm from the third (Fresh).</summary>
        const int HeavyRainWind = 3, ThunderWind = 4;

        public static bool Snows(WeatherBiome biome) => biome != null && biome.snow;
        public static bool IsFog(Precipitation p) => p <= Precipitation.LightFog;
        public static bool IsRain(Precipitation p) => p >= Precipitation.LightRain;
        /// <summary>The rain it brings, in the north the snow (M17.13); fog, nothing and not chosen — a dry battle.</summary>
        public static RainMode Rain(Precipitation? p, WeatherBiome biome) => p switch
        {
            Precipitation.LightRain => RainMode.Weak,
            Precipitation.HeavyRain => Snows(biome) ? RainMode.Snow : RainMode.Heavy,
            Precipitation.Thunderstorm => Snows(biome) ? RainMode.Blizzard : RainMode.Storm,
            _ => RainMode.None,
        };

        /// <summary>The fog it brings.</summary>
        public static FogLevel Fog(Precipitation? p) => p switch
        {
            Precipitation.HeavyFog => FogLevel.Heavy,
            Precipitation.LightFog => FogLevel.Light,
            _ => FogLevel.None,
        };

        /// <summary>What the ring shows for a rain or a fog.</summary>
        public static Precipitation Of(RainMode r, FogLevel f) => r switch
        {
            RainMode.Weak => Precipitation.LightRain,
            RainMode.Heavy or RainMode.Snow => Precipitation.HeavyRain,
            RainMode.Storm or RainMode.Blizzard => Precipitation.Thunderstorm,
            _ => f switch { FogLevel.Heavy => Precipitation.HeavyFog, FogLevel.Light => Precipitation.LightFog, _ => Precipitation.None },
        };

        /// <summary>No fog at noon; heavy fog only by a low sun (a time of a fixed elevation: first light, dawn, sunset,
        /// dusk), not in the morning and the evening. A night is dry and clear, but where the biome has stormy ones: any.</summary>
        public static bool Allows(Precipitation p, TimeOfDay t, WeatherBiome biome)
        {
            if (t != null && t.IsNight) return p == Precipitation.None || (biome != null && biome.stormyNights);   // M17.14
            if (t == null || !IsFog(p)) return true;
            if (t.side == TimeOfDay.Side.Noon) return false;
            return p == Precipitation.LightFog || t.elevation > 0f;
        }

        public static bool Allows(Precipitation p, Cloudiness c) =>
            c == null || !IsRain(p) || c.level >= (p == Precipitation.Thunderstorm ? ThunderClouds : RainClouds);

        /// <summary>No fog in a wind, no heavy rain or thunderstorm in a weak one.</summary>
        public static bool Allows(Precipitation p, WeatherState s) => s == null || p switch
        {
            Precipitation.HeavyRain => s.beaufort >= HeavyRainWind,
            Precipitation.Thunderstorm => s.beaufort >= ThunderWind,
            _ => !IsFog(p) || s.beaufort <= FogWind,
        };
    }
}
