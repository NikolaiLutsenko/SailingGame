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
        const int DeepestMip = 3;
        /// <summary>#295: beyond this, m, an impostor shows its one nearest baked view, not three blended (Ryan Brucks'
        /// octahedral impostors, Fortnite: one frame far away): a third of the texture reads a pixel. A plant there is
        /// ≈ 25 px tall, a view's step 1–3 px of it.</summary>
        public const float OneFrameFrom = 1000f;   // 12 px a frame: deeper and the frames of the atlas run into one another

        RenderTexture albedo, normal;
        readonly Material capture, draw;
        readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        readonly Vector4[] bounds = new Vector4[MaxSlices];
        GraphicsBuffer buffer;
        Vector4[] cpu = new Vector4[8192], sorted = new Vector4[8192];
        ushort[] band = new ushort[4096];
        int[] bandCount = new int[Bands + 1];
        Vector3 eye;
        int count;
        /// <summary>#295: the far plants are uploaded nearest first, by distance in bands of this many metres (a counting
        /// sort, no comparisons: the list is remade only on a re-gather). The GPU then rejects a plant hidden behind the
        /// ones nearer before its pixels are shaded, instead of shading it and painting over it.</summary>
        const float BandM = 25f;
        const int Bands = 400;   // 10 km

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
                                props.SetFloat("_Clip", src.IsKeywordEnabled("_ALPHATEST_ON") || (src.HasProperty("_Leaf") && src.GetFloat("_Leaf") > 0.5f) ? 1f : 0f);   // #295: FloraFoliage marks leaves by _Leaf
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
            mpb.SetFloat("_ImpOneFrom", OneFrameFrom);
            // -impostorDebug N: 1 colour unlit, 2 normals, 3 sunlight (checking the bake in a build)
            var args = System.Environment.GetCommandLineArgs();
            for (int a = 0; a + 1 < args.Length; a++)
                if (args[a] == "-impostorDebug" && float.TryParse(args[a + 1], out float dbg)) mpb.SetFloat("_ImpDebug", dbg);
        }

        public void Begin(Vector3 camera) { count = 0; eye = camera; }

        /// <summary>A far plant: its base (world), scale, yaw (degrees) and slice.</summary>
        public void Add(float x, float y, float z, float scale, float yawDeg, int slice)
        {
            if ((count + 1) * 2 > cpu.Length) { System.Array.Resize(ref cpu, cpu.Length * 2); System.Array.Resize(ref sorted, cpu.Length); }
            if (count >= band.Length) System.Array.Resize(ref band, band.Length * 2);
            float dx = x - eye.x, dy = y - eye.y, dz = z - eye.z;
            band[count] = (ushort)Mathf.Min(Bands, (int)(Mathf.Sqrt(dx * dx + dy * dy + dz * dz) * (1f / BandM)));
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
            // counting sort by distance band, nearest first
            System.Array.Clear(bandCount, 0, bandCount.Length);
            for (int i = 0; i < count; i++) bandCount[band[i]]++;
            for (int b = 0, at = 0; b <= Bands; b++) { int c = bandCount[b]; bandCount[b] = at; at += c; }
            for (int i = 0; i < count; i++)
            {
                int to = bandCount[band[i]]++;
                sorted[to * 2] = cpu[i * 2];
                sorted[to * 2 + 1] = cpu[i * 2 + 1];
            }
            buffer.SetData(sorted, 0, 0, count * 2);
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
