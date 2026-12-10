using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ocean
{
    /// <summary>
    /// Generates the ocean mesh: a polar grid that is dense near the center and grows
    /// exponentially toward the horizon. In play mode it follows the main camera
    /// (snapped to a grid step to reduce vertex swimming).
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class OceanSurface : MonoBehaviour
    {
        [Tooltip("Vertices per ring. Also defines how fast rings grow (keeps cells roughly square)")]
        [Range(32, 2048)] public int segments = 768;
        [Tooltip("Radius of the evenly spaced central disc, meters")]
        [Min(1f)] public float innerRadius = 8f;
        [Range(1, 128)] public int innerRings = 32;
        [Tooltip("Ocean extends to this distance, meters")]
        [Min(10f)] public float outerRadius = 6000f;
        [Tooltip("Past the dense mesh a few flat rings carry the sea on to this distance, the horizon, meters")]
        [Min(10f)] public float horizonRadius = 200000f;

        [Header("Follow")]
        [Tooltip("Camera to follow in play mode. Empty = Camera.main")]
        public Camera targetCamera;
        [Min(0.01f)] public float snapStep = 2f;

        Mesh mesh;
        bool dirty = true;

        void OnEnable()
        {
            dirty = true;
            Rebuild();
            var mr = GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
        }

        void OnDisable()
        {
            if (mesh != null) DestroyImmediate(mesh);
            mesh = null;
        }

        void OnValidate() => dirty = true;

        void Update()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("OceanSurface");
            if (dirty) Rebuild();
        }

        void LateUpdate()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("OceanSurface");
            if (!Application.isPlaying) return;
            Camera cam = targetCamera != null ? targetCamera : Camera.main;
            if (cam == null) return;
            Vector3 c = cam.transform.position;
            Vector3 pos = transform.position;
            pos.x = Mathf.Round(c.x / snapStep) * snapStep;
            pos.z = Mathf.Round(c.z / snapStep) * snapStep;
            transform.position = pos;
        }

        void Rebuild()
        {
            dirty = false;
            if (mesh == null)
            {
                mesh = new Mesh { name = "OceanSurface", hideFlags = HideFlags.DontSave, indexFormat = IndexFormat.UInt32 };
            }

            var radii = new List<float>();
            for (int r = 1; r <= innerRings; r++) radii.Add(innerRadius * r / innerRings);
            float growth = Mathf.Exp(2f * Mathf.PI / segments);
            float radius = innerRadius;
            while (radius < outerRadius)
            {
                radius = Mathf.Min(radius * growth, outerRadius);
                radii.Add(radius);
            }
            // To the horizon: a handful of rings. Past the far plane the shader pins their depth to it; the rings just
            // past it keep that depth close to the true one, so far islands are not cut at the waterline
            float reach = outerRadius;
            foreach (float scale in new[] { 1.33f, 1.6f, 2f, 2.7f })
                if (outerRadius * scale < horizonRadius) radii.Add(reach = outerRadius * scale);
            if (horizonRadius > reach) radii.Add(reach = horizonRadius);

            var verts = new List<Vector3>(1 + radii.Count * segments) { Vector3.zero };
            foreach (float r in radii)
            {
                for (int j = 0; j < segments; j++)
                {
                    float a = j * 2f * Mathf.PI / segments;
                    verts.Add(new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r));
                }
            }

            var tris = new List<int>(segments * 3 + (radii.Count - 1) * segments * 6);
            for (int j = 0; j < segments; j++)
            {
                tris.Add(0);
                tris.Add(1 + (j + 1) % segments);
                tris.Add(1 + j);
            }
            for (int k = 0; k < radii.Count - 1; k++)
            {
                int ring0 = 1 + k * segments;
                int ring1 = ring0 + segments;
                for (int j = 0; j < segments; j++)
                {
                    int jn = (j + 1) % segments;
                    int a = ring0 + j, b = ring0 + jn, c = ring1 + j, d = ring1 + jn;
                    tris.Add(a); tris.Add(b); tris.Add(c);
                    tris.Add(b); tris.Add(d); tris.Add(c);
                }
            }

            mesh.Clear();
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            var normals = new Vector3[verts.Count];
            for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.up;
            mesh.normals = normals;
            // Waves displace vertices in the shader: make bounds generous so it is never culled.
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(reach * 2f, 200f, reach * 2f));

            GetComponent<MeshFilter>().sharedMesh = mesh;
            // Lets the shader pick the displacement mip that the mesh can actually show
            Shader.SetGlobalFloat("_OceanVertexCellFactor", 2f * Mathf.PI / segments);
        }
    }
}
