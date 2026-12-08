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

        // The light & colour panel (beside the window): knobs to TRY the gun smoke, the spray and the sky's light; nothing
        // is kept. A sky knob re-bakes (throttled like the sun). In the editor the materials are the assets: every value
        // is put back (Reset, and when the overlay goes: the end of play), so none is saved into them
        static Rect tuneWindow;
        bool tuneOpen, skyDirty;
        float tuneHeight = -1f, lastSkyBake = -10f;
        Material[] smokeMats, sprayMats;
        WeatherSky sky;
        readonly System.Collections.Generic.Dictionary<(Material, string), float> origFloats = new();
        readonly System.Collections.Generic.Dictionary<Material, Color> origTints = new();
        float[] origSky;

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
        public static bool Blocks(Vector2 mouseScreen)
        {
            var p = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            return IsOpen && (window.Contains(p) || tuneWindow.Contains(p));
        }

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
            if (skyDirty && sky != null && now - lastSkyBake >= SunStep)
            {
                sky.Refresh();
                skyDirty = false;
                lastSkyBake = now;
            }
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

        void OnDisable()
        {
            IsOpen = false;
            RestoreTuning(rebake: false);
        }

        // ------------------------------------------------------------------ drawing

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

            if (tuneOpen)
            {
                float tx = x + width + 8f, tw = 460f * k;
                if (tuneHeight < 0f) tuneHeight = DrawTuning(tx + pad, y + pad, tw - pad * 2f, lh, measure: true) - y + pad;
                tuneWindow = new Rect(tx, y, tw, tuneHeight);
                GUI.color = Back;
                GUI.DrawTexture(tuneWindow, HudIcons.White);
                GUI.color = Color.white;
                tuneHeight = DrawTuning(tx + pad, y + pad, tw - pad * 2f, lh, measure: false) - y + pad;
            }
            else tuneWindow = Rect.zero;
            GUI.color = keep;
        }

        // ------------------------------------------------------------------ light & colour

        /// <summary>The light & colour panel; returns the bottom. With <paramref name="measure"/> nothing is drawn or set.</summary>
        float DrawTuning(float x, float y, float width, float lh, bool measure)
        {
            Label(new Rect(x, y, width, lh * 1.2f), "LIGHT & COLOUR", title, Color.white, measure);
            y += lh * 1.4f;
            if (smokeMats == null) FindTuned();

            // The gun smoke (GunSmoke.mat only: the fire's smoke has its own tint and opacity)
            Label(new Rect(x, y, width, lh), "Gun smoke", bold, Gold, measure);
            y += lh;
            if (smokeMats.Length == 0) { Label(new Rect(x, y, width, lh), "no GunSmoke material loaded", text, Dim, measure); y += lh; }
            else
            {
                var tint = smokeMats[0].GetColor("_Tint");
                float bright = Mathf.Max(tint.r, Mathf.Max(tint.g, tint.b), 1e-3f);
                float nb = Slider(ref y, x, width, lh, "Whiteness (tint)", bright, 0.2f, 1.2f, measure);
                if (nb != bright) SetColor(smokeMats, "_Tint", new Color(tint.r / bright * nb, tint.g / bright * nb, tint.b / bright * nb, tint.a));
                MatSlider(ref y, x, width, lh, smokeMats, "_SunScale", "Sun", 0f, 3f, measure);
                MatSlider(ref y, x, width, lh, smokeMats, "_SkyScale", "Sky", 0f, 3f, measure);
                MatSlider(ref y, x, width, lh, smokeMats, "_ShadowLift", "Shaded side lift", 0f, 1f, measure);
                MatSlider(ref y, x, width, lh, smokeMats, "_YoungLift", "... young puff", 0f, 1f, measure);
                MatSlider(ref y, x, width, lh, smokeMats, "_SunSaturation", "Sun colour (lit)", 0f, 1f, measure);
                MatSlider(ref y, x, width, lh, smokeMats, "_SunHue", "Sun hue → yellow", 0.2f, 1f, measure);
                MatSlider(ref y, x, width, lh, smokeMats, "_LiftSaturation", "Sun colour (shaded)", 0f, 1f, measure);
                MatSlider(ref y, x, width, lh, smokeMats, "_Opacity", "Opacity", 0f, 3f, measure);
            }
            y += lh * 0.4f;

            // Spray and splashes (every Spray material: their own glow toward the sun stays)
            Label(new Rect(x, y, width, lh), "Spray & splashes", bold, Gold, measure);
            y += lh;
            if (sprayMats.Length > 0)
            {
                MatSlider(ref y, x, width, lh, sprayMats, "_SunSaturation", "Sun colour", 0f, 1f, measure);
                MatSlider(ref y, x, width, lh, sprayMats, "_GlowCap", "Glow cap (× sun)", 0.5f, 10f, measure);
            }
            y += lh * 0.4f;

            // The sky and the light (WeatherSky): a change re-bakes
            Label(new Rect(x, y, width, lh), "Sky & light", bold, Gold, measure);
            y += lh;
            if (sky != null)
            {
                SkySlider(ref y, x, width, lh, "Sun light", ref sky.sunIntensity, 0f, 5f, measure);
                SkySlider(ref y, x, width, lh, "Sky light (ambient)", ref sky.skyExposure, 5f, 40f, measure);
                SkySlider(ref y, x, width, lh, "Sky look", ref sky.skyLook, 0.1f, 1f, measure);
                SkySlider(ref y, x, width, lh, "Fog look", ref sky.fogLook, 0.3f, 1f, measure);
                SkySlider(ref y, x, width, lh, "Fog look to sun", ref sky.fogLookToSun, 0.3f, 1.2f, measure);
                SkySlider(ref y, x, width, lh, "Exposure", ref sky.baseExposure, -1f, 2f, measure);
                SkySlider(ref y, x, width, lh, "Low sun lift", ref sky.exposureResponse, 0f, 1f, measure);
                SkySlider(ref y, x, width, lh, "... at most (stops)", ref sky.maxExposureBoost, 0f, 2f, measure);
            }
            else { Label(new Rect(x, y, width, lh), "no WeatherSky in the scene", text, Dim, measure); y += lh; }
            y += lh * 0.3f;

            if (!measure)
            {
                float bw = (width - 6f) * 0.5f;
                if (GUI.Button(new Rect(x, y, bw, lh * 1.2f), "Log the values (Console)", button)) LogTuning();
                if (GUI.Button(new Rect(x + bw + 6f, y, bw, lh * 1.2f), "Reset", button)) RestoreTuning(rebake: true);
            }
            return y + lh * 1.2f;
        }

        void FindTuned()
        {
            var smoke = new System.Collections.Generic.List<Material>();
            var spray = new System.Collections.Generic.List<Material>();
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (m == null || m.shader == null) continue;
                if (m.shader.name == "SailingGame/GunSmoke" && m.name.StartsWith("GunSmoke")) smoke.Add(m);
                else if (m.shader.name == "SailingGame/Spray") spray.Add(m);
            }
            smokeMats = smoke.ToArray();
            sprayMats = spray.ToArray();
            sky = FindAnyObjectByType<WeatherSky>();
            if (sky != null && origSky == null) origSky = SkyValues();
        }

        float[] SkyValues() => new[] { sky.sunIntensity, sky.skyExposure, sky.skyLook, sky.fogLook, sky.fogLookToSun,
                                       sky.baseExposure, sky.exposureResponse, sky.maxExposureBoost };

        /// <summary>Every knob back to where it was before the panel touched it.</summary>
        void RestoreTuning(bool rebake)
        {
            foreach (var kv in origFloats) if (kv.Key.Item1 != null) kv.Key.Item1.SetFloat(kv.Key.Item2, kv.Value);
            foreach (var kv in origTints) if (kv.Key != null) kv.Key.SetColor("_Tint", kv.Value);
            origFloats.Clear();
            origTints.Clear();
            if (sky != null && origSky != null)
            {
                var o = origSky;
                sky.sunIntensity = o[0]; sky.skyExposure = o[1]; sky.skyLook = o[2]; sky.fogLook = o[3]; sky.fogLookToSun = o[4];
                sky.baseExposure = o[5]; sky.exposureResponse = o[6]; sky.maxExposureBoost = o[7];
                if (rebake) skyDirty = true;
            }
        }

        /// <summary>A name, a slider and the value; returns the value (moved or not).</summary>
        float Slider(ref float y, float x, float width, float lh, string name, float v, float min, float max, bool measure)
        {
            float lw = 150f * (lh / 22f), cw = 48f * (lh / 22f);
            Label(new Rect(x, y, lw, lh), name, text, Dim, measure);
            Label(new Rect(x + width - cw, y, cw, lh), v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), text, Color.white, measure);
            if (!measure)
            {
                GUI.color = Color.white;
                v = GUI.HorizontalSlider(new Rect(x + lw, y + lh * 0.3f, width - lw - cw - 8f, lh), v, min, max);
            }
            y += lh + 2f;
            return v;
        }

        void MatSlider(ref float y, float x, float width, float lh, Material[] mats, string prop, string name, float min, float max, bool measure)
        {
            if (!mats[0].HasProperty(prop)) return;
            float v = mats[0].GetFloat(prop);
            float nv = Slider(ref y, x, width, lh, name, v, min, max, measure);
            if (nv == v) return;
            foreach (var m in mats)
            {
                origFloats.TryAdd((m, prop), m.GetFloat(prop));
                m.SetFloat(prop, nv);
            }
        }

        void SkySlider(ref float y, float x, float width, float lh, string name, ref float field, float min, float max, bool measure)
        {
            float nv = Slider(ref y, x, width, lh, name, field, min, max, measure);
            if (nv != field) { field = nv; skyDirty = true; }
        }

        void SetColor(Material[] mats, string prop, Color c)
        {
            foreach (var m in mats)
            {
                origTints.TryAdd(m, m.GetColor(prop));
                m.SetColor(prop, c);
            }
        }

        void LogTuning()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder("[Weather] tuning:");
            void Mat(Material[] mats, params string[] props)
            {
                foreach (var m in mats)
                {
                    sb.Append($"\n  {m.name}:");
                    foreach (var p in props)
                        if (m.HasProperty(p)) sb.Append(' ').Append(p).Append('=').Append(m.GetFloat(p).ToString("0.###", inv));
                    if (m.HasProperty("_Tint")) sb.Append(" _Tint=").Append(m.GetColor("_Tint").ToString("F3"));
                }
            }
            Mat(smokeMats, "_SunScale", "_SkyScale", "_ShadowLift", "_YoungLift", "_SunSaturation", "_LiftSaturation", "_SunHue", "_Opacity");
            Mat(sprayMats, "_SunSaturation", "_GlowCap");
            if (sky != null)
                sb.Append(System.FormattableString.Invariant(
                    $"\n  WeatherSky: sunIntensity={sky.sunIntensity:0.###} skyExposure={sky.skyExposure:0.##} skyLook={sky.skyLook:0.###} fogLook={sky.fogLook:0.###} fogLookToSun={sky.fogLookToSun:0.###} baseExposure={sky.baseExposure:0.###} exposureResponse={sky.exposureResponse:0.###} maxExposureBoost={sky.maxExposureBoost:0.###}"));
            var s = WeatherSystem.Instance != null ? WeatherSystem.Instance.Snapshot : default;
            sb.Append(System.FormattableString.Invariant($"\n  (sun {s.sunElevation:F0}°)"));
            Debug.Log(sb.ToString());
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
            y += lh * 1.2f + 6f;
            if (!measure && GUI.Button(new Rect(x, y, width, lh * 1.2f), tuneOpen ? "Light & colour  ◂" : "Light & colour  ▸", button))
            {
                tuneOpen = !tuneOpen;
                tuneHeight = -1f;
                smokeMats = null;   // found again: the materials loaded now
            }
            return y + lh * 1.2f;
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
            _ => o.name,
        };

        /// <summary>Where the wind comes FROM (what a sailor says), from the direction it blows toward.</summary>
        static float From(float toward) => Mathf.Repeat(toward + 180f, 360f);
    }
}
