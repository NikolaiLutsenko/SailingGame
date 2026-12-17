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
    /// The ensign (MECHANICS.md -> M18.1) is one more cloth of the same kind: a big rectangular flag at the peak of the
    /// mizzen gaff (the spanker's peak, <see cref="ShipSails"/>), a grid of a few rows across so the whole field ripples;
    /// it goes with the mizzen (hidden while it lies over the side). Designs: Resources/Ensigns/&lt;Nation&gt; or Other.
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

        [Header("Ensign (at the mizzen gaff's peak)")]
        [Tooltip("A big flag at the peak of the mizzen gaff")]
        public bool ensign = true;
        [Tooltip("Its length (the fly), share of the hull's length")]
        // 2026-12-17: 0.11 -> 0.17 -> 0.23, the user: bigger, and bigger still
        public float ensignLength = 0.23f;
        [Tooltip("Its height (the hoist), share of its length")]
        [Range(0.3f, 1f)] public float ensignHoist = 0.667f;
        [Tooltip("Segments along the flag and rows across it")]
        public Vector2Int ensignGrid = new Vector2Int(16, 6);
        [Tooltip("Ripples across the field (out of its plane), share of the hoist at the fly")]
        [Range(0f, 0.2f)] public float ensignRipple = 0.07f;

        /// <summary>The ensign never points nearer the bow than this, degrees (clear of the spanker and the mizzen's sails).</summary>
        // 2026-12-17: 50 -> 60, the user: it still went into the sails a little
        const float EnsignClearAngle = 60f;
        /// <summary>...and no point of it gets nearer the middle line, forward of the peak, than this angle, degrees.</summary>
        const float EnsignWedgeAngle = 45f;
        /// <summary>The cloth takes a change of the wind over about this long, s (its mass).</summary>
        const float WindLag = 0.6f;
        /// <summary>The ensign goes over to the other side of the sails in this long, s (a wind dead astern changing sides).</summary>
        const float SideSwap = 1.2f;

        const string TexturesPath = "Pennants/";
        const string EnsignsPath = "Ensigns/";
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
            public int segs, rows;        // segments along, rows across (a pennant: 1)
            public bool isEnsign;
            public float taper;           // width at the tip, share of the width at the hoist
            public float k, calm;         // this frame's waves (Simulate), for the ripples across the ensign
            public float ph1, ph2, ph3, ph4;   // the waves' phases, summed frame by frame (radians)
            public Vector3 wind;          // the wind it feels, smoothed (WindLag)
            public float side;            // ensign: which side of the sails it streams on with the wind astern (+1 starboard)
            public float sideNow;         // ...on its way there (-1..1)
            public Vector3[] pos, prev;   // world, centre line
            public Vector3[] verts, normals;
            public Vector3 lastDir, lastRoot;
            public bool started;
        }

        Pennant[] pennants = System.Array.Empty<Pennant>();
        ShipMasts masts;
        Rigidbody rb;
        Shader shader;
        // One material per design, shared by all pennants (and ensigns) that drew it
        static readonly System.Collections.Generic.Dictionary<Texture2D, Material> designMaterials = new System.Collections.Generic.Dictionary<Texture2D, Material>();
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
            Pennant flag = ensign ? MakeEnsign(nation) : null;
            if (flag != null) list.Add(flag);
            pennants = list.ToArray();
            var sb = new System.Text.StringBuilder($"[Pennants] {name} ({nation}): {pennants.Length - (flag != null ? 1 : 0)} pennant(s)");
            foreach (var p in pennants)
            {
                if (p.isEnsign) continue;
                sb.Append($"; {p.mast.name} {p.renderer.sharedMaterial.name} truck {transform.InverseTransformPoint(p.root.position).y:F1} m up (mast top {p.mast.length:F1} m above the cut), {p.length:F0} m");
            }
            if (flag != null)
            {
                Vector3 at = transform.InverseTransformPoint(flag.root.position);
                sb.Append($"; ensign {flag.renderer.sharedMaterial.name} at the gaff peak of {flag.mast.name} ({at.y:F1} m up, {at.z:F1} m along), {flag.length:F1} x {flag.width:F1} m");
            }
            Debug.Log(sb.ToString());
        }

        Pennant Make(ShipMasts.Mast m, int index, float length, float width)
        {
            // On the piece of the mast the truck is on (the topgallant part, if cut): it falls and rises with that piece
            Vector3 truck = TruckOf(m);
            Transform carrier = masts.PivotAt(index, truck.y);
            var p = new Pennant
            {
                truck = truck, mast = m, mastIndex = index, length = length, width = width,
                seed = (StableHash(name) & 1023) * 0.37f + index * 2.1f,
                segs = segments, rows = 1, taper = tipWidth,
            };
            Build(p, "Pennant", carrier != null ? carrier : m.pivot, m.pivot.TransformPoint(truck), m.pivot.rotation, RandomDesign());
            return p;
        }

        /// <summary>
        /// The ensign at the peak of the mizzen gaff (the spanker's peak): on the lower mizzen, which the gaff belongs to.
        /// No gaff sail: no ensign (a warning).
        /// </summary>
        Pennant MakeEnsign(Nation nation)
        {
            var sails = GetComponent<ShipSails>();
            ShipSails.Sail gaff = null;
            if (sails != null)
                foreach (var s in sails.sails)
                    if (s.kind == ShipSails.SailKind.Gaff) { gaff = s; break; }
            if (gaff == null) { Debug.LogWarning($"[Pennants] {name}: no gaff sail, no ensign."); return null; }
            Transform space = gaff.frame != null ? gaff.frame : transform;
            Vector3 peak = space.TransformPoint(gaff.p2);
            float throatZ = transform.InverseTransformPoint(space.TransformPoint(gaff.p1)).z;
            // Its mast: the one nearest the throat along the ship (as ShipMasts gives the spanker its mast)
            int best = -1;
            float bestD = float.MaxValue;
            for (int i = 0; i < masts.masts.Length; i++)
            {
                if (masts.masts[i].pivot == null) continue;
                float d = Mathf.Abs(transform.InverseTransformPoint(masts.masts[i].pivot.position).z - throatZ);
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best < 0) return null;
            var m = masts.masts[best];
            var hull = GetComponent<ShipHull>();
            float shipLength = hull != null && hull.Length > 1f ? hull.Length : 50f;
            float length = shipLength * ensignLength;
            var p = new Pennant
            {
                truck = m.pivot.InverseTransformPoint(peak), mast = m, mastIndex = best, isEnsign = true,
                length = length, width = length * ensignHoist,
                seed = (StableHash(name) & 1023) * 0.37f + 17.3f,
                segs = Mathf.Max(4, ensignGrid.x), rows = Mathf.Max(1, ensignGrid.y), taper = 1f,
            };
            Build(p, "Ensign", m.pivot, peak, m.pivot.rotation, EnsignDesign(nation));
            return p;
        }

        void Build(Pennant p, string objName, Transform parent, Vector3 at, Quaternion rot, Material mat)
        {
            var go = new GameObject(objName);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(at, rot);
            p.root = go.transform;
            int n = p.segs + 1, r = p.rows + 1;
            p.pos = new Vector3[n];
            p.prev = new Vector3[n];
            p.verts = new Vector3[n * r];
            p.normals = new Vector3[n * r];
            p.mesh = new Mesh { name = objName };
            p.mesh.MarkDynamic();
            var uv = new Vector4[n * r];
            // x: along 0..1 (the swallow tail is cut from it), y: across, z: along the texture. A pennant: its emblem part
            // is laid on the first stretch (about a square), the rest of the texture on the rest; an ensign: as it is
            float h = Mathf.Clamp(p.width * hoistSquare / p.length, 0.02f, 0.5f);
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)p.segs;
                float u = p.isEnsign ? s : s < h ? s / h * designHoist : designHoist + (s - h) / (1f - h) * (1f - designHoist);
                for (int j = 0; j < r; j++) uv[i * r + j] = new Vector4(s, j / (float)p.rows, u, 0f);
            }
            var tris = new int[p.segs * p.rows * 6];
            int t = 0;
            for (int i = 0; i < p.segs; i++)
                for (int j = 0; j < p.rows; j++)
                {
                    int a = i * r + j, b = a + 1, c = a + r, d = c + 1;
                    tris[t++] = a; tris[t++] = b; tris[t++] = c;
                    tris[t++] = c; tris[t++] = b; tris[t++] = d;
                }
            p.mesh.vertices = p.verts;
            p.mesh.SetUVs(0, uv);
            p.mesh.triangles = tris;
            // Big enough for any way it can blow, so the bounds never have to be recalculated
            p.mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (p.length * 2.2f + p.width + 2f));
            go.AddComponent<MeshFilter>().sharedMesh = p.mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            p.renderer = mr;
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
                if (n.Contains("Sail") || n.Contains("Pennant") || n.Contains("Ensign") || n.Contains("Rope") || n.Contains("Shroud") || n.Contains("Stay") || n.Contains("_LOD")) continue;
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
                Write(p, t);
            }
        }

        void Simulate(Pennant p, WindSystem wind, float dt, float t)
        {
            int n = p.segs + 1;
            float seg = p.length / p.segs;
            Vector3 root = p.root.position;

            // The wind it feels: the true wind (with the puffs flying over the sea), plus a share of the head wind
            Vector3 w = wind != null ? wind.Velocity * wind.GustAt(root) : Vector3.zero;
            if (rb != null && apparentWind > 0f) w -= rb.linearVelocity * apparentWind;
            w.y = 0f;
            // The cloth has mass: it takes a puff or a turn of the wind over about WindLag s, not in one frame
            // (2026-12-17, the user: it jerked now and then)
            p.wind = p.started ? Vector3.Lerp(p.wind, w, 1f - Mathf.Exp(-dt / WindLag)) : w;
            w = p.wind;
            float v = w.magnitude;
            Vector3 d = v > 0.05f ? w / v : (p.started ? p.lastDir : transform.forward);
            if (p.isEnsign) d = ClearOfSails(p, d, dt);
            p.lastDir = d;
            Vector3 side = Vector3.Cross(Vector3.up, d).normalized;

            // Droop: hangs straight down in a calm, streams out flat in a gale; the tail hangs a little more
            float droop0 = Mathf.Atan(droop / Mathf.Max(v * v, 0.01f));
            // Waves: run from the mast to the tip; the stronger the wind, the faster and the tighter the cloth
            float c = Mathf.Max(waveSpeed * v, 0.3f);
            float k = 2f * Mathf.PI / Mathf.Max(waveLength, 0.5f);
            float omega = k * c;
            // The phases are summed frame by frame, as the sails' (ShipSails.AdvanceRipples): speed × absolute time
            // jumped the waves at every change of the wind, the more the longer the game ran (the jerks the user saw)
            const float TwoPi = 2f * Mathf.PI;
            p.ph1 = Mathf.Repeat(p.ph1 + omega * dt, TwoPi);
            p.ph2 = Mathf.Repeat(p.ph2 + 2.3f * omega * dt, TwoPi);
            p.ph3 = Mathf.Repeat(p.ph3 + 0.7f * omega * dt, TwoPi);
            p.ph4 = Mathf.Repeat(p.ph4 + 1.3f * omega * dt, TwoPi);
            float amp = swing * p.length * Mathf.Lerp(1.25f, 0.7f, Mathf.InverseLerp(3f, 15f, v));
            float calm = Mathf.InverseLerp(0.5f, 3f, v);   // in a calm it just hangs and stirs
            p.k = k; p.calm = calm;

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
                float s = i / (float)p.segs;
                if (i > 0)
                {
                    float a = Mathf.Min(droop0 * (0.6f + 0.8f * s), 1.5f);
                    target += (d * Mathf.Cos(a) - Vector3.up * Mathf.Sin(a)) * seg;
                }
                float x = s * p.length;
                float kx = k * x;
                float env = Mathf.Pow(s, 1.25f) * calm;
                Vector3 goal = target
                             + side * (amp * env * (Mathf.Sin(kx - p.ph1 + p.seed) + 0.3f * Mathf.Sin(2.3f * kx - p.ph2 + 2.3f * p.seed + 1.3f)))
                             + Vector3.up * (amp * 0.45f * env * Mathf.Sin(0.7f * kx - p.ph3 + 1.7f * p.seed + 2.1f));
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
                if (p.isEnsign) p.pos[i] = OutOfWedge(p, root, p.pos[i]);
            }
            p.started = true;
        }

        /// <summary>
        /// Forward of the peak the ensign keeps out of a wedge round the ship's middle line (the spanker, the mizzen's
        /// sails): a point there is pushed out sideways to the ensign's side. Catches what the lag and the waves carry
        /// in, the direction alone (ClearOfSails) did not (the user: it still went into the sails a little).
        /// </summary>
        Vector3 OutOfWedge(Pennant p, Vector3 root, Vector3 point)
        {
            Vector3 l = transform.InverseTransformDirection(point - root);
            if (l.z <= 0f) return point;
            float need = l.z * Mathf.Tan(EnsignWedgeAngle * Mathf.Deg2Rad);
            need *= Mathf.Abs(p.sideNow);   // swinging across: the wedge lets it through
            if (l.x * Mathf.Sign(p.sideNow) >= need) return point;
            l.x = need * Mathf.Sign(p.sideNow);
            return root + transform.TransformDirection(l);
        }

        /// <summary>
        /// The ensign flies from the gaff's peak, and forward of it, in the ship's middle line, are the spanker and the mizzen's
        /// sails: with the wind from astern it would blow into them. So it never points nearer the bow than
        /// <see cref="EnsignClearAngle"/>: it streams out beside the sails, on the side the wind leans to (held until the wind
        /// clearly leans the other way, so a wind dead astern doesn't flip it from side to side).
        /// </summary>
        Vector3 ClearOfSails(Pennant p, Vector3 d, float dt)
        {
            Vector3 l = transform.InverseTransformDirection(d);
            l.y = 0f;
            if (l.sqrMagnitude < 1e-6f) return d;
            l.Normalize();
            if (l.x > 0.15f) p.side = 1f;
            else if (l.x < -0.15f) p.side = -1f;
            else if (p.side == 0f) p.side = (StableHash(name) & 1) == 0 ? 1f : -1f;
            // Over to the other side not at once but in about SideSwap s (it swings across, no jump)
            p.sideNow = p.started ? Mathf.MoveTowards(p.sideNow, p.side, dt / SideSwap) : p.side;
            float minAngle = EnsignClearAngle * Mathf.Deg2Rad;
            if (l.z <= Mathf.Cos(minAngle)) return d;
            Vector3 clamped = new Vector3(Mathf.Sin(minAngle) * p.sideNow, 0f, Mathf.Cos(minAngle)).normalized;
            Vector3 world = transform.TransformDirection(clamped);
            world.y = 0f;
            return world.normalized;
        }

        void Write(Pennant p, float time)
        {
            int n = p.segs + 1, r = p.rows + 1;
            var verts = p.verts;
            var normals = p.normals;
            var toLocal = p.root.worldToLocalMatrix;
            Vector3 prevW = Vector3.up;
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)p.segs;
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
                float half = p.width * Mathf.Lerp(1f, p.taper, s) * 0.5f;
                // The hoist is lashed to the mast (the ensign: to its halyard) from the truck down: the middle line runs
                // half the hoist below it
                Vector3 c = p.pos[i] - across * (p.width * 0.5f);
                Vector3 nl = toLocal.MultiplyVector(normal);
                // An ensign's field ripples out of its plane too: slanting waves running to the fly, none at the hoist
                float rip = p.isEnsign ? ensignRipple * p.width * s * p.calm : 0f;
                float x = s * p.length;
                for (int j = 0; j < r; j++)
                {
                    float f = j / (float)p.rows;
                    Vector3 q = c + across * ((f * 2f - 1f) * half);
                    if (rip > 0f) q += normal * (rip * Mathf.Sin(p.k * 1.3f * x - p.ph4 + f * 2.6f + p.seed));
                    verts[i * r + j] = toLocal.MultiplyPoint3x4(q);
                    normals[i * r + j] = nl;
                }
            }
            p.mesh.vertices = verts;
            if (p.isEnsign) p.mesh.RecalculateNormals();
            else p.mesh.normals = normals;
        }

        /// <summary>The truck of mast i in the mast pivot's space (where its pennant flies from, all parts standing).</summary>
        public bool Truck(int mast, out Vector3 local)
        {
            foreach (var p in pennants)
                if (p.mastIndex == mast && !p.isEnsign) { local = p.truck; return true; }
            local = default;
            return false;
        }

        static Texture2D[] Designs(string folder, string path = TexturesPath)
        {
            string key = path + folder;
            if (!designsByFolder.TryGetValue(key, out var list))
                designsByFolder[key] = list = Resources.LoadAll<Texture2D>(key);
            return list;
        }

        /// <summary>Each pennant its own design, drawn at random every time a ship is set up (any mast, any ship).</summary>
        Material RandomDesign() => DesignMaterial(designs.Length > 0 ? designs[Random.Range(0, designs.Length)] : Texture2D.whiteTexture, false);

        /// <summary>Her nation's ensign (Resources/Ensigns/&lt;Nation&gt;; none drawn yet: Other), at random if there are several.</summary>
        Material EnsignDesign(Nation nation)
        {
            var list = Designs(nation == Nation.None ? NoNationFolder : nation.ToString(), EnsignsPath);
            if (list.Length == 0) list = Designs(NoNationFolder, EnsignsPath);
            return DesignMaterial(list.Length > 0 ? list[Random.Range(0, list.Length)] : Texture2D.whiteTexture, true);
        }

        Material DesignMaterial(Texture2D tex, bool flag)
        {
            if (designMaterials.TryGetValue(tex, out var mat) && mat != null) return mat;
            tex.wrapMode = TextureWrapMode.Clamp;
            mat = new Material(shader) { name = tex.name };
            mat.SetTexture("_BaseMap", tex);
            if (flag) mat.SetFloat("_Fork", 0f);   // a rectangle: no swallow tail
            designMaterials[tex] = mat;
            return mat;
        }

        void OnDestroy()
        {
            foreach (var p in pennants) if (p.mesh != null) Destroy(p.mesh);
        }
    }
}
