using System.Collections.Generic;
using SailingGame.UI.Toolkit;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The two weather dials (2026-12-10: out of the pre-battle window, so the F11 overlay draws the same ones): the
    /// 24-hour dial of the time of day and the ring of clouds (top, outside), precipitation (top) and wind (bottom). Holds what they chose; a click
    /// sets <see cref="Changed"/>. Pictures: DialArt. MECHANICS.md M17.4, M17.2.
    /// </summary>
    public sealed class WeatherDials
    {
        /// <summary>The chosen time of day, wind (state) and clouds; null — not chosen (the menu rolls them at "В бій!").</summary>
        public TimeOfDay time;
        /// <summary>The chosen light of the night: Moon, FaintAurora, BrightAurora; null — not chosen (a chosen midnight is then moonlit).</summary>
        public NightLight? kind;
        public WeatherState state;
        public Cloudiness cloudsChoice;
        /// <summary>The chosen fog or rain; null — not chosen (the menu rolls it too). The battle takes it: RainEffect.mode, FogEffect.level.</summary>
        public Precipitation? precipitation;
        /// <summary>Set by a click on a dial; the owner clears it.</summary>
        public bool Changed;

        /// <summary>The dials' radius and their centres' (inside the chosen segments' lines); a chosen line's thickness.</summary>
        const float DialR = 84f, CentreR = 39f, Thick = 5f / DialR;
        internal const float PanelHeight = 340f;
        const float DescriptionHeight = 58f;
        static readonly Color Gold = new Color(1f, 0.82f, 0.38f);
        GUIStyle head, note, dialLabel, dialGold, dialCenter;
        Texture2D dayRing, disc;
        float ringRise = -1f, ringSet = -1f;

        /// <summary>The shared typography for the dial captions and descriptions.</summary>
        void Styles()
        {
            if (head != null) return;
            head = UiKitGui.Label(UiTextRole.Heading, TextAnchor.MiddleLeft);
            note = UiKitGui.Label(UiTextRole.Caption, tone: UiTone.Muted, wrap: true);
            dialLabel = UiKitGui.Label(UiTextRole.Caption, TextAnchor.MiddleCenter);
            dialLabel.clipping = TextClipping.Overflow;
            dialCenter = new GUIStyle(dialLabel) { fontSize = 14, fontStyle = FontStyle.Bold };
            dialGold = new GUIStyle(dialLabel) { fontStyle = FontStyle.Bold };
            dialGold.normal.textColor = Gold;
            disc = DialArt.Disc();
        }

        void Description(Rect panel, string description)
        {
            float left = panel.x + 14f;
            float top = panel.yMax - UiTheme.SmallSpace - DescriptionHeight;
            GUI.Label(new Rect(left, top, panel.width - 28f, DescriptionHeight), description, note);
        }

        /// <summary>A segment of a dial: under the mouse lighter, not allowed by the other choices dark.</summary>
        static void Shade(Rect rect, Texture2D segment, bool hover, bool allowed)
        {
            if (allowed && !hover) return;
            var back = GUI.color;
            GUI.color = allowed ? new Color(1f, 1f, 1f, 0.22f) : new Color(0.05f, 0.05f, 0.07f, 0.62f);
            GUI.DrawTexture(rect, segment);
            GUI.color = back;
        }

        /// <summary>The colour of a dial's centre (or its part), a dice button.</summary>
        static Color CentreColour(bool hover) => hover ? new Color(0.24f, 0.25f, 0.30f) : new Color(0.16f, 0.17f, 0.2f);

        /// <summary>What a dice button shows: its sign and a "?", the gap between them at x.</summary>
        void Die(float x, float y, float size, Texture2D glyph, bool hover)
        {
            var back = GUI.color;
            GUI.color = hover ? Color.white : new Color(0.75f, 0.76f, 0.8f);
            GUI.DrawTexture(new Rect(x - size, y - size * 0.5f, size, size), glyph);
            GUI.color = back;
            GUI.Label(new Rect(x - 4f, y - 12f, 20f, 24f), "?", dialCenter);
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
            if (rolledTime) time = null;
            if (rolledPrecipitation) precipitation = null;
            rolledState = rolledPrecipitation = rolledClouds = rolledTime = false;
        }

        // ------------------------------------------------------------------ the time of day: a 24-hour dial

        Texture2D sunGlyph;
        Texture2D[] zoneMasks, zoneLines, zoneIcons;
        TimeOfDay[] ringDay;   // the times the ring was made for, as in the base
        int[] zoneTime;        // a zone's time (index in the base), by the hour
        float[] zoneEdges;

        /// <summary>The day ring's zones and pictures (made again only when the times or the day's length change).</summary>
        void TimeArt(WeatherDatabase db, WeatherBiome biome)
        {
            float rise = 6f, set = 18f;
            if (biome != null) SunPosition.Daylight(biome.latitude, biome.solarDeclination, out rise, out set);
            if (dayRing != null && rise == ringRise && set == ringSet && System.Linq.Enumerable.SequenceEqual(ringDay, db.times)) return;
            ringRise = rise; ringSet = set;
            ringDay = (TimeOfDay[])db.times.Clone();
            var angles = TimeAngles(db, biome);
            var order = new List<int>();
            for (int i = 0; i < ringDay.Length; i++) if (ringDay[i] != null && !ringDay[i].IsNight) order.Add(i);
            order.Sort((a, b) => Mathf.Repeat(angles[a] - 180f, 360f).CompareTo(Mathf.Repeat(angles[b] - 180f, 360f)));
            int n = order.Count;
            zoneTime = order.ToArray();
            // a zone reaches halfway to its neighbours; the first and the last, as far out as the least gap's half
            zoneEdges = new float[n + 1];
            for (int k = 1; k < n; k++)
                zoneEdges[k] = angles[order[k - 1]] + Mathf.Repeat(angles[order[k]] - angles[order[k - 1]], 360f) * 0.5f;
            if (n > 0)
            {
                zoneEdges[0] = angles[order[0]] - MinGap * 0.5f;
                zoneEdges[n] = angles[order[n - 1]] + MinGap * 0.5f;
            }
            // by how high the sun is in its day: violet at the horizon, orange, blue, the noon's light blue (muted: the icons on them
            // stand out)
            var colours = new Color[n];
            zoneMasks = new Texture2D[n];
            zoneLines = new Texture2D[n];
            zoneIcons = new Texture2D[n];
            for (int k = 0; k < n; k++)
            {
                float hour = SunPosition.BaseHour(biome, ringDay[order[k]]);
                float light = Mathf.Clamp01(Mathf.Sin(Mathf.PI * (hour - rise) / Mathf.Max(0.1f, set - rise)));
                Color violet = new Color(0.30f, 0.22f, 0.36f), orange = new Color(0.50f, 0.32f, 0.25f),
                      blue = new Color(0.26f, 0.42f, 0.58f), noon = new Color(0.33f, 0.50f, 0.65f);
                colours[k] = light < 0.15f ? Color.Lerp(violet, orange, light / 0.15f)
                    : light < 0.6f ? Color.Lerp(orange, blue, (light - 0.15f) / 0.45f) : Color.Lerp(blue, noon, (light - 0.6f) / 0.4f);
                zoneIcons[k] = DialArt.SunIcon(SunHeight(ringDay[order[k]]));
                zoneMasks[k] = DialArt.ZoneMask(zoneEdges[k], zoneEdges[k + 1]);
                zoneLines[k] = DialArt.ZoneLine(zoneEdges[k], zoneEdges[k + 1], Thick);
            }
            dayRing = DialArt.DayZones(zoneEdges, colours);

            // the night: the rest of the ring in three — after sunset, midnight, before sunrise — and the kinds of midnight on
            // an arc under its middle (M17.14)
            var nights = new List<int>();
            for (int i = 0; i < ringDay.Length; i++) if (ringDay[i] != null && ringDay[i].IsMidnight) nights.Add(i);
            nightTime = nights.ToArray();
            duskTime = System.Array.FindIndex(ringDay, t => t != null && t.night == NightLight.DuskMoon);
            dawnTime = System.Array.FindIndex(ringDay, t => t != null && t.night == NightLight.DawnMoon);
            float third = Mathf.Repeat(zoneEdges[0] - zoneEdges[n], 360f) / 3f;
            for (int z = 0; z < 3; z++)
            {
                nightEdges[z] = zoneEdges[n] + z * third;
                nightEdges[z + 1] = nightEdges[z] + third;
                nightZones[z] = DialArt.ZoneMask(nightEdges[z], nightEdges[z + 1]);
                nightZoneLines[z] = DialArt.ZoneLine(nightEdges[z], nightEdges[z + 1], Thick);
                moonIcons[z] = DialArt.NightIcon(z == 0 ? NightLight.DuskMoon : z == 1 ? NightLight.Moon : NightLight.DawnMoon);
            }
            int k2 = nightTime.Length;
            nightMasks = new Texture2D[k2]; nightLines = new Texture2D[k2]; nightIcons = new Texture2D[k2];
            for (int k = 0; k < k2; k++)
            {
                NightSegment(k, k2, out float from, out float to);
                nightMasks[k] = DialArt.OuterZone(from, to, NightIn, NightOut);
                nightLines[k] = DialArt.OuterZone(from, to, NightOut + 0.01f, NightOut + 0.01f + Thick / DialArt.OuterScale);
                nightIcons[k] = DialArt.NightIcon(ringDay[nightTime[k]].night);
            }
            if (sunGlyph == null) sunGlyph = DialArt.SunGlyph();
        }

        readonly Texture2D[] nightZones = new Texture2D[3], nightZoneLines = new Texture2D[3], moonIcons = new Texture2D[3];
        readonly float[] nightEdges = new float[4];
        Texture2D[] nightMasks, nightLines, nightIcons;
        int duskTime = -1, dawnTime = -1;   // the twilight nights (indices in the base)
        int[] nightTime = new int[0];       // the midnights, left to right on their arc
        const float NightIn = DialArt.OuterIn, NightOut = 0.897f;   // a segment's degrees; its edges, shares of the outer half side

        /// <summary>A night's segment under the ring, screen degrees clockwise; the first on the left. Together they span the
        /// night's zones of the ring, edge to edge, as the clouds span the precipitation (2026-12-11, the user).</summary>
        void NightSegment(int k, int count, out float from, out float to)
        {
            float sweep = (nightEdges[3] - nightEdges[0]) / Mathf.Max(count, 1);
            to = nightEdges[3] - k * sweep;
            from = to - sweep;
        }

        static Color NightColour(NightLight n) => n switch
        {
            NightLight.Moon => new Color(0.20f, 0.25f, 0.38f),
            NightLight.FaintAurora => new Color(0.12f, 0.24f, 0.27f),
            _ => new Color(0.12f, 0.34f, 0.30f),
        };

        /// <summary>The icon of a time: 0 — the sun at the very horizon … 3 — noon.</summary>
        static int SunHeight(TimeOfDay t) =>
            t.side == TimeOfDay.Side.Noon ? 3 : t.elevation <= 0f ? 2 : t.elevation >= 3f ? 1 : 0;

        /// <summary>
        /// The time of day, as the weather's ring (2026-12-10, the user): a zone of the 24-hour ring per time, the chosen
        /// one underlined, those the precipitation does not allow dark; the centre — dice. Nothing is chosen when the
        /// window opens; what is still not chosen is rolled at "В бій!". MECHANICS.md M17.4.
        /// </summary>
        public void TimeDial(Rect panel, WeatherDatabase db)
        {
            Styles();
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Час доби", head);
            if (db == null) { GUI.Label(new Rect(panel.x + 14, panel.y + 40, panel.width - 28, 40), "Немає бази погоди.", note); return; }
            var biome = db.Biome;
            ringTimes = db.times; ringBiome = biome;
            TimeArt(db, biome);

            var c = new Vector2(panel.center.x, panel.y + 40 + 26 + DialR);
            var ringRect = new Rect(c.x - DialR, c.y - DialR, 2 * DialR, 2 * DialR);
            GUI.DrawTexture(ringRect, dayRing);
            var ev = Event.current;
            Vector2 m = ev.mousePosition - c;
            float mr = m.magnitude, ma = DialArt.AngleOf(m);
            int hover = -1;   // the zone under the mouse
            if (mr > DialR * DialArt.WeatherIn - 6f && mr < DialR + 8f)
                for (int k = 0; k < zoneTime.Length && hover < 0; k++)
                    if (Mathf.Repeat(ma - zoneEdges[k], 360f) < Mathf.Repeat(zoneEdges[k + 1] - zoneEdges[k], 360f)) hover = k;
            bool centre = mr < CentreR;
            // the night: its three zones of the ring (midnight's takes the moon, if no kind is chosen), and the kinds on the arc under it
            const float OR = DialR * DialArt.OuterScale;
            var outerRect = new Rect(c.x - OR, c.y - OR, 2 * OR, 2 * OR);
            bool nights = nightTime.Length > 0 && (biome == null || biome.nights);
            int hoverNight = -1;
            if (nights && hover < 0 && mr > DialR * DialArt.WeatherIn - 6f && mr < DialR + 8f)
                for (int z = 0; z < 3; z++)
                    if (Mathf.Repeat(ma - nightEdges[z], 360f) < nightEdges[z + 1] - nightEdges[z]) hoverNight = z;
            TimeOfDay NightOf(int z)
            {
                int i = z == 0 ? duskTime : z == 2 ? dawnTime : -1;
                if (i >= 0) return db.times[i];
                if (z != 1) return null;
                return Midnight(kind ?? NightLight.Moon);
            }
            int hoverKind = -1;
            if (nights && mr >= DialR && mr < OR * NightOut + 6f)
                for (int k = 0; k < nightTime.Length; k++)
                {
                    NightSegment(k, nightTime.Length, out float from, out float to);
                    if (Mathf.Repeat(ma - from, 360f) < to - from) { hoverKind = k; hover = hoverNight = -1; }
                }
            TimeOfDay hoverTime = hover >= 0 ? db.times[zoneTime[hover]] : hoverKind >= 0 ? db.times[nightTime[hoverKind]]
                : hoverNight >= 0 ? NightOf(hoverNight) : null;
            if (ev.type == EventType.MouseDown && ev.button == 0 && zoneTime.Length > 0)
            {
                if (hoverTime != null)
                {
                    if (hoverKind >= 0) PickKind(hoverTime.night);
                    else
                    {
                        time = hoverTime;
                        // the chosen light of the night gives way: none by day, the moon in the twilights
                        if (!time.IsNight) kind = null;
                        else if (!time.IsMidnight && kind != null) kind = NightLight.Moon;
                    }
                    FitNight();
                    FitPrecipitation();
                    Changed = true;
                    ev.Use();
                }
                else if (centre)
                {
                    time = Roll(System.Array.FindAll(db.times, t => t != null), TimeAllowed, TimeWeight, time);
                    if (time != null && time.IsMidnight && time.night != NightLight.Moon) kind = time.night;
                    Changed = true;
                    ev.Use();
                }
            }
            // the pad (#155): ✕ on the dice in the centre rolls the time (the ring's zones are the mouse's)
            if (zoneTime.Length > 0 && PadNav.Button(new Rect(c.x - CentreR, c.y - CentreR, 2f * CentreR, 2f * CentreR), GUIContent.none, GUIStyle.none))
            {
                time = Roll(System.Array.FindAll(db.times, t => t != null), TimeAllowed, TimeWeight, time);
                if (time != null && time.IsMidnight && time.night != NightLight.Moon) kind = time.night;
                Changed = true;
            }
            centre |= PadNav.LastFocused;   // the pad's focus lights the dice as the mouse over them

            // the zones, the chosen one's line, the names outside
            var back = GUI.color;
            for (int k = 0; k < zoneTime.Length; k++)
            {
                var t = db.times[zoneTime[k]];
                bool on = t == time, allowed = TimeAllowed(t);
                Shade(ringRect, zoneMasks[k], hover == k, allowed);
                if (on)
                {
                    GUI.color = Gold;
                    GUI.DrawTexture(ringRect, zoneLines[k]);
                }
                var d = DialArt.Dir(zoneEdges[k] + Mathf.Repeat(zoneEdges[k + 1] - zoneEdges[k], 360f) * 0.5f);
                Icon(c + d * DialR * (DialArt.WeatherIn + DialArt.RingOut) * 0.5f, zoneIcons[k], Color.white, allowed);
                GUI.color = new Color(1f, 1f, 1f, allowed ? 1f : 0.45f);
                SideLabel(c + d * (DialR + 10f), d, $"{t.displayName}\n{SunPosition.Clock(SunPosition.BaseHour(biome, t))}", on ? dialGold : dialLabel);
                GUI.color = back;
            }

            // the night and its kinds
            if (nightTime.Length > 0)
            {
                for (int z = 0; z < 3; z++)
                {
                    var t = NightOf(z);
                    if (t == null) continue;
                    bool on = z == 1 ? time != null && time.IsMidnight : t == time;
                    bool can = z == 1 ? System.Array.Exists(nightTime, i => TimeAllowed(db.times[i])) : TimeAllowed(t);
                    GUI.color = z == 1 ? new Color(0.10f, 0.13f, 0.28f) : new Color(0.17f, 0.18f, 0.34f);
                    GUI.DrawTexture(ringRect, nightZones[z]);
                    GUI.color = back;
                    Shade(ringRect, nightZones[z], hoverNight == z, can);
                    if (on) { GUI.color = Gold; GUI.DrawTexture(ringRect, nightZoneLines[z]); GUI.color = back; }
                    Icon(c + DialArt.Dir((nightEdges[z] + nightEdges[z + 1]) * 0.5f) * DialR * (DialArt.WeatherIn + DialArt.RingOut) * 0.5f, moonIcons[z], Color.white, can);
                }
                for (int k = 0; k < nightTime.Length; k++)
                {
                    var t = db.times[nightTime[k]];
                    GUI.color = NightColour(t.night);
                    GUI.DrawTexture(outerRect, nightMasks[k]);
                    GUI.color = back;
                    bool allowed = Goes(t) && (time == null || time.IsMidnight || (time.IsNight && t.night == NightLight.Moon));
                    Shade(outerRect, nightMasks[k], hoverKind == k, allowed);
                    if (t.night == kind) { GUI.color = Gold; GUI.DrawTexture(outerRect, nightLines[k]); GUI.color = back; }
                    NightSegment(k, nightTime.Length, out float from, out float to);
                    Icon(c + DialArt.Dir((from + to) * 0.5f) * OR * (NightIn + NightOut) * 0.5f, nightIcons[k], Color.white, allowed);
                }
            }

            // the centre: dice
            GUI.color = CentreColour(centre);
            GUI.DrawTexture(new Rect(c.x - CentreR, c.y - CentreR, 2 * CentreR, 2 * CentreR), disc);
            GUI.color = back;
            Die(c.x + 3f, c.y, 24f, sunGlyph, centre);

            var shown = hoverTime != null ? hoverTime : time;
            string s = shown == null ? "Час доби навмання." : shown.IsNight ? NightName(shown.night) : $"{shown.displayName}: сонце о {SunPosition.Clock(SunPosition.BaseHour(biome, shown))} (сонячний час).";
            Description(panel, centre ? "Тицни — вибрати навмання з дозволених." : s);
        }

        static string NightName(NightLight n) => n switch
        {
            NightLight.DuskMoon => "Після заходу: місяць низько.", NightLight.DawnMoon => "Перед світанком: місяць низько.",
            NightLight.Moon => "Місячна ніч.", NightLight.FaintAurora => "Ніч: слабке північне сяйво.", _ => "Ніч: яскраве північне сяйво.",
        };

        const float MinGap = 26f;   // degrees, between neighbouring times

        /// <summary>
        /// Where each time of the base sits on the day's dial, screen degrees: at its sun's hour, but pushed apart to at
        /// least 26° (2026-12-10: first light and dawn, sunset and dusk are minutes apart; their names overlapped).
        /// </summary>
        static float[] TimeAngles(WeatherDatabase db, WeatherBiome biome)
        {
            int n = db.times.Length;
            var order = new List<int>();
            var x = new float[n];
            for (int i = 0; i < n; i++)
                if (db.times[i] != null && !db.times[i].IsNight) { x[i] = SunPosition.BaseHour(biome, db.times[i]) * 15f; order.Add(i); }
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

        // Fog greys, no rain blue, rain darker and darker, a thunderstorm's violet
        static readonly Color[] PrecipColours =
        {
            new Color(0.38f, 0.41f, 0.45f), new Color(0.45f, 0.48f, 0.52f), new Color(0.28f, 0.45f, 0.62f),
            new Color(0.24f, 0.38f, 0.54f), new Color(0.18f, 0.28f, 0.44f), new Color(0.27f, 0.21f, 0.40f),
        };

        static readonly string[] PrecipNames = { "Сильний туман", "Легкий туман", "Без опадів", "Легкий дощ", "Сильний дощ", "Гроза" };

        /// <summary>The name, and the icon (DialArt.PrecipitationIcon): in the north snow for heavy rain, a blizzard for a thunderstorm.</summary>
        static string PrecipName(int p, bool snow) =>
            snow && p == (int)Precipitation.HeavyRain ? "Легкий сніг" : snow && p == (int)Precipitation.Thunderstorm ? "Буран" : PrecipNames[p];

        static int PrecipIcon(int p, bool snow) => snow && p >= (int)Precipitation.HeavyRain ? p + 2 : p;

        static string WindName(WeatherState s) => s == null ? "" : (s.name switch
        {
            "Calm" => "Майже штиль", "Light" => "Слабкий вітер", "Fresh" => "Свіжий вітер", "Strong" => "Міцний вітер",
            "Storm" => "Шторм", "Hurricane" => "Ураган", _ => s.displayName,
        }) + $" {s.windSpeed.x:0.#}–{s.windSpeed.y:0.#} м/с";

        Texture2D weatherRing, outerArc, halfTop, halfBottom, cloudGlyph, dropGlyph, windGlyph;
        Cloudiness[] ringClouds;
        WeatherState[] ringStates;
        Texture2D[] cloudIcons, windIcons, precipIcons, cloudSegs, windSegs, precipSegs, cloudLines, windLines, precipLines;

        /// <summary>The clouds and the winds the ring shows, in its order (the same in every biome), and those of the winds this biome has.</summary>
        static void RingOf(WeatherDatabase db, WeatherBiome biome, out Cloudiness[] clouds, out WeatherState[] winds, out WeatherState[] states)
        {
            var sl = new List<WeatherState>();
            foreach (var st in db.states) if (st != null && (biome == null || biome.Allows(st))) sl.Add(st);
            var cl = new List<Cloudiness>();
            foreach (var c0 in db.cloudiness) if (c0 != null) cl.Add(c0);
            cl.Sort((x, y) => x.level.CompareTo(y.level));
            winds = System.Array.FindAll(db.states, w => w != null);
            states = sl.ToArray();
            clouds = cl.ToArray();
        }

        /// <summary>Asks for every picture the dials draw in this biome (DialArtBaker, before a build).</summary>
        public void Prepare(WeatherDatabase db, WeatherBiome biome)
        {
            DialArt.Disc();
            TimeArt(db, biome);
            RingOf(db, biome, out var clouds, out var winds, out _);
            if (winds.Length > 0 && clouds.Length > 0) WeatherArt(clouds, winds);
        }

        /// <summary>The ring's pictures for these clouds and states (made again only when they change).</summary>
        void WeatherArt(Cloudiness[] clouds, WeatherState[] states)
        {
            if (weatherRing != null && ringClouds != null && ringStates != null
                && System.Linq.Enumerable.SequenceEqual(ringClouds, clouds) && System.Linq.Enumerable.SequenceEqual(ringStates, states)) return;
            var cc = new Color[clouds.Length];
            for (int i = 0; i < cc.Length; i++) cc[i] = CloudColour(i, cc.Length);
            var wc = new Color[states.Length];
            for (int i = 0; i < wc.Length; i++) wc[i] = WindColour(wc.Length > 1 ? i / (wc.Length - 1f) : 0f);
            outerArc = DialArt.OuterArc(cc);
            weatherRing = DialArt.WeatherRing(PrecipColours, wc, -1f, -1f);   // no random battle's band any more (2026-12-10)
            if (halfTop == null)
            {
                halfTop = DialArt.HalfDisc(true); halfBottom = DialArt.HalfDisc(false);
                cloudGlyph = DialArt.CloudGlyph(); windGlyph = DialArt.WindGlyph();
                dropGlyph = DialArt.DropGlyph();
                const int P = PrecipitationRules.Count;
                precipSegs = new Texture2D[P]; precipLines = new Texture2D[P]; precipIcons = new Texture2D[P + 2];
                for (int i = 0; i < P; i++)
                {
                    precipSegs[i] = DialArt.SegmentMask(true, i, P);
                    precipLines[i] = DialArt.SegmentUnderline(true, i, P, Thick);
                }
                for (int i = 0; i < P + 2; i++) precipIcons[i] = DialArt.PrecipitationIcon(i);
            }
            cloudSegs = new Texture2D[clouds.Length];
            for (int i = 0; i < clouds.Length; i++) cloudSegs[i] = DialArt.OuterMask(i, clouds.Length);
            windSegs = new Texture2D[states.Length];
            for (int i = 0; i < states.Length; i++) windSegs[i] = DialArt.SegmentMask(false, i, states.Length);
            cloudLines = new Texture2D[clouds.Length];
            for (int i = 0; i < clouds.Length; i++) cloudLines[i] = DialArt.OuterLine(i, clouds.Length, Thick / DialArt.OuterScale);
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
        /// The weather (2026-12-09, the user): a ring of two half arcs — the precipitation on top (heavy fog … thunderstorm;
        /// 2026-12-10), the wind below (near calm … hurricane) — and the clouds (clear … overcast) on an arc outside the top,
        /// forecast icons in them; the centre cut in three: dice for the clouds, the precipitation and the wind — a click picks one at once, in the menu, among what the other choice allows (2026-12-10, the user). Nothing
        /// is chosen when the window opens (so nothing is dimmed); what is still not chosen is rolled the same way at "В бій!".
        /// A choice the other one does not allow is dim; clicked, it moves the other to the nearest allowed (strong wind
        /// not without clouds: the states' allowed cloudiness). MECHANICS.md M17.4.
        /// </summary>
        public void WeatherDial(Rect panel, WeatherDatabase db)
        {
            Styles();
            GUI.Label(new Rect(panel.x + 14, panel.y + 6, panel.width, 28), "Погода", head);
            if (db == null) return;
            var biome = db.Biome;
            RingOf(db, biome, out var clouds, out var winds, out var states);
            bool InBiome(WeatherState w) => System.Array.IndexOf(states, w) >= 0;   // the others are shown but cannot be taken (2026-12-11, the user)
            if (states.Length == 0 || clouds.Length == 0) return;
            bool snows = PrecipitationRules.Snows(biome);
            WeatherArt(clouds, winds);
            ringAllStates = states; ringAllClouds = clouds;

            // the size and place of the day's dial beside it; the icons inside the segments
            const float R = DialR;
            float iconR = R * (DialArt.WeatherIn + DialArt.RingOut) * 0.5f;
            var c = new Vector2(panel.center.x, panel.y + 40 + 26 + DialR);
            var ringRect = new Rect(c.x - R, c.y - R, 2 * R, 2 * R);
            GUI.DrawTexture(ringRect, weatherRing);
            const float OR = R * DialArt.OuterScale, outerIconR = OR * (DialArt.OuterIn + DialArt.OuterOut) * 0.5f;
            var outerRect = new Rect(c.x - OR, c.y - OR, 2 * OR, 2 * OR);   // the clouds' arc
            GUI.DrawTexture(outerRect, outerArc);

            var ev = Event.current;
            Vector2 m = ev.mousePosition - c;
            float mr = m.magnitude, ma = DialArt.AngleOf(m);
            const int PrecipCount = PrecipitationRules.Count;
            int hoverCloud = -1, hoverWind = -1, hoverPrecip = -1;
            if (mr >= R && mr < OR + 2f) hoverCloud = DialArt.WeatherSegment(ma, true, clouds.Length);
            else if (mr > R * DialArt.WeatherIn - 6f && mr < R) hoverPrecip = DialArt.WeatherSegment(ma, true, PrecipCount);
            if (mr > R * DialArt.WeatherIn - 6f && mr < R + 8f) hoverWind = DialArt.WeatherSegment(ma, false, winds.Length);
            const float cr = CentreR;
            bool centerCloud = mr < cr && m.y < 0f && m.x < 0f, centerPrecip = mr < cr && m.y < 0f && m.x >= 0f,
                 centerWind = mr < cr && m.y >= 0f;
            if (ev.type == EventType.MouseDown && ev.button == 0)
            {
                if (hoverCloud >= 0) { PickClouds(clouds[hoverCloud], states); FitPrecipitation(); Changed = true; ev.Use(); }
                else if (hoverPrecip >= 0) { PickPrecipitation((Precipitation)hoverPrecip, db, clouds, states); Changed = true; ev.Use(); }
                else if (hoverWind >= 0 && !InBiome(winds[hoverWind])) ev.Use();
                else if (hoverWind >= 0) { PickWind(winds[hoverWind], clouds); FitPrecipitation(); Changed = true; ev.Use(); }
                else if (centerCloud) { cloudsChoice = Roll(clouds, CloudsAllowed, c1 => WeatherDice.Weight(c1, precipitation), cloudsChoice); Changed = true; ev.Use(); }
                else if (centerPrecip) { precipitation = RollPrecipitation(); Changed = true; ev.Use(); }
                else if (centerWind) { state = Roll(states, WindAllowed, WeatherDice.Weight, state); Changed = true; ev.Use(); }
            }
            // the pad (#155): ✕ on a die in the centre rolls the clouds, the precipitation or the wind (the segments are the mouse's)
            if (PadNav.Button(new Rect(c.x - CentreR, c.y - CentreR, CentreR - 1f, CentreR), GUIContent.none, GUIStyle.none))
            { cloudsChoice = Roll(clouds, CloudsAllowed, c1 => WeatherDice.Weight(c1, precipitation), cloudsChoice); Changed = true; }
            centerCloud |= PadNav.LastFocused;   // the pad's focus lights a die as the mouse over it
            if (PadNav.Button(new Rect(c.x + 1f, c.y - CentreR, CentreR - 1f, CentreR), GUIContent.none, GUIStyle.none))
            { precipitation = RollPrecipitation(); Changed = true; }
            centerPrecip |= PadNav.LastFocused;
            if (PadNav.Button(new Rect(c.x - CentreR, c.y, 2f * CentreR, CentreR), GUIContent.none, GUIStyle.none))
            { state = Roll(states, WindAllowed, WeatherDice.Weight, state); Changed = true; }
            centerWind |= PadNav.LastFocused;

            // the segments: under the mouse lighter, not allowed by the other choice dark; the chosen underlined
            var back = GUI.color;
            for (int i = 0; i < clouds.Length; i++)
                Shade(outerRect, cloudSegs[i], hoverCloud == i, CloudsAllowed(clouds[i]));
            for (int i = 0; i < PrecipCount; i++)
                Shade(ringRect, precipSegs[i], hoverPrecip == i, Fits((Precipitation)i));
            for (int i = 0; i < winds.Length; i++)
                Shade(ringRect, windSegs[i], hoverWind == i, InBiome(winds[i]) && WindAllowed(winds[i]));
            GUI.color = back;

            int ci = System.Array.IndexOf(clouds, cloudsChoice), wi = System.Array.IndexOf(winds, state);
            GUI.color = Gold;
            if (ci >= 0) GUI.DrawTexture(outerRect, cloudLines[ci]);
            if (precipitation.HasValue) GUI.DrawTexture(ringRect, precipLines[(int)precipitation.Value]);
            if (wi >= 0) GUI.DrawTexture(ringRect, windLines[wi]);
            GUI.color = back;

            // the centre: dice for the clouds and the precipitation above, for the wind below (its sign and a "?")
            const float quarter = (cr - 1f) / (2f * cr);   // the top half disc in two, 2 px apart
            GUI.color = CentreColour(centerCloud);
            GUI.DrawTextureWithTexCoords(new Rect(c.x - cr, c.y - cr, cr - 1f, 2 * cr), halfTop, new Rect(0f, 0f, quarter, 1f));
            GUI.color = CentreColour(centerPrecip);
            GUI.DrawTextureWithTexCoords(new Rect(c.x + 1f, c.y - cr, cr - 1f, 2 * cr), halfTop, new Rect(1f - quarter, 0f, quarter, 1f));
            GUI.color = CentreColour(centerWind);
            GUI.DrawTexture(new Rect(c.x - cr, c.y - cr, 2 * cr, 2 * cr), halfBottom);
            GUI.color = back;
            Die(c.x - 14f, c.y - cr * 0.42f, 15f, cloudGlyph, centerCloud);
            Die(c.x + 18f, c.y - cr * 0.42f, 15f, dropGlyph, centerPrecip);
            Die(c.x + 2f, c.y + cr * 0.45f, 20f, windGlyph, centerWind);

            // the icons inside the segments
            for (int i = 0; i < clouds.Length; i++)
                Icon(c + DialArt.Dir(DialArt.WeatherAngle(true, i, clouds.Length)) * outerIconR, cloudIcons[i], Color.white, CloudsAllowed(clouds[i]));
            for (int i = 0; i < PrecipCount; i++)
                Icon(c + DialArt.Dir(DialArt.WeatherAngle(true, i, PrecipCount)) * iconR, precipIcons[PrecipIcon(i, snows)], Color.white, Fits((Precipitation)i));
            for (int i = 0; i < winds.Length; i++)
                Icon(c + DialArt.Dir(DialArt.WeatherAngle(false, i, winds.Length)) * iconR, windIcons[i], Color.white, InBiome(winds[i]) && WindAllowed(winds[i]));

            // three lines: what is chosen (or under the mouse), and the wind's note
            var shownClouds = hoverCloud >= 0 ? clouds[hoverCloud] : cloudsChoice;
            string cloudsText = shownClouds != null ? CloudName(shownClouds) : "хмари навмання";
            int shownPrecip = hoverPrecip >= 0 ? hoverPrecip : precipitation.HasValue ? (int)precipitation.Value : -1;
            string precipText = shownPrecip >= 0 ? PrecipName(shownPrecip, snows) : "опади навмання";
            var shown = hoverWind >= 0 ? winds[hoverWind] : state;
            string windText = shown != null ? WindName(shown) : "вітер навмання";
            string hint = centerCloud || centerPrecip || centerWind ? "Тицни — вибрати навмання з дозволених."
                : shown != null && !InBiome(shown) ? "У цьому біомі такого вітру не буває."
                : shown != null && shown.windSpeed.y > BotWind + 0.01f ? "Бот майже не воював при такому вітрі."
                : "Напрям вітру випадковий.";
            Description(panel, $"{cloudsText} · {precipText}\n{windText}\n{hint}");
        }

        // ------------------------------------------------------------------ what goes with what

        /// <summary>The time goes with everything chosen (a night — only in the north, under thin clouds and dry: M17.14).</summary>
        bool TimeAllowed(TimeOfDay t) => Goes(t) && (kind == null || (t.IsNight && (kind == NightLight.Moon ? !t.IsMidnight || t.night == NightLight.Moon : t.night == kind)));

        /// <summary>... with everything but the chosen light of the night.</summary>
        bool Goes(TimeOfDay t) => PrecipitationAllows(t) && t.Allows(state, ringBiome) && t.Allows(cloudsChoice, ringBiome) && (ringBiome == null || ringBiome.Allows(t));

        /// <summary>The kinds of midnight together as likely as one other time.</summary>
        float TimeWeight(TimeOfDay t) => t.IsMidnight ? 1f / Mathf.Max(1, nightTime.Length) : 1f;

        WeatherBiome ringBiome;

        TimeOfDay Midnight(NightLight n) => ringTimes == null ? null : System.Array.Find(ringTimes, t => t != null && t.IsMidnight && t.night == n);

        /// <summary>The time the rest must go with: the chosen one, or the night of the chosen light.</summary>
        TimeOfDay When => time != null ? time : kind.HasValue ? Midnight(kind.Value) : null;

        /// <summary>This light of the night, as a wind or clouds are taken: it chooses no time by itself, a chosen one that has
        /// no such light moves to the nearest that has — the moon's is any night, the northern lights' only midnight.</summary>
        void PickKind(NightLight n)
        {
            kind = n;
            if (time == null) return;
            if (n == NightLight.Moon && !time.IsNight)
            {
                bool evening = SunPosition.BaseHour(ringBiome, time) >= 12f;
                time = System.Array.Find(ringTimes, t => t != null && t.night == (evening ? NightLight.DuskMoon : NightLight.DawnMoon)) ?? Midnight(n);
            }
            else if (n != NightLight.Moon || time.IsMidnight) time = Midnight(n);
        }

        /// <summary>A night was taken: a wind and clouds it does not allow move to the nearest it does.</summary>
        void FitNight()
        {
            var when = When;
            if (when == null || !when.IsNight) return;
            if (!when.Allows(state, ringBiome) && ringAllStates != null)
            {
                WeatherState best = null;
                foreach (var s in ringAllStates)
                    if (when.Allows(s, ringBiome) && (best == null || Mathf.Abs(s.beaufort - state.beaufort) < Mathf.Abs(best.beaufort - state.beaufort))) best = s;
                state = best;
            }
            if (!when.Allows(cloudsChoice, ringBiome) && ringAllClouds != null)
            {
                Cloudiness best = null;
                foreach (var c in ringAllClouds)
                    if (when.Allows(c, ringBiome) && (state == null || state.Allows(c)) &&
                        (best == null || Mathf.Abs(c.level - cloudsChoice.level) < Mathf.Abs(best.level - cloudsChoice.level))) best = c;
                cloudsChoice = best;
            }
        }

        /// <summary>The weather was chosen against a night: it gives way to the nearest light time.</summary>
        void FitTime()
        {
            if (When == null || !When.IsNight || Goes(When)) return;
            kind = null;
            if (time == null) return;
            TimeOfDay best = null;
            float bestGap = float.MaxValue;
            foreach (var t in ringTimes)
            {
                if (t == null || t.IsNight || !PrecipitationAllows(t)) continue;
                float gap = Mathf.Abs(Mathf.DeltaAngle(SunPosition.BaseHour(ringBiome, t) * 15f, SunPosition.BaseHour(ringBiome, time) * 15f));
                if (gap < bestGap - 0.5f) { best = t; bestGap = gap; }
            }
            time = best;
        }

        bool PrecipitationAllows(TimeOfDay t) => precipitation == null || PrecipitationRules.Allows(precipitation.Value, t, ringBiome);

        /// <summary>The biome changed: a wind it does not have is chosen no more.</summary>
        public void FitBiome(WeatherBiome biome)
        {
            if (state != null && biome != null && !biome.Allows(state)) { state = null; FitPrecipitation(); }
            if (time != null && biome != null && !biome.Allows(time)) time = null;
            if (biome != null && !biome.nights) kind = null;
        }

        /// <summary>The chosen wind and precipitation allow these clouds.</summary>
        bool CloudsAllowed(Cloudiness c) =>
            (When == null || When.Allows(c, ringBiome)) && (state == null || state.Allows(c)) && (precipitation == null || PrecipitationRules.Allows(precipitation.Value, c));

        /// <summary>The chosen precipitation and clouds allow this wind; with no clouds chosen, some go with both.</summary>
        bool WindAllowed(WeatherState s) =>
            (When == null || When.Allows(s, ringBiome)) &&
            (precipitation == null || PrecipitationRules.Allows(precipitation.Value, s)) &&
            (cloudsChoice != null ? s.Allows(cloudsChoice) : precipitation == null || SomeClouds(s, precipitation.Value));

        static bool SomeClouds(WeatherState s, Precipitation p) =>
            System.Array.Exists(s.allowedCloudiness, c => c != null && PrecipitationRules.Allows(p, c));

        /// <summary>This precipitation goes with everything else chosen.</summary>
        bool Fits(Precipitation p) => PrecipitationRules.Allows(p, When, ringBiome) && PrecipitationRules.Allows(p, state) && (cloudsChoice != null
            ? PrecipitationRules.Allows(p, cloudsChoice) : state == null || SomeClouds(state, p));

        /// <summary>The precipitation after another choice: one it does not allow gives way (heavy fog to light, a thunderstorm to heavy rain, heavy rain to light, else none).</summary>
        public void FitPrecipitation()
        {
            while (precipitation != null && precipitation != Precipitation.None && !Fits(precipitation.Value))
                precipitation = precipitation switch
                {
                    Precipitation.HeavyFog => Precipitation.LightFog,
                    Precipitation.Thunderstorm => Precipitation.HeavyRain,
                    Precipitation.HeavyRain => Precipitation.LightRain,
                    _ => Precipitation.None,
                };
        }

        /// <summary>This precipitation; the time, the clouds or the wind that do not allow it move to the nearest that do.</summary>
        void PickPrecipitation(Precipitation p, WeatherDatabase db, Cloudiness[] clouds, WeatherState[] states)
        {
            precipitation = p;
            FitTime();
            if (!PrecipitationRules.Allows(p, time, ringBiome))
            {
                float from = SunPosition.BaseHour(db.Biome, time), bestGap = float.MaxValue, bestHour = 0f;
                TimeOfDay best = null;
                foreach (var t in db.times)
                {
                    if (t == null || !PrecipitationRules.Allows(p, t, ringBiome)) continue;
                    float hour = SunPosition.BaseHour(db.Biome, t), gap = Mathf.Abs(hour - from);
                    // as near on both sides of noon: the earlier
                    if (best != null && (gap > bestGap + 0.05f || (gap > bestGap - 0.05f && hour > bestHour))) continue;
                    best = t; bestGap = gap; bestHour = hour;
                }
                if (best != null) time = best;
            }
            if (!PrecipitationRules.Allows(p, state))
            {
                WeatherState best = null;
                foreach (var s in states)
                    if (PrecipitationRules.Allows(p, s) && (cloudsChoice == null || s.Allows(cloudsChoice)) &&
                        (best == null || Mathf.Abs(s.beaufort - state.beaufort) < Mathf.Abs(best.beaufort - state.beaufort))) best = s;
                if (best != null) state = best;
            }
            if (cloudsChoice != null && !PrecipitationRules.Allows(p, cloudsChoice))
            {
                Cloudiness best = null;
                foreach (var c in clouds)
                    if (PrecipitationRules.Allows(p, c) && (best == null || Mathf.Abs(c.level - cloudsChoice.level) < Mathf.Abs(best.level - cloudsChoice.level))) best = c;
                if (best != null) PickClouds(best, states);
            }
            else if (cloudsChoice == null && state != null && !SomeClouds(state, p))
            {
                WeatherState best = null;
                foreach (var s in states)
                    if (SomeClouds(s, p) && (best == null || Mathf.Abs(s.beaufort - state.beaufort) < Mathf.Abs(best.beaufort - state.beaufort))) best = s;
                if (best != null) state = best;
            }
        }

        static readonly Precipitation[] AllPrecipitation = (Precipitation[])System.Enum.GetValues(typeof(Precipitation));

        /// <summary>One of those that fit, by the chances in this wind (none chosen — over all that go); another than now.</summary>
        Precipitation? RollPrecipitation()
        {
            var got = WeatherDice.Pick(System.Array.ConvertAll(AllPrecipitation, p => (Precipitation?)p), p => p != precipitation && Fits(p.Value), p =>
            {
                if (state != null) return WeatherDice.Weight(p.Value, state);
                float sum = 0f;
                foreach (var s in ringAllStates)
                    if (cloudsChoice == null || s.Allows(cloudsChoice)) sum += WeatherDice.Weight(s) * WeatherDice.Weight(p.Value, s);
                return sum;
            }, dice);
            return got ?? precipitation;
        }

        /// <summary>The AI has fought only up to this wind, m/s (its knowledge, M12): above it the menu warns.</summary>
        const float BotWind = 11f;
        readonly System.Random dice = new System.Random();
        WeatherState[] ringAllStates;
        Cloudiness[] ringAllClouds;
        TimeOfDay[] ringTimes;

        /// <summary>What the player left unchosen, rolled now (the battle gets it all): the wind, then the precipitation,
        /// the clouds, the time — each from those that go with what is chosen and rolled before it. MECHANICS.md M17.4.</summary>
        public void RollUnchosen()
        {
            if (ringAllStates == null || ringAllClouds == null) return;
            rolledState = state == null;
            if (rolledState) state = Roll(ringAllStates, WindAllowed, s => WeatherDice.Weight(s) * WeatherDice.Waited(s), null);
            rolledPrecipitation = precipitation == null;
            if (rolledPrecipitation)
            {
                var fit = System.Array.FindAll(AllPrecipitation, p => Fits(p));
                precipitation = fit.Length == 0 ? Precipitation.None
                    : WeatherDice.Pick(fit, p => true, p => WeatherDice.Weight(p, state) * WeatherDice.Waited(p), dice);
            }
            rolledClouds = cloudsChoice == null;
            if (rolledClouds) cloudsChoice = Roll(ringAllClouds, CloudsAllowed, c => WeatherDice.Weight(c, precipitation), null);
            rolledTime = time == null;
            if (rolledTime) time = Roll(System.Array.FindAll(ringTimes, t => t != null), TimeAllowed, TimeWeight, null);
            WeatherDice.Seen(ringAllStates, state, precipitation.Value);
        }
        /// <summary>The quick start's saved weather (M11.9), as if rolled: the window, opened again, shows them unchosen.</summary>
        public void SetRolled(TimeOfDay t, WeatherState s, Cloudiness c, Precipitation? p)
        {
            time = t; state = s; cloudsChoice = c; precipitation = p;
            rolledTime = rolledState = rolledClouds = rolledPrecipitation = true;
        }

        /// <summary>Rolled at "В бій!", not chosen by the player: unchosen again when the window opens.</summary>
        bool rolledState, rolledPrecipitation, rolledClouds, rolledTime;

        /// <summary>One of the items that pass, by their weights, not <paramref name="not"/> if there is another; none pass — the first.</summary>
        T Roll<T>(T[] items, System.Predicate<T> ok, System.Func<T, float> weight, T not) where T : class =>
            WeatherDice.Pick(items, x => ok(x) && x != not, weight, dice) ?? WeatherDice.Pick(items, ok, weight, dice) ?? items[0];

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
            FitTime();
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
            FitTime();
            if (cloudsChoice == null || s.Allows(cloudsChoice)) return;
            Cloudiness best = null;
            foreach (var c in clouds)
                if (s.Allows(c) && (best == null || Mathf.Abs(c.level - cloudsChoice.level) < Mathf.Abs(best.level - cloudsChoice.level))) best = c;
            cloudsChoice = best;
        }

    }
}
