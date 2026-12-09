using System.Collections.Generic;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The two weather dials (2026-12-10: out of the pre-battle window, so the F11 overlay draws the same ones): the
    /// 24-hour dial of the time of day and the ring of clouds (top) and wind (bottom). Holds what they chose; a click
    /// sets <see cref="Changed"/>. Pictures: DialArt. MECHANICS.md M17.4, M17.2.
    /// </summary>
    public sealed class WeatherDials
    {
        /// <summary>The chosen time of day, wind (state) and clouds; null — not chosen (the menu rolls it at "В бій!").</summary>
        public TimeOfDay time;
        public WeatherState state;
        public Cloudiness cloudsChoice;
        /// <summary>The day dial's centre picks a time at once (the overlay), not "random" left to the battle (the menu).</summary>
        public bool timeDice;
        /// <summary>Set by a click on a dial; the owner clears it.</summary>
        public bool Changed;

        const float DialR = 84f, CenterR = 0.56f;
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);
        GUIStyle head, note, dialLabel, dialGold, dialCenter, dialCenterGold;
        Texture2D dayRing, disc;
        float ringRise = -1f, ringSet = -1f;

        /// <summary>The styles (inside OnGUI: they need the skin).</summary>
        void Styles()
        {
            if (head != null) return;
            head = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            head.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            note = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            note.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
            dialLabel = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Overflow };
            dialLabel.normal.textColor = new Color(0.85f, 0.85f, 0.85f);
            dialCenter = new GUIStyle(dialLabel) { fontSize = 14, fontStyle = FontStyle.Bold };
            dialGold = new GUIStyle(dialLabel) { fontStyle = FontStyle.Bold };
            dialGold.normal.textColor = Gold;
            dialCenterGold = new GUIStyle(dialCenter);
            dialCenterGold.normal.textColor = Gold;
            disc = DialArt.Disc();
        }

        static void Fill(Rect r, Color c)
        {
            var back = GUI.color; GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = back;
        }

        void Dot(Vector2 at, float radius, Color c)
        {
            var back = GUI.color; GUI.color = c;
            GUI.DrawTexture(new Rect(at.x - radius, at.y - radius, 2f * radius, 2f * radius), disc);
            GUI.color = back;
        }

        /// <summary>A line from <paramref name="a"/> to <paramref name="b"/> (the day dial's hand).</summary>
        static void Line(Vector2 a, Vector2 b, float width, Color c)
        {
            var d = b - a;
            var m = GUI.matrix;
            // (GUIUtility.RotateAroundPivot puts the pivot wrong under a scaled GUI.matrix)
            GUI.matrix = m * Matrix4x4.TRS(a, Quaternion.Euler(0f, 0f, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg), Vector3.one) * Matrix4x4.Translate(-a);
            Fill(new Rect(a.x, a.y - width * 0.5f, d.magnitude, width), c);
            GUI.matrix = m;
        }

        /// <summary>A label beside a point outside a dial: to the left of it on the left side, to the right on the right side.</summary>
        static void SideLabel(Vector2 at, Vector2 dir, string s, GUIStyle style)
        {
            const float w = 110f, h = 36f;
            var keep = style.alignment;
            style.alignment = dir.x < -0.3f ? TextAnchor.MiddleRight : dir.x > 0.3f ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            float x = dir.x < -0.3f ? at.x - w : dir.x > 0.3f ? at.x : at.x - w * 0.5f;
            float y = dir.y < -0.3f && Mathf.Abs(dir.x) <= 0.3f ? at.y - h : dir.y > 0.3f && Mathf.Abs(dir.x) <= 0.3f ? at.y : at.y - h * 0.5f;
            GUI.Label(new Rect(x, y, w, h), s, style);
            style.alignment = keep;
        }

        /// <summary>What was rolled at the battle's start is not chosen again when the window opens.</summary>
        public void ForgetRolled()
        {
            if (rolledState) state = null;
            if (rolledClouds) cloudsChoice = null;
            rolledState = rolledClouds = false;
        }

        // ------------------------------------------------------------------ the time of day: a 24-hour dial

        public void TimeDial(Rect panel, WeatherDatabase db)
        {
            Styles();
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Час доби", head);
            if (db == null) { GUI.Label(new Rect(panel.x + 14, panel.y + 40, panel.width - 28, 40), "Немає бази погоди.", note); return; }
            var biome = db.battleBiome;
            float rise = 6f, set = 18f;
            if (biome != null) SunPosition.Daylight(biome.latitude, biome.solarDeclination, out rise, out set);
            if (dayRing == null || rise != ringRise || set != ringSet) { dayRing = DialArt.DayRing(rise, set); ringRise = rise; ringSet = set; }

            var c = new Vector2(panel.center.x, panel.y + 40 + 26 + DialR);
            GUI.DrawTexture(new Rect(c.x - DialR, c.y - DialR, 2 * DialR, 2 * DialR), dayRing);
            var ev = Event.current;
            float mid = DialR * (DialArt.RingIn + DialArt.RingOut) * 0.5f;
            int hover = -1;
            Vector2 m = ev.mousePosition - c;
            bool onRing = m.magnitude > DialR * DialArt.RingIn - 10f && m.magnitude < DialR + 12f;
            var at = TimeAngles(db, biome);
            float best = 13f;   // degrees: how near a click on the ring must be to a time (the dots at least 26° apart)
            for (int i = 0; i < db.times.Length; i++)
            {
                if (db.times[i] == null || !onRing) continue;
                float da = Mathf.Abs(Mathf.DeltaAngle(DialArt.AngleOf(m), at[i]));
                if (da < best) { best = da; hover = i; }
            }
            bool centerHover = m.magnitude < DialR * CenterR;
            if (ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (hover >= 0) { time = db.times[hover]; Changed = true; ev.Use(); }
                else if (centerHover)
                {
                    time = timeDice ? Roll(System.Array.FindAll(db.times, t => t != null), _ => true, time) : null;
                    Changed = true;
                    ev.Use();
                }
            }

            // the hand to the chosen time
            if (time != null)
            {
                var d = DialArt.Dir(at[System.Array.IndexOf(db.times, time)]);
                Line(c + d * DialR * CenterR, c + d * (mid - 8f), 3f, Gold);
            }
            // the center: random
            Dot(c, DialR * CenterR, time == null ? new Color(0.32f, 0.24f, 0.1f, 1f) : centerHover ? new Color(0.22f, 0.23f, 0.27f) : new Color(0.16f, 0.17f, 0.2f));
            GUI.Label(new Rect(c.x - 40, c.y - 12, 80, 24), "Випадково", time == null && !timeDice ? dialCenterGold : dialCenter);

            // the times of the base: dots on the ring where the sun is at that time, names outside
            for (int i = 0; i < db.times.Length; i++)
            {
                var t = db.times[i];
                if (t == null) continue;
                float hour = SunPosition.BaseHour(biome, t);
                var d = DialArt.Dir(at[i]);
                bool on = t == time;
                var dot = c + d * mid;
                Dot(dot, on ? 11f : hover == i ? 10f : 8f, new Color(0f, 0f, 0f, 0.6f));
                Dot(dot, on ? 9f : hover == i ? 8f : 6f, on ? Gold : hover == i ? Color.white : new Color(1f, 0.95f, 0.8f));
                SideLabel(c + d * (DialR + 10f), d, $"{t.displayName}\n{SunPosition.Clock(hour)}", on ? dialGold : dialLabel);
            }

            string s = time == null ? "Час доби випадковий." : $"{time.displayName}: сонце о {SunPosition.Clock(SunPosition.BaseHour(biome, time))} (сонячний час).";
            GUI.Label(new Rect(panel.x + 14, panel.yMax - 46, panel.width - 28, 40), s + "\nТицни точку на колі або центр.", note);
        }

        /// <summary>
        /// Where each time of the base sits on the day's dial, screen degrees: at its sun's hour, but pushed apart to at
        /// least 26° (2026-12-10: first light and dawn, sunset and dusk are minutes apart; their dots and names overlapped).
        /// </summary>
        static float[] TimeAngles(WeatherDatabase db, WeatherBiome biome)
        {
            const float MinGap = 26f;
            int n = db.times.Length;
            var order = new List<int>();
            var x = new float[n];
            for (int i = 0; i < n; i++)
                if (db.times[i] != null) { x[i] = SunPosition.BaseHour(biome, db.times[i]) * 15f; order.Add(i); }
            order.Sort((a, b) => x[a].CompareTo(x[b]));
            for (int pass = 0; pass < 30; pass++)
                for (int k = 0; k + 1 < order.Count; k++)
                {
                    float gap = x[order[k + 1]] - x[order[k]];
                    if (gap >= MinGap) continue;
                    float push = (MinGap - gap) * 0.5f;
                    x[order[k]] -= push;
                    x[order[k + 1]] += push;
                }
            var at = new float[n];
            for (int i = 0; i < n; i++) at[i] = DialArt.HourAngle(x[i] / 15f);
            return at;
        }

        // ------------------------------------------------------------------ the weather: clouds and wind

        static readonly Color[] WindStops =
        {
            new Color(0.55f, 0.78f, 0.95f), new Color(0.45f, 0.82f, 0.62f), new Color(0.93f, 0.85f, 0.38f),
            new Color(0.95f, 0.58f, 0.27f), new Color(0.86f, 0.32f, 0.26f), new Color(0.62f, 0.27f, 0.58f),
        };

        static Color WindColour(float t)
        {
            float f = Mathf.Clamp01(t) * (WindStops.Length - 1);
            int i = Mathf.Min(WindStops.Length - 2, (int)f);
            return Color.Lerp(WindStops[i], WindStops[i + 1], f - i);
        }

        // The clouds' arc: clear sky blue to an overcast's grey, the squall's slate between
        // (muted: the icons on them stand out)
        static readonly Color[] CloudStops =
        {
            new Color(0.22f, 0.46f, 0.72f), new Color(0.28f, 0.48f, 0.68f), new Color(0.34f, 0.48f, 0.62f),
            new Color(0.44f, 0.38f, 0.52f), new Color(0.38f, 0.42f, 0.48f), new Color(0.30f, 0.32f, 0.36f),
        };

        static Color CloudColour(int level, int k) =>
            k == CloudStops.Length ? CloudStops[level] : CloudStops[Mathf.RoundToInt(level * (CloudStops.Length - 1f) / Mathf.Max(1, k - 1))];

        static readonly string[] CloudNames = { "Ясно", "Легка хмарність", "Середня хмарність", "Шквальні хмари", "Сильна хмарність", "Суцільна хмарність" };

        static string CloudName(Cloudiness c) => c == null ? "" : c.level >= 0 && c.level < CloudNames.Length ? CloudNames[c.level] : c.displayName;

        static string WindName(WeatherState s) => s == null ? "" : (s.name switch
        {
            "Calm" => "Майже штиль", "Light" => "Слабкий вітер", "Fresh" => "Свіжий вітер", "Strong" => "Міцний вітер",
            "Storm" => "Шторм", "Hurricane" => "Ураган", _ => s.displayName,
        }) + $" {s.windSpeed.x:0.#}–{s.windSpeed.y:0.#} м/с";

        Texture2D weatherRing, halfTop, halfBottom, cloudGlyph, windGlyph;
        Cloudiness[] ringClouds;
        WeatherState[] ringStates;
        Texture2D[] cloudIcons, windIcons, cloudSegs, windSegs, cloudLines, windLines;

        /// <summary>The ring's pictures for these clouds and states (made again only when they change).</summary>
        void WeatherArt(Cloudiness[] clouds, WeatherState[] states)
        {
            if (weatherRing != null && ringClouds != null && ringStates != null
                && System.Linq.Enumerable.SequenceEqual(ringClouds, clouds) && System.Linq.Enumerable.SequenceEqual(ringStates, states)) return;
            var cc = new Color[clouds.Length];
            for (int i = 0; i < cc.Length; i++) cc[i] = CloudColour(i, cc.Length);
            var wc = new Color[states.Length];
            for (int i = 0; i < wc.Length; i++) wc[i] = WindColour(wc.Length > 1 ? i / (wc.Length - 1f) : 0f);
            weatherRing = DialArt.WeatherRing(cc, wc, -1f, -1f);   // no random battle's band any more (2026-12-10)
            if (halfTop == null)
            {
                halfTop = DialArt.HalfDisc(true); halfBottom = DialArt.HalfDisc(false);
                cloudGlyph = DialArt.CloudGlyph(); windGlyph = DialArt.WindGlyph();
            }
            cloudSegs = new Texture2D[clouds.Length];
            for (int i = 0; i < clouds.Length; i++) cloudSegs[i] = DialArt.SegmentMask(true, i, clouds.Length);
            windSegs = new Texture2D[states.Length];
            for (int i = 0; i < states.Length; i++) windSegs[i] = DialArt.SegmentMask(false, i, states.Length);
            const float Thick = 5f / DialR;   // 5 px of the dial
            cloudLines = new Texture2D[clouds.Length];
            for (int i = 0; i < clouds.Length; i++) cloudLines[i] = DialArt.SegmentUnderline(true, i, clouds.Length, Thick);
            windLines = new Texture2D[states.Length];
            for (int i = 0; i < states.Length; i++) windLines[i] = DialArt.SegmentUnderline(false, i, states.Length, Thick);
            cloudIcons = new Texture2D[clouds.Length];
            for (int i = 0; i < clouds.Length; i++) cloudIcons[i] = DialArt.CloudIcon(clouds[i].level);
            windIcons = new Texture2D[states.Length];
            for (int i = 0; i < states.Length; i++) windIcons[i] = DialArt.WindIcon(i, states.Length);
            ringClouds = clouds;
            ringStates = states;
        }

        /// <summary>
        /// The weather (2026-12-09, the user): a ring of two half arcs — the clouds on top (clear … overcast), the wind
        /// below (near calm … hurricane), forecast icons in them; the centre cut in two: dice for the clouds and for the
        /// wind — a click picks one at once, in the menu, among what the other choice allows (2026-12-10, the user). Nothing
        /// is chosen when the window opens (so nothing is dimmed); what is still not chosen is rolled the same way at "В бій!".
        /// A choice the other one does not allow is dim; clicked, it moves the other to the nearest allowed (strong wind
        /// not without clouds, heavy clouds not without wind: the states' allowed cloudiness). MECHANICS.md M17.4.
        /// </summary>
        public void WeatherDial(Rect panel, WeatherDatabase db)
        {
            Styles();
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Погода", head);
            if (db == null) return;
            var biome = db.battleBiome;
            var sl = new List<WeatherState>();
            foreach (var st in db.states) if (st != null && (biome == null || biome.Allows(st))) sl.Add(st);
            var cl = new List<Cloudiness>();
            foreach (var c0 in db.cloudiness) if (c0 != null) cl.Add(c0);
            cl.Sort((x, y) => x.level.CompareTo(y.level));
            if (sl.Count == 0 || cl.Count == 0) return;
            var states = sl.ToArray();
            var clouds = cl.ToArray();
            WeatherArt(clouds, states);
            ringAllStates = states; ringAllClouds = clouds;

            // the size and place of the day's dial beside it; the icons inside the segments
            const float R = DialR;
            float iconR = R * (DialArt.WeatherIn + DialArt.RingOut) * 0.5f;
            var c = new Vector2(panel.center.x, panel.y + 40 + 26 + DialR);
            var ringRect = new Rect(c.x - R, c.y - R, 2 * R, 2 * R);
            GUI.DrawTexture(ringRect, weatherRing);

            var ev = Event.current;
            Vector2 m = ev.mousePosition - c;
            float mr = m.magnitude, ma = DialArt.AngleOf(m);
            int hoverCloud = -1, hoverWind = -1;
            if (mr > R * DialArt.WeatherIn - 6f && mr < R + 8f)
            {
                hoverCloud = DialArt.WeatherSegment(ma, true, clouds.Length);
                hoverWind = DialArt.WeatherSegment(ma, false, states.Length);
            }
            float cr = R * 0.36f;   // the centre smaller than the ring's hole: room for the hands
            bool centerTop = mr < cr && m.y < 0f, centerBottom = mr < cr && m.y >= 0f;
            if (ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (hoverCloud >= 0) { PickClouds(clouds[hoverCloud], states); Changed = true; ev.Use(); }
                else if (hoverWind >= 0) { PickWind(states[hoverWind], clouds); Changed = true; ev.Use(); }
                else if (centerTop) { cloudsChoice = Roll(clouds, x => state == null || state.Allows(x), cloudsChoice); Changed = true; ev.Use(); }
                else if (centerBottom) { state = Roll(states, x => cloudsChoice == null || x.Allows(cloudsChoice), state); Changed = true; ev.Use(); }
            }

            // the segments: under the mouse lighter, not allowed by the other choice dark; the chosen underlined
            var back = GUI.color;
            void Seg(Texture2D t, bool chosen, bool hover, bool allowed)
            {
                Color tint = !allowed ? new Color(0.05f, 0.05f, 0.07f, 0.62f)
                    : hover ? new Color(1f, 1f, 1f, 0.22f) : Color.clear;
                if (tint.a <= 0f) return;
                GUI.color = tint;
                GUI.DrawTexture(ringRect, t);
            }
            for (int i = 0; i < clouds.Length; i++)
                Seg(cloudSegs[i], clouds[i] == cloudsChoice, hoverCloud == i, state == null || state.Allows(clouds[i]));
            for (int i = 0; i < states.Length; i++)
                Seg(windSegs[i], states[i] == state, hoverWind == i, cloudsChoice == null || states[i].Allows(cloudsChoice));
            GUI.color = back;

            int ci = System.Array.IndexOf(clouds, cloudsChoice), wi = System.Array.IndexOf(states, state);
            GUI.color = Gold;
            if (ci >= 0) GUI.DrawTexture(ringRect, cloudLines[ci]);
            if (wi >= 0) GUI.DrawTexture(ringRect, windLines[wi]);
            GUI.color = back;

            // the centre: two halves — dice for the clouds above, for the wind below (a cloud / the wind and a "?")
            Color Half(bool hover) => hover ? new Color(0.24f, 0.25f, 0.30f) : new Color(0.16f, 0.17f, 0.2f);
            GUI.color = Half(centerTop);
            GUI.DrawTexture(new Rect(c.x - cr, c.y - cr, 2 * cr, 2 * cr), halfTop);
            GUI.color = Half(centerBottom);
            GUI.DrawTexture(new Rect(c.x - cr, c.y - cr, 2 * cr, 2 * cr), halfBottom);
            const float G = 20f;
            var dim = new Color(0.75f, 0.76f, 0.8f);
            GUI.color = centerTop ? Color.white : dim;
            GUI.DrawTexture(new Rect(c.x - G - 1f, c.y - cr * 0.5f - G * 0.5f, G, G), cloudGlyph);
            GUI.color = centerBottom ? Color.white : dim;
            GUI.DrawTexture(new Rect(c.x - G - 1f, c.y + cr * 0.5f - G * 0.5f, G, G), windGlyph);
            GUI.color = back;
            GUI.Label(new Rect(c.x + 1f, c.y - cr * 0.5f - 12f, 20f, 24f), "?", dialCenter);
            GUI.Label(new Rect(c.x + 1f, c.y + cr * 0.5f - 12f, 20f, 24f), "?", dialCenter);

            // the icons inside the segments
            for (int i = 0; i < clouds.Length; i++)
                Icon(c + DialArt.Dir(DialArt.WeatherAngle(true, i, clouds.Length)) * iconR, cloudIcons[i], Color.white,
                     state == null || state.Allows(clouds[i]));
            for (int i = 0; i < states.Length; i++)
                Icon(c + DialArt.Dir(DialArt.WeatherAngle(false, i, states.Length)) * iconR, windIcons[i], Color.white,
                     cloudsChoice == null || states[i].Allows(cloudsChoice));

            // two lines: what is chosen (or under the mouse), and the wind's note
            var shownClouds = hoverCloud >= 0 ? clouds[hoverCloud] : cloudsChoice;
            string cloudsText = shownClouds != null ? CloudName(shownClouds) : "хмари навмання";
            var shown = hoverWind >= 0 ? states[hoverWind] : state;
            string windText = shown != null ? WindName(shown) : "вітер навмання";
            string line2 = centerTop || centerBottom ? "Тицни — вибрати навмання з дозволених."
                : shown != null && shown.windSpeed.y > BotWind + 0.01f ? "Бот майже не воював при такому вітрі."
                : "Напрям вітру випадковий.";
            GUI.Label(new Rect(panel.x + 14, panel.yMax - 46, panel.width - 28, 40), $"{cloudsText} · {windText}\n{line2}", note);
        }

        /// <summary>The AI has fought only up to this wind, m/s (its knowledge, M12): above it the menu warns.</summary>
        const float BotWind = 11f;
        readonly System.Random dice = new System.Random();
        WeatherState[] ringAllStates;
        Cloudiness[] ringAllClouds;

        /// <summary>What the player left unchosen, rolled now as the ring's dice would (the battle gets both).</summary>
        public void RollUnchosen()
        {
            if (ringAllStates == null || ringAllClouds == null) return;
            rolledState = state == null;
            rolledClouds = cloudsChoice == null;
            if (rolledState) state = Roll(ringAllStates, x => cloudsChoice == null || x.Allows(cloudsChoice), null);
            if (rolledClouds) cloudsChoice = Roll(ringAllClouds, x => state.Allows(x), null);
        }
        /// <summary>Rolled at "В бій!", not chosen by the player: unchosen again when the window opens.</summary>
        bool rolledState, rolledClouds;

        /// <summary>One of the items that pass, not <paramref name="not"/> if there is another; none pass — the first.</summary>
        T Roll<T>(T[] items, System.Predicate<T> ok, T not) where T : class
        {
            var fit = System.Array.FindAll(items, x => ok(x) && x != not);
            if (fit.Length == 0) fit = System.Array.FindAll(items, ok);
            return fit.Length > 0 ? fit[dice.Next(fit.Length)] : items[0];
        }

        static void Icon(Vector2 at, Texture2D tex, Color tint, bool allowed)
        {
            const float S = 28f;
            var back = GUI.color;
            tint.a = allowed ? 1f : 0.45f;
            GUI.color = tint;
            GUI.DrawTexture(new Rect(at.x - S * 0.5f, at.y - S * 0.5f, S, S), tex);
            GUI.color = back;
        }

        /// <summary>These clouds; a chosen wind that does not allow them moves to the nearest that does (by Beaufort).</summary>
        void PickClouds(Cloudiness c, WeatherState[] states)
        {
            cloudsChoice = c;
            if (state == null || state.Allows(c)) return;
            WeatherState best = null;
            foreach (var s in states)
                if (s.Allows(c) && (best == null || Mathf.Abs(s.beaufort - state.beaufort) < Mathf.Abs(best.beaufort - state.beaufort))) best = s;
            state = best;
        }

        /// <summary>This wind; chosen clouds it does not allow move to the nearest it does (by level).</summary>
        void PickWind(WeatherState s, Cloudiness[] clouds)
        {
            state = s;
            if (cloudsChoice == null || s.Allows(cloudsChoice)) return;
            Cloudiness best = null;
            foreach (var c in clouds)
                if (s.Allows(c) && (best == null || Mathf.Abs(c.level - cloudsChoice.level) < Mathf.Abs(best.level - cloudsChoice.level))) best = c;
            cloudsChoice = best;
        }

    }
}
