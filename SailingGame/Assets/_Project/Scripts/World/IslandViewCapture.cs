using System.Collections;
using System.Collections.Generic;
using System.IO;
using SailingGame.Core;
using SailingGame.Weather;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.World
{
    /// <summary>
    /// F12 in the game: the islands photographed from six fixed angles, like the reference photos (high aerial, low
    /// aerial, from a ship, from above, along the shore, over the forest), in a clear day, without the HUD, into
    /// Screenshots/islands/&lt;map seed&gt;. The weather and the time are put back after. For judging the islands' look
    /// (PLAN_MapGen step 6) without asking for screenshots.
    /// </summary>
    public class IslandViewCapture : MonoBehaviour
    {
        const int Width = 1920, Height = 1080;
        static IslandViewCapture instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (instance != null) return;
            var go = new GameObject("~IslandViewCapture") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            instance = go.AddComponent<IslandViewCapture>();
        }

        bool busy;
        string note;
        float noteUntil;

        void Start()
        {
            // The built game run with -captureIslands: starts the battle itself, takes the views and quits, so Claude
            // can look at the islands and the sea after a change without asking for screenshots
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureIslands") >= 0)
                StartCoroutine(Auto());
        }

        IEnumerator Auto()
        {
            // -postSat / -postCon <n>: the neutral grade's saturation and contrast; -postTonemap aces|neutral|none:
            // to compare looks on the same views
            var sky = FindFirstObjectByType<WeatherSky>();
            if (sky != null)
            {
                if (float.TryParse(Arg("-postSat", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sat)) sky.post.saturation = sat;
                if (float.TryParse(Arg("-postCon", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float con)) sky.post.contrast = con;
            }
            string tm = Arg("-postTonemap", "");
            if (tm != "")
                foreach (var v in FindObjectsByType<UnityEngine.Rendering.Volume>(FindObjectsSortMode.None))
                    if (v.sharedProfile != null && v.sharedProfile.TryGet(out UnityEngine.Rendering.Universal.Tonemapping t))
                        t.mode.value = tm == "neutral" ? UnityEngine.Rendering.Universal.TonemappingMode.Neutral
                                     : tm == "none" ? UnityEngine.Rendering.Universal.TonemappingMode.None
                                     : UnityEngine.Rendering.Universal.TonemappingMode.ACES;
            // -captureNoSea: the sea's surface hidden (to tell what on the shore is the sea's and what the land's)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureNoSea") >= 0)
                foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                    if (r.sharedMaterial != null && r.sharedMaterial.shader != null && r.sharedMaterial.shader.name.Contains("Ocean"))
                        r.enabled = false;
            IslandMap.PushSeabedCut();   // M19.26: no sea, so the floor is drawn whole
            // -slot / -slotFile (M11.9): the test slot's battle — its map, ships and weather — begins itself; wait for it
            while (UI.QuickStart.Busy) yield return null;
            // -captureSeed <n>: the same map every run, to compare before and after a change (a slot has its own)
            if (!UI.QuickStart.FromArgs && int.TryParse(Arg("-captureSeed", ""), out int mapSeed))
            {
                while (IslandMap.Instance == null) yield return null;
                IslandMap.Instance.SetNextSeed(mapSeed);
            }
            float give = Time.realtimeSinceStartup + 120f;
            UI.ShipSelectWindow window = null;
            while (Time.realtimeSinceStartup < give)
            {
                if (window == null)
                {
                    window = FindFirstObjectByType<UI.ShipSelectWindow>();
                    // -capturePlayer / -captureEnemy <part of the ship's title, e.g. Victory, Trinidad>: who sails (2026-12-10:
                    // the shadow and LOD work measured with each ship as the player's)
                    if (window != null)
                        for (int i = 0; i < window.ships.Length; i++)
                        {
                            string t = window.ships[i].title ?? "";
                            string pl = Arg("-capturePlayer", ""), en = Arg("-captureEnemy", "");
                            if (pl.Length > 0 && t.IndexOf(pl, System.StringComparison.OrdinalIgnoreCase) >= 0) window.playerIndex = i;
                            if (en.Length > 0 && t.IndexOf(en, System.StringComparison.OrdinalIgnoreCase) >= 0) window.enemyIndex = i;
                        }
                }
                if (window != null && window.StartNow()) break;
                yield return null;
            }
            // -captureStartup: what the player sees in the first seconds of the battle (what pops in late)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureStartup") >= 0)
            {
                string sdir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "startup"));
                Directory.CreateDirectory(sdir);
                float t0 = Time.realtimeSinceStartup;
                int frame0 = Time.frameCount;
                foreach (float at in new[] { 0f, 0.5f, 1f, 2f, 4f, 8f })
                {
                    while (Time.realtimeSinceStartup - t0 < at) yield return null;
                    yield return new WaitForEndOfFrame();
                    var shot = ScreenCapture.CaptureScreenshotAsTexture();
                    File.WriteAllBytes(Path.Combine(sdir, $"t{at:0.0}s_f{Time.frameCount - frame0}.png"), shot.EncodeToPNG());
                    Destroy(shot);
                }
                Debug.Log("[Capture] startup frames → " + sdir);
            }
            // the battle settles: the terrain is placed, the weather and the reflections are made
            while (AI.BattleManager.Loading) yield return null;
            float until = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < until) yield return null;
            // -captureVolley (2026-12-11, #72): broadsides fired under the perf monitor, then quit
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureVolley") >= 0)
            {
                var vw = WeatherSystem.Instance;
                if (OwnWeather && vw != null && vw.database != null && vw.Selection.state != null)
                {
                    var sel = vw.Selection;
                    sel.time = Find(vw.database.times, Arg("-captureTime", "Day")) ?? sel.time;
                    sel.state = Find(vw.database.states, Arg("-captureState", "Light")) ?? sel.state;
                    sel.cloudiness = Find(vw.database.cloudiness, Arg("-captureClouds", "Few")) ?? sel.cloudiness;
                    vw.Apply(sel, 12345);
                    vw.TuneClouds(vw.Snapshot.clouds);
                    float settle = Time.realtimeSinceStartup + 3f;
                    while (Time.realtimeSinceStartup < settle) yield return null;
                }
                yield return VolleyPerfCapture.Run();
                Application.Quit();
                yield break;
            }
            // -capturePerf (2026-12-10): the performance sweep (PerfSweep, Ctrl+F3) from the game's own camera, then quit —
            // what each part of the scene costs, measured without the user
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-capturePerf") >= 0)
            {
                var sweep = FindFirstObjectByType<SailingGame.Core.PerfSweep>();
                // the same weather every run (2026-12-10: a storm in one run and light clouds in the next made the GPU
                // numbers of two sweeps incomparable): -captureTime / -captureState / -captureClouds, default a clear day
                var w = WeatherSystem.Instance;
                if (OwnWeather && w != null && w.database != null && w.Selection.state != null)
                {
                    var sel = w.Selection;
                    sel.time = Find(w.database.times, Arg("-captureTime", "Day")) ?? sel.time;
                    sel.state = Find(w.database.states, Arg("-captureState", "Light")) ?? sel.state;
                    sel.cloudiness = Find(w.database.cloudiness, Arg("-captureClouds", "Few")) ?? sel.cloudiness;
                    sel.biome = Find(w.database.biomes, Arg("-captureBiome", "")) ?? sel.biome;   // e.g. Northern (frost, M14.8)
                    w.Apply(sel, 12345);
                    w.TuneClouds(w.Snapshot.clouds);
                    if (WeatherClouds.Instance != null) WeatherClouds.Instance.Settle();   // not over its 20 s blend
                    // -captureCover <0..1> / -captureStorms <per 80 km field> (issue #58): the clouds' own numbers over the
                    // weather's, e.g. few base clouds and cumulonimbus seen whole
                    if (WeatherClouds.Instance != null)
                    {
                        var l = WeatherClouds.Instance.look;
                        var inv = System.Globalization.CultureInfo.InvariantCulture;
                        if (float.TryParse(Arg("-captureCover", ""), System.Globalization.NumberStyles.Float, inv, out float cover)) l.coverage = cover;
                        if (float.TryParse(Arg("-captureStorms", ""), System.Globalization.NumberStyles.Float, inv, out float st)) l.storms = st;
                        if (float.TryParse(Arg("-captureStormSize", ""), System.Globalization.NumberStyles.Float, inv, out float ss)) l.stormSize = ss;
                        if (float.TryParse(Arg("-captureAnvils", ""), System.Globalization.NumberStyles.Float, inv, out float av)) l.anvils = av;
                        WeatherClouds.Instance.SetLook(l);
                        Debug.Log($"[Capture] clouds: coverage {l.coverage:F2}, cumulonimbus {l.storms:F1}, size {l.stormSize:F2}, anvils {l.anvils:F1}");
                    }
                    // -captureFall None|Weak|Heavy|Storm|Snow|Blizzard: what falls, as the dials would set it
                    if (System.Enum.TryParse(Arg("-captureFall", ""), out RainMode fall) && RainEffect.Instance != null)
                        RainEffect.Instance.mode = fall;
                    WetSurfaces.SoakNow();   // wet and frosted at once, not over the next half minute
                    // Issue #58 (Tools/cloudbench.ps1): -captureView <degrees from the sun's bearing> [-capturePitch <up>]
                    // holds the camera still at its place, looking so (0 — into the sun); -captureCloudSeed <n> — the
                    // same clouds over it in every run, whatever the map
                    var main = Camera.main;
                    if (main != null && float.TryParse(Arg("-captureView", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float view))
                    {
                        var shipCam = main.GetComponent<SailingGame.CameraControl.ShipCamera>();
                        if (shipCam != null) shipCam.enabled = false;
                        Vector3 toSun = sky != null && sky.sun != null ? -sky.sun.transform.forward : Vector3.forward;
                        float bearing = Mathf.Atan2(toSun.x, toSun.z) * Mathf.Rad2Deg;
                        float.TryParse(Arg("-capturePitch", "4"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float pitch);
                        var eye = main.transform.position;
                        eye.y = Mathf.Max(eye.y, 12f);
                        main.transform.SetPositionAndRotation(eye, Quaternion.Euler(-pitch, bearing + view, 0f));
                        Debug.Log($"[Capture] view {view:F0}° from the sun's bearing, pitch {pitch:F0}°, at {eye:F0}");
                        FindAnyObjectByType<SailingGame.Weather.WeatherClouds>()?.LogStorms(eye, bearing);
                    }
                    // -captureNoIslands (issue #58): no land and no flora drawn, so they add no noise to a sky measurement
                    if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureNoIslands") >= 0)
                    {
                        foreach (var t in Terrain.activeTerrains)
                        {
                            t.drawHeightmap = false;
                            t.drawTreesAndFoliage = false;
                            t.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        }
                        IslandFlora.SweepHidden = true;
                        Debug.Log("[Capture] islands hidden: no terrain, no flora");
                    }
                    if (main != null && WeatherClouds.Instance != null && int.TryParse(Arg("-captureCloudSeed", ""), out int cloudSeed))
                        WeatherClouds.Instance.Reseed(cloudSeed, main.transform.position);
                    float settle = Time.realtimeSinceStartup + 3f;
                    while (Time.realtimeSinceStartup < settle) yield return null;
                }
                // -captureCloudShots <dir> (issue #58): the clouds frozen, one shot per optimisation variant, no sweep
                string shots = Arg("-captureCloudShots", "");
                var wc = WeatherClouds.Instance;
                if (shots.Length > 0 && wc != null)
                {
                    Directory.CreateDirectory(shots);
                    wc.probeFreeze = true;
                    // the variants: before / after of the change under test, or (-captureHeatShots) the clouds and every
                    // heat map of the march (where it spends its time)
                    bool heatShots = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureHeatShots") >= 0;
                    var variants = new System.Collections.Generic.List<(string name, System.Action<WeatherClouds> set)>();
                    if (heatShots)
                        for (int hm = 0; hm < WeatherClouds.HeatNames.Length; hm++)
                        {
                            int mode = hm;
                            variants.Add(($"{hm}_{WeatherClouds.HeatNames[hm].Replace(' ', '_')}", x => x.heat = mode));
                        }
                    else if (Arg("-captureViews", "").Length > 0)
                    {
                        // -captureViews 0,90,180,270: one shot per way the camera looks, degrees from the sun's bearing
                        var cam = Camera.main;
                        Vector3 toSun = sky != null && sky.sun != null ? -sky.sun.transform.forward : Vector3.forward;
                        float bearing = Mathf.Atan2(toSun.x, toSun.z) * Mathf.Rad2Deg;
                        float pitch = cam != null ? -Mathf.DeltaAngle(0f, cam.transform.eulerAngles.x) : 4f;
                        foreach (var part in Arg("-captureViews", "").Split(','))
                            if (cam != null && float.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float vw))
                            {
                                // -captureCompare: each way twice — as before the optimisations (issue #58), and as now
                                if (Arg("-captureCompare", "x") != "x")
                                {
                                    variants.Add(($"view_{vw:F0}_a_before", x => { cam.transform.rotation = Quaternion.Euler(-pitch, bearing + vw, 0f); x.SetAsBefore(true); }));
                                    variants.Add(($"view_{vw:F0}_b_now", x => x.SetAsBefore(false)));
                                }
                                else
                                    variants.Add(($"view_{vw:F0}", x => cam.transform.rotation = Quaternion.Euler(-pitch, bearing + vw, 0f)));
                            }
                    }
                    else
                    {
                        variants.Add(("a_before", x => x.erosionDeepSkip = false));
                        variants.Add(("b_after", x => x.erosionDeepSkip = true));
                    }
                    foreach (var v in variants)
                    {
                        v.set(wc);
                        float t1 = Time.realtimeSinceStartup + 2f;   // the history settles on the variant
                        while (Time.realtimeSinceStartup < t1) yield return null;
                        yield return new WaitForEndOfFrame();
                        var shot = ScreenCapture.CaptureScreenshotAsTexture();
                        File.WriteAllBytes(Path.Combine(shots, v.name + ".png"), shot.EncodeToPNG());
                        Destroy(shot);
                    }
                    Debug.Log("[Capture] cloud shots → " + shots);
                    Application.Quit();
                    yield break;
                }
                if (sweep != null)
                {
                    sweep.Begin();
                    while (sweep.Running) yield return null;
                }
                Application.Quit();
                yield break;
            }
            yield return Run();
            Application.Quit();
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (!busy && kb != null && kb.f12Key.wasPressedThisFrame) StartCoroutine(Run());
        }

        void OnGUI()
        {
            if (Time.unscaledTime > noteUntil || string.IsNullOrEmpty(note)) return;
            GUI.Label(new Rect(20, Screen.height - 60, 900, 24), note);
        }

        IEnumerator Run()
        {
            var terrain = FindFirstObjectByType<Terrain>();
            var main = Camera.main;
            if (terrain == null || main == null) { Say("Фото островів: немає терену або камери"); yield break; }
            if (!FindIsland(terrain, out Vector3 centre, out float radius, out Vector3 shore, out Vector3 outward))
            { Say("Фото островів: на мапі немає суші"); yield break; }
            busy = true;
            GameTime.Hold(this);

            // a clear day; the weather is put back after
            var weather = WeatherSystem.Instance;
            WeatherSelection was = default; int wasSeed = 0; bool changed = false;
            if (OwnWeather && weather != null && weather.database != null && weather.Selection.state != null)
            {
                was = weather.Selection; wasSeed = weather.Seed;
                var sel = was;
                // -captureTime / -captureState / -captureClouds <asset name> pick another weather for the views
                sel.time = Find(weather.database.times, Arg("-captureTime", "Day")) ?? sel.time;
                sel.state = Find(weather.database.states, Arg("-captureState", "Light")) ?? sel.state;
                sel.cloudiness = Find(weather.database.cloudiness, Arg("-captureClouds", "Few")) ?? sel.cloudiness;
                // -captureWeatherSeed: the same sun hour, waves and clouds in every run, for A/B pairs (2026-12-10)
                weather.Apply(sel, int.TryParse(Arg("-captureWeatherSeed", ""), out int ws) ? ws : wasSeed);
                // the clouds at once, not over their 20 s blend from the saved weather (2026-12-10: a storm fading out
                // through the views spoiled the frame-to-frame comparisons of -captureSpin)
                weather.TuneClouds(weather.Snapshot.clouds);
                changed = true;
            }
            // -captureRain Weak|Heavy|Storm (2026-12-11): rain for the views (it needs clouds: -captureClouds Overcast),
            // the ships soaked at once (M14.7, M17.9)
            if (System.Enum.TryParse(Arg("-captureRain", ""), true, out SailingGame.Weather.RainMode rainMode) && SailingGame.Weather.RainEffect.Instance != null)
            {
                SailingGame.Weather.RainEffect.Instance.mode = rainMode;
                SailingGame.Weather.WetSurfaces.SoakNow();
                Debug.Log("[Capture] rain " + rainMode);
            }

            string seed = IslandMap.Instance != null && IslandMap.Instance.Map != null ? IslandMap.Instance.Map.seed.ToString() : "map";
            string root = Application.isEditor ? Path.Combine(Application.dataPath, "..", "..", "Screenshots", "islands")
                                               : Path.Combine(Application.dataPath, "..", "Screenshots", "islands");
            string tag = Arg("-captureTag", "");   // a sub-folder per variant
            string dir = Path.GetFullPath(Path.Combine(root, seed, tag));
            Directory.CreateDirectory(dir);
            // -captureProfile: the ground's height from the island's centre out to the open sea, 8 ways, every 8 m
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureProfile") >= 0)
                for (int a = 0; a < 8; a++)
                {
                    var dirA = Quaternion.Euler(0f, a * 45f, 0f) * Vector3.forward;
                    var sb = new System.Text.StringBuilder($"[Capture] profile {a * 45}°:");
                    for (float r = 0f; r <= radius + 400f; r += 8f)
                    {
                        var p = centre + dirA * r;
                        sb.Append(' ').Append((terrain.SampleHeight(p) + terrain.transform.position.y).ToString("F1"));
                    }
                    Debug.Log(sb.ToString());
                }

            var go = new GameObject("~IslandCaptureCam") { hideFlags = HideFlags.DontSave };
            var cam = go.AddComponent<Camera>();
            cam.CopyFrom(main);
            var src = main.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            var dst = go.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            if (src != null)
            {
                dst.renderPostProcessing = src.renderPostProcessing;
                dst.antialiasing = src.antialiasing;
                dst.antialiasingQuality = src.antialiasingQuality;
                dst.renderShadows = src.renderShadows;
            }
            cam.fieldOfView = 50f;
            cam.farClipPlane = Mathf.Max(main.farClipPlane, 12000f);
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            cam.targetTexture = rt;
            cam.depth = main.depth - 1;
            IslandFlora.ViewOverride = cam;
            // the clouds are drawn for Camera.main only: the capture camera is the main one while it works
            string mainTag = main.tag;
            main.tag = "Untagged";
            go.tag = "MainCamera";

            Vector3 side = Vector3.Cross(Vector3.up, outward);
            float Ground(Vector3 p) => Mathf.Max(0f, terrain.SampleHeight(p) + terrain.transform.position.y);
            Vector3 At(Vector3 p, float above) { p.y = Ground(p) + above; return p; }
            Vector3 inland = centre - outward * radius * 0.25f;
            var sunLight = RenderSettings.sun;
            Vector3 sunward = sunLight != null ? Vector3.ProjectOnPlane(-sunLight.transform.forward, Vector3.up) : outward;
            sunward = sunward.sqrMagnitude > 1e-4f ? sunward.normalized : outward;
            // a point of the sea 600 m ahead along a direction: the view looks ~2.4° down, the horizon in the upper part
            static Vector3 SeaAhead(Vector3 from, Vector3 dir) { var p = from + dir * 600f; p.y = 0f; return p; }
            var views = new List<(string, Vector3, Vector3)>
            {
                ("1_aerial_high", centre + outward * radius * 2.2f + Vector3.up * radius * 0.9f, centre),
                ("2_aerial_low", centre - outward * radius * 1.8f + side * radius * 0.8f + Vector3.up * radius * 0.35f, centre),
                ("3_from_ship", shore + outward * 900f + side * 300f + Vector3.up * 9f, At(shore, 30f)),
                ("4_from_above", centre + Vector3.up * radius * 2.6f - outward * radius * 0.6f, centre),
                ("5_shore_close", shore + outward * 250f + side * 250f + Vector3.up * 120f, shore - side * 250f),
                ("6_over_forest", At(inland, 70f) + outward * 120f, At(inland - outward * 400f, 0f)),
                // from a ship's deck, the island in the mirror of the sea close by (2026-12-09)
                ("7_shore_from_deck", shore + outward * 450f + Vector3.up * 12f, At(shore, 8f)),
                // the beach from a boat 90 m out: the sand's colour, the surf, the sea floor by the shore
                ("10_beach_close", shore + outward * 90f + side * 30f + Vector3.up * 7f, At(shore - outward * 20f, 1f)),
                // over the open sea away from the island, toward the sun and away from it (the far sea's brightness)
                ("8_open_sea_sunward", shore + outward * 1500f + Vector3.up * 25f, SeaAhead(shore + outward * 1500f, sunward)),
                ("9_open_sea_downsun", shore + outward * 1500f + Vector3.up * 25f, SeaAhead(shore + outward * 1500f, -sunward)),
            };
            // M19.24 (PLAN_TerrainAAA 10.5, 9.3, 10.2, 9.5): a coral standing out of the water seen from a boat, a spire on
            // a crest, and the forest floor from a man's height (the new trees, glades, grass tufts, the crowns' shade)
            var flora = FindFirstObjectByType<IslandFlora>();
            if (flora != null && flora.Current != null)
            {
                var fd = flora.Current;
                Vector3 off = flora.MapOffset;
                Vector4 best = Vector4.zero; float bestD = float.MaxValue;
                foreach (var o in fd.reefObstacles)
                {
                    if (o.w < 0.05f) continue;
                    float dd = (new Vector3(o.x + off.x, 0f, o.y + off.z) - centre).sqrMagnitude;
                    if (dd < bestD) { bestD = dd; best = o; }
                }
                if (bestD < float.MaxValue)
                {
                    Vector3 c = new Vector3(best.x + off.x, 0f, best.y + off.z);
                    Vector3 away = Vector3.ProjectOnPlane(c - centre, Vector3.up).normalized;
                    if (away.sqrMagnitude < 0.5f) away = outward;
                    views.Add(("11_reef_from_boat", c + away * 35f + Vector3.Cross(Vector3.up, away) * 12f + Vector3.up * 3f, c + Vector3.up * 0.3f));
                    views.Add(("12_reef_above", c + away * 25f + Vector3.up * 22f, c));
                }
                Vector3 spire = Vector3.zero; float spireH = 0f;
                foreach (var it in fd.items)
                    if (it.proto >= IslandFlora.CliffBase && it.proto < IslandFlora.GroundBase && it.y > 35f && it.scale > spireH
                        && (new Vector3(it.x + off.x, 0f, it.z + off.z) - centre).sqrMagnitude < radius * radius * 1.5f)
                    { spireH = it.scale; spire = new Vector3(it.x + off.x, it.y, it.z + off.z); }
                if (spireH > 0f)
                {
                    Vector3 to = Vector3.ProjectOnPlane(spire - centre, Vector3.up).normalized;
                    if (to.sqrMagnitude < 0.5f) to = outward;
                    views.Add(("13_ridge_spire", spire + to * 120f + Vector3.up * 40f, spire + Vector3.up * spireH * 0.4f));
                }
                Vector3 floor = Vector3.zero; bool found = false;
                for (float f = 0.15f; f < 0.8f && !found; f += 0.05f)
                    for (int a = 0; a < 8 && !found; a++)
                    {
                        float ang = a * Mathf.PI / 4f;
                        Vector3 p = centre + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * radius * f;
                        var map = IslandMap.Instance;
                        if (map != null && map.SurfaceAt(p, out float gy, out Vector3 gn, out var gb) && gy > 5f && gn.y > 0.9f
                            && (gb == SailingGame.MapGen.Biome.Forest || gb == SailingGame.MapGen.Biome.Grass))
                        { floor = new Vector3(p.x, gy, p.z); found = true; }
                    }
                if (found)
                {
                    views.Add(("14_forest_floor", floor + Vector3.up * 2.2f, floor + outward * 60f + Vector3.up * 3f));
                    views.Add(("15_forest_edge_above", floor + Vector3.up * 45f - outward * 70f, floor + outward * 40f));
                }
            }
            // -captureHdr 32|64: the camera's HDR colour buffer for an A/B (banding in the sky and the dark water)
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset hdrAsset)
            {
                string hdrBits = Arg("-captureHdr", "");
                if (hdrBits == "32") hdrAsset.hdrColorBufferPrecision = UnityEngine.Rendering.Universal.HDRColorBufferPrecision._32Bits;
                else if (hdrBits == "64") hdrAsset.hdrColorBufferPrecision = UnityEngine.Rendering.Universal.HDRColorBufferPrecision._64Bits;
            }
            // -captureSoftShadows Low|Medium|High: the sun's soft-shadow quality for an A/B (PLAN_Perf step 3)
            if (System.Enum.TryParse(Arg("-captureSoftShadows", ""), out UnityEngine.Rendering.Universal.SoftShadowQuality ssq) && sunLight != null)
            {
                var ad = sunLight.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalLightData>();
                if (ad != null) ad.softShadowQuality = ssq;
            }
            // -captureShip (2026-12-10): the player's ship close up instead of the islands — her shadows on her own decks
            // and hull (shadow LODs, PLAN_Perf step 2), from the sun's side, against it and from above
            var player = FindFirstObjectByType<SailingGame.Ship.PlayerShipInput>();
            if (player != null && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureShip") >= 0)
            {
                var st = player.transform;
                Vector3 c = st.position + Vector3.up * 6f, fwd = Vector3.ProjectOnPlane(st.forward, Vector3.up).normalized;
                Vector3 sun = sunward, across = Vector3.Cross(Vector3.up, sun);
                views = new List<(string, Vector3, Vector3)>
                {
                    ("s1_sunside_near", c + sun * 35f + across * 15f + Vector3.up * 10f, c),
                    ("s2_downsun_near", c - sun * 35f + across * 10f + Vector3.up * 12f, c),
                    ("s3_deck_above", c + fwd * 12f + Vector3.up * 30f - sun * 8f, c - fwd * 6f),
                    ("s4_quarter_mid", c - fwd * 60f + across * 40f + Vector3.up * 25f, c),
                    ("s5_far", c + sun * 160f + across * 120f + Vector3.up * 40f, c),
                    // (2026-12-11, #73, #78) her side from 150 / 300 / 600 m (LOD1, LOD1, LOD2) and her keel at the waterline
                    ("s6_side_150", c + across * 150f + Vector3.up * 8f, c),
                    ("s7_side_300", c + across * 300f + Vector3.up * 12f, c),
                    ("s8_side_600", c - across * 600f + Vector3.up * 20f, c),
                    ("s9_keel_low", c + across * 28f - fwd * 10f - Vector3.up * 3f, c - Vector3.up * 5f),
                };
            }
            // -captureNoInstancing: the terrain drawn the classic way (diagnostics of its normals)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureNoInstancing") >= 0) terrain.drawInstanced = false;
            // -captureNoLand: the terrain hidden (to tell what draws over the land)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureNoLand") >= 0) terrain.drawHeightmap = false;
            // -captureFlatLand: the terrain layers without their normal maps (diagnostics)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureFlatLand") >= 0)
            {
                var ls = terrain.terrainData.terrainLayers;
                for (int i = 0; i < ls.Length; i++) { var c = Instantiate(ls[i]); c.normalMapTexture = null; ls[i] = c; }
                terrain.terrainData.terrainLayers = ls;
            }
            int n = 0;
            foreach (var (name, eye0, at) in views)
            {
                // never inside the land (2026-12-09: with the taller mountains of v11 a view 900 m out from the shore
                // could stand inside another island and show the terrain from below)
                var eye = eye0;
                eye.y = Mathf.Max(eye.y, Ground(eye) + 6f);
                go.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(at - eye, Vector3.up));
                // a few frames: the flora gathers for the new view, the sky and the exposure settle
                // (the clouds build up their picture over many frames)
                for (int f = 0; f < 40; f++) yield return null;
                yield return new WaitForEndOfFrame();
                RenderTexture.active = rt;
                var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                File.WriteAllBytes(Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
                // -captureOceanAB (M8.5): the same frame again with nothing of the sea skipped, as <name>_noskip.png
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureOceanAB") >= 0)
                {
                    Shader.SetGlobalFloat("_OceanNoSkip", 1f);
                    for (int f = 0; f < 3; f++) yield return null;
                    yield return new WaitForEndOfFrame();
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(dir, name + "_noskip.png"), tex.EncodeToPNG());
                    Shader.SetGlobalFloat("_OceanNoSkip", 0f);
                }
                // -captureSeabedAB (M19.26): the same frame again with the whole sea floor drawn, as <name>_nocut.png —
                // the two must not differ (the game stands still; only the clouds' own noise does)
                Vector4 seabedCut = Shader.GetGlobalVector("_SeabedCut");
                if (seabedCut.x > 0f && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureSeabedAB") >= 0)
                {
                    Shader.SetGlobalVector("_SeabedCut", new Vector4(seabedCut.x, seabedCut.y, 0f, 0f));
                    for (int f = 0; f < 3; f++) yield return null;
                    yield return new WaitForEndOfFrame();
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(dir, name + "_nocut.png"), tex.EncodeToPNG());
                    Shader.SetGlobalVector("_SeabedCut", seabedCut);
                }
                // -captureLodAB (2026-12-11, #73): the same frame again with every ship drawn at LOD0, as <name>_lod0.png
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureLodAB") >= 0)
                {
                    var groups = FindObjectsByType<LODGroup>(FindObjectsSortMode.None);
                    foreach (var g in groups) g.ForceLOD(0);
                    for (int f = 0; f < 3; f++) yield return null;
                    yield return new WaitForEndOfFrame();
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(dir, name + "_lod0.png"), tex.EncodeToPNG());
                    foreach (var g in groups) g.ForceLOD(-1);
                }
                Destroy(tex);
                n++;
            }

            // -captureSpin (2026-12-10, the user: "at sunset, looking at the sun over the open sea, a turn of 10° or more and
            // everything flickers — as if the sun's rays went for a split second"): over the open sea toward the sun, the
            // camera turns 12° at a time; after each turn frames 0–5 are saved and frame 30 (settled). Whatever differs
            // between a turn's first frames and its settled one is what blinks
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureSpin") >= 0)
            {
                string sd = Path.Combine(dir, "spin");
                Directory.CreateDirectory(sd);
                // from the game camera's own place (behind the player's ship: its long shadow at a low sun is in view)
                var eye = main.transform.position;
                var look = Quaternion.LookRotation(SeaAhead(eye, sunward) + Vector3.up * 40f - eye, Vector3.up);
                go.transform.SetPositionAndRotation(eye, look);
                for (int f = 0; f < 60; f++) yield return null;
                // then a steady turn, 1° a frame for 90 frames (a mouse drag), every frame saved
                for (int f = 0; f < 90; f++)
                {
                    go.transform.rotation = Quaternion.AngleAxis(f - 45f, Vector3.up) * look;
                    yield return new WaitForEndOfFrame();
                    RenderTexture.active = rt;
                    var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(sd, $"c{f:00}.png"), tex.EncodeToPNG());
                    Destroy(tex);
                    yield return null;
                }
                for (int turn = 0; turn < 4; turn++)
                {
                    go.transform.rotation = Quaternion.AngleAxis(turn % 2 == 0 ? 12f : 0f, Vector3.up) * look;
                    for (int f = 0; f <= 30; f++)
                    {
                        yield return new WaitForEndOfFrame();
                        if (f <= 5 || f == 30)
                        {
                            RenderTexture.active = rt;
                            var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                            tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                            tex.Apply();
                            RenderTexture.active = null;
                            File.WriteAllBytes(Path.Combine(sd, $"t{turn}_f{f:00}.png"), tex.EncodeToPNG());
                            Destroy(tex);
                        }
                        yield return null;
                    }
                }
            }

            IslandFlora.ViewOverride = null;
            go.tag = "Untagged";
            main.tag = mainTag;
            cam.targetTexture = null;
            Destroy(go);
            rt.Release();
            Destroy(rt);
            if (changed) weather.Apply(was, wasSeed);
            GameTime.Release(this);
            busy = false;
            Debug.Log($"[Capture] islands: {n} views written to {dir} (island centre {centre:F0}, radius {radius:F0} m)");
            Say($"Фото островів: {n} знімків → {dir}");
        }

        /// <summary>
        /// The captures' own weather (a clear day unless -captureTime / -captureState / -captureClouds / -captureBiome /
        /// -captureFall / -captureWeatherSeed say otherwise) — but a test slot (-slot, -slotFile; M11.9) keeps its own
        /// unless one of them is given.
        /// </summary>
        static bool OwnWeather
        {
            get
            {
                if (!UI.QuickStart.FromArgs) return true;
                foreach (var n in new[] { "-captureTime", "-captureState", "-captureClouds", "-captureBiome", "-captureFall", "-captureWeatherSeed" })
                    if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), n) >= 0) return true;
                return false;
            }
        }

        static string Arg(string name, string fallback)
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        void Say(string s) { note = s; noteUntil = Time.unscaledTime + 6f; Debug.Log("[Capture] " + s); }

        static T Find<T>(T[] list, string name) where T : Object
        {
            if (list == null) return null;
            foreach (var o in list) if (o != null && o.name == name) return o;
            return null;
        }

        /// <summary>
        /// The biggest land on the terrain (its land cells nearest to the heaviest one), its centre and radius, and a
        /// shore point: from the centre along the longest open way out (where the island ends nearest).
        /// </summary>
        static bool FindIsland(Terrain t, out Vector3 centre, out float radius, out Vector3 shore, out Vector3 outward)
        {
            const int N = 160;
            var pos = t.transform.position;
            var size = t.terrainData.size;
            float step = size.x / N;
            var land = new bool[N * N];
            int count = 0;
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    var p = new Vector3(pos.x + (i + 0.5f) * step, 0f, pos.z + (j + 0.5f) * size.z / N);
                    if (t.SampleHeight(p) + pos.y > 1f) { land[j * N + i] = true; count++; }
                }
            centre = shore = outward = Vector3.zero; radius = 0f;
            if (count == 0) return false;

            // largest connected piece
            var label = new int[N * N];
            int best = 0, bestSize = 0, next = 0;
            var sizes = new List<int> { 0 };
            var stack = new Stack<int>();
            for (int k = 0; k < N * N; k++)
            {
                if (!land[k] || label[k] != 0) continue;
                next++; int sz = 0;
                stack.Push(k); label[k] = next;
                while (stack.Count > 0)
                {
                    int c = stack.Pop(); sz++;
                    int ci = c % N, cj = c / N;
                    for (int d = 0; d < 4; d++)
                    {
                        int ni = ci + (d == 0 ? 1 : d == 1 ? -1 : 0), nj = cj + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (ni < 0 || nj < 0 || ni >= N || nj >= N) continue;
                        int nk = nj * N + ni;
                        if (land[nk] && label[nk] == 0) { label[nk] = next; stack.Push(nk); }
                    }
                }
                sizes.Add(sz);
                if (sz > bestSize) { bestSize = sz; best = next; }
            }
            // -captureIslandRank <n>: the n-th largest island instead (0 = the largest; 2026-12-10, a small sandy islet)
            if (int.TryParse(Arg("-captureIslandRank", ""), out int rank) && rank > 0)
            {
                var order = new List<int>();
                for (int l = 1; l <= next; l++) if (sizes[l] >= 4) order.Add(l);
                order.Sort((a, b) => sizes[b].CompareTo(sizes[a]));
                if (order.Count > 0) { best = order[Mathf.Min(rank, order.Count - 1)]; bestSize = sizes[best]; }
            }
            double sx = 0, sz2 = 0;
            for (int k = 0; k < N * N; k++)
                if (label[k] == best) { sx += k % N; sz2 += k / N; }
            float cx = (float)(sx / bestSize), cz = (float)(sz2 / bestSize);
            centre = new Vector3(pos.x + (cx + 0.5f) * step, 0f, pos.z + (cz + 0.5f) * size.z / N);
            radius = Mathf.Max(400f, Mathf.Sqrt(bestSize / Mathf.PI) * step);
            centre.y = Mathf.Max(0f, t.SampleHeight(centre) + pos.y) * 0.5f;

            // the shore: the direction where the land ends soonest (a facing coast), walked out from the centre
            float bestD = float.MaxValue;
            for (int a = 0; a < 16; a++)
            {
                float ang = a * Mathf.PI * 2f / 16f;
                var dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                for (float d = 50f; d < radius * 3f; d += 25f)
                {
                    var p = new Vector3(centre.x, 0f, centre.z) + dir * d;
                    if (t.SampleHeight(p) + pos.y > 0.5f) continue;
                    if (d < bestD) { bestD = d; outward = dir; shore = p; }
                    break;
                }
            }
            if (bestD == float.MaxValue) { outward = Vector3.forward; shore = centre + outward * radius; }
            shore.y = 0f;
            return true;
        }
    }
}
