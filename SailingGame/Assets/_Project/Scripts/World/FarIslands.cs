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
    /// The career's islands past the terrain, to the horizon (MECHANICS.md M22.10, #307): models of them, their shadow in the clouds' shadow map
    /// and their place in the sea's mirror. The heights (<see cref="FarLand"/>) are made on the worker with the square's
    /// terrain and kept from one square of the world to the next.
    /// </summary>
    public sealed class FarIslands : MonoBehaviour
    {
        /// <summary>The shadow on the sea and the highest slope are taken again when the camera has gone this far, m; a model goes in so many s.</summary>
        const float BakeEvery = 50f, FadeFor = 1f;

        // ---- the heights, for the square being made or shown
        static FarLand land;
        static WorldData landOf;
        static Task<FarLand> ready;
        static Task<Survey> surveyed;   // for the same square, the scene's zero in its middle

        /// <summary>With <see cref="IslandMap.StartPlace"/>: raises the islands round the square after its terrain is made.</summary>
        /// <param name="real">the whole island's own terrain, from its file (worker)</param>
        internal static void Prepare(WorldData world, WorldPlace place, MapGenSettings st, Task terrain, Func<int, MapData> real, Func<int, bool> has, Func<int, IslandWoods.Grove> trees)
        {
            if (SailingGame.Core.Looks.Off) return;
            FarLand.All = Array.IndexOf(Environment.GetCommandLineArgs(), "-voyageFarOver") >= 0 || IslandStandCapture.Wanted;
            (landReal, landHas, landTrees) = (real, has, trees);
            if (landOf != world) { land = new FarLand(world, st); landOf = world; ready = null; }
            var of = land;
            var hole = FarLand.Hole.Of(place, st);
            var before = ready;   // one at a time: they share the islands
            ready = Core.IdleCores.Quietly(async () =>
            {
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
            }).Unwrap();
            var raising = ready;
            // what is drawn of them too: made on the loading screen it was most of the wait there (the user, 2026-12-30)
            surveyed = Core.IdleCores.Quietly(async () =>
            {
                var l = await raising;
                if (l == null) return null;
                var woods = Woods(l, hole, has, trees);
                lock (l) return Look(l, hole, new Vector2(hole.x, hole.z), IslandMap.MapOf(terrain), null, woods);
            }).Unwrap();
        }

        // ---- the scene

        static readonly int InfoId = Shader.PropertyToID("_FarInfo"), SkyUpId = Shader.PropertyToID("_FarSkyUp"), SkySideId = Shader.PropertyToID("_FarSkySide"), FlipId = Shader.PropertyToID("_FarFlip"), FlippedId = Shader.PropertyToID("_FarFlipped"), FlipInfoId = Shader.PropertyToID("_FarFlipInfo"),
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

        sealed class Baked { public byte[] shade; public Vector2 at; public Vector3 sun; public float top; public long ms; }

        Task<FarLand> mine;
        FarLand.Hole hole;
        Vector2 middle;             // the scene's zero, world m
        /// <summary>The hole's middle in the scene.</summary>
        Vector2 At => new Vector2(hole.x - middle.x, hole.z - middle.y);
        sealed class Model { public FarLand.Isle isle; public GameObject go; public Mesh mesh; public FarEdge edge; public float until = float.MaxValue, hidden = float.MaxValue, swap = float.MaxValue; public bool leaves; }   // until: it goes then; hidden: the terrain shows it since then
        readonly List<Model> models = new List<Model>();
        Material[] grounds, edges;   // edges: the same with the pass Edge alone (FarEdge)
        readonly List<UnityEngine.Object> own = new List<UnityEngine.Object>();
        Task<Baked> baking;
        Vector2 bakedAt;
        Vector3 bakedSun;
        float bakedEye;
        float top = FarLand.Nothing;
        bool begun, shown;
        static readonly int HollowId = Shader.PropertyToID("_LandHollow"), HollowRectId = Shader.PropertyToID("_LandHollowRect");
        Task<Survey> mapping;
        bool mappedHere;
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
        sealed class Form { public FarLand.Isle isle; public Vector3[] at, normal, wet; public Color32[] cover; public int[] indices; }

        /// <summary>Those on the terrain too: for the edge of their woods past the trees; the model itself is hidden then.</summary>
        static bool Modelled(FarLand.Isle isle, FarLand.Hole hole) => isle.From(hole) < FarLand.Reach;

        const float FringeWide = 5700f;   // the trees stand to 6 km from the ship (IslandFlora.WoodsFrom), and at ×4 she comes to 300 m from the edge (#382)
        static bool Wooded(FarLand.Isle isle, FarLand.Hole hole) => !isle.Inside(hole) && isle.From(hole) <= FringeWide;

        /// <summary>#382: the trees of the islands going on past the hole; those of the farther ones are let go.</summary>
        /// <param name="has">their own terrain is there: without it a far model stands with the woods' picture alone</param>
        static Dictionary<int, IslandWoods.Grove> Woods(FarLand of, FarLand.Hole hole, Func<int, bool> has, Func<int, IslandWoods.Grove> trees)
        {
            var got = new Dictionary<int, IslandWoods.Grove>();
            if (trees == null) return got;
            var want = new List<int>();
            var near = new HashSet<int>();
            lock (of)
                foreach (var isle in of.Isles)
                {
                    if (isle.From(hole) < FringeWide + 4000f) near.Add(isle.index);
                    if (Wooded(isle, hole)) want.Add(isle.index);
                }
            foreach (int i in want) if (has(i)) got[i] = trees(i);
            IslandWoods.Keep(near);
            return got;
        }

        /// <summary>Worker, with the land locked.</summary>
        /// <param name="have">isles whose models are there already</param>
        static Survey Look(FarLand of, FarLand.Hole hole, Vector2 middle, MapData terrain, HashSet<FarLand.Isle> have, Dictionary<int, IslandWoods.Grove> woods)
        {
            ushort[][] Halves(float[] m) => FarLand.Levels(m).ConvertAll(o => { var h = new ushort[o.Length]; for (int i = 0; i < o.Length; i++) h[i] = Mathf.FloatToHalf(o[i]); return h; }).ToArray();
            var s = new Survey();
            var clock = Stopwatch.StartNew();
            var took = new System.Text.StringBuilder();
            void Took(string what) { took.Append(' ').Append(what).Append(' ').Append(clock.ElapsedMilliseconds); clock.Restart(); }
            var wide = of.LandMap(hole, null, out s.top);
            var near = of.LandMap(hole, wide, out float top2);
            Took("land");
            s.hollows = FarLand.Hollows(hole, near, terrain);
            of.Shoals(hole, near);
            s.land = Halves(near);
            s.chart = MapMinimap.Far(near, FarLand.LandSize, FarLand.LandSide(hole));
            s.top = Mathf.Max(s.top, top2);
            Took("shoals");
            Thicken(of, hole, terrain);
            Took("thick");
            var strip = new List<IslandFlora.Instance>();
            foreach (var isle in of.Isles)
            {
                if (!Wooded(isle, hole) || !woods.TryGetValue(isle.index, out var grove)) continue;
                foreach (var t in grove.trees)
                {
                    float x = grove.x + t.x, z = grove.z + t.z, past = Mathf.Max(Mathf.Abs(x - hole.x), Mathf.Abs(z - hole.z)) - hole.half;
                    if (past < 0f || past > FringeWide || !IslandFlora.EverSeen(t.order, past, t.ridge) || t.share > IslandFlora.MostDrawn) continue;
                    var tree = t;
                    tree.x = x - middle.x; tree.z = z - middle.y;
                    tree.y = Mathf.Min(t.y, isle.At(x, z));   // on the model, where it lies lower than the island's own ground
                    strip.Add(tree);
                }
            }
            s.fringe = new IslandFlora.Strip(strip, middle);
            Took("strip");
            foreach (var isle in of.Isles)
            {
                if (!Modelled(isle, hole) || have != null && have.Contains(isle)) continue;
                if (FormOf(isle) is Form f) s.forms.Add(f);
            }
            Took("models");
            Debug.Log($"[Far] surveyed, ms:{took}");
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
            f.mapping = surveyed;
            surveyed = null;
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

        /// <summary>For the loading screen (#379, the user: an empty sea, then all the islands at once, then finer): the horizon is there, and
        /// the islands this near the window have their real shape, m.</summary>
        const float RealAtStart = 6000f;
        internal static bool Arrived
        {
            get
            {
                if (Pending) return false;
                var far = current;
                if (far == null || !far.begun) return true;
                if (!far.shown || far.refining != null) return false;   // (the worker has notRefined meanwhile)
                foreach (var m in far.models)
                    if (!m.isle.real && !m.leaves && !far.notRefined.Contains(m.isle.index) && !m.isle.Inside(far.hole) && m.isle.From(far.hole) < RealAtStart
                        && !far.models.Exists(n => n.isle.index == m.isle.index && n.isle.real)) return false;
                return true;
            }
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
                if (!mine.IsCompleted) { Core.IdleCores.Hurry(); return; }
                if (mine.IsFaulted || mine.Result == null)
                {
                    Debug.LogWarning("[Far] no far islands: " + (mine.Exception?.InnerException?.ToString() ?? "no terrain"));
                    enabled = Pending = false;
                    return;
                }
                if (mapping != null && mapping.IsCompleted && (mapping.IsFaulted || mapping.Result == null) && !mappedHere) mapping = null;
                if (mapping == null)
                {
                    var terrain = IslandMap.Instance != null ? IslandMap.Instance.Map : null;
                    mappedHere = true;
                    mapping = Task.Run(() => { var woods = Woods(mine.Result, hole, landHas, landTrees); lock (mine.Result) return Look(mine.Result, hole, middle, terrain, null, woods); });
                }
                if (!mapping.IsCompleted) { Core.IdleCores.Hurry(); return; }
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
            if (baking == null && (bakes == 0 || restale || turned || jumped || (((at - bakedAt).sqrMagnitude > BakeEvery * BakeEvery || Mathf.Abs(eye - bakedEye) > 5f + 0.1f * bakedEye))))
            {
                bakedAt = at;
                bakedEye = eye;
                bakedSun = sun;
                restale = false;
                bool first = bakes++ == 0;
                baking = Bake(mine.Result, hole, middle, at, sun, first || turned, !first && !jumped);
            }
            bool on = shown && !SweepHidden;
            mirrored = on && !SweepNoMirror && SailingGame.Core.GameSettings.IslandMirror > 0;
            float highest = FarLand.Nothing;
            Shader.SetGlobalVector(InfoId, new Vector4(on ? 1f : 0f, 0f, top, mirrored && !SweepFlipUnread ? 1f : 0f));
            // the islands on the terrain are mirrored by their models too, from MirrorNear on (OceanMirrorTrace.hlsl)
            if (mirrored)
                foreach (var m in models)
                    if (m.isle.Inside(hole))
                    {
                        Vector3 to = m.go.transform.position - cam.transform.position;
                        highest = Mathf.Max(highest, (m.mesh.bounds.max.y - 200f) / Mathf.Max(new Vector2(to.x, to.z).magnitude - m.isle.radius, MirrorNear));   // 200: Shape
                    }
            Shader.SetGlobalVector(FlipInfoId, new Vector4(Mathf.Max(top, highest) * 1.1f + 0.03f + eye / 1500f, 0f));
            for (int i = models.Count - 1; i >= 0; i--)
            {
                var m = models[i];
                if (Time.unscaledTime > m.until) { Remove(m); models.RemoveAt(i); }
                else if (!SweepHidden && !SweepNoModels)
                {
                    if (m.go.activeSelf != Time.unscaledTime < m.hidden) m.go.SetActive(!m.go.activeSelf);
                    float s = Swapped(m);
                    m.edge.Show(m.go.activeSelf && !SweepNoEdge && Counts(m), cam.transform.position);
                    if (m.swap != float.MaxValue) PushSwap(m, s);
                }
                else if (m.go.activeSelf) m.go.SetActive(false);
            }
        }

        static Task<Baked> Bake(FarLand land, FarLand.Hole hole, Vector2 middle, Vector2 at, Vector3 sun, bool shade, bool quietly) => Task.Run(() =>
        {
            if (quietly) MapThreads.InBackground();
            var t = Stopwatch.StartNew();
            var b = new Baked { at = at, sun = sun };
            lock (land)
            {
                b.top = land.Top(middle.x + at.x, middle.y + at.y, hole);
                if (shade) b.shade = land.Shade(hole, sun.x, sun.y, sun.z) ?? Array.Empty<byte>();
            }
            b.ms = t.ElapsedMilliseconds;
            return b;
        });

        /// <param name="here">baked where the camera is now, not where it was before a jump</param>
        void Take(Baked b, bool here)
        {
            top = b.top;
            if (here) jumped = false;
            shown = true;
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
            if (s >= 1f && !m.leaves) { m.swap = float.MaxValue; r.SetPropertyBlock(null); m.edge.Renderer.SetPropertyBlock(null); return; }
            swapping ??= new MaterialPropertyBlock();
            swapping.SetFloat(SwapId, m.leaves ? -Mathf.Max(s, 1e-4f) : Mathf.Max(s, 1e-4f));   // FarIsland.shader, Cut
            r.SetPropertyBlock(swapping);
            m.edge.Renderer.SetPropertyBlock(swapping);
        }

        /// <summary>How far each corner of the model goes to stand on the ground of another one of its island (FarIsland.shader, Vert).</summary>
        static void Morph(Model m, FarLand.Isle other)
        {
            const float Sea = -5f;   // m: deeper it does not matter
            var at = m.edge.At;
            var by = new Vector2[at.Length];
            for (int i = 0; i < at.Length; i++)
            {
                float x = m.isle.x + at[i].x, z = m.isle.z + at[i].z;
                by[i].x = Mathf.Max(other.At(x, z), Sea) - Mathf.Max(m.isle.At(x, z), Sea);
            }
            m.mesh.SetUVs(1, by);
            m.edge.Morph(by);
        }

        /// <summary>In place of the models of its island there are; those that are going already are gone.</summary>
        void Swap(Model to)
        {
            bool land = to.isle.Inside(hole), any = false;   // the terrain itself is there, or comes
            foreach (var m in models)
            {
                if (m == to || m.isle.index != to.isle.index) continue;
                if (m.leaves || !m.go.activeSelf || AI.BattleManager.Loading) { m.until = 0f; continue; }   // under the loading screen at once
                m.leaves = any = true;
                m.until = Time.unscaledTime + MeltFor;
                if (land)
                {
                    m.hidden = m.until = Time.unscaledTime + meltSpan * PaintPart;   // melts off it (_FarHoleWas; HoldMelt)
                    m.swap = float.MaxValue;   // half come in itself: whole from now on, or a part of it was gone at once
                    m.go.GetComponent<MeshRenderer>().SetPropertyBlock(null);
                    m.edge.Renderer.SetPropertyBlock(null);
                }
                else { m.swap = Time.unscaledTime; Morph(m, to.isle); Morph(to, m.isle); }
            }
            if (!any || land) return;
            to.swap = Time.unscaledTime;
            PushSwap(to, 0f);
        }

        // ---- the farther models by the islands' real terrain, one by one as their files are there (#358)

        static Func<int, MapData> landReal;
        static Func<int, bool> landHas;
        static Func<int, IslandWoods.Grove> landTrees;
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
                refineAt = Time.unscaledTime + (more ? 0f : AI.BattleManager.Loading ? 1f : 5f);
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
            refining = Core.IdleCores.Quietly(() =>
            {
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
            Shader.SetGlobalVector(FormAtId, Shader.GetGlobalVector(FormAtId) + new Vector4(by.x, by.z, 0f, 0f));
            if (baking != null) { lost = baking; bakedAt += flat; }   // of the old places; asked for anew when she has gone on
            else bakedAt += flat;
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
            PushHole();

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
                g.SetVector("_FarLayers", new Vector4(kind == 0 ? 3 : kind == 1 ? 6 : 7, kind == 0 ? 0 : 11, kind, 0f));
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
            // the same rock for the land while it still has the models' shape (IslandGround.hlsl, LandLikeModel)
            var stones = new Vector4[15];
            string[] stone = { "_RockTint", "_RockTurn", "_RockSides", "_RockTop", "_RockLook" };
            for (int k = 0; k < 15; k++) stones[k] = grounds[k / 5].GetVector(stone[k % 5]);
            Shader.SetGlobalVectorArray("_FarStones", stones);
            Shader.SetGlobalTexture("_RockFar", Resources.Load<Texture2D>("RockScan/RockFar"));
            foreach (string name in new[] { "_FarRockLook", "_FarRockFace", "_FarSpecks" }) Shader.SetGlobalVector(name, grounds[0].GetVector(name));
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
            var bounds = mesh.bounds;
            bounds.Expand(new Vector3(0f, 400f, 0f));   // Morph
            mesh.bounds = bounds;
            var go = Renderer(mesh.name, mesh, grounds[Mathf.Min(f.isle.kind, (byte)2)], new Vector3(f.isle.x - middle.x, 0f, f.isle.z - middle.y)).gameObject;
            var rim = Renderer("Edge", null, edges[Mathf.Min(f.isle.kind, (byte)2)], Vector3.zero);
            rim.transform.SetParent(go.transform, false);
            go.SetActive(shown);
            return new Model { isle = f.isle, go = go, mesh = mesh, edge = new FarEdge(f.at, f.normal, f.cover, new List<Vector3>(f.wet), f.indices, f.isle.res * f.isle.cell * 0.5f, rim), hidden = f.isle.Inside(hole) ? 0f : float.MaxValue };
        }

        static void Remove(Model m)
        {
            Destroy(m.go);
            Destroy(m.mesh);
            m.edge?.Free();
        }

        // ---- the window over the world moves (IslandMap.Stream.cs): another hole, the scene's zero stays

        /// <summary>The far islands are still being made for the first window.</summary>
        internal static bool Pending { get; private set; }
        /// <summary>The models on the land the terrain has just come to dissolve over it in so many s, by the clock: by the game's time they were gone
        /// in 0.75 s at ×4, and the shape jumped (the user, 2026-12-30).</summary>
        internal static float MeltFor = 20f;
        /// <summary>The same for the change going on now: shorter where the ship would come to the window's edge before its end (IslandMap.MeltTime).</summary>
        float meltSpan = MeltFor, goesSpan = MeltFor;
        float melting = float.MaxValue;   // since when, s
        /// <summary>While the land that has come goes over from the models: how long its rocks rise, s, less than that takes; else 0.</summary>
        internal static float RockRise => current != null && current.melting != float.MaxValue && Time.unscaledTime - current.melting < current.meltSpan ? Mathf.Min(6f, 0.8f * current.meltSpan) : 0f;
        Vector4 holeWas;
        /// <summary>The next window, while the land out of it goes over to the models (Next.Go), and since when.</summary>
        FarLand.Hole? goesTo;
        float goesFrom;
        bool meltsNow, keyword;
        static int warmed;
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
                    m.hidden = Time.unscaledTime + far.meltSpan * PaintPart;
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

        // ---- #379: the land comes and goes in the models' own shape (LandMelt.hlsl, LandFormed)

        /// <summary>Of the time of a change, the part in which the colours go over; the shape has the rest (LAND_PAINT).</summary>
        const float PaintPart = 0.35f;
        const int FormSize = 1024;
        static readonly int FormMapId = Shader.PropertyToID("_LandFormMap"), FormAtId = Shader.PropertyToID("_LandFormAt"),
            FormLookId = Shader.PropertyToID("_LandFormLook"), FormSideId = Shader.PropertyToID("_LandFormSide");
        RenderTexture form, formLook, formSide;   // the heights; the ground's colour; the way it looks
        /// <summary>Some land is not in its own shape now.</summary>
        internal static bool Forming => current != null && current.meltsNow;

        /// <summary>The heights and the ground of the models that <paramref name="shown"/> tells, from above, over a window's square.</summary>
        void TakeForm(FarLand.Hole over, Func<Model, bool> shown, List<Model> more = null)
        {
            if (form == null)
            {
                RenderTexture New(string name, RenderTextureFormat format, RenderTextureReadWrite space) =>
                    new RenderTexture(FormSize, FormSize, 0, format, space) { name = name, filterMode = FilterMode.Point, hideFlags = HideFlags.DontSave };
                form = New("Land form", RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear);
                formLook = New("Land form look", RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                formSide = New("Land form side", RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            }
            float side = 2f * over.half + 100f;
            Shader.SetGlobalVector(FormAtId, new Vector4(over.x - middle.x - side * 0.5f, over.z - middle.y - side * 0.5f, FormSize / side, FormSize));
            Shader.SetGlobalTexture(FormMapId, form);
            Shader.SetGlobalTexture(FormLookId, formLook);
            Shader.SetGlobalTexture(FormSideId, formSide);
            var depth = RenderTexture.GetTemporary(FormSize, FormSize, 24, RenderTextureFormat.Depth);
            var cb = new UnityEngine.Rendering.CommandBuffer { name = "Land form" };
            cb.SetRenderTarget(form);
            cb.ClearRenderTarget(false, true, new Color(-1000f, 0f, 0f, 0f));
            cb.SetRenderTarget(formLook);
            cb.ClearRenderTarget(false, true, Color.clear);
            cb.SetRenderTarget(new UnityEngine.Rendering.RenderTargetIdentifier[] { form, formLook, formSide }, depth);
            cb.ClearRenderTarget(true, false, Color.clear);
            int pass = grounds[0].FindPass("Form"), drawn = 0;
            void Draw(Model m)
            {
                float reach = m.isle.res * m.isle.cell * 0.5f + over.half;
                if (Mathf.Abs(m.isle.x - over.x) > reach || Mathf.Abs(m.isle.z - over.z) > reach) return;
                cb.DrawMesh(m.mesh, m.go.transform.localToWorldMatrix, grounds[Mathf.Min(m.isle.kind, (byte)2)], 0, pass);
                drawn++;
            }
            foreach (var m in models) if (shown(m)) Draw(m);
            if (more != null) foreach (var m in more) Draw(m);
            Graphics.ExecuteCommandBuffer(cb);
            cb.Release();
            RenderTexture.ReleaseTemporary(depth);
            Debug.Log($"[Far] the land takes the shape of {drawn} models");
        }

        void PushHole()
        {
            Shader.SetGlobalVector(HoleId, new Vector4(At.x, At.y, SweepOver ? 0f : SweepNoShoals ? 1e6f : hole.half));
            float left = melting > Time.unscaledTime ? 0f : 1f - (Time.unscaledTime - melting) / Mathf.Max(meltSpan, 0.01f);
            var was = left > 0f && !SweepOver ? new Vector4(holeWas.x, holeWas.y, holeWas.z, left) : Vector4.zero;
            var goes = Vector4.zero;
            if (goesTo is FarLand.Hole next && !SweepOver)
                goes = new Vector4(next.x - middle.x, next.z - middle.y, next.half, Mathf.Clamp((Time.unscaledTime - goesFrom) / Mathf.Max(goesSpan, 0.01f), 1e-4f, 1f));
            Shader.SetGlobalVector(HoleWasId, was);
            Shader.SetGlobalVector(GoesId, goes);
            Shader.SetGlobalVector(MeltAtId, new Vector4(meltAt.x, meltAt.y, meltAt.z, PatchWall));
            bool on = was.w > 0f || goes.w > 0f;
            meltsNow = on;
            // the first frames of the land too: the card's driver makes that variant as it is first drawn, 2.7–4 s after a change of the shaders,
            // and it was at the first new window (#379, the stand)
            if (warmed < 3) { on = true; if (LandCells.Instance != null && LandCells.Instance.Drawn > 0) warmed++; }
            if (on != keyword) { keyword = on; if (on) Shader.EnableKeyword("_LAND_MELTS"); else Shader.DisableKeyword("_LAND_MELTS"); }
        }

        /// <summary>The far islands round the next window, made while the present ones are shown.</summary>
        internal sealed class Next
        {
            internal FarIslands far;
            internal FarLand.Hole hole;
            internal Task<object> task;   // a Survey
            readonly List<Model> made = new List<Model>();
            internal bool turned;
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
                look = Bake(far.mine.Result, hole, far.middle, at, sun, true, true);
                while (!look.IsCompleted) yield return IslandMap.Wait;
                if (look.IsFaulted) throw look.Exception;
            }

            /// <summary>The land this window leaves behind goes over to the models, as slowly as the new one comes; not if she is late.</summary>
            /// <param name="robs">the ship has turned, and the window is no good so many seconds from now: the models go back the way they came
            /// (<see cref="turned"/>)</param>
            /// <param name="held">the game stands: so does the change</param>
            internal IEnumerator Go(Func<bool> late, Func<float> span, Func<float, bool> robs, Func<bool> held)
            {
                while (far.melting != float.MaxValue && Time.unscaledTime - far.melting < far.meltSpan) { if (late()) yield break; yield return IslandMap.Wait; }
                if (late()) yield break;
                foreach (var m in far.models) if (!m.leaves && !m.isle.Inside(hole)) m.hidden = float.MaxValue;   // Update shows them
                var also = new List<Model>();
                foreach (var m in made)
                    if (!m.isle.Inside(hole) && !far.models.Exists(o => !o.leaves && o.isle.index == m.isle.index)) { m.go.SetActive(true); also.Add(m); }
                far.TakeForm(far.hole, m => !m.leaves && m.hidden == float.MaxValue, also);
                far.MeltFromHere();
                far.goesTo = hole;
                far.goesFrom = Time.unscaledTime;
                far.goesSpan = span();
                while (Time.unscaledTime - far.goesFrom < far.goesSpan && !late())
                {
                    if (held()) far.goesFrom += Time.unscaledDeltaTime;
                    else if (robs(far.goesFrom + far.goesSpan - Time.unscaledTime)) { turned = true; break; }
                    yield return IslandMap.Wait;
                }
                // back at the same pace: twice the frame's time, for the clock goes on
                while (turned && Time.unscaledTime > far.goesFrom)
                {
                    far.goesFrom += Time.unscaledDeltaTime * (held() ? 1f : 2f);
                    yield return IslandMap.Wait;
                }
            }

            internal void Show(float span)
            {
                far.meltSpan = span;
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
                    m.hidden = !m.isle.Inside(hole) ? float.MaxValue : Mathf.Min(m.hidden, Time.unscaledTime + span * PaintPart);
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
                if (span > 0f) far.TakeForm(hole, m => m.go.activeSelf && m.hidden > Time.unscaledTime);
                far.PushHole();
                if (look == null) return;
                (far.bakedAt, far.bakedEye, far.bakedSun) = (at, eye, sun);
                far.bakes++;
                far.Take(look.Result, true);
            }

            internal void Drop()
            {
                if (far.goesTo != null)   // the land did not go: its models are under it again
                    foreach (var m in far.models) if (!m.leaves && m.isle.Inside(far.hole)) m.hidden = 0f;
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
        internal static Next Ahead(WorldData world, WorldPlace place, MapGenSettings st, Task terrain, Func<MapData> map, Func<int, MapData> real, Func<int, bool> has, Func<int, IslandWoods.Grove> trees, System.Threading.Tasks.ParallelOptions cores)
        {
            var far = current;
            if (far == null || !far.begun) return null;
            var of = far.mine.Result;
            var hole = FarLand.Hole.Of(place, st);
            var middle = far.middle;
            var have = new HashSet<FarLand.Isle>();
            foreach (var m in far.models) have.Add(m.isle);
            var next = new Next { far = far, hole = hole };
            next.task = Core.IdleCores.Quietly<Task<object>>(async () =>
            {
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
                var woods = Woods(of, hole, has, trees);
                lock (of) return FarIslands.Look(of, hole, middle, map(), have, woods);
            }, cores).Unwrap();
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
        const float MirrorNear = 800f;   // MIRROR_NEAR.x, OceanMirrorTrace.hlsl
        const int FlipDivisor = 2;   // of the screen's sides; its edges smoothed (MSAA), or on calm water they were steps (the user, 2026-12-23)
        static FarIslands current;
        bool mirrored;
        MaterialPropertyBlock flip, rockFlip;
        readonly Plane[] seen = new Plane[6];

        sealed class FlipData
        {
            public FarIslands far;
            public RockSkin.Shown rocks;
            public Vector3 camera;
            public readonly List<MeshRenderer> models = new List<MeshRenderer>();
        }

        /// <summary>Draws the far islands with their feet up under the sea, for the sea's pixels to read (SeaMirrorPass, before the sea).</summary>
        internal static void Flip(RenderGraph graph, UniversalCameraData camera)
        {
            var far = current;
            if (far == null || !far.mirrored) return;
            var size = camera.cameraTargetDescriptor;
            int w = Mathf.Max(1, size.width / FlipDivisor), h = Mathf.Max(1, size.height / FlipDivisor);
            using var builder = graph.AddRasterRenderPass<FlipData>("Far islands upside down", out var data);
            data.far = far;
            data.rocks = Ocean.SeaMirrorTuning.NearIslandModels ? IslandMap.Instance?.ReflectionRocks : null;
            data.camera = camera.camera.transform.position;
            data.models.Clear();
            GeometryUtility.CalculateFrustumPlanes(camera.camera, far.seen);
            foreach (var m in far.models)
            {
                if (!m.go.activeSelf && !m.isle.Inside(far.hole) || !Counts(m)) continue;   // hidden under the terrain, but the sea has it
                var r = m.go.GetComponent<MeshRenderer>();
                Bounds b = m.mesh.bounds;   // (a hidden renderer's are old)
                b.center += m.go.transform.position;
                b.center = new Vector3(b.center.x, -b.center.y, b.center.z);
                b.Expand(60f);   // the Earth's curve
                if (GeometryUtility.TestPlanesAABB(far.seen, b)) data.models.Add(r);
            }
            far.flip ??= new MaterialPropertyBlock();
            far.flip.SetFloat(FlipId, 1f);
            far.rockFlip ??= new MaterialPropertyBlock();
            far.rockFlip.SetFloat(FlipId, 1f);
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
                d.rocks?.DrawMirror(ctx.cmd, d.camera, d.far.seen, d.far.rockFlip);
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
            foreach (var m in models) { Destroy(m.mesh); m.edge?.Free(); }
            foreach (var t in new[] { form, formLook, formSide }) if (t != null) { t.Release(); Destroy(t); }
            Destroy(landMap);
            Destroy(lowMap);
            Destroy(chart);
            if (ShadeMap != null) Destroy(ShadeMap);
            ShadeMap = null;
        }
    }
}
