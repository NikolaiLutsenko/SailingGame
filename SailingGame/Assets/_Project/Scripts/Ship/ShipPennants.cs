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
        // 2026-12-17 (#205): 2/3 -> 3/4, the user: a little taller; the designs are drawn 4:3 to match
        [Range(0.3f, 1f)] public float ensignHoist = 0.75f;
        [Tooltip("Segments along the flag and rows across it")]
        // 2026-12-17 (#207): 16 x 6 -> 32 x 12, the user: "it bends along stripes, as if it had few polygons"
        public Vector2Int ensignGrid = new Vector2Int(32, 12);
        [Tooltip("Ripples across the field (out of its plane), share of the hoist at the fly")]
        [Range(0f, 0.2f)] public float ensignRipple = 0.07f;
        [Tooltip("#209: a drooping ensign gathers into soft folds along its hoist (off: a flat slanted sheet)")]
        public bool ensignFolds = true;

        /// <summary>The ensign never points nearer the bow than this, degrees (clear of the spanker and the mizzen's sails).</summary>
        // 2026-12-17: 50 -> 60, the user: it still went into the sails a little
        const float EnsignClearAngle = 60f;
        /// <summary>...and no point of it gets nearer the middle line, forward of the peak, than this angle, degrees.</summary>
        const float EnsignWedgeAngle = 45f;
        /// <summary>#207: the ensign's cloth bends at most this much from one segment to the next, degrees: a big heavy
        /// flag curves, it doesn't fold flat (the user: "on strong angles it breaks very hard").</summary>
        const float EnsignMaxBend = 10f;   // 18 with 16 segments, 10 with 32 (the same bend over the flag)
        /// <summary>#207: the ensign's side-to-side waves against a pennant's: a big flag, heavier, swings less.</summary>
        const float EnsignSwing = 0.6f;
        /// <summary>#207: the ensign's hoist runs along the spanker's leech (peak to clew) this far abaft it, m (the user:
        /// "along its end with a small gap"): the canvas is always before the flag.</summary>
        const float LeechGap = 0.6f;   // 2026-12-17: 0.2 -> 0.6, the user: "let's try 0.6 after all"
        /// <summary>#207: for this long after she is set up every cloth stands where the wind puts it, without its lag: the
        /// ship settles into the sea and the wind comes up then, and the lag whipped the flags about (the user: "in the
        /// first seconds the flags flog very hard"), s.</summary>
        const float SettleTime = 2f;
        /// <summary>#207: in a calm the ensign hangs at most this far below level, degrees: it keeps its shape; straight
        /// down along its halyard the cloth had no "across" and twisted about.</summary>
        const float EnsignMaxDroop = 60f;
        /// <summary>#205: the ensign's wrinkles in the light (Pennant.shader _Wrinkle), m.</summary>
        const float EnsignWrinkle = 0.05f;
        /// <summary>#205: wool's sheen on the ensign at grazing angles (Pennant.shader _Sheen).</summary>
        const float EnsignSheen = 0.35f;
        /// <summary>The cloth takes a change of the wind over about this long, s (its mass).</summary>
        const float WindLag = 0.6f;
        /// <summary>#207: the ensign changes sides of the sails round the stern (never through the canvas), at most this
        /// fast, degrees a second: 240° round in about 3 s.</summary>
        const float EnsignTurnSpeed = 90f;
        /// <summary>#207: with the wind nearly dead astern the ensign keeps its side until the wind leans this far to the
        /// other one (sine of the angle: 0.3 = 17°), so it doesn't go round the stern at every breath.</summary>
        const float EnsignSideFlip = 0.3f;
        /// <summary>#207: the ensign's cloth never hangs nearer its own hoist than this, degrees: where the leech leans
        /// the way the flag streams, it droops less (else the cloth is squeezed flat along the hoist).</summary>
        const float EnsignOffHoist = 35f;
        /// <summary>#207: the ensign's cloth beside the spanker stays this far outside its belly, m (the canvas's ripples
        /// and the flag's own).</summary>
        const float SpankerMargin = 0.45f;
        /// <summary>#209: the folds a drooping ensign gathers into (the cloth its slant takes up), their length along the
        /// fly, share of the flag's length.</summary>
        const float EnsignFoldLength = 0.3f;
        /// <summary>#209: ...and how deep they get at most, share of the flag's length (and never over 0.4 m: inside
        /// SpankerMargin).</summary>
        const float EnsignFoldDepth = 0.035f;

        const string TexturesPath = "Pennants/";
        const string EnsignsPath = "Ensigns/";
        const string NoNationFolder = "Other";
        internal const string ShaderName = "SailingGame/Pennant";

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
            public float yaw, yawVel;     // ensign: the way it streams, degrees clockwise from her bow, 60..300 (never across the bow), and its turning
            public Vector3[] pos, prev;   // world, centre line
            public Vector3[] verts, normals;
            public Vector3 lastDir, lastRoot;
            public bool started;
            public float due;             // time since it was last moved, s (#253)
            // ensign (#207): its halyard — the hoist lashed along it from the peak, the line on down to the taffrail
            public bool halyard;
            public bool halyardOnSpars;
            public Vector3 halyardFoot;   // in the mast's space along the leech, otherwise in the ship's space
            public int gaffSail = -1;     // ensign: its gaff sail (the spanker) in ShipSails
            public Vector3 g0, g1, g2, g3;   // ...its corners (tack, throat, peak, clew), the ship's space
            public Mesh ropeMesh;
            public Renderer rope;
            public Vector3[] ropeVerts;
        }

        Pennant[] pennants = System.Array.Empty<Pennant>();
        /// <summary>Her side's flag in this battle (#214, M11.3): the ensign of this country; null — her own nation's.</summary>
        Nation? sideFlag;

        /// <summary>The country whose ensign she flies: her side's, or her own nation's when the side has none (the HUD's flags, #221).</summary>
        public Nation ShownEnsign
        {
            get
            {
                if (sideFlag.HasValue) return sideFlag.Value;
                var team = GetComponent<ShipTeam>();
                return team != null ? team.nation : Nation.None;
            }
        }

        /// <summary>The ensign of her side for this battle (null: her own nation's). Only the ensign: the pennants stay hers.</summary>
        public void SetFlag(Nation? nation)
        {
            sideFlag = nation;
            if (shader == null) return;   // not started yet: Start takes it
            var team = GetComponent<ShipTeam>();
            Nation shown = nation ?? (team != null ? team.nation : Nation.None);
            foreach (var p in pennants)
                if (p.isEnsign && p.renderer != null) p.renderer.sharedMaterial = EnsignDesign(shown);
        }

        /// <summary>A country's ensign design for a picture in the menus (null if none is drawn).</summary>
        public static Texture2D EnsignPicture(Nation nation)
        {
            var list = Designs(nation == Nation.None ? NoNationFolder : nation.ToString(), EnsignsPath);
            return list.Length > 0 ? list[0] : null;
        }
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
            Pennant flag = ensign ? MakeEnsign(sideFlag ?? nation) : null;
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
            int gaffIndex = -1;
            sailsRef = sails;
            if (sails != null)
                for (int i = 0; i < sails.sails.Length; i++)
                    if (sails.sails[i].kind == ShipSails.SailKind.Gaff) { gaff = sails.sails[i]; gaffIndex = i; break; }
            if (gaff == null) { Debug.LogWarning($"[Pennants] {name}: no gaff sail, no ensign."); return null; }
            Transform space = gaff.frame != null ? gaff.frame : transform;
            // #207 (the user): the flag hangs along the spanker's leech (peak to clew), just abaft it, so the canvas is
            // always before it, never through it. p2 and p3 are the canvas's own corners: its mesh is spanned on p0..p3
            // (SailShapeJob.Gaff), and the belly moves them < 0.15 m (the spanker stays in her middle line, no frame)
            var hullA = GetComponent<ShipHull>();
            bow = hullA != null && hullA.bowSign < 0f ? -1f : 1f;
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
            // The imported sail's frame carries the actual gaff and boom: its
            // corners are those spars' ends and take the halyard directly.
            float leechGap = m.lowerSpars != null && space == m.lowerSpars ? 0f : LeechGap;
            Vector3 aft = transform.TransformDirection(Vector3.back * bow) * leechGap;
            Vector3 peak = space.TransformPoint(gaff.p2) + aft;
            Vector3 clew = space.TransformPoint(gaff.p3) + aft;
            var hull = GetComponent<ShipHull>();
            float shipLength = hull != null && hull.Length > 1f ? hull.Length : 50f;
            float length = shipLength * ensignLength;
            var p = new Pennant
            {
                truck = m.pivot.InverseTransformPoint(peak), mast = m, mastIndex = best, isEnsign = true, gaffSail = gaffIndex,
                length = length, width = length * ensignHoist,
                seed = (StableHash(name) & 1023) * 0.37f + 17.3f,
                segs = Mathf.Max(4, ensignGrid.x), rows = Mathf.Max(1, ensignGrid.y), taper = 1f,
            };
            p.g0 = transform.InverseTransformPoint(space.TransformPoint(gaff.p0));
            p.g1 = transform.InverseTransformPoint(space.TransformPoint(gaff.p1));
            p.g2 = transform.InverseTransformPoint(space.TransformPoint(gaff.p2));
            p.g3 = transform.InverseTransformPoint(space.TransformPoint(gaff.p3));
            Build(p, "Ensign", m.pivot, peak, m.pivot.rotation, EnsignDesign(nation));
            BuildHalyard(p, peak, clew, hull, leechGap);
            return p;
        }

        /// <summary>
        /// #207 (the user: "the lower corners aren't fastened to anything, it looks wrong"): the ensign is bent to its
        /// halyard — the hoist runs from the gaff's peak down along it and the line goes on to the taffrail, under the peak
        /// at the stern. Found by a ray down onto her own colliders; none: the deck + the bulwark. The fly stays free.
        /// </summary>
        void BuildHalyard(Pennant p, Vector3 peakWS, Vector3 clewWS, ShipHull hull, float leechGap)
        {
            Transform mast = p.mast.pivot;
            // along the leech, to the clew (the boom's end), if the hoist fits on it; else down to the taffrail as before
            Vector3 clewL = transform.InverseTransformPoint(clewWS);
            if (Vector3.Distance(peakWS, clewWS) >= p.width + 0.5f)
            {
                p.halyardOnSpars = true;
                p.halyardFoot = mast.InverseTransformPoint(clewWS);
                Debug.Log($"[Pennants] {name}: ensign halyard along the spanker's leech, {leechGap:F1} m abaft it, from the peak {transform.InverseTransformPoint(peakWS)} to the clew {clewL}");
                MakeHalyardRope(p);
                return;
            }
            float sternZ = hull != null ? (hull.bowSign >= 0f ? hull.zMin : hull.zMax) : -20f;
            float inward = hull != null ? 0.8f * Mathf.Sign(hull.bowSign) : 0.8f;
            float deck = hull != null ? hull.deckY + ShipMirror.Bulwark : 2f;
            Vector3 peakL = transform.InverseTransformPoint(peakWS);
            Vector3 footL = new Vector3(0f, deck, sternZ + inward);
            Vector3 from = transform.TransformPoint(new Vector3(0f, peakL.y - 1f, sternZ + inward));
            float best = float.MinValue;
            foreach (var hit in Physics.RaycastAll(from, -transform.up, 80f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!hit.collider.transform.IsChildOf(transform)) continue;
                float y = transform.InverseTransformPoint(hit.point).y;
                if (y > best && y < peakL.y - 2f) best = y;
            }
            if (best > float.MinValue) footL.y = best + 0.1f;
            p.halyardFoot = footL;
            Debug.Log($"[Pennants] {name}: ensign halyard from the peak {peakL} to the taffrail {footL} ({(best > float.MinValue ? "on her deck" : "no hit: deck + bulwark")}), stern z {sternZ:F1}");
            // the hoist must fit on it, with a little line below
            if (peakL.y - footL.y < p.width + 0.5f) { Debug.LogWarning($"[Pennants] {name}: the ensign's hoist is longer than its halyard, no halyard."); return; }
            MakeHalyardRope(p);
        }

        void MakeHalyardRope(Pennant p)
        {
            p.halyard = true;
            var go = new GameObject("EnsignHalyard");
            go.transform.SetParent(transform, false);
            p.ropeMesh = new Mesh { name = "EnsignHalyard" };
            p.ropeMesh.MarkDynamic();
            const int Sides = 6;
            p.ropeVerts = new Vector3[Sides * 2];
            var tris = new int[Sides * 6];
            for (int k = 0, t = 0; k < Sides; k++)
            {
                int a = k, b = (k + 1) % Sides, c = a + Sides, d = b + Sides;
                tris[t++] = a; tris[t++] = c; tris[t++] = b;
                tris[t++] = b; tris[t++] = c; tris[t++] = d;
            }
            p.ropeMesh.vertices = p.ropeVerts;
            p.ropeMesh.triangles = tris;
            go.AddComponent<MeshFilter>().sharedMesh = p.ropeMesh;
            var mr = go.AddComponent<MeshRenderer>();
            var mat = new Material(shader) { name = "EnsignHalyard" };
            mat.SetColor("_Tint", new Color(0.2f, 0.15f, 0.1f));
            mat.SetFloat("_Fork", 0f); mat.SetFloat("_Fade", 0f); mat.SetFloat("_Translucency", 0f);
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            p.rope = mr;
        }

        /// <summary>The halyard's foot, world: the spanker's clew (or the taffrail).</summary>
        Vector3 HalyardFoot(Pennant p) =>
            (p.halyardOnSpars ? p.mast.pivot : transform).TransformPoint(p.halyardFoot);

        /// <summary>
        /// #209: the way the ensign's hoist stands, foot to peak, world (no halyard: plumb). Every column of the cloth
        /// stands this way, the whole length of the fly: the flag slants as it droops (a parallelogram), it is never
        /// turned square to its upper edge. Turned (as it was over the first 0.35 of the fly), the columns' feet ran
        /// back faster than their heads ran out, and the cloth lapped over itself: 8-9 columns of 32 in any wind up to
        /// 3 m/s, on every ship (the user: "nearly all the flags are broken").
        /// </summary>
        Vector3 HoistUp(Pennant p) => p.halyard ? (p.pos[0] - HalyardFoot(p)).normalized : Vector3.up;

        /// <summary>The exposed halyard as a thin tube, drawn from the hoist to the foot.</summary>
        void WriteHalyard(Pennant p, Vector3 fromWS)
        {
            const int Sides = 6;
            const float Radius = 0.03f;
            Vector3 foot = HalyardFoot(p);
            Vector3 axis = (foot - fromWS).normalized;
            Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 v = Vector3.Cross(axis, u);
            var toLocal = p.rope.transform.worldToLocalMatrix;
            for (int k = 0; k < Sides; k++)
            {
                float angle = k * Mathf.PI * 2f / Sides;
                Vector3 offset = (u * Mathf.Cos(angle) + v * Mathf.Sin(angle)) * Radius;
                p.ropeVerts[k] = toLocal.MultiplyPoint3x4(fromWS + offset);
                p.ropeVerts[k + Sides] = toLocal.MultiplyPoint3x4(foot + offset);
            }
            p.ropeMesh.vertices = p.ropeVerts;
            p.ropeMesh.RecalculateBounds();
            p.ropeMesh.RecalculateNormals();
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
            if (wind == null) return;   // no wind yet: nothing to fly in (it comes up in the first frames)
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            float every = settling < SettleTime ? 0f : MoveEvery(SailingGame.Core.Looks.ViewDistance(transform.position));
            settling += dt;   // capped as dt: a long loading frame does not use the settling up
            float t = Time.time;
            for (int k = 0; k < pennants.Length; k++)
            {
                var p = pennants[k];
                if (p.root == null) continue;
                // Falls with the mast; hidden once it lies over the side, shown again as it is hauled up
                bool down = masts.IsLying(p.mastIndex);
                if (p.renderer.enabled == down) { p.renderer.enabled = !down; p.started = false; if (p.rope != null) p.rope.enabled = !down; }
                if (down) continue;
                if (p.started && !p.renderer.isVisible) continue;
                if (p.started && cam != null && (cam.transform.position - p.root.position).sqrMagnitude > updateDistance * updateDistance) continue;
                // Far off, not every frame: between two moves the cloth rides with its mast (the mesh is the truck's child)
                p.due += dt;
                if (p.started && p.due < every) continue;
                using (var sim = SailingGame.Core.PerfTimer.Measure("Pennants.Sim")) Simulate(p, wind, Mathf.Min(p.due, 0.1f), t);
                using (var write = SailingGame.Core.PerfTimer.Measure("Pennants.Write")) Write(p, t);
                // while she settles each gets its own share of the wait, so that they do not all move in one frame
                p.due = settling < SettleTime ? Mathf.Repeat(p.seed, 1f) * MoveEvery(float.MaxValue) : 0f;
            }
        }

        /// <summary>#253: how often a flag moves, s, by how far she looks: every frame to 150 m, 30 times a second to 400 m, 15 beyond.</summary>
        static float MoveEvery(float view) => view < 150f ? 0f : view < 400f ? 1f / 30f : 1f / 15f;

        float settling;
        float bow = 1f;   // +1: her bow is +z
        ShipSails sailsRef;

        /// <summary>
        /// #207 (the user: the ensign's lower corner came through the spanker): how far off the spanker's own plane a
        /// point beside it must be, m — the canvas's belly there (its shape as SailShapeJob.Gaff makes it, by where the
        /// point is on the sail: u from the mast to the leech, v from the gaff to the boom) + SpankerMargin; 0 clear of
        /// the sail (abaft the leech it fades over LeechGap, so the hoist is never moved). A smooth shape fixed to the
        /// ship, not the rippling canvas itself (pushing off that jerked the flag).
        /// </summary>
        float OffSpanker(Pennant p, Vector3 l, float belly)
        {
            float u = 0.5f, v = 0.5f, chord = 1f, height = 1f;
            for (int k = 0; k < 2; k++)
            {
                float uc = Mathf.Clamp01(u);
                float yt = Mathf.Lerp(p.g1.y, p.g2.y, uc), yb = Mathf.Lerp(p.g0.y, p.g3.y, uc);
                height = Mathf.Max(yt - yb, 0.5f);
                v = (yt - l.y) / height;
                float vc = Mathf.Clamp01(v);
                float zm = Mathf.Lerp(p.g1.z, p.g0.z, vc), zl = Mathf.Lerp(p.g2.z, p.g3.z, vc);
                chord = Mathf.Max(Mathf.Abs(zl - zm), 0.5f);
                u = (l.z - zm) / (zl - zm >= 0f ? chord : -chord);
            }
            float fade = u > 1f ? 1f - (u - 1f) * chord / LeechGap : u < 0f ? 1f + u * chord : 1f;
            if (v < 0f) fade *= 1f + v * height / 0.7f;
            else if (v > 1f) fade *= 1f - (v - 1f) * height / 0.7f;
            if (fade <= 0f) return 0f;
            float u1 = Mathf.Clamp01(u), v1 = Mathf.Clamp01(v);
            float profile = (0.75f * Mathf.Sin(Mathf.PI * u1) + 0.25f * u1) * Mathf.Sin(Mathf.PI * Mathf.Lerp(0.08f, 0.92f, v1));
            return Mathf.Min(fade, 1f) * (belly * profile + SpankerMargin);
        }

        void Simulate(Pennant p, WindSystem wind, float dt, float t)
        {
            if (settling < SettleTime) p.started = false;   // #207: straight to where the wind puts it, no lag yet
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
            if (p.isEnsign)
            {
                d.y = 0f;
                d = d.sqrMagnitude > 1e-6f ? d.normalized : (p.started ? p.lastDir : transform.forward);
                d = SteerEnsign(p, d, v, dt);
            }
            p.lastDir = d;
            Vector3 side = Vector3.Cross(Vector3.up, d).normalized;

            // Droop: hangs straight down in a calm, streams out flat in a gale; the tail hangs a little more
            float droop0 = Mathf.Atan(droop / Mathf.Max(v * v, 0.01f));
            float maxDroop = 1.5f;
            if (p.isEnsign)
            {
                maxDroop = EnsignMaxDroop * Mathf.Deg2Rad;
                if (p.halyard)
                {
                    // the hoist leans the way the flag streams (the leech raked aft, the flag aft): droop less, the cloth
                    // stays EnsignOffHoist off its hoist
                    Vector3 down = (HalyardFoot(p) - root).normalized;
                    float lean = Mathf.Atan2(-down.y, Vector3.Dot(down, d));   // the hoist below level, toward the fly (90° = plumb)
                    maxDroop = Mathf.Clamp(lean - EnsignOffHoist * Mathf.Deg2Rad, 0.15f, maxDroop);
                }
            }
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
            if (p.isEnsign) amp *= EnsignSwing;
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
                    float a = Mathf.Min(droop0 * (0.6f + 0.8f * s), maxDroop);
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
            Vector3 hoist = p.isEnsign ? HoistUp(p) : Vector3.up;
            Relax(p, d, seg, hoist);
            if (p.isEnsign)
            {
                // out of the sails' wedge, then the walk again so the push spreads along the cloth instead of a crease
                for (int i = 1; i < n; i++) p.pos[i] = OutOfWedge(p, root, p.pos[i]);
                Relax(p, d, seg, hoist);
            }
            p.started = true;
        }

        /// <summary>
        /// The cloth doesn't stretch: from the mast, every segment back to its length; an ensign's also bends at most
        /// <see cref="EnsignMaxBend"/> from the one before (#207), and its upper edge never runs nearer the hoist's line
        /// than <see cref="EnsignOffHoist"/> (#209: the lag and the push out of the wedge could lay it along the hoist,
        /// and the cloth, whose columns stand along the hoist, was squeezed flat).
        /// </summary>
        void Relax(Pennant p, Vector3 d, float seg, Vector3 hoist)
        {
            int n = p.segs + 1;
            float maxBend = EnsignMaxBend * Mathf.Deg2Rad;
            float maxAlong = Mathf.Cos(EnsignOffHoist * Mathf.Deg2Rad), minOff = Mathf.Sin(EnsignOffHoist * Mathf.Deg2Rad);
            Vector3 prev = Vector3.zero;
            for (int i = 1; i < n; i++)
            {
                Vector3 e = p.pos[i] - p.pos[i - 1];
                float l = e.magnitude;
                Vector3 dir = l > 1e-5f ? e / l : d;
                if (p.isEnsign && i > 1) dir = Vector3.RotateTowards(prev, dir, maxBend, 0f);
                if (p.isEnsign)
                {
                    float along = Vector3.Dot(dir, hoist);
                    if (Mathf.Abs(along) > maxAlong)
                    {
                        Vector3 off = dir - hoist * along;
                        if (off.sqrMagnitude < 1e-8f) off = d - hoist * Vector3.Dot(d, hoist);
                        if (off.sqrMagnitude < 1e-8f) off = transform.right;
                        dir = off.normalized * minOff + hoist * (Mathf.Sign(along) * maxAlong);
                    }
                }
                prev = dir;
                p.pos[i] = p.pos[i - 1] + dir * seg;
            }
        }

        /// <summary>
        /// Forward of the peak the ensign keeps out of a wedge round the ship's middle line (the spanker, the mizzen's
        /// sails): a point there is pushed out sideways to the ensign's side. Catches what the lag and the waves carry
        /// in, the direction alone (SteerEnsign) did not (the user: it still went into the sails a little).
        /// </summary>
        Vector3 OutOfWedge(Pennant p, Vector3 root, Vector3 point)
        {
            Vector3 l = transform.InverseTransformDirection(point - root);
            float ahead = l.z * bow;
            if (ahead <= 0f) return point;
            float need = ahead * Mathf.Tan(EnsignWedgeAngle * Mathf.Deg2Rad);
            float side = p.yaw < 180f ? 1f : -1f;
            if (l.x * side >= need) return point;
            l.x = need * side;
            return root + transform.TransformDirection(l);
        }

        /// <summary>
        /// The way the ensign streams. It flies from the gaff's peak, and forward of it, in the ship's middle line, are the
        /// spanker and the mizzen's sails: with the wind from astern it would blow into them. So it never points nearer the
        /// bow than <see cref="EnsignClearAngle"/>: it streams out beside the sails, on the side the wind leans to (held
        /// until the wind clearly leans the other way, <see cref="EnsignSideFlip"/>).
        /// #207: the way is kept as an angle from her bow, 60..300°, and turned inside that range only — so from one side
        /// of the sails to the other it goes round the stern, never across the bow through the canvas (it did: the old
        /// swing went straight over the bow, through the spanker). It turns over ~1 s in a breeze, slower and slower toward
        /// a calm (the user: "with no wind or nearly none the ensign flogs very hard"), at most EnsignTurnSpeed.
        /// </summary>
        Vector3 SteerEnsign(Pennant p, Vector3 d, float v, float dt)
        {
            Vector3 l = transform.InverseTransformDirection(d);
            l.y = 0f;
            float want = p.yaw;
            if (l.sqrMagnitude > 1e-6f)
            {
                l.Normalize();
                if (l.x > EnsignSideFlip) p.side = 1f;
                else if (l.x < -EnsignSideFlip) p.side = -1f;
                else if (p.side == 0f) p.side = (StableHash(name) & 1) == 0 ? 1f : -1f;
                want = Mathf.Repeat(Mathf.Atan2(l.x, l.z * bow) * Mathf.Rad2Deg, 360f);   // 0 = her bow, 90 = to starboard
                if (want < EnsignClearAngle || want > 360f - EnsignClearAngle)
                    want = p.side > 0f ? EnsignClearAngle : 360f - EnsignClearAngle;
            }
            else if (!p.started) want = 180f;
            if (!p.started) { p.yaw = want; p.yawVel = 0f; }
            else
            {
                float time = Mathf.Lerp(6f, 0.5f, Mathf.InverseLerp(0.3f, 4f, v));
                p.yaw = Mathf.Clamp(Mathf.SmoothDamp(p.yaw, want, ref p.yawVel, time, EnsignTurnSpeed, dt), EnsignClearAngle, 360f - EnsignClearAngle);
            }
            float a = p.yaw * Mathf.Deg2Rad;
            Vector3 world = transform.TransformDirection(new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a) * bow));
            world.y = 0f;
            return world.sqrMagnitude > 1e-6f ? world.normalized : d;
        }

        void Write(Pennant p, float time)
        {
            int n = p.segs + 1, r = p.rows + 1;
            var verts = p.verts;
            var normals = p.normals;
            var toLocal = p.root.worldToLocalMatrix;
            Vector3 prevW = Vector3.up, prevN = transform.right;
            // #207: the ensign's hoist runs down its halyard (the spanker's leech + LeechGap); #209: and every column of
            // the cloth stands the same way, to the fly (HoistUp)
            Vector3 halyUp = p.isEnsign ? HoistUp(p) : Vector3.up;
            float foldK = 2f * Mathf.PI / Mathf.Max(EnsignFoldLength * p.length, 0.5f);
            float foldMax = Mathf.Min(EnsignFoldDepth * p.length, 0.4f);
            // #207: beside the spanker every column of the ensign is moved out sideways, whole, past the canvas's belly
            bool offSail = p.isEnsign && p.gaffSail >= 0 && sailsRef != null;
            float belly = offSail ? sailsRef.GaffBellyNow(p.gaffSail) : 0f;
            float flagSide = p.yaw < 180f ? 1f : -1f;
            var toShip = transform.worldToLocalMatrix;
            Vector3 outW = transform.right * flagSide;
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)p.segs;
                Vector3 tangent = i < n - 1 ? p.pos[i + 1] - p.pos[i] : p.pos[i] - p.pos[i - 1];
                tangent.Normalize();
                // Across the ribbon: as near to up as the line along it allows (a hanging pennant: toward the wind),
                // keeping the same side as the previous point
                Vector3 across;
                if (p.isEnsign) across = halyUp;
                else
                {
                    across = Vector3.up - tangent * Vector3.Dot(Vector3.up, tangent);
                    // nearly along the line (it hangs straight down): the previous point's
                    if (across.sqrMagnitude < 1e-4f) across = prevW - tangent * Vector3.Dot(prevW, tangent);
                    across.Normalize();
                    if (Vector3.Dot(across, prevW) < 0f) across = -across;
                }
                prevW = across;
                Vector3 normal = Vector3.Cross(tangent, across);
                // how square the cloth stands to its hoist here: 1 streaming out, less the more it slants
                float square = normal.magnitude;
                normal = square > 1e-4f ? normal / square : prevN;
                prevN = normal;
                float half = p.width * Mathf.Lerp(1f, p.taper, s) * 0.5f;
                // The hoist is lashed to the mast (the ensign: to its halyard) from the truck down: the middle line runs
                // half the hoist below it
                Vector3 c = p.pos[i] - across * (p.width * 0.5f);
                if (offSail && i > 0)
                {
                    float push = 0f;
                    for (int j = 0; j <= 2; j++)
                    {
                        Vector3 l = toShip.MultiplyPoint3x4(c + across * ((j - 1) * half));
                        push = Mathf.Max(push, OffSpanker(p, l, belly) - (l.x - p.g2.x) * flagSide);
                    }
                    c += outW * push;
                }
                Vector3 nl = toLocal.MultiplyVector(normal);
                // An ensign's field ripples out of its plane too: slanting waves running to the fly, none at the hoist
                float rip = p.isEnsign ? ensignRipple * p.width * s * p.calm : 0f;
                float x = s * p.length;
                // #209: slanting, the flag is narrower than its cloth is long: what is left over gathers into soft folds
                // along the hoist, the deeper the more it droops (a sine of depth A and length L takes up (pi A / L)^2
                // of its length); none at the hoist, deeper toward the foot
                float fold = 0f;
                if (p.isEnsign && ensignFolds)
                {
                    float spare = Mathf.Min(1f / Mathf.Max(square, 0.3f) - 1f, 0.5f);
                    fold = Mathf.Min(0.6f * Mathf.Sqrt(Mathf.Max(spare, 0f)) / foldK * 2f, foldMax) * Mathf.SmoothStep(0f, 1f, s / 0.25f);
                }
                for (int j = 0; j < r; j++)
                {
                    float f = j / (float)p.rows;
                    Vector3 q = c + across * ((f * 2f - 1f) * half);
                    if (rip > 0f) q += normal * (rip * Mathf.Sin(p.k * 1.3f * x - p.ph4 + f * 2.6f + p.seed));
                    if (fold > 0f)
                    {
                        float ph = foldK * x - 0.3f * p.ph3 + 0.9f * f + 1.9f * p.seed;
                        q += normal * (fold * Mathf.Lerp(1f, 0.55f, f) * (Mathf.Sin(ph) + 0.35f * Mathf.Sin(2.3f * ph + 1.7f)));
                    }
                    verts[i * r + j] = toLocal.MultiplyPoint3x4(q);
                    normals[i * r + j] = nl;
                }
            }
            p.mesh.vertices = verts;
            if (p.isEnsign)
            {
                // #250, measured in a fleet battle: 0.03 ms a frame for all the ensigns. Normals reckoned here from the
                // grid cost 0.13 ms and stood up to 25° off at the folds: Unity's own stay
                using var perf = SailingGame.Core.PerfTimer.Measure("Pennants.Normals");
                p.mesh.RecalculateNormals();
            }
            else p.mesh.normals = normals;
            if (p.halyard) WriteHalyard(p, p.pos[0] - halyUp * p.width);
        }

        /// <summary>
        /// #209, for -captureEnsign: the ensign's shape as it was last drawn — how many of its columns lap over the one
        /// before (the foot of the cloth running back against its head: the fold the user saw; must be 0), the cloth's
        /// drawn area as a share of its own, and the smallest angle between its upper edge and its hoist, degrees.
        /// </summary>
        public bool EnsignShape(out int lapped, out float area, out float offHoist)
        {
            lapped = 0; area = 0f; offHoist = 180f;
            foreach (var p in pennants)
            {
                if (!p.isEnsign || p.verts == null) continue;
                int r = p.rows + 1;
                for (int i = 0; i < p.segs; i++)
                {
                    Vector3 h0 = p.verts[i * r + p.rows], h1 = p.verts[(i + 1) * r + p.rows];   // the upper edge
                    Vector3 f0 = p.verts[i * r], f1 = p.verts[(i + 1) * r];                     // the foot
                    if (Vector3.Dot(f1 - f0, h1 - h0) < 0f) lapped++;
                    area += 0.5f * (Vector3.Cross(h1 - h0, f0 - h0).magnitude + Vector3.Cross(f1 - f0, h1 - f1).magnitude);
                    offHoist = Mathf.Min(offHoist, Vector3.Angle(h1 - h0, f0 - h0));
                }
                area /= p.length * p.width;
                return true;
            }
            return false;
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
            if (flag)
            {
                mat.SetFloat("_Fork", 0f);   // a rectangle: no swallow tail
                mat.SetFloat("_Fade", 0f);   // #205: the ensigns' wear is in the design itself (compose_flags.py cloth)
                // #205, the user: "I still don't see the cloth": at a fighting distance the weave is under a pixel, so
                // the cloth shows in the light — wrinkles and creases, and wool's sheen
                mat.SetFloat("_Wrinkle", EnsignWrinkle);
                mat.SetFloat("_Sheen", EnsignSheen);
            }
            designMaterials[tex] = mat;
            return mat;
        }

        void OnDestroy()
        {
            foreach (var p in pennants) if (p.mesh != null) Destroy(p.mesh);
        }
    }
}
