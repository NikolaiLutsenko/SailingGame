using System.IO;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Renders every ship of the game scene from a few fixed angles into PNGs (E:/SailingGame/Screenshots/auto),
    /// to check how the ship looks without starting the game. Edit mode: the sea may be flat, effects do not run.
    /// Batch: Unity -batchmode -projectPath … -executeMethod SailingGame.EditorTools.ShipViewCapture.BuildAndCapture -quit
    /// </summary>
    public static class ShipViewCapture
    {
        const int Width = 1600, Height = 900;

        public static void BuildAndCapture()
        {
            GraphicsTestSceneBuilder.Create(false);
            Capture();
        }

        /// <summary>The same, with the ship's original (imported) materials: for before / after pictures.</summary>
        public static void BuildAndCaptureOriginal()
        {
            ShipSurfaceBuilder.Enabled = false;
            try { GraphicsTestSceneBuilder.Create(false); Capture("original"); }
            finally { ShipSurfaceBuilder.Enabled = true; }
        }

        [MenuItem("SailingGame/Capture Ship Views")]
        public static void CaptureMenu() => Capture();

        /// <summary>Every ship of the game scene in turn (each switched on alone), into Screenshots/auto/[tag/]ship name.</summary>
        public static void Capture(string tag = "")
        {
            var window = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include);
            if (window == null)
            {
                EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
                window = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include);
            }
            if (window == null || window.ships.Length == 0) { Debug.LogError("[Capture] no ships in the game scene"); return; }
            var was = new bool[window.ships.Length];
            for (int i = 0; i < was.Length; i++) was[i] = window.ships[i].player != null && window.ships[i].player.gameObject.activeSelf;
            try
            {
                foreach (var e in window.ships)
                {
                    if (e.player == null) continue;
                    foreach (var o in window.ships) if (o.player != null) o.player.gameObject.SetActive(o == e);
                    string sub = e.player.name;
                    CaptureShip(e.player.gameObject, string.IsNullOrEmpty(tag) ? sub : Path.Combine(tag, sub));
                }
            }
            finally
            {
                for (int i = 0; i < was.Length; i++) if (window.ships[i].player != null) window.ships[i].player.gameObject.SetActive(was[i]);
            }
        }

        /// <summary>
        /// Batch: the simplified copies against the full model, before and after they are made again (ShipLodRemesh): one PNG a
        /// ship in Screenshots/auto/lods, from the top LOD0, LOD1 before, LOD1 after, LOD2 before, LOD2 after. Saves the scene.
        /// </summary>
        public static void LodsBeforeAfter()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            var ships = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include).ships;
            var shots = new System.Collections.Generic.Dictionary<string, Color32[][]>();
            void Shoot(int lod, int row)
            {
                foreach (var e in ships)
                {
                    if (e.player == null) continue;
                    var active = System.Array.ConvertAll(ships, o => o.player != null && o.player.gameObject.activeSelf);
                    foreach (var o in ships) if (o.player != null) o.player.gameObject.SetActive(o == e);
                    var group = e.player.GetComponentInChildren<LODGroup>(true);
                    if (group != null)
                    {
                        if (!shots.TryGetValue(e.player.name, out var rows)) shots[e.player.name] = rows = new Color32[5][];
                        group.ForceLOD(lod);
                        rows[row] = Side(e.player.GetComponent<ShipHull>());
                        group.ForceLOD(-1);
                    }
                    for (int i = 0; i < ships.Length; i++) if (ships[i].player != null) ships[i].player.gameObject.SetActive(active[i]);
                }
            }
            Shoot(0, 0); Shoot(1, 1); Shoot(2, 3);
            ShipLodRemesh.Menu();
            Shoot(1, 2); Shoot(2, 4);
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "lods"));
            Directory.CreateDirectory(dir);
            foreach (var kv in shots)
            {
                var sheet = new Texture2D(SideW, SideH * 5, TextureFormat.RGB24, false);
                for (int r = 0; r < 5; r++) sheet.SetPixels32(0, SideH * (4 - r), SideW, SideH, kv.Value[r]);
                File.WriteAllBytes(Path.Combine(dir, kv.Key + ".png"), sheet.EncodeToPNG());
                Object.DestroyImmediate(sheet);
            }
            Debug.Log($"[Capture] LOD sheets of {shots.Count} ships written to {dir}");
        }

        const int SideW = 1600, SideH = 420;

        static Color32[] Side(ShipHull hull)
        {
            var go = new GameObject("~CaptureCam") { hideFlags = HideFlags.DontSave };
            var cam = go.AddComponent<Camera>();
            if (Camera.main != null) cam.CopyFrom(Camera.main);
            cam.fieldOfView = 15f; cam.nearClipPlane = 0.5f;
            var rt = new RenderTexture(SideW, SideH, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            float mid = (hull.zMin + hull.zMax) * 0.5f;
            Vector3 at = hull.transform.TransformPoint(new Vector3(hull.centerX, hull.deckY - 1f, mid));
            go.transform.position = hull.transform.TransformPoint(new Vector3(hull.centerX + hull.Length, hull.deckY + 6f, mid + hull.bowSign * hull.Length * 0.35f));
            go.transform.rotation = Quaternion.LookRotation(at - go.transform.position, Vector3.up);
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(SideW, SideH, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, SideW, SideH), 0, 0);
            RenderTexture.active = null;
            var px = tex.GetPixels32();
            cam.targetTexture = null;
            Object.DestroyImmediate(tex); Object.DestroyImmediate(go); rt.Release(); Object.DestroyImmediate(rt);
            return px;
        }

        static void CaptureShip(GameObject ship, string tag)
        {
            DynamicGI.UpdateEnvironment();
            var hull = ship != null ? ship.GetComponent<ShipHull>() : null;
            if (hull == null) { Debug.LogError("[Capture] no player ship with ShipHull in the scene"); return; }
            var mainCam = Camera.main;
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", tag));
            Directory.CreateDirectory(dir);

            var go = new GameObject("~CaptureCam") { hideFlags = HideFlags.DontSave };
            var cam = go.AddComponent<Camera>();
            if (mainCam != null)
            {
                cam.CopyFrom(mainCam);
                var src = mainCam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
                var dst = go.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
                if (src != null)
                {
                    dst.renderPostProcessing = src.renderPostProcessing;
                    dst.antialiasing = src.antialiasing;
                    dst.antialiasingQuality = src.antialiasingQuality;
                }
            }
            cam.fieldOfView = 40f;
            cam.nearClipPlane = 0.1f;
            var rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            cam.targetTexture = rt;

            var t = ship.transform;
            float len = hull.Length, mid = (hull.zMin + hull.zMax) * 0.5f, bow = hull.bowSign;
            float deck = hull.deckY, wl = hull.waterlineY;
            float half = hull.HalfWidthAt(mid);
            Vector3 P(float x, float y, float z) => t.TransformPoint(new Vector3(hull.centerX + x, y, z));
            Vector3 Mid(float y) => P(0f, y, mid);
            // name, eye, look-at
            var views = new (string, Vector3, Vector3)[]
            {
                ("1_broadside", P(len * 0.95f, wl + 3f, mid), Mid(deck - 1f)),
                ("2_bow_quarter", P(len * 0.55f, deck + 9f, mid + bow * len * 0.75f), Mid(deck)),
                ("3_stern_quarter", P(-len * 0.5f, deck + 6f, mid - bow * len * 0.7f), Mid(deck)),
                ("4_waterline_close", P(half + 9f, wl + 1.2f, mid + bow * len * 0.12f), P(half, wl + 0.6f, mid - bow * len * 0.05f)),
                ("5_deck", P(half * 0.3f, deck + 7f, mid - bow * len * 0.3f), P(0f, deck, mid + bow * len * 0.1f)),
                ("6_guns_close", P(half + 4.5f, deck + 0.8f, mid), P(half - 0.5f, deck + 0.2f, mid - bow * 4f)),
            };
            foreach (var (name, eye, at) in views)
            {
                go.transform.position = eye;
                go.transform.rotation = Quaternion.LookRotation(at - eye, Vector3.up);
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                tex.Apply();
                RenderTexture.active = null;
                File.WriteAllBytes(Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
            }
            cam.targetTexture = null;
            Object.DestroyImmediate(go);
            rt.Release();
            Object.DestroyImmediate(rt);
            Debug.Log($"[Capture] {views.Length} views written to {dir}");
        }
    }
}
