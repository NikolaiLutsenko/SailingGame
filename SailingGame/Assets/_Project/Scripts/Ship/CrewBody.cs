using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>Where a man works, this frame: the deck under the thing he serves and three directions, all in the world.
    /// Points said "in its space" are m to the right, above the deck, out (a gun: to the port; a pin: to the pin).</summary>
    public class CrewPlace
    {
        public Vector3 O, right, up, outw;
        public Quaternion ShipRot;
        public Vector3 W(Vector3 p) => O + right * p.x + up * p.y + outw * p.z;
        public Vector3 Dir(Vector3 p) => right * p.x + up * p.y + outw * p.z;
        public Vector3 Loc(Vector3 w) { Vector3 d = w - O; return new Vector3(Vector3.Dot(d, right), Vector3.Dot(d, up), Vector3.Dot(d, outw)); }
    }

    public enum CrewHold { Hang, Point, Grip, Knee }

    public struct CrewHand
    {
        public CrewHold mode;
        public Vector3 p, axis, palm;       // the station's space: the wrist (Point) or the place on a staff along `axis` (Grip)
        public float curl, snap;
        public bool own;                    // a place on his own body: goes with it, and the body never goes after it
        public CrewHand Own() { own = true; return this; }
        public bool turned, ahead;          // the hand turned as `fingers` and `faces` say; the elbow before the body, not behind
        public Vector3 fingers, faces;      // by his body: x inward for this arm, y up, z ahead - where the fingers point and the palm looks
        public CrewHand Turned(Vector3 fingers, Vector3 faces, bool ahead = false) { turned = true; this.fingers = fingers; this.faces = faces; this.ahead = ahead; return this; }
        /// <summary>Laid on something from above.</summary>
        public CrewHand Laid() => Turned(new Vector3(0.2f, -0.1f, 1f), Vector3.down);
        public static CrewHand OnKnee => new CrewHand { mode = CrewHold.Knee, curl = 0.3f, snap = 0.16f };
        public static CrewHand Hang => new CrewHand { mode = CrewHold.Hang, curl = 0.35f, snap = 0.22f }.Turned(new Vector3(0f, -1f, 0.12f), new Vector3(1f, 0f, -0.25f));
        public static CrewHand At(Vector3 p, float curl = 0.3f, float snap = 0.16f) => new CrewHand { mode = CrewHold.Point, p = p, curl = curl, snap = snap };
        public static CrewHand On(Vector3 p, Vector3 axis, Vector3 palm, float curl = 1f, float snap = 0.07f) =>
            new CrewHand { mode = CrewHold.Grip, p = p, axis = axis, palm = palm, curl = curl, snap = snap };
    }

    public struct CrewTarget
    {
        public Vector2 spot;                // where he stands: m to the right of the bore and out from the breech's place
        public float yaw;                   // degrees he faces, from straight out toward the right
        public float drop, lean, twist;     // m the hips are lowered; degrees the body leans forward, the chest is turned right
        public float wide, lunge;           // m: half the feet's spread; the gun-side foot ahead of the other
        public float heel, walk;            // degrees the heel of the other foot is raised; 0..1 he walks the way he faces
        public bool calm;                   // nothing hurries him: he turns round step by step
        public CrewHand gunHand, farHand;      // the hand on the gun's side as he faces out, and the other
        public Vector3 look;                // what he looks at, the station's space
    }
    /// <summary>
    /// The body of a man who is told only where he is wanted and what his hands do (CrewTarget): his feet step after the
    /// place, the hips, the spine, the head and the arms follow, on a CrewRig. The gun crews (Combat/ShipGunCrews, M3.17)
    /// and the sail crews (ShipSailCrews, M3.19) are such men; what they do is theirs.
    /// </summary>
    public class CrewBody
    {
        const float Balance = 0.3f;             // share of the ship's heel a man's body stands against

        class Foot
        {
            public Vector2 at, from, to;
            public float yaw, yawFrom, yawTo, stepT = -1f, dur = 0.3f, heel;
            public bool Stepping => stepT >= 0f;
        }

        class HandState { public Vector3 cur, vel; public float grip, curl = 0.35f; public bool init; }

        public CrewRig rig;
        public float side;                      // +1 he stands on the right of what he serves as it looks out
        public float now, gap;
        public float deep = 1f, bend = 1f;      // his own way of crouching and bending
        protected System.Random rng;
        readonly Foot leftFoot = new Foot(), rightFoot = new Foot();
        readonly HandState leftHand = new HandState(), rightHand = new HandState();
        public bool placed;                     // he has been posed at least once
        protected float breath, nextShift;
        float yaw, yawVel, drop, dropVel, lean, leanVel, twist, twistVel;
        float lookYaw, lookPitch, lookYawVel, lookPitchVel;
        float weight, weightTo, weightVel;
        Vector3 pull, glance; float nextGlance;
        Vector3 rideAt; Quaternion rideRot;     // the figure in the ship's space, for the frames it is not posed

        protected float Rand(float a, float b) => Mathf.Lerp(a, b, (float)rng.NextDouble());

        public static float Damp(float v, float to, ref float vel, float time, float dt) =>
            dt > 1e-5f ? Mathf.SmoothDamp(v, to, ref vel, time, Mathf.Infinity, dt) : v;

        /// <summary>A point by his body: m to his right, above the deck (standing straight; his crouch and lean are taken off), ahead of him.</summary>
        public static Vector3 By(in CrewTarget t, CrewBody m, float r, float h, float f)
        {
            float y = t.yaw * Mathf.Deg2Rad, sn = Mathf.Sin(y), cs = Mathf.Cos(y);
            float torso = Mathf.Max(0f, h - m.rig.hipHeight), ln = t.lean * Mathf.Deg2Rad;
            float fwd = f + torso * Mathf.Sin(ln) - 0.1f * Mathf.Sin(ln), high = Mathf.Min(h, m.rig.hipHeight) + torso * Mathf.Cos(ln) - t.drop;
            return new Vector3(t.spot.x + cs * r + sn * fwd, high, t.spot.y - sn * r + cs * fwd);
        }

        /// <summary>Down on his haunches: the feet close, one ahead, the heel of the other off the deck.</summary>
        public static void Haunches(CrewBody m, ref CrewTarget t, float lean)
        {
            t.drop = (m.rig.hipHeight - 0.44f) / m.deep;   // all the way, whatever his own way of crouching
            t.lean = lean; t.wide = 0.10f; t.lunge = 0.24f; t.heel = 38f;
        }

        /// <summary>Hands clasped behind his back.</summary>
        public static void Behind(CrewBody m, ref CrewTarget t)
        {
            float s = m.side;
            t.gunHand = CrewHand.At(By(t, m, -s * 0.07f, m.rig.hipHeight + 0.04f, -0.13f), 0.5f, 0.3f).Own().Turned(new Vector3(0.7f, -0.7f, 0f), Vector3.back);
            t.farHand = CrewHand.At(By(t, m, s * 0.07f, m.rig.hipHeight + 0.02f, -0.13f), 0.5f, 0.3f).Own().Turned(new Vector3(0.7f, -0.7f, 0f), Vector3.back);
        }

        /// <summary>What he looks at: mostly `main`, now and then about him.</summary>
        public Vector3 Glance(CrewPlace st, Vector3 main)
        {
            if (now >= nextGlance)
            {
                double r = rng.NextDouble();
                glance = r < 0.55 ? Vector3.zero : r < 0.7 ? new Vector3(Rand(-6f, 6f), 1.5f, Rand(-6f, 2f)) : r < 0.85 ? new Vector3(side * -1f, 0.3f, 1f) : new Vector3(Rand(-3f, 3f), 9f, Rand(-2f, 4f));
                nextGlance = now + Rand(1.5f, 5f);
            }
            return glance == Vector3.zero ? main : glance;
        }

        /// <summary>Not posed this frame: he keeps his pose and goes with the ship.</summary>
        public void Ride(CrewPlace st)
        {
            if (!placed) return;
            rig.figure.transform.SetPositionAndRotation(st.W(rideAt), st.ShipRot * rideRot);
        }

        /// <summary>Long unseen: the next pose puts him where he is wanted at once.</summary>
        public void Renew() { placed = false; leftHand.init = rightHand.init = false; leftFoot.stepT = rightFoot.stepT = -1f; pull = Vector3.zero; }

        public readonly CrewShadow shadow = new CrewShadow();

        public void Pose(CrewPlace st, float dt, ref CrewTarget t)
        {
            now += dt; gap = 0f;
            if (!placed) { yaw = t.yaw; drop = t.drop; lean = t.lean; }
            // right round in one go the legs would tangle: the feet turn a part of it at a step, the body with them
            float face = t.yaw;
            if (t.calm && placed) { float feet = (leftFoot.yaw + rightFoot.yaw) * 0.5f; face = feet + Mathf.Clamp(t.yaw - feet, -TurnStep, TurnStep); }
            yaw = Damp(yaw, face, ref yawVel, 0.26f, dt);
            drop = Damp(drop, t.drop, ref dropVel, 0.2f, dt);
            lean = Damp(lean, t.lean, ref leanVel, 0.2f, dt);
            twist = Damp(twist, t.twist, ref twistVel, 0.22f, dt);
            Feet(dt, t, face);
            placed = true;

            float y = yaw * Mathf.Deg2Rad;
            Vector3 U = st.up, F = st.Dir(new Vector3(Mathf.Sin(y), 0f, Mathf.Cos(y))), R = st.Dir(new Vector3(Mathf.Cos(y), 0f, -Mathf.Sin(y)));
            Vector2 mid = (leftFoot.at + rightFoot.at) * 0.5f;
            Vector3 stand = st.W(new Vector3(mid.x, 0f, mid.y));
            rig.Begin(stand, F, U);
            rideAt = st.Loc(rig.figure.transform.position);
            rideRot = Quaternion.Inverse(st.ShipRot) * rig.figure.transform.rotation;

            // from foot to foot now and then; breathing
            if (now >= nextShift)
            {
                double r = rng.NextDouble();
                weightTo = r < 0.4 ? -1f : r < 0.8 ? 1f : 0f;
                nextShift = now + Rand(5f, 13f);
            }
            bool walking = leftFoot.Stepping || rightFoot.Stepping;
            float busy = Mathf.Clamp01(Mathf.Abs(t.drop - drop) * 8f + Mathf.Abs(t.lean - lean) / 15f);
            weight = Damp(weight, walking ? (leftFoot.Stepping ? 0.7f : -0.7f) : weightTo * (1f - busy), ref weightVel, walking ? 0.12f : 0.9f, dt);
            breath += dt * 1.9f;

            // the hips: over the feet, lowered until both legs reach; back a little as he leans; after hands that fall short
            float ln = lean * Mathf.Deg2Rad;
            Vector3 shift = -F * (0.10f * Mathf.Sin(ln)) + R * (0.035f * weight) + st.Dir(new Vector3(pull.x, 0f, pull.z));
            Vector3 aL = Ankle(st, rig.leftLeg, leftFoot, U), aR = Ankle(st, rig.rightLeg, rightFoot, U);
            float d = Mathf.Max(Mathf.Min(drop - pull.y, rig.hipHeight - (t.heel > 0f ? 0.32f : 0.15f)), 0f);   // no hand pulls him through the deck
            d = Mathf.Max(d, Need(rig.leftLeg, aL, shift, U), Need(rig.rightLeg, aR, shift, U));
            rig.hips.position += shift - U * d;
            rig.hips.rotation = Quaternion.AngleAxis(lean * 0.22f, R) * Quaternion.AngleAxis(-2.5f * weight, F) * rig.hips.rotation;
            Vector3 lat = -R;
            Leg(st, rig.leftLeg, leftFoot, aL, U);
            Leg(st, rig.rightLeg, rightFoot, aR, U);

            // the spine: forward, round, against the heel, breathing
            var upright = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(U, Vector3.up), Balance);
            if (rig.spine != null) rig.spine.rotation = Quaternion.AngleAxis(lean * 0.30f, R) * Quaternion.AngleAxis(2.5f * weight, F) * upright * rig.spine.rotation;
            if (rig.spine1 != null) rig.spine1.rotation = Quaternion.AngleAxis(twist * 0.5f, U) * Quaternion.AngleAxis(lean * 0.26f, R) * rig.spine1.rotation;
            if (rig.spine2 != null) rig.spine2.rotation = Quaternion.AngleAxis(twist * 0.5f, U) * Quaternion.AngleAxis(lean * 0.22f + 0.7f * Mathf.Sin(breath), R) * rig.spine2.rotation;

            // the head: to what he looks at, as far as a neck goes
            if (rig.head != null && rig.Level < Crew.Coarse)   // farther off he is a few pixels: the head goes with the back
            {
                Vector3 to = st.W(t.look) - rig.head.position;
                float lx = Vector3.Dot(to, R), ly = Vector3.Dot(to, U), lz = Vector3.Dot(to, F);
                float wantYaw = Mathf.Clamp(Mathf.Atan2(lx, lz) * Mathf.Rad2Deg - twist, -72f, 72f);
                float wantPitch = Mathf.Clamp(-Mathf.Atan2(ly, Mathf.Sqrt(lx * lx + lz * lz)) * Mathf.Rad2Deg - lean, -50f, 35f);
                if (dt <= 1e-5f) { lookYaw = wantYaw; lookPitch = wantPitch; }
                lookYaw = Damp(lookYaw, wantYaw, ref lookYawVel, 0.3f, dt);
                lookPitch = Damp(lookPitch, wantPitch, ref lookPitchVel, 0.3f, dt);
                if (rig.neck != null) rig.neck.rotation = Quaternion.AngleAxis(lookYaw * 0.4f, U) * Quaternion.AngleAxis(lookPitch * 0.4f, R) * rig.neck.rotation;
                rig.head.rotation = Quaternion.AngleAxis(lookYaw * 0.6f, U) * Quaternion.AngleAxis(lookPitch * 0.6f, R) * rig.head.rotation;
            }

            // the arms
            var gunArm = side > 0f ? rig.left : rig.right; var farArm = side > 0f ? rig.right : rig.left;
            var gunState = side > 0f ? leftHand : rightHand; var farState = side > 0f ? rightHand : leftHand;
            t.gunHand.p = OwnPlace(t, t.gunHand, mid); t.farHand.p = OwnPlace(t, t.farHand, mid);
            Vector3 miss = Arm(st, gunArm, t.gunHand, gunState, dt, F, lat, U) + Arm(st, farArm, t.farHand, farState, dt, F, lat, U);
            Vector3 local = new Vector3(Vector3.Dot(miss, st.right), Vector3.Dot(miss, st.up), Vector3.Dot(miss, st.outw));
            pull = pull * Mathf.Exp(-2.5f * dt) + local * (1f - Mathf.Exp(-25f * dt));
            var along = Vector2.ClampMagnitude(new Vector2(pull.x, pull.z), 0.22f);
            pull = new Vector3(along.x, Mathf.Clamp(pull.y, -0.22f, 0.05f), along.y);
        }

        /// <summary>A place on his body, said as if he already stood where he is wanted: to where he stands now.</summary>
        Vector3 OwnPlace(in CrewTarget t, in CrewHand h, Vector2 mid)
        {
            if (!h.own) return h.p;
            Vector3 d = Quaternion.AngleAxis(yaw - t.yaw, Vector3.up) * new Vector3(h.p.x - t.spot.x, 0f, h.p.z - t.spot.y);
            return new Vector3(mid.x + d.x, h.p.y, mid.y + d.z);
        }

        // ------------------------------------------------------------ the feet: they step after the place he is wanted at

        const float TurnStep = 60f;         // degrees
        const float WalkWide = 0.05f;       // m: half the spread of a walking man's feet

        void Feet(float dt, in CrewTarget t, float face)
        {
            float y = face * Mathf.Deg2Rad;
            Vector2 f = new Vector2(Mathf.Sin(y), Mathf.Cos(y)), r = new Vector2(Mathf.Cos(y), -Mathf.Sin(y));
            float lead = side > 0f ? 1f : -1f;      // facing out the gun is on his left if he stands to its right: that foot leads
            // who walks the way he faces, in no hurry, sets his feet near one line, toes ahead; to stand he spreads them again
            float walk = t.walk;
            if (placed && t.calm)
            {
                Vector2 go = t.spot - (leftFoot.at + rightFoot.at) * 0.5f;
                walk = Mathf.Max(walk, Mathf.InverseLerp(0.25f, 0.6f, go.magnitude) * Mathf.Abs(Vector2.Dot(go.normalized, f)));
            }
            float wide = Mathf.Lerp(t.wide, Mathf.Min(t.wide, WalkWide), walk), splay = Mathf.Lerp(9f, 3f, walk);
            Vector2 spot = t.spot + f * (0.13f * t.walk);   // pacing, the foot lands ahead of him
            Vector2 wantL = spot - r * wide + f * (t.lunge * 0.5f * lead), wantR = spot + r * wide - f * (t.lunge * 0.5f * lead);
            float yawL = face - splay, yawR = face + splay;
            leftFoot.heel = Mathf.MoveTowards(leftFoot.heel, lead > 0f ? 0f : t.heel, dt * 120f); rightFoot.heel = Mathf.MoveTowards(rightFoot.heel, lead > 0f ? t.heel : 0f, dt * 120f);
            if (!placed)
            {
                leftFoot.at = wantL; rightFoot.at = wantR; leftFoot.yaw = yawL; rightFoot.yaw = yawR;
                leftFoot.heel = lead > 0f ? 0f : t.heel; rightFoot.heel = lead > 0f ? t.heel : 0f;
                return;
            }
            if (!leftFoot.Stepping && !rightFoot.Stepping)
            {
                float eL = (wantL - leftFoot.at).magnitude + Mathf.Abs(yawL - leftFoot.yaw) / 90f * 0.25f;
                float eR = (wantR - rightFoot.at).magnitude + Mathf.Abs(yawR - rightFoot.yaw) / 90f * 0.25f;
                if (Mathf.Max(eL, eR) > Mathf.Lerp(0.09f, 0.26f, t.walk))
                {
                    if (eL >= eR) Start(leftFoot, wantL, yawL, t.walk); else Start(rightFoot, wantR, yawR, t.walk);
                }
            }
            Advance(leftFoot, dt); Advance(rightFoot, dt);
        }

        static void Start(Foot foot, Vector2 want, float wantYaw, float pacing)
        {
            Vector2 go = want - foot.at;
            float far = go.magnitude;
            // a stride is no longer than a man's: the rest is the next step's
            const float Stride = 0.8f;
            float k = far > Stride ? Stride / far : 1f;
            foot.from = foot.at; foot.to = foot.at + go * k;
            foot.yawFrom = foot.yaw; foot.yawTo = Mathf.Lerp(foot.yaw, wantYaw, k);
            foot.dur = Mathf.Lerp(0.2f, 0.3f, Mathf.Clamp01(far * k / Stride)) * (far > Stride ? 0.85f : 1f);
            foot.dur = Mathf.Lerp(foot.dur, 0.45f, pacing);   // no hurry
            foot.stepT = 0f;
        }

        static void Advance(Foot foot, float dt)
        {
            if (!foot.Stepping) return;
            foot.stepT += dt / foot.dur;
            float e = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(foot.stepT));
            foot.at = Vector2.Lerp(foot.from, foot.to, e); foot.yaw = Mathf.Lerp(foot.yawFrom, foot.yawTo, e);
            if (foot.stepT >= 1f) foot.stepT = -1f;
        }

        /// <summary>Degrees this heel is up now: as the pose wants, and off the toes in a step.</summary>
        static float HeelOf(Foot foot) => foot.heel + (foot.Stepping ? 20f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(foot.stepT)) : 0f);

        static Vector3 Toes(CrewPlace st, Foot foot) { float y = foot.yaw * Mathf.Deg2Rad; return st.Dir(new Vector3(Mathf.Sin(y), 0f, Mathf.Cos(y))); }

        Vector3 Ankle(CrewPlace st, CrewRig.Leg leg, Foot foot, Vector3 U)
        {
            float up = foot.Stepping ? 0.07f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(foot.stepT)) : 0f;
            return st.W(new Vector3(foot.at.x, rig.ankleHeight + up, foot.at.y)) + CrewRig.HeelShift(leg, HeelOf(foot), Toes(st, foot), U);
        }

        /// <summary>Metres the hips must come down for this leg to reach its ankle.</summary>
        float Need(CrewRig.Leg leg, Vector3 ankle, Vector3 shift, Vector3 U)
        {
            Vector3 hip = leg.upper.position + shift, to = ankle - hip;
            float downNow = -Vector3.Dot(to, U);
            float flat = (to + U * downNow).magnitude, reach = leg.Length * 0.992f;
            float can = Mathf.Sqrt(Mathf.Max(0.01f, reach * reach - flat * flat));
            return Mathf.Max(0f, downNow - can);
        }

        /// <summary>The knee goes where the toes point, no farther out (#240).</summary>
        void Leg(CrewPlace st, CrewRig.Leg leg, Foot foot, Vector3 ankle, Vector3 U) =>
            rig.Plant(leg, ankle, Toes(st, foot), Quaternion.AngleAxis(foot.yaw - yaw, U), HeelOf(foot));

        // ------------------------------------------------------------ an arm

        Vector3 Arm(CrewPlace st, CrewRig.Arm a, in CrewHand h, HandState hs, float dt, Vector3 F, Vector3 lat, Vector3 U)
        {
            Vector3 S = a.upper.position;
            Vector3 wrist = S - U * (a.Length * 0.96f) + lat * (a.side * 0.07f) + F * 0.05f;
            Vector3 d = F, n = -U; float wantGrip = 0f;
            if (h.mode == CrewHold.Point) wrist = st.W(h.p);
            else if (h.mode == CrewHold.Grip)
            {
                Vector3 G = st.W(h.p), ax = st.Dir(h.axis).normalized;
                d = (G - S).normalized * 0.5f + F * 0.5f; d = d - ax * Vector3.Dot(d, ax);
                d = d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.Cross(ax, U).normalized;
                n = Vector3.Cross(ax, d).normalized;
                if (Vector3.Dot(n, st.Dir(h.palm)) < 0f) n = -n;
                wrist = G - d * 0.085f - n * 0.035f; wantGrip = 1f;
            }
            if (h.turned)
            {
                Vector3 inward = -lat * a.side;
                d = (inward * h.fingers.x + U * h.fingers.y + F * h.fingers.z).normalized; n = (inward * h.faces.x + U * h.faces.y + F * h.faces.z).normalized; wantGrip = 1f;
            }
            else if (h.mode == CrewHold.Knee)
            {
                wrist = (a.side > 0f ? rig.leftLeg : rig.rightLeg).mid + U * 0.09f - F * 0.06f;
                d = (F - U * 0.5f).normalized; n = -(U + F * 0.5f).normalized; wantGrip = 1f;
            }
            Vector3 local = st.Loc(wrist);
            if (!hs.init || dt <= 1e-5f) { hs.cur = local; hs.init = true; }
            else hs.cur = Vector3.SmoothDamp(hs.cur, local, ref hs.vel, h.snap, Mathf.Infinity, dt);
            hs.grip = Mathf.MoveTowards(hs.grip, wantGrip, dt / 0.2f);
            hs.curl = Mathf.MoveTowards(hs.curl, h.curl, dt / 0.15f);
            Vector3 pole = lat * (a.side * 0.9f) + F * (h.ahead ? 0.5f : -0.25f) - U;
            Vector3 miss = rig.Reach(a, st.W(hs.cur), pole);
            if (hs.grip > 0f) rig.Turn(a, d, n, hs.grip);
            rig.Grip(a, hs.curl);
            if (h.mode == CrewHold.Hang || h.mode == CrewHold.Knee || h.own) return Vector3.zero;
            if (h.mode == CrewHold.Grip) gap = Mathf.Max(gap, miss.magnitude);
            return miss;
        }
    }
}
