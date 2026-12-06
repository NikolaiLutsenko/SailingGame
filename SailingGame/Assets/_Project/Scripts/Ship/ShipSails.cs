using System;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.Ship
{
    /// <summary>
    /// Sails: level 0..100% (W raises, S lowers, in 2% steps while held). Setting sail is quicker than taking it in.
    /// Square sails unroll down from their yards; jibs and staysails are hoisted up their stays; the spanker opens
    /// out from the mast along the gaff. Furled bundles shrink as the canvas comes off them.
    /// Yards are braced round to the wind; every sail bellies out with the wind and flogs when it can't fill.
    /// The rig (yards, bundles, sail corners) is measured from the model by the scene builder (SailRigBuilder).
    /// Positions are in the sail's frame: the yard pivot for square sails, the ship's local space otherwise.
    /// </summary>
    [RequireComponent(typeof(ShipHull))]
    public class ShipSails : MonoBehaviour
    {
        public enum SailKind { Square, Staysail, Gaff }

        [Serializable]
        public class Sail
        {
            public string name;
            public SailKind kind;
            [Tooltip("Square: the yard pivot (the sail turns with the yard). Others: empty = the ship")]
            public Transform frame;
            [Tooltip("Square: p0 = head centre, p1 = foot centre. Staysail: p0 = tack, p1 = head, p2 = clew. " +
                     "Gaff: p0 = tack, p1 = throat, p2 = peak, p3 = clew")]
            public Vector3 p0, p1, p2, p3;
            [Tooltip("Square: half-width of the head and of the foot")]
            public float w0, w1;
            [Tooltip("Square: how much the foot bellies out (0 = held straight by the yard below, ~0.8 = free foot)")]
            public float footBelly;
            [Tooltip("The furled canvas (cut out of the model); its local Z runs along the bundle")]
            public Transform furled;
        }

        public Sail[] sails = Array.Empty<Sail>();
        [Tooltip("Yard pivots, braced round to the wind")]
        public Transform[] yards = Array.Empty<Transform>();
        public Material canvasMaterial;

        [Header("Control")]
        [Tooltip("Sail level step, 0..1 (0.02 = 2%)")]
        public float step = 0.02f;
        [Tooltip("Seconds from no sail to full sail")]
        public float setTime = 6f;
        [Tooltip("Seconds from full sail to none (taking sail in is slower)")]
        public float furlTime = 9f;
        [Range(0f, 1f)] public float startLevel = 0f;

        [Header("Yards")]
        [Tooltip("Brace angle (degrees) by angle between the bow and where the wind blows TO: 0 = running, 90 = beam, 180 = head wind")]
        public AnimationCurve braceByWind = new AnimationCurve(
            new Keyframe(0f, 0f), new Keyframe(90f, 30f), new Keyframe(125f, 55f), new Keyframe(180f, 58f));
        [Tooltip("How fast the crew braces the yards round, degrees per second")]
        public float braceSpeed = 8f;

        [Header("Look")]
        [Tooltip("Depth of a square sail's belly in a good wind, fraction of the canvas that is out (grows as the sail unrolls)")]
        public float squareBelly = 0.3f;
        [Tooltip("Depth of a fore-and-aft sail's belly, fraction of the luff length")]
        public float foreAftBelly = 0.11f;
        public int columns = 12, rows = 10;

        /// <summary>Commanded sail level, 0..1 (what the player asked for).</summary>
        public float Level { get; private set; }
        /// <summary>Actually set sail, 0..1 (follows Level at the crew's speed). Thrust uses this.</summary>
        public float Deployed { get; private set; }
        /// <summary>Current brace angle of the yards, degrees.</summary>
        public float Brace => brace;

        ShipHull hull;
        Mesh[] meshes;
        Renderer[] renderers;
        Vector3[] verts;
        Vector2[] uvs;
        float holdTimer;
        int lastDir;
        float fill = 1f, gust = 1f, leeward = 1f, brace;

        void Awake()
        {
            hull = GetComponent<ShipHull>();
            Level = Deployed = Mathf.Clamp01(startLevel);
            if (canvasMaterial == null)
            {
                canvasMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                canvasMaterial.SetColor("_BaseColor", new Color(0.88f, 0.84f, 0.74f));
                canvasMaterial.SetFloat("_Smoothness", 0.1f);
            }

            int n = (columns + 1) * (rows + 1);
            verts = new Vector3[n * 2];
            uvs = new Vector2[n * 2];
            int[] tris = BuildTriangles();
            meshes = new Mesh[sails.Length];
            renderers = new Renderer[sails.Length];
            for (int i = 0; i < sails.Length; i++)
            {
                var go = new GameObject("Sail_" + sails[i].name);
                go.transform.SetParent(sails[i].frame != null ? sails[i].frame : transform, false);
                var mesh = new Mesh { name = go.name };
                mesh.MarkDynamic();
                mesh.vertices = verts;
                mesh.uv = uvs;
                mesh.triangles = tris;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = canvasMaterial;
                meshes[i] = mesh;
                renderers[i] = r;
            }
            UpdateWind(true);
            UpdateVisuals(0f);
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Sails");
            ReadInput();
            float rate = Level > Deployed ? 1f / Mathf.Max(setTime, 0.1f) : 1f / Mathf.Max(furlTime, 0.1f);
            Deployed = Mathf.MoveTowards(Deployed, Level, rate * Time.deltaTime);
            UpdateWind(false);
            foreach (var y in yards)
                if (y != null) y.localRotation = Quaternion.AngleAxis(brace, Vector3.up);
            UpdateVisuals(Time.time);
        }

        void ReadInput()
        {
            var keyboard = Keyboard.current;
            int dir = keyboard == null ? 0 : (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0);
            if (dir == 0) { lastDir = 0; return; }
            if (dir != lastDir) holdTimer = 0f; // a fresh press steps at once
            lastDir = dir;
            // The command moves at the crew's pace, so the sails follow the keys closely
            float interval = step * (dir > 0 ? setTime : furlTime);
            holdTimer -= Time.deltaTime;
            while (holdTimer <= 0f)
            {
                holdTimer += Mathf.Max(interval, 0.01f);
                Level = Mathf.Clamp01(Mathf.Round((Level + dir * step) / step) * step);
            }
        }

        Vector3 BowLocal => new Vector3(0f, 0f, hull.bowSign);

        void UpdateWind(bool instant)
        {
            var wind = WindSystem.Instance;
            float targetFill = 1f, targetBrace = 0f, targetGust = 1f, targetLee = leeward;
            if (wind != null)
            {
                Vector3 bow = transform.TransformDirection(BowLocal);
                bow.y = 0f;
                bow = bow.sqrMagnitude > 1e-4f ? bow.normalized : Vector3.forward;
                float twa = wind.TrueWindAngle(bow);
                // Head to wind the sails can't fill: they go slack and flog
                targetFill = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(36f, 56f, twa));
                targetGust = Mathf.Clamp(wind.Speed / Mathf.Max(wind.baseSpeed, 0.1f), 0.7f, 1.4f) *
                             Mathf.Clamp(wind.baseSpeed / 8f, 0.5f, 1.2f);

                // Where the wind blows TO, in the ship's frame
                Vector3 windTo = transform.InverseTransformDirection(wind.DirectionVector);
                windTo.y = 0f;
                if (windTo.sqrMagnitude > 1e-6f)
                {
                    windTo.Normalize();
                    float off = Vector3.SignedAngle(BowLocal, windTo, Vector3.up);
                    targetBrace = Mathf.Sign(off) * braceByWind.Evaluate(Mathf.Abs(off));
                    if (Mathf.Abs(windTo.x) > 0.05f) targetLee = Mathf.Sign(windTo.x);
                }
            }
            float k = instant ? 1f : 1f - Mathf.Exp(-Time.deltaTime * 2f);
            fill = Mathf.Lerp(fill, targetFill, k);
            gust = Mathf.Lerp(gust, targetGust, k);
            leeward = Mathf.Lerp(leeward, targetLee, instant ? 1f : 1f - Mathf.Exp(-Time.deltaTime * 1.2f));
            brace = instant ? targetBrace : Mathf.MoveTowardsAngle(brace, targetBrace, braceSpeed * Time.deltaTime);
        }

        void UpdateVisuals(float time)
        {
            if (meshes == null) return;
            float d = Deployed;
            for (int i = 0; i < sails.Length; i++)
            {
                var s = sails[i];
                if (s.furled != null)
                {
                    // The bundle gets thinner as canvas comes off it; gone when the sail is fully set
                    float k = Mathf.Lerp(1f, 0.25f, d);
                    s.furled.localScale = new Vector3(k, k, 1f);
                    s.furled.gameObject.SetActive(d < 0.97f);
                }
                bool visible = d > 0.005f;
                renderers[i].enabled = visible;
                if (!visible) continue;
                switch (s.kind)
                {
                    case SailKind.Square: BuildSquare(s, d, time, i); break;
                    case SailKind.Staysail: BuildStaysail(s, d, time, i); break;
                    default: BuildGaff(s, d, time, i); break;
                }
                var mesh = meshes[i];
                mesh.vertices = verts;
                mesh.uv = uvs;
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
            }
        }

        float Slack => 1f - Mathf.Clamp01(fill);

        /// <summary>Flutter: small ripples on a full sail, wild flogging on a slack one. u, v in 0..1.</summary>
        float Flutter(float time, float u, float v, float phase, float edge)
        {
            float wave = Mathf.Sin(time * 7f + v * 6f + u * 4f + phase) * Mathf.Sin(time * 3.1f + u * 5f + phase * 0.7f);
            return wave * (0.35f * Slack + 0.05f * edge);
        }

        void SetVertex(int k, Vector3 p, Vector2 uv)
        {
            int n = (columns + 1) * (rows + 1);
            verts[k] = p; verts[k + n] = p;
            uvs[k] = uv; uvs[k + n] = uv;
        }

        void BuildSquare(Sail s, float deployed, float time, int index)
        {
            Vector3 forward = BowLocal; // in the yard's frame: braced together with the yard
            Vector3 side = Vector3.right;
            float height = Mathf.Max(s.p0.y - s.p1.y, 0.1f);
            // The belly grows with the canvas that is out: depth is a fraction of the CURRENT length of the sail
            float depth = squareBelly * height * deployed * gust;
            // While the sail comes down its foot hangs free; once fully set the sheets pull it to the yard below
            float footBelly = Mathf.Lerp(0.8f, s.footBelly, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.85f, 1f, deployed)));
            for (int r = 0; r <= rows; r++)
            {
                float v = (float)r / rows;          // 0 at the yard, 1 at the sail's current foot
                float along = v * deployed;         // how far down the full sail this row is
                Vector3 centre = Vector3.Lerp(s.p0, s.p1, along);
                float halfWidth = Mathf.Lerp(s.w0, s.w1, along);
                // Belly along the current length: none at the yard, deepest in the middle, the foot as free as it is
                float profile = (Mathf.Sin(Mathf.PI * v) + footBelly * v * v) / (1f + 0.25f * footBelly);
                for (int c = 0; c <= columns; c++)
                {
                    float u = (float)c / columns * 2f - 1f;
                    float across = 1f - u * u;
                    float belly = depth * fill * across * profile;
                    float wobble = depth * Flutter(time, u, v, index * 1.7f, v) * across * v;
                    Vector3 p = centre + side * (u * halfWidth) + forward * (belly + wobble);
                    SetVertex(r * (columns + 1) + c, p, new Vector2(u * halfWidth, -along * height));
                }
            }
        }

        void BuildStaysail(Sail s, float deployed, float time, int index)
        {
            // Hoisted up the stay: the whole triangle grows from the tack
            float luff = Vector3.Distance(s.p0, s.p1);
            float foot = Vector3.Distance(s.p0, s.p2);
            float depth = foreAftBelly * luff * gust;
            Vector3 lee = new Vector3(leeward, 0f, 0f);
            for (int r = 0; r <= rows; r++)
            {
                float t = (float)r / rows;          // 0 on the stay, 1 at the clew
                for (int c = 0; c <= columns; c++)
                {
                    float sL = (float)c / columns;  // 0 at the tack, 1 at the head
                    Vector3 onLuff = Vector3.Lerp(s.p0, s.p1, sL);
                    Vector3 p = Vector3.Lerp(onLuff, s.p2, t);
                    float profile = Mathf.Sin(Mathf.PI * Mathf.Lerp(sL, 0.5f, t)) * Mathf.Sin(Mathf.PI * Mathf.Min(t * 0.8f + 0.1f, 1f)) * (1f - t * 0.6f);
                    float belly = depth * fill * profile;
                    float wobble = depth * Flutter(time, sL, t, index * 2.3f, t);
                    p += lee * (belly + wobble);
                    p = s.p0 + (p - s.p0) * deployed;
                    SetVertex(r * (columns + 1) + c, p, new Vector2(sL * luff, t * foot) * deployed);
                }
            }
        }

        void BuildGaff(Sail s, float deployed, float time, int index)
        {
            // Opens out from the mast along the gaff and the boom
            float luff = Vector3.Distance(s.p0, s.p1);
            float head = Vector3.Distance(s.p1, s.p2);
            float depth = foreAftBelly * Mathf.Max(luff, head) * deployed * gust;
            Vector3 lee = new Vector3(leeward, 0f, 0f);
            for (int r = 0; r <= rows; r++)
            {
                float v = (float)r / rows;          // 0 at the gaff, 1 at the boom
                for (int c = 0; c <= columns; c++)
                {
                    float u = (float)c / columns * deployed; // 0 at the mast, 1 at the leech
                    Vector3 top = Vector3.Lerp(s.p1, s.p2, u);
                    Vector3 bottom = Vector3.Lerp(s.p0, s.p3, u);
                    Vector3 p = Vector3.Lerp(top, bottom, v);
                    float profile = (Mathf.Sin(Mathf.PI * u) * 0.75f + u * 0.25f) * Mathf.Sin(Mathf.PI * Mathf.Lerp(0.08f, 0.92f, v));
                    float belly = depth * fill * profile;
                    float wobble = depth * Flutter(time, u, v, index * 3.1f, u);
                    p += lee * (belly + wobble);
                    SetVertex(r * (columns + 1) + c, p, new Vector2(u * head, -v * luff));
                }
            }
        }

        int[] BuildTriangles()
        {
            int n = (columns + 1) * (rows + 1);
            var tris = new int[columns * rows * 12];
            int t = 0;
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
            {
                int a = r * (columns + 1) + c, b = a + 1, d = a + columns + 1, e = d + 1;
                // Front side
                tris[t++] = a; tris[t++] = b; tris[t++] = d;
                tris[t++] = b; tris[t++] = e; tris[t++] = d;
                // Back side: separate vertices with reversed winding, so both sides are lit correctly
                tris[t++] = a + n; tris[t++] = d + n; tris[t++] = b + n;
                tris[t++] = b + n; tris[t++] = d + n; tris[t++] = e + n;
            }
            return tris;
        }

        void OnDestroy()
        {
            if (meshes == null) return;
            foreach (var m in meshes) if (m != null) Destroy(m);
        }
    }
}
