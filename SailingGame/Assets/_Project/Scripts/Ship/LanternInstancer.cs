using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    /// <summary>
    /// Draws the added lanterns (<see cref="ShipLanterns"/>) of every ship at once: one lantern model per class of ship, two
    /// instanced draws (frame, glass) however many ships and lanterns there are, plus two for the lit ones; and all the
    /// halos of all the ships in one draw. Each ship hands in her lanterns' places every frame. MECHANICS.md -> M17.15
    /// </summary>
    [DefaultExecutionOrder(200)]   // after the ships have handed in their lanterns
    public class LanternInstancer : MonoBehaviour
    {
        /// <summary>A class's lantern: the mesh (0 frame, 1 glass) and shared materials that instance.</summary>
        public class Kind
        {
            public Mesh mesh;
            public Material frame, glass, litGlass;
            public Vector3 glassAt;     // centre of the glass, from the foot
            public float glassSize;
            internal readonly List<Matrix4x4> dark = new List<Matrix4x4>(), lit = new List<Matrix4x4>();
        }

        /// <summary>One halo, as Resources/ShipLamp.shader reads it (32 bytes).</summary>
        public struct Halo
        {
            public Vector3 at;          // world
            public float radius, strength, seed;
            public float step;          // recognition lights: the place in the column
            public float size;          // of the lantern, m
        }

        const int HaloBytes = 32;
        static readonly List<Halo> halos = new List<Halo>();
        static Vector3 haloColor;
        static readonly int ColorId = Shader.PropertyToID("_Color"), HalosId = Shader.PropertyToID("_Halos");
        GraphicsBuffer haloBuffer;
        Material haloMaterial;
        MaterialPropertyBlock haloProps;

        static LanternInstancer instance;
        static readonly List<Kind> kinds = new List<Kind>();

        public static Kind Register(Kind k) { kinds.Add(k); return k; }

        public static void Draw(Kind k, in Matrix4x4 at, bool lit)
        {
            Wake();
            (lit ? k.lit : k.dark).Add(at);
        }

        public static void DrawHalo(in Halo h, Vector3 color)
        {
            Wake();
            haloColor = color;
            halos.Add(h);
        }

        static void Wake()
        {
            if (instance == null) instance = new GameObject("Lantern Instancer").AddComponent<LanternInstancer>();
        }

        void OnDestroy()
        {
            haloBuffer?.Release();
            if (haloMaterial != null) Destroy(haloMaterial);
        }

        void DrawHalos()
        {
            int n = halos.Count;
            if (n == 0) return;
            if (haloMaterial == null)
            {
                var shader = Shader.Find("SailingGame/ShipLamp");
                if (shader == null) { Debug.LogWarning("[Lanterns] shader 'SailingGame/ShipLamp' not found"); halos.Clear(); enabled = false; return; }
                haloMaterial = new Material(shader) { name = "Ship Lamps" };
                haloProps = new MaterialPropertyBlock();
            }
            if (haloBuffer == null || haloBuffer.count < n)
            {
                haloBuffer?.Release();
                haloBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(Mathf.Max(n, 128)), HaloBytes);
            }
            haloBuffer.SetData(halos);
            haloProps.SetBuffer(HalosId, haloBuffer);
            haloMaterial.SetVector(ColorId, haloColor);
            var bounds = new Bounds(halos[0].at, Vector3.zero);
            for (int i = 1; i < n; i++) bounds.Encapsulate(halos[i].at);
            bounds.Expand(80f);   // far off the halos and their spacing grow in metres, to stay readable in pixels
            var rp = new RenderParams(haloMaterial)
            {
                worldBounds = bounds, matProps = haloProps,
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, lightProbeUsage = LightProbeUsage.Off,
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 6, n);
            halos.Clear();
        }

        void LateUpdate()
        {
            using var perf = PerfTimer.Measure("Lanterns");
            foreach (var k in kinds)
            {
                Draw(k, k.dark, k.glass);
                Draw(k, k.lit, k.litGlass);
            }
            DrawHalos();
        }

        static void Draw(Kind k, List<Matrix4x4> at, Material glass)
        {
            if (at.Count == 0) return;
            var bounds = new Bounds(at[0].GetColumn(3), Vector3.zero);
            for (int i = 1; i < at.Count; i++) bounds.Encapsulate((Vector3)at[i].GetColumn(3));
            bounds.Expand(4f);
            for (int s = 0; s < 2; s++)
            {
                var rp = new RenderParams(s == 0 ? k.frame : glass)
                {
                    worldBounds = bounds,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = true,
                    lightProbeUsage = LightProbeUsage.Off,   // = the scene's ambient probe, as the guns (CannonInstancer)
                };
                Graphics.RenderMeshInstanced(rp, k.mesh, s, at);
            }
            at.Clear();
        }
    }
}
