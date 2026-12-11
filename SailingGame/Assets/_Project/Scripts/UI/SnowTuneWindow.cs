using System.IO;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// TEMPORARY (issue #7, remove before closing it): the snow's knobs, a window beside F11's while it snows. What is set
    /// is kept in snow_tune.json (Application.persistentDataPath) and read at the next launch.
    /// </summary>
    public class SnowTuneWindow : MonoBehaviour
    {
        static Rect window;
        const float W = 520f, Pad = 12f, Lh = 22f, LabelW = 170f, ValueW = 70f;
        float height = 760f, savedAt;
        bool dirty;
        GUIStyle text, bold, button;

        static string FilePath => Path.Combine(Application.persistentDataPath, "snow_tune.json");
        static bool Shown => WeatherOverlay.IsOpen && RainEffect.Instance != null && RainEffect.Instance.Snows;
        public static bool Blocks(Vector2 gui) => Shown && window.Contains(gui);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<SnowTuneWindow>() != null) return;
            var go = new GameObject("Snow Tune");
            DontDestroyOnLoad(go);
            go.AddComponent<SnowTuneWindow>();
        }

        void Start()
        {
            if (RainEffect.Instance == null || !File.Exists(FilePath)) return;
            try { JsonUtility.FromJsonOverwrite(File.ReadAllText(FilePath), RainEffect.Instance.snow); }
            catch (System.Exception e) { Debug.LogWarning($"[Snow] {FilePath}: {e.Message}"); }
        }

        void Update()
        {
            if (!dirty || Time.unscaledTime - savedAt < 1f) return;
            Save();
        }

        void OnApplicationQuit() { if (dirty) Save(); }

        void Save()
        {
            dirty = false;
            savedAt = Time.unscaledTime;
            if (RainEffect.Instance == null) return;
            try { File.WriteAllText(FilePath, JsonUtility.ToJson(RainEffect.Instance.snow, true)); }
            catch (System.Exception e) { Debug.LogWarning($"[Snow] {FilePath}: {e.Message}"); }
        }

        void OnGUI()
        {
            if (!Shown) return;
            if (text == null)
            {
                text = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                bold = new GUIStyle(text) { fontStyle = FontStyle.Bold };
                button = new GUIStyle(GUI.skin.button) { fontSize = 13 };
            }
            var f11 = WeatherOverlay.Window;
            float k = Mathf.Clamp(Screen.height / 1080f, 0.6f, 1.5f);
            k = Mathf.Min(k, (Screen.height - 20f) / height, (Screen.width - f11.xMax - 20f) / W);
            k = Mathf.Max(k, 0.4f);
            window = new Rect(f11.xMax + 10f, 10f, W * k, height * k);
            var keep = GUI.color;
            var old = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3(window.x, window.y, 0f), Quaternion.identity, new Vector3(k, k, 1f));
            GUI.color = new Color(0.06f, 0.07f, 0.09f, 0.9f);
            GUI.DrawTexture(new Rect(0f, 0f, W, height), HudIcons.White);
            GUI.color = Color.white;
            height = Draw(RainEffect.Instance);
            GUI.matrix = old;
            GUI.color = keep;
        }

        float y;

        float Draw(RainEffect rain)
        {
            y = Pad;
            var s = rain.snow;
            Head("СПОКІЙНИЙ СНІГ");
            Knob("Кількість", ref s.calmCount, 0f, 10f, "×{0:F2}");
            Knob("Падіння (вертикаль)", ref s.calmFall, 0f, 10f, "×{0:F2}");
            Knob("Знос вітром (горизонт.)", ref s.calmBlow, 0f, 10f, "×{0:F2}");
            Knob("Погойдування", ref s.calmSwirl, 0f, 8f, "×{0:F2}");
            Knob("Їде за камерою", ref s.calmCarried, 0f, 1f, "{0:P0}");
            Head("БУРАН");
            Knob("Кількість", ref s.stormCount, 0f, 10f, "×{0:F2}");
            Knob("Падіння (вертикаль)", ref s.stormFall, 0f, 8f, "×{0:F2}");
            Knob("Знос вітром (горизонт.)", ref s.stormBlow, 0f, 5f, "×{0:F2}");
            Knob("Завихрення", ref s.stormSwirl, 0f, 6f, "×{0:F2}");
            Knob("Завихрення: вертикаль", ref s.stormSwirlUp, 0f, 2f, "{0:F2}");
            Knob("Змаз руху", ref s.stormSmear, 0f, 1f, "{0:P0}");
            Knob("Пориви вітру", ref s.stormGust, 0f, 0.9f, "±{0:P0}");
            Knob("Їде за камерою", ref s.stormCarried, 0f, 1f, "{0:P0}");
            Knob("Пасма (пориви снігу)", ref s.gusts, 0f, 4f, "×{0:F2}");
            Knob("Пасма: швидкість", ref s.gustSpeed, 0f, 4f, "×{0:F2}");
            Head("СНІЖИНКИ (обидва)");
            Knob("Розмір", ref s.size, 0.1f, 6f, "×{0:F2}");
            Knob("Розмір зблизька", ref s.nearSize, 0.1f, 6f, "×{0:F2}");
            Knob("Не ближче", ref s.nearest, 0.1f, 5f, "{0:F2} м");
            Knob("Розкид (менше — густіше)", ref s.spread, 0.3f, 3f, "×{0:F2}");
            Knob("Обертання", ref s.spin, 0f, 6f, "×{0:F2}");
            Knob("Непрозорість", ref s.opacity, 0f, 3f, "×{0:F2}");
            Knob("Яскравість", ref s.bright, 0f, 3f, "×{0:F2}");
            Head("ПОВІТРЯ");
            Knob("Видно: легкий сніг", ref s.seeSnow, 0.3f, 20f, "{0:F1} км");
            Knob("Видно: буран", ref s.seeBlizzard, 0.2f, 8f, "{0:F2} км");
            Knob("Частка мапи: легкий сніг", ref s.snowShare, 0f, 1f, "{0:P0}");
            Knob("Частка бурану в бурані", ref s.blizzardShare, 0f, 1f, "{0:P0}");
            Knob("Розмір регіонів", ref s.region, 200f, 3000f, "{0:F0} м");
            Knob("Нахил завіси", ref s.slant, 0f, 75f, "{0:F0}°");
            y += 4f;
            if (GUI.Button(new Rect(Pad, y, 150f, Lh + 2f), "Скинути все", button)) { rain.snow = new SnowLook(); dirty = true; }
            return y + Lh + 2f + Pad;
        }

        void Head(string s)
        {
            y += 3f;
            GUI.color = new Color(1f, 0.85f, 0.45f);
            GUI.Label(new Rect(Pad, y, W, Lh), s, bold);
            GUI.color = Color.white;
            y += Lh;
        }

        void Knob(string name, ref float v, float lo, float hi, string shown)
        {
            GUI.Label(new Rect(Pad, y, LabelW, Lh), name, text);
            GUI.Label(new Rect(W - Pad - ValueW, y, ValueW, Lh), string.Format(System.Globalization.CultureInfo.InvariantCulture, shown, v), text);
            float n = GUI.HorizontalSlider(new Rect(Pad + LabelW, y + Lh * 0.3f, W - 2f * Pad - LabelW - ValueW - 8f, Lh), v, lo, hi);
            if (Mathf.Abs(n - v) > 1e-5f) { v = n; dirty = true; }
            y += Lh + 1f;
        }
    }
}
