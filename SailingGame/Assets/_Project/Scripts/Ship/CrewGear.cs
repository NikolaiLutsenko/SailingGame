using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    /// <summary>Staffs, ropes, a cartridge, a shot: rods and balls of three plain materials, all of a ship in a few instanced draws.</summary>
    public class CrewGear
    {
        public const int Wood = 0, Hemp = 1, Iron = 2;
        static readonly Color[] Colours = { new Color(0.30f, 0.21f, 0.13f), new Color(0.62f, 0.54f, 0.40f), new Color(0.07f, 0.07f, 0.075f) };
        public enum Shape { Heap, Hank }        // rope that lies always the same: loose on the deck, hung on a pin
        static Mesh rod, ball;
        static readonly Mesh[] shapes = new Mesh[2];
        static readonly Material[] materials = new Material[3];
        readonly List<Matrix4x4>[] rods = { new List<Matrix4x4>(), new List<Matrix4x4>(), new List<Matrix4x4>() };
        readonly List<Matrix4x4> balls = new List<Matrix4x4>();
        readonly List<Matrix4x4>[] rope = { new List<Matrix4x4>(), new List<Matrix4x4>() };   // by Shape
        readonly List<GameObject> objects = new List<GameObject>();
        Matrix4x4[] buffer = new Matrix4x4[64];

        public void Clear() { foreach (var l in rods) l.Clear(); foreach (var l in rope) l.Clear(); balls.Clear(); }

        public void Rod(Vector3 a, Vector3 b, float radius, int material)
        {
            Vector3 d = b - a; float len = d.magnitude;
            if (len < 1e-4f) return;
            rods[material].Add(RodMatrix(a, d, len, radius));
        }

        /// <summary>A rope that lies in this shape, at a point of the place, drawn as one mesh: rod by rod a seaman's rope cost
        /// as much as his pose, and that every frame (#257).</summary>
        public void Rope(Shape shape, CrewPlace place, Vector3 at) => rope[(int)shape].Add(Axes(place.right, place.up, place.outw, place.W(at)));

        /// <summary>The space with these three axes at this point.</summary>
        public static Matrix4x4 Axes(Vector3 x, Vector3 y, Vector3 z, Vector3 at)
        {
            var m = new Matrix4x4();
            m.m00 = x.x; m.m10 = x.y; m.m20 = x.z; m.m01 = y.x; m.m11 = y.y; m.m21 = y.z;
            m.m02 = z.x; m.m12 = z.y; m.m22 = z.z; m.m03 = at.x; m.m13 = at.y; m.m23 = at.z; m.m33 = 1f;
            return m;
        }

        /// <summary>The rod mesh from a along d, len long: up turned to d the short way, written out (no call to Unity).</summary>
        public static Matrix4x4 RodMatrix(Vector3 a, Vector3 d, float len, float radius)
        {
            Vector3 n = d / len;
            if (n.y < -0.999f) return Matrix4x4.TRS(a, Quaternion.FromToRotation(Vector3.up, n), new Vector3(radius, len, radius));
            float k = 1f / (1f + n.y);
            return Axes(new Vector3(1f - n.x * n.x * k, -n.x, -n.x * n.z * k) * radius, d, new Vector3(-n.x * n.z * k, -n.z, 1f - n.z * n.z * k) * radius, a);
        }

        // ---- the shapes, in the space of a place: m to the right, up, to the pin

        const float RopeThick = 0.013f;
        static Vector3 HeapPoint(int i)
        {
            if (i == 0) return Vector3.zero;
            float a = i * Mathf.PI / 5.5f, r = 0.17f - 0.02f * Mathf.Sin(i * 1.7f) - 0.0025f * i;
            return new Vector3(r * Mathf.Cos(a), 0.0015f * i, r * Mathf.Sin(a));
        }

        static Mesh ShapeMesh(Shape shape)
        {
            var parts = new List<Matrix4x4>();
            void Line(Vector3 a, Vector3 b) => parts.Add(RodMatrix(a, b - a, (b - a).magnitude, RopeThick));
            if (shape == Shape.Heap) for (int i = 1; i <= 22; i++) Line(HeapPoint(i - 1), HeapPoint(i));
            else
                // long narrow loops
                for (int i = -1; i <= 1; i++)
                {
                    Vector3 top = new Vector3(0.02f * i, 0.02f, -0.04f), l = new Vector3(-0.07f + 0.02f * i, -0.40f, -0.05f), r = new Vector3(0.07f + 0.02f * i, -0.42f, -0.05f);
                    Line(top, l); Line(l, r); Line(r, top);
                }
            var v = new List<Vector3>(); var nrm = new List<Vector3>(); var tri = new List<int>();
            Vector3[] rv = rod.vertices, rn = rod.normals; int[] rt = rod.triangles;
            foreach (var m in parts)
            {
                int first = v.Count;
                // along the rod a normal stays, across it the rod is no thicker one way than the other
                for (int i = 0; i < rv.Length; i++) { v.Add(m.MultiplyPoint3x4(rv[i])); nrm.Add((m.MultiplyVector(new Vector3(rn[i].x, 0f, rn[i].z)) / RopeThick + (Vector3)m.GetColumn(1).normalized * rn[i].y).normalized); }
                foreach (int i in rt) tri.Add(first + i);
            }
            var mesh = new Mesh { name = "CrewRope" + shape, hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(v); mesh.SetNormals(nrm); mesh.SetTriangles(tri, 0); mesh.RecalculateBounds();
            return mesh;
        }

        public void Ball(Vector3 at, float radius) => balls.Add(Matrix4x4.TRS(at, Quaternion.identity, Vector3.one * radius));

        static void Ensure()
        {
            if (rod == null) { rod = CrewShadows.RodMesh(8); ball = BallMesh(8, 6); }
            for (int i = 0; i < shapes.Length; i++) if (shapes[i] == null) shapes[i] = ShapeMesh((Shape)i);
            if (materials[0] != null) return;
            var like = Resources.Load<Material>("Crew/Gunner_Mat");
            for (int i = 0; i < 3; i++)
            {
                // the figures' own material, plain: its shader is in the build for certain
                var m = like != null ? new Material(like) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
                m.name = "CrewGear" + i; m.hideFlags = HideFlags.HideAndDontSave;
                m.SetTexture("_BaseMap", Texture2D.whiteTexture); m.SetTexture("_BumpMap", Texture2D.normalTexture);
                m.SetColor("_BaseColor", Colours[i]); m.SetFloat("_Smoothness", i == Iron ? 0.35f : 0.1f);
                m.enableInstancing = true;
                materials[i] = m;
            }
        }

        public void Draw(Bounds bounds, bool asObjects)
        {
            Ensure();
            if (asObjects) { AsObjects(); return; }
            for (int i = 0; i < 3; i++) Instanced(rods[i], rod, materials[i], bounds);
            Instanced(balls, ball, materials[Iron], bounds);
            for (int i = 0; i < shapes.Length; i++) Instanced(rope[i], shapes[i], materials[Hemp], bounds);
        }

        void Instanced(List<Matrix4x4> list, Mesh mesh, Material material, Bounds bounds)
        {
            if (list.Count == 0) return;
            if (buffer.Length < list.Count) buffer = new Matrix4x4[Mathf.NextPowerOfTwo(list.Count)];
            list.CopyTo(buffer);
            var rp = new RenderParams(material) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, lightProbeUsage = LightProbeUsage.Off };
            Graphics.RenderMeshInstanced(rp, mesh, 0, buffer, list.Count);
        }

        void AsObjects()
        {
            int n = 0;
            void Put(Matrix4x4 m, Mesh mesh, Material material)
            {
                if (n == objects.Count)
                {
                    var go = new GameObject("~gear") { hideFlags = HideFlags.HideAndDontSave };
                    go.AddComponent<MeshFilter>(); go.AddComponent<MeshRenderer>();
                    objects.Add(go);
                }
                var o = objects[n++];
                o.SetActive(true);
                o.GetComponent<MeshFilter>().sharedMesh = mesh; o.GetComponent<MeshRenderer>().sharedMaterial = material;
                o.transform.SetPositionAndRotation(m.GetColumn(3), m.rotation); o.transform.localScale = m.lossyScale;
            }
            for (int i = 0; i < 3; i++) foreach (var m in rods[i]) Put(m, rod, materials[i]);
            foreach (var m in balls) Put(m, ball, materials[Iron]);
            for (int i = 0; i < shapes.Length; i++) foreach (var m in rope[i]) Put(m, shapes[i], materials[Hemp]);
            for (int i = n; i < objects.Count; i++) objects[i].SetActive(false);
        }

        public void Hide() { foreach (var o in objects) if (o != null) o.SetActive(false); }

        public void Destroy()
        {
            foreach (var o in objects) if (o != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o); }
            objects.Clear();
        }

        static Mesh BallMesh(int around, int down)
        {
            var v = new List<Vector3>(); var tri = new List<int>();
            for (int j = 0; j <= down; j++)
                for (int i = 0; i <= around; i++)
                {
                    float a = i * Mathf.PI * 2f / around, b = j * Mathf.PI / down;
                    v.Add(new Vector3(Mathf.Sin(b) * Mathf.Cos(a), Mathf.Cos(b), Mathf.Sin(b) * Mathf.Sin(a)));
                }
            for (int j = 0; j < down; j++)
                for (int i = 0; i < around; i++)
                {
                    int k = j * (around + 1) + i;
                    tri.AddRange(new[] { k, k + 1, k + around + 1, k + 1, k + around + 2, k + around + 1 });
                }
            var m = new Mesh { name = "CrewBall", hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(v); m.SetNormals(v); m.SetTriangles(tri, 0); m.RecalculateBounds();
            return m;
        }
    }
}
