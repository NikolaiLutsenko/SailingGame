using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// Sun shafts through the gaps in the clouds: enqueues SunShaftsPass for the game camera while there are clouds and
    /// the sun stands high enough. Only a look; made by itself at start, tuned in the overlay (F11). Reads the clouds'
    /// shadow map from the shader globals, nothing of the clouds' code. MECHANICS.md M17.8.
    /// </summary>
    public class SunShafts : MonoBehaviour
    {
        public static SunShafts Instance { get; private set; }

        [Tooltip("The one knob (F11 → Clouds → Sun shafts): × both the strength and the depth. 0 — no shafts")]
        [Range(0f, 3f)] public float amount = 1f;

        // What the knob scales and what it keeps (2026-12-10, tuned by the user)
        const float Strength = 0.75f, DepthByCover = 2.4f;   // km × the clouds' coverage
        const float Side = 0.25f;        // the glow seen from aside, a share of the one toward the sun
        const float Sharpness = 3f;      // of the edges (1 = as soft as the clouds' shadow)
        const float Inside = 0.1f;       // of the lit air round a camera standing inside a shaft

        /// <summary>The most lit haze that counts along a view now, m: wide sunlit stretches do not white out the sky. More
        /// under more clouds (the gaps are fewer and the shafts the stronger for it), 0.2–3 km.</summary>
        public float Depth
        {
            get
            {
                float cover = WeatherClouds.Instance != null ? WeatherClouds.Instance.look.coverage : 0f;
                return 1000f * Mathf.Clamp(DepthByCover * cover * amount, 0.2f, 3f);
            }
        }

        [Tooltip("The most light a shaft adds, scene units")]
        public float cap = 0.5f;
        [Tooltip("The sun's height, degrees: no shafts below x, full from y (lower, they would fall off the shadow map)")]
        public Vector2 sunHeight = new Vector2(3f, 7f);

        Material material;
        SunShaftsPass pass;

        static readonly int RectId = Shader.PropertyToID("_CloudShadowRect"), SunDirId = Shader.PropertyToID("_WeatherSunDir"),
            ParamsId = Shader.PropertyToID("_ShaftParams"), InsideId = Shader.PropertyToID("_ShaftInside"), DepthId = Shader.PropertyToID("_ShaftDepth");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Instance != null) return;
            var go = new GameObject("Sun Shafts");
            DontDestroyOnLoad(go);
            go.AddComponent<SunShafts>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            var shader = Resources.Load<Shader>("SunShafts");
            if (shader == null)
            {
                Debug.LogWarning("[Weather] sun shafts: no shader (Shaders/Resources/SunShafts)");
                enabled = false;
                return;
            }
            Instance = this;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            pass = new SunShaftsPass(material);
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            Instance = null;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            if (material != null) Destroy(material);
        }

        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (amount <= 0f || cam != Camera.main) return;
            if (Shader.GetGlobalVector(RectId).w < 0.5f) return;   // no clouds, no gaps
            Vector3 sun = Shader.GetGlobalVector(SunDirId);
            float height = Mathf.Asin(Mathf.Clamp(sun.y, -1f, 1f)) * Mathf.Rad2Deg;
            float low = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(sunHeight.x, sunHeight.y, height));
            if (low <= 0f) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.scriptableRenderer == null) return;
            material.SetVector(ParamsId, new Vector4(Strength * amount * low, Side, Sharpness, cap));
            material.SetFloat(InsideId, Inside);
            material.SetFloat(DepthId, Depth);
            data.scriptableRenderer.EnqueuePass(pass);
        }
    }
}
