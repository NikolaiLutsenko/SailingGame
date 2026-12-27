using System;
using SailingGame.Core;
using SailingGame.Weather;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// #336. The hills' shade as a flat picture of the map: how high the shade stands over each point (LandShade.compute),
    /// read once a pixel (WeatherFog.hlsl, LandShade). The terrain is then not drawn into the sun's shadow map; ships, plants and
    /// stones are, as before. The sun may move: two pictures, at two places of the sun, and the time between them — it is a height,
    /// so the shade's edge creeps. The shown sun is a step (a quarter of a degree) late at most.
    /// Without it, the terrain in the shadow map: -landShadowMap, or the check panel's "ground.shade".
    /// </summary>
    [DefaultExecutionOrder(31000)]   // after the sky has set the sun
    public sealed class LandShade : MonoBehaviour
    {
        const int Side = 2048, PassesAFrame = 3;
        const float Step = 0.25f, Leap = 5f;   // degrees: a new picture; not a slow sun but another hour
        /// <summary>The flat shade is shown, and the terrain casts none.</summary>
        public static bool On;
        /// <summary>How much of the sun a hill shuts out. The light's own strength (0.9, for the shadow map) let a tenth of a low red
        /// sun through, and the sails glowed orange in the shade.</summary>
        public static float Depth = 1f;
        /// <summary>A hill hides the sky on the sun's side from the ships in its shade: how much of that side's light (0…1, with a low
        /// sun; nothing at 60°), and how wide the side is, a share of the horizon.</summary>
        public static float SkyHidden = 1f, SkySide = 0.2f;

        static readonly int AId = Shader.PropertyToID("_LandShadeA"), BId = Shader.PropertyToID("_LandShadeB"), RectId = Shader.PropertyToID("_LandShadeRect"),
            SkySideId = Shader.PropertyToID("_LandSkySide"), SkyTopId = Shader.PropertyToID("_LandSkyTop"), InfoId = Shader.PropertyToID("_LandShadeInfo"), HeightsId = Shader.PropertyToID("_Heights"), FromId = Shader.PropertyToID("_From"),
            ToId = Shader.PropertyToID("_To"), WayId = Shader.PropertyToID("_Way"), LandId = Shader.PropertyToID("_Land");

        static LandShade instance;
        ComputeShader maker;
        RenderTexture shown, next, work, spare;   // from, to; the one being made and its other half
        Vector3 shownSun, nextSun, workSun;
        float reach, blend = 1f, over = 1f, lastSwap;   // the way looked over, texels; from one picture to the other, in so many s
        bool making, stale = true, wasOn;
        WeatherSky sky;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Looks.Off || instance != null) return;
            var go = new GameObject("~LandShade") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            instance = go.AddComponent<LandShade>();
            On = Array.IndexOf(Environment.GetCommandLineArgs(), "-landShadowMap") < 0;
        }

        void Awake() => IslandMap.Changed += Forget;

        void OnDestroy()
        {
            IslandMap.Changed -= Forget;
            Shader.SetGlobalVector(InfoId, Vector4.zero);
            foreach (var t in new[] { shown, next, work, spare }) if (t != null) { t.Release(); Destroy(t); }
        }

        void Forget(IslandMap map) => stale = true;

        void LateUpdate()
        {
            var map = IslandMap.Instance;
            var land = map != null ? map.Land : null;
            if (sky == null) sky = FindFirstObjectByType<WeatherSky>();
            var sun = sky != null ? sky.sun : null;
            bool on = On && land != null && sun != null && land.Active;
            if (on != wasOn && land != null) land.Casts = !on;
            if (!on)
            {
                if (wasOn) Shader.SetGlobalVector(InfoId, Vector4.zero);
                wasOn = false;
                return;
            }
            if (!wasOn) stale = true;
            wasOn = true;
            Make();
            if (!shown.IsCreated()) stale = true;   // lost with the device
            Vector3 toSun = -sun.transform.forward;
            if (stale)
            {
                stale = false;
                land.Casts = false;   // a new map's terrain
                // the window over the career's world has moved: its shade was made ahead (IslandMap.Stream.cs)
                if (ahead != land || making || !ready)
                {
                    Begin(toSun);
                    while (making) Pass(land);
                }
                ahead = null;
                ready = false;
                Swap();
                Graphics.CopyTexture(next, shown);
                shownSun = nextSun;
                blend = 1f;
            }
            // the sun has gone on past the picture being gone to (moved by hand, another weather): hurry after it
            if (blend < 1f && Vector3.Angle(nextSun, toSun) > 2f * Step) over = Mathf.Min(over, 0.5f);
            blend = Mathf.Min(1f, blend + Time.unscaledDeltaTime / over);
            if (making)
            {
                for (int k = 0; k < PassesAFrame && making; k++) Pass(ahead ?? land);
                if (!making) ready = true;
            }
            // the last way walked to its end, then the next
            else if (!ready && (ahead != null || Vector3.Angle(nextSun, toSun) > Step)) Begin(toSun);
            if (ready && ahead == null && blend >= 1f)
            {
                ready = false;
                over = Vector3.Angle(nextSun, workSun) > Leap ? 1f : Mathf.Clamp(Time.unscaledTime - lastSwap, 0.3f, 60f);
                lastSwap = Time.unscaledTime;
                Swap();
                blend = 0f;
            }
            Vector3 at = land.Place;
            Shader.SetGlobalTexture(AId, shown);
            Shader.SetGlobalTexture(BId, next);
            Shader.SetGlobalVector(RectId, new Vector4(at.x, at.z, 1f / land.Size.x, blend));
            // under the horizon the sky evens out: no bright side for the hill to hide
            var weather = WeatherSystem.Instance;
            float height = weather != null ? weather.Snapshot.sunElevation : 60f;
            // (by the clock none is left when the moon takes the sun's place: the side turns round then)
            float under = weather != null && weather.Snapshot.byClock ? WeatherSnapshot.LightsSwap : -8f;
            float low = height > 0f ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(5f, 60f, height)) : Mathf.InverseLerp(under, 0f, height);
            HideSky(toSun, SkyHidden * low);
            Shader.SetGlobalVector(InfoId, new Vector4(1f, at.y, land.Size.y, sun.shadows == LightShadows.None ? 0f : Depth));
        }
        bool ready;
        LandGround ahead;

        /// <summary>The land soon to be shown: its shade is made over the next frames and kept till it is (null: none any more).</summary>
        internal static void Ahead(LandGround next)
        {
            if (instance == null) return;
            instance.ahead = next;
            instance.making = instance.ready = false;
        }
        /// <summary>It is there, or there is none to make.</summary>
        internal static bool AheadReady => instance == null || !instance.wasOn || instance.ahead == null || instance.ready;
        /// <summary>The land made ahead is shown from this frame on.</summary>
        internal static void Moved() { if (instance != null) instance.stale = true; }

        static readonly int[] SkyA = { Shader.PropertyToID("_LandSkyAr"), Shader.PropertyToID("_LandSkyAg"), Shader.PropertyToID("_LandSkyAb") },
            SkyB = { Shader.PropertyToID("_LandSkyBr"), Shader.PropertyToID("_LandSkyBg"), Shader.PropertyToID("_LandSkyBb") };
        static readonly int SkyC = Shader.PropertyToID("_LandSkyC");
        int skyVersion = -1;
        float sideMade;
        Vector2 towardMade;

        /// <summary>The light of the sky's side toward the sun, for LandSky.hlsl to take out in the shade.</summary>
        void HideSky(Vector3 toSun, float hidden)
        {
            var toward = new Vector2(toSun.x, toSun.z).normalized;
            float edge = Mathf.Cos(SkySide * Mathf.PI);
            // at least 45° up, and past the sun: the hill hides it
            float top = Mathf.Max(45f, Mathf.Asin(Mathf.Clamp(toSun.y, -1f, 1f)) * Mathf.Rad2Deg + 10f);
            float from = Mathf.Sin(Mathf.Min(top, 75f) * Mathf.Deg2Rad), to = Mathf.Sin(Mathf.Min(top + 25f, 90f) * Mathf.Deg2Rad);
            Shader.SetGlobalVector(SkySideId, new Vector4(toward.x, toward.y, edge, hidden));
            Shader.SetGlobalVector(SkyTopId, new Vector4(from, to, 0f, 0f));
            if (skyVersion == sky.SkyVersion && sideMade == SkySide && Vector2.Dot(toward, towardMade) > 0.9998f) return;
            (skyVersion, sideMade, towardMade) = (sky.SkyVersion, SkySide, toward);
            static float Smooth(float a, float b, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, x));
            // the same side as LandSkyMirror's; under the horizon too: the sky's map repeats the horizon there, the sun's glow with it
            var sh = sky.AmbientFrom(d =>
            {
                float level = Mathf.Max(new Vector2(d.x, d.z).magnitude, 0.01f);
                return Smooth(edge - 0.25f, edge + 0.25f, (d.x * toward.x + d.z * toward.y) / level) * (1f - Smooth(from, to, d.y));
            });
            for (int c = 0; c < 3; c++)
            {
                Shader.SetGlobalVector(SkyA[c], new Vector4(sh[c, 3], sh[c, 1], sh[c, 2], sh[c, 0] - sh[c, 6]));
                Shader.SetGlobalVector(SkyB[c], new Vector4(sh[c, 4], sh[c, 5], sh[c, 6] * 3f, sh[c, 7]));
            }
            Shader.SetGlobalVector(SkyC, new Vector4(sh[0, 8], sh[1, 8], sh[2, 8], 1f));
        }

        void Make()
        {
            if (shown != null) return;
            RenderTexture New(string name)
            {
                var t = new RenderTexture(new RenderTextureDescriptor(Side, Side, GraphicsFormat.R16_UNorm, GraphicsFormat.None) { msaaSamples = 1, enableRandomWrite = true })
                { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
                t.Create();
                return t;
            }
            shown = New("Land shade A");
            next = New("Land shade B");
            work = New("Land shade C");
            spare = New("Land shade D");
            maker = Resources.Load<ComputeShader>("LandShade");
        }

        void Begin(Vector3 toSun)
        {
            workSun = toSun;
            reach = 0f;
            making = true;
            ready = false;
        }

        void Pass(LandGround land)
        {
            var flat = new Vector2(workSun.x, workSun.z);
            float across = Mathf.Max(flat.magnitude, 1e-3f), rise = Mathf.Max(workSun.y, 0.01f) / across;   // up a metre
            flat /= across;
            float texel = land.Size.x / Side, first = 1.5f, step = reach == 0f ? first : reach;
            int kernel = reach == 0f ? 0 : 1;
            maker.SetVector(WayId, new Vector4(flat.x * step, flat.y * step, rise * step * texel / land.Size.y, Side));
            maker.SetVector(LandId, new Vector4(LandGround.HeightUnit, land.Samples, 0f, 0f));
            maker.SetTexture(kernel, kernel == 0 ? HeightsId : FromId, kernel == 0 ? land.Heights : (Texture)work);
            maker.SetTexture(kernel, ToId, spare);
            maker.Dispatch(kernel, Side / 8, Side / 8, 1);
            (work, spare) = (spare, work);
            // the first pass looked at one point, 1.5 texels off; from there the way looked over doubles: 1, 2, 4 …
            reach = reach == 0f ? 1f : reach * 2f;
            making = reach < Side && reach * texel * rise < land.Size.y;
        }

        /// <summary>What was made is now the one gone to.</summary>
        void Swap()
        {
            (shown, next, work) = (next, work, shown);
            shownSun = nextSun;
            nextSun = workSun;
        }
    }
}
