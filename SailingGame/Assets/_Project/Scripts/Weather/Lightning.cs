using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Weather
{
    /// <summary>
    /// The lightning of a thunderstorm: bolts round the player, into the sea or along under the clouds. When and where, how
    /// bright each is now (the bolts: LightningPass; their light: LightningLight.hlsl). Only a look; made by itself at start. MECHANICS.md M17.11.
    /// </summary>
    [DefaultExecutionOrder(-5000)]   // its Update takes the last frame's light off the ambient before anyone reads it
    public class Lightning : MonoBehaviour
    {
        public static Lightning Instance { get; private set; }

        /// <summary>One flash: up to a few strokes down the same channel.</summary>
        public sealed class Flash
        {
            public bool active;
            public bool sea;           // into the sea; else along under the clouds
            public Vector3 at;         // the bolt's top (its middle under the clouds)
            public float start;
            public int strokes;
            public readonly float[] when = new float[MaxStrokes], power = new float[MaxStrokes];
            public Mesh mesh;          // the bolt

            /// <summary>Its light now, 0..1; branches — of the side branches (they glow in the first stroke).</summary>
            public float Light(float now, bool soft, out float branches)
            {
                float t = now - start, last = when[strokes - 1], light = 0f;
                for (int i = 0; i < strokes; i++)
                    if (t >= when[i]) light = Mathf.Max(light, power[i] * Mathf.Exp(-(t - when[i]) / (soft ? 0.05f : 0.02f)));
                // Soft: the light hardly dips between the strokes (real ones flicker at ~20 Hz: photosensitive players)
                if (soft) light = Mathf.Max(light, 0.65f * Mathf.Exp(-Mathf.Max(t - last, 0f) / 0.12f));
                branches = Mathf.Exp(-t / 0.08f);
                return light;
            }

            public bool Over(float now) => now - start > when[strokes - 1] + 0.6f;
        }

        /// <summary>A flash has begun: for the thunder.</summary>
        public struct Strike
        {
            public Vector3 position;
            /// <summary>Into the sea, not along under the clouds.</summary>
            public bool sea;
            /// <summary>From the camera, m, and how long its thunder takes to come, s.</summary>
            public float distance, thunderDelay;
        }

        public static event System.Action<Strike> Struck;

        public const int MaxFlashes = 4;
        const int MaxStrokes = 4;

        public bool show = true;
        [Tooltip("Flashes a minute (a storm overhead gives 2.4–4 on average)")]
        public float perMinute = 4f;
        [Tooltip("How far from the player they strike, from … to, m")]
        public Vector2 distance = new Vector2(1500f, 10000f);
        [Tooltip("No bolt nearer a ship than this, m")]
        public float shipsApart = 1500f;
        [Tooltip("The share of the sea bolts in the camera's view; the rest — anywhere round, behind it too")]
        [Range(0f, 1f)] public float inView = 0.5f;
        [Tooltip("The share of the flashes that strike the sea; the rest crawl along under the clouds, in the camera's view")]
        [Range(0f, 1f)] public float seaShare = 1f / 3f;
        [Tooltip("The strokes of a flash hardly flicker (safe for photosensitive players); off — as real")]
        public bool soft = true;
        [Tooltip("How bright the bolt is (HDR; the bloom starts at 1)")]
        public float brightness = 25f;
        [Tooltip("The bolt's glowing core, m (a real one is a few cm: it would not be seen)")]
        public float width = 4f;

        [Header("Its light")]
        [Tooltip("× all of its light: on the clouds, the rain, the sea, the ships")]
        [Range(0f, 3f)] public float light = 1f;
        [Tooltip("On the clouds, right by it")]
        public float cloudLight = 3f;
        [Tooltip("On the sea, the ships, the islands, right by it")]
        public float sceneLight = 1.5f;
        [Tooltip("The bolts' streak on the sea, × the clouds' light")]
        public float streak = 2f;

        readonly Flash[] flashes = new Flash[MaxFlashes];
        public IReadOnlyList<Flash> Flashes => flashes;

        /// <summary>Time between two flashes at least, s: no more than ~2 a second over the screen.</summary>
        const float Apart = 0.5f;

        Material material;
        LightningPass pass;
        System.Random rng = new System.Random(1);
        int rngSeed;
        float due = 1f;          // flashes to wait for, in the mean number of them (exponential: a Poisson process)
        float lastStart = -10f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Instance != null) return;
            var go = new GameObject("Lightning");
            DontDestroyOnLoad(go);
            go.AddComponent<Lightning>();
            go.AddComponent<LightningLate>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            var shader = Resources.Load<Shader>("Lightning");
            if (shader == null)
            {
                Debug.LogWarning("[Weather] lightning: no shader (Shaders/Resources/Lightning)");
                enabled = false;
                return;
            }
            Instance = this;
            for (int i = 0; i < MaxFlashes; i++) flashes[i] = new Flash();
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            pass = new LightningPass(material);
            RenderPipelineManager.beginCameraRendering += OnCamera;
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            Instance = null;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            AmbientBack();
            Shader.SetGlobalVector(InfoId, Vector4.zero);   // globals outlive play mode in the editor
            foreach (var f in flashes) if (f.mesh != null) Destroy(f.mesh);
            if (material != null) Destroy(material);
        }

        void Update()
        {
            AmbientBack();
            foreach (var f in flashes) if (f.active && f.Over(Time.time)) f.active = false;

            // Its own random numbers, from the battle's seed: the weather's dice do not feel it
            int seed = WeatherSystem.Instance != null ? WeatherSystem.Instance.Seed : 0;
            if (seed != rngSeed) { rngSeed = seed; rng = new System.Random(seed * 7919 + 13); due = Wait(); }

            var rain = RainEffect.Instance;
            if (!show || rain == null || rain.mode != RainMode.Storm) return;
            due -= perMinute / 60f * Time.deltaTime;
            if (due > 0f || Time.time - lastStart < Apart) return;
            due = Wait();
            StrikeNow(R() < seaShare, R() < inView);
        }

        float R() => (float)rng.NextDouble();
        float R(float lo, float hi) => Mathf.Lerp(lo, hi, R());
        float Wait() => -Mathf.Log(1f - 0.999f * R());

        /// <summary>A flash now, in any weather (F11): a bolt into the sea, in the camera's view or anywhere round; or one
        /// crawling under the clouds, always in view (a sea bolt, if no clouds are in the picture).</summary>
        public void StrikeNow(bool sea = true, bool seen = true)
        {
            var cam = Camera.main;
            if (cam == null) return;
            Vector2 p;
            if (!sea && SkyFrom(cam, out float near) && Place(cam, near, distance.y - 1500f, true, false, out p)) Begin(p, false, cam.transform.position);
            else if (Place(cam, distance.x, distance.y, seen, true, out p)) Begin(p, true, cam.transform.position);
        }

        static float CloudBase => WeatherClouds.Instance != null && WeatherClouds.Instance.look.IsSet ? WeatherClouds.Instance.look.baseHeight : 1700f;

        /// <summary>From how far off the clouds' base is in the picture (near by it is above its top edge); false — nowhere
        /// in reach: the camera looks down.</summary>
        bool SkyFrom(Camera cam, out float near)
        {
            float top = Mathf.Asin(Mathf.Clamp(cam.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg + cam.fieldOfView * 0.5f - 2f;
            near = distance.x;
            if (top <= 1f) return false;
            if (top < 80f) near = Mathf.Max(near, (CloudBase - cam.transform.position.y) / Mathf.Tan(top * Mathf.Deg2Rad));
            return near < distance.y - 1500f;
        }

        /// <summary>Where the next one strikes: random points so far off, in the view (seen) or all round (2026-12-10, the
        /// user: one behind may light the ship up); the first one under a cumulonimbus, else the first at all.</summary>
        bool Place(Camera cam, float near, float far, bool seen, bool sea, out Vector2 place)
        {
            place = default;
            bool found = false;
            Vector3 eye = cam.transform.position, look = cam.transform.forward;
            float ahead = Mathf.Atan2(look.x, look.z);
            float half = !seen ? Mathf.PI : Mathf.Atan(Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * cam.aspect) * 0.85f;   // inside the picture's edges
            var ships = sea ? FindObjectsByType<ShipHull>(FindObjectsSortMode.None) : null;
            for (int k = 0; k < 24; k++)
            {
                float turn = ahead + R(-half, half), off = R(near, far);
                var p = new Vector2(eye.x + Mathf.Sin(turn) * off, eye.z + Mathf.Cos(turn) * off);
                if (sea && ShipNear(ships, p)) continue;
                if (!found) { place = p; found = true; }
                if (!UnderStorm(p)) continue;
                place = p;
                break;
            }
            return found;
        }

        /// <summary>Well inside a cumulonimbus, seen from above.</summary>
        static bool UnderStorm(Vector2 p)
        {
            var clouds = WeatherClouds.Instance;
            if (clouds == null) return false;
            for (int i = 0; i < clouds.Storms.Sent; i++)
            {
                clouds.Storms.ReadCell(i, out Vector2 air, out float radius, out float presence);
                if (presence > 0.5f && (air + clouds.Drift - p).sqrMagnitude < radius * radius * 0.36f) return true;
            }
            return false;
        }

        bool ShipNear(ShipHull[] ships, Vector2 p)
        {
            foreach (var ship in ships)
            {
                Vector3 s = ship.transform.position;
                if ((new Vector2(s.x, s.z) - p).sqrMagnitude < shipsApart * shipsApart) return true;
            }
            return false;
        }

        void Begin(Vector2 p, bool sea, Vector3 eye)
        {
            Flash f = null;
            foreach (var x in flashes) if (!x.active) { f = x; break; }
            if (f == null) return;
            f.active = true;
            f.sea = sea;
            f.start = lastStart = Time.time;
            f.strokes = 2 + rng.Next(MaxStrokes - 1);   // really 3–4 on average, 40–50 ms apart
            float t = 0f;
            for (int i = 0; i < f.strokes; i++)
            {
                f.when[i] = t;
                f.power[i] = i == 0 ? 1f : R(0.65f, 0.95f);
                t += R(0.035f, 0.06f);
            }
            if (f.mesh == null) f.mesh = new Mesh { name = "Lightning Bolt", hideFlags = HideFlags.HideAndDontSave };
            float height = CloudBase;
            var at = new Vector3(p.x, 0f, p.y);
            if (sea)
            {
                float turn = R() * Mathf.PI * 2f, lean = height * R(0f, 0.3f);
                f.at = at + new Vector3(Mathf.Cos(turn) * lean, height, Mathf.Sin(turn) * lean);
                BuildBolt(f.mesh, f.at, at);
            }
            else
            {
                at.y = height - 150f;
                f.at = at;
                BuildCrawl(f.mesh, at, height - 40f, eye);
            }
            float off = Vector3.Distance(at, eye);
            Struck?.Invoke(new Strike { position = at, sea = sea, distance = off, thunderDelay = off / 343f });
        }

        // ------------------------------------------------------------------ the bolt's shape

        readonly List<Vector3> line = new List<Vector3>(), finer = new List<Vector3>(), verts = new List<Vector3>(), tangents = new List<Vector3>();
        readonly List<Vector4> data = new List<Vector4>();   // x: side −1/1; y: brightness; z: width; w: 1 — a branch
        readonly List<int> tris = new List<int>();

        /// <summary>The channel from the cloud to the sea and its branches: a straight line whose middle is moved aside at
        /// random, then each half's, and so on (midpoint displacement).</summary>
        void BuildBolt(Mesh mesh, Vector3 top, Vector3 foot)
        {
            verts.Clear(); tangents.Clear(); data.Clear(); tris.Clear();
            Jag(top, foot, 7, top.y);
            var main = line.ToArray();
            Strip(1f, 1f, 1f, 1f, false);
            int count = 4 + rng.Next(5);
            for (int b = 0; b < count; b++)
            {
                float share = R(0.12f, 0.75f);
                Vector3 from = main[(int)(share * (main.Length - 1))];
                Branch(from, (1f - share) * top.y * R(0.25f, 0.6f), 5, 0.35f, true, R() * Mathf.PI * 2f, R(25f, 60f), top.y);
            }
            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetNormals(tangents);
            mesh.SetUVs(0, data);
            mesh.SetTriangles(tris, 0, false);
        }

        /// <summary>A bolt crawling under the clouds: 1.2–3.2 km along, thin, mostly across the view, its branches aside.</summary>
        void BuildCrawl(Mesh mesh, Vector3 mid, float ceiling, Vector3 eye)
        {
            verts.Clear(); tangents.Clear(); data.Clear(); tris.Clear();
            float turn = Mathf.Atan2(mid.z - eye.z, mid.x - eye.x) + Mathf.PI * 0.5f + R(-0.8f, 0.8f), length = R(1200f, 3200f);
            var along = new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * (R() < 0.5f ? length : -length);
            Jag(mid - along * 0.5f, mid + along * 0.5f + Vector3.down * R(0f, 150f), 7, ceiling);
            var main = line.ToArray();
            Strip(0.7f, 0.15f, 0.5f, 0.3f, false);
            int count = 4 + rng.Next(4);
            float heading = Mathf.Atan2(along.z, along.x);
            for (int b = 0; b < count; b++)
            {
                float share = R(0.1f, 0.8f);
                Branch(main[(int)(share * (main.Length - 1))], length * (1f - share) * R(0.3f, 0.6f), 5, 0.35f, true, heading + R(-0.9f, 0.9f), R(70f, 95f), ceiling);
            }
            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetNormals(tangents);
            mesh.SetUVs(0, data);
            mesh.SetTriangles(tris, 0, false);
        }

        /// <summary>A branch toward a heading (turn, rad), so many degrees off the plumb; more — maybe one of its own.</summary>
        void Branch(Vector3 from, float length, int depth, float bright, bool more, float turn, float offPlumb, float ceiling)
        {
            float off = offPlumb * Mathf.Deg2Rad;
            Vector3 to = from + new Vector3(Mathf.Cos(turn) * Mathf.Sin(off), -Mathf.Cos(off), Mathf.Sin(turn) * Mathf.Sin(off)) * length;
            to.y = Mathf.Max(to.y, 30f);
            Jag(from, to, depth, ceiling);
            Vector3 fork = line[line.Count / 2];
            Strip(bright, 0f, 0.6f, 0.25f, true);
            if (more && R() < 0.6f) Branch(fork, length * R(0.3f, 0.5f), depth - 1, bright * 0.6f, false, turn + R(-0.9f, 0.9f), offPlumb, ceiling);
        }

        void Jag(Vector3 a, Vector3 b, int depth, float ceiling)
        {
            line.Clear();
            line.Add(a); line.Add(b);
            float aside = Vector3.Distance(a, b) * 0.11f;
            for (int d = 0; d < depth; d++, aside *= 0.56f)
            {
                finer.Clear();
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    var off = new Vector3(R(-1f, 1f), R(-0.5f, 0.5f), R(-1f, 1f)) * aside;
                    finer.Add(line[i]);
                    Vector3 mid = (line[i] + line[i + 1]) * 0.5f + off;
                    mid.y = Mathf.Clamp(mid.y, 0f, ceiling);
                    finer.Add(mid);
                }
                finer.Add(line[line.Count - 1]);
                line.Clear();
                line.AddRange(finer);
            }
        }

        /// <summary>The line as a ribbon the shader turns to the camera.</summary>
        void Strip(float bright0, float bright1, float width0, float width1, bool branch)
        {
            int first = verts.Count, n = line.Count;
            for (int i = 0; i < n; i++)
            {
                float k = i / (n - 1f);
                Vector3 along = (line[Mathf.Min(i + 1, n - 1)] - line[Mathf.Max(i - 1, 0)]).normalized;
                // The channel comes out of the cloud softly
                float bright = Mathf.Lerp(bright0, bright1, k) * (branch ? 1f : Mathf.SmoothStep(0f, 1f, k / 0.08f));
                for (int side = -1; side <= 1; side += 2)
                {
                    verts.Add(line[i]);
                    tangents.Add(along);
                    data.Add(new Vector4(side, bright, Mathf.Lerp(width0, width1, k), branch ? 1f : 0f));
                }
                if (i == n - 1) break;
                int v = first + i * 2;
                tris.Add(v); tris.Add(v + 1); tris.Add(v + 2);
                tris.Add(v + 2); tris.Add(v + 1); tris.Add(v + 3);
            }
        }

        // ------------------------------------------------------------------ its light

        readonly Vector4[] at = new Vector4[MaxFlashes];
        SphericalHarmonicsL2 ambientOwn, ambientLit;
        bool ambientOn;

        /// <summary>This frame's light of the flashes, after everything else has read the ambient (LightningLate): the
        /// clouds must not take it into their history. For the shaders (LightningLight.hlsl), and the scene's ambient
        /// light with a side to it: every surface reads that, the sails and the sea read no lights but the sun.</summary>
        internal void ShowLight()
        {
            var cam = Camera.main;
            int n = 0;
            var low = Vector4.zero;
            SunColors(out Color byIt, out Color farOff);
            if (show && light > 0f && cam != null)
            {
                Vector3 eye = cam.transform.position;
                var sh = RenderSettings.ambientProbe;
                foreach (var f in flashes)
                {
                    if (!f.active) continue;
                    float now = f.Light(Time.time, soft, out _) * light;
                    if (now < 0.002f) continue;
                    at[n] = new Vector4(f.at.x, f.at.y, f.at.z, now * cloudLight);
                    low[n] = f.sea ? 0f : f.at.y;
                    n++;
                    // From the middle of its channel
                    Vector3 to = new Vector3(f.at.x, f.sea ? f.at.y * 0.5f : f.at.y, f.at.z) - eye;
                    float r = to.magnitude, power = now * sceneLight * (f.sea ? 1f : 0.6f) * Mathf.Exp(-r / 4000f);
                    if (power < 0.002f) continue;
                    // As FlashColor (LightningLight.hlsl)
                    Color c = Color.Lerp(byIt, farOff, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1500f, 9000f, r)));
                    sh.AddAmbientLight(c * (power * 0.4f));
                    sh.AddDirectionalLight(to / Mathf.Max(r, 1f), c, power * 0.6f);
                    if (!ambientOn) { ambientOwn = RenderSettings.ambientProbe; ambientOn = true; }
                }
                if (ambientOn) RenderSettings.ambientProbe = ambientLit = sh;
            }
            Shader.SetGlobalVector(InfoId, new Vector4(n, streak, 0f, 0f));
            if (n == 0) return;
            Shader.SetGlobalVectorArray(AtId, at);
            Shader.SetGlobalVector(LowId, low);
            Shader.SetGlobalVector(NearId, byIt);
            Shader.SetGlobalVector(FarOffId, farOff);
        }

        /// <summary>Its colour right by it and far off: nearly white by day, violet and yellow as the sun sinks (2026-12-10,
        /// the user).</summary>
        static void SunColors(out Color byIt, out Color farOff)
        {
            float sun = WeatherSystem.Instance != null ? WeatherSystem.Instance.Snapshot.sunElevation : 0f;
            float low = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(45f, 6f, sun));
            byIt = Color.Lerp(new Color(0.92f, 0.93f, 1f), new Color(0.62f, 0.42f, 1f), low);
            farOff = Color.Lerp(new Color(1f, 0.97f, 0.9f), new Color(1f, 0.78f, 0.42f), low);
        }

        /// <summary>The ambient as it was — unless the sky has been baked anew since.</summary>
        void AmbientBack()
        {
            if (!ambientOn) return;
            ambientOn = false;
            if (RenderSettings.ambientProbe == ambientLit) RenderSettings.ambientProbe = ambientOwn;
        }

        static readonly int AtId = Shader.PropertyToID("_FlashAt"), LowId = Shader.PropertyToID("_FlashLow"), NearId = Shader.PropertyToID("_FlashNear"), FarOffId = Shader.PropertyToID("_FlashFar"),
            InfoId = Shader.PropertyToID("_FlashInfo");

        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (!show || cam != Camera.main) return;
            pass.Clear();
            foreach (var f in flashes)
                if (f.active)
                    pass.Add(f.mesh, f.Light(Time.time, soft, out float branches) * brightness, branches,
                             Vector2.Distance(new Vector2(f.at.x, f.at.z), new Vector2(cam.transform.position.x, cam.transform.position.z)), width);
            if (pass.Count == 0) return;
            var camData = cam.GetUniversalAdditionalCameraData();
            if (camData == null || camData.scriptableRenderer == null) return;
            // Bolts stand far past the far plane: drawn pulled in to just before it
            material.SetFloat(FarId, cam.farClipPlane * 0.95f);
            camData.scriptableRenderer.EnqueuePass(pass);
        }

        static readonly int FarId = Shader.PropertyToID("_BoltFar");
    }

    /// <summary>After every LateUpdate: the lightning's light onto the frame.</summary>
    [DefaultExecutionOrder(10000)]
    sealed class LightningLate : MonoBehaviour
    {
        void LateUpdate()
        {
            if (Lightning.Instance != null) Lightning.Instance.ShowLight();
        }
    }
}
