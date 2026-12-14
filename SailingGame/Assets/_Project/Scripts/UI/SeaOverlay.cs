using SailingGame.AI;
using SailingGame.Ocean;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Debug (#164): the sea window beside F11's weather window — the swell (height, period, direction, spread), the wind
    /// sea's height, the hulls' roll from the waves — and how the player's ship moves over the last 30 s, to compare one
    /// setting with another. A change marks the battle's record as the weather's does (out of the AI's knowledge).
    /// MECHANICS.md M8.11.
    /// </summary>
    public class SeaOverlay : MonoBehaviour
    {
        static Rect window;
        const float W = 460f, Pad = 12f, Lh = 22f, LabelW = 120f, ValueW = 110f;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.9f), Gold = new Color(1f, 0.85f, 0.45f),
                              Dim = new Color(0.55f, 0.6f, 0.66f);
        GUIStyle text, bold, title, button;
        float height = 400f;
        float lastEdit = -10f, lastZones = -10f;
        bool toRecord, zonesPending;

        // The player's motion: samples every 0.1 s over the last 30 s
        const int Samples = 300;
        readonly float[] heave = new float[Samples], pitch = new float[Samples], roll = new float[Samples], speed = new float[Samples], heading = new float[Samples],
            way = new float[Samples], waveYaw = new float[Samples], waterAlong = new float[Samples], waterAcross = new float[Samples], waterUp = new float[Samples];
        int count, at;
        float nextSample;
        Rigidbody player;
        ShipBuoyancy playerFloats;
        ShipHelmControl playerHelm;

        public static bool Blocks(Vector2 guiPoint) => WeatherOverlay.IsOpen && window.Contains(guiPoint);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<SeaOverlay>() != null) return;
            var go = new GameObject("Sea Overlay");
            DontDestroyOnLoad(go);
            go.AddComponent<SeaOverlay>();
        }

        void Update()
        {
            if (SailingGame.Core.Looks.Off) { enabled = false; return; }   // the arena: nothing to show (M20)
            // The map bakes its zones again at most every 0.3 s while a knob is dragged (M8.12)
            if (zonesPending && Time.unscaledTime - lastZones > 0.3f) { zonesPending = false; lastZones = Time.unscaledTime; SeaTune.TouchZones(); }
            if (toRecord && Time.unscaledTime - lastEdit > 0.5f)
            {
                toRecord = false;
                var sw = OceanFFT.Instance != null ? OceanFFT.Instance.CurrentSwell : default;
                Debug.Log(System.FormattableString.Invariant(
                    $"[Sea] overlay: swell ×{SeaTune.SwellHeight:F2} (Hs {sw.height:F2} m), period ×{SeaTune.SwellPeriod:F2} ({sw.period:F1} s), offset {SeaTune.SwellOffset:F0}°, spread ±{SeaTune.SwellSpread:F0}°, wind sea ×{SeaTune.WindSea:F2}, roll from waves {SeaTune.RollFromWaves:F2}, heave mass +{SeaTune.AddedHeave * 100f:F0}%, heave damping {SeaTune.HeaveDamping:F2}, water flow ×{SeaTune.WaterFlow:F2}, wave yaw ×{SeaTune.WaveYaw:F2}, zones: shelter {SeaTune.Shelter:F2}, shoal ×{SeaTune.ShoalGain:F2}, shoal foam {SeaTune.ShoalFoam:F2}"));
                BattleRecorder.Instance?.WeatherEdited();
            }
            Sample();
        }

        void Sample()
        {
            if (Time.time < nextSample) return;
            nextSample = Time.time + 0.1f;
            if (player == null || !player.gameObject.activeInHierarchy)
            {
                player = null;
                foreach (var p in FindObjectsByType<PlayerShipInput>(FindObjectsSortMode.None))
                    if (p.isActiveAndEnabled) { player = p.GetComponent<Rigidbody>(); playerFloats = p.GetComponent<ShipBuoyancy>(); playerHelm = p.GetComponent<ShipHelmControl>(); break; }
                count = 0;
                if (player == null) return;
            }
            var t = player.transform;
            Vector3 f = t.forward, r = t.right;
            heave[at] = player.worldCenterOfMass.y;
            pitch[at] = Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
            roll[at] = Mathf.Asin(Mathf.Clamp(r.y, -1f, 1f)) * Mathf.Rad2Deg;
            Vector3 flat = new Vector3(f.x, 0f, f.z);
            speed[at] = flat.sqrMagnitude > 1e-4f ? Vector3.Dot(player.linearVelocity, flat.normalized) : 0f;
            heading[at] = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            // #164: the water's own velocity under her middle (the long waves), along and across her
            Vector3 w = OceanFFT.Instance != null ? OceanFFT.Instance.GetWaterVelocity(player.worldCenterOfMass) : Vector3.zero;
            Vector3 fl = flat.sqrMagnitude > 1e-4f ? flat.normalized : Vector3.forward;
            waterAlong[at] = Vector3.Dot(w, fl);
            waterAcross[at] = Vector3.Dot(w, new Vector3(fl.z, 0f, -fl.x));
            waterUp[at] = w.y;
            // Her way through the water (M8.13): her speed less the flow her hull feels
            Vector3 flow = playerFloats != null ? playerFloats.WaterFlow : Vector3.zero;
            way[at] = Vector3.Dot(player.linearVelocity - flow, fl);
            waveYaw[at] = playerHelm != null ? playerHelm.WaveYawDegrees : 0f;   // M8.14
            at = (at + 1) % Samples;
            count = Mathf.Min(count + 1, Samples);
        }

        /// <summary>Standard deviation of the last samples; for a heading, about the first (unwrapped).</summary>
        float Sigma(float[] v, bool angle = false)
        {
            if (count < 2) return 0f;
            int first = (at - count + Samples) % Samples;
            double sum = 0, sum2 = 0;
            for (int i = 0; i < count; i++)
            {
                float x = v[(first + i) % Samples];
                if (angle) x = Mathf.DeltaAngle(v[first], x);
                sum += x; sum2 += x * x;
            }
            double mean = sum / count;
            return (float)System.Math.Sqrt(System.Math.Max(0.0, sum2 / count - mean * mean));
        }

        float Peak(float[] a, float[] b)
        {
            float m = 0f;
            int first = (at - count + Samples) % Samples;
            for (int i = 0; i < count; i++) { int k = (first + i) % Samples; m = Mathf.Max(m, Mathf.Sqrt(a[k] * a[k] + b[k] * b[k])); }
            return m;
        }

        /// <summary>#164: the water's velocity under her — σ along / across / up, the peak flow, and what the swell alone
        /// would give (σ = ω·Hs/4 for a narrow band).</summary>
        public string WaterLine()
        {
            var sw = OceanFFT.Instance != null ? OceanFFT.Instance.CurrentSwell : default;
            float swellSigma = sw.period > 0f ? 2f * Mathf.PI / sw.period * sw.height / 4f : 0f;
            return System.FormattableString.Invariant(
                $"water σ along {Sigma(waterAlong):F2} · across {Sigma(waterAcross):F2} · up {Sigma(waterUp):F2} m/s\nwater peak flow {Peak(waterAlong, waterAcross):F2} m/s · swell alone σ ≈ {swellSigma:F2}\nwave yaw σ {Sigma(waveYaw):F2}°, peak {Peak(waveYaw, waveYaw) / 1.4142f:F2}°");
        }

        public string MotionLine() => System.FormattableString.Invariant(
            $"heave σ {Sigma(heave):F2} m · pitch σ {Sigma(pitch):F2}° · roll σ {Sigma(roll):F2}° · speed σ {Sigma(speed):F2} (through water {Sigma(way):F2}) m/s · heading σ {Sigma(heading, true):F2}°  ({count / 10f:F0} s)");

        void OnGUI()
        {
            if (!WeatherOverlay.IsOpen) return;
            float k = Mathf.Clamp(Screen.height / 1080f, 0.6f, 1.5f);
            if (text == null)
            {
                text = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                title = new GUIStyle(bold) { fontSize = 16 };
                button = new GUIStyle(GUI.skin.button) { fontSize = 13, padding = new RectOffset(8, 8, 2, 2) };
            }
            var weather = WeatherOverlay.Window;
            float x0 = weather.width > 0f ? weather.xMax + 12f : 16f, y0 = weather.width > 0f ? weather.y : 130f;
            if (x0 + W * k > Screen.width) x0 = Mathf.Max(0f, Screen.width - W * k - 8f);
            window = new Rect(x0, y0, W * k, height * k);
            var keep = GUI.color;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3(x0, y0, 0f), Quaternion.identity, new Vector3(k, k, 1f));
            GUI.color = Back;
            GUI.DrawTexture(new Rect(0f, 0f, W, height), HudIcons.White);
            GUI.color = Color.white;
            height = Draw(Pad, Pad, W - 2f * Pad) + Pad;
            GUI.matrix = oldMatrix;
            GUI.color = keep;
        }

        float Draw(float x, float y, float width)
        {
            Label(new Rect(x, y, width, Lh * 1.2f), "SEA  ·  #164", title, Color.white);
            y += Lh * 1.4f;
            var ocean = OceanFFT.Instance;
            if (ocean == null) { Label(new Rect(x, y, width, Lh), "No ocean", text, Dim); return y + Lh; }
            var sw = ocean.CurrentSwell;
            Label(new Rect(x, y, width, Lh), System.FormattableString.Invariant(
                $"swell Hs {sw.height:F2} m · {(sw.k > 0f ? 2f * Mathf.PI / sw.k : 0f):F0} m long · wind {ocean.windSpeed:F1} m/s"), text, Gold);
            y += Lh + 2f;

            bool moved = false;
            Section(x, ref y, width, "SWELL");
            moved |= Tuned(x, ref y, width, "Height ×", ref SeaTune.SwellHeight, 0f, 3f, v => $"×{v:F2}");
            moved |= Tuned(x, ref y, width, "Period ×", ref SeaTune.SwellPeriod, 0.6f, 1.4f, v => $"×{v:F2} ({ocean.CurrentSwell.period:F1} s)");
            moved |= Tuned(x, ref y, width, "Off the wind", ref SeaTune.SwellOffset, -180f, 180f, v => $"{v:F0}°");
            moved |= Tuned(x, ref y, width, "Spread ±", ref SeaTune.SwellSpread, 3f, 45f, v => $"{v:F0}°");
            Section(x, ref y, width, "WIND SEA");
            moved |= Tuned(x, ref y, width, "Height ×", ref SeaTune.WindSea, 0f, 1.5f, v => $"×{v:F2}");
            if (moved) { SeaTune.Touch(); Edited(); }

            Section(x, ref y, width, "BY THE MAP (islands)");
            bool zones = false;
            zones |= Tuned(x, ref y, width, "Closed water ×", ref SeaTune.Shelter, 0f, 1f, v => $"×{v:F2}");
            zones |= Tuned(x, ref y, width, "Shoaling ×", ref SeaTune.ShoalGain, 1f, 2f, v => $"×{v:F2}");
            zones |= Tuned(x, ref y, width, "Shoaling foam", ref SeaTune.ShoalFoam, 0f, 2f, v => $"{v:F2}");
            if (zones) { zonesPending = true; Edited(); }

            Section(x, ref y, width, "HULLS (all ships)");
            if (Tuned(x, ref y, width, "Roll from waves", ref SeaTune.RollFromWaves, 0f, 1f, v => $"{v:F2}")) Edited();
            if (Tuned(x, ref y, width, "Heave mass +", ref SeaTune.AddedHeave, 0f, 1f, v => $"+{v * 100f:F0}%")) Edited();
            if (Tuned(x, ref y, width, "Heave damping", ref SeaTune.HeaveDamping, 0.1f, 1f, v => $"{v:F2}")) Edited();
            if (Tuned(x, ref y, width, "Water flow ×", ref SeaTune.WaterFlow, 0f, 1.5f, v => $"×{v:F2}")) Edited();
            if (Tuned(x, ref y, width, "Wave yaw ×", ref SeaTune.WaveYaw, 0f, 2f, v => $"×{v:F2}")) Edited();

            Section(x, ref y, width, "YOUR SHIP, LAST 30 s");
            Label(new Rect(x, y, width, Lh), player != null ? MotionLine() : "no player ship", text, Color.white);
            y += Lh;
            if (player != null)
            {
                string[] water = WaterLine().Split('\n');
                foreach (var line in water) { Label(new Rect(x, y, width, Lh), line, text, Color.white); y += Lh; }
            }
            y += 4f;
            float bw = (width - 4f) / 2f;
            if (GUI.Button(new Rect(x, y, bw, Lh), "Log motion", button))
                Debug.Log("[Sea] motion: " + MotionLine() + " · " + WaterLine().Replace('\n', ' ') + System.FormattableString.Invariant(
                    $" — swell Hs {sw.height:F2} m, {sw.period:F1} s, wind sea ×{SeaTune.WindSea:F2}, wind {ocean.windSpeed:F1} m/s"));
            GUI.color = SeaTune.IsDefault ? Dim : Color.white;
            if (GUI.Button(new Rect(x + bw + 4f, y, bw, Lh), "Defaults", button))
            {
                SeaTune.Reset();
                Edited();
            }
            GUI.color = Color.white;
            return y + Lh + 2f;
        }

        void Edited() { lastEdit = Time.unscaledTime; toRecord = true; }

        void Section(float x, ref float y, float width, string name)
        {
            y += 4f;
            Label(new Rect(x, y, width, Lh), name, bold, Gold);
            y += Lh;
        }

        bool Tuned(float x, ref float y, float width, string name, ref float v, float lo, float hi, System.Func<float, string> shown)
        {
            Label(new Rect(x, y, LabelW, Lh), name, text, Dim);
            Label(new Rect(x + width - ValueW, y, ValueW, Lh), shown(v), text, Color.white);
            GUI.color = Color.white;
            float n = GUI.HorizontalSlider(new Rect(x + LabelW, y + Lh * 0.3f, width - LabelW - ValueW - 8f, Lh), v, lo, hi);
            y += Lh + 2f;
            if (Mathf.Abs(n - v) < 1e-5f) return false;
            v = n;
            return true;
        }

        static void Label(Rect r, string s, GUIStyle style, Color c)
        {
            GUI.color = c;
            GUI.Label(r, s, style);
        }
    }
}
