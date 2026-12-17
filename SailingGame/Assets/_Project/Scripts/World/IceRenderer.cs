using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.Rendering;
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
        const float LaneLength = 75f;
        /// <summary>Times a frame the floes push each other apart.</summary>
        const int RelaxSteps = 3;
        /// <summary>The floes are slabs to here, a picture on the sea beyond, m.</summary>
        const float SlabReach = 320f;
        const float FloeCell = 5f;          // m
        const int Pattern = 32;             // the floes repeat after this many cells (a power of two)
        const int Corners = 7;
        /// <summary>The far floes (IceFloes.shader, FarFloe): rings, each twice as far as the last (to 7.7 km), and cells a side in each.</summary>
        const int FarRings = 5, FarSide = 80;
        const int SpriteRes = 1024;

        struct FloeKind
        {
            public Vector4 place;           // xy: off its cell's middle, in cells; z: from this thickness it is there; w: shade
            public Vector4 look;            // x: its height; y: its radius, m
            public Vector4 corner01, corner23, corner45, corner6;   // m from its middle
        }

        IceField field;
        Material bergMat, floeMat, farMat, slushMat;
        Mesh slab, upright;
        ComputeShader push;
        ComputeBuffer floes;
        RenderTexture pushA, pushB, laneA, laneB;
        Vector2Int pushAt, laneAt;
        bool pushPlaced, hidden;
        Texture2D density, sprite, scatter;
        readonly List<Matrix4x4>[,] shown = new List<Matrix4x4>[IceMap.ShapeCount, BergForge.Lods];
        readonly List<Matrix4x4>[] casting = new List<Matrix4x4>[IceMap.ShapeCount];
        readonly MaterialPropertyBlock[,] bands = new MaterialPropertyBlock[2, BergForge.Lods];   // ordinary, giants
        readonly Plane[] planes = new Plane[6];
        readonly Vector4[] hulls = new Vector4[MaxShips], places = new Vector4[MaxShips], rights = new Vector4[MaxShips],
            moves = new Vector4[MaxShips], widths = new Vector4[MaxShips * 4];

        static readonly int PushTexId = Shader.PropertyToID("_IcePushTex"), PushRectId = Shader.PropertyToID("_IcePushRect"),
            LaneTexId = Shader.PropertyToID("_IceLaneTex"), LaneRectId = Shader.PropertyToID("_IceLaneRect"),
            DensityTexId = Shader.PropertyToID("_IceDensityTex"), DensityRectId = Shader.PropertyToID("_IceDensityRect"),
            GridId = Shader.PropertyToID("_FloeGrid"), SeaId = Shader.PropertyToID("_IceSea"), ReachId = Shader.PropertyToID("_IceSlabReach");

        void Awake()
        {
            field = GetComponent<IceField>();
            field.Changed += Prepare;
            if (field.On) Prepare();
        }

        void OnDestroy()
        {
            if (field != null) field.Changed -= Prepare;
            FadeShadows(false);
            if (pushA != null) pushA.Release();
            if (pushB != null) pushB.Release();
            if (laneA != null) laneA.Release();
            if (laneB != null) laneB.Release();
            floes?.Release();
            Destroy(density);
            Destroy(sprite);
            Destroy(scatter);
            Destroy(floeMat);
            Destroy(farMat);
            Destroy(upright);
            Destroy(slushMat);
            Destroy(slab);
        }

        /// <summary>A battle in the ice begins (or one out of it).</summary>
        void Prepare()
        {
            pushPlaced = false;
            if (!enabled) return;
            if (field.On && floeMat == null && !MakeArt()) { enabled = false; return; }
            SlushOnSea(field.On);
            FadeShadows(field.On);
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
        }

        void FadeShadows(bool on)
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp) || on == ownShadowFade >= 0f) return;
            if (on) { ownShadowFade = urp.cascadeBorder; urp.cascadeBorder = Mathf.Max(ownShadowFade, ShadowFade); }
            else { urp.cascadeBorder = ownShadowFade; ownShadowFade = -1f; }
        }

        /// <summary>PerfSweep: the ice is not drawn, or not its slush (the sea's second material) only.</summary>
        public void Sweep(bool all, bool slush)
        {
            hidden = !all;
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
            push = Resources.Load<ComputeShader>("IcePush");
            if (bergMat == null || floeShader == null || slush == null || push == null)
            {
                Debug.LogError("[Ice] art missing in Resources (IcebergInstanced, IceFloes, IceSlush, IcePush): the ice is not drawn");
                return false;
            }
            for (int i = 0; i < casting.Length; i++)
            {
                casting[i] = new List<Matrix4x4>();
                for (int k = 0; k < BergForge.Lods; k++) shown[i, k] = new List<Matrix4x4>();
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
            slab = Slab();
            var kinds = MakeFloes();
            floes = new ComputeBuffer(kinds.Length, 6 * 16);
            floes.SetData(kinds);
            sprite = Paint(kinds);
            scatter = Paint(Scatter());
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
            slushMat.SetTexture("_IceSpriteTex", sprite);
            slushMat.SetTexture("_IceScatterTex", scatter);
            slushMat.SetFloat("_IceSpriteTile", Pattern * FloeCell);
            pushA = Grid(PushRes, RenderTextureFormat.ARGBHalf);
            pushB = Grid(PushRes, RenderTextureFormat.ARGBHalf);
            laneA = Grid(LaneRes, RenderTextureFormat.RGHalf);
            laneB = Grid(LaneRes, RenderTextureFormat.RGHalf);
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

        /// <summary>The floes of one square of the pattern: the slabs and the picture are made from the same ones, so one takes the other's place.</summary>
        static FloeKind[] MakeFloes()
        {
            var rng = new MapRandom(MapHash.Hash(0x1CEF10E5UL, 3UL));
            var kinds = new FloeKind[Pattern * Pattern];
            const float Turn = 2f * Mathf.PI / Pattern;
            for (int k = 0; k < kinds.Length; k++)
            {
                // the rows of cells bent, so that no square grid shows (the same after Pattern cells)
                int x = k % Pattern, y = k / Pattern;
                float dx = 0.8f * Mathf.Sin(Turn * 2 * y + 1f) + 0.5f * Mathf.Sin(Turn * (3 * x + y)) + rng.Range(-0.35f, 0.35f);
                float dy = 0.8f * Mathf.Sin(Turn * 2 * x + 2f) + 0.5f * Mathf.Sin(Turn * (3 * y - x) + 4f) + rng.Range(-0.35f, 0.35f);
                kinds[k] = MakeFloe(ref rng, FloeCell * rng.Range(0.36f, 0.64f), new Vector2(dx, dy));
            }
            Apart(kinds);
            return kinds;
        }

        static FloeKind MakeFloe(ref MapRandom rng, float radius, Vector2 place)
        {
            var p = new Vector2[Corners];
            float turn = rng.Range(0f, 2f * Mathf.PI), narrow = rng.Range(0.65f, 1f);
            float c = Mathf.Cos(turn), s = Mathf.Sin(turn);
            for (int i = 0; i < Corners; i++)
            {
                float a = i * 2f * Mathf.PI / Corners, r = radius * rng.Range(0.76f, 1.1f);
                float x = Mathf.Cos(a) * r, z = Mathf.Sin(a) * r * narrow;
                p[i] = new Vector2(x * c - z * s, x * s + z * c);
            }
            return new FloeKind
            {
                place = new Vector4(place.x, place.y, rng.Range(0.03f, 1f), rng.NextFloat()),
                look = new Vector4(rng.Range(0.6f, 1.4f), 0f, 0f, 0f),
                corner01 = new Vector4(p[0].x, p[0].y, p[1].x, p[1].y), corner23 = new Vector4(p[2].x, p[2].y, p[3].x, p[3].y),
                corner45 = new Vector4(p[4].x, p[4].y, p[5].x, p[5].y), corner6 = new Vector4(p[6].x, p[6].y, 0f, 0f),
            };
        }

        /// <summary>Floes of all sizes thrown over the pattern's square wherever there is room: the picture that is shown enlarged far off.</summary>
        static FloeKind[] Scatter()
        {
            var rng = new MapRandom(MapHash.Hash(0x1CEF10E5UL, 4UL));
            const float size = Pattern * FloeCell;
            var kinds = new List<FloeKind>();
            var put = new List<Vector3>();      // x, y, radius
            for (int n = 0; n < 900; n++)
            {
                float radius = Mathf.Lerp(11f, 1.6f, Mathf.Pow(n / 900f, 0.4f));   // the large first
                for (int tries = 0; tries < 40; tries++)
                {
                    float x = rng.Range(0f, size), y = rng.Range(0f, size);
                    bool room = true;
                    foreach (var o in put)
                    {
                        float dx = Mathf.Abs(o.x - x), dy = Mathf.Abs(o.y - y), need = o.z + radius;
                        dx = Mathf.Min(dx, size - dx);
                        dy = Mathf.Min(dy, size - dy);
                        if (dx * dx + dy * dy < need * need) { room = false; break; }
                    }
                    if (!room) continue;
                    put.Add(new Vector3(x, y, radius));
                    // Paint counts the place from the middle of the cell of its number
                    int k = kinds.Count;
                    kinds.Add(MakeFloe(ref rng, radius, new Vector2(x / FloeCell - k % Pattern - 0.5f, y / FloeCell - k / Pattern - 0.5f)));
                    break;
                }
            }
            return kinds.ToArray();
        }

        /// <summary>Makes the floes as small as it takes for none to lie over another: the ships' pushes keep them so (IcePush.compute).</summary>
        static void Apart(FloeKind[] kinds)
        {
            var radius = new float[kinds.Length];
            for (int k = 0; k < kinds.Length; k++)
                for (int i = 0; i < Corners; i++) radius[k] = Mathf.Max(radius[k], CornerOf(kinds[k], i).magnitude);
            for (int k = 0; k < kinds.Length; k++)
            {
                float fit = 1f;
                for (int y = -3; y <= 3; y++)
                    for (int x = -3; x <= 3; x++)
                    {
                        if (x == 0 && y == 0) continue;
                        int o = ((k / Pattern + y) & (Pattern - 1)) * Pattern + ((k % Pattern + x) & (Pattern - 1));
                        float dx = (x + kinds[o].place.x - kinds[k].place.x) * FloeCell, dz = (y + kinds[o].place.y - kinds[k].place.y) * FloeCell;
                        fit = Mathf.Min(fit, 0.98f * Mathf.Sqrt(dx * dx + dz * dz) / (radius[k] + radius[o]));
                    }
                ref var f = ref kinds[k];
                f.look.y = radius[k] * fit;
                f.corner01 *= fit; f.corner23 *= fit; f.corner45 *= fit; f.corner6 *= fit;
            }
        }

        static Vector2 CornerOf(in FloeKind f, int i)
        {
            Vector4 v = i < 2 ? f.corner01 : i < 4 ? f.corner23 : i < 6 ? f.corner45 : f.corner6;
            return i % 2 == 0 ? new Vector2(v.x, v.y) : new Vector2(v.z, v.w);
        }

        /// <summary>
        /// The picture of the pattern: r — a floe, g — from what thickness of the ice it is there, b — its shade, a — how near
        /// its edge. First every floe a third larger without r, so that g and b do not change across a floe's edge.
        /// </summary>
        static Texture2D Paint(FloeKind[] kinds)
        {
            var px = new Color32[SpriteRes * SpriteRes];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(0, 255, 128, 255);
            const float perM = SpriteRes / (Pattern * FloeCell);
            for (int pass = 0; pass < 2; pass++)
                for (int k = 0; k < kinds.Length; k++)
                {
                    var f = kinds[k];
                    float mx = (k % Pattern + 0.5f + f.place.x) * FloeCell * perM, my = (k / Pattern + 0.5f + f.place.y) * FloeCell * perM;
                    float grow = perM * (pass == 0 ? 1.35f : 1f);
                    for (int i = 0; i < Corners; i++)
                    {
                        Vector2 a = CornerOf(f, i) * grow, b = CornerOf(f, (i + 1) % Corners) * grow;
                        float area = a.x * b.y - a.y * b.x;
                        if (Mathf.Abs(area) < 1e-4f) continue;
                        int x0 = Mathf.FloorToInt(mx + Mathf.Min(0f, Mathf.Min(a.x, b.x))), x1 = Mathf.CeilToInt(mx + Mathf.Max(0f, Mathf.Max(a.x, b.x)));
                        int y0 = Mathf.FloorToInt(my + Mathf.Min(0f, Mathf.Min(a.y, b.y))), y1 = Mathf.CeilToInt(my + Mathf.Max(0f, Mathf.Max(a.y, b.y)));
                        for (int y = y0; y <= y1; y++)
                            for (int x = x0; x <= x1; x++)
                            {
                                float qx = x + 0.5f - mx, qy = y + 0.5f - my;
                                float u = (qx * b.y - qy * b.x) / area, v = (a.x * qy - a.y * qx) / area;
                                if (u < 0f || v < 0f || u + v > 1f) continue;
                                px[(y & (SpriteRes - 1)) * SpriteRes + (x & (SpriteRes - 1))] =
                                    new Color32((byte)(pass * 255), (byte)(f.place.z * 255f), (byte)(f.place.w * 255f), (byte)((u + v) * 255f));
                            }
                    }
                }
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
            if (!field.On || hidden || floeMat == null) return;
            var cam = Camera.main;
            if (cam == null) return;
            using var _ = PerfTimer.Measure("Ice");
            Vector3 eye = cam.transform.position;
            Bergs(cam, eye);
            Push(eye);
            Floes(eye);
        }

        // ------------------------------------------------------------------ icebergs

        void Bergs(Camera cam, Vector3 eye)
        {
            foreach (var l in shown) l.Clear();
            foreach (var l in casting) l.Clear();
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
                var reach = b.shapeIndex < IceMap.OrdinaryShapes ? OrdinaryReach : GiantReach;
                for (int k = 0; k < BergForge.Lods; k++)
                    if ((k == 0 || far > reach[k - 1] * FadeFrom) && (k == reach.Length || far < reach[k])) shown[b.shapeIndex, k].Add(b.toWorld);
            }
            var rp = new RenderParams(bergMat) { worldBounds = new Bounds(eye, Vector3.one * 20000f), receiveShadows = true };
            for (int i = 0; i < shapes.Length; i++)
            {
                rp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                rp.matProps = null;
                if (casting[i].Count > 0) Graphics.RenderMeshInstanced(rp, shapes[i].lods[1], 0, casting[i]);
                rp.shadowCastingMode = ShadowCastingMode.Off;
                for (int k = 0; k < BergForge.Lods; k++)
                {
                    if (shown[i, k].Count == 0) continue;
                    rp.matProps = bands[i < IceMap.OrdinaryShapes ? 0 : 1, k];
                    Graphics.RenderMeshInstanced(rp, shapes[i].lods[k], 0, shown[i, k]);
                }
            }
        }

        // ------------------------------------------------------------------ floes

        void Floes(Vector3 eye)
        {
            Shader.SetGlobalTexture(PushTexId, pushA);
            Shader.SetGlobalVector(PushRectId, new Vector4(pushAt.x, pushAt.y, FloeCell, pushPlaced ? PushRes : 0f));
            Shader.SetGlobalTexture(LaneTexId, laneA);
            Shader.SetGlobalVector(LaneRectId, new Vector4(laneAt.x, laneAt.y, LaneCell, pushPlaced ? LaneRes : 0f));
            int side = Mathf.CeilToInt(SlabReach / FloeCell) * 2;
            // the cell under the camera less half the square: where the first one is
            floeMat.SetVector(GridId, new Vector4(Mathf.Floor(eye.x / FloeCell) - side / 2, Mathf.Floor(eye.z / FloeCell) - side / 2, side, FloeCell));
            floeMat.SetFloat(SeaId, field.Sea);
            var rp = new RenderParams(floeMat)
            {
                worldBounds = new Bounds(new Vector3(eye.x, field.Sea, eye.z), new Vector3(SlabReach * 2f, 40f, SlabReach * 2f)),
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true,
            };
            Graphics.RenderMeshPrimitives(rp, slab, 0, side * side);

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
            push.SetVector("_Back", new Vector4((widest + 5f) * speed / LaneLength * dt, speed / LaneLength * dt, (fastest + 3f) * dt, 3f * speed / LaneLength * dt));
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
        }
    }
}
