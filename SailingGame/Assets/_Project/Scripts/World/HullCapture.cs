using System.Collections;
using System.IO;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// -captureIslands -captureHull (#187, M3.8): the hull in parts checked by eye — the player's ship with her armour
    /// shot away unevenly (port 35% left, starboard whole, bow gone, stern 60%, structure 70%), the game's own view with the
    /// status panel shot to Screenshots/hull; with -captureShip her close views follow (each part as battered as it is),
    /// otherwise the game quits (IslandViewCapture).
    /// </summary>
    public static class HullCapture
    {
        public static IEnumerator Run()
        {
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "hull"));
            Directory.CreateDirectory(dir);
            var player = Object.FindFirstObjectByType<PlayerShipInput>();
            var d = player != null ? player.GetComponent<ShipDamage>() : null;
            if (d == null) { Debug.Log("[HullCapture] no player ship"); yield break; }
            yield return Shot(dir, "1_whole");
            d.SetHullForScenario(0.35f, 1f, 0f, 0.6f, 0.7f);
            yield return Wait(0.1f);
            yield return Shot(dir, "2_hit_flash");
            yield return Wait(1.5f);
            yield return Shot(dir, "3_worn");
            d.SetHullForScenario(0f, 0.15f, 0f, 0f, 0.2f);
            yield return Wait(1.5f);
            yield return Shot(dir, "4_nearly_gone");
            d.SetHullForScenario(0.35f, 1f, 0f, 0.6f, 0.7f);
            yield return Wait(0.5f);
            Debug.Log("[HullCapture] shots → " + dir);
        }

        static IEnumerator Wait(float s)
        {
            float until = Time.realtimeSinceStartup + s;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        static IEnumerator Shot(string dir, string name)
        {
            yield return new WaitForEndOfFrame();
            var shot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), shot.EncodeToPNG());
            Object.Destroy(shot);
        }
    }
}
