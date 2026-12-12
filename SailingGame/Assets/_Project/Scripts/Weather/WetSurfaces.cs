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
        // Share of the area under rime: x on what faces up (and of the ropes' length), y on the rest; z — blizzard (iced
        // ropes); w — 1: the rest is frosted too, 0: only what faces up (M14.8)
        static readonly Vector4 Clear = new Vector4(0.3f, 0.2f, 0f, 0f), Snow = new Vector4(0.4f, 0.3f, 0f, 1f),
            Blizzard = new Vector4(0.6f, 0.5f, 1f, 1f);

        static readonly int WetId = Shader.PropertyToID("_ShipWet"), FrostId = Shader.PropertyToID("_ShipFrost"),
            FrostNoiseId = Shader.PropertyToID("_FrostNoise");
        const int FrostNoises = 5;   // EditorTools/FrostNoiseBaker.Count

        Vector2 now;    // x: how wet, 0..1; y: how hard it rains, 0..1
        Vector4 frost;  // as Clear / Snow / Blizzard

        /// <summary>Perf sweep: the frost off (step shipFrost).</summary>
        public static bool SweepNoFrost;
        /// <summary>The ships are frosted now (the perf sweep measures it only then).</summary>
        public static bool Frosted { get; private set; }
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

        void Start()
        {
            if (Looks.Off) return;
            // The frost's noise: one of five baked, at random each session (M14.8)
            int k = Random.Range(0, FrostNoises);
            var tex = Resources.Load<Texture3D>("FrostNoise/FrostNoise" + k);
            if (tex != null) Shader.SetGlobalTexture(FrostNoiseId, tex);
            else Debug.LogWarning("[Frost] no FrostNoise" + k + " in Resources: run SailingGame → Bake Frost Noise");
        }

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
        static Vector4 FrostTarget()
        {
            var ws = WeatherSystem.Instance;
            if (ws == null || !PrecipitationRules.Snows(ws.Selection.biome)) return Vector4.zero;
            var rain = RainEffect.Instance;
            if (rain == null || !rain.show || rain.strength <= 0f) return Clear;
            return rain.mode switch { RainMode.None => Clear, RainMode.Blizzard => Blizzard, RainMode.Snow => Snow, _ => Vector4.zero };   // rain: wet instead
        }

        void LateUpdate()
        {
            if (Looks.Off) return;
            Vector4 icy = FrostTarget();
            Vector2 to = Target();
            if (atOnce) { now = to; frost = icy; }
            atOnce = false;
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < 4; i++) frost[i] = Mathf.MoveTowards(frost[i], icy[i], dt / (icy[i] > frost[i] ? FrostTime : ThawTime));
            Frosted = frost.x > 0.001f;
            Shader.SetGlobalVector(FrostId, SweepNoFrost ? Vector4.zero : frost);
            now.x = Mathf.MoveTowards(now.x, to.x, dt / (to.x > now.x ? WetTime : DryTime));
            now.y = Mathf.MoveTowards(now.y, to.y, dt / 3f);
            Shader.SetGlobalVector(WetId, now);
        }
    }
}
