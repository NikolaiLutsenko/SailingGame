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
        static byte[] crowns;   // the woods' tile, made once

        /// <summary>With <see cref="IslandMap.StartPlace"/>: raises the islands round the square after its terrain is made.</summary>
        /// <param name="real">the whole island's own terrain, from its file (worker)</param>
        internal static void Prepare(WorldData world, WorldPlace place, MapGenSettings st, Task terrain, Func<int, MapData> real)
        {
            if (SailingGame.Core.Looks.Off) return;
            if (landOf != world) { land = new FarLand(world, st); landOf = world; ready = null; }
            var of = land;
            var hole = FarLand.Hole.Of(place, st);
            var before = ready;   // one at a time: they share the islands
            ready = Task.Run(async () =>
            {
                MapThreads.InBackground();
                if (before != null) try { await before; } catch (Exception) { }
                try { await terrain; } catch (Exception) { return null; }
                crowns ??= FarLand.CrownsTile();
                var t = Stopwatch.StartNew();
                lock (of)
                {
                    of.Gather(hole);
                    long raised = t.ElapsedMilliseconds;
                    var here = WorldTerrain.IslandsIn(world, place, st);
                    int refined = 0;
                    foreach (int i in of.Cut(hole))
                        if (here.Contains(i)) { of.Refine(i, real(i)); refined++; }
                    Debug.Log($"[Far] {of.Count} islands raised in {raised} ms, {refined} by their terrain in {t.ElapsedMilliseconds - raised} ms");
                }
                return of;
            });
        }

        // ---- the scene

        static readonly int HorizonId = Shader.PropertyToID("_FarHorizon"), HorizonWasId = Shader.PropertyToID("_FarHorizonWas"),
            OriginId = Shader.PropertyToID("_FarOrigin"), InfoId = Shader.PropertyToID("_FarInfo"), SkyId = Shader.PropertyToID("_FarSky"), BandId = Shader.PropertyToID("_FarBand"),
            HoleId = Shader.PropertyToID("_FarHole"), SectorsId = Shader.PropertyToID("_FarSectors"), SunId = Shader.PropertyToID("_WeatherSunDir");

        /// <summary>The islands' shadow on the sea (r, g: the light left) and its place as _CloudShadowRect; null: none.</summary>
        internal static Texture2D ShadeMap { get; private set; }
        internal static Vector4 ShadeRect { get; private set; }
        /// <summary>How far the camera sees on a voyage, m: the terrain from corner to corner, and the sky of Unity a little
        /// before the far plane (8 km of the scene cut the terrain's far side off, the models past it stayed).</summary>
        const float SeeFar = 16000f;
        static readonly Vector3[] Around = { Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        readonly Color[] light = new Color[5];

        /// <summary>For the performance sweep.</summary>
        internal static bool SweepHidden, SweepNoModels, SweepNoMirror, SweepNoShade;

        sealed class Baked { public ushort[] horizon; public byte[] shade; public Vector4[] sectors; public int busy; public Vector2 at; public Vector3 sun; public float top, ridgeTop; public long ms; }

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
        float fade = 1f, top = FarLand.Nothing, ridgeTop = FarLand.Nothing, wasRidgeTop = FarLand.Nothing;
        bool begun, shown;
        int bakes;

        internal static void Begin(WorldPlace place, MapGenSettings st)
        {
            if (SailingGame.Core.Looks.Off || ready == null) return;
            var f = new GameObject("Far islands").AddComponent<FarIslands>();
            f.mine = ready;
            f.hole = FarLand.Hole.Of(place, st);
            f.middle = new Vector2(f.hole.x, f.hole.z);
        }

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
                begun = true;
                Make();
            }
            var cam = Camera.main;
            if (cam == null) return;
            if (cam.farClipPlane < SeeFar) cam.farClipPlane = SeeFar;
            RenderSettings.ambientProbe.Evaluate(Around, light);
            Shader.SetGlobalVector(SkyId, (Vector4)light[0] * 0.5f + (Vector4)(light[1] + light[2] + light[3] + light[4]) * 0.125f);
            var at = new Vector2(cam.transform.position.x, cam.transform.position.z);
            Vector3 sun = Sun;
            if (baking != null && baking.IsCompleted)
            {
                if (baking.IsFaulted) Debug.LogWarning("[Far] horizon not baked: " + baking.Exception?.InnerException);
                else Take(baking.Result);
                baking = null;
            }
            bool turned = Vector3.Angle(sun, bakedSun) > 0.3f;
            if (baking == null && (bakes == 0 || turned || (fade >= 1f && (at - bakedAt).sqrMagnitude > BakeEvery * BakeEvery)))
            {
                bakedAt = at;
                bakedSun = sun;
                bool first = bakes++ == 0;
                baking = Bake(mine.Result, hole, middle, at, sun, first || turned, !first);
            }
            fade = Mathf.Min(1f, fade + Time.unscaledDeltaTime / FadeFor);
            bool on = shown && !SweepHidden;
            float highest = Mathf.Max(ridgeTop, fade < 1f ? wasRidgeTop : FarLand.Nothing);
            Shader.SetGlobalVector(InfoId, new Vector4(on ? 1f : 0f, fade, top, on && !SweepNoMirror ? 1f : 0f));
            bandRenderer.enabled = on && highest > FarLand.Nothing;
            band.SetVector(BandId, new Vector4(-Mathf.Max(cam.transform.position.y, 0f) / FarLand.ModelReach - 0.002f, highest * 1.05f + 0.002f));
            foreach (var m in models) if (m.activeSelf == (SweepHidden || SweepNoModels)) m.SetActive(!m.activeSelf);
        }

        static Task<Baked> Bake(FarLand land, FarLand.Hole hole, Vector2 middle, Vector2 at, Vector3 sun, bool shade, bool quietly) => Task.Run(() =>
        {
            if (quietly) MapThreads.InBackground();
            var t = Stopwatch.StartNew();
            var b = new Baked { at = at, sun = sun };
            lock (land)
            {
                var o = land.Bake(middle.x + at.x, middle.y + at.y, hole, sun.x, sun.y, sun.z, out b.top, out b.ridgeTop);
                b.horizon = new ushort[o.Length];
                for (int i = 0; i < o.Length; i++) b.horizon[i] = Mathf.FloatToHalf(o[i]);
                var high = FarLand.Mirrored(o);
                b.sectors = new Vector4[FarLand.Sectors / 4];
                for (int i = 0; i < high.Length; i++) { b.sectors[i / 4][i % 4] = high[i]; if (high[i] > -1f) b.busy++; }
                if (shade) b.shade = land.Shade(hole, sun.x, sun.y, sun.z) ?? Array.Empty<byte>();
            }
            b.ms = t.ElapsedMilliseconds;
            return b;
        });

        void Take(Baked b)
        {
            (now, was) = (was, now);
            wasAt = nowAt;
            nowAt = b.at;
            wasRidgeTop = ridgeTop;
            top = b.top;
            ridgeTop = b.ridgeTop;
            now.SetPixelData(b.horizon, 0);
            now.Apply(false);
            fade = shown ? 0f : 1f;
            shown = true;
            Shader.SetGlobalTexture(HorizonId, now);
            Shader.SetGlobalVectorArray(SectorsId, b.sectors);
            Shader.SetGlobalTexture(HorizonWasId, was);
            Shader.SetGlobalVector(OriginId, new Vector4(b.at.x, b.at.y, wasAt.x, wasAt.y));
            if (b.shade != null) TakeShade(b.shade);
            if (bakes <= 2) Debug.Log($"[Far] horizon{(b.shade != null ? " and shadow" : "")} in {b.ms} ms, top {Mathf.Atan(b.top) * Mathf.Rad2Deg:F1}°, sun {Mathf.Asin(b.sun.y) * Mathf.Rad2Deg:F0}°, {models.Count} models, land in {b.busy} of {FarLand.Sectors} sectors");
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

            var ground = Own(new Material(Resources.Load<Shader>("FarIsland")));
            var tile = Own(new Texture2D(FarLand.CrownsSize, FarLand.CrownsSize, TextureFormat.RGBA32, true, true) { name = "Far woods", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 });
            tile.SetPixelData(crowns, 0);
            tile.Apply(true, true);
            ground.SetTexture("_FarCrowns", tile);
            int triangles = 0;
            lock (mine.Result)
                foreach (var isle in mine.Result.Isles)
                {
                    if (isle.Inside(hole) || isle.From(hole) >= FarLand.ModelReach) continue;
                    isle.Model(out var floats, out var cover, out var indices);
                    if (indices.Length == 0) continue;
                    var mesh = Own(new Mesh { name = "Far island " + isle.index, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 });
                    var p = new Vector3[floats.Length / 6];
                    var n = new Vector3[p.Length];
                    var c = new Color32[p.Length];
                    for (int i = 0; i < p.Length; i++)
                    {
                        p[i] = new Vector3(floats[i * 6], floats[i * 6 + 1], floats[i * 6 + 2]);
                        n[i] = new Vector3(floats[i * 6 + 3], floats[i * 6 + 4], floats[i * 6 + 5]);
                        c[i] = new Color32(cover[i * 4], cover[i * 4 + 1], cover[i * 4 + 2], cover[i * 4 + 3]);
                    }
                    mesh.vertices = p;
                    mesh.normals = n;
                    mesh.colors32 = c;
                    mesh.triangles = indices;
                    mesh.UploadMeshData(true);
                    models.Add(Renderer(mesh.name, mesh, ground, new Vector3(isle.x - middle.x, 0f, isle.z - middle.y)).gameObject);
                    triangles += indices.Length / 3;
                }
            Debug.Log($"[Far] {models.Count} models, {triangles / 1000f:F0}k triangles");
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

        void OnDestroy()
        {
            Shader.SetGlobalVector(InfoId, Vector4.zero);
            foreach (var o in own) if (o != null) Destroy(o);
            if (ShadeMap != null) Destroy(ShadeMap);
            ShadeMap = null;
        }
    }
}
