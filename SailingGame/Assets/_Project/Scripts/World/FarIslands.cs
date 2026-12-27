using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The career's islands past the terrain, to the horizon (MECHANICS.md M22.10, #307): models of the near ones, a band of
    /// the horizon baked round the camera for the rest (as the far clouds' panorama), their shadow in the clouds' shadow map
    /// and their place in the sea's mirror. The heights (<see cref="FarLand"/>) are made on the worker with the square's
    /// terrain and kept from one square of the world to the next.
    /// </summary>
    public sealed class FarIslands : MonoBehaviour
    {
        /// <summary>The horizon is baked again when the camera has gone this far, m; the new one comes in over so many s.</summary>
        const float BakeEvery = 50f, FadeFor = 1f;

        // ---- the heights, for the square being made or shown
        static FarLand land;
        static WorldData landOf;
        static Task<FarLand> ready;

        /// <summary>With <see cref="IslandMap.StartPlace"/>: raises the islands round the square after its terrain is made.</summary>
        /// <param name="real">the whole island's own terrain, from its file (worker)</param>
        internal static void Prepare(WorldData world, WorldPlace place, MapGenSettings st, Task terrain, Func<int, MapData> real)
        {
            if (SailingGame.Core.Looks.Off) return;
            FarLand.All = Array.IndexOf(Environment.GetCommandLineArgs(), "-voyageFarOver") >= 0;
            if (landOf != world) { land = new FarLand(world, st); landOf = world; ready = null; }
            var of = land;
            var hole = FarLand.Hole.Of(place, st);
            var before = ready;   // one at a time: they share the islands
            ready = Task.Run(async () =>
            {
                MapThreads.InBackground();
                if (before != null) try { await before; } catch (Exception) { }
                try { await terrain; } catch (Exception) { return null; }
                var t = Stopwatch.StartNew();
                lock (of)
                {
                    of.Gather(hole);
                    long raised = t.ElapsedMilliseconds;
                    var here = WorldTerrain.IslandsIn(world, place, st);
                    int refined = 0;
                    foreach (int i in of.Cut(hole))
                        if (here.Contains(i)) { var own = real(i); of.Refine(i, own, IslandMap.VolcanoBare(own, (ulong)own.seed)); refined++; }
                    Debug.Log($"[Far] {of.Count} islands raised in {raised} ms, {refined} by their terrain in {t.ElapsedMilliseconds - raised} ms");
                }
                return of;
            });
        }

        // ---- the scene

        static readonly int HorizonId = Shader.PropertyToID("_FarHorizon"), HorizonWasId = Shader.PropertyToID("_FarHorizonWas"),
            OriginId = Shader.PropertyToID("_FarOrigin"), InfoId = Shader.PropertyToID("_FarInfo"), SkyUpId = Shader.PropertyToID("_FarSkyUp"), SkySideId = Shader.PropertyToID("_FarSkySide"), FlipId = Shader.PropertyToID("_FarFlip"), FlippedId = Shader.PropertyToID("_FarFlipped"), FlipInfoId = Shader.PropertyToID("_FarFlipInfo"), BandId = Shader.PropertyToID("_FarBand"),
            HoleId = Shader.PropertyToID("_FarHole"), SunId = Shader.PropertyToID("_WeatherSunDir"),
            LandId = Shader.PropertyToID("_FarLand"), LandRectId = Shader.PropertyToID("_FarLandRect");

        /// <summary>The islands' shadow on the sea (r, g: the light left) and its place as _CloudShadowRect; null: none.</summary>
        internal static Texture2D ShadeMap { get; private set; }
        internal static Vector4 ShadeRect { get; private set; }
        /// <summary>How far the camera sees on a voyage, m: the terrain from corner to corner, and the sky of Unity a little
        /// before the far plane (8 km of the scene cut the terrain's far side off, the models past it stayed).</summary>
        const float SeeFar = 16000f;
        static readonly Vector3[] Around = { Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        readonly Color[] light = new Color[5];

        /// <summary>#333: the models stand on the terrain's place too, no damp air over them: the same land by its own trees and by
        /// their picture, to compare (IslandViewCapture: -voyageFarOver, which hides the terrain).</summary>
        internal static bool SweepOver;
        bool over;
        /// <summary>For the performance sweep.</summary>
        internal static bool SweepHidden, SweepNoModels, SweepNoMirror, SweepNoShade, SweepNoVapour, SweepNearPlane, SweepNoShoals, SweepFlipUnread;

        sealed class Baked { public ushort[] horizon; public byte[] shade; public Vector2 at; public Vector3 sun; public float top, ridgeTop; public long ms; }

        Task<FarLand> mine;
        FarLand.Hole hole;
        Vector2 middle;             // the scene's zero, world m
        readonly List<GameObject> models = new List<GameObject>();
        readonly List<UnityEngine.Object> own = new List<UnityEngine.Object>();
        Texture2D now, was;
        Material band;
        MeshRenderer bandRenderer;
        Task<Baked> baking;
        Vector2 bakedAt, nowAt, wasAt;   // asked for; the horizons shown
        Vector3 bakedSun;
        float bakedEye;
        float fade = 1f, top = FarLand.Nothing, ridgeTop = FarLand.Nothing, wasRidgeTop = FarLand.Nothing;
        bool begun, shown;
        ushort[][] land2;     // FarLand.LandMap as halves, by levels
        byte[] hollows;                 // FarLand.Hollows
        static readonly int HollowId = Shader.PropertyToID("_LandHollow"), HollowRectId = Shader.PropertyToID("_LandHollowRect");
        float landTop;
        Task mapping;
        IslandFlora.Instance[] fringe;
        int bakes;

        /// <summary>The damp air over the far woods: how thick at its thickest (0…1) and its brightness (a share of the sky's
        /// light). The user's, 2026-12-23.</summary>
        const float MurkThick = 0.44f, MurkLight = 0.2f;
        bool noShoals;
        float foggy;   // 0…1, faded as the sea's fog: a pale vapour over all the land instead (WeatherFog.hlsl LandVapour)
        static readonly int VapourId = Shader.PropertyToID("_LandVapour");
        static readonly int WoodsId = Shader.PropertyToID("_FarWoodsShare");
        static readonly int MurkId = Shader.PropertyToID("_FarMurk");
        internal static bool Shown { get; private set; }

        internal static void Begin(WorldPlace place, MapGenSettings st)
        {
            if (SailingGame.Core.Looks.Off || ready == null) return;
            var f = new GameObject("Far islands").AddComponent<FarIslands>();
            f.mine = ready;
            f.hole = FarLand.Hole.Of(place, st);
            f.middle = new Vector2(f.hole.x, f.hole.z);
        }

        /// <summary>The square goes: its far islands with it.</summary>
        internal static void End()
        {
            foreach (var f in FindObjectsByType<FarIslands>(FindObjectsInactive.Include, FindObjectsSortMode.None)) Destroy(f.gameObject);
        }

        bool jumped;
        /// <summary>The camera was put elsewhere at once (#326): the horizon is baked anew there and comes in with no fade.</summary>
        internal static void Jump() { if (current != null) current.jumped = true; }
        /// <summary>The horizon shown is of where the camera was put.</summary>
        internal static bool Settled => current == null || !current.jumped;

        static Vector3 Sun
        {
            get
            {
                Vector3 s = Shader.GetGlobalVector(SunId);
                return s.sqrMagnitude > 0.5f ? s.normalized : Vector3.up;
            }
        }

        void Update()
        {
            if (!begun)
            {
                // under the loading screen it is waited for with every core
                if (!mine.IsCompleted) { MapThreads.Hurry(); return; }
                if (mine.IsFaulted || mine.Result == null)
                {
                    Debug.LogWarning("[Far] no far islands: " + (mine.Exception?.InnerException?.ToString() ?? "no terrain"));
                    enabled = false;
                    return;
                }
                if (mapping == null)
                {
                    var terrain = IslandMap.Instance != null ? IslandMap.Instance.Map : null;
                    mapping = Task.Run(() =>
                    {
                        lock (mine.Result)
                        {
                            ushort[][] Halves(float[] m) => FarLand.Levels(m).ConvertAll(o => { var h = new ushort[o.Length]; for (int i = 0; i < o.Length; i++) h[i] = Mathf.FloatToHalf(o[i]); return h; }).ToArray();
                            var wide = mine.Result.LandMap(hole, null, out landTop);
                            var near = mine.Result.LandMap(hole, wide, out float top2);
                            land2 = Halves(near);
                            hollows = FarLand.Hollows(hole, near, terrain);
                            landTop = Mathf.Max(landTop, top2);
                            ulong plants = terrain != null ? IslandFlora.FloraSeed(terrain) : 0;
                            float nx = terrain != null ? terrain.noiseX : 0f, nz = terrain != null ? terrain.noiseZ : 0f;
                            mine.Result.Thicken(hole, (x, z, moist) => FarWoods.Thick(plants, x + nx, z + nz, moist), (x, z) => IslandFlora.ForestNoise(plants, x + nx, z + nz));
                            var trees = mine.Result.Fringe(hole);
                            // in a glade none, in a thin wood few: as on the terrain
                            trees.RemoveAll(t => t.on == 0 && ((t.dice * 2654435761u) >> 16) / 65536f > t.thick);
                            fringe = new IslandFlora.Instance[trees.Count];
                            for (int i = 0; i < fringe.Length; i++)
                            {
                                var t = trees[i];
                                fringe[i] = new IslandFlora.Instance
                                {
                                    proto = (ushort)FarWoods.Pick(t.on, t.dice), share = t.on == 0 ? (byte)(1 + (t.dice * 40503u >> 8) % 255) : (byte)0, x = t.x - middle.x, y = t.y - 0.3f, z = t.z - middle.y,
                                    yaw = t.dice % 360, scale = 0.7f + 0.6f * ((t.dice >> 9) & 255) / 255f,
                                };
                            }
                        }
                    });
                }
                if (!mapping.IsCompleted) return;
                if (mapping.IsFaulted)
                {
                    Debug.LogWarning("[Far] no far islands: " + mapping.Exception?.InnerException);
                    enabled = false;
                    return;
                }
                begun = true;
                IslandFlora.Beyond = fringe;
                Shown = true;
                Make();
            }
            var cam = Camera.main;
            if (cam == null) return;
            if (SweepNearPlane) cam.farClipPlane = 8000f;   // the scene's own
            else if (cam.farClipPlane < SeeFar) cam.farClipPlane = SeeFar;
            RenderSettings.ambientProbe.Evaluate(Around, light);
            Shader.SetGlobalVector(SkyUpId, Vector4.Max(light[0], Vector4.zero));
            Shader.SetGlobalVector(SkySideId, Vector4.Max((light[1] + light[2] + light[3] + light[4]) * 0.25f, Vector4.zero));
            // the share of the tile's trees that stands here, as on the terrain: there without trees it is the whole wood's picture
            Shader.SetGlobalFloat(WoodsId, (SailingGame.Core.GameSettings.Trees ? IslandFlora.TreesDrawn / 255f : 1f) / FarWoods.TileThick);
            var at = new Vector2(cam.transform.position.x, cam.transform.position.z);
            var fog = Weather.FogEffect.Instance;
            foggy = Mathf.MoveTowards(foggy, fog == null || !fog.On ? 0f : fog.level == Weather.FogLevel.Light ? 0.6f : 1f, Time.unscaledDeltaTime * 0.5f);
            Shader.SetGlobalVector(MurkId, new Vector4(SweepOver ? 0f : MurkThick * (1f - foggy), MurkLight, 0f, 0f));
            if (over != SweepOver) Shader.SetGlobalVector(HoleId, new Vector4(0f, 0f, (over = SweepOver) ? 0f : hole.half));
            Shader.SetGlobalVector(VapourId, new Vector4(0f, 0f, 0f, SweepNoVapour ? 0f : foggy));
            float eye = Mathf.Max(cam.transform.position.y, 0f);
            Vector3 sun = Sun;
            if (baking != null && baking.IsCompleted)
            {
                if (baking.IsFaulted) Debug.LogWarning("[Far] horizon not baked: " + baking.Exception?.InnerException);
                else Take(baking.Result, (baking.Result.at - at).sqrMagnitude < BakeEvery * BakeEvery);
                baking = null;
            }
            bool turned = Vector3.Angle(sun, bakedSun) > 0.3f;
            if (baking == null && (bakes == 0 || turned || jumped || (fade >= 1f && ((at - bakedAt).sqrMagnitude > BakeEvery * BakeEvery || Mathf.Abs(eye - bakedEye) > 5f + 0.1f * bakedEye))))
            {
                bakedAt = at;
                bakedEye = eye;
                bakedSun = sun;
                bool first = bakes++ == 0;
                baking = Bake(mine.Result, hole, middle, at, eye, sun, first || turned, !first && !jumped);
            }
            fade = Mathf.Min(1f, fade + Time.unscaledDeltaTime / FadeFor);
            bool on = shown && !SweepHidden;
            mirrored = on && !SweepNoMirror && SailingGame.Core.GameSettings.IslandMirror > 0;
            float highest = Mathf.Max(ridgeTop, fade < 1f ? wasRidgeTop : FarLand.Nothing);
            Shader.SetGlobalVector(InfoId, new Vector4(on ? 1f : 0f, fade, top, mirrored && !SweepFlipUnread ? 1f : 0f));
            Shader.SetGlobalVector(FlipInfoId, new Vector4(Mathf.Max(top, highest) * 1.1f + 0.03f + eye / 1500f, 0f));
            bandRenderer.enabled = on && highest > FarLand.Nothing;
            band.SetVector(BandId, new Vector4(-Mathf.Max(cam.transform.position.y, 0f) / FarLand.ModelReach - 0.002f, highest * 1.05f + 0.002f));
            if (SweepNoShoals != noShoals) Shader.SetGlobalVector(HoleId, new Vector4(0f, 0f, (noShoals = SweepNoShoals) ? 1e6f : hole.half));
            foreach (var m in models) if (m.activeSelf == (SweepHidden || SweepNoModels)) m.SetActive(!m.activeSelf);
        }

        static Task<Baked> Bake(FarLand land, FarLand.Hole hole, Vector2 middle, Vector2 at, float eye, Vector3 sun, bool shade, bool quietly) => Task.Run(() =>
        {
            if (quietly) MapThreads.InBackground();
            var t = Stopwatch.StartNew();
            var b = new Baked { at = at, sun = sun };
            lock (land)
            {
                var o = land.Bake(middle.x + at.x, middle.y + at.y, eye, hole, sun.x, sun.y, sun.z, out b.top, out b.ridgeTop);
                b.horizon = new ushort[o.Length];
                for (int i = 0; i < o.Length; i++) b.horizon[i] = Mathf.FloatToHalf(o[i]);
                if (shade) b.shade = land.Shade(hole, sun.x, sun.y, sun.z) ?? Array.Empty<byte>();
            }
            b.ms = t.ElapsedMilliseconds;
            return b;
        });

        /// <param name="here">baked where the camera is now, not where it was before a jump</param>
        void Take(Baked b, bool here)
        {
            (now, was) = (was, now);
            wasAt = nowAt;
            nowAt = b.at;
            wasRidgeTop = ridgeTop;
            top = b.top;
            ridgeTop = b.ridgeTop;
            now.SetPixelData(b.horizon, 0);
            now.Apply(false);
            fade = shown && !jumped ? 0f : 1f;
            if (here) jumped = false;
            shown = true;
            Shader.SetGlobalTexture(HorizonId, now);
            Shader.SetGlobalTexture(HorizonWasId, was);
            Shader.SetGlobalVector(OriginId, new Vector4(b.at.x, b.at.y, wasAt.x, wasAt.y));
            if (b.shade != null) TakeShade(b.shade);
            if (bakes <= 2) Debug.Log($"[Far] horizon{(b.shade != null ? " and shadow" : "")} in {b.ms} ms, top {Mathf.Atan(b.top) * Mathf.Rad2Deg:F1}°, sun {Mathf.Asin(b.sun.y) * Mathf.Rad2Deg:F0}°, {models.Count} models");
        }

        void TakeShade(byte[] light)
        {
            const int n = FarLand.ShadeSize;
            if (ShadeMap != null) { Destroy(ShadeMap); ShadeMap = null; }
            if (light.Length == 0) return;
            var two = new byte[light.Length * 2];   // g: the clouds' alone, for the rainbow
            for (int i = 0; i < light.Length; i++) { two[i * 2] = light[i]; two[i * 2 + 1] = 255; }
            ShadeMap = new Texture2D(n, n, TextureFormat.RG16, true, true) { name = "Far islands' shadow", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            ShadeMap.SetPixelData(two, 0);
            ShadeMap.Apply(true, true);
            ShadeRect = new Vector4(-FarLand.ShadeSide * 0.5f, -FarLand.ShadeSide * 0.5f, 1f / FarLand.ShadeSide, 1f);
        }

        T Own<T>(T o) where T : UnityEngine.Object { o.hideFlags = HideFlags.DontSave; own.Add(o); return o; }

        void Make()
        {
            Texture2D Horizon()
            {
                var t = Own(new Texture2D(FarLand.Columns, FarLand.Rows, TextureFormat.RGBAHalf, false, true) { name = "Far horizon", filterMode = FilterMode.Point });
                return t;
            }
            now = Horizon();
            was = Horizon();
            Shader.SetGlobalVector(HoleId, new Vector4(0f, 0f, hole.half));

            // the band: round the camera, placed by its shader
            const int parts = 64;
            var v = new Vector3[(parts + 1) * 2];
            var idx = new int[parts * 6];
            for (int i = 0; i <= parts; i++)
            {
                float a = i * 2f * Mathf.PI / parts;
                v[i * 2] = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                v[i * 2 + 1] = v[i * 2] + Vector3.up;
                if (i == parts) break;
                int k = i * 6, q = i * 2;
                idx[k] = q; idx[k + 1] = q + 1; idx[k + 2] = q + 2; idx[k + 3] = q + 2; idx[k + 4] = q + 1; idx[k + 5] = q + 3;
            }
            var ring = Own(new Mesh { name = "Far horizon", vertices = v, triangles = idx });
            ring.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            band = Own(new Material(Resources.Load<Shader>("FarHorizon")));
            bandRenderer = Renderer("Horizon", ring, band, Vector3.zero);
            bandRenderer.enabled = false;
            current = this;

            var look = Resources.Load<Shader>("FarIsland");
            Texture woods = Resources.Load<Texture2DArray>("FarWoodsColor"), shape = Resources.Load<Texture2DArray>("FarWoodsShape"), queue = Resources.Load<Texture2DArray>("FarWoodsQueue");
            if (woods == null || shape == null || queue == null) Debug.LogWarning("[Far] no woods' textures (IslandArtBuilder.EnsureFarWoods)");
            var grounds = new Material[3];
            for (int kind = 0; kind < 3; kind++)
            {
                grounds[kind] = Own(new Material(look));
                grounds[kind].SetTexture("_FarWoods", woods);
                grounds[kind].SetTexture("_FarWoodsShape", shape);
                grounds[kind].SetTexture("_FarWoodsQueue", queue);
                // the terrain's layers of this rock and its sand (IslandMap.SandByDepth: basalt's beaches are golden too)
                grounds[kind].SetVector("_FarLayers", new Vector4(kind == 0 ? 3 : kind == 1 ? 6 : 7, kind == 0 ? 0 : 11, 0f, 0f));
            }
            var map = Own(new Texture2D(FarLand.LandSize, FarLand.LandSize, TextureFormat.RGHalf, true, true) { name = "Far land", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear });
            for (int m = 0; m < land2.Length; m++) map.SetPixelData(land2[m], m);
            map.Apply(false, true);
            var low = Own(new Texture2D(FarLand.LandSize, FarLand.LandSize, TextureFormat.R8, false, true) { name = "Land hollows", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear });
            low.SetPixelData(hollows, 0);
            low.Apply(false, true);
            Shader.SetGlobalTexture(HollowId, low);
            land2 = null;
            hollows = null;
            float landSide = FarLand.LandSide(hole);
            Shader.SetGlobalTexture(LandId, map);
            Shader.SetGlobalVector(LandRectId, new Vector4(-landSide * 0.5f, -landSide * 0.5f, 1f / landSide, landTop));
            Shader.SetGlobalVector(HollowRectId, new Vector4(-landSide * 0.5f, -landSide * 0.5f, 1f / landSide, 0f));
            int triangles = 0;
            lock (mine.Result)
                foreach (var isle in mine.Result.Isles)
                {
                    if (isle.Inside(hole) || isle.From(hole) >= FarLand.ModelReach) continue;
                    isle.Model(out var floats, out var cover, out var moist, out var indices);
                    if (indices.Length == 0) continue;
                    var mesh = Own(new Mesh { name = "Far island " + isle.index, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 });
                    var p = new Vector3[floats.Length / 6];
                    var n = new Vector3[p.Length];
                    var c = new Color32[p.Length];
                    var wet = new Vector3[p.Length];
                    for (int i = 0; i < p.Length; i++)
                    {
                        wet[i] = new Vector3(moist[i * 3], moist[i * 3 + 1], moist[i * 3 + 2]);
                        p[i] = new Vector3(floats[i * 6], floats[i * 6 + 1], floats[i * 6 + 2]);
                        n[i] = new Vector3(floats[i * 6 + 3], floats[i * 6 + 4], floats[i * 6 + 5]);
                        c[i] = new Color32(cover[i * 4], cover[i * 4 + 1], cover[i * 4 + 2], cover[i * 4 + 3]);
                    }
                    mesh.vertices = p;
                    mesh.normals = n;
                    mesh.colors32 = c;
                    mesh.SetUVs(0, wet);
                    mesh.triangles = indices;
                    mesh.UploadMeshData(true);
                    models.Add(Renderer(mesh.name, mesh, grounds[Mathf.Min(isle.kind, (byte)2)], new Vector3(isle.x - middle.x, 0f, isle.z - middle.y)).gameObject);
                    triangles += indices.Length / 3;
                }
            Debug.Log($"[Far] {models.Count} models, {triangles / 1000f:F0}k triangles, {fringe.Length} trees past the edge");
        }

        MeshRenderer Renderer(string name, Mesh mesh, Material material, Vector3 at)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = at;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            return r;
        }

        // --- Upside down, for the sea's mirror (FarIslands.hlsl FarFlipped)
        const int FlipDivisor = 2;   // of the screen's sides; its edges smoothed (MSAA), or on calm water they were steps (the user, 2026-12-23)
        static FarIslands current;
        bool mirrored;
        MaterialPropertyBlock flip;
        readonly Plane[] seen = new Plane[6];

        sealed class FlipData { public FarIslands far; public readonly List<MeshRenderer> models = new List<MeshRenderer>(); public bool band; }

        /// <summary>Draws the far islands with their feet up under the sea, for the sea's pixels to read (SeaMirrorPass, before the sea).</summary>
        internal static void Flip(RenderGraph graph, UniversalCameraData camera)
        {
            var far = current;
            if (far == null || !far.mirrored) return;
            var size = camera.cameraTargetDescriptor;
            int w = Mathf.Max(1, size.width / FlipDivisor), h = Mathf.Max(1, size.height / FlipDivisor);
            using var builder = graph.AddRasterRenderPass<FlipData>("Far islands upside down", out var data);
            data.far = far;
            data.band = far.bandRenderer.enabled;
            data.models.Clear();
            GeometryUtility.CalculateFrustumPlanes(camera.camera, far.seen);
            foreach (var m in far.models)
            {
                if (!m.activeSelf) continue;
                var r = m.GetComponent<MeshRenderer>();
                Bounds b = r.bounds;
                b.center = new Vector3(b.center.x, -b.center.y, b.center.z);
                b.Expand(60f);   // the Earth's curve
                if (GeometryUtility.TestPlanesAABB(far.seen, b)) data.models.Add(r);
            }
            far.flip ??= new MaterialPropertyBlock();
            far.flip.SetFloat(FlipId, 1f);
            var colour = graph.CreateTexture(new TextureDesc(w, h)
                { name = "Far islands upside down", format = GraphicsFormat.R16G16B16A16_SFloat, clearBuffer = true, clearColor = Color.clear, msaaSamples = MSAASamples.MSAA2x, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp });
            builder.SetRenderAttachment(colour, 0);
            builder.SetRenderAttachmentDepth(graph.CreateTexture(new TextureDesc(w, h) { name = "Far islands upside down, depth", format = GraphicsFormat.D32_SFloat, clearBuffer = true, msaaSamples = MSAASamples.MSAA2x }));
            builder.UseAllGlobalTextures(true);
            builder.SetGlobalTextureAfterPass(colour, FlippedId);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc((FlipData d, RasterGraphContext ctx) =>
            {
                foreach (var r in d.models)
                    ctx.cmd.DrawMesh(r.GetComponent<MeshFilter>().sharedMesh, r.transform.localToWorldMatrix, r.sharedMaterial, 0, r.sharedMaterial.FindPass("Flipped"), d.far.flip);
                if (d.band) ctx.cmd.DrawMesh(d.far.bandRenderer.GetComponent<MeshFilter>().sharedMesh, Matrix4x4.identity, d.far.band, 0, 0, d.far.flip);
            });
        }

        void OnDestroy()
        {
            Shader.SetGlobalVector(InfoId, Vector4.zero);
            Shown = false;
            if (current == this) current = null;
            Shader.SetGlobalVector(VapourId, Vector4.zero);
            if (IslandFlora.Beyond == fringe) IslandFlora.Beyond = null;
            foreach (var o in own) if (o != null) Destroy(o);
            if (ShadeMap != null) Destroy(ShadeMap);
            ShadeMap = null;
        }
    }
}
