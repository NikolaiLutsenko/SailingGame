using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// #250: the vertices of one pennant or ensign from its centre line (ShipPennants.Simulate), as ShipPennants.Write
    /// made them on the main thread: the same steps in the same order, in Burst. Everything it needs of the ship
    /// (matrices, the hoist's line, the spanker's belly) is read on the main thread and passed in.
    /// </summary>
    [BurstCompile]
    public struct PennantWriteJob : IJob
    {
        [ReadOnly] public NativeArray<Vector3> pos;       // the centre line, world: segs + 1
        [WriteOnly] public NativeArray<Vector3> verts;    // (segs + 1) x (rows + 1), the pennant's own space
        [WriteOnly] public NativeArray<Vector3> normals;

        public int segs, rows;
        public bool isEnsign, folds, offSail;
        public float length, width, taper;
        public float k, calm, ph3, ph4, seed;
        public float ripple;                 // ShipPennants.ensignRipple
        public float foldK, foldMax;
        public float belly, flagSide;
        public float leechGap, spankerMargin;
        public float3 halyUp, shipRight, outW;
        public float3 g0, g1, g2, g3;        // the spanker's corners, the ship's space
        public float4x4 toLocal, toShip;

        /// <summary>Vector3.Normalize: nothing left of a vector shorter than 1e-5.</summary>
        static float3 Norm(float3 v)
        {
            float m = math.length(v);
            return m > 1e-5f ? v / m : float3.zero;
        }

        /// <summary>ShipPennants.OffSpanker (#207): how far off the spanker's plane a point beside it must be, m.</summary>
        float OffSpanker(float3 l)
        {
            float u = 0.5f, v = 0.5f, chord = 1f, height = 1f;
            for (int n = 0; n < 2; n++)
            {
                float uc = math.saturate(u);
                float yt = math.lerp(g1.y, g2.y, uc), yb = math.lerp(g0.y, g3.y, uc);
                height = math.max(yt - yb, 0.5f);
                v = (yt - l.y) / height;
                float vc = math.saturate(v);
                float zm = math.lerp(g1.z, g0.z, vc), zl = math.lerp(g2.z, g3.z, vc);
                chord = math.max(math.abs(zl - zm), 0.5f);
                u = (l.z - zm) / (zl - zm >= 0f ? chord : -chord);
            }
            float fade = u > 1f ? 1f - (u - 1f) * chord / leechGap : u < 0f ? 1f + u * chord : 1f;
            if (v < 0f) fade *= 1f + v * height / 0.7f;
            else if (v > 1f) fade *= 1f - (v - 1f) * height / 0.7f;
            if (fade <= 0f) return 0f;
            float u1 = math.saturate(u), v1 = math.saturate(v);
            float profile = (0.75f * math.sin(math.PI * u1) + 0.25f * u1) * math.sin(math.PI * math.lerp(0.08f, 0.92f, v1));
            return math.min(fade, 1f) * (belly * profile + spankerMargin);
        }

        public void Execute()
        {
            int n = segs + 1, r = rows + 1;
            float3 up = new float3(0f, 1f, 0f);
            float3 prevW = up, prevN = shipRight;
            for (int i = 0; i < n; i++)
            {
                float s = i / (float)segs;
                float3 here = pos[i];
                float3 tangent = Norm(i < n - 1 ? (float3)pos[i + 1] - here : here - (float3)pos[i - 1]);
                // Across the ribbon: as near to up as the line along it allows, keeping the previous point's side
                float3 across;
                if (isEnsign) across = halyUp;
                else
                {
                    across = up - tangent * math.dot(up, tangent);
                    if (math.lengthsq(across) < 1e-4f) across = prevW - tangent * math.dot(prevW, tangent);
                    across = Norm(across);
                    if (math.dot(across, prevW) < 0f) across = -across;
                }
                prevW = across;
                float3 normal = math.cross(tangent, across);
                float square = math.length(normal);   // how square the cloth stands to its hoist here
                normal = square > 1e-4f ? normal / square : prevN;
                prevN = normal;
                float half = width * math.lerp(1f, taper, s) * 0.5f;
                float3 c = here - across * (width * 0.5f);
                if (offSail && i > 0)
                {
                    float push = 0f;
                    for (int j = 0; j <= 2; j++)
                    {
                        float3 l = math.transform(toShip, c + across * ((j - 1) * half));
                        push = math.max(push, OffSpanker(l) - (l.x - g2.x) * flagSide);
                    }
                    c += outW * push;
                }
                float3 nl = math.rotate(toLocal, normal);
                float rip = isEnsign ? ripple * width * s * calm : 0f;
                float x = s * length;
                float fold = 0f;
                if (isEnsign && folds)
                {
                    float spare = math.min(1f / math.max(square, 0.3f) - 1f, 0.5f);
                    float t = math.saturate(s / 0.25f);
                    t = -2f * t * t * t + 3f * t * t;   // Mathf.SmoothStep(0, 1, ...)
                    fold = math.min(0.6f * math.sqrt(math.max(spare, 0f)) / foldK * 2f, foldMax) * t;
                }
                for (int j = 0; j < r; j++)
                {
                    float f = j / (float)rows;
                    float3 q = c + across * ((f * 2f - 1f) * half);
                    if (rip > 0f) q += normal * (rip * math.sin(k * 1.3f * x - ph4 + f * 2.6f + seed));
                    if (fold > 0f)
                    {
                        float ph = foldK * x - 0.3f * ph3 + 0.9f * f + 1.9f * seed;
                        q += normal * (fold * math.lerp(1f, 0.55f, f) * (math.sin(ph) + 0.35f * math.sin(2.3f * ph + 1.7f)));
                    }
                    verts[i * r + j] = math.transform(toLocal, q);
                    normals[i * r + j] = nl;
                }
            }
        }
    }
}
