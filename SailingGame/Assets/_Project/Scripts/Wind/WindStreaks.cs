using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Wind
{
    /// <summary>
    /// Makes the wind visible: thin white wavy streaks appear in front of the camera at different heights
    /// above the water, fly with the wind and fade away. Their direction and speed are the wind's,
    /// and the stronger the wind, the more of them there are.
    /// All streaks are one static mesh drawn in one call; the shape (wave, billboarding, draw-in / draw-out)
    /// is built in the vertex shader from a small per-streak array.
    /// </summary>
    public class WindStreaks : MonoBehaviour
    {
        const int MaxStreaks = 64;   // must match the array size in WindStreaks.shader
        const int Segments = 24;

        public Material material;

        [Header("Amount")]
        [Tooltip("Wind speed (m/s) below which there are no streaks")]
        public float calmSpeed = 1.5f;
        [Tooltip("Wind speed (m/s) at which all streaks are in use")]
        public float fullSpeed = 15f;
        [Range(1, MaxStreaks)] public int maxStreaks = 28;

        [Header("Shape")]
        [Tooltip("Length of a streak, m")]
        public float length = 14f;
        [Tooltip("Streaks differ from each other in size by up to this fraction (length, width, wave)")]
        [Range(0f, 0.5f)] public float sizeVariation = 0.15f;
        [Tooltip("Lifetime, seconds")]
        public Vector2 lifeRange = new Vector2(3.5f, 7f);
        [Tooltip("Height above the sea, m (low streaks are more common)")]
        public Vector2 heightRange = new Vector2(0.8f, 12f);
        [Tooltip("What the camera looks at (the ship). Streaks appear around it, so they stay in view at any zoom")]
        public Transform focus;
        [Tooltip("Streaks appear between these fractions of the camera-to-focus distance")]
        public Vector2 distanceRange = new Vector2(0.35f, 1.6f);
        [Tooltip("Height of the waves along a streak, m")]
        public float amplitude = 0.12f;
        [Tooltip("Width of a streak, m (it never gets thinner than a few pixels far away)")]
        public float width = 0.2f;
        [Range(0f, 1f)] public float opacity = 0.35f;

        [Header("Motion")]
        [Tooltip("Streak speed = wind speed × this. Matches the game speed multiplier of the ships (SailPolar), " +
                 "otherwise a ship running downwind would overtake the wind")]
        public float speedScale = 2.5f;
        public float seaLevel = 0f;

        struct Streak
        {
            public bool alive;
            public Vector3 pos;
            public float age, life, length, speedK, seed, amp, wavelength, width;
        }

        readonly Streak[] streaks = new Streak[MaxStreaks];
        readonly Vector4[] dataA = new Vector4[MaxStreaks];
        readonly Vector4[] dataB = new Vector4[MaxStreaks];
        readonly Vector4[] dataC = new Vector4[MaxStreaks];
        Mesh mesh;
        MaterialPropertyBlock props;
        float spawnDebt;
        bool ownsMaterial;

        static readonly int IdA = Shader.PropertyToID("_StreakA");
        static readonly int IdB = Shader.PropertyToID("_StreakB");
        static readonly int IdC = Shader.PropertyToID("_StreakC");
        static readonly int IdNearFade = Shader.PropertyToID("_NearFade");
        static readonly int IdFarFade = Shader.PropertyToID("_FarFade");

        void OnEnable()
        {
            if (material == null)
            {
                var shader = Shader.Find("SailingGame/WindStreaks");
                if (shader == null) { Debug.LogError("WindStreaks: shader 'SailingGame/WindStreaks' not found"); enabled = false; return; }
                material = new Material(shader);
                ownsMaterial = true;
            }
            props ??= new MaterialPropertyBlock();
            if (mesh == null) mesh = BuildMesh();
            for (int i = 0; i < MaxStreaks; i++) streaks[i].alive = false;
        }

        void OnDestroy()
        {
            if (mesh != null) Destroy(mesh);
            if (ownsMaterial && material != null) Destroy(material);
        }

        static Mesh BuildMesh()
        {
            int vertsPer = (Segments + 1) * 2;
            var verts = new Vector3[MaxStreaks * vertsPer];
            var uv = new Vector2[verts.Length];
            var uv2 = new Vector2[verts.Length];
            var tris = new int[MaxStreaks * Segments * 6];
            int t = 0;
            for (int i = 0; i < MaxStreaks; i++)
            {
                int b = i * vertsPer;
                for (int j = 0; j <= Segments; j++)
                {
                    float x = (float)j / Segments;
                    uv[b + j * 2] = new Vector2(x, -1f);
                    uv[b + j * 2 + 1] = new Vector2(x, 1f);
                    uv2[b + j * 2] = uv2[b + j * 2 + 1] = new Vector2(i, 0f);
                    if (j == Segments) continue;
                    int v = b + j * 2;
                    tris[t++] = v; tris[t++] = v + 1; tris[t++] = v + 2;
                    tris[t++] = v + 1; tris[t++] = v + 3; tris[t++] = v + 2;
                }
            }
            var m = new Mesh { name = "WindStreaks" };
            m.vertices = verts;
            m.uv = uv;
            m.uv2 = uv2;
            m.triangles = tris;
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f); // real positions come from the shader
            return m;
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("WindStreaks");
            var wind = WindSystem.Instance;
            var cam = Camera.main;
            if (wind == null || cam == null || material == null) return;

            float dt = Time.deltaTime;
            Vector3 dir = wind.DirectionVector;
            Vector3 velocity = dir * (wind.Speed * speedScale);

            // How many streaks the wind deserves right now
            float density = Mathf.Clamp01((wind.Speed - calmSpeed) / Mathf.Max(fullSpeed - calmSpeed, 0.1f));
            int target = Mathf.RoundToInt(maxStreaks * density);
            int alive = 0;
            for (int i = 0; i < MaxStreaks; i++)
            {
                ref var s = ref streaks[i];
                if (!s.alive) continue;
                s.age += dt;
                if (s.age >= s.life) { s.alive = false; continue; }
                s.pos += velocity * (s.speedK * dt);
                alive++;
            }

            // Steady flow of new streaks (no bursts): on average 'target' are alive at once
            float focusDist = FocusDistance(cam);
            float meanLife = (lifeRange.x + lifeRange.y) * 0.5f;
            spawnDebt = Mathf.Min(spawnDebt + target / Mathf.Max(meanLife, 0.1f) * dt, 1.5f);
            for (int i = 0; i < MaxStreaks && spawnDebt >= 1f && alive < maxStreaks; i++)
            {
                if (streaks[i].alive) continue;
                spawnDebt -= 1f;
                if (TrySpawn(ref streaks[i], cam, velocity, focusDist)) alive++;
            }

            for (int i = 0; i < MaxStreaks; i++)
            {
                ref var s = ref streaks[i];
                if (!s.alive) { dataB[i] = Vector4.zero; dataC[i] = Vector4.zero; continue; }
                dataA[i] = new Vector4(s.pos.x, s.pos.y, s.pos.z, s.length);
                dataB[i] = new Vector4(dir.x, dir.z, s.age / s.life, s.seed);
                dataC[i] = new Vector4(s.amp, s.wavelength, s.width, opacity);
            }
            SailingGame.Core.PerfTimer.SetValue("windStreaks", alive);

            props.SetVectorArray(IdA, dataA);
            props.SetVectorArray(IdB, dataB);
            props.SetVectorArray(IdC, dataC);
            // Fade only very close to the camera and well beyond the focus, whatever the zoom
            props.SetFloat(IdNearFade, Mathf.Clamp(focusDist * 0.2f, 4f, 30f));
            props.SetFloat(IdFarFade, Mathf.Max(focusDist * 2.2f, 40f));
            var rp = new RenderParams(material)
            {
                matProps = props,
                worldBounds = new Bounds(cam.transform.position, Vector3.one * 100000f),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                layer = gameObject.layer,
            };
            Graphics.RenderMesh(rp, mesh, 0, Matrix4x4.identity);
        }

        /// <summary>Distance from the camera to what it looks at: the focus (ship), else where the view centre meets the sea.</summary>
        float FocusDistance(Camera cam)
        {
            Vector3 camPos = cam.transform.position;
            if (focus != null) return Mathf.Max(Vector3.Distance(camPos, focus.position), 10f);
            Vector3 fwd = cam.transform.forward;
            if (fwd.y < -0.02f) return Mathf.Clamp((seaLevel - camPos.y) / fwd.y, 10f, 500f);
            return 80f;
        }

        float Vary() => Random.Range(1f - sizeVariation, 1f + sizeVariation);

        /// <summary>Places a new streak somewhere the camera sees it, around the focus, at a random height above the sea.</summary>
        bool TrySpawn(ref Streak s, Camera cam, Vector3 velocity, float focusDist)
        {
            float minDist = Mathf.Max(distanceRange.x * focusDist, 5f);
            float maxDist = distanceRange.y * focusDist;
            for (int attempt = 0; attempt < 12; attempt++)
            {
                float r = Random.value;
                float h = seaLevel + Mathf.Lerp(heightRange.x, heightRange.y, r * r);
                var ray = cam.ViewportPointToRay(new Vector3(Random.Range(0.03f, 0.97f), Random.Range(0.05f, 0.95f), 0f));
                if (Mathf.Abs(ray.direction.y) < 1e-4f) continue;
                float t = (h - ray.origin.y) / ray.direction.y;
                if (t < minDist || t > maxDist) continue;

                s.alive = true;
                s.age = 0f;
                s.life = Random.Range(lifeRange.x, lifeRange.y);
                s.length = length * Vary();
                s.width = width * Vary();
                s.speedK = Random.Range(0.85f, 1.15f);
                s.seed = Random.value;
                s.amp = amplitude * Vary();
                // Longer than the streak itself: a gentle bend, not a wriggle
                s.wavelength = s.length * Random.Range(1.1f, 1.8f);
                // Start upwind by half the flight, so the streak crosses the point the camera looks at
                s.pos = ray.GetPoint(t) - velocity * (s.speedK * s.life * 0.5f);
                return true;
            }
            return false;
        }
    }
}
