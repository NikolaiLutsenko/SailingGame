using System.Collections.Generic;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// The two sides at the top centre of the battle screen (#221, MECHANICS.md M10.10): each side's ensign, waving as in
    /// the wind, and on it how many of her ships are still fighting (<see cref="ShipTeam.Fighting"/>). When one drops
    /// out, the number turns red for <see cref="RedTime"/> s. Mine on the left, the enemy's on the right. Looks only.
    /// </summary>
    public class TeamFlagsHud : MonoBehaviour
    {
        /// <summary>The flag at 1080p, px (larger on taller screens).</summary>
        const float FlagW = 96f, FlagH = 64f;
        const float Top = 14f, Between = 64f;
        /// <summary>How long the number stays red after a ship drops out, s (then fades to white over <see cref="FadeTime"/>).</summary>
        const float RedTime = 6f, FadeTime = 0.5f, PopTime = 0.4f;
        static readonly Color Red = new Color(1f, 0.25f, 0.2f, 1f);

        /// <summary>The lowest point the panel takes this frame, px (0 when hidden): what sits at the top centre goes under it.</summary>
        public static float Bottom { get; private set; }

        readonly int[] alive = new int[2], last = { -1, -1 };
        readonly float[] redSince = { -100f, -100f };
        readonly Nation[] flag = new Nation[2];
        readonly Texture2D[] picture = new Texture2D[2];
        readonly Nation?[] pictureOf = new Nation?[2];
        bool shown;
        HudShape cloth;
        readonly Label[] number = new Label[2];
        Label vs;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<TeamFlagsHud>() != null) return;
            var go = new GameObject("Team Flags HUD");
            DontDestroyOnLoad(go);
            go.AddComponent<TeamFlagsHud>();
        }

        bool Hidden => MainMenu.IsOpen || ShipSelectWindow.IsOpen || StatsWindow.IsOpen || GameMenu.IsOpen
                       || BattleSummaryWindow.IsOpen || ReplayPlayer.Playing;

        void Update()
        {
            int total0 = 0, total1 = 0;
            alive[0] = alive[1] = 0;
            ShipTeam first0 = null, first1 = null;
            foreach (var s in ShipTeam.All)
            {
                if (s == null) continue;
                int t = s.team == ShipTeam.PlayerTeam ? 0 : 1;
                if (t == 0) { total0++; if (first0 == null) first0 = s; }
                else { total1++; if (first1 == null) first1 = s; }
                if (s.Fighting) alive[t]++;
            }
            shown = total0 > 0 && total1 > 0 && !Hidden;
            if (!shown)
            {
                last[0] = last[1] = -1;   // the next battle starts white
                Bottom = 0f;
                return;
            }
            Flag(0, first0);
            Flag(1, first1);
            for (int t = 0; t < 2; t++)
            {
                if (last[t] >= 0 && alive[t] < last[t]) redSince[t] = Time.unscaledTime;
                else if (last[t] < 0) redSince[t] = -100f;
                last[t] = alive[t];
            }
        }

        void Flag(int t, ShipTeam ship)
        {
            var p = ship != null ? ship.GetComponent<ShipPennants>() : null;
            flag[t] = p != null ? p.ShownEnsign : ship != null ? ship.nation : Nation.None;
            if (pictureOf[t] != flag[t]) { picture[t] = ShipPennants.EnsignPicture(flag[t]); pictureOf[t] = flag[t]; }
        }

        /// <summary>One steady breeze for the HUD's flags, whatever the battle's wind: 1.2 waves a second, amplitude 6% of the flag.</summary>
        const float WavesPerSecond = 1.2f, Amplitude = 0.06f;

        /// <summary>The flags' wave is drawn anew this many times a second (#293).</summary>
        const float Pace = 30f;
        float next;
        int paceHeight;

        void OnEnable() => HudRoot.Late(Tick);

        void OnDisable()
        {
            HudRoot.Unlate(Tick);
            Show(false);
        }

        void Show(bool on)
        {
            if (cloth == null) return;
            cloth.Show(on); vs.Show(on); number[0].Show(on); number[1].Show(on);
        }

        /// <summary>#293: the flags as a mesh of UI Toolkit (made anew 30 times a second: the cloth waves), the numbers and "VS"
        /// texts with an outline of their own.</summary>
        void Tick()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.TeamFlagsHud");
            if (cloth == null)
            {
                if (!shown) return;
                var layer = HudRoot.Layer(HudLayer.Flags);
                if (layer == null) return;
                cloth = new HudShape(layer, "Team flags");
                for (int t = 0; t < 2; t++) number[t] = Ui.Text(layer, 36, true, TextAnchor.MiddleCenter);
                vs = Ui.Text(layer, 16, true, TextAnchor.MiddleCenter);
            }
            Show(shown);
            if (!shown) return;
            // #293: the cloth and the numbers on it waved anew Pace times a second, not every frame
            if (Time.unscaledTime < next && Screen.height == paceHeight) return;
            next = Time.unscaledTime + 1f / Pace;
            paceHeight = Screen.height;
            float u = Mathf.Max(1f, Screen.height / 1080f);
            float w = FlagW * u, h = FlagH * u, top = Top * u;
            float cx = Screen.width * 0.5f, gap = Between * u * 0.5f;
            float amp = h * Amplitude;
            cloth.Clear();
            for (int t = 0; t < 2; t++)
            {
                var r = new Rect(t == 0 ? cx - gap - w : cx + gap, top, w, h);
                float seed = t * 1.7f;
                DrawFlag(r, picture[t], amp, seed, u);
                // the number on the flag, moving with the cloth at its middle
                float dy = Wave(0.5f, 0.5f, amp, seed, out _);
                DrawNumber(number[t], new Rect(r.x, r.y + dy, w, h), t, u);
            }
            cloth.Done();
            vs.Size(Mathf.RoundToInt(16f * u));
            vs.Place(new Rect(cx - gap, top, gap * 2f, h));
            Outlined(vs, "VS", new Color(1f, 1f, 1f, 0.85f), u, 1f);
            Bottom = top + h + amp + 4f * u;
        }

        /// <summary>How far the cloth at <paramref name="s"/> (0 the hoist … 1 the fly), <paramref name="v"/> (0 top … 1 bottom)
        /// is moved down, px, and its light (the slope of the wave).</summary>
        float Wave(float s, float v, float amp, float seed, out float light)
        {
            float reach = Mathf.Pow(s, 1.2f);
            float ph = s * Waves * Mathf.PI * 2f - Time.unscaledTime * WavesPerSecond * Mathf.PI * 2f + seed;
            float twist = 0.35f * Mathf.Sin(ph * 0.6f + v * 2.2f + seed);   // the fly's corners don't move as one
            light = 1f - 0.22f * reach * Mathf.Cos(ph);
            return amp * reach * (Mathf.Sin(ph) + 0.22f * Mathf.Sin(ph * 2.3f + 1.1f) + twist);
        }

        const float Waves = 1.25f;   // wavelengths across the flag
        const int Cols = 28, Rows = 6;

        /// <summary>
        /// The flag as a grid of quads (not pixel-snapped strips): a shadow, a dark edge, then the cloth. One grid of
        /// (Cols + 1) × (Rows + 1) points, its wave taken once a point and put in three times (#250: the wave taken for
        /// every corner of every quad of every pass cost 0.72 ms a frame).
        /// </summary>
        readonly List<Vector2> points = new List<Vector2>((Cols + 1) * (Rows + 1));
        readonly List<Color> lights = new List<Color>((Cols + 1) * (Rows + 1));

        void DrawFlag(Rect r, Texture2D tex, float amp, float seed, float u)
        {
            int across = Cols + 1, down = Rows + 1;
            points.Clear(); lights.Clear();
            for (int i = 0; i < across; i++)
                for (int j = 0; j < down; j++)
                {
                    float s = (float)i / Cols, v = (float)j / Rows;
                    float dy = Wave(s, v, amp, seed, out float light);
                    points.Add(new Vector2(r.x + s * r.width, r.y + v * r.height + dy));
                    lights.Add(new Color(light, light, light, 1f));
                }
            // the edge: a pixel past the cloth all round — the same cloth a little bigger about its middle
            var grow = new Vector2((r.width + 2f * u) / r.width, (r.height + 2f * u) / r.height);
            cloth.Grid(points, lights, across, down, null, new Color(0f, 0f, 0f, 0.35f), new Vector2(2f * u, 3f * u), Vector2.one, r.center);
            cloth.Grid(points, lights, across, down, null, new Color(0f, 0f, 0f, 0.6f), Vector2.zero, grow, r.center);
            cloth.Grid(points, lights, across, down, tex, Color.white, Vector2.zero, Vector2.one, r.center);
        }

        void DrawNumber(Label l, Rect r, int t, float u)
        {
            float since = Time.unscaledTime - redSince[t];
            float red = since < RedTime ? 1f : since < RedTime + FadeTime ? 1f - (since - RedTime) / FadeTime : 0f;
            float pop = since < PopTime ? 1f + 0.35f * (1f - since / PopTime) : 1f;
            l.Size(Mathf.RoundToInt(36f * u * pop));
            l.Place(r);
            Outlined(l, HudText.Num("", alive[t]).text, Color.Lerp(Color.white, Red, red), u, 2f);
        }

        /// <summary>Text with a dark edge all round, readable on any flag.</summary>
        static void Outlined(Label l, string text, Color c, float u, float edge)
        {
            l.Set(text, c);
            l.Outline(edge * u, new Color(0.03f, 0.04f, 0.07f, 0.92f * c.a));
        }
    }
}
