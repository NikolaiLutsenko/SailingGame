using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Rig, guns, rudder, falling masts, yard-following ropes and LODs for a procedural ship (HMS Victory) built by
    /// Tools/Blender/ShipBuilder/build_ship.py. Unlike SailRigBuilder (which reads a single solid mesh by its islands),
    /// this works from the model's named objects and the rig data the builder writes next to the model
    /// (&lt;model&gt;.rig.json: sail corners, mast cuts, rope ends, gun axes, in Blender space).
    /// </summary>
    public static class VictoryRigBuilder
    {
        const float MinSailHeight = 2.5f;

        // ---------------- rig data (JsonUtility: flat float arrays)
        [Serializable] class MastData { public string name, node; public float[] @base; public float break_z; public float[] top; }
        // tier: 1..3 (0: from the rig); quad: a four-sided staysail (p: tack, head, clew, the luff's foot), its tack made fast at
        // tack_lead; sheet_at: its sheets go down to the sides abreast this point (MECHANICS.md M2.12)
        [Serializable] class SailData { public string name, kind, mast, furled; public float[] p, tack_lead, sheet_at; public int tier; public bool quad; }
        // A square sail on a yard that is not braced (the bowsprit's): it hangs from the yard to the middle of its foot (foot;
        // none: the middle of its leads), its clews width apart (half; 0: the leads'), on ropes to its leads (clews)
        [Serializable] class SpritData { public string yard; public float[] clews, foot, back; public float width, back_w; public int tier; public bool free_foot; }
        [Serializable] class RopeData { public string @object, yard, mast, mast_b; public float[] ends; }
        [Serializable] class CannonData { public string node, side; public float[] breech, muzzle; public float radius; }
        [Serializable] class RefData { public string node; public float[] pos; }
        [Serializable] class WheelData { public string node, axis; public float[] pos; }
        [Serializable] class RigData
        {
            public MastData[] masts; public SailData[] sails; public RopeData[] ropes; public CannonData[] cannons;
            public RefData @ref; public float deck_z; public string rudder; public WheelData helm_wheel;
            public SpritData[] sprits; public float[] tier_shares;
        }

        public static void Build(GameObject ship, ShipHull hull, string rigPath, string lodModelPath, string generatedFolder)
        {
            if (!File.Exists(rigPath)) throw new FileNotFoundException($"[VictoryRig] {hull.shipClass}: rig data not found: {rigPath}", rigPath);
            var data = JsonUtility.FromJson<RigData>(File.ReadAllText(rigPath));
            if (data?.@ref == null || data.masts == null || data.sails == null)
                throw new InvalidDataException($"[VictoryRig] {hull.shipClass}: expected reference, masts and sails in {rigPath}.");
            var root = ship.transform;

            // The model must be unpacked: pieces are moved under new pivots
            var model = root.Find("Model");
            if (model != null && PrefabUtility.IsPartOfPrefabInstance(model.gameObject))
                PrefabUtility.UnpackPrefabInstance(PrefabUtility.GetOutermostPrefabInstanceRoot(model.gameObject),
                    PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

            var nodes = new Dictionary<string, Transform>();
            foreach (var t in ship.GetComponentsInChildren<Transform>(true))
                if (!nodes.ContainsKey(t.name)) nodes[t.name] = t;
            Transform Node(string n) => n != null && nodes.TryGetValue(n, out var t) ? t : null;

            // ---------------- Blender space -> ship space, from a reference object (handedness of the importer)
            var refNode = Node(data.@ref.node);
            if (refNode == null) throw new InvalidDataException($"[VictoryRig] {hull.shipClass}: reference node '{data.@ref.node}' missing ({rigPath}).");
            Vector3 refB = V(data.@ref.pos, 0);
            Vector3 refU = root.InverseTransformPoint(refNode.position);
            float sx = Mathf.Sign(refU.x * refB.x), sz = Mathf.Sign(refU.z * refB.y);
            Vector3 off = refU - new Vector3(sx * refB.x, refB.z, sz * refB.y);
            Vector3 Map(Vector3 b) => new Vector3(sx * b.x, b.z, sz * b.y) + off;
            Vector3 MapAt(float[] a, int i) => Map(V(a, i));

            var generated = new List<Mesh>();
            var rigRoot = new GameObject("Rig").transform;
            rigRoot.SetParent(root, false);

            // ---------------- square sails: yards of each mast, top down; each yard turns on its own pivot
            string[] mastNames = data.masts.Select(m => m.name).ToArray();
            var sails = new List<ShipSails.Sail>();
            var yardPivots = new List<Transform>();
            var pivotOfYard = new Dictionary<string, Transform>();
            Material sailMaterial = null;
            foreach (string mn in mastNames)
            {
                var yards = nodes.Values.Where(t => t.name.StartsWith($"Yard_{mn}_"))
                    .OrderByDescending(t => root.InverseTransformPoint(t.position).y).ToList();
                var pivots = new List<Transform>();
                foreach (var y in yards)
                {
                    // Pivot with no rotation of its own in the mast: ShipSails sets its local rotation to the brace
                    var pivot = new GameObject("Pivot_" + y.name).transform;
                    pivot.SetParent(y.parent, false);
                    pivot.localPosition = y.localPosition;
                    pivot.localRotation = Quaternion.identity;
                    y.SetParent(pivot, true);
                    pivots.Add(pivot);
                    yardPivots.Add(pivot);
                    pivotOfYard[y.name] = pivot;
                }
                for (int i = 0; i < yards.Count; i++)
                {
                    var y = yards[i];
                    var pivot = pivots[i];
                    float half = HalfLength(y);
                    var sailNode = y.Find(y.name.Replace("Yard_", "Sail_"));
                    Transform furled = sailNode != null ? Wrap(sailNode) : null;
                    if (sailMaterial == null && sailNode != null)
                    {
                        var r = sailNode.GetComponent<MeshRenderer>();
                        if (r != null) sailMaterial = r.sharedMaterials.FirstOrDefault(m => m != null && m.name.Contains("Sail"));
                    }
                    var sail = new ShipSails.Sail
                    {
                        name = y.name.Replace("Yard_", ""), kind = ShipSails.SailKind.Square, frame = pivot, furled = furled,
                        p0 = new Vector3(0f, -0.15f, 0f), w0 = half * 0.95f,
                    };
                    if (i + 1 < yards.Count)
                    {
                        sail.p1 = pivot.InverseTransformPoint(yards[i + 1].position) + new Vector3(0f, 0.15f, 0f);
                        sail.w1 = HalfLength(yards[i + 1]) * 0.95f;
                        sail.footBelly = 0.3f;
                    }
                    else
                    {
                        // Course: the foot clears the bulwarks, boats and guns on the deck below
                        Vector3 c = root.InverseTransformPoint(pivot.position);
                        Vector3 foot = root.TransformPoint(new Vector3(c.x, hull.deckY + 3.2f, c.z));
                        sail.p1 = pivot.InverseTransformPoint(foot);
                        sail.w1 = half;
                        sail.footBelly = 0.8f;
                    }
                    if (sail.p0.y - sail.p1.y < MinSailHeight) { Debug.Log($"[VictoryRig] {sail.name}: no room, stays furled"); continue; }
                    sails.Add(sail);
                }
            }

            // ---------------- square sails of the bowsprit: their yards are not braced (not in ShipSails.yards). The frame
            // looks from the yard down to the middle of its clews, so the canvas hangs along its local -y as any square sail's
            if (data.sprits != null)
                foreach (var sp in data.sprits)
                {
                    var y = Node(sp.yard);
                    var sailNode = y != null ? y.Find(sp.yard.Replace("Yard_", "Sail_")) : null;
                    if (y == null || sp.clews == null || sp.clews.Length != 6) { Debug.LogWarning($"[VictoryRig] {sp.yard}: not found"); continue; }
                    Vector3 a = MapAt(sp.clews, 0), b = MapAt(sp.clews, 1);
                    Vector3 c = root.InverseTransformPoint(y.position);
                    Vector3 foot = sp.foot != null && sp.foot.Length == 3 ? MapAt(sp.foot, 0) : 0.5f * (a + b);
                    Vector3 across = (b - a).x >= 0f ? (b - a).normalized : (a - b).normalized;
                    Vector3 down = (foot - c).normalized;
                    var pivot = new GameObject("Pivot_" + y.name).transform;
                    pivot.SetParent(y.parent, false);
                    pivot.position = y.position;
                    pivot.rotation = root.rotation * Quaternion.LookRotation(Vector3.Cross(across, -down), -down);
                    y.SetParent(pivot, true);
                    Transform furled = sailNode != null ? Wrap(sailNode) : null;
                    float half = HalfLength(y), length = Vector3.Distance(c, foot), spread = sp.width > 0f ? sp.width : 0.5f * Vector3.Distance(a, b);
                    var sail = new ShipSails.Sail
                    {
                        name = y.name.Replace("Yard_", ""), kind = ShipSails.SailKind.Square, frame = pivot, furled = furled,
                        p0 = new Vector3(0f, -0.15f, 0f), w0 = half * 0.95f, p1 = new Vector3(0f, -length, 0f),
                        // a free foot is drawn 0.85 of its width (ShipSails.CourseFootScale): its clews still reach their leads
                        w1 = sp.free_foot ? spread / 0.85f : spread, footBelly = sp.free_foot ? 0.8f : 0.3f, tier = sp.tier,
                        clewLeadA = (b - a).x >= 0f ? a : b, clewLeadB = (b - a).x >= 0f ? b : a,
                        backLimit = sp.back, backHalf = sp.back_w,
                    };
                    sails.Add(sail);
                    Debug.Log($"[VictoryRig] {sail.name}: hangs {length:F1} m from its yard, clews {2f * spread:F1} m apart, leads {Vector3.Distance(a, b):F1} m apart");
                }

            // ---------------- jibs, staysails, spanker: corners from the rig data (ship space)
            foreach (var sd in data.sails)
            {
                var kind = (ShipSails.SailKind)Enum.Parse(typeof(ShipSails.SailKind), sd.kind);
                var s = new ShipSails.Sail { name = sd.name, kind = kind, tier = sd.tier, quad = sd.quad && kind == ShipSails.SailKind.Staysail };
                s.p0 = MapAt(sd.p, 0); s.p1 = MapAt(sd.p, 1); s.p2 = MapAt(sd.p, 2);
                if (sd.p.Length >= 12) s.p3 = MapAt(sd.p, 3);
                if (s.quad && sd.tack_lead != null && sd.tack_lead.Length == 3) s.tackLead = MapAt(sd.tack_lead, 0);
                if (sd.sheet_at != null && sd.sheet_at.Length == 3) s.sheetZ = MapAt(sd.sheet_at, 0).z;
                var fn = Node(sd.furled);
                if (fn != null) s.furled = Wrap(fn);
                sails.Add(s);
            }

            // ---------------- running rigging: lifts and braces follow their yard
            var ropes = new List<ShipYardRopes.Rope>();
            foreach (var rd in data.ropes)
            {
                var t = Node(rd.@object);
                var yard = Node(rd.yard);
                var mf = t != null ? t.GetComponent<MeshFilter>() : null;
                if (mf == null || yard == null) continue;
                int n = rd.ends.Length / 6;
                var rope = new ShipYardRopes.Rope
                {
                    filter = mf, yardA = yard, endsA = new Vector3[n], endsB = new Vector3[n],
                    restA = t.worldToLocalMatrix * yard.localToWorldMatrix, restB = Matrix4x4.identity,
                };
                for (int k = 0; k < n; k++)
                {
                    rope.endsA[k] = t.InverseTransformPoint(root.TransformPoint(MapAt(rd.ends, 2 * k)));
                    rope.endsB[k] = t.InverseTransformPoint(root.TransformPoint(MapAt(rd.ends, 2 * k + 1)));
                }
                ropes.Add(rope);
            }
            if (ropes.Count > 0) ship.AddComponent<ShipYardRopes>().ropes = ropes.ToArray();

            // ---------------- masts: cut at the break, everything above turns about the cut when shot away
            var mastList = new List<ShipMasts.Mast>();
            var mastAxes = new List<(Vector3 at, Vector3 up)>();   // ship space, as the sails' corners
            for (int mi = 0; mi < data.masts.Length; mi++)
            {
                var md = data.masts[mi];
                var mastT = Node(md.node);
                var mf = mastT != null ? mastT.GetComponent<MeshFilter>() : null;
                if (mf == null) { Debug.LogWarning($"[VictoryRig] mast {md.node} not found"); continue; }
                Vector3 up = root.InverseTransformDirection(mastT.up);
                Vector3 baseS = MapAt(md.@base, 0);
                float breakY = Map(new Vector3(0f, 0f, md.break_z)).y;
                Vector3 cut = baseS + up * ((breakY - baseS.y) / Mathf.Max(up.y, 0.1f));
                var pivot = new GameObject($"Mast{mi + 1}").transform;
                pivot.SetParent(rigRoot, false);
                pivot.localPosition = cut;
                pivot.localRotation = Quaternion.Inverse(root.rotation) * mastT.rotation;

                // Split the lower mast's triangles at the cut: the stump stays, the rest falls
                float localCut = mastT.InverseTransformPoint(root.TransformPoint(cut)).y;
                var (stump, upper) = SplitMesh(mf.sharedMesh, localCut);
                generated.Add(stump); generated.Add(upper);
                mf.sharedMesh = stump;
                var wreck = new GameObject("Wreck").transform;
                wreck.SetParent(pivot, false);
                wreck.SetPositionAndRotation(mastT.position, mastT.rotation);
                wreck.localScale = Vector3.one;
                wreck.gameObject.AddComponent<MeshFilter>().sharedMesh = upper;
                wreck.gameObject.AddComponent<MeshRenderer>().sharedMaterials = mastT.GetComponent<MeshRenderer>().sharedMaterials;

                var rigging = new List<GameObject>();
                foreach (Transform c in mastT.Cast<Transform>().ToList())
                {
                    if (c.name.StartsWith("Shrouds_") || c.name.StartsWith("Stays_")) { rigging.Add(c.gameObject); continue; }
                    c.SetParent(pivot, true);
                }
                foreach (var rd in data.ropes)
                    if ((rd.mast == md.name || rd.mast_b == md.name) && Node(rd.@object) != null) rigging.Add(Node(rd.@object).gameObject);
                Vector3 top = MapAt(md.top, 0);
                mastList.Add(new ShipMasts.Mast { name = pivot.name, pivot = pivot, length = top.y - cut.y, rigging = rigging });
                mastAxes.Add((cut, up.normalized));
            }
            if (mastList.Count > 0) ship.AddComponent<ShipMasts>().masts = mastList.ToArray();

            // ---------------- rudder: the blade's origin is on the hinge, local Y up it
            var rudderNode = Node(data.rudder);
            if (rudderNode != null)
            {
                var rudder = ship.GetComponent<ShipRudder>();
                if (rudder == null) rudder = ship.AddComponent<ShipRudder>();
                rudder.pivot = rudderNode;
            }

            // ---------------- steering wheel: its own object, origin on the axle, local Z along it (MECHANICS.md M3.14).
            // The simplified copies (HelmWheel_LOD1/_LOD2) are hung under it by AttachLods below and turn with it
            string wheelName = data.helm_wheel != null && !string.IsNullOrEmpty(data.helm_wheel.node) ? data.helm_wheel.node : "HelmWheel";
            var wheelNode = Node(wheelName);
            if (wheelNode != null)
            {
                var hw = ship.GetComponent<ShipHelmWheel>();
                if (hw == null) hw = ship.AddComponent<ShipHelmWheel>();
                hw.wheel = wheelNode;
            }

            // ---------------- guns: pivot at the breech, +Z out of the muzzle; the whole gun (barrel + carriage) recoils
            var gunsRoot = new GameObject("Cannons").transform;
            gunsRoot.SetParent(root, false);
            var guns = new List<Cannon>();
            var perSide = new int[3];
            foreach (var cd in data.cannons.OrderByDescending(c => MapAt(c.breech, 0).z * hull.bowSign))
            {
                var node = Node(cd.node);
                if (node == null) continue;
                Vector3 a = MapAt(cd.breech, 0), b = MapAt(cd.muzzle, 0);
                var side = (Broadside)Enum.Parse(typeof(Broadside), cd.side);
                string name = $"Cannon_{side}_{++perSide[(int)side]:00}";
                var pivot = new GameObject(name).transform;
                pivot.SetParent(gunsRoot, false);
                pivot.localPosition = a;
                pivot.localRotation = Quaternion.LookRotation(b - a, Vector3.up);
                node.SetParent(pivot, true);
                guns.Add(new Cannon { name = name, pivot = pivot, gun = node, length = (b - a).magnitude, muzzleRadius = cd.radius, side = side });
            }
            if (guns.Count > 0)
            {
                var comp = ship.GetComponent<ShipCannons>();
                if (comp == null) comp = ship.AddComponent<ShipCannons>();
                comp.cannons = guns.ToArray();
            }

            // ---------------- the spanker's mast: its heap lies against the mast's axis, not the luff (aft of the mast in
            // the model). MECHANICS.md M7.4
            foreach (var s in sails)
            {
                if (s.kind != ShipSails.SailKind.Gaff) continue;
                float best = 3f;
                foreach (var (at, up) in mastAxes)
                {
                    Vector3 foot = at + up * Vector3.Dot(s.p0 - at, up), head = at + up * Vector3.Dot(s.p1 - at, up);
                    float d = Mathf.Max(Vector3.Distance(foot, s.p0), Vector3.Distance(head, s.p1));
                    if (d >= best) continue;
                    best = d;
                    s.onMast = true; s.mastFoot = foot; s.mastHead = head;
                }
                if (s.onMast) Debug.Log($"[VictoryRig] {s.name}: on its mast, luff {best:0.00} m off the axis");
                else Debug.LogError($"[VictoryRig] {s.name}: no mast within 3 m of its luff; its furled heap will hang off the luff");
            }

            // ---------------- sails component
            var shipSails = ship.AddComponent<ShipSails>();
            shipSails.sails = sails.ToArray();
            shipSails.yards = yardPivots.ToArray();
            shipSails.canvasMaterial = SailRigBuilder.CreateCanvasMaterial();
            if (data.tier_shares != null && data.tier_shares.Length == 2) shipSails.tierShares = new Vector2(data.tier_shares[0], data.tier_shares[1]);
            Debug.Log($"[VictoryRig] {ship.name}: tier shares {shipSails.AreaAtLevel(1f / 3f):F3} / {shipSails.AreaAtLevel(2f / 3f):F3}");

            // ---------------- LODs
            int lodCount = AttachLods(ship, nodes, lodModelPath);
            if (wheelNode != null)
            {
                int wheelLods = wheelNode.Cast<Transform>().Count(c => c.name.StartsWith(wheelNode.name + "_LOD"));
                Debug.Log($"[HelmWheel] {ship.name}: wheel found, {wheelLods} LOD copies");
            }
            else Debug.Log($"[HelmWheel] {ship.name}: no {wheelName} object, the wheel stays still");

            GeneratedAssets.SaveMeshes(generated, generatedFolder + "/Rig", generatedFolder + "/VictoryRig.asset");
            Debug.Log($"[VictoryRig] {yardPivots.Count} yards, {sails.Count} sails, {ropes.Count} yard ropes, " +
                      $"{mastList.Count} masts, {guns.Count} guns (port {perSide[0]}, starboard {perSide[1]}), {lodCount} LOD meshes; " +
                      $"axes x{sx:+0;-0} z{sz:+0;-0}");
        }

        /// <summary>
        /// Decimated copies from the LOD model go under their originals (they hide with them: a mast's shrouds when it
        /// falls). One LODGroup: LOD0 everything, LOD1 the copies in place of the heavy parts, LOD2 the coarser copies
        /// and no small fittings; culled when tiny.
        /// </summary>
        static int AttachLods(GameObject ship, Dictionary<string, Transform> nodes, string lodModelPath)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(lodModelPath);
            if (asset == null) { Debug.LogWarning($"[VictoryRig] no LOD model at {lodModelPath}"); return 0; }
            var lodModel = (GameObject)Object.Instantiate(asset, ship.transform.Find("Model") != null ? ship.transform.Find("Model") : ship.transform);
            lodModel.transform.localPosition = Vector3.zero;
            lodModel.transform.localRotation = Quaternion.identity;
            lodModel.transform.localScale = Vector3.one;

            // The copies use the main model's materials (one material asset per name in the surface pass)
            var mats = new Dictionary<string, Material>();
            foreach (var r in ship.GetComponentsInChildren<MeshRenderer>(true))
                if (!r.transform.IsChildOf(lodModel.transform))
                    foreach (var m in r.sharedMaterials) if (m != null && !mats.ContainsKey(m.name)) mats[m.name] = m;

            var lod1 = new HashSet<Renderer>();
            var lod2 = new HashSet<Renderer>();
            var replaced = new HashSet<Renderer>();
            int count = 0;
            foreach (var r in lodModel.GetComponentsInChildren<MeshRenderer>(true).ToList())
            {
                string n = r.name;
                int k = n.LastIndexOf("_LOD", StringComparison.Ordinal);
                if (k < 0) continue;
                string orig = n.Substring(0, k);
                int level = n[n.Length - 1] - '0';
                if (!nodes.TryGetValue(orig, out var o)) continue;
                r.transform.SetParent(o, true);
                var rm = r.sharedMaterials;
                for (int i = 0; i < rm.Length; i++) if (rm[i] != null && mats.TryGetValue(rm[i].name, out var mm)) rm[i] = mm;
                r.sharedMaterials = rm;
                (level == 1 ? lod1 : lod2).Add(r);
                var or = o.GetComponent<MeshRenderer>();
                if (or != null) replaced.Add(or);
                count++;
            }
            Object.DestroyImmediate(lodModel);

            var all = ship.GetComponentsInChildren<MeshRenderer>(true).Cast<Renderer>().ToList();
            bool Small(Renderer r) => r.name.StartsWith("Cannon_") || r.name.StartsWith("Running") || r.name.StartsWith("Hoops_") ||
                                      r.name.StartsWith("TopLantern");
            var r0 = all.Where(r => !lod1.Contains(r) && !lod2.Contains(r)).ToArray();
            var r1 = all.Where(r => !lod2.Contains(r) && !replaced.Contains(r)).ToArray();
            var r2 = all.Where(r => !lod1.Contains(r) && !replaced.Contains(r) && !Small(r) && !IsUnderGuns(r)).ToArray();
            // Small things on deck (DeckProps, DeckDressing) cast no shadow once simplified: at that size it is a speck
            foreach (var r in lod1.Concat(lod2))
                r.shadowCastingMode = r.name.StartsWith("DeckProps") || r.name.StartsWith("DeckDressing") || r.name.StartsWith("HammockNets")
                    ? UnityEngine.Rendering.ShadowCastingMode.Off : UnityEngine.Rendering.ShadowCastingMode.On;
            var group = ship.GetComponent<LODGroup>();
            if (group == null) group = ship.AddComponent<LODGroup>();
            // Screen heights (lodBias 1, the camera's 40 deg): a 70 m first rate is at LOD0 to ~130 m (the start view,
            // 70 m, is LOD0), LOD1 to ~500 m, LOD2 to ~12 km. MECHANICS.md -> M15
            group.SetLODs(new[] { new LOD(LodFull, r0), new LOD(LodMid, r1), new LOD(LodFar, r2) });
            group.RecalculateBounds();
            return count;
        }

        internal const float LodFull = 0.75f, LodMid = 0.2f, LodFar = 0.006f;

        static bool IsUnderGuns(Renderer r) => r.transform.parent != null && r.transform.parent.parent != null &&
                                               r.transform.parent.parent.name == "Cannons";

        /// <summary>Furled canvas under a holder whose local Z runs along the bundle (ShipSails thins it as the sail sets).</summary>
        static Transform Wrap(Transform sail)
        {
            var w = new GameObject("Furled").transform;
            w.SetParent(sail.parent, false);
            w.localRotation = Quaternion.LookRotation(Vector3.right, Vector3.up);
            var r = sail.GetComponent<Renderer>();
            w.position = r != null ? r.bounds.center : sail.position;
            sail.SetParent(w, true);
            return w;
        }

        static float HalfLength(Transform yard)
        {
            var mf = yard.GetComponent<MeshFilter>();
            return mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds.extents.x * yard.lossyScale.x : 5f;
        }

        static (Mesh below, Mesh above) SplitMesh(Mesh src, float cutY)
        {
            var v = src.vertices;
            Mesh Part(bool up)
            {
                var m = Object.Instantiate(src);
                m.name = src.name + (up ? "_Wreck" : "_Stump");
                for (int s = 0; s < src.subMeshCount; s++)
                {
                    var tris = src.GetTriangles(s);
                    var keep = new List<int>(tris.Length);
                    for (int t = 0; t < tris.Length; t += 3)
                    {
                        float cy = (v[tris[t]].y + v[tris[t + 1]].y + v[tris[t + 2]].y) / 3f;
                        if ((cy > cutY) == up) { keep.Add(tris[t]); keep.Add(tris[t + 1]); keep.Add(tris[t + 2]); }
                    }
                    m.SetTriangles(keep, s);
                }
                m.RecalculateBounds();
                return m;
            }
            return (Part(false), Part(true));
        }


        static Vector3 V(float[] a, int i) => new Vector3(a[3 * i], a[3 * i + 1], a[3 * i + 2]);
    }
}
