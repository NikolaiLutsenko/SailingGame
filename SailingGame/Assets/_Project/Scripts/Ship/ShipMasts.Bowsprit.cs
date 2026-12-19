using System;
using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;
using UnityEngine.Rendering;
using Time = SailingGame.Core.BattleTime;

namespace SailingGame.Ship
{
    public partial class ShipMasts
    {
        Transform bowsprit;
        Vector3 bowspritHeel, bowspritTip;
        float bowspritDamage, bowspritBrokeAt, bowspritSide, bowspritFallAge;
        Vector3 bowspritAngular, bowspritVelocity, bowspritRaiseFrom;
        Quaternion bowspritRaiseRotation;
        float bowspritRaiseAge, bowspritRepairTarget, bowspritRepairFrom;
        const float BowspritRaiseSeconds = 4.5f;
        LineRenderer bowspritTether;
        readonly List<Mesh> bowspritSlices = new List<Mesh>();
        readonly List<int> jibs = new List<int>();

        public bool HasBowsprit => bowsprit != null;
        bool BowspritDown;
        public bool BowspritRaising { get; private set; }
        public float BowspritRepairNeeded(float toHealth) =>
            HasBowsprit ? Mathf.Max(0f, toHealth - (1f - bowspritDamage * 0.01f)) : 0f;

        void BuildBowsprit()
        {
            if (hull == null) return;
            var spars = new List<MeshFilter>();
            var positions = new List<Vector3>();
            var filters = GetComponentsInChildren<MeshFilter>(true);
            foreach (var mf in filters)
            {
                string n = mf.name;
                if (n != "Bowsprit" && !n.StartsWith("Bowsprit_", StringComparison.Ordinal)) continue;
                if (mf.sharedMesh == null) continue;
                spars.Add(mf);
                if (n.Contains("_LOD")) continue;
                Matrix4x4 local = transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                if (mf.sharedMesh.isReadable)
                {
                    foreach (Vector3 v in mf.sharedMesh.vertices) positions.Add(local.MultiplyPoint3x4(v));
                }
                else
                {
                    Bounds b = mf.sharedMesh.bounds;
                    positions.Add(local.MultiplyPoint3x4(b.center - Vector3.forward * b.extents.z));
                    positions.Add(local.MultiplyPoint3x4(b.center + Vector3.forward * b.extents.z));
                }
            }
            if (positions.Count < 2) return;

            Vector3 forward = Vector3.forward * hull.bowSign;
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            foreach (var point in positions)
            {
                float z = Vector3.Dot(point, forward);
                min = Mathf.Min(min, z);
                max = Mathf.Max(max, z);
            }
            if (max - min < 1f) return;
            int nearCount = 0, farCount = 0;
            foreach (var point in positions)
            {
                float z = Vector3.Dot(point, forward);
                if (z - min < 0.6f) { bowspritHeel += point; nearCount++; }
                if (max - z < 0.6f) { bowspritTip += point; farCount++; }
            }
            bowspritHeel /= nearCount;
            bowspritTip /= farCount;
            float figure = FigureheadFront(filters, forward);
            float cut = Mathf.Clamp(figure + 0.4f, Mathf.Lerp(min, max, 0.23f), Mathf.Lerp(min, max, 0.76f));
            float cutT = Mathf.InverseLerp(Vector3.Dot(bowspritHeel, forward), Vector3.Dot(bowspritTip, forward), cut);
            bowspritHeel = Vector3.Lerp(bowspritHeel, bowspritTip, cutT);
            bowsprit = new GameObject("BowspritDamagePivot").transform;
            bowsprit.SetParent(transform, false);
            bowsprit.localPosition = bowspritHeel;
            if (!Looks.Off)
            {
                var lods = GetComponentInChildren<LODGroup>(true);
                foreach (var spar in spars) SplitBowspritSpar(spar, forward, cut, lods);
            }

            if (sails != null)
            {
                foreach (var yard in sails.yards)
                    if (yard != null && yard.name.IndexOf("sprit", StringComparison.OrdinalIgnoreCase) >= 0)
                        yard.SetParent(bowsprit, true);
                for (int i = 0; i < sails.sails.Length; i++)
                    if (IsBowspritSail(sails.sails[i])) jibs.Add(i);
            }

            Debug.Log($"[Masts] {name}: bowsprit split at the figurehead ({spars.Count} spar meshes, {jibs.Count} sails, {cut:F1} m along)", this);
        }

        float FigureheadFront(MeshFilter[] filters, Vector3 forward)
        {
            float front = float.NegativeInfinity;
            foreach (var mf in filters)
            {
                if (mf.sharedMesh == null || mf.name.Contains("_LOD")) continue;
                bool figurehead = mf.name.IndexOf("figurehead", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!figurehead && mf.TryGetComponent(out MeshRenderer renderer))
                    foreach (var material in renderer.sharedMaterials)
                        if (material != null && material.name.IndexOf("figurehead", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            figurehead = true;
                            break;
                        }
                if (!figurehead) continue;
                Matrix4x4 toShip = transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                Bounds bounds = mf.sharedMesh.bounds;
                Vector3 z = toShip.GetRow(2);
                float extent = Vector3.Dot(new Vector3(Mathf.Abs(z.x), Mathf.Abs(z.y), Mathf.Abs(z.z)), bounds.extents);
                front = Mathf.Max(front, Vector3.Dot(toShip.MultiplyPoint3x4(bounds.center), forward) + extent);
            }
            return float.IsNegativeInfinity(front) ? Mathf.Max(hull.zMin * hull.bowSign, hull.zMax * hull.bowSign) : front;
        }

        void SplitBowspritSpar(MeshFilter filter, Vector3 forward, float cut, LODGroup group)
        {
            Mesh source = filter.sharedMesh;
            Transform spar = filter.transform;
            Matrix4x4 toShip = transform.worldToLocalMatrix * spar.localToWorldMatrix;
            if (!source.isReadable || !filter.TryGetComponent(out MeshRenderer original))
            {
                if (Vector3.Dot(toShip.MultiplyPoint3x4(source.bounds.center), forward) > cut)
                    spar.SetParent(bowsprit, true);
                return;
            }

            Vector3[] vertices = source.vertices;
            var side = new float[vertices.Length];
            bool inside = false, outside = false;
            Vector3 axis = (bowspritTip - bowspritHeel).normalized;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 at = toShip.MultiplyPoint3x4(vertices[i]);
                Vector3 radial = Vector3.ProjectOnPlane(at - bowspritHeel, axis);
                float around = Mathf.Atan2(radial.y, radial.x);
                float torn = 0.19f * Mathf.Sin(around * 5f) + 0.075f * Mathf.Cos(around * 9f + 0.6f);
                side[i] = Vector3.Dot(at, forward) - cut + torn;
                inside |= side[i] < 0f;
                outside |= side[i] > 0f;
            }
            if (!inside || !outside)
            {
                if (outside && !spar.IsChildOf(bowsprit)) spar.SetParent(bowsprit, true);
                else if (inside && spar.IsChildOf(bowsprit)) spar.SetParent(transform, true);
                return;
            }

            Vector3 cutNormal = toShip.transpose.MultiplyVector(forward).normalized;
            filter.sharedMesh = ClipSpar(source, vertices, side, cutNormal, false);
            bowspritSlices.Add(filter.sharedMesh);
            if (spar.IsChildOf(bowsprit)) spar.SetParent(transform, true);
            var tip = new GameObject(spar.name + "_Outer");
            tip.layer = spar.gameObject.layer;
            var t = tip.transform;
            t.SetParent(bowsprit, false);
            t.SetPositionAndRotation(spar.position, spar.rotation);
            Vector3 scale = bowsprit.lossyScale;
            t.localScale = Vector3.Scale(spar.lossyScale, new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z));
            Mesh outer = ClipSpar(source, vertices, side, -cutNormal, true);
            tip.AddComponent<MeshFilter>().sharedMesh = outer;
            bowspritSlices.Add(outer);
            var draw = tip.AddComponent<MeshRenderer>();
            draw.sharedMaterials = original.sharedMaterials;
            draw.shadowCastingMode = original.shadowCastingMode;
            draw.receiveShadows = original.receiveShadows;
            draw.renderingLayerMask = original.renderingLayerMask;
            draw.lightProbeUsage = original.lightProbeUsage;
            draw.reflectionProbeUsage = original.reflectionProbeUsage;
            if (group != null) AddToLods(group, original, draw);
        }

        readonly struct SparVertex
        {
            public readonly int a, b;
            public readonly float t;
            public SparVertex(int a, int b, float t) { this.a = a; this.b = b; this.t = t; }
        }

        // The imported mast's faces span its break planes. Clip their edges before
        // either half moves. The fracture face at the foot is shown by ShipMasts.
        public static Mesh ClipMastAtHeight(Mesh source, Matrix4x4 toMast, float height, bool above)
        {
            Vector3[] vertices = source.vertices;
            var side = new float[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
                side[i] = toMast.MultiplyPoint3x4(vertices[i]).y - height;
            return ClipSpar(source, vertices, side, above ? Vector3.down : Vector3.up, above, false);
        }

        static Mesh ClipSpar(Mesh source, Vector3[] vertices, float[] side, Vector3 normal, bool outer, bool closeFace = true)
        {
            int subs = source.subMeshCount;
            int levels = Mathf.Max(1, source.lodCount);
            var corners = new List<SparVertex>();
            var cornerIndices = new Dictionary<(int, int), int>();
            var polygon = new List<SparVertex>(4);
            var cutRim = new List<SparVertex>();
            var indices = new List<int>[subs, levels];
            float keep = outer ? 1f : -1f;
            for (int sub = 0; sub < subs; sub++)
                for (int lod = 0; lod < levels; lod++)
                {
                    var tris = levels > 1 ? source.GetIndices(sub, lod, true) : source.GetTriangles(sub);
                    var dst = indices[sub, lod] = new List<int>();
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        polygon.Clear();
                        int last = tris[i + 2];
                        for (int j = i; j < i + 3; j++)
                        {
                            int next = tris[j];
                            bool lastIn = keep * side[last] >= 0f, nextIn = keep * side[next] >= 0f;
                            if (lastIn != nextIn)
                            {
                                var edge = new SparVertex(last, next, side[last] / (side[last] - side[next]));
                                polygon.Add(edge);
                                if (closeFace && lod == 0) cutRim.Add(edge);
                            }
                            if (nextIn) polygon.Add(new SparVertex(next, next, 0f));
                            last = next;
                        }
                        if (polygon.Count < 3) continue;
                        int start = AddCorner(polygon[0]);
                        int previous = AddCorner(polygon[1]);
                        for (int j = 1; j + 1 < polygon.Count; j++)
                        {
                            int next = AddCorner(polygon[j + 1]);
                            if (start != previous && previous != next && start != next)
                            {
                                dst.Add(start);
                                dst.Add(previous);
                                dst.Add(next);
                            }
                            previous = next;
                        }
                    }
                }

            Vector3 Point(SparVertex v) => Vector3.Lerp(vertices[v.a], vertices[v.b], v.t);
            int capStart = corners.Count;
            // One cap per separate piece cut: a mesh may hold many (a bowsprit with its ropes), and one cap over them all
            // is a black sheet stretched from rope to rope (#268)
            foreach (var rim in CutRims())
            {
                int rimStart = corners.Count;
                Vector3 centre = Vector3.zero;
                foreach (var v in rim) centre += Point(v);
                centre /= rim.Count;
                Vector3 x = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                Vector3 y = Vector3.Cross(normal, x);
                float Key(SparVertex v)
                {
                    Vector3 d = Point(v) - centre;
                    return Mathf.Atan2(Vector3.Dot(y, d), Vector3.Dot(x, d));
                }
                rim.Sort((a, b) => Key(a).CompareTo(Key(b)));
                corners.AddRange(rim);
                for (int lod = 0; lod < levels; lod++)
                    for (int i = 1; i + 1 < rim.Count; i++)
                    {
                        indices[0, lod].Add(rimStart);
                        indices[0, lod].Add(rimStart + i);
                        indices[0, lod].Add(rimStart + i + 1);
                    }
            }

            var result = new Mesh { name = source.name + (outer ? "_Outer" : "_Stump"), indexFormat = IndexFormat.UInt32 };
            var points = new List<Vector3>(corners.Count);
            var normals = new List<Vector3>(corners.Count);
            Vector3[] sourceNormals = source.normals;
            foreach (var v in corners)
            {
                points.Add(Point(v));
                Vector3 n = sourceNormals.Length == vertices.Length ? Vector3.Lerp(sourceNormals[v.a], sourceNormals[v.b], v.t).normalized : normal;
                normals.Add(points.Count > capStart ? normal : n);
            }
            result.SetVertices(points);
            result.SetNormals(normals);
            var tangents = source.tangents;
            if (tangents.Length == vertices.Length)
            {
                var mapped = new List<Vector4>(corners.Count);
                foreach (var v in corners) mapped.Add(Vector4.Lerp(tangents[v.a], tangents[v.b], v.t));
                result.SetTangents(mapped);
            }
            var colors = source.colors;
            if (colors.Length == vertices.Length)
            {
                var mapped = new List<Color>(corners.Count);
                foreach (var v in corners) mapped.Add(Color.Lerp(colors[v.a], colors[v.b], v.t));
                result.SetColors(mapped);
            }
            var uv = new List<Vector4>();
            for (int ch = 0; ch < 8; ch++)
            {
                if (!source.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) continue;
                source.GetUVs(ch, uv);
                if (uv.Count != vertices.Length) continue;
                var mapped = new List<Vector4>(corners.Count);
                foreach (var v in corners) mapped.Add(Vector4.Lerp(uv[v.a], uv[v.b], v.t));
                result.SetUVs(ch, mapped);
            }
            result.subMeshCount = subs;
            var lodRanges = new MeshLodRange[subs][];
            for (int sub = 0; sub < subs; sub++)
            {
                var all = new List<int>();
                var ranges = new MeshLodRange[levels];
                for (int lod = 0; lod < levels; lod++)
                {
                    ranges[lod] = new MeshLodRange((uint)all.Count, (uint)indices[sub, lod].Count);
                    all.AddRange(indices[sub, lod]);
                }
                result.SetIndices(all, MeshTopology.Triangles, sub);
                lodRanges[sub] = ranges;
            }
            if (levels > 1)
            {
                result.lodCount = levels;
                result.lodSelectionCurve = source.lodSelectionCurve;
                for (int sub = 0; sub < subs; sub++) result.SetLods(lodRanges[sub], sub);
            }
            result.RecalculateBounds();
            return result;

            // cutRim holds the cut's segments, two ends each; segments that touch (to 1 mm: seams double the vertices) are one piece
            List<List<SparVertex>> CutRims()
            {
                var ids = new Dictionary<Vector3Int, int>();
                var parent = new List<int>();
                var ends = new int[cutRim.Count];
                for (int i = 0; i < cutRim.Count; i++)
                {
                    var key = Vector3Int.RoundToInt(Point(cutRim[i]) * 1000f);
                    if (!ids.TryGetValue(key, out ends[i]))
                    {
                        ids.Add(key, ends[i] = parent.Count);
                        parent.Add(ends[i]);
                    }
                }
                for (int i = 0; i + 1 < ends.Length; i += 2) parent[Root(ends[i])] = Root(ends[i + 1]);
                var byRoot = new Dictionary<int, List<SparVertex>>();
                var rims = new List<List<SparVertex>>();
                for (int i = 0; i < cutRim.Count; i++)
                {
                    int root = Root(ends[i]);
                    if (!byRoot.TryGetValue(root, out var rim))
                    {
                        byRoot.Add(root, rim = new List<SparVertex>());
                        rims.Add(rim);
                    }
                    rim.Add(cutRim[i]);
                }
                rims.RemoveAll(rim => rim.Count < 6);   // fewer than three segments close nothing
                return rims;

                int Root(int i)
                {
                    while (parent[i] != i) i = parent[i] = parent[parent[i]];
                    return i;
                }
            }

            int AddCorner(SparVertex v)
            {
                if (v.t <= 0f) v = new SparVertex(v.a, v.a, 0f);
                else if (v.t >= 1f) v = new SparVertex(v.b, v.b, 0f);
                var key = (Mathf.Min(v.a, v.b), Mathf.Max(v.a, v.b));
                if (cornerIndices.TryGetValue(key, out int index)) return index;
                index = corners.Count;
                corners.Add(v);
                cornerIndices.Add(key, index);
                return index;
            }
        }

        bool IsBowspritSail(ShipSails.Sail sail)
        {
            if (!HasBowsprit) return false;
            if (sail.frame != null) return sail.frame.IsChildOf(bowsprit);
            return sail.kind == ShipSails.SailKind.Staysail &&
                (sail.name.IndexOf("jib", StringComparison.OrdinalIgnoreCase) >= 0 || AtBowsprit(sail.p0));
        }

        bool AtBowsprit(Vector3 point)
        {
            if (!HasBowsprit) return false;
            Vector3 axis = bowspritTip - bowspritHeel;
            float t = Vector3.Dot(point - bowspritHeel, axis) / axis.sqrMagnitude;
            return t >= 0.25f && t <= 1.12f && (point - bowspritHeel - t * axis).sqrMagnitude < 4f;
        }

        public void DamageBowsprit(float damage, float sectionHP, Vector3 shot)
        {
            if (!HasBowsprit || BowspritDown || damage <= 0f) return;
            bowspritDamage = Mathf.Min(100f, bowspritDamage + damage * 100f / Mathf.Max(sectionHP, 1f));
            if (bowspritDamage < 100f) return;
            BowspritDown = true;
            bowspritSide = transform.InverseTransformDirection(shot).x < 0f ? -1f : 1f;
            bowspritBrokeAt = Time.time;
            bowspritFallAge = 0f;
            bowspritVelocity = new Vector3(0.65f * bowspritSide, 0f, 0.48f * hull.bowSign);
            bowspritAngular = Vector3.zero;
            if (masts.Length > 0) bowspritTether = EnableTether(0, bowspritTether);
            zones?.SetBowspritActive(false);
            foreach (int i in jibs)
                sails.FreezeSail(i, bowsprit, true);
            UpdateRopes();
            Debug.Log($"[Masts] {name}: bowsprit broke and hangs alongside", this);
        }

        public void RepairBowsprit(float target, float share)
        {
            if (bowspritDamage <= target || share <= 0f) return;
            if (BowspritDown && !BowspritRaising)
            {
                BowspritRaising = true;
                bowspritRaiseAge = 0f;
                bowspritRaiseFrom = bowsprit.localPosition;
                bowspritRaiseRotation = bowsprit.localRotation;
                bowspritRepairFrom = bowspritDamage;
                bowspritRepairTarget = target;
            }
            bowspritDamage = Mathf.Lerp(bowspritDamage, target, Mathf.Clamp01(share));
        }

        void RestoreBowsprit()
        {
            if (!HasBowsprit || (bowspritDamage <= 0f && !BowspritDown)) return;
            bowspritDamage = 0f;
            RestoreBowspritPose();
        }

        void RestoreBowspritPose(bool easeBundledCanvas = false)
        {
            BowspritDown = BowspritRaising = false;
            if (bowspritTether != null) bowspritTether.enabled = false;
            bowsprit.localPosition = bowspritHeel;
            bowsprit.localRotation = Quaternion.identity;
            zones?.SetBowspritActive(true);
            foreach (int i in jibs)
                if (!StayGone(i)) sails.UnfreezeSail(i, easeBundledCanvas);
            UpdateRopes();
        }

        void UpdateBowsprit(float dt)
        {
            if (!BowspritDown) return;
            if (BowspritRaising)
            {
                AnimateBowspritRepair(dt);
                return;
            }
            if (Looks.Off) return;
            dt = Mathf.Min(0.04f, dt);
            bowspritFallAge += dt;
            Vector3 gravity = transform.InverseTransformDirection(Physics.gravity);
            Vector3 spar = bowspritTip - bowspritHeel;
            Vector3 axis = spar.normalized;

            // The heel comes loose, drops a short way and is caught outside the foredeck.
            float catchStay = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.18f, 0.65f, bowspritFallAge));
            float half = hull.HalfWidthAt(bowspritHeel.z);
            Vector3 hang = bowspritHeel + new Vector3(bowspritSide * (half + 0.5f), -0.65f, hull.bowSign * 0.65f);
            Vector3 tension = ((hang - bowsprit.localPosition) * 20f - bowspritVelocity * 7f - gravity * 0.9f) * catchStay;
            bowspritVelocity += (gravity + tension) * dt;
            bowsprit.localPosition += bowspritVelocity * dt;

            // Rotate down first. The stay leaves the tip close to the water while holding the spar alongside.
            float fall = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.12f, 1.7f, bowspritFallAge));
            float drop = Mathf.Clamp((hang.y - hull.waterlineY + 0.35f) / spar.magnitude, 0.22f, 0.6f);
            Vector3 hangsDown = new Vector3(bowspritSide * 0.46f, -drop, -hull.bowSign * Mathf.Sqrt(1f - 0.46f * 0.46f - drop * drop));
            Vector3 swingsDown = new Vector3(bowspritSide * 0.23f, -0.65f, hull.bowSign * 0.72f).normalized;
            Vector3 target = Vector3.Slerp(swingsDown, hangsDown, fall);
            Quaternion.FromToRotation(bowsprit.localRotation * axis, target).ToAngleAxis(out float angle, out Vector3 turn);
            if (angle > 180f) angle -= 360f;
            bowspritAngular += turn * (angle * 3.3f * dt);
            bowspritAngular *= Mathf.Exp(-2.35f * dt);
            bowspritAngular = Vector3.ClampMagnitude(bowspritAngular, 67f);
            float speed = bowspritAngular.magnitude;
            if (speed > 0.01f)
                bowsprit.localRotation = Quaternion.AngleAxis(speed * dt, bowspritAngular / speed) * bowsprit.localRotation;

            DrawBowspritTether(half, axis, spar.magnitude);
        }

        void AnimateBowspritRepair(float dt)
        {
            bowspritRaiseAge += dt;
            float time = Mathf.Clamp01(bowspritRaiseAge / BowspritRaiseSeconds);
            float repaired = Mathf.InverseLerp(bowspritRepairFrom, bowspritRepairTarget, bowspritDamage);
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Min(time, repaired));
            if (!Looks.Off)
            {
                bowsprit.localPosition = Vector3.Lerp(bowspritRaiseFrom, bowspritHeel, t) +
                    Vector3.up * (Mathf.Sin(Mathf.PI * t) * 1.1f);
                bowsprit.localRotation = Quaternion.Slerp(bowspritRaiseRotation, Quaternion.identity, t);
                Vector3 spar = bowspritTip - bowspritHeel;
                DrawBowspritTether(hull.HalfWidthAt(bowspritHeel.z), spar.normalized, spar.magnitude);
            }
            if (time >= 1f && bowspritDamage <= bowspritRepairTarget + 0.01f) RestoreBowspritPose(easeBundledCanvas: true);
        }

        void DrawBowspritTether(float half, Vector3 axis, float length)
        {
            if (bowspritTether == null || !bowspritTether.enabled) return;
            bowspritTether.SetPosition(0, transform.TransformPoint(bowspritHeel + new Vector3(half * bowspritSide * 0.7f, 0.35f, 0f)));
            bowspritTether.SetPosition(1, bowsprit.TransformPoint(axis * Mathf.Min(3f, length * 0.25f)));
        }

        void FixedUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("Bowsprit");
            if (rb == null || !BowspritDown) return;
            float settle = Mathf.Clamp01((Time.time - bowspritBrokeAt) / Mathf.Max(wreckSettle, 0.1f));
            if (BowspritRaising) settle *= 1f - Mathf.Clamp01(bowspritRaiseAge / BowspritRaiseSeconds);
            Vector3 point = transform.TransformPoint(bowspritHeel + Vector3.right * (bowspritSide * hull.HalfWidthAt(bowspritHeel.z)));
            Vector3 speed = rb.GetPointVelocity(point);
            speed.y = 0f;
            rb.AddForceAtPosition(-speed * (wreckDrag * rb.mass * settle), point, ForceMode.Force);
        }
    }
}
