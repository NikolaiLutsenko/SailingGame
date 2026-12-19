using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The ships in the sea's mirror (#165, MECHANICS.md M8.10; the setting M11.7): every masked hull's simple shape — the hull itself
    /// (its mask's widths, already on the GPU), each standing mast as a pole and the square sails set on it as one
    /// trapezoid — sent with the hull masks (ShipHull.PushMasks), at the same index. The sea's shader traces the reflected
    /// ray against them: "shape" mode draws them, SSR mode reads the real ship from the screen where the ray meets one and
    /// falls back to them off the screen. All in the ship's local space (the mask's world-to-local matrix), so heel and
    /// pitch come for free. Only looks: nothing here with Looks.Off (the arena).
    /// </summary>
    public static class ShipMirror
    {
        public const int MaxMasts = 4;   // OCEAN_MIRROR_MASTS in OceanCommon.hlsl
        /// <summary>The bowsprit and the jib-boom past the hull's mask, m: inside the box the shader looks in.</summary>
        const float BowReach = 14f;
        /// <summary>The bulwark over the deck the hull's shape reaches up to, m.</summary>
        public const float Bulwark = 1.3f;

        static readonly int BoxMinId = Shader.PropertyToID("_OceanMirrorBoxMin");
        static readonly int BoxMaxId = Shader.PropertyToID("_OceanMirrorBoxMax");
        static readonly int MastId = Shader.PropertyToID("_OceanMirrorMast");
        static readonly int SailId = Shader.PropertyToID("_OceanMirrorSail");
        static readonly int SailDepthId = Shader.PropertyToID("_OceanMirrorSailDepth");

        static readonly Vector4[] boxMin = new Vector4[ShipHull.MaxMaskedHulls], boxMax = new Vector4[ShipHull.MaxMaskedHulls];
        static readonly Vector4[] mast = new Vector4[ShipHull.MaxMaskedHulls * MaxMasts];
        static readonly Vector4[] sail = new Vector4[ShipHull.MaxMaskedHulls * MaxMasts];
        static readonly Vector4[] sailDepth = new Vector4[ShipHull.MaxMaskedHulls * MaxMasts];

        /// <summary>Hull n's shape (ShipHull.PushMasks' index n).</summary>
        public static void Fill(int n, ShipHull h, ShipMasts masts, ShipSails sails)
        {
            var t = h.transform;
            float beam = 0f;
            if (h.halfWidths != null) foreach (float w in h.halfWidths) beam = Mathf.Max(beam, w);
            float top = h.deckY + Bulwark, span = beam, zLo = h.maskZMin, zHi = h.maskZMax;
            int count = 0;
            for (int i = 0; i < MaxMasts; i++)
            {
                int k = n * MaxMasts + i;
                mast[k] = sail[k] = sailDepth[k] = Vector4.zero;
            }
            if (masts != null)
                for (int i = 0; i < masts.Count && count < MaxMasts; i++)
                {
                    var m = masts.masts[i];
                    if (m.pivot == null || masts.IsDown(i)) continue;
                    Vector3 foot = t.InverseTransformPoint(m.pivot.position);
                    Vector3 head = t.InverseTransformPoint(masts.StandingTop(i));
                    int k = n * MaxMasts + count++;
                    mast[k] = new Vector4(0.5f * (foot.x + head.x), 0.5f * (foot.z + head.z), Mathf.Max(foot.y, h.deckY), head.y);
                    top = Mathf.Max(top, head.y);
                    zLo = Mathf.Min(zLo, foot.z - 3f);
                    zHi = Mathf.Max(zHi, foot.z + 3f);
                    if (sails == null || !sails.isActiveAndEnabled) continue;
                    // The square sails set on this mast and still on it: one trapezoid from the lowest foot to the highest head
                    float lo = float.MaxValue, hi = float.MinValue, wLo = 0f, wHi = 0f, depth = 0f;
                    for (int s = 0; s < sails.sails.Length; s++)
                    {
                        var sl = sails.sails[s];
                        if (sl.kind != ShipSails.SailKind.Square || sl.frame == null || !sl.frame.IsChildOf(m.pivot)) continue;
                        float o = sails.SeenOut(s);
                        if (o < 0.3f) continue;
                        Vector3 a = t.InverseTransformPoint(sl.frame.TransformPoint(sl.p0));
                        Vector3 b = t.InverseTransformPoint(sl.frame.TransformPoint(sl.p1));
                        if (a.y > head.y + 0.5f) continue;   // its part shot away
                        float headY = a.y, footY = Mathf.Lerp(a.y, b.y, o);
                        if (footY < lo) { lo = footY; wLo = Mathf.Max(sl.w0, sl.w1); }
                        if (headY > hi) { hi = headY; wHi = sl.w0; }
                        // braced round, the yard's arm reaches fore and aft; the belly too
                        Vector3 yard = t.InverseTransformDirection(sl.frame.right);
                        float along = Mathf.Abs(yard.z) / Mathf.Max(new Vector2(yard.x, yard.z).magnitude, 1e-3f);
                        depth = Mathf.Max(depth, sl.w0 * along + 1.2f);
                        span = Mathf.Max(span, Mathf.Max(sl.w0, sl.w1));
                    }
                    if (hi > lo)
                    {
                        sail[k] = new Vector4(lo, hi, wLo, wHi);
                        sailDepth[k] = new Vector4(depth, 0f, 0f, 0f);
                        zLo = Mathf.Min(zLo, foot.z - depth);
                        zHi = Mathf.Max(zHi, foot.z + depth);
                    }
                }
            if (h.bowSign > 0f) zHi = Mathf.Max(zHi, h.maskZMax + BowReach); else zLo = Mathf.Min(zLo, h.maskZMin - BowReach);
            boxMin[n] = new Vector4(h.centerX - span - 0.5f, h.waterlineY - 0.5f, zLo, count);
            boxMax[n] = new Vector4(h.centerX + span + 0.5f, top + 0.5f, zHi, 0f);
        }

        /// <summary>Hulls n.. carry no shape; then all of it to the GPU.</summary>
        public static void Push(int n)
        {
            for (int k = n; k < ShipHull.MaxMaskedHulls; k++) { boxMin[k] = Vector4.zero; boxMax[k] = Vector4.zero; }
            Shader.SetGlobalVectorArray(BoxMinId, boxMin);
            Shader.SetGlobalVectorArray(BoxMaxId, boxMax);
            Shader.SetGlobalVectorArray(MastId, mast);
            Shader.SetGlobalVectorArray(SailId, sail);
            Shader.SetGlobalVectorArray(SailDepthId, sailDepth);
        }
    }
}
