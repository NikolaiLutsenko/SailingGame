using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Yards knocked out of place (MECHANICS.md -> M2.11): at some damage of a mast one of its yards hangs by one end (its
    /// lift shot away) or stands turned (its brace). Its sail goes with it; the sail above, sheeted to its yardarms, has
    /// its lower corners pulled along. Looks only (the yard is hit where it is seen). Mended, they come back.
    /// </summary>
    public partial class ShipSails
    {
        public enum YardHurt { None, TiltLeft, TiltRight, TurnLeft, TurnRight }

        class YardState
        {
            public int sail = -1;                   // the square sail bent to it
            public int group;                       // the yards of one mast
            public Quaternion rotation;
            public float tilt, turn;                // now, degrees
            public Vector2 luck;                    // how far (0..1), tilt / turn
        }

        class MastLuck { public float z, at = -1f; public int yard = -1; public YardHurt how; }

        const float LowClew = 2.5f;     // m
        const float MaxTurn = 75f;      // degrees: farther it would be along the ship, deep in the shrouds

        // Two, as the lowest is often furled in battle and the one above it comes down with a mast broken half way up
        const float LastSailsTill = 0.95f;      // of her mast's damage
        bool[] lastSails;

        YardState[] yardState;
        ShipYardRopes yardRopes;
        int[] yardOfSail;                       // per sail: the yard it is bent to (-1: none)
        readonly List<MastLuck> mastLuck = new List<MastLuck>();
        // Square sails sheeted to a yard below: which, and where its yardarms hold the clews (that yard's space)
        Transform[] below;
        Vector3[] holdLeft, holdRight, shiftLeft, shiftRight;
        float[] tornLeft, tornRight;            // per sail, a clew torn off by its yard or the one below parting from it, 0..1

        void FindYards()
        {
            yardRopes = GetComponent<ShipYardRopes>();
            yardState = new YardState[yards.Length];
            for (int k = 0; k < yards.Length; k++)
            {
                var st = yardState[k] = new YardState { luck = new Vector2((float)Luck.NextDouble(), (float)Luck.NextDouble()) };
                if (yards[k] == null) continue;
                for (int i = 0; i < sails.Length; i++) if (sails[i].kind == SailKind.Square && sails[i].frame == yards[k]) st.sail = i;
                float z = transform.InverseTransformPoint(yards[k].position).z;
                st.group = mastLuck.FindIndex(m => Mathf.Abs(m.z - z) < 2.5f);
                if (st.group < 0) { st.group = mastLuck.Count; mastLuck.Add(new MastLuck { z = z }); }
            }
            int n = sails.Length;
            yardOfSail = new int[n];
            for (int i = 0; i < n; i++) yardOfSail[i] = -1;
            for (int k = 0; k < yards.Length; k++) if (yardState[k].sail >= 0) yardOfSail[yardState[k].sail] = k;
            lastSails = new bool[n];
            float HeightOf(int k) => transform.InverseTransformPoint(yards[k].position).y;
            for (int k = 0; k < yards.Length; k++)
            {
                if (yards[k] == null || yardState[k].sail < 0) continue;
                int lower = 0;
                for (int j = 0; j < yards.Length; j++)
                    if (j != k && yards[j] != null && yardState[j].sail >= 0 && yardState[j].group == yardState[k].group && HeightOf(j) < HeightOf(k)) lower++;
                lastSails[yardState[k].sail] = lower < 2;
            }
            below = new Transform[n];
            holdLeft = new Vector3[n]; holdRight = new Vector3[n]; shiftLeft = new Vector3[n]; shiftRight = new Vector3[n];
            tornLeft = new float[n]; tornRight = new float[n];
            for (int i = 0; i < n; i++)
            {
                var s = sails[i];
                if (s.kind != SailKind.Square || s.frame == null || s.footBelly > 0.5f) continue;
                Vector3 foot = s.frame.TransformPoint(s.p1);
                float best = 4f;
                foreach (var y in yards)
                {
                    if (y == null || y == s.frame) continue;
                    float d = Vector3.Distance(y.position, foot);
                    if (d < best) { best = d; below[i] = y; }
                }
                if (below[i] == null) continue;
                // (as built: both yards square)
                holdLeft[i] = below[i].InverseTransformPoint(s.frame.TransformPoint(s.p1 - new Vector3(s.w1, 0f, 0f)));
                holdRight[i] = below[i].InverseTransformPoint(s.frame.TransformPoint(s.p1 + new Vector3(s.w1, 0f, 0f)));
            }
        }

        YardHurt[] furledYard;      // per yard: skewed while its sail was furled (#93: what would tear the canvas)

        /// <summary>What is wrong with yard k now: the mast's one yard, or one whose sail took its hurt furled.</summary>
        YardHurt HurtOfYard(int k)
        {
            var h = HurtOfMastYard(k);
            return h != YardHurt.None || furledYard == null || SailingGame.Core.Looks.Off ? h : furledYard[k];
        }

        /// <summary>The yard of sail i skewed (its canvas furled, a tear came to it) or set right (mended below it).</summary>
        void SkewFurled(int i, bool on)
        {
            if (yardOfSail == null || yardOfSail[i] < 0) return;
            furledYard ??= new YardHurt[yards.Length];
            int k = yardOfSail[i];
            if (!on) { furledYard[k] = YardHurt.None; return; }
            if (furledYard[k] != YardHurt.None) return;
            var v = struck[i];
            bool left = Luck.NextDouble() * (v.x + v.y + 0.1f) < v.x + 0.05f, tilt = Luck.NextDouble() < 0.5;
            furledYard[k] = tilt ? left ? YardHurt.TiltLeft : YardHurt.TiltRight : left ? YardHurt.TurnLeft : YardHurt.TurnRight;
        }

        YardHurt HurtOfMastYard(int k)
        {
            var st = yardState[k];
            if (SailingGame.Core.Looks.Off) return YardHurt.None;
            if (st.sail < 0 || wear == null) return YardHurt.None;
            float w = wear[st.sail];
            var m = mastLuck[st.group];
            if (w < 0.05f) { m.at = -1f; m.yard = -1; return YardHurt.None; }
            // At a damage drawn anew each time she is hurt after a repair
            if (m.at < 0f) m.at = 0.3f + 0.3f * (float)Luck.NextDouble();
            if (w < m.at) { m.yard = -1; return YardHurt.None; }
            if (m.yard < 0) DrawYard(m, st.group);
            return k == m.yard ? m.how : YardHurt.None;
        }

        /// <summary>The yards braced round, each with what is wrong with it.</summary>
        void TurnYards(float dt)
        {
            for (int k = 0; k < yards.Length; k++)
            {
                var y = yards[k];
                if (y == null || frozenYards.Contains(y)) continue;
                var st = yardState[k];
                var h = HurtOfYard(k);
                // (a lower yard hangs less: the deck is close under its sail; 2026-12-11, the user: all ×3)
                bool course = st.sail >= 0 && sails[st.sail].footBelly > 0.5f;
                float tilt = course ? Mathf.Lerp(9f, 21f, st.luck.x) : Mathf.Lerp(18f, 48f, st.luck.x);
                float turn = Mathf.Lerp(30f, 75f, st.luck.y);
                float toTilt = h == YardHurt.TiltLeft ? tilt : h == YardHurt.TiltRight ? -tilt : 0f;
                float toTurn = h == YardHurt.TurnLeft ? -turn : h == YardHurt.TurnRight ? turn : 0f;
                if (Mathf.Abs(brace + toTurn) > MaxTurn) toTurn = -toTurn;      // the other way, where there is room
                st.tilt = Mathf.MoveTowards(st.tilt, toTilt, dt * 30f);
                st.turn = Mathf.MoveTowards(st.turn, toTurn, dt * 30f);
                Quaternion rotation = st.tilt == 0f && st.turn == 0f ? Quaternion.AngleAxis(brace, Vector3.up)
                                : Quaternion.AngleAxis(Mathf.Clamp(brace + st.turn, -MaxTurn, MaxTurn), Vector3.up) * Quaternion.AngleAxis(st.tilt, Vector3.forward);
                if (st.rotation.Equals(rotation)) continue;
                st.rotation = y.localRotation = rotation;
                sailFramePoses.Remove(y);
                if (yardRopes != null) yardRopes.YardTurned(y);
            }
            if (yardRopes != null) yardRopes.ApplyPending();
        }

        // Measure both ends in world space: hull heave, roll and changes to the yard itself all reach the cloth.
        const float YardSampleInterval = 0.028f;
        const float YardPulseInterval = 0.35f;
        const float YardPulseLifetime = 0.70f;
        float yardSampleTime = float.NegativeInfinity;
        YardMotion[] yardMotion;

        struct YardMotion
        {
            public Vector3 left, right, leftSpeed, rightSpeed;
            public bool ready, armed;
            public Vector2 latest, previous;   // start time, signed height in metres
        }

        void SampleYardMotion(float time)
        {
            float dt = time - yardSampleTime;
            if (dt < YardSampleInterval) return;
            yardSampleTime = time;
            yardMotion ??= new YardMotion[sails.Length];
            float follow = 1f - Mathf.Exp(-dt / 0.11f);
            for (int i = 0; i < sails.Length; i++)
            {
                var s = sails[i];
                if (s.kind != SailKind.Square || s.frame == null || frozen[i]) continue;
                ref var motion = ref yardMotion[i];
                Vector3 span = new Vector3(s.w0, 0f, 0f);
                Vector3 left = s.frame.TransformPoint(s.p0 - span);
                Vector3 right = s.frame.TransformPoint(s.p0 + span);
                Vector3 dl = left - motion.left, dr = right - motion.right;
                motion.left = left;
                motion.right = right;
                if (dt > 0.15f || dl.sqrMagnitude > 9f || dr.sqrMagnitude > 9f)
                {
                    motion.ready = false;
                    motion.latest = motion.previous = Vector2.zero;
                    continue;
                }
                Vector3 vl = dl / dt, vr = dr / dt;
                if (!motion.ready)
                {
                    motion.leftSpeed = vl;
                    motion.rightSpeed = vr;
                    motion.ready = motion.armed = true;
                    continue;
                }
                Vector3 fastLeft = vl - motion.leftSpeed, fastRight = vr - motion.rightSpeed;
                motion.leftSpeed += fastLeft * follow;
                motion.rightSpeed += fastRight * follow;
                Vector3 fast = fastLeft.sqrMagnitude >= fastRight.sqrMagnitude ? fastLeft : fastRight;
                float speed = fast.magnitude;
                if (speed < 0.16f) motion.armed = true;
                if (!motion.armed || speed < 0.26f || Shown(i) < 0.80f) continue;
                motion.armed = false;
                if (motion.latest.y != 0f && time - motion.latest.x < YardPulseInterval) continue;

                // Normal movement leaves the cloth behind the yard. An in-plane jolt buckles it toward its belly.
                float normal = Vector3.Dot(fast, s.frame.forward) * hull.bowSign;
                float direction = Mathf.Abs(normal) >= 0.2f * speed ? -Mathf.Sign(normal) : 1f;
                float height = Mathf.Lerp(0.20f, 0.60f, Mathf.InverseLerp(0.26f, 1.35f, speed));
                motion.previous = motion.latest;
                motion.latest = new Vector2(time, direction * height);
            }
        }

        void SetYardPulses(int index, ref SailFrame f)
        {
            if (Still || SailingGame.Core.Looks.Off || yardMotion == null) return;
            ref var motion = ref yardMotion[index];
            float age = f.time - motion.latest.x;
            if (motion.latest.y == 0f || age >= YardPulseLifetime) return;

            // A backed or torn sail already has a distinct shape. Feed the impulse only through held canvas.
            float loose = Mathf.Max(Mathf.Max(f.freeA, f.freeB), Mathf.Max(f.headA, f.headB));
            float held = 1f - Mathf.SmoothStep(0f, 1f, Mathf.Max(loose, Mathf.Max(f.rags, limp[index])) * 2f);
            float set = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.80f, 1f, f.deployed));
            float scale = held * set * (1f - 0.75f * aback);
            f.yardPulse = new Unity.Mathematics.float2(age, scale * motion.latest.y);
            float previousAge = f.time - motion.previous.x;
            if (previousAge < YardPulseLifetime)
                f.yardPulsePrevious = new Unity.Mathematics.float2(previousAge, scale * motion.previous.y);
        }

        /// <summary>
        /// Sail i on a yard knocked round or askew: the wind on its canvas as it stands, to the wind it would have on its yard
        /// braced as the others (1 = the same; less = edge on, it spills; below 0 = from the other side, it is pressed back).
        /// </summary>
        float SkewedWind(int i)
        {
            if (yardOfSail == null || SailingGame.Core.Looks.Off || yardOfSail[i] < 0) return 1f;
            int k = yardOfSail[i];
            var st = yardState[k];
            if (st.tilt == 0f && st.turn == 0f || yards[k].parent == null) return 1f;
            Vector3 wind = windWorld.normalized;
            float now = Vector3.Dot(wind, yards[k].forward);
            float home = Vector3.Dot(wind, yards[k].parent.rotation * (Quaternion.AngleAxis(brace, Vector3.up) * Vector3.forward));
            if (Mathf.Abs(home) < 0.2f) home = home < 0f ? -0.2f : 0.2f;
            return Mathf.Clamp(now / home, -0.6f, 1.2f);
        }

        bool OutOfPlace(Transform yard)
        {
            for (int k = 0; k < yards.Length; k++)
                if (yards[k] == yard) return yardState[k].tilt != 0f || yardState[k].turn != 0f;
            return false;
        }

        /// <summary>How far the yard below holds the clews of sail i from where they would be (its own yard's space).</summary>
        void ShiftClews(int i, ref SailFrame f)
        {
            shiftLeft[i] = shiftRight[i] = Vector3.zero;
            tornLeft[i] = tornRight[i] = 0f;
            if (SailingGame.Core.Looks.Off) return;
            var s = sails[i];
            float height = Mathf.Max(s.p0.y - s.p1.y, 0.1f);
            if (below[i] == null && s.frame != null)
            {
                // A course: the clew of the end that hangs is held up, no lower than LowClew under its place
                float drop = s.w1 * Vector3.Dot(s.frame.right, transform.up);       // (right end up, left down: > 0)
                Vector3 up = s.frame.InverseTransformDirection(transform.up) * Mathf.Max(Mathf.Abs(drop) - LowClew, 0f);
                // The end that goes up takes its clew off the rope
                if (drop > 0f) Tear(i, 1f, 1f + 0.5f * drop / height);
                else Tear(i, 1f - 0.5f * drop / height, 1f);
                f.freeA = Mathf.Max(f.freeA, tornLeft[i]);
                f.freeB = Mathf.Max(f.freeB, tornRight[i]);
                if (drop > 0f) f.shiftA = up * (1f - f.freeA);
                else f.shiftB = up * (1f - f.freeB);
                return;
            }
            if (below[i] == null || frozenYards.Contains(below[i]) || !OutOfPlace(below[i]) && !OutOfPlace(s.frame)) return;
            Vector3 left = s.frame.InverseTransformPoint(below[i].TransformPoint(holdLeft[i])) - (s.p1 - new Vector3(s.w1, 0f, 0f));
            Vector3 right = s.frame.InverseTransformPoint(below[i].TransformPoint(holdRight[i])) - (s.p1 + new Vector3(s.w1, 0f, 0f));
            shiftLeft[i] = left;
            shiftRight[i] = right;
            // Cloth does not stretch: pulled too far, a clew tears off the yard; come nearer, it bags
            Vector3 edgeL = s.p1 - s.p0 + new Vector3(s.w0 - s.w1, 0f, 0f), edgeR = s.p1 - s.p0 + new Vector3(s.w1 - s.w0, 0f, 0f);
            float lengthL = (edgeL + left).magnitude / edgeL.magnitude, lengthR = (edgeR + right).magnitude / edgeR.magnitude;
            Tear(i, lengthL, lengthR);
            f.freeA = Mathf.Max(f.freeA, tornLeft[i]);
            f.freeB = Mathf.Max(f.freeB, tornRight[i]);
            f.bagA = 0.45f * Mathf.Max(1f - lengthL, 0f) * height;
            f.bagB = 0.45f * Mathf.Max(1f - lengthR, 0f) * height;
            f.shiftA = left * (1f - f.freeA);
            f.shiftB = right * (1f - f.freeB);
        }

        /// <summary>
        /// Which clews tear off, the side edges of the sail pulled to these lengths (1 = its own). Where the yards come
        /// together the clew holds and the cloth bags; where they part it tears: one side only (the one pulled more), unless
        /// both are pulled very far.
        /// </summary>
        void Tear(int i, float left, float right)
        {
            if (i % 2 == 0) left += 0.02f; else right += 0.02f;     // (alike: one of them)
            float Torn(float length) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.08f, 1.2f, length));
            float Both(float length) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.6f, 1.75f, length));
            tornLeft[i] = left >= right ? Torn(left) : Both(left);
            tornRight[i] = right > left ? Torn(right) : Both(right);
        }

        /// <summary>Where the yard below has moved to, for the sheet of sail i led to it (its own yard's space).</summary>
        public Vector3 ClewShift(int i, int side) => shiftLeft == null ? Vector3.zero : side < 0 ? shiftLeft[i] : shiftRight[i];
    }
}
