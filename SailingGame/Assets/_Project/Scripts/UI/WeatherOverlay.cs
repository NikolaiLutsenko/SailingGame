using SailingGame.AI;
using SailingGame.Weather;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// Debug: F11 opens a small weather window (the game goes on, so a change is seen at once). It shows the weather
    /// now (choice, seed, snapshot, the live wind) and picks a new one: every asset of the database, the ones the rules
    /// do not allow dimmed but clickable (the resolver fixes them and says so). A change in a battle marks its record
    /// (BattleRecorder.WeatherEdited): such battles stay out of the AI's knowledge. Made by itself at start.
    /// </summary>
    public class WeatherOverlay : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }

        /// <summary>A text field of the window has the keyboard: the ship's keys must not hear the typing.</summary>
        public static bool Typing => IsOpen && GUIUtility.keyboardControl != 0;

        static Rect window;

        WeatherSelection choice;
        string seedText = "";
        string lastFix;   // what the last Apply had to fix (shown until the next one)
        float height = -1f;   // of the window, from the last drawing (-1: measure first)
        // The sun slider: the hour asked for, applied at most every SunStep s (each one re-bakes the sky and the light);
        // the battle's record is marked once the sun has stood still for SunSettle s
        float pendingHour = -1f, lastSunApply = -10f;
        bool sunToRecord;
        const float SunStep = 0.2f, SunSettle = 0.5f;
        GUIStyle text, bold, title, button;

        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.9f), Gold = new Color(1f, 0.85f, 0.45f),
                              Dim = new Color(0.55f, 0.6f, 0.66f), Off = new Color(1f, 1f, 1f, 0.4f),
                              Warn = new Color(1f, 0.75f, 0.35f);
        static readonly System.Random seeds = new System.Random();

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
            IsOpen && window.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y));

        void Update()
        {
            var w = WeatherSystem.Instance;
            var kb = Keyboard.current;
            if (kb != null && kb.f11Key.wasPressedThisFrame)
            {
                IsOpen = !IsOpen;
                GUIUtility.keyboardControl = 0;
                height = -1f;
                lastFix = null;
                if (IsOpen && w != null) { choice = w.Selection; seedText = w.Seed.ToString(); }
            }
            if (w == null) return;
            float now = Time.unscaledTime;
            if (pendingHour >= 0f && now - lastSunApply >= SunStep)
            {
                w.SetSolarHour(pendingHour);
                pendingHour = -1f;
                lastSunApply = now;
                sunToRecord = true;
            }
            if (sunToRecord && pendingHour < 0f && now - lastSunApply >= SunSettle)
            {
                sunToRecord = false;
                Record(w, "sun");
            }
        }

        void OnDisable() => IsOpen = false;

        // ------------------------------------------------------------------ drawing

        void Probe(ref float x, float y, float w, float h, string name, ref bool on)
        {
            GUI.color = on ? Gold : Color.white;
            if (GUI.Button(new Rect(x, y, w, h), $"{name} {(on ? "on" : "off")}", button)) on = !on;
            x += w + 6f;
        }

        void OnGUI()
        {
            if (!IsOpen) return;
            float k = Mathf.Max(Screen.height / 1080f, 0.7f);
            float lh = Mathf.Round(22f * k);
            int fs = Mathf.RoundToInt(13f * k);
            if (text == null)
            {
                text = new GUIStyle(GUI.skin.label) { wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                title = new GUIStyle(bold);
                button = new GUIStyle(GUI.skin.button) { padding = new RectOffset(8, 8, 2, 2) };
            }
            text.fontSize = bold.fontSize = button.fontSize = fs;
            title.fontSize = Mathf.RoundToInt(16f * k);

            var ws = WeatherSystem.Instance;
            var db = ws != null ? ws.database : null;
            float width = 540f * k, pad = 12f * k;
            float x = 16f, y = Mathf.Max(130f, 150f * k);   // below the controls hint (PlayerShipInput)
            float inner = width - pad * 2f;
            Color keep = GUI.color;

            // The height is known after the layout: the last drawing's is kept, measured (nothing shown) only on opening.
            // A layout change (a choice, the screen size) is picked up by the next GUI event.
            if (height < 0f) height = Draw(ws, db, x + pad, y + pad, inner, lh, measure: true) - y + pad;
            window = new Rect(x, y, width, height);
            GUI.color = Back;
            GUI.DrawTexture(window, HudIcons.White);
            GUI.color = Color.white;
            height = Draw(ws, db, x + pad, y + pad, inner, lh, measure: false) - y + pad;
            GUI.color = keep;
        }

        /// <summary>Lays the window out from (x, y); returns the bottom. With <paramref name="measure"/> nothing is drawn or clicked.</summary>
        float Draw(WeatherSystem ws, WeatherDatabase db, float x, float y, float width, float lh, bool measure)
        {
            Label(new Rect(x, y, width, lh * 1.2f), "WEATHER  ·  F11", title, Color.white, measure);
            y += lh * 1.4f;
            if (ws == null || db == null)
            {
                Label(new Rect(x, y, width, lh), ws == null ? "No WeatherSystem in the scene (rebuild it)" : "No WeatherDatabase", text, Dim, measure);
                return y + lh;
            }

            // Now
            var s = ws.Snapshot;
            Label(new Rect(x, y, width, lh), $"{ws.Selection}   ·   seed {ws.Seed}", bold, Gold, measure);
            y += lh;
            Label(new Rect(x, y, width, lh),
                  $"mean wind {s.windSpeed:F1} m/s from {From(s.windDirection):F0}°   ·   drift ±{s.directionDrift:F0}° / {s.driftPeriod:F0} s", text, Color.white, measure);
            y += lh;
            Label(new Rect(x, y, width, lh),
                  $"gusts {s.gustStrength * 100f:F0}% / {s.gustPeriod:F0} s, veer {s.gustVeer:F0}°   ·   puffs +{s.puffStrength * 100f:F0}%, {s.puffCoverage * 100f:F0}% of the sea", text, Color.white, measure);
            y += lh;
            var wind = WindSystem.Instance;
            if (wind != null)
            {
                bool apart = Mathf.Abs(Mathf.DeltaAngle(wind.baseDirection, s.windDirection)) > 0.5f || Mathf.Abs(wind.baseSpeed - s.windSpeed) > 0.05f;
                Label(new Rect(x, y, width, lh),
                      $"live wind {wind.Speed:F1} m/s from {From(wind.Direction):F0}°" + (apart ? "   ·   off the weather (, . keys)" : ""),
                      text, apart ? new Color(1f, 0.6f, 0.5f) : Dim, measure);
                y += lh;
            }
            if (ws.Selection.state != null)
                Label(new Rect(x, y, width, lh), System.FormattableString.Invariant(
                          $"sun {s.sunElevation:F0}° · bearing {s.sunAzimuth:F0}° ({SunPosition.Compass(s.sunAzimuth)}) · {SunPosition.Clock(s.solarHour)} solar · haze {s.turbidity:F1}"),
                      text, Color.white, measure);
            if (ws.Selection.state != null)
            {
                y += lh;
                Label(new Rect(x, y, width, lh), $"post {s.grade.Clamped()}", text, Color.white, measure);
            }
            y += lh * 1.5f;

            // Choice. The time of day sets the sun at once (its base place), the rest waits for Apply
            y = Row(x, y, width, lh, "Biome", db.biomes, choice.biome, _ => true, b => choice.biome = b, measure);
            y = Row(x, y, width, lh, "Time", db.times, choice.time, _ => true, t =>
            {
                choice.time = t;
                if (ws.Selection.state == null) return;
                pendingHour = -1f;
                ws.SetTime(t);
                Record(ws, "time " + t.displayName);
            }, measure);
            y = SunSlider(ws, x, y, width, lh, measure);
            y = Row(x, y, width, lh, "State", db.states, choice.state,
                    st => choice.biome == null || choice.biome.Allows(st), st => choice.state = st, measure);
            y = Row(x, y, width, lh, "Clouds", db.cloudiness, choice.cloudiness,
                    c => choice.state == null || choice.state.Allows(c), c => choice.cloudiness = c, measure);
            y = Row(x, y, width, lh, "Rain", db.rain, choice.rain, _ => true, r => choice.rain = r, measure);
            // Not allowed: what Apply will make of it (the same fix the resolver logs)
            if (Complete(choice))
            {
                var fix = WeatherResolver.Validate(db, choice, log: false);
                if (!fix.Equals(choice))
                {
                    Label(new Rect(x, y, width, lh), $"Not allowed → Apply gives {fix}", bold, Warn, measure);
                    y += lh;
                }
            }
            if (!string.IsNullOrEmpty(lastFix))
            {
                Label(new Rect(x, y, width, lh), lastFix, text, Warn, measure);
                y += lh;
            }
            y += lh * 0.3f;

            // Seed and the actions
            float lw = 64f * (lh / 22f);
            Label(new Rect(x, y, lw, lh), "Seed", text, Dim, measure);
            float fx = x + lw, fw = 110f * (lh / 22f), bw = 70f * (lh / 22f);
            if (!measure)
            {
                GUI.color = Color.white;
                seedText = GUI.TextField(new Rect(fx, y, fw, lh), seedText, 9);
                if (GUI.Button(new Rect(fx + fw + 6f, y, bw, lh), "New", button)) { seedText = seeds.Next(1, 1 << 24).ToString(); GUIUtility.keyboardControl = 0; }
            }
            y += lh + 6f;
            if (!measure)
            {
                float aw = (width - 6f) * 0.5f;
                if (GUI.Button(new Rect(x, y, aw, lh * 1.2f), "Apply", button))
                {
                    if (!int.TryParse(seedText, out int seed) || seed == 0) { seed = seeds.Next(1, 1 << 24); }
                    var asked = choice;
                    pendingHour = -1f;
                    ws.Apply(choice, seed, keepSun: true);
                    Changed(ws, "Apply");
                    lastFix = Complete(asked) && !asked.Equals(ws.Selection) ? $"Last Apply fixed {asked} (not allowed)" : null;
                }
                if (GUI.Button(new Rect(x + aw + 6f, y, aw, lh * 1.2f), $"Random battle ({db.battleWindLimit.x:F0}–{db.battleWindLimit.y:F0} m/s)", button))
                {
                    ws.BeginRandomBattle();
                    Changed(ws, "Random battle");
                    lastFix = null;
                }
            }
            y += lh * 1.2f + lh * 0.5f;
            return CloudsPanel(x, y, width, lh, measure);
        }

        readonly FrameTiming[] timing = new FrameTiming[1];
        float gpuMs;

        /// <summary>The clouds on and off, their coverage and life speed, and the GPU frame time to compare.</summary>
        float CloudsPanel(float x, float y, float width, float lh, bool measure)
        {
            var c = WeatherClouds.Instance;
            if (c == null) return y;
            float lw = 64f * (lh / 22f), cw = 52f * (lh / 22f);
            if (!measure && Event.current.type == EventType.Repaint)
            {
                FrameTimingManager.CaptureFrameTimings();
                if (FrameTimingManager.GetLatestTimings(1, timing) > 0 && timing[0].gpuFrameTime > 0)
                    gpuMs = Mathf.Lerp(gpuMs, (float)timing[0].gpuFrameTime, gpuMs > 0f ? 0.05f : 1f);
            }
            Label(new Rect(x, y, width, lh), System.FormattableString.Invariant(
                      $"CLOUDS   ·   GPU frame {gpuMs:F2} ms (compare on / off)"), bold, Gold, measure);
            y += lh;
            Label(new Rect(x, y, width, lh), CloudGpuTimers.Line, bold, Color.white, measure);   // TEMPORARY
            y += lh;
            if (!measure)
            {
                GUI.color = c.show ? Gold : Color.white;
                float bw = 110f * (lh / 22f);
                if (GUI.Button(new Rect(x, y, bw, lh), c.show ? "Clouds on" : "Clouds off", button)) c.show = !c.show;
                // The optimisation probes: what the thunderstorm clouds cost, piece by piece
                float px = x + bw + 6f;
                Probe(ref px, y, bw, lh, "Anvils", ref c.probeAnvils);
                Probe(ref px, y, bw, lh, "Tall shadow", ref c.probeTallShadow);
                Probe(ref px, y, bw, lh, "Cell bend", ref c.probeCellWarp);
                GUI.color = Color.white;
            }
            y += lh + 4f;
            y = Slider(x, y, width, lh, lw, cw, "Cover", ref c.look.coverage, 0f, 1f, $"{c.look.coverage * 100f:F0}%", measure);
            y = Slider(x, y, width, lh, lw, cw, "Life ×", ref c.lifeSpeed, 0f, 40f, $"×{c.lifeSpeed:F0}", measure);
            // The rain cells (E2R): how many, the nearest, how grown on average
            var rc = c.Cells;
            if (rc.Count > 0)
            {
                var cam = Camera.main;
                float nearest = float.MaxValue, grown = 0f;
                for (int i = 0; i < rc.Count; i++)
                {
                    Vector4 p = rc.PlaceOf(i);
                    if (cam != null)
                        nearest = Mathf.Min(nearest, Mathf.Max(0f, new Vector2(p.x - cam.transform.position.x, p.y - cam.transform.position.z).magnitude - p.z));
                    grown += rc.ShapeOf(i).x;
                }
                Label(new Rect(x, y, width, lh), System.FormattableString.Invariant(
                          $"rain cells {rc.Count} in ±80 km · nearest edge {nearest / 1000f:F1} km · grown {grown / rc.Count * 100f:F0}%"),
                      text, Color.white, measure);
                y += lh;
            }
            return y;
        }

        float Slider(float x, float y, float width, float lh, float lw, float cw, string name, ref float v, float lo, float hi,
                     string shown, bool measure)
        {
            Label(new Rect(x, y, lw, lh), name, text, Dim, measure);
            Label(new Rect(x + width - cw, y, cw, lh), shown, text, Color.white, measure);
            if (!measure)
            {
                GUI.color = Color.white;
                v = GUI.HorizontalSlider(new Rect(x + lw, y + lh * 0.3f, width - lw - cw - 8f, lh), v, lo, hi);
            }
            return y + lh + 4f;
        }

        /// <summary>
        /// The sun, finely: a solar hour between this biome's sunrise and sunset, so the sun keeps to its real path
        /// across the sky. Applied (throttled) in Update.
        /// </summary>
        float SunSlider(WeatherSystem ws, float x, float y, float width, float lh, bool measure)
        {
            var sel = ws.Selection;
            if (sel.state == null || sel.biome == null) return y;
            float lw = 64f * (lh / 22f), cw = 52f * (lh / 22f);
            Label(new Rect(x, y, lw, lh), "Sun", text, Dim, measure);
            SunPosition.Daylight(sel.biome.latitude, sel.biome.solarDeclination, out float rise, out float set);
            float shown = pendingHour >= 0f ? pendingHour : ws.Snapshot.solarHour;
            Label(new Rect(x + width - cw, y, cw, lh), SunPosition.Clock(shown), text, Color.white, measure);
            if (!measure)
            {
                GUI.color = Color.white;
                float v = GUI.HorizontalSlider(new Rect(x + lw, y + lh * 0.3f, width - lw - cw - 8f, lh), shown, rise + 0.05f, set - 0.05f);
                if (Mathf.Abs(v - shown) > 1e-4f) pendingHour = v;
            }
            return y + lh + 4f;
        }

        /// <summary>After a change: the choice shows what was applied (fixed by the rules), the battle's record is marked.</summary>
        void Changed(WeatherSystem ws, string how)
        {
            GUIUtility.keyboardControl = 0;
            choice = ws.Selection;
            seedText = ws.Seed.ToString();
            Record(ws, how);
        }

        /// <summary>The log line, and the battle's record marked (weather changed by hand).</summary>
        void Record(WeatherSystem ws, string how)
        {
            var wind = WindSystem.Instance;
            var s = ws.Snapshot;
            Debug.Log(System.FormattableString.Invariant($"[Weather] overlay {how}: {ws.Selection} (seed {ws.Seed})") +
                      (wind != null ? System.FormattableString.Invariant($", wind {wind.baseSpeed:F1} m/s from {From(wind.baseDirection):F0}°") : "") +
                      System.FormattableString.Invariant($", sun {s.sunElevation:F0}° at {s.sunAzimuth:F0}° ({SunPosition.Clock(s.solarHour)} solar)"));
            BattleRecorder.Instance?.WeatherEdited();
        }

        /// <summary>One layer: its name, then a button per asset (wrapping); the chosen one gold, the not allowed ones dim.</summary>
        float Row<T>(float x, float y, float width, float lh, string name, T[] items, T chosen, System.Func<T, bool> allowed,
                     System.Action<T> pick, bool measure) where T : ScriptableObject
        {
            float lw = 64f * (lh / 22f);
            Label(new Rect(x, y, lw, lh), name, text, Dim, measure);
            float bx = x + lw, right = x + width;
            if (items != null)
                foreach (var item in items)
                {
                    if (item == null) continue;
                    string label = DisplayName(item);
                    float bw = button.CalcSize(new GUIContent(label)).x;
                    if (bx + bw > right && bx > x + lw) { bx = x + lw; y += lh + 3f; }
                    if (!measure)
                    {
                        GUI.color = item == chosen ? Gold : allowed(item) ? Color.white : Off;
                        if (GUI.Button(new Rect(bx, y, bw, lh), label, button)) pick(item);
                    }
                    bx += bw + 4f;
                }
            return y + lh + 4f;
        }

        static bool Complete(WeatherSelection s) => s.biome != null && s.time != null && s.state != null && s.cloudiness != null;

        static void Label(Rect r, string s, GUIStyle style, Color c, bool measure)
        {
            if (measure) return;
            GUI.color = c;
            GUI.Label(r, s, style);
        }

        static string DisplayName(ScriptableObject o) => o switch
        {
            WeatherBiome b => b.displayName,
            TimeOfDay t => t.displayName,
            WeatherState s => $"{s.displayName} {s.windSpeed.x:0.#}–{s.windSpeed.y:0.#}",
            Cloudiness c => c.displayName,
            Rain r => r.displayName,
            _ => o.name,
        };

        /// <summary>Where the wind comes FROM (what a sailor says), from the direction it blows toward.</summary>
        static float From(float toward) => Mathf.Repeat(toward + 180f, 360f);
    }
}
