using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// The chances of a battle's weather (2026-12-10, the user): the wind first, then the precipitation by the wind, then
    /// the clouds by both, the time of day last. A wind or a precipitation long not seen grows likelier. MECHANICS.md M17.4.
    /// </summary>
    public static class WeatherDice
    {
        /// <summary>By the wind, the weakest first (Beaufort 2–7).</summary>
        static readonly float[] Winds = { 10f, 20f, 25f, 25f, 13f, 7f };
        /// <summary>By the wind, then in Precipitation's order: heavy fog, light fog, none, light rain, heavy rain, thunderstorm.</summary>
        static readonly float[][] Falls =
        {
            new[] { 20f, 20f, 35f, 10f, 0f, 0f },
            new[] { 15f, 18f, 42f, 12f, 8f, 0f },
            new[] { 0f, 0f, 65f, 18f, 12f, 5f },
            new[] { 0f, 0f, 60f, 20f, 13f, 7f },
            new[] { 0f, 0f, 40f, 20f, 25f, 15f },
            new[] { 0f, 0f, 20f, 20f, 35f, 25f },
        };
        /// <summary>Of a dry battle, by the clouds' level; with fog or rain all alike.</summary>
        static readonly float[] DryClouds = { 20f, 25f, 20f, 15f, 12f, 8f };
        /// <summary>Each battle without a wind (a precipitation) makes it likelier by this share of its chance.</summary>
        const float Patience = 0.1f;

        static int Row(WeatherState s) => Mathf.Clamp(s.beaufort - 2, 0, Winds.Length - 1);

        public static float Weight(WeatherState s) => Winds[Row(s)];
        public static float Weight(Precipitation p, WeatherState s) => Falls[Row(s)][(int)p];
        public static float Weight(Cloudiness c, Precipitation? p) =>
            p == null || p == Precipitation.None ? DryClouds[Mathf.Clamp(c.level, 0, DryClouds.Length - 1)] : 1f;

        /// <summary>× the chance: how long it has not been seen (kept between launches).</summary>
        public static float Waited(WeatherState s) => 1f + Patience * PlayerPrefs.GetInt(Key(s), 0);
        public static float Waited(Precipitation p) => 1f + Patience * PlayerPrefs.GetInt(Key(p), 0);

        /// <summary>A battle begins in this weather (chosen or rolled).</summary>
        public static void Seen(WeatherState[] states, WeatherState state, Precipitation precipitation)
        {
            foreach (var s in states) Count(Key(s), s == state);
            for (int i = 0; i < PrecipitationRules.Count; i++) Count(Key((Precipitation)i), (Precipitation)i == precipitation);
        }

        static void Count(string key, bool seen) => PlayerPrefs.SetInt(key, seen ? 0 : PlayerPrefs.GetInt(key, 0) + 1);
        static string Key(WeatherState s) => "WeatherWaited." + s.name;
        static string Key(Precipitation p) => "WeatherWaited." + p;

        /// <summary>One of the items that pass, by their weights; none — default.</summary>
        public static T Pick<T>(T[] items, System.Predicate<T> ok, System.Func<T, float> weight, System.Random rng)
        {
            float total = 0f;
            foreach (var x in items) if (ok(x)) total += weight(x);
            float pick = (float)rng.NextDouble() * total;
            T got = default;
            foreach (var x in items)
            {
                if (!ok(x)) continue;
                float w = weight(x);
                if (w <= 0f) continue;
                got = x;
                if ((pick -= w) < 0f) break;
            }
            return got;
        }
    }
}
