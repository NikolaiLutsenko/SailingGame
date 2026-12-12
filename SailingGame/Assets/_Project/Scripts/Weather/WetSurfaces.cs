using SailingGame.Core;
using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// How wet the ships are: by the rain or the heavy fog of the precipitation ring, all of them alike. A new battle finds
    /// them wet already; changed in F11, they get wet and dry slowly. The look is the shaders' (ShipSurfaceInput.hlsl,
    /// SailCanvas, Pennant). Made by itself at start. MECHANICS.md M14.7.
    /// In the north (WeatherBiome.snow) also frosted: a light hoarfrost in any weather but rain, iced over in a blizzard
    /// (ShipSurfaceInput.hlsl, ApplyShipFrost; M14.8).
    /// </summary>
    public class WetSurfaces : MonoBehaviour
    {
        const float WetTime = 15f, DryTime = 45f;   // s, from dry to soaked and back
        const float FrostTime = 30f, ThawTime = 60f;   // s, the frost's full way on and off
        const float Hoarfrost = 0.3f, BlizzardFrost = 0.6f;   // share of the area under rime on what faces up (and of the ropes)

        static readonly int WetId = Shader.PropertyToID("_ShipWet"), FrostId = Shader.PropertyToID("_ShipFrost");

        Vector2 now;    // x: how wet, 0..1; y: how hard it rains, 0..1
        Vector2 frost;  // x: share of the area under rime on what faces up; y: blizzard, 0..1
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
            Shader.SetGlobalVector(FrostId, Vector4.zero);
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

        /// <summary>The north only; rain there wets instead (and melts it), a blizzard ices all over.</summary>
        static Vector2 FrostTarget()
        {
            var ws = WeatherSystem.Instance;
            if (ws == null || !PrecipitationRules.Snows(ws.Selection.biome)) return Vector2.zero;
            var rain = RainEffect.Instance;
            bool falls = rain != null && rain.show && rain.strength > 0f;
            if (falls && rain.mode == RainMode.Blizzard) return new Vector2(BlizzardFrost, 1f);
            return falls && !rain.Snows ? Vector2.zero : new Vector2(Hoarfrost, 0f);
        }

        void LateUpdate()
        {
            if (Looks.Off) return;
            Vector2 icy = FrostTarget();
            Vector2 to = Target();
            if (atOnce) { now = to; frost = icy; }
            atOnce = false;
            float dt = Time.unscaledDeltaTime;
            frost.x = Mathf.MoveTowards(frost.x, icy.x, dt / (icy.x > frost.x ? FrostTime : ThawTime));
            frost.y = Mathf.MoveTowards(frost.y, icy.y, dt / (icy.y > frost.y ? FrostTime : ThawTime));
            Shader.SetGlobalVector(FrostId, frost);
            now.x = Mathf.MoveTowards(now.x, to.x, dt / (to.x > now.x ? WetTime : DryTime));
            now.y = Mathf.MoveTowards(now.y, to.y, dt / 3f);
            Shader.SetGlobalVector(WetId, now);
        }
    }
}
