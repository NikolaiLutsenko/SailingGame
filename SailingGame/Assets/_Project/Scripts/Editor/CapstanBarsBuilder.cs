using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Adds capstan bars to a model that has the capstan but not its bars (editor, at scene build time): wooden bars
    /// pushed into the drumhead all round at its height, and a swifter, the rope joining the bar ends. Any ship: the
    /// drumheads are given in the model's mesh space, measured from the model.
    /// Run after the rig builder and before ShipSurfaceBuilder (which gives the bars the ship's surface look).
    /// </summary>
    public static class CapstanBarsBuilder
    {
        public class Spec
        {
            public Vector3 drumhead;          // centre of the drumhead, mesh space
            public float drumRadius = 0.52f;
            public int bars = 12;
            public float barLength = 1.6f;    // sticking out of the drumhead, m
            public float barRadius = 0.05f;   // at the drumhead; tapers to 0.75 of it
        }

        /// <param name="meshToShip">mesh space of the model -> ship (root) space</param>
        /// <param name="meshUp">"up" axis of the model's mesh space</param>
        public static void Build(GameObject ship, Matrix4x4 meshToShip, Vector3 meshUp, Spec[] specs,
                                 string woodMaterialName, string ropeMaterialName, string assetPath)
        {
            Material wood = null, rope = null;
            foreach (var r in ship.GetComponentsInChildren<MeshRenderer>(true))
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    if (wood == null && m.name.Contains(woodMaterialName)) wood = m;
                    if (rope == null && m.name.Contains(ropeMaterialName)) rope = m;
                }
            if (wood == null || rope == null) { Debug.LogWarning("[Capstan] materials not found, no bars"); return; }

            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();
            var woodTris = new List<int>();
            var ropeTris = new List<int>();
            Vector3 up = meshToShip.MultiplyVector(meshUp).normalized;
            Vector3 side = Vector3.Cross(up, Mathf.Abs(up.z) < 0.9f ? Vector3.forward : Vector3.right).normalized;
            Vector3 side2 = Vector3.Cross(up, side);
            foreach (var s in specs)
            {
                Vector3 c = meshToShip.MultiplyPoint3x4(s.drumhead);
                var ends = new Vector3[s.bars];
                for (int i = 0; i < s.bars; i++)
                {
                    float a = (i + 0.5f) * Mathf.PI * 2f / s.bars;
                    Vector3 dir = side * Mathf.Cos(a) + side2 * Mathf.Sin(a);
                    Vector3 p0 = c + dir * (s.drumRadius - 0.08f);           // a little inside the drumhead hole
                    Vector3 p1 = c + dir * (s.drumRadius + s.barLength);
                    Tube(v, n, uv, woodTris, p0, p1, s.barRadius, s.barRadius * 0.75f, 8, up, true);
                    ends[i] = c + dir * (s.drumRadius + s.barLength - 0.1f);
                }
                for (int i = 0; i < s.bars; i++)
                    Tube(v, n, uv, ropeTris, ends[i], ends[(i + 1) % s.bars], 0.018f, 0.018f, 5, up, false);
            }

            var mesh = new Mesh { name = "CapstanBars" };
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(woodTris, 0);
            mesh.SetTriangles(ropeTris, 1);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(mesh, assetPath);

            var go = new GameObject("CapstanBars");
            go.transform.SetParent(ship.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = new[] { wood, rope };
            Debug.Log($"[Capstan] {specs.Length} capstans, bars and swifters added ({v.Count} vertices)");
        }

        /// <summary>A round tube from a to b (radius ra -> rb), its end at b capped.</summary>
        static void Tube(List<Vector3> v, List<Vector3> n, List<Vector2> uv, List<int> tris, Vector3 a, Vector3 b,
                         float ra, float rb, int segs, Vector3 up, bool capEnd)
        {
            Vector3 axis = (b - a).normalized;
            Vector3 x = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, up)) < 0.9f ? up : Vector3.right).normalized;
            Vector3 y = Vector3.Cross(axis, x);
            float len = (b - a).magnitude;
            int start = v.Count;
            for (int s = 0; s <= segs; s++)
            {
                float t = s * Mathf.PI * 2f / segs;
                Vector3 radial = x * Mathf.Cos(t) + y * Mathf.Sin(t);
                v.Add(a + radial * ra); n.Add(radial); uv.Add(new Vector2((float)s / segs * 0.3f, 0f));
                v.Add(b + radial * rb); n.Add(radial); uv.Add(new Vector2((float)s / segs * 0.3f, len));
            }
            for (int s = 0; s < segs; s++)
            {
                int i0 = start + s * 2;
                // outward winding (Unity: clockwise seen from outside)
                tris.Add(i0); tris.Add(i0 + 1); tris.Add(i0 + 2);
                tris.Add(i0 + 2); tris.Add(i0 + 1); tris.Add(i0 + 3);
            }
            if (!capEnd) return;
            int centre = v.Count;
            v.Add(b); n.Add(axis); uv.Add(new Vector2(0.5f, 0.5f));
            int ring = v.Count;
            for (int s = 0; s < segs; s++)
            {
                float t = s * Mathf.PI * 2f / segs;
                v.Add(b + (x * Mathf.Cos(t) + y * Mathf.Sin(t)) * rb); n.Add(axis);
                uv.Add(new Vector2(0.5f + 0.5f * Mathf.Cos(t), 0.5f + 0.5f * Mathf.Sin(t)) * rb * 2f);
            }
            for (int s = 0; s < segs; s++) { tris.Add(centre); tris.Add(ring + (s + 1) % segs); tris.Add(ring + s); }
        }
    }
}
