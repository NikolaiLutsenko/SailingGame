using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// The colour grade on screen: the neutral grade + the weather's (snapshot.grade) + the exposure lift for a dim sun
    /// (WeatherSky). One global volume above the scene's profile owns the whole colour correction (colour adjustments,
    /// white balance); the scene's profile keeps tone mapping, bloom and vignette. A volume replaces values, it does not
    /// add, so the neutral grade lives only here. Owned and applied by WeatherSky, once per change of weather.
    /// </summary>
    [System.Serializable]
    public class WeatherPost
    {
        [Tooltip("Neutral exposure, stops (the ambient without the sun is darker)")]
        public float exposure = 0.45f;
        [Tooltip("Neutral contrast")]
        public float contrast = 12f;
        [Tooltip("Neutral saturation")]
        public float saturation = 15f;
        [Tooltip("Neutral white balance temperature")]
        public float temperature = -4f;
        [Tooltip("Neutral white balance tint")]
        public float tint;

        GameObject go;
        VolumeProfile profile;
        ColorAdjustments color;
        WhiteBalance balance;

        /// <summary>The weather's part of the last grade, for the overlay and the log.</summary>
        public PostGrade Weather { get; private set; }

        public void Apply(in PostGrade weather, float lightBoost)
        {
            Ensure();
            var g = weather.Clamped();
            Weather = g;
            color.postExposure.value = exposure + lightBoost + g.exposure;
            color.contrast.value = contrast + g.contrast;
            color.saturation.value = saturation + g.saturation;
            balance.temperature.value = temperature + g.temperature;
            balance.tint.value = tint + g.tint;
        }

        void Ensure()
        {
            if (go != null) return;
            go = new GameObject("Weather Post") { hideFlags = HideFlags.HideAndDontSave };
            var volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10f;   // above the scene's profile
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.hideFlags = HideFlags.HideAndDontSave;
            color = profile.Add<ColorAdjustments>(false);
            color.postExposure.overrideState = color.contrast.overrideState = color.saturation.overrideState = true;
            balance = profile.Add<WhiteBalance>(false);
            balance.temperature.overrideState = balance.tint.overrideState = true;
            volume.sharedProfile = profile;
        }

        public void Release()
        {
            void Kill(Object o) { if (o != null) Object.DestroyImmediate(o); }
            Kill(go); Kill(color); Kill(balance); Kill(profile);
            go = null;
            color = null;
            balance = null;
            profile = null;
        }
    }
}
