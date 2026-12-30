using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using System;
using System.Collections;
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
        internal static void Prepare(WorldData world, WorldPlace place, MapGenSettings st, Task terrain, Func<int, MapData> real, Func<int, bool> has)
        {
            if (SailingGame.Core.Looks.Off) return;
            FarLand.All = Array.IndexOf(Environment.GetCommandLineArgs(), "-voyageFarOver") >= 0 || IslandStandCapture.Wanted;
            (landReal, landHas) = (real, has);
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
                    var cut = of.Cut(hole);
                    foreach (int i in of.ToModel(hole))
                        if (cut.Contains(i) && here.Contains(i) || has(i)) { var own = real(i); of.Refine(i, own, IslandMap.VolcanoBare(own, (ulong)own.seed)); refined++; }
                    Debug.Log($"[Far] {of.Count} islands raised in {raised} ms, {refined} by their terrain in {t.ElapsedMilliseconds - raised} ms");
                }
                return of;
            });
        }

        // ---- the scene

        static readonly int HorizonId = Shader.PropertyToID("_FarHorizon"), HorizonWasId = Shader.PropertyToID("_FarHorizonWas"),
            OriginId = Shader.PropertyToID("_FarOrigin"), InfoId = Shader.PropertyToID("_FarInfo"), SkyUpId = Shader.PropertyToID("_FarSkyUp"), SkySideId = Shader.PropertyToID("_FarSkySide"), FlipId = Shader.PropertyToID("_FarFlip"), FlippedId = Shader.PropertyToID("_FarFlipped"), FlipInfoId = Shader.PropertyToID("_FarFlipInfo"), BandId = Shader.PropertyToID("_FarBand"),
            HoleId = Shader.PropertyToID("_FarHole"), HoleWasId = Shader.PropertyToID("_FarHoleWas"), SunId = Shader.PropertyToID("_WeatherSunDir"),
            LandId = Shader.PropertyToID("_FarLand"), LandRectId = Shader.PropertyToID("_FarLandRect");

        /// <summary>The islands' shadow on the sea (r, g: the light left) and its place as _CloudShadowRect; null: none.</summary>
        internal static Texture2D ShadeMap { get; private set; }
        internal static Vector4 ShadeRect { get; private set; }
        /// <summary>How far the camera sees on a voyage, m: the terrain from corner to corner, and the sky of Unity a little
        /// before the far plane (8 km of the scene cut the terrain's far side off, the models past it stayed); and the whole of an
        /// island that has a model, from corner to corner: at 16 km one went and came as the camera turned (the user, 2026-12-27).</summary>
        internal static float SeeFar = 52000f;   // past where they are all under the sea (FarIsland.shader: sunk)
        static readonly Vector3[] Around = { Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
        readonly Color[] light = new Color[5];

        /// <summary>#333: the models stand on the terrain's place too, no damp air over them: the same land by its own trees and by
        /// their picture, to compare (IslandViewCapture: -voyageFarOver, which hides the terrain).</summary>
        internal static bool SweepOver;
        /// <summary>For the performance sweep.</summary>
        internal static bool SweepHidden, SweepNoModels, SweepNoMirror, SweepNoShade, SweepNoVapour, SweepNearPlane, SweepNoShoals, SweepFlipUnread;

        sealed class Baked { public ushort[] horizon; public byte[] shade; public Vector2 at; public Vector3 sun; public float top, ridgeTop; public long ms; }

        Task<FarLand> mine;
        FarLand.Hole hole;
        Vector2 middle;             // the scene's zero, world m
        /// <summary>The hole's middle in the scene.</summary>
        Vector2 At => new Vector2(hole.x - middle.x, hole.z - middle.y);
        sealed class Model { public FarLand.Isle isle; public GameObject go; public Mesh mesh; public FarBranches branches; public FarEdge edge; public float until = float.MaxValue, hidden = float.MaxValue, swap = float.MaxValue; public bool leaves; }   // until: it goes then; hidden: the terrain shows it since then
        readonly List<Model> models = new List<Model>();
        Material[] grounds, edges;   // edges: the same with the pass Edge alone (FarEdge)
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
        static readonly int HollowId = Shader.PropertyToID("_LandHollow"), HollowRectId = Shader.PropertyToID("_LandHollowRect");
        Task<Survey> mapping;
        IslandFlora.Strip fringe;
        int bakes;
        Task<Baked> lost;     // a horizon being baked for a hole that has moved on

        /// <summary>What is drawn of the land round a hole, made on the worker.</summary>
        sealed class Survey
        {
            public ushort[][] land;     // FarLand.LandMap as halves, by levels
            public byte[] hollows;      // FarLand.Hollows
            public Color32[] chart;     // MapMinimap.Far
            public float top;
            public IslandFlora.Strip fringe;
            public readonly List<Form> forms = new List<Form>();
        }
        sealed class Form { public FarLand.Isle isle; public Vector3[] at, normal, wet; public Color32[] cover; public int[] indices; public Vector4[] groves; public Vector2[] slopes; public List<int> blocks; }

        /// <summary>Those on the terrain too: for their branches past the trees; the model itself is hidden then.</summary>
        static bool Modelled(FarLand.Isle isle, FarLand.Hole hole) => isle.From(hole) < FarLand.ModelReach;

        /// <summary>Worker, with the land locked.</summary>
        /// <param name="have">isles whose models are there already</param>
        static Survey Look(FarLand of, FarLand.Hole hole, Vector2 middle, MapData terrain, HashSet<FarLand.Isle> have)
        {
            ushort[][] Halves(float[] m) => FarLand.Levels(m).ConvertAll(o => { var h = new ushort[o.Length]; for (int i = 0; i < o.Length; i++) h[i] = Mathf.FloatToHalf(o[i]); return h; }).ToArray();
            var s = new Survey();
            var wide = of.LandMap(hole, null, out s.top);
            var near = of.LandMap(hole, wide, out float top2);
            s.hollows = FarLand.Hollows(hole, near, terrain);
            of.Shoals(hole, near);
            s.land = Halves(near);
            s.chart = MapMinimap.Far(near, FarLand.LandSize, FarLand.LandSide(hole));
            s.top = Mathf.Max(s.top, top2);
            Thicken(of, hole, terrain);
            var trees = of.Fringe(hole);
            // in a glade none, in a thin wood few: as on the terrain
            trees.RemoveAll(t => t.on == 0 && ((t.dice * 2654435761u) >> 16) / 65536f > t.thick);
            var strip = new List<IslandFlora.Instance>(trees.Count / 2);
            foreach (var t in trees)
            {
                if (!IslandFlora.EverSeen(t.dice, Mathf.Max(Mathf.Abs(t.x - hole.x), Mathf.Abs(t.z - hole.z)) - hole.half, t.ridge)) continue;
                strip.Add(new IslandFlora.Instance
                {
                    proto = (ushort)FarWoods.Pick(t.on, t.dice), share = t.on == 0 ? (byte)(1 + (t.dice * 40503u >> 8) % 255) : (byte)0, x = t.x - middle.x, y = t.y - 0.3f, z = t.z - middle.y,
                    yaw = t.dice % 360, scale = 0.7f + 0.6f * ((t.dice >> 9) & 255) / 255f, id = t.dice, ridge = t.ridge,   // the same in every window
                });
            }
            s.fringe = new IslandFlora.Strip(strip, middle);
            foreach (var isle in of.Isles)
            {
                if (!Modelled(isle, hole) || have != null && have.Contains(isle)) continue;
                if (FormOf(isle) is Form f) s.forms.Add(f);
            }
            return s;
        }

        static void Thicken(FarLand of, FarLand.Hole hole, MapData terrain)
        {
            ulong plants = terrain != null ? IslandFlora.FloraSeed(terrain) : 0;
            float nx = terrain != null ? terrain.noiseX : 0f, nz = terrain != null ? terrain.noiseZ : 0f;
            of.Thicken(hole, (x, z, moist) => FarWoods.Thick(plants, x + nx, z + nz, moist), (x, z) => IslandFlora.ForestNoise(plants, x + nx, z + nz));
        }

        static Form FormOf(FarLand.Isle isle)
        {
            isle.Model(out var floats, out var cover, out var moist, out var indices);
            if (indices.Length == 0) return null;
            int n = floats.Length / 6;
            var f = new Form { isle = isle, at = new Vector3[n], normal = new Vector3[n], wet = new Vector3[n], cover = new Color32[n], indices = indices };
            for (int i = 0; i < n; i++)
            {
                f.wet[i] = new Vector3(moist[i * 3], moist[i * 3 + 1], moist[i * 3 + 2]);
                f.at[i] = new Vector3(floats[i * 6], floats[i * 6 + 1], floats[i * 6 + 2]);
                f.normal[i] = new Vector3(floats[i * 6 + 3], floats[i * 6 + 4], floats[i * 6 + 5]);
                f.cover[i] = new Color32(cover[i * 4], cover[i * 4 + 1], cover[i * 4 + 2], cover[i * 4 + 3]);
            }
            var groves = isle.Groves(out f.blocks);
            f.groves = new Vector4[groves.Length / 6];
            f.slopes = new Vector2[f.groves.Length];
            for (int i = 0; i < f.groves.Length; i++) (f.groves[i], f.slopes[i]) = (new Vector4(groves[i * 6], groves[i * 6 + 1], groves[i * 6 + 2], groves[i * 6 + 3]), new Vector2(groves[i * 6 + 4], groves[i * 6 + 5]));
            return f;
        }

        /// <summary>The damp air over the far woods: how thick at its thickest (0…1) and its brightness (a share of the sky's
        /// light). The user's, 2026-12-23.</summary>
        const float MurkThick = 0.44f, MurkLight = 0.2f;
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
            Pending = true;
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
        /// <summary>For the stand (IslandStandCapture).</summary>
        internal static void Tune(string name, Vector4 to) { if (current != null) foreach (var g in current.grounds) g.SetVector(name, to); if (current != null) foreach (var g in current.edges) g.SetVector(name, to); }
        /// <summary>The noisy pixels over the woods' edge (FarIsland.shader, the pass Edge), for the measuring.</summary>
        internal static bool SweepNoEdge;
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
                    enabled = Pending = false;
                    return;
                }
                if (mapping == null)
                {
                    var terrain = IslandMap.Instance != null ? IslandMap.Instance.Map : null;
                    mapping = Task.Run(() => { lock (mine.Result) return Look(mine.Result, hole, middle, terrain, null); });
                }
                if (!mapping.IsCompleted) return;
                if (mapping.IsFaulted)
                {
                    Debug.LogWarning("[Far] no far islands: " + mapping.Exception?.InnerException);
                    enabled = Pending = false;
                    return;
                }
                begun = true;
                Pending = false;
                IslandFlora.Beyond = fringe = mapping.Result.fringe;
                Shown = true;
                Make(mapping.Result);
                mapping = null;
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
            foggy = Mathf.MoveTowards(foggy, fog == null ? 0f : fog.Veil, Time.unscaledDeltaTime * 0.5f);
            Shader.SetGlobalVector(MurkId, new Vector4(SweepOver ? 0f : MurkThick * (1f - foggy), MurkLight, 0f, 0f));
            PushHole();
            Shader.SetGlobalVector(VapourId, new Vector4(0f, 0f, 0f, SweepNoVapour ? 0f : foggy));
            float eye = Mathf.Max(cam.transform.position.y, 0f);
            Vector3 sun = Sun;
            if (baking != null && baking.IsCompleted)
            {
                if (baking == lost) lost = null;
                else if (baking.IsFaulted) Debug.LogWarning("[Far] horizon not baked: " + baking.Exception?.InnerException);
                else Take(baking.Result, (baking.Result.at - at).sqrMagnitude < BakeEvery * BakeEvery);
                baking = null;
            }
            RefineNext();
            bool turned = Vector3.Angle(sun, bakedSun) > 0.3f;
            if (baking == null && (bakes == 0 || restale && fade >= 1f || turned || jumped || (fade >= 1f && ((at - bakedAt).sqrMagnitude > BakeEvery * BakeEvery || Mathf.Abs(eye - bakedEye) > 5f + 0.1f * bakedEye))))
            {
                bakedAt = at;
                bakedEye = eye;
                bakedSun = sun;
                restale = false;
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
            band.SetVector(BandId, new Vector4(-Mathf.Max(cam.transform.position.y, 0f) / FarLand.NearReach - 0.002f, highest * 1.05f + 0.002f));
            for (int i = models.Count - 1; i >= 0; i--)
            {
                var m = models[i];
                if (Time.unscaledTime > m.until) { Remove(m); models.RemoveAt(i); }
                else if (!SweepHidden && !SweepNoModels)
                {
                    if (m.go.activeSelf != Time.unscaledTime < m.hidden) m.go.SetActive(!m.go.activeSelf);
                    m.branches?.Draw(m.go.transform.position, cam.transform.position);
                    float s = Swapped(m);
                    m.edge.Show(m.go.activeSelf && !SweepNoEdge && Counts(m), cam.transform.position);
                    if (m.swap != float.MaxValue) PushSwap(m, s);
                }
                else if (m.go.activeSelf) m.go.SetActive(false);
            }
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

        // ---- #358 (the user: the shape jumps): another model of the same island comes as the old one goes, pixel by pixel

        static readonly int SwapId = Shader.PropertyToID("_FarSwap");
        MaterialPropertyBlock swapping;

        /// <summary>How far its coming or going is, 0…1.</summary>
        static float Swapped(Model m) => m.swap == float.MaxValue ? 1f : Mathf.Clamp01((Time.unscaledTime - m.swap) / Mathf.Max(MeltFor, 0.01f));
        /// <summary>Of the two, the one that the sea mirrors and that has the edge.</summary>
        static bool Counts(Model m) => m.swap == float.MaxValue || Swapped(m) >= 0.5f != m.leaves;

        void PushSwap(Model m, float s)
        {
            var r = m.go.GetComponent<MeshRenderer>();
            if (s >= 1f && !m.leaves) { m.swap = float.MaxValue; r.SetPropertyBlock(null); return; }
            swapping ??= new MaterialPropertyBlock();
            swapping.SetFloat(SwapId, m.leaves ? -Mathf.Max(s, 1e-4f) : Mathf.Max(s, 1e-4f));   // FarIsland.shader, Cut
            r.SetPropertyBlock(swapping);
        }

        /// <summary>In place of the models of its island there are; those that are going already are gone.</summary>
        void Swap(Model to)
        {
            bool land = to.isle.Inside(hole), any = false;   // the terrain itself is there, or comes
            foreach (var m in models)
            {
                if (m == to || m.isle.index != to.isle.index) continue;
                if (m.leaves || !m.go.activeSelf) { m.until = 0f; continue; }
                m.leaves = any = true;
                m.until = Time.unscaledTime + MeltFor;
                if (land)
                {
                    m.hidden = m.until;   // melts off it (_FarHoleWas; HoldMelt)
                    m.swap = float.MaxValue;   // half come in itself: whole from now on, or a part of it was gone at once
                    m.go.GetComponent<MeshRenderer>().SetPropertyBlock(null);
                }
                else m.swap = Time.unscaledTime;
            }
            if (!any || land) return;
            to.swap = Time.unscaledTime;
            PushSwap(to, 0f);
        }

        // ---- the farther models by the islands' real terrain, one by one as their files are there (#358)

        static Func<int, MapData> landReal;
        static Func<int, bool> landHas;
        Task<Form> refining;
        readonly HashSet<int> notRefined = new HashSet<int>();   // could not be read
        float refineAt;
        int refined;

        /// <summary>One at a time, on few cores; the horizon is baked anew when there is none left for now.</summary>
        void RefineNext()
        {
            if (refining != null)
            {
                if (!refining.IsCompleted) return;
                if (refining.IsFaulted) Debug.LogWarning("[Far] an island not refined: " + refining.Exception?.InnerException);
                bool more = !refining.IsFaulted && refining.Result != null;
                if (more)
                {
                    refined++;
                    var f = refining.Result;
                    if (Modelled(f.isle, hole))
                    {
                        var m = Shape(f, true);
                        models.Add(m);
                        Swap(m);
                        Debug.Log($"[Far] island {f.isle.index} by its real terrain now, {f.isle.From(hole):F0} m past the window");
                    }
                }
                refining = null;
                refineAt = Time.unscaledTime + (more ? 0f : 5f);
                if (!more && refined > 0)
                {
                    Debug.Log($"[Far] {refined} models by their real terrain now");
                    restale = true;
                    refined = 0;
                }
            }
            if (Time.unscaledTime < refineAt || landReal == null || landHas == null) return;
            var of = mine.Result;
            var round = hole;
            var (real, has, not) = (landReal, landHas, notRefined);
            var terrain = IslandMap.Instance != null ? IslandMap.Instance.Map : null;
            refining = Task.Run(() =>
            {
                MapThreads.InBackground();
                int i;
                lock (of) i = of.ToRefine(round, has, not);
                if (i < 0) return null;
                not.Add(i);   // taken off below: if it fails, it is not tried again
                var own = real(i);
                var isle = of.ByLand(i, own, IslandMap.VolcanoBare(own, (ulong)own.seed));
                lock (of)
                {
                    of.Take(isle);
                    Thicken(of, round, terrain);
                    var f = FormOf(isle);
                    if (f != null) not.Remove(i);
                    return f;
                }
            });
        }
        bool restale;

        void Awake() => SceneZero.Moved += Carry;

        /// <summary>The scene's zero has moved; the land and the horizon in the world have not.</summary>
        void Carry(Vector3 by)
        {
            if (!begun) return;
            var flat = new Vector2(by.x, by.z);
            middle -= flat;
            foreach (var m in models) m.go.transform.position += by;
            fringe.Move(by);
            holeWas += new Vector4(by.x, by.z, 0f, 0f);
            meltAt += by;
            nowAt += flat;
            wasAt += flat;
            if (baking != null) { lost = baking; bakedAt = nowAt; }   // of the old places; asked for anew when she has gone on
            else bakedAt += flat;
            Shader.SetGlobalVector(OriginId, new Vector4(nowAt.x, nowAt.y, wasAt.x, wasAt.y));
            if (ShadeMap != null) PlaceShade();
            WearMaps(mapsTop);
            PushHole();
        }

        void PlaceShade() => ShadeRect = new Vector4(At.x - FarLand.ShadeSide * 0.5f, At.y - FarLand.ShadeSide * 0.5f, 1f / FarLand.ShadeSide, 1f);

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
            PlaceShade();
        }

        T Own<T>(T o) where T : UnityEngine.Object { o.hideFlags = HideFlags.DontSave; own.Add(o); return o; }

        void Make(Survey survey)
        {
            Texture2D Horizon()
            {
                var t = Own(new Texture2D(FarLand.Columns, FarLand.Rows, TextureFormat.RGBAHalf, false, true) { name = "Far horizon", filterMode = FilterMode.Point });
                return t;
            }
            now = Horizon();
            was = Horizon();
            PushHole();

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
            // each filled by itself: a copy of a material does not get what the shader has no Properties for, the edge came out black (#358)
            Material Ground(int kind)
            {
                var g = Own(new Material(look));
                g.SetTexture("_FarWoods", woods);
                g.SetTexture("_FarWoodsShape", shape);
                g.SetTexture("_FarWoodsQueue", queue);
                g.SetVector("_FarRockLook", new Vector4(2f, 0.25f, 0.5f, 0.25f));
                g.SetVector("_FarRockFace", new Vector4(0.85f, 0.45f, 1.24f, 1f));
                g.SetVector("_FarRockIn", new Vector4(0.05f, 0.16f, 0.1f, 1.5f));
                g.SetVector("_FarShade", new Vector4(0f, 0f, 1.1f, 0f));
                g.SetVector("_FarSpecks", new Vector4(0f, 1.1f, 1.3f, 0.09f));
                RockSkin.Paint(g, kind);   // the near rocks' own colours (#358)
                g.SetTexture("_RockFar", Resources.Load<Texture2D>("RockScan/RockFar"));
                RockSkin.Lay(g, kind, 0.0, 0.0);
                // the terrain's layers of this rock and its sand (IslandMap.SandByDepth: basalt's beaches are golden too)
                g.SetVector("_FarLayers", new Vector4(kind == 0 ? 3 : kind == 1 ? 6 : 7, kind == 0 ? 0 : 11, 0f, 0f));
                return g;
            }
            grounds = new Material[3];
            edges = new Material[3];
            for (int kind = 0; kind < 3; kind++)
            {
                grounds[kind] = Ground(kind);
                grounds[kind].SetShaderPassEnabled("SRPDefaultUnlit", false);
                edges[kind] = Ground(kind);
                foreach (string pass in new[] { "UniversalForward", "FarFlipped", "DepthOnly", "DepthNormals" }) edges[kind].SetShaderPassEnabled(pass, false);
            }
            (landMap, lowMap) = Maps(survey);
            chart = ChartOf(survey);
            WearMaps(survey.top);
            int triangles = 0;
            foreach (var f in survey.forms) { models.Add(Shape(f, true)); triangles += f.indices.Length / 3; }
            Debug.Log($"[Far] {models.Count} models, {triangles / 1000f:F0}k triangles, {fringe.trees.Length} trees past the edge");
        }

        Texture2D landMap, lowMap;

        static (Texture2D land, Texture2D low) Maps(Survey s)
        {
            var map = new Texture2D(FarLand.LandSize, FarLand.LandSize, TextureFormat.RGHalf, true, true) { name = "Far land", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.DontSave };
            for (int m = 0; m < s.land.Length; m++) map.SetPixelData(s.land[m], m);
            map.Apply(false, true);
            var low = new Texture2D(FarLand.LandSize, FarLand.LandSize, TextureFormat.R8, false, true) { name = "Land hollows", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            low.SetPixelData(s.hollows, 0);
            low.Apply(false, true);
            return (map, low);
        }

        float mapsTop;

        void WearMaps(float top)
        {
            mapsTop = top;
            float side = FarLand.LandSide(hole);
            Shader.SetGlobalTexture(HollowId, lowMap);
            Shader.SetGlobalTexture(LandId, landMap);
            Shader.SetGlobalVector(LandRectId, new Vector4(At.x - side * 0.5f, At.y - side * 0.5f, 1f / side, top));
            Shader.SetGlobalVector(HollowRectId, new Vector4(At.x - side * 0.5f, At.y - side * 0.5f, 1f / side, 0f));
            ChartRect = new Vector3(At.x - side * 0.5f, At.y - side * 0.5f, side);
        }

        Model Shape(Form f, bool shown)
        {
            var mesh = new Mesh { name = "Far island " + f.isle.index, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            mesh.vertices = f.at;
            mesh.normals = f.normal;
            mesh.colors32 = f.cover;
            mesh.SetUVs(0, f.wet);
            mesh.triangles = f.indices;
            mesh.UploadMeshData(true);
            var go = Renderer(mesh.name, mesh, grounds[Mathf.Min(f.isle.kind, (byte)2)], new Vector3(f.isle.x - middle.x, 0f, f.isle.z - middle.y)).gameObject;
            var rim = Renderer("Edge", null, edges[Mathf.Min(f.isle.kind, (byte)2)], Vector3.zero);
            rim.transform.SetParent(go.transform, false);
            go.SetActive(shown);
            return new Model { isle = f.isle, go = go, mesh = mesh, edge = new FarEdge(f.at, f.normal, f.cover, new List<Vector3>(f.wet), f.indices, f.isle.res * f.isle.cell * 0.5f, rim), hidden = f.isle.Inside(hole) ? 0f : float.MaxValue, branches = f.groves.Length > 0 ? new FarBranches(f.groves, f.slopes, f.blocks, go.transform.position) : null };
        }

        static void Remove(Model m)
        {
            Destroy(m.go);
            Destroy(m.mesh);
            m.branches?.Free();
            m.edge?.Free();
        }

        // ---- the window over the world moves (IslandMap.Stream.cs): another hole, the scene's zero stays

        /// <summary>The far islands are still being made for the first window.</summary>
        internal static bool Pending { get; private set; }
        /// <summary>The models on the land the terrain has just come to dissolve over it in so many s, by the clock: by the game's time they were gone
        /// in 0.75 s at ×4, and the shape jumped (the user, 2026-12-30).</summary>
        internal static float MeltFor = 20f;
        float melting = float.MaxValue;   // since when, s
        Vector4 holeWas;
        /// <summary>The next window, while the land out of it goes over to the models (Next.Go), and since when.</summary>
        FarLand.Hole? goesTo;
        float goesFrom;
        bool meltsNow;
        Vector3 meltAt;   // the camera as it began, scene
        const float PatchWall = 4000f;   // about where it is seen, m (LandMelt.hlsl)
        static readonly int GoesId = Shader.PropertyToID("_LandGoes"), MeltAtId = Shader.PropertyToID("_LandMeltAt");
        /// <summary>What is changing over now, for BlinkCapture (TEMP, #358).</summary>
        internal static string Telling
        {
            get
            {
                if (current == null) return "no far islands";
                int shown = 0, leave = 0, swap = 0;
                foreach (var m in current.models) { if (m.go.activeSelf) shown++; if (m.leaves) leave++; if (m.swap != float.MaxValue) swap++; }
                return FormattableString.Invariant($"was {Shader.GetGlobalVector(HoleWasId).w:F3} goes {Shader.GetGlobalVector(GoesId).w:F3} models {shown} of {current.models.Count}, leaving {leave}, swapping {swap}");
            }
        }
        void MeltFromHere() { var cam = Camera.main; if (cam != null) meltAt = cam.transform.position; }

        /// <summary>The land under the models is not drawn yet: they stand till it is.</summary>
        internal static void HoldMelt()
        {
            var far = current;
            if (far == null || far.melting == float.MaxValue) return;
            foreach (var m in far.models)
                if (m.hidden > Time.unscaledTime && m.isle.Inside(far.hole))
                {
                    m.hidden = Time.unscaledTime + MeltFor;
                    if (m.leaves) m.until = m.hidden;
                }
            far.melting = Time.unscaledTime;
            far.PushHole();
        }

        /// <summary>The stand: the window's own land at once, no old models kept over it.</summary>
        internal static void NoMelt() { if (current != null) current.melting = float.MaxValue; }

        /// <summary>The world for the minimap past the window, coarse; its corner in the scene and its side, m.</summary>
        internal static Texture2D Chart => current != null ? current.chart : null;
        internal static Vector3 ChartRect { get; private set; }
        Texture2D chart;

        static Texture2D ChartOf(Survey s)
        {
            var t = new Texture2D(MapMinimap.FarSize, MapMinimap.FarSize, TextureFormat.RGBA32, true) { name = "Far chart", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.DontSave };
            t.SetPixels32(s.chart);
            t.Apply(true, true);
            return t;
        }

        void PushHole()
        {
            Shader.SetGlobalVector(HoleId, new Vector4(At.x, At.y, SweepOver ? 0f : SweepNoShoals ? 1e6f : hole.half));
            float left = melting > Time.unscaledTime ? 0f : 1f - (Time.unscaledTime - melting) / Mathf.Max(MeltFor, 0.01f);
            var was = left > 0f && !SweepOver ? new Vector4(holeWas.x, holeWas.y, holeWas.z, left) : Vector4.zero;
            var goes = Vector4.zero;
            if (goesTo is FarLand.Hole next && !SweepOver)
                goes = new Vector4(next.x - middle.x, next.z - middle.y, next.half, Mathf.Clamp((Time.unscaledTime - goesFrom) / Mathf.Max(MeltFor, 0.01f), 1e-4f, 1f));
            Shader.SetGlobalVector(HoleWasId, was);
            Shader.SetGlobalVector(GoesId, goes);
            Shader.SetGlobalVector(MeltAtId, new Vector4(meltAt.x, meltAt.y, meltAt.z, PatchWall));
            bool on = was.w > 0f || goes.w > 0f;
            if (on != meltsNow) { meltsNow = on; if (on) Shader.EnableKeyword("_LAND_MELTS"); else Shader.DisableKeyword("_LAND_MELTS"); }
        }

        /// <summary>The far islands round the next window, made while the present ones are shown.</summary>
        internal sealed class Next
        {
            internal FarIslands far;
            internal FarLand.Hole hole;
            internal Task<object> task;   // a Survey
            readonly List<Model> made = new List<Model>();
            Texture2D land, low, chart;
            Task<Baked> look;
            Vector2 at;
            float eye;
            Vector3 sun;

            /// <summary>Into the scene, hidden, a model a step; IslandMap.Wait: the worker is not ready.</summary>
            internal IEnumerator Bring()
            {
                while (!task.IsCompleted) yield return IslandMap.Wait;
                var s = (Survey)task.Result;   // a failure is thrown here
                (land, low) = Maps(s);
                yield return null;
                chart = ChartOf(s);
                yield return null;
                foreach (var f in s.forms) { made.Add(far.Shape(f, false)); yield return null; }
            }

            /// <summary>The horizon and the shadow from where the camera is now.</summary>
            internal IEnumerator Look()
            {
                var cam = Camera.main;
                if (cam == null) yield break;
                at = new Vector2(cam.transform.position.x, cam.transform.position.z);
                eye = Mathf.Max(cam.transform.position.y, 0f);
                sun = Sun;
                look = Bake(far.mine.Result, hole, far.middle, at, eye, sun, true, true);
                while (!look.IsCompleted) yield return IslandMap.Wait;
                if (look.IsFaulted) throw look.Exception;
            }

            /// <summary>The land this window leaves behind goes over to the models, as slowly as the new one comes; not if she is late.</summary>
            internal IEnumerator Go(Func<bool> late)
            {
                while (far.melting != float.MaxValue && Time.unscaledTime - far.melting < MeltFor) { if (late()) yield break; yield return IslandMap.Wait; }
                if (late()) yield break;
                foreach (var m in far.models) if (!m.leaves && !m.isle.Inside(hole)) m.hidden = float.MaxValue;   // Update shows them
                foreach (var m in made)
                    if (!m.isle.Inside(hole) && !far.models.Exists(o => !o.leaves && o.isle.index == m.isle.index)) m.go.SetActive(true);
                far.MeltFromHere();
                far.goesTo = hole;
                far.goesFrom = Time.unscaledTime;
                while (Time.unscaledTime - far.goesFrom < MeltFor && !late()) yield return IslandMap.Wait;
            }

            internal void Show()
            {
                var s = (Survey)task.Result;
                var old = far.At;
                far.holeWas = new Vector4(old.x, old.y, far.hole.half, 0f);
                far.melting = Time.unscaledTime;
                far.goesTo = null;
                far.MeltFromHere();
                far.hole = hole;
                if (far.baking != null) far.lost = far.baking;
                foreach (var m in far.models)
                {
                    if (m.leaves || made.Exists(n => n.isle.index == m.isle.index)) continue;   // the same island by its real terrain now (Swap)
                    else if (!Modelled(m.isle, hole)) m.until = Mathf.Min(m.until, Time.unscaledTime + FadeFor);
                    else m.until = float.MaxValue;
                    m.hidden = !m.isle.Inside(hole) ? float.MaxValue : Mathf.Min(m.hidden, Time.unscaledTime + MeltFor);
                    // in this very frame: its land has gone with the window, and Update may have been already — a frame of sky
                    if (!m.go.activeSelf && Time.unscaledTime < m.hidden && !SweepHidden && !SweepNoModels) m.go.SetActive(true);
                }
                foreach (var m in made) { m.hidden = m.isle.Inside(hole) ? 0f : float.MaxValue; m.go.SetActive(m.hidden > 0f); far.models.Add(m); }
                foreach (var m in made) far.Swap(m);
                made.Clear();
                Destroy(far.landMap);
                Destroy(far.lowMap);
                (far.landMap, far.lowMap) = (land, low);
                Destroy(far.chart);
                far.chart = chart;
                land = low = chart = null;
                far.WearMaps(s.top);
                IslandFlora.Beyond = far.fringe = s.fringe;
                far.PushHole();
                if (look == null) return;
                (far.bakedAt, far.bakedEye, far.bakedSun) = (at, eye, sun);
                far.bakes++;
                far.Take(look.Result, true);
            }

            internal void Drop()
            {
                far.goesTo = null;
                foreach (var m in made) Remove(m);
                made.Clear();
                if (land != null) Destroy(land);
                if (low != null) Destroy(low);
                if (chart != null) Destroy(chart);
            }
        }

        /// <param name="terrain">the next window being made; <paramref name="map"/>: its map, once it is</param>
        /// <param name="real">the whole island's own terrain, from its file (worker)</param>
        /// <returns>null: there are no far islands</returns>
        internal static Next Ahead(WorldData world, WorldPlace place, MapGenSettings st, Task terrain, Func<MapData> map, Func<int, MapData> real, Func<int, bool> has, System.Threading.Tasks.ParallelOptions cores)
        {
            var far = current;
            if (far == null || !far.begun) return null;
            var of = far.mine.Result;
            var hole = FarLand.Hole.Of(place, st);
            var middle = far.middle;
            var have = new HashSet<FarLand.Isle>();
            foreach (var m in far.models) have.Add(m.isle);
            var next = new Next { far = far, hole = hole };
            next.task = Task.Run<object>(async () =>
            {
                MapThreads.InBackground(cores);
                await terrain;
                List<int> cut, all;
                lock (of) { of.Gather(hole); cut = of.Cut(hole); all = of.ToModel(hole); }
                var here = WorldTerrain.IslandsIn(world, place, st);
                foreach (int i in all)
                    if (cut.Contains(i) && here.Contains(i) || has(i))
                    {
                        var own = real(i);
                        var bare = IslandMap.VolcanoBare(own, (ulong)own.seed);
                        var isle = of.ByLand(i, own, bare);
                        lock (of) of.Take(isle);
                    }
                lock (of) return FarIslands.Look(of, hole, middle, map(), have);
            });
            return next;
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
                if (!m.go.activeSelf || !Counts(m)) continue;
                var r = m.go.GetComponent<MeshRenderer>();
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
            SceneZero.Moved -= Carry;
            Shader.SetGlobalVector(InfoId, Vector4.zero);
            Shader.SetGlobalVector(HoleWasId, Vector4.zero);
            Shader.SetGlobalVector(GoesId, Vector4.zero);
            Shader.DisableKeyword("_LAND_MELTS");
            Shown = Pending = false;
            if (current == this) current = null;
            Shader.SetGlobalVector(VapourId, Vector4.zero);
            if (IslandFlora.Beyond == fringe) IslandFlora.Beyond = null;
            foreach (var o in own) if (o != null) Destroy(o);
            foreach (var m in models) { Destroy(m.mesh); m.branches?.Free(); m.edge?.Free(); }
            Destroy(landMap);
            Destroy(lowMap);
            Destroy(chart);
            if (ShadeMap != null) Destroy(ShadeMap);
            ShadeMap = null;
        }
    }
}
