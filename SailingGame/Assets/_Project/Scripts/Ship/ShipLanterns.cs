using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// A ship's lights at night (MECHANICS.md -> M17.15): the lanterns of her model, the stern windows and the gun ports
    /// glow, recognition lights hang in a column at the mizzen masthead (the player's side: four; the enemy: two, far apart),
    /// and near the camera real lights fall on her stern and decks. Looks only: no one aims or steers by it.
    /// Added by <see cref="ShipMasts"/> to every ship at start. Her extra lanterns (tops, masts, bow) hang there by day too
    /// (the ship's own lantern model, copied); the lights are built on her first night.
    /// </summary>
    [DefaultExecutionOrder(100)]   // after the masts have moved this frame
    public class ShipLanterns : MonoBehaviour
    {
        [Header("Colour and strength (linear)")]
        public Vector3 flame = new Vector3(1f, 0.46f, 0.14f);
        [Tooltip("Glass of the deck and top lanterns")]
        public float glassGlow = 5f;
        [Tooltip("Stern windows (and the stern lanterns, the same glass)")]
        public float windowGlow = 1.3f;
        [Tooltip("Gun ports, from the lit gun deck")]
        public float portGlow = 0.16f;
        [Tooltip("Halo round a lantern")]
        public float haloGlow = 1.3f;

        [Header("Recognition lights")]
        [Tooltip("How far below the masthead, m")]
        public float belowTruck = 3.5f;
        [Tooltip("Aft of the mast, m")]
        public float aftOfMast = 0.3f;
        [Tooltip("One lantern above another, m")]
        public float columnStep = 1.3f;
        [Tooltip("Height of a recognition lantern's glass, m")]
        public float columnGlass = 0.34f;
        public float recognitionHalo = 1.2f;
        [Range(0f, 1f)] public float recognitionStrength = 0.6f;

        [Header("Real lights")]
        public float sternLight = 3.5f;
        public float sternRange = 13f;
        public float deckLight = 2.5f;
        public float deckRange = 10f;
        [Header("On the sea and the sails (NightGlow, MECHANICS.md M17.16)")]
        [Tooltip("The path of a bow or stern lantern on the sea; more lanterns, brighter")]
        public float seaLight = 7f;
        [Tooltip("The mast lanterns over the deck, on the sails")]
        public float sailLight = 5f;
        [Tooltip("The lanterns of the tops, on the sails")]
        public float topSailLight = 4f;
        [Tooltip("A recognition lantern, on the sails")]
        public float recognitionSailLight = 1.5f;
        public float sailRange = 22f;

        [Tooltip("On nearer than this from the camera, m (fading in over the last quarter)")]
        public float lightDistance = 300f;

        [Tooltip("The added lanterns (models) are drawn nearer than this, m")]
        public float modelDistance = 450f;

        [Tooltip("Seconds for the lights of a sinking ship to go out")]
        public float outTime = 6f;

        static readonly int GlowId = Shader.PropertyToID("_Glow");

        struct Lamp
        {
            public Vector3 at;             // in the parent's space
            public float radius, strength, seed;
            public float size;             // of the lantern, m: the halo stands this far out of it, toward the camera
            public float step;             // recognition lights: the place in the column, in steps
        }

        class Group
        {
            public Transform parent;
            public int mast;               // -1 = on the hull
            public readonly List<Lamp> lamps = new List<Lamp>();
        }

        struct Glow { public Material material; public float strength, variety; }

        /// <summary>An added lantern: what it hangs on and where (drawn by <see cref="LanternInstancer"/>).</summary>
        struct Hung { public Transform parent; public Matrix4x4 local; public int mast; }

        struct MastLight { public Light light; public int mast; }

        readonly List<Group> groups = new List<Group>();
        readonly List<Glow> glows = new List<Glow>();
        readonly List<Object> own = new List<Object>();
        Group recognition;
        int recognitionTeam;
        Light stern;
        Vector3 bowAt;
        int sternLamps, bowLamps;
        struct SailLamp { public Transform parent; public Vector3 at; public int mast; public float strength; }
        readonly List<SailLamp> sailLamps = new List<SailLamp>();   // of the tops

        /// <summary>Her place among the lanterns that light sails (NightGlow); -1 = none.</summary>
        public int LampSlot { get; private set; } = -1;
        readonly List<MastLight> deckLights = new List<MastLight>();
        readonly List<Hung> models = new List<Hung>(), column = new List<Hung>();   // column: the recognition lanterns, up at night
        LanternInstancer.Kind kind;
        readonly List<Added> added = new List<Added>();
        ShipMasts masts;
        ShipHull hull;
        ShipDamage damage;
        ShipTeam team;
        float power, shown = -1f, seed;
        bool night, built, hung;

        void Awake()
        {
            masts = GetComponent<ShipMasts>();
            hull = GetComponent<ShipHull>();
            damage = GetComponent<ShipDamage>();
            team = GetComponent<ShipTeam>();
            if (!Looks.Off) LampSlot = NightGlow.TakeSlot();
            seed = (GetInstanceID() & 1023) * 0.1f;   // not Random: a look must not shift the battle's dice
        }

        void OnEnable()
        {
            WeatherSystem.Changed += OnWeather;
            if (WeatherSystem.Instance != null) OnWeather(WeatherSystem.Instance);
        }

        void OnDisable() => WeatherSystem.Changed -= OnWeather;

        void Start()
        {
            if (WeatherSystem.Instance != null) OnWeather(WeatherSystem.Instance);
        }

        void OnWeather(WeatherSystem w) => night = w.Snapshot.night != NightLight.None;

        void OnDestroy()
        {
            foreach (var o in own) if (o != null) Destroy(o);
            NightGlow.FreeSlot(LampSlot);
            LampSlot = -1;
        }

        void LateUpdate()
        {
            if (Looks.Off) return;
            using var perf = PerfTimer.Measure("Lanterns");
            if (!hung) HangLanterns();
            var cam = UnityEngine.Camera.main;
            float away = cam == null ? float.MaxValue : Vector3.Distance(cam.transform.position, transform.position);
            if (away < modelDistance)
            {
                bool lit = night && shown > 0.5f;
                foreach (var m in models) DrawModel(m, lit);
                if (night && ColumnUp) foreach (var m in column) DrawModel(m, lit);
            }
            if (!night && shown <= 0f) return;
            if (!built) Build();

            bool sinking = damage != null && (damage.Foundering || damage.Exploded);
            if (!night) power = 0f;
            else power = sinking ? Mathf.MoveTowards(power, 0f, Time.deltaTime / Mathf.Max(outTime, 0.1f)) : 1f;
            if (power != shown) Show();

            if (recognition != null && team != null && team.team != recognitionTeam) FillRecognition();
            if (power > 0f)
                foreach (var g in groups)
                {
                    if (g.parent == null || !g.parent.gameObject.activeInHierarchy || (g.mast >= 0 && masts.IsDown(g.mast) && !masts.IsRaising(g.mast))) continue;
                    if (g == recognition && !ColumnUp) continue;
                    var m = g.parent.localToWorldMatrix;
                    foreach (var l in g.lamps)
                        LanternInstancer.DrawHalo(new LanternInstancer.Halo
                        {
                            at = m.MultiplyPoint3x4(l.at), radius = l.radius, strength = l.strength * power,
                            seed = seed + l.seed, step = l.step, size = l.size,
                        }, flame * haloGlow);
                }

            LightSails();

            float near = Mathf.Clamp01((lightDistance - away) / (lightDistance * 0.25f));
            SetLight(stern, sternLight * near, 0f);
            for (int i = 0; i < deckLights.Count; i++)
            {
                int mast = deckLights[i].mast;
                SetLight(deckLights[i].light, masts.IsDown(mast) && !masts.IsRaising(mast) ? 0f : deckLight * near, 37f + 11f * i);
            }
        }

        /// <summary>Her lanterns on her own sails, at any distance; the bow and stern ones also on the sea and the smoke.</summary>
        void LightSails()
        {
            int k = 0;
            if (power > 0f && NightGlow.On)
            {
                if (stern != null) Hull(stern.transform.position, Flame(seaLight * sternLamps, 0f));
                if (bowLamps > 0) Hull(transform.TransformPoint(bowAt), Flame(seaLight * bowLamps, 53f));
                for (int i = 0; i < deckLights.Count; i++)
                    if (Stands(deckLights[i].mast, deckLights[i].light.transform.parent))
                        NightGlow.SetLamp(LampSlot, k++, deckLights[i].light.transform.position, Flame(sailLight, 37f + 11f * i), sailRange);
                for (int i = 0; i < sailLamps.Count; i++)
                    if (Stands(sailLamps[i].mast, sailLamps[i].parent))
                        NightGlow.SetLamp(LampSlot, k++, sailLamps[i].parent.TransformPoint(sailLamps[i].at), Flame(sailLamps[i].strength, 71f + 13f * i), sailRange);
                // The column: its upper and its lower half
                if (ColumnUp && Stands(recognition.mast, recognition.parent))
                    for (int half = -1; half <= 1; half += 2)
                    {
                        Vector3 sum = Vector3.zero;
                        int n = 0;
                        foreach (var l in recognition.lamps) if (l.step * half > 0f) { sum += l.at; n++; }
                        if (n > 0) NightGlow.SetLamp(LampSlot, k++, recognition.parent.TransformPoint(sum / n), Flame(recognitionSailLight * n, 113f + half), sailRange);
                    }
            }
            NightGlow.EndLamps(LampSlot, k);

            void Hull(Vector3 at, Vector3 light)
            {
                NightGlow.Add(at, light, sailRange, 1f, 0f);
                NightGlow.SetLamp(LampSlot, k++, at, light, sailRange);
            }
        }

        bool Stands(int mast, Transform part) => part != null && part.gameObject.activeInHierarchy && (!masts.IsDown(mast) || masts.IsRaising(mast));

        /// <summary>The tops' lanterns: those on the masts well above the deck, near ones as one.</summary>
        void FindTopLamps()
        {
            foreach (var g in groups)
            {
                if (g.mast < 0 || g == recognition || g.parent == null) continue;
                foreach (var l in g.lamps)
                {
                    Vector3 at = g.parent.TransformPoint(l.at);
                    bool known = false;
                    foreach (var d in deckLights) known |= d.mast == g.mast && Vector3.Distance(d.light.transform.position, at) < 4f;
                    foreach (var s in sailLamps) known |= s.mast == g.mast && Vector3.Distance(s.parent.TransformPoint(s.at), at) < 3f;
                    if (!known) sailLamps.Add(new SailLamp { parent = g.parent, at = l.at, mast = g.mast, strength = topSailLight });
                }
            }
        }

        /// <summary>A flame's light, flickering.</summary>
        Vector3 Flame(float strength, float phase) => flame * (strength * power * Flicker(phase));

        float Flicker(float phase) => 0.85f + 0.2f * Mathf.PerlinNoise(Time.time * 3f, seed + phase) + 0.1f * Mathf.PerlinNoise(Time.time * 11f, seed + phase + 5f);

        void DrawModel(in Hung m, bool lit)
        {
            if (m.parent == null || !m.parent.gameObject.activeInHierarchy) return;
            bool out_ = m.mast >= 0 && masts.IsDown(m.mast) && !masts.IsRaising(m.mast);
            LanternInstancer.Draw(kind, m.parent.localToWorldMatrix * m.local, lit && !out_);
        }

        /// <summary>The mizzen's topmast and topgallant stand: the recognition lanterns hang on them.</summary>
        bool ColumnUp => recognition != null && !masts.IsPartDown(recognition.mast, ShipMasts.PartTopmast)
                                             && !masts.IsPartDown(recognition.mast, ShipMasts.PartTopgallant);

        void SetLight(Light l, float strength, float phase)
        {
            if (l == null) return;
            l.intensity = strength * power * Flicker(phase);
            l.enabled = l.intensity > 0.01f;
        }

        void Show()
        {
            shown = power;
            foreach (var g in glows)
            {
                Vector3 c = flame * (g.strength * power);
                if (g.material != null) g.material.SetVector(GlowId, new Vector4(c.x, c.y, c.z, g.variety));
            }
        }

        // ------------------------------------------------------------------ building (her first night)

        void Build()
        {
            built = true;
            var portCopies = new Dictionary<Material, Material>();
            var seen = new HashSet<Material>();
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || !m.HasProperty(GlowId)) continue;
                    bool window = m.name.Contains("SternGlass");
                    if (window || m.name.Contains("Glass"))
                    {
                        if (m.name.Contains("Spyglass")) continue;
                        if (seen.Add(m)) glows.Add(new Glow { material = m, strength = window ? windowGlow : glassGlow, variety = window ? 1f : 0f });
                        if (!r.name.Contains("_LOD")) FindLamps(r, i);
                    }
                    else if (r.name.StartsWith("PortLining", System.StringComparison.Ordinal) && m.name.Contains("PortBlack"))
                    {
                        // The same black paints the bow's panels and the entry port: the ports get a copy of their own
                        if (!portCopies.TryGetValue(m, out var c))
                        {
                            portCopies[m] = c = new Material(m) { name = m.name + " (lit)" };
                            own.Add(c);
                            glows.Add(new Glow { material = c, strength = portGlow, variety = 0.7f });
                        }
                        mats[i] = c;
                        changed = true;
                    }
                }
                if (changed) r.sharedMaterials = mats;
            }

            BuildSternLight();
            BuildAdded();
            BuildRecognition();
            FindTopLamps();

            int lamps = 0;
            foreach (var g in groups) if (g != recognition) lamps += g.lamps.Count;
            // Every halo flickers in its own time
            foreach (var g in groups)
                for (int i = 0; i < g.lamps.Count; i++) { var l = g.lamps[i]; l.seed = i * 2.7f; g.lamps[i] = l; }
            Debug.Log($"[Lanterns] {name}: {lamps} lanterns, {glows.Count} glowing materials, " +
                      $"recognition lights: {(recognition != null ? recognition.lamps.Count : 0)}, on the sails from the tops: {sailLamps.Count}");
        }

        /// <summary>Her stern end along ship Z.</summary>
        float Aft => hull.bowSign >= 0f ? hull.maskZMin : hull.maskZMax;

        int MastOf(Transform part)
        {
            if (masts != null)
                for (int i = 0; i < masts.masts.Length; i++)
                    if (masts.masts[i].pivot != null && part.IsChildOf(masts.masts[i].pivot)) return i;
            return -1;
        }

        /// <summary>The halos on the hull, or on one piece of a mast (they go over the side with it).</summary>
        Group GroupFor(Transform parent)
        {
            int mast = MastOf(parent);
            if (mast < 0) parent = transform;
            foreach (var g in groups) if (g.parent == parent) return g;
            var made = new Group { mast = mast, parent = parent };
            groups.Add(made);
            return made;
        }

        Lamp NewLamp(Vector3 at, float glass) => new Lamp
        {
            at = at, size = glass,
            radius = 0.4f + 0.8f * glass,
            strength = Mathf.Clamp(glass / 1.25f, 0.35f, 0.65f),
        };

        /// <summary>The lanterns among the panes of a glass material: its separate pieces, small and about as wide as deep.</summary>
        void FindLamps(MeshRenderer r, int sub)
        {
            var mf = r.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null || !mesh.isReadable || sub >= mesh.subMeshCount) return;
            var group = GroupFor(r.transform.parent != null ? r.transform.parent : transform);
            var toParent = group.parent.worldToLocalMatrix * r.transform.localToWorldMatrix;
            foreach (var b in Pieces(mesh, sub))
            {
                Vector3 s = b.size;
                float big = Mathf.Max(s.x, Mathf.Max(s.y, s.z)), small = Mathf.Min(s.x, Mathf.Min(s.y, s.z));
                if (big > 1.6f || small < 0.1f || big > small * 1.6f) continue;   // a window
                group.lamps.Add(NewLamp(toParent.MultiplyPoint3x4(b.center), big));
            }
        }

        static readonly Dictionary<(Mesh, int), List<Bounds>> piecesOf = new Dictionary<(Mesh, int), List<Bounds>>();

        static int[] Triangles(Mesh mesh, int sub) => mesh.lodCount > 1 ? mesh.GetIndices(sub, 0, true) : mesh.GetTriangles(sub);

        /// <summary>Boxes of the unconnected pieces of a submesh (ships of a class share the meshes: counted once).</summary>
        static List<Bounds> Pieces(Mesh mesh, int sub)
        {
            if (piecesOf.TryGetValue((mesh, sub), out var boxes)) return boxes;
            var v = mesh.vertices;
            var tris = Triangles(mesh, sub);
            var parent = new int[v.Length];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Root(int x)
            {
                while (parent[x] != x) x = parent[x] = parent[parent[x]];
                return x;
            }
            // Vertices split by normals or UVs are one point
            var at = new Dictionary<Vector3Int, int>();
            foreach (int t in tris)
            {
                var key = Vector3Int.RoundToInt(v[t] * 1000f);
                if (at.TryGetValue(key, out int first)) parent[Root(t)] = Root(first);
                else at[key] = t;
            }
            for (int i = 0; i < tris.Length; i += 3)
            {
                parent[Root(tris[i + 1])] = Root(tris[i]);
                parent[Root(tris[i + 2])] = Root(tris[i]);
            }
            var byRoot = new Dictionary<int, Bounds>();
            foreach (int t in tris)
            {
                int root = Root(t);
                if (byRoot.TryGetValue(root, out var b)) { b.Encapsulate(v[t]); byRoot[root] = b; }
                else byRoot[root] = new Bounds(v[t], Vector3.zero);
            }
            boxes = new List<Bounds>(byRoot.Values);
            piecesOf[(mesh, sub)] = boxes;
            return boxes;
        }

        void BuildSternLight()
        {
            if (hull == null) return;
            float side = hull.bowSign >= 0f ? 1f : -1f;
            Vector3 sum = Vector3.zero;
            int n = 0;
            foreach (var l in GroupFor(transform).lamps)
                if ((l.at.z - Aft) * side < 4f) { sum += l.at; n++; }
            foreach (var a in added)
                if (a.mast < 0 && (a.at.z - Aft) * side < 4f) { sum += a.at; n++; }
            sternLamps = n;
            // The bow's: the rest of those on the hull
            Vector3 fore = Vector3.zero;
            foreach (var a in added)
                if (a.mast < 0 && (a.at.z - Aft) * side >= 4f) { fore += a.at; bowLamps++; }
            if (bowLamps > 0) bowAt = fore / bowLamps;
            if (n > 0) stern = MakeLight(transform, "Stern Light", sum / n + new Vector3(0f, 0.4f, -0.4f * side), sternRange);
        }

        // ------------------------------------------------------------------ added lanterns (day and night)

        /// <summary>A lantern hung where the model has none: its glass in ship space, and what it goes with (and its place there).</summary>
        struct Added { public Vector3 at, local; public float glass; public Transform parent; public int mast; public bool light; }

        /// <summary>Where a class of ship stands extra lanterns: ship space, the foot of the lantern; found by
        /// ShipHull.shipClass, or (a ship without one) by the nearest hull zMin.</summary>
        class Spots
        {
            public string ship;         // ShipHull.shipClass of the class (the scene builder's profile name)
            public float zMin;          // ShipHull.zMin of the class: the fallback for a hull with no shipClass
            public float scale, topScale;
            public LanternInstancer.Kind kind;   // her class's lantern, cut out of the first ship of the class met
            public float mastSide;      // this far before and behind a mast, m
            public float topIn, topDrop;   // a top without a rail: this far in from its after edge and lower than a rail, m
            public Vector3[] hull;      // bow and stern
            public Vector3[] tops;      // per mast, for a model whose tops are not parts of their own
            public OnMast[] masts;      // per mast (bow to stern); null = one behind and one before every mast
        }

        /// <summary>The lanterns on a mast over the deck: behind and / or before it, this far above its usual height, m.</summary>
        struct OnMast
        {
            public bool aft, fore;
            public float raise, closer;   // closer: this much nearer the mast (a thinner one), m
            public OnMast(bool aft, bool fore, float raise = 0f, float closer = 0f) { this.aft = aft; this.fore = fore; this.raise = raise; this.closer = closer; }
        }

        static readonly Spots[] AllSpots =
        {
            // Aleksandr: the knightheads, the taffrail and the round post in its middle; her deck lantern is small (0.5 m), so twice the size
            new Spots { ship = "AleksandrFrigate", zMin = -22.9f, scale = 1.6f, topScale = 1.1f, mastSide = 0.52f,
                masts = new[] { new OnMast(true, false, 1.71f), new OnMast(false, true, 1.71f), new OnMast(true, true, 1.8f) },
                hull = new[] { new Vector3(0.7f, 3.84f, 17.08f), new Vector3(-0.99f, 3.84f, 17.08f), new Vector3(-2.8f, 4.3f, -23.6f), new Vector3(2.5f, 4.3f, -23.6f), new Vector3(-0.14f, 5.24f, -23.67f) },
                tops = new[] { new Vector3(-0.1f, 13.64f, 11.5f), new Vector3(-0.1f, 14.11f, -4.85f), new Vector3(-0.1f, 12.45f, -17.6f) } },
            // Victory: the cornice of the beakhead bulkhead, each side of the bowsprit
            new Spots { ship = "HMSVictory", zMin = -30f, scale = 0.8f, topScale = 0.55f, mastSide = 0.68f,
                masts = new[] { new OnMast(true, true, 0f, 0.1f), new OnMast(true, true, 0f, 0.1f), new OnMast(true, true, 0f, 0.15f) },
                hull = new[] { new Vector3(1.6f, 8.92f, 29f), new Vector3(-1.6f, 8.92f, 29f) } },   // Victory: 8.28 -> 9.37 (plan WL 0.65 m down, forecastle 0.43 m up) -> 8.92 (historical WL 0.745 m up, bow 0.29 m up by the trim; 2026-12-12)
            // Victory V2 (#268): the cap of the beakhead bulkhead; her tops have no rail - the lantern stands on the planks
            new Spots { ship = "HMSVictoryV2", zMin = -30.7f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(1.6f, 8.92f, 27f), new Vector3(-1.6f, 8.92f, 27f) } },
            // Santisima Trinidad: a round bow since the 1795 rebuild (no beakhead bulkhead, issue #105) - on the forecastle's
            // cap rail just aft of the catheads; zMin = the rudder's aft edge under the drawn WL (was -31.2 with Victory's rudder)
            new Spots { ship = "SantisimaTrinidad", zMin = -30.15f, scale = 0.8f, topScale = 0.55f, mastSide = 0.68f,
                masts = new[] { new OnMast(true, true, 0f, 0.1f), new OnMast(true, true, 0f, 0.1f), new OnMast(true, true, 0f, 0.15f) },
                hull = new[] { new Vector3(4.5f, 9.1f, 26.7f), new Vector3(-4.5f, 9.1f, 26.7f) } },
            // Santisima Trinidad 2 (#270): the two posts at the ends of the beakhead bulkhead; her tops have no rail, as Victory V2's
            new Spots { ship = "SantisimaTrinidad2", zMin = -32.25f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(5.49f, 10.55f, 29.3f), new Vector3(-5.49f, 10.55f, 29.3f) } },
            // HMS Implacable (#273): the last posts of the rail at the ends of the beakhead bulkhead; her tops as Victory V2's
            new Spots { ship = "HMSImplacable", zMin = -30.17f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(4.6f, 6.82f, 24.75f), new Vector3(-4.6f, 6.82f, 24.75f) } },
            // HMS Agamemnon (#276): the rail of the beakhead bulkhead, between its timberheads; her tops as Victory V2's
            new Spots { ship = "HMSAgamemnon", zMin = -26.99f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(3.2f, 6.61f, 23.05f), new Vector3(-3.2f, 6.61f, 23.05f) } },
            // Admiraal de Ruyter (#277): the rail of the beakhead bulkhead; her tops as Victory V2's
            new Spots { ship = "AdmiraalDeRuyter", zMin = -29.77f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(3.2f, 6.98f, 25.5f), new Vector3(-3.2f, 6.98f, 25.5f) } },
            // Bucentaure (#278): the timberheads of the beakhead bulkhead; her tops as Victory V2's
            new Spots { ship = "Bucentaure", zMin = -30.39f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(3.2f, 7.28f, 26.5f), new Vector3(-3.2f, 7.28f, 26.5f) } },
            // HMS Pandora (#282): the rail at the bow, each side of the bowsprit; her tops as Victory V2's
            new Spots { ship = "HMSPandora", zMin = -19.2f, scale = 0.7f, topScale = 0.5f, mastSide = 0.6f, topIn = 0.5f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(2.4f, 4.25f, 15.38f), new Vector3(-2.4f, 4.25f, 15.38f) } },
            // HMS Leopard (#283): the rail at the bow, each side of the bowsprit; her tops as Victory V2's
            new Spots { ship = "HMSLeopard", zMin = -25.57f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(2.4f, 4.33f, 21.36f), new Vector3(-2.4f, 4.33f, 21.36f) } },
            // USS Constitution (#284): the rail at the bow, each side of the bowsprit; her tops as Victory V2's
            new Spots { ship = "USSConstitution", zMin = -31.82f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(3.4f, 5.47f, 24.0f), new Vector3(-3.4f, 5.47f, 24.0f) } },
            // Ingermanland (#285): the rail at the bow, each side of the bowsprit; her tops as Victory V2's
            new Spots { ship = "Ingermanland", zMin = -27.03f, scale = 0.8f, topScale = 0.55f, mastSide = 0.74f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(2.4f, 6.1f, 21.1f), new Vector3(-2.4f, 6.1f, 21.1f) } },
            // The Dutch ship (#286): the rail at the bow, each side of the bowsprit; her tops as Victory V2's
            new Spots { ship = "DutchShip", zMin = -18.05f, scale = 0.7f, topScale = 0.5f, mastSide = 0.7f, topIn = 0.55f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(2.24f, 5.95f, 14.42f), new Vector3(-2.24f, 5.95f, 14.42f) } },
            // The pinnace (#287): the rail at the bow, each side of the bowsprit; her tops as Victory V2's
            new Spots { ship = "Pinnace", zMin = -23.37f, scale = 0.8f, topScale = 0.55f, mastSide = 0.78f, topIn = 0.6f, topDrop = 1.21f,
                masts = new[] { new OnMast(true, true), new OnMast(true, true), new OnMast(true, true, 0f, 0.1f) },
                hull = new[] { new Vector3(2.6f, 6.44f, 16.07f), new Vector3(-2.6f, 6.44f, 16.07f) } },
            // Bon Homme Richard: the rail cap of the beakhead bulkhead, each side of the bowsprit. Issue #105 (2026-12-12):
            // heights as drawn, WL 5.44 m - the cap 14.23 m above the keel (y 7.09 -> 8.85), the measured rudder reaches
            // 21.41 m aft under the WL (zMin -21.2 -> -21.41; HMS Ajax -21.33 is near: found by shipClass)
            // 2026-12-12 night (low silhouette, raked stem, shallower underwater body): the bow bulwark's front 23.96 m forward,
            // its cap 4.18 m over the WL; the rudder's aft edge 22.57 m aft (zMin -21.41 -> -22.57)
            new Spots { ship = "BonHommeRichard", zMin = -22.57f, scale = 0.8f, topScale = 0.55f, mastSide = 0.6f,
                masts = new[] { new OnMast(true, true, 0f, 0.15f), new OnMast(true, true, 0f, 0.1f), new OnMast(true, true, 0f, 0.2f) },
                // 2026-12-12 reference pictures: WL 5.44 -> 6.40, the beakhead cap 14.23 -> 12.785 m (y 8.85 -> 6.44)
                // 2026-12-15 (#191): the plan's waterline again, 6.72 -> 5.44 - the same cap 1.28 m higher (y 4.18 -> 5.46)
                hull = new[] { new Vector3(1.3f, 5.46f, 23.7f), new Vector3(-1.3f, 5.46f, 23.7f) } },
            // HMS Ajax: a round bow, no beakhead bulkhead - on the forecastle's cap rail by the catheads
            new Spots { ship = "HMSAjax", zMin = AjaxZMin, scale = 0.8f, topScale = 0.55f, mastSide = 0.55f,
                masts = new[] { new OnMast(true, true, 0f, 0.15f), new OnMast(true, true, 0f, 0.1f), new OnMast(true, true, 0f, 0.2f) },
                hull = new[] { new Vector3(2.6f, 4.72f, 19.2f), new Vector3(-2.6f, 4.72f, 19.2f) } },
        };
        const float AjaxZMin = -21.33f;   // ShipHull.zMin of HMS Ajax: the rudder's heel, 21.33 m aft (the Blender model)

        struct Place { public Vector3 foot; public float scale; public bool light; }

        /// <summary>One lantern cut out of the ship's model: frame and glass, in ship space, its foot at the origin.</summary>
        class Pattern
        {
            public readonly Material[] materials = new Material[2];
            public readonly List<Vector3> pos = new List<Vector3>(), nrm = new List<Vector3>();
            public readonly List<Vector4> tan = new List<Vector4>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<int>[] tris = { new List<int>(), new List<int>() };
            public Vector3 glass;       // centre of the glass
            public float glassSize;
        }

        void HangLanterns()
        {
            hung = true;
            Spots spots = null;
            if (hull != null && masts != null)
            {
                if (!string.IsNullOrEmpty(hull.shipClass))   // by the ship's identity (zMin of Victory/Trinidad, BHR/Ajax: 0.1-0.15 m apart)
                    foreach (var s in AllSpots)
                        if (s.ship == hull.shipClass) { spots = s; break; }
                if (spots == null)   // an unknown ship: the nearest class within 0.4 m of her hull's zMin
                    foreach (var s in AllSpots)
                        if (Mathf.Abs(s.zMin - hull.zMin) < 0.4f && (spots == null || Mathf.Abs(s.zMin - hull.zMin) < Mathf.Abs(spots.zMin - hull.zMin))) spots = s;
            }
            if (spots != null) kind = spots.kind ??= MakeKind(CutLantern());
            if (kind == null) { if (hull != null) Debug.LogWarning($"[Lanterns] {name}: no lantern model or no places for this hull"); return; }

            var byParent = new Dictionary<Transform, List<Place>>();
            void Put(Transform parent, Vector3 foot, float scale, bool light)
            {
                if (!byParent.TryGetValue(parent, out var l)) byParent[parent] = l = new List<Place>();
                l.Add(new Place { foot = foot, scale = scale, light = light });
            }
            foreach (var h in spots.hull) Put(transform, h, spots.scale, false);
            for (int i = 0; i < masts.masts.Length; i++)
            {
                var pivot = masts.masts[i].pivot;
                if (pivot == null) continue;
                var on = spots.masts != null && i < spots.masts.Length ? spots.masts[i] : new OnMast(true, true);
                // On the mast, above the heads of the men on deck
                Vector3 at = transform.InverseTransformPoint(pivot.position) + Vector3.up * on.raise;
                // One real light at each mast
                if (on.aft) Put(pivot, at + Vector3.back * (spots.mastSide - on.closer), spots.scale, true);
                if (on.fore) Put(pivot, at + Vector3.forward * (spots.mastSide - on.closer), spots.scale, !on.aft);
                if (spots.tops != null && i < spots.tops.Length) Put(pivot, spots.tops[i], spots.topScale, false);
            }
            // The tops: behind the after edge, as the main one has it in the model
            foreach (var mf in GetComponentsInChildren<MeshFilter>(true))
            {
                string n = mf.name;
                if ((n != "Top_Fore" && n != "Top_Main" && n != "Top_Mizzen") || mf.sharedMesh == null) continue;
                bool has = false;
                foreach (var o in GetComponentsInChildren<MeshRenderer>(true)) if (o.name == "TopLantern_" + n.Substring(4)) has = true;
                if (has) continue;
                Vector3 edge = mf.transform.TransformPoint(new Vector3(0f, 1.21f - spots.topDrop, mf.sharedMesh.bounds.min.z - 0.1f + spots.topIn));
                Put(mf.transform.parent, transform.InverseTransformPoint(edge), spots.topScale, false);
            }
            int count = 0;
            foreach (var kv in byParent) { HangOn(kv.Key, kv.Value); count += kv.Value.Count; }
            Debug.Log($"[Lanterns] {name}: {count} lanterns hung");
        }

        Pattern CutLantern()
        {
            var parts = new List<(MeshRenderer r, Mesh mesh, int sub, bool glass)>();
            Bounds? found = null;
            foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
            {
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                if (mesh == null || !mesh.isReadable || r.name.Contains("_LOD")) continue;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length && i < mesh.subMeshCount; i++)
                {
                    if (mats[i] == null) continue;
                    string n = mats[i].name;
                    bool glass = n.Contains("LanternGlass") || n.Contains("Ship01B_Glass");
                    if (!glass && !r.name.StartsWith("TopLantern", System.StringComparison.Ordinal) && !n.Contains("Ship01B_Lantern")) continue;
                    parts.Add((r, mesh, i, glass));
                    if (!glass || found != null) continue;
                    foreach (var b in Pieces(mesh, i))
                    {
                        found = InShip(b, transform.worldToLocalMatrix * r.transform.localToWorldMatrix);
                        break;
                    }
                }
            }
            if (found == null) return null;
            Bounds g = found.Value;
            float size = Mathf.Max(g.size.x, Mathf.Max(g.size.y, g.size.z));
            var box = g;
            box.Expand(new Vector3(size * 1.6f, size * 3.4f, size * 1.6f));

            var p = new Pattern { glassSize = size };
            float low = float.MaxValue;
            foreach (var (r, mesh, sub, glass) in parts)
            {
                var toShip = transform.worldToLocalMatrix * r.transform.localToWorldMatrix;
                var v = mesh.vertices; var nv = mesh.normals; var tv = mesh.tangents; var uv = mesh.uv;
                int s = glass ? 1 : 0;
                var map = new Dictionary<int, int>();
                int Copy(int k)
                {
                    if (map.TryGetValue(k, out int made)) return made;
                    Vector3 at = toShip.MultiplyPoint3x4(v[k]);
                    low = Mathf.Min(low, at.y);
                    p.pos.Add(at);
                    p.nrm.Add(nv.Length > k ? toShip.MultiplyVector(nv[k]).normalized : Vector3.up);
                    Vector3 tg = tv.Length > k ? toShip.MultiplyVector(tv[k]).normalized : Vector3.right;
                    p.tan.Add(new Vector4(tg.x, tg.y, tg.z, tv.Length > k ? tv[k].w : 1f));
                    p.uv.Add(uv.Length > k ? uv[k] : Vector2.zero);
                    return map[k] = p.pos.Count - 1;
                }
                var tris = Triangles(mesh, sub);
                for (int k = 0; k + 2 < tris.Length; k += 3)
                {
                    Vector3 mid = toShip.MultiplyPoint3x4((v[tris[k]] + v[tris[k + 1]] + v[tris[k + 2]]) / 3f);
                    if (!box.Contains(mid)) continue;
                    for (int c = 0; c < 3; c++) p.tris[s].Add(Copy(tris[k + c]));
                    p.materials[s] = r.sharedMaterials[sub];
                }
            }
            if (p.pos.Count == 0 || p.materials[1] == null) return null;
            if (p.materials[0] == null) p.materials[0] = p.materials[1];
            Vector3 foot = new Vector3(g.center.x, low, g.center.z);
            for (int i = 0; i < p.pos.Count; i++) p.pos[i] -= foot;
            p.glass = g.center - foot;
            return p;
        }

        static Bounds InShip(Bounds b, Matrix4x4 m)
        {
            var o = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero);
            for (int c = 0; c < 8; c++)
                o.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents,
                    new Vector3((c & 1) == 0 ? -1f : 1f, (c & 2) == 0 ? -1f : 1f, (c & 4) == 0 ? -1f : 1f))));
            return o;
        }

        void HangOn(Transform parent, List<Place> places)
        {
            var toParent = parent.worldToLocalMatrix * transform.localToWorldMatrix;
            int mast = MastOf(parent);
            foreach (var place in places)
            {
                models.Add(new Hung { parent = parent, mast = mast, local = toParent * Matrix4x4.TRS(place.foot, Quaternion.identity, Vector3.one * place.scale) });
                Vector3 glass = place.foot + kind.glassAt * place.scale;
                added.Add(new Added { at = glass, local = toParent.MultiplyPoint3x4(glass), glass = kind.glassSize * place.scale, parent = parent, mast = mast, light = place.light });
            }
        }

        /// <summary>The cut-out lantern as one mesh with materials shared by every ship of the class (no battle damage of hers).</summary>
        LanternInstancer.Kind MakeKind(Pattern p)
        {
            if (p == null) return null;
            // The surface shader's ship space: far above any ship, outside the baked shade and clear of the waterline
            var shipPos = new List<Vector3>();
            foreach (var v in p.pos) shipPos.Add(v + Vector3.up * 200f);
            var mesh = new Mesh { name = "Lantern", indexFormat = p.pos.Count > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.SetVertices(p.pos); mesh.SetNormals(p.nrm); mesh.SetTangents(p.tan);
            mesh.SetUVs(0, p.uv); mesh.SetUVs(2, shipPos); mesh.SetUVs(3, p.nrm);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(p.tris[0], 0); mesh.SetTriangles(p.tris[1], 1);
            mesh.RecalculateBounds();
            Material Shared(Material m, string what, Vector3 glow)
            {
                var c = new Material(m) { name = "Lantern " + what, enableInstancing = true };
                c.SetFloat("_BattleDamage", 0f);
                c.SetVector(GlowId, glow);
                return c;
            }
            return LanternInstancer.Register(new LanternInstancer.Kind
            {
                mesh = mesh, glassAt = p.glass, glassSize = p.glassSize,
                frame = Shared(p.materials[0], "Frame", Vector3.zero),
                glass = Shared(p.materials[1], "Glass", Vector3.zero),
                litGlass = Shared(p.materials[1], "Glass (lit)", flame * glassGlow),
            });
        }

        /// <summary>Their halos, and a real light at each mast.</summary>
        void BuildAdded()
        {
            foreach (var a in added)
            {
                GroupFor(a.parent).lamps.Add(NewLamp(a.local, a.glass));
                if (a.light)
                    deckLights.Add(new MastLight { mast = a.mast, light = MakeLight(a.parent, "Deck Light", a.local, deckRange) });
            }
        }

        Light MakeLight(Transform parent, string called, Vector3 at, float range)
        {
            var go = new GameObject(called);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = at;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = new Color(1f, 0.6f, 0.28f);
            l.range = range;
            l.shadows = LightShadows.None;
            l.enabled = false;
            return l;
        }

        // ------------------------------------------------------------------ recognition lights

        int Mizzen()
        {
            float side = hull != null && hull.bowSign < 0f ? -1f : 1f;
            int mizzen = -1;
            float aft = float.MaxValue;
            for (int i = 0; i < masts.masts.Length; i++)
            {
                if (masts.masts[i].pivot == null) continue;
                float z = transform.InverseTransformPoint(masts.masts[i].pivot.position).z * side;
                if (z < aft) { aft = z; mizzen = i; }
            }
            return mizzen;
        }

        void BuildRecognition()
        {
            if (masts == null || team == null) return;
            int mizzen = Mizzen();
            if (mizzen < 0) return;
            recognition = new Group { mast = mizzen, parent = masts.masts[mizzen].pivot };
            groups.Add(recognition);
            FillRecognition();
        }

        static readonly float[] Ours = { -1.5f, -0.5f, 0.5f, 1.5f }, Theirs = { -1.5f, 1.5f };

        void FillRecognition()
        {
            recognitionTeam = team.team;
            var pivot = recognition.parent;
            // The pennant flies from the truck: the masthead found already (in the mast's space, whatever part it hangs on)
            var pennants = GetComponent<ShipPennants>();
            if (pennants == null || !pennants.Truck(recognition.mast, out Vector3 truck))
                truck = Vector3.up * masts.masts[recognition.mast].length;
            float side = hull != null && hull.bowSign < 0f ? -1f : 1f;
            Vector3 aft = pivot.InverseTransformDirection(transform.forward) * (-aftOfMast * side);
            Vector3 at = truck + Vector3.down * belowTruck + aft;
            // Two codes, both a column of the same height: ours four lights, the enemy's two, at its ends
            float[] code = recognitionTeam == ShipTeam.PlayerTeam ? Ours : Theirs;
            recognition.lamps.Clear();
            column.Clear();
            foreach (float step in code)
            {
                Vector3 p = at + Vector3.up * (step * columnStep);
                recognition.lamps.Add(new Lamp { at = p, radius = recognitionHalo, strength = recognitionStrength, size = columnGlass, step = step, seed = step * 2.7f });
                if (kind == null) continue;
                float scale = columnGlass / Mathf.Max(kind.glassSize, 0.01f);
                column.Add(new Hung { parent = pivot, mast = recognition.mast, local = Matrix4x4.TRS(p - kind.glassAt * scale, Quaternion.identity, Vector3.one * scale) });
            }
        }
    }
}
