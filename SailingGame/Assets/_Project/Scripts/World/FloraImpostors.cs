using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// Far plants as impostors (MECHANICS.md M19.14). At start every palm, tree and bush variant is baked from 8 × 8
    /// directions over the upper hemisphere (hemi-octahedral grid) into one slice of two texture arrays — colour and
    /// normal — and from then on a far plant is a single camera-facing quad (FloraImpostor.shader). IslandFlora fills
    /// the list of far plants when it re-gathers (the camera moved 20 m or turned 8°), it is uploaded once, and all of
    /// them are drawn by one procedural call a frame: no per-frame matrices, two triangles a plant instead of hundreds.
    /// </summary>
    public sealed class FloraImpostors : System.IDisposable
    {
        public const int Grid = 8, Frame = 96, MaxSlices = 40;   // M19.24: 33 plants (was 18)
        const float Cutout = 0.4f;
        const int DeepestMip = 3;   // 12 px a frame: deeper and the frames of the atlas run into one another

        RenderTexture albedo, normal;
        readonly Material capture, draw;
        readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        readonly Vector4[] bounds = new Vector4[MaxSlices];
        GraphicsBuffer buffer;
        Vector4[] cpu = new Vector4[8192];
        int count;

        public bool Ok { get; private set; }
        public int Count => count;

        public FloraImpostors()
        {
            var cs = Resources.Load<Shader>("FloraImpostorCapture");
            var ds = Resources.Load<Shader>("FloraImpostor");
            if (cs == null || ds == null || !cs.isSupported || !ds.isSupported) return;
            capture = new Material(cs) { hideFlags = HideFlags.DontSave };
            draw = new Material(ds) { hideFlags = HideFlags.DontSave };
            Ok = true;
        }

        /// <summary>The baked camera's axes for the view from direction d (the shader's Basis: the same rule).</summary>
        static void Basis(Vector3 d, out Vector3 r, out Vector3 u)
        {
            Vector3 f = -d;
            Vector3 up0 = Mathf.Abs(d.y) > 0.999f ? Vector3.forward : Vector3.up;
            r = Vector3.Cross(up0, f).normalized;
            u = Vector3.Cross(f, r);
        }

        static Vector3 HemiOctDecode(Vector2 uv)
        {
            Vector2 p = uv * 2f - Vector2.one;
            float x = (p.x + p.y) * 0.5f, z = (p.x - p.y) * 0.5f;
            return new Vector3(x, 1f - Mathf.Abs(x) - Mathf.Abs(z), z).normalized;
        }

        /// <summary>Bake the plants: per slice its LOD0 mesh and its materials, one per submesh.</summary>
        public void Bake(Mesh[] meshes, Material[][] mats)
        {
            if (!Ok) return;
            int slices = Mathf.Min(meshes.Length, MaxSlices), size = Grid * Frame;
            var desc = new RenderTextureDescriptor(size, size, RenderTextureFormat.ARGB32, 0)
            {
                dimension = TextureDimension.Tex2DArray, volumeDepth = slices, useMipMap = true, autoGenerateMips = false,
                sRGB = false, msaaSamples = 1,   // colour gamma-encoded by the bake shader itself
            };
            albedo = new RenderTexture(desc) { name = "Flora impostors (colour)", hideFlags = HideFlags.DontSave, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
            normal = new RenderTexture(desc) { name = "Flora impostors (normal)", hideFlags = HideFlags.DontSave, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
            albedo.Create(); normal.Create();

            var tA = RenderTexture.GetTemporary(new RenderTextureDescriptor(size, size, RenderTextureFormat.ARGB32, 24) { sRGB = false, msaaSamples = 1 });
            var tN = RenderTexture.GetTemporary(new RenderTextureDescriptor(size, size, RenderTextureFormat.ARGB32, 24) { sRGB = false, msaaSamples = 1 });
            var cmd = new CommandBuffer { name = "Bake flora impostors" };
            var props = new MaterialPropertyBlock();
            for (int s = 0; s < slices; s++)
            {
                var mesh = meshes[s];
                if (mesh == null) continue;
                Bounds b = mesh.bounds;
                // the sphere round the plant's box, a little looser: leaves stick past the bounds' corners on no side
                float R = b.extents.magnitude * 1.02f;
                bounds[s] = new Vector4(b.center.x, b.center.y, b.center.z, R);
                for (int pass = 0; pass < 2; pass++)
                {
                    var target = pass == 0 ? tA : tN;
                    cmd.SetRenderTarget(target);
                    cmd.ClearRenderTarget(true, true, Color.clear);
                    for (int j = 0; j < Grid; j++)
                        for (int i = 0; i < Grid; i++)
                        {
                            Vector3 d = HemiOctDecode(new Vector2(i, j) / (Grid - 1));
                            Basis(d, out Vector3 r, out Vector3 u);
                            Vector3 eye = b.center + d * (R * 2f), f = -d;
                            var view = new Matrix4x4(
                                new Vector4(r.x, u.x, -f.x, 0f), new Vector4(r.y, u.y, -f.y, 0f),
                                new Vector4(r.z, u.z, -f.z, 0f),
                                new Vector4(-Vector3.Dot(r, eye), -Vector3.Dot(u, eye), Vector3.Dot(f, eye), 1f));
                            var proj = Matrix4x4.Ortho(-R, R, -R, R, R * 0.5f, R * 3.5f);
                            cmd.SetViewport(new Rect(i * Frame, j * Frame, Frame, Frame));
                            cmd.SetViewProjectionMatrices(view, proj);
                            var m = mats[s];
                            for (int sub = 0; sub < mesh.subMeshCount && sub < m.Length; sub++)
                            {
                                var src = m[sub];
                                if (src == null) continue;
                                props.Clear();
                                bool hasMap = src.HasProperty("_BaseMap");
                                var tex = hasMap ? src.GetTexture("_BaseMap") : null;
                                props.SetTexture("_BaseMap", tex != null ? tex : Texture2D.whiteTexture);
                                Vector2 sc = hasMap ? src.GetTextureScale("_BaseMap") : Vector2.one;
                                Vector2 of = hasMap ? src.GetTextureOffset("_BaseMap") : Vector2.zero;
                                props.SetVector("_BaseMap_ST", new Vector4(sc.x, sc.y, of.x, of.y));
                                props.SetColor("_BaseColor", src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : Color.white);
                                props.SetFloat("_Cutoff", src.HasProperty("_Cutoff") ? src.GetFloat("_Cutoff") : 0.5f);
                                props.SetFloat("_Clip", src.IsKeywordEnabled("_ALPHATEST_ON") ? 1f : 0f);
                                props.SetFloat("_Out", pass);
                                cmd.DrawMesh(mesh, Matrix4x4.identity, capture, sub, 0, props);   // the block is copied here
                            }
                        }
                }
                cmd.CopyTexture(tA, 0, 0, albedo, s, 0);
                cmd.CopyTexture(tN, 0, 0, normal, s, 0);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Clear();
            }
            cmd.GenerateMips(albedo);
            cmd.GenerateMips(normal);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
            RenderTexture.ReleaseTemporary(tA);
            RenderTexture.ReleaseTemporary(tN);

            mpb.SetTexture("_ImpAlbedo", albedo);
            mpb.SetTexture("_ImpNormal", normal);
            mpb.SetVectorArray("_ImpBounds", bounds);
            mpb.SetVector("_ImpParams", new Vector4(Grid, Frame, Cutout, DeepestMip));
            // -impostorDebug N: 1 colour unlit, 2 normals, 3 sunlight (checking the bake in a build)
            var args = System.Environment.GetCommandLineArgs();
            for (int a = 0; a + 1 < args.Length; a++)
                if (args[a] == "-impostorDebug" && float.TryParse(args[a + 1], out float dbg)) mpb.SetFloat("_ImpDebug", dbg);
        }

        public void Begin() => count = 0;

        /// <summary>A far plant: its base (world), scale, yaw (degrees) and slice.</summary>
        public void Add(float x, float y, float z, float scale, float yawDeg, int slice)
        {
            if ((count + 1) * 2 > cpu.Length) System.Array.Resize(ref cpu, cpu.Length * 2);
            cpu[count * 2] = new Vector4(x, y, z, scale);
            cpu[count * 2 + 1] = new Vector4(yawDeg * Mathf.Deg2Rad, slice, 0f, 0f);
            count++;
        }

        public void Upload()
        {
            if (!Ok || count == 0) return;
            if (buffer == null || buffer.count < count * 2)
            {
                buffer?.Release();
                buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(count * 2), 16);
                mpb.SetBuffer("_ImpInst", buffer);
            }
            buffer.SetData(cpu, 0, 0, count * 2);
        }

        public void Draw(int layer)
        {
            if (!Ok || count == 0 || albedo == null) return;
            var rp = new RenderParams(draw)
            {
                layer = layer,
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                matProps = mpb,
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 6, count);
        }

        public void Dispose()
        {
            buffer?.Release(); buffer = null;
            if (albedo != null) { albedo.Release(); Object.DestroyImmediate(albedo); }
            if (normal != null) { normal.Release(); Object.DestroyImmediate(normal); }
            albedo = normal = null;
            if (capture != null) Object.DestroyImmediate(capture);
            if (draw != null) Object.DestroyImmediate(draw);
            Ok = false;
        }
    }
}
