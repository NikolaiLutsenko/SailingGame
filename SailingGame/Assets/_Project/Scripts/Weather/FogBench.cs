using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SailingGame.Core;
using SailingGame.Ship;
using SailingGame.World;
using UnityEngine;

namespace SailingGame.Weather
{
    /// <summary>
    /// What the sea fog costs the GPU (F11 → FOG → Measure the cost): the game paused, the camera put in several places
    /// and the fog's levels, the clouds and the light changed; in each the frame's GPU time without the fog, with it, and
    /// with it but without its edges' pass (SeaFog.shader, Edge), twice over. Everything is put back after. The table:
    /// the FOG panel and Logs/fog_cost.txt by the .exe. F11 stops it. MECHANICS.md M17.10.
    /// </summary>
    [DefaultExecutionOrder(900)]   // LateUpdate after ShipCamera's, before RigSeeThrough's
    public class FogBench : MonoBehaviour
    {
        public struct Row { public string name; public float without, fog, edges, spread; }

        struct View { public string name; public Vector3 at, look; }

        const float Settle = 0.35f, Measure = 0.7f;
        const int Repeats = 2;

        public static FogBench Instance { get; private set; }
        public static bool Running => Instance != null && Instance.running;
        public static readonly List<Row> Rows = new List<Row>();
        public static string Note = "";

        bool running, stop, failed;
        string step = "";
        int done, total;
        View view;
        GUIStyle style;
        readonly FrameTiming[] timing = new FrameTiming[1];
        readonly List<float> frames = new List<float>(1024);
        float median;

        // What it was before
        FogLevel level;
        float strength;
        bool show;
        RainMode rainMode;
        WeatherSnapshot snapshot;
        TimeOfDay time;

        public static void Begin()
        {
            if (Running) return;
            if (Instance == null)
            {
                var go = new GameObject("Fog Bench");
                DontDestroyOnLoad(go);
                Instance = go.AddComponent<FogBench>();
            }
            Instance.StartCoroutine(Instance.Run());
        }

        public static void Stop() { if (Running) Instance.stop = true; }

        IEnumerator Run()
        {
            var fog = FogEffect.Instance;
            var ws = WeatherSystem.Instance;
            var cam = Camera.main;
            if (fog == null || ws == null || ws.database == null || ws.Selection.state == null || cam == null)
            {
                Note = "start a battle first";
                yield break;
            }
            var views = Views();
            if (views.Count == 0) { Note = "no player's ship"; yield break; }

            running = true;
            stop = failed = false;
            Rows.Clear();
            Note = "";
            level = fog.level; strength = fog.strength; show = fog.show;
            rainMode = RainEffect.Instance != null ? RainEffect.Instance.mode : RainMode.None;
            snapshot = ws.Snapshot;
            time = ws.Selection.time;
            GameTime.Hold(this);

            var sky = ws.database.cloudiness.Where(c => c != null).OrderBy(c => c.level).ToArray();
            TimeOfDay dawn = Time("First light"), day = Time("Day");
            total = views.Count * 2 + sky.Length * 2;
            done = 0;

            fog.strength = 1f;
            if (RainEffect.Instance != null) RainEffect.Instance.mode = RainMode.None;
            view = views[0];
            fog.show = true;
            fog.level = FogLevel.Heavy;
            yield return Wait(3f);   // the fog fades in

            // The camera's places, in this battle's own weather
            foreach (var l in new[] { FogLevel.Heavy, FogLevel.Light })
                foreach (var v in views)
                {
                    if (stop) break;
                    fog.level = l;
                    view = v;
                    yield return MeasureRow(fog, $"{v.name}, {(l == FogLevel.Heavy ? "heavy" : "light")}");
                }
            // The clouds and the light, from one place
            fog.level = FogLevel.Heavy;
            view = views[0];
            foreach (var t in new[] { dawn, day })
            {
                if (t == null || stop) continue;
                ws.SetTime(t);
                foreach (var c in sky)
                {
                    if (stop) break;
                    ws.TuneClouds(c.clouds);
                    yield return Wait(1f);   // the sky's bake, the clouds' maps
                    yield return MeasureRow(fog, $"{t.displayName}, {c.displayName}");
                }
            }

            fog.level = level; fog.strength = strength; fog.show = show; fog.edges = true;
            if (RainEffect.Instance != null) RainEffect.Instance.mode = rainMode;
            if (time != null) ws.SetTime(time);
            ws.SetSolarHour(snapshot.solarHour);
            ws.TuneClouds(snapshot.clouds);
            running = false;
            GameTime.Release(this);
            Note = failed ? "no GPU times from this system" : stop ? "stopped" : "done";
            Save();

            TimeOfDay Time(string name) => ws.database.times.FirstOrDefault(t => t != null && t.displayName == name);
        }

        IEnumerator Wait(float seconds)
        {
            float until = UnityEngine.Time.realtimeSinceStartup + seconds;
            while (!stop && UnityEngine.Time.realtimeSinceStartup < until) yield return null;
        }

        IEnumerator MeasureRow(FogEffect fog, string name)
        {
            step = name;
            float[] off = new float[Repeats], on = new float[Repeats], noEdges = new float[Repeats];
            // Turn about: a slow drift of the GPU (its clock, its heat) falls on all three alike
            for (int i = 0; i < Repeats; i++)
            {
                fog.show = false;
                yield return Gpu();
                off[i] = median;
                fog.show = true; fog.edges = true;
                yield return Gpu();
                on[i] = median;
                fog.edges = false;
                yield return Gpu();
                noEdges[i] = median;
                fog.edges = true;
                if (stop) yield break;
            }
            if (failed) { stop = true; yield break; }
            Rows.Add(new Row
            {
                name = name,
                without = off.Average(),
                fog = on.Average() - off.Average(),
                edges = on.Average() - noEdges.Average(),
                spread = Mathf.Abs((on[0] - off[0]) - (on[1] - off[1])),
            });
            done++;
        }

        /// <summary>The median GPU frame over Measure s, into median.</summary>
        IEnumerator Gpu()
        {
            yield return Wait(Settle);
            frames.Clear();
            float until = UnityEngine.Time.realtimeSinceStartup + Measure;
            while (!stop && UnityEngine.Time.realtimeSinceStartup < until)
            {
                if (FrameTimingManager.GetLatestTimings(1, timing) > 0 && timing[0].gpuFrameTime > 0) frames.Add((float)timing[0].gpuFrameTime);
                yield return null;
            }
            if (stop) yield break;
            if (frames.Count == 0) { failed = true; yield break; }
            frames.Sort();
            median = frames[frames.Count / 2];
        }

        static List<View> Views()
        {
            var list = new List<View>();
            var input = FindFirstObjectByType<PlayerShipInput>();
            if (input == null) return list;
            Transform ship = input.transform;
            Vector3 p = Flat(ship.position), fwd = Flat(ship.forward).normalized, right = Vector3.Cross(Vector3.up, fwd);
            void Add(string name, Vector3 at, Vector3 look) => list.Add(new View { name = name, at = at, look = look });
            Vector3 Up(float y) => Vector3.up * y;

            Add("own ship, behind", p - fwd * 90f + Up(35f), p + fwd * 100f + Up(10f));
            Add("own rigging, close", p + right * 30f + Up(18f), p + Up(18f));
            Add("from high above", p - fwd * 300f + Up(250f), p);
            Transform enemy = null;
            float best = float.MaxValue;
            foreach (var t in ShipTeam.All)
            {
                if (t == null || t.team == ShipTeam.PlayerTeam) continue;
                float d = (t.transform.position - ship.position).sqrMagnitude;
                if (d < best) { best = d; enemy = t.transform; }
            }
            if (enemy != null)
            {
                Vector3 e = Flat(enemy.position), way = (p - e).normalized;
                Add("enemy, 120 m", e + way * 120f + Up(20f), e + Up(15f));
                Add("enemy, 500 m", e + way * 500f + Up(25f), e + Up(15f));
                // Past the own ship, away from the enemy: the open sea
                Add("open sea", p + way * 60f + Up(20f), p + way * 1000f + Up(15f));
            }
            var map = IslandMap.Instance;
            if (map != null)
            {
                bool found = false;
                for (float r = 400f; r < 8000f && !found; r += 200f)
                    for (int i = 0; i < 32 && !found; i++)
                    {
                        float a = i * Mathf.PI / 16f;
                        Vector3 dir = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)), land = p + dir * r;
                        if (!map.GroundAt(land, out float ground) || ground < 8f) continue;
                        found = true;
                        Vector3 at = land - dir * 350f;
                        map.GroundAt(at, out float under);
                        Add("island, 350 m", at + Up(Mathf.Max(30f, under + 15f)), land + Up(10f));
                    }
            }
            return list;
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        static void Save()
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Format(ci, "fog cost, GPU ms | {0:yyyy-MM-dd HH:mm} | {1} | {2}x{3} | {4}", System.DateTime.Now,
                SystemInfo.graphicsDeviceName, Screen.width, Screen.height, Note));
            sb.AppendLine(string.Format(ci, "{0,-32}{1,10}{2,10}{3,10}{4,10}", "", "no fog", "fog", "of it edges", "spread"));
            foreach (var r in Rows)
                sb.AppendLine(string.Format(ci, "{0,-32}{1,10:F2}{2,10:F2}{3,10:F2}{4,10:F2}", r.name, r.without, r.fog, r.edges, r.spread));
            Debug.Log("[Fog] " + sb);
            try
            {
                string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "fog_cost.txt"), sb.ToString());
            }
            catch (System.Exception e) { Debug.LogWarning("[Fog] the table was not written: " + e.Message); }
        }

        void LateUpdate()
        {
            if (!running) return;
            var cam = Camera.main;
            if (cam == null) return;
            cam.transform.SetPositionAndRotation(view.at, Quaternion.LookRotation(view.look - view.at));
            cam.fieldOfView = 55f;
        }

        void OnGUI()
        {
            if (!running || Event.current.type != EventType.Repaint) return;
            style ??= new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperCenter };
            GUI.Label(new Rect(Screen.width * 0.5f - 400f, 20f, 800f, 30f), $"FOG COST  {done + 1} / {total}   {step}   ·   F11 stops", style);
        }
    }
}
