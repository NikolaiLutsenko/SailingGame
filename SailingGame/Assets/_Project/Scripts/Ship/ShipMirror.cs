using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The ships in the sea's mirror (#165, MECHANICS.md M8.10; the setting M11.7): every masked hull's simple shape — the hull itself
    /// (its mask's widths, already on the GPU), each standing mast as a pole and the square sails set on it as one
    /// trapezoid — sent with the hull masks (ShipHull.PushMasks), at the same index. The sea's shader traces the reflected
    /// ray against them: "shape" mode draws them, SSR mode reads the real ship from the screen where the ray meets one and
    /// falls back to them off the screen. All in the ship's local space (the mask's world-to-local matrix), so heel and
    /// pitch come for free. Every ship is mirrored; in SSR mode only the <see cref="SsrShips"/> nearest to the camera by SSR,
    /// the rest by their shape. Only looks: nothing here with Looks.Off (the arena).
    /// </summary>
    public static class ShipMirror
    {
        public const int MaxMasts = 4;   // OCEAN_MIRROR_MASTS in OceanCommon.hlsl
        /// <summary>The bowsprit and the jib-boom past the hull's mask, m: inside the box the shader looks in.</summary>
        const float BowReach = 14f;
        /// <summary>The bulwark over the deck the hull's shape reaches up to, m.</summary>
        public const float Bulwark = 1.3f;

        /// <summary>The ships nearest to the camera that SSR mode reads from the screen; the others show their shape.</summary>
        const int SsrShips = 8;
        /// <summary>A ship that joins or leaves the nearest ones fades between the two over this long, s.</summary>
        const float SsrFade = 0.8f;
        /// <summary>The shape of a ship without SSR is reckoned once in so many frames (it is in her own space: she still moves every frame).</summary>
        const int FarEvery = 4;

        static readonly int BoxMinId = Shader.PropertyToID("_OceanMirrorBoxMin");
        static readonly int BoxMaxId = Shader.PropertyToID("_OceanMirrorBoxMax");
        static readonly int RoundId = Shader.PropertyToID("_OceanMirrorRound");
        static readonly int HullsId = Shader.PropertyToID("_OceanMirrorHulls");
        static readonly int MastId = Shader.PropertyToID("_OceanMirrorMast");
        static readonly int SailId = Shader.PropertyToID("_OceanMirrorSail");
        static readonly int SailDepthId = Shader.PropertyToID("_OceanMirrorSailDepth");

        static readonly Vector4[] boxMin = new Vector4[ShipHull.MaxMaskedHulls], boxMax = new Vector4[ShipHull.MaxMaskedHulls];
        static readonly Vector4[] round = new Vector4[ShipHull.MaxMaskedHulls];
        static readonly ShipHull[] slot = new ShipHull[ShipHull.MaxMaskedHulls];   // whose shape is in the arrays at n
        static readonly float[] away = new float[ShipHull.MaxMaskedHulls];
        static readonly Vector4[] mast = new Vector4[ShipHull.MaxMaskedHulls * MaxMasts];
        static readonly Vector4[] sail = new Vector4[ShipHull.MaxMaskedHulls * MaxMasts];
        static readonly Vector4[] sailDepth = new Vector4[ShipHull.MaxMaskedHulls * MaxMasts];

        /// <summary>Hull n's shape (ShipHull.PushMasks' index n).</summary>
        public static void Fill(int n, ShipHull h, ShipMasts masts, ShipSails sails)
        {
            if (slot[n] == h && h.mirrorSsr == 0f && (Time.frameCount + n) % FarEvery != 0) return;
            slot[n] = h;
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

        /// <summary>Which hulls have SSR (boxMax.w) and the circle round each on the sea, for the shader's first cheap test.</summary>
        static void Rank(int n)
        {
            var cam = Camera.main;
            Vector3 eye = cam != null ? cam.transform.position : Vector3.zero;
            for (int k = 0; k < n; k++)
            {
                var t = slot[k].transform;
                Vector3 lo = boxMin[k], hi = boxMax[k];
                Vector3 c = t.TransformPoint(0.5f * (lo + hi));
                float r = 0.5f * t.TransformVector(hi - lo).magnitude;   // the whole box's sphere: heel and pitch stay inside
                round[k] = new Vector4(c.x, c.z, r * r, 0f);
                away[k] = (t.position - eye).sqrMagnitude;
            }
            for (int k = 0; k < n; k++)
            {
                int nearer = 0;
                for (int j = 0; j < n; j++) if (away[j] < away[k] || (away[j] == away[k] && j < k)) nearer++;
                float want = nearer < SsrShips ? 1f : 0f;
                var h = slot[k];
                h.mirrorSsr = h.mirrorSsr < 0f ? want : Mathf.MoveTowards(h.mirrorSsr, want, Time.unscaledDeltaTime / SsrFade);
                boxMax[k].w = h.mirrorSsr;
            }
        }

        /// <summary>How far the waves may turn a mirrored ray aside, degrees: a ship this much off the view may still be in the mirror.</summary>
        const float WaveTurn = 30f;

        /// <summary>
        /// A bit for each hull the sea of this view can mirror (_OceanMirrorHulls). The mirrored ray goes on away from the
        /// camera, so a ship well aside of the view or behind it is in no pixel. All of them when the view looks steeply
        /// down (it has the sea all round) or the camera is by the ship.
        /// </summary>
        static int InView(int n)
        {
            int all = (1 << n) - 1;
            var cam = Camera.main;
            if (cam == null) return all;
            var t = cam.transform;
            Vector3 f = t.forward;
            float up = Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad), right = up * cam.aspect;
            var ahead = new Vector2(f.x, f.z);
            if (cam.orthographic || ahead.magnitude < 0.3f) return all;
            float wide = 0f;
            for (int c = 0; c < 4; c++)
            {
                Vector3 d = f + t.right * ((c & 1) == 0 ? right : -right) + t.up * ((c & 2) == 0 ? up : -up);
                var flat = new Vector2(d.x, d.z);
                if (Vector2.Dot(flat, ahead) <= 0f) return all;   // the view goes round past straight down
                wide = Mathf.Max(wide, Vector2.Angle(flat, ahead));
            }
            int bits = 0;
            Vector3 eye = t.position;
            for (int k = 0; k < n; k++)
            {
                var to = new Vector2(round[k].x - eye.x, round[k].y - eye.z);
                float far = to.magnitude, r = Mathf.Sqrt(round[k].z);
                if (far <= r * 1.5f || Vector2.Angle(to, ahead) - Mathf.Asin(r / far) * Mathf.Rad2Deg <= wide + WaveTurn) bits |= 1 << k;
            }
            return bits;
        }

        /// <summary>Hulls n.. carry no shape; then all of it to the GPU.</summary>
        public static void Push(int n)
        {
            for (int k = n; k < ShipHull.MaxMaskedHulls; k++) { boxMin[k] = boxMax[k] = round[k] = Vector4.zero; slot[k] = null; }
            Rank(n);
            Shader.SetGlobalVectorArray(RoundId, round);
            Shader.SetGlobalFloat(HullsId, InView(n));
            Shader.SetGlobalVectorArray(BoxMinId, boxMin);
            Shader.SetGlobalVectorArray(BoxMaxId, boxMax);
            Shader.SetGlobalVectorArray(MastId, mast);
            Shader.SetGlobalVectorArray(SailId, sail);
            Shader.SetGlobalVectorArray(SailDepthId, sailDepth);
        }
    }
}
