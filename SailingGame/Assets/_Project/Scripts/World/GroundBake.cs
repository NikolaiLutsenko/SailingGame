using SailingGame.UI.Toolkit;
using System;
using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.World
{
    /// <summary>
    /// #336, a trial. The islands' ground baked in pages of 256 × 256 on demand: every few frames the terrain is drawn small
    /// with the keys of the pages its pixels want (IslandTerrain.shader, "GroundNeed"); read back, those that are not there
    /// are baked, a few a frame, each in the place of the one longest unwanted. So only what is seen is held, on the level
    /// it is seen on, whatever the world's size. Walls are baked from the side. The light stays live (IslandGround.hlsl).
    /// As it was before, worked out anew every frame: -groundLive, or the check panel's "ground.baked".
    /// </summary>
    [DefaultExecutionOrder(31000)]   // after the camera
    public sealed class GroundBake : MonoBehaviour
    {
        // as in IslandGround.hlsl
        const int Levels = 8, Square = 256, Rim = 4, Top = 4, AtlasSide = 8192, Across = AtlasSide / Square, FewPages = Across * Across, MostPages = 2 * FewPages, TableSize = 8192;
        const float Finest = 0.0625f;
        /// <summary>A pixel's width at 1 m, 1080 lines and 60°: the distance a level is seen from is its texel over this.</summary>
        const float PixelAt1M = 0.00107f;
        const int PerFrameAtFirst = 32, NeedShrink = 8, NeedEvery = 2;
        /// <summary>A page left out by so many answers is out of sight, however seldom the dice name it (Gone).</summary>
        const int MissesAtMost = 24;

        /// <summary>
        /// The pages held, by the player's setting: 1024 (160 MB), or twice as many (the user, 2026-12-26: by the shore a frame asks for
        /// up to 1250 and all of it went softer). A number to the shader, not a variant.
        /// </summary>
        static int Wished => Core.GameSettings.GroundPool > 160 ? MostPages : FewPages;
        int Pages = FewPages;

        /// <summary>Pages baked a frame at most, after a turn; a quarter of it at a steady way (Pace): each costs ≈ 0.6 ms (GTX 1050 Ti).</summary>
        public static int PerFrame = 16;
        /// <summary>The baked ground is shown.</summary>
        public static bool On;
        /// <summary>The distance to what the mouse points at, beside it.</summary>
        public static bool ShowDistance;
        /// <summary>The levels in colours, a wall without its page red.</summary>
        public static bool ShowLive;
        /// <summary>For the bench (PerfSweep.Terrain): the frame is not asked for its pages.</summary>
        internal static bool NoNeed;
        /// <summary>For the bench: no soft edges while pages come.</summary>
        internal static bool HardEdges;
        /// <summary>Pages wanted and not there yet.</summary>
        internal static int Lacking;
        /// <summary>For the bench: pages baked since the start; those in sight, there or not.</summary>
        internal static int Baked, Sight;
        internal static float CoarserBy => instance != null ? instance.coarser : 0f;
        float busy, pictured, thinned;
        /// <summary>How far the ground's textures are filtered along a slanting view, and the levels picked for it.</summary>
        internal static int Aniso = 8;
        /// <summary>What is spared under water (IslandTerrain.shader, _SeabedEasy): 1 the floor the slanting view hides, 2 its full light, 4 its shadows.</summary>
        internal static int SeabedEasy = 7;

        static readonly int InfoId = Shader.PropertyToID("_GroundInfo"), AId = Shader.PropertyToID("_GroundA"), BId = Shader.PropertyToID("_GroundB"),
            PagesId = Shader.PropertyToID("_GroundPages"), NeedId = Shader.PropertyToID("_GroundNeed"), AnisoId = Shader.PropertyToID("_GroundAniso"), SeabedId = Shader.PropertyToID("_SeabedCut"), WoodsPictureId = Shader.PropertyToID("_WoodsPicture"), WoodsThinId = Shader.PropertyToID("_WoodsThin"), BusyId = Shader.PropertyToID("_GroundBusy"), TallId = Shader.PropertyToID("_GroundTall"), NowId = Shader.PropertyToID("_GroundNow"), EasyId = Shader.PropertyToID("_SeabedEasy"),
            SrcId = Shader.PropertyToID("_Src"), SrcMipId = Shader.PropertyToID("_SrcMip"), SrcSizeId = Shader.PropertyToID("_SrcSize"), DstId = Shader.PropertyToID("_Dst"),
            ShiftId = Shader.PropertyToID("_BakeShift"), PlaceId = Shader.PropertyToID("_BakePlace"), HeightsId = Shader.PropertyToID("_BakeHeights"),
            CubeId = Shader.PropertyToID("_BakeCube"), GridId = Shader.PropertyToID("_BakeGrid"), FaceId = Shader.PropertyToID("_BakeFace");
        static readonly Vector3[] Facing = { Vector3.right, Vector3.left, Vector3.forward, Vector3.back };

        static GroundBake instance;
        Texture2D a, b;
        RenderTexture squareA, squareB, half, sideDepth, blocks;
        ComputeShader encoder;
        CommandBuffer cmd;
        MaterialPropertyBlock block;
        GraphicsBuffer table;
        readonly RenderTargetIdentifier[] targets = new RenderTargetIdentifier[2];
        readonly Vector2Int[] rows = new Vector2Int[TableSize];
        readonly Dictionary<uint, int> where = new Dictionary<uint, int>();   // the page of a key
        readonly uint[] born = new uint[MostPages];      // when a page was baked, 1/64 s
        readonly uint[] holds = new uint[MostPages];     // the key of a page, 0 none
        readonly int[] wanted = new int[MostPages];      // the frame it was last wanted in, -1 never
        readonly int[] hits = new int[MostPages];        // by how many pixels of the last answer
        readonly float[] cover = new float[MostPages];   // the same, smoothed over the answers
        readonly int[] misses = new int[MostPages];      // answers on end that left it out
        readonly Dictionary<uint, int> lacking = new Dictionary<uint, int>();   // a key wanted and not there: by how many pixels
        readonly List<uint> order = new List<uint>();
        bool stale = true, wasOn, changed, asking;
        int crowded, roomy;   // answers on end with more pages wanted than there are; with far fewer
        int asked;
        int roots, refused;
        float coarser;   // every level coarser by: the frame wants more pages than there are

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Looks.Off || instance != null) return;
            var go = new GameObject("~GroundBake") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            instance = go.AddComponent<GroundBake>();
            On = Array.IndexOf(Environment.GetCommandLineArgs(), "-groundLive") < 0;
        }

        void Awake()
        {
            IslandMap.Changed += Forget;
            RenderPipelineManager.beginCameraRendering += OnCamera;
            // always there: a draw with a buffer that is not set is left out
            table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, TableSize, 8);
            table.SetData(rows);
            Shader.SetGlobalBuffer(PagesId, table);
            Shader.SetGlobalVector(InfoId, Vector4.zero);
            GuiPainter.Add(this, () => ShowDistance, DrawDistance);
        }

        void OnDestroy()
        {
            IslandMap.Changed -= Forget;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            Shader.SetGlobalVector(InfoId, Vector4.zero);
            Destroy(a);
            Destroy(b);
            foreach (var t in new[] { squareA, squareB, half, sideDepth, blocks }) if (t != null) { t.Release(); Destroy(t); }
            need?.Release();
            table?.Release();
            cmd?.Release();
        }

        void Forget(IslandMap map) => stale = true;

        static float Texel(int level) => Finest * (1 << level);

        void LateUpdate()
        {
            Shader.SetGlobalFloat(EasyId, SeabedEasy);
            var map = IslandMap.Instance;
            var land = map != null ? map.Land : null;
            var cam = Camera.main;
            // a material without the pass: the plain URP terrain (-terrainLegacy)
            bool on = On && land != null && cam != null && land.Active && land.Material != null && land.Material.FindPass("GroundBake") >= 0;
            if (!on)
            {
                if (wasOn) Shader.SetGlobalVector(InfoId, Vector4.zero);
                wasOn = false;
                return;
            }
            if (!wasOn) stale = true;   // the ground's knobs may have been turned meanwhile
            wasOn = true;
            float picture = Shader.GetGlobalFloat(WoodsPictureId);   // the ground under it is another (no palms' shade on the sand)
            float thin = Shader.GetGlobalFloat(WoodsThinId);   // the soil under the crowns, by the trees' density
            if (picture != pictured || thin != thinned) { pictured = picture; thinned = thin; stale = true; }
            Make();
            if (!squareA.IsCreated()) stale = true;   // lost with the device
            if (stale) Clear(land.Size.x, map.Corner);
            // a frame held back by the limit has time to spare
            int cap = QualitySettings.vSyncCount > 0 ? 0 : Application.targetFrameRate;
            bool idle = cap > 0 && cap < 60 && Time.unscaledDeltaTime < 1.1f / cap;
            busy = lacking.Count > 0 && shortOf > 0.02f ? 1f : Mathf.Max(0f, busy - Time.unscaledDeltaTime * 2f);
            // the card behind its limit: fewer pages a frame. Without it a long frame took her farther, wanted more pages, and was longer still: 12
            // frames a second for 40 s at ×4 (#379, 2026-12-30)
            if (cap > 0) share = Time.unscaledDeltaTime > 1.15f / cap ? Mathf.Max(share * 0.7f, 0.3f) : Mathf.Min(share + 0.03f, 1f);
            else share = 1f;
            int before = Baked;
            Bake(land, roots > 0 ? moved ? roots : PerFrameAtFirst : Mathf.Max(1, Mathf.RoundToInt((idle ? Pace * 60 / cap : Pace) * share)));
            told += Baked - before;
            if (Time.unscaledTime > tell)
            {
                if (told > 0) Debug.Log(FormattableString.Invariant($"[Ground] {DateTime.Now:HH:mm:ss} {told} pages in 5 s, {lacking.Count} lack ({shortOf:P0} of the frame), {Sight} in sight, {refused} refused, coarser {coarser:F2}, share {share:F2}"));
                told = 0;
                tell = Time.unscaledTime + 5f;
            }
            if (roots == 0) moved = false;
            Lacking = lacking.Count;
            if (changed) WriteTable();
            if (a.anisoLevel != Aniso) a.anisoLevel = b.anisoLevel = Aniso;
            Shader.SetGlobalFloat(AnisoId, Aniso);
            Shader.SetGlobalFloat(NowId, Clock);
            Shader.SetGlobalVector(TallId, new Vector2(1f / AtlasSide, (float)Across / (Pages * Square)));
            Shader.SetGlobalFloat(BusyId, HardEdges ? 0f : busy);
            Shader.SetGlobalVectorArray(FromId, from);
            Shader.SetGlobalTexture(AId, a);
            Shader.SetGlobalTexture(BId, b);
            Shader.SetGlobalVector(InfoId, new Vector4(roots == 0 ? 1f : 0f, Finest, coarser, ShowLive ? 1f : 0f));
        }

        /// <summary>By how much of the frame has no page of its own yet: a turned view at once, what comes along the way calmly.</summary>
        int Pace => shortOf > 0.3f ? PerFrame : shortOf > 0.1f ? (PerFrame + 1) / 2 : (PerFrame + 3) / 4;
        float shortOf, share = 1f, tell;
        int told;

        void Make()
        {
            if (a != null && Pages == Wished) return;
            if (a != null)
            {
                Destroy(a);
                Destroy(b);
            }
            bool first = a == null;
            Pages = Wished;
            stale = true;
            Texture2D New(string name, GraphicsFormat format)
            {
                var t = new Texture2D(AtlasSide, Pages / Across * Square, format, 2, TextureCreationFlags.DontInitializePixels)
                { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8, ignoreMipmapLimit = true, hideFlags = HideFlags.DontSave };
                t.Apply(false, true);   // no copy in the main memory
                return t;
            }
            RenderTexture One(int side, GraphicsFormat format, bool write)
            {
                var t = new RenderTexture(new RenderTextureDescriptor(side, side, format, GraphicsFormat.None) { msaaSamples = 1, enableRandomWrite = write }) { hideFlags = HideFlags.DontSave };
                t.Create();
                return t;
            }
            a = New("Ground colour", GraphicsFormat.RGBA_DXT5_SRGB);
            b = New("Ground normal", GraphicsFormat.RGBA_DXT5_UNorm);
            if (!first) return;
            squareA = One(Square, GraphicsFormat.R8G8B8A8_UNorm, false);
            squareB = One(Square, GraphicsFormat.R8G8B8A8_UNorm, false);
            half = One(Square / 2, GraphicsFormat.R8G8B8A8_UNorm, false);
            blocks = One(Square / 4, GraphicsFormat.R32G32B32A32_SInt, true);
            sideDepth = new RenderTexture(Square, Square, 32, RenderTextureFormat.Depth) { hideFlags = HideFlags.DontSave };
            sideDepth.Create();
            targets[0] = squareA;
            targets[1] = squareB;
            encoder = Resources.Load<ComputeShader>("BlockCompress");
            cmd = new CommandBuffer { name = "Ground bake" };
            block = new MaterialPropertyBlock();
        }

        /// <summary>Nothing baked; first the coarsest level from above, all of the map: it is always held, so there is something to show everywhere.</summary>
        void Clear(float size, (double x, double z) corner)
        {
            Anchor(corner);
            stale = false;
            where.Clear();
            lacking.Clear();
            Array.Clear(holds, 0, Pages);
            for (int p = 0; p < Pages; p++) wanted[p] = -1;
            coarser = 0f;
            crowded = roomy = refused = 0;
            changed = true;
            WantRoots(size);
            Debug.Log($"[Ground] baked anew: {Pages} pages of {Square}², {Finest}…{Texel(Levels - 1)} m a texel, {2L * Pages * Square * Square * 5 / 4 >> 20} MB");
        }

        /// <summary>The coarsest level from above, wherever it is not there yet.</summary>
        void WantRoots(float size)
        {
            Vector4 o = from[Levels - 1];
            float cube = Texel(Levels - 1) * Square;
            int x1 = Mathf.CeilToInt((size + o.x) / cube), z1 = Mathf.CeilToInt((size + o.y) / cube);
            roots = 0;
            for (int z = 0; z < z1; z++)
                for (int x = 0; x < x1; x++)
                {
                    uint key = KeyAt(Levels - 1, Top, x, 0, z);
                    if (where.ContainsKey(key)) continue;
                    lacking[key] = int.MaxValue;
                    roots++;
                }
        }

        // ---- the pages lie in the world, not on the window over it (#347): the window's corner within its first page, m, and that
        // page's number, by levels. A battle map: 0
        readonly Vector4[] from = new Vector4[Levels];
        static readonly int FromId = Shader.PropertyToID("_GroundFrom");

        void Anchor((double x, double z) corner)
        {
            for (int l = 0; l < Levels; l++)
            {
                double cube = Texel(l) * Square, x = Math.Floor(corner.x / cube), z = Math.Floor(corner.z / cube);
                from[l] = new Vector4((float)(corner.x - x * cube), (float)(corner.z - z * cube), (long)x & 1023, (long)z & 1023);
            }
        }

        /// <summary>The window over the world has moved: what it still shows stays baked.</summary>
        /// <param name="changed">squares of the new window with other ground than before, by rows from its corner</param>
        internal static void Moved(float size, (double x, double z) corner, bool[] changed)
        {
            var g = instance;
            if (g == null || g.stale || !g.wasOn) return;
            g.Anchor(corner);
            const float Warp = 24f;   // m: the soil is read so far aside (Land, the ragged borders)
            int gone = 0, across = Mathf.RoundToInt(Mathf.Sqrt(changed.Length)), others = 0;
            float block = size / across;
            foreach (bool c in changed) if (c) others++;
            for (int p = 0; p < g.Pages; p++)
            {
                uint key = g.holds[p];
                if (key == 0u) continue;
                float cube = Texel(LevelOf(key)) * Square, rim = cube * Rim / Square;
                Vector3 c = g.CornerOf(key);
                var on = new Rect(c.x - rim, c.z - rim, cube + 2f * rim, cube + 2f * rim);
                bool stays = on.xMax > 0f && on.yMax > 0f && on.xMin < size && on.yMin < size;
                int x0 = Mathf.Max(0, (int)((on.xMin - Warp) / block)), x1 = Mathf.Min(across - 1, (int)((on.xMax + Warp) / block));
                int z0 = Mathf.Max(0, (int)((on.yMin - Warp) / block)), z1 = Mathf.Min(across - 1, (int)((on.yMax + Warp) / block));
                for (int z = z0; z <= z1 && stays; z++)
                    for (int x = x0; x <= x1 && stays; x++) stays = !changed[z * across + x];
                if (stays) continue;
                g.where.Remove(key);
                g.holds[p] = 0u;
                g.wanted[p] = -1;
                gone++;
            }
            g.lacking.Clear();
            g.asking = false;
            g.WantRoots(size);
            g.moved = true;
            g.changed = true;
            Debug.Log($"[Ground] the window moved: {gone} of {g.Pages} pages let go, {g.roots} coarse ones to bake, {others * 100 / changed.Length} % of the ground is other");
        }
        bool moved;

        // ---- the keys, as GroundKey (IslandGround.hlsl): + 1, 0 is none

        static uint Key(int level, int face, int x, int y, int z) => ((uint)level | (uint)face << 3 | (uint)x << 6 | (uint)z << 16 | (uint)y << 26) + 1u;
        static int LevelOf(uint key) => (int)(key - 1u & 7u);
        static int FaceOf(uint key) => (int)(key - 1u >> 3 & 7u);
        /// <summary>The key of the page so many from the window's first.</summary>
        uint KeyAt(int level, int face, int x, int y, int z) => Key(level, face, x + (int)from[level].z & 1023, y, z + (int)from[level].w & 1023);
        /// <summary>The page's corner, m from the window's.</summary>
        Vector3 CornerOf(uint key)
        {
            Vector4 o = from[LevelOf(key)];
            float cube = Texel(LevelOf(key)) * Square;
            int x = (int)(key - 1u >> 6 & 1023u) - (int)o.z & 1023, z = (int)(key - 1u >> 16 & 1023u) - (int)o.w & 1023;
            return new Vector3(x * cube - o.x, (key - 1u >> 26) * cube, z * cube - o.y);
        }
        bool Root(uint key) => LevelOf(key) == Levels - 1 && FaceOf(key) == Top;

        /// <summary>1/64 s, 21 bits of it: as the table keeps it, and a float holds it whole.</summary>
        static uint Clock => (uint)(Time.unscaledTimeAsDouble * 64.0) & 0x1FFFFFu;

        void WriteTable()
        {
            changed = false;
            Array.Clear(rows, 0, TableSize);
            foreach (var kv in where)
            {
                uint at = unchecked(kv.Key * 2654435761u) >> 19;
                for (uint k = 0; k < 16; k++)   // the shader looks no further
                {
                    uint r = at + k & TableSize - 1;
                    if (rows[r].x != 0) continue;
                    rows[r] = new Vector2Int(unchecked((int)kv.Key), unchecked((int)((uint)kv.Value | born[kv.Value] << 11)));
                    break;
                }
            }
            table.SetData(rows);
        }

        // ---- what the frame wants

        RTHandle need;
        NeedPass pass;

        void OnCamera(ScriptableRenderContext context, Camera cam)
        {
            if (asking && Time.frameCount - asked > 60) asking = false;   // the pass was not run
            if (NoNeed || !wasOn || roots > 0 || asking || cam != Camera.main || Time.frameCount % NeedEvery != 0) return;
            int w = Mathf.Max(1, cam.pixelWidth / NeedShrink), h = Mathf.Max(1, cam.pixelHeight / NeedShrink);
            if (need == null || need.rt.width != w || need.rt.height != h)
            {
                need?.Release();
                need = RTHandles.Alloc(w, h, GraphicsFormat.R32_UInt, filterMode: FilterMode.Point, name: "Ground need");
            }
            Shader.SetGlobalVector(NeedId, new Vector4(1f / NeedShrink, Time.frameCount / NeedEvery % 64, 0f, 0f));
            pass ??= new NeedPass { bake = this };
            var renderer = cam.GetUniversalAdditionalCameraData()?.scriptableRenderer;
            if (renderer == null) return;
            asking = true;
            asked = Time.frameCount;
            renderer.EnqueuePass(pass);
        }

        sealed class NeedPass : ScriptableRenderPass
        {
            static readonly ShaderTagId Tag = new ShaderTagId("GroundNeed");
            public GroundBake bake;
            class PassData { public RendererListHandle list; }
            class ReadData { public TextureHandle from; public GroundBake bake; }

            public NeedPass() => renderPassEvent = RenderPassEvent.BeforeRenderingPrePasses;

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var rendering = frameData.Get<UniversalRenderingData>();
                var draw = RenderingUtils.CreateDrawingSettings(Tag, rendering, frameData.Get<UniversalCameraData>(), frameData.Get<UniversalLightData>(), SortingCriteria.CommonOpaque);
                var to = graph.ImportTexture(bake.need);
                var depth = graph.CreateTexture(new TextureDesc(bake.need.rt.width, bake.need.rt.height) { depthBufferBits = DepthBits.Depth32, clearBuffer = true, name = "Ground need depth" });
                using (var builder = graph.AddRasterRenderPass<PassData>("Ground need", out var d))
                {
                    d.list = graph.CreateRendererList(new RendererListParams(rendering.cullResults, draw, new FilteringSettings(RenderQueueRange.opaque)));
                    builder.UseRendererList(d.list);
                    builder.SetRenderAttachment(to, 0, AccessFlags.WriteAll);
                    builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc((PassData p, RasterGraphContext ctx) => { ctx.cmd.ClearRenderTarget(true, true, Color.clear); ctx.cmd.DrawRendererList(p.list); });
                }
                using (var builder = graph.AddUnsafePass<ReadData>("Ground need read", out var d))
                {
                    d.from = to;
                    d.bake = bake;
                    builder.UseTexture(to, AccessFlags.Read);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc((ReadData p, UnsafeGraphContext ctx) => ctx.cmd.RequestAsyncReadback(p.from, p.bake.Came));
                }
            }
        }

        void Came(AsyncGPUReadbackRequest r)
        {
            asking = false;
            if (r.hasError || !wasOn || roots > 0 || this == null) return;
            lacking.Clear();   // what is no longer wanted is not baked
            Array.Clear(hits, 0, Pages);
            uint last = 0u;
            int at = -1, pixels = 0;
            foreach (uint key in r.GetData<uint>())
            {
                if (key == 0u) continue;
                pixels++;
                if (key == last && at >= 0) { hits[at]++; continue; }
                last = key;
                at = Want(key);
            }
            int bare = 0;
            foreach (var n in lacking.Values) bare += n;
            shortOf = bare / (float)Mathf.Max(1, pixels);
            Around();
            int held = 0;
            for (int p = 0; p < Pages; p++)
            {
                if (holds[p] == 0u) continue;
                misses[p] = hits[p] > 0 ? 0 : misses[p] + 1;
                cover[p] = Mathf.Lerp(cover[p], hits[p], 0.1f);
                if (!Gone(p)) held++;
            }
            Sight = held + lacking.Count;
            // more wanted than there is room for, and not just after a turn: all coarser by a step, a third fewer pages. Back only
            // when they would fit with room to spare: a sharpness hunting about the limit had pages baked for ever
            crowded = refused > 0 ? crowded + 1 : Mathf.Max(0, crowded - 1);
            roomy = coarser > 0f && Sight < Pages * 0.6f ? roomy + 1 : 0;
            if (crowded > MissesAtMost + 6) { coarser = Mathf.Min(coarser + 0.25f, 3f); crowded = 0; }
            else if (roomy > 60) { coarser = Mathf.Max(coarser - 0.25f, 0f); roomy = 0; }
            refused = 0;
        }

        /// <summary>
        /// Out of sight, its place is free: left out by the answers though it covered enough to be named. A page of many pixels is
        /// gone at the first miss; a sliver of a wall the dice name now and then stays, or it would be baked again and again.
        /// </summary>
        bool Gone(int p) => holds[p] == 0u || !Root(holds[p]) && (misses[p] * cover[p] > 6f || misses[p] > MissesAtMost);

        /// <summary>
        /// The user (2026-12-26): kept on every side of the camera, behind it too, four times coarser than the distance asks for —
        /// what a turned view shows at once, till its own pages are there. From above only: a wall without its page takes them.
        /// </summary>
        void Around()
        {
            var cam = Camera.main;
            var map = IslandMap.Instance;
            var land = map != null ? map.Land : null;
            if (cam == null || land == null) return;
            Vector3 eye = cam.transform.position - land.Place;
            float size = land.Size.x, high = Mathf.Max(0f, cam.transform.position.y - land.At(cam.transform.position));
            for (int l = 2; l < Levels - 1; l++)
            {
                // seen from there on the level two finer
                float from = l == 2 ? 0f : Texel(l - 2) / PixelAt1M, to = Texel(l - 1) / PixelAt1M, cube = Texel(l) * Square;
                if (high > to) continue;
                Vector4 o = this.from[l];
                int x0 = Mathf.Max(0, Mathf.FloorToInt((eye.x + o.x - to) / cube)), x1 = Mathf.FloorToInt((Mathf.Min(eye.x + to, size - 1f) + o.x) / cube);
                int z0 = Mathf.Max(0, Mathf.FloorToInt((eye.z + o.y - to) / cube)), z1 = Mathf.FloorToInt((Mathf.Min(eye.z + to, size - 1f) + o.y) / cube);
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        // the page's nearest and farthest point from the eye, along the ground
                        float ax = Mathf.Abs(eye.x + o.x - (x + 0.5f) * cube), az = Mathf.Abs(eye.z + o.y - (z + 0.5f) * cube), half = cube * 0.5f;
                        float near = new Vector3(Mathf.Max(0f, ax - half), high, Mathf.Max(0f, az - half)).magnitude, far = new Vector3(ax + half, high, az + half).magnitude;
                        if (near > to || far < from) continue;
                        if (Sunk(land, x * cube - o.x, z * cube - o.y, cube)) continue;
                        Want(KeyAt(l, Top, x, 0, z));
                    }
            }
        }

        /// <summary>The page's land is all deep under the sea: nine points of it.</summary>
        static bool Sunk(LandGround land, float x, float z, float cube)
        {
            float sea = Shader.GetGlobalVector(SeabedId).y - 12f;
            Vector3 corner = land.Place;
            for (int k = 0; k < 9; k++)
            {
                if (land.At(new Vector3(corner.x + x + k % 3 * 0.5f * cube, 0f, corner.z + z + k / 3 * 0.5f * cube)) > sea) return false;
            }
            return true;
        }

        /// <summary>Its page, -1 if it is not there.</summary>
        int Want(uint key)
        {
            if (where.TryGetValue(key, out int page)) { wanted[page] = Time.frameCount; hits[page]++; return page; }
            lacking.TryGetValue(key, out int n);
            lacking[key] = n + 1;
            return -1;
        }

        // ---- the baking

        void Bake(LandGround land, int room)
        {
            if (lacking.Count == 0) return;
            order.Clear();
            order.AddRange(lacking.Keys);
            // what covers more of the frame first; those round the camera are not in it, and come last
            order.Sort((p, q) => lacking[q].CompareTo(lacking[p]));
            var place = land.Place;
            int above = land.Material.FindPass("GroundBake"), beside = land.Material.FindPass("GroundBakeSide");
            cmd.Clear();
            block.SetTexture(HeightsId, land.Heights);
            block.SetVector(PlaceId, new Vector4(place.x, place.y, place.z, land.Size.y * LandGround.HeightUnit));
            int now = Time.frameCount;
            for (int n = 0; n < order.Count && n < room; n++)
            {
                uint key = order[n];
                int page = -1, least = -1;
                for (int p = 0; p < Pages; p++)
                {
                    if (holds[p] != 0u && Root(holds[p])) continue;
                    if (Gone(p)) { if (page < 0 || wanted[p] < wanted[page]) page = p; }
                    else if (least < 0 || cover[p] < cover[least]) least = p;
                }
                // the new go before the old (the user, 2026-12-26): with no place free, one that covers far more takes the least one's
                if (page < 0 && least >= 0 && lacking[key] > 4f + 2f * cover[least]) page = least;
                if (page < 0) { refused = order.Count - n; break; }
                if (holds[page] != 0u) where.Remove(holds[page]);
                holds[page] = key;
                where[key] = page;
                born[page] = Clock;
                Baked++;
                wanted[page] = now;
                cover[page] = Mathf.Min(lacking[key], 1000);
                hits[page] = misses[page] = 0;
                lacking.Remove(key);
                changed = true;
                if (roots > 0) roots--;
                Draw(land, key, page, above, beside);
            }
            Graphics.ExecuteCommandBuffer(cmd);
        }

        void Draw(LandGround land, uint key, int page, int above, int beside)
        {
            int l = LevelOf(key), f = FaceOf(key);
            float cube = Texel(l) * Square;
            Vector3 corner = CornerOf(key);
            var lie = new Vector4(corner.x, corner.z, Texel(l), Texel(l) / PixelAt1M);
            // never None for the depth: that is the screen's, and cuts the picture to its size
            if (f == Top)
            {
                cmd.SetRenderTarget(targets, squareA);
                block.SetVector(ShiftId, lie);
                cmd.DrawProcedural(Matrix4x4.identity, land.Material, above, MeshTopology.Triangles, 6, 1, block);
            }
            else
            {
                float sample = land.Step, rim = cube * Rim / (Square - 2 * Rim);
                // the grid of the cube's heights, a sample or more a step
                int step = Mathf.Max(1, Mathf.CeilToInt(cube / sample / 128f));
                int fromX = Mathf.FloorToInt((corner.x - rim) / sample), fromZ = Mathf.FloorToInt((corner.z - rim) / sample);
                int cells = Mathf.CeilToInt((cube + 2f * rim) / (sample * step)) + 1;
                var n = Facing[f];
                cmd.SetRenderTarget(squareA);
                cmd.ClearRenderTarget(false, true, new Color(0.42f, 0.4f, 0.38f, 0.1f));
                cmd.SetRenderTarget(squareB);
                cmd.ClearRenderTarget(false, true, new Color(1f, n.z * 0.4f + 0.5f, 0f, n.x * 0.4f + 0.5f));
                cmd.SetRenderTarget(targets, sideDepth);
                cmd.ClearRenderTarget(true, false, Color.clear);
                block.SetVector(CubeId, new Vector4(corner.x, corner.y, corner.z, cube));
                block.SetVector(GridId, new Vector4(fromX, fromZ, step, cells));
                block.SetVector(FaceId, new Vector4(n.x, 0f, n.z, sample));
                block.SetVector(ShiftId, lie);
                cmd.DrawProcedural(Matrix4x4.identity, land.Material, beside, MeshTopology.Triangles, cells * cells * 6, 1, block);
            }
            Pack(squareA, a, page);
            Pack(squareB, b, page);
        }

        /// <summary>The page into its place, and its half-size copy: the way to the next level without that level's page.</summary>
        void Pack(RenderTexture square, Texture to, int page)
        {
            Encode(square, Square, to, page, 0);
            cmd.Blit(square, half);
            Encode(half, Square / 2, to, page, 1);
        }

        void Encode(RenderTexture from, int side, Texture to, int page, int mip)
        {
            cmd.SetComputeIntParam(encoder, SrcMipId, 0);
            cmd.SetComputeIntParams(encoder, SrcSizeId, side, side);
            cmd.SetComputeTextureParam(encoder, 0, SrcId, from);
            cmd.SetComputeTextureParam(encoder, 0, DstId, blocks);
            cmd.DispatchCompute(encoder, 0, side / 32, side / 32, 1);
            // one 128-bit texel = one 4 × 4 block
            cmd.CopyTexture(blocks, 0, 0, 0, 0, side / 4, side / 4, to, 0, mip, page % Across * side, page / Across * side);
        }

        // ---- the distance beside the mouse

        GUIStyle style;
        static Ocean.OceanSurface sea;

        void DrawDistance()
        {
            var cam = Camera.main;
            if (cam == null || Event.current.type != EventType.Repaint) return;
            Vector2 at = Cursor.lockState == CursorLockMode.Locked || Mouse.current == null
                ? new Vector2(Screen.width, Screen.height) * 0.5f : Mouse.current.position.ReadValue();
            float far = CursorRayDistance(cam.ScreenPointToRay(at));
            style ??= UiKitGui.Label(UiTextRole.Body, TextAnchor.MiddleCenter);
            string text = far < 0f ? "—" : far < 100f ? $"{far:F1} м" : $"{far:F0} м";
            var box = new Rect(Mathf.Min(at.x + 22f, Screen.width - 100f), Mathf.Min(Screen.height - at.y + 14f, Screen.height - 30f), 96f, 28f);
            UiKitGui.HudPanel(box);
            GUI.Label(box, text, style);
        }

        /// <summary>To the nearest of the land, the sea and what has a collider, m; −1: the sky.</summary>
        internal static float CursorRayDistance(Ray ray)
        {
            const float Most = 15000f;
            float best = Physics.Raycast(ray, out var hit, Most, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? hit.distance : Most;
            if (sea == null) sea = FindFirstObjectByType<Ocean.OceanSurface>();
            float seaY = sea != null ? sea.transform.position.y : 0f;
            if (ray.direction.y < -1e-5f && ray.origin.y > seaY) best = Mathf.Min(best, (seaY - ray.origin.y) / ray.direction.y);
            var land = IslandMap.Instance != null ? IslandMap.Instance.Land : null;
            if (land != null && land.Active)
            {
                Vector3 place = land.Place, size = land.Size;
                float was = 0f;
                for (float t = 0f; t < best;)
                {
                    Vector3 p = ray.GetPoint(t);
                    bool over = p.x > place.x && p.z > place.z && p.x < place.x + size.x && p.z < place.z + size.z;
                    float above = over ? p.y - land.At(p) : 100f;
                    if (above <= 0f)
                    {
                        for (int k = 0; k < 12; k++)
                        {
                            float mid = (was + t) * 0.5f;
                            Vector3 q = ray.GetPoint(mid);
                            if (q.y - land.At(q) <= 0f) t = mid; else was = mid;
                        }
                        best = Mathf.Min(best, t);
                        break;
                    }
                    was = t;
                    t += Mathf.Max(above * 0.4f, 0.3f + t * 0.002f);
                }
            }
            return best < Most ? best : -1f;
        }
    }
}
