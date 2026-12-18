using System.Collections.Generic;
using System.IO;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Finds where the ropes of every ship of the game scene lead (<see cref="SailRopeLeads"/>) on her model: sail corners
    /// to the top of the rail, braces to the surface of the mast. Run after adding a ship or changing her model or rig:
    /// menu SailingGame → Find Sail Rope Leads (the game scene open), or -executeMethod … SailRopeLeadsBuilder.Batch.
    /// </summary>
    public static class SailRopeLeadsBuilder
    {
        const string OutputPath = "Assets/_Project/Data/Resources/" + SailRopeLeads.ResourceName + ".json";

        struct Tri { public Vector3 a, b, c; public string name; }

        public static void Batch()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            Build();
        }

        [MenuItem("SailingGame/Find Sail Rope Leads")]
        public static void Build()
        {
            var file = new SailRopeLeads.File();
            foreach (var hull in Object.FindObjectsByType<ShipHull>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
            {
                var sails = hull.GetComponent<ShipSails>();
                if (sails == null) continue;
                string key = SailRopeLeads.KeyOf(hull, sails);
                if (file.ships.Exists(s => s.key == key)) continue;
                file.ships.Add(new Finder(hull, sails).Find(key));
            }
            file.ships.Sort((a, b) => string.CompareOrdinal(a.key, b.key));
            Directory.CreateDirectory(Path.GetDirectoryName(OutputPath));
            File.WriteAllText(OutputPath, JsonUtility.ToJson(file, true) + "\n");
            AssetDatabase.ImportAsset(OutputPath);
            Debug.Log($"[RopeLeads] {file.ships.Count} ship models -> {OutputPath}");
        }

        class Finder
        {
            readonly ShipHull hull;
            readonly ShipSails sails;
            readonly float bow;
            readonly List<Tri> body = new List<Tri>();      // hull, rails, deck
            readonly List<Tri> masts = new List<Tri>();     // masts, tops (what stands under "Rig")
            float beam;

            public Finder(ShipHull hull, ShipSails sails)
            {
                this.hull = hull;
                this.sails = sails;
                bow = hull.bowSign;
                foreach (float w in hull.halfWidths) beam = Mathf.Max(beam, w);
                var skip = new[] { "Rope", "Running", "Rigging", "Shroud", "Stays", "Furled", "_LOD", "ShadowLod", "CapstanBars", "Blade", "Spar", "Yard", "Boom", "Gaff" };
                foreach (var mf in hull.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null || System.Array.Exists(skip, s => mf.name.Contains(s))) continue;
                    bool rig = false, gun = false;
                    for (var t = mf.transform; t != null && t != hull.transform; t = t.parent)
                    {
                        if (t.name == "Rig") rig = true;
                        if (t.name == "Cannons") gun = true;
                    }
                    if (gun) continue;
                    var mats = mf.TryGetComponent<MeshRenderer>(out var mr) ? mr.sharedMaterials : new Material[0];
                    Matrix4x4 m = hull.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                    var v = mf.sharedMesh.vertices;
                    for (int i = 0; i < v.Length; i++) v[i] = m.MultiplyPoint3x4(v[i]);
                    for (int s = 0; s < mf.sharedMesh.subMeshCount; s++)
                    {
                        string mat = s < mats.Length && mats[s] != null ? mats[s].name : "";
                        if (mat.Contains("Rope") || mat.Contains("Sail") || mat.Contains("Glass") || mat == "Iron") continue;   // Iron: anchors, guns
                        var idx = mf.sharedMesh.GetTriangles(s);
                        var into = rig ? masts : body;
                        for (int i = 0; i < idx.Length; i += 3)
                            into.Add(new Tri { a = v[idx[i]], b = v[idx[i + 1]], c = v[idx[i + 2]], name = mf.name + "/" + mat });
                    }
                }
            }

            public SailRopeLeads.ShipLeads Find(string key)
            {
                Debug.Log($"[RopeLeads] {hull.name}: {key}; {body.Count} triangles of hull, {masts.Count} of masts");
                var feet = ShroudFeet();
                var corners = new List<SailRopeLeads.Corner>();
                for (int i = 0; i < sails.sails.Length; i++) AddCorners(i, feet, corners);
                return new SailRopeLeads.ShipLeads { key = key, corners = corners.ToArray(), braces = Braces(), masts = Masts() };
            }

            void AddCorners(int i, List<float> feet, List<SailRopeLeads.Corner> list)
            {
                var s = sails.sails[i];
                if (s.kind == ShipSails.SailKind.Staysail)
                {
                    // Down to the side a little aft of the clew, well short of the square sails on the mast behind; not out on the beakhead
                    float gap = 12f;
                    foreach (var y in sails.yards)
                    {
                        float behind = (s.p2.z - hull.transform.InverseTransformPoint(y.position).z) * bow;
                        if (behind > 0.5f) gap = Mathf.Min(gap, behind);
                    }
                    float z = s.p2.z - bow * 0.3f * gap;
                    for (int k = 0; k < 200 && hull.HalfWidthAt(z) < 0.75f * beam; k++) z += (z > (hull.zMin + hull.zMax) * 0.5f ? -0.1f : 0.1f);
                    if (Rail(s.name, z, 1, out var right) && Rail(s.name, z, -1, out var left))
                    {
                        list.Add(new SailRopeLeads.Corner { sail = i, kind = SailRopeLeads.Kind.Lee, radius = 0.035f, end = right, other = left });
                        Vector3 swing = Vector3.right * (0.5f * Vector3.Cross(s.p2 - s.p0, (s.p1 - s.p0).normalized).magnitude);
                        CheckPath(s.name + " x+", s.p2 + swing, right);
                        CheckPath(s.name + " x-", s.p2 - swing, left);
                    }
                    return;
                }
                if (s.kind == ShipSails.SailKind.Gaff)
                {
                    Vector3 clew = s.frame == null ? s.p3 :
                        hull.transform.InverseTransformPoint(s.frame.TransformPoint(s.p3));
                    // Straight down to the deck; a clew on a boom needs none
                    if (OnBoom(clew)) { Debug.Log($"[RopeLeads]   {s.name}: its clew is on a boom, no rope"); return; }
                    // A clew out over the stern: to the taffrail (the aftmost of her under it, above the deck)
                    for (int k = 0; k < 80; k++)
                    {
                        float z = clew.z + bow * 0.1f * k;
                        if (!Top(body, hull.centerX, z, clew.y - 0.5f, out float y, out string on) || y < hull.deckY) continue;
                        Vector3 at = new Vector3(hull.centerX, y, z);
                        list.Add(new SailRopeLeads.Corner { sail = i, kind = SailRopeLeads.Kind.Deck, radius = 0.035f, end = at });
                        Debug.Log($"[RopeLeads]   {s.name}: {at.ToString("F2")} on {on}; its clew {clew.ToString("F2")}");
                        CheckPath(s.name, clew, at);
                        return;
                    }
                    Debug.LogWarning($"[RopeLeads]   {s.name}: no deck under its clew, no rope");
                    return;
                }
                if (s.footBelly <= 0.5f) { AddYardSheets(i, list); return; }
                float sz = hull.transform.InverseTransformPoint(s.frame.TransformPoint(s.p1)).z;
                float aft = sz - bow * 0.5f * s.w1, best = float.MaxValue;
                foreach (float f in feet)
                {
                    float d = (sz - f) * bow;
                    if (d > 1f && d < best && d < 14f) { best = d; aft = f; }
                }
                float fore = sz + bow * 0.4f * s.w1;
                for (int k = 0; k < 200 && hull.HalfWidthAt(fore) < 0.6f * beam; k++) fore -= bow * 0.1f;
                for (int side = -1; side <= 1; side += 2)
                    if (Rail(s.name + " sheet", aft, side, out var sheet) && Rail(s.name + " tack", fore, side, out var tack))
                    {
                        // Before the wind the sheet holds it; braced round 45° forward, the tack
                        Vector3 clew = s.p1 + new Vector3(side * 0.85f * s.w1, -1f, 0f);
                        Vector3 mast = hull.transform.InverseTransformPoint(s.frame.position);
                        Vector3 square = hull.transform.InverseTransformPoint(s.frame.TransformPoint(clew));
                        CheckPath($"{s.name} sheet {side}", square, sheet);
                        CheckPath($"{s.name} tack {side}", mast + Quaternion.Euler(0f, -side * bow * 45f, 0f) * (square - mast), tack);
                        list.Add(new SailRopeLeads.Corner
                        {
                            sail = i, side = side, kind = SailRopeLeads.Kind.Course,
                            radius = Mathf.Clamp(s.w1 * 0.0035f, 0.03f, 0.055f), end = sheet, other = tack,
                        });
                    }
            }

            /// <summary>An upper square sail's sheets: from its clews to the yard below, on the spar itself.</summary>
            void AddYardSheets(int i, List<SailRopeLeads.Corner> list)
            {
                var s = sails.sails[i];
                Vector3 own = hull.transform.InverseTransformPoint(s.frame.position);
                Transform below = null;
                float gap = float.MaxValue;
                foreach (var y in sails.yards)
                {
                    Vector3 c = hull.transform.InverseTransformPoint(y.position);
                    if (Mathf.Abs(c.z - own.z) > 3f || own.y - c.y < 1f || own.y - c.y >= gap) continue;
                    gap = own.y - c.y;
                    below = y;
                }
                if (below == null) { Debug.LogWarning($"[RopeLeads]   {s.name}: no yard below, no sheets"); return; }
                var spar = new List<Tri>();
                foreach (var mf in below.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null || mf.name.Contains("Furled") || mf.name.Contains("Rope") || mf.name.Contains("Sail") || mf.name.Contains("_LOD")) continue;
                    Matrix4x4 m = s.frame.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                    var v = mf.sharedMesh.vertices;
                    for (int k = 0; k < v.Length; k++) v[k] = m.MultiplyPoint3x4(v[k]);
                    var idx = mf.sharedMesh.triangles;
                    for (int k = 0; k < idx.Length; k += 3) spar.Add(new Tri { a = v[idx[k]], b = v[idx[k + 1]], c = v[idx[k + 2]], name = mf.name });
                }
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 clew = s.p1 + new Vector3(side * s.w1, 0f, 0f);
                    Vector3 at = Closest(spar, clew, out string on);
                    Debug.Log($"[RopeLeads]   {s.name} sheet {side}: {clew.ToString("F2")} to {at.ToString("F2")} on {on}, {Vector3.Distance(clew, at):F2} m");
                    list.Add(new SailRopeLeads.Corner { sail = i, side = side, kind = SailRopeLeads.Kind.Yard, radius = Mathf.Clamp(s.w1 * 0.0035f, 0.03f, 0.055f) * 0.8f, end = at });
                }
            }

            /// <summary>Warns of a rope that goes through the ship on its way (its last 0.3 m aside).</summary>
            void CheckPath(string what, Vector3 from, Vector3 to)
            {
                Vector3 dir = to - from;
                float length = dir.magnitude, first = float.MaxValue;
                string on = "";
                foreach (var list in new[] { body, masts })
                foreach (var t in list)
                {
                    Vector3 e1 = t.b - t.a, e2 = t.c - t.a, p = Vector3.Cross(dir, e2);
                    float det = Vector3.Dot(e1, p);
                    if (Mathf.Abs(det) < 1e-9f) continue;
                    Vector3 s = from - t.a, q = Vector3.Cross(s, e1);
                    float u = Vector3.Dot(s, p) / det, v = Vector3.Dot(dir, q) / det, h = Vector3.Dot(e2, q) / det;
                    if (u < 0f || v < 0f || u + v > 1f || h < 0f || h * length > length - 0.3f || h > first) continue;
                    first = h;
                    on = t.name;
                }
                if (first <= 1f) Debug.LogWarning($"[RopeLeads]   {what}: goes through {on} {(1f - first) * length:F1} m before its end, at {(from + dir * first).ToString("F1")}");
                else Debug.Log($"[RopeLeads]   {what}: clear from {from.ToString("F1")}, {length:F1} m");
            }

            /// <summary>The top of the ship's side at z (ship space): the highest surface in the outer metre of her there.</summary>
            bool Rail(string what, float z, int side, out Vector3 at)
            {
                // Not into a gun port or a gap of the bulwark: the side whole near by stands higher
                at = Vector3.zero;
                float best = float.MinValue, outer = 0f;
                string on = "";
                for (int k = -4; k <= 4; k++)
                {
                    float dz = 0.4f * k;
                    if (!RailAt(z + dz, side, out var p, out string name, out float o) || p.y - 0.25f * Mathf.Abs(dz) <= best) continue;
                    best = p.y - 0.25f * Mathf.Abs(dz);
                    at = p;
                    on = name;
                    outer = o;
                }
                if (best == float.MinValue) { Debug.LogWarning($"[RopeLeads]   {what}: no rail at z {z:F1}, side {side}: no rope"); return false; }
                Debug.Log($"[RopeLeads]   {what} {(side < 0 ? "x-" : "x+")}: {at.ToString("F2")} on {on}; the side there at {outer:F2}");
                return true;
            }

            bool RailAt(float z, int side, out Vector3 at, out string on, out float outer)
            {
                at = Vector3.zero;
                outer = -1f;
                on = "";
                float top = float.MinValue;
                var near = body.FindAll(t => Mathf.Min(t.a.z, Mathf.Min(t.b.z, t.c.z)) <= z && Mathf.Max(t.a.z, Mathf.Max(t.b.z, t.c.z)) >= z);
                for (float w = beam + 1.5f; w > 0.3f; w -= 0.05f)
                {
                    if (outer > 0f && w < outer - 1.2f) break;
                    float x = hull.centerX + side * w;
                    if (!Top(near, x, z, hull.deckY + 7f, out float y, out string name) || y < hull.deckY) continue;
                    if (outer < 0f) outer = w;
                    if (y > top + 0.05f) { top = y; at = new Vector3(x, y, z); on = name; }
                }
                return outer >= 0.35f * beam;      // narrower is the bowsprit
            }

            /// <summary>The highest surface under (x, z), below a height.</summary>
            static bool Top(List<Tri> tris, float x, float z, float below, out float y, out string on)
            {
                y = float.MinValue;
                on = "";
                foreach (var t in tris)
                {
                    float d = (t.b.z - t.c.z) * (t.a.x - t.c.x) + (t.c.x - t.b.x) * (t.a.z - t.c.z);
                    if (Mathf.Abs(d) < 1e-8f) continue;
                    float u = ((t.b.z - t.c.z) * (x - t.c.x) + (t.c.x - t.b.x) * (z - t.c.z)) / d;
                    if (u < 0f || u > 1f) continue;
                    float v = ((t.c.z - t.a.z) * (x - t.c.x) + (t.a.x - t.c.x) * (z - t.c.z)) / d;
                    if (v < 0f || u + v > 1f) continue;
                    float h = u * t.a.y + v * t.b.y + (1f - u - v) * t.c.y;
                    if (h > y && h < below) { y = h; on = t.name; }
                }
                return y > float.MinValue;
            }

            bool OnBoom(Vector3 p)
            {
                foreach (var r in hull.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (!r.name.Contains("Boom") && r.name != "MizzenSpars") continue;
                    var b = r.bounds;
                    b.Expand(1.5f);
                    if (b.Contains(hull.transform.TransformPoint(p))) return true;
                }
                return false;
            }

            /// <summary>Where (along the ship) each mast's aftmost shroud or backstay comes down at the side.</summary>
            List<float> ShroudFeet()
            {
                var feet = new List<float>();
                var rig = hull.GetComponent<ShipMasts>();
                if (rig == null) return feet;
                foreach (var mast in rig.masts)
                {
                    float mz = hull.transform.InverseTransformPoint(mast.pivot.position).z;
                    var low = new List<Vector3>();
                    float bottom = float.MaxValue;
                    foreach (var go in mast.rigging)
                    {
                        // Her own shrouds: "Shrouds_Fore" (VictoryRigBuilder), "Rigging_Mast1" (SailRigBuilder: on that mast alone)
                        if (go == null || !(go.name.StartsWith("Shrouds_") || go.name == "Rigging_" + mast.name)) continue;
                        var mf = go.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;
                        Matrix4x4 m = hull.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                        foreach (var v in mf.sharedMesh.vertices)
                        {
                            Vector3 p = m.MultiplyPoint3x4(v);
                            if (p.y < hull.deckY - 2f || p.y > hull.deckY + 6f || Mathf.Abs(p.z - mz) > 9f) continue;
                            if (Mathf.Abs(p.x - hull.centerX) < 0.55f * hull.HalfWidthAt(p.z) || (mz - p.z) * bow < 0f) continue;
                            low.Add(p);
                            bottom = Mathf.Min(bottom, p.y);
                        }
                    }
                    float far = 0f;
                    foreach (var p in low) if (p.y < bottom + 1f) far = Mathf.Max(far, (mz - p.z) * bow);
                    if (far > 0f) feet.Add(mz - bow * far);
                }
                return feet;
            }

            /// <summary>
            /// Braces that cut through the sails of the mast they lead aft to (those hang before it): to a mast, just over one
            /// of its yards, where the foot of the sail above arches clear; to the side past the next mast's sails, short of
            /// that mast. The frigate's model has hers over the yards already.
            /// </summary>
            SailRopeLeads.Brace[] Braces()
            {
                const float over = 0.7f;        // above the yard, m
                var list = new List<SailRopeLeads.Brace>();
                var ropes = hull.GetComponent<ShipYardRopes>();
                if (ropes == null) return list.ToArray();
                foreach (var r in ropes.ropes)
                {
                    if (r.filter == null || r.yardA == null || r.yardB != null) continue;
                    for (int k = 0; k < r.endsA.Length; k++)
                    {
                        Vector3 a = ToShip(r.filter.transform, r.endsA[k]), b = ToShip(r.filter.transform, r.endsB[k]);
                        if ((a.z - b.z) * bow < 4f) continue;       // a lift, or led forward (the sails there hang on the mast's far side)
                        Vector3 to = b;
                        if (Mathf.Abs(b.x - hull.centerX) < 1.2f)
                        {
                            float best = float.MaxValue, clear = float.MaxValue;
                            foreach (var y in sails.yards)
                            {
                                Vector3 c = hull.transform.InverseTransformPoint(y.position);
                                if (Mathf.Abs(c.z - b.z) > 3f) continue;    // another mast
                                if (b.y - c.y > 0.3f) clear = Mathf.Min(clear, b.y - c.y);
                                if (Mathf.Abs(c.y - a.y) < best) { best = Mathf.Abs(c.y - a.y); to.y = c.y + over; }
                            }
                            if (best == float.MaxValue || clear < 1.6f) continue;   // over a yard already
                            to = Closest(masts, to, out string on);
                            Debug.Log($"[RopeLeads]   brace of {r.yardA.name}: {b.ToString("F1")} -> {to.ToString("F2")} on {on}");
                        }
                        else
                        {
                            float next = 1f;
                            foreach (var y in sails.yards)
                            {
                                float along = (hull.transform.InverseTransformPoint(y.position).z - a.z) / (b.z - a.z);
                                if (along > 0.2f) next = Mathf.Min(next, along);
                            }
                            if (next >= 1f || !Rail("brace of " + r.yardA.name, Mathf.Lerp(a.z, b.z, next * 0.5f), b.x > hull.centerX ? 1 : -1, out to)) continue;
                        }
                        list.Add(new SailRopeLeads.Brace { rope = r.filter.name, index = k, to = to });
                    }
                }
                return list.ToArray();
            }

            /// <summary>The fore side of the mast behind every square sail, for the canvas laid back against it.</summary>
            SailRopeLeads.Mast[] Masts()
            {
                var list = new List<SailRopeLeads.Mast>();
                for (int i = 0; i < sails.sails.Length; i++)
                {
                    var s = sails.sails[i];
                    if (s.kind != ShipSails.SailKind.Square || s.frame == null) continue;
                    Vector3 pivot = hull.transform.InverseTransformPoint(s.frame.position);
                    float top = pivot.y + s.p0.y, bottom = pivot.y + s.p1.y;
                    var m = new SailRopeLeads.Mast { sail = i, head = float.MinValue, foot = float.MinValue };
                    for (int k = 0; k <= 12; k++)
                    {
                        float y = Mathf.Lerp(top, bottom, k / 12f), front = float.MinValue;
                        foreach (var t in masts)
                        {
                            float d = (t.b.y - t.c.y) * (t.a.x - t.c.x) + (t.c.x - t.b.x) * (t.a.y - t.c.y);
                            if (Mathf.Abs(d) < 1e-8f) continue;
                            float u = ((t.b.y - t.c.y) * (hull.centerX - t.c.x) + (t.c.x - t.b.x) * (y - t.c.y)) / d;
                            float v = ((t.c.y - t.a.y) * (hull.centerX - t.c.x) + (t.a.x - t.c.x) * (y - t.c.y)) / d;
                            if (u < 0f || v < 0f || u + v > 1f) continue;
                            float ahead = (u * t.a.z + v * t.b.z + (1f - u - v) * t.c.z - pivot.z) * bow;
                            if (ahead > -3f && ahead < 0.4f) front = Mathf.Max(front, ahead);
                        }
                        if (k <= 6) m.head = Mathf.Max(m.head, front);
                        if (k >= 6) m.foot = Mathf.Max(m.foot, front);
                    }
                    if (m.head < -3f || m.foot < -3f) { Debug.LogWarning($"[RopeLeads]   {s.name}: no mast found behind it"); continue; }
                    Debug.Log($"[RopeLeads]   {s.name}: the mast {m.head:F2} .. {m.foot:F2} m before its yard");
                    list.Add(m);
                }
                return list.ToArray();
            }

            Vector3 ToShip(Transform t, Vector3 p) => hull.transform.InverseTransformPoint(t.TransformPoint(p));

            static Vector3 Closest(List<Tri> tris, Vector3 p, out string on)
            {
                Vector3 best = p;
                float bd = float.MaxValue;
                on = "nothing";
                foreach (var t in tris)
                {
                    Vector3 q = ClosestOnTriangle(p, t.a, t.b, t.c);
                    float d = (q - p).sqrMagnitude;
                    if (d < bd) { bd = d; best = q; on = t.name; }
                }
                return best;
            }

            /// <summary>Ericson, Real-Time Collision Detection 5.1.5.</summary>
            static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 ab = b - a, ac = c - a, ap = p - a, bp = p - b, cp = p - c;
                float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
                if (d1 <= 0f && d2 <= 0f) return a;
                float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
                if (d3 >= 0f && d4 <= d3) return b;
                float vc = d1 * d4 - d3 * d2;
                if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
                float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
                if (d6 >= 0f && d5 <= d6) return c;
                float vb = d5 * d2 - d1 * d6;
                if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
                float va = d3 * d6 - d5 * d4;
                if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
                float den = va + vb + vc;
                return Mathf.Abs(den) < 1e-12f ? a : a + ab * (vb / den) + ac * (vc / den);
            }
        }
    }
}
