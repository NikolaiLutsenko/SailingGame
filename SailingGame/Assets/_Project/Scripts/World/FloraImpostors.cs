using UnityEngine;
using UnityEngine.Experimental.Rendering;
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
        public const int Grid = 8, MaxSlices = 40;   // M19.24: 33 plants (was 18)
        const float Cutout = 0.4f;
        /// <summary>#355: a view's side, px — 128 a tree; 64 a bush, 15–25 px tall where its picture begins.</summary>
        readonly int frame;
        readonly int deepestMip;   // a view is 16 px there: deeper the views run into one another
        /// <summary>#295: beyond this, m, an impostor shows its one nearest baked view, not three blended (Ryan Brucks'
        /// octahedral impostors, Fortnite: one frame far away): a third of the texture reads a pixel. A plant there is
        /// ≈ 25 px tall, a view's step 1–3 px of it.</summary>
        public const float OneFrameFrom = 1000f;   // 12 px a frame: deeper and the frames of the atlas run into one another

        /// <summary>#295: the atlases as BC3, a quarter of the video memory (≈ 207 → ≈ 52 MB for 33 plants), encoded on the
        /// GPU as they are baked (BlockCompress.compute). Off (-impostorRaw, or a card that cannot): plain RGBA.</summary>
        public static bool Compress = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-impostorRaw") < 0;
        int Mips => deepestMip + 1;   // the shader reads no deeper

        Texture albedo, normal;
        readonly Material capture, draw;
        readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        readonly Vector4[] bounds = new Vector4[MaxSlices];
        readonly float[] windFlex = new float[MaxSlices];
        GraphicsBuffer buffer, rects;   // rects: the part of each baked view that is not empty (FloraBounds.compute)
        Vector4[] cpu = new Vector4[8192], sorted = new Vector4[8192];
        ushort[] band = new ushort[4096];
        int[] bandCount = new int[Bands + 1];
        Vector3 eye;
        int count, shown, castShown;   // being filled (a gather goes over several frames, #358); drawn: the last one whole
        /// <summary>#295: the far plants are uploaded nearest first, by distance in bands of this many metres (a counting
        /// sort, no comparisons: the list is remade only on a re-gather). The GPU then rejects a plant hidden behind the
        /// ones nearer before its pixels are shaded, instead of shading it and painting over it.</summary>
        const float BandM = 25f;
        const int Bands = 400;   // 10 km

        public bool Ok { get; private set; }
        public int Count => count;

        public FloraImpostors(int frame)
        {
            this.frame = frame;
            deepestMip = Mathf.Max(0, Mathf.RoundToInt(Mathf.Log(frame / 16f, 2f)));
            var cs = Resources.Load<Shader>("FloraImpostorCapture");
            var ds = Resources.Load<Shader>("FloraImpostor");
            if (cs == null || ds == null || !cs.isSupported || !ds.isSupported) return;
            capture = new Material(cs) { hideFlags = HideFlags.DontSave };
            draw = new Material(ds) { hideFlags = HideFlags.DontSave };
            Core.LandDepth.Take(draw);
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

        /// <summary>#346: the leaves' relief in the pictures (× the near leaves' own) and the dark between the twigs. The
        /// user's, in the game (2026-12-26).</summary>
        const float Relief = 1.11f, Hollow = 0.3f;
        /// <summary>#355, the user's: how much the wood in a crown is painted over by the leaves' colour (1: the twigs were gone from the
        /// picture); the forest's shade on the low parts of a plant, a share of the mesh's own.</summary>
        const float SoftWood = 0.3f, ForestShade = 0.2f;

        /// <summary>Bake the plants: per slice its LOD0 mesh and its materials, one per submesh.</summary>
        public void Bake(Mesh[] meshes, Material[][] mats, System.Func<int, bool> softWood, System.Func<int, float> flexibility)
        {
            if (!Ok) return;
            int slices = Mathf.Min(meshes.Length, MaxSlices), size = Grid * frame;
            var encoder = Compress ? Resources.Load<ComputeShader>("BlockCompress") : null;
            bool packed = encoder != null && SystemInfo.supportsComputeShaders && encoder.HasKernel("CSMain") &&
                          SystemInfo.IsFormatSupported(GraphicsFormat.RGBA_DXT5_UNorm, GraphicsFormatUsage.Sample) &&
                          SystemInfo.IsFormatSupported(GraphicsFormat.R32G32B32A32_SInt, GraphicsFormatUsage.LoadStore) &&
                          (SystemInfo.copyTextureSupport & CopyTextureSupport.RTToTexture) != 0;
            int kernel = packed ? encoder.FindKernel("CSMain") : 0;
            albedo = Atlas("Flora impostors (colour)", size, slices, packed);
            normal = Atlas("Flora impostors (normal)", size, slices, packed);
            long bytes = 0;
            for (int m = 0; m < Mips; m++) bytes += 2L * slices * (size >> m) * (size >> m) * (packed ? 1 : 4);
            Debug.Log($"[Flora] impostors: {slices} plants, {size} px ({frame} a view), {(packed ? "BC3" : "RGBA32")}, {bytes / 1048576} MB of video memory");

            // one plant at a time: baked here with its mips, then encoded (or copied) into its slice
            // (the colour gamma-encoded by the bake shader itself)
            var bake = new RenderTextureDescriptor(size, size, GraphicsFormat.R8G8B8A8_UNorm, 24)
            { msaaSamples = 1, useMipMap = true, autoGenerateMips = false };
            var tA = RenderTexture.GetTemporary(bake);
            var tN = RenderTexture.GetTemporary(bake);
            var tD = RenderTexture.GetTemporary(new RenderTextureDescriptor(size, size, GraphicsFormat.R16_SFloat, 24) { msaaSamples = 1 });
            var blocks = new RenderTexture[packed ? Mips : 0];
            for (int m = 0; m < blocks.Length; m++)
            {
                int side = (size >> m) / 4;
                blocks[m] = RenderTexture.GetTemporary(new RenderTextureDescriptor(side, side, GraphicsFormat.R32G32B32A32_SInt, 0)
                { enableRandomWrite = true, msaaSamples = 1 });
                blocks[m].Create();
            }
            // #351: the whole view until measured (and where it cannot be)
            var measure = Resources.Load<ComputeShader>("FloraBounds");
            bool measured = measure != null && SystemInfo.supportsComputeShaders && measure.HasKernel("CSMain");
            int measureKernel = measured ? measure.FindKernel("CSMain") : 0;
            var none = new uint[MaxSlices * Grid * Grid * 5];
            for (int k = 0; k < none.Length; k += 5) { none[k] = none[k + 2] = measured ? (uint)frame : 0u; none[k + 1] = none[k + 3] = measured ? 0u : (uint)frame - 1; }
            rects = new GraphicsBuffer(GraphicsBuffer.Target.Structured, none.Length, 4);
            rects.SetData(none);
            if (!measured) Debug.LogWarning("[Flora] FloraBounds missing (Resources): the impostors' quads are not trimmed");
            var cmd = new CommandBuffer { name = "Bake flora impostors" };
            var props = new MaterialPropertyBlock();
            for (int s = 0; s < slices; s++)
            {
                var mesh = meshes[s];
                if (mesh == null) continue;
                windFlex[s] = flexibility(s);
                Bounds b = mesh.bounds;
                // the sphere round the plant's box, a little looser: leaves stick past the bounds' corners on no side
                float R = b.extents.magnitude * 1.02f;
                bounds[s] = new Vector4(b.center.x, b.center.y, b.center.z, R);
                // the depth first: the colour reads it for the dark between the twigs
                for (int step = 0; step < 3; step++)
                {
                    int pass = step == 0 ? 2 : step - 1;
                    cmd.SetRenderTarget(pass == 0 ? tA : pass == 1 ? tN : tD);
                    if (pass != 1) cmd.SetGlobalTexture("_FrameDepth", pass == 0 ? tD : Texture2D.blackTexture);   // never read while drawn to
                    // the normals' background is a zero normal, not black: a compressed block at a leaf's edge keeps
                    // its few colours for the directions; x lies in alpha, coded apart (FloraImpostorCapture)
                    cmd.ClearRenderTarget(true, true, pass != 1 ? Color.clear : new Color(128f / 255f, 128f / 255f, 0f, 128f / 255f));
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
                            cmd.SetViewport(new Rect(i * frame, j * frame, frame, frame));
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
                                props.SetFloat("_Invert", 1f / R);
                                props.SetFloat("_Hollow", Hollow);
                                var bump = src.HasProperty("_BumpMap") ? src.GetTexture("_BumpMap") : null;
                                if (bump != null) props.SetTexture("_BumpMap", bump);
                                props.SetFloat("_Relief", bump != null ? Relief * src.GetFloat("_BumpScale") : 0f);
                                props.SetFloat("_SoftWood", sub == 0 && m.Length > 1 && softWood != null && softWood(s) ? SoftWood : 0f);
                                cmd.DrawMesh(mesh, Matrix4x4.identity, capture, sub, 0, props);   // the block is copied here
                            }
                        }
                }
                if (measured)
                {
                    cmd.SetRenderTarget(tD);   // tA is read now
                    cmd.SetComputeTextureParam(measure, measureKernel, "_Src", tA);
                    cmd.SetComputeBufferParam(measure, measureKernel, "_Rects", rects);
                    cmd.SetComputeIntParam(measure, "_First", s * Grid * Grid * 5);
                    cmd.SetComputeIntParam(measure, "_Grid", Grid);
                    cmd.SetComputeIntParam(measure, "_Frame", frame);
                    cmd.DispatchCompute(measure, measureKernel, size / 8, size / 8, 1);
                }
                for (int t = 0; t < 2; t++)
                {
                    var from = t == 0 ? tA : tN;
                    var to = t == 0 ? albedo : normal;
                    cmd.GenerateMips(from);
                    for (int m = 0; m < Mips; m++)
                    {
                        if (!packed) { cmd.CopyTexture(from, 0, m, to, s, m); continue; }
                        int side = size >> m, groups = (side / 4 + 7) / 8;
                        cmd.SetComputeTextureParam(encoder, kernel, "_Src", from);
                        cmd.SetComputeTextureParam(encoder, kernel, "_Dst", blocks[m]);
                        cmd.SetComputeIntParam(encoder, "_SrcMip", m);
                        cmd.SetComputeIntParams(encoder, "_SrcSize", side, side);
                        cmd.DispatchCompute(encoder, kernel, groups, groups, 1);
                        cmd.CopyTexture(blocks[m], 0, 0, to, s, m);   // one 128-bit texel = one 4 × 4 block
                    }
                }
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Clear();
            }
            cmd.Release();
            foreach (var m in blocks) RenderTexture.ReleaseTemporary(m);
            RenderTexture.ReleaseTemporary(tA);
            RenderTexture.ReleaseTemporary(tN);
            RenderTexture.ReleaseTemporary(tD);

            Wear(mpb);
            mpb.SetFloat("_ImpForest", ForestShade);
            mpb.SetVector("_FloraFade", IslandFlora.FadeOf(2));
            // -impostorDebug N: 1 colour unlit, 2 normals, 3 sunlight (checking the bake in a build)
            var args = System.Environment.GetCommandLineArgs();
            for (int a = 0; a + 1 < args.Length; a++)
                if (args[a] == "-impostorDebug" && float.TryParse(args[a + 1], out float dbg)) mpb.SetFloat("_ImpDebug", dbg);
        }

        /// <summary>An empty atlas on the GPU only: no copy of it in the program's memory.</summary>
        Texture2DArray Atlas(string name, int size, int slices, bool packed)
        {
            var t = new Texture2DArray(size, size, slices, packed ? GraphicsFormat.RGBA_DXT5_UNorm : GraphicsFormat.R8G8B8A8_UNorm,
                                       TextureCreationFlags.MipChain, Mips)
            { name = name, hideFlags = HideFlags.DontSave, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
            t.Apply(false, true);
            return t;
        }

        readonly Vector4[] tints = NoTints();
        static Vector4[] NoTints() { var t = new Vector4[MaxSlices]; for (int i = 0; i < MaxSlices; i++) t[i] = Vector4.one; return t; }
        /// <summary>The pictures for a drawing with places of its own (FarBranches).</summary>
        internal void Wear(MaterialPropertyBlock p)
        {
            p.SetTexture("_ImpAlbedo", albedo);
            p.SetTexture("_ImpNormal", normal);
            p.SetBuffer("_ImpRect", rects);
            p.SetVectorArray("_ImpBounds", bounds);
            p.SetVectorArray("_ImpTint", tints);
            p.SetVector("_ImpParams", new Vector4(Grid, frame, Cutout, deepestMip));
            p.SetFloat("_ImpOneFrom", OneFrameFrom);
        }

        internal void DrawFar(MaterialPropertyBlock own, Bounds box, int shown)
        {
            own.SetVectorArray("_ImpTint", tints);
            var rp = new RenderParams(draw) { worldBounds = box, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, matProps = own };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 6, shown);
        }

        /// <summary>#333: a slice's colour × this (linear).</summary>
        public void Tint(int slice, Vector4 rgb) { tints[slice] = rgb; mpb.SetVectorArray("_ImpTint", tints); }

        public void SetFade(Vector4 fade) => mpb.SetVector("_FloraFade", fade);

        public void Begin(Vector3 camera) { count = 0; castCount = 0; eye = camera; }

        /// <summary>A far plant: its base (world), scale, yaw (degrees) and slice.</summary>
        public void Add(float x, float y, float z, float scale, float yawDeg, int slice, float seen = 1f)
        {
            if ((count + 1) * 2 > cpu.Length) { System.Array.Resize(ref cpu, cpu.Length * 2); System.Array.Resize(ref sorted, cpu.Length); }
            if (count >= band.Length) System.Array.Resize(ref band, band.Length * 2);
            float dx = x - eye.x, dy = y - eye.y, dz = z - eye.z;
            band[count] = (ushort)Mathf.Min(Bands, (int)(Mathf.Sqrt(dx * dx + dy * dy + dz * dz) * (1f / BandM)));
            cpu[count * 2] = new Vector4(x, y, z, scale);
            cpu[count * 2 + 1] = new Vector4(yawDeg * Mathf.Deg2Rad, slice, seen, windFlex[slice]);
            count++;
        }

        /// <summary>-blinkFrames (#358): says when more than a tenth of the plants of one list are not in the next, the window's change included.</summary>
        internal static bool Tell;
        System.Collections.Generic.HashSet<(int, int)> toldWas = new System.Collections.Generic.HashSet<(int, int)>(), told = new System.Collections.Generic.HashSet<(int, int)>();
        void Told()
        {
            told.Clear();
            for (int i = 0; i < count; i++) if (cpu[i * 2 + 1].z > 0.5f) told.Add((Mathf.RoundToInt(cpu[i * 2].x), Mathf.RoundToInt(cpu[i * 2].z)));
            int gone = 0, came = 0;
            foreach (var p in toldWas) if (!told.Contains(p)) gone++;
            foreach (var p in told) if (!toldWas.Contains(p)) came++;
            if (gone > 200 && gone > toldWas.Count / 10 || came > 200 && came > told.Count / 10)
                Debug.Log($"[Blink] frame {Time.frameCount}: impostors {toldWas.Count} -> {told.Count}, {gone} gone, {came} came; {Time.frameCount - IslandMap.WindowShownAt} frames after the window");
            (told, toldWas) = (toldWas, told);
        }

        /// <summary>What has been added is drawn from now on.</summary>
        public void Upload()
        {
            UploadShadows();
            if (Tell) Told();
            shown = count;
            if (!Ok || count == 0) return;
            if (buffer == null || buffer.count < count * 2)
            {
                buffer?.Release();
                buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(count * 2), 16);
                mpb.SetBuffer("_ImpInst", buffer);
            }
            buffer.SetData(sorted, 0, 0, count * 2);
        }

        /// <summary>Before Upload, in a frame of its own: by distance bands, nearest first.</summary>
        public void Sort()
        {
            System.Array.Clear(bandCount, 0, bandCount.Length);
            for (int i = 0; i < count; i++) bandCount[band[i]]++;
            for (int b = 0, at = 0; b <= Bands; b++) { int c = bandCount[b]; bandCount[b] = at; at += c; }
            for (int i = 0; i < count; i++)
            {
                int to = bandCount[band[i]]++;
                sorted[to * 2] = cpu[i * 2];
                sorted[to * 2 + 1] = cpu[i * 2 + 1];
            }
        }

        /// <summary>PerfSweep: how full the quads are, on average over the plants' views (reads the GPU back).</summary>
        public string Describe()
        {
            if (rects == null) return "no impostors";
            var r = new uint[rects.count];
            rects.GetData(r);
            double box = 0, full = 0;
            int n = 0;
            for (int k = 0; k < r.Length; k += 5)
                if (r[k + 4] > 0) { box += (r[k + 1] - r[k] + 1.0) * (r[k + 3] - r[k + 2] + 1.0); full += r[k + 4]; n++; }
            double all = System.Math.Max(1, n) * (double)frame * frame;
            return System.FormattableString.Invariant($"{shown} impostors, {castShown} casting; of a view the plant's box is {box / all:P0}, the plant itself {full / all:P0}");
        }

        /// <summary>#355, PerfSweep: only the plants nearer than this, m, are drawn.</summary>
        public static float SweepWithin = float.MaxValue;

        public void SweepPass(string pass, bool on) { if (draw != null) draw.SetShaderPassEnabled(pass, on); }

        public void Draw(int layer)
        {
            if (!Ok || shown == 0 || albedo == null) return;
            var rp = new RenderParams(draw)
            {
                layer = layer,
                worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                matProps = mpb,
            };
            // the list lies nearest first and bandCount[b] is the end of band b (Upload)
            int some = SweepWithin >= Bands * BandM ? shown : SweepWithin < BandM ? 0 : Mathf.Min(shown, bandCount[(int)(SweepWithin / BandM) - 1]);
            if (some > 0) Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 6, some);
        }

        // #333: the plants that cast a shadow, near ones drawn as meshes too: a list of their own
        GraphicsBuffer castBuffer;
        Vector4[] cast = new Vector4[4096];
        int castCount;
        MaterialPropertyBlock castMpb;

        public void AddShadow(float x, float y, float z, float scale, float yawDeg, int slice)
        {
            if ((castCount + 1) * 2 > cast.Length) System.Array.Resize(ref cast, cast.Length * 2);
            cast[castCount * 2] = new Vector4(x, y, z, scale);
            cast[castCount * 2 + 1] = new Vector4(yawDeg * Mathf.Deg2Rad, slice, 1f, windFlex[slice]);
            castCount++;
        }

        void UploadShadows()
        {
            castShown = castCount;
            if (!Ok || castCount == 0) return;
            if (castMpb == null)
            {
                castMpb = new MaterialPropertyBlock();
                castMpb.SetTexture("_ImpAlbedo", albedo);
                castMpb.SetBuffer("_ImpRect", rects);
                castMpb.SetVectorArray("_ImpBounds", bounds);
                castMpb.SetVector("_ImpParams", new Vector4(Grid, frame, Cutout, deepestMip));
            }
            if (castBuffer == null || castBuffer.count < castCount * 2)
            {
                castBuffer?.Release();
                castBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(castCount * 2), 16);
                castMpb.SetBuffer("_ImpInst", castBuffer);
            }
            castBuffer.SetData(cast, 0, 0, castCount * 2);
        }

        /// <summary>#333: the plants' shadows: each a quad turned to the sun with the plant's picture from that side.</summary>
        public void DrawShadows(int layer)
        {
            if (!Ok || castShown == 0 || castBuffer == null) return;
            var rp = new RenderParams(draw)
            {
                layer = layer, worldBounds = new Bounds(Vector3.zero, Vector3.one * 1e6f),
                shadowCastingMode = ShadowCastingMode.ShadowsOnly, receiveShadows = false, matProps = castMpb,
            };
            Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 6, castShown);
        }

        public void Dispose()
        {
            buffer?.Release(); buffer = null;
            castBuffer?.Release(); castBuffer = null;
            rects?.Release(); rects = null;
            if (albedo != null) Object.DestroyImmediate(albedo);
            if (normal != null) Object.DestroyImmediate(normal);
            albedo = normal = null;
            if (capture != null) Object.DestroyImmediate(capture);
            if (draw != null) Object.DestroyImmediate(draw);
            Ok = false;
        }
    }
}
