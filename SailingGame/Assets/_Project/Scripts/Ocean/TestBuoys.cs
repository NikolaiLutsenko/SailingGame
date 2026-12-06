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

        Transform[] buoys;
        Vector2[] offsets;

        void Start()
        {
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            var body = new Material(lit) { name = "Buoy" };
            body.SetColor("_BaseColor", new Color(1f, 0.35f, 0.05f));
            body.EnableKeyword("_EMISSION");
            body.SetColor("_EmissionColor", new Color(0.5f, 0.12f, 0.02f));
            var stripe = new Material(lit) { name = "BuoyStripe" };
            stripe.SetColor("_BaseColor", new Color(0.95f, 0.95f, 0.95f));

            int n = count | 1;
            buoys = new Transform[n * n];
            offsets = new Vector2[n * n];
            Vector3 origin = target != null ? target.position : Vector3.zero;
            int half = n / 2;
            for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                int k = i * n + j;
                // Offset so no buoy sits exactly on the ship's start position
                offsets[k] = new Vector2(origin.x + (i - half + 0.5f) * spacing, origin.z + (j - half + 0.5f) * spacing);
                buoys[k] = CreateBuoy(body, stripe, k);
            }
        }

        Transform CreateBuoy(Material body, Material stripe, int index)
        {
            var root = new GameObject($"Buoy_{index}").transform;
            root.SetParent(transform, false);

            void Part(PrimitiveType type, Vector3 pos, Vector3 scale, Material mat)
            {
                var go = GameObject.CreatePrimitive(type);
                Destroy(go.GetComponent<Collider>());
                go.transform.SetParent(root, false);
                go.transform.localPosition = pos;
                go.transform.localScale = scale;
                go.GetComponent<Renderer>().sharedMaterial = mat;
            }

            Part(PrimitiveType.Cylinder, new Vector3(0f, 0.3f, 0f), new Vector3(1.4f, 0.8f, 1.4f), body);   // float
            Part(PrimitiveType.Cylinder, new Vector3(0f, 1.6f, 0f), new Vector3(0.25f, 1f, 0.25f), stripe); // pole
            Part(PrimitiveType.Sphere, new Vector3(0f, 2.8f, 0f), new Vector3(0.7f, 0.7f, 0.7f), body);     // top mark
            return root;
        }

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("Buoys");
            if (buoys == null) return;
            var ocean = OceanFFT.Instance;
            Vector3 c = target != null ? target.position : Vector3.zero;
            float period = spacing * (count | 1);
            for (int k = 0; k < buoys.Length; k++)
            {
                // Wrap each buoy into the window centred on the target
                Vector2 o = offsets[k];
                float x = o.x + period * Mathf.Round((c.x - o.x) / period);
                float z = o.y + period * Mathf.Round((c.z - o.y) / period);
                var pos = new Vector3(x, 0f, z);
                pos.y = ocean != null ? ocean.GetWaterHeight(pos) : 0f;
                buoys[k].position = pos;
            }
        }
    }
}
