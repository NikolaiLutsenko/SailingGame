using System;
using System.Collections.Generic;
using System.Linq;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Weather;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Core
{
    /// <summary>
    /// Performance sweep (Ctrl+F3): turns the heavy parts of the scene off one at a time, each for a few seconds, with
    /// the whole scene measured between them, and writes one perf.log line per step tagged "sweep &lt;step&gt;". The
    /// difference between a step and the full scene next to it is what that part costs. Added by PerfMonitor.
    /// Keep the camera still while it runs (~4.5 min; the time left is on the screen); any key in the menu does not stop it, Ctrl+F3 again does.
    /// </summary>
    public partial class PerfSweep : MonoBehaviour
    {
        [Tooltip("Seconds after a switch before measuring (the frame settles)")]
        public float settle = 1f;
        [Tooltip("Seconds measured per step")]
        public float measure = 4f;

        struct Step { public string name; public Action off, on; }

        PerfMonitor monitor;
        List<Step> steps;
        int index = -1;      // position in the run: even = the full scene, odd = steps[index / 2] off
        float phaseEnd;
        bool measuring;
        bool sweepPaused;
        int wasSync;         // the player's VSync: off for the sweep, or every step would measure the monitor
        int wasTargetFrameRate;
        readonly List<Renderer> turnedOff = new List<Renderer>();
        // The game is paused for the sweep: a battle going on changed the picture between steps (smoke, fires, hits,
        // SetPass 360 -> 547 in one sweep, 2026-12-09), so neighbouring steps were not comparable. Paused, every step
        // draws the same frame; the per-frame scripts still run (their own cost stays in), the simulation stands

        public bool Running => index >= 0;
        /// <summary>The sweep or the live run (<see cref="FleetLive"/>) writes perf.log's lines itself: PerfMonitor's own wait.</summary>
        public bool Holding => Running || live;
        bool live;
        float liveEnd;

        void Awake()
        {
            monitor = GetComponent<PerfMonitor>();
            SailingGame.Core.GuiPainter.Add(this, () => live || Running, DrawGui);
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f3Key.wasPressedThisFrame && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed))
            {
                if (Running) Stop("stopped");
                else if (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed) BeginOcean();
                else Begin();
            }
            if (!Running || Time.realtimeSinceStartup < phaseEnd) return;

            if (!measuring)
            {
                measuring = true;
                monitor.RestartWindow();
                phaseEnd = Time.realtimeSinceStartup + measure;
                return;
            }
            // A step measured: log it, turn the part back on, go on
            bool partOff = (index & 1) == 1;
            monitor.FlushNow("sweep " + viewTag + (partOff ? steps[index / 2].name + " off" : "full"));
            if (partOff) steps[index / 2].on();
            index++;
            if (index > steps.Count * 2) { Stop("done"); return; }
            if ((index & 1) == 1) steps[index / 2].off();
            measuring = false;
            phaseEnd = Time.realtimeSinceStartup + settle;
        }

        // How long is left: the game stands paused for minutes, and it looked broken (2026-12-11, the user)
        void DrawGui()
        {
            if (live)
            {
                float rest = Mathf.Max(0f, liveEnd - Time.realtimeSinceStartup);
                float under = Mathf.Max(8f, Mathf.Max(SailingGame.UI.TeamFlagsHud.Bottom, SailingGame.UI.ActivePause.Bottom) + 6f);
                GUI.Box(new Rect(Screen.width * 0.5f - 150f, under, 300f, 26f), $"Замір живого бою: ще {(int)rest / 60}:{(int)rest % 60:00}");
                return;
            }
            if (!Running) return;
            float left = (steps.Count * 2 - index) * (settle + measure) + Mathf.Max(0f, phaseEnd - Time.realtimeSinceStartup) + (measuring ? 0f : measure);
            // under the sides' flags and the pause label at the top centre: they hid it (the user, 2026-12-18, #250)
            float top = Mathf.Max(8f, Mathf.Max(SailingGame.UI.TeamFlagsHud.Bottom, SailingGame.UI.ActivePause.Bottom) + 6f);
            string caption = sweepPaused ? "Замір, гра на паузі" : "Замір у реальному часі";
            GUI.Box(new Rect(Screen.width * 0.5f - 150f, top, 300f, 26f), $"{caption}: ще {(int)left / 60}:{(int)left % 60:00}");
        }

        /// <summary>Starts the sweep (Ctrl+F3, or IslandViewCapture -capturePerf).</summary>
        public void Begin()
        {
            steps = BuildSteps();
            // -sweepOnly a,b (command line): only the parts whose names start so, for a short A/B run ("none" = the full
            // scene measured once)
            var args = Environment.GetCommandLineArgs();
            int k = Array.IndexOf(args, "-sweepOnly");
            if (k >= 0 && k + 1 < args.Length)
            {
                var only = args[k + 1].Split(',');
                // a name ending in '=' is matched whole ("flora=" is the flora alone, not floraImpostors too)
                steps.RemoveAll(st => Array.FindIndex(only, o => o.EndsWith("=")
                    ? st.name.Equals(o.TrimEnd('='), StringComparison.OrdinalIgnoreCase)
                    : st.name.StartsWith(o, StringComparison.OrdinalIgnoreCase)) < 0);
            }
            // -sweepRepeat n: the parts over and over, n times, to see the noise
            k = Array.IndexOf(args, "-sweepRepeat");
            if (k >= 0 && k + 1 < args.Length && int.TryParse(args[k + 1], out int times))
            {
                var once = steps.ToArray();
                for (int i = 1; i < Mathf.Min(times, 20); i++) steps.AddRange(once);
            }
            Run(!runGoing);
        }

        /// <summary>
        /// #118 (a tool kept for the sea's work, the user's decision). Ctrl+Shift+F3: the sea only, from whatever view the
        /// player picked: the whole sea off (first and last, for the noise), then its parts one at a time — the wave
        /// simulation, the depth passes, the islands' mirror — and the sea's settings.
        /// </summary>
        public void BeginOcean() => BeginOcean(null);

        /// <param name="only">Step keys to keep (ocean, sim, depthonly, depthnormals, mirror, seaaniso4,
        /// ripple150, …: the name after "ocean"/"ocean_"); null = all. The whole sea stays first and last if kept.</param>
        public void BeginOcean(string[] only)
        {
            var all = BuildSteps();
            var ocean = all.Find(st => st.name.StartsWith("ocean("));
            if (ocean.name == null) { Debug.Log("[Perf] sea sweep: no sea in the scene"); return; }
            var mats = new List<Material>();
            foreach (var o in FindObjectsByType<OceanSurface>(FindObjectsSortMode.None))
                foreach (var r in o.GetComponentsInChildren<Renderer>(true))
                    foreach (var m in r.sharedMaterials)
                        if (m != null && m.shader.name.Contains("Ocean") && !mats.Contains(m)) mats.Add(m);

            steps = new List<Step> { ocean };
            steps.Add(new Step { name = "oceanSim", off = () => OceanFFT.SimulateEvery = int.MaxValue, on = () => OceanFFT.SimulateEvery = 1 });
            foreach (var pass in new[] { "DepthOnly", "DepthNormals" })
                steps.Add(new Step
                {
                    name = "ocean" + pass,
                    off = () => { foreach (var m in mats) m.SetShaderPassEnabled(pass, false); },
                    on = () => { foreach (var m in mats) m.SetShaderPassEnabled(pass, true); },
                });
            // The settings (#118): the sea's anisotropic filtering and how far its ripples are drawn, against the current
            foreach (int level in new[] { 1, 2, 4, 8 })
                steps.Add(new Step
                {
                    name = "ocean_seaaniso" + level,
                    off = () => GameSettings.ApplySeaAniso(level),
                    on = () => GameSettings.ApplySeaAniso(GameSettings.SeaAniso),
                });
            foreach (float reach in new[] { 400f, 150f, -1f })
                steps.Add(new Step
                {
                    name = "ocean_ripple" + (reach < 0f ? "off" : reach.ToString("F0")),
                    off = () => GameSettings.ApplyRipple(reach),
                    on = () => GameSettings.ApplyRipple(GameSettings.RippleReach),
                });
            steps.Add(ocean);
            if (only != null)
                steps.RemoveAll(st => Array.IndexOf(only, StepKey(st.name)) < 0);
            if (steps.Count == 0) { Debug.Log("[Perf] sea sweep: no step left"); return; }
            // The clouds and the rain stand still for the run: moving, the full scene drifted by ~1 ms in 3 min
            var clouds = SailingGame.Weather.WeatherClouds.Instance;
            if (clouds != null && !clouds.probeFreeze)
            {
                clouds.probeFreeze = true;
                afterStop = () => clouds.probeFreeze = false;
            }
            Run();
        }

        static string StepKey(string name)
        {
            if (name.StartsWith("ocean(")) return "ocean";
            if (name.StartsWith("ocean_")) return name.Substring(6);
            return name.StartsWith("ocean") ? name.Substring(5).ToLowerInvariant() : name;
        }

        System.Action afterStop;
        string viewTag = "";   // the bench's view, in front of every perf.log line of the sweep

        /// <summary>
        /// #118 (kept, as Ctrl+Shift+F3). -captureOcean (IslandViewCapture, after the weather is set): the sea alone —
        /// no terrain, flora, ships or guns — from fixed views by the player's ship, short steps, then back to the caller
        /// (which quits). -oceanViews sun,away,down (default sun,away); -oceanSteps keys (BeginOcean; default below).
        /// </summary>
        public System.Collections.IEnumerator OceanBench()
        {
            string[] views = ArgList("-oceanViews", "sun,away");
            string[] keys = ArgList("-oceanSteps", "ocean,seaaniso1,seaaniso2,seaaniso4,seaaniso8,ripple400,ripple150,rippleoff");
            // -oceanShots: no measuring — the same frame of every view photographed with each of the sea's settings, the
            // whole scene in it (islands and ships as in the game), for judging the look
            bool shots = Array.IndexOf(Environment.GetCommandLineArgs(), "-oceanShots") >= 0;
            if (shots) { yield return OceanShots(views); yield break; }

            var bare = SailingGame.World.IslandMap.Instance != null ? SailingGame.World.IslandMap.Instance.Land : null;
            if (bare != null) bare.Drawn = false;
            SailingGame.World.IslandFlora.SweepHidden = true;
            SailingGame.World.IslandFlora.SweepImpostorsHidden = true;
            CannonInstancer.SweepHidden = true;
            HitEffects.SweepHidden = true;
            foreach (var h in FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
                foreach (var r in h.GetComponentsInChildren<Renderer>()) r.enabled = false;   // the hulls' masks stay

            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            Vector3 at = cam != null && cam.target != null ? cam.target.position : Vector3.zero;
            at.y = 15f;
            Vector3 sun = RenderSettings.sun != null ? -RenderSettings.sun.transform.forward : Vector3.forward;
            float sunYaw = Mathf.Atan2(sun.x, sun.z) * Mathf.Rad2Deg;
            float wasSettle = settle, wasMeasure = measure;
            settle = 0.5f; measure = 2.5f;   // the frame is still and steady (±0.05 ms): a short window is enough

            foreach (var v in views)
            {
                float yaw = v == "away" ? sunYaw + 180f : v == "side" ? sunYaw + 90f : sunYaw;
                float pitch = v == "down" ? 35f : 6f;   // down: the near sea fills the frame (foam, ripples)
                var pose = new SailingGame.CameraControl.CameraPose(at, Quaternion.Euler(pitch, yaw, 0f), 60f);
                if (cam != null) cam.Director = dt => pose;
                float until = Time.realtimeSinceStartup + 1.5f;
                while (Time.realtimeSinceStartup < until) yield return null;
                viewTag = v + " ";
                monitor.Note($"=== ocean bench view {v}: yaw {yaw:F0}° pitch {pitch:F0}°, camera at {at.x:F0},{at.z:F0}, sun {Mathf.Asin(Mathf.Clamp(sun.y, -1f, 1f)) * Mathf.Rad2Deg:F0}° up ===");
                BeginOcean(keys);
                while (Running) yield return null;
            }
            viewTag = "";
            settle = wasSettle; measure = wasMeasure;
            if (cam != null) cam.Director = null;
        }

        /// <summary>#118 (kept with the bench): A/B photos of the sea's settings — Screenshots/oceanAB/&lt;time&gt;/&lt;view&gt;_&lt;setting&gt;.png
        /// next to the game. The game stands paused, so the waves are the same in every photo of a view.</summary>
        System.Collections.IEnumerator OceanShots(string[] views)
        {
            var settings = new (string name, int aniso, float ripple)[]
            {
                ("base_aniso16", 16, 0f), ("aniso2", 2, 0f), ("anisoOff", 1, 0f), ("rippleOff", 16, -1f),
            };
            string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "oceanAB", DateTime.Now.ToString("HHmmss")));
            System.IO.Directory.CreateDirectory(dir);
            GameTime.Hold(this);
            var clouds = WeatherClouds.Instance;
            bool wasFrozen = clouds != null && clouds.probeFreeze;
            if (clouds != null) clouds.probeFreeze = true;

            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            Vector3 at = cam != null && cam.target != null ? cam.target.position : Vector3.zero;
            at.y = 15f;
            Vector3 sun = RenderSettings.sun != null ? -RenderSettings.sun.transform.forward : Vector3.forward;
            float sunYaw = Mathf.Atan2(sun.x, sun.z) * Mathf.Rad2Deg;
            foreach (var v in views)
            {
                float yaw = v == "away" ? sunYaw + 180f : v == "side" ? sunYaw + 90f : sunYaw;
                float pitch = v == "down" ? 35f : 6f;
                var pose = new SailingGame.CameraControl.CameraPose(at, Quaternion.Euler(pitch, yaw, 0f), 60f);
                if (cam != null) cam.Director = dt => pose;
                foreach (var st in settings)
                {
                    GameSettings.ApplySeaAniso(st.aniso);
                    GameSettings.ApplyRipple(st.ripple);
                    float until = Time.realtimeSinceStartup + 1.5f;   // the camera settles, a new variant compiles
                    while (Time.realtimeSinceStartup < until) yield return null;
                    yield return new WaitForEndOfFrame();
                    var shot = ScreenCapture.CaptureScreenshotAsTexture();
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, $"{v}_{st.name}.png"), shot.EncodeToPNG());
                    Destroy(shot);
                }
            }
            GameSettings.ApplySeaAniso(GameSettings.SeaAniso);
            GameSettings.ApplyRipple(GameSettings.RippleReach);
            if (cam != null) cam.Director = null;
            if (clouds != null) clouds.probeFreeze = wasFrozen;
            GameTime.Release(this);
            monitor.Note("[ocean shots] → " + dir);
            Debug.Log("[ocean shots] → " + dir);
        }

        /// <summary>
        /// #243 (M3.18). -capturePerf -crewAt 40,165,260 (IslandViewCapture): what the men on the decks cost with the camera
        /// so many metres from the middle of the player's ship, abeam to starboard (the side that fights in the sweep).
        /// -sweepRepeat as in any sweep.
        /// </summary>
        public System.Collections.IEnumerator CrewBench()
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            if (cam == null || cam.target == null) { Debug.Log("[Perf] crew bench: no ship"); yield break; }
            float wasSettle = settle, wasMeasure = measure;
            settle = 0.5f; measure = 2.5f;
            foreach (var text in ArgList("-crewAt", "40,100,165,260,320"))
            {
                if (!float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float far)) continue;
                Vector3 ship = cam.target.position, side = Vector3.ProjectOnPlane(cam.target.right, Vector3.up).normalized;
                var hull = cam.target.GetComponentInParent<ShipHull>();
                if (hull != null && hull.bowSign < 0f) side = -side;
                Vector3 from = (side + Vector3.up * 0.35f).normalized;
                var pose = new SailingGame.CameraControl.CameraPose(ship + from * far, Quaternion.LookRotation(-from, Vector3.up), 40f);
                cam.Director = dt => pose;
                float until = Time.realtimeSinceStartup + 1.5f;
                while (Time.realtimeSinceStartup < until) yield return null;
                viewTag = text + "m ";
                monitor.Note($"=== crew bench: camera {far:F0} m from {cam.target.name} ===");
                Begin();
                while (Running) yield return null;
            }
            viewTag = "";
            settle = wasSettle; measure = wasMeasure;
            cam.Director = null;
        }

        /// <summary>
        /// #137. -capturePerf -sweepIsland 100,700,a400 (IslandViewCapture makes the views): the sweep from fixed views
        /// of the largest island, one after another; each view's frame is saved to <paramref name="shotDir"/> first
        /// (bench_&lt;tag&gt;.png), and its tag stands in front of every perf.log line. -sweepOnly / -sweepRepeat as in any sweep.
        /// </summary>
        public System.Collections.IEnumerator ViewBench(List<(string tag, SailingGame.CameraControl.CameraPose pose)> views, string shotDir)
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            if (cam == null) { Debug.Log("[Perf] island bench: no camera"); yield break; }
            float wasSettle = settle, wasMeasure = measure;
            // #295 (the user: «make the bench shorter»): the camera stands still and the game is paused, the frame steady
            // to ±0.05 ms — 1.5 s a window is enough (was 2.5 s, and 0.5 s settling)
            settle = 0.3f; measure = 1.5f;
            var landBack = MakeLandFlat();
            bool first = true;
            foreach (var (tag, pose) in views)
            {
                cam.Director = dt => pose;
                // the first view waits for the weather's sky to settle (its frame was shot under a half-made sky)
                if (first) { first = false; float sky = Time.realtimeSinceStartup + 6f; while (Time.realtimeSinceStartup < sky) yield return null; }
                // the plants are gathered for the new view and the far textures stream in
                float until = Time.realtimeSinceStartup + 2f;
                while (Time.realtimeSinceStartup < until) yield return null;
                if (!string.IsNullOrEmpty(shotDir))
                {
                    ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(shotDir, $"bench_{tag}.png"));
                    yield return null; yield return null; yield return null;
                }
                viewTag = tag + " ";
                var flora = FindFirstObjectByType<SailingGame.World.IslandFlora>();
                if (flora != null) monitor.Note($"[flora] {tag}: {flora.Describe()}");
                monitor.Note($"=== island bench view {tag}: camera at {pose.position.x:F0},{pose.position.y:F0},{pose.position.z:F0} ===");
                Begin();
                while (Running) yield return null;
            }
            viewTag = "";
            landBack?.Invoke();
            settle = wasSettle; measure = wasMeasure;
            cam.Director = null;
        }

        /// <summary>#328. -voyageSeed n -voyageClock &lt;speed&gt;: the clock's parts off and on (-sweepOnly clock) from one view, the game going on at that speed.</summary>
        public System.Collections.IEnumerator ClockBench(SailingGame.CameraControl.CameraPose pose, float speed)
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            float wasSettle = settle, wasMeasure = measure;
            settle = 0.7f; measure = 2.5f;
            cam.Director = dt => pose;
            GameTime.SetSpeed(speed);
            float until = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < until) yield return null;
            viewTag = $"clock x{speed:F0} ";
            runGoing = true;
            Begin();
            runGoing = false;
            while (Running) yield return null;
            viewTag = "";
            GameTime.SetSpeed(1f);
            settle = wasSettle; measure = wasMeasure;
            cam.Director = null;
        }
        bool runGoing;

        // The flight's stretches, m off the shore: a line of perf.log each
        static readonly float[] FlightMarks = { 1500f, 1000f, 600f, 300f, 100f, 30f };

        /// <summary>
        /// #333. -capturePerf -sweepIsland … -islandFlight: from 1500 m to 30 m off the shore of the same island at a deck's
        /// height and an even 50 m/s, the game paused; a line of perf.log for each stretch. Flown twice, with the plants and
        /// without, so the difference is their cost by distance; then a frame from each mark is saved (flight_&lt;m&gt;.png).
        /// </summary>
        public System.Collections.IEnumerator IslandFlight(Func<float, SailingGame.CameraControl.CameraPose> view, string shotDir)
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            if (cam == null) { Debug.Log("[Perf] island flight: no camera"); yield break; }
            const float Speed = 50f;
            float far = FlightMarks[0];
            cam.Director = dt => view(far);
            GameTime.Hold(this);
            live = true;   // the monitor's own 5 s lines wait
            liveEnd = Time.realtimeSinceStartup + 2f * ((FlightMarks[0] - FlightMarks[FlightMarks.Length - 1]) / Speed + 2f);
            foreach (bool plants in new[] { true, false })
            {
                SailingGame.World.IslandFlora.SweepHidden = !plants;
                far = FlightMarks[0];
                float until = Time.realtimeSinceStartup + 2f;
                while (Time.realtimeSinceStartup < until) yield return null;
                monitor.Note($"=== island flight, {(plants ? "with" : "without")} plants, {Speed:F0} m/s ===");
                monitor.RestartWindow();
                float start = Time.realtimeSinceStartup;
                for (int mark = 1; mark < FlightMarks.Length;)
                {
                    yield return null;
                    far = Mathf.Max(FlightMarks[FlightMarks.Length - 1], FlightMarks[0] - (Time.realtimeSinceStartup - start) * Speed);
                    if (far > FlightMarks[mark]) continue;
                    monitor.FlushNow($"flight {FlightMarks[mark - 1]:F0}-{FlightMarks[mark]:F0}m {(plants ? "full" : "no plants")}");
                    monitor.RestartWindow();
                    mark++;
                }
            }
            SailingGame.World.IslandFlora.SweepHidden = false;
            foreach (float at in new[] { 4000f }.Concat(FlightMarks))
            {
                far = at;
                float until = Time.realtimeSinceStartup + 1.5f;
                while (Time.realtimeSinceStartup < until) yield return null;
                ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(shotDir, $"flight_{at:F0}m.png"));
                for (int k = 0; k < 3; k++) yield return null;
            }
            live = false;
            GameTime.Release(this);
            cam.Director = null;
        }

        /// <summary>
        /// #250 (M15.9). -capturePerf -sweepFleetView: the sweep with the fleets in the view —
        /// the camera 70 m behind the player's ship and 25 m up, looking over her at the middle of the other ships (the
        /// game's own camera at the start of a battle may hold 2 ships of 20: the sweep then says little of a fleet).
        /// </summary>
        public System.Collections.IEnumerator FleetBench()
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            if (cam == null || cam.target == null) { Debug.Log("[Perf] fleet view: no ship"); yield break; }
            var own = cam.target.GetComponentInParent<ShipHull>();
            Vector3 ship = cam.target.position, middle = Vector3.zero;
            int others = 0;
            foreach (var h in FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
                if (h != own) { middle += h.transform.position; others++; }
            Vector3 to = others > 0 ? Vector3.ProjectOnPlane(middle / others - ship, Vector3.up) : cam.target.forward;
            float far = to.magnitude;
            to = far > 1f ? to / far : Vector3.forward;
            Vector3 at = ship - to * 70f + Vector3.up * 25f;
            var pose = new SailingGame.CameraControl.CameraPose(at, Quaternion.LookRotation(ship + to * 200f + Vector3.up * 5f - at, Vector3.up), 60f);
            cam.Director = dt => pose;
            float until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            monitor.Note($"=== fleet view: camera 70 m behind {cam.target.name}, the middle of the other {others} ships {far:F0} m ahead ===");
            Begin();
            while (Running) yield return null;
            cam.Director = null;
        }

        /// <summary>
        /// #294, a development build only: -mirrorBench -mirrorProfile. The standing view with the mirrors on, off, off, on
        /// (the levels of ships, islands and smoke with them), at the full resolution and at a third of it, where the video
        /// card is no longer what the frame waits for: the video card's and the render thread's time of the mirror's two
        /// passes and of the transparents (the sea's own pixels), and the profiler's file of each (ProfileReport reads them).
        /// </summary>
        System.Collections.IEnumerator MirrorProfile(string view)
        {
            if (!UnityEngine.Debug.isDebugBuild) { monitor.Note("[mirror profile] not a development build"); yield break; }
            var names = new[] { "SeaMirrorTrace", "SeaMirrorSteady", "DrawTransparentObjects", "DrawOpaqueObjects", "CopyColor", "CopyDepth" };
            var recorders = Array.ConvertAll(names, n => UnityEngine.Profiling.Recorder.Get(n));
            foreach (var r in recorders) if (r.isValid) r.enabled = true;
            var pipeline = UniversalRenderPipeline.asset;
            float scale = pipeline.renderScale;
            int smoke = GameSettings.SmokeMirror;
            foreach (float part in new[] { 1f, 0.33f })
            {
                pipeline.renderScale = scale * part;
                for (int turn = 0; turn < 4; turn++)
                {
                    bool on = turn == 0 || turn == 3;
                    GameSettings.ApplyShipMirror(on ? GameSettings.ShipMirror : 0);
                    GameSettings.ApplyIslandMirror(on ? GameSettings.IslandMirror : 0);
                    GameSettings.SmokeMirrorForSweep(on ? smoke : 0);
                    SeaMirrorTuning.On = on;
                    float until = Time.realtimeSinceStartup + 1.5f;
                    while (Time.realtimeSinceStartup < until) yield return null;
                    monitor.RestartWindow();
                    var gpu = new double[names.Length];
                    var cpu = new double[names.Length];
                    int frames = 0;
                    until = Time.realtimeSinceStartup + 5f;
                    while (Time.realtimeSinceStartup < until)
                    {
                        yield return null;
                        frames++;
                        for (int i = 0; i < names.Length; i++)
                            if (recorders[i].isValid) { gpu[i] += recorders[i].gpuElapsedNanoseconds / 1e6; cpu[i] += recorders[i].elapsedNanoseconds / 1e6; }
                    }
                    string tag = $"{view}_{(part < 1f ? "small" : "full")}_{(on ? "on" : "off")}{turn}";
                    monitor.FlushNow("mirror profile " + tag);
                    var line = new System.Text.StringBuilder($"[mirror profile] {tag}, {frames} frames, gpu / cpu ms:");
                    for (int i = 0; i < names.Length; i++)
                        line.Append(FormattableString.Invariant($" {names[i]} {(recorders[i].isValid ? gpu[i] / frames : -1):F3} / {cpu[i] / frames:F3};"));
                    monitor.Note(line.ToString());
                    yield return RawProfile("mirror_" + tag);
                }
            }
            pipeline.renderScale = scale;
            foreach (var r in recorders) if (r.isValid) r.enabled = false;
        }

        /// <summary>
        /// #294. -capturePerf -mirrorBench (with -slotFile, -sweepOnly): the sea's mirrors on one standing frame. The
        /// player's ship fires both broadsides (the reload skipped), 2.5 s later the game stands, and from three views round
        /// her the sweep's steps are measured and each view photographed (Screenshots/mirror/&lt;tag&gt;/): "island" — over
        /// her toward the nearest land, her smoke and the sea before it; "veil" — low by her side inside her smoke;
        /// "open" — away from the land, the mirror's fixed cost. -mirrorViews island,veil,open picks them.
        /// </summary>
        public System.Collections.IEnumerator MirrorBench()
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            var player = FindFirstObjectByType<SailingGame.Ship.PlayerShipInput>();
            var guns = player != null ? player.GetComponent<ShipCannons>() : null;
            if (cam == null || player == null || guns == null) { Debug.LogWarning("[Perf] mirror bench: no camera, player or guns"); yield break; }
            Transform ship = player.transform;
            // the nearest land: rings of 50 m out to 3 km, every 5°
            Vector3 toLand = Vector3.forward;
            float landAt = -1f;
            var map = SailingGame.World.IslandMap.Instance;
            for (float r = 100f; map != null && r <= 3000f && landAt < 0f; r += 50f)
                for (int a = 0; a < 72; a++)
                {
                    Vector3 d = Quaternion.Euler(0f, a * 5f, 0f) * Vector3.forward;
                    if (map.GroundAt(ship.position + d * r, out float g) && g > 3f) { toLand = d; landAt = r; break; }
                }
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var readyAt = typeof(ShipCannons).GetField("readyAt", hidden);
            var singleReady = typeof(ShipCannons).GetField("singleReady", hidden);
            foreach (var side in new[] { Broadside.Starboard, Broadside.Port })
            {
                if (readyAt?.GetValue(guns) is float[] ready) ready[(int)side] = 0f;
                if (singleReady?.GetValue(guns) is float[] perGun) Array.Fill(perGun, float.NegativeInfinity);
                if (!guns.Fire(side)) Debug.LogWarning($"[Perf] mirror bench: {side} won't fire — {guns.WontFireReason(side)}");
            }
            float until = Time.realtimeSinceStartup + 2.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            var hold = new object();   // the sweep's own Stop lets go of its hold: the frame must stand through every view
            SailingGame.Core.GameTime.Hold(hold);
            monitor.Note($"=== mirror bench: {ship.name}, nearest land {(landAt < 0f ? "none" : $"{landAt:F0} m at {Mathf.Atan2(toLand.x, toLand.z) * Mathf.Rad2Deg:F0}°")}, both broadsides 2.5 s ago ===");
            string tag = DateTime.Now.ToString("HHmmss");
            string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "mirror", tag));
            System.IO.Directory.CreateDirectory(dir);
            Vector3 at0 = ship.position;
            Vector3 side3 = Vector3.Cross(Vector3.up, Vector3.ProjectOnPlane(ship.forward, Vector3.up).normalized);
            foreach (var v in ArgList("-mirrorViews", "island,veil,open"))
            {
                Vector3 at, look;
                if (v == "veil") { at = at0 + side3 * 22f + Vector3.up * 5f; look = at0 + side3 * 300f + Vector3.up * 2f; }
                // #294: the hull close by, low, as the player sees an enemy alongside (her mirror's lower part, its cells)
                else if (v == "hull") { at = at0 + side3 * 26f + Vector3.up * 4f; look = at0 + Vector3.up * 1f; }
                else if (v == "open") { at = at0 + toLand * 60f + Vector3.up * 18f; look = at0 - toLand * 400f; }
                else { at = at0 - toLand * 60f + Vector3.up * 18f; look = at0 + toLand * Mathf.Max(landAt, 300f); }
                var pose = new SailingGame.CameraControl.CameraPose(at, Quaternion.LookRotation(look - at, Vector3.up), 60f);
                cam.Director = dt => pose;
                float settled = Time.realtimeSinceStartup + 1.5f;
                while (Time.realtimeSinceStartup < settled) yield return null;
                ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(dir, v + ".png"));
                yield return null;
                viewTag = v + " ";
                monitor.Note($"=== mirror bench view {v}: camera {at.x:F0},{at.y:F0},{at.z:F0} | mirrors ships {GameSettings.ShipMirror} islands {GameSettings.IslandMirror}" +
                    $" smoke {GameSettings.SmokeMirror} (0 off, 1 shape, 2 SSR) | 1/{SeaMirrorTuning.Divisor}² mesh /{SeaMirrorTuning.MeshStep} detail {SeaMirrorTuning.Detail(0)}, {SeaMirrorTuning.Detail(1)}, {SeaMirrorTuning.Detail(2)} ===");
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "-mirrorProfile") >= 0) { yield return MirrorProfile(v); continue; }
                Begin();
                while (Running) yield return null;
            }
            viewTag = "";
            cam.Director = null;
            SailingGame.Core.GameTime.Release(hold);
            Debug.Log($"[Perf] mirror bench done, shots in {dir}");
        }

        /// <summary>
        /// #250 (M15.9). -capturePerf -sweepLive [seconds, default 150]: the fleets' battle going on, not paused — what the
        /// frame costs while the bots think, the guns fire and the smoke hangs (paused, the simulation stands and whatever
        /// is paced by the game's time, as the far flags, is not counted at all). The camera keeps 70 m behind the
        /// player's ship, looking over her at the middle of the other ships. A perf.log line every 10 s ("live 30s"),
        /// every third with a "[draws]" line: what is drawn, by groups. At the end the same frame paused for 5 s.
        /// -sweepLive end (<paramref name="toEnd"/>): until one side has no ship fighting (<paramref name="seconds"/> at
        /// most), never paused; the camera goes over to the next ship of ours when hers is out. With -profileRaw (a
        /// development build) the profiler writes <see cref="RawFrames"/> frames of every thread each minute to
        /// Logs/profile/*.raw (Editor/ProfileReport reads them); those frames are in no line.
        /// </summary>
        public System.Collections.IEnumerator FleetLive(float seconds, bool toEnd = false)
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            if (cam == null || cam.target == null) { Debug.Log("[Perf] live fleet: no ship"); yield break; }
            Transform target = cam.target;
            var hulls = FindObjectsByType<ShipHull>(FindObjectsSortMode.None);
            // #291: -liveOwnCamera — the game's own camera, as the player has it without touching it;
            // -liveSweepAtGpu <ms> — after the first window (30 s in or later) whose video card time is that or more the
            // battle is held and the sweep runs on that very frame (-sweepOnly picks its parts)
            bool ownCamera = Array.IndexOf(Environment.GetCommandLineArgs(), "-liveOwnCamera") >= 0;
            int gpuArg = Array.IndexOf(Environment.GetCommandLineArgs(), "-liveSweepAtGpu");
            float sweepAtGpu = gpuArg >= 0 && gpuArg + 1 < Environment.GetCommandLineArgs().Length && float.TryParse(Environment.GetCommandLineArgs()[gpuArg + 1],
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float atMs) ? atMs : -1f;
            bool sweepNow = false;
            if (!ownCamera) cam.Director = FleetView(target, hulls);
            int sync = QualitySettings.vSyncCount, rate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            monitor.Note($"[queue] frames queued for the video card: {QualitySettings.maxQueuedFrames} (-queuedFrames, GameSettings.QueuedFrames)");
            var drawCalls = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "Draw Calls Count");
            var casters = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render, "Shadow Casters Count");
            const float Window = 10f;
            live = true;
            liveEnd = Time.realtimeSinceStartup + seconds;
            monitor.Note($"=== live fleet battle: {hulls.Length} ships, {seconds:F0} s not paused, a line every {Window:F0} s; camera 70 m behind {target.name} ===");
            var battle = FindFirstObjectByType<SailingGame.AI.BattleManager>();
            bool raw = UnityEngine.Debug.isDebugBuild && Array.IndexOf(Environment.GetCommandLineArgs(), "-profileRaw") >= 0;
            int told = 0;
            // -liveShots <name>: a screenshot at the end of every window, and at the end the standing frame with its HUD
            // (hud.png; UI Toolkit since #293) (Screenshots/live/<name>)
            int shotArg = Array.IndexOf(Environment.GetCommandLineArgs(), "-liveShots");
            bool shots = shotArg >= 0 && shotArg + 1 < Environment.GetCommandLineArgs().Length;
            string shotDir = shots ? System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "live", Environment.GetCommandLineArgs()[shotArg + 1])) : null;
            if (shots) System.IO.Directory.CreateDirectory(shotDir);
            for (int n = 0; Time.realtimeSinceStartup < liveEnd; n++)
            {
                if (toEnd && battle != null)
                {
                    int ours = Fighters(battle, true, out Transform next), theirs = Fighters(battle, false, out _);
                    monitor.Note($"[battle] {n * Window:F0}s of measuring, {Time.time - battle.StartedAt:F0} s of battle: {ours} of ours and {theirs} of theirs fight");
                    if (battle.Outcome != told) { told = battle.Outcome; monitor.Note($"[battle] the game's outcome: {battle.OutcomeText}"); }
                    if (ours == 0 || theirs == 0) break;
                    var team = target != null ? target.GetComponentInParent<ShipTeam>() : null;
                    if ((team == null || !team.Fighting || !team.gameObject.activeInHierarchy) && next != null)
                    {
                        target = next;
                        if (!ownCamera) cam.Director = FleetView(target, hulls);
                        monitor.Note($"[battle] the camera goes over to {target.name}");
                    }
                }
                if (raw && n % 6 == 1) yield return RawProfile($"live_{n * Window:0000}s");
                monitor.RestartWindow();
                float until = Time.realtimeSinceStartup + Window;
                while (Time.realtimeSinceStartup < until) yield return null;
                string tag = $"live {(n + 1) * Window:F0}s";
                if (shots) ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(shotDir, $"live_{(n + 1) * Window:000}s.png"));
                monitor.FlushNow(tag);
                NoteParticles(tag);
                NoteShips(tag, hulls);
                if (n % 3 == 2) NoteDraws(tag, drawCalls.LastValue, casters.LastValue);
                if (sweepAtGpu > 0f && (n + 1) * Window >= 30f && monitor.LastGpuMs >= sweepAtGpu)
                {
                    sweepNow = true;
                    monitor.Note($"[live] the video card took {monitor.LastGpuMs:F2} ms a frame in this window: the sweep on this frame");
                    break;
                }
                // -markers (a development build): the engine's markers once, a minute in, the battle going on; its frames are in no line
                if (n == 5 && Array.IndexOf(Environment.GetCommandLineArgs(), "-markers") >= 0)
                    yield return MarkerBreakdown.Run(10f);
            }
            // the same frame standing: what of the cost is the simulation's
            if (!toEnd)
            {
                SailingGame.Core.GameTime.Hold(this);
                float wait = Time.realtimeSinceStartup + 1f;
                while (Time.realtimeSinceStartup < wait) yield return null;
                monitor.RestartWindow();
                wait = Time.realtimeSinceStartup + 5f;
                while (Time.realtimeSinceStartup < wait) yield return null;
                monitor.FlushNow("live end, paused");
                NoteDraws("live end, paused", drawCalls.LastValue, casters.LastValue);
                if (shots)
                {
                    for (int k = 0; k < 3; k++) yield return null;
                    ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(shotDir, "hud.png"));
                    for (int k = 0; k < 3; k++) yield return null;
                    yield return SprayShots(cam, shotDir);
                }
                if (sweepNow)
                {
                    string spikeDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Screenshots", "live"));
                    System.IO.Directory.CreateDirectory(spikeDir);
                    ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(spikeDir, "gpu_spike.png"));
                    for (int k = 0; k < 3; k++) yield return null;
                    Begin();   // holds the game itself
                    SailingGame.Core.GameTime.Release(this);
                    while (Running) yield return null;
                    SailingGame.Core.GameTime.Hold(this);
                }
                SailingGame.Core.GameTime.Release(this);
            }
            drawCalls.Dispose(); casters.Dispose();
            QualitySettings.vSyncCount = sync;
            Application.targetFrameRate = rate;
            live = false;
            cam.Director = null;
            monitor.Note("=== live done ===");
        }

        /// <summary>#250: the standing frame's ball trails, splash drops and splash mist from 14 m, each drawn by GPU
        /// instancing and as billboards — the same particles in both shots (spray_<system>_instanced.png, _billboards.png).</summary>
        System.Collections.IEnumerator SprayShots(SailingGame.CameraControl.ShipCamera cam, string dir)
        {
            var balls = SailingGame.Combat.CannonballSystem.Instance;
            if (balls == null) yield break;
            var buffer = new ParticleSystem.Particle[6000];
            foreach (var ps in balls.SpraySystems)
            {
                if (ps == null) continue;
                int n = ps.GetParticles(buffer);
                if (n < 20) { monitor.Note($"[spray shots] {ps.name}: {n} particles alive, no shot"); continue; }
                // where they are thickest: of 60 of them, the one with the most others within 5 m
                int best = 0, bestNear = -1;
                for (int k = 0; k < 60; k++)
                {
                    int i = k * n / 60, near = 0;
                    for (int j = 0; j < n; j++)
                        if ((buffer[j].position - buffer[i].position).sqrMagnitude < 25f) near++;
                    if (near > bestNear) { bestNear = near; best = i; }
                }
                Vector3 at = buffer[best].position;
                Vector3 away = Vector3.ProjectOnPlane(Camera.main.transform.position - at, Vector3.up).normalized;
                Vector3 eye = at + away * 14f + Vector3.up * 3f;
                var pose = new SailingGame.CameraControl.CameraPose(eye, Quaternion.LookRotation(at - eye, Vector3.up), 60f);
                cam.Director = dt => pose;
                monitor.Note($"[spray shots] {ps.name}: {n} particles alive, {bestNear} within 5 m of the point looked at");
                string file = ps.name.Replace(' ', '_').ToLowerInvariant();
                for (int mode = 0; mode < 2; mode++)
                {
                    balls.DrawSprayInstanced(mode == 0);
                    for (int k = 0; k < 4; k++) yield return null;
                    ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(dir, $"spray_{file}_{(mode == 0 ? "instanced" : "billboards")}.png"));
                    for (int k = 0; k < 3; k++) yield return null;
                }
            }
            balls.DrawSprayInstanced(SailingGame.Combat.CannonballSystem.SprayIsInstanced);
        }

        const int RawFrames = 150;

        /// <summary>#250: how far the ships look from the camera now (Looks.ViewDistance) - what is worked out less often far off goes by it.</summary>
        void NoteShips(string tag, ShipHull[] hulls)
        {
            int near = 0, mid = 0, far = 0, beyond = 0;
            foreach (var h in hulls)
            {
                if (h == null) continue;
                float d = Looks.ViewDistance(h.transform.position);
                if (d < 150f) near++; else if (d < 300f) mid++; else if (d < 400f) far++; else beyond++;
            }
            monitor.Note($"[ships] {tag}: nearer than 150 m {near}, 150-300 m {mid}, 300-400 m {far}, beyond {beyond}");
        }

        /// <summary>#250: the live particles now, by system (the most first). Past about 8 thousand on screen their vertices
        /// no longer fit the driver's scratch block and are a new video-memory resource every frame (about 1 ms of the main
        /// thread: GfxDeviceD3D12.ReserveScratchMemory in a -profileRaw capture).</summary>
        void NoteParticles(string tag)
        {
            var by = new Dictionary<string, (int systems, int alive, int seen)>();
            int total = 0, visible = 0;
            foreach (var ps in FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
            {
                int c = ps.particleCount;
                if (c == 0) continue;
                var r = ps.GetComponent<ParticleSystemRenderer>();
                bool seen = r != null && r.enabled && r.isVisible;
                string mode = r != null ? r.renderMode.ToString() : "?";
                string key = $"{ps.name}({mode})";
                by.TryGetValue(key, out var v);
                by[key] = (v.systems + 1, v.alive + c, v.seen + (seen ? c : 0));
                total += c;
                if (seen) visible += c;
            }
            var names = new List<string>(by.Keys);
            names.Sort((a, b) => by[b].alive.CompareTo(by[a].alive));
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < names.Count && i < 10; i++)
                sb.Append($" {names[i]} x{by[names[i]].systems} {by[names[i]].alive}/{by[names[i]].seen}");
            monitor.Note($"[particles] {tag}: alive {total}, on screen {visible}; system xN alive/on screen:{sb}");
        }

        static int Fighters(SailingGame.AI.BattleManager battle, bool ours, out Transform first)
        {
            int count = 0;
            Transform found = null;
            void Add(ShipTeam t)
            {
                if (t == null || !t.gameObject.activeInHierarchy || !t.Fighting) return;
                count++;
                if (found == null) found = t.transform;
            }
            if (ours) Add(battle.player);
            var bots = ours ? battle.allies : battle.enemies;
            if (bots != null) foreach (var ai in bots) if (ai != null) Add(ai.Team);
            first = found;
            return count;
        }

        /// <summary><see cref="RawFrames"/> frames of the profiler, every thread, to Logs/profile/&lt;name&gt;.raw.</summary>
        static System.Collections.IEnumerator RawProfile(string name)
        {
            string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "..", "Logs", "profile"));
            System.IO.Directory.CreateDirectory(dir);
            UnityEngine.Profiling.Profiler.logFile = System.IO.Path.Combine(dir, name + ".raw");
            UnityEngine.Profiling.Profiler.enableBinaryLog = true;
            UnityEngine.Profiling.Profiler.enabled = true;
            for (int i = 0; i < RawFrames; i++) yield return null;
            UnityEngine.Profiling.Profiler.enabled = false;
            UnityEngine.Profiling.Profiler.enableBinaryLog = false;
            UnityEngine.Profiling.Profiler.logFile = "";
            for (int i = 0; i < 30; i++) yield return null;   // the file's own cost is not the next line's
        }

        /// <summary>The fleet runs' camera: 70 m behind the player's ship, looking over her at the middle of the other ships.</summary>
        static System.Func<float, SailingGame.CameraControl.CameraPose> FleetView(Transform target, ShipHull[] hulls)
        {
            var own = target.GetComponentInParent<ShipHull>();
            Vector3 to = Vector3.ProjectOnPlane(target.forward, Vector3.up).normalized;
            var pose = new SailingGame.CameraControl.CameraPose(target.position, Quaternion.identity, 60f);
            return dt =>
            {
                if (target == null) return pose;   // she is gone: the view stays
                Vector3 ship = target.position, middle = Vector3.zero;
                int others = 0;
                foreach (var h in hulls)
                    if (h != null && h != own && h.gameObject.activeInHierarchy) { middle += h.transform.position; others++; }
                Vector3 d = others > 0 ? Vector3.ProjectOnPlane(middle / others - ship, Vector3.up) : Vector3.zero;
                // turned slowly: the middle of a melee runs about, and a swinging camera is its own load
                if (d.sqrMagnitude > 1f) to = Vector3.Slerp(to, d.normalized, 1f - Mathf.Exp(-dt * 0.5f)).normalized;
                Vector3 at = new Vector3(ship.x, 0f, ship.z) - to * 70f + Vector3.up * 25f;
                pose = new SailingGame.CameraControl.CameraPose(at, Quaternion.LookRotation(new Vector3(ship.x, 5f, ship.z) + to * 200f - at, Vector3.up), 60f);
                return pose;
            };
        }

        /// <summary>
        /// #265. -captureIslands -capturePerf -sailScript -captureMedium -slotFile Tools/Perf/fleet_live.json: the sails'
        /// cost on events, the same each run. The battle runs, the bots do not (no fire, no orders of theirs): what happens to
        /// the rigs is the script's, from fixed seeds, in this order, a perf.log line to a phase ("script &lt;phase&gt;"):
        /// base (all canvas set), furl (all in, ship after ship), set (all out again), holes (shot holes and worn cloth),
        /// break (a mast of every ship over the side, the others shot through), repair (the masts fished and set up again,
        /// the sails mended), base2 (cleared, as at the start: nothing carried over). A "[SailScript]" line after each: how far
        /// the ships have drifted from the camera (they sail on without the bots) and how many sails are seen.
        /// </summary>
        public System.Collections.IEnumerator SailScript()
        {
            var cam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            if (cam == null || cam.target == null) { Debug.Log("[SailScript] no ship"); yield break; }
            var ships = new List<ShipSails>(FindObjectsByType<ShipSails>(FindObjectsSortMode.None));
            ships.RemoveAll(s => s == null || s.sails.Length == 0);
            ships.Sort((a, b) => string.CompareOrdinal(a.name, b.name));   // the seeds go to the same ship in every run
            if (ships.Count == 0) { Debug.Log("[SailScript] no sails"); yield break; }
            var damages = ships.ConvertAll(s => s.GetComponent<ShipDamage>());
            var bots = new List<SailingGame.AI.ShipAI>(SailingGame.AI.ShipAI.All);
            foreach (var bot in bots) if (bot != null) bot.enabled = false;
            var hulls = FindObjectsByType<ShipHull>(FindObjectsSortMode.None);
            cam.Director = FleetView(cam.target, hulls);
            int sync = QualitySettings.vSyncCount, rate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            foreach (var s in ships) s.SetNow(s.FullTier);
            var rng = new System.Random(265);

            // (name, seconds measured, what starts it)
            var phases = new List<(string name, float seconds, Action begin)>
            {
                ("base", 12f, null),
                ("furl", 18f, () => StartCoroutine(Staggered(ships, 0.2f, (i, s) => s.SetTier(0)))),
                ("set", 14f, () => StartCoroutine(Staggered(ships, 0.2f, (i, s) => s.SetTier(s.FullTier)))),
                ("holes", 12f, () =>
                {
                    for (int i = 0; i < ships.Count; i++)
                    {
                        Wound(ships[i], rng);
                        if (damages[i] != null) damages[i].BreakRigForScenario(0.65f, -1, Vector3.zero);
                    }
                }),
                ("break", 12f, () =>
                {
                    for (int i = 0; i < ships.Count; i++)
                        if (damages[i] != null && damages[i].MastCount > 0)
                            damages[i].BreakRigForScenario(0.5f, i % damages[i].MastCount, ships[i].transform.right * (i % 2 == 0 ? 10f : -10f) + Vector3.up * 5f);
                }),
                ("repair", 14f, () =>
                {
                    foreach (var d in damages)
                        if (d != null) { d.RepairMasts(0.9f, 1f); d.RaiseNextMast(8f, 0.8f); }
                }),
                ("base2", 12f, () =>
                {
                    for (int i = 0; i < ships.Count; i++)
                    {
                        ships[i].ClearDamage();
                        if (damages[i] != null) damages[i].RepairMasts(1f, 1f);
                    }
                }),
            };
            float total = 6f + 2f;
            foreach (var p in phases) total += p.seconds;
            live = true;
            liveEnd = Time.realtimeSinceStartup + total;
            monitor.Note($"=== sail script: {ships.Count} ships with sails, {phases.Count} phases, {total:F0} s, the bots off; the camera 70 m behind {cam.target.name} ===");
            float warm = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < warm) yield return null;
            foreach (var phase in phases)
            {
                phase.begin?.Invoke();
                // a rig just broken or cleared settles first; the measured window is the work that goes on after it
                float settleFor = phase.name == "base2" ? 2f : 0f;
                float until = Time.realtimeSinceStartup + settleFor;
                while (Time.realtimeSinceStartup < until) yield return null;
                monitor.RestartWindow();
                until = Time.realtimeSinceStartup + phase.seconds;
                while (Time.realtimeSinceStartup < until) yield return null;
                monitor.FlushNow("script " + phase.name);
                NoteSailScene(phase.name, ships);
            }
            foreach (var bot in bots) if (bot != null) bot.enabled = true;
            QualitySettings.vSyncCount = sync;
            Application.targetFrameRate = rate;
            live = false;
            cam.Director = null;
            monitor.Note("=== sail script done ===");
        }

        static System.Collections.IEnumerator Staggered(List<ShipSails> ships, float step, Action<int, ShipSails> act)
        {
            for (int i = 0; i < ships.Count; i++)
            {
                if (ships[i] != null) act(i, ships[i]);
                yield return new WaitForSecondsRealtime(step);
            }
        }

        /// <summary>Shot holes in every sail of a ship: where and how big from the seed, the same in every run.</summary>
        static void Wound(ShipSails ship, System.Random rng)
        {
            for (int i = 0; i < ship.sails.Length; i++)
            {
                var k = ship.sails[i];
                bool square = k.kind == ShipSails.SailKind.Square;
                float width = square ? 2f * Mathf.Max(k.w0, k.w1) : Vector3.Distance(k.p0, k.p2);
                float height = square ? Mathf.Abs(k.p0.y - k.p1.y) : Vector3.Distance(k.p0, k.p1);
                for (int j = 0; j < 5; j++)
                    ship.AddHole(i, new Vector2((0.2f + 0.6f * (float)rng.NextDouble()) * width, (0.2f + 0.6f * (float)rng.NextDouble()) * height),
                        0.25f + 0.6f * (float)rng.NextDouble(), 1f + 2f * (float)rng.NextDouble());
            }
        }

        void NoteSailScene(string phase, List<ShipSails> ships)
        {
            var eye = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
            float far = 0f;
            int sails = 0, seen = 0;
            foreach (var s in ships)
            {
                if (s == null) continue;
                far += Vector3.Distance(eye, s.transform.position);
                foreach (var r in s.SailRenderers) { sails++; if (r != null && r.enabled && r.isVisible) seen++; }
            }
            monitor.Note($"[SailScript] {phase}: mean distance of the ships from the camera {far / Mathf.Max(1, ships.Count):F0} m, sails seen {seen} of {sails}");
        }

        /// <summary>
        /// #250: what is drawn in this frame, as a "[draws]" line of perf.log — the renderers seen by any camera (the
        /// shadows' too), by groups: a ship's part ("ship:"), particles, the rest ("world:"), each with its renderers /
        /// submesh draws / of them casting a shadow. Instanced draws (guns, lanterns, flora) have no renderer: they are
        /// in the engine's count only.
        /// </summary>
        void NoteDraws(string when, long drawCalls, long casters)
        {
            var groups = new Dictionary<string, int[]>();
            var ships = new HashSet<ShipHull>();
            var mats = new List<Material>();
            int seen = 0, draws = 0, shadowDraws = 0;
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (!r.enabled || r.forceRenderingOff || !r.isVisible) continue;
                string g = r.name;
                int cut = g.IndexOfAny(new[] { '_', ' ', '(' });
                if (cut > 0) g = g.Substring(0, cut);
                g = g.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
                int subs = 1;
                if (r is ParticleSystemRenderer) g = "particles:" + g;
                else
                {
                    var hull = r.GetComponentInParent<ShipHull>();
                    if (hull != null) ships.Add(hull);
                    g = (hull != null ? "ship:" : "world:") + g;
                    r.GetSharedMaterials(mats);
                    subs = Mathf.Max(1, mats.Count);
                }
                bool cast = r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off;
                seen++; draws += subs;
                if (cast) shadowDraws += subs;
                if (!groups.TryGetValue(g, out var c)) groups[g] = c = new int[3];
                c[0]++; c[1] += subs; c[2] += cast ? subs : 0;
            }
            var order = new List<KeyValuePair<string, int[]>>(groups);
            order.Sort((a, b) => b.Value[1].CompareTo(a.Value[1]));
            var sb = new System.Text.StringBuilder();
            int rest = 0;
            for (int i = 0; i < order.Count; i++)
            {
                if (i < 40) sb.Append($" {order[i].Key} {order[i].Value[0]}/{order[i].Value[1]}/{order[i].Value[2]}");
                else rest += order[i].Value[1];
            }
            monitor.Note($"[draws] {when}: engine draw calls {drawCalls}, shadow casters {casters}; renderers seen {seen} on {ships.Count} ships and off them, " +
                         $"submesh draws {draws} ({shadowDraws} of them cast a shadow) | group renderers/draws/casting:{sb} | the other {Mathf.Max(0, order.Count - 40)} groups {rest}");
        }

        /// <summary>Fixed side view of all ten targets for the sail rendering A/B.</summary>
        public System.Collections.IEnumerator SailBench(bool close, bool live, string shot)
        {
            var camera = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            var targets = new List<ShipTeam>();
            foreach (var team in ShipTeam.All)
                if (team != null && team.team != ShipTeam.PlayerTeam && team.isActiveAndEnabled) targets.Add(team);
            if (camera == null || camera.target == null || targets.Count != 10)
            {
                Debug.LogError($"[SailBench] expected a player camera and 10 targets, found {targets.Count}");
                yield break;
            }

            Vector3 centre = Vector3.zero;
            foreach (var target in targets) centre += target.transform.position;
            centre = centre / targets.Count + Vector3.up * 24f;
            Vector3 bow = Vector3.ProjectOnPlane(camera.target.forward, Vector3.up).normalized;
            Vector3 side = Vector3.Cross(Vector3.up, bow);
            if (Vector3.Dot(side, centre - camera.target.position) < 0f) side = -side;
            // A quartering view separates ships in both depth rows while showing their broadsides.
            Vector3 offset = 630f * side - 370f * bow + 190f * Vector3.up;
            if (close)
            {
                var first = targets.Find(target => target.name == "Enemy1");
                if (first == null) { Debug.LogError("[SailBench] missing Enemy1 for close view"); yield break; }
                centre = first.transform.position + Vector3.up * 30f;
                offset = 43f * side - 56f * bow + 11f * Vector3.up;
            }
            var pose = new SailingGame.CameraControl.CameraPose(centre + offset, Quaternion.LookRotation(-offset), 42f);
            camera.Director = _ => pose;
            if (!live) GameTime.Hold(this);
            float gameStart = Time.time;
            float warmup = Time.realtimeSinceStartup + 3f;
            while (Time.realtimeSinceStartup < warmup) yield return null;

            var ships = FindObjectsByType<ShipSails>(FindObjectsSortMode.None);
            var canvas = new List<Renderer>();
            foreach (var ship in ships)
            {
                foreach (var sail in ship.SailRenderers)
                    if (sail != null) canvas.Add(sail);
                foreach (var sail in ship.sails)
                    if (sail.furled != null) canvas.AddRange(sail.furled.GetComponentsInChildren<Renderer>());
            }
            int visibleTargets = 0;
            foreach (var target in targets)
                if (target.TryGetComponent<ShipSails>(out var sails) &&
                    System.Linq.Enumerable.Any(sails.SailRenderers, r => r != null && r.enabled && r.isVisible))
                    visibleTargets++;
            float gameElapsed = Time.time - gameStart;
            Debug.Log($"[SailBench] {visibleTargets}/10 targets with sails in view, {canvas.Count} canvas renderers, camera {pose.position}, {Screen.width}x{Screen.height}, simulation {gameElapsed:F2} s in warmup");
            if (live && (GameTime.Paused || gameElapsed <= 0f))
            {
                Debug.LogError("[SailBench] live benchmark needs the simulation running");
                camera.Director = null;
                yield break;
            }
            if (!close && visibleTargets != targets.Count)
            {
                Debug.LogError("[SailBench] the camera must show all ten targets' sails");
                GameTime.Release(this);
                camera.Director = null;
                yield break;
            }
            if (close && !string.IsNullOrEmpty(shot))
                ScreenCapture.CaptureScreenshot(shot);
            viewTag = close ? "close " : "";
            var hiddenShips = new List<ShipSails>();
            var hiddenCanvas = new List<Renderer>();
            var toggle = new Step
            {
                name = $"sails({canvas.Count})",
                off = () =>
                {
                    foreach (var ship in ships)
                        if (ship.enabled) { ship.enabled = false; hiddenShips.Add(ship); }
                    foreach (var sail in canvas)
                        if (sail.enabled) { sail.enabled = false; hiddenCanvas.Add(sail); }
                },
                on = () =>
                {
                    foreach (var sail in hiddenCanvas) sail.enabled = true;
                    foreach (var ship in hiddenShips) ship.enabled = true;
                    hiddenCanvas.Clear();
                    hiddenShips.Clear();
                },
            };
            steps = new List<Step> { toggle, toggle, toggle };
            Run(pause: !live);
            while (Running) yield return null;
            camera.Director = null;
            viewTag = "";
        }

        static string[] ArgList(string name, string fallback)
        {
            var args = Environment.GetCommandLineArgs();
            int k = Array.IndexOf(args, name);
            string s = k >= 0 && k + 1 < args.Length && !args[k + 1].StartsWith("-") ? args[k + 1] : fallback;
            return s.ToLowerInvariant().Split(',');
        }

        void Run(bool pause = true)
        {
            sweepPaused = pause;
            if (pause) GameTime.Hold(this);
            wasSync = QualitySettings.vSyncCount;
            wasTargetFrameRate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            index = 0;
            measuring = false;
            phaseEnd = Time.realtimeSinceStartup + settle;
            NoteShips();
            string timeMode = pause ? "game paused" : "simulation running";
            monitor.Note($"=== sweep start: {steps.Count} parts, {settle + measure:F0} s each with the full scene between, {timeMode} ===");
            Debug.Log("[Perf] sweep started (Ctrl+F3 stops it); keep the camera still");
        }

        /// <summary>
        /// What each ship draws (2026-12-10, PLAN_Perf step 2): renderers drawn in the camera view and their submeshes (a
        /// draw each), by name group, with the shadow casters. Written to perf.log as "[ships]" lines before the sweep.
        /// </summary>
        void NoteShips()
        {
            foreach (var h in FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
            {
                int drawn = 0, draws = 0, casters = 0, casterDraws = 0;
                long tris = 0;
                var groups = new SortedDictionary<string, int[]>();
                var mats = new HashSet<Material>();
                foreach (var r in h.GetComponentsInChildren<Renderer>())
                {
                    if (!r.enabled || r.forceRenderingOff || !r.isVisible || r is ParticleSystemRenderer) continue;
                    int subs = r.sharedMaterials.Length;
                    drawn++;
                    draws += subs;
                    foreach (var m in r.sharedMaterials) if (m != null) mats.Add(m);
                    bool cast = r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off;
                    if (cast) { casters++; casterDraws += subs; }
                    string g = r.name;
                    int cut = g.IndexOfAny(new[] { '_', ' ', '(' });
                    if (cut > 0) g = g.Substring(0, cut);
                    int t = 0;
                    var mf = r.GetComponent<MeshFilter>();
                    var mesh = mf != null ? mf.sharedMesh : (r as SkinnedMeshRenderer)?.sharedMesh;
                    if (mesh != null) for (int s = 0; s < mesh.subMeshCount; s++) t += (int)(mesh.GetIndexCount(s) / 3);
                    tris += t;
                    if (!groups.TryGetValue(g, out var c)) groups[g] = c = new int[4];
                    c[0]++; c[1] += subs; c[2] += cast ? subs : 0; c[3] += t;
                }
                var sb = new System.Text.StringBuilder();
                foreach (var kv in groups) sb.Append($" {kv.Key} {kv.Value[0]}/{kv.Value[1]}/{kv.Value[2]}/{kv.Value[3] / 1000}k");
                monitor.Note($"[ships] {h.name}: {drawn} renderers visible, {draws} submesh draws, {tris / 1000}k triangles, {mats.Count} materials, LOD group {(h.GetComponentInChildren<LODGroup>() != null ? "yes" : "no")}; " +
                             $"shadow casters {casters} ({casterDraws} draws) | name renderers/draws/shadow draws/triangles:{sb}");
            }
        }

        void Stop(string why)
        {
            if (index >= 0 && (index & 1) == 1 && index / 2 < steps.Count) steps[index / 2].on();
            index = -1;
            QualitySettings.vSyncCount = wasSync;
            Application.targetFrameRate = wasTargetFrameRate;
            SailingGame.Core.GameTime.Release(this);
            afterStop?.Invoke();
            afterStop = null;
            monitor.Note($"=== sweep {why} ===");
            Debug.Log("[Perf] sweep " + why);
        }

        void OnDisable() { if (Running) Stop("stopped"); }

        // ------------------------------------------------------------------ the parts

        /// <summary>#351: what the woods' time goes to — by level of detail, by pass, and vertices against pixels: at half the
        /// resolution the pixels are a quarter, so floraHalfResNone against floraHalfRes is mostly the plants' vertices.</summary>
        static void AddFloraParts(List<Step> list)
        {
            var flora = FindFirstObjectByType<SailingGame.World.IslandFlora>();
            if (flora == null) return;
            void Parts(string step, SailingGame.World.IslandFlora.Part parts) => list.Add(new Step
            {
                name = step,
                off = () => SailingGame.World.IslandFlora.SweepParts = parts,
                on = () => SailingGame.World.IslandFlora.SweepParts = SailingGame.World.IslandFlora.Part.None,
            });
            const SailingGame.World.IslandFlora.Part trees = SailingGame.World.IslandFlora.Part.NearTrees | SailingGame.World.IslandFlora.Part.MidTrees;
            list.Add(new Step { name = "floraLandInSsao", off = () => LandDepth.On = false, on = () => LandDepth.On = true });
            list.Add(new Step { name = "floraShadowsPlants", off = () => SailingGame.World.IslandFlora.SweepNoPlantShadows = true, on = () => SailingGame.World.IslandFlora.SweepNoPlantShadows = false });
            list.Add(new Step { name = "floraShadowsStones", off = () => SailingGame.World.IslandFlora.SweepNoStoneShadows = true, on = () => SailingGame.World.IslandFlora.SweepNoStoneShadows = false });
            foreach (int within in new[] { 0, 500, 1000, 2500 })   // #355: the pictures past so many metres left out (0: all)
                list.Add(new Step
                {
                    name = "floraPictures" + within,
                    off = () => SailingGame.World.FloraImpostors.SweepWithin = within,
                    on = () => SailingGame.World.FloraImpostors.SweepWithin = float.MaxValue,
                });
            Parts("floraNear", SailingGame.World.IslandFlora.Part.NearTrees);
            Parts("floraMid", SailingGame.World.IslandFlora.Part.MidTrees);
            Parts("floraTrees", trees);
            Parts("floraBushes", SailingGame.World.IslandFlora.Part.Bushes);
            Parts("floraStones", SailingGame.World.IslandFlora.Part.Stones);
            Parts("floraGrass", SailingGame.World.IslandFlora.Part.Grass);
            foreach (string pass in new[] { "TerrainPrepass", "DepthNormals" })
                foreach (bool far in new[] { false, true })
                    list.Add(new Step
                    {
                        name = (far ? "floraFar" : "floraMesh") + pass,
                        off = () => flora.SweepPass(pass, far, false),
                        on = () => flora.SweepPass(pass, far, true),
                    });
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp) return;
            float scale = urp.renderScale;
            void Half(string step, bool none, SailingGame.World.IslandFlora.Part parts) => list.Add(new Step
            {
                name = step,
                off = () => { urp.renderScale = scale * 0.5f; SailingGame.World.IslandFlora.SweepHidden = none; SailingGame.World.IslandFlora.SweepParts = parts; },
                on = () => { urp.renderScale = scale; SailingGame.World.IslandFlora.SweepHidden = false; SailingGame.World.IslandFlora.SweepParts = SailingGame.World.IslandFlora.Part.None; },
            });
            Half("floraHalfRes", false, SailingGame.World.IslandFlora.Part.None);
            Half("floraHalfResNone", true, SailingGame.World.IslandFlora.Part.None);
            Half("floraHalfResNoTrees", false, trees);
        }

        List<Step> BuildSteps()
        {
            var list = new List<Step>();

            var clouds = WeatherClouds.Instance;
            if (clouds != null)
            {
                bool was = clouds.show;
                list.Add(new Step { name = "clouds", off = () => clouds.show = false, on = () => clouds.show = was });
            }

            var ice = FindFirstObjectByType<SailingGame.World.IceRenderer>();
            if (ice != null && SailingGame.World.IceField.Instance != null && SailingGame.World.IceField.Instance.On)
            {
                list.Add(new Step { name = "ice", off = () => ice.Sweep(false, false), on = () => ice.Sweep(true, true) });
                // the north's ice part by part (#403). iceMoving is the other way round: "off" has 20 pieces adrift, the full scene none
                void Ice(string step, Action<bool> without) => list.Add(new Step { name = step, off = () => without(true), on = () => without(false) });
                Ice("iceMirror", v => SailingGame.World.IceRenderer.SweepNoMirror = v);
                Ice("iceBergs", v => SailingGame.World.IceRenderer.SweepNoBergs = v);
                Ice("iceBergShadows", v => SailingGame.World.IceRenderer.SweepNoBergShadows = v);
                Ice("iceSheets", v => SailingGame.World.IceRenderer.SweepNoSheets = v);
                Ice("iceSlabs", v => SailingGame.World.IceRenderer.SweepNoSlabs = v);
                Ice("iceFloes", v => { SailingGame.World.IceRenderer.SweepNoSheets = SailingGame.World.IceRenderer.SweepNoSlabs = v; ice.Sweep(true, !v); });
                Ice("iceRide", v => Shader.SetGlobalFloat("_IceRideOff", v ? 1f : 0f));
                Ice("iceMoving", v => monitor.Note($"[ice] {ice.SweepMove(v ? 20 : 0)} pieces adrift"));
                list.Add(new Step { name = "iceSlush", off = () => ice.Sweep(true, false), on = () => ice.Sweep(true, true) });
            }

            var rain = RainEffect.Instance;
            if (rain != null && rain.On)
                list.Add(new Step { name = "rain", off = () => rain.show = false, on = () => rain.show = true });

            if (WetSurfaces.Frosted)
                list.Add(new Step { name = "shipFrost", off = () => WetSurfaces.SweepNoFrost = true, on = () => WetSurfaces.SweepNoFrost = false });

            var fog = FogEffect.Instance;
            if (fog != null && fog.On)
                list.Add(new Step { name = "seaFog", off = () => fog.show = false, on = () => fog.show = true });

            var camData = Camera.main != null ? Camera.main.GetUniversalAdditionalCameraData() : null;
            if (camData != null)
            {
                bool was = camData.renderPostProcessing;
                list.Add(new Step { name = "post", off = () => camData.renderPostProcessing = false, on = () => camData.renderPostProcessing = was });
            }

            // #250 (M15.9): "off" here is the saving turned off — the layout call of every OnGUI back, as it was; the
            // step's difference is what GuiNoLayout saves, with the other sign
            list.Add(new Step { name = "guiNoLayout", off = () => GuiNoLayout.Apply(true), on = () => GuiNoLayout.Apply() });
            // The same way round: the closed windows' empty OnGUI back, as before GuiPainter
            list.Add(new Step
            {
                name = "guiIdle",
                off = () => GuiPainter.SweepAll = true,
                on = () => GuiPainter.SweepAll = false,
            });

            var lights = new List<(Light l, LightShadows s)>();
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional && l.shadows != LightShadows.None) lights.Add((l, l.shadows));
            if (lights.Count > 0)
                list.Add(new Step
                {
                    name = "sunShadows",
                    off = () => { foreach (var x in lights) x.l.shadows = LightShadows.None; },
                    on = () => { foreach (var x in lights) x.l.shadows = x.s; },
                });

            // PLAN_Perf step 3: the sun's shadows in 2 cascades instead of 3 (the near one to 75 m), and the other atlas size (#256)
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                int wasCount = urp.shadowCascadeCount;
                float wasSplit2 = urp.cascade2Split;
                int wasRes = urp.mainLightShadowmapResolution;
                int comparisonRes = wasRes == 2048 ? 4096 : 2048;
                list.Add(new Step
                {
                    name = "cascades2",
                    off = () => { urp.shadowCascadeCount = 2; urp.cascade2Split = 0.25f; },
                    on = () => { urp.shadowCascadeCount = wasCount; urp.cascade2Split = wasSplit2; },
                });
                list.Add(new Step
                {
                    name = $"shadowRes{comparisonRes}",
                    off = () => urp.mainLightShadowmapResolution = comparisonRes,
                    on = () => urp.mainLightShadowmapResolution = wasRes,
                });
            }

            // #250: the sun's shadows as far as before #202 (300 m, then 500 m; now 1000 m), and without the ships' own
            // sail shadow maps (gone in #265) - what the longer reach costs the main thread in shadow casters
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urpS)
            {
                float wasDist = urpS.shadowDistance, wasBorder = urpS.cascadeBorder;
                Vector2 wasSplit3 = urpS.cascade3Split;
                void Reach(string step, float dist, Vector2 split, float border) => list.Add(new Step
                {
                    name = step,
                    off = () => { urpS.shadowDistance = dist; urpS.cascade3Split = split; urpS.cascadeBorder = border; },
                    on = () => { urpS.shadowDistance = wasDist; urpS.cascade3Split = wasSplit3; urpS.cascadeBorder = wasBorder; },
                });
                Reach("shadowDist300", 300f, new Vector2(0.167f, 0.4f), 0.108f);
                Reach("shadowDist500", 500f, new Vector2(0.1f, 0.24f), 0.2f);
            }

            // PLAN_Perf step 5: SSAO (a renderer feature: needs its own depth-normals pass of the whole scene) off, at half
            // resolution, and MSAA 2× instead of 4× — read through reflection, a diagnostic only
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urpA)
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                var dataList = urpA.GetType().GetField("m_RendererDataList", flags)?.GetValue(urpA) as ScriptableRendererData[];
                ScriptableRendererFeature ssao = null;
                if (dataList != null)
                    foreach (var d in dataList)
                        if (d != null) foreach (var f in d.rendererFeatures) if (f != null && f.GetType().Name.Contains("AmbientOcclusion")) ssao = f;
                if (ssao != null && ssao.isActive)
                {
                    list.Add(new Step { name = "ssao", off = () => ssao.SetActive(false), on = () => ssao.SetActive(true) });
                    var settings = ssao.GetType().GetField("m_Settings", flags)?.GetValue(ssao);
                    var down = settings?.GetType().GetField("Downsample", flags);
                    if (down != null)
                    {
                        bool wasDown = (bool)down.GetValue(settings);
                        list.Add(new Step { name = "ssaoHalf", off = () => down.SetValue(settings, true), on = () => down.SetValue(settings, wasDown) });
                    }
                    // normals rebuilt from the depth instead of a depth-normals pass of the whole scene
                    var src = settings?.GetType().GetField("Source", flags);
                    if (src != null)
                    {
                        object wasSrc = src.GetValue(settings);
                        object depthOnly = System.Enum.ToObject(src.FieldType, 0);
                        list.Add(new Step { name = "ssaoFromDepth", off = () => { src.SetValue(settings, depthOnly); ssao.Create(); }, on = () => { src.SetValue(settings, wasSrc); ssao.Create(); } });
                        var after = settings.GetType().GetField("AfterOpaque", flags);
                        if (after != null)
                        {
                            bool wasAfter = (bool)after.GetValue(settings);
                            list.Add(new Step
                            {
                                name = "ssaoAfterOpaque",
                                off = () => { src.SetValue(settings, depthOnly); after.SetValue(settings, true); ssao.Create(); },
                                on = () => { src.SetValue(settings, wasSrc); after.SetValue(settings, wasAfter); ssao.Create(); },
                            });
                        }
                    }
                }
                int wasMsaa = urpA.msaaSampleCount;
                if (wasMsaa > 2)
                    list.Add(new Step { name = "msaa2", off = () => urpA.msaaSampleCount = 2, on = () => urpA.msaaSampleCount = wasMsaa });
                // the camera's HDR colour buffer the other way: 32 bits (R11G11B10) against 64 (RGBA16F)
                var wasHdr = urpA.hdrColorBufferPrecision;
                var otherHdr = wasHdr == HDRColorBufferPrecision._64Bits ? HDRColorBufferPrecision._32Bits : HDRColorBufferPrecision._64Bits;
                list.Add(new Step { name = otherHdr == HDRColorBufferPrecision._32Bits ? "hdr32" : "hdr64", off = () => urpA.hdrColorBufferPrecision = otherHdr, on = () => urpA.hdrColorBufferPrecision = wasHdr });
            }

            // the sun's soft shadows at Medium instead of the pipeline's High (fewer taps in every lit pixel)
            var sunData = new List<UniversalAdditionalLightData>();
            foreach (var x in lights)
            {
                var ad = x.l.GetComponent<UniversalAdditionalLightData>();
                if (ad != null) sunData.Add(ad);
            }
            if (sunData.Count > 0)
            {
                var wasQ = new SoftShadowQuality[sunData.Count];
                list.Add(new Step
                {
                    name = "softMedium",
                    off = () => { for (int i = 0; i < sunData.Count; i++) { wasQ[i] = sunData[i].softShadowQuality; sunData[i].softShadowQuality = SoftShadowQuality.Medium; } },
                    on = () => { for (int i = 0; i < sunData.Count; i++) sunData[i].softShadowQuality = wasQ[i]; },
                });
            }

            // Sails: their own renderers (Sail_* under each ShipSails)
            var sails = new List<Renderer>();
            foreach (var s in FindObjectsByType<ShipSails>(FindObjectsSortMode.None))
                foreach (var r in s.GetComponentsInChildren<Renderer>())
                    if (r.gameObject.name.StartsWith("Sail_", StringComparison.Ordinal)) sails.Add(r);
            AddRenderers(list, "sails", sails);

            list.Add(new Step { name = "guns", off = () => CannonInstancer.SweepHidden = true, on = () => CannonInstancer.SweepHidden = false });
            // The men on the decks (#236): nobody; at work as in a fight (paused, all of them stand by)
            foreach (var show in new[] { Crew.Sweep.Nobody, Crew.Sweep.Fight })
                list.Add(new Step
                {
                    name = "crew" + show,
                    off = () => Crew.SweepShow = show,
                    on = () =>
                    {
                        foreach (var c in FindObjectsByType<ShipGunCrews>(FindObjectsSortMode.None)) monitor.Note($"[crew] {show}: {c.name} {c.MenShown} figures");
                        foreach (var c in FindObjectsByType<ShipHelmsman>(FindObjectsSortMode.None)) monitor.Note($"[crew] {show}: {c.name} {c.MenShown} helmsmen");
                        foreach (var c in FindObjectsByType<ShipSailCrews>(FindObjectsSortMode.None)) monitor.Note($"[crew] {show}: {c.name} {c.MenShown} men at the sails' ropes");
                        Crew.SweepShow = Crew.Sweep.Game;
                    },
                });
            list.Add(new Step { name = "hullMarks", off = () => HitEffects.SweepHidden = true, on = () => HitEffects.SweepHidden = false });

            // Fires (flames, their smoke, embers, burn marks) and the guns' smoke: what grows as a battle goes on
            var fires = new List<Renderer>();
            foreach (var f in FindObjectsByType<ShipFire>(FindObjectsSortMode.None))
                foreach (var r in f.GetComponentsInChildren<Renderer>())
                    if (r.gameObject.name.StartsWith("Fire ", StringComparison.Ordinal) || r.gameObject.name == "Burn Mark") fires.Add(r);
            AddRenderers(list, "fires", fires);
            var gunSmoke = GunSmoke.Instance;
            if (gunSmoke != null)
            {
                AddRenderers(list, "gunSmoke", new List<Renderer>(gunSmoke.GetComponentsInChildren<Renderer>()));
                list.Add(new Step { name = "powderSmoke", off = () => gunSmoke.ShowPowderSmoke = false, on = () => gunSmoke.ShowPowderSmoke = true });
                // #291: the smoke in the sea's mirror (its own pass over the sprites)
                int mirrorWas = GameSettings.SmokeMirror;
                list.Add(new Step { name = "smokeMirrorOff", off = () => GameSettings.SmokeMirrorForSweep(GameSettings.SmokeMirrorOff), on = () => GameSettings.SmokeMirrorForSweep(mirrorWas) });
            }

            // The islands (2026-12-10: the 4097 heightmap, M19.17, and the flora — their share was not measured)
            var land = SailingGame.World.IslandMap.Instance != null ? SailingGame.World.IslandMap.Instance.Land : null;
            if (land != null)
            {
                list.Add(new Step { name = "terrain", off = () => land.Drawn = false, on = () => land.Drawn = true });
                var whole = land.Whole;
                if (whole != null && whole.drawInstanced) list.Add(new Step { name = "terrainClassic", off = () => whole.drawInstanced = false, on = () => whole.drawInstanced = true });
                bool casts = land.Casts;
                list.Add(new Step { name = "terrainShadows", off = () => land.Casts = false, on = () => land.Casts = casts });
                // M19.24 (2026-12-10): the terrain shader's new parts, each behind a branch on its material value
                var tm = land.Material;
                void Prop(string step, string prop, Vector4 offValue)
                {
                    if (tm == null || !tm.HasProperty(prop)) return;
                    Vector4 was = tm.GetVector(prop);
                    list.Add(new Step { name = step, off = () => tm.SetVector(prop, offValue), on = () => tm.SetVector(prop, was) });
                }
                if (tm != null && tm.HasProperty("_Parallax")) { var pw = tm.GetVector("_Parallax"); Prop("terrainParallax", "_Parallax", new Vector4(0f, 0f, pw.z, pw.w)); }
                Prop("terrainForeignRock", "_Foreign", Vector4.zero);
                Prop("terrainCanopyShade", "_CanopyShade", new Vector4(0f, 0f, 0f, 1e6f));
                Prop("terrainEco", "_Eco", Vector4.zero);   // M19.29: off = no dry / wet tint of the ground
                Prop("terrainFarCut", "_FarCut", Vector4.zero);   // off = all layers and projections at every distance
                // M19.26: off = the sea floor drawn everywhere, also where the sea hides it
                Vector4 cut = Shader.GetGlobalVector("_SeabedCut");
                if (cut.x > 0f)
                    list.Add(new Step { name = "terrainSeabedCut", off = () => Shader.SetGlobalVector("_SeabedCut", new Vector4(cut.x, cut.y, 0f, 0f)), on = () => Shader.SetGlobalVector("_SeabedCut", cut) });
            }
            // #371 (-sweepRock): "full" is without the new rock, a step is with it
            if (SailingGame.World.RockSkin.Bench)
                list.Add(new Step
                {
                    name = "withRock",
                    off = () => SailingGame.World.RockSkin.Hidden = false,
                    on = () => SailingGame.World.RockSkin.Hidden = true
                });
            list.Add(new Step { name = "flora", off = () => SailingGame.World.IslandFlora.SweepHidden = true, on = () => SailingGame.World.IslandFlora.SweepHidden = false });
            list.Add(new Step { name = "floraImpostors", off = () => SailingGame.World.IslandFlora.SweepImpostorsHidden = true, on = () => SailingGame.World.IslandFlora.SweepImpostorsHidden = false });
            list.Add(new Step { name = "floraShadows", off = () => SailingGame.World.IslandFlora.SweepNoShadows = true, on = () => SailingGame.World.IslandFlora.SweepNoShadows = false });

            AddFloraParts(list);

            // The ships themselves: every other renderer under a hull (hull, decks, rigging, props)
            var hulls = new List<Renderer>();
            foreach (var h in FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
                foreach (var r in h.GetComponentsInChildren<Renderer>())
                    if (!sails.Contains(r) && !fires.Contains(r) && !(r is ParticleSystemRenderer)) hulls.Add(r);
            AddRenderers(list, "shipModels", hulls);

            var ocean = new List<Renderer>();
            foreach (var o in FindObjectsByType<OceanSurface>(FindObjectsSortMode.None))
                ocean.AddRange(o.GetComponents<Renderer>()); // its pieces follow its renderer (OceanSurface.SyncPieces)
            AddRenderers(list, "ocean", ocean);
            // M8.5: off = every pixel of the sea takes the foam noises, the wake's taps and the shadow's taps again
            list.Add(new Step { name = "oceanSkips", off = () => Shader.SetGlobalFloat("_OceanNoSkip", 1f), on = () => Shader.SetGlobalFloat("_OceanNoSkip", 0f) });
            // #165: the ships in the sea's mirror — off, and as their shape only — against the current level (SSR by default)
            list.Add(new Step { name = "shipMirrorOff", off = () => GameSettings.ApplyShipMirror(0), on = () => GameSettings.ApplyShipMirror(GameSettings.ShipMirror) });
            list.Add(new Step { name = "shipMirrorShape", off = () => GameSettings.ApplyShipMirror(1), on = () => GameSettings.ApplyShipMirror(GameSettings.ShipMirror) });
            // #169: the islands' the same way
            list.Add(new Step { name = "islandMirrorOff", off = () => GameSettings.ApplyIslandMirror(0), on = () => GameSettings.ApplyIslandMirror(GameSettings.IslandMirror) });
            list.Add(new Step { name = "islandMirrorShape", off = () => GameSettings.ApplyIslandMirror(1), on = () => GameSettings.ApplyIslandMirror(GameSettings.IslandMirror) });
            // #307: the career's far islands, whole and by parts
            void Far(string step, Action<bool> set) => list.Add(new Step { name = step, off = () => set(true), on = () => set(false) });
            // #358: the ground's finer mesh, % of the screen's height it may err by, against the preset's: a patch changes its mesh in a frame
            foreach (int tenths in new[] { 6, 4, 2 })
                Far("landMesh0" + tenths, v => { SailingGame.World.IslandMap.MeshErrorTry = v ? tenths * 0.1f : 0f; SailingGame.World.IslandMap.Instance?.ApplyPixelError(); });
            Far("farIslesOff", v => SailingGame.World.FarIslands.SweepHidden = SailingGame.World.FarIslands.SweepNoShade = v);
            Far("farIslesModelsOff", v => SailingGame.World.FarIslands.SweepNoModels = v);
            Far("farIslesWoodsOld", v => (SailingGame.World.IslandFlora.WoodsFrom, SailingGame.World.IslandFlora.WoodsFull) = v ? (5500f, 4500f) : (6000f, 3000f));   // #358: the trees' end as it was
            Far("farIslesEdgeOff", v => SailingGame.World.FarIslands.SweepNoEdge = v);
            Far("farIslesMirrorOff", v => SailingGame.World.FarIslands.SweepNoMirror = v);
            Far("farIslesFlipUnread", v => SailingGame.World.FarIslands.SweepFlipUnread = v);   // drawn, but the sea does not read it
            bool nearIslandModels = SeaMirrorTuning.NearIslandModels;
            if (SailingGame.UI.CareerVoyage.Active && nearIslandModels)
                Far("nearIslandMirrorModels", v => SeaMirrorTuning.SetNearIslandModels(!v));
            Far("farIslesShoalsOff", v => SailingGame.World.FarIslands.SweepNoShoals = v);
            Far("farIslesVapourOff", v => SailingGame.World.FarIslands.SweepNoVapour = v);
            if (SailingGame.UI.CareerVoyage.Active)   // #328: what the career's clock costs a frame, with the time going (ClockBench)
            {
                Far("clockAllOff", v => SailingGame.UI.CareerVoyage.SweepStill = SailingGame.Wind.WindSystem.SweepStill = SeaReach.SweepOff = v);
                Far("clockSkyOff", v => WeatherSky.SweepStill = v);
                Far("clockWeatherOff", v => SailingGame.UI.CareerVoyage.SweepStill = v);
                Far("clockWavesOff", v => SailingGame.Wind.WindSystem.SweepStill = v);
                Far("clockReachOff", v => SeaReach.SweepOff = v);
            }
            Far("farIslesPlane8km", v => SailingGame.World.FarIslands.SweepNearPlane = v);
            // #294: all three mirrors off at once, their buffer's passes too
            int smokeMirror = GameSettings.SmokeMirror;
            list.Add(new Step
            {
                name = "mirrorsAllOff",
                off = () => { GameSettings.ApplyShipMirror(0); GameSettings.ApplyIslandMirror(0); GameSettings.SmokeMirrorForSweep(0); SeaMirrorTuning.On = false; },
                on = () => { GameSettings.ApplyShipMirror(GameSettings.ShipMirror); GameSettings.ApplyIslandMirror(GameSettings.IslandMirror); GameSettings.SmokeMirrorForSweep(smokeMirror); SeaMirrorTuning.On = true; },
            });
            // #294: the mirror's fineness, one value at a time against the picked ones
            void Fine(string step, Func<float> get, Action<float> set, float value)
            {
                float was = 0f;
                list.Add(new Step { name = step, off = () => { was = get(); set(value); }, on = () => set(was) });
            }
            foreach (int n in new[] { 2, 3, 4 }) Fine("mirrorDivisor" + n, () => SeaMirrorTuning.Divisor, v => SeaMirrorTuning.Divisor = (int)v, n);
            foreach (int n in new[] { 1, 2, 4 }) Fine("mirrorMesh" + n, () => SeaMirrorTuning.MeshStep, v => SeaMirrorTuning.MeshStep = (int)v, n);
            foreach (int n in new[] { 0, 3 }) Fine("mirrorLandMip" + n, () => SeaMirrorTuning.Detail(0), v => SeaMirrorTuning.SetDetail(0, v), n);
            foreach (int n in new[] { 16, 80 }) Fine("mirrorLandSteps" + n, () => SeaMirrorTuning.Detail(1), v => SeaMirrorTuning.SetDetail(1, v), n);
            foreach (int n in new[] { 8, 20 }) Fine("mirrorShipSteps" + n, () => SeaMirrorTuning.Detail(2), v => SeaMirrorTuning.SetDetail(2, v), n);
            Fine("mirrorSteadyOff", () => SeaMirrorTuning.Steady ? 1f : 0f, v => SeaMirrorTuning.Steady = v > 0.5f, 0f);

            var particles = new List<Renderer>();
            foreach (var r in FindObjectsByType<ParticleSystemRenderer>(FindObjectsSortMode.None))
                if (!fires.Contains(r) && (GunSmoke.Instance == null || !r.transform.IsChildOf(GunSmoke.Instance.transform))) particles.Add(r);
            AddRenderers(list, "particles", particles);
            // #250: the spars and standing rigging of the ships past 150 m, gone altogether: the most that drawing them as
            // one mesh a ship could save
            var eye = Camera.main;
            var spars = new List<Renderer>();
            if (eye != null)
                foreach (var h in FindObjectsByType<ShipHull>(FindObjectsSortMode.None))
                {
                    if ((h.transform.position - eye.transform.position).magnitude < 150f) continue;
                    foreach (var r in h.GetComponentsInChildren<MeshRenderer>())
                        if (Array.Exists(SparNames, n => r.name.StartsWith(n, StringComparison.Ordinal))) spars.Add(r);
                }
            AddRenderers(list, "farSpars", spars);
            return list;
        }

        static readonly string[] SparNames = { "Yard", "Mast", "Cap", "Crosstrees", "Top", "Bowsprit", "Shrouds", "Stays", "Gaff", "Boom" };

        void AddRenderers(List<Step> list, string name, List<Renderer> renderers)
        {
            if (renderers.Count == 0) return;
            list.Add(new Step
            {
                name = $"{name}({renderers.Count})",
                off = () =>
                {
                    turnedOff.Clear();
                    foreach (var r in renderers)
                        if (r != null && r.enabled) { r.enabled = false; turnedOff.Add(r); }
                },
                on = () =>
                {
                    foreach (var r in turnedOff) if (r != null) r.enabled = true;
                    turnedOff.Clear();
                },
            });
        }
    }
}
