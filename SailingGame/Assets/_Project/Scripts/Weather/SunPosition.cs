using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// Where the sun stands, from the latitude, the season (the sun's declination) and the local solar hour (12 = the
    /// sun due south). The world: +Z is north, +X east; azimuth is a compass bearing, from north clockwise.
    /// </summary>
    public static class SunPosition
    {
        /// <summary>Elevation (degrees) and compass bearing (degrees) of the sun at a solar hour.</summary>
        public static void FromHour(float latitude, float declination, float hour, out float elevation, out float azimuth)
        {
            float phi = latitude * Mathf.Deg2Rad, dec = declination * Mathf.Deg2Rad, h = (hour - 12f) * 15f * Mathf.Deg2Rad;
            // Local east / north / up of the direction toward the sun
            float east = -Mathf.Cos(dec) * Mathf.Sin(h);
            float north = Mathf.Cos(phi) * Mathf.Sin(dec) - Mathf.Sin(phi) * Mathf.Cos(dec) * Mathf.Cos(h);
            float up = Mathf.Sin(phi) * Mathf.Sin(dec) + Mathf.Cos(phi) * Mathf.Cos(dec) * Mathf.Cos(h);
            elevation = Mathf.Asin(Mathf.Clamp(up, -1f, 1f)) * Mathf.Rad2Deg;
            azimuth = Mathf.Repeat(Mathf.Atan2(east, north) * Mathf.Rad2Deg, 360f);
        }

        /// <summary>The highest the sun gets (at noon), degrees.</summary>
        public static float NoonElevation(float latitude, float declination) => 90f - Mathf.Abs(latitude - declination);

        /// <summary>The solar hour at which the sun stands at an elevation, in the morning or the evening (noon if it never gets that high).</summary>
        public static float HourAt(float latitude, float declination, float elevation, bool evening)
        {
            float phi = latitude * Mathf.Deg2Rad, dec = declination * Mathf.Deg2Rad;
            float cosH = (Mathf.Sin(elevation * Mathf.Deg2Rad) - Mathf.Sin(phi) * Mathf.Sin(dec)) / (Mathf.Cos(phi) * Mathf.Cos(dec));
            float h = Mathf.Acos(Mathf.Clamp(cosH, -1f, 1f)) * Mathf.Rad2Deg / 15f;
            return evening ? 12f + h : 12f - h;
        }

        /// <summary>Sunrise and sunset, solar hours (0 and 24 under the midnight sun).</summary>
        public static void Daylight(float latitude, float declination, out float rise, out float set)
        {
            rise = HourAt(latitude, declination, 0f, false);
            set = HourAt(latitude, declination, 0f, true);
        }

        /// <summary>The base solar hour of a time of day in a biome (TimeOfDay: its side of the day and elevation).</summary>
        public static float BaseHour(WeatherBiome biome, TimeOfDay time)
        {
            if (time != null && time.IsMidnight) return 0f;
            if (biome != null && time != null && time.IsNight)
                return HourAt(biome.latitude, biome.solarDeclination, TimeOfDay.TwilightSun, time.night == NightLight.DuskMoon);
            if (biome == null || time == null || time.side == TimeOfDay.Side.Noon) return 12f;
            float noon = NoonElevation(biome.latitude, biome.solarDeclination);
            float elevation = time.elevation > 0f ? time.elevation : noon * time.noonShare;
            return HourAt(biome.latitude, biome.solarDeclination, Mathf.Min(elevation, noon), time.side == TimeOfDay.Side.Evening);
        }

        /// <summary>World direction toward the sun.</summary>
        public static Vector3 Direction(float elevation, float azimuth)
        {
            float e = elevation * Mathf.Deg2Rad, a = azimuth * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(e) * Mathf.Sin(a), Mathf.Sin(e), Mathf.Cos(e) * Mathf.Cos(a));
        }

        static readonly string[] Points = { "N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW" };

        /// <summary>The compass point of a bearing (16 points).</summary>
        public static string Compass(float bearing) => Points[Mathf.RoundToInt(Mathf.Repeat(bearing, 360f) / 22.5f) % 16];

        /// <summary>A solar hour as "08:40".</summary>
        public static string Clock(float hour)
        {
            int m = Mathf.RoundToInt(Mathf.Repeat(hour, 24f) * 60f) % (24 * 60);
            return $"{m / 60:00}:{m % 60:00}";
        }
    }
}
