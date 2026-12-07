using System.Collections.Generic;
using System.IO;
using SailingGame.Ship;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Turns the frigate model's furled sails into a working rig (editor, at scene build time):
    /// - yards are found from their wood, cut out of the model and get a pivot (they can be braced);
    /// - each furled bundle (with its gaskets) is cut out into its own object (it shrinks as the sail is set);
    /// - square sails hang from a yard down to the next yard below (or above the deck for the lowest one);
    /// - fore-and-aft sails: jibs (bowsprit), staysails (on the stays between masts), spanker (gaff).
    /// Works in the ship's local space: +Y up, length along Z, "forward" = +Z * bowSign.
    /// </summary>
    public static partial class SailRigBuilder
    {
        const string MeshesPath = "Assets/_Project/Art/Ships/AleksandrFrigate/Generated/Rig.asset";
        const string OldMeshesPath = "Assets/_Project/Art/Ships/AleksandrFrigate/Generated/FurledSails.asset";
        const string CanvasTexturePath = "Assets/_Project/Art/Ships/SailCanvas.png";
        const string CanvasMaterialPath = "Assets/_Project/Materials/SailCanvas.mat";

        const string SailMaterial = "Sail";
        const string YardWoodMaterial = "WoodDark";
        const string GasketMaterial = "Rope_02.002";   // the small ropes tied around furled sails
        const float Cell = 0.5f;
        // Lowest square sail: its foot stays this far above anything on deck under it
        const float CourseClearance = 1.0f;
        const float MinCourseFootAboveDeck = 2.0f;
        const float MinSailHeight = 2.5f;

        class Source
        {
            public MeshFilter filter;
            public Mesh mesh;
            public Material material;
            public string matName;
            public Vector3[] local;
            public Vector3[] normals;
            public Vector4[] tangents;
            public Vector2[] uv;
            public int[] tris;
            public bool[] removed;      // per triangle
            public Matrix4x4 toShip;    // mesh space -> ship local
            public List<Island> islands = new List<Island>();
        }

        class Island
        {
            public Source src;
            public List<int> triStarts = new List<int>();
            public Bounds bounds;
            public int vertexCount;
            public bool used;
            public Vector3 Center => bounds.center;
            public Vector3 Size => bounds.size;
        }

        class Yard
        {
            public float xMin = float.MaxValue, xMax = float.MinValue;
            public float y, z;
            public int pieces;
            public Transform pivot;
            public readonly List<Island> parts = new List<Island>();
            public readonly List<Island> bundle = new List<Island>();
            public readonly HashSet<Vector2Int> bundleCells = new HashSet<Vector2Int>();
            public float HalfLength => (xMax - xMin) * 0.5f;
            public Vector3 Center => new Vector3((xMin + xMax) * 0.5f, y, z);
        }

        class Cluster
        {
            public readonly List<Island> islands = new List<Island>();
            public readonly HashSet<Vector2Int> cells = new HashSet<Vector2Int>();
            public int vertexCount;
        }

        static Vector2Int CellOf(Vector3 p) => new Vector2Int(Mathf.FloorToInt(p.y / Cell), Mathf.FloorToInt(p.z / Cell));

        /// <summary>
        /// Where the rudder is in a model that is one solid mesh. Given in the model's own mesh space
        /// (measured from a side view of the stern): the hinge line (front edge of the blade, through the pintles)
        /// and the height of the rudder head. Everything aft of the hinge, close to the centreline, below the head,
        /// made of one of the listed materials, is cut out and turns with the helm.
        /// </summary>
        public class RudderSpec
        {
            public Vector2 hingeBottom;   // (along, up) in mesh space
            public Vector2 hingeTop;      // (along, up) in mesh space
            public float headTop;         // top of the rudder head, "up" in mesh space
            public float halfWidth = 0.45f;
            public string[] materials = { "WoodBrown", "MetalRusty", "Rope_02" };
            // mesh space axes: which component is "along the ship" and which is "up"
            public int alongAxis = 1, upAxis = 2;
        }

        public static void Build(GameObject ship, ShipHull hull, RudderSpec rudderSpec = null, CannonSpec cannonSpec = null)
        {
            var root = ship.transform;
            float bow = hull.bowSign;
            float cx = hull.centerX;

            // ---------- read every mesh of the model, split into islands (connected pieces)
            var sources = new List<Source>();
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>())
            {
                var mr = mf.GetComponent<MeshRenderer>();
                var mesh = mf.sharedMesh;
                if (mesh == null || mr == null || mr.sharedMaterial == null || mesh.subMeshCount != 1) continue;
                Matrix4x4 m = root.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                var raw = mesh.vertices;
                var s = new Source
                {
                    filter = mf, mesh = mesh, material = mr.sharedMaterial, matName = mr.sharedMaterial.name,
                    local = new Vector3[raw.Length], normals = mesh.normals, tangents = mesh.tangents, uv = mesh.uv,
                    tris = mesh.GetTriangles(0),
                };
                s.toShip = m;
                for (int i = 0; i < raw.Length; i++) s.local[i] = m.MultiplyPoint3x4(raw[i]);
                for (int i = 0; i < s.normals.Length; i++) s.normals[i] = m.MultiplyVector(s.normals[i]).normalized;
                for (int i = 0; i < s.tangents.Length; i++)
                {
                    Vector3 t = m.MultiplyVector(s.tangents[i]).normalized;
                    s.tangents[i] = new Vector4(t.x, t.y, t.z, s.tangents[i].w);
                }
                s.removed = new bool[s.tris.Length / 3];
                FindIslands(s, raw);
                sources.Add(s);
            }
            var islands = new List<Island>();
            foreach (var s in sources) islands.AddRange(s.islands);

            bool IsMat(Island i, string name) => i.src.matName.Contains(name);

            // ---------- yards: thin wood pieces lying across the ship, grouped by height and position along the ship
            var yards = new List<Yard>();
            foreach (var isl in islands)
            {
                if (!IsMat(isl, YardWoodMaterial) || isl.Size.y > 0.6f || isl.Size.z > 0.6f || isl.Size.x < 0.8f) continue;
                Vector3 c = isl.Center;
                Yard owner = null;
                foreach (var y in yards)
                    if (Mathf.Abs(y.y - c.y) < 0.7f && Mathf.Abs(y.z - c.z) < 0.7f) { owner = y; break; }
                if (owner == null) { owner = new Yard { y = c.y, z = c.z }; yards.Add(owner); }
                owner.y = (owner.y * owner.pieces + c.y) / (owner.pieces + 1);
                owner.z = (owner.z * owner.pieces + c.z) / (owner.pieces + 1);
                owner.pieces++;
                owner.xMin = Mathf.Min(owner.xMin, isl.bounds.min.x);
                owner.xMax = Mathf.Max(owner.xMax, isl.bounds.max.x);
            }
            yards.RemoveAll(y => y.xMax - y.xMin < 4f || y.y < hull.deckY + 2f);
            if (yards.Count == 0)
            {
                Debug.LogWarning("Rig: no yards found in the model.");
                return;
            }

            // Masts: yards at about the same place along the ship; listed bow to stern, yards top to bottom
            yards.Sort((a, b) => (b.z * bow).CompareTo(a.z * bow));
            var masts = new List<List<Yard>>();
            foreach (var y in yards)
            {
                if (masts.Count == 0 || Mathf.Abs(masts[masts.Count - 1][0].z - y.z) > 2.5f) masts.Add(new List<Yard>());
                masts[masts.Count - 1].Add(y);
            }
            foreach (var mast in masts) mast.Sort((a, b) => b.y.CompareTo(a.y));

            // ---------- furled square sails: sail pieces hanging on / just under a yard
            foreach (var isl in islands)
            {
                if (!IsMat(isl, SailMaterial) || isl.Size.y > 2f || isl.Size.z > 2.5f) continue;
                Vector3 c = isl.Center;
                foreach (var y in yards)
                {
                    if (Mathf.Abs(c.z - y.z) > 1.0f || c.y < y.y - 1.6f || c.y > y.y + 0.6f) continue;
                    if (c.x < y.xMin - 0.6f || c.x > y.xMax + 0.6f) continue;
                    y.bundle.Add(isl);
                    isl.used = true;
                    AddCells(isl, y.bundleCells);
                    break;
                }
            }

            // A few stray scraps of canvas near a bare yard are not a furled sail
            foreach (var y in yards)
            {
                int count = 0;
                foreach (var isl in y.bundle) count += isl.vertexCount;
                if (count >= 2000) continue;
                foreach (var isl in y.bundle) isl.used = false;
                y.bundle.Clear();
                y.bundleCells.Clear();
            }

            // ---------- fore-and-aft furled sails: remaining sail pieces above the deck, grouped by touching cells
            var clusters = ClusterSailIslands(islands, hull.deckY + 0.5f);

            // ---------- gaskets go with their bundle (they disappear when the sail is set)
            foreach (var isl in islands)
            {
                if (isl.used || !IsMat(isl, GasketMaterial) || Mathf.Max(isl.Size.x, Mathf.Max(isl.Size.y, isl.Size.z)) > 8f) continue;
                var cell = CellOf(isl.Center);
                foreach (var y in yards)
                    if (Near(y.bundleCells, cell) && isl.Center.x > y.xMin - 0.5f && isl.Center.x < y.xMax + 0.5f)
                    { y.bundle.Add(isl); isl.used = true; break; }
                if (isl.used) continue;
                foreach (var c in clusters)
                    if (Near(c.cells, cell)) { c.islands.Add(isl); isl.used = true; break; }
            }

            // ---------- the rest of each yard: wood, iron bands, blocks, ropes lying along it
            foreach (var isl in islands)
            {
                if (isl.used || IsMat(isl, SailMaterial) || isl.Size.y > 0.9f || isl.Size.z > 0.9f) continue;
                Vector3 c = isl.Center;
                foreach (var y in yards)
                {
                    if (Mathf.Abs(c.y - y.y) > 0.45f || Mathf.Abs(c.z - y.z) > 0.45f) continue;
                    if (isl.bounds.min.x < y.xMin - 0.3f || isl.bounds.max.x > y.xMax + 0.3f) continue;
                    y.parts.Add(isl);
                    isl.used = true;
                    break;
                }
            }

            // ---------- what hangs at the yardarms (blocks, rope ends) turns with the yard; ropes led to a yardarm
            // stretch to follow it (ShipYardRopes)
            CollectYardarmPieces(islands, yards);
            var yardRopes = FindYardRopes(islands, yards);

            // ---------- build objects
            var generated = new List<Mesh>();
            var rigRoot = new GameObject("Rig").transform;
            rigRoot.SetParent(root, false);
            var sails = new List<ShipSails.Sail>();
            var pivots = new List<Transform>();

            Material sailMaterial = null;
            foreach (var src in sources)
                if (src.matName.Contains(SailMaterial)) { sailMaterial = src.material; break; }

            for (int mi = 0; mi < masts.Count; mi++)
            {
                var mast = masts[mi];
                for (int yi = 0; yi < mast.Count; yi++)
                {
                    var y = mast[yi];
                    string name = $"Mast{mi + 1}_Yard{yi + 1}";
                    var pivot = new GameObject(name).transform;
                    pivot.SetParent(rigRoot, false);
                    pivot.localPosition = y.Center;
                    pivots.Add(pivot);
                    y.pivot = pivot;
                    MakePart(pivot, "Spar", y.parts, Vector3.zero, Quaternion.identity, generated);
                    Transform furled;
                    if (y.bundle.Count > 0)
                    {
                        // Furled bundle: local Z along the yard, so ShipSails can shrink its thickness
                        Vector3 bundleCentre = BoundsOf(y.bundle).center;
                        furled = MakePart(pivot, "Furled", y.bundle, bundleCentre - y.Center,
                            Quaternion.LookRotation(Vector3.right, Vector3.up), generated);
                    }
                    else if (yi > 0 && yi == mast.Count - 1 && sailMaterial != null)
                    {
                        // Bare lowest yard (the mizzen crossjack): the model has no canvas on it,
                        // so it gets a course with a procedural furled roll on top of the yard
                        furled = MakeFurledRoll(pivot, y.HalfLength * 0.85f, sailMaterial, generated);
                    }
                    else continue;

                    var sail = new ShipSails.Sail
                    {
                        name = name, kind = ShipSails.SailKind.Square, frame = pivot, furled = furled,
                        p0 = new Vector3(0f, -0.15f, 0f),
                        w0 = y.HalfLength * 0.95f,
                    };
                    if (yi + 1 < mast.Count)
                    {
                        // Foot stretched along the next yard down (wider than this one)
                        var below = mast[yi + 1];
                        sail.p1 = below.Center - y.Center + new Vector3(0f, 0.15f, 0f);
                        sail.w1 = below.HalfLength * 0.95f;
                        sail.footBelly = 0.3f;
                    }
                    else
                    {
                        // Lowest sail (course): ends above everything on deck under it
                        float foot = CourseFoot(sources, y, hull);
                        sail.p1 = new Vector3(0f, foot - y.y, 0f);
                        sail.w1 = y.HalfLength;
                        sail.footBelly = 0.8f;
                    }
                    if (sail.p0.y - sail.p1.y < MinSailHeight)
                    {
                        Debug.Log($"Rig: {name} has no room for a sail, it stays furled.");
                        continue;
                    }
                    sails.Add(sail);
                    Debug.Log($"Rig: square sail {name}: yard {y.HalfLength * 2f:F1} m at height {y.y:F1}, " +
                              $"sail {sail.p0.y - sail.p1.y:F1} m tall, foot {sail.w1 * 2f:F1} m wide");
                }
            }

            // Fore-and-aft sails
            float foreF = masts[0][0].z * bow;
            float aftF = masts[masts.Count - 1][0].z * bow;
            var mastFs = new List<float>();
            foreach (var mast in masts) mastFs.Add(mast[0].z * bow);
            int jibs = 0, stays = 0;
            foreach (var c in clusters)
            {
                var pts = new List<Vector2>(); // (forward, height)
                float xMin = float.MaxValue, xMax = float.MinValue;
                foreach (var isl in c.islands)
                {
                    if (!IsMat(isl, SailMaterial)) continue;
                    foreach (int v in IslandVertices(isl))
                    {
                        Vector3 p = isl.src.local[v];
                        pts.Add(new Vector2(p.z * bow, p.y));
                        xMin = Mathf.Min(xMin, p.x); xMax = Mathf.Max(xMax, p.x);
                    }
                }
                if (pts.Count == 0 || xMax - xMin > 4f) continue;
                Vector2 mean = Vector2.zero;
                foreach (var p in pts) mean += p;
                mean /= pts.Count;

                Vector3 ToLocal(Vector2 fh) => new Vector3(cx, fh.y, fh.x * bow);
                var bundleBounds = BoundsOf(c.islands);

                if (mean.x > foreF + 1f)
                {
                    // Jibs, furled along the bowsprit. Tack at its outer end; heads high on the foremast.
                    Vector2 tip = pts[0], heel = pts[0];
                    foreach (var p in pts) { if (p.x > tip.x) tip = p; if (p.x < heel.x) heel = p; }
                    var fore = masts[0];
                    var furled = MakePart(rigRoot, "Furled_Jibs", c.islands, bundleBounds.center,
                        Quaternion.LookRotation(ToLocal(tip) - ToLocal(heel), Vector3.up), generated);
                    // Inner jib to the second-highest yard's height, flying jib to the top
                    for (int k = 0; k < 2; k++)
                    {
                        Vector2 tack = k == 0 ? Vector2.Lerp(tip, heel, 0.3f) : tip;
                        float headH = (k == 0 ? fore[Mathf.Min(1, fore.Count - 1)].y : fore[0].y) + 1f;
                        Vector2 mastTop = new Vector2(foreF + 0.5f, headH);
                        Vector2 head = Vector2.Lerp(tack, mastTop, 0.85f);
                        Vector2 clew = new Vector2(Mathf.Lerp(tack.x, head.x, 0.7f), tack.y + 0.15f * (head.y - tack.y) + 0.5f);
                        sails.Add(new ShipSails.Sail
                        {
                            name = k == 0 ? "Jib" : "FlyingJib", kind = ShipSails.SailKind.Staysail,
                            furled = k == 0 ? furled : null,
                            p0 = ToLocal(tack), p1 = ToLocal(head), p2 = ToLocal(clew),
                        });
                        jibs++;
                    }
                }
                else if (mean.x < aftF - 0.5f)
                {
                    // Spanker: brailed in to the mizzen mast and along the gaff
                    float mastF = float.MinValue;
                    foreach (var p in pts) mastF = Mathf.Max(mastF, p.x);
                    float tackH = float.MaxValue, throatH = float.MinValue;
                    Vector2 peak = pts[0];
                    foreach (var p in pts)
                    {
                        if (p.x > mastF - 1.2f) { tackH = Mathf.Min(tackH, p.y); throatH = Mathf.Max(throatH, p.y); }
                        if (p.x < peak.x) peak = p;
                    }
                    var furled = MakePart(rigRoot, "Furled_Spanker", c.islands, bundleBounds.center,
                        Quaternion.LookRotation(Vector3.up, Vector3.forward), generated);
                    sails.Add(new ShipSails.Sail
                    {
                        name = "Spanker", kind = ShipSails.SailKind.Gaff, furled = furled,
                        p0 = ToLocal(new Vector2(mastF, tackH)), p1 = ToLocal(new Vector2(mastF, throatH)),
                        p2 = ToLocal(peak), p3 = ToLocal(new Vector2(peak.x - 1.5f, tackH + 0.5f)),
                    });
                }
                else
                {
                    // Staysail, furled along its stay: the stay is the bundle's main direction, extended to the next mast
                    Vector2 dir = PrincipalAxis(pts, mean);
                    if (dir.y < 0f) dir = -dir; // pointing up the stay
                    float tMin = float.MaxValue, tMax = float.MinValue;
                    foreach (var p in pts) { float t = Vector2.Dot(p - mean, dir); tMin = Mathf.Min(tMin, t); tMax = Mathf.Max(tMax, t); }
                    Vector2 a = mean + dir * tMin;
                    float side = Mathf.Sign(dir.x);
                    float mastF = float.NaN;
                    foreach (float f in mastFs)
                        if ((f - a.x) * side > (tMax - tMin) * Mathf.Abs(dir.x) - 0.5f && (float.IsNaN(mastF) || Mathf.Abs(f - a.x) < Mathf.Abs(mastF - a.x)))
                            mastF = f;
                    if (float.IsNaN(mastF) || Mathf.Abs(dir.x) < 0.1f) continue;
                    float tEnd = (mastF - side * 0.4f - a.x) / dir.x;
                    Vector2 stayTop = a + dir * tEnd;
                    Vector2 head = Vector2.Lerp(a, stayTop, 0.82f);
                    Vector2 clew = new Vector2(Mathf.Lerp(a.x, head.x, 0.9f), a.y + 0.18f * (head.y - a.y));
                    var furled = MakePart(rigRoot, $"Furled_Staysail{stays + 1}", c.islands, bundleBounds.center,
                        Quaternion.LookRotation(ToLocal(head) - ToLocal(a), Vector3.right), generated);
                    sails.Add(new ShipSails.Sail
                    {
                        name = $"Staysail{++stays}", kind = ShipSails.SailKind.Staysail, furled = furled,
                        p0 = ToLocal(a), p1 = ToLocal(head), p2 = ToLocal(clew),
                    });
                }
            }

            // ---------- rudder: cut out by triangles (the blade touches the sternpost along the hinge)
            if (rudderSpec != null && sources.Count > 0) BuildRudder(ship, hull, sources, rudderSpec, generated);

            // ---------- cannons: barrel + carriage of every gun become one object that can recoil
            BuildCannons(ship, hull, islands, cannonSpec ?? new CannonSpec(), generated);

            // ---------- masts: cut above the deck, so they can be shot away (the yards move under them)
            BuildMasts(ship, hull, islands, masts, pivots, rigRoot, generated, yardRopes);

            // ---------- the model without the cut-out pieces
            foreach (var s in sources)
            {
                foreach (var isl in s.islands)
                    if (isl.used) foreach (int t in isl.triStarts) s.removed[t / 3] = true;
                if (System.Array.IndexOf(s.removed, true) < 0) continue;
                var keep = new List<int>(s.tris.Length);
                for (int t = 0; t < s.tris.Length; t += 3)
                    if (!s.removed[t / 3]) { keep.Add(s.tris[t]); keep.Add(s.tris[t + 1]); keep.Add(s.tris[t + 2]); }
                var rest = Object.Instantiate(s.mesh);
                rest.name = s.mesh.name + "_Rigless";
                rest.SetTriangles(keep, 0);
                generated.Add(rest);
                s.filter.sharedMesh = rest;
            }

            var comp = ship.AddComponent<ShipSails>();
            comp.sails = sails.ToArray();
            comp.yards = pivots.ToArray();
            comp.canvasMaterial = CreateCanvasMaterial();

            string dir2 = Path.GetDirectoryName(MeshesPath).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(dir2))
                AssetDatabase.CreateFolder(Path.GetDirectoryName(dir2).Replace('\\', '/'), Path.GetFileName(dir2));
            AssetDatabase.DeleteAsset(OldMeshesPath);
            AssetDatabase.DeleteAsset(MeshesPath);
            AssetDatabase.CreateAsset(generated[0], MeshesPath);
            for (int i = 1; i < generated.Count; i++) AssetDatabase.AddObjectToAsset(generated[i], MeshesPath);
            AssetDatabase.SaveAssets();
            Debug.Log($"Rig: {masts.Count} masts, {yards.Count} yards, {sails.Count} sails " +
                      $"({jibs} jibs, {stays} staysails), {clusters.Count} fore-and-aft bundles.");
        }

        static void BuildRudder(GameObject ship, ShipHull hull, List<Source> sources, RudderSpec spec, List<Mesh> generated)
        {
            Vector3 MeshPoint(Vector2 alongUp)
            {
                var v = Vector3.zero;
                v[spec.alongAxis] = alongUp.x;
                v[spec.upAxis] = alongUp.y;
                return v;
            }
            Matrix4x4 m = sources[0].toShip;
            Vector3 bottom = m.MultiplyPoint3x4(MeshPoint(spec.hingeBottom));
            Vector3 top = m.MultiplyPoint3x4(MeshPoint(spec.hingeTop));
            bottom.x = top.x = hull.centerX;
            float headTop = m.MultiplyPoint3x4(MeshPoint(new Vector2(spec.hingeTop.x, spec.headTop))).y;
            Vector3 axis = (top - bottom).normalized;
            Vector3 aft = new Vector3(0f, 0f, -hull.bowSign);
            // Unit vector across the hinge line pointing aft (perpendicular to the hinge, in the centre plane)
            Vector3 aftOfHinge = (aft - axis * Vector3.Dot(aft, axis)).normalized;

            var parts = new List<Island>();
            int count = 0;
            foreach (var s in sources)
            {
                bool wanted = false;
                foreach (var name in spec.materials) wanted |= s.matName.Contains(name);
                if (!wanted) continue;
                var isl = new Island { src = s };
                for (int t = 0; t < s.tris.Length; t += 3)
                {
                    if (s.removed[t / 3]) continue;
                    Vector3 c = (s.local[s.tris[t]] + s.local[s.tris[t + 1]] + s.local[s.tris[t + 2]]) / 3f;
                    if (Mathf.Abs(c.x - hull.centerX) > spec.halfWidth || c.y > headTop) continue;
                    if (Vector3.Dot(c - bottom, aftOfHinge) < 0.01f) continue;      // forward of the hinge: sternpost
                    if (Vector3.Dot(c - bottom, aft) > 4f) continue;                // far astern: not the rudder
                    isl.triStarts.Add(t);
                    s.removed[t / 3] = true;
                    count++;
                }
                if (isl.triStarts.Count > 0) parts.Add(isl);
            }
            if (parts.Count == 0)
            {
                Debug.LogWarning("Rudder: nothing found aft of the hinge line.");
                return;
            }

            // Pivot on the hinge, local Y along the hinge: the rudder turns about its local Y
            var pivot = new GameObject("Rudder").transform;
            pivot.SetParent(ship.transform, false);
            pivot.localPosition = (bottom + top) * 0.5f;
            pivot.localRotation = Quaternion.LookRotation(Vector3.Cross(Vector3.right, axis), axis);
            MakePart(pivot, "Blade", parts, Vector3.zero, Quaternion.identity, generated);
            var rudder = ship.GetComponent<ShipRudder>();
            if (rudder == null) rudder = ship.AddComponent<ShipRudder>();
            rudder.pivot = pivot;
            Debug.Log($"Rudder: {count} triangles cut out, hinge {Vector3.Distance(bottom, top):F1} m.");
        }

        // ------------------------------------------------------------------ helpers

        static void FindIslands(Source s, Vector3[] raw)
        {
            int n = raw.Length;
            var parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;
            int Find(int a)
            {
                while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; }
                return a;
            }
            void Union(int a, int b)
            {
                a = Find(a); b = Find(b);
                if (a != b) parent[b] = a;
            }
            for (int t = 0; t < s.tris.Length; t += 3) { Union(s.tris[t], s.tris[t + 1]); Union(s.tris[t], s.tris[t + 2]); }
            // Vertices split at UV seams sit at exactly the same position: same piece
            var byPos = new Dictionary<Vector3, int>(n);
            for (int i = 0; i < n; i++)
            {
                if (byPos.TryGetValue(raw[i], out int other)) Union(other, i);
                else byPos[raw[i]] = i;
            }
            var map = new Dictionary<int, Island>();
            for (int t = 0; t < s.tris.Length; t += 3)
            {
                int r = Find(s.tris[t]);
                if (!map.TryGetValue(r, out var isl))
                {
                    isl = new Island { src = s, bounds = new Bounds(s.local[s.tris[t]], Vector3.zero) };
                    map[r] = isl;
                    s.islands.Add(isl);
                }
                isl.triStarts.Add(t);
            }
            foreach (var isl in s.islands)
            {
                var b = isl.bounds;
                int count = 0;
                foreach (int v in IslandVertices(isl)) { b.Encapsulate(s.local[v]); count++; }
                isl.bounds = b;
                isl.vertexCount = count;
            }
        }

        static IEnumerable<int> IslandVertices(Island isl)
        {
            var seen = new HashSet<int>();
            foreach (int t in isl.triStarts)
                for (int j = 0; j < 3; j++)
                {
                    int v = isl.src.tris[t + j];
                    if (seen.Add(v)) yield return v;
                }
        }

        static void AddCells(Island isl, HashSet<Vector2Int> cells)
        {
            foreach (int v in IslandVertices(isl)) cells.Add(CellOf(isl.src.local[v]));
        }

        static bool Near(HashSet<Vector2Int> cells, Vector2Int c)
        {
            for (int a = -1; a <= 1; a++)
            for (int b = -1; b <= 1; b++)
                if (cells.Contains(new Vector2Int(c.x + a, c.y + b))) return true;
            return false;
        }

        static List<Cluster> ClusterSailIslands(List<Island> islands, float minHeight)
        {
            var list = new List<Island>();
            foreach (var isl in islands)
                if (!isl.used && isl.src.matName.Contains(SailMaterial) && isl.Center.y > minHeight && isl.Size.x < 4f) list.Add(isl);
            var parent = new int[list.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            int Find(int a) { while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; } return a; }
            var owner = new Dictionary<Vector2Int, int>();
            for (int i = 0; i < list.Count; i++)
                foreach (int v in IslandVertices(list[i]))
                {
                    var c = CellOf(list[i].src.local[v]);
                    if (owner.TryGetValue(c, out int o)) { int a = Find(o), b = Find(i); if (a != b) parent[b] = a; }
                    else owner[c] = i;
                }
            var byRoot = new Dictionary<int, Cluster>();
            for (int i = 0; i < list.Count; i++)
            {
                int r = Find(i);
                if (!byRoot.TryGetValue(r, out var cl)) byRoot[r] = cl = new Cluster();
                cl.islands.Add(list[i]);
                cl.vertexCount += list[i].vertexCount;
                AddCells(list[i], cl.cells);
            }
            var result = new List<Cluster>();
            foreach (var cl in byRoot.Values)
                if (cl.vertexCount >= 1500)
                {
                    foreach (var isl in cl.islands) isl.used = true;
                    result.Add(cl);
                }
            return result;
        }

        static Vector2 PrincipalAxis(List<Vector2> pts, Vector2 mean)
        {
            float xx = 0f, xy = 0f, yy = 0f;
            foreach (var p in pts) { var d = p - mean; xx += d.x * d.x; xy += d.x * d.y; yy += d.y * d.y; }
            float angle = 0.5f * Mathf.Atan2(2f * xy, xx - yy);
            return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        }

        static Bounds BoundsOf(List<Island> list)
        {
            var b = list[0].bounds;
            foreach (var isl in list) b.Encapsulate(isl.bounds);
            return b;
        }

        /// <summary>Highest point of the ship under a lowest yard (no masts, ropes, sails) + clearance.</summary>
        static float CourseFoot(List<Source> sources, Yard y, ShipHull hull)
        {
            float top = hull.deckY + MinCourseFootAboveDeck - CourseClearance;
            Vector2 centre = new Vector2(y.Center.x, y.z);
            float r = y.HalfLength;
            foreach (var s in sources)
            {
                string n = s.matName;
                if (n.Contains(SailMaterial) || n.Contains("Rope") || n.Contains("Flag") || n.Contains("Lantern") || n.Contains("Glass")) continue;
                foreach (var isl in s.islands)
                {
                    if (isl.used || isl.Size.y > 8f) continue;    // masts and other tall spars
                    if (isl.bounds.min.y > y.y - 1.5f) continue;
                    // Only things standing on the decks: rigging hardware hanging in the air (blocks, hooks) doesn't count
                    if (isl.bounds.min.y > hull.deckY + 3f) continue;
                    foreach (int v in IslandVertices(isl))
                    {
                        Vector3 p = s.local[v];
                        if (p.y > y.y - 1.5f || p.y <= top) continue;
                        float d = Vector2.Distance(new Vector2(p.x, p.z), centre);
                        if (d > r || d < 1.0f) continue;
                        top = p.y;
                    }
                }
            }
            return top + CourseClearance;
        }

        /// <summary>Moves a set of islands into a new child object (multi-material mesh), vertices relative to it.</summary>
        /// <summary>A rolled-up sail lying on top of a yard: a cylinder along local Z, thinner at the ends.</summary>
        static Transform MakeFurledRoll(Transform parent, float halfLength, Material material, List<Mesh> generated)
        {
            const int segments = 24, sides = 10;
            const float radius = 0.26f;
            var go = new GameObject("Furled");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 0.24f, 0f);
            go.transform.localRotation = Quaternion.LookRotation(Vector3.right, Vector3.up);

            var pos = new List<Vector3>();
            var nrm = new List<Vector3>();
            var uv = new List<Vector2>();
            var tris = new List<int>();
            for (int i = 0; i <= segments; i++)
            {
                float t = (float)i / segments;
                float z = Mathf.Lerp(-halfLength, halfLength, t);
                float r = radius * (0.35f + 0.65f * Mathf.Sin(Mathf.PI * t));
                for (int j = 0; j <= sides; j++)
                {
                    float a = j * Mathf.PI * 2f / sides;
                    var n = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                    pos.Add(n * r + new Vector3(0f, 0f, z));
                    nrm.Add(n);
                    uv.Add(new Vector2(z, a));
                }
            }
            int row = sides + 1;
            for (int i = 0; i < segments; i++)
                for (int j = 0; j < sides; j++)
                {
                    int a = i * row + j, b = a + row;
                    tris.Add(a); tris.Add(a + 1); tris.Add(b);
                    tris.Add(b); tris.Add(a + 1); tris.Add(b + 1);
                }
            var mesh = new Mesh { name = parent.name + "_FurledRoll" };
            mesh.SetVertices(pos);
            mesh.SetNormals(nrm);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            generated.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            return go.transform;
        }

        static Transform MakePart(Transform parent, string name, List<Island> parts, Vector3 localPos, Quaternion localRot, List<Mesh> generated)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            if (parts.Count == 0) return go.transform;

            // ship local -> this object's local
            Matrix4x4 shipToObj = (parent.GetComponentInParent<ShipHull>().transform.worldToLocalMatrix * go.transform.localToWorldMatrix).inverse;
            var byMat = new Dictionary<Material, List<Island>>();
            foreach (var isl in parts)
            {
                if (!byMat.TryGetValue(isl.src.material, out var l)) byMat[isl.src.material] = l = new List<Island>();
                l.Add(isl);
            }
            var pos = new List<Vector3>();
            var nrm = new List<Vector3>();
            var tan = new List<Vector4>();
            var uv = new List<Vector2>();
            var subs = new List<List<int>>();
            var mats = new List<Material>();
            bool allTangents = true;
            foreach (var kv in byMat)
            {
                var tris = new List<int>();
                foreach (var isl in kv.Value)
                {
                    var s = isl.src;
                    var remap = new Dictionary<int, int>();
                    if (s.tangents.Length != s.local.Length) allTangents = false;
                    foreach (int t in isl.triStarts)
                        for (int j = 0; j < 3; j++)
                        {
                            int v = s.tris[t + j];
                            if (!remap.TryGetValue(v, out int nv))
                            {
                                nv = pos.Count;
                                remap[v] = nv;
                                pos.Add(shipToObj.MultiplyPoint3x4(s.local[v]));
                                nrm.Add(s.normals.Length > v ? shipToObj.MultiplyVector(s.normals[v]).normalized : Vector3.up);
                                if (s.tangents.Length > v)
                                {
                                    Vector3 tt = shipToObj.MultiplyVector(s.tangents[v]).normalized;
                                    tan.Add(new Vector4(tt.x, tt.y, tt.z, s.tangents[v].w));
                                }
                                uv.Add(s.uv.Length > v ? s.uv[v] : Vector2.zero);
                            }
                            tris.Add(nv);
                        }
                }
                subs.Add(tris);
                mats.Add(kv.Key);
            }
            var mesh = new Mesh { name = parent.name + "_" + name, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(pos);
            mesh.SetNormals(nrm);
            if (allTangents && tan.Count == pos.Count) mesh.SetTangents(tan);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = subs.Count;
            for (int i = 0; i < subs.Count; i++) mesh.SetTriangles(subs[i], i);
            mesh.RecalculateBounds();
            generated.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = mats.ToArray();
            return go.transform;
        }

        /// <summary>Sailcloth material (SailingGame/SailCanvas): panels, seams, light through the cloth, wrinkles.</summary>
        internal static Material CreateCanvasMaterial()
        {
            AssetDatabase.DeleteAsset(CanvasMaterialPath);
            AssetDatabase.DeleteAsset(CanvasTexturePath); // the old tiled texture: the shader draws the canvas itself
            var shader = Shader.Find("SailingGame/SailCanvas");
            if (shader == null)
            {
                Debug.LogError("Rig: shader 'SailingGame/SailCanvas' not found.");
                shader = Shader.Find("Universal Render Pipeline/Lit");
            }
            var mat = new Material(shader);
            // The weave of real linen (CC0 detail pack, same array as the hull's detail)
            var cloth = ShipSurfaceBuilder.DetailArray();
            if (cloth != null && mat.HasProperty("_ClothArray"))
            {
                mat.SetTexture("_ClothArray", cloth);
                mat.SetFloat("_ClothSlice", ShipSurfaceBuilder.Canvas);
            }
            AssetDatabase.CreateAsset(mat, CanvasMaterialPath);
            return mat;
        }
    }
}
