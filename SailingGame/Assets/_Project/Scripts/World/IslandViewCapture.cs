using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.Ship;
using SailingGame.UI;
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
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureIslands") >= 0 || OceanBench || DeckAim)
                StartCoroutine(Auto());
            // the deck-aim capture never stays open: it quits after its shots, or after 4 minutes (10 for all the ships)
            // whatever happened
            if (DeckAim) StartCoroutine(QuitAfter(Arg("-capturePlayer", "") == "" ? 600f : 240f));
        }

        static IEnumerator QuitAfter(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
            Debug.Log($"[Capture] gave up after {seconds:F0} s: quitting");
            Application.Quit();
        }

        static void ApplyCaptureLook()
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
        }

        IEnumerator Auto()
        {
            while (WorldSceneLoader.Pending) yield return null;
            // -voyageSeed <n>: the career's far islands measured, then quit
            if (int.TryParse(Arg("-voyageSeed", ""), out int voyage))
            {
                yield return VoyageBench(voyage);
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-voyagePlay") >= 0) yield break;   // to be played, not measured
                Application.Quit();
                yield break;
            }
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
            while (!UI.QuickStart.FromArgs && Time.realtimeSinceStartup < give)
            {
                if (UI.BattleSession.Loading) { yield return null; continue; }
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
            ApplyCaptureLook();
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
            // -captureDeckAim (2026-12-13, #136): the view aiming from the deck, over each side, with and without the
            // enemy picked (no mast trunk in the frame, the rig not over it), then quit. The ship: -capturePlayer
            if (DeckAim)
            {
                yield return DeckAimShots();
                // without -capturePlayer: every playable ship in turn, each in a new battle begun as the game menu's
                // "new battle" begins it (the ship choice, this ship the player's), all in this one launch
                if (window != null && Arg("-capturePlayer", "") == "")
                {
                    int first = window.playerIndex;
                    for (int i = 0; i < window.ships.Length; i++)
                    {
                        if (i == first || window.ships[i] == null || window.ships[i].player == null) continue;
                        window.OpenChoice();
                        window.playerIndex = i;
                        float wait = Time.realtimeSinceStartup + 60f;
                        while (!UI.BattleSession.Loading && !window.StartNow() && Time.realtimeSinceStartup < wait)
                            yield return null;
                        while (UI.BattleSession.Loading) yield return null;
                        window = FindFirstObjectByType<UI.ShipSelectWindow>();
                        if (window == null) break;
                        yield return null;
                        while (AI.BattleManager.Loading) yield return null;
                        ApplyCaptureLook();
                        float settled = Time.realtimeSinceStartup + 4f;
                        while (Time.realtimeSinceStartup < settled) yield return null;
                        yield return DeckAimShots();
                    }
                }
                Application.Quit();
                yield break;
            }
            // -capturePadAim (#155): the pad's aim driven by a virtual gamepad, shot, then quit
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-capturePadAim") >= 0)
            {
                yield return PadAimCapture.Run();
                Application.Quit();
                yield break;
            }
            // -captureEnemyPanel (#193): the panel under the picked enemy, near and far and at its sizes, shot, then quit
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureEnemyPanel") >= 0)
            {
                yield return EnemyPanelCapture.Run();
                Application.Quit();
                yield break;
            }
            // -captureHull (#187): the hull in parts — the status panel in the game's own view; then quit, or with
            // -captureShip go on to her close views with her parts battered
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureHull") >= 0)
            {
                yield return HullCapture.Run();
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureShip") < 0)
                {
                    Application.Quit();
                    yield break;
                }
            }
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
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-capturePerf") >= 0 || OceanBench)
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
                    // -captureFall None|Weak|Heavy|Storm|Snow|Blizzard: what falls, as the dials would set it
                    if (System.Enum.TryParse(Arg("-captureFall", ""), out RainMode fall) && RainEffect.Instance != null)
                        RainEffect.Instance.mode = fall;
                    // #295: the battle's random fog (BattleManager, from its precipitation) stayed over the views and its
                    // grade with it — two runs of the same build differed. -captureFog None|Light|Heavy, default none
                    if (FogEffect.Instance != null)
                        FogEffect.Instance.level = System.Enum.TryParse(Arg("-captureFog", "None"), out FogLevel fogLevel) ? fogLevel : FogLevel.None;
                    WetSurfaces.SoakNow();   // wet and frosted at once, not over the next half minute
                    float settle = Time.realtimeSinceStartup + 3f;
                    while (Time.realtimeSinceStartup < settle) yield return null;
                }
                // #118 (kept with the bench, PerfSweep): -captureOcean — the sea alone from fixed views (PerfSweep.OceanBench)
                // #250: -markers — a development build's profiler markers on the main thread (MarkerBreakdown), no sweep
                // (with -sweepLive it is taken inside the live battle: PerfSweep.FleetLive)
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-markers") >= 0
                    && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-sweepLive") < 0)
                    yield return SailingGame.Core.MarkerBreakdown.Run(8f);
                else if (sweep != null && Arg("-sailBench", "") is "side" or "close" or "both")
                {
                    string sailView = Arg("-sailBench", "");
                    bool live = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-sailBenchLive") >= 0;
                    if (sailView != "close") yield return sweep.SailBench(false, live, "");
                    if (sailView != "side") yield return sweep.SailBench(true, live, Arg("-sailBenchShot", ""));
                }
                else if (sweep != null && OceanBench) yield return sweep.OceanBench();
                // #243: -crewAt 40,165,260 - the men on the decks from fixed distances (PerfSweep.CrewBench)
                else if (sweep != null && Arg("-crewAt", "") != "") yield return sweep.CrewBench();
                // #265: -sailScript - the sails' events (set, furl, holes, masts down and up) from fixed seeds (PerfSweep.SailScript)
                else if (sweep != null && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-sailScript") >= 0)
                    yield return sweep.SailScript();
                // #294: -mirrorBench - the sea's mirrors on one standing frame after the player's broadsides (PerfSweep.MirrorBench)
                else if (sweep != null && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-mirrorBench") >= 0)
                    yield return sweep.MirrorBench();
                // #250: -sweepLive [seconds] - the fleets' battle measured going on, not paused (PerfSweep.FleetLive)
                else if (sweep != null && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-sweepLive") >= 0)
                    yield return Arg("-sweepLive", "") == "end" ? sweep.FleetLive(1800f, true) : sweep.FleetLive(float.TryParse(Arg("-sweepLive", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float liveFor) ? Mathf.Clamp(liveFor, 20f, 600f) : 150f);
                // #250: -sweepFleetView - the sweep with the fleets in the view (PerfSweep.FleetBench)
                else if (sweep != null && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-sweepFleetView") >= 0)
                    yield return sweep.FleetBench();
                // #336: -terrainBench - the land alone, in flight from 2 km off to over it and part by part (PerfSweep.Terrain.cs)
                else if (sweep != null && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-terrainBench") >= 0)
                {
                    var land = IslandMap.Instance != null ? IslandMap.Instance.Land : null;
                    if (land != null && FindIsland(land, out Vector3 centre, out _, out Vector3 shore, out _))
                        yield return sweep.TerrainBench(land, shore, centre, Arg("-captureTag", "terrain"));
                }
                // #403: -iceBench - the north's ice part by part (-sweepOnly ice) from three views: a deck over the most icebergs,
                // high over the large floes, a mast's height at the nearest giant
                else if (sweep != null && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-iceBench") >= 0)
                {
                    var ice = IceField.Instance;
                    var ship = FindFirstObjectByType<SailingGame.Ship.PlayerShipInput>();
                    if (ice == null || !ice.On || ship == null) { Debug.LogError("[Capture] no ice on this map"); Application.Quit(); yield break; }
                    Vector3 at = ship.transform.position;
                    string shots = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "ice", Arg("-captureTag", "bench")));
                    Directory.CreateDirectory(shots);
                    yield return sweep.ViewBench(IceViews(ice, new Vector2(at.x, at.z)), shots);
                }
                // #371: -sweepRock (with -sweepOnly with) - the islands with the new rock and without it, from a wall to all of them
                else if (sweep != null && RockSkin.Bench)
                {
                    var map = IslandMap.Instance;
                    for (float waitTo = Time.realtimeSinceStartup + 300f; !map.RockReady && Time.realtimeSinceStartup < waitTo;) yield return null;
                    if (!map.RockReady) { Debug.LogError("[Capture] the rock is not ready"); Application.Quit(); yield break; }
                    var views = new List<(string, SailingGame.CameraControl.CameraPose)>();
                    foreach (var (tag, from, to) in new[]
                    {
                        ("near", new Vector3(-2930f, 45f, -300f), new Vector3(-2990f, 80f, 0f)),
                        ("deck", new Vector3(-2400f, 12f, -1300f), new Vector3(-2960f, 80f, 0f)),
                        ("island", new Vector3(-3900f, 250f, -900f), new Vector3(-3300f, 100f, 300f)),
                        ("all", new Vector3(-500f, 250f, 500f), new Vector3(-1500f, 60f, 4000f)),
                    })
                        views.Add((tag, new SailingGame.CameraControl.CameraPose(from + map.Offset, Quaternion.LookRotation(to - from, Vector3.up), 60f)));
                    string shots = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "rock", Arg("-captureTag", "bench")));
                    Directory.CreateDirectory(shots);
                    RockSkin.Hidden = true;
                    QualitySettings.vSyncCount = 0;   // at the limit of frames the GPU slows its clock
                    Application.targetFrameRate = -1;
                    yield return sweep.ViewBench(views, "");
                    var eye = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
                    foreach (var (tag, pose) in views)
                    {
                        eye.Director = _ => pose;
                        for (int k = 0; k < 2; k++)
                        {
                            RockSkin.Hidden = k == 1;
                            for (float waitTo = Time.realtimeSinceStartup + (k == 0 ? 2f : 0.5f); Time.realtimeSinceStartup < waitTo;) yield return null;
                            ScreenCapture.CaptureScreenshot(Path.Combine(shots, $"{tag}_{k}.png"));
                            for (int f = 0; f < 3; f++) yield return null;
                        }
                    }
                }
                // #137: -sweepIsland 100,700,a400 - the sweep from fixed views of the largest island, a frame of each saved
                // (PerfSweep.ViewBench). A number: from a deck (8 m up) so many metres off the shore; aN: from the air,
                // N m off the shore and 0.6 N up
                else if (sweep != null && Arg("-sweepIsland", "") != "")
                {
                    var land = IslandMap.Instance != null ? IslandMap.Instance.Land : null;
                    if (land != null && FindIsland(land, out Vector3 centre, out float radius, out Vector3 shore, out Vector3 outward))
                    {
                        var views = new List<(string, SailingGame.CameraControl.CameraPose)>();
                        foreach (var text in Arg("-sweepIsland", "").Split(','))
                        {
                            bool air = text.StartsWith("a");
                            if (!float.TryParse(air ? text.Substring(1) : text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float far)) continue;
                            Vector3 at = shore + outward * far;
                            float ground = Mathf.Max(0f, land.At(at));
                            at.y = ground + (air ? far * 0.6f : 8f);
                            Vector3 look = new Vector3(centre.x, air ? centre.y : Mathf.Max(centre.y, 15f), centre.z);
                            views.Add((air ? $"air{far:F0}m" : $"deck{far:F0}m", new SailingGame.CameraControl.CameraPose(at, Quaternion.LookRotation(look - at, Vector3.up), 60f)));
                        }
                        string seedName = IslandMap.Instance != null && IslandMap.Instance.Map != null ? IslandMap.Instance.Map.seed.ToString() : "map";
                        string shots = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "islands", seedName, Arg("-captureTag", "bench")));
                        Directory.CreateDirectory(shots);
                        yield return sweep.ViewBench(views, shots);
                        // #333: -islandFlight - from 1500 m to the shore, the frame by distance (PerfSweep.IslandFlight)
                        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-islandFlight") >= 0)
                            yield return sweep.IslandFlight(off =>
                            {
                                Vector3 at = shore + outward * off;
                                at.y = Mathf.Max(0f, land.At(at)) + 8f;
                                return new SailingGame.CameraControl.CameraPose(at, Quaternion.LookRotation(new Vector3(centre.x, Mathf.Max(centre.y, 15f), centre.z) - at, Vector3.up), 60f);
                            }, shots);
                    }
                }
                else if (sweep != null)
                {
                    sweep.Begin();
                    while (sweep.Running) yield return null;
                }
                Application.Quit();
                yield break;
            }
            if (Arg("-captureHours", "") != "") { yield return Set(); Application.Quit(); yield break; }
            yield return Run();
            Application.Quit();
        }

        // #333. -captureHours 7.5,10,12 [-capturePresets 1,3] [-captureViews 1_,2_]: the F12 views at each solar hour and graphics
        // preset in one launch, a clear sky, the views' names by their beginnings; into <-captureTag>/p<preset>_<hour>h
        float setHour = -1f;
        string setTag;

        IEnumerator Set()
        {
            Application.runInBackground = true;   // the user works in another window meanwhile
            Debug.Log("[Capture] runs without the focus");
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string preset in Arg("-capturePresets", "0").Split(','))
            {
                if (int.TryParse(preset, out int number) && number > 0) GameSettings.ApplyCapturePreset(number);
                for (float until = Time.realtimeSinceStartup + 5f; Time.realtimeSinceStartup < until;) yield return null;   // the textures
                foreach (string hour in Arg("-captureHours", "").Split(','))
                {
                    if (!float.TryParse(hour, System.Globalization.NumberStyles.Float, inv, out setHour)) continue;
                    setTag = Path.Combine(Arg("-captureTag", "set"), $"p{preset}_{hour}h");
                    yield return Run();
                }
            }
            setHour = -1f;
        }

        /// <summary>
        /// #307. -captureIslands -voyageSeed n [-voyageHour 17.2] [-voyageAt big|port] [-voyageFog Light|Heavy] [-sweepOnly farIsles]: a career of its own
        /// (no save slot is read or written) at the world's biggest island, cut by the terrain's edge, or at the first port;
        /// the frame and the far islands' cost along the cut island, toward the sun, and toward the most islands far off.
        /// </summary>
        static IEnumerator Shots(string[] lines, Vector3 ship, float land, Vector3 middle, string dir, PerfSweep sweep = null)
        {
            Directory.CreateDirectory(dir);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var cam = Camera.main;
            foreach (var b in FindObjectsByType<SailingGame.CameraControl.ShipCamera>(FindObjectsSortMode.None)) b.enabled = false;
            var weather = WeatherSystem.Instance;
            foreach (string line in lines)
            {
                var f = line.Split(';');
                if (f[0].Trim() == "go")   // #371: "go; x z", the ship put there in the world, and the next window waited for
                {
                    var to = System.Array.ConvertAll(f[1].Trim().Split(' '), v => float.Parse(v, inv));
                    var shown = IslandMap.Instance.Map;
                    var sailor = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>(FindObjectsInactive.Include).target;
                    sailor.position = new Vector3(to[0] - shown.noiseX + IslandMap.Instance.Offset.x, sailor.position.y, to[1] - shown.noiseZ + IslandMap.Instance.Offset.z);
                    for (float until = Time.realtimeSinceStartup + 120f; IslandMap.Instance.Map == shown && Time.realtimeSinceStartup < until;) yield return null;
                    Debug.Log(IslandMap.Instance.Map == shown ? "[Capture] go: no other window came" : "[Capture] go: the next window is shown");
                    for (float until = Time.realtimeSinceStartup + 15f; Time.realtimeSinceStartup < until;) yield return null;
                    continue;
                }
                if (f.Length < 7 || line.StartsWith("#")) continue;
                float[] N(string s) => System.Array.ConvertAll(s.Trim().Split(' '), v => float.Parse(v, inv));
                // "+" before the place: from the ship, the bearing from that of the island's middle
                bool there = f[1].Trim().StartsWith("+");
                // "@ metres height": so far off the island's edge (middle.y: its radius) on the ship's side
                float[] turn = N(f[2]);
                float[] at;
                if (f[1].Trim().StartsWith("@"))
                {
                    float[] off0 = N(f[1].Replace("@", "").Trim());
                    var away = new Vector2(ship.x - middle.x, ship.z - middle.z).normalized * (off0[0] < 0f ? -off0[0] * middle.y : middle.y + off0[0]);   // or, below zero, a share of its radius
                    at = new[] { middle.x + away.x, off0[1], middle.z + away.y };
                    turn[1] += land;
                }
                else if (f[1].Trim().StartsWith("w"))   // #354: "w x y z", the world's place: the same from any square that holds it
                {
                    at = N(f[1].Trim().Substring(1).Trim());
                    at[0] -= IslandMap.Instance.Map.noiseX - IslandMap.Instance.Offset.x; at[2] -= IslandMap.Instance.Map.noiseZ - IslandMap.Instance.Offset.z;
                }
                else at = N(f[1].Replace("+", ""));
                if (there) { at[0] += ship.x; at[2] += ship.z; turn[1] += land; }
                if (!string.IsNullOrWhiteSpace(f[4]) || !string.IsNullOrWhiteSpace(f[5]) || !string.IsNullOrWhiteSpace(f[6]))
                {
                    var sel = weather.Selection;
                    sel.time = Find(weather.database.times, f[4].Trim()) ?? sel.time;
                    sel.state = Find(weather.database.states, f[5].Trim()) ?? sel.state;
                    sel.cloudiness = Find(weather.database.cloudiness, f[6].Trim()) ?? sel.cloudiness;
                    weather.Apply(sel, weather.Seed);
                    weather.TuneClouds(weather.Snapshot.clouds);
                }
                // a ninth field: the sea's fog (None, Light, Heavy)
                if (FogEffect.Instance != null)
                    FogEffect.Instance.level = f.Length > 8 && System.Enum.TryParse(f[8].Trim(), out FogLevel mist) ? mist : FogLevel.None;
                cam.fieldOfView = N(f[3])[0];
                // an eighth field, "x y z": first from that far off, then here at once: name_moved is a few frames after the jump
                // (what comes late shows against the picture taken when all has settled)
                float[] off = f.Length > 7 && f[7].Trim() != "" ? N(f[7]) : null;
                IEnumerator Stay(Vector3 by, float seconds, int frames)
                {
                    for (float until = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < until || frames-- > 0;)
                    {
                        cam.transform.SetPositionAndRotation(new Vector3(at[0], at[1], at[2]) + by, Quaternion.Euler(turn[0], turn[1], 0f));
                        yield return null;
                    }
                    yield return new WaitForEndOfFrame();
                }
                void Write(string name)
                {
                    var shot = ScreenCapture.CaptureScreenshotAsTexture();
                    File.WriteAllBytes(Path.Combine(dir, name + ".png"), shot.EncodeToPNG());
                    Destroy(shot);
                }
                if (off != null)
                {
                    yield return Stay(new Vector3(off[0], off[1], off[2]), 2.5f, 0);
                    yield return Stay(Vector3.zero, 0f, 3);
                    Write(f[0].Trim() + "_moved");
                }
                // the horizon is baked for the new sun and place meanwhile, and the exposure settles
                yield return Stay(Vector3.zero, 2.5f, 0);
                Write(f[0].Trim());
                // -voyageFarOver (#333): once more with the far islands' models on the terrain's place
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-voyageFarOver") >= 0)
                {
                    var land2 = IslandMap.Instance.Land;
                    land2.Drawn = false;
                    IslandFlora.SweepHidden = FarIslands.SweepOver = RockSkin.Hidden = true;
                    yield return Stay(Vector3.zero, 0.5f, 3);
                    Write(f[0].Trim() + "_far");
                    land2.Drawn = true;
                    IslandFlora.SweepHidden = FarIslands.SweepOver = RockSkin.Hidden = false;
                }
                var piece = IslandMap.Instance.Map;
                Vector3 lies = IslandMap.Instance.Offset;
                Debug.Log(System.FormattableString.Invariant($"[Capture] {f[0].Trim()}: world {at[0] - lies.x + piece.noiseX:F2} {at[1]:F2} {at[2] - lies.z + piece.noiseZ:F2}, turned {turn[0]:F2} {turn[1]:F2}"));
                if (sweep != null)
                {
                    sweep.Begin();
                    while (sweep.Running) yield return null;
                }
            }
        }

        static string RockOf(SailingGame.MapGen.IslandPassport p) => p.volcano ? "volcano" : new[] { "limestone", "basalt", "sandstone" }[SailingGame.MapGen.RockRelief.Geology((int)(p.seed ^ (p.seed >> 32)), p.theme, 0)];

        IEnumerator VoyageBench(int seed)
        {
            Application.runInBackground = true;   // the user works in another window meanwhile
            while (IslandMap.Instance == null || UI.BattleSession.Loading) yield return null;
            // -voyageSave <slot>: the player's own career, read only (it is not begun, so nothing is written back)
            bool own = int.TryParse(Arg("-voyageSave", ""), out int slot);
            // -voyageRoute <folder>: the voyage recorded there (UI.VoyageRoute, #379)
            string route = Arg("-voyageRoute", "");
            own |= route != "";
            bool career400 = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-voyageCareer400") >= 0;
            var career = route != "" ? UI.VoyageRoute.CareerOf(route) : own ? SailingGame.Career.CareerSaves.Read(slot).career
                             : SailingGame.Career.CareerState.New("bench", career400 ? SailingGame.MapGen.CareerWorld.Make(seed)
                                 : SailingGame.MapGen.WorldGenerator.Generate(seed, new SailingGame.MapGen.WorldSettings()));
            if (career == null || (own && career.Place.island < 0)) { Debug.LogWarning("[Capture] no career at an island in slot " + slot); yield break; }
            var world = career.world;
            float hour = 0f;
            if (route == "" && float.TryParse(Arg("-voyageHour", "17.2"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out hour)) career.time = (int.TryParse(Arg("-voyageDay", "1"), out int day) ? day - 1 : 0) + hour / 24.0;
            var st = IslandMap.Instance.settings;
            int island = own ? career.Place.island : SailingGame.MapGen.WorldTerrain.Nearest(world, (float)career.x, (float)career.z, 1e6f);
            string quayFile = Arg("-voyageQuay", "");
            QuayPreview.Site quaySite = quayFile == "" ? null : JsonUtility.FromJson<QuayPreview.Site>(File.ReadAllText(quayFile));
            if (quaySite != null && (own || quaySite.seed != seed || quaySite.island < 0 || quaySite.island >= world.islands.Count))
            {
                Debug.LogError("[Quay] site must belong to the preview world");
                yield break;
            }
            var automaticPort = !own && quaySite == null && int.TryParse(Arg("-voyagePort", ""), out int portId)
                ? world.ports.Find(p => portId < 0 ? p.role == 3 && p.island >= 0 : p.id == portId) : null;
            for (int i = 0; i < world.islands.Count; i++)
                Debug.Log($"[Isle] {i} {world.islands[i].type} {RockOf(world.islands[i])} at {world.islands[i].x:F0} {world.islands[i].z:F0} radius {world.islands[i].radius:F0} peak {world.islands[i].peak:F0}");
            bool one = int.TryParse(Arg("-voyageAt", "big"), out int wanted);   // or an island by its number
            if (!own && (one || Arg("-voyageAt", "big") == "big"))
            {
                if (one) island = wanted;
                else for (int i = 0; i < world.islands.Count; i++) if (world.islands[i].radius > world.islands[island].radius) island = i;
                var p = world.islands[island];
                career.x = p.x - p.radius * 0.8f;
                career.z = p.z - p.radius * 0.8f;
                // #354: -voyageShift <m>: another square of the same island
                if (float.TryParse(Arg("-voyageShift", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float shift)) career.x += shift;
            }
            // -voyageAt group: the square with the most islands
            if (!own && Arg("-voyageAt", "") == "group")
            {
                int most0 = -1;
                for (int i = 0; i < world.islands.Count; i++)
                {
                    var isle = world.islands[i];
                    int n = SailingGame.MapGen.WorldTerrain.IslandsIn(world, SailingGame.MapGen.WorldTerrain.PlaceFor(world, i, isle.x, isle.z, st), st).Count;
                    if (n <= most0) continue;
                    most0 = n;
                    island = i;
                }
                career.x = world.islands[island].x - world.islands[island].radius * 1.2f;
                career.z = world.islands[island].z;
            }
            if (quaySite != null)
            {
                island = quaySite.island;
                Vector3 off = Quaternion.Euler(0f, quaySite.yaw, 0f) * new Vector3(0f, 0f, 230f);
                career.x = quaySite.x + off.x;
                career.z = quaySite.z + off.z;
                career.ActiveShip.shipClass = string.IsNullOrEmpty(quaySite.shipClass) ? "SantisimaTrinidad2" : quaySite.shipClass;
            }
            else if (automaticPort != null)
            {
                Debug.Log($"[Capture] {world.size / 1000f:F0} km world, port {automaticPort.id} {automaticPort.name}, role {automaticPort.role}");
                island = automaticPort.island;
                if (island < 0)
                {
                    Debug.LogWarning("[Capture] this harbor capture requires an island port");
                    yield break;
                }
                career.x = automaticPort.site.anchorX;
                career.z = automaticPort.site.anchorZ;
                career.ActiveShip.shipClass = "DutchShip";
            }
            if (!own) career.Place = SailingGame.MapGen.WorldTerrain.PlaceFor(world, island, (float)career.x, (float)career.z, st);
            var big = world.islands[island];
            float mx = SailingGame.MapGen.WorldTerrain.X(career.Place, st), mz = SailingGame.MapGen.WorldTerrain.Z(career.Place, st);
            SailingGame.MapGen.HarborChannel? channel = quaySite != null && quaySite.dredge
                ? new SailingGame.MapGen.HarborChannel(quaySite.x - mx, quaySite.z - mz, quaySite.yaw, quaySite.exitOffset)
                : (SailingGame.MapGen.HarborChannel?)null;
            IslandMap.Instance.StartPlace(world, career.Place, channel, quaySite?.district);
            bool failed = false;
            if (!UI.BattleSession.StartVoyage(UnityEngine.SceneManagement.SceneManager.GetActiveScene().buildIndex, career, () => failed = true)) yield break;
            while (!UI.CareerVoyage.Active && !failed) yield return null;
            while (AI.BattleManager.Loading) yield return null;
            var ship = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>()?.target;
            var sweep = FindFirstObjectByType<SailingGame.Core.PerfSweep>();
            if (failed || ship == null || sweep == null) { Debug.LogWarning("[Capture] no voyage"); yield break; }
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-voyagePlay") >= 0) yield break;
            if (route != "")
            {
                Debug.Log("[Capture] runs without the focus");
                yield return UI.VoyageRoute.Play(route, UI.CareerVoyage.Now, ship.GetComponentInParent<SailingGame.Ship.ShipHelmControl>().transform);
                yield break;
            }
            if (float.TryParse(Arg("-voyageClock", ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float speed))
            {
                Vector3 behind = ship.position - 90f * Vector3.forward;
                yield return sweep.ClockBench(new SailingGame.CameraControl.CameraPose(new Vector3(behind.x, 25f, behind.z), Quaternion.Euler(4f, Mathf.Atan2(ship.position.x - behind.x, ship.position.z - behind.z) * Mathf.Rad2Deg - 60f, 0f), 60f), speed);
                Application.Quit();
                yield break;
            }
            GameTime.Hold(this);
            Debug.Log("[Capture] runs without the focus");
            // -voyageFog Light|Heavy: the sea's fog and the land's vapour
            if (FogEffect.Instance != null && System.Enum.TryParse(Arg("-voyageFog", ""), out FogLevel thick)) FogEffect.Instance.level = thick;
            Vector3 at = ship.position;
            at.y = 22f;
            if (quaySite != null)
            {
                var islandMap = IslandMap.Instance;
                var terrain = islandMap.Land;
                var quay = quaySite.district == null
                    ? QuayPreview.Place(islandMap.quayPreviewModel, terrain, new Vector3(quaySite.x - mx, 0f, quaySite.z - mz), quaySite)
                    : QuayPreview.PlaceDistrict(islandMap, terrain, quaySite.district, mx, mz, legacyBoardwalk: true);
                if (quay != null)
                {
                    if (quaySite.district != null) islandMap.SetHarborSurf(new[] { quaySite.district }, mx, mz);
                    var hull = ship.GetComponent<SailingGame.Ship.ShipHull>();
                    if (hull != null)
                    {
                        Quaternion rotation = Quaternion.LookRotation(quay.right * hull.bowSign);
                        var hullCenter = new Vector3(hull.centerX, hull.waterlineY, (hull.zMin + hull.zMax) * 0.5f);
                        float berthOffset = quaySite.shipForward > 0f ? quaySite.shipForward : 15f;
                        Vector3 berth = quay.TransformPoint(new Vector3(0f, 0f, berthOffset));
                        ship.SetPositionAndRotation(berth - rotation * hullCenter, rotation);
                        Debug.Log(System.FormattableString.Invariant($"[Quay] {hull.shipClass} at center berth, length {hull.Length:F2} m, draft {hull.Draft:F2} m"));
                    }
                    var harborShots = quaySite.district == null ? new[]
                    {
                        QuayShot("approach", quay, new Vector3(40, 26, 380), new Vector3(0, 12, 16), 54),
                        QuayShot("quayside", quay, new Vector3(146, 40, 125), new Vector3(-24, 12, 2), 56),
                        QuayShot("harbor", quay, new Vector3(235, 260, 330), new Vector3(-4, 0, -42), 55)
                    } : new[]
                    {
                        QuayShot("harbor", quay, new Vector3(quaySite.viewAcross, quaySite.viewHeight, quaySite.viewForward), new Vector3(-60, 5, 55), 58),
                        QuayShot("quayside", quay, new Vector3(110, 40, 132), new Vector3(-20, 12, 2), 56),
                        QuayShot("approach", quay, new Vector3(-280, 480, 580), new Vector3(0, 4, 35), 58),
                        QuayShot("bay", quay, new Vector3(-1550, 1750, 1950), new Vector3(-600, 0, 850), 60)
                    };
                    if (quaySite.district != null)
                    {
                        var detailShots = new List<string>(harborShots);
                        int landing = 0;
                        bool photographedBoats = false, photographedWreck = false;
                        foreach (var pier in quaySite.district.piers)
                        {
                            if (!pier.decorative) continue;
                            var frame = quay.parent.Find($"Decorative landing {++landing}");
                            if (frame == null) continue;
                            if (pier.landing == 3 && !photographedWreck)
                            {
                                detailShots.Add(QuayShot("wreck", frame, new Vector3(13, 7, 24), new Vector3(0, .7f, 6), 55));
                                photographedWreck = true;
                            }
                            else if (pier.landing != 3 && !photographedBoats)
                            {
                                detailShots.Add(QuayShot("boats", frame, new Vector3(21, 11, 42), new Vector3(0, 1, 21), 56));
                                photographedBoats = true;
                            }
                        }
                        harborShots = detailShots.ToArray();
                    }
                    string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "voyage", Arg("-captureTag", "quay")));
                    yield return Shots(harborShots, ship.position, 0f, Vector3.zero, dir);
                }
                GameTime.Release(this);
                yield break;
            }
            else if (automaticPort != null)
            {
                var quay = IslandMap.Instance.HarborQuay(automaticPort.id);
                if (quay != null)
                {
                    string assetFolder = Arg("-voyageHarborAssets", "");
                    if (assetFolder != "" && IslandMap.Instance.HarborPlan(automaticPort.id)?.timberLayout == null)
                    {
                        var map = IslandMap.Instance;
                        var origin = new Vector2(map.Map.noiseX - map.Offset.x, map.Map.noiseZ - map.Offset.z);
                        var preview = HarborAssetPreview.Place(assetFolder, quay, map.Land, map.HarborPlan(automaticPort.id), origin);
                        while (!preview.IsCompleted) yield return null;
                        if (preview.IsFaulted)
                        {
                            Debug.LogException(preview.Exception);
                        }
                        else
                        {
                            var landing = preview.Result;
                            var assetViews = new List<string>
                            {
                                HarborOverview(quay),
                                QuayShot("boardwalk", landing, new Vector3(-29, 24, 47), new Vector3(-12, 0, 6), 56),
                                QuayShot("boathouse", landing, new Vector3(-10, 10, 30), new Vector3(2f, 1.5f, 6), 51),
                            };
                            var boatLanding = quay.parent.Find("Decorative landing 2");
                            if (boatLanding != null)
                                assetViews.Add(QuayShot("left-landing", boatLanding, new Vector3(-27, 24, 57), new Vector3(0, 0, 18), 53));
                            string assetsDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "voyage", Arg("-captureTag", "harbor-assets")));
                            yield return Shots(assetViews.ToArray(), ship.position, 0f, Vector3.zero, assetsDir);
                        }
                        GameTime.Release(this);
                        yield break;
                    }
                    Transform fleet = null;
                    if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-voyageHarborFleet") >= 0)
                    {
                        fleet = PlaceHarborFleet(IslandMap.Instance, automaticPort.id, quay);
                        yield return null;
                    }
                    var viewsAtPort = new List<string>
                    {
                        HarborOverview(quay),
                        fleet != null ? HarborOverview(quay, fleet, "fleet", new Vector3(-.47f, .62f, 1f))
                            : QuayShot("quayside", quay, new Vector3(106, 40, 120), new Vector3(0, 0, 0), 56)
                    };
                    string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "voyage", Arg("-captureTag", "harbor")));
                    yield return Shots(viewsAtPort.ToArray(), ship.position, 0f, Vector3.zero, dir);
                }
                else
                {
                    Debug.LogWarning($"[Harbor] port {automaticPort.id} has no generated quay");
                    Application.Quit();
                }
                GameTime.Release(this);
                yield break;
            }
            // toward the most islands of the horizon only
            float bestYaw = 0f, most = -1f;
            for (int yaw = 0; yaw < 360; yaw += 10)
            {
                float sum = 0f;
                foreach (var p in world.islands)
                {
                    var d = new Vector2(p.x - mx - at.x, p.z - mz - at.z);
                    if (d.magnitude < 11000f + p.radius || d.magnitude > 35000f || Mathf.Abs(Mathf.DeltaAngle(yaw, Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg)) > 40f) continue;
                    sum += p.peak * p.radius / (d.magnitude * d.magnitude);
                }
                if (sum > most) { most = sum; bestYaw = yaw; }
            }
            Vector3 sun = Shader.GetGlobalVector("_WeatherSunDir");
            var views = new List<(string, SailingGame.CameraControl.CameraPose)>();
            void View(string tag, float yaw, float up = 22f) => views.Add((tag, new SailingGame.CameraControl.CameraPose(new Vector3(at.x, up, at.z), Quaternion.Euler(up > 100f ? 8f : 2f, yaw, 0f), 60f)));
            View("far", bestYaw);
            View("sun", Mathf.Atan2(sun.x, sun.z) * Mathf.Rad2Deg);
            float land = Mathf.Atan2(big.x - mx - at.x, big.z - mz - at.z) * Mathf.Rad2Deg;
            View("cut_left", land - 45f);
            View("cut_right", land + 45f);
            View("cut_above", land, 700f);
            View("far_above", bestYaw, 620f);
            // #355: -voyageWoods - the woods to 5 km alone
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-voyageWoods") >= 0)
            {
                for (float until = Time.realtimeSinceStartup + 25f; Time.realtimeSinceStartup < until;) yield return null;   // the new land's wood grows
                views.Clear();
                foreach (float up in new[] { 22f, 150f })
                    if (WoodsView(ship.position, up, out var woods)) views.Add(($"woods{up:F0}m", woods));
            }
            string shots = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "far", $"{seed}_{Arg("-voyageAt", "big")}_{hour:0}h"));
            Directory.CreateDirectory(shots);
            // -voyageShots <file>: only pictures, a line each: name; x y z; pitch yaw; fov; time; state; clouds (asset names of
            // Data/Weather, empty: as it is). The numbers of a shot from the check chat go in as they are
            if (IslandStandCapture.Wanted)
            {
                yield return IslandStandCapture.Run(big, Arg("-islandStand", ""), Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "stand")));
                yield break;
            }
            string list = Arg("-voyageShots", "");
            if (list != "")
            {
                bool mirrorBench = Arg("-sweepOnly", "") == "nearIslandMirrorModels" && Ocean.SeaMirrorTuning.NearIslandModels;
                yield return Shots(File.ReadAllLines(list), ship.position, land, new Vector3(big.x - mx, big.radius, big.z - mz),
                    Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "voyage", Arg("-captureTag", "shots"))), mirrorBench ? sweep : null);
                yield break;
            }
            yield return sweep.ViewBench(views, shots);
            GameTime.Release(this);
        }

        /// <summary>#355: the place within 500 m of the ship and the way to look with the most trees 1 to 5.5 km off that no land hides.</summary>
        static bool WoodsView(Vector3 ship, float up, out SailingGame.CameraControl.CameraPose pose)
        {
            pose = default;
            var flora = FindFirstObjectByType<IslandFlora>();
            var map = IslandMap.Instance.Map;
            if (flora == null || flora.Current == null || map == null) return false;
            Vector3 off = flora.MapOffset;
            var trees = new List<IslandFlora.Instance>();
            foreach (var it in flora.Current.items) if (it.proto < IslandFlora.BushBase && it.id % 16u == 0u) trees.Add(it);
            int most = 0;
            var ring = new int[36];
            string bands = "";
            for (int gx = -1; gx <= 1; gx++)
                for (int gz = -1; gz <= 1; gz++)
                {
                    var eye = new Vector3(ship.x + gx * 350f, up, ship.z + gz * 350f);
                    if (map.Sample(eye.x - off.x, eye.z - off.z) > up - 15f) continue;
                    System.Array.Clear(ring, 0, ring.Length);
                    var seen = new List<(int way, float d)>();
                    foreach (var t in trees)
                    {
                        float dx = t.x + off.x - eye.x, dz = t.z + off.z - eye.z, d = Mathf.Sqrt(dx * dx + dz * dz), rise = t.y + 15f - eye.y;
                        if (d < 200f || d > 5500f) continue;
                        bool hidden = false;
                        for (float r = 100f; r < d - 60f && !hidden; r += 60f)
                            hidden = map.Sample(eye.x + dx * r / d - off.x, eye.z + dz * r / d - off.z) > eye.y + rise * r / d;
                        if (hidden) continue;
                        int way = (int)(Mathf.Repeat(Mathf.Atan2(dx, dz) * Mathf.Rad2Deg, 360f) / 10f) % 36;
                        seen.Add((way, d));
                        if (d > 1000f) ring[way]++;
                    }
                    for (int w = 0; w < 36; w++)
                    {
                        int sum = 0;
                        for (int k = -4; k <= 4; k++) sum += ring[(w + k + 36) % 36];
                        if (sum <= most) continue;
                        most = sum;
                        pose = new SailingGame.CameraControl.CameraPose(eye, Quaternion.Euler(up > 100f ? 4f : 0f, w * 10f + 5f, 0f), 60f);
                        var n = new int[4];
                        foreach (var (way, d) in seen)
                            if (Mathf.Min((way - w + 36) % 36, (w - way + 36) % 36) <= 4) n[d < 500f ? 0 : d < 1000f ? 1 : d < 2500f ? 2 : 3] += 16;
                        bands = $"to 500 m {n[0]}, to 1000 {n[1]}, to 2500 {n[2]}, to 5500 {n[3]}";
                    }
                }
            Debug.Log($"[Capture] woods from {up:F0} m up: trees no land hides {bands}");
            return most > 0;
        }

        static string QuayShot(string name, Transform quay, Vector3 camera, Vector3 aim, float fov)
        {
            Vector3 at = quay.TransformPoint(camera);
            Vector3 turn = Quaternion.LookRotation(quay.TransformPoint(aim) - at).eulerAngles;
            return System.FormattableString.Invariant($"{name}; {at.x} {at.y} {at.z}; {turn.x} {turn.y}; {fov}; Day; Light; Few");
        }

        static Transform PlaceHarborFleet(IslandMap map, int portId, Transform quay)
        {
            var moorings = map.HarborPlan(portId)?.timberLayout?.moorings;
            if (moorings == null) return null;

            // Capture roster, ordered by the smallest berth class that fits each ship's hull and yards.
            var roster = new (string name, int berthClass)[]
            {
                ("SantisimaTrinidad2", 3), ("HMSVictoryV2", 2), ("BonHommeRichard", 1),
                ("HMSPandora", 1), ("Pinnace", 1), ("DutchShip", 1), ("HMSImplacable", 2)
            };
            var chosen = new List<HarborDistrict.Mooring>();
            var fleet = new GameObject("Harbor capture fleet");
            fleet.SetActive(false);
            fleet.transform.SetParent(quay.parent);
            float originX = map.Map.noiseX - map.Offset.x, originZ = map.Map.noiseZ - map.Offset.z;
            foreach (var (name, berthClass) in roster)
            {
                var original = ShipCard.Find(name)?.player;
                if (original == null || !original.TryGetComponent(out ShipHull hull)) continue;
                var berth = moorings.Where(m => m.shipClass >= berthClass && m.requiredDepth >= hull.Draft + .5f && !chosen.Contains(m))
                    .OrderBy(m => m.shipClass)
                    .ThenByDescending(m => chosen.Count == 0 ? (m.central ? 1f : 0f)
                        : chosen.Min(other => new Vector2(m.x - other.x, m.z - other.z).sqrMagnitude))
                    .FirstOrDefault();
                if (berth == null) continue;

                var model = Instantiate(original.gameObject, fleet.transform);
                model.name = name;
                foreach (var behaviour in model.GetComponentsInChildren<MonoBehaviour>(true))
                    if (behaviour != null) behaviour.enabled = behaviour is ShipHull || behaviour is ShipSails;
                foreach (var collider in model.GetComponentsInChildren<Collider>(true))
                    collider.enabled = false;
                foreach (var body in model.GetComponentsInChildren<Rigidbody>(true))
                    body.isKinematic = true;

                model.GetComponent<ShipHull>().oceanGlobals = false;
                Quaternion rotation = Quaternion.Euler(0f, berth.yaw + (hull.bowSign < 0f ? 180f : 0f), 0f);
                var center = new Vector3(hull.centerX, hull.waterlineY, (hull.zMin + hull.zMax) * .5f);
                var at = new Vector3(berth.x - originX, 0f, berth.z - originZ);
                model.transform.SetPositionAndRotation(at - rotation * center, rotation);
                model.SetActive(true);
                chosen.Add(berth);
                Debug.Log($"[Harbor fleet] {name}, berth class {berth.shipClass}, required depth {berth.requiredDepth:F2} m");
                if (chosen.Count == 6) break;
            }
            if (chosen.Count == 0)
            {
                Destroy(fleet);
                return null;
            }
            fleet.SetActive(true);
            foreach (var sails in fleet.GetComponentsInChildren<ShipSails>())
                sails.SetNow(0);
            return fleet.transform;
        }

        static string HarborOverview(Transform quay) =>
            HarborOverview(quay, quay.parent, "port", new Vector3(-.21f, .67f, 1f));

        static string HarborOverview(Transform quay, Transform subject, string name, Vector3 direction)
        {
            const float fov = 55f;
            var corners = new List<Vector3>();
            foreach (var renderer in subject.GetComponentsInChildren<Renderer>())
            {
                var b = renderer.bounds;
                foreach (float x in new[] { b.min.x, b.max.x })
                    foreach (float z in new[] { b.min.z, b.max.z })
                        corners.Add(new Vector3(x, 0f, z));
            }
            var bounds = new Bounds(corners.Count == 0 ? quay.position : corners[0], Vector3.zero);
            foreach (var corner in corners) bounds.Encapsulate(corner);
            Vector3 target = bounds.center;
            Vector3 away = quay.TransformDirection(direction).normalized;
            var camera = Quaternion.LookRotation(-away);
            Vector3 right = camera * Vector3.right, up = camera * Vector3.up;
            float vertical = Mathf.Tan(.5f * fov * Mathf.Deg2Rad) * .84f;
            float horizontal = vertical * Width / Height;
            float distance = 160f;
            foreach (var corner in corners)
            {
                Vector3 delta = corner - target;
                float required = Mathf.Max(Mathf.Abs(Vector3.Dot(delta, right)) / horizontal, Mathf.Abs(Vector3.Dot(delta, up)) / vertical);
                distance = Mathf.Max(distance, required + Vector3.Dot(delta, away));
            }
            return QuayShot(name, quay, quay.InverseTransformPoint(target + away * distance), quay.InverseTransformPoint(target), fov);
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (!busy && kb != null && kb.f12Key.wasPressedThisFrame) StartCoroutine(Run());
        }

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => Time.unscaledTime <= noteUntil && !string.IsNullOrEmpty(note), DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            if (Time.unscaledTime > noteUntil || string.IsNullOrEmpty(note)) return;
            GUI.Label(new Rect(20, Screen.height - 60, 900, 24), note);
        }

        IEnumerator Run()
        {
            var terrain = IslandMap.Instance != null ? IslandMap.Instance.Land : null;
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
            if (setHour >= 0f && weather != null && weather.database != null && weather.Selection.state != null)
            {
                var sel = weather.Selection;
                sel.time = Find(weather.database.times, setHour < 9f ? "Morning" : "Day") ?? sel.time;
                sel.cloudiness = Find(weather.database.cloudiness, "Clear") ?? sel.cloudiness;
                weather.Apply(sel, 12345);
                weather.SetSolarHour(setHour);
                weather.TuneClouds(weather.Snapshot.clouds);
                if (FogEffect.Instance != null) FogEffect.Instance.level = FogLevel.None;
                for (float until = Time.realtimeSinceStartup + 3f; Time.realtimeSinceStartup < until;) yield return null;
                Debug.Log($"[Capture] hour {setHour}, sun {weather.Snapshot.sunElevation:F0}° up, preset {GameSettings.CurrentGraphicsPreset}, trees {GameSettings.TreeDensity}");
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
            string tag = setTag ?? Arg("-captureTag", "");   // a sub-folder per variant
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
                        sb.Append(' ').Append((terrain.At(p)).ToString("F1"));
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
            int msaa = setHour >= 0f && UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset own ? Mathf.Max(1, own.msaaSampleCount) : 1;
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = msaa };
            cam.targetTexture = rt;
            cam.depth = main.depth - 1;
            IslandFlora.ViewOverride = cam;
            // the clouds are drawn for Camera.main only: the capture camera is the main one while it works
            string mainTag = main.tag;
            main.tag = "Untagged";
            go.tag = "MainCamera";

            Vector3 side = Vector3.Cross(Vector3.up, outward);
            float Ground(Vector3 p) => Mathf.Max(0f, terrain.At(p));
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
            // M19.24 (PLAN_TerrainAAA 10.5, 9.3, 10.2, 9.5): a coral standing out of the water seen from a boat
            // and the forest floor from a man's height (the new trees, glades, grass tufts, the crowns' shade)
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
            if (Arg("-captureViews", "") != "")
                views.RemoveAll(v => !System.Array.Exists(Arg("-captureViews", "").Split(','), b => v.Item1.StartsWith(b)));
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
                // #111: her figurehead — from ahead, off each bow, close to the faces, and from where the game's camera can be
                var bowHull = player.GetComponent<SailingGame.Ship.ShipHull>();
                if (bowHull != null)
                {
                    float bz = bowHull.bowSign >= 0f ? bowHull.zMax : bowHull.zMin;
                    // the knee of the head stands ahead of the measured waterline length, about 5 m over the deck
                    Vector3 fig = st.TransformPoint(new Vector3(0f, bowHull.deckY + 1.5f, bz + bowHull.bowSign * 4.5f));
                    Vector3 f = fwd * bowHull.bowSign, r = Vector3.Cross(Vector3.up, f);
                    views.Add(("f1_figure_front", fig + f * 9f + Vector3.up * 0.5f, fig));
                    views.Add(("f2_figure_starboard", fig + f * 5f + r * 5f + Vector3.up * 0.5f, fig));
                    views.Add(("f3_figure_port", fig + f * 5f - r * 5f + Vector3.up * 0.5f, fig));
                    views.Add(("f4_figure_close", fig + f * 4f + r * 1f + Vector3.up * 1f, fig));
                    views.Add(("f5_bow_side", fig + r * 14f, fig - f * 3f));
                    views.Add(("f6_bow_30m", fig + f * 28f + r * 14f + Vector3.up * 5f, fig - f * 4f));
                }
                // #165: low over the water, where the sea mirrors her most, and the game's own camera behind her
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureShipMirrorAB") >= 0)
                {
                    // every sail set (2026-12-14, the user: the canvas' colour in the mirror shows only with the sails set)
                    foreach (var ss in FindObjectsByType<SailingGame.Ship.ShipSails>(FindObjectsSortMode.None)) ss.SetNow(ss.FullTier);
                    views.Add(("m1_low_sunside", c + sun * 70f + across * 25f - Vector3.up * 2f, c));
                    views.Add(("m2_low_downsun", c - sun * 70f + across * 25f - Vector3.up * 2f, c));
                    views.Add(("m3_game_cam", c - fwd * 45f + Vector3.up * 14f, c + fwd * 30f - Vector3.up * 6f));
                    views.Add(("m4_bow_low", c + fwd * 60f + across * 8f - Vector3.up * 3f, c));
                    // as the user saw it (2026-12-14): her side from ~90 m, a little above
                    views.Add(("m5_side_high", c + across * 90f + fwd * 15f + Vector3.up * 14f, c - Vector3.up * 8f));
                }
            }
            // -captureNoInstancing: the terrain drawn the classic way (diagnostics of its normals)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureNoInstancing") >= 0 && terrain.Whole != null) terrain.Whole.drawInstanced = false;
            // -captureNoLand: the terrain hidden (to tell what draws over the land)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureNoLand") >= 0) terrain.Drawn = false;
            // -captureFlatLand: the terrain layers without their normal maps (diagnostics)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureFlatLand") >= 0 && terrain.Whole != null)
            {
                var ls = terrain.Whole.terrainData.terrainLayers;
                for (int i = 0; i < ls.Length; i++) { var c = Instantiate(ls[i]); c.normalMapTexture = null; ls[i] = c; }
                terrain.Whole.terrainData.terrainLayers = ls;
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
                // -captureShipMirrorAB (#165, #169): the same frame with the ships' mirror as their shape and with none, then the
                // islands' the same way: <name>_shape.png, _off.png, _isleShape.png, _isleOff.png (the first shot has the
                // capture's levels, SSR by default)
                if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureShipMirrorAB") >= 0)
                {
                    foreach (var (ship, isle, suffix) in new[] { (1, 2, "_shape"), (0, 2, "_off"), (2, 1, "_isleShape"), (2, 0, "_isleOff") })
                    {
                        Core.GameSettings.ApplyShipMirror(ship);
                        Core.GameSettings.ApplyIslandMirror(isle);
                        for (int f = 0; f < 3; f++) yield return null;
                        yield return new WaitForEndOfFrame();
                        RenderTexture.active = rt;
                        tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                        tex.Apply();
                        RenderTexture.active = null;
                        File.WriteAllBytes(Path.Combine(dir, name + suffix + ".png"), tex.EncodeToPNG());
                    }
                    Core.GameSettings.ApplyShipMirror(Core.GameSettings.ShipMirror);
                    Core.GameSettings.ApplyIslandMirror(Core.GameSettings.IslandMirror);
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
        static bool OceanBench => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureOcean") >= 0;

        static bool DeckAim => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureDeckAim") >= 0;

        /// <summary>
        /// -captureDeckAim: the player's camera on deck aiming over starboard and port, without and with the nearest
        /// enemy picked, the screen as the player sees it (HUD too) into Screenshots/deckaim/&lt;ship&gt;/&lt;side&gt;_&lt;lock&gt;.png;
        /// the spot's report (nearest mast trunk, its angle beyond the frame) logged per shot.
        /// </summary>
        IEnumerator DeckAimShots()
        {
            var shipCam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            Transform ship = shipCam != null ? shipCam.Target : null;
            if (ship == null) { Debug.Log("[Capture] deck aim: no player's camera or ship"); yield break; }
            // a clear day, as the other captures (unless -captureTime / -captureState / -captureClouds say otherwise)
            var w = WeatherSystem.Instance;
            if (OwnWeather && w != null && w.database != null && w.Selection.state != null)
            {
                var sel = w.Selection;
                sel.time = Find(w.database.times, Arg("-captureTime", "Day")) ?? sel.time;
                sel.state = Find(w.database.states, Arg("-captureState", "Light")) ?? sel.state;
                sel.cloudiness = Find(w.database.cloudiness, Arg("-captureClouds", "Few")) ?? sel.cloudiness;
                w.Apply(sel, 12345);
                w.TuneClouds(w.Snapshot.clouds);
                float settle = Time.realtimeSinceStartup + 2f;
                while (Time.realtimeSinceStartup < settle) yield return null;
            }
            // the nearest ship of another side
            SailingGame.Ship.ShipTeam enemy = null;
            ship.TryGetComponent(out SailingGame.Ship.ShipTeam own);
            float bestD = float.MaxValue;
            foreach (var t in FindObjectsByType<SailingGame.Ship.ShipTeam>(FindObjectsSortMode.None))
            {
                if (t == null || t.transform == ship || !t.isActiveAndEnabled || (own != null && t.team == own.team)) continue;
                float d = (t.transform.position - ship.position).sqrMagnitude;
                if (d < bestD) { bestD = d; enemy = t; }
            }
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", Application.isEditor ? ".." : ".", "Screenshots", "deckaim", ship.name));
            Directory.CreateDirectory(dir);
            var hull = ship.GetComponent<SailingGame.Ship.ShipHull>();
            float bowSign = hull != null ? hull.bowSign : 1f;
            int n = 0;
            foreach (bool starboard in new[] { true, false })
                foreach (bool locked in new[] { false, true })
                {
                    if (locked && enemy == null) continue;
                    Vector3 bow = ship.forward * bowSign;
                    bow.y = 0f;
                    Vector3 facing = Vector3.Cross(Vector3.up, bow.normalized) * (starboard ? 1f : -1f);
                    string report = shipCam.AimFromDeck(facing, locked ? enemy : null);
                    // the shake, the flora and the exposure settle
                    float until = Time.realtimeSinceStartup + 2f;
                    while (Time.realtimeSinceStartup < until) yield return null;
                    yield return new WaitForEndOfFrame();
                    var shot = ScreenCapture.CaptureScreenshotAsTexture();
                    string name = $"{(starboard ? "starboard" : "port")}_{(locked ? "locked" : "free")}_{Screen.width}x{Screen.height}.png";
                    File.WriteAllBytes(Path.Combine(dir, name), shot.EncodeToPNG());
                    Destroy(shot);
                    n++;
                    Debug.Log($"[Capture] deck aim {ship.name} {name} ({Screen.width}×{Screen.height}): {report}");
                }
            Debug.Log($"[Capture] deck aim: {n} shots → {dir}");
        }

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

        /// <summary>-iceBench's views, the same for the same map and start.</summary>
        static List<(string, SailingGame.CameraControl.CameraPose)> IceViews(IceField ice, Vector2 ship)
        {
            SailingGame.CameraControl.CameraPose Look(Vector2 from, float up, Vector2 to, float high) =>
                new SailingGame.CameraControl.CameraPose(new Vector3(from.x, ice.Sea + up, from.y),
                    Quaternion.LookRotation(new Vector3(to.x - from.x, high - up, to.y - from.y), Vector3.up), 60f);
            var views = new List<(string, SailingGame.CameraControl.CameraPose)>();
            Vector2 best = Vector2.up;
            int most = -1;
            for (int a = 0; a < 36; a++)
            {
                var d = new Vector2(Mathf.Sin(a * 10f * Mathf.Deg2Rad), Mathf.Cos(a * 10f * Mathf.Deg2Rad));
                int count = 0;
                foreach (var b in ice.Bergs)
                {
                    Vector2 to = b.centre - ship;
                    if (to.magnitude < 1500f && Vector2.Angle(to, d) < 40f) count++;
                }
                if (count > most) { most = count; best = d; }
            }
            views.Add(("bergs", Look(ship, 12f, ship + best * 300f, 6f)));
            Vector2 floe = ship, giant = ship;
            float floeFar = float.MaxValue, giantFar = float.MaxValue, giantWide = 0f;
            foreach (var f in ice.Floes)
                if (f.radius > 60f && (f.centre - ship).magnitude < floeFar) { floeFar = (f.centre - ship).magnitude; floe = f.centre; }
            foreach (var b in ice.Bergs)
                if (b.shapeIndex >= IceMap.OrdinaryShapes && (b.centre - ship).magnitude < giantFar) { giantFar = (b.centre - ship).magnitude; giant = b.centre; giantWide = b.radius; }
            if (floe != ship) views.Add(("floes", Look(floe + (ship - floe).normalized * 300f, 60f, floe, 0f)));
            if (giant != ship) views.Add(("giant", Look(giant + (ship - giant).normalized * (giantWide + 250f), 25f, giant, 20f)));
            return views;
        }

        static string Arg(string name, string fallback)
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        void Say(string s) { note = s; noteUntil = Time.unscaledTime + 6f; Debug.Log("[Capture] " + s); }

        internal static T Find<T>(T[] list, string name) where T : Object
        {
            if (list == null) return null;
            foreach (var o in list) if (o != null && o.name == name) return o;
            return null;
        }

        /// <summary>
        /// The biggest land on the terrain (its land cells nearest to the heaviest one), its centre and radius, and a
        /// shore point: from the centre along the longest open way out (where the island ends nearest).
        /// </summary>
        static bool FindIsland(LandGround t, out Vector3 centre, out float radius, out Vector3 shore, out Vector3 outward)
        {
            const int N = 160;
            Vector3 pos = t.Place, size = t.Size;
            float step = size.x / N;
            var land = new bool[N * N];
            int count = 0;
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    var p = new Vector3(pos.x + (i + 0.5f) * step, 0f, pos.z + (j + 0.5f) * size.z / N);
                    if (t.At(p) > 1f) { land[j * N + i] = true; count++; }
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
            centre.y = Mathf.Max(0f, t.At(centre)) * 0.5f;

            // the shore: the direction where the land ends soonest (a facing coast), walked out from the centre
            float bestD = float.MaxValue;
            for (int a = 0; a < 16; a++)
            {
                float ang = a * Mathf.PI * 2f / 16f;
                var dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                for (float d = 50f; d < radius * 3f; d += 25f)
                {
                    var p = new Vector3(centre.x, 0f, centre.z) + dir * d;
                    if (t.At(p) > 0.5f) continue;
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
