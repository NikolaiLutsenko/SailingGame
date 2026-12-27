using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>The fog lying on the sea.</summary>
    public enum FogLevel { None, Light, Heavy }

    /// <summary>
    /// The sea fog (task I): its level (the precipitation ring), the map of where it is thick
    /// and high, and the pass that draws it (FogPass). Only a look: the AI and the aim see through it. Made by itself at
    /// start. MECHANICS.md M17.10.
    /// </summary>
    public class FogEffect : MonoBehaviour
    {
        public static FogEffect Instance { get; private set; }

        public FogLevel level = FogLevel.None;
        /// <summary>How thick it is of its level: × the usual (the career, M22.11).</summary>
        [System.NonSerialized] public float force = 1f;
        [Tooltip("Off: not drawn (to compare the frame's time)")]
        public bool show = true;

        [System.Serializable]
        public struct Look
        {
            [Tooltip("Where it is thickest, one sees this far along the water (5.5% of the light is left), m")]
            public float sees;
            [Tooltip("Its top above the sea, m: from … to, by the map; from half of it up it thins out")]
            public Vector2 top;
            [Tooltip("The map is spread evenly over 0..1: thin fog begins at x, whole from y; thick begins at z, whole from w")]
            public Vector4 shares;
            [Tooltip("Thin fog's share of the thickest")]
            public float thin;
            public PostGrade grade;
        }

        [Tooltip("Veils the hulls and the shoals")]
        public Look thin = new Look
        {
            sees = 1200f, top = new Vector2(4f, 10f), shares = new Vector4(0.4f, 0.6f, 0.4f, 0.6f), thin = 0f,
            grade = new PostGrade { saturation = -6f, contrast = -4f },
        };
        [Tooltip("Hides a ship; its top about a frigate's mastheads (39 m, the fore 34; the liners' main 64, their mizzen 48)")]
        public Look heavy = new Look
        {
            sees = 500f, top = new Vector2(22f, 40f), shares = new Vector4(0.25f, 0.35f, 0.55f, 0.65f), thin = 0.25f,
            grade = new PostGrade { saturation = -14f, contrast = -10f, temperature = -3f },
        };
        [Tooltip("No fog right by the camera, whole from here, m")]
        public float clearRound = 120f;
        [Tooltip("A thing is hidden by the fog of the last stretch before it, toward the player's ship, this long, m")]
        public float hides = 400f;
        [Tooltip("The fog drifts at this share of the wind's speed")]
        public float drift = 0.5f;

        const float Tile = 10000f;   // the map's side, m: it repeats
        const int MapSize = 256;
        const float FadeTime = 2f;

        public bool On => show && now.thick > 0f;
        /// <summary>The fog's part of the colour grade (WeatherSky adds it to the weather's).</summary>
        public PostGrade Grade => now.look.grade;
        /// <summary>How much of the far view it takes: light fog 0.6, heavy 1 (FarIslands).</summary>
        public float Veil => show ? now.veil : 0f;

        /// <summary>Seconds one level takes to go over into another.</summary>
        [System.NonSerialized] public float turn = FadeTime;
        /// <summary>As it is, at once.</summary>
        public void Settle() { gone = level; way = 1f; now = Of(level); }

        struct Air { public Look look; public float thick, veil; }
        Air now, was;
        FogLevel gone;    // the level gone to
        float way = 1f;   // of the way there, 0..1

        /// <summary>A level's air; none has no grade, and any shape.</summary>
        Air Of(FogLevel l) => l switch
        {
            FogLevel.Light => new Air { look = thin, thick = 2.9f * force / Mathf.Max(thin.sees, 10f), veil = 0.6f },
            FogLevel.Heavy => new Air { look = heavy, thick = 2.9f * force / Mathf.Max(heavy.sees, 10f), veil = 1f },
            _ => default,
        };

        void Turn()
        {
            if (gone != level) { gone = level; was = now; way = 0f; }
            if (way >= 1f && level == FogLevel.None) { now = default; return; }
            way = Mathf.MoveTowards(way, 1f, Time.unscaledDeltaTime / Mathf.Max(turn, 0.01f));
            var to = Of(level);
            float t = Mathf.SmoothStep(0f, 1f, way);
            // coming from nothing or going to it, it keeps its shape
            Look a = was.thick > 0f ? was.look : to.look, b = to.thick > 0f ? to.look : was.look;
            now = new Air
            {
                thick = Mathf.Lerp(was.thick, to.thick, t), veil = Mathf.Lerp(was.veil, to.veil, t),
                look = new Look
                {
                    top = Vector2.Lerp(a.top, b.top, t), shares = Vector4.Lerp(a.shares, b.shares, t), thin = Mathf.Lerp(a.thin, b.thin, t),
                    grade = PostGrade.Lerp(was.look.grade, to.look.grade, t),
                },
            };
        }

        Transform player;   // the ship the fog is seen from
        float nextSearch;
        Material material;
        FogPass pass;
        Texture2D map;
        Vector2 moved;     // how far it has drifted, m
        float graded;      // the way there the colour grade is made for

        static readonly int MapId = Shader.PropertyToID("_FogMap"), MapAtId = Shader.PropertyToID("_FogMapAt"), LookId = Shader.PropertyToID("_FogLook"),
            ShapeId = Shader.PropertyToID("_FogShape"), ThinId = Shader.PropertyToID("_FogThin"), ShipId = Shader.PropertyToID("_FogShip");

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            var shader = Resources.Load<Shader>("SeaFog");
            if (shader == null)
            {
                Debug.LogWarning("[Weather] sea fog: no shader (Shaders/Resources/SeaFog)");
                enabled = false;
                return;
            }
            Instance = this;
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            pass = new FogPass(material);
            World.SceneZero.Moved += Carry;
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        void Carry(Vector3 by) => moved = new Vector2(Mathf.Repeat(moved.x + by.x, Tile), Mathf.Repeat(moved.y + by.z, Tile));   // the scene's zero has moved

        void OnDestroy()
        {
            if (Instance != this) return;
            Instance = null;
            World.SceneZero.Moved -= Carry;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            if (material != null) Destroy(material);
            if (map != null) Destroy(map);
        }

        void LateUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("Fog");
            Core.PerfTimer.SetState("fog", show ? level.ToString() : "hidden");
            Turn();
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                Vector3 w = WindSystem.DirToVector(wind.MeanDirection) * (wind.baseSpeed * drift * Time.deltaTime);
                moved = new Vector2(Mathf.Repeat(moved.x + w.x, Tile), Mathf.Repeat(moved.y + w.z, Tile));
            }
            if (graded != way)
            {
                graded = way;
                var sky = FindFirstObjectByType<WeatherSky>();
                if (sky != null) sky.Regrade();
            }
        }

        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (!On || cam != Camera.main) return;
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.scriptableRenderer == null) return;
            if (map == null) { map = MakeMap(); Shader.SetGlobalTexture(MapId, map); }
            var look = now.look;
            // Each battle's own place of the map
            int seed = WeatherSystem.Instance != null ? WeatherSystem.Instance.Seed : 0;
            var start = new Vector2((float)(seed * 0.6180339887 % 1.0), (float)(seed * 0.7548776662 % 1.0)) * Tile;
            // the map globally: the vapour over the land lies by it too (WeatherFog.hlsl LandVapour)
            Shader.SetGlobalVector(MapAtId, new Vector4(start.x - moved.x, start.y - moved.y, 1f / Tile, Tile / MapSize));
            material.SetVector(LookId, new Vector4(Mathf.Max(now.thick, 1e-7f), look.top.x, look.top.y, clearRound));
            Shader.SetGlobalVector(ShapeId, look.shares);
            Shader.SetGlobalFloat(ThinId, look.thin);
            if ((player == null || !player.gameObject.activeInHierarchy) && Time.unscaledTime > nextSearch)
            {
                nextSearch = Time.unscaledTime + 0.5f;
                var input = FindFirstObjectByType<PlayerShipInput>();
                player = input != null ? input.transform : null;
            }
            material.SetVector(ShipId, player != null ? new Vector4(player.position.x, player.position.z, 1f, Mathf.Max(hides, 1f)) : Vector4.zero);
            data.scriptableRenderer.EnqueuePass(pass);
        }

        // ------------------------------------------------------------------ the map

        /// <summary>Four tiling noises, each spread evenly over 0..1 (so a threshold is a share of the sea): zones ~2 km
        /// wide of thickness and of height, puffs ~500 m of each.</summary>
        static Texture2D MakeMap()
        {
            var px = new Color32[MapSize * MapSize];
            byte[] r = Field(5, 11), g = Field(5, 23), b = Field(20, 37), a = Field(20, 53);
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(r[i], g[i], b[i], a[i]);
            var t = new Texture2D(MapSize, MapSize, TextureFormat.RGBA32, true, true)
            {
                name = "Sea Fog Map", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave,
            };
            t.SetPixels32(px);
            t.Apply(true, true);
            return t;
        }

        /// <summary>Noise of so many cells across (and a finer one half as strong), by rank: every value as common as another.</summary>
        static byte[] Field(int cells, int seed)
        {
            int n = MapSize * MapSize;
            var v = new float[n];
            var order = new int[n];
            for (int y = 0; y < MapSize; y++)
                for (int x = 0; x < MapSize; x++)
                {
                    float u = (x + 0.5f) / MapSize, w = (y + 0.5f) / MapSize;
                    int i = y * MapSize + x;
                    v[i] = Perlin(u, w, cells, seed) + 0.5f * Perlin(u, w, cells * 2, seed + 1);
                    order[i] = i;
                }
            System.Array.Sort(v, order);
            var ranked = new byte[n];
            for (int i = 0; i < n; i++) ranked[order[i]] = (byte)(i * 255L / (n - 1));
            return ranked;
        }

        /// <summary>Gradient noise that tiles over 0..1, so many cells across.</summary>
        static float Perlin(float u, float v, int cells, int seed)
        {
            float x = u * cells, y = v * cells;
            int ix = (int)x, iy = (int)y;
            float fx = x - ix, fy = y - iy;
            float Corner(int dx, int dy)
            {
                int cx = (ix + dx) % cells, cy = (iy + dy) % cells;
                uint h = unchecked((uint)(cx * 374761393 + cy * 668265263 + seed * 2147001325));
                h = unchecked((h ^ (h >> 13)) * 1274126177u);
                h ^= h >> 16;
                float angle = h * (Mathf.PI * 2f / 4294967296f);
                return Mathf.Cos(angle) * (fx - dx) + Mathf.Sin(angle) * (fy - dy);
            }
            float sx = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f), sy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);
            return Mathf.Lerp(Mathf.Lerp(Corner(0, 0), Corner(1, 0), sx), Mathf.Lerp(Corner(0, 1), Corner(1, 1), sx), sy);
        }
    }
}
