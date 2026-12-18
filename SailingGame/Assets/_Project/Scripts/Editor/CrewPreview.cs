using System.Collections.Generic;
using System.IO;
using SailingGame.Combat;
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
            Crew.AsObjects = true;
            var men = ship.AddComponent<ShipHelmsman>();
            men.Tick(0f, 5f);
            // several pictures in one editor frame would all show the first skinning: baked copies are drawn instead
            var copies = new List<(SkinnedMeshRenderer, Mesh, Transform)>();
            foreach (var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None))
            {
                if (!r.transform.root.name.Contains("helmsman") || !r.enabled) continue;
                var c = new GameObject("~baked"); var mesh = new Mesh();
                c.AddComponent<MeshFilter>().sharedMesh = mesh; var cr = c.AddComponent<MeshRenderer>(); cr.sharedMaterial = r.sharedMaterial; cr.shadowCastingMode = r.shadowCastingMode;   // the men's shadows are not their own (#236)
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
            foreach (var g in Resources.FindObjectsOfTypeAll<MeshRenderer>()) if (g.name == "~crewshadow") Object.DestroyImmediate(g.gameObject);   // no OnDestroy in the editor
            Object.DestroyImmediate(men); cam.targetTexture = null; Object.DestroyImmediate(go); rt.Release();
        }
        // ------------------------------------------------------------------ the gun crews (Combat/ShipGunCrews, M3.17)

        const float GunsFilm = 36f, FirstShot = 14f, Reload = 13.75f, ReadyFor = 2.6f, Ripple = 0.03f, Order = 0.5f;

        /// <summary>
        /// Pictures of the gun crews of one ship (-crewShip, a word of its name; Ajax if not given) through a broadside, its
        /// reload and the next broadside, without starting the game: frames into Screenshots/auto/guns/ship name.
        /// Batch: Unity -batchmode -quit -projectPath … -executeMethod SailingGame.EditorTools.CrewPreview.Guns [-crewShip Ajax]
        /// </summary>
        public static void Guns()
        {
            string want = "Ajax";
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-crewShip") want = args[i + 1];
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
            var window = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include);
            GameObject ship = null;
            foreach (var e in window.ships)
            {
                if (e.player == null) continue;
                bool it = ship == null && e.player.name.IndexOf(want, System.StringComparison.OrdinalIgnoreCase) >= 0;
                e.player.gameObject.SetActive(it);
                if (it) ship = e.player.gameObject;
            }
            if (ship == null) { Debug.Log($"[CrewPreview] no ship named like '{want}'"); return; }
            FilmGuns(ship);
        }

        static void FilmGuns(GameObject ship)
        {
            var args = System.Environment.GetCommandLineArgs();
            var cannons = ship.GetComponentInChildren<ShipCannons>();
            if (cannons == null) { Debug.Log($"[CrewPreview] {ship.name}: no guns"); return; }
            Crew.AsObjects = true;
            var crews = cannons.gameObject.AddComponent<ShipGunCrews>();
            int n = cannons.cannons.Length;
            var rest = new Vector3[n];
            for (int i = 0; i < n; i++) rest[i] = cannons.cannons[i].gun != null ? cannons.cannons[i].gun.localPosition : Vector3.zero;
            var was = (Vector3[])rest.Clone();
            for (int i = 0; i < n; i++) if (cannons.cannons[i].gun != null) { rest[i] += new Vector3(0f, 0f, -cannons.RestBack(i)); cannons.cannons[i].gun.localPosition = rest[i]; }

            // the port side fights: a broadside, the reload, a few seconds ready, the next broadside
            float t = 0f, second = FirstShot + n * Ripple + Reload + ReadyFor;
            GunCycle Cycle(int i)
            {
                var c = new GunCycle { sinceShot = float.PositiveInfinity, firesIn = float.NaN, served = true };
                if (cannons.cannons[i].side != Broadside.Port) return c;
                c.engaged = true;
                float f1 = FirstShot + i * Ripple, f2 = second + i * Ripple, ready1 = FirstShot + n * Ripple + Reload, ready2 = second + n * Ripple + Reload;
                if (t < f1) { if (t > FirstShot - Order) c.firesIn = f1 - t; }
                else if (t < f2) { c.sinceShot = t - f1; c.left = Mathf.Max(0f, ready1 - cannons.RunOutEarly(i) - t); if (t > second - Order) c.firesIn = f2 - t; }
                else { c.sinceShot = t - f2; c.left = Mathf.Max(0f, ready2 - cannons.RunOutEarly(i) - t); }
                c.backMetres = float.IsInfinity(c.sinceShot) ? 0f : cannons.BackAt(c.sinceShot, c.left) * cannons.RunIn(i);
                var gun = cannons.cannons[i].gun;
                if (gun != null) gun.localPosition = rest[i] + new Vector3(0f, 0f, -c.backMetres);
                return c;
            }

            Vector3 eye = ship.transform.position;
            crews.Tick(0f, eye, Cycle);
            if (crews.StationCount == 0) { Debug.Log($"[CrewPreview] {ship.name}: no crews"); Object.DestroyImmediate(crews); return; }
            // the longest and the shortest gun of the port side, nearest the middle of their kind
            int big = -1, small = -1;
            for (int k = 0; k < crews.StationCount; k++)
            {
                if (cannons.cannons[crews.StationGun(k)].side != Broadside.Port) continue;
                if (big < 0 || crews.StationLength(k) > crews.StationLength(big) + 0.01f) big = k;
                if (small < 0 || crews.StationLength(k) < crews.StationLength(small) - 0.01f) small = k;
            }
            int Middle(int like)
            {
                var same = new List<int>();
                for (int k = 0; k < crews.StationCount; k++)
                    if (cannons.cannons[crews.StationGun(k)].side == Broadside.Port && Mathf.Abs(crews.StationLength(k) - crews.StationLength(like)) < 0.02f) same.Add(k);
                return same[same.Count / 2];
            }
            big = Middle(big); small = Middle(small);
            var hull = ship.GetComponentInChildren<ShipHull>();
            Vector3 bow = ship.transform.forward * (hull != null ? hull.bowSign : 1f), deckUp = ship.transform.up, port = -Vector3.Cross(deckUp, bow);
            Vector3 middle = ship.transform.position;
            // the station's space: m to the right of the bore, above the deck, out from the breech's place
            int first = -1, last = -1;
            for (int k = 0; k < crews.StationCount; k++)
                if (cannons.cannons[crews.StationGun(k)].side == Broadside.Port) { if (first < 0) first = k; last = k; }
            float len = crews.StationLength(small);
            var views = new List<(string name, int station, Vector3 eye, Vector3 at)>
            {
                ("out", small, new Vector3(0.9f, 2.3f, len + 3.2f), new Vector3(0f, 0.8f, -0.2f)),
                ("left", small, new Vector3(-2.5f, 2.5f, -3.3f), new Vector3(0f, 0.8f, 0f)),
                ("right", small, new Vector3(2.5f, 2.5f, -3.3f), new Vector3(0f, 0.8f, 0f)),
                ("out_first", first, new Vector3(-0.9f, 2.3f, crews.StationLength(first) + 3.2f), new Vector3(0f, 0.8f, -0.2f)),
                ("out_last", last, new Vector3(0.9f, 2.3f, crews.StationLength(last) + 3.2f), new Vector3(0f, 0.8f, -0.2f)),
                ("waist", big, new Vector3(3.5f, 1.5f, -2.2f), new Vector3(0f, 0.9f, 0.6f)),
                ("top", small, new Vector3(1.5f, 6f, -5f), new Vector3(0f, 0.6f, -0.6f)),
                ("waist_top", big, new Vector3(0.5f, 8f, -5f), new Vector3(0f, 1.5f, 0.6f)),
            };
            var world = new List<(string name, Vector3 eye, Vector3 at)>
            {
                ("game", middle - bow * 34f + port * 16f + deckUp * 17f, middle + deckUp * 4f),
                ("game_beam", middle + port * 38f + deckUp * 12f, middle + deckUp * 3f),
            };
            eye = crews.StationPoint(small, new Vector3(0.9f, 2.3f, len + 3.2f));
            int fps = PerSecond;
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-crewFps") int.TryParse(args[i + 1], out fps);

            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "guns", ship.name));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var go = new GameObject("~CrewCam"); var cam = go.AddComponent<Camera>();
            if (Camera.main != null && Camera.main != cam) cam.CopyFrom(Camera.main);
            cam.fieldOfView = 40f; cam.nearClipPlane = 0.05f;
            var rt = new RenderTexture(W, H, 24); cam.targetTexture = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            Vector3 up = ship.transform.up;

            // several pictures in one editor frame would all show the first skinning: baked copies are drawn instead
            var copies = new Dictionary<SkinnedMeshRenderer, (Mesh mesh, GameObject copy)>();
            void Bake()
            {
                foreach (var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (!r.transform.root.name.StartsWith("gunner")) continue;
                    if (!copies.TryGetValue(r, out var c))
                    {
                        c = (new Mesh(), new GameObject("~baked"));
                        c.copy.AddComponent<MeshFilter>().sharedMesh = c.mesh; c.copy.AddComponent<MeshRenderer>().sharedMaterial = r.sharedMaterial;
                        copies[r] = c; r.forceRenderingOff = true;
                    }
                    bool on = r.enabled && r.gameObject.activeInHierarchy;
                    c.copy.SetActive(on);
                    if (!on) continue;
                    c.copy.GetComponent<MeshRenderer>().shadowCastingMode = r.shadowCastingMode;   // the crews' shadows are not their own (#236)
                    r.BakeMesh(c.mesh, true);
                    c.copy.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation); c.copy.transform.localScale = r.transform.lossyScale;
                }
            }

            float worst = 0f, worstAt = 0f; string who = ""; int loose = 0, frame = 0, total = (int)(GunsFilm * Sim);
            for (int i = 0; i < total; i++)
            {
                t = i / (float)Sim;
                crews.Tick(1f / Sim, eye, Cycle);
                if (crews.WorstGap > 0.02f) loose++;
                if (crews.WorstGap > worst) { worst = crews.WorstGap; worstAt = t; who = crews.WorstWho; }
                if (i % Mathf.Max(1, Sim / fps) != 0) continue;
                Bake();
                void Shot(string name, Vector3 from, Vector3 to)
                {
                    go.transform.SetPositionAndRotation(from, Quaternion.LookRotation(to - from, up));
                    cam.Render();
                    RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply(); RenderTexture.active = null;
                    File.WriteAllBytes(Path.Combine(dir, $"{name}_{frame:D3}.png"), tex.EncodeToPNG());
                }
                foreach (var v in views) Shot(v.name, crews.StationPoint(v.station, v.eye), crews.StationPoint(v.station, v.at));
                foreach (var v in world) Shot(v.name, v.eye, v.at);
                frame++;
            }
            Debug.Log($"[CrewPreview] {ship.name}: {crews.StationCount} gun crews, {frame} frames of {views.Count + world.Count} views, shots at {FirstShot:F1} and {second:F1} s, " +
                      $"worst gap of a hand on its hold {worst * 100f:F1} cm at {worstAt:F2} s ({who}), {loose} of {total} steps over 2 cm");
            foreach (var c in copies) { Object.DestroyImmediate(c.Value.copy); Object.DestroyImmediate(c.Value.mesh); }
            for (int i = 0; i < n; i++) if (cannons.cannons[i].gun != null) cannons.cannons[i].gun.localPosition = was[i];
            Object.DestroyImmediate(crews); cam.targetTexture = null; Object.DestroyImmediate(go); rt.Release();
        }
    }
}
