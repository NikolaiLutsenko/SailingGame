using UnityEngine;

namespace SailingGame.Ocean
{
    /// <summary>
    /// TEMPORARY: a grid of fixed buoys bobbing on the waves, as landmarks to see that the ship moves.
    /// The grid wraps around the target: buoys left behind reappear ahead, so they never run out.
    /// </summary>
    public class TestBuoys : MonoBehaviour
    {
        [Tooltip("The ship; the grid wraps around it")]
        public Transform target;
        [Tooltip("Distance between buoys, m")]
        [Min(10f)] public float spacing = 60f;
        [Tooltip("Buoys per side (odd number)")]
        [Range(3, 21)] public int count = 11;

        // Drawn instanced: 3 draws for the whole grid. As 121 buoys of 3 primitives each (363 renderers with shadows)
        // they cost ~450 draw calls and ~0.25 ms a frame (perf.log sweep 2026-12-09)
        struct Part { public Mesh mesh; public Material mat; public Vector3 pos, scale; }
        Part[] parts;
        Vector2[] offsets;
        Matrix4x4[][] matrices;
        float[] heights;
        // The water under a buoy: the long and middle waves (the ripples are not height on the ocean mesh), each buoy
        // every third frame. All three cascades for every buoy every frame cost 0.25 ms (perf.log 2026-12-09)
        const int CascadesFelt = 2;

        void Start()
        {
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            var body = new Material(lit) { name = "Buoy", enableInstancing = true };
            body.SetColor("_BaseColor", new Color(1f, 0.35f, 0.05f));
            body.EnableKeyword("_EMISSION");
            body.SetColor("_EmissionColor", new Color(0.5f, 0.12f, 0.02f));
            var stripe = new Material(lit) { name = "BuoyStripe", enableInstancing = true };
            stripe.SetColor("_BaseColor", new Color(0.95f, 0.95f, 0.95f));

            parts = new[]
            {
                new Part { mesh = PrimitiveMesh(PrimitiveType.Cylinder), mat = body, pos = new Vector3(0f, 0.3f, 0f), scale = new Vector3(1.4f, 0.8f, 1.4f) },    // float
                new Part { mesh = PrimitiveMesh(PrimitiveType.Cylinder), mat = stripe, pos = new Vector3(0f, 1.6f, 0f), scale = new Vector3(0.25f, 1f, 0.25f) },  // pole
                new Part { mesh = PrimitiveMesh(PrimitiveType.Sphere), mat = body, pos = new Vector3(0f, 2.8f, 0f), scale = new Vector3(0.7f, 0.7f, 0.7f) },      // top mark
            };

            int n = count | 1;
            offsets = new Vector2[n * n];
            heights = new float[n * n];
            matrices = new Matrix4x4[parts.Length][];
            for (int p = 0; p < parts.Length; p++) matrices[p] = new Matrix4x4[n * n];
            Vector3 origin = target != null ? target.position : Vector3.zero;
            int half = n / 2;
            for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                // Offset so no buoy sits exactly on the ship's start position
                offsets[i * n + j] = new Vector2(origin.x + (i - half + 0.5f) * spacing, origin.z + (j - half + 0.5f) * spacing);
        }

        static Mesh PrimitiveMesh(PrimitiveType type)
        {
            var go = GameObject.CreatePrimitive(type);
            var mesh = go.GetComponent<MeshFilter>().sharedMesh;
            Destroy(go);
            return mesh;
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Buoys");
            if (offsets == null) return;
            var ocean = OceanFFT.Instance;
            Vector3 c = target != null ? target.position : Vector3.zero;
            float period = spacing * (count | 1);
            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), max = -min;
            for (int k = 0; k < offsets.Length; k++)
            {
                // Wrap each buoy into the window centred on the target
                Vector2 o = offsets[k];
                float x = o.x + period * Mathf.Round((c.x - o.x) / period);
                float z = o.y + period * Mathf.Round((c.z - o.y) / period);
                var pos = new Vector3(x, 0f, z);
                if (ocean == null) heights[k] = 0f;
                else if ((k + Time.frameCount) % 3 == 0 || Time.frameCount <= 3) heights[k] = ocean.GetWaterHeight(pos, CascadesFelt);
                pos.y = heights[k];
                min = Vector3.Min(min, pos);
                max = Vector3.Max(max, pos);
                for (int p = 0; p < parts.Length; p++)
                {
                    // Upright and unrotated: the scale on the diagonal, the place in the last column
                    Vector3 s = parts[p].scale, at = pos + parts[p].pos;
                    var m = Matrix4x4.identity;
                    m.m00 = s.x; m.m11 = s.y; m.m22 = s.z;
                    m.m03 = at.x; m.m13 = at.y; m.m23 = at.z;
                    matrices[p][k] = m;
                }
            }
            var bounds = new Bounds((min + max) * 0.5f, max - min + new Vector3(4f, 8f, 4f));
            for (int p = 0; p < parts.Length; p++)
            {
                var rp = new RenderParams(parts[p].mat)
                {
                    worldBounds = bounds,
                    shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On,
                    receiveShadows = true,
                    layer = gameObject.layer,
                    lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off,
                };
                Graphics.RenderMeshInstanced(rp, parts[p].mesh, 0, matrices[p], offsets.Length);
            }
        }
    }
}
