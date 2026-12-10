using SailingGame.AI;
using SailingGame.Weather;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// Debug: F11 opens the weather window (the game goes on, so a change is seen at once). Since 2026-12-10 (the
    /// user): the pre-battle menu's two dials (time of day; clouds and wind), then every number finely — the sun's
    /// hour, the wind (direction, speed, drift, gusts, puffs), the clouds (coverage, cumulonimbus, their size, anvils,
    /// the sun kept, life speed). A change in a battle marks its record (BattleRecorder.WeatherEdited): such battles stay
    /// out of the AI's knowledge. Made by itself at start. MECHANICS.md M17.2.
    /// </summary>
    public class WeatherOverlay : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }

        /// <summary>A text field of the window has the keyboard: the ship's keys must not hear the typing.</summary>
        public static bool Typing => IsOpen && GUIUtility.keyboardControl != 0;

        /// <summary>The window on the screen (GUI coordinates, after the scale).</summary>
        static Rect window, rainWindow;

        readonly WeatherDials dials = new WeatherDials();
        float height = 700f;   // of the window (unscaled), from the last drawing

        // The sun and the clouds re-bake the sky: applied at most every Step s; the battle's record is marked once
        // nothing has moved for Settle s
        float pendingHour = -1f;
        bool cloudsPending;
        CloudLook pendingLook;
        float lastApply = -10f, lastEdit = -10f;
        string toRecord;
        const float Step = 0.2f, Settle = 0.5f;

        GUIStyle text, bold, title, button;
        readonly FrameTiming[] timing = new FrameTiming[1];
        float gpuMs;

        const float W = 720f, Pad = 12f, Lh = 22f, LabelW = 96f, ValueW = 90f;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.9f), Gold = new Color(1f, 0.85f, 0.45f),
                              Dim = new Color(0.55f, 0.6f, 0.66f), PanelBack = new Color(0.10f, 0.11f, 0.14f, 1f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<WeatherOverlay>() != null) return;
            var go = new GameObject("Weather Overlay");
            DontDestroyOnLoad(go);
            go.AddComponent<WeatherOverlay>();
        }

        /// <summary>True when the mouse (Input System position: origin at the bottom left) is over the window.</summary>
        public static bool Blocks(Vector2 mouseScreen) =>
            IsOpen && (window.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y)) ||
                       rainWindow.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y)));

        void Update()
        {
            var w = WeatherSystem.Instance;
            var kb = Keyboard.current;
            if (kb != null && kb.f11Key.wasPressedThisFrame)
            {
                IsOpen = !IsOpen;
                GUIUtility.keyboardControl = 0;
            }
            var rain = RainEffect.Instance;
            if (IsOpen && rain != null) rain.PollInfo();
            if (WeatherClouds.Instance != null) WeatherClouds.Instance.wantRainView = IsOpen && showRainMap;
            if (w == null) return;
            float now = Time.unscaledTime;
            if (now - lastApply >= Step)
            {
                if (pendingHour >= 0f) { w.SetSolarHour(pendingHour); pendingHour = -1f; lastApply = now; }
                if (cloudsPending) { w.TuneClouds(pendingLook); cloudsPending = false; lastApply = now; }
            }
            if (toRecord != null && pendingHour < 0f && !cloudsPending && now - lastEdit >= Settle)
            {
                Record(w, toRecord);
                toRecord = null;
            }
        }

        void OnDisable() => IsOpen = false;

        // ------------------------------------------------------------------ drawing

        void OnGUI()
        {
            if (!IsOpen) return;
            float k = Mathf.Clamp(Screen.height / 1080f, 0.6f, 1.5f);
            k = Mathf.Min(k, (Screen.height - 20f) / height);   // the whole window on the screen
            if (text == null)
            {
                text = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                title = new GUIStyle(bold) { fontSize = 16 };
                button = new GUIStyle(GUI.skin.button) { fontSize = 13, padding = new RectOffset(8, 8, 2, 2) };
            }
            float x0 = 16f, y0 = Mathf.Max(10f, Mathf.Min(130f, Screen.height - height * k - 10f));   // below the controls hint
            window = new Rect(x0, y0, W * k, height * k);
            var keep = GUI.color;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3(x0, y0, 0f), Quaternion.identity, new Vector3(k, k, 1f));
            GUI.color = Back;
            GUI.DrawTexture(new Rect(0f, 0f, W, height), HudIcons.White);
            GUI.color = Color.white;
            height = Draw(WeatherSystem.Instance, Pad, Pad, W - 2f * Pad) + Pad;
            if (RainEffect.Instance != null)
            {
                // The rain: a panel of its own beside the window
                float rx = W + 8f;
                rainWindow = new Rect(x0 + rx * k, y0, RainW * k, rainHeight * k);
                Fill(new Rect(rx, 0f, RainW, rainHeight), Back);
                GUI.color = Color.white;
                rainHeight = DrawRain(RainEffect.Instance, rx + Pad, Pad, RainW - 2f * Pad) + Pad;
            }
            GUI.matrix = oldMatrix;
            GUI.color = keep;
        }

        bool showRainMap = true;
        float rainHeight = 400f;
        const float RainW = 400f;

        /// <summary>The rain's panel: its mode, knobs, map and what it costs (only a look: the battle's record is not
        /// marked). MECHANICS.md M17.9.</summary>
        float DrawRain(RainEffect r, float x, float y, float width)
        {
            Label(new Rect(x, y, width, Lh * 1.2f), "RAIN", title, Color.white);
            y += Lh * 1.4f;
            bool Button(int i, int n, bool on, string name)
            {
                float bw = (width - 4f * (n - 1)) / n;
                GUI.color = on ? Gold : Color.white;
                bool hit = GUI.Button(new Rect(x + i * (bw + 4f), y, bw, Lh), name, button);
                GUI.color = Color.white;
                return hit;
            }
            for (int i = 0; i < 4; i++)
                if (Button(i, 4, (int)r.mode == i, ((RainMode)i).ToString())) r.mode = (RainMode)i;
            y += Lh + 4f;
            if (Button(0, 3, r.weakOn, "Weak")) r.weakOn = !r.weakOn;
            if (Button(1, 3, r.heavyOn, "Heavy")) r.heavyOn = !r.heavyOn;
            if (Button(2, 3, r.weakVirgaOn, "W.virga")) r.weakVirgaOn = !r.weakVirgaOn;
            y += Lh + 4f;
            if (Button(0, 4, r.streaksOn, "Streaks")) r.streaksOn = !r.streaksOn;
            if (Button(1, 4, r.dropsOn, "Drops")) r.dropsOn = !r.dropsOn;
            if (Button(2, 4, r.seaOn, "Sea")) r.seaOn = !r.seaOn;
            if (Button(3, 4, r.far, "Far")) r.far = !r.far;
            y += Lh + 4f;
            if (Button(0, 3, r.show, r.show ? "Rain drawn" : "Rain hidden") && !r.Measuring) r.show = !r.show;
            if (Button(1, 3, showRainMap, "Map")) showRainMap = !showRainMap;
            if (Button(2, 3, r.Measuring, "Measure cost") && r.On) r.MeasureCost();
            y += Lh + 4f;
            if (Button(0, 4, r.quarter, "1/4 res")) r.quarter = !r.quarter;
            if (Button(1, 4, r.skipDry, "Skip dry")) r.skipDry = !r.skipDry;
            if (Button(2, 4, r.fewSteps, "24 steps")) r.fewSteps = !r.fewSteps;
            if (Button(3, 4, r.Measuring, "Measure 3") && r.On) r.MeasureCheaper();
            y += Lh + 4f;

            void Line(string s, Color c) { Label(new Rect(x, y, width, Lh), s, text, c); y += Lh; }
            var clouds = WeatherClouds.Instance;
            if (r.mode == RainMode.None && !r.far) Line("No rain", Dim);
            else if (clouds == null || !clouds.RainReady) Line(r.show ? "No clouds to rain from" : "Hidden", new Color(1f, 0.6f, 0.5f));
            else if (r.InfoReady)
            {
                Line(r.HereKm <= 0f ? "Here: dry" : System.FormattableString.Invariant($"Here: rain, one sees {Mathf.Min(r.HereKm, 100f):F1} km"), Color.white);
                Line(r.Nearest < 0f ? "Heavy rain: none within 40 km" : System.FormattableString.Invariant(
                         $"Heavy rain: nearest {r.Nearest:F1} km, {r.NearestBearing:F0}° {SunPosition.Compass(r.NearestBearing)}"), Color.white);
                Line(System.FormattableString.Invariant($"Rain under {r.CloudsWithRain * 100f:F0}% of the clouds"), Dim);
                Line(System.FormattableString.Invariant($"Of the sea ±40 km: rain {r.SeaWeak * 100f:F0}%, heavy {r.SeaHeavy * 100f:F1}%"), Dim);
            }
            else Line("…", Dim);
            Line(System.FormattableString.Invariant($"GPU frame {gpuMs:F2} ms"), Dim);
            foreach (string cost in r.Report) Line(cost, Gold);

            string Km(float v) => v < 2f ? $"{v * 1000f:F0} m" : $"{v:F1} km";
            Section(x, ref y, width, "SEEN THROUGH IT");
            Tuned(x, ref y, width, "Weak", ref r.seeWeak, 2f, 100f, Km);
            Tuned(x, ref y, width, "Medium", ref r.seeMedium, 0.8f, 20f, Km);
            Tuned(x, ref y, width, "Strong", ref r.seeStrong, 0.4f, 12f, Km);
            Tuned(x, ref y, width, "Wall", ref r.seeWall, 0.2f, 8f, Km);
            Section(x, ref y, width, "LOOK");
            if (r.mode != RainMode.None)
            {
                Tuned(x, ref y, width, "Weak share", ref r.weakShare[(int)r.mode], 0f, 1f, v => $"{v * 100f:F0}% map");
                Tuned(x, ref y, width, "Showers", ref r.showers[(int)r.mode], 0f, 0.5f, v => $"{v * 100f:F0}% map");
            }
            Tuned(x, ref y, width, "Darkness", ref r.dark, -1f, 1f, v => $"{v * 100f:F0}%");
            Tuned(x, ref y, width, "Virga", ref r.virga, -1f, 1f, v => $"{v * 100f:F0}%");
            Tuned(x, ref y, width, "Streaks", ref r.streaks, 0f, 3f, v => $"{v * 100f:F0}%");
            Tuned(x, ref y, width, "Streak width", ref r.streakWidth, 0.2f, 5f, v => $"×{v:F1}");
            Tuned(x, ref y, width, "Fall speed", ref r.fallSpeed, 0f, 100f, v => $"{v:F0} m/s");
            Tuned(x, ref y, width, "Drops", ref r.dropAmount, 0f, 3f, v => $"{v * 100f:F0}%");
            Tuned(x, ref y, width, "Uneven", ref r.uneven, 0f, 1.5f, v => $"{v * 100f:F0}%");
            Tuned(x, ref y, width, "Rain shadow", ref r.shade, 0f, 1f, v => $"{v * 100f:F0}%");
            Tuned(x, ref y, width, "Sea duller", ref r.seaDull, 0f, 1f, v => $"{v * 100f:F0}%");
            Tuned(x, ref y, width, "Slant", ref r.slant, 0f, 70f, v => $"{v:F0}°");
            Tuned(x, ref y, width, "Bend", ref r.bend, 0f, 3f, v => $"{v * 100f:F0}%");

            if (showRainMap && clouds != null && clouds.RainReady && clouds.RainView != null)
            {
                y += 4f;
                float side = Mathf.Min(width, 260f);
                var box = new Rect(x, y, side, side);
                GUI.color = Color.white;
                GUI.DrawTexture(box, clouds.RainView, ScaleMode.StretchToFill, false);
                // The camera, and where it looks
                var cam = Camera.main;
                if (cam != null)
                {
                    Vector4 at = clouds.NearRect;
                    Vector3 p = cam.transform.position, fwd = cam.transform.forward;
                    var mid = new Vector2(box.x + (p.x - at.x) * at.z * side, box.yMax - (p.z - at.y) * at.z * side);
                    var dir = new Vector2(fwd.x, -fwd.z).normalized;
                    for (int i = 0; i < 6; i++) Fill(new Rect(mid.x + dir.x * i * 4f - 1.5f, mid.y + dir.y * i * 4f - 1.5f, 3f, 3f), Color.white);
                }
                y += side;
                Line("±40 km, north up: grey cloud · blue weak · yellow–red heavy", Dim);
            }
            return y;
        }

        /// <summary>Lays the window out from (x, y); returns the bottom.</summary>
        float Draw(WeatherSystem ws, float x, float y, float width)
        {
            Label(new Rect(x, y, width, Lh * 1.2f), "WEATHER  ·  F11", title, Color.white);
            y += Lh * 1.4f;
            var db = ws != null ? ws.database : null;
            if (ws == null || db == null || ws.Selection.state == null)
            {
                Label(new Rect(x, y, width, Lh), ws == null ? "No WeatherSystem in the scene (rebuild it)" : db == null ? "No WeatherDatabase" : "No weather yet", text, Dim);
                return y + Lh;
            }

            // Now
            var s = ws.Snapshot;
            Label(new Rect(x, y, width, Lh), $"{ws.Selection}   ·   seed {ws.Seed}", bold, Gold);
            y += Lh;
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                bool apart = Mathf.Abs(Mathf.DeltaAngle(wind.baseDirection, s.windDirection)) > 0.5f || Mathf.Abs(wind.baseSpeed - s.windSpeed) > 0.05f;
                Label(new Rect(x, y, width, Lh), System.FormattableString.Invariant(
                          $"live wind {wind.Speed:F1} m/s from {From(wind.Direction):F0}°") + (apart ? "   ·   off the weather (, . keys)" : ""),
                      text, apart ? new Color(1f, 0.6f, 0.5f) : Dim);
                y += Lh;
            }
            Label(new Rect(x, y, width, Lh), System.FormattableString.Invariant(
                      $"sun {s.sunElevation:F1}° · bearing {s.sunAzimuth:F0}° ({SunPosition.Compass(s.sunAzimuth)}) · haze {s.turbidity:F1}   ·   post {s.grade.Clamped()}"),
                  text, Dim);
            y += Lh * 1.3f;

            // The menu's dials: a click applies at once (time — the sun to its base place; clouds and wind — the
            // weather again with this seed, the clouds blend over their transition)
            var sel = ws.Selection;
            dials.time = sel.time; dials.state = sel.state; dials.cloudsChoice = sel.cloudiness;
            // The ring shows the rain there is (a battle's or the RAIN panel's), or a fog chosen on it
            var rain = RainEffect.Instance;
            var fell = rain != null ? rain.mode : RainMode.None;
            if (PrecipitationRules.Rain(dials.precipitation) != fell) dials.precipitation = PrecipitationRules.Of(fell);
            if (fell == RainMode.None) dials.FitPrecipitation();   // the weather may have changed outside the dials
            float pw = (width - Pad) * 0.5f;
            var p1 = new Rect(x, y, pw, 300f);
            var p2 = new Rect(x + pw + Pad, y, pw, 300f);
            Fill(p1, PanelBack); Fill(p2, PanelBack);
            dials.TimeDial(p1, db);
            dials.WeatherDial(p2, db);
            if (dials.Changed)
            {
                dials.Changed = false;
                if (rain != null) rain.mode = PrecipitationRules.Rain(dials.precipitation);
                if (dials.time != sel.time && dials.time != null)
                {
                    pendingHour = -1f;
                    ws.SetTime(dials.time);
                    Record(ws, "time " + dials.time.displayName);
                }
                if (dials.state != sel.state || dials.cloudsChoice != sel.cloudiness)
                {
                    var next = sel;
                    next.state = dials.state;
                    next.cloudiness = dials.cloudsChoice;
                    ws.Apply(next, ws.Seed, keepSun: true);
                    cloudsPending = false;
                    Record(ws, "weather");
                }
            }
            y += 300f + Lh * 0.6f;

            // The sun, finely: a solar hour between this biome's sunrise and sunset (the sun keeps to its real path)
            Section(x, ref y, width, "SUN");
            if (sel.biome != null)
            {
                SunPosition.Daylight(sel.biome.latitude, sel.biome.solarDeclination, out float rise, out float set);
                float shown = pendingHour >= 0f ? pendingHour : s.solarHour;
                float v = Slider(x, ref y, width, "Solar hour", shown, rise + 0.02f, set - 0.02f, SunPosition.Clock(shown));
                if (Mathf.Abs(v - shown) > 1e-4f) { pendingHour = v; Edited("sun"); }
            }

            // The wind: its mean and how restless it is (the state's numbers until the next weather)
            Section(x, ref y, width, "WIND");
            var tune = s;
            bool windMoved = false;
            float from = From(s.windDirection);
            float f2 = Slider(x, ref y, width, "From", from, 0f, 360f, System.FormattableString.Invariant($"{from:F0}° {SunPosition.Compass(from)}"));
            if (Mathf.Abs(f2 - from) > 0.01f) { tune.windDirection = Mathf.Repeat(f2 + 180f, 360f); windMoved = true; }
            windMoved |= Tuned(x, ref y, width, "Speed", ref tune.windSpeed, 0f, 25f, v => $"{v:F1} m/s");
            windMoved |= Tuned(x, ref y, width, "Drift ±", ref tune.directionDrift, 0f, 45f, v => $"{v:F0}°");
            windMoved |= Tuned(x, ref y, width, "Gusts", ref tune.gustStrength, 0f, 0.6f, v => $"{v * 100f:F0}%");
            windMoved |= Tuned(x, ref y, width, "Puffs", ref tune.puffStrength, 0f, 1f, v => $"+{v * 100f:F0}%");
            windMoved |= Tuned(x, ref y, width, "Puff share", ref tune.puffCoverage, 0f, 1f, v => $"{v * 100f:F0}% sea");
            if (windMoved) { ws.TuneWind(tune); Edited("wind"); }

            // The clouds: how many of each kind (the cloudiness level's until the next weather)
            Section(x, ref y, width, "CLOUDS");
            var look = cloudsPending ? pendingLook : s.clouds;
            bool lookMoved = false;
            lookMoved |= Tuned(x, ref y, width, "Cover", ref look.coverage, 0f, 1f, v => $"{v * 100f:F0}%");
            lookMoved |= Tuned(x, ref y, width, "Storms", ref look.storms, 0f, 8f, v => $"{v:F1} / 80 km");
            lookMoved |= Tuned(x, ref y, width, "Storm size", ref look.stormSize, 0f, 1f, v => $"{v * 100f:F0}%");
            lookMoved |= Tuned(x, ref y, width, "Anvils", ref look.anvils, 0f, 3f, v => $"{v:F1} / 80 km");
            lookMoved |= Tuned(x, ref y, width, "Sun kept", ref look.sunKeep, 0f, 1f, v => $"{v * 100f:F0}%");
            if (lookMoved) { pendingLook = look; cloudsPending = true; Edited("clouds"); }
            var shafts = SunShafts.Instance;   // a look only: the battle's record is not marked
            if (shafts != null) Tuned(x, ref y, width, "Sun shafts", ref shafts.amount, 0f, 3f, v => $"×{v:F2}");
            var c = WeatherClouds.Instance;
            if (c != null)
            {
                Tuned(x, ref y, width, "Life ×", ref c.lifeSpeed, 0f, 40f, v => $"×{v:F0}");
                y = CloudsDebug(c, x, y, width);
            }
            return y;
        }

        /// <summary>
        /// The clouds on / off and frozen, the GPU time to compare (the passes' timers: TEMPORARY, the clouds' round).
        /// </summary>
        float CloudsDebug(WeatherClouds c, float x, float y, float width)
        {
            if (Event.current.type == EventType.Repaint)
            {
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timing) > 0 && timing[0].gpuFrameTime > 0)
                    gpuMs = Mathf.Lerp(gpuMs, (float)timing[0].gpuFrameTime, gpuMs > 0f ? 0.05f : 1f);
            }
            y += 4f;
            Label(new Rect(x, y, width, Lh), System.FormattableString.Invariant($"GPU frame {gpuMs:F2} ms   ·   {CloudGpuTimers.Line}"), text, Dim);
            y += Lh + 2f;
            float bw = (width - 4f) / 2f;
            bool Toggle(int i, bool on, string yes, string no)
            {
                GUI.color = on ? Gold : Color.white;
                bool hit = GUI.Button(new Rect(x + i * (bw + 4f), y, bw, Lh), on ? yes : no, button);
                GUI.color = Color.white;
                return hit;
            }
            if (Toggle(0, c.show, "Clouds on", "Clouds off")) c.show = !c.show;
            if (Toggle(1, c.probeFreeze, "Clouds frozen", "Clouds moving")) c.probeFreeze = !c.probeFreeze;
            return y + Lh + 4f;
        }

        void Section(float x, ref float y, float width, string name)
        {
            y += 4f;
            Label(new Rect(x, y, width, Lh), name, bold, Gold);
            y += Lh;
        }

        float Slider(float x, ref float y, float width, string name, float v, float lo, float hi, string shown)
        {
            Label(new Rect(x, y, LabelW, Lh), name, text, Dim);
            Label(new Rect(x + width - ValueW, y, ValueW, Lh), shown, text, Color.white);
            GUI.color = Color.white;
            v = GUI.HorizontalSlider(new Rect(x + LabelW, y + Lh * 0.3f, width - LabelW - ValueW - 8f, Lh), v, lo, hi);
            y += Lh + 2f;
            return v;
        }

        bool Tuned(float x, ref float y, float width, string name, ref float v, float lo, float hi, System.Func<float, string> shown)
        {
            float n = Slider(x, ref y, width, name, v, lo, hi, shown(v));
            if (Mathf.Abs(n - v) < 1e-5f) return false;
            v = n;
            return true;
        }

        void Edited(string what)
        {
            lastEdit = Time.unscaledTime;
            toRecord = toRecord == null || toRecord == what ? what : "tune";
        }

        /// <summary>The log line, and the battle's record marked (weather changed by hand).</summary>
        void Record(WeatherSystem ws, string how)
        {
            var wind = WindSystem.Instance;
            var s = ws.Snapshot;
            Debug.Log(System.FormattableString.Invariant($"[Weather] overlay {how}: {ws.Selection} (seed {ws.Seed})") +
                      (wind != null ? System.FormattableString.Invariant($", wind {wind.baseSpeed:F1} m/s from {From(wind.baseDirection):F0}°") : "") +
                      System.FormattableString.Invariant($", sun {s.sunElevation:F1}° at {s.sunAzimuth:F0}° ({SunPosition.Clock(s.solarHour)} solar), clouds {s.clouds}"));
            BattleRecorder.Instance?.WeatherEdited();
        }

        static void Fill(Rect r, Color c)
        {
            var back = GUI.color; GUI.color = c;
            GUI.DrawTexture(r, HudIcons.White);
            GUI.color = back;
        }

        static void Label(Rect r, string s, GUIStyle style, Color c)
        {
            GUI.color = c;
            GUI.Label(r, s, style);
        }

        /// <summary>Where the wind comes FROM (what a sailor says), from the direction it blows toward.</summary>
        static float From(float toward) => Mathf.Repeat(toward + 180f, 360f);
    }
}
