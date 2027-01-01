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
        public bool ear;                    // over his own ear, wherever his head is now
        public static CrewHand Ear => new CrewHand { mode = CrewHold.Point, ear = true, own = true, curl = 0.15f, snap = 0.06f }.Turned(new Vector3(0.1f, 1f, -0.25f), Vector3.right);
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
        public bool near;                   // it is only a few steps: he makes them as he stands, and does not turn his back to walk there
        public bool calm;                   // nothing hurries him: he turns round step by step
        public CrewHand gunHand, farHand;      // the hand on the gun's side as he faces out, and the other
        public Vector3 look;                // what he looks at, the station's space
        public string work; public float workAt;    // the actor's move his body makes at this work (CrewMoves), and how far through it he is, 0..1: the tool leads it
        public float deep;                      // 0..1: how much of `drop` and `lean` he goes down on top of the actor's move (to the deck no actor bends)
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
            public Vector2 off, shown; public float offYaw; public bool flies;      // how far it is from the actor's own foot, where that was a moment ago, is it in the air
            public bool Stepping => stepT >= 0f;
        }

        class HandState { public Vector3 cur, vel; public float grip, curl = 0.35f, free; public bool init; }   // free: 0..1, the arm is the actor's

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

        // ---- an actor's man (MECHANICS.md M3.20): while nothing hurries him he stands, looks about and walks as a live man did;
        // what the code asks of his hands, his back and his eyes goes on top, his feet stay where they were set
        const float Eager = 0.5f;               // m off his place at which he walks there
        const float NearSteps = 1.7f;           // m he goes without turning round, if told so
        const float TurnFast = 150f;            // degrees a second he turns round
        CrewActor actor;
        float act;                              // 0..1: how far he is the actor's now
        Vector2 root; float speed; bool walks;  // where he stands, m a second he walks
        float nextBreak, tempo = 1f;
        /// <summary>A move of CrewMoves he is to do now instead of just standing; null: his own choice.</summary>
        public string doing;
        /// <summary>Degrees his arms hang further off: a stout man, a wide coat.</summary>
        public float armsOut;
        static readonly string[] Breaks = { "break1", "break2", "break3", "break4", "break5", "bandage", "break1_m", "break2_m", "break3_m", "break4_m", "break5_m", "bandage_m" }, Stances = { "idle", "idle_m", "idle2", "idle2_m" };
        public bool Lively => rig.Acts;
        /// <summary>He is on his way, not yet where he is wanted.</summary>
        public bool Walking => walks;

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

        /// <summary>Long unseen: the next pose puts him where he is wanted at once.</summary>
        public void Renew() { placed = false; walks = false; speed = 0f; leftHand.init = rightHand.init = false; leftFoot.stepT = rightFoot.stepT = -1f; pull = Vector3.zero; }

        public readonly CrewShadow shadow = new CrewShadow();

        public void Pose(CrewPlace st, float dt, ref CrewTarget t)
        {
            now += dt; gap = 0f;
            if (!placed) { yaw = t.yaw; drop = t.drop; lean = t.lean; }
            else yaw = t.yaw + Mathf.DeltaAngle(t.yaw, yaw);        // the short way round: a walk may have taken him past the half circle
            // right round in one go the legs would tangle: the feet turn a part of it at a step, the body with them
            float face = t.yaw;
            if (t.calm && placed) { float feet = (leftFoot.yaw + rightFoot.yaw) * 0.5f; face = feet + Mathf.Clamp(t.yaw - feet, -TurnStep, TurnStep); }
            bool acted = Acting(dt, t, out float heading);
            if (acted)
            {
                float to = Mathf.DeltaAngle(yaw, walks ? heading : t.yaw) + yaw;
                float eased = Damp(yaw, to, ref yawVel, 0.3f, dt), most = TurnFast * dt;
                face = yaw = placed ? yaw + Mathf.Clamp(eased - yaw, -most, most) : to;
            }
            else yaw = Damp(yaw, face, ref yawVel, 0.26f, dt);
            if (toil > 0f) { float off = act * toil * (1f - t.deep); t.drop *= 1f - off; t.lean *= 1f - off; }   // the actor bends himself
            drop = Damp(drop, t.drop, ref dropVel, 0.2f, dt);
            lean = Damp(lean, t.lean, ref leanVel, 0.2f, dt);
            twist = Damp(twist, t.twist, ref twistVel, 0.22f, dt);
            if (!acted) { Feet(dt, t, face); placed = true; }

            float y = yaw * Mathf.Deg2Rad;
            Vector3 U = st.up, F = st.Dir(new Vector3(Mathf.Sin(y), 0f, Mathf.Cos(y))), R = st.Dir(new Vector3(Mathf.Cos(y), 0f, -Mathf.Sin(y)));
            Vector2 mid = (leftFoot.at + rightFoot.at) * 0.5f;
            if (acted) mid = placed ? Vector2.Lerp(mid, root, act) : root;
            Vector3 stand = st.W(new Vector3(mid.x, 0f, mid.y));
            rig.Begin(stand, F, U);
            FootPose footL = default, footR = default;
            if (acted)
            {
                rig.Act(actor, act);
                footL = Shown(st, rig.leftLeg, U); footR = Shown(st, rig.rightLeg, U);
                ActFeet(dt, t, footL, footR);
                placed = true;
            }
            float own = 1f - act;                   // what the code makes up for want of an actor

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
            Vector3 shift = -F * (0.10f * Mathf.Sin(ln)) + R * (0.035f * weight * own) + st.Dir(new Vector3(pull.x, 0f, pull.z));
            Vector3 aL = Ankle(st, rig.leftLeg, leftFoot, U), aR = Ankle(st, rig.rightLeg, rightFoot, U);
            if (acted) { aL = Vector3.Lerp(aL, ActAnkle(st, rig.leftLeg, leftFoot, footL, U), act); aR = Vector3.Lerp(aR, ActAnkle(st, rig.rightLeg, rightFoot, footR, U), act); }
            float d = Mathf.Max(Mathf.Min(drop - pull.y, rig.hipHeight - (t.heel > 0f ? 0.32f : 0.15f)), 0f);   // no hand pulls him through the deck
            d = Mathf.Max(d, Need(rig.leftLeg, aL, shift, U), Need(rig.rightLeg, aR, shift, U));
            rig.hips.position += shift - U * d;
            rig.hips.rotation = Quaternion.AngleAxis(lean * 0.22f, R) * Quaternion.AngleAxis(-2.5f * weight * own, F) * rig.hips.rotation;
            Vector3 lat = -R;
            Leg(st, rig.leftLeg, leftFoot, aL, footL, U);
            Leg(st, rig.rightLeg, rightFoot, aR, footR, U);
            if (acted) { Sole(rig.leftLeg, leftFoot, footL, U); Sole(rig.rightLeg, rightFoot, footR, U); }

            // the spine: forward, round, against the heel, breathing
            var upright = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(U, Vector3.up), Balance);
            if (rig.spine != null) rig.spine.rotation = Quaternion.AngleAxis(lean * 0.30f, R) * Quaternion.AngleAxis(2.5f * weight * own, F) * upright * rig.spine.rotation;
            if (rig.spine1 != null) rig.spine1.rotation = Quaternion.AngleAxis(twist * 0.5f, U) * Quaternion.AngleAxis(lean * 0.26f, R) * rig.spine1.rotation;
            if (rig.spine2 != null) rig.spine2.rotation = Quaternion.AngleAxis(twist * 0.5f, U) * Quaternion.AngleAxis(lean * 0.22f + 0.7f * own * Mathf.Sin(breath), R) * rig.spine2.rotation;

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
                float eyes = act <= 0f ? 1f : 1f - act * (toil > 0f ? 0.3f : walks || actor.Move != idle ? 0.75f : 0.35f);   // the actor looks about himself
                if (rig.neck != null) rig.neck.rotation = Quaternion.AngleAxis(lookYaw * 0.4f * eyes, U) * Quaternion.AngleAxis(lookPitch * 0.4f * eyes, R) * rig.neck.rotation;
                rig.head.rotation = Quaternion.AngleAxis(lookYaw * 0.6f * eyes, U) * Quaternion.AngleAxis(lookPitch * 0.6f * eyes, R) * rig.head.rotation;
            }

            // the arms
            var gunArm = side > 0f ? rig.left : rig.right; var farArm = side > 0f ? rig.right : rig.left;
            var gunState = side > 0f ? leftHand : rightHand; var farState = side > 0f ? rightHand : leftHand;
            t.gunHand.p = OwnPlace(t, t.gunHand, mid); t.farHand.p = OwnPlace(t, t.farHand, mid);
            Vector3 miss = Arm(st, gunArm, t.gunHand, gunState, dt, F, lat, U) + Arm(st, farArm, t.farHand, farState, dt, F, lat, U);
            rig.Write();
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

        // ------------------------------------------------------------ the actor's share

        CrewMove idle;                          // his own way of standing: one of Stances
        public string Figures => $"act {act:F2} toil {toil:F2} drop {drop:F2} lean {lean:F0} yaw {yaw:F0}";
        /// <summary>Where he stands (the station's space).</summary>
        public Vector2 Root => act > 0f ? root : (leftFoot.at + rightFoot.at) * 0.5f;
        bool steps;                             // on his way by such steps
        float toil;                             // 0..1: his body is at work by the actor's move

        /// <summary>Is any of this pose the actor's? Chooses his move, walks him to his place.</summary>
        bool Acting(float dt, in CrewTarget t, out float heading)
        {
            heading = t.yaw;
            if (!rig.Acts) return false;
            idle ??= CrewMoves.Get(Stances[rng.Next(Stances.Length)]) ?? CrewMoves.Get("idle");
            if (actor == null) { actor = new CrewActor(); tempo = Rand(0.9f, 1.1f); actor.Play(idle, Rand(0f, idle.Seconds)); nextBreak = now + Rand(2f, 12f); }
            // down on his haunches, bent double or in the fight the code knows better where his hips are
            var work = t.work != null ? CrewMoves.Get(t.work) : null;
            float want = work != null || (t.calm && t.drop < 0.16f && t.lean < 30f) ? 1f : 0f;
            if (!placed) { act = want; root = t.spot; speed = 0f; walks = false; }
            else act = Mathf.MoveTowards(act, want, dt / 0.5f);
            toil = placed ? Mathf.MoveTowards(toil, work != null ? 1f : 0f, dt / 0.4f) : work != null ? 1f : 0f;
            if (act <= 0f) { root = (leftFoot.at + rightFoot.at) * 0.5f; speed = 0f; walks = false; return false; }

            Vector2 go = t.spot - root; float far = go.magnitude;
            var walk = CrewMoves.Get("walk");
            if (!walks && far > (t.near ? NearSteps : Eager) && want > 0f && walk != null && work == null) walks = true;
            else if (walks && (far < 0.06f || want <= 0f || work != null)) { walks = false; speed = 0f; }
            if (walks)
            {
                heading = Mathf.Atan2(go.x, go.y) * Mathf.Rad2Deg;
                float off = Mathf.Abs(Mathf.DeltaAngle(yaw, heading)), pace = rig.PaceOf(walk) * tempo * 0.92f;
                float may = Mathf.Min(pace, Mathf.Sqrt(2f * 1.1f * far) + 0.08f) * Mathf.Clamp01(1f - (off - 15f) / 50f);   // first he turns, then he goes
                speed = Mathf.MoveTowards(speed, may, dt * 2.2f);
                root += Vector2.ClampMagnitude(go, speed * dt);
                if (speed > 0.15f) actor.Play(walk); else if (off > 40f) actor.Play(idle);
                actor.Tick(actor.Move == walk ? dt * speed / Mathf.Max(rig.PaceOf(walk), 0.1f) : dt * tempo, dt);
                nextBreak = now + Rand(3f, 9f);
                return true;
            }
            // at work he steps after his tool at once, no stroll to it
            root = work != null ? root + Vector2.ClampMagnitude(go * (1f - Mathf.Exp(-9f * dt)), 2.4f * dt) : root + Vector2.ClampMagnitude(go * (1f - Mathf.Exp(-(t.near ? 4f : 2f) * dt)), (t.near ? 1.0f : 9f) * dt);
            if (work != null) { actor.Play(work); actor.Lead(t.workAt, dt); nextBreak = now + Rand(3f, 9f); return true; }
            steps = t.near && far > 0.15f;
            bool free = t.gunHand.mode == CrewHold.Hang && t.farHand.mode == CrewHold.Hang;
            var asked = doing != null ? CrewMoves.Get(doing) : null;
            if (asked != null) actor.Play(asked);
            else if (actor.Move != idle && (actor.Move == walk || actor.Ended || !free)) { actor.Play(idle, Rand(0f, idle.Seconds)); nextBreak = now + Rand(3f, 11f); }
            else if (actor.Move == idle && free && now > nextBreak) actor.Play(CrewMoves.Get(Breaks[rng.Next(Breaks.Length)]));
            if (asked != null && actor.Ended) actor.Play(idle);
            actor.Tick(dt * tempo, dt);
            return true;
        }

        /// <summary>A foot as the actor has it now: the ball and the ankle over the deck (the station's space, m), the way it points, its turn.</summary>
        struct FootPose { public Vector2 at; public float yaw, knee, ballUp; public Vector3 fromBall; public Quaternion foot, toe; }

        static float YawOf(CrewPlace st, Vector3 dir) => Mathf.Atan2(Vector3.Dot(dir, st.right), Vector3.Dot(dir, st.outw)) * Mathf.Rad2Deg;

        FootPose Shown(CrewPlace st, CrewRig.Leg leg, Vector3 U)
        {
            Vector3 ankle = leg.foot.position, ball = leg.toe.position, a = st.Loc(ankle), b = st.Loc(ball);
            var p = new FootPose { foot = leg.foot.rotation, toe = leg.toe.rotation, fromBall = a - b };
            rig.Ahead(leg, U, out Vector3 thigh, out Vector3 sole);
            p.knee = YawOf(st, thigh); p.yaw = YawOf(st, sole);
            p.at = new Vector2(b.x, b.z) - new Vector2(Mathf.Sin(p.yaw * Mathf.Deg2Rad), Mathf.Cos(p.yaw * Mathf.Deg2Rad)) * leg.ball;             // where the ankle would be with the foot flat
            p.ballUp = b.y - (rig.ankleHeight - leg.ballDrop);
            return p;
        }

        /// <summary>The feet go where the actor's go; what he has on the deck stays where it was set until it is too far off, and then
        /// takes a step of its own.</summary>
        void ActFeet(float dt, in CrewTarget t, in FootPose l, in FootPose r)
        {
            leftFoot.heel = Mathf.MoveTowards(leftFoot.heel, 0f, dt * 120f); rightFoot.heel = Mathf.MoveTowards(rightFoot.heel, 0f, dt * 120f);
            if (!placed) { leftFoot.at = l.at; leftFoot.yaw = l.yaw; rightFoot.at = r.at; rightFoot.yaw = r.yaw; leftFoot.stepT = rightFoot.stepT = -1f; leftFoot.shown = l.at; rightFoot.shown = r.at; return; }
            ActFoot(leftFoot, rightFoot, l, dt); ActFoot(rightFoot, leftFoot, r, dt);
        }

        void ActFoot(Foot foot, Foot other, in FootPose want, float dt)
        {
            // In the air or on the deck is told by how fast the actor's foot goes, not only by its height: in the middle of a step the
            // ball passes a finger's breadth over the deck, and told by height alone the foot was caught there and then ran after him
            const float Air = 0.02f, High = 0.05f;      // m the ball is up
            float turn = Mathf.DeltaAngle(foot.yaw, want.yaw), fast = (want.at - foot.shown).magnitude / Mathf.Max(dt, 1e-4f);
            foot.shown = want.at;
            foot.flies = want.ballUp > High || (foot.flies ? fast > 0.3f : fast > (want.ballUp > Air ? 0.25f : 0.6f) && want.ballUp > Air * 0.25f);
            if (foot.flies && !foot.Stepping)
            {
                // in the actor's own step: what it is off is lost on the way, and it lags by nothing else
                float k = Mathf.Exp(-9f * dt);
                foot.off = Vector2.ClampMagnitude(foot.off * k, 0.25f); foot.offYaw *= k;
                foot.at = want.at + foot.off; foot.yaw = want.yaw + foot.offYaw;
                return;
            }
            if (foot.Stepping)
            {
                foot.stepT += dt / foot.dur;
                float e = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(foot.stepT));
                foot.at = Vector2.Lerp(foot.from, want.at, e); foot.yaw = foot.yawFrom + Mathf.DeltaAngle(foot.yawFrom, want.yaw) * e;
                if (foot.stepT >= 1f) foot.stepT = -1f;
                foot.off = foot.at - want.at; foot.offYaw = Mathf.DeltaAngle(want.yaw, foot.yaw);
                return;
            }
            foot.off = foot.at - want.at; foot.offYaw = Mathf.DeltaAngle(want.yaw, foot.yaw);
            float off = foot.off.magnitude;
            bool must = off > (walks || steps ? 0.16f : 0.07f) || Mathf.Abs(turn) > (walks ? 35f : 22f);
            if (must && (!other.Stepping || off > 0.35f)) { foot.from = foot.at; foot.yawFrom = foot.yaw; foot.dur = Mathf.Lerp(0.26f, 0.36f, Mathf.Clamp01(off / 0.4f)); foot.stepT = 0f; }
        }

        /// <summary>The ankle over a foot that stands at foot.at: as high and as far before the ball as the actor's.</summary>
        Vector3 ActAnkle(CrewPlace st, CrewRig.Leg leg, Foot foot, in FootPose p, Vector3 U)
        {
            float y = foot.yaw * Mathf.Deg2Rad, up = foot.Stepping ? 0.06f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(foot.stepT)) : 0f;
            Vector3 ball = new Vector3(foot.at.x + Mathf.Sin(y) * leg.ball, rig.ankleHeight - leg.ballDrop + Mathf.Max(p.ballUp, 0f) + up, foot.at.y + Mathf.Cos(y) * leg.ball);
            return st.W(ball + Quaternion.AngleAxis(foot.yaw - p.yaw, Vector3.up) * p.fromBall);
        }

        void Sole(CrewRig.Leg leg, Foot foot, in FootPose p, Vector3 U)
        {
            var turn = Quaternion.AngleAxis(Mathf.DeltaAngle(p.yaw, foot.yaw), U);
            Quaternion toe = leg.toe.rotation;
            leg.foot.rotation = Quaternion.Slerp(leg.foot.rotation, turn * p.foot, act);
            leg.toe.rotation = Quaternion.Slerp(toe, turn * p.toe, act);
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

        /// <summary>The knee goes where the toes point, no farther out (#240); an actor's man bends it as the actor does, turned half as
        /// much as his foot stands otherwise.</summary>
        void Leg(CrewPlace st, CrewRig.Leg leg, Foot foot, Vector3 ankle, in FootPose p, Vector3 U)
        {
            float knee = foot.yaw;
            if (act > 0f) { float his = p.knee + Mathf.Clamp(Mathf.DeltaAngle(p.yaw, foot.yaw), -40f, 40f) * 0.5f; knee += Mathf.DeltaAngle(foot.yaw, his) * act; }
            knee *= Mathf.Deg2Rad;
            rig.Plant(leg, ankle, st.Dir(new Vector3(Mathf.Sin(knee), 0f, Mathf.Cos(knee))), Quaternion.AngleAxis(foot.yaw - yaw, U), HeelOf(foot));
        }

        // ------------------------------------------------------------ an arm

        Vector3 Arm(CrewPlace st, CrewRig.Arm a, in CrewHand h, HandState hs, float dt, Vector3 F, Vector3 lat, Vector3 U)
        {
            Vector3 S = a.upper.position;
            // nothing in his hands: the arm is the actor's, and goes over to the code's and back in a third of a second
            hs.free = hs.init ? Mathf.MoveTowards(hs.free, act > 0f && h.mode == CrewHold.Hang ? 1f : 0f, dt / 0.35f) : act > 0f && h.mode == CrewHold.Hang ? 1f : 0f;
            float free = Mathf.SmoothStep(0f, 1f, hs.free) * act;
            if (free > 0f && armsOut != 0f) a.upper.rotation = Quaternion.AngleAxis(-armsOut * a.side, F) * a.upper.rotation;
            Quaternion upper = a.upper.rotation, fore = a.fore.rotation, hand = a.hand.rotation;
            Vector3 elbow = a.fore.position, hangs = a.hand.position;
            if (free >= 1f)
            {
                hs.cur = st.Loc(hangs); hs.vel = Vector3.zero; hs.init = true; hs.grip = 0f;
                hs.curl = Mathf.MoveTowards(hs.curl, 0.12f, dt / 0.3f); rig.Grip(a, hs.curl);
                a.from = S; a.mid = elbow; a.end = hangs;
                return Vector3.zero;
            }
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
            if (h.ear && rig.head != null) wrist = rig.head.position + lat * (a.side * 0.115f) + U * 0.01f + F * 0.03f;
            Vector3 local = st.Loc(wrist);
            if (!hs.init || dt <= 1e-5f) { hs.cur = local; hs.init = true; }
            else hs.cur = Vector3.SmoothDamp(hs.cur, local, ref hs.vel, h.snap, Mathf.Infinity, dt);
            hs.grip = Mathf.MoveTowards(hs.grip, wantGrip, dt / 0.2f);
            hs.curl = Mathf.MoveTowards(hs.curl, h.curl, dt / 0.15f);
            Vector3 pole = lat * (a.side * 0.9f) + F * (h.ahead ? 0.5f : -0.25f) - U;
            Vector3 miss = rig.Reach(a, st.W(hs.cur), pole);
            if (hs.grip > 0f) rig.Turn(a, d, n, hs.grip);
            if (free > 0f)
            {
                a.upper.rotation = Quaternion.Slerp(a.upper.rotation, upper, free); a.fore.rotation = Quaternion.Slerp(a.fore.rotation, fore, free); a.hand.rotation = Quaternion.Slerp(a.hand.rotation, hand, free);
                a.mid = a.fore.position; a.end = a.hand.position;
            }
            rig.Grip(a, hs.curl);
            if (h.mode == CrewHold.Hang || h.mode == CrewHold.Knee || h.own) return Vector3.zero;
            if (h.mode == CrewHold.Grip) gap = Mathf.Max(gap, miss.magnitude);
            return miss;
        }
    }
}
