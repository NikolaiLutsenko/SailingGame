using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// How wet the ships are: by the rain or the heavy fog of the precipitation ring, all of them alike. A new battle finds
    /// them wet already; changed in F11, they get wet and dry slowly. The look is the shaders' (ShipSurfaceInput.hlsl,
    /// SailCanvas, Pennant). Made by itself at start. MECHANICS.md M14.7.
    /// </summary>
    public class WetSurfaces : MonoBehaviour
    {
        const float WetTime = 15f, DryTime = 45f;   // s, from dry to soaked and back

        static readonly int WetId = Shader.PropertyToID("_ShipWet");

        Vector2 now;    // x: how wet, 0..1; y: how hard it rains, 0..1
        bool atOnce = true;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<WetSurfaces>() != null) return;
            var go = new GameObject("Wet Surfaces");
            DontDestroyOnLoad(go);
            go.AddComponent<WetSurfaces>();
        }

        void OnEnable() => WeatherSystem.Changed += OnWeather;

        void OnDisable()
        {
            WeatherSystem.Changed -= OnWeather;
            Shader.SetGlobalVector(WetId, Vector4.zero);
        }

        void OnWeather(WeatherSystem w) { if (w.BattleStart) atOnce = true; }

        /// <summary>As wet as the weather makes them now, at once (captures).</summary>
        public static void SoakNow()
        {
            var w = FindAnyObjectByType<WetSurfaces>();
            if (w != null) w.atOnce = true;
        }

        static Vector2 Target()
        {
            var rain = RainEffect.Instance;
            if (rain != null && rain.show && rain.strength > 0f)
                switch (rain.mode)
                {
                    case RainMode.Weak: return new Vector2(0.65f, 0.45f);
                    case RainMode.Heavy: return new Vector2(1f, 0.85f);
                    case RainMode.Storm: return new Vector2(1f, 1f);
                }
            var fog = FogEffect.Instance;
            return fog != null && fog.level == FogLevel.Heavy ? new Vector2(0.25f, 0f) : Vector2.zero;   // damp
        }

        void LateUpdate()
        {
            Vector2 to = Target();
            if (atOnce) now = to;
            atOnce = false;
            float dt = Time.unscaledDeltaTime;
            now.x = Mathf.MoveTowards(now.x, to.x, dt / (to.x > now.x ? WetTime : DryTime));
            now.y = Mathf.MoveTowards(now.y, to.y, dt / 3f);
            Shader.SetGlobalVector(WetId, now);
        }
    }
}
