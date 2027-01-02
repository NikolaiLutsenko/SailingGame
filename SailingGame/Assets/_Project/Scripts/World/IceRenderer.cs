using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace SailingGame.World
{
    /// <summary>
    /// Draws the ice (MECHANICS.md M21.6): the icebergs instanced by shape; the floes near the camera as slabs (IceFloes.shader),
    /// farther off the same floes as a picture on the sea, with dirty slush between them everywhere (IceSlush.shader, a second
    /// material of the sea's own mesh); and the map of how the ships push the floes aside (IcePush.compute).
    /// </summary>
    public class IceRenderer : MonoBehaviour
    {
        /// <summary>Among the ice the shadows fade in over this last part of their distance (else a wall's shade jumps in).</summary>
        const float ShadowFade = 0.4f;
        float ownShadowFade = -1f;
        /// <summary>How far each level of detail but the last goes, m: one fades into the next over the last 15% of it.</summary>
        static readonly float[] OrdinaryReach = { 350f, 1100f }, GiantReach = { 1300f, 3500f };
        const float FadeFrom = 0.85f;
        const int PushRes = 128;            // floes a side (FloeCell each)
        const int LaneRes = 512;
        const float LaneCell = 1f;          // m
        const int MaxShips = 4;             // as IcePush.compute
        /// <summary>The lane behind a ship is closed after about this much way, m.</summary>
        const float LaneLength = 220f;
        /// <summary>The ice pressed white along her sides is gone after this much way, m.</summary>
        const float WhiteLength = 40f;
        /// <summary>Times a frame the floes push each other apart.</summary>
        const int RelaxSteps = 3;
        /// <summary>The floes are slabs to here, a picture on the sea beyond, m.</summary>
        const float SlabReach = 320f;
        const float FloeCell = 5f;          // m
        const int Pattern = 64;             // the floes repeat after this many cells (a power of two)
        const int Corners = 12;
        const int Block = 16;               // cells a side, as FLOE_BLOCK of IceFloes.shader
        /// <summary>The far floes (IceFloes.shader, FarFloe): rings, each twice as far as the last (to 7.7 km), and cells a side in each.</summary>
        const int FarRings = 5, FarSide = 80;
        const int SpriteRes = 1024;

        struct FloeKind
        {
            public Vector4 place;           // xy: off its cell's middle, in cells; z: from this thickness it is there; w: shade
            public Vector4 look;            // x: its height; y: its radius, m
            public Vector4 c0, c1, c2, c3, c4, c5;   // m from its middle
        }

        IceField field;
        Material bergMat, bergFades, floeMat, farMat, slushMat;     // bergFades: for those between two levels of detail
        Mesh slab, upright;
        IceSheets sheets;
        Texture2D mask, maskRest;           // the large floes as they lie now, and as the battle began
        const int PatchSide = 64;           // texels: the widest floe that drifts, and its shores
        readonly Texture2D[] patches = new Texture2D[4];
        readonly byte[] patch = new byte[PatchSide * PatchSide];
        readonly IceMap.MaskStamp stamp = new IceMap.MaskStamp();
        float[] line = new float[128];
        int patchNext;
        /// <summary>The ice that has given way: where it was last drawn and put into the mask.</summary>
        sealed class Shown { public Vector2 stamped; public float stampedYaw; public bool drawn; }
        readonly Dictionary<IceDrift, Shown> drifted = new Dictionary<IceDrift, Shown>();
        readonly Vector4[] blocks = new Vector4[100];
        ComputeShader push;
        ComputeBuffer floes;
        RenderTexture pushA, pushB, laneA, laneB;
        RenderTexture over;                 // which pushed floe lies over each metre: its picture is drawn there
        Vector2Int pushAt, laneAt;
        bool pushPlaced, hidden;
        Texture2D density, sprite, scatter, spriteMiddles, scatterMiddles;
        readonly List<Matrix4x4>[,] shown = new List<Matrix4x4>[IceMap.ShapeCount, BergForge.Lods], fading = new List<Matrix4x4>[IceMap.ShapeCount, BergForge.Lods];
        readonly List<Matrix4x4>[] casting = new List<Matrix4x4>[IceMap.ShapeCount], flipped = new List<Matrix4x4>[IceMap.ShapeCount];
        float flipSlope;                    // the steepest look down that meets one upside down
        readonly MaterialPropertyBlock[,] bands = new MaterialPropertyBlock[2, BergForge.Lods];   // ordinary, giants
        readonly Plane[] planes = new Plane[6];
        readonly Vector4[] hulls = new Vector4[MaxShips], places = new Vector4[MaxShips], rights = new Vector4[MaxShips],
            moves = new Vector4[MaxShips], widths = new Vector4[MaxShips * 4];

        static readonly int PushTexId = Shader.PropertyToID("_IcePushTex"), PushRectId = Shader.PropertyToID("_IcePushRect"),
            LaneTexId = Shader.PropertyToID("_IceLaneTex"), OverTexId = Shader.PropertyToID("_IceOverTex"), LaneRectId = Shader.PropertyToID("_IceLaneRect"),
            DensityTexId = Shader.PropertyToID("_IceDensityTex"), DensityRectId = Shader.PropertyToID("_IceDensityRect"),
            MaskRestTexId = Shader.PropertyToID("_IceMaskRestTex"), MaskTexId = Shader.PropertyToID("_IceMaskTex"), MaskRectId = Shader.PropertyToID("_IceMaskRect"), BlocksId = Shader.PropertyToID("_IceFloeBlocks"),
            GridId = Shader.PropertyToID("_FloeGrid"), SeaId = Shader.PropertyToID("_IceSea"), ReachId = Shader.PropertyToID("_IceSlabReach");

        void Awake()
        {
            field = GetComponent<IceField>();
            field.Changed += Prepare;
            current = this;
            if (field.On) Prepare();
        }

        void OnDestroy()
        {
            if (field != null) field.Changed -= Prepare;
            FadeShadows(false);
            if (current == this) current = null;
            Shader.SetGlobalVector(FlipInfoId, Vector4.zero);
            if (pushA != null) pushA.Release();
            if (pushB != null) pushB.Release();
            if (laneA != null) laneA.Release();
            if (laneB != null) laneB.Release();
            if (over != null) over.Release();
            floes?.Release();
            Destroy(density);
            Destroy(sprite);
            Destroy(scatter);
            Destroy(floeMat);
            Destroy(farMat);
            Destroy(upright);
            Destroy(slushMat);
            Destroy(bergFades);
            Destroy(slab);
            Destroy(mask);
            Destroy(maskRest);
            foreach (var t in patches) Destroy(t);
            sheets?.Dispose();
            Shader.SetGlobalVector(MaskRectId, Vector4.zero);
        }

        /// <summary>A battle in the ice begins (or one out of it).</summary>
        void Prepare()
        {
            pushPlaced = false;
            drifted.Clear();
            if (!enabled) return;
            if (field.On && floeMat == null && !MakeArt()) { enabled = false; return; }
            SlushOnSea(field.On);
            FadeShadows(field.On);
            MaskSea();
            if (!field.On) return;
            var map = field.Map;
            if (density == null || density.width != map.res)
            {
                if (density != null) Destroy(density);
                density = new Texture2D(map.res, map.res, TextureFormat.R8, false, true) { name = "Ice Floes", wrapMode = TextureWrapMode.Mirror, filterMode = FilterMode.Bilinear };
            }
            density.SetPixelData(map.density, 0);
            density.Apply(false, false);
            Shader.SetGlobalTexture(DensityTexId, density);
            Shader.SetGlobalVector(DensityRectId, new Vector4(field.Corner.x, field.Corner.y, 1f / map.size, 0f));
            Shader.SetGlobalFloat(ReachId, SlabReach);
            sheets.Make(map, field.Corner, field.Sea);
            if (map.mask != null)
            {
                if (mask == null) mask = new Texture2D(IceMap.MaskSide, IceMap.MaskSide, TextureFormat.R8, false, true) { name = "Ice Sheets Mask", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                if (maskRest == null) maskRest = new Texture2D(IceMap.MaskSide, IceMap.MaskSide, TextureFormat.R8, false, true) { name = "Ice Sheets Mask At First", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                foreach (var t in new[] { mask, maskRest }) { t.SetPixelData(map.mask, 0); t.Apply(false, false); }
                Shader.SetGlobalTexture(MaskTexId, mask);
                Shader.SetGlobalTexture(MaskRestTexId, maskRest);
            }
            MaskSea();
        }

        /// <summary>The sea and the small floes keep out of the large ones (IceMask.hlsl), while those are drawn.</summary>
        void MaskSea() => Shader.SetGlobalVector(MaskRectId, field.On && !hidden && mask != null && field.Map.mask != null
            ? new Vector4(field.Corner.x, field.Corner.y, 1f / field.Map.size, 1f) : Vector4.zero);

        void FadeShadows(bool on)
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp) || on == ownShadowFade >= 0f) return;
            if (on) { ownShadowFade = urp.cascadeBorder; urp.cascadeBorder = Mathf.Max(ownShadowFade, ShadowFade); }
            else { urp.cascadeBorder = ownShadowFade; ownShadowFade = -1f; }
        }

        /// <summary>PerfSweep: parts of the ice not drawn.</summary>
        internal static bool SweepNoMirror, SweepNoBergs, SweepNoBergShadows, SweepNoSheets, SweepNoSlabs;
        float sweepStep = -1f;
        readonly List<IceDrift> sweepMoved = new List<IceDrift>();

        /// <summary>PerfSweep: so many of the nearest pieces that can give way go about as if struck, physics and all, though the game
        /// is paused; 0 — all back in their places.</summary>
        internal int SweepMove(int count)
        {
            foreach (var d in sweepMoved) { d.Home(); field.Settle(d); }
            sweepMoved.Clear();
            sweepStep = count > 0 ? 0f : -1f;
            if (count == 0) return 0;
            Vector3 eye = Camera.main.transform.position;
            var near = new List<(float far, bool berg, int k)>();
            for (int k = 0; k < field.Bergs.Count; k++) near.Add(((field.Bergs[k].centre - new Vector2(eye.x, eye.z)).sqrMagnitude, true, k));
            for (int k = 0; k < field.Floes.Count; k++) near.Add(((field.Floes[k].centre - new Vector2(eye.x, eye.z)).sqrMagnitude, false, k));
            near.Sort((a, b) => a.far.CompareTo(b.far));
            foreach (var n in near)
            {
                if (sweepMoved.Count == count) break;
                var d = field.Loose(n.berg, n.k);
                if (d != null) sweepMoved.Add(d);
            }
            return sweepMoved.Count;
        }

        void SweepMoving()
        {
            sweepStep += Time.unscaledDeltaTime;
            for (; sweepStep >= Time.fixedDeltaTime; sweepStep -= Time.fixedDeltaTime)
            {
                float a = Time.unscaledTime;
                for (int i = 0; i < sweepMoved.Count; i++)
                {
                    var d = sweepMoved[i];
                    var to = new Vector2(Mathf.Sin(a + i), Mathf.Cos(a + i)) - d.velocity;
                    d.Push(new Vector3(to.x, 0f, to.y) * (d.mass * 0.1f), new Vector3(d.centre.x + 3f, 0f, d.centre.y));
                }
                if (ShipCollisions.Instance != null) ShipCollisions.Instance.SweepIce();
            }
        }

        /// <summary>PerfSweep: the ice is not drawn, or not its slush (the sea's second material) only.</summary>
        public void Sweep(bool all, bool slush)
        {
            hidden = !all;
            MaskSea();
            SlushOnSea(slush && field.On);
        }

        /// <summary>The sea drawn once more with the slush over it: a second material on it (OceanSurface gives it to its pieces).</summary>
        void SlushOnSea(bool on)
        {
            var sea = FindFirstObjectByType<OceanSurface>();
            var r = sea != null ? sea.GetComponent<MeshRenderer>() : null;
            if (r == null || slushMat == null) return;
            var mats = new List<Material>(r.sharedMaterials);
            bool has = mats.Contains(slushMat);
            if (has == on) return;
            if (on) mats.Add(slushMat); else mats.Remove(slushMat);
            r.sharedMaterials = mats.ToArray();
        }

        bool MakeArt()
        {
            // an asset, not made here: only a material in the build that asks for instancing keeps the shader's instanced variants
            bergMat = Resources.Load<Material>("IcebergInstanced");
            var floeShader = Resources.Load<Shader>("IceFloes");
            var slush = Resources.Load<Shader>("IceSlush");
            var sheet = Resources.Load<Shader>("IceSheets");
            push = Resources.Load<ComputeShader>("IcePush");
            if (bergMat == null || floeShader == null || slush == null || sheet == null || push == null)
            {
                Debug.LogError("[Ice] art missing in Resources (IcebergInstanced, IceFloes, IceSlush, IceSheets, IcePush): the ice is not drawn");
                return false;
            }
            flipPass = bergMat.FindPass("Flipped");
            bergFades = new Material(bergMat);
            bergFades.EnableKeyword("ICE_FADES");
            for (int i = 0; i < casting.Length; i++)
            {
                casting[i] = new List<Matrix4x4>();
                flipped[i] = new List<Matrix4x4>();
                for (int k = 0; k < BergForge.Lods; k++) { shown[i, k] = new List<Matrix4x4>(); fading[i, k] = new List<Matrix4x4>(); }
            }
            for (int g = 0; g < 2; g++)
                for (int k = 0; k < BergForge.Lods; k++)
                {
                    var reach = g == 0 ? OrdinaryReach : GiantReach;
                    var band = new Vector4(-2f, -1f, 1e8f, 2e8f);       // fades in from .. to, out from .. to
                    if (k > 0) { band.x = reach[k - 1] * FadeFrom; band.y = reach[k - 1]; }
                    if (k < reach.Length) { band.z = reach[k] * FadeFrom; band.w = reach[k]; }
                    bands[g, k] = new MaterialPropertyBlock();
                    bands[g, k].SetVector("_LodBand", band);
                }
            sheets = new IceSheets(sheet);
            slab = Slab();
            var kinds = MakeFloes(3UL);
            floes = new ComputeBuffer(kinds.Length, 8 * 16);
            floes.SetData(kinds);
            sprite = Paint(kinds, out spriteMiddles);
            scatter = Paint(MakeFloes(4UL), out scatterMiddles);
            floeMat = new Material(floeShader);
            floeMat.SetBuffer("_Floes", floes);
            farMat = new Material(floeShader);
            farMat.SetBuffer("_Floes", floes);
            farMat.SetFloat("_FarSide", FarSide);
            farMat.SetFloat("_IceCull", (float)CullMode.Off);
            farMat.SetVector(GridId, new Vector4(0f, 0f, 0f, FloeCell));
            // the shader gives the corners their places
            upright = new Mesh { name = "Far floe" };
            upright.SetVertices(new Vector3[5]);
            upright.SetTriangles(new[] { 0, 1, 2, 0, 2, 3, 0, 3, 4 }, 0);
            upright.UploadMeshData(true);
            slushMat = new Material(slush);
            Shader.SetGlobalTexture("_IceSpriteTex", sprite);
            Shader.SetGlobalTexture("_IceScatterTex", scatter);
            Shader.SetGlobalTexture("_IceSpriteMiddles", spriteMiddles);
            Shader.SetGlobalTexture("_IceScatterMiddles", scatterMiddles);
            Shader.SetGlobalFloat("_IceSpriteTile", Pattern * FloeCell);
            pushA = Grid(PushRes, RenderTextureFormat.ARGBHalf);
            pushB = Grid(PushRes, RenderTextureFormat.ARGBHalf);
            laneA = Grid(LaneRes, RenderTextureFormat.RGFloat);     // not half: a frame takes off less than its step
            laneB = Grid(LaneRes, RenderTextureFormat.RGFloat);
            int metres = (int)(PushRes * FloeCell);
            over = new RenderTexture(metres, metres, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R32_UInt)
            { name = "Ice Pushed Over", enableRandomWrite = true, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            over.Create();
            return true;
        }

        static RenderTexture Grid(int res, RenderTextureFormat format)
        {
            var rt = new RenderTexture(res, res, 0, format, RenderTextureReadWrite.Linear)
            { name = "Ice Push", enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            rt.Create();
            return rt;
        }

        // ------------------------------------------------------------------ the floes' pattern

        /// <summary>
        /// The small floes of one square of the pattern, 3–20 m across (#402): of all sizes, the large first, each filling the
        /// room its neighbours leave it, so that they fit each other and none lies over another. The slabs and the picture are
        /// made from the same ones, so one takes the other's place.
        /// </summary>
        static FloeKind[] MakeFloes(ulong stream)
        {
            var rng = new MapRandom(MapHash.Hash(0x1CEF10E5UL, stream));
            var kinds = new FloeKind[Pattern * Pattern];
            var radius = new float[kinds.Length];       // 0: no floe has its middle in this cell
            const int Tries = 40000, Near = 4;          // cells: two of the largest radii
            for (int t = 0; t < Tries; t++)
            {
                int x = rng.Range(0, Pattern), y = rng.Range(0, Pattern), k = y * Pattern + x;
                // not quite to the cell's edge: the picture tells a floe's cell by its middle, to 0.1 m
                float dx = rng.Range(-0.46f, 0.46f), dy = rng.Range(-0.46f, 0.46f), u = rng.NextFloat();
                // a few large ones, ever more smaller ones between them
                float r = 1.5f + 8f * u * u * u * (1f - 0.95f * Mathf.Sqrt(t / (float)Tries));
                if (radius[k] > 0f) continue;
                bool room = true;
                for (int j = -Near; j <= Near && room; j++)
                    for (int i = -Near; i <= Near && room; i++)
                    {
                        int o = Cell(x + i, y + j);
                        if (radius[o] <= 0f) continue;
                        var d = new Vector2(i + kinds[o].place.x - dx, j + kinds[o].place.y - dy) * FloeCell;
                        float need = 0.92f * (r + radius[o]);
                        room = d.sqrMagnitude >= need * need;
                    }
                if (!room) continue;
                radius[k] = r;
                // the large ones only where the ice lies thick
                kinds[k].place = new Vector4(dx, dy, Mathf.Lerp(rng.Range(0.03f, 1f), rng.Range(0.3f, 1f), Mathf.InverseLerp(3f, 8f, r)), rng.NextFloat());
                kinds[k].look = new Vector4(rng.Range(0.6f, 1.4f) * Mathf.Lerp(0.8f, 1.7f, Mathf.InverseLerp(1.5f, 9.5f, r)), 0.9f * r, 0f, 0f);
            }
            var far = new float[Corners];
            for (int k = 0; k < kinds.Length; k++)
            {
                if (radius[k] <= 0f) { kinds[k].place.z = 9f; continue; }
                int x = k % Pattern, y = k / Pattern;
                float gap = rng.Range(0.2f, 0.7f), turn = rng.Range(0f, 1f);
                for (int c = 0; c < Corners; c++)
                {
                    float a = (c + turn) * 2f * Mathf.PI / Corners;
                    var way = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    far[c] = radius[k] * rng.Range(1.25f, 1.75f);
                    for (int j = -Near - 1; j <= Near + 1; j++)
                        for (int i = -Near - 1; i <= Near + 1; i++)
                        {
                            int o = Cell(x + i, y + j);
                            if (o == k || radius[o] <= 0f) continue;
                            var d = new Vector2(i + kinds[o].place.x - kinds[k].place.x, j + kinds[o].place.y - kinds[k].place.y) * FloeCell;
                            float len = d.magnitude, along = Vector2.Dot(way, d) / len;
                            if (along <= 0.05f) continue;
                            float half = (len * len + radius[k] * radius[k] - radius[o] * radius[o]) / (2f * len) - gap;
                            far[c] = Mathf.Min(far[c], Mathf.Max(half, 0.3f) / along);
                        }
                }
                for (int c = 0; c < Corners; c++)
                {
                    // worn: never farther out than its room
                    float mean = 0.25f * far[(c + Corners - 1) % Corners] + 0.5f * far[c] + 0.25f * far[(c + 1) % Corners];
                    float a = (c + turn) * 2f * Mathf.PI / Corners, r = Mathf.Min(far[c], mean);
                    Corner(ref kinds[k], c, new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r);
                }
            }
            return kinds;

            static int Cell(int x, int y) => (y & (Pattern - 1)) * Pattern + (x & (Pattern - 1));
        }

        static void Corner(ref FloeKind f, int i, Vector2 at)
        {
            ref Vector4 v = ref f.c0;
            switch (i / 2) { case 1: v = ref f.c1; break; case 2: v = ref f.c2; break; case 3: v = ref f.c3; break; case 4: v = ref f.c4; break; case 5: v = ref f.c5; break; }
            if (i % 2 == 0) { v.x = at.x; v.y = at.y; } else { v.z = at.x; v.w = at.y; }
        }

        static Vector2 CornerOf(in FloeKind f, int i)
        {
            Vector4 v = (i / 2) switch { 0 => f.c0, 1 => f.c1, 2 => f.c2, 3 => f.c3, 4 => f.c4, _ => f.c5 };
            return i % 2 == 0 ? new Vector2(v.x, v.y) : new Vector2(v.z, v.w);
        }

        /// <summary>
        /// The picture of the pattern: r — a floe, g — from what thickness of the ice it is there, b — its shade, a — how near
        /// its edge. Middles: the way to the floe's middle, ±24 m: a ship's lane takes or leaves a floe whole. First every floe a third larger without r, so that g and b do not change across a floe's edge.
        /// </summary>
        static Texture2D Paint(FloeKind[] kinds, out Texture2D middles)
        {
            var ways = new byte[SpriteRes * SpriteRes * 2];
            System.Array.Fill(ways, (byte)128);
            var px = new Color32[SpriteRes * SpriteRes];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(0, 255, 128, 255);
            const float perM = SpriteRes / (Pattern * FloeCell);
            // how deep a texel lies in its floe, in texels (< 0: beside it): of two floes the one it lies deeper in has it
            var deep = new float[px.Length];
            System.Array.Fill(deep, float.MinValue);
            const float Round = 1.35f;      // a floe's numbers go on this far past its edge, for the coarser mips
            for (int k = 0; k < kinds.Length; k++)
            {
                var f = kinds[k];
                if (f.place.z > 1f) continue;
                float mx = (k % Pattern + 0.5f + f.place.x) * FloeCell * perM, my = (k / Pattern + 0.5f + f.place.y) * FloeCell * perM;
                for (int i = 0; i < Corners; i++)
                {
                    Vector2 a = CornerOf(f, i) * perM, b = CornerOf(f, (i + 1) % Corners) * perM;
                    float area = a.x * b.y - a.y * b.x;
                    if (Mathf.Abs(area) < 1e-4f) continue;
                    float toSide = Mathf.Abs(area) / (b - a).magnitude;
                    int x0 = Mathf.FloorToInt(mx + Round * Mathf.Min(0f, Mathf.Min(a.x, b.x))), x1 = Mathf.CeilToInt(mx + Round * Mathf.Max(0f, Mathf.Max(a.x, b.x)));
                    int y0 = Mathf.FloorToInt(my + Round * Mathf.Min(0f, Mathf.Min(a.y, b.y))), y1 = Mathf.CeilToInt(my + Round * Mathf.Max(0f, Mathf.Max(a.y, b.y)));
                    for (int y = y0; y <= y1; y++)
                        for (int x = x0; x <= x1; x++)
                        {
                            float qx = x + 0.5f - mx, qy = y + 0.5f - my;
                            float u = (qx * b.y - qy * b.x) / area, v = (a.x * qy - a.y * qx) / area;
                            if (u < 0f || v < 0f || u + v > Round) continue;
                            int at = (y & (SpriteRes - 1)) * SpriteRes + (x & (SpriteRes - 1));
                            float d = (1f - u - v) * toSide;
                            if (d <= deep[at]) continue;
                            deep[at] = d;
                            ways[2 * at] = (byte)Mathf.Clamp(Mathf.RoundToInt(128f - qx / perM * (127f / 24f)), 0, 255);
                            ways[2 * at + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(128f - qy / perM * (127f / 24f)), 0, 255);
                            // the edge is a slope 3 texels wide, half at the edge itself: the shader makes it sharp again at any
                            // size (Pictured, IceOnSea.hlsl); a plain yes or no was all steps near the camera
                            px[at] = new Color32((byte)(Mathf.Clamp01(0.5f + d / 3f) * 255f), (byte)(f.place.z * 255f), (byte)(f.place.w * 255f), (byte)(Mathf.Min(u + v, 1f) * 255f));
                        }
                }
            }
            middles = new Texture2D(SpriteRes, SpriteRes, TextureFormat.RG16, false, true)
            { name = "Ice Floes Middles", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Point };
            middles.SetPixelData(ways, 0);
            middles.Apply(false, true);
            var t = new Texture2D(SpriteRes, SpriteRes, TextureFormat.RGBA32, true, true)
            { name = "Ice Floes Picture", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
            t.SetPixels32(px);
            t.Apply(true, true);
            return t;
        }

        /// <summary>A floe's corners, the shader gives them their places: the top ring, then the same below (y = −1).</summary>
        static Mesh Slab()
        {
            const int N = Corners;
            var v = new Vector3[2 * N];
            for (int i = 0; i < N; i++)
            {
                float a = i * 2f * Mathf.PI / N;
                v[i] = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                v[N + i] = v[i] + Vector3.down;
            }
            var t = new List<int>();
            for (int i = 1; i + 1 < N; i++) t.AddRange(new[] { 0, i + 1, i });
            for (int i = 0; i < N; i++)
            {
                int j = (i + 1) % N;
                t.AddRange(new[] { i, j, N + i, j, N + j, N + i });
            }
            var m = new Mesh { name = "Floe" };
            m.SetVertices(v);
            m.SetTriangles(t, 0);
            m.UploadMeshData(true);
            return m;
        }

        void LateUpdate()
        {
            Shader.SetGlobalVector(FlipInfoId, Vector4.zero);     // until Flip has drawn it this frame
            if (field == null || !field.On || hidden || floeMat == null) return;
            var cam = Camera.main;
            if (cam == null) return;
            using var _ = PerfTimer.Measure("Ice");
            Vector3 eye = cam.transform.position;
            if (sweepStep >= 0f) SweepMoving();
            Drift();
            Bergs(cam, eye);
            Push(eye);
            if (!SweepNoSlabs) Floes(eye);
            if (!SweepNoSheets) sheets.Draw(planes, eye);
        }

        // ------------------------------------------------------------------ the icebergs in the sea's mirror (M21.6)

        static readonly int FlippedId = Shader.PropertyToID("_IceFlipped"), FlippedWayId = Shader.PropertyToID("_IceFlippedWay"), FlipInfoId = Shader.PropertyToID("_IceFlipInfo"),
            SkyUpId = Shader.PropertyToID("_IceSkyUp"), SkySideId = Shader.PropertyToID("_IceSkySide");
        const int FlipDivisor = 2, FlipBatch = 500;     // of the screen's sides, as the far islands'; the most instances in one draw
        static readonly Vector3[] SkyWays = { Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        static readonly Color[] sky = new Color[5];
        static IceRenderer current;
        readonly Matrix4x4[] batch = new Matrix4x4[FlipBatch];
        int flipPass;

        sealed class FlipData { public IceRenderer ice; }

        /// <summary>Draws the icebergs upside down under the sea, for the sea's pixels to read (SeaMirrorPass, before the sea):
        /// the simplest shape of each, with the detail the frame already has (Iceberg.shader, Flipped).</summary>
        internal static void Flip(RenderGraph graph, UniversalCameraData camera)
        {
            var ice = current;
            if (ice == null || !ice.field.On || ice.hidden || ice.bergMat == null || ice.flipSlope <= 0f || SweepNoMirror || GameSettings.IslandMirror == 0) return;
            Shader.SetGlobalVector(FlipInfoId, new Vector4(1f, ice.flipSlope * 1.1f + 0.05f, ice.field.Sea, 0f));     // the ripples play with it
            RenderSettings.ambientProbe.Evaluate(SkyWays, sky);
            Shader.SetGlobalVector(SkyUpId, Vector4.Max(sky[0], Vector4.zero));
            Shader.SetGlobalVector(SkySideId, Vector4.Max((sky[1] + sky[2] + sky[3] + sky[4]) * 0.25f, Vector4.zero));
            var size = camera.cameraTargetDescriptor;
            int w = Mathf.Max(1, size.width / FlipDivisor), h = Mathf.Max(1, size.height / FlipDivisor);
            using var builder = graph.AddRasterRenderPass<FlipData>("Icebergs upside down", out var data);
            data.ice = ice;
            var colour = Target("Icebergs upside down", GraphicsFormat.R16G16B16A16_SFloat);
            var way = Target("Icebergs upside down, how far", GraphicsFormat.R32_SFloat);
            builder.SetRenderAttachment(colour, 0);
            builder.SetRenderAttachment(way, 1);
            builder.SetRenderAttachmentDepth(Target("Icebergs upside down, depth", GraphicsFormat.D32_SFloat));
            builder.UseAllGlobalTextures(true);
            builder.SetGlobalTextureAfterPass(colour, FlippedId);
            builder.SetGlobalTextureAfterPass(way, FlippedWayId);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc((FlipData d, RasterGraphContext ctx) => d.ice.DrawFlipped(ctx.cmd));

            TextureHandle Target(string name, GraphicsFormat format) => graph.CreateTexture(new TextureDesc(w, h)
                { name = name, format = format, clearBuffer = true, clearColor = Color.clear, msaaSamples = MSAASamples.MSAA2x, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp });
        }

        void DrawFlipped(RasterCommandBuffer cmd)
        {
            var shapes = BergShape.All;
            for (int i = 0; i < shapes.Length; i++)
                for (int from = 0; from < flipped[i].Count; from += FlipBatch)
                {
                    int count = Mathf.Min(FlipBatch, flipped[i].Count - from);
                    flipped[i].CopyTo(from, batch, 0, count);
                    cmd.DrawMeshInstanced(shapes[i].lods[BergForge.Lods - 1], 0, bergMat, flipPass, batch, count);
                }
        }

        // ------------------------------------------------------------------ the ice the ships have moved (M21.9)

        void Drift()
        {
            float t = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime), most = 0.02f;
            IceDrift worst = null;
            foreach (var d in field.Drifts)
            {
                if (!drifted.TryGetValue(d, out var s)) drifted[d] = s = new Shown { stamped = d.rest };
                if (d.Awake || s.drawn)
                {
                    s.drawn = d.Awake;      // once more when it has come to rest
                    d.Drawn(t, out var at, out float yaw, out var lean);
                    if (d.berg)
                    {
                        var b = field.Bergs[d.index];
                        b.toWorld = field.At(b, at, yaw, lean);
                        field.Bergs[d.index] = b;
                    }
                    else sheets.Move(d, at, yaw, lean);
                }
                if (d.berg) continue;
                float off = (d.centre - s.stamped).magnitude + Mathf.Abs(d.yaw - s.stampedYaw) * d.radius;
                if (off > most) { most = off; worst = d; }
            }
            // one a frame: the one farthest from where the mask has it
            if (worst != null && mask != null && field.Map.mask != null) Stamp(worst);
        }

        /// <summary>The mask round a floe drawn again, with all the floes there where they lie now.</summary>
        void Stamp(IceDrift d)
        {
            float step = field.Map.size / IceMap.MaskSide;
            Vector2 c = (d.centre - field.Corner) / step;
            int x = Mathf.Clamp(Mathf.RoundToInt(c.x) - PatchSide / 2, 0, IceMap.MaskSide - PatchSide), y = Mathf.Clamp(Mathf.RoundToInt(c.y) - PatchSide / 2, 0, IceMap.MaskSide - PatchSide);
            System.Array.Clear(patch, 0, patch.Length);
            stamp.Over(patch, 0, PatchSide, x, y, PatchSide, PatchSide, step);
            foreach (int k in field.NearFloes(d.centre, PatchSide * step * 0.5f + 12f))
            {
                var f = field.Floes[k];
                int n = f.outline.Length;
                if (line.Length < 2 * n) line = new float[2 * n];
                for (int i = 0; i < n; i++) { var p = f.outline[i] - f.centre; line[2 * i] = p.x; line[2 * i + 1] = p.y; }
                stamp.Put(f.centre.x - field.Corner.x, f.centre.y - field.Corner.y, f.radius, line, 0, n);
            }
            var t = patches[patchNext];
            if (t == null) t = patches[patchNext] = new Texture2D(PatchSide, PatchSide, TextureFormat.R8, false, true) { name = "Ice Mask Patch" };
            patchNext = (patchNext + 1) % patches.Length;
            t.SetPixelData(patch, 0);
            t.Apply(false, false);
            Graphics.CopyTexture(t, 0, 0, 0, 0, PatchSide, PatchSide, mask, 0, 0, x, y);
            var s = drifted[d];
            s.stamped = d.centre; s.stampedYaw = d.yaw;
        }

        // ------------------------------------------------------------------ icebergs

        void Bergs(Camera cam, Vector3 eye)
        {
            foreach (var l in shown) l.Clear();
            foreach (var l in fading) l.Clear();
            foreach (var l in casting) l.Clear();
            foreach (var l in flipped) l.Clear();
            flipSlope = 0f;
            GeometryUtility.CalculateFrustumPlanes(cam, planes);
            var flat = new Vector2(eye.x, eye.z);
            var shapes = BergShape.All;
            // how long a shadow is for a metre of height: a low sun's reaches far into the view
            var sun = RenderSettings.sun;
            Vector3 ray = sun != null ? sun.transform.forward : new Vector3(0.7f, -0.7f, 0f);
            float longer = new Vector2(ray.x, ray.z).magnitude / Mathf.Max(-ray.y, 0.02f);
            float shadowReach = GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp ? urp.shadowDistance : 300f;
            shadowReach = Mathf.Min(shadowReach, cam.farClipPlane);
            foreach (var b in field.Bergs)
            {
                float far = (b.centre - flat).magnitude;
                float shade = Mathf.Min(shapes[b.shapeIndex].top * b.toWorld.m11 * longer, 700f);
                if (far < shadowReach + b.radius * 1.2f + shade) casting[b.shapeIndex].Add(b.toWorld);
                var at = new Vector3(b.centre.x, field.Sea, b.centre.y);
                bool seen = true;
                for (int p = 0; p < 6 && seen; p++) seen = planes[p].GetDistanceToPoint(at) > -b.radius * 2f;
                if (!seen) continue;
                // in the sea too, unless only a few pixels high there; the frame's planes hold for it upside down as well
                if (b.radius > far * 0.0025f)
                {
                    flipped[b.shapeIndex].Add(b.toWorld);
                    flipSlope = Mathf.Max(flipSlope, (shapes[b.shapeIndex].top * b.toWorld.m11 + Mathf.Max(eye.y - field.Sea, 0f)) / Mathf.Max(far - b.radius * 1.2f, 1f));
                }
                var reach = b.shapeIndex < IceMap.OrdinaryShapes ? OrdinaryReach : GiantReach;
                for (int k = 0; k < BergForge.Lods; k++)
                    if ((k == 0 || far > reach[k - 1] * FadeFrom) && (k == reach.Length || far < reach[k]))
                        (k > 0 && far < reach[k - 1] * 1.01f || k < reach.Length && far > reach[k] * FadeFrom * 0.99f ? fading : shown)[b.shapeIndex, k].Add(b.toWorld);
            }
            if (SweepNoBergs) return;
            var rp = new RenderParams(bergMat) { worldBounds = new Bounds(eye, Vector3.one * 20000f), receiveShadows = true };
            for (int i = 0; i < shapes.Length; i++)
            {
                rp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                rp.material = bergMat;
                rp.matProps = null;
                if (casting[i].Count > 0 && !SweepNoBergShadows) Graphics.RenderMeshInstanced(rp, shapes[i].lods[1], 0, casting[i]);
                rp.shadowCastingMode = ShadowCastingMode.Off;
                for (int k = 0; k < BergForge.Lods; k++)
                {
                    rp.matProps = bands[i < IceMap.OrdinaryShapes ? 0 : 1, k];
                    rp.material = bergMat;
                    if (shown[i, k].Count > 0) Graphics.RenderMeshInstanced(rp, shapes[i].lods[k], 0, shown[i, k]);
                    rp.material = bergFades;
                    if (fading[i, k].Count > 0) Graphics.RenderMeshInstanced(rp, shapes[i].lods[k], 0, fading[i, k]);
                }
            }
        }

        // ------------------------------------------------------------------ floes

        void Floes(Vector3 eye)
        {
            Shader.SetGlobalTexture(PushTexId, pushA);
            Shader.SetGlobalVector(PushRectId, new Vector4(pushAt.x, pushAt.y, FloeCell, pushPlaced ? PushRes : 0f));
            Shader.SetGlobalTexture(LaneTexId, laneA);
            Shader.SetGlobalTexture(OverTexId, over);
            Shader.SetGlobalVector(LaneRectId, new Vector4(laneAt.x, laneAt.y, LaneCell, pushPlaced ? LaneRes : 0f));
            // the blocks of the square round the camera that are in view
            const int Across = 10;     // the nearest whole blocks: 360 m and more each way
            const float Wide = Block * FloeCell;
            int bx = Mathf.RoundToInt(eye.x / Wide) - Across / 2, by = Mathf.RoundToInt(eye.z / Wide) - Across / 2, seen = 0;
            for (int j = by; j < by + Across; j++)
                for (int i = bx; i < bx + Across; i++)
                {
                    // the floes reach out of their block: pushed, and by their own size
                    var box = new Bounds(new Vector3((i + 0.5f) * Wide, field.Sea, (j + 0.5f) * Wide), new Vector3(Wide + 50f, 30f, Wide + 50f));
                    if (box.SqrDistance(eye) < SlabReach * SlabReach && GeometryUtility.TestPlanesAABB(planes, box)) blocks[seen++] = new Vector4(i * Block, j * Block, 0f, 0f);
                }
            Shader.SetGlobalVectorArray(BlocksId, blocks);
            floeMat.SetVector(GridId, new Vector4(0f, 0f, 0f, FloeCell));
            floeMat.SetFloat(SeaId, field.Sea);
            var rp = new RenderParams(floeMat)
            {
                worldBounds = new Bounds(new Vector3(eye.x, field.Sea, eye.z), new Vector3(SlabReach * 2f, 40f, SlabReach * 2f)),
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true,
            };
            if (seen > 0) Graphics.RenderMeshPrimitives(rp, slab, 0, seen * Block * Block);

            farMat.SetFloat(SeaId, field.Sea);
            rp.material = farMat;
            rp.worldBounds = new Bounds(new Vector3(eye.x, field.Sea, eye.z), new Vector3(20000f, 60f, 20000f));
            rp.receiveShadows = false;
            Graphics.RenderMeshPrimitives(rp, upright, 0, FarRings * FarSide * FarSide);
        }

        // ------------------------------------------------------------------ the floes pushed aside

        /// <summary>
        /// The map of the pushes round the ship nearest the camera: the hulls shove the floes before and beside them, and
        /// they come back while she goes on ≈ LaneLength.
        /// </summary>
        void Push(Vector3 eye)
        {
            ShipTeam focus = null;
            float nearest = float.MaxValue;
            foreach (var s in ShipTeam.All)
            {
                if (s == null || s.Hull == null || !s.isActiveAndEnabled) continue;
                float d = (s.transform.position - eye).sqrMagnitude;
                if (d < nearest) { nearest = d; focus = s; }
            }
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            if (focus == null || dt <= 0f) return;

            const float half = PushRes * FloeCell * 0.5f;
            Vector3 c = focus.transform.position;
            var at = new Vector2Int(Mathf.RoundToInt(c.x / FloeCell) - PushRes / 2, Mathf.RoundToInt(c.z / FloeCell) - PushRes / 2);
            var lane = new Vector2Int(Mathf.RoundToInt(c.x / LaneCell) - LaneRes / 2, Mathf.RoundToInt(c.z / LaneCell) - LaneRes / 2);
            // a new battle: nothing is kept
            Vector2Int shift = pushPlaced ? at - pushAt : new Vector2Int(PushRes * 2, 0), laneShift = pushPlaced ? lane - laneAt : new Vector2Int(LaneRes * 2, 0);
            pushPlaced = true;
            pushAt = at;
            laneAt = lane;

            int n = 0;
            float widest = 4f, fastest = 0f;
            foreach (var s in ShipTeam.All)
            {
                if (n == MaxShips) break;
                var h = s != null ? s.Hull : null;
                if (h == null || !s.isActiveAndEnabled) continue;
                Vector3 p = s.transform.position;
                if (Mathf.Abs(p.x - c.x) > half + h.Length || Mathf.Abs(p.z - c.z) > half + h.Length) continue;
                float most = 0f;
                for (int k = 0; k < 16; k++)
                {
                    float w = h.halfWidths != null && k < h.halfWidths.Length ? h.halfWidths[k] : 0f;
                    widths[n * 4 + k / 4][k % 4] = w;
                    most = Mathf.Max(most, w);
                }
                widest = Mathf.Max(widest, most);
                Vector3 right = h.transform.right;
                right.y = 0f;
                right.Normalize();
                hulls[n] = new Vector4(h.zMin, h.zMax, h.centerX, most);
                places[n] = new Vector4(p.x, p.z, 0f, 0f);
                rights[n] = new Vector4(right.x, right.z, 0f, 0f);
                Vector3 v = s.Velocity;
                fastest = Mathf.Max(fastest, v.magnitude);
                moves[n] = new Vector4(v.x, v.z, s.Body != null ? s.Body.angularVelocity.y : 0f, 0f);
                n++;
            }
            float speed = Mathf.Clamp(new Vector2(focus.Velocity.x, focus.Velocity.z).magnitude, 2f, 10f);

            push.SetInt("_Res", PushRes);
            push.SetInt("_LaneRes", LaneRes);
            push.SetInts("_Shift", shift.x, shift.y);
            push.SetInts("_LaneShift", laneShift.x, laneShift.y);
            push.SetVector("_Grid", new Vector4(at.x, at.y, FloeCell, dt));
            push.SetVector("_LaneGrid", new Vector4(lane.x, lane.y, LaneCell, dt));
            // x: m the floes come back this step (about a half-width over the lane's length); y: the slush closes by this;
            // z: how far a floe may be shoved by the others in a step; w: the white along her sides fades by this
            push.SetVector("_Back", new Vector4((widest + 5f) * speed / LaneLength * dt, speed / LaneLength * dt, (fastest + 3f) * dt, speed / WhiteLength * dt));
            push.SetVector(DensityRectId, new Vector4(field.Corner.x, field.Corner.y, 1f / field.Map.size, 0f));
            push.SetInt("_Ships", n);
            push.SetVectorArray("_Hulls", hulls);
            push.SetVectorArray("_Places", places);
            push.SetVectorArray("_Rights", rights);
            push.SetVectorArray("_Moves", moves);
            push.SetVectorArray("_Widths", widths);

            // the hulls' push, then the floes' own on each other
            push.SetTexture(0, DensityTexId, density);
            push.SetBuffer(0, "_Floes", floes);
            push.SetBuffer(1, "_Floes", floes);
            bool sheetsOn = mask != null && field.Map.mask != null;
            push.SetVector(MaskRectId, new Vector4(field.Corner.x, field.Corner.y, 1f / field.Map.size, sheetsOn ? 1f : 0f));
            for (int k = 0; k < 2; k++) push.SetTexture(k, MaskTexId, sheetsOn ? mask : Texture2D.blackTexture);
            push.SetTexture(0, MaskRestTexId, sheetsOn ? maskRest : Texture2D.blackTexture);
            for (int step = 0; step <= RelaxSteps; step++)
            {
                int kernel = step == 0 ? 0 : 1;
                push.SetTexture(kernel, "_Prev", pushA);
                push.SetTexture(kernel, "_Out", pushB);
                push.Dispatch(kernel, PushRes / 8, PushRes / 8, 1);
                (pushA, pushB) = (pushB, pushA);
            }
            push.SetTexture(2, "_PrevLane", laneA);
            push.SetTexture(2, "_OutLane", laneB);
            push.Dispatch(2, LaneRes / 8, LaneRes / 8, 1);
            (laneA, laneB) = (laneB, laneA);

            push.SetTexture(3, "_Over", over);
            push.Dispatch(3, over.width / 8, over.width / 8, 1);
            push.SetBuffer(4, "_Floes", floes);
            push.SetTexture(4, "_Prev", pushA);
            push.SetTexture(4, "_Over", over);
            push.Dispatch(4, PushRes / 8, PushRes / 8, 1);
        }
    }
}
