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
        static Mesh rod, ball;
        static readonly Material[] materials = new Material[3];
        readonly List<Matrix4x4>[] rods = { new List<Matrix4x4>(), new List<Matrix4x4>(), new List<Matrix4x4>() };
        readonly List<Matrix4x4> balls = new List<Matrix4x4>();
        readonly List<GameObject> objects = new List<GameObject>();
        Matrix4x4[] buffer = new Matrix4x4[64];

        public void Clear() { foreach (var l in rods) l.Clear(); balls.Clear(); }

        public void Rod(Vector3 a, Vector3 b, float radius, int material)
        {
            Vector3 d = b - a; float len = d.magnitude;
            if (len < 1e-4f) return;
            rods[material].Add(Matrix4x4.TRS(a, Quaternion.FromToRotation(Vector3.up, d / len), new Vector3(radius, len, radius)));
        }

        public void Ball(Vector3 at, float radius) => balls.Add(Matrix4x4.TRS(at, Quaternion.identity, Vector3.one * radius));

        static void Ensure()
        {
            if (rod == null) { rod = CrewShadows.RodMesh(8); ball = BallMesh(8, 6); }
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
