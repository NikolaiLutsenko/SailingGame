using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// A colour grade as additions to the neutral one (WeatherSky.post): every weather layer carries one, the resolver
    /// sums them into the snapshot, WeatherPost puts the sum on screen. Zero = no change.
    /// </summary>
    [System.Serializable]
    public struct PostGrade
    {
        [Tooltip("White balance: + warmer, − colder")]
        [Range(-50f, 50f)] public float temperature;
        [Tooltip("White balance: + magenta, − green")]
        [Range(-50f, 50f)] public float tint;
        [Tooltip("+ more colour, − greyer")]
        [Range(-100f, 100f)] public float saturation;
        [Tooltip("+ harder, − flatter")]
        [Range(-50f, 50f)] public float contrast;
        [Tooltip("Exposure, stops")]
        [Range(-2f, 2f)] public float exposure;

        public static PostGrade operator +(PostGrade a, PostGrade b) => new PostGrade
        {
            temperature = a.temperature + b.temperature,
            tint = a.tint + b.tint,
            saturation = a.saturation + b.saturation,
            contrast = a.contrast + b.contrast,
            exposure = a.exposure + b.exposure,
        };

        public static PostGrade Lerp(in PostGrade a, in PostGrade b, float t) => new PostGrade
        {
            temperature = Mathf.Lerp(a.temperature, b.temperature, t),
            tint = Mathf.Lerp(a.tint, b.tint, t),
            saturation = Mathf.Lerp(a.saturation, b.saturation, t),
            contrast = Mathf.Lerp(a.contrast, b.contrast, t),
            exposure = Mathf.Lerp(a.exposure, b.exposure, t),
        };

        /// <summary>The sum of the layers kept sane: no mix of layers turns the picture grey or orange.</summary>
        public PostGrade Clamped() => new PostGrade
        {
            temperature = Mathf.Clamp(temperature, -30f, 30f),
            tint = Mathf.Clamp(tint, -30f, 30f),
            saturation = Mathf.Clamp(saturation, -60f, 30f),
            contrast = Mathf.Clamp(contrast, -30f, 30f),
            exposure = Mathf.Clamp(exposure, -1f, 1f),
        };

        public override string ToString() => System.FormattableString.Invariant(
            $"temp {temperature:+0;-0;0} · tint {tint:+0;-0;0} · sat {saturation:+0;-0;0} · con {contrast:+0;-0;0} · exp {exposure:+0.00;-0.00;0}");
    }
}
