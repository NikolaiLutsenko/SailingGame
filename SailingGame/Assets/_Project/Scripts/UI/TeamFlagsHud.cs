using SailingGame.Ship;
using UnityEngine;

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
        GUIStyle number, vs;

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
        Material material;

        void OnDestroy() { if (material != null) Destroy(material); if (mesh != null) Destroy(mesh); }

        void OnGUI()
        {
            using var hud = SailingGame.UI.HudBatch.Scope();
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.TeamFlagsHud");   // #250: IMGUI is drawn inside the render pipeline
            if (!shown || Event.current.type != EventType.Repaint) return;
            float u = Mathf.Max(1f, Screen.height / 1080f);
            float w = FlagW * u, h = FlagH * u, top = Top * u;
            number ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Overflow };
            vs ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            vs.fontSize = Mathf.RoundToInt(16f * u);

            float cx = Screen.width * 0.5f, gap = Between * u * 0.5f;
            var old = GUI.color;
            float amp = h * Amplitude;
            for (int t = 0; t < 2; t++)
            {
                var r = new Rect(t == 0 ? cx - gap - w : cx + gap, top, w, h);
                float seed = t * 1.7f;
                DrawFlag(r, picture[t], amp, seed, u);
                // the number on the flag, moving with the cloth at its middle
                float dy = Wave(0.5f, 0.5f, amp, seed, out _);
                DrawNumber(new Rect(r.x, r.y + dy, w, h), t, u);
            }
            GUI.color = Color.white;
            Outlined(new Rect(cx - gap, top, gap * 2f, h), HudText.Of("VS"), vs, new Color(1f, 1f, 1f, 0.85f), u, 1f);
            GUI.color = old;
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
        /// The flag as a grid of quads (not pixel-snapped strips): a shadow, a dark edge, then the cloth. One mesh of
        /// (Cols + 1) × (Rows + 1) points, its wave taken once a point and drawn three times (#250: the wave taken for
        /// every corner of every quad of every pass and sent through GL a vertex at a time cost 0.72 ms a frame).
        /// </summary>
        Mesh mesh;
        Vector3[] points;
        Color[] lights;

        void DrawFlag(Rect r, Texture2D tex, float amp, float seed, float u)
        {
            if (material == null)
            {
                var shader = Shader.Find("UI/Default");
                if (shader == null) return;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            int across = Cols + 1, down = Rows + 1;
            if (mesh == null)
            {
                mesh = new Mesh { name = "TeamFlagsHud", hideFlags = HideFlags.HideAndDontSave };
                mesh.MarkDynamic();
                points = new Vector3[across * down];
                lights = new Color[across * down];
                var uv = new Vector2[across * down];
                var quads = new int[Cols * Rows * 6];
                for (int i = 0; i < across; i++)
                    for (int j = 0; j < down; j++)
                        uv[i * down + j] = new Vector2((float)i / Cols, 1f - (float)j / Rows);
                int q = 0;
                for (int i = 0; i < Cols; i++)
                    for (int j = 0; j < Rows; j++)
                    {
                        int a = i * down + j, b = a + down, c = b + 1, d = a + 1;
                        quads[q++] = a; quads[q++] = b; quads[q++] = c;
                        quads[q++] = a; quads[q++] = c; quads[q++] = d;
                    }
                mesh.vertices = points;
                mesh.uv = uv;
                mesh.triangles = quads;
            }
            for (int i = 0; i < across; i++)
                for (int j = 0; j < down; j++)
                {
                    float s = (float)i / Cols, v = (float)j / Rows;
                    float dy = Wave(s, v, amp, seed, out float light);
                    points[i * down + j] = new Vector3(r.x + s * r.width, r.y + v * r.height + dy, 0f);
                    lights[i * down + j] = new Color(light, light, light, 1f);
                }
            mesh.SetVertices(points);
            mesh.SetColors(lights);

            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, Screen.width, Screen.height, 0f);   // y down, as the GUI
            for (int pass = 0; pass < 3; pass++)
            {
                material.mainTexture = pass == 2 && tex != null ? tex : Texture2D.whiteTexture;
                material.color = pass == 0 ? new Color(0f, 0f, 0f, 0.35f) : pass == 1 ? new Color(0f, 0f, 0f, 0.6f) : Color.white;
                material.SetPass(0);
                Matrix4x4 m = Matrix4x4.identity;
                if (pass == 0) m = Matrix4x4.Translate(new Vector3(2f * u, 3f * u, 0f));
                else if (pass == 1)
                {
                    // the edge: a pixel past the cloth all round — the same cloth a little bigger about its middle
                    var mid = new Vector3(r.center.x, r.center.y, 0f);
                    var grow = new Vector3((r.width + 2f * u) / r.width, (r.height + 2f * u) / r.height, 1f);
                    m = Matrix4x4.Translate(mid) * Matrix4x4.Scale(grow) * Matrix4x4.Translate(-mid);
                }
                Graphics.DrawMeshNow(mesh, m);
            }
            GL.PopMatrix();
        }

        void DrawNumber(Rect r, int t, float u)
        {
            float since = Time.unscaledTime - redSince[t];
            float red = since < RedTime ? 1f : since < RedTime + FadeTime ? 1f - (since - RedTime) / FadeTime : 0f;
            float pop = since < PopTime ? 1f + 0.35f * (1f - since / PopTime) : 1f;
            number.fontSize = Mathf.RoundToInt(36f * u * pop);
            Outlined(r, HudText.Num("", alive[t]), number, Color.Lerp(Color.white, Red, red), u, 2f);
        }

        /// <summary>Text with a dark edge all round (eight copies under it), readable on any flag.</summary>
        static void Outlined(Rect r, GUIContent text, GUIStyle style, Color c, float u, float edge)
        {
            GUI.color = Color.white;
            style.normal.textColor = new Color(0.03f, 0.04f, 0.07f, 0.92f * c.a);
            float e = edge * u;
            for (int k = 0; k < 8; k++)
            {
                float a = k * Mathf.PI * 0.25f;
                SailingGame.UI.HudBatch.Label(new Rect(r.x + Mathf.Cos(a) * e, r.y + Mathf.Sin(a) * e, r.width, r.height), text, style);
            }
            style.normal.textColor = c;
            SailingGame.UI.HudBatch.Label(r, text, style);
        }
    }
}
