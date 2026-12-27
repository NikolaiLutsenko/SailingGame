using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// Two lists: the flashes, fires and lanterns' paths (for the sea, the smoke, every sail), and each ship's own lanterns
    /// for her own sails, at any distance (a slot per ship, her sails carry its number).
    /// What the lanterns, gun flashes and fires light at night besides the hulls: the sails, the sea and the smoke
    /// (MECHANICS.md -> M17.16). Their shaders take no point lights of URP; they read this short list of the lights that
    /// matter most to the camera (Shaders/NightGlow.hlsl). Every source hands itself in each frame it burns; by day the
    /// list is empty and costs nothing. Looks only.
    /// </summary>
    [DefaultExecutionOrder(300)]   // after every source has handed itself in
    public class NightGlow : MonoBehaviour
    {
        const int Max = 12;   // GLOW_MAX in NightGlow.hlsl

        struct Source { public Vector3 at; public Vector3 light; public float range, sea, score, sails; public Vector3 toward; }

        static readonly List<Source> sources = new List<Source>();
        static readonly Vector4[] at = new Vector4[Max], light = new Vector4[Max], more = new Vector4[Max];

        // Each ship's lanterns, for her own sails
        public const int PerShip = 12;   // SHIP_LAMPS in NightGlow.hlsl
        const int Ships = 20;            // SHIP_SLOTS
        static readonly Vector4[] lampAt = new Vector4[PerShip * Ships], lampLight = new Vector4[PerShip * Ships];
        static readonly bool[] taken = new bool[Ships];
        static bool lampsShown;
        static readonly int AtId = Shader.PropertyToID("_GlowAt"), LightId = Shader.PropertyToID("_GlowLight"), CountId = Shader.PropertyToID("_GlowCount"),
            MoreId = Shader.PropertyToID("_GlowMore"), LampAtId = Shader.PropertyToID("_ShipLampAt"), LampLightId = Shader.PropertyToID("_ShipLampLight"),
            LampsId = Shader.PropertyToID("_ShipLampsOn");
        static NightGlow instance;

        /// <summary>It is night: sources are taken.</summary>
        public static bool On { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Listen()
        {
            On = false;
            sources.Clear();
            Shader.SetGlobalFloat(CountId, 0f);
            ShowLamps(false);
            WeatherSystem.Changed -= OnWeather;
            WeatherSystem.Changed += OnWeather;
        }

        static void OnWeather(WeatherSystem w)
        {
            // by the clock a little before and after: the lanterns come on and go out in it
            On = !Looks.Off && (w.Snapshot.night != NightLight.None || (w.Snapshot.byClock && w.Snapshot.sunElevation < 1f));
            if (On && instance == null)
            {
                var go = new GameObject("Night Glow");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, w.gameObject.scene);
                instance = go.AddComponent<NightGlow>();
            }
        }

        /// <param name="light">Colour × intensity, linear</param>
        /// <param name="range">How far it lights sails and smoke, m (the sea mirrors it at any distance)</param>
        /// <param name="sea">Its share on the sea (0: behind the bulwarks)</param>
        /// <param name="sails">Its share on the sails (0: a ship's own lantern, see <see cref="SetLamp"/>)</param>
        /// <param name="toward">A gun's flash: the sea on the other side of her hull gets nothing; zero = all round</param>
        public static void Add(Vector3 at, Vector3 light, float range, float sea = 1f, float sails = 1f, Vector3 toward = default)
        {
            if (!On) return;
            toward.y = 0f;
            sources.Add(new Source { at = at, light = light, range = range, sea = sea, sails = sails, toward = toward.normalized });
        }

        public static void Add(Light l, float strength, float range, float sea = 1f, Vector3 toward = default)
        {
            if (!On) return;
            Color c = l.color.linear * (l.intensity * strength);
            Add(l.transform.position, new Vector3(c.r, c.g, c.b), range, sea, 1f, toward);
        }

        /// <summary>A ship's place in the lamps' list; -1 = none left.</summary>
        public static int TakeSlot()
        {
            for (int i = 0; i < Ships; i++)
                if (!taken[i]) { taken[i] = true; return i; }
            Debug.LogWarning($"[NightGlow] more than {Ships} ships: the lanterns of the rest do not light their sails");
            return -1;
        }

        public static void FreeSlot(int slot)
        {
            if (slot < 0) return;
            EndLamps(slot, 0);
            taken[slot] = false;
        }

        /// <summary>Lantern k of a ship, for her sails (colour × intensity, linear).</summary>
        public static void SetLamp(int slot, int k, Vector3 at, Vector3 light, float range)
        {
            if (slot < 0 || k >= PerShip) return;
            lampAt[slot * PerShip + k] = new Vector4(at.x, at.y, at.z, 1f / (range * range));
            lampLight[slot * PerShip + k] = light;
        }

        /// <summary>The ship has this many lit; the rest of her places are dark.</summary>
        public static void EndLamps(int slot, int count)
        {
            if (slot < 0) return;
            for (int k = count; k < PerShip; k++) lampLight[slot * PerShip + k] = Vector4.zero;
        }

        static void ShowLamps(bool on)
        {
            lampsShown = on;
            Shader.SetGlobalFloat(LampsId, on ? 1f : 0f);
        }

        void LateUpdate()
        {
            using var perf = PerfTimer.Measure("NightGlow");
            int n = 0;
            var cam = Camera.main;
            if (On && cam != null && sources.Count > 0)
            {
                Vector3 eye = cam.transform.position;
                for (int i = 0; i < sources.Count; i++)
                {
                    var s = sources[i];
                    s.score = (s.light.x + s.light.y + s.light.z) / ((s.at - eye).sqrMagnitude + 900f);
                    sources[i] = s;
                }
                sources.Sort((a, b) => b.score.CompareTo(a.score));
                n = Mathf.Min(sources.Count, Max);
                // The weakest fade out before they drop off the list: no popping
                float left = sources.Count > Max ? sources[Max].score : 0f;
                for (int i = 0; i < n; i++)
                {
                    var s = sources[i];
                    Vector3 c = s.light * Mathf.Clamp01((s.score - left) / Mathf.Max(0.3f * s.score, 1e-9f));
                    at[i] = new Vector4(s.at.x, s.at.y, s.at.z, 1f / (s.range * s.range));
                    light[i] = new Vector4(c.x, c.y, c.z, s.sea);
                    more[i] = new Vector4(s.toward.x, s.toward.z, s.sails, 0f);
                }
                Shader.SetGlobalVectorArray(AtId, at);
                Shader.SetGlobalVectorArray(LightId, light);
                Shader.SetGlobalVectorArray(MoreId, more);
            }
            Shader.SetGlobalFloat(CountId, n);
            if (On)
            {
                Shader.SetGlobalVectorArray(LampAtId, lampAt);
                Shader.SetGlobalVectorArray(LampLightId, lampLight);
            }
            if (On != lampsShown) ShowLamps(On);
            sources.Clear();
        }

        void OnDestroy()
        {
            On = false;
            instance = null;
            sources.Clear();
            System.Array.Clear(taken, 0, taken.Length);
            System.Array.Clear(lampLight, 0, lampLight.Length);
            Shader.SetGlobalFloat(CountId, 0f);
            ShowLamps(false);
        }
    }
}
