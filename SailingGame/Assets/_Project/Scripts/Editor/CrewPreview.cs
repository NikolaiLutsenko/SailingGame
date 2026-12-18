using System.Collections.Generic;
using System.IO;
using SailingGame.Ship;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Pictures of the helmsmen (Ship/ShipHelmsman, MECHANICS.md M3.15) at the wheel of every ship while it goes over and
    /// back, without starting the game: frames into Screenshots/auto/helm/ship name, reach of the hands into the log.
    /// Batch: Unity -batchmode -quit -projectPath … -executeMethod SailingGame.EditorTools.CrewPreview.Helm
    /// </summary>
    public static class CrewPreview
    {
        const int W = 640, H = 560, Sim = 64, PerSecond = 8;
        const float Length = 11f;

        /// <summary>Wheel speed, degrees a second: still, over one way, still, the other way, still (82: RealSea's rudder).</summary>
        static float Speed(float t) => t < 1f ? 0f : t < 4f ? 82f : t < 6f ? 0f : t < 9f ? -82f : 0f;

        public static void Helm()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
            var window = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include);
            foreach (var e in window.ships)
            {
                if (e.player == null) continue;
                foreach (var o in window.ships) if (o.player != null) o.player.gameObject.SetActive(o == e);
                Film(e.player.gameObject);
            }
        }

        static void Film(GameObject ship)
        {
            var helm = ship.GetComponent<ShipHelmWheel>();
            if (helm == null || helm.wheel == null) { Debug.Log($"[CrewPreview] {ship.name}: no wheel"); return; }
            var men = ship.AddComponent<ShipHelmsman>();
            men.Tick(0f, 5f);
            // several pictures in one editor frame would all show the first skinning: baked copies are drawn instead
            var copies = new List<(SkinnedMeshRenderer, Mesh, Transform)>();
            foreach (var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None))
            {
                if (!r.transform.root.name.Contains("helmsman") || !r.enabled) continue;
                var c = new GameObject("~baked"); var mesh = new Mesh();
                c.AddComponent<MeshFilter>().sharedMesh = mesh; c.AddComponent<MeshRenderer>().sharedMaterial = r.sharedMaterial;
                copies.Add((r, mesh, c.transform)); r.forceRenderingOff = true;
            }

            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "helm", ship.name));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var go = new GameObject("~CrewCam"); var cam = go.AddComponent<Camera>();
            if (Camera.main != null && Camera.main != cam) cam.CopyFrom(Camera.main);
            cam.fieldOfView = 34f; cam.nearClipPlane = 0.05f;
            var rt = new RenderTexture(W, H, 24); cam.targetTexture = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            Vector3 bow = ship.transform.forward * ship.GetComponent<ShipHull>().bowSign, up = ship.transform.up, port = -Vector3.Cross(up, bow);
            Vector3 at = helm.wheel.position - bow * 0.5f - up * 0.25f;
            var eyes = new (string, Vector3)[] { ("aft", -bow * 5.2f + up * 1.1f + port * 1.2f), ("quarter", -bow * 3.2f - port * 3.2f + up * 1.6f), ("front", bow * 3.6f + port * 2.6f + up * 0.9f) };

            Quaternion rest = helm.wheel.localRotation;
            float angle = 0f, worst = 0f, worstAt = 0f; int loose = 0, frame = 0, total = (int)(Length * Sim);
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)Sim;
                angle += Speed(t) / Sim;
                helm.wheel.localRotation = rest * Quaternion.AngleAxis(angle, Vector3.forward);
                men.Tick(1f / Sim, 5f);
                if (men.WorstGap > 0.02f) loose++;
                if (men.WorstGap > worst) { worst = men.WorstGap; worstAt = t; }
                if (i % (Sim / PerSecond) != 0) continue;
                foreach (var (r, mesh, c) in copies)
                {
                    r.BakeMesh(mesh, true);
                    c.SetPositionAndRotation(r.transform.position, r.transform.rotation); c.localScale = r.transform.lossyScale;
                }
                foreach (var (view, off) in eyes)
                {
                    go.transform.SetPositionAndRotation(at + off, Quaternion.LookRotation(-off, up));
                    cam.Render();
                    RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply(); RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(dir, $"{view}_{frame:D3}.png"), tex.EncodeToPNG());
                }
                frame++;
            }
            Debug.Log($"[CrewPreview] {ship.name}: {frame} frames, worst hand gap {worst * 100f:F1} cm at {worstAt:F2} s, {loose} of {total} steps over 2 cm");
            foreach (var (r, mesh, c) in copies) { Object.DestroyImmediate(r.transform.root.gameObject); Object.DestroyImmediate(c.gameObject); Object.DestroyImmediate(mesh); }
            Object.DestroyImmediate(men); cam.targetTexture = null; Object.DestroyImmediate(go); rt.Release();
        }
    }
}
