using SailingGame.Wind;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Long masthead pennants that stream out with the wind, so the wind's direction and strength can be read off the
    /// masts (MECHANICS.md -> M18). Added by <see cref="ShipMasts"/> to every ship at start; no scene rebuild needed.
    /// One ribbon on the truck of each mast (the tallest mast gets the long one), built and moved on the CPU:
    ///  - it points downwind (WindSystem, gusts and puffs included) and droops more the lighter the wind;
    ///  - waves run along it from the mast to the tip, faster and tighter the harder it blows, bigger toward the tip;
    ///  - each point follows its target with a lag that grows toward the tip, so the tail trails behind when the ship
    ///    rolls or turns (not from her way: the points are carried with the truck), then the segment lengths are put
    ///    back (the cloth doesn't stretch).
    /// It hangs on the topmost piece of the mast (<see cref="ShipMasts.PivotAt"/>: the topgallant or topmast part, else the
    /// mast), so it goes down with a shot-away part or mast and comes back up with it (MECHANICS.md M2.10); it is hidden
    /// only while the mast lies over the side (the truck is in the water).
    /// The design is drawn at random for every pennant from her nation's textures (<see cref="ShipTeam.nation"/>:
    /// Resources/Pennants/&lt;Nation&gt;; no nation or none drawn yet: Resources/Pennants/Other).
    /// </summary>
    public class ShipPennants : MonoBehaviour
    {
        [Header("Which masts")]
        [Tooltip("A pennant on every mast; off = only on the tallest")]
        public bool everyMast = true;

        [Header("Size")]
        [Tooltip("Length of the pennant on the tallest mast, m")]
        public float mainLength = 16f;
        [Tooltip("Length on the other masts, m")]
        public float otherLength = 10f;
        [Tooltip("Width at the mast, m (the other masts: in proportion to the length)")]
        public float hoistWidth = 1.0f;
        [Tooltip("Width at the tip, share of the width at the mast")]
        [Range(0.05f, 1f)] public float tipWidth = 0.4f;
        [Tooltip("The design's emblem at the hoist (a cross, lilies) takes this share of the texture's width")]
        [Range(0f, 0.5f)] public float designHoist = 0.27f;
        [Tooltip("... and is laid on this length of the pennant, in widths at the mast (≈ square)")]
        public float hoistSquare = 1.3f;
        [Tooltip("Segments along the ribbon")]
        [Range(8, 48)] public int segments = 28;

        [Header("Wind")]
        [Tooltip("How much it hangs down: the droop at the mast is atan(droop / wind²) — 7 m/s ≈ 12°, 4 m/s ≈ 33°, 1.5 m/s ≈ 78°")]
        public float droop = 10.4f;
        [Tooltip("Share of the ship's own speed added as a head wind (0 = shows the true wind, as the game's sailing uses it)")]
        [Range(0f, 1f)] public float apparentWind = 0f;
        [Tooltip("Waves run along it at this share of the wind speed")]
        [Range(0.1f, 1.5f)] public float waveSpeed = 0.6f;
        [Tooltip("Length of a wave, m")]
        public float waveLength = 5f;
        [Tooltip("Sideways swing at the tip, share of the length (at 7 m/s; smaller in a stronger wind, it is pulled tight)")]
        [Range(0f, 0.2f)] public float swing = 0.045f;
        [Tooltip("How fast the points follow, 1/s at the mast .. at the tip")]
        public Vector2 follow = new Vector2(30f, 5f);
        [Tooltip("Pennants further from the camera than this are not moved (they keep their last shape), m")]
        public float updateDistance = 900f;

        const string TexturesPath = "Pennants/";
        const string NoNationFolder = "Other";
        const string ShaderName = "SailingGame/Pennant";

        class Pennant
        {
            public Transform root;        // on the truck (child of the topmost part of the mast)
            public Vector3 truck;         // the truck in the mast pivot's space
            public ShipMasts.Mast mast;
            public int mastIndex;
            public Mesh mesh;
            public Renderer renderer;
            public float length, width;
            public float seed;
            public Vector3[] pos, prev;   // world, centre line
            public Vector3 lastDir, lastRoot;
            public bool started;
        }

        Pennant[] pennants = System.Array.Empty<Pennant>();
        ShipMasts masts;
        Rigidbody rb;
        Shader shader;
        // One material per design, shared by all pennants that drew it
        static readonly System.Collections.Generic.Dictionary<Texture2D, Material> designMaterials = new System.Collections.Generic.Dictionary<Texture2D, Material>();
        Vector3[] verts;
        Vector3[] normals;
        Texture2D[] designs;
        // Designs of each nation's folder, loaded once
        static readonly System.Collections.Generic.Dictionary<string, Texture2D[]> designsByFolder = new System.Collections.Generic.Dictionary<string, Texture2D[]>();

        void Start()
        {
            masts = GetComponent<ShipMasts>();
            rb = GetComponent<Rigidbody>();
            if (masts == null || masts.Count == 0) { enabled = false; return; }

            shader = Shader.Find(ShaderName);
            if (shader == null) { Debug.LogWarning($"Pennants: shader '{ShaderName}' not found."); enabled = false; return; }
            var team = GetComponent<ShipTeam>();
            Nation nation = team != null ? team.nation : Nation.None;
            designs = Designs(nation == Nation.None ? NoNationFolder : nation.ToString());
            if (designs.Length == 0) designs = Designs(NoNationFolder);   // a nation with no designs yet

            int tallest = 0;
            for (int i = 1; i < masts.masts.Length; i++)
                if (masts.masts[i].length > masts.masts[tallest].length) tallest = i;

            var list = new System.Collections.Generic.List<Pennant>();
            for (int i = 0; i < masts.masts.Length; i++)
            {
                var m = masts.masts[i];
                if (m.pivot == null || (!everyMast && i != tallest)) continue;
                float len = i == tallest ? mainLength : otherLength;
                list.Add(Make(m, i, len, hoistWidth * Mathf.Sqrt(len / mainLength)));
            }
            pennants = list.ToArray();
            var sb = new System.Text.StringBuilder($"[Pennants] {name} ({nation}): {pennants.Length} pennant(s)");
            foreach (var p in pennants)
                sb.Append($"; {p.mast.name} {p.renderer.sharedMaterial.name} truck {transform.InverseTransformPoint(p.root.position).y:F1} m up (mast top {p.mast.length:F1} m above the cut), {p.length:F0} m");
            Debug.Log(sb.ToString());
            verts = new Vector3[(segments + 1) * 2];
            normals = new Vector3[verts.Length];
        }

        Pennant Make(ShipMasts.Mast m, int index, float length, float width)
        {
            var go = new GameObject("Pennant");
            // On the piece of the mast the truck is on (the topgallant part, if cut): it falls and rises with that piece
            Vector3 truck = TruckOf(m);
            Transform carrier = masts.PivotAt(index, truck.y);
            go.transform.SetParent(carrier != null ? carrier : m.pivot, false);
            go.transform.SetPositionAndRotation(m.pivot.TransformPoint(truck), m.pivot.rotation);
            var p = new Pennant
            {
                root = go.transform, truck = truck, mast = m, mastIndex = index, length = length, width = width,
                seed = (StableHash(name) & 1023) * 0.37f + index * 2.1f,
                pos = new Vector3[segments + 1], prev = new Vector3[segments + 1],
            };
            p.mesh = new Mesh { name = "Pennant" };
            p.mesh.MarkDynamic();
            int n = segments + 1;
            var uv = new Vector4[n * 2];
            // x: along 0..1 (the swallow tail is cut from it), y: across, z: along the texture — its emblem part is
            // laid on the first stretch (about a square), the rest of the texture on the rest of the pennant
            float h = Mathf.Clamp(width * hoistSquare / length, 0.02f, 0.5f);
            var tris = new int[segments * 6];
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)segments;
                float u = s < h ? s / h * designHoist : designHoist + (s - h) / (1f - h) * (1f - designHoist);
                uv[i * 2] = new Vector4(s, 0f, u, 0f);
                uv[i * 2 + 1] = new Vector4(s, 1f, u, 0f);
            }
            for (int i = 0; i < segments; i++)
            {
                int a = i * 2, t = i * 6;
                tris[t] = a; tris[t + 1] = a + 1; tris[t + 2] = a + 2;
                tris[t + 3] = a + 2; tris[t + 4] = a + 1; tris[t + 5] = a + 3;
            }
            p.mesh.vertices = new Vector3[n * 2];
            p.mesh.SetUVs(0, uv);
            p.mesh.triangles = tris;
            // Big enough for any way it can blow, so the bounds never have to be recalculated
            p.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (length * 2.2f + 2f));
            go.AddComponent<MeshFilter>().sharedMesh = p.mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = RandomDesign();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            p.renderer = mr;
            return p;
        }

        /// <summary>
        /// The top of the mast in the pivot's space: the highest point of everything standing on it (lower mast, topmast,
        /// topgallant, the flagstaff) near its axis — the yards, sails and flags reach out sideways and don't count.
        /// The lower mast alone (Victory / Trinidad: "Wreck") is not enough: the topmasts are separate pieces.
        /// </summary>
        static Vector3 TruckOf(ShipMasts.Mast m)
        {
            Transform pv = m.pivot;
            Vector3 fallback = Vector3.up * m.length;
            const float AxisRadius = 1.6f;   // a topmast stands a little forward of the lower mast (the cap)
            float top = float.MinValue;
            var tops = new System.Collections.Generic.List<Vector3>();
            var filters = pv.GetComponentsInChildren<MeshFilter>();
            var pts = new System.Collections.Generic.List<Vector3>();
            foreach (var mf in filters)
            {
                string n = mf.name;
                if (n.Contains("Sail") || n.Contains("Pennant") || n.Contains("Rope") || n.Contains("Shroud") || n.Contains("Stay") || n.Contains("_LOD")) continue;
                var mesh = mf.sharedMesh;
                if (mesh == null) continue;
                if (!mesh.isReadable)
                {
                    // Can't read the vertices (imported without Read/Write): the top middle of its box will do
                    var r = mf.GetComponent<Renderer>();
                    if (r == null) continue;
                    var b = r.bounds;
                    Vector3 q = pv.InverseTransformPoint(new Vector3(b.center.x, b.max.y, b.center.z));
                    if (q.x * q.x + q.z * q.z > AxisRadius * AxisRadius) continue;
                    pts.Add(q);
                    if (q.y > top) top = q.y;
                    continue;
                }
                var v = mesh.vertices;
                var toPivot = pv.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                for (int i = 0; i < v.Length; i++)
                {
                    Vector3 p = toPivot.MultiplyPoint3x4(v[i]);
                    if (p.x * p.x + p.z * p.z > AxisRadius * AxisRadius) continue;
                    pts.Add(p);
                    if (p.y > top) top = p.y;
                }
            }
            if (pts.Count == 0) return fallback;
            // The truck: the points within 0.3 m of the very top, their middle
            Vector3 sum = Vector3.zero; int c = 0;
            foreach (var p in pts) if (p.y > top - 0.3f) { sum += p; c++; }
            Vector3 t = sum / Mathf.Max(c, 1);
            t.y = top - 0.15f;
            return t;
        }

        static int StableHash(string s)
        {
            unchecked
            {
                int h = 23;
                foreach (char ch in s) h = h * 31 + ch;
                return h;
            }
        }

        void LateUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Pennants");
            var wind = WindSystem.Instance;
            var cam = UnityEngine.Camera.main;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            float t = Time.time;
            for (int k = 0; k < pennants.Length; k++)
            {
                var p = pennants[k];
                if (p.root == null) continue;
                // Falls with the mast; hidden once it lies over the side, shown again as it is hauled up
                bool down = masts.IsLying(p.mastIndex);
                if (p.renderer.enabled == down) { p.renderer.enabled = !down; p.started = false; }
                if (down) continue;
                if (p.started && !p.renderer.isVisible) continue;
                if (p.started && cam != null && (cam.transform.position - p.root.position).sqrMagnitude > updateDistance * updateDistance) continue;
                Simulate(p, wind, dt, t);
                Write(p);
            }
        }

        void Simulate(Pennant p, WindSystem wind, float dt, float t)
        {
            int n = segments + 1;
            float seg = p.length / segments;
            Vector3 root = p.root.position;

            // The wind it feels: the true wind (with the puffs flying over the sea), plus a share of the head wind
            Vector3 w = wind != null ? wind.Velocity * wind.GustAt(root) : Vector3.zero;
            if (rb != null && apparentWind > 0f) w -= rb.linearVelocity * apparentWind;
            w.y = 0f;
            float v = w.magnitude;
            Vector3 d = v > 0.05f ? w / v : (p.started ? p.lastDir : transform.forward);
            p.lastDir = d;
            Vector3 side = Vector3.Cross(Vector3.up, d).normalized;

            // Droop: hangs straight down in a calm, streams out flat in a gale; the tail hangs a little more
            float droop0 = Mathf.Atan(droop / Mathf.Max(v * v, 0.01f));
            // Waves: run from the mast to the tip; the stronger the wind, the faster and the tighter the cloth
            float c = Mathf.Max(waveSpeed * v, 0.3f);
            float k = 2f * Mathf.PI / Mathf.Max(waveLength, 0.5f);
            float omega = k * c;
            float amp = swing * p.length * Mathf.Lerp(1.25f, 0.7f, Mathf.InverseLerp(3f, 15f, v));
            float calm = Mathf.InverseLerp(0.5f, 3f, v);   // in a calm it just hangs and stirs

            // The ship's own way doesn't drag the tail (only her turning and rolling does): carry the points with the truck
            if (p.started)
            {
                Vector3 moved = root - p.lastRoot;
                for (int i = 0; i < n; i++) p.pos[i] += moved;
            }
            p.lastRoot = root;

            Vector3 target = root;
            float rate0 = follow.x, rate1 = follow.y;
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)segments;
                if (i > 0)
                {
                    float a = Mathf.Min(droop0 * (0.6f + 0.8f * s), 1.5f);
                    target += (d * Mathf.Cos(a) - Vector3.up * Mathf.Sin(a)) * seg;
                }
                float x = s * p.length;
                float phase = k * x - omega * t + p.seed;
                float env = Mathf.Pow(s, 1.25f) * calm;
                Vector3 goal = target
                             + side * (amp * env * (Mathf.Sin(phase) + 0.3f * Mathf.Sin(phase * 2.3f + 1.3f)))
                             + Vector3.up * (amp * 0.45f * env * Mathf.Sin(phase * 0.7f + 2.1f + p.seed));
                if (!p.started) { p.pos[i] = goal; continue; }
                float rate = Mathf.Lerp(rate0, rate1, s);
                p.pos[i] = Vector3.Lerp(p.pos[i], goal, 1f - Mathf.Exp(-rate * dt));
            }
            // The cloth doesn't stretch: walk from the mast, every segment back to its length
            p.pos[0] = root;
            for (int i = 1; i < n; i++)
            {
                Vector3 e = p.pos[i] - p.pos[i - 1];
                float l = e.magnitude;
                p.pos[i] = p.pos[i - 1] + (l > 1e-5f ? e / l : d) * seg;
            }
            p.started = true;
        }

        void Write(Pennant p)
        {
            int n = segments + 1;
            var toLocal = p.root.worldToLocalMatrix;
            Vector3 prevW = Vector3.up;
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)segments;
                Vector3 tangent = i < n - 1 ? p.pos[i + 1] - p.pos[i] : p.pos[i] - p.pos[i - 1];
                tangent.Normalize();
                // Across the ribbon: as near to up as the line along it allows (a hanging pennant: toward the wind),
                // keeping the same side as the previous point
                Vector3 across = Vector3.up - tangent * Vector3.Dot(Vector3.up, tangent);
                if (across.sqrMagnitude < 1e-4f) across = prevW - tangent * Vector3.Dot(prevW, tangent);
                across.Normalize();
                if (Vector3.Dot(across, prevW) < 0f) across = -across;
                prevW = across;
                Vector3 normal = Vector3.Cross(tangent, across);
                float half = p.width * Mathf.Lerp(1f, tipWidth, s) * 0.5f;
                // The hoist is lashed to the mast from the truck down: the middle line runs half the hoist below it
                Vector3 c = p.pos[i] - across * (p.width * 0.5f);
                verts[i * 2] = toLocal.MultiplyPoint3x4(c - across * half);
                verts[i * 2 + 1] = toLocal.MultiplyPoint3x4(c + across * half);
                Vector3 nl = toLocal.MultiplyVector(normal);
                normals[i * 2] = nl;
                normals[i * 2 + 1] = nl;
            }
            p.mesh.vertices = verts;
            p.mesh.normals = normals;
        }

        /// <summary>The truck of mast i in the mast pivot's space (where its pennant flies from, all parts standing).</summary>
        public bool Truck(int mast, out Vector3 local)
        {
            foreach (var p in pennants)
                if (p.mastIndex == mast) { local = p.truck; return true; }
            local = default;
            return false;
        }

        static Texture2D[] Designs(string folder)
        {
            if (!designsByFolder.TryGetValue(folder, out var list))
                designsByFolder[folder] = list = Resources.LoadAll<Texture2D>(TexturesPath + folder);
            return list;
        }

        /// <summary>Each pennant its own design, drawn at random every time a ship is set up (any mast, any ship).</summary>
        Material RandomDesign()
        {
            Texture2D tex = designs.Length > 0 ? designs[Random.Range(0, designs.Length)] : Texture2D.whiteTexture;
            if (designMaterials.TryGetValue(tex, out var mat) && mat != null) return mat;
            tex.wrapMode = TextureWrapMode.Clamp;
            mat = new Material(shader) { name = tex.name };
            mat.SetTexture("_BaseMap", tex);
            designMaterials[tex] = mat;
            return mat;
        }

        void OnDestroy()
        {
            foreach (var p in pennants) if (p.mesh != null) Destroy(p.mesh);
        }
    }
}
