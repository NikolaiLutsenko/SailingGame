using System;
using SailingGame.Weather;

namespace SailingGame.Career
{
    /// <summary>
    /// The career's weather: one for the whole world, a pure function of the world's seed and the career's time, so it
    /// stands while the time does and is the same after a load. MECHANICS.md M22.11.
    /// </summary>
    public readonly struct CareerClimate
    {
        /// <summary>Compass bearing the wind comes from, degrees.</summary>
        public readonly float windFrom;
        /// <summary>Mean wind, m/s.</summary>
        public readonly float windSpeed;
        /// <summary>Between the levels of <see cref="Cloudiness"/>: 0 clear … 5 overcast.</summary>
        public readonly float clouds;
        public readonly Precipitation fall;
        /// <summary>How strong the rain or the fog is of its kind, × the usual.</summary>
        public readonly float force;

        CareerClimate(float windFrom, float windSpeed, float clouds, Precipitation fall, float force)
        {
            this.windFrom = windFrom;
            this.windSpeed = windSpeed;
            this.clouds = clouds;
            this.fall = fall;
            this.force = force;
        }

        // The shares of the time (the user, 2026-12-24): each value holds until its share of the time, all shares summed
        static readonly double[] WindShare = { 0, 0.05, 0.25, 0.60, 0.88, 0.97, 1 };
        static readonly double[] WindSpeed = { 1.5, 3, 5.5, 8, 11, 14, 17 };
        /// <summary>The clouds before the rain and the storms bring theirs.</summary>
        static readonly double[] CloudShare = { 0, 0.18, 0.43, 0.67, 0.85, 0.95, 1 };
        static readonly double[] CloudLevel = { 0, 0.5, 1.5, 2.5, 3.5, 4.5, 5 };
        /// <summary>It rains while the bad weather's share is over these: light, heavy, a thunderstorm.</summary>
        const double LightRain = 0.77, HeavyRain = 0.88, Thunder = 0.96;
        /// <summary>The fog: only in a wind up to this, m/s, from evening to morning, hours, and this share of such times; its thicker part is heavy.</summary>
        const double FogWind = 5.5, FogFrom = 21, FogTo = 9, FogShare = 0.50, HeavyFogShare = 0.17;
        /// <summary>How much the trade wind prevails: 0 — the wind comes from everywhere alike.</summary>
        const double Trade = 0.75;

        /// <param name="tradeAng">where the trade wind comes from (WorldData.windAng), rad</param>
        /// <param name="days">the career's time</param>
        public static CareerClimate At(int seed, float tradeAng, double days)
        {
            // Days of one swing, from … to. The clouds go before the wind, the wind before the rain
            double bad = Wave(seed, 1, days, 1.2, 3.5), cloudy = Wave(seed, 2, days, 1.2, 3.5);
            double wind = 0.55 * Wave(seed, 1, days + 0.08, 1.2, 3.5) + Math.Sqrt(1 - 0.55 * 0.55) * Wave(seed, 3, days, 2.0, 6.0);
            double speed = Of(WindShare, WindSpeed, Share(wind));

            double east = Trade * Math.Cos(tradeAng) + Wave(seed, 4, days, 2.5, 8.0) * 0.7071, north = Trade * Math.Sin(tradeAng) + Wave(seed, 5, days, 2.5, 8.0) * 0.7071;
            double from = Math.Atan2(east, north) * 180 / Math.PI;

            double rain = Share(bad), level = Of(CloudShare, CloudLevel, Share(cloudy));
            double coming = Share(Wave(seed, 1, days + 0.12, 1.2, 3.5));
            level = Math.Max(level, 3 * Ramp(0.62, LightRain, Math.Max(rain, coming)) + Ramp(LightRain, Thunder, rain));   // rain needs squall clouds, a thunderstorm heavy ones
            level = Math.Max(level, 3 * Ramp(9, 11, speed) + Ramp(11, 14, speed));                                          // so do a storm and a hurricane

            var fall = Precipitation.None;
            double force = 1;
            if (rain >= LightRain)
            {
                // No downpour in a near calm, no thunderstorm in a weak wind (PrecipitationRules)
                fall = rain >= Thunder && speed >= 5.5 ? Precipitation.Thunderstorm : rain >= HeavyRain && speed >= 3 ? Precipitation.HeavyRain : Precipitation.LightRain;
                force = fall == Precipitation.Thunderstorm ? Between(0.85, 1.25, Ramp(Thunder, 1, rain))
                    : fall == Precipitation.HeavyRain ? Between(0.7, 1.15, Ramp(HeavyRain, Thunder, rain)) : Between(0.6, 1.2, Ramp(LightRain, HeavyRain, rain));
            }
            else
            {
                double hour = (days - Math.Floor(days)) * 24, fog = Share(Wave(seed, 6, days, 0.8, 2.5));
                if (speed < FogWind && (hour >= FogFrom || hour < FogTo) && fog < FogShare)
                {
                    fall = fog < HeavyFogShare ? Precipitation.HeavyFog : Precipitation.LightFog;
                    force = fall == Precipitation.HeavyFog ? Between(1.2, 0.8, Ramp(0, HeavyFogShare, fog)) : Between(1.3, 0.7, Ramp(HeavyFogShare, FogShare, fog));
                }
            }
            return new CareerClimate((float)((from + 360) % 360), (float)speed, (float)level, fall, (float)force);
        }

        /// <summary>
        /// A smooth random course, spread as the normal law (mean 0, deviation 1): waves of random length (days, from … to)
        /// and phase. The same channel at another time is the same course ahead or behind.
        /// </summary>
        static double Wave(int seed, int channel, double days, double shortest, double longest)
        {
            const int Waves = 14;
            ulong s = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL + (ulong)channel * 0xD1B54A32D192ED03UL;
            double sum = 0;
            for (int i = 0; i < Waves; i++)
            {
                double length = shortest * Math.Pow(longest / shortest, (i + Random(ref s)) / Waves);
                sum += Math.Sin(2 * Math.PI * (days / length + Random(ref s)));
            }
            return sum * Math.Sqrt(2.0 / Waves);
        }

        /// <summary>SplitMix64, 0..1.</summary>
        static double Random(ref ulong s)
        {
            ulong z = s += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return ((z ^ (z >> 31)) >> 11) * (1.0 / (1UL << 53));
        }

        /// <summary>The share of the time a <see cref="Wave"/> is under this value, 0..1 (the normal law; Abramowitz–Stegun 26.2.17).</summary>
        static double Share(double x)
        {
            double t = 1 / (1 + 0.2316419 * Math.Abs(x));
            double tail = 0.3989422804 * Math.Exp(-x * x / 2) * t * (0.319381530 + t * (-0.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
            return x > 0 ? 1 - tail : tail;
        }

        static double Of(double[] shares, double[] values, double share)
        {
            int i = 1;
            while (i < shares.Length - 1 && share > shares[i]) i++;
            return Between(values[i - 1], values[i], Ramp(shares[i - 1], shares[i], share));
        }

        static double Ramp(double from, double to, double v) => Math.Max(0, Math.Min(1, (v - from) / (to - from)));
        static double Between(double a, double b, double t) => a + (b - a) * t;
    }
}
