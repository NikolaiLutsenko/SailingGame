using System.Collections;
using System.Collections.Generic;
using System.IO;
using SailingGame.Ship;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// The main menu's ship pictures (MECHANICS.md M11.8), made by the game itself: run with -captureShipIcons it starts
    /// a battle, then takes every ship of the game in turn — upright, under full sail, alone — and photographs her from
    /// the sunlit side into a square picture with nothing behind her and nothing under the waterline:
    /// Assets/_Project/Art/ShipIcons/Resources/ShipIcons/&lt;ShipHull.shipClass&gt;.png (the project the build belongs to),
    /// then quits. The next build carries them. Run it again after a ship's model, sails or paint change, and for a
    /// new ship.
    /// </summary>
    public class ShipIconCapture : MonoBehaviour
    {
        const int Shot = 1024, Size = 256;   // rendered at 1024, kept at 256 (16 samples a pixel)
        const int IconLayer = 31;
        const float Margin = 1.06f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureShipIcons") < 0) return;
            var go = new GameObject("~ShipIconCapture") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<ShipIconCapture>();
        }

        IEnumerator Start()
        {
            while (WorldSceneLoader.Pending) yield return null;
            float give = Time.realtimeSinceStartup + 180f;
            UI.ShipSelectWindow window = null;
            while (Time.realtimeSinceStartup < give)
            {
                if (window == null) window = FindFirstObjectByType<UI.ShipSelectWindow>();
                if (window != null && window.StartNow()) break;
                yield return null;
            }
            if (window == null) { Debug.LogError("[ShipIcons] no ship choice window: nothing made"); Application.Quit(); yield break; }
            while (AI.BattleManager.Loading) yield return null;

            // a clear day with a light wind: the same light on every ship
            var w = WeatherSystem.Instance;
            if (w != null && w.database != null && w.Selection.state != null)
            {
                var sel = w.Selection;
                sel.time = UI.QuickStart.Named(w.database.times, "Day") ?? sel.time;
                sel.state = UI.QuickStart.Named(w.database.states, "Light") ?? sel.state;
                sel.cloudiness = UI.QuickStart.Named(w.database.cloudiness, "Few") ?? sel.cloudiness;
                w.Apply(sel, 12345);
                w.TuneClouds(w.Snapshot.clouds);
            }
            yield return Wait(3f);

            string dir = Path.GetFullPath(Application.isEditor
                ? Path.Combine(Application.dataPath, "_Project", "Art", "ShipIcons", "Resources", "ShipIcons")
                : Path.Combine(Application.dataPath, "..", "..", "..", "Assets", "_Project", "Art", "ShipIcons", "Resources", "ShipIcons"));
            Directory.CreateDirectory(dir);

            // the others out of the picture: the bots, the ally, the dummy
            foreach (var e in window.ships)
            {
                if (e == null) continue;
                if (e.enemy1 != null) e.enemy1.gameObject.SetActive(false);
                if (e.enemy2 != null) e.enemy2.gameObject.SetActive(false);
                if (e.ally != null) e.ally.gameObject.SetActive(false);
            }
            Vector3 spot = Vector3.zero;
            foreach (var e in window.ships)
                if (e != null && e.player != null && e.player.gameObject.activeInHierarchy) spot = e.player.transform.position;

            int made = 0;
            foreach (var e in window.ships)
            {
                if (e == null || e.player == null) continue;
                foreach (var o in window.ships) if (o != null && o.player != null) o.player.gameObject.SetActive(o == e);
                yield return null;   // she wakes
                var ship = e.player.gameObject;
                var hull = ship.GetComponent<ShipHull>();
                if (hull == null || string.IsNullOrEmpty(hull.shipClass))
                {
                    Debug.LogWarning($"[ShipIcons] {e.title}: no ShipHull.shipClass, no picture");
                    continue;
                }
                // the camera looks the way the sunlight goes, so her side towards it is lit; her bow to the right
                Vector3 look = SunFlat();
                Vector3 right = Vector3.Cross(Vector3.up, look);
                var pose = Quaternion.LookRotation(right * hull.bowSign, Vector3.up);
                Vector3 at = new Vector3(spot.x, -hull.waterlineY, spot.z);
                var body = ship.GetComponent<Rigidbody>();
                if (body != null) body.isKinematic = true;   // upright and still: no waves, no heel in the picture
                var sails = ship.GetComponent<ShipSails>();
                if (sails != null) sails.SetTier(ShipSails.TierCount);
                float until = Time.realtimeSinceStartup + 25f;
                while (sails != null && sails.Deployed < 0.97f && Time.realtimeSinceStartup < until)
                {
                    ship.transform.SetPositionAndRotation(at, pose);
                    yield return null;
                }
                float settle = Time.realtimeSinceStartup + 2f;
                while (Time.realtimeSinceStartup < settle)
                {
                    ship.transform.SetPositionAndRotation(at, pose);
                    yield return null;
                }
                ship.transform.SetPositionAndRotation(at, pose);
                yield return new WaitForEndOfFrame();
                var png = Photograph(ship, look, right);
                if (png != null)
                {
                    string file = Path.Combine(dir, hull.shipClass + ".png");
                    File.WriteAllBytes(file, png);
                    Debug.Log($"[ShipIcons] {e.title} → {file} (sails {(sails != null ? sails.Deployed : 0f):F2})");
                    made++;
                }
            }
            Debug.Log($"[ShipIcons] {made} pictures in {dir}");
            Application.Quit();
        }

        static IEnumerator Wait(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        /// <summary>The way the sunlight goes, flat (north if there is no sun or it stands overhead).</summary>
        static Vector3 SunFlat()
        {
            Light sun = RenderSettings.sun;
            if (sun == null)
                foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional && l.enabled && (sun == null || l.intensity > sun.intensity)) sun = l;
            Vector3 d = sun != null ? sun.transform.forward : Vector3.forward;
            d.y = 0f;
            return d.sqrMagnitude > 0.01f ? d.normalized : Vector3.forward;
        }

        /// <summary>
        /// Her alone, twice: on black and on white. What differs between the two is the background showing through, so
        /// the picture's transparency does not depend on what her shaders write to alpha.
        /// </summary>
        static byte[] Photograph(GameObject ship, Vector3 look, Vector3 right)
        {
            // her box along the camera's axes, from what is drawn
            float lo = float.MaxValue, hi = float.MinValue, top = float.MinValue, near = float.MaxValue, far = float.MinValue;
            Vector3 origin = ship.transform.position;
            foreach (var r in ship.GetComponentsInChildren<Renderer>())
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer || !r.enabled) continue;
                var b = r.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)) - origin;
                    float x = Vector3.Dot(c, right), z = Vector3.Dot(c, look);
                    lo = Mathf.Min(lo, x); hi = Mathf.Max(hi, x);
                    near = Mathf.Min(near, z); far = Mathf.Max(far, z);
                    top = Mathf.Max(top, b.center.y + b.extents.y);
                }
            }
            if (lo > hi) return null;
            float side = Mathf.Max(hi - lo, top) * Margin;
            Vector3 centre = origin + right * ((lo + hi) * 0.5f);
            centre.y = top * 0.5f;   // the sea's level is 0: from the waterline to her trucks

            var layers = new List<(GameObject go, int layer)>();
            foreach (var t in ship.GetComponentsInChildren<Transform>(true))
            {
                layers.Add((t.gameObject, t.gameObject.layer));
                t.gameObject.layer = IconLayer;
            }
            var go = new GameObject("~ShipIconCam") { hideFlags = HideFlags.HideAndDontSave };
            var cam = go.AddComponent<Camera>();
            var data = go.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = true;
            cam.enabled = false;
            cam.orthographic = true;
            cam.orthographicSize = side * 0.5f;
            cam.aspect = 1f;
            cam.cullingMask = 1 << IconLayer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.nearClipPlane = 1f;
            cam.farClipPlane = far - near + 60f;
            go.transform.SetPositionAndRotation(centre + look * (near - 30f), Quaternion.LookRotation(look, Vector3.up));
            var rt = new RenderTexture(Shot, Shot, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            cam.targetTexture = rt;
            var onBlack = Render(cam, rt, Color.black);
            var onWhite = Render(cam, rt, Color.white);
            cam.targetTexture = null;
            Destroy(go);
            rt.Release();
            Destroy(rt);
            foreach (var (g, layer) in layers) if (g != null) g.layer = layer;

            // 4 × 4 samples a pixel; nothing below the waterline
            int k = Shot / Size;
            float seaRow = (0f - (centre.y - side * 0.5f)) / side * Shot;   // the row of the sea's level (rows go up)
            var px = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float r = 0f, g = 0f, b = 0f, a = 0f;
                    for (int dy = 0; dy < k; dy++)
                    {
                        int sy = y * k + dy;
                        if (sy < seaRow) continue;
                        for (int dx = 0; dx < k; dx++)
                        {
                            int i = sy * Shot + x * k + dx;
                            Color32 kb = onBlack[i], kw = onWhite[i];
                            // on black she is colour × alpha; on white the background adds (1 - alpha)
                            float alpha = 1f - Mathf.Max(kw.r - kb.r, Mathf.Max(kw.g - kb.g, kw.b - kb.b)) / 255f;
                            alpha = Mathf.Clamp01(alpha);
                            r += kb.r; g += kb.g; b += kb.b; a += alpha;
                        }
                    }
                    float n = k * k;
                    float cover = a / n;
                    px[y * Size + x] = cover > 0.002f
                        ? new Color32((byte)Mathf.Clamp(r / a, 0f, 255f), (byte)Mathf.Clamp(g / a, 0f, 255f), (byte)Mathf.Clamp(b / a, 0f, 255f), (byte)Mathf.RoundToInt(cover * 255f))
                        : new Color32(0, 0, 0, 0);
                }
            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            tex.SetPixels32(px);
            tex.Apply();
            var png = tex.EncodeToPNG();
            Destroy(tex);
            return png;
        }

        static Color32[] Render(Camera cam, RenderTexture rt, Color back)
        {
            cam.backgroundColor = back;
            cam.Render();
            var keep = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(Shot, Shot, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, Shot, Shot), 0, 0);
            tex.Apply();
            RenderTexture.active = keep;
            var px = tex.GetPixels32();
            Destroy(tex);
            return px;
        }
    }
}
