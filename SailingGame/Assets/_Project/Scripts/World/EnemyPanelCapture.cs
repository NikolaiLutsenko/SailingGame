using System.Collections;
using System.IO;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// -captureIslands -captureEnemyPanel (#193): the panel under the picked enemy checked by eye — the nearest enemy
    /// put in the camera's view 150 m and 400 m off and picked, the game's own view shot to Screenshots/enemypanel; at
    /// 150 m also with the panel's size setting at 60% and 160%. The setting is put back as it was.
    /// </summary>
    public static class EnemyPanelCapture
    {
        const string Key = "Settings.EnemyPanelScale";

        public static IEnumerator Run()
        {
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "enemypanel"));
            Directory.CreateDirectory(dir);
            var player = Object.FindFirstObjectByType<PlayerShipInput>();
            var selector = player != null ? player.GetComponent<TargetSelector>() : null;
            var own = player != null ? player.GetComponent<ShipTeam>() : null;
            if (selector == null || own == null) { Debug.Log("[EnemyPanelCapture] no player ship"); yield break; }
            ShipTeam enemy = null;
            float best = float.MaxValue;
            foreach (var t in Object.FindObjectsByType<ShipTeam>(FindObjectsSortMode.None))
            {
                if (t == own || !t.isActiveAndEnabled || t.team == own.team) continue;
                float d = (t.transform.position - own.transform.position).sqrMagnitude;
                if (d < best) { best = d; enemy = t; }
            }
            if (enemy == null) { Debug.Log("[EnemyPanelCapture] no enemy"); yield break; }

            bool had = PlayerPrefs.HasKey(Key);
            float was = PlayerPrefs.GetFloat(Key, 1f);
            string size = $"{Screen.width}x{Screen.height}";
            foreach (var (metres, scale) in new[] { (150f, 1f), (400f, 1f), (150f, 0.6f), (150f, 1.6f) })
            {
                GameSettings.EnemyPanelScale = scale;
                // She is held there for the shot: both ships sail on meanwhile
                float until = Time.realtimeSinceStartup + 3f;
                while (Time.realtimeSinceStartup < until)
                {
                    // where the camera looks, left of the player's ship in the frame
                    var cam = Camera.main.transform;
                    Vector3 fwd = cam.forward, left = -cam.right;
                    fwd.y = 0f;
                    left.y = 0f;
                    Vector3 at = cam.position + fwd.normalized * metres + left.normalized * metres * 0.3f;
                    at.y = enemy.transform.position.y;
                    if (enemy.TryGetComponent(out Rigidbody body)) { body.position = at; body.linearVelocity = Vector3.zero; }
                    enemy.transform.position = at;
                    selector.Set(enemy);
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                var shot = ScreenCapture.CaptureScreenshotAsTexture();
                File.WriteAllBytes(Path.Combine(dir, $"{metres:F0}m_{scale * 100f:F0}pct_{size}.png"), shot.EncodeToPNG());
                Object.Destroy(shot);
            }
            if (had) GameSettings.EnemyPanelScale = was;
            else PlayerPrefs.DeleteKey(Key);
            Debug.Log("[EnemyPanelCapture] shots → " + dir);
        }
    }
}
