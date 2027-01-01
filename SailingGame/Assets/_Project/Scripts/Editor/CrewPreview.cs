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

        /// <summary>The man a part belongs to: the figure under the ship's CrewDeck (or at the scene's root).</summary>
        static Transform Figure(Transform part)
        {
            while (part.parent != null && !part.parent.name.StartsWith("~crew ")) part = part.parent;
            return part;
        }

        /// <summary>Takes away the decks the men stood on: no OnDestroy in the editor.</summary>
        static void ClearDecks()
        {
            foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t != null && t.parent == null && t.name.StartsWith("~crew ")) Object.DestroyImmediate(t.gameObject);
        }

        static void Film(GameObject ship)
        {
            var helm = ship.GetComponent<ShipHelmWheel>();
            if (helm == null || helm.wheel == null) { Debug.Log($"[CrewPreview] {ship.name}: no wheel"); return; }
            Crew.AsObjects = true;
            var men = ship.AddComponent<ShipHelmsman>();
            men.Tick(0f, 5f, 5f);
            // several pictures in one editor frame would all show the first skinning: baked copies are drawn instead
            var copies = new List<(SkinnedMeshRenderer, Mesh, Transform)>();
            foreach (var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsSortMode.None))
            {
                if (!Figure(r.transform).name.Contains("helmsman") || !r.enabled) continue;
                var c = new GameObject("~baked"); var mesh = new Mesh();
                c.AddComponent<MeshFilter>().sharedMesh = mesh; var cr = c.AddComponent<MeshRenderer>(); cr.sharedMaterials = r.sharedMaterials; cr.shadowCastingMode = r.shadowCastingMode;   // the men's shadows are not their own (#236)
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
                men.Tick(1f / Sim, 5f, 5f);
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
            foreach (var (r, mesh, c) in copies) { Object.DestroyImmediate(Figure(r.transform).gameObject); Object.DestroyImmediate(c.gameObject); Object.DestroyImmediate(mesh); }
            foreach (var g in Resources.FindObjectsOfTypeAll<MeshRenderer>()) if (g.name == "~crewshadow") Object.DestroyImmediate(g.gameObject);   // no OnDestroy in the editor
            ClearDecks();
            Object.DestroyImmediate(men); cam.targetTexture = null; Object.DestroyImmediate(go); rt.Release();
        }
        // ------------------------------------------------------------------ the gun crews (Combat/ShipGunCrews, M3.17)

        static float GunsFilm = 36f, FirstShot = 14f;      // -crewRest 40: that long without a shot
        const float Reload = 13.75f, ReadyFor = 2.6f, Ripple = 0.03f, Order = 0.5f;

        /// <summary>
        /// Pictures of the gun crews of one ship (-crewShip, a word of its name; Ajax if not given) through a broadside, its
        /// reload and the next broadside, without starting the game: frames into Screenshots/auto/guns/ship name.
        /// Batch: Unity -batchmode -quit -projectPath … -executeMethod SailingGame.EditorTools.CrewPreview.Guns [-crewShip Ajax]
        /// </summary>
        public static void Guns() { var ship = OpenShip(); if (ship != null) FilmGuns(ship); }

        /// <summary>
        /// The legs of one gun's men with nothing to do: the captain pacing while the two others are down on their haunches,
        /// then over a rope. Only the men on a plain floor, into Screenshots/auto/legs/ship name; the metres between the knees
        /// and the feet into the log. Same arguments as Guns.
        /// </summary>
        public static void Legs() { var ship = OpenShip(); if (ship != null) FilmLegs(ship); }

        /// <summary>
        /// How near the men of all the guns of every ship come to each other: standing in their places, choosing for themselves
        /// what to do, and through a broadside and its reload. Into the log; no pictures.
        /// </summary>
        public static void Spacing()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
            var window = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include);
            foreach (var e in window.ships)
            {
                if (e.player == null) continue;
                foreach (var o in window.ships) if (o.player != null) o.player.gameObject.SetActive(o == e);
                MeasureSpacing(e.player.gameObject);
            }
        }

        static void MeasureSpacing(GameObject ship)
        {
            const float Near = 0.45f, Step = 1f / 20f;
            var cannons = ship.GetComponentInChildren<ShipCannons>();
            if (cannons == null) return;
            Crew.AsObjects = true;
            foreach (var mode in new[] { "places", "free", "fight" })
            {
                ShipGunCrews.ShowAct = mode == "places" ? _ => 101 : (System.Func<int, int>)null;
                var crews = cannons.gameObject.AddComponent<ShipGunCrews>();
                float t = 0f, length = mode == "places" ? 3f : mode == "free" ? 120f : 22f;
                GunCycle Cycle(int i)
                {
                    var c = new GunCycle { sinceShot = float.PositiveInfinity, firesIn = float.NaN, served = true, engaged = mode == "fight" };
                    if (mode != "fight") return c;
                    if (t < 3f) { if (t > 3f - Order) c.firesIn = 3f - t; return c; }
                    c.sinceShot = t - 3f; c.left = Mathf.Max(0f, 3f + Reload - cannons.RunOutEarly(i) - t);
                    c.backMetres = cannons.BackAt(c.sinceShot, c.left) * cannons.RunIn(i);
                    return c;
                }
                // the men at the sails' ropes stand among them (ShipSailCrews, M3.19)
                var sailors = ship.AddComponent<ShipSailCrews>();
                System.Func<int, int> canvas = _ => mode == "fight" ? 1 : 0;
                crews.Tick(0f, ship.transform.position, Cycle); sailors.Tick(0f, ship.transform.position, canvas);
                var hips = new List<Transform>();
                foreach (var b in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if ((Figure(b).name.StartsWith("gunner") || Figure(b).name.StartsWith("sailhand")) && (b.name == "Hips" || b.name.EndsWith(":Hips"))) hips.Add(b);
                var pairs = new Dictionary<(int, int), (int n, float least, float at)>(); int steps = 0;
                for (; t < length; t += Step)
                {
                    crews.Tick(Step, ship.transform.position, Cycle); sailors.Tick(Step, ship.transform.position, canvas);
                    if (t < 1f) continue;
                    steps++;
                    for (int a = 0; a < hips.Count; a++)
                        for (int b = a + 1; b < hips.Count; b++)
                        {
                            Vector3 d = hips[a].position - hips[b].position;
                            if (d.sqrMagnitude > Near * Near) continue;
                            pairs.TryGetValue((a, b), out var p);
                            float m = Vector3.ProjectOnPlane(d, ship.transform.up).magnitude;
                            pairs[(a, b)] = p.n == 0 || m < p.least ? (p.n + 1, m, t) : (p.n + 1, p.least, p.at);
                        }
                }
                var worst = new List<KeyValuePair<(int, int), (int n, float least, float at)>>(pairs);
                worst.Sort((x, y) => y.Value.n.CompareTo(x.Value.n));
                long all = 0; foreach (var w in worst) all += w.Value.n;
                var text = new System.Text.StringBuilder($"[CrewPreview] spacing {ship.name} {mode}: {hips.Count} men, {pairs.Count} pairs ever nearer than {Near * 100f:F0} cm, {all * Step:F0} pair-seconds of {steps * Step:F0} s");
                for (int i = 0; i < Mathf.Min(6, worst.Count); i++)
                    text.Append($"; {Figure(hips[worst[i].Key.Item1]).name} + {Figure(hips[worst[i].Key.Item2]).name} {worst[i].Value.n * Step:F0} s, least {worst[i].Value.least * 100f:F0} cm");
                Debug.Log(text.ToString());
                foreach (var w in worst)
                {
                    string a = Figure(hips[w.Key.Item1]).name, b = Figure(hips[w.Key.Item2]).name;
                    if (a.StartsWith("sailhand") || b.StartsWith("sailhand")) Debug.Log($"[CrewPreview] spacing {ship.name} {mode}: {a} + {b} {w.Value.n * Step:F1} s, least {w.Value.least * 100f:F0} cm");
                }
                sailors.Remove(); Object.DestroyImmediate(sailors);
                foreach (var h in hips) if (h != null) Object.DestroyImmediate(Figure(h).gameObject);
                Object.DestroyImmediate(crews); ClearDecks();
            }
            ShipGunCrews.ShowAct = null;
        }

        /// <summary>Both films of one start of Unity.</summary>
        public static void LegsAndGuns() { var ship = OpenShip(); if (ship != null) { FilmLegs(ship); FilmGuns(ship); } }

        /// <summary>The spacing of every ship's men and the poses of one gun's, in one start of Unity.</summary>
        public static void SpacingAndLegs() { Spacing(); var ship = OpenShip(); if (ship != null) { FilmLegs(ship); FilmGuns(ship); } }

        /// <summary>The faces of the eight seamen close to, the sun on them: Screenshots/auto/faces.png.</summary>
        public static void Faces()
        {
            const int Layer = 31, Tile = 600;
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
            Crew.AsObjects = true;
            foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional) l.transform.rotation = Quaternion.Euler(35f, 215f, 0f);
            var cast = new List<CrewCast.Seaman>();
            for (int i = 0; i < 64; i++) { var s = CrewCast.Hand(i, 0); if (!cast.Contains(s)) cast.Add(s); }
            var cam = new GameObject("~CrewCam").AddComponent<Camera>();
            cam.fieldOfView = 14f; cam.nearClipPlane = 0.05f; cam.cullingMask = 1 << Layer; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.55f, 0.6f, 0.65f);
            var rt = new RenderTexture(Tile, Tile, 24) { antiAliasing = 8 }; cam.targetTexture = rt;
            var tex = new Texture2D(Tile * 4, Tile * ((cast.Count + 3) / 4) * 3, TextureFormat.RGB24, false);
            var place = new CrewPlace { right = Vector3.right, up = Vector3.up, outw = Vector3.forward, ShipRot = Quaternion.identity };
            for (int m = 0; m < cast.Count; m++)
            {
                var rig = CrewCast.Make(cast[m], cast[m].name, new System.Random(3)); rig.Shown = true; rig.Detail(0, 2f);
                var body = new CrewBody { rig = rig, side = 1f, armsOut = cast[m].armsOut };
                typeof(CrewBody).GetField("rng", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(body, new System.Random(m + 1));
                for (int i = 0; i < 30; i++)
                {
                    var want = new CrewTarget { wide = 0.13f, calm = true, look = new Vector3(0.5f, 1.6f, 4f), gunHand = CrewHand.Hang, farHand = CrewHand.Hang };
                    body.Pose(place, 1f / Sim, ref want);
                }
                SkinnedMeshRenderer best = null;
                foreach (var r in rig.figure.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (best == null || r.sharedMesh.vertexCount > best.sharedMesh.vertexCount) best = r;
                var c = new GameObject("~baked") { layer = Layer }; var mesh = new Mesh(); best.BakeMesh(mesh, true);
                c.AddComponent<MeshFilter>().sharedMesh = mesh; c.AddComponent<MeshRenderer>().sharedMaterials = best.sharedMaterials;
                c.transform.SetPositionAndRotation(best.transform.position, best.transform.rotation); c.transform.localScale = best.transform.lossyScale;
                Vector3 eye = rig.head.position + Vector3.up * 0.07f;
                Vector3 pit = rig.right.upper.position + new Vector3(0f, -0.12f, 0f), palm = rig.right.hand.position + Vector3.down * 0.08f;
                for (int v = 0; v < 3; v++)   // the face, the armpit, the hand
                {
                    Vector3 at = v == 0 ? eye : v == 1 ? pit : palm;
                    cam.transform.position = at + (v == 0 ? new Vector3(0.55f, 0.05f, 1.75f) : v == 1 ? new Vector3(0.5f, 0f, 2.1f) : new Vector3(0.9f, 0.1f, 0.75f)); cam.transform.LookAt(at); cam.Render();
                    RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, Tile, Tile), m % 4 * Tile, tex.height - Tile * (m / 4 + v * 2 + 1)); RenderTexture.active = null;
                }
                c.SetActive(false); Debug.Log($"[CrewPreview] face {m} {cast[m].name}");
            }
            tex.Apply(); File.WriteAllBytes(Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "faces.png")), tex.EncodeToPNG());
        }

        /// <summary>
        /// The eight seamen of CrewCast by themselves (M3.20): each stands, walks off, turns, comes back and does the actor's moves, from
        /// before and from the side, one picture a frame for all of them, into Screenshots/auto/cast. Into the log: how far a
        /// foot slides while it stands on the deck. Batch: -executeMethod SailingGame.EditorTools.CrewPreview.Cast
        /// </summary>
        public static void Cast()
        {
            const int Layer = 31, TileW = 240, TileH = 400; const float Film = 26f;
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
            Crew.AsObjects = true;
            var cast = new List<CrewCast.Seaman>();
            cast.Add(new CrewCast.Seaman("Topman", 1.72f)); cast.Add(new CrewCast.Seaman("Gunner", 1.72f));   // the men there were before, for comparison
            for (int i = 0; i < 64; i++) { var s = CrewCast.Hand(i, 0); if (!cast.Contains(s)) cast.Add(s); }
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "cast"));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var go = new GameObject("~CrewCam"); var cam = go.AddComponent<Camera>();
            cam.fieldOfView = 30f; cam.nearClipPlane = 0.05f; cam.cullingMask = 1 << Layer; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.55f, 0.6f, 0.65f);
            var rt = new RenderTexture(TileW, TileH, 24) { antiAliasing = 4 }; cam.targetTexture = rt;
            var tex = new Texture2D(TileW * cast.Count, TileH * 2, TextureFormat.RGB24, false);
            var planks = new List<GameObject>();
            for (int k = -4; k < 12; k++)
            {
                var p = GameObject.CreatePrimitive(PrimitiveType.Cube); p.layer = Layer; planks.Add(p);
                p.transform.position = new Vector3(0f, -0.05f, k * 0.5f); p.transform.localScale = new Vector3(6f, 0.1f, 0.49f);
                p.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = k % 2 == 0 ? new Color(0.6f, 0.5f, 0.38f) : new Color(0.52f, 0.43f, 0.32f) };
            }
            var moves = new[] { "break1", "break2", "break3", "talk", "show" };
            var copies = new List<(SkinnedMeshRenderer r, Mesh mesh, GameObject copy)>(); var men = new List<CrewBody>();
            var place = new CrewPlace { right = Vector3.right, up = Vector3.up, outw = Vector3.forward, ShipRot = Quaternion.identity };
            foreach (var who in cast)
            {
                var rig = CrewCast.Make(who, who.name, new System.Random(3)); rig.Shown = true; rig.Detail(0, 5f);
                var body = new CrewBody { rig = rig, side = 1f, armsOut = who.armsOut };
                typeof(CrewBody).GetField("rng", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(body, new System.Random(men.Count + 1));
                men.Add(body);
                SkinnedMeshRenderer best = null;
                foreach (var r in rig.figure.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (best == null || r.sharedMesh.vertexCount > best.sharedMesh.vertexCount) best = r;
                var c = new GameObject("~baked") { layer = Layer }; var mesh = new Mesh();
                c.AddComponent<MeshFilter>().sharedMesh = mesh; c.AddComponent<MeshRenderer>().sharedMaterials = best.sharedMaterials;
                copies.Add((best, mesh, c));
            }
            var was = new Vector3[men.Count, 2]; var low = new float[men.Count, 2]; var slid = new float[men.Count]; var stood = new float[men.Count]; var worst = new float[men.Count];
            var aside = new float[men.Count, 2]; var dart = new float[men.Count]; var out_ = new float[men.Count]; var dartAt = new float[men.Count];
            int frame = 0; var track = new System.Text.StringBuilder("man,t,hipx,hipy,hipz,lax,lay,laz,lbx,lby,lbz,rax,ray,raz,rbx,rby,rbz\n");   // where the hips, the ankles and the balls of the feet go
            for (int i = 0; i < (int)(Film * Sim); i++)
            {
                float t = i / (float)Sim;
                for (int m = 0; m < men.Count; m++)
                {
                    bool off = t > 2.5f && t < 7f;
                    men[m].doing = t > 12f ? moves[Mathf.Min((int)((t - 12f) / 2.8f), moves.Length - 1)] : null;
                    var want = new CrewTarget { spot = new Vector2(0f, off ? 3.6f : 0f), yaw = 0f, wide = 0.13f, calm = true, look = new Vector3(0f, 1.5f, 9f), gunHand = CrewHand.Hang, farHand = CrewHand.Hang };
                    men[m].Pose(place, 1f / Sim, ref want);
                    for (int k = 0; k < 2; k++)
                    {
                        Vector3 ball = (k == 0 ? men[m].rig.leftLeg : men[m].rig.rightLeg).toe.position;
                        if (i < 8) low[m, k] = i == 0 ? ball.y : Mathf.Min(low[m, k], ball.y);
                        else if (ball.y < low[m, k] + 0.006f)
                        {
                            float d = Vector3.ProjectOnPlane(ball - was[m, k], Vector3.up).magnitude;
                            slid[m] += d; stood[m] += 1f / Sim; worst[m] = Mathf.Max(worst[m], d * Sim);
                        }
                        was[m, k] = ball;
                        // the knee: how far it goes off the line from hip to ankle to his side, and how fast
                        var leg = k == 0 ? men[m].rig.leftLeg : men[m].rig.rightLeg; Vector3 line = leg.foot.position - leg.upper.position;
                        Vector3 across = Vector3.ProjectOnPlane(men[m].rig.rightLeg.upper.position - men[m].rig.leftLeg.upper.position, Vector3.up).normalized;
                        float side = Vector3.Dot(Vector3.ProjectOnPlane(leg.lower.position - leg.upper.position, line.normalized), across);
                        if (i > 8 && Mathf.Abs(side - aside[m, k]) * Sim > dart[m]) { dart[m] = Mathf.Abs(side - aside[m, k]) * Sim; dartAt[m] = t; }
                        out_[m] = Mathf.Max(out_[m], Mathf.Abs(side)); aside[m, k] = side;
                    }
                }
                for (int m = 0; m < men.Count && t < 12f; m++)
                {
                    track.Append(m).Append(',').Append(t.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)); var g = men[m].rig;
                    foreach (var p in new[] { g.hips.position, g.leftLeg.foot.position, g.leftLeg.toe.position, g.rightLeg.foot.position, g.rightLeg.toe.position })
                        for (int k = 0; k < 3; k++) track.Append(',').Append(p[k].ToString("F5", System.Globalization.CultureInfo.InvariantCulture));
                    track.Append('\n');
                }
                if (i % 2 != 0) continue;
                for (int m = 0; m < men.Count; m++)
                {
                    var (r, mesh, c) = copies[m];
                    r.BakeMesh(mesh, true); c.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation); c.transform.localScale = r.transform.lossyScale;
                    for (int k = 0; k < copies.Count; k++) copies[k].copy.SetActive(k == m);
                    Vector3 mid = Vector3.ProjectOnPlane(men[m].rig.hips.position, Vector3.up) + Vector3.up * 0.9f;
                    for (int v = 0; v < 2; v++)
                    {
                        Vector3 from = v == 0 ? new Vector3(1.1f, 0.5f, 3.9f) : new Vector3(4.05f, 0.4f, 0f);
                        go.transform.SetPositionAndRotation(mid + from, Quaternion.LookRotation(-from, Vector3.up)); cam.Render();
                        RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, TileW, TileH), m * TileW, (1 - v) * TileH); RenderTexture.active = null;
                    }
                }
                tex.Apply(); File.WriteAllBytes(Path.Combine(dir, $"cast_{frame++:D3}.jpg"), tex.EncodeToJPG(92));
            }
            File.WriteAllText(Path.Combine(dir, "track.csv"), track.ToString());
            for (int m = 0; m < men.Count; m++)
                Debug.Log($"[CrewPreview] cast {m} {cast[m].name}: acts {men[m].rig.Acts}, a standing foot slides {slid[m] / Mathf.Max(stood[m], 0.01f) * 100f:F1} cm/s, at worst {worst[m] * 100f:F0}; a knee goes {out_[m] * 100f:F0} cm aside, at most {dart[m] * 100f:F0} cm/s (at {dartAt[m]:F2} s)");
            foreach (var m in men) m.rig.Destroy();
            foreach (var c in copies) { Object.DestroyImmediate(c.copy); Object.DestroyImmediate(c.mesh); }
            foreach (var p in planks) Object.DestroyImmediate(p);
            cam.targetTexture = null; Object.DestroyImmediate(go); rt.Release();
        }

        static void FilmLegs(GameObject ship)
        {
            const int Layer = 31;
            var cannons = ship.GetComponentInChildren<ShipCannons>();
            Crew.AsObjects = true;
            int others = 0;
            ShipGunCrews.ShowAct = role => role == 0 ? 9 : others;
            var crews = cannons.gameObject.AddComponent<ShipGunCrews>();
            GunCycle Idle(int i) => new GunCycle { sinceShot = float.PositiveInfinity, firesIn = float.NaN, served = true };
            crews.Tick(0f, ship.transform.position, Idle);
            // a gun with three men; the tallest such crew: those under a gangway stand bent
            var byGun = new Dictionary<string, List<GameObject>>();
            foreach (var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var root = Figure(r.transform).gameObject;
                if (!root.name.StartsWith("gunner")) continue;
                string gun = root.name.Substring(0, root.name.LastIndexOf(" ("));
                if (!byGun.TryGetValue(gun, out var list)) byGun[gun] = list = new List<GameObject>();
                if (!list.Contains(root)) list.Add(root);
            }
            GameObject[] men = null; float tallest = 0f;
            foreach (var list in byGun.Values)
            {
                if (list.Count != 3) continue;
                float low = float.PositiveInfinity; foreach (var m in list) low = Mathf.Min(low, m.transform.localScale.y);
                if (low > tallest) { tallest = low; men = list.ToArray(); }
            }
            if (men == null) { Debug.Log($"[CrewPreview] {ship.name}: no gun with three men"); return; }
            Vector3 centre = (men[0].transform.position + men[1].transform.position + men[2].transform.position) / 3f;
            int at = 0;
            for (int k = 1; k < crews.StationCount; k++) if ((crews.StationPoint(k, Vector3.zero) - centre).sqrMagnitude < (crews.StationPoint(at, Vector3.zero) - centre).sqrMagnitude) at = k;

            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "legs", ship.name));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var go = new GameObject("~CrewCam"); var cam = go.AddComponent<Camera>();
            if (Camera.main != null && Camera.main != cam) cam.CopyFrom(Camera.main);
            cam.fieldOfView = 34f; cam.nearClipPlane = 0.05f; cam.cullingMask = 1 << Layer; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.55f, 0.6f, 0.65f);
            var rt = new RenderTexture(W, H, 24); cam.targetTexture = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            Vector3 up = ship.transform.up;
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube); floor.layer = Layer;
            floor.transform.SetPositionAndRotation(crews.StationPoint(at, new Vector3(0f, -0.05f, 0f)), Quaternion.LookRotation(crews.StationDir(at, Vector3.forward), up)); floor.transform.localScale = new Vector3(9f, 0.1f, 9f);
            floor.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.6f, 0.5f, 0.38f) };
            var copies = new List<(SkinnedMeshRenderer r, Mesh mesh, GameObject copy)>();
            foreach (var m in men)
            {
                SkinnedMeshRenderer best = null;
                foreach (var r in m.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (best == null || r.sharedMesh.vertexCount > best.sharedMesh.vertexCount) best = r;
                var c = new GameObject("~baked") { layer = Layer }; var mesh = new Mesh();
                c.AddComponent<MeshFilter>().sharedMesh = mesh; c.AddComponent<MeshRenderer>().sharedMaterials = best.sharedMaterials;
                copies.Add((best, mesh, c));
            }
            Transform Bone(GameObject man, string n) => System.Array.Find(man.GetComponentsInChildren<Transform>(true), b => b.name.EndsWith(":" + n) || b.name == n);
            float Apart(GameObject man, string n) => Vector3.ProjectOnPlane(Bone(man, "Left" + n).position - Bone(man, "Right" + n).position, up).magnitude;
            float Across(GameObject man, string n) => Mathf.Abs(Vector3.Dot(Bone(man, "Left" + n).position - Bone(man, "Right" + n).position, (Bone(man, "LeftUpLeg").position - Bone(man, "RightUpLeg").position).normalized));

            for (others = 0; others <= 3; others += 3)
            {
                string act = others == 0 ? "haunches" : "rope";
                var knees = new float[3]; var feet = new float[3]; int counted = 0, frame = 0;
                for (int i = 0; i < 9 * Sim; i++)
                {
                    crews.Tick(1f / Sim, crews.StationPoint(at, new Vector3(0f, 2f, -3f)), Idle);
                    if (i < 2 * Sim) continue;
                    counted++;
                    for (int m = 0; m < 3; m++) { knees[m] += Across(men[m], "Leg"); feet[m] += Across(men[m], "Foot"); }
                    if (i % 8 != 0) continue;
                    foreach (var (r, mesh, c) in copies)
                    {
                        r.BakeMesh(mesh, true);
                        c.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation); c.transform.localScale = r.transform.lossyScale;
                    }
                    bool walk = others == 0;
                    for (int m = 0; m < 3; m++)
                    {
                        bool captain = men[m].name.Contains("captain");
                        if (captain != walk && (captain || frame % 8 != 0)) continue;   // the crouched ones hardly move: a picture a second
                        for (int k = 0; k < 3; k++) copies[k].copy.SetActive(k == m);
                        // round him: the way he faces is the line across his hips, turned
                        Vector3 right = Vector3.ProjectOnPlane(Bone(men[m], "RightUpLeg").position - Bone(men[m], "LeftUpLeg").position, up).normalized, ahead = Vector3.Cross(right, up);
                        Vector3 mid = Vector3.ProjectOnPlane(men[m].transform.position - crews.StationPoint(at, Vector3.zero), up) + crews.StationPoint(at, Vector3.zero) + up * (captain ? 0.85f : 0.65f);
                        string who = captain ? "walk" : act + "_" + m;
                        foreach (var (view, from) in new[] { ("front", ahead * 3.2f + up * 0.5f), ("side", right * 3.2f + up * 0.5f), ("back", -ahead * 3.2f + up * 0.9f), ("threeq", ahead * 2.4f + right * 2.2f + up * 1.4f) })
                        {
                            go.transform.SetPositionAndRotation(mid + from, Quaternion.LookRotation(-from, up));
                            cam.Render();
                            RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply(); RenderTexture.active = null;
                            File.WriteAllBytes(Path.Combine(dir, $"{who}_{view}_{frame:D3}.png"), tex.EncodeToPNG());
                        }
                    }
                    frame++;
                }
                for (int m = 0; m < 3; m++)
                    Debug.Log($"[CrewPreview] legs {act}: {men[m].name} {men[m].transform.GetChild(0).name}: knees {knees[m] / counted * 100f:F0} cm apart across, feet {feet[m] / counted * 100f:F0}, hip joints {Apart(men[m], "UpLeg") * 100f:F0}");
            }
            // the other things they do: what the hands look like, one picture of each from the front, the side and between
            int one = 0;
            ShipGunCrews.ShowAct = _ => one;
            foreach (var (name, act) in new[] { ("hips", 101), ("stand", 102), ("rail", 1), ("port", 2), ("brow", 4), ("word", 5), ("folded", 6), ("aloft", 7), ("breech", 8), ("beard", 10), ("breeches", 11) })
            {
                one = act;
                for (int i = 0; i < 4 * Sim; i++) crews.Tick(1f / Sim, crews.StationPoint(at, new Vector3(0f, 2f, -3f)), Idle);
                for (int m = 0; m < 3; m++)
                {
                    copies[m].r.BakeMesh(copies[m].mesh, true);
                    copies[m].copy.transform.SetPositionAndRotation(copies[m].r.transform.position, copies[m].r.transform.rotation); copies[m].copy.transform.localScale = copies[m].r.transform.lossyScale;
                    for (int k = 0; k < 3; k++) copies[k].copy.SetActive(k == m);
                    Vector3 right = Vector3.ProjectOnPlane(Bone(men[m], "RightUpLeg").position - Bone(men[m], "LeftUpLeg").position, up).normalized, ahead = Vector3.Cross(right, up);
                    Vector3 mid = Bone(men[m], "Hips").position + up * 0.1f;
                    foreach (var (view, from) in new[] { ("front", ahead * 3f + up * 0.4f), ("side", right * 3f + up * 0.4f), ("threeq", ahead * 2.2f - right * 2f + up * 0.8f) })
                    {
                        go.transform.SetPositionAndRotation(mid + from, Quaternion.LookRotation(-from, up));
                        cam.Render();
                        RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply(); RenderTexture.active = null;
                        File.WriteAllBytes(Path.Combine(dir, $"act_{name}_{(men[m].name.Contains("captain") ? "captain" : m.ToString())}_{view}.png"), tex.EncodeToPNG());
                    }
                }
            }
            ShipGunCrews.ShowAct = null;
            foreach (var c in copies) { Object.DestroyImmediate(c.copy); Object.DestroyImmediate(c.mesh); }
            foreach (var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (r != null && Figure(r.transform).name.StartsWith("gunner")) Object.DestroyImmediate(Figure(r.transform).gameObject);   // no OnDestroy in the editor
            ClearDecks();
            Object.DestroyImmediate(crews); Object.DestroyImmediate(floor); cam.targetTexture = null; Object.DestroyImmediate(go); rt.Release();
        }

        // ------------------------------------------------------------------ the men at the sails' ropes (Ship/ShipSailCrews, M3.19)

        /// <summary>
        /// Every ship: each man at work and standing by, close by, and the whole deck, with the men of the guns in their places;
        /// the ship of -crewShip also a film of two men while sail is set and taken in. Into Screenshots/auto/sailcrews/ship name.
        /// </summary>
        public static void Sails()
        {
            string want = "Ajax";
            var args = System.Environment.GetCommandLineArgs();
            bool only = System.Array.IndexOf(args, "-crewOnly") >= 0;   // that ship alone, no film: some seven minutes a ship
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-crewShip") want = args[i + 1];
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
            var window = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include);
            foreach (var e in window.ships)
            {
                if (e.player == null) continue;
                bool wanted = e.player.name.IndexOf(want, System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (only && !wanted) continue;
                foreach (var o in window.ships) if (o.player != null) o.player.gameObject.SetActive(o == e);
                FilmSails(e.player.gameObject, wanted && !only);
            }
        }

        /// <summary>The places found anew, the pictures and the spacing, in one start of Unity.</summary>
        public static void SailsAll() { SailRopeLeadsBuilder.Batch(); Sails(); Spacing(); }

        static void FilmSails(GameObject ship, bool film)
        {
            Crew.AsObjects = true;
            var cannons = ship.GetComponentInChildren<ShipCannons>();
            var guns = cannons != null ? cannons.gameObject.AddComponent<ShipGunCrews>() : null;
            GunCycle Idle(int i) => new GunCycle { sinceShot = float.PositiveInfinity, firesIn = float.NaN, served = true };
            var men = ship.AddComponent<ShipSailCrews>();
            int go = 0; float t = 0f; Vector3 eye = ship.transform.position;
            men.Tick(0f, eye, _ => go);
            if (guns != null) guns.Tick(0f, eye, Idle);
            if (men.Count == 0) { Debug.Log($"[CrewPreview] {ship.name}: no men at the sails' ropes"); return; }
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Screenshots", "auto", "sailcrews", ship.name));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var lamp = new GameObject("~CrewCam"); var cam = lamp.AddComponent<Camera>();
            if (Camera.main != null && Camera.main != cam) cam.CopyFrom(Camera.main);
            cam.fieldOfView = 40f; cam.nearClipPlane = 0.05f;
            var rt = new RenderTexture(W, H, 24); cam.targetTexture = rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            // several pictures in one editor frame would all show the first skinning: baked copies are drawn instead
            var copies = new Dictionary<SkinnedMeshRenderer, (Mesh mesh, GameObject copy)>();
            void Bake()
            {
                foreach (var r in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (!Figure(r.transform).name.StartsWith("gunner") && !Figure(r.transform).name.StartsWith("sailhand")) continue;
                    if (!copies.TryGetValue(r, out var c))
                    {
                        c = (new Mesh(), new GameObject("~baked"));
                        c.copy.AddComponent<MeshFilter>().sharedMesh = c.mesh;
                        var mr = c.copy.AddComponent<MeshRenderer>(); mr.sharedMaterials = r.sharedMaterials; mr.shadowCastingMode = r.shadowCastingMode;
                        copies[r] = c; r.forceRenderingOff = true;
                    }
                    bool on = r.enabled && r.gameObject.activeInHierarchy;
                    c.copy.SetActive(on);
                    if (!on) continue;
                    r.BakeMesh(c.mesh, true);
                    c.copy.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation); c.copy.transform.localScale = r.transform.lossyScale;
                }
            }
            void Shot(string name, Vector3 from, Vector3 to)
            {
                lamp.transform.SetPositionAndRotation(from, Quaternion.LookRotation(to - from, ship.transform.up));
                cam.Render();
                RenderTexture.active = rt; tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply(); RenderTexture.active = null;
                File.WriteAllBytes(Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
            }
            void Man(string name, int k)
            {
                var p = men.PlaceOf(k);
                Shot($"{name}_{k:D2}_back", p.W(new Vector3(1.7f, 2.3f, -2.6f)), p.W(new Vector3(0f, 1f, 0.1f)));
                Shot($"{name}_{k:D2}_side", p.W(new Vector3(-2.7f, 1.7f, 0.3f)), p.W(new Vector3(0f, 1f, 0.1f)));
            }
            float worst = 0f; string who = ""; int loose = 0, steps = 0;
            void Run(float until, System.Action<int> each = null)
            {
                for (int i = 0; t < until; i++)
                {
                    men.Tick(1f / Sim, eye, _ => go);
                    if (guns != null && i % 4 == 0) guns.Tick(4f / Sim, eye, Idle);
                    t += 1f / Sim; steps++;
                    if (men.WorstGap > 0.03f) loose++;
                    if (men.WorstGap > worst) { worst = men.WorstGap; who = $"{men.WorstWho} at {t:F1} s"; }
                    each?.Invoke(i);
                }
            }
            Run(2f); Bake();
            for (int k = 0; k < men.Count; k++) Man("idle", k);
            go = 1; Run(4.5f); Bake();
            for (int k = 0; k < men.Count; k++) Man("set", k);
            Vector3 up = ship.transform.up, bow = ship.transform.forward * ship.GetComponent<ShipHull>().bowSign, port = -Vector3.Cross(up, bow), mid = Vector3.zero;
            for (int k = 0; k < men.Count; k++) mid += men.PlaceOf(k).O / men.Count;
            Shot("deck_quarter", mid - bow * 26f + port * 15f + up * 16f, mid);
            Shot("deck_beam", mid + port * 24f + up * 13f, mid);
            Shot("deck_game", mid - bow * 36f + up * 17f, mid + up * 3f);
            if (film)
            {
                int other = men.Count - 1, frame = 0;
                for (int k = 0; k < men.Count; k++) if (men.PlaceOf(k).Loc(men.PlaceOf(0).O).magnitude > 6f) { other = k; break; }
                t = 0f; go = 0;
                var ends = new[] { 4f, 10f, 15f, 24f, 28f };
                for (int part = 0; part < ends.Length; part++)
                {
                    go = part == 1 ? 1 : part == 3 ? -1 : 0;
                    Run(ends[part], i =>
                    {
                        if (i % (Sim / PerSecond) != 0) return;
                        Bake();
                        foreach (int k in new[] { 0, other }) Man($"film_{frame:D3}", k);
                        frame++;
                    });
                }
            }
            else { go = -1; Run(8f); }
            Debug.Log($"[CrewPreview] {ship.name}: {men.Count} men at the sails' ropes, worst gap of a hand on its rope {worst * 100f:F1} cm ({who}), {loose} of {steps} steps over 3 cm");
            foreach (var c in copies) { Object.DestroyImmediate(c.Value.copy); Object.DestroyImmediate(c.Value.mesh); }
            men.Remove(); Object.DestroyImmediate(men);
            if (guns != null) { guns.Clear(); Object.DestroyImmediate(guns); }
            cam.targetTexture = null; Object.DestroyImmediate(lamp); rt.Release();
        }

        static GameObject OpenShip()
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
            if (ship == null) Debug.Log($"[CrewPreview] no ship named like '{want}' among: " + string.Join(", ", System.Array.ConvertAll(System.Linq.Enumerable.ToArray(window.ships), e => e.player != null ? e.player.name : "-")));
            return ship;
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
                if (cannons.cannons[i].side != Broadside.Port || FirstShot > GunsFilm) return c;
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
            var gaps = new List<string>(); var told = new List<string>(); ShipGunCrews.Telling = true;
            int fps = PerSecond;
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-crewFps") int.TryParse(args[i + 1], out fps); else if (args[i] == "-crewRest" && float.TryParse(args[i + 1], out float quiet)) { GunsFilm = quiet; FirstShot = quiet + 1f; }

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
                    if (!Figure(r.transform).name.StartsWith("gunner")) continue;
                    if (!copies.TryGetValue(r, out var c))
                    {
                        c = (new Mesh(), new GameObject("~baked"));
                        c.copy.AddComponent<MeshFilter>().sharedMesh = c.mesh; c.copy.AddComponent<MeshRenderer>().sharedMaterials = r.sharedMaterials;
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
                if (i % 8 == 0) told.Add($"{t:F2} {crews.SpongerNow(small)}");
                if (crews.WorstGap > 0.02f) { loose++; gaps.Add($"{t:F2} {crews.WorstGap * 100f:F0} {crews.WorstWho}"); }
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
            File.WriteAllLines(Path.Combine(dir, "gaps.txt"), gaps); File.WriteAllLines(Path.Combine(dir, "sponger.txt"), told);
            Debug.Log($"[CrewPreview] {ship.name}: {crews.StationCount} gun crews, {frame} frames of {views.Count + world.Count} views, shots at {FirstShot:F1} and {second:F1} s, " +
                      $"worst gap of a hand on its hold {worst * 100f:F1} cm at {worstAt:F2} s ({who}), {loose} of {total} steps over 2 cm");
            foreach (var c in copies) { Object.DestroyImmediate(c.Value.copy); Object.DestroyImmediate(c.Value.mesh); }
            for (int i = 0; i < n; i++) if (cannons.cannons[i].gun != null) cannons.cannons[i].gun.localPosition = was[i];
            ClearDecks();
            Object.DestroyImmediate(crews); cam.targetTexture = null; Object.DestroyImmediate(go); rt.Release();
        }
    }
}
