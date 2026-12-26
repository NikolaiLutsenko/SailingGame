using System;
using System.Collections.Generic;
using System.IO;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Finds where the ropes of every ship of the game scene lead (<see cref="SailRopeLeads"/>) on her model: sail corners
    /// to the top of the rail, braces to the surface of the mast. Run after adding a ship or changing her model or rig:
    /// menu SailingGame → Find Sail Rope Leads (the game scene open), or -executeMethod … SailRopeLeadsBuilder.Batch.
    /// </summary>
    public static class SailRopeLeadsBuilder
    {
        internal const string OutputPath = "Assets/_Project/Data/Resources/" + SailRopeLeads.ResourceName + ".json";

        struct Tri { public Vector3 a, b, c; public string name; }
        [Serializable]
        struct RopeGeometry
        {
            public SailRopeLeads.Corner[] corners;
            public SailRopeLeads.Brace[] braces;
            public SailRopeLeads.Mast[] masts;
            public SailRopeLeads.Hand[] hands;
        }

        public static void Batch()
        {
            EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            Build();
        }

        [MenuItem("SailingGame/Find Sail Rope Leads")]
        public static void Build()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.path != GraphicsTestSceneBuilder.GameScenePath)
                throw new InvalidOperationException("Open the game scene to update sail rope leads.");
            GraphicsTestSceneBuilder.UpdateSavedRopeLeads(scene);
        }

        // A null selection means that the editor must regenerate every entry.
        internal static void BuildFor(UI.ShipSelectWindow window, HashSet<string> selection)
        {
            string previous = File.Exists(OutputPath) ? File.ReadAllText(OutputPath) : "";
            var blocks = ReadBlocks(previous);
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            int updated = 0;
            foreach (var ship in window.ships)
            {
                var hull = ship.player.GetComponent<ShipHull>();
                if (selection != null && !selection.Contains(hull.shipClass))
                {
                    if (!blocks.TryGetValue(hull.shipClass, out var existing) || existing.Input != hull.ropeLeadsInput)
                        throw new InvalidDataException($"{hull.shipClass}: saved rope leads do not match the unchanged ship.");
                    result.Add(hull.shipClass, existing.Raw);
                    continue;
                }
                var entry = Bake(hull);
                result[hull.shipClass] = Serialize(entry);
                updated++;
                foreach (var instance in new[] { hull, ship.enemy1.GetComponent<ShipHull>(), ship.enemy2.GetComponent<ShipHull>(),
                    ship.ally.GetComponent<ShipHull>(), window.battle.dummy.GetComponent<ShipHull>() })
                {
                    if (instance.shipClass != hull.shipClass || instance.ropeLeadsInput == entry.input) continue;
                    instance.ropeLeadsInput = entry.input;
                    EditorSceneManager.MarkSceneDirty(instance.gameObject.scene);
                }
            }

            Write(result.Values);
            Debug.Log($"[RopeLeads] {updated} updated, {result.Count} ship models");
        }

        internal static string BakeForPrefab(ShipHull hull)
        {
            var entry = Bake(hull);
            hull.ropeLeadsInput = entry.input;
            return Serialize(entry);
        }

        static SailRopeLeads.ShipLeads Bake(ShipHull hull)
        {
            var sails = hull.GetComponent<ShipSails>();
            if (sails == null || sails.sails.Length == 0)
                throw new InvalidOperationException($"{hull.shipClass}: no sails in the generated ship.");
            var entry = new Finder(hull, sails).Find(SailRopeLeads.KeyOf(hull, sails));
            entry.shipClass = hull.shipClass;
            entry.input = Hash128.Compute(JsonUtility.ToJson(new RopeGeometry
            {
                corners = entry.corners,
                braces = entry.braces,
                masts = entry.masts,
                hands = entry.hands,
            })).ToString();
            return entry;
        }

        static string Serialize(SailRopeLeads.ShipLeads entry) =>
            JsonUtility.ToJson(entry, true).Replace("\n", "\n        ");

        internal static void UpdateBlock(string shipClass, string block)
        {
            var existing = ReadBlocks(File.Exists(OutputPath) ? File.ReadAllText(OutputPath) : "");
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in existing) result.Add(pair.Key, pair.Value.Raw);
            result[shipClass] = block;
            Write(result.Values);
        }

        internal static void Write(IEnumerable<string> blocks)
        {
            string previous = File.Exists(OutputPath) ? File.ReadAllText(OutputPath) : "";
            string text = "{\n    \"ships\": [\n        " + string.Join(",\n        ", blocks) + "\n    ]\n}\n";
            if (text != previous)
            {
                string temp = OutputPath + ".tmp";
                File.WriteAllText(temp, text);
                if (File.Exists(OutputPath)) File.Replace(temp, OutputPath, null);
                else File.Move(temp, OutputPath);
                AssetDatabase.ImportAsset(OutputPath, ImportAssetOptions.ForceSynchronousImport);
            }
        }

        // Keep each unchanged JSON object verbatim, including its original numeric formatting.
        static Dictionary<string, (string Input, string Raw)> ReadBlocks(string text)
        {
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var blocks = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            if (text.Length == 0) return blocks;
            int property = text.IndexOf("\"ships\"", StringComparison.Ordinal);
            int array = property >= 0 ? text.IndexOf('[', property) : -1;
            if (array < 0) throw new InvalidDataException("SailRopeLeads.json has no ships array.");
            int depth = 0, start = 0;
            bool quoted = false, escaped = false;
            for (int i = array + 1; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') quoted = false;
                    continue;
                }
                if (c == '"') quoted = true;
                else if (c == '{' && depth++ == 0) start = i;
                else if (c == '}' && --depth == 0)
                {
                    string raw = text.Substring(start, i - start + 1);
                    var entry = JsonUtility.FromJson<SailRopeLeads.ShipLeads>(raw);
                    if (!string.IsNullOrEmpty(entry.shipClass)) blocks.Add(entry.shipClass, (entry.input, raw));
                }
                else if (c == ']' && depth == 0) return blocks;
            }
            throw new InvalidDataException("SailRopeLeads.json has an incomplete ships array.");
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
                        if (mf.sharedMesh.GetTopology(s) != MeshTopology.Triangles) continue;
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
                return new SailRopeLeads.ShipLeads { key = key, corners = corners.ToArray(), braces = Braces(), masts = Masts(), hands = Hands() };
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
                    float z = s.sheetZ != 0f ? s.sheetZ : s.p2.z - bow * 0.3f * gap;
                    for (int k = 0; k < 200 && hull.HalfWidthAt(z) < 0.75f * beam; k++) z += (z > (hull.zMin + hull.zMax) * 0.5f ? -0.1f : 0.1f);
                    if (Rail(s.name, z, 1, out var right) && Rail(s.name, z, -1, out var left))
                    {
                        list.Add(new SailRopeLeads.Corner { sail = i, kind = SailRopeLeads.Kind.Lee, radius = 0.035f, end = right, other = left });
                        Vector3 swing = Vector3.right * (0.5f * Vector3.Cross(s.p2 - s.p0, (s.p1 - s.p0).normalized).magnitude);
                        CheckPath(s.name + " x+", s.p2 + swing, right);
                        CheckPath(s.name + " x-", s.p2 - swing, left);
                    }
                    if (s.quad && s.tackLead != Vector3.zero)
                    {
                        // Four-sided: its tack is fast, to the mast ahead
                        list.Add(new SailRopeLeads.Corner { sail = i, side = -1, kind = SailRopeLeads.Kind.Deck, radius = 0.035f, end = s.tackLead });
                        Debug.Log($"[RopeLeads]   {s.name}: tack {s.p0.ToString("F2")} to {s.tackLead.ToString("F2")}");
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
                if (s.clewLeadA != Vector3.zero && s.clewLeadB != Vector3.zero)
                {
                    // A yard that is not braced (the bowsprit's): its clews to the points the rig names
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 to = side < 0 ? s.clewLeadA : s.clewLeadB;
                        list.Add(new SailRopeLeads.Corner
                        {
                            sail = i, side = side, kind = SailRopeLeads.Kind.Deck,
                            radius = Mathf.Clamp(s.w1 * 0.0035f, 0.03f, 0.055f) * 0.8f, end = to,
                        });
                        Debug.Log($"[RopeLeads]   {s.name} clew {side}: to {to.ToString("F2")}");
                    }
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
                float first = FirstHit(from, to, out string on), length = (to - from).magnitude;
                if (first <= 1f) Debug.LogWarning($"[RopeLeads]   {what}: goes through {on} {(1f - first) * length:F1} m before its end, at {(from + (to - from) * first).ToString("F1")}");
                else Debug.Log($"[RopeLeads]   {what}: clear from {from.ToString("F1")}, {length:F1} m");
            }

            /// <summary>Share of the way at which a straight rope meets the ship, its last 0.3 m aside; over 1: nowhere.</summary>
            float FirstHit(Vector3 from, Vector3 to, out string on)
            {
                Vector3 dir = to - from;
                float length = dir.magnitude, first = float.MaxValue;
                on = "";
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
                return first;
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
                    if (s.clewLeadA != Vector3.zero) continue;      // (the bowsprit's: no mast behind)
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

            // ---------------------------------------------------------------- the men at the sails' ropes (M3.19)

            const float Cell = 0.1f, Foot = 0.28f, Tall = 1.95f, PinAhead = 0.46f, Apart = 0.62f;   // m

            /// <summary>A place on the deck for every man of ShipSailCrews: one a side at each mast with square sails, two on a ship
            /// of the line. By the ship's side a little abaft the mast where the deck is free, else by the mast itself; never
            /// where the men of the guns or of the wheel are.</summary>
            SailRopeLeads.Hand[] Hands()
            {
                var list = new List<SailRopeLeads.Hand>();
                var rig = hull.GetComponent<ShipMasts>();
                if (rig == null) return list.ToArray();
                List<Vector3> taken = new(), mates = new();     // the guns' men; those already placed here
                var cannons = hull.GetComponentInChildren<ShipCannons>(true);
                if (cannons != null)
                {
                    var crews = cannons.gameObject.AddComponent<ShipGunCrews>();
                    taken.AddRange(crews.Ground());
                    crews.Clear();
                    Object.DestroyImmediate(crews);
                }
                var helm = hull.GetComponentInChildren<ShipHelmWheel>(true);
                Vector3 wheel = helm != null && helm.wheel != null ? hull.transform.InverseTransformPoint(helm.wheel.position) : Vector3.one * 1e4f;
                for (int m = 0; m < rig.masts.Length; m++)
                {
                    Vector3 foot = hull.transform.InverseTransformPoint(rig.masts[m].pivot.position);
                    float yard = float.MaxValue;
                    foreach (var y in sails.yards)
                    {
                        Vector3 c = hull.transform.InverseTransformPoint(y.position);
                        if (Mathf.Abs(c.z - foot.z) < 3f) yard = Mathf.Min(yard, c.y);
                    }
                    if (yard == float.MaxValue || rig.masts[m].name.Contains("Bowsprit")) continue;
                    for (int side = -1; side <= 1; side += 2)
                        for (int n = 0; n < (hull.shipOfTheLine ? 2 : 1); n++)
                        {
                            var h = Place(m, foot, yard, side, taken, mates, wheel);
                            if (h == null) { Debug.LogWarning($"[SailCrews]   {hull.name} {rig.masts[m].name} side {side}: no room for man {n}"); continue; }
                            h.eases = n == 1;
                            list.Add(h);
                            mates.Add(h.at);
                        }
                }
                Debug.Log($"[SailCrews] {hull.name}: {list.Count} men at the sails' ropes");
                return list.ToArray();
            }

            SailRopeLeads.Hand Place(int mast, Vector3 foot, float yard, int side, List<Vector3> taken, List<Vector3> hands, Vector3 wheel)
            {
                const float Reach = 4.6f;       // m along the deck from the mast
                if (!Rail("sail crew", foot.z, side, out var rail)) return null;
                int nx = Mathf.CeilToInt((beam + 0.5f) / Cell), nz = Mathf.CeilToInt(2f * Reach / Cell);
                float X(int i) => hull.centerX + side * (i + 0.5f) * Cell;
                float Z(int j) => foot.z - Reach + (j + 0.5f) * Cell;
                float Out(Vector3 p) => side * (p.x - hull.centerX);
                // every surface over each cell of the deck on this side; the trunk of the mast has no top down here: kept off by its axis
                var over = new List<float>[nx, nz];
                foreach (var tris in new[] { body, masts })
                    foreach (var t in tris)
                    {
                        float x0 = Mathf.Min(Out(t.a), Mathf.Min(Out(t.b), Out(t.c))), x1 = Mathf.Max(Out(t.a), Mathf.Max(Out(t.b), Out(t.c)));
                        float z0 = Mathf.Min(t.a.z, Mathf.Min(t.b.z, t.c.z)), z1 = Mathf.Max(t.a.z, Mathf.Max(t.b.z, t.c.z));
                        if (x1 < 0f || z1 < foot.z - Reach || z0 > foot.z + Reach) continue;
                        if (Mathf.Min(t.a.y, Mathf.Min(t.b.y, t.c.y)) > rail.y + 2.5f || Mathf.Max(t.a.y, Mathf.Max(t.b.y, t.c.y)) < rail.y - 4.2f) continue;
                        float d = (t.b.z - t.c.z) * (t.a.x - t.c.x) + (t.c.x - t.b.x) * (t.a.z - t.c.z);
                        if (Mathf.Abs(d) < 1e-8f) continue;
                        for (int i = Mathf.Max(0, (int)(x0 / Cell - 0.5f)); i < nx && (i + 0.5f) * Cell <= x1; i++)
                            for (int j = Mathf.Max(0, (int)((z0 - foot.z + Reach) / Cell - 0.5f)); j < nz && Z(j) <= z1; j++)
                            {
                                float u = ((t.b.z - t.c.z) * (X(i) - t.c.x) + (t.c.x - t.b.x) * (Z(j) - t.c.z)) / d;
                                float v = ((t.c.z - t.a.z) * (X(i) - t.c.x) + (t.a.x - t.c.x) * (Z(j) - t.c.z)) / d;
                                if (u < 0f || v < 0f || u + v > 1f) continue;
                                (over[i, j] ??= new List<float>()).Add(u * t.a.y + v * t.b.y + (1f - u - v) * t.c.y);
                            }
                    }
                // where a foot would stand: the first surface down from the rail's top, if a man has room over it
                float highest = rail.y - 0.3f;
                float Walk(List<float> l)
                {
                    if (l == null) return float.NaN;
                    l.Sort();
                    for (int k = l.Count - 1; k >= 0; k--)
                    {
                        if (l[k] > rail.y + 1.2f) continue;
                        bool deckLike = l[k] < highest && l[k] > rail.y - 3.7f;
                        return !deckLike || (k + 1 < l.Count && l[k + 1] - l[k] < Tall) ? float.NaN : l[k];
                    }
                    return float.NaN;
                }
                var walk = new float[nx, nz];
                for (int i = 0; i < nx; i++) for (int j = 0; j < nz; j++) walk[i, j] = Walk(over[i, j]);
                int f = Mathf.CeilToInt(Foot / Cell);
                bool Stands(int i, int j)
                {
                    if (j - f < 0 || j + f >= nz) return false;
                    float y = walk[i, j];
                    if (float.IsNaN(y)) return false;
                    for (int a = -f; a <= f; a++)
                        for (int b = -f; b <= f; b++)
                        {
                            if ((a * a + b * b) * Cell * Cell > Foot * Foot) continue;
                            int q = i + a;
                            if (q < 0) q = -q - 1;      // over the middle line: as on this side
                            if (q >= nx || float.IsNaN(walk[q, j + b]) || Mathf.Abs(walk[q, j + b] - y) > 0.07f) return false;
                        }
                    return true;
                }
                // the deck goes on inboard of him: not the channel outside her, nor the top of the bulwark
                bool Aboard(int i, int j, float far)
                {
                    float y = walk[i, j];
                    for (int a = 1; a <= far / Cell && i - a >= 0; a++)
                    {
                        if (float.IsNaN(walk[i - a, j]) || Mathf.Abs(walk[i - a, j] - y) > 0.12f) return false;
                        y = walk[i - a, j];
                    }
                    return true;
                }
                // m the things at p stand above the deck, what a rope is made fast to first; 0: nothing there
                float TopAt(Vector3 p)
                {
                    int i = Mathf.FloorToInt(Out(p) / Cell), j = Mathf.FloorToInt((p.z - foot.z + Reach) / Cell);
                    if (i < 0 || i >= nx || j < 0 || j >= nz || over[i, j] == null) return 0f;
                    float pins = 0f, wall = 0f;
                    foreach (float y in over[i, j])
                    {
                        float h = y - p.y;
                        if (h > 0.7f && h < 1.35f) pins = Mathf.Max(pins, h); else if (h >= 1.35f && h < 2.8f) wall = h;
                    }
                    return pins > 0f ? pins : wall;
                }
                // something stands where his knee and chest come when he pulls
                bool Cramped(Vector3 p, Vector3 ahead)
                {
                    Vector3 across = Vector3.Cross(Vector3.up, ahead);
                    for (int s = -1; s <= 1; s++)
                        for (float r = 0.32f; r < 0.43f; r += 0.05f)
                        {
                            Vector3 q = p + ahead * r + across * (0.2f * s);
                            int i = Mathf.FloorToInt(Out(q) / Cell), j = Mathf.FloorToInt((q.z - foot.z + Reach) / Cell);
                            if (i < 0 || i >= nx || j < 0 || j >= nz || over[i, j] == null) continue;
                            if (over[i, j].Exists(y => y > p.y + 0.15f && y < p.y + 1.8f)) return true;
                        }
                    return false;
                }
                SailRopeLeads.Hand best = null;
                float least = float.MaxValue;
                string how = "";
                // first with all the room wanted, the guns' men stroll; a crowded deck (the Aleksandr's) with less
                for (int pass = 0; pass < 4 && best == null; pass++)
                for (int j = 0; j < nz; j++)
                {
                    if (pass == 3 && j == 0)
                    {
                        // a deck with no bulwark round it (the Aleksandr's poop): level with the top of the side
                        highest = rail.y + 0.2f;
                        for (int a = 0; a < nx; a++) for (int b = 0; b < nz; b++) walk[a, b] = Walk(over[a, b]);
                    }
                    float apart = pass == 0 ? 0.95f : pass == 1 ? Apart : 0.5f;
                    for (int i = nx - 1; i >= 0; i--)
                    {
                        if (!Stands(i, j)) continue;
                        var at = new Vector3(X(i), walk[i, j], Z(j));
                        bool bySide = Out(at) > 0.45f * hull.HalfWidthAt(at.z);
                        Vector3 toMast = new Vector3(foot.x - at.x, 0f, foot.z - at.z);
                        float off = toMast.magnitude;
                        if (off < 0.9f || (bySide ? !Aboard(i, j, pass == 0 ? 1.2f : 0.7f) : off > 2.4f)) continue;
                        if (new Vector2(at.x - wheel.x, at.z - wheel.z).magnitude < 2.1f) continue;
                        if (taken.Exists(p => new Vector2(at.x - p.x, at.z - p.z).sqrMagnitude < apart * apart && Mathf.Abs(at.y - p.y) < 1.5f)) continue;
                        if (hands.Exists(p => new Vector2(at.x - p.x, at.z - p.z).sqrMagnitude < Apart * Apart)) continue;
                        Vector3 ahead = bySide ? Vector3.right * side : toMast / off;
                        float top = 0f, pinAt = PinAhead;
                        for (float r = 0.34f; r <= 0.64f; r += 0.06f)
                        {
                            float y = TopAt(at + ahead * r);
                            if (y <= 0f) continue;
                            top = y;
                            pinAt = Mathf.Min(r + 0.06f, 0.56f);
                            break;
                        }
                        if (top == 0f)
                        {
                            // no rail round the mast: the rope is made fast on the mast itself, if it is in reach
                            if (bySide || off > 1.1f) continue;
                            pinAt = Mathf.Clamp(off - 0.42f, 0.42f, 0.6f);
                        }
                        float abaft = (foot.z - at.z) * bow;     // the ropes come down abaft the mast
                        float cost = Mathf.Abs(abaft - 1.4f) * 0.35f + (bySide ? 0f : 1.2f + (off - 0.9f)) + (top > 1.35f ? 0.5f : 0f) + (Out(at) < 0.3f ? 0.8f : 0f) + (Cramped(at, ahead) ? 0.4f : 0f);
                        if (cost >= least) continue;
                        Vector3 pin = at + ahead * pinAt + Vector3.up * (top > 0f && top < 1.35f ? Mathf.Clamp(top, 0.9f, 1.15f) : 1.05f);
                        Vector3 block = new Vector3(foot.x + side * 0.6f, yard - 0.6f, foot.z - bow * 0.6f);
                        Vector3 inward = Vector3.ProjectOnPlane(block - pin, Vector3.up);
                        // led further inboard where the hammock rail hangs over the pins
                        Vector3 fairlead = Vector3.zero;
                        bool clear = false;
                        foreach (float lean in new[] { 0.3f, 0.7f, 1.2f, 1.8f })
                        {
                            fairlead = pin + Vector3.up * Mathf.Min(4.2f, 0.5f * (yard - pin.y)) + Vector3.ClampMagnitude(inward, lean);
                            clear = FirstHit(fairlead, pin, out _) > 1f && FirstHit(block, fairlead, out _) > 1f;
                            if (clear) break;
                        }
                        if (!clear && (cost += 2f) >= least) continue;
                        least = cost;
                        best = new SailRopeLeads.Hand
                        {
                            mast = mast, side = side, at = at, pin = pin, block = block,
                            fairlead = fairlead,
                        };
                        how = $"{(bySide ? "by the side" : "by the mast")}, {(top > 0f ? $"made fast {top:F2} m up" : "on the mast")}, {abaft:F1} m abaft the mast";
                    }
                }
                if (best == null)
                {
                    int stand = 0, board = 0, clear = 0;
                    for (int i = 0; i < nx; i++) for (int j = 0; j < nz; j++)
                    {
                        if (!Stands(i, j)) continue;
                        stand++;
                        if (!Aboard(i, j, 0.7f)) continue;
                        board++;
                        if (!taken.Exists(p => new Vector2(X(i) - p.x, Z(j) - p.z).sqrMagnitude < 0.25f)) clear++;
                    }
                    Debug.Log($"[SailCrews]   {hull.name} mast {mast} side {side}: cells to stand on {stand}, aboard {board}, clear of the guns' men {clear}; rail {rail.y:F2}, mast at {foot.ToString("F2")}");
                    return null;
                }
                Debug.Log($"[SailCrews]   {hull.name} mast {mast} side {side}: {best.at.ToString("F2")}, rail {rail.y:F2}; {how}");
                CheckPath("his rope, low", best.fairlead, best.pin);
                CheckPath("his rope, high", best.block, best.fairlead);
                return best;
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
