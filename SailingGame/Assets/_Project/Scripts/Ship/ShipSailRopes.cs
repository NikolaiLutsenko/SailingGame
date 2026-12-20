using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    /// <summary>
    /// The ropes that hold the sails' free lower corners (MECHANICS.md -> M7.4), one a corner: a course's to the ship's side
    /// (its sheet, led aft; the clew braced round forward: its tack, led forward), a jib's or staysail's two sheets, one to
    /// each side (the lee one hauled taut, the weather one paid out slack: going about, the crew eases one and hauls the
    /// other, MECHANICS.md M2.12), a four-sided staysail's tack to the mast ahead, the spanker's to the deck, an upper square sail's sheet to the yard below. They follow the canvas (<see cref="ShipSails.Clew"/>). One mesh and one draw call
    /// per ship, any ship: the leads are found on her model (<see cref="SailRopeLeads"/>). Looks only. Added by ShipSails.
    /// </summary>
    [DefaultExecutionOrder(50)] // after ShipSails has its shapes
    public class ShipSailRopes : MonoBehaviour
    {
        const int Rings = 6, Sides = 3;
        const float Taut = 1.004f, Loose = 1.012f;  // length of a rope, share of the distance it spans
        const float Weather = 1.08f;                 // a weather sheet, paid out (its sag stops at 12% of the span)
        const float LeeSheetStart = 0.055f, LeeSheetFull = 0.23f;

        class Rope
        {
            public SailRopeLeads.Corner lead;
            public float length;
            public int sheetSide;   // a staysail's sheet: to lead.end (+1, the side of local x +) or lead.other (-1)
            public Vector3 End => sheetSide < 0 ? lead.other : lead.end;
        }

        struct Span { public float3 a, b; public float sag, radius; }

        struct Vertex { public float3 position, normal; public float4 tangent; }

        [BurstCompile(FloatMode = FloatMode.Fast)]
        struct TubeJob : IJob
        {
            [ReadOnly] public NativeArray<Span> spans;
            public NativeArray<Vertex> vertices;
            public NativeArray<float3> box;

            public void Execute()
            {
                float3 mn = float.MaxValue, mx = float.MinValue;
                for (int s = 0; s < spans.Length; s++)
                {
                    var sp = spans[s];
                    for (int r = 0; r < Rings; r++)
                    {
                        float t = (float)r / (Rings - 1);
                        float3 p = math.lerp(sp.a, sp.b, t) - new float3(0f, sp.sag * 4f * t * (1f - t), 0f);
                        float3 dir = math.normalizesafe(sp.b - sp.a - new float3(0f, sp.sag * 4f * (1f - 2f * t), 0f), new float3(0f, 0f, 1f));
                        float3 right = math.normalizesafe(math.cross(dir, math.abs(dir.y) < 0.95f ? new float3(0f, 1f, 0f) : new float3(1f, 0f, 0f)));
                        float3 up = math.cross(right, dir);
                        for (int k = 0; k < Sides; k++)
                        {
                            math.sincos(2f * math.PI * k / Sides, out float sn, out float cs);
                            float3 n = right * cs + up * sn;
                            vertices[(s * Rings + r) * Sides + k] = new Vertex { position = p + n * sp.radius, normal = n, tangent = new float4(dir, 1f) };
                        }
                        if (sp.radius > 0f) { mn = math.min(mn, p); mx = math.max(mx, p); }
                    }
                }
                box[0] = mn;
                box[1] = mx;
            }
        }

        readonly List<Rope> ropes = new List<Rope>();
        ShipSails sails;
        ShipHull hull;
        ShipMasts masts;
        Mesh mesh;
        MeshRenderer view;
        NativeArray<Span> spans;
        NativeArray<Vertex> verts;
        NativeArray<float3> box;

        const MeshUpdateFlags NoChecks = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds |
                                         MeshUpdateFlags.DontResetBoneBounds;

        void Awake()
        {
            sails = GetComponent<ShipSails>();
            hull = GetComponent<ShipHull>();
            masts = GetComponent<ShipMasts>();
            var material = RopeMaterial();
            if (sails == null || hull == null || material == null) { enabled = false; return; }
            var leads = SailRopeLeads.Of(hull, sails);
            if (leads == null) Debug.LogWarning($"[SailRopes] {name}: no leads for this model ({SailRopeLeads.KeyOf(hull, sails)}), no ropes: run SailingGame → Find Sail Rope Leads");
            else
                foreach (var c in leads.corners)
                {
                    if (c.kind != SailRopeLeads.Kind.Lee) { ropes.Add(new Rope { lead = c }); continue; }
                    ropes.Add(new Rope { lead = c, sheetSide = 1 });
                    ropes.Add(new Rope { lead = c, sheetSide = -1 });
                }
            if (ropes.Count == 0) { enabled = false; return; }
            BuildMesh(material);
        }

        /// <summary>The ropes of this ship already there (braces, lifts); none: any rope of hers.</summary>
        Material RopeMaterial()
        {
            var yard = GetComponent<ShipYardRopes>();
            if (yard != null)
                foreach (var r in yard.ropes)
                    if (r?.filter != null && r.filter.TryGetComponent<MeshRenderer>(out var mr) && mr.sharedMaterial != null) return mr.sharedMaterial;
            foreach (var mr in GetComponentsInChildren<MeshRenderer>(true))
                foreach (var m in mr.sharedMaterials)
                    if (m != null && m.name.Contains("Rope")) return m;
            return null;
        }

        void BuildMesh(Material material)
        {
            int n = ropes.Count * Rings * Sides;
            spans = new NativeArray<Span>(ropes.Count, Allocator.Persistent);
            verts = new NativeArray<Vertex>(n, Allocator.Persistent);
            box = new NativeArray<float3>(2, Allocator.Persistent);
            mesh = new Mesh { name = "SailRopes" };
            mesh.MarkDynamic();
            // The ship's surface shader wants her ship-space position in UV2 (dirt, shade); no UV3 normal = no planks
            mesh.SetVertexBufferParams(n,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 1),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord2, VertexAttributeFormat.Float32, 3, 1),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float32, 3, 1));
            var fixedData = new float[n * 8];
            var tris = new ushort[ropes.Count * (Rings - 1) * Sides * 6];
            int t = 0;
            for (int s = 0; s < ropes.Count; s++)
            for (int r = 0; r < Rings; r++)
            for (int k = 0; k < Sides; k++)
            {
                int v = (s * Rings + r) * Sides + k, next = (s * Rings + r) * Sides + (k + 1) % Sides;
                var lead = ropes[s].lead;
                Vector3 e = ropes[s].End;
                if (lead.kind == SailRopeLeads.Kind.Yard) e = sails.SailFrameToShip(sails.sails[lead.sail].frame).MultiplyPoint3x4(e);
                fixedData[v * 8] = (float)k / Sides;
                fixedData[v * 8 + 1] = r * 6f;
                fixedData[v * 8 + 2] = e.x; fixedData[v * 8 + 3] = e.y + 4f; fixedData[v * 8 + 4] = e.z;
                if (r == Rings - 1) continue;
                int b = v + Sides, bNext = next + Sides;
                tris[t++] = (ushort)v; tris[t++] = (ushort)b; tris[t++] = (ushort)next;
                tris[t++] = (ushort)next; tris[t++] = (ushort)b; tris[t++] = (ushort)bNext;
            }
            mesh.SetVertexBufferData(fixedData, 0, 0, fixedData.Length, 1, NoChecks);
            mesh.SetIndexBufferParams(tris.Length, IndexFormat.UInt16);
            mesh.SetIndexBufferData(tris, 0, 0, tris.Length, NoChecks);
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, tris.Length), NoChecks);

            // Under "Rig", so the see-through rig by the camera takes the ropes too (RigSeeThrough)
            var go = new GameObject("SailRopes");
            go.layer = gameObject.layer;
            go.transform.SetParent(transform.Find("Rig") != null ? transform.Find("Rig") : transform, false);
            go.transform.SetPositionAndRotation(transform.position, transform.rotation);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            view = go.AddComponent<MeshRenderer>();
            view.sharedMaterial = material;
            view.shadowCastingMode = ShadowCastingMode.Off;
            UpdateRopes(0f);
        }

        void LateUpdate()
        {
            if (view == null || !view.isVisible && !LeeSailOnScreen()) return;
            // #265: the canvas not shaped since, its corners are where they were: the ropes stay (the time owed goes into the next)
            ropeDt += Time.deltaTime;
            if (sails.ShapeSerial == lastSerial) return;
            using var perf = SailingGame.Core.PerfTimer.Measure("SailRopes");
            lastSerial = sails.ShapeSerial;
            UpdateRopes(ropeDt);
            ropeDt = 0f;
        }

        int lastSerial = -1;
        float ropeDt;

        bool LeeSailOnScreen()
        {
            // The rope mesh can be culled with its old bounds while a jib visible to the camera is being set again.
            foreach (var rope in ropes)
                if (rope.lead.kind == SailRopeLeads.Kind.Lee && SailShapeJob.StaysailClewSpread(sails.SeenOut(rope.lead.sail)) > LeeSheetStart &&
                    sails.CanvasOnScreen(rope.lead.sail)) return true;
            return false;
        }

        void UpdateRopes(float dt)
        {
            for (int i = 0; i < ropes.Count; i++)
            {
                var r = ropes[i];
                bool lee = r.lead.kind == SailRopeLeads.Kind.Lee;
                float sheetOut = lee ? sails.SeenOut(r.lead.sail) : 1f;
                float exposedClew = lee ? SailShapeJob.StaysailClewSpread(sheetOut) : 1f;
                float radius = r.lead.radius * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(LeeSheetStart, LeeSheetFull, exposedClew));
                if (radius <= 0f || masts != null && masts.SailRiggingHidden(r.lead.sail) || sails.ClewLoose(r.lead.sail, r.lead.side) || !sails.Clew(r.lead.sail, r.lead.side, out var clew))
                {
                    spans[i] = default;
                    r.length = 0f;
                    continue;
                }
                float slack = Taut;
                if (r.lead.kind == SailRopeLeads.Kind.Course)
                {
                    slack = 0.5f * (Taut + Loose);
                }
                else if (lee)
                {
                    // The lee sheet holds the clew, the weather one hangs slack; going about they change over
                    float leeShare = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.6f, 0.6f, sails.Leeward * r.sheetSide));
                    slack = Mathf.Lerp(Weather, Mathf.Lerp(Loose, Taut, sails.Fill), leeShare);
                }
                Vector3 end = r.lead.kind switch
                {
                    SailRopeLeads.Kind.Course => sails.CourseLead(r.lead),
                    SailRopeLeads.Kind.Lee => r.End,
                    _ => r.lead.end,
                };
                if (r.lead.kind == SailRopeLeads.Kind.Yard)
                    end = sails.SailFrameToShip(sails.sails[r.lead.sail].frame).MultiplyPoint3x4(end + sails.ClewShift(r.lead.sail, r.lead.side));
                // The crew keeps it at that length; a quick swing of the canvas pulls it taut or lets it sag
                float d = Vector3.Distance(clew, end);
                float paidOut = d * slack;
                float easing = lee ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.75f, 1f, sheetOut)) : 1f;
                // The sheet is hauled in or paid out with the moving clew. Its usual slack returns once the sail is set.
                r.length = r.length <= 0f ? paidOut : Mathf.Lerp(paidOut, r.length, easing * Mathf.Exp(-1.2f * dt));
                float sag = Mathf.Min(Mathf.Sqrt(0.375f * d * Mathf.Max(r.length - d, 0f)), 0.12f * d);
                spans[i] = new Span { a = clew, b = end, sag = sag, radius = radius };
            }
            new TubeJob { spans = spans, vertices = verts, box = box }.Run();
            mesh.SetVertexBufferData(verts, 0, 0, verts.Length, 0, NoChecks);
            Vector3 mn = box[0], mx = box[1];
            mesh.bounds = mn.x <= mx.x ? new Bounds((mn + mx) * 0.5f, mx - mn)
                                       : new Bounds(new Vector3(hull.centerX, hull.deckY + 10f, 0f), Vector3.one * 20f);
        }

        void OnDestroy()
        {
            if (spans.IsCreated) spans.Dispose();
            if (verts.IsCreated) verts.Dispose();
            if (box.IsCreated) box.Dispose();
            if (mesh != null) Destroy(mesh);
        }
    }
}
