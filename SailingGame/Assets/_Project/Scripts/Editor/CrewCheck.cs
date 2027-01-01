using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Is the crew the same after its code was made cheaper, and how much cheaper (#257)? Every ship's gunners, seamen and
    /// helmsmen go through the same half minute - idle, a broadside and its reload, sail set and taken in, the wheel over and
    /// back, the ship heeling - near, at a middle distance and far off; where every bone stood goes to a file, the cost of a
    /// frame into the log. No game, no pictures. Two files of two versions of the code: Tools/Perf/crew_compare.py.
    /// Batch: Unity -batchmode -quit -projectPath … -executeMethod SailingGame.EditorTools.CrewCheck.Run -releaseCodeOptimization -crewOut file
    /// [-crewPictures]: then CrewPreview.Sails as well, in the same start of Unity.
    /// </summary>
    public static class CrewCheck
    {
        const int Sim = 64, Every = 40, Repeat = 5;
        const float Length = 26f, Shot = 3f, Reload = 13.75f;

        class Kind { public string name; public Component men; public System.Action<float, float> tick; public long ticks; public double best = double.MaxValue, bestStill = double.MaxValue; public int count; }

        public static void Run()
        {
            Debug.Log($"[CrewCheck] code optimization: {UnityEditor.Compilation.CompilationPipeline.codeOptimization}");   // Debug: our own code is slower than in the game
            string file = "crewcheck.bin";
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "-crewOut") file = args[i + 1];
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.ScenePath);
            var window = Object.FindFirstObjectByType<SailingGame.UI.ShipSelectWindow>(FindObjectsInactive.Include);
            using (var w = new BinaryWriter(File.Create(file)))
            foreach (var e in window.ships)
            {
                if (e.player == null) continue;
                foreach (var o in window.ships) if (o.player != null) o.player.gameObject.SetActive(o == e);
                foreach (float far in new[] { 20f, 100f, 270f })
                {
                    Play(e.player.gameObject, far, w, true);
                    Play(e.player.gameObject, far, w, false);
                }
            }
            if (System.Array.IndexOf(args, "-crewPictures") >= 0) CrewPreview.Sails();
        }

        /// <summary>What a pose is made of: the cost of one man's pose, its parts and single calls, ns, into the log.
        /// Batch: as Run, -executeMethod SailingGame.EditorTools.CrewCheck.Parts</summary>
        public static void Parts()
        {
            const int N = 20000;
            var rig = CrewRig.Make("Gunner", "part", 1.7f); rig.Shown = true; rig.Detail(0, 20f);
            void Time(string what, System.Action<int> run, int per = 1)
            {
                double best = double.MaxValue;
                for (int r = 0; r < 7; r++) { var w = Stopwatch.StartNew(); run(N); best = System.Math.Min(best, w.ElapsedTicks * 1e9 / Stopwatch.Frequency / N / per); }
                Debug.Log($"[CrewCheck] part {what}: {best:F0} ns");
            }
            var body = new CrewBody { rig = rig, side = 1f };
            typeof(CrewBody).GetField("rng", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(body, new System.Random(1));
            var st = new CrewPlace { right = Vector3.right, up = Vector3.up, outw = Vector3.forward, ShipRot = Quaternion.identity };
            foreach (int level in new[] { 0, 1, 2 })
            {
                rig.Detail(level, level == 0 ? 20f : level == 1 ? 100f : 270f);
                Time($"whole pose, level {level}", n => { for (int i = 0; i < n; i++) { var t = new CrewTarget { wide = 0.13f, lean = 5f, look = new Vector3(0f, 1.5f, 9f), gunHand = CrewHand.On(new Vector3(0f, 1.3f, 0.35f), Vector3.up, Vector3.right), farHand = CrewHand.On(new Vector3(0f, 1.1f, 0.35f), Vector3.up, Vector3.left) }; body.Pose(st, 0.016f, ref t); } });
            }
            rig.Detail(0, 20f);
            Time("begin", n => { for (int i = 0; i < n; i++) rig.Begin(Vector3.zero, Vector3.forward, Vector3.up); });
            Time("write", n => { for (int i = 0; i < n; i++) rig.Write(); });
            Time("begin, plant two legs", n => { for (int i = 0; i < n; i++) { rig.Begin(Vector3.zero, Vector3.forward, Vector3.up); rig.Plant(rig.leftLeg, new Vector3(-0.1f, 0.1f, 0f), Vector3.forward, Quaternion.identity); rig.Plant(rig.rightLeg, new Vector3(0.1f, 0.1f, 0f), Vector3.forward, Quaternion.identity); } });
            Time("reach", n => { for (int i = 0; i < n; i++) rig.Reach(rig.left, new Vector3(-0.2f, 1.2f, 0.3f), Vector3.down); });
            Time("turn", n => { for (int i = 0; i < n; i++) rig.Turn(rig.left, Vector3.forward, Vector3.down, 1f); });
            var shadow = new CrewShadow(); var m = Matrix4x4.identity;
            Time("shadow", n => { for (int i = 0; i < n; i++) rig.Shadow(shadow, m, Vector3.up); });
            var bone = rig.head.bone; Quaternion q = Quaternion.Euler(10f, 20f, 30f), o = Quaternion.identity; Vector3 v = new Vector3(0.1f, 0.9f, 0.3f), u = Vector3.up; float f = 0f, vel = 0f;
            Time("set localRotation", n => { for (int i = 0; i < n; i++) bone.localRotation = q; });
            Time("set root position and rotation", n => { for (int i = 0; i < n; i++) rig.figure.transform.SetPositionAndRotation(v, q); });
            Time("AngleAxis", n => { for (int i = 0; i < n; i++) o = Quaternion.AngleAxis(i, u); });
            Time("FromToRotation", n => { for (int i = 0; i < n; i++) o = Quaternion.FromToRotation(u, v); });
            Time("LookRotation", n => { for (int i = 0; i < n; i++) o = Quaternion.LookRotation(v, u); });
            Time("Slerp", n => { for (int i = 0; i < n; i++) o = Quaternion.Slerp(o, q, 0.5f); });
            Time("quaternion * quaternion", n => { for (int i = 0; i < n; i++) o = q * o; });
            Time("quaternion * vector", n => { for (int i = 0; i < n; i++) v = q * v; });
            Time("vector normalized", n => { for (int i = 0; i < n; i++) u = v.normalized; });
            Time("vector a * k + b", n => { for (int i = 0; i < n; i++) u = v * 0.5f + u; });
            Time("SmoothDamp", n => { for (int i = 0; i < n; i++) f = Mathf.SmoothDamp(f, 1f, ref vel, 0.2f, Mathf.Infinity, 0.016f); });
            Time("Sin", n => { for (int i = 0; i < n; i++) f = Mathf.Sin(i); });
            Time("matrix * matrix", n => { for (int i = 0; i < n; i++) m = m * Matrix4x4.identity; });
            rig.Destroy();
            Ropes();
        }

        /// <summary>The ropes drawn as one mesh (CrewGear.Shape) against the same ropes put together rod by rod, as they were before #257.</summary>
        static void Ropes()
        {
            typeof(CrewGear).GetMethod("Ensure", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            var shapes = (Mesh[])typeof(CrewGear).GetField("shapes", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var rod = CrewShadows.RodMesh(8); Vector3[] rv = rod.vertices, rn = rod.normals;
            var ship = Quaternion.Euler(7f, 130f, -11f);
            var st = new CrewPlace { O = new Vector3(12f, 3f, -40f), right = ship * Vector3.right, up = ship * Vector3.up, outw = ship * Vector3.forward, ShipRot = ship };
            foreach (CrewGear.Shape shape in System.Enum.GetValues(typeof(CrewGear.Shape)))
            {
                Vector3 at = shape == CrewGear.Shape.Heap ? new Vector3(0.30f, 0.03f, 0.22f) : new Vector3(0f, 1.1f, 0.5f);
                var lines = new List<(Vector3 a, Vector3 b)>();
                if (shape == CrewGear.Shape.Heap)
                {
                    Vector3 last = at;
                    for (int i = 1; i <= 22; i++)
                    {
                        float a = i * Mathf.PI / 5.5f, r = 0.17f - 0.02f * Mathf.Sin(i * 1.7f) - 0.0025f * i;
                        Vector3 next = at + new Vector3(r * Mathf.Cos(a), 0.0015f * i, r * Mathf.Sin(a));
                        lines.Add((last, next)); last = next;
                    }
                }
                else
                    for (int i = -1; i <= 1; i++)
                    {
                        Vector3 top = at + new Vector3(0.02f * i, 0.02f, -0.04f), l = at + new Vector3(-0.07f + 0.02f * i, -0.40f, -0.05f), r = at + new Vector3(0.07f + 0.02f * i, -0.42f, -0.05f);
                        lines.Add((top, l)); lines.Add((l, r)); lines.Add((r, top));
                    }
                var mesh = shapes[(int)shape]; Vector3[] v = mesh.vertices, n = mesh.normals;
                var place = CrewGear.Axes(st.right, st.up, st.outw, st.W(at));
                // the rod is round and may be turned about its length: so a vertex is measured from the rod's own line
                float off = 0f, bent = 0f;
                for (int k = 0; k < lines.Count; k++)
                {
                    Vector3 a = st.W(lines[k].a), d = st.W(lines[k].b) - a; float len = d.magnitude; d /= len;
                    for (int i = 0; i < rv.Length; i++)
                    {
                        Vector3 p = place.MultiplyPoint3x4(v[k * rv.Length + i]) - a, q = place.MultiplyVector(n[k * rv.Length + i]);
                        float along = Vector3.Dot(p, d); Vector3 aside = p - d * along;
                        off = Mathf.Max(off, Mathf.Abs(along - rv[i].y * len), Mathf.Abs(aside.magnitude - new Vector2(rv[i].x, rv[i].z).magnitude * 0.013f));
                        Vector3 wantN = Mathf.Abs(rn[i].y) > 0.5f ? d * rn[i].y : aside.normalized;
                        bent = Mathf.Max(bent, Vector3.Angle(q, wantN));
                    }
                }
                Debug.Log($"[CrewCheck] rope {shape}: {lines.Count} rods, {v.Length} vertices (wanted {lines.Count * rv.Length}), worst {off * 1000f:F4} mm, normals {bent:F3} deg off");
            }
        }

        static void Play(GameObject ship, float far, BinaryWriter w, bool record)
        {
            Crew.AsObjects = false;
            var tr = ship.transform; Vector3 at = tr.position; Quaternion rot = tr.rotation;
            var cannons = ship.GetComponentInChildren<ShipCannons>(); var helm = ship.GetComponent<ShipHelmWheel>();
            if (cannons == null) return;
            Transform spokes = helm != null ? helm.wheel : null;
            Quaternion rest = spokes != null ? spokes.localRotation : Quaternion.identity;
            float t = 0f;
            GunCycle Cycle(int i)
            {
                var c = new GunCycle { sinceShot = float.PositiveInfinity, firesIn = float.NaN, served = true, engaged = cannons.cannons[i].side == Broadside.Port };
                if (!c.engaged) return c;
                if (t < Shot) { if (t > Shot - 0.5f) c.firesIn = Shot - t; return c; }
                c.sinceShot = t - Shot; c.left = Mathf.Max(0f, Shot + Reload - cannons.RunOutEarly(i) - t);
                c.backMetres = cannons.BackAt(c.sinceShot, c.left) * cannons.RunIn(i);
                return c;
            }
            int Canvas(int mast) => t > 2f && t < 10f ? 1 : t > 13f && t < 21f ? -1 : 0;
            Vector3 eye = at + Vector3.up * far;
            var guns = cannons.gameObject.AddComponent<ShipGunCrews>(); var sails = ship.AddComponent<ShipSailCrews>(); var wheel = ship.AddComponent<ShipHelmsman>();
            var kinds = new[]
            {
                new Kind { name = "gunners", men = guns, tick = (dt, real) => guns.Tick(dt, eye, Cycle, real) },
                new Kind { name = "seamen", men = sails, tick = (dt, real) => sails.Tick(dt, eye, Canvas, real) },
                new Kind { name = "helmsmen", men = wheel, tick = (dt, real) => wheel.Tick(dt, far, far, real) },
            };
            foreach (var k in kinds) k.tick(0f, 0f);
            if (record && far < 50f)
                foreach (var deck in Decks())
                {
                    var names = System.Array.ConvertAll(deck.GetChild(0).GetComponentsInChildren<Transform>(), b => b.name);
                    for (int i = 0; i < names.Length; i++) names[i] = i + " " + names[i];
                    Debug.Log($"[CrewCheck] bones of {names[0]}: {string.Join(", ", names)}");
                }
            kinds[0].count = guns.MenShown; kinds[1].count = sails.MenShown; kinds[2].count = wheel.MenShown;
            float angle = 0f; var watch = new Stopwatch(); int steps = (int)(Length * Sim);
            for (int round = 0; round < (record ? 1 : Repeat); round++)
            {
                t = 0f;
                foreach (var k in kinds) k.ticks = 0;
                for (int i = 1; i <= steps; i++)
                {
                    t = i / (float)Sim;
                    angle += (t < 4f ? 0f : t < 8f ? 82f : t < 14f ? 0f : t < 18f ? -82f : 0f) / Sim;
                    if (spokes != null) spokes.localRotation = rest * Quaternion.AngleAxis(angle, Vector3.forward);
                    tr.SetPositionAndRotation(at + rot * Vector3.forward * (4f * t), Quaternion.Euler(3f * Mathf.Sin(t), 2f * t, 8f * Mathf.Sin(t * 0.7f)) * rot);
                    if (record) eye = tr.position + Vector3.up * far;
                    foreach (var k in kinds) { watch.Restart(); k.tick(1f / Sim, 1f / Sim); k.ticks += watch.ElapsedTicks; }
                    if (record && i % Every == 0) Write(w, $"{ship.name}|{far:F0}|{t:F3}", kinds);
                }
                if (record) break;
                foreach (var k in kinds) k.best = System.Math.Min(k.best, k.ticks * 1e6 / Stopwatch.Frequency / steps);
                // frames between the poses: the ship is ridden, the gear and the shadows are drawn
                foreach (var k in kinds)
                {
                    watch.Restart();
                    for (int i = 0; i < 400; i++) k.tick(1e-6f, 1e-6f);
                    k.bestStill = System.Math.Min(k.bestStill, watch.ElapsedTicks * 1e6 / Stopwatch.Frequency / 400);
                }
            }
            if (!record)
                foreach (var k in kinds) Debug.Log($"[CrewCheck] {ship.name} {far:F0} m {k.name} {k.count}: {k.best:F1} us a frame at 64 fps, {k.bestStill:F1} between poses");
            tr.SetPositionAndRotation(at, rot); if (spokes != null) spokes.localRotation = rest;
            foreach (var k in kinds) Object.DestroyImmediate(k.men);
            foreach (var d in Decks()) Object.DestroyImmediate(d.gameObject);   // no OnDestroy in the editor
        }

        static List<Transform> Decks()
        {
            var list = new List<Transform>();
            foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)) if (t.parent == null && t.name.StartsWith("~crew ")) list.Add(t);
            list.RemoveAll(d => d.childCount == 0);
            list.Sort((a, b) => string.CompareOrdinal(a.GetChild(0).name, b.GetChild(0).name));
            return list;
        }

        // a record: its name, the count of its numbers, the numbers
        static void Write(BinaryWriter w, string name, Kind[] kinds)
        {
            foreach (var deck in Decks())
                foreach (Transform man in deck)
                {
                    var bones = man.GetComponentsInChildren<Transform>();
                    w.Write($"{name}|{man.name}|bones"); w.Write(bones.Length * 7);
                    foreach (var b in bones) { Vector3 p = b.position; Quaternion q = b.rotation; w.Write(p.x); w.Write(p.y); w.Write(p.z); w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
                }
            foreach (var k in kinds) Matrices(w, $"{name}|{k.name}|shadow", new List<Matrix4x4>((Matrix4x4[])Get(Get(k.men, "shadows"), "buffer")));
            var gear = Get(kinds[0].men, "gear");
            if (gear == null) return;
            var rods = (IList)Get(gear, "rods");
            for (int i = 0; i < rods.Count; i++) Matrices(w, $"{name}|gunners|gear{i}", (List<Matrix4x4>)rods[i]);
        }

        static void Matrices(BinaryWriter w, string name, List<Matrix4x4> list)
        {
            w.Write(name); w.Write(list.Count * 12);
            foreach (var m in list) for (int c = 0; c < 4; c++) for (int r = 0; r < 3; r++) w.Write(m[r, c]);
        }

        static object Get(object of, string field) => of.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(of);
    }
}
