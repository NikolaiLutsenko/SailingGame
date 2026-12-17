using System.Collections;
using System.IO;
using SailingGame.Wind;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// -captureEnsign (#207): the player's ensign filmed in winds of 2 / 5 / 10 / 16 m/s from four ways round her (dead
    /// astern, the quarter, the beam, forward of the beam), every sail set, so Claude can watch the flag move without
    /// asking for videos: each case is let settle 3 s, then 5 s of frames at 30 fps from a camera fixed to the ship
    /// abaft her starboard quarter, into Screenshots/ensign/&lt;case&gt;/; then the game quits. ffmpeg makes them videos.
    /// -captureEnsignOnly &lt;case name part&gt;: only the cases whose name holds it (e.g. "astern").
    /// -captureEnsignStills: instead of films, stills of her stern with every sail set, the wind from astern, the quarter
    /// and the beam at 6 m/s, from abeam, astern, above and the quarter, into Screenshots/ensign_stills/&lt;ship&gt;/
    /// (where the ensign stands against the spanker). -capturePlayer &lt;part of the title&gt;: which ship.
    /// </summary>
    [DefaultExecutionOrder(10000)]   // after the camera and the pennants: the frame is taken as they left it
    public class EnsignCapture : MonoBehaviour
    {
        const int Fps = 30;
        const float Settle = 3f, Film = 5f;
        static readonly float[] Speeds = { 2f, 5f, 10f, 16f };
        // where the wind blows TO, degrees clockwise from her bow: 0 = from dead astern
        static readonly (string name, float toward)[] Ways = { ("astern", 0f), ("quarter", 35f), ("beam", 90f), ("forward", 135f) };

        Transform ship;
        float bowSign = 1f;
        Renderer flag;
        Camera cam;
        bool filming;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            var args = System.Environment.GetCommandLineArgs();
            if (System.Array.IndexOf(args, "-captureEnsign") < 0 && System.Array.IndexOf(args, "-captureEnsignStills") < 0) return;
            var go = new GameObject("~EnsignCapture") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<EnsignCapture>();
        }

        static string Arg(string name, string fallback)
        {
            var a = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : fallback;
        }

        void Start() => StartCoroutine(Run());

        IEnumerator Run()
        {
            float giveUp = Time.realtimeSinceStartup + 600f;
            // the battle, without a click (as -captureIslands does)
            UI.ShipSelectWindow window = null;
            while (Time.realtimeSinceStartup < giveUp)
            {
                if (!UI.QuickStart.Busy)
                {
                    if (window == null)
                    {
                        window = FindFirstObjectByType<UI.ShipSelectWindow>();
                        string pl = Arg("-capturePlayer", "");
                        if (window != null && pl.Length > 0)
                            for (int i = 0; i < window.ships.Length; i++)
                                if ((window.ships[i].title ?? "").IndexOf(pl, System.StringComparison.OrdinalIgnoreCase) >= 0) window.playerIndex = i;
                    }
                    if (window != null && window.StartNow()) break;
                }
                yield return null;
            }
            SailingGame.Ship.PlayerShipInput player = null;
            while (player == null && Time.realtimeSinceStartup < giveUp) { player = FindFirstObjectByType<SailingGame.Ship.PlayerShipInput>(); yield return null; }
            yield return new WaitForSecondsRealtime(3f);
            if (player == null) { Debug.LogWarning("[EnsignCapture] no player ship"); Application.Quit(); yield break; }
            ship = player.transform;
            var hull = ship.GetComponent<SailingGame.Ship.ShipHull>();
            if (hull != null) bowSign = hull.bowSign >= 0f ? 1f : -1f;
            var pen = ship.GetComponent<SailingGame.Ship.ShipPennants>();
            flagLength = (hull != null && hull.Length > 1f ? hull.Length : 46f) * (pen != null ? pen.ensignLength : 0.23f);
            foreach (var r in ship.GetComponentsInChildren<MeshRenderer>(true))
                if (r.gameObject.name == "Ensign") { flag = r; break; }
            if (flag == null) { Debug.LogWarning("[EnsignCapture] no ensign"); Application.Quit(); yield break; }
            var sails = ship.GetComponent<SailingGame.Ship.ShipSails>();
            if (sails != null) sails.SetNow(SailingGame.Ship.ShipSails.TierCount);
            var wind = WindSystem.Instance;
            if (wind == null) { Debug.LogWarning("[EnsignCapture] no wind"); Application.Quit(); yield break; }
            wind.directionDrift = 0f;   // the case's wind stays where it is put (the gusts are kept: they are part of it)
            var shipCam = FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            if (shipCam != null) shipCam.enabled = false;
            cam = Camera.main;
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-captureEnsignStills") >= 0)
            {
                // every ship in one run: after each, the choice is opened again with the next one as the player's
                for (int si = 0; window != null && si < window.ships.Length; si++)
                {
                    if (si > 0)
                    {
                        window.OpenChoice();
                        window.playerIndex = si;
                        float until = Time.realtimeSinceStartup + 60f;
                        while (!window.StartNow() && Time.realtimeSinceStartup < until) yield return null;
                        yield return new WaitForSecondsRealtime(3f);
                        player = FindFirstObjectByType<SailingGame.Ship.PlayerShipInput>();
                        if (player == null) continue;
                        ship = player.transform;
                        hull = ship.GetComponent<SailingGame.Ship.ShipHull>();
                        bowSign = hull != null && hull.bowSign < 0f ? -1f : 1f;
                        var pen2 = ship.GetComponent<SailingGame.Ship.ShipPennants>();
                        flagLength = (hull != null && hull.Length > 1f ? hull.Length : 46f) * (pen2 != null ? pen2.ensignLength : 0.23f);
                        flag = null;
                        foreach (var r in ship.GetComponentsInChildren<MeshRenderer>(true))
                            if (r.gameObject.name == "Ensign") { flag = r; break; }
                        sails = ship.GetComponent<SailingGame.Ship.ShipSails>();
                        if (sails != null) sails.SetNow(SailingGame.Ship.ShipSails.TierCount);
                        if (shipCam != null) shipCam.enabled = false;
                    }
                    if (flag == null) { Debug.LogWarning($"[EnsignCapture] {ship.name}: no ensign"); continue; }
                    yield return Stills(wind, sails);
                }
                Application.Quit();
                yield break;
            }
            string only = Arg("-captureEnsignOnly", "");
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "ensign"));
            Directory.CreateDirectory(root);
            Time.captureFramerate = Fps;   // game time steps 1/30 s a frame however slow the saving is
            foreach (var w in Ways)
                foreach (float v in Speeds)
                {
                    string name = $"{w.name}_{v:00}ms";
                    if (only.Length > 0 && name.IndexOf(only, System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string dir = Path.Combine(root, name);
                    Directory.CreateDirectory(dir);
                    foreach (var f in Directory.GetFiles(dir, "*.jpg")) File.Delete(f);
                    wind.baseSpeed = v;
                    toward = w.toward;
                    filming = true;
                    for (int i = 0; i < Mathf.RoundToInt(Settle * Fps); i++) yield return null;
                    int lappedFrames = 0, lappedMost = 0;
                    float areaLeast = 9f, offLeast = 180f;
                    for (int i = 0; i < Mathf.RoundToInt(Film * Fps); i++)
                    {
                        yield return new WaitForEndOfFrame();
                        // #209: the shape checked by numbers, every frame
                        if (pen != null && pen.EnsignShape(out int lapped, out float area, out float off))
                        {
                            if (lapped > 0) lappedFrames++;
                            lappedMost = Mathf.Max(lappedMost, lapped);
                            areaLeast = Mathf.Min(areaLeast, area);
                            offLeast = Mathf.Min(offLeast, off);
                        }
                        var tex = ScreenCapture.CaptureScreenshotAsTexture();
                        File.WriteAllBytes(Path.Combine(dir, $"f_{i:000}.jpg"), tex.EncodeToJPG(88));
                        Destroy(tex);
                    }
                    Debug.Log($"[EnsignCapture] {name}: wind {v} m/s toward {w.toward}° off the bow (true {wind.Speed:F1} m/s), {Film * Fps:F0} frames; shape: {lappedFrames} frames with lapped columns (most {lappedMost}), least area {areaLeast * 100f:F0}%, least angle off the hoist {offLeast:F0}°");
                }
            filming = false;
            Time.captureFramerate = 0;
            Debug.Log("[EnsignCapture] done → " + root);
            Application.Quit();
        }

        float toward;
        Vector3 stillEye, stillAt;
        bool still;

        IEnumerator Stills(WindSystem wind, SailingGame.Ship.ShipSails sails)
        {
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "ensign_stills", ship.name));
            Directory.CreateDirectory(dir);
            int gaff = -1;
            if (sails != null)
                for (int i = 0; i < sails.sails.Length; i++) if (sails.sails[i].kind == SailingGame.Ship.ShipSails.SailKind.Gaff) { gaff = i; break; }
            wind.baseSpeed = 6f;
            wind.gustStrength = 0f; wind.puffStrength = 0f;
            foreach (var w in new[] { ("astern", 0f), ("quarter", 35f), ("beam", 90f) })
            {
                toward = w.Item2;
                filming = true; still = false;
                yield return new WaitForSeconds(6f);
                if (gaff >= 0 && sails.GaffCornerNow(gaff, 3, out Vector3 clew) && sails.GaffCornerNow(gaff, 2, out Vector3 peakNow))
                {
                    var g = sails.sails[gaff];
                    Transform sp = g.frame != null ? g.frame : ship;
                    Debug.Log($"[EnsignCapture] {ship.name} {w.Item1}: spanker peak drawn {ship.InverseTransformPoint(sp.TransformPoint(g.p2))}, peak now {ship.InverseTransformPoint(peakNow)}, clew drawn {ship.InverseTransformPoint(sp.TransformPoint(g.p3))}, clew now {ship.InverseTransformPoint(clew)}, flag root {ship.InverseTransformPoint(flag.transform.position)}");
                }
                Vector3 fwd = Vector3.ProjectOnPlane(ship.forward * bowSign, Vector3.up).normalized, right = Vector3.Cross(Vector3.up, fwd);
                Vector3 peak = flag.transform.position, at = peak - Vector3.up * flagLength * 0.5f;
                float s = flagLength;
                var views = new (string, Vector3)[]
                {
                    ("side_starboard", at + right * 3.2f * s + Vector3.up * 0.3f * s),
                    ("side_port", at - right * 3.2f * s + Vector3.up * 0.3f * s),
                    ("astern", at - fwd * 3.2f * s + Vector3.up * 0.4f * s),
                    ("above", at + Vector3.up * 3.5f * s - fwd * 0.5f * s),
                    ("quarter", at - fwd * 2.2f * s + right * 2.2f * s + Vector3.up * 0.6f * s),
                };
                foreach (var v in views)
                {
                    stillEye = v.Item2; stillAt = at; still = true;
                    yield return null; yield return null;
                    yield return new WaitForEndOfFrame();
                    var tex = ScreenCapture.CaptureScreenshotAsTexture();
                    File.WriteAllBytes(Path.Combine(dir, $"{w.Item1}_{v.Item1}.jpg"), tex.EncodeToJPG(90));
                    Destroy(tex);
                }
            }
            filming = false;
            Debug.Log("[EnsignCapture] stills → " + dir);
        }
        float flagLength = 10f;

        void LateUpdate()
        {
            if (!filming || ship == null) return;
            Vector3 fwd = Vector3.ProjectOnPlane(ship.forward * bowSign, Vector3.up).normalized;
            // the wind kept at its angle to her as she sails on (she may turn a little)
            float yaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            WindSystem.Instance.baseDirection = Mathf.Repeat(yaw + toward, 360f);
            // the camera fixed to her, abaft the starboard quarter and a little above, on the peak
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            Vector3 peak = flag.transform.position;
            float size = flagLength;
            Vector3 eye = peak - fwd * (2.4f * size) + right * (1.6f * size) + Vector3.up * (0.25f * size);
            if (still) { eye = stillEye; peak = stillAt; }
            if (still && cam != null) { cam.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(peak - eye, Mathf.Abs(Vector3.Dot((peak - eye).normalized, Vector3.up)) > 0.95f ? fwd : Vector3.up)); return; }
            if (cam != null) cam.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(peak - Vector3.up * 3f + fwd * 4f - eye, Vector3.up));
        }
    }
}
