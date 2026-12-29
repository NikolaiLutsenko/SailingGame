using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// v17 (MECHANICS.md M19.28): the build of a high island, on top of its archetype — what its skyline looks like
    /// from the sea. Never renumber.
    /// </summary>
    public enum IslandForm
    {
        Plain = 0,         // as the archetype makes it
        Tableland = 1,     // a flat top behind sea cliffs all round
        Cuesta = 2,        // a tilted slab: a long gentle slope from one coast up to an escarpment over the other
        Twin = 3,          // two massifs and a low saddle between them
        Amphitheatre = 4,  // a flank that slid into the sea: a wide bowl open to the coast under a headwall
        Terraced = 5,      // broad steps up from the coast (raised old shores)
    }

    /// <summary>General island character. Noise gives each one its own face on top of this. Never renumber.</summary>
    public enum IslandArchetype
    {
        Mountain = 0,   // high massif with several peaks and valleys, cliffs on part of the coast
        Ridge = 1,      // long narrow island with a jagged spine
        Crescent = 2,   // horseshoe around a sheltered bay
        Cay = 3,        // low sandy island on a wide shallow bank
        Skerries = 4,   // small rocky stacks; some of them hidden just under the water
        Sandbank = 5,   // underwater bank, top 1…6 m deep
        Atoll = 6,      // reef ring around a lagoon, sandy islets on the ring
        Hills = 7,      // low rolling island with beaches (forest)
        Mainland = 8,   // v16: a long coast with a mountain range whose far shore is the map's edge (Coast / Strait maps)
    }

    static class MapMath
    {
        public static float Saturate(float x) => x < 0f ? 0f : (x > 1f ? 1f : x);
        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
        /// <summary>Absolute difference of two angles, 0…π.</summary>
        public static float AngleDiff(float a, float b)
        {
            float d = (a - b) % 6.2831853f;
            if (d < 0f) d += 6.2831853f;
            return d > 3.14159265f ? 6.2831853f - d : d;
        }
        public static float Smoothstep(float e0, float e1, float x)
        {
            float t = Saturate((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }
    }

    /// <summary>
    /// One island (or underwater bank / atoll): placement, shape parameters and its height functions.
    /// The shape is a doubly warped ellipse with extra lobes and a rough coast: s = 1 at the center, 0 on the coast,
    /// negative in the sea. An island draws only its land; the sea floor around it is built by the generator from the
    /// distance to the nearest coast and this island's <see cref="Shelf"/> and reef parameters.
    /// </summary>
    [Serializable]
    public class Island
    {
        public int id;
        public IslandArchetype type;
        public float x, z;              // center, m
        public float radius;            // semi-major axis, m
        public float aspect;            // minor / major
        public float angle;             // rotation, rad
        /// <summary>#375, in the career's world: its highest ground as the terrain has it, m, the whole island's, whatever part of it
        /// a window holds (WorldTerrain.MakeIsland); 0: not known, taken from the map.</summary>
        public float top;
        public float peak;              // highest point, m (≤ 0: submerged, = depth of the top; atoll: islet height)
        public float exponent;          // dome profile: < 1 rounded, > 1 peaked
        public float ridgeAmount;       // 0…1: how much ridged noise carves peaks and valleys
        public float ridgeScale;        // wavelength of the ridges, in radii
        public float massif;            // 0…1: one side of the island higher than the other
        // v11 (2026-12-09, the user: "all the islands went flat… even a big volcano crater would be a good idea"):
        // a volcano — a concave cone with a crater at the top: the crater's width as a share of the way from the coast to
        // the summit (0 = no crater) and how deep it sinks below the rim, as a share of the rim's height
        public float crater, craterDepth;
        public float cliffiness;        // −1…1: bias of the coast toward beach (−) or cliff (+)
        public float cliffHeight;       // m
        public float warp;              // large-scale shape warp, in radii
        public float coast;             // coastline noise (capes, coves, islets), in radii
        // Bays cut out of the outline: center (u, v) in major radii, radius in major radii, aspect, rotation (rad).
        public float[] bayU = new float[0], bayV = new float[0], bayR = new float[0], bayA = new float[0], bayRot = new float[0];
        public float bend;              // bends the major axis into an arc (ridges, sandbanks), in radii at the tips
        // Extra lobes merged with the main ellipse (peninsulas, a second massif): center (u, v) in local radii,
        // radius in radii, aspect. Empty = a single ellipse.
        public float[] lobeU = new float[0], lobeV = new float[0], lobeR = new float[0], lobeA = new float[0];
        public float[] lobeH = new float[0];   // height of each lobe relative to the main massif (lower spurs, not equal peaks)
        public float shelfWidthBeach, shelfDepthBeach, dropBeach;   // sea floor off a beach: width m, depth m, slope beyond
        public float shelfWidthCliff, shelfDepthCliff, dropCliff;   // sea floor off a cliff
        public float reefDist, reefWidth, reefCrest;                // fringing reef: m off the beach, m wide, crest depth m (0 = no reef)
        // The fringing reef runs only along arcs of the coast: direction (world angle, rad) and half-width (rad) of
        // up to two arcs (half-width 0 = no second arc; ≥ π = the whole ring).
        public float reefAng, reefSpan, reefAng2, reefSpan2;
        public float atollOpenAng, atollOpenSpan;                   // atoll: side where the rim is missing (span 0 = closed)
        /// <summary>Flat sandbank whose top is 4–6 m deep: a frigate sails over it, a ship of the line does not. No corals.</summary>
        public bool passBank;
        public float rimWidth, lagoonDepth;                         // atoll: rim width in radii, lagoon depth m
        public float sandLine = 2.5f;   // gentle ground below this height is sand, m
        public float forest = 0.5f;     // 0…1: share of vegetated ground that is forest rather than grass and scrub
        public float rockLine = 999f;   // bare rock above this height, m
        public ulong noiseSeed;
        /// <summary>An island of the career world (M22.8): its rock comes from its own seed and theme, whatever map it lies on.</summary>
        public bool home;
        public int homeSeed;
        public MapTheme homeTheme;
        public int variant;             // Cay: 0 round, 1 curved spit, 2 group of islets. Sandbank: 0 arc, 1 patch, 2 group of patches
        // v6 (user 2026-12-09): a channel cut right through the island, "like a river one can sail along" —
        // a meandering band across it: direction (rad), offset of its line from the center (m), half-width at the
        // waterline (m), depth in the middle (m); 0 = no channel. v10: channelAmp (12…45) sets how hard it meanders
        // and channelFreq (2π / 160…340) its meander length, channelPhase where the bends fall (see BuildChannel).
        public float channelAng, channelOff, channelAmp, channelFreq, channelPhase, channelHalfW, channelDepth;
        // v6: a lake inside the island (at sea level: the sea surface is one plane): center offset from the island's
        // center (world m), radius (m), aspect, rotation; 0 = no lake.
        public float lakeX, lakeZ, lakeR, lakeA = 1f, lakeRot;
        // v16 (MECHANICS.md M19.27). The prevailing swell of the map: the direction it comes FROM (world angle, rad)
        // and how much it shapes this island (0 = not at all). The side that faces it is cliffs over a narrow shelf,
        // the lee side beaches over a wide shallow one with the reef.
        public float windAng, exposure;
        /// <summary>v16: how far the hard rock stands out of the coast and the soft ground falls back into bays, in
        /// radii: the same slow noise that says "cliff or beach" (<see cref="CliffFactor"/>) now also moves the
        /// shoreline, so the headlands are rock and the bays are beaches. 0 = the coast does not follow the rock.</summary>
        public float hardCoast;
        /// <summary>v16: width of the coastal plain between the beach and the foot of the mountain, units (varies along
        /// the coast, none under sea cliffs). 0 = the mountain rises from the shore.</summary>
        public float plainWidth;
        /// <summary>v16: a volcano whose crater the sea has flooded — a round bay (radius, units) with one breach to the
        /// sea (direction rad, half-width units). 0 = an ordinary crater.</summary>
        public float calderaR, breachAng, breachHalfW;
        /// <summary>v17: the island's build (<see cref="IslandForm"/>) and its numbers. formAng: where the escarpment
        /// (Cuesta) or the bowl (Amphitheatre) faces, world rad. formK: Tableland — share of the way inland over which
        /// the ground climbs to the top; Twin — where the saddle is along the island, radii; Amphitheatre — half-width of
        /// the bowl, rad; Terraced — height of one step, units. formH: Twin — the lower massif's height, share.</summary>
        public IslandForm form;
        public float formAng, formK, formH;
        /// <summary>v17: a drowned coast — the sea has run up more of this island's valleys, and further.</summary>
        public bool drowned;
        /// <summary>v16, Mainland: how far the land reaches from the map's edge into the map, units.</summary>
        public float mainDepth, mainHalfLen;

        /// <summary>Career islands (#362): where the land is, cut out of the world's sea floor — how far inside the coast each
        /// cell is, units (− in the sea), rows of <see cref="footWide"/>. It takes the place of the ellipse, its lobes and
        /// bays; only the coast's own noise, up to <see cref="footRough"/>, is laid over it. Null: an ordinary island.</summary>
        public float[] foot;
        public int footWide;
        /// <summary>Side of a cell, the first one's middle from the center, how far the coast noise moves the shore, how far
        /// the land reaches from the center; units.</summary>
        public float footCell, footX, footZ, footRough, footReach;

        // cached
        float cos, sin, rEff;
        ulong sWarpU, sWarpV, sCoast, sCliff, sRidge, sDetail, sMassif, sIslet, sCut;
        // the channel's center line in the island's channel frame (a along channelAng, b across), and its segments
        // binned by a (ChannelBin wide) for the distance query
        float[] chA, chB, chCurv;
        int[][] chBins;
        float chA0;
        const float ChannelBin = 40f;

        public bool HasLand => peak > 0f;
        public bool HasChannel => channelHalfW > 0f;
        public bool HasSubmerged => peak <= 0f || type == IslandArchetype.Atoll;

        /// <summary>Measured radius of the outline (see <see cref="MeasureExtent"/>), m; 0 = not measured yet.</summary>
        public float extent;

        /// <summary>Radius of a circle that contains the coast, m: measured if possible, else a conservative estimate.</summary>
        public float BoundRadius
        {
            get
            {
                if (extent > 0f) return extent * 1.04f + 8f;
                float ext = 1f + Math.Abs(bend);
                for (int i = 0; i < lobeR.Length; i++)
                    ext = Math.Max(ext, (float)Math.Sqrt(lobeU[i] * lobeU[i] + Sq(lobeV[i] * aspect)) + lobeR[i]);
                return radius * (ext + 0.8f * warp + 0.7f * coast);
            }
        }

        static float Sq(float x) => x * x;

        /// <summary>Smooth minimum: unites two distance fields without a crease.</summary>
        static float SMin(float a, float b, float k)
        {
            float h = MapMath.Saturate(0.5f + 0.5f * (b - a) / k);
            return MapMath.Lerp(b, a, h) - k * h * (1f - h);
        }

        float SubmergedSlope => type == IslandArchetype.Sandbank ? 0.15f : type == IslandArchetype.Atoll ? 0.45f : 0.5f;

        /// <summary>Distance from the center at which a submerged feature's slopes surely meet the open seabed, m.</summary>
        public float SubmergedReach(float seabedDeep)
        {
            float stretch = 1f / (float)Math.Sqrt(Math.Max(aspect, 0.05f));
            float rE = radius * (float)Math.Sqrt(aspect);
            return BoundRadius + (seabedDeep / SubmergedSlope + rE) * stretch;
        }

        public void Prepare()
        {
            cos = (float)Math.Cos(-angle);
            sin = (float)Math.Sin(-angle);
            rEff = radius * (float)Math.Sqrt(aspect);
            sWarpU = MapHash.Hash(noiseSeed, 1);
            sWarpV = MapHash.Hash(noiseSeed, 2);
            sCoast = MapHash.Hash(noiseSeed, 3);
            sCliff = MapHash.Hash(noiseSeed, 4);
            sRidge = MapHash.Hash(noiseSeed, 5);
            sDetail = MapHash.Hash(noiseSeed, 6);
            sMassif = MapHash.Hash(noiseSeed, 7);
            sIslet = MapHash.Hash(noiseSeed, 8);
            sCut = MapHash.Hash(noiseSeed, 9);
            if (foot != null) extent = footReach;
            BuildChannel();
            CalibrateCliffs();
        }

        /// <summary>
        /// v10 (2026-12-09, the user: "the river runs along a straight line in zigzags without ever turning away"): the
        /// center line is a sine-generated curve, the classic model of river meanders (Langbein &amp; Leopold 1966) — its
        /// heading swings ω·sin(2πs/λ) along the arc length s, so the bends are round loops rather than a wobble on a
        /// ruler; the meander length wanders ±30 % and a slow drift (±0.45 rad over ≈ 2.5 meanders) bends the whole
        /// course. ω 0.55…1.3 rad (≈ 30…75°) from channelAmp; λ ≈ 11 channel widths (natural rivers 10…14) × 0.75…1.25
        /// from channelFreq. Before v10 the line was a sine of amplitude 12…45 on a straight axis.
        /// </summary>
        void BuildChannel()
        {
            chA = chB = chCurv = null; chBins = null;
            if (!HasChannel) return;
            float omega = 0.55f + 0.75f * MapMath.Saturate((channelAmp - 12f) / 33f);
            float wl = 6.2831853f / Math.Max(1e-4f, channelFreq);
            float lambda = 2f * channelHalfW * 11f * (0.75f + 0.5f * MapMath.Saturate((wl - 160f) / 180f));
            float reach = radius * Math.Max(1f, Math.Max(aspect, 1f / Math.Max(aspect, 0.05f))) * 2.2f + 400f;
            float ds = Math.Max(2f, channelHalfW * 0.35f);
            var fa = new System.Collections.Generic.List<float>();
            var fb = new System.Collections.Generic.List<float>();
            var ba = new System.Collections.Generic.List<float>();
            var bb = new System.Collections.Generic.List<float>();
            for (int dir = 1; dir >= -1; dir -= 2)
            {
                var la = dir > 0 ? fa : ba;
                var lb = dir > 0 ? fb : bb;
                float a = 0f, b = channelOff, ph = channelPhase, s = 0f;
                for (int step = 0; step < 6000 && Math.Abs(a) < reach; step++)
                {
                    la.Add(a); lb.Add(b);
                    float drift = 0.45f * Noise2D.Fbm(sCut + 2, s / (lambda * 2.5f), 0.71f, 2);
                    float th = omega * (float)Math.Sin(ph) + drift;
                    // walking backwards the curve is the same one, so its heading is mirrored
                    a += dir * ds * (float)Math.Cos(th);
                    b += dir * ds * (float)Math.Sin(th);
                    ph += dir * 6.2831853f * ds / lambda * (1f + 0.3f * Noise2D.Fbm(sCut + 3, s / lambda, 0.29f, 2));
                    s += dir * ds;
                }
            }
            ba.Reverse(); bb.Reverse();
            ba.RemoveAt(ba.Count - 1); bb.RemoveAt(bb.Count - 1);   // the start point is in both halves
            ba.AddRange(fa); bb.AddRange(fb);
            chA = ba.ToArray(); chB = bb.ToArray();
            // v16: signed bend of the line at every vertex, −1…1 (+ = turning left; 1 = a bend of radius 4 half-widths
            // or tighter): the inside of a bend silts up (a point bar), the outside stays deep
            chCurv = new float[chA.Length];
            const int span = 3;
            for (int q = span; q + span < chA.Length; q++)
            {
                float h0 = (float)Math.Atan2(chB[q] - chB[q - span], chA[q] - chA[q - span]);
                float h1 = (float)Math.Atan2(chB[q + span] - chB[q], chA[q + span] - chA[q]);
                float dth = h1 - h0;
                while (dth > 3.14159265f) dth -= 6.2831853f;
                while (dth < -3.14159265f) dth += 6.2831853f;
                float kappa = dth / (span * ds);
                chCurv[q] = Math.Max(-1f, Math.Min(1f, kappa * channelHalfW * 4f));
            }
            float amin = float.MaxValue, amax = float.MinValue;
            foreach (float a in chA) { amin = Math.Min(amin, a); amax = Math.Max(amax, a); }
            chA0 = amin;
            int nb = (int)((amax - amin) / ChannelBin) + 1;
            var bins = new System.Collections.Generic.List<int>[nb];
            for (int q = 0; q < nb; q++) bins[q] = new System.Collections.Generic.List<int>();
            for (int q = 0; q + 1 < chA.Length; q++)
            {
                int b0 = (int)((Math.Min(chA[q], chA[q + 1]) - amin) / ChannelBin), b1 = (int)((Math.Max(chA[q], chA[q + 1]) - amin) / ChannelBin);
                for (int t = b0; t <= b1 && t < nb; t++) bins[t].Add(q);
            }
            chBins = new int[nb][];
            for (int q = 0; q < nb; q++) chBins[q] = bins[q].ToArray();
        }

        /// <summary>Normalized shape field at a world point: 1 at the center, 0 on the coast, negative in the sea.</summary>
        float Shape(float px, float pz) => Shape(px, pz, out _);

        /// <param name="heightMul">how high the ground here may rise: 1 on the main massif, lobeH on a lobe (blended)</param>
        float Shape(float px, float pz, out float heightMul)
        {
            float dx = px - x, dz = pz - z;
            // noise runs in coordinates relative to the center, so the shape does not depend on where the island is
            px = dx; pz = dz;
            if (foot != null)
            {
                heightMul = 1f;
                const float wave = 420f;
                return (Foot(px, pz) + footRough * Noise2D.Fbm(sCoast, px / wave, pz / wave, 4, 2f, 0.5f)
                        + Math.Min(hardCoast * radius, footRough * 0.5f) * Hardness(px, pz)) / radius;
            }
            float lx = dx * cos - dz * sin;
            float lz = dx * sin + dz * cos;
            if (type == IslandArchetype.Mainland)
            {
                // lx = how far from the map's edge into the map, lz = along the edge. The land is as deep as mainDepth,
                // deeper and shallower in long waves (big bays and capes), and runs out before the edge's two ends
                heightMul = 1f;
                float along = Math.Abs(lz) / Math.Max(mainHalfLen, 1f);
                float taper = 1f - MapMath.Smoothstep(0.55f, 1f, along);
                float wave = 1f + 0.42f * Noise2D.Fbm(sWarpU, lz / (mainDepth * 1.5f), 0.37f, 3);
                float dep = mainDepth * taper * wave;
                float wlm = mainDepth * 0.9f;
                float dm = lx / Math.Max(dep, 1f) + warp * Noise2D.Fbm(sWarpV, px / wlm, pz / wlm, 2);
                if (taper <= 0.001f) dm = 9f;
                if (coast > 0f)
                {
                    float clm = mainDepth * 0.3f;
                    dm += coast * Noise2D.Fbm(sCoast, px / clm, pz / clm, 4, 2f, 0.45f);
                }
                if (hardCoast > 0f) dm -= hardCoast * Hardness(px, pz);
                return 1f - dm;
            }
            float u = lx / radius;
            float v = lz / (radius * aspect);
            if (bend != 0f) v -= bend * u * u / aspect;   // arc: tips curve toward −v

            // Double domain warp (noise warped by noise): irregular outlines instead of ovals. Kept long-wave: if the
            // displacement is large against the noise wavelength the field folds over and the coast turns to lace.
            float wl = radius * 1.1f;
            float qx = Noise2D.Fbm(sWarpU, px / wl, pz / wl, 2);
            float qz = Noise2D.Fbm(sWarpV, px / wl, pz / wl, 2);
            float wx = px / wl + 0.9f * qx, wz = pz / wl + 0.9f * qz;
            u += warp * Noise2D.Fbm(sWarpU + 7, wx, wz, 2);
            v += warp * Noise2D.Fbm(sWarpV + 7, wx, wz, 2) * aspect;   // v is in minor radii: same meters as u
            float d = (float)Math.Sqrt(u * u + v * v);
            float wSum = (float)Math.Exp(-6f * d), whSum = wSum;
            for (int i = 0; i < lobeR.Length; i++)
            {
                float lu = (u - lobeU[i]) / lobeR[i];
                float lv = (v - lobeV[i]) * aspect / (lobeR[i] * lobeA[i]);
                float dl = (float)Math.Sqrt(lu * lu + lv * lv);
                float w = (float)Math.Exp(-6f * dl);
                wSum += w; whSum += w * lobeH[i];
                d = SMin(d, dl, 0.3f);
            }
            heightMul = wSum > 1e-12f ? whSum / wSum : 1f;

            // Bays: rotated ellipses cut out of the outline (a crescent's big bay, coves on other islands).
            if (bayR.Length > 0)
            {
                float bv = v * aspect;   // minor radii → major radii
                float bn = 0.12f * Noise2D.Fbm(sWarpV ^ 0x5bd1e995UL, u * 1.7f, bv * 1.7f, 2);
                for (int i = 0; i < bayR.Length; i++)
                {
                    float du = u - bayU[i], dv = bv - bayV[i];
                    float c = (float)Math.Cos(bayRot[i]), sn = (float)Math.Sin(bayRot[i]);
                    float eu = du * c + dv * sn, ev = (-du * sn + dv * c) / bayA[i];
                    float db = (float)Math.Sqrt(eu * eu + ev * ev) + bn;
                    d = Math.Max(d, 1f + (bayR[i] - db));
                }
            }

            // Coastline: capes, coves, small islets off the coast. The sea floor does not depend on it, so it can be strong.
            if (coast > 0f)
            {
                float cl = Math.Max(radius * 0.45f, 35f);
                d += coast * Noise2D.Fbm(sCoast, px / cl, pz / cl, 4, 2f, 0.45f);
            }
            // v16: hard rock stands out as headlands, soft ground falls back into bays
            if (hardCoast > 0f) d -= hardCoast * Hardness(px, pz);
            return 1f - d;
        }

        /// <summary>1 on land, −1 at sea where the coast's noise cannot reach by <paramref name="margin"/> more, 0 where it must
        /// be asked (always 0 without a foot). Generator units.</summary>
        public int Surely(float px, float pz, float margin)
        {
            if (foot == null) return 0;
            float d = Foot(px - x, pz - z), least = 2f * footRough + margin;   // (the two noises are 1.5 rough together at most)
            return d > least ? 1 : d < -least ? -1 : 0;
        }

        float Foot(float px, float pz)
        {
            int high = foot.Length / footWide;
            float i = (px - footX) / footCell, j = (pz - footZ) / footCell;
            float ci = Math.Max(0f, Math.Min(footWide - 1.001f, i)), cj = Math.Max(0f, Math.Min(high - 1.001f, j));
            int a = (int)ci, b = (int)cj, k = b * footWide + a;
            float u = ci - a, v = cj - b;
            float d = (foot[k] * (1f - u) + foot[k + 1] * u) * (1f - v) + (foot[k + footWide] * (1f - u) + foot[k + footWide + 1] * u) * v;
            return d - (Math.Abs(i - ci) + Math.Abs(j - cj)) * footCell;
        }

        /// <summary>How hard the rock of the coast is here, ≈ −0.7…0.7 (slow noise; relative coordinates): above 0 the
        /// coast is a cliff and stands out, below 0 it is a beach in a bay.</summary>
        float Hardness(float rx, float rz)
        {
            float cw = (type == IslandArchetype.Mainland ? mainDepth : radius) * 0.45f + 60f;
            return Noise2D.Fbm(sCliff, rx / cw, rz / cw, 2);
        }

        /// <summary>−1 on the island's lee side … +1 on the side that faces the swell (by the direction from its centre;
        /// a mainland faces the sea with its whole front, so by its inward normal).</summary>
        public float Windward(float px, float pz)
        {
            if (exposure <= 0f) return 0f;
            if (type == IslandArchetype.Mainland) return (float)Math.Cos(angle - windAng);
            float dx = px - x, dz = pz - z;
            float len = (float)Math.Sqrt(dx * dx + dz * dz);
            if (len < 1e-3f) return 0f;
            return (dx * (float)Math.Cos(windAng) + dz * (float)Math.Sin(windAng)) / len;
        }

        /// <summary>
        /// Measures how far the outline reaches from the center (72 rays), so placement can use the real size instead
        /// of a worst-case guess. Needs <see cref="Prepare"/>. Position-independent (shape noise is local).
        /// </summary>
        public void MeasureExtent()
        {
            if (type == IslandArchetype.Mainland) { extent = (mainHalfLen + mainDepth) * 1.6f; return; }   // the stamp covers the whole edge
            if (foot != null) { extent = footReach; return; }
            extent = 0f;
            float guess = BoundRadius, step = Math.Max(radius * 0.02f, 4f);
            float max = 0f;
            for (int a = 0; a < 72; a++)
            {
                float ang = a * 6.2831853f / 72f;
                float cx = (float)Math.Cos(ang), cz = (float)Math.Sin(ang);
                for (float r = guess; r > 0f; r -= step)
                {
                    float sh = Shape(x + cx * r, z + cz * r);
                    if (sh > 0f) { if (r > max) max = r; break; }
                }
            }
            extent = Math.Max(max, radius * 0.2f);
        }

        /// <summary>How much of a cliff the coast near this point is, 0 (beach) … 1 (cliff): slow noise along the shore.</summary>
        public float CliffFactor(float px, float pz)
        {
            return MapMath.Smoothstep(cliffFrom, cliffFull, CliffRaw(px, pz));
        }

        // v20 (#223, the user: both islands on his shot walled by a cliff of one height all round — "even where a
        // steep cliff is made, not everything may be like that"). Seeds 1–32: 27 islands had a wall (land over 20 m
        // within 50 m of the water) on more than 70 % of the shore, beaches on 0–5 %. The coast type was
        // 0.5 + 0.5·cliffiness + noise against 0.38…0.62: a mountain's cliffiness (0.1…0.45) alone was over the top,
        // so the noise left hardly any beach; and the noise is as wide as a small island, which was then cliff or
        // beach all round. Now the noise (hard rock, the swell, a cuesta's scarp) says only WHERE the cliffs are;
        // HOW MUCH of the shore they take is the island's cliffiness (CliffShare), whatever the noise happens to be
        // on this island: the thresholds are quantiles of the noise along its own coast (CalibrateCliffs) — the top
        // 0.6 × share of the coast is full cliff, the next 0.7 × share sinks to the beach beside it
        const float CliffBreak = 0.4f;
        float cliffFrom, cliffFull;

        /// <summary>v20: the share of the shore that is cliff: 3 % on a cay … 25 % at cliffiness 0 … 50 % at most.</summary>
        float CliffShare => Math.Max(0.03f, Math.Min(0.5f, 0.25f + 0.3f * cliffiness));

        /// <summary>Where the coast would rather be a cliff (higher) or a beach, before the island's threshold.</summary>
        float CliffRaw(float px, float pz)
        {
            // v16: the same noise as the coast's hardness (in the island's own coordinates), and the swell: cliffs on
            // the side that faces it, beaches in its lee. v20: a mainland faces the swell with its whole front
            // (Windward is one number for it), so there it does not count; and a second, finer noise for the breaks
            float wind = type == IslandArchetype.Mainland ? 0f : 0.55f;
            float cw = (type == IslandArchetype.Mainland ? mainDepth : radius) * 0.16f + 30f;
            float raw = 0.9f * Hardness(px - x, pz - z) + wind * exposure * Windward(px, pz)
                      + CliffBreak * Noise2D.Fbm(sCliff + 29, (px - x) / cw, (pz - z) / cw, 2);
            if (form == IslandForm.Cuesta)
            {
                // cliffs under the escarpment, beaches at the foot of the long slope
                float dx = px - x, dz = pz - z, len = (float)Math.Sqrt(dx * dx + dz * dz);
                if (len > 1e-3f) raw += 0.5f * (dx * (float)Math.Cos(formAng) + dz * (float)Math.Sin(formAng)) / len;
            }
            return raw;
        }

        /// <summary>v20: cliffFrom, cliffFull — the values of <see cref="CliffRaw"/> that 1.3 × and 0.6 × CliffShare of this
        /// island's coast are above (the coast: where the outline changes sign on a 72² grid over the island).</summary>
        void CalibrateCliffs()
        {
            cliffFrom = 0.2f; cliffFull = 0.5f;
            if (type == IslandArchetype.Atoll || type == IslandArchetype.Sandbank || radius <= 0f) return;
            const int g = 72;
            float half = type == IslandArchetype.Mainland ? (mainHalfLen + mainDepth) * 1.1f : BoundRadius;
            float step = 2f * half / (g - 1);
            var land = new bool[g * g];
            for (int j = 0; j < g; j++)
                for (int i = 0; i < g; i++)
                {
                    float px = x - half + i * step, pz = z - half + j * step;
                    int sure = Surely(px, pz, 0f);
                    land[j * g + i] = sure != 0 ? sure > 0 : Shape(px, pz) > 0f;
                }
            var raw = new System.Collections.Generic.List<float>();
            for (int j = 1; j < g - 1; j++)
                for (int i = 1; i < g - 1; i++)
                {
                    int k = j * g + i;
                    if (land[k] && !(land[k - 1] && land[k + 1] && land[k - g] && land[k + g]))
                        raw.Add(CliffRaw(x - half + i * step, z - half + j * step));
                }
            if (raw.Count < 8) return;
            raw.Sort();
            float Q(float above) => raw[Math.Max(0, Math.Min(raw.Count - 1, (int)((1f - above) * raw.Count)))];
            cliffFrom = Q(1.3f * CliffShare);
            cliffFull = Math.Max(Q(0.6f * CliffShare), cliffFrom + 0.02f);
        }

        /// <summary>v20: how high the sea cliff may stand here, generator units: the island's cliffHeight × 0.3…1 by
        /// a slow noise along the coast (it was one number for the whole island — a level curtain all round).</summary>
        float CliffTop(float px, float pz)
        {
            float cw = (type == IslandArchetype.Mainland ? mainDepth : radius) * 0.3f + 45f;
            float nz = Noise2D.Fbm(sCliff + 17, (px - x) / cw, (pz - z) / cw, 2);
            return Math.Min(cliffHeight, peak * 0.85f) * MapMath.Lerp(0.3f, 1f, MapMath.Smoothstep(-0.4f, 0.4f, nz));
        }

        /// <summary>
        /// Pass 1 — where the land is: positive on land (≈ meters inside the coast, or the islet height on an atoll),
        /// negative in the sea. The highest value wins ownership of a cell. cf = coast type here.
        /// </summary>
        public float LandMask(float px, float pz, out float cf)
        {
            float s = Shape(px, pz);
            cf = type == IslandArchetype.Atoll ? 0f : CliffFactor(px, pz);
            if (type == IslandArchetype.Atoll) return AtollIslet(s, px, pz);
            float m = s * rEff;
            if (HasChannel) m = Math.Min(m, ChannelDist(px, pz, s, out _) - channelHalfW);
            if (lakeR > 0f) m = Math.Min(m, LakeDist(px, pz));
            if (calderaR > 0f)
            {
                float cd = CalderaDist(px, pz);
                if (cd < m) m = cd;
                cf = Math.Max(cf, 1f - MapMath.Smoothstep(25f, 70f, cd));   // the bay's walls are rock
            }
            return m;
        }

        /// <summary>v16: signed distance to the shore of a flooded crater and its breach, units (negative in the water).
        /// The bay is a ragged disc about the island's centre; the breach a corridor from it out to the sea, widening.</summary>
        public float CalderaDist(float px, float pz)
        {
            if (calderaR <= 0f) return float.MaxValue;
            float dx = px - x, dz = pz - z;
            float len = (float)Math.Sqrt(dx * dx + dz * dz);
            float rag = 1f + 0.14f * Noise2D.Fbm(sCut + 5, dx / (calderaR * 0.7f), dz / (calderaR * 0.7f), 2);
            float disc = len - calderaR * rag;
            float c = (float)Math.Cos(breachAng), sn = (float)Math.Sin(breachAng);
            float a = dx * c + dz * sn, b = -dx * sn + dz * c;
            if (a <= 0f) return disc;
            // the breach is a ravine the sea came in by, not a canal: it swings from side to side on its way out
            b += breachHalfW * 2.2f * Noise2D.Fbm(sCut + 7, a / (calderaR * 0.9f), 0.19f, 2) * MapMath.Saturate(a / calderaR);
            float w = breachHalfW * (1f + 0.25f * Noise2D.Fbm(sCut + 6, a / 120f, 0.53f, 2)) * (1f + 0.5f * MapMath.Saturate(a / (radius * 0.9f) - 0.3f));
            return Math.Min(disc, Math.Abs(b) - w);
        }

        /// <summary>v16: true where the water is this island's channel, caldera bay or breach (with a margin, units):
        /// the wave-built bars keep off them.</summary>
        public bool CutWater(float px, float pz, float margin)
        {
            if (calderaR > 0f && CalderaDist(px, pz) < margin) return true;
            return HasChannel && ChannelDist(px, pz, Shape(px, pz), out _) - channelHalfW < margin;
        }

        /// <summary>Distance from the channel's center line, m, scaled by a slow width wobble (v6).</summary>
        /// <param name="s">the island's shape field here (1 centre … 0 coast): v16, the channel widens toward its
        /// mouths like an estuary (× 1 inland … × 2.2 at the coast and beyond)</param>
        /// <param name="inner">v16: + on the inside of a bend, − on its outside, 0 on a straight reach or the centre line</param>
        public float ChannelDist(float px, float pz, float s, out float inner)
        {
            inner = 0f;
            if (chBins == null) return float.MaxValue;
            float dx = px - x, dz = pz - z;
            float c = (float)Math.Cos(channelAng), sn = (float)Math.Sin(channelAng);
            float a = dx * c + dz * sn, b = -dx * sn + dz * c;
            // nothing beyond 1.5 half-widths (× wobble) matters to LandMask or ChannelBed: search that far, then give up
            float reachQ = channelHalfW * 5f;
            int b0 = (int)Math.Floor((a - reachQ - chA0) / ChannelBin), b1 = (int)Math.Floor((a + reachQ - chA0) / ChannelBin);
            float best = float.MaxValue;
            if (b1 >= 0 && b0 < chBins.Length)
            for (int t = Math.Max(b0, 0); t <= Math.Min(b1, chBins.Length - 1); t++)
                foreach (int q in chBins[t])
                {
                    float ax = chA[q], bx = chB[q], ex = chA[q + 1] - ax, ez = chB[q + 1] - bx;
                    float u = MapMath.Saturate(((a - ax) * ex + (b - bx) * ez) / Math.Max(1e-6f, ex * ex + ez * ez));
                    float qx = a - ax - u * ex, qz = b - bx - u * ez;
                    float d2 = qx * qx + qz * qz;
                    if (d2 < best)
                    {
                        best = d2;
                        // which side of the line, against which way it bends; nothing on the centre line itself
                        float side = ex * qz - ez * qx >= 0f ? 1f : -1f;
                        inner = side * MapMath.Lerp(chCurv[q], chCurv[q + 1], u) * MapMath.Saturate((float)Math.Sqrt(d2) / (channelHalfW * 0.5f));
                    }
                }
            if (best > reachQ * reachQ)
                // far from the line: the distance still matters (LandMask takes the smaller of it and the coast's),
                // every 4th vertex is close enough there
                for (int q = 0; q < chA.Length; q += 4)
                {
                    float qx = a - chA[q], qz = b - chB[q];
                    best = Math.Min(best, qx * qx + qz * qz);
                }
            float wobble = 1f + 0.3f * Noise2D.Fbm(sCut, a / 90f, 0.37f, 2);
            wobble *= 1f + 1.2f * MapMath.Smoothstep(0.3f, -0.05f, s);
            return (float)Math.Sqrt(best) / Math.Max(0.5f, wobble);
        }

        /// <summary>
        /// Channel floor where it runs through the island and its shelf, m (negative), or 0 elsewhere: deep in the
        /// middle, shoaling to the banks, fading out where the island's shelf ends.
        /// </summary>
        public float ChannelBed(float px, float pz)
        {
            if (!HasChannel) return 0f;
            float sh = Shape(px, pz);
            float d = ChannelDist(px, pz, sh, out float inner);
            if (d > channelHalfW * 1.5f) return 0f;
            float reach = MapMath.Smoothstep(-0.75f, -0.45f, sh);
            // v16: a point bar on the inside of every bend (to 45 % of the depth), the outside a little deeper
            float bend = 1f - 0.55f * Math.Max(0f, inner) + 0.15f * Math.Max(0f, -inner);
            return -channelDepth * bend * MapMath.Smoothstep(channelHalfW * 1.5f, channelHalfW * 0.45f, d) * reach;
        }

        /// <summary>Signed distance to the lake shore, m (negative in the lake), with a noisy shore (v6).</summary>
        float LakeDist(float px, float pz)
        {
            float dx = px - x - lakeX, dz = pz - z - lakeZ;
            float c = (float)Math.Cos(lakeRot), sn = (float)Math.Sin(lakeRot);
            float lu = (dx * c + dz * sn) / lakeR, lv = (-dx * sn + dz * c) / (lakeR * lakeA);
            float e = (float)Math.Sqrt(lu * lu + lv * lv) + 0.18f * Noise2D.Fbm(sCut + 1, dx / (lakeR * 0.8f), dz / (lakeR * 0.8f), 3);
            return (e - 1f) * lakeR * (float)Math.Sqrt(lakeA);
        }

        /// <summary>
        /// Pass 2 — land height, m, from the real distance inland (to the nearest water, m) and the largest such
        /// distance on this island: the ground rises from every coast toward the middle of the massif, so height is
        /// spread over the whole island instead of a single spike in the center.
        /// </summary>
        public float LandHeight(float px, float pz, float inland, float inlandMax, float cf)
        {
            float s = Shape(px, pz, out float heightMul);
            if (type == IslandArchetype.Atoll) return Math.Max(0.05f, AtollIslet(s, px, pz));

            float beachTop = Math.Min(2f, peak * 0.6f);
            float cliffTop = CliffTop(px, pz);
            float beach = Math.Min(inland * 0.035f, beachTop);
            float cliff = cliffTop * MapMath.Smoothstep(0f, 22f, inland);
            float coastH = MapMath.Lerp(beach, cliff, cf);

            // v16: a coastal plain between the beach and the mountain's foot — wide in places, none in others (slow
            // noise), none under a sea cliff, wider in the lee; it rises 3° and the mountain starts behind it
            float plain = 0f;
            // v20 (#223): where the coast is a beach the mountain does not start at the water's edge: a foot of
            // 7…17 u (≈ 20…45 m) of beach first, on every island (a small tall island had no beach at all: its slope
            // began at the waterline all round)
            float foot = (7f + 10f * (0.5f + 0.5f * Noise2D.Fbm(sMassif + 31, (px - x) / 120f, (pz - z) / 120f, 2))) * (1f - cf);
            foot = Math.Min(foot, inlandMax * 0.25f);
            if (plainWidth > 0f)
            {
                float pn = Noise2D.Fbm(sMassif + 11, (px - x) / (radius * 0.5f), (pz - z) / (radius * 0.5f), 2);
                plain = plainWidth * MapMath.Saturate(0.55f + 1.1f * pn) * (1f - cf) * (1f - 0.35f * exposure * Windward(px, pz));
                plain = Math.Min(plain, inlandMax * 0.3f);
                coastH += 0.05f * Math.Min(inland, plain) * (1f - cf);
            }
            plain = Math.Max(plain, foot);
            // v17: the island's build
            float fdx = px - x, fdz = pz - z;
            float formMul = 1f, tilt = 0f;
            if (form == IslandForm.Cuesta)
            {
                // across the island along formAng: −1 the low coast … +1 the coast under the escarpment
                float across = (fdx * (float)Math.Cos(formAng) + fdz * (float)Math.Sin(formAng)) / Math.Max(radius * Math.Min(1f, aspect) * 0.85f, 1f);
                across += 0.18f * Noise2D.Fbm(sMassif + 23, fdx / (radius * 0.6f), fdz / (radius * 0.6f), 2);
                formMul = MapMath.Lerp(0.22f, 1.2f, MapMath.Smoothstep(-0.9f, 0.55f, across));
                tilt = MapMath.Smoothstep(0.1f, 0.7f, across);
                plain *= 1f - tilt;
            }
            else if (form == IslandForm.Twin)
            {
                float lu = (fdx * cos - fdz * sin) / radius;
                lu += 0.1f * Noise2D.Fbm(sMassif + 23, fdx / (radius * 0.5f), fdz / (radius * 0.5f), 2);
                float q = (lu - formK) / 0.2f;
                formMul = (1f - 0.9f * (float)Math.Exp(-q * q)) * MapMath.Lerp(formH, 1f, MapMath.Smoothstep(-0.15f, 0.15f, lu - formK));
            }
            else if (form == IslandForm.Amphitheatre)
            {
                float fr = (float)Math.Sqrt(fdx * fdx + fdz * fdz) / Math.Max(radius, 1f);
                float fa = MapMath.AngleDiff((float)Math.Atan2(fdz, fdx), formAng)
                         + 0.22f * Noise2D.Fbm(sMassif + 23, fdx / (radius * 0.45f), fdz / (radius * 0.45f), 2);
                // the bowl is narrow under the headwall and wide at the sea
                float halfW = formK * (0.45f + 0.75f * MapMath.Saturate(fr));
                float sect = 1f - MapMath.Smoothstep(halfW * 0.55f, halfW, Math.Abs(fa));
                float head = crater > 0f ? 0.3f : 0.14f;   // a volcano keeps its crater and the rim above the scar
                formMul = 1f - 0.82f * sect * MapMath.Smoothstep(head, head + 0.16f, fr);
            }
            float inl = Math.Max(0f, inland - plain);
            float rise = Math.Max(0f, peak * heightMul - MapMath.Lerp(beachTop, cliffTop, cf));
            // v20 (#223): no spires — a small island is no higher than 0.7 of its half-width (≈ 35° from the shore to
            // the top on average). A ridge 350 m across stood 430 m tall: a wall all round whatever its coast type
            rise = Math.Min(rise, inlandMax * 0.7f);
            float t = MapMath.Saturate(inl / Math.Max(inlandMax - plain, 1f));
            // a cuesta's high side climbs from its coast at once: the escarpment
            if (tilt > 0f) t = MapMath.Lerp(t, MapMath.Saturate(t * 3.4f), tilt);
            // v12: a volcano's cone is round about the island's centre (the inland distance follows the ragged coast, so
            // the crater was a crooked strip along the island's spine); near the coast it still starts from the shore
            if (crater > 0f)
            {
                float dr = (float)Math.Sqrt((px - x) * (px - x) + (pz - z) * (pz - z)) / Math.Max(radius * 0.85f, 1f);
                t = Math.Min(MapMath.Saturate(inl / Math.Max(inlandMax * 0.55f, 1f)), MapMath.Saturate(1f - dr));
            }
            float dome;
            if (crater > 0f && t > 1f - crater)
            {
                // inside the crater: a steep inner wall from the rim down to a flat floor
                float u = (t - (1f - crater)) / crater;
                dome = 1f - craterDepth * MapMath.Smoothstep(0f, 0.45f, u);
            }
            else if (form == IslandForm.Tableland) dome = MapMath.Smoothstep(0f, formK, t);   // up the wall, then flat
            else dome = (float)Math.Pow(crater > 0f ? t / (1f - crater) : t, exponent);
            // one side of the island higher than the other
            float ml = radius * 1.1f;
            float side = 1f + massif * Noise2D.Fbm(sMassif, (px - x) / ml, (pz - z) / ml, 2) * 1.4f;
            side *= formMul;
            // ridges and valleys; they fade toward the coast so the shore stays a clean beach or cliff
            float relief = 1f;
            if (ridgeAmount > 0f)
            {
                float rl = Math.Max(radius * ridgeScale, 40f);
                float rg = Noise2D.Ridged(sRidge, (px - x) / rl, (pz - z) / rl, 4);
                relief = MapMath.Lerp(1f, 0.3f + 1.4f * rg, ridgeAmount * MapMath.Saturate(t * 2.5f));
            }
            if (plain > 0f) dome *= MapMath.Smoothstep(0f, 0.07f, t);   // the foot of the mountain is a curve, not a corner
            float interior = rise * dome * Math.Max(form == IslandForm.Plain || form == IslandForm.Tableland || form == IslandForm.Terraced ? 0.25f : 0.06f, side) * relief;
            float detail = 1.6f * Noise2D.Fbm(sDetail, px / 70f, pz / 70f, 3) * MapMath.Saturate(inland / 40f);
            float total = coastH + interior;
            if (form == IslandForm.Terraced && formK > 0f)
            {
                // the lowest three steps: a wide tread that barely rises, then a short steep riser. The steps wander
                // in height along the coast (slow noise), or they would be contour lines
                float st = formK * (1f + 0.25f * Noise2D.Fbm(sMassif + 23, fdx / (radius * 0.7f), fdz / (radius * 0.7f), 2));
                float nSt = total / st, fl = (float)Math.Floor(nSt), fr = nSt - fl;
                float stepped = (fl + 0.14f * fr + 0.86f * MapMath.Smoothstep(0.6f, 0.97f, fr)) * st;
                total = MapMath.Lerp(total, stepped, 0.85f * (1f - MapMath.Smoothstep(2.6f * st, 3.6f * st, total)));
            }
            return Math.Max(0.05f, total + detail);
        }

        /// <summary>Atoll: sandy islets only where the rim is, in noisy patches; water elsewhere.</summary>
        float AtollIslet(float s, float px, float pz)
        {
            float d = 1f - s;
            float rimC = 1f - rimWidth * 0.5f;
            float onRim = MapMath.Saturate(1f - Math.Abs(d - rimC) / (rimWidth * 0.5f)) * (1f - AtollOpen(px, pz));
            if (onRim <= 0f) return -1f;
            float il = Math.Max(radius * 0.2f, 40f);
            float n = Noise2D.Fbm(sIslet, px / il, pz / il, 2);
            float v = MapMath.Smoothstep(0.2f, 0.5f, n) * onRim * 1.25f - 0.25f;
            return v > 0f ? Math.Max(0.05f, peak * v) : -1f;
        }

        /// <summary>0 where an atoll's rim is whole … 1 in its missing sector (and in passes through it).</summary>
        float AtollOpen(float px, float pz)
        {
            float open = 0f;
            if (atollOpenSpan > 0f)
            {
                float a = (float)Math.Atan2(pz - z, px - x);
                float diff = MapMath.AngleDiff(a, atollOpenAng);
                open = 1f - MapMath.Smoothstep(atollOpenSpan - 0.25f, atollOpenSpan + 0.1f, diff);
            }
            // passes: narrow breaks in the rim
            float pass = MapMath.Smoothstep(0.28f, 0.42f, Noise2D.Fbm(sIslet + 3, (px - x) / 140f, (pz - z) / 140f, 2));
            return Math.Max(open, pass);
        }

        /// <summary>0…1: how much of the fringing reef grows off the coast in direction a (world angle, rad).</summary>
        public float ReefArc(float a)
        {
            float w = 1f - MapMath.Smoothstep(reefSpan - 0.3f, reefSpan + 0.1f, MapMath.AngleDiff(a, reefAng));
            if (reefSpan2 > 0f)
                w = Math.Max(w, 1f - MapMath.Smoothstep(reefSpan2 - 0.3f, reefSpan2 + 0.1f, MapMath.AngleDiff(a, reefAng2)));
            return w;
        }

        /// <summary>
        /// Shelf off this island's coast for a coast type cf (0 beach … 1 cliff): a beach continues as a wide shallow
        /// shelf, a cliff drops steeply right away. width m, depth m at the shelf edge, slope beyond, curve exponent.
        /// </summary>
        public void Shelf(float cf, out float width, out float depth, out float drop, out float curve)
        {
            float cs = MapMath.Smoothstep(0.1f, 0.9f, cf);
            width = MapMath.Lerp(shelfWidthBeach, shelfWidthCliff, cs);
            depth = MapMath.Lerp(shelfDepthBeach, shelfDepthCliff, cs);
            drop = MapMath.Lerp(dropBeach, dropCliff, cs);
            curve = MapMath.Lerp(1.15f, 0.55f, cs);
        }

        /// <summary>Sea floor height (negative) at a distance off the coast, m, for given shelf parameters.</summary>
        public static float SeaFloor(float offshore, float width, float depth, float drop, float curve)
        {
            if (offshore < width) return -depth * (float)Math.Pow(offshore / width, curve);
            return -depth - (offshore - width) * drop;
        }

        /// <summary>Underwater bank, hidden rock or atoll rim and lagoon: height at a world point, m (negative).</summary>
        public float Submerged(float px, float pz)
        {
            float k = 1f - Shape(px, pz);   // 0 at the center, 1 on the outline
            if (type == IslandArchetype.Atoll)
            {
                float rimC = 1f - rimWidth * 0.5f;
                float rd = Math.Abs(k - rimC) - rimWidth * 0.5f;   // ≤ 0 on the rim
                float crest = -reefCrest + 0.35f * Noise2D.Fbm(sDetail, px / 50f, pz / 50f, 2);
                float open = AtollOpen(px, pz);
                crest = MapMath.Lerp(crest, -lagoonDepth * 0.8f, open);   // missing side and passes: deep enough to sail in
                if (rd <= 0f) return crest;
                if (k < rimC)   // lagoon side: sandy slope down to the lagoon floor
                    return Math.Max(crest - rd * rEff * 0.12f, -lagoonDepth + 1.2f * Noise2D.Fbm(sDetail + 1, px / 90f, pz / 90f, 2));
                return crest - rd * rEff * SubmergedSlope;
            }
            float sideDrop = type == IslandArchetype.Sandbank ? 7f : 12f;   // m from the top down to the outline
            float h;
            if (k <= 1f) h = peak - (k <= 0f ? 0f : (float)Math.Pow(k, passBank ? 3.5f : 1.6f)) * sideDrop;   // a pass bank keeps a flat top
            else h = peak - sideDrop - (k - 1f) * rEff * SubmergedSlope;
            if (type == IslandArchetype.Sandbank) h += (passBank ? 0.25f : 0.7f) * Noise2D.Fbm(sDetail, px / 45f, pz / 45f, 2);
            return h;
        }

        // ---------------------------------------------------------------- archetypes

        static void AddBay(Island isl, float u, float v, float r, float a, float rot)
        {
            static float[] Add(float[] arr, float x) { var n = new float[arr.Length + 1]; Array.Copy(arr, n, arr.Length); n[arr.Length] = x; return n; }
            isl.bayU = Add(isl.bayU, u); isl.bayV = Add(isl.bayV, v); isl.bayR = Add(isl.bayR, r);
            isl.bayA = Add(isl.bayA, a); isl.bayRot = Add(isl.bayRot, rot);
        }

        /// <summary>Rolls shape parameters for an archetype. sizeScale enlarges the island (main island of a map).</summary>
        public static Island Roll(IslandArchetype type, int id, ulong mapSeed, ThemeProfile theme, float sizeScale = 1f, float baseScale = 1f, bool prepare = true)
        {
            var r = new MapRandom(MapHash.Hash(mapSeed, MapStream.Shape, (ulong)id));
            var isl = new Island
            {
                id = id,
                type = type,
                angle = r.Range(0f, 6.2831853f),
                noiseSeed = MapHash.Hash(mapSeed, MapStream.Noise, (ulong)id),
                // defaults shared by most land archetypes
                shelfWidthBeach = r.Range(90f, 180f), shelfDepthBeach = r.Range(5f, 8f), dropBeach = r.Range(0.10f, 0.16f),
                shelfWidthCliff = r.Range(18f, 40f), shelfDepthCliff = r.Range(9f, 14f), dropCliff = r.Range(0.35f, 0.55f),
                warp = r.Range(0.35f, 0.55f),
                coast = r.Range(0.18f, 0.3f),
                ridgeScale = 0.4f,
            };
            float hs = theme != null ? theme.heightScale : 1f;
            int lobes = 0;

            switch (type)
            {
                case IslandArchetype.Mountain:
                    isl.radius = r.Range(320f, 650f) * sizeScale;
                    isl.aspect = r.Range(0.5f, 0.9f);
                    // v11: 110…210 → 140…250 (the user: "the islands went flat, I no longer see real mountains")
                    isl.peak = r.Range(140f, 250f) * hs * (0.8f + 0.2f * sizeScale);
                    isl.exponent = r.Range(0.7f, 1.0f);
                    isl.ridgeAmount = r.Range(0.45f, 0.65f);
                    isl.ridgeScale = r.Range(0.5f, 0.8f);
                    isl.massif = r.Range(0.3f, 0.5f);
                    isl.cliffiness = r.Range(-0.1f, 0.45f);
                    isl.cliffHeight = r.Range(14f, 38f);
                    lobes = r.Range(1, 4);
                    {
                        // v11: 40 % of mountains (55 % on mountain maps) are volcanoes; their own random stream, so
                        // every other mountain stays as it was
                        var rv = new MapRandom(MapHash.Hash(MapHash.Hash(mapSeed, MapStream.Shape, (ulong)id), 0x7017CA));
                        bool mountainMap = theme != null && theme.heightScale > 1.05f;
                        // v12: 40 / 55 % → 60 / 70 % (the user had never seen one)
                        if (rv.Chance(mountainMap ? 0.7f : 0.6f))
                        {
                            isl.aspect = rv.Range(0.72f, 0.95f);          // round-ish cones
                            isl.exponent = rv.Range(1.35f, 1.8f);          // concave: gentle skirts, steep top
                            isl.peak *= rv.Range(1.1f, 1.3f);
                            // v12 (2026-12-10, the user: "I have never seen a volcano"): a clean cone — the ridges and
                            // the lopsided massif broke its silhouette into an ordinary mountain (0.45 / 0.4 → 0.15 / 0.1);
                            // the stream erosion still cuts its radial gullies
                            isl.ridgeAmount *= 0.15f;
                            isl.massif *= 0.1f;
                            // v12: the crater 10–20 % → 18–28 % of the cone's radius, 18–40 % → 25–45 % deep
                            isl.crater = rv.Range(0.18f, 0.28f);
                            isl.craterDepth = rv.Range(0.25f, 0.45f);
                            lobes = Math.Min(lobes, 1);
                        }
                    }
                    break;

                case IslandArchetype.Ridge:
                    isl.radius = r.Range(420f, 850f) * Math.Min(sizeScale, 1.3f * baseScale);
                    isl.aspect = r.Range(0.22f, 0.5f);
                    isl.peak = r.Range(75f, 160f) * hs;   // v11: was 60…140
                    isl.exponent = r.Range(0.7f, 1.0f);
                    isl.ridgeAmount = r.Range(0.45f, 0.65f);
                    isl.ridgeScale = r.Range(0.25f, 0.4f);
                    isl.massif = r.Range(0.2f, 0.4f);
                    isl.cliffiness = r.Range(-0.2f, 0.35f);
                    isl.cliffHeight = r.Range(10f, 28f);
                    isl.warp = r.Range(0.18f, 0.3f);
                    isl.bend = r.Range(-0.35f, 0.35f);
                    lobes = r.Range(0, 3);
                    break;

                case IslandArchetype.Crescent:
                    isl.radius = r.Range(320f, 600f) * sizeScale;
                    isl.aspect = r.Range(0.65f, 0.95f);
                    isl.peak = r.Range(45f, 120f) * hs;
                    isl.exponent = r.Range(0.85f, 1.15f);
                    isl.ridgeAmount = r.Range(0.4f, 0.65f);
                    isl.massif = r.Range(0.2f, 0.4f);
                    isl.cliffiness = r.Range(-0.25f, 0.25f);
                    isl.cliffHeight = r.Range(10f, 26f);
                    isl.warp = r.Range(0.18f, 0.3f);
                    {
                        // main bay roughly on the +u side, sometimes a second, smaller one
                        float ba = r.Range(-0.6f, 0.6f), bd = r.Range(0.45f, 0.75f);
                        AddBay(isl, (float)Math.Cos(ba) * bd, (float)Math.Sin(ba) * bd * isl.aspect,
                               r.Range(0.45f, 0.68f), r.Range(0.55f, 1.35f), r.Range(0f, 3.14159f));
                        if (r.Chance(0.35f))
                        {
                            float b2 = ba + r.Sign() * r.Range(1.6f, 2.6f), d2 = r.Range(0.8f, 1.0f);
                            AddBay(isl, (float)Math.Cos(b2) * d2, (float)Math.Sin(b2) * d2 * isl.aspect,
                                   r.Range(0.22f, 0.38f), r.Range(0.5f, 1.2f), r.Range(0f, 3.14159f));
                        }
                    }
                    lobes = r.Range(0, 2);
                    break;

                case IslandArchetype.Hills:
                    isl.radius = r.Range(250f, 560f) * sizeScale;
                    isl.aspect = r.Range(0.45f, 0.9f);
                    isl.peak = r.Range(30f, 70f) * hs;
                    isl.exponent = r.Range(0.6f, 0.9f);
                    isl.ridgeAmount = r.Range(0.25f, 0.4f);
                    isl.ridgeScale = r.Range(0.4f, 0.6f);
                    isl.massif = r.Range(0.2f, 0.4f);
                    isl.cliffiness = r.Range(-0.6f, -0.1f);
                    isl.cliffHeight = r.Range(6f, 12f);
                    isl.coast = r.Range(0.1f, 0.18f);
                    lobes = r.Range(1, 4);
                    break;

                case IslandArchetype.Cay:
                    isl.peak = r.Range(3f, 9f);
                    isl.exponent = r.Range(0.8f, 1.3f);
                    isl.cliffiness = r.Range(-1f, -0.6f);
                    isl.cliffHeight = 3f;
                    isl.coast = r.Range(0.08f, 0.16f);
                    isl.shelfWidthBeach = r.Range(160f, 360f);
                    isl.shelfDepthBeach = r.Range(3.5f, 6f);
                    isl.dropBeach = r.Range(0.06f, 0.1f);
                    isl.variant = r.PickWeighted(new[] { 1.2f, 0.6f, 1f });
                    switch (isl.variant)
                    {
                        case 0:   // round or oval cay
                            isl.radius = r.Range(120f, 260f) * sizeScale;   // v5: no specks (was 70–240)
                            isl.aspect = r.Range(0.35f, 0.85f);
                            lobes = r.Range(0, 3);
                            break;
                        case 1:   // long curved spit, often with a hook at one end
                            isl.radius = r.Range(200f, 480f) * Math.Min(sizeScale, 1.2f * baseScale);
                            isl.aspect = r.Range(0.07f, 0.14f);
                            isl.bend = r.Sign() * r.Range(0.02f, 0.3f);
                            isl.warp = r.Range(0.15f, 0.25f);
                            isl.peak = r.Range(2.5f, 5f);
                            isl.shelfWidthBeach = r.Range(120f, 240f);
                            break;
                        default:  // a group of small cays on one shallow bank
                            isl.radius = r.Range(100f, 170f) * sizeScale;   // v5: was 60–130
                            isl.aspect = r.Range(0.4f, 0.9f);
                            isl.shelfWidthBeach = r.Range(220f, 380f);
                            break;
                    }
                    break;

                case IslandArchetype.Atoll:
                    isl.radius = r.Range(280f, 620f) * Math.Min(sizeScale, 1.2f * baseScale);
                    isl.aspect = r.Range(0.55f, 0.95f);
                    isl.peak = r.Range(1.8f, 3.5f);   // islet height
                    isl.rimWidth = r.Range(0.12f, 0.22f);
                    isl.lagoonDepth = r.Range(4f, 11f);
                    isl.reefCrest = r.Range(0.3f, 1.0f);
                    isl.cliffiness = -1f;
                    if (r.Chance(0.75f)) { isl.atollOpenAng = r.Range(0f, 6.2831853f); isl.atollOpenSpan = r.Range(0.4f, 1.3f); }
                    isl.warp = r.Range(0.4f, 0.6f);
                    isl.coast = r.Range(0.06f, 0.1f);
                    isl.bend = r.Range(-0.3f, 0.3f);
                    isl.shelfWidthBeach = 25f; isl.shelfDepthBeach = 2.5f; isl.dropBeach = 0.4f;
                    isl.shelfWidthCliff = 25f; isl.shelfDepthCliff = 2.5f; isl.dropCliff = 0.4f;
                    break;

                case IslandArchetype.Skerries:   // one stack of a cluster; the generator makes the cluster
                    isl.radius = r.Range(45f, 100f);   // v5: was 22–75
                    isl.aspect = r.Range(0.45f, 1f);
                    isl.peak = r.Chance(0.3f) ? -r.Range(0.6f, 3.5f) : r.Range(6f, 32f);
                    isl.exponent = r.Range(0.5f, 0.8f);
                    isl.ridgeAmount = 0.3f;
                    isl.cliffiness = r.Range(0.4f, 0.9f);
                    isl.cliffHeight = Math.Abs(isl.peak) * 0.75f;
                    isl.warp = r.Range(0.25f, 0.4f);
                    isl.coast = r.Range(0.15f, 0.25f);
                    isl.shelfWidthBeach = r.Range(20f, 40f); isl.shelfDepthBeach = r.Range(4f, 7f); isl.dropBeach = r.Range(0.25f, 0.4f);
                    isl.shelfWidthCliff = r.Range(8f, 18f); isl.shelfDepthCliff = r.Range(7f, 11f); isl.dropCliff = r.Range(0.5f, 0.8f);
                    break;

                case IslandArchetype.Sandbank:
                    isl.peak = -r.Range(1f, 6f);
                    isl.exponent = 1f;
                    isl.warp = r.Range(0.2f, 0.35f);
                    isl.coast = r.Range(0.05f, 0.12f);
                    // no straight bars (user 2026-12-09: "too many straight lines of shallows — arcs or patches")
                    isl.variant = r.PickWeighted(new[] { 0.8f, 1.2f, 1f });
                    switch (isl.variant)
                    {
                        case 0:   // arc
                            isl.radius = r.Range(200f, 480f); isl.aspect = r.Range(0.16f, 0.32f);
                            isl.bend = r.Sign() * r.Range(0.25f, 0.55f); isl.warp = r.Range(0.25f, 0.4f); break;
                        case 1:   // broad patch
                            isl.radius = r.Range(140f, 360f); isl.aspect = r.Range(0.45f, 0.9f); isl.coast = r.Range(0.15f, 0.28f); break;
                        default:  // a group of patches
                            isl.radius = r.Range(70f, 150f); isl.aspect = r.Range(0.5f, 0.95f); isl.coast = r.Range(0.12f, 0.22f);
                            lobes = r.Range(2, 5); break;
                    }
                    break;
            }

            // coves on mountains and hills
            if ((type == IslandArchetype.Mountain || type == IslandArchetype.Hills) && r.Chance(0.4f))
            {
                int coves = r.Chance(0.3f) ? 2 : 1;
                for (int c = 0; c < coves; c++)
                {
                    float ba = r.Range(0f, 6.2831853f), bd = r.Range(0.8f, 1.05f);
                    AddBay(isl, (float)Math.Cos(ba) * bd, (float)Math.Sin(ba) * bd * isl.aspect,
                           r.Range(0.2f, 0.38f), r.Range(0.5f, 1.4f), r.Range(0f, 3.14159f));
                }
            }

            // what grows on it (per island, so one map can mix sandy cays, green hills and rocky peaks)
            // 2026-12-09 (§8): high islands forested to the shore and bare only at the top crags, as on the references
            // (were forest 0.45–0.9, rock line 0.55–0.95 of the peak: grey hills over lime lawns)
            switch (type)
            {
                case IslandArchetype.Mountain:
                    isl.sandLine = r.Range(1.8f, 2.6f); isl.forest = r.Range(0.75f, 0.95f); isl.rockLine = isl.peak * r.Range(0.8f, 0.95f); break;
                case IslandArchetype.Ridge:
                    isl.sandLine = r.Range(1.8f, 2.6f); isl.forest = r.Range(0.7f, 0.92f); isl.rockLine = isl.peak * r.Range(0.85f, 0.97f); break;
                case IslandArchetype.Crescent:
                    isl.sandLine = r.Range(2f, 3f); isl.forest = r.Range(0.7f, 0.95f); isl.rockLine = isl.peak * r.Range(0.9f, 1f); break;
                case IslandArchetype.Hills:
                    isl.sandLine = r.Range(2f, 3.4f); isl.forest = r.Range(0.7f, 0.95f); break;
                case IslandArchetype.Cay:
                    isl.sandLine = r.Range(3f, 6f); isl.forest = r.Range(0.05f, 0.45f); break;
                case IslandArchetype.Atoll:
                    isl.sandLine = r.Range(2.5f, 4f); isl.forest = r.Range(0.05f, 0.3f); break;
                case IslandArchetype.Skerries:
                    isl.sandLine = 0.6f; isl.forest = 0.1f; isl.rockLine = Math.Max(2f, isl.peak * 0.3f); break;
            }

            if (theme != null) isl.cliffiness = Math.Max(-1f, Math.Min(1f, isl.cliffiness + theme.cliffBias));

            // v16: the coast follows the rock, and a coastal plain lies before the mountains (their own random stream:
            // the rest of the island is rolled as before)
            {
                var rc = new MapRandom(MapHash.Hash(isl.noiseSeed, 0xC0A57UL));
                float hard = rc.Range(0.1f, 0.2f), pl = rc.Range(0f, 1f);
                switch (type)
                {
                    case IslandArchetype.Mountain: isl.hardCoast = hard; isl.plainWidth = 35f + 55f * pl; break;
                    case IslandArchetype.Ridge: isl.hardCoast = hard * 0.5f; isl.plainWidth = 12f + 25f * pl; break;   // in radii of a long island
                    case IslandArchetype.Crescent: isl.hardCoast = hard * 0.8f; isl.plainWidth = 18f + 30f * pl; break;
                    case IslandArchetype.Hills: isl.hardCoast = hard * 0.8f; break;
                }
                isl.exposure = type == IslandArchetype.Atoll || type == IslandArchetype.Sandbank || type == IslandArchetype.Skerries
                    ? 0f : rc.Range(0.55f, 1f);
            }

            // fringing reef off the beaches: the shallow strip between it and the shore is a lagoon
            // low islands get reefs more often than high ones
            float reefMul = type == IslandArchetype.Cay ? 1.4f : type == IslandArchetype.Hills ? 1f
                          : type == IslandArchetype.Crescent ? 0.8f : 0.5f;
            if (theme != null && type != IslandArchetype.Atoll && type != IslandArchetype.Sandbank && type != IslandArchetype.Skerries
                && r.Chance(Math.Min(1f, theme.reefChance * reefMul)))
            {
                isl.reefDist = isl.shelfWidthBeach * r.Range(0.45f, 0.85f);
                isl.reefWidth = r.Range(14f, 32f);
                isl.reefCrest = r.Range(0.4f, 1.6f);
                // an arc along one or two sides; seldom the whole ring
                isl.reefAng = r.Range(0f, 6.2831853f);
                if (r.Chance(0.12f)) isl.reefSpan = 4f;
                else
                {
                    isl.reefSpan = r.Range(0.5f, 1.3f);
                    if (r.Chance(0.4f)) { isl.reefAng2 = isl.reefAng + r.Sign() * r.Range(2f, 3.6f); isl.reefSpan2 = r.Range(0.35f, 0.9f); }
                }
            }

            if (type == IslandArchetype.Cay && isl.variant == 2) lobes = r.Range(2, 5);
            if (type == IslandArchetype.Cay && isl.variant == 1) lobes = r.Chance(0.65f) ? 1 : 0;

            // lobes: peninsulas, a second massif, a double cay
            isl.lobeU = new float[lobes]; isl.lobeV = new float[lobes]; isl.lobeR = new float[lobes]; isl.lobeA = new float[lobes];
            isl.lobeH = new float[lobes];
            for (int i = 0; i < lobes; i++)
            {
                // crescents keep their bay side (+u) free
                float a = type == IslandArchetype.Crescent ? r.Range(1.9f, 4.4f) : r.Range(0f, 6.2831853f);
                float dist = r.Range(0.7f, 1.5f);
                isl.lobeU[i] = (float)Math.Cos(a) * dist;
                isl.lobeV[i] = (float)Math.Sin(a) * dist / isl.aspect;   // stored in v units (minor axis radii)
                isl.lobeR[i] = r.Range(0.22f, 0.5f);
                isl.lobeA[i] = r.Range(0.3f, 0.9f);
                isl.lobeH[i] = r.Range(0.3f, 0.75f);
                if ((type == IslandArchetype.Cay || type == IslandArchetype.Sandbank) && isl.variant == 2)
                {
                    // separate islets around the first one, on the same bank
                    float da = r.Range(1.6f, 3.2f);
                    isl.lobeU[i] = (float)Math.Cos(a) * da;
                    isl.lobeV[i] = (float)Math.Sin(a) * da;
                    isl.lobeR[i] = r.Range(0.35f, 0.8f);
                    isl.lobeA[i] = r.Range(0.4f, 1f);
                    isl.lobeH[i] = r.Range(0.6f, 1f);
                }
                else if (type == IslandArchetype.Cay && isl.variant == 1)
                {
                    // hook at one tip of the spit, bent back toward the inside of the arc
                    float tip = r.Sign();
                    isl.lobeR[i] = r.Range(0.1f, 0.16f);
                    isl.lobeA[i] = r.Range(1.8f, 2.8f);   // long across the spit
                    isl.lobeU[i] = tip * r.Range(0.82f, 0.95f);
                    isl.lobeV[i] = Math.Sign(isl.bend) * isl.lobeR[i] * isl.lobeA[i] * 0.8f / isl.aspect;
                    isl.lobeH[i] = 0.8f;
                }
            }
            // v7: a sand tail — a long low spit running out from the beach of a high island (the user's references
            // 2026-12-09: white sand tails off forested islands). Own random stream: the rest of the island is unchanged.
            if (type == IslandArchetype.Mountain || type == IslandArchetype.Hills || type == IslandArchetype.Crescent
                || type == IslandArchetype.Ridge)
            {
                var rt = new MapRandom(MapHash.Hash(isl.noiseSeed, 0x7A11UL));
                if (rt.Chance(0.3f))
                {
                    // along the minor axis (v) the lobe's long side (lobeA) points away from the island
                    float side = rt.Chance(0.5f) ? 1f : -1f;
                    float lr = rt.Range(0.1f, 0.17f), la = rt.Range(2.2f, 3.6f);
                    float lu = rt.Range(-0.45f, 0.45f), lv = side * (1f + lr * la * 0.55f) / isl.aspect;
                    System.Array.Resize(ref isl.lobeU, lobes + 1); System.Array.Resize(ref isl.lobeV, lobes + 1);
                    System.Array.Resize(ref isl.lobeR, lobes + 1); System.Array.Resize(ref isl.lobeA, lobes + 1);
                    System.Array.Resize(ref isl.lobeH, lobes + 1);
                    isl.lobeU[lobes] = lu; isl.lobeV[lobes] = lv; isl.lobeR[lobes] = lr; isl.lobeA[lobes] = la;
                    isl.lobeH[lobes] = 0.012f;   // barely above the sea: below the sand line, so it is beach
                    lobes++;
                }
            }
            // v6: a channel right through some big islands (deep for every ship, or only for frigates), a lake in some.
            // Sizes are in generator units: the finished map is scaled ×worldScale (3) — a channel 30–60 here is
            // 90–180 m wide in the game. Depth is not scaled (it is set by the ships' drafts).
            bool big = isl.radius * (float)Math.Sqrt(Math.Max(isl.aspect, 0.05f)) > 200f;
            if (big && (type == IslandArchetype.Mountain || type == IslandArchetype.Hills || type == IslandArchetype.Ridge
                        || type == IslandArchetype.Crescent) && r.Chance(0.3f))
            {
                float rE = isl.radius * (float)Math.Sqrt(isl.aspect);
                // a ridge is cut across, not along
                isl.channelAng = type == IslandArchetype.Ridge ? isl.angle + 1.5707963f + r.Range(-0.5f, 0.5f) : r.Range(0f, 6.2831853f);
                isl.channelOff = r.Range(-0.3f, 0.3f) * rE;
                isl.channelAmp = r.Range(12f, 45f);
                isl.channelFreq = 6.2831853f / r.Range(160f, 340f);
                isl.channelPhase = r.Range(0f, 6.2831853f);
                isl.channelHalfW = r.Range(15f, 30f);   // ×3 in the game: 90–180 m wide at the waterline
                isl.channelDepth = r.Chance(0.6f) ? r.Range(8.5f, 13f) : r.Range(4.5f, 6f);   // all ships / frigates only
                // v16: no channel through a volcano (seed 16: it cut the cone beside the crater and left half a crater)
                if (isl.crater > 0f) isl.channelHalfW = 0f;
            }

            // v17: the island's build, from its own random stream (an island that rolls Plain is as it was in v16)
            {
                var rf = new MapRandom(MapHash.Hash(isl.noiseSeed, 0xF02A5UL));
                float fr = rf.Range(0f, 1f), fa = rf.Range(0f, 6.2831853f), fk = rf.Range(0f, 1f), fh = rf.Range(0f, 1f);
                bool volcano = isl.crater > 0f;
                var f = IslandForm.Plain;
                if (volcano) { if (fr < 0.3f) f = IslandForm.Amphitheatre; }
                else switch (type)
                {
                    case IslandArchetype.Mountain:
                        f = fr < 0.14f ? IslandForm.Cuesta : fr < 0.28f ? IslandForm.Twin : fr < 0.38f ? IslandForm.Amphitheatre
                          : fr < 0.5f ? IslandForm.Terraced : fr < 0.6f ? IslandForm.Tableland : IslandForm.Plain; break;
                    case IslandArchetype.Hills:
                        f = fr < 0.22f ? IslandForm.Tableland : fr < 0.4f ? IslandForm.Terraced : fr < 0.52f ? IslandForm.Cuesta : IslandForm.Plain; break;
                    case IslandArchetype.Ridge:
                        f = fr < 0.24f ? IslandForm.Cuesta : fr < 0.44f ? IslandForm.Twin : IslandForm.Plain; break;
                    case IslandArchetype.Crescent:
                        f = fr < 0.14f ? IslandForm.Tableland : fr < 0.3f ? IslandForm.Cuesta : IslandForm.Plain; break;
                }
                isl.form = f;
                isl.formAng = fa;
                switch (f)
                {
                    case IslandForm.Tableland:
                        // lower than a mountain, walled: the cliff is most of its height, and it has no coastal plain
                        if (type == IslandArchetype.Mountain) { isl.peak *= 0.5f; isl.rockLine *= 0.5f; }
                        isl.peak = Math.Max(isl.peak, 16f);
                        isl.formK = 0.14f + 0.14f * fk;
                        isl.cliffiness = Math.Min(1f, isl.cliffiness + 0.75f);
                        isl.cliffHeight = Math.Max(isl.cliffHeight, isl.peak * (0.55f + 0.25f * fh));
                        isl.plainWidth = 0f;
                        isl.ridgeAmount *= 0.3f; isl.massif *= 0.45f;
                        if (isl.rockLine > 0f) isl.rockLine = Math.Max(isl.rockLine, isl.peak * 1.3f);   // the top is green
                        break;
                    case IslandForm.Cuesta:
                        // a ridge tilts across its length
                        if (type == IslandArchetype.Ridge) isl.formAng = isl.angle + (fk < 0.5f ? 1.5707963f : -1.5707963f);
                        isl.ridgeAmount *= 0.55f;
                        break;
                    case IslandForm.Twin:
                        isl.formK = -0.22f + 0.44f * fk;
                        isl.formH = 0.5f + 0.5f * fh;
                        break;
                    case IslandForm.Amphitheatre:
                        isl.formK = 0.55f + 0.4f * fk;
                        break;
                    case IslandForm.Terraced:
                        isl.formK = Math.Max(6f, Math.Min(22f, isl.peak * (0.1f + 0.06f * fk)));
                        break;
                }
                // a drowned coast: a mountain, ridge or hills, one in six
                isl.drowned = !volcano && (type == IslandArchetype.Mountain || type == IslandArchetype.Ridge || type == IslandArchetype.Hills)
                              && rf.Range(0f, 1f) < 0.17f;
            }
            if (big && (type == IslandArchetype.Mountain || type == IslandArchetype.Hills || type == IslandArchetype.Crescent
                        || (type == IslandArchetype.Cay && isl.variant == 0)) && r.Chance(0.25f))
            {
                float rE = isl.radius * (float)Math.Sqrt(isl.aspect);
                float la = r.Range(0f, 6.2831853f), ld = r.Range(0f, 0.25f) * rE;
                isl.lakeX = (float)Math.Cos(la) * ld; isl.lakeZ = (float)Math.Sin(la) * ld;
                isl.lakeR = r.Range(0.16f, 0.3f) * rE;
                isl.lakeA = r.Range(0.5f, 1f);
                isl.lakeRot = r.Range(0f, 3.14159f);
            }

            // v16: 22 % of the volcanoes are calderas the sea has flooded (Santorini, Deception Island): a round deep
            // bay inside the cone with one breach in the wall — a harbour. No lake in such a one.
            if (isl.crater > 0f)
            {
                var rk = new MapRandom(MapHash.Hash(isl.noiseSeed, 0xCA1DE7AUL));
                if (rk.Chance(0.22f))
                {
                    float share = rk.Range(0.3f, 0.4f);
                    isl.form = IslandForm.Plain;   // v17: a caldera is already a build of its own
                    isl.calderaR = 0.85f * isl.radius * (float)Math.Sqrt(isl.aspect) * share;
                    isl.breachAng = rk.Range(0f, 6.2831853f);
                    isl.breachHalfW = rk.Range(28f, 42f);
                    isl.crater = share * 0.8f;   // the cone's profile ends at the bay's rim; the crater branch is not reached
                    isl.lakeR = 0f;
                }
            }

            if (!prepare) return isl;   // the caller changes its shape first
            isl.Prepare();
            isl.MeasureExtent();
            return isl;
        }

        /// <summary>
        /// v16: the land of a Coast or Strait map — a mountain range along one edge of the map (edge 0…3: −x, +x, −z,
        /// +z), with big bays and capes. Its far shore is the map's edge itself (the generator makes the edge water, so
        /// the ground slopes down to it and nothing is cut off); it ends before the edge's corners.
        /// </summary>
        public static Island RollMainland(int id, ulong mapSeed, ThemeProfile theme, int edge, float mapSize, float depthShare)
        {
            var r = new MapRandom(MapHash.Hash(mapSeed, MapStream.Shape, (ulong)id));
            float half = mapSize * 0.5f;
            var isl = new Island
            {
                id = id,
                type = IslandArchetype.Mainland,
                noiseSeed = MapHash.Hash(mapSeed, MapStream.Noise, (ulong)id),
                shelfWidthBeach = r.Range(90f, 180f), shelfDepthBeach = r.Range(5f, 8f), dropBeach = r.Range(0.10f, 0.16f),
                shelfWidthCliff = r.Range(18f, 40f), shelfDepthCliff = r.Range(9f, 14f), dropCliff = r.Range(0.35f, 0.55f),
                warp = r.Range(0.18f, 0.3f),
                coast = r.Range(0.14f, 0.22f),
                aspect = 1f,
                radius = 900f,   // the scale of its ridges, massif and plains (not its size)
                mainDepth = mapSize * depthShare,
                mainHalfLen = half * r.Range(0.8f, 0.95f),
                x = edge == 0 ? -half : edge == 1 ? half : r.Range(-0.12f, 0.12f) * mapSize,
                z = edge == 2 ? -half : edge == 3 ? half : r.Range(-0.12f, 0.12f) * mapSize,
                angle = edge == 0 ? 0f : edge == 1 ? 3.14159265f : edge == 2 ? 1.5707963f : -1.5707963f,
            };
            float hs = theme != null ? theme.heightScale : 1f;
            isl.peak = r.Range(110f, 200f) * hs;
            isl.exponent = r.Range(0.75f, 1.0f);
            isl.ridgeAmount = r.Range(0.45f, 0.65f);
            isl.ridgeScale = r.Range(0.35f, 0.55f);
            isl.massif = r.Range(0.3f, 0.5f);
            isl.cliffiness = r.Range(-0.15f, 0.3f);
            isl.cliffHeight = r.Range(12f, 30f);
            isl.sandLine = r.Range(1.8f, 2.6f); isl.forest = r.Range(0.75f, 0.95f); isl.rockLine = isl.peak * r.Range(0.85f, 0.97f);
            isl.hardCoast = r.Range(0.12f, 0.2f);
            isl.plainWidth = r.Range(35f, 80f);
            isl.exposure = r.Range(0.55f, 1f);
            if (theme != null) isl.cliffiness = Math.Max(-1f, Math.Min(1f, isl.cliffiness + theme.cliffBias));
            if (theme != null && r.Chance(Math.Min(1f, theme.reefChance * 0.6f)))
            {
                isl.reefDist = isl.shelfWidthBeach * r.Range(0.45f, 0.85f);
                isl.reefWidth = r.Range(14f, 32f);
                isl.reefCrest = r.Range(0.4f, 1.6f);
                isl.reefAng = isl.angle; isl.reefSpan = 4f;   // along the whole front, where the coast is beach
            }
            isl.Prepare();
            isl.MeasureExtent();
            return isl;
        }

        /// <summary>v16, Mainland: how far a point is from the map's edge the land lies along, toward the map's middle, units.</summary>
        public float MainlandInward(float px, float pz) => (px - x) * (float)Math.Cos(angle) + (pz - z) * (float)Math.Sin(angle);
    }
}
