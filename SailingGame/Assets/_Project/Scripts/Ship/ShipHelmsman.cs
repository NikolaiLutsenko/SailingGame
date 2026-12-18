using SailingGame.Core;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The helmsman at the steering wheel (MECHANICS.md M3.15): a rigged figure that stands abaft the after wheel on the
    /// port side, facing the bow, with his hands on the wheel's handles. A hand rides its handle as the wheel turns
    /// (<see cref="ShipHelmWheel"/>) and goes to another one when the handle leaves the reach between his belt and his
    /// chin; with one handle in reach both hands hold it side by side. He shifts from foot to foot, looks about, breathes.
    /// No animation clips: the bones are posed here every frame from where the handles are.
    /// Looks only: nothing reads it, the arena (Looks.Off) never makes the figure.
    /// Added by ShipHelmWheel on every ship that has a wheel of its own. The figure is not a child of the ship (the
    /// ship's own scans of its renderers must not find it); it is put in place each frame.
    /// </summary>
    [DefaultExecutionOrder(200)]   // after ShipHelmWheel has turned the wheel
    public class ShipHelmsman : MonoBehaviour
    {
        const string FigureResource = "Crew/Quartermaster";          // Art/Crew/Resources, made by Tools/Blender/Crew/export_crew.py
        const string MaterialResource = "Crew/Quartermaster_Mat";    // made by Editor/CrewImport
        const float BindHeight = 0.9621f;       // m, hips to crown of this figure (export_crew.py prints it): sizes it whatever the importer did with units

        // The wheel as build_ship.py makes it: radius of the rim R, axle R + 0.55 m above the deck, handles from the rim to
        // 0.24 m beyond it, spindle 0.25 m beyond each wheel, 10 spokes, the first 18 degrees from the wheel's local X
        const float AxleAboveRim = 0.55f, HandleBeyondRim = 0.24f, SpindleBeyondWheel = 0.25f;
        const float SpokeFirst = 18f, SpokeStep = 36f;
        const int Spokes = 10;
        const float DefaultRadius = 0.8f, DefaultHalfSpacing = 0.42f;

        const float StandBack = 0.42f;          // m from the after wheel's plane to the middle of his body: arms half bent, cuffs clear of the chest
        const float StandOut = 0.08f;           // m outboard of the rim: the handles in reach pass in front of his chest
        // m above the deck. A handle is taken between GrabLow and GrabHigh and held from HoldLow to HoldHigh: belt to chin,
        // never in front of the eyes. Handles are 0.57 m apart, so one is always in the hold range
        const float HoldLow = 0.88f, HoldHigh = 1.52f, GrabLow = 0.93f, GrabHigh = 1.47f;
        const float HoldLate = 0.12f;           // m past the hold range a hand still hangs on while the other one is in the air
        const float SlotInner = 0.095f, SlotOuter = 0.185f;   // m beyond the rim: the starboard hand's place on a handle and the port hand's
        const float GripAlong = 0.085f, GripOff = 0.035f;     // m: the handle from the wrist along the hand, and off the palm
        const float MoveFast = 0.12f, MoveSlow = 0.38f;       // s for a hand to change handles: fast wheel, slow wheel
        const float MoveLift = 0.08f;           // m the hand comes off the wheel on its way
        const float ArmsDownTime = 0.45f;       // s to drop the arms when the wheel is shot away, and to take it again
        const float Lean = 3f, LeanLow = 8f;    // degrees each of the two lower spine bones leans to the wheel: usually, and to a low handle
        const float Balance = 0.3f;             // share of the ship's heel and pitch his body stands against
        const float KneesBent = 0.025f, KneesLow = 0.04f;     // m his hips are lowered: always, and more for a low handle
        const float WeightShift = 0.04f;        // m his hips go over one foot
        // m from the camera. The file holds the figure three times on one skeleton (export_crew.py): 14.9k, 4.5k and 2.5k
        // triangles; one of them is drawn. At 150 m a man is a dozen pixels tall
        const float FullWithin = 25f, MiddleWithin = 70f, HideBeyond = 150f;
        const float ShadowWithin = 60f;
        const float Hysteresis = 1.08f;         // a level is left this much farther than it is entered: no flicker on the border

        class Hand
        {
            public Transform upper, fore, hand, f1, f2, f3, t1, t2;
            public Quaternion palmFrameInv;     // hand rotation = LookRotation(fingers, palm normal) * this
            public Vector3 dirLocal, palmLocal;
            public float l1, l2, side, slot;    // side: +1 the port (his left) hand, -1 the starboard one; slot: its place on a handle, m beyond the rim
            public int spoke;                   // whose handle it holds
            public Vector3 local, fromLocal;    // the held point in the wheel's space; where the hand came from
            public float moveT = -1f, moveDur, height;
            public bool Moving => moveT >= 0f;
        }

        class Leg
        {
            public Transform upper, lower, foot;
            public float l1, l2, side;
        }

        Transform wheel;
        ShipHull hull;
        ShipDamage damage;
        GameObject figure;
        Transform[] bones;
        SkinnedMeshRenderer[] levels;           // most triangles first
        int level = -1;
        bool shadow = true;
        Quaternion[] bindLocal;
        Transform hips, spine, spine1, spine2, neck, head;
        Vector3 hipsBindLocal;
        readonly Hand left = new Hand { side = 1f, slot = SlotOuter }, right = new Hand { side = -1f, slot = SlotInner };
        readonly Leg leftLeg = new Leg { side = 1f }, rightLeg = new Leg { side = -1f };
        Hand lastMoved;
        Quaternion modelRotInv, wheelWas;
        Vector3 anchor;                         // the point under his hips at sole height, in the figure's space
        float radius, halfSpacing, scale, wheelScale = 1f, onWheel = 1f, low;
        float wheelSpeed;                       // degrees a second
        bool tried;

        // looking about and shifting his weight: looks only, so a generator of its own, not the battle's
        System.Random rng;
        float lookYaw, lookPitch, lookYawTo, lookPitchTo, lookYawVel, lookPitchVel, nextLook;
        float weight, weightTo, weightVel, nextShift, breath;

        // this frame's helm: middle of the after wheel, and the ship's directions
        Vector3 O, bow, up, port;
        float axle;

        void LateUpdate()
        {
            if (Looks.Off) return;
            if (figure == null)
            {
                if (tried || !Spawn()) { tried = true; enabled = false; return; }
            }
            bool show = damage == null || (!damage.Foundering && !damage.Exploded && damage.Crew > 0);
            var cam = Camera.main;
            float far = cam != null ? (cam.transform.position - wheel.position).magnitude : 0f;
            if (show && far > HideBeyond * (figure.activeSelf ? Hysteresis : 1f)) show = false;
            if (figure.activeSelf != show) figure.SetActive(show);
            if (!show) return;
            Detail(far);

            float dt = Time.deltaTime;
            Frame();
            wheelSpeed = dt > 1e-5f ? Quaternion.Angle(wheelWas, wheel.localRotation) / dt : 0f;
            wheelWas = wheel.localRotation;

            var rot = Quaternion.LookRotation(bow, up) * modelRotInv;
            Vector3 stand = O - up * axle + port * (radius + StandOut) - bow * StandBack;
            figure.transform.SetPositionAndRotation(stand - rot * (anchor * scale), rot);
            for (int i = 0; i < bones.Length; i++) bones[i].localRotation = bindLocal[i];
            hips.localPosition = hipsBindLocal;

            Body(dt);
            bool wheelGone = damage != null && damage.WheelDown;
            onWheel = Mathf.MoveTowards(onWheel, wheelGone ? 0f : 1f, dt / ArmsDownTime);
            Step(right, left, dt); Step(left, right, dt);
            // a low handle: he bends to it next frame
            float lowest = Mathf.Min(left.height, right.height);
            low = Mathf.MoveTowards(low, onWheel * Mathf.InverseLerp(1.15f, HoldLow, lowest), dt * 1.5f);
        }

        /// <summary>Draws the copy of the figure that suits the distance, with a shadow only near.</summary>
        void Detail(float far)
        {
            int want = far < FullWithin * (level == 0 ? Hysteresis : 1f) ? 0 : far < MiddleWithin * (level <= 1 ? Hysteresis : 1f) ? 1 : 2;
            want = Mathf.Min(want, levels.Length - 1);
            bool wantShadow = far < ShadowWithin * (shadow ? Hysteresis : 1f);
            if (want == level && wantShadow == shadow) return;
            level = want; shadow = wantShadow;
            for (int i = 0; i < levels.Length; i++)
            {
                levels[i].enabled = i == level;
                levels[i].shadowCastingMode = shadow ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        void Frame()
        {
            bow = transform.forward * (hull != null ? hull.bowSign : 1f); up = transform.up;
            port = -Vector3.Cross(up, bow).normalized;
            O = wheel.position - bow * halfSpacing;
            axle = radius + AxleAboveRim;
        }

        // ------------------------------------------------------------------ the body: feet, hips, spine, head

        void Body(float dt)
        {
            float now = Time.time;
            // from foot to foot: every 6-14 s he puts his weight on the other leg, or stands square
            if (now >= nextShift)
            {
                double r = rng.NextDouble();
                weightTo = r < 0.4 ? -1f : r < 0.8 ? 1f : 0f;
                if (Mathf.Approximately(weightTo, weight)) weightTo = -weightTo;
                nextShift = now + Mathf.Lerp(6f, 14f, (float)rng.NextDouble());
            }
            weight = Mathf.SmoothDamp(weight, weightTo, ref weightVel, 1.1f);
            // looking about: ahead most of the time, to a side with the shoulders following, up at the sails, down at the compass;
            // while the wheel is going over he looks ahead
            if (now >= nextLook)
            {
                double r = rng.NextDouble(); float sideways = rng.NextDouble() < 0.5 ? -1f : 1f;
                if (r < 0.4) { lookYawTo = 0f; lookPitchTo = 0f; }
                else if (r < 0.72) { lookYawTo = sideways * Mathf.Lerp(25f, 60f, (float)rng.NextDouble()); lookPitchTo = 0f; }
                else if (r < 0.88) { lookYawTo = sideways * 12f; lookPitchTo = -24f; }
                else { lookYawTo = 0f; lookPitchTo = 16f; }
                nextLook = now + Mathf.Lerp(2.5f, 7f, (float)rng.NextDouble());
            }
            bool busy = wheelSpeed > 40f;
            lookYaw = Mathf.SmoothDamp(lookYaw, busy ? 0f : lookYawTo, ref lookYawVel, 0.55f);
            lookPitch = Mathf.SmoothDamp(lookPitch, busy ? 0f : lookPitchTo, ref lookPitchVel, 0.55f);
            breath += dt * 1.55f;

            // feet stay where they are; the hips go over one foot, a little down and round, the legs follow
            Vector3 lAnkle = leftLeg.foot.position, rAnkle = rightLeg.foot.position;
            Quaternion lFoot = leftLeg.foot.rotation, rFoot = rightLeg.foot.rotation;
            float sink = KneesBent + KneesLow * low + 0.012f * Mathf.Abs(weight);
            hips.position += port * (WeightShift * weight) - up * sink + bow * (0.03f * low);
            hips.rotation = Quaternion.AngleAxis(3f * weight + lookYaw * 0.08f, up) * Quaternion.AngleAxis(-2.5f * weight, bow) * hips.rotation;
            Plant(leftLeg, lAnkle, lFoot); Plant(rightLeg, rAnkle, rFoot);

            // spine: against the heel, to the wheel (more to a low handle), round with the look, breathing
            var upright = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(up, Vector3.up), Balance);
            var lean = Quaternion.AngleAxis(Mathf.Lerp(Lean, LeanLow, low), Vector3.Cross(up, bow));
            var level = Quaternion.AngleAxis(2.5f * weight, bow);                 // the shoulders stay level over tilted hips
            if (spine != null) spine.rotation = Quaternion.AngleAxis(lookYaw * 0.1f, up) * lean * level * upright * spine.rotation;
            if (spine1 != null) spine1.rotation = lean * spine1.rotation;
            if (spine2 != null) spine2.rotation = Quaternion.AngleAxis(lookYaw * 0.17f, up) * Quaternion.AngleAxis(0.7f * Mathf.Sin(breath), port) * spine2.rotation;
            if (neck != null) neck.rotation = Quaternion.AngleAxis(lookYaw * 0.25f, up) * Quaternion.AngleAxis(lookPitch * 0.4f, port) * neck.rotation;
            if (head != null)
            {
                float drift = (Mathf.PerlinNoise(now * 0.13f, 0.3f + (float)(GetInstanceID() & 255)) - 0.5f) * 10f;
                head.rotation = Quaternion.AngleAxis(lookYaw * 0.4f + drift, up) * Quaternion.AngleAxis(lookPitch * 0.6f, port) * head.rotation;
            }
        }

        void Plant(Leg leg, Vector3 ankle, Quaternion foot)
        {
            Vector3 hip = leg.upper.position;
            TwoBone(hip, ankle, leg.l1, leg.l2, bow + port * (leg.side * 0.25f), out Vector3 knee, out Vector3 reach);
            leg.upper.rotation = Quaternion.FromToRotation(leg.lower.position - leg.upper.position, knee - hip) * leg.upper.rotation;
            leg.lower.rotation = Quaternion.FromToRotation(leg.foot.position - leg.lower.position, reach - leg.lower.position) * leg.lower.rotation;
            leg.foot.rotation = foot;
        }

        // ------------------------------------------------------------------ the hands on the handles

        /// <summary>A point of spoke k's handle on the after wheel, `beyond` metres past the rim, in the wheel's space.</summary>
        Vector3 HandlePoint(int k, float beyond)
        {
            float b = (SpokeFirst + SpokeStep * k) * Mathf.Deg2Rad, r = (radius + beyond) / wheelScale;
            return new Vector3(Mathf.Cos(b) * r, Mathf.Sin(b) * r, wheel.InverseTransformPoint(O).z);
        }

        float Height(Vector3 world) => axle + Vector3.Dot(world - O, up);

        void Step(Hand h, Hand other, float dt)
        {
            Vector3 held = wheel.TransformPoint(h.local);
            float height = Height(held);
            bool reachable = Vector3.Dot(held - O, port) > 0f;
            Vector3 G = held; float grip = 1f;
            if (!h.Moving)
            {
                bool past = !reachable || height > HoldHigh || height < HoldLow;
                bool late = !reachable || height > HoldHigh + HoldLate || height < HoldLow - HoldLate;
                int next = -1;
                if (late || (past && !other.Moving)) next = Choose(h, other, false);
                // both on one handle and another has come into reach: one hand goes over to it, the hands taking turns
                else if (h.spoke == other.spoke && !other.Moving && lastMoved != h) next = Choose(h, other, true);
                if (next >= 0)
                {
                    h.fromLocal = h.local; h.spoke = next; h.local = HandlePoint(next, h.slot);
                    h.moveT = 0f; lastMoved = h;
                    float metresPerSecond = wheelSpeed * Mathf.Deg2Rad * radius;
                    h.moveDur = Mathf.Clamp(0.25f / Mathf.Max(metresPerSecond, 0.3f), MoveFast, MoveSlow);
                }
            }
            if (h.Moving)
            {
                h.moveT += dt / h.moveDur;
                if (h.moveT >= 1f) { h.moveT = -1f; G = wheel.TransformPoint(h.local); }
                else
                {
                    float k = Mathf.SmoothStep(0f, 1f, h.moveT), arc = Mathf.Sin(Mathf.PI * k);
                    G = Vector3.Lerp(wheel.TransformPoint(h.fromLocal), wheel.TransformPoint(h.local), k) - bow * (MoveLift * arc);
                    grip = 1f - 0.85f * arc;
                }
            }
            h.height = Height(G);
            Pose(h, G, grip);
        }

        /// <summary>Another handle for this hand, or -1. freeOnly: only one the other hand does not hold, already well in reach.
        /// Otherwise any handle in the hold range, a free one first; the other hand's handle is shared.</summary>
        int Choose(Hand h, Hand other, bool freeOnly)
        {
            int best = -1; float bestScore = float.NegativeInfinity;
            for (int k = 0; k < Spokes; k++)
            {
                if (k == h.spoke) continue;
                Vector3 p = wheel.TransformPoint(HandlePoint(k, h.slot));
                if (Vector3.Dot(p - O, port) <= 0f) continue;
                float height = Height(p);
                bool grab = height >= GrabLow && height <= GrabHigh, free = k != other.spoke;
                if (freeOnly ? !(grab && free) : height < HoldLow || height > HoldHigh) continue;
                float score = (free ? 10f : 0f) + (grab ? 5f : 0f) - Mathf.Abs(height - (GrabLow + GrabHigh) * 0.5f) * 2f;
                if (score > bestScore) { bestScore = score; best = k; }
            }
            return best;
        }

        /// <summary>Puts the arm of this hand on the handle at G (or hangs it by his side while the wheel is shot away).</summary>
        void Pose(Hand h, Vector3 G, float grip)
        {
            Vector3 along = G - O; along = (along - bow * Vector3.Dot(along, bow)).normalized;   // the handle points out from the axle
            Vector3 S = h.upper.position;
            Vector3 d = (G - S).normalized * 0.5f + bow * 0.5f;                // the hand: forward, square to the handle
            d = (d - along * Vector3.Dot(d, along)).normalized;
            Vector3 N = Vector3.Cross(along, d).normalized;
            if (Vector3.Dot(N, up) > 0f) N = -N;                               // palm down on the handle
            Vector3 onHandle = G - d * GripAlong - N * GripOff;
            Vector3 hanging = S - up * ((h.l1 + h.l2) * 0.96f) + port * (h.side * 0.07f) + bow * 0.05f;
            Vector3 W = Vector3.Lerp(hanging, onHandle, onWheel);
            Vector3 pole = port * (h.side * 0.9f) - bow * 0.25f - up;          // elbows down and out, never into the body
            TwoBone(S, W, h.l1, h.l2, pole, out Vector3 E, out Vector3 reach);
            h.upper.rotation = Quaternion.FromToRotation(h.fore.position - h.upper.position, E - S) * h.upper.rotation;
            h.fore.rotation = Quaternion.FromToRotation(h.hand.position - h.fore.position, reach - h.fore.position) * h.fore.rotation;

            Quaternion natural = h.hand.rotation;
            Quaternion target = Quaternion.Slerp(natural, Quaternion.LookRotation(d, N) * h.palmFrameInv, onWheel);
            // the forearm takes most of the hand's twist, or the wrist wrings like a rag
            Quaternion delta = target * Quaternion.Inverse(natural);
            Vector3 axis = (h.hand.position - h.fore.position).normalized;
            Vector3 p = Vector3.Project(new Vector3(delta.x, delta.y, delta.z), axis);
            var twist = new Quaternion(p.x, p.y, p.z, delta.w);
            float mag = Mathf.Sqrt(Quaternion.Dot(twist, twist));
            if (mag > 1e-4f)
            {
                twist = new Quaternion(twist.x / mag, twist.y / mag, twist.z / mag, twist.w / mag);
                h.fore.rotation = Quaternion.Slerp(Quaternion.identity, twist, 0.75f) * h.fore.rotation;
            }
            h.hand.rotation = target;

            // the four fingers close as one, round the handle; open on the way to another, half open when the arm hangs
            float close = Mathf.Lerp(0.4f, grip, onWheel);
            Vector3 K = Vector3.Cross(h.hand.rotation * h.dirLocal, h.hand.rotation * h.palmLocal);
            Curl(h.f1, K, 58f * close); Curl(h.f2, K, 66f * close); Curl(h.f3, K, 42f * close);
            Curl(h.t1, K, 20f * close); Curl(h.t2, K, 30f * close);
        }

        static void Curl(Transform bone, Vector3 axis, float degrees)
        {
            if (bone != null) bone.rotation = Quaternion.AngleAxis(degrees, axis) * bone.rotation;
        }

        /// <summary>Two bones from a toward t, the middle joint on the pole's side: the joint and the end really reached.</summary>
        static void TwoBone(Vector3 a, Vector3 t, float l1, float l2, Vector3 pole, out Vector3 mid, out Vector3 end)
        {
            Vector3 d = t - a;
            float L = Mathf.Clamp(d.magnitude, Mathf.Abs(l1 - l2) * 1.001f + 1e-4f, (l1 + l2) * 0.999f);
            Vector3 n = d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.down;
            float cs = Mathf.Clamp((l1 * l1 + L * L - l2 * l2) / (2f * l1 * L), -1f, 1f);
            Vector3 side = pole - n * Vector3.Dot(pole, n);
            side = side.sqrMagnitude > 1e-8f ? side.normalized : Vector3.Cross(n, Vector3.right).normalized;
            mid = a + n * (l1 * cs) + side * (l1 * Mathf.Sqrt(1f - cs * cs));
            end = a + n * L;
        }

        // ------------------------------------------------------------------ making the figure

        bool Spawn()
        {
            var helm = GetComponent<ShipHelmWheel>();
            wheel = helm != null ? helm.wheel : null;
            if (wheel == null) return false;
            hull = GetComponent<ShipHull>(); damage = GetComponent<ShipDamage>();
            var prefab = Resources.Load<GameObject>(FigureResource);
            if (prefab == null) { Debug.LogWarning($"[Helmsman] {name}: no figure at Resources/{FigureResource}"); return false; }

            // the wheel's size from its mesh: spokes reach R + 0.24 in the wheel's plane, the spindle 0.25 beyond each wheel
            radius = DefaultRadius; halfSpacing = DefaultHalfSpacing;
            var mf = wheel.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
            {
                Bounds b = mf.sharedMesh.bounds; Vector3 s = wheel.lossyScale;
                float tip = Mathf.Max(Mathf.Max(Mathf.Abs(b.min.x), Mathf.Abs(b.max.x)) * Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(b.min.y), Mathf.Abs(b.max.y)) * Mathf.Abs(s.y));
                float half = Mathf.Max(Mathf.Abs(b.min.z), Mathf.Abs(b.max.z)) * Mathf.Abs(s.z);
                if (tip - HandleBeyondRim > 0.4f && tip - HandleBeyondRim < 1.3f) radius = tip - HandleBeyondRim;
                if (half - SpindleBeyondWheel > 0.15f && half - SpindleBeyondWheel < 0.8f) halfSpacing = half - SpindleBeyondWheel;
            }

            figure = new GameObject(name + " helmsman");
            var body = Instantiate(prefab, figure.transform, false);
            foreach (var animator in body.GetComponentsInChildren<Animator>()) animator.enabled = false;
            var material = Resources.Load<Material>(MaterialResource);
            levels = body.GetComponentsInChildren<SkinnedMeshRenderer>();
            System.Array.Sort(levels, (a, b) => b.sharedMesh.vertexCount.CompareTo(a.sharedMesh.vertexCount));
            foreach (var r in levels)
            {
                if (material != null) r.sharedMaterial = material;
                r.updateWhenOffscreen = false; r.skinnedMotionVectors = false;
            }
            level = -1;

            bones = body.GetComponentsInChildren<Transform>();
            bindLocal = new Quaternion[bones.Length];
            for (int i = 0; i < bones.Length; i++) bindLocal[i] = bones[i].localRotation;
            Transform crown = Bone("HeadTop_End"), lToe = Bone("LeftToeBase"), rToe = Bone("RightToeBase");
            hips = Bone("Hips"); spine = Bone("Spine"); spine1 = Bone("Spine1"); spine2 = Bone("Spine2"); neck = Bone("Neck"); head = Bone("Head");
            if (!Arm(left, "Left") || !Arm(right, "Right") || !LegBones(leftLeg, "Left") || !LegBones(rightLeg, "Right")
                || hips == null || crown == null || lToe == null || rToe == null)
            {
                Debug.LogWarning($"[Helmsman] {name}: the figure has no Mixamo skeleton (mixamorig:Hips, ...Arm, ...ForeArm, ...Hand, ...UpLeg, ...Leg, ...Foot)");
                Destroy(figure); figure = null; return false;
            }

            // the figure's own up, forward and size, measured from its bones as it stands in the file
            Vector3 upBind = crown.position - hips.position;
            scale = BindHeight / upBind.magnitude; upBind.Normalize();
            Vector3 rightBind = (right.upper.position - left.upper.position).normalized;
            Vector3 forwardBind = Vector3.Cross(rightBind, upBind).normalized;
            modelRotInv = Quaternion.Inverse(Quaternion.LookRotation(forwardBind, upBind));
            Vector3 toes = (lToe.position + rToe.position) * 0.5f;
            anchor = hips.position - upBind * (Vector3.Dot(hips.position - toes, upBind) + 0.01f / scale);
            foreach (var h in new[] { left, right })
            {
                h.l1 = (h.fore.position - h.upper.position).magnitude * scale;
                h.l2 = (h.hand.position - h.fore.position).magnitude * scale;
                // in the file he stands arms out, palms forward
                h.palmLocal = Quaternion.Inverse(h.hand.rotation) * forwardBind;
                Vector3 fingers = h.f1 != null ? h.f1.position - h.hand.position : h.hand.position - h.fore.position;
                fingers = (fingers - forwardBind * Vector3.Dot(fingers, forwardBind)).normalized;
                h.dirLocal = Quaternion.Inverse(h.hand.rotation) * fingers;
                h.palmFrameInv = Quaternion.Inverse(Quaternion.LookRotation(h.dirLocal, h.palmLocal));
            }
            foreach (var leg in new[] { leftLeg, rightLeg })
            {
                leg.l1 = (leg.lower.position - leg.upper.position).magnitude * scale;
                leg.l2 = (leg.foot.position - leg.lower.position).magnitude * scale;
            }
            hipsBindLocal = hips.localPosition;
            figure.transform.localScale = Vector3.one * scale;
            wheelScale = Mathf.Max(Mathf.Abs(wheel.lossyScale.x), 1e-4f); wheelWas = wheel.localRotation;
            rng = new System.Random(name.GetHashCode());
            nextLook = Time.time + 2f + (float)rng.NextDouble() * 4f; nextShift = Time.time + 3f + (float)rng.NextDouble() * 6f;

            // first hold: a handle each if two are in reach, else both on the one
            Frame();
            right.spoke = -1; left.spoke = -1;
            right.spoke = Mathf.Max(Choose(right, left, false), 0); right.local = HandlePoint(right.spoke, right.slot);
            int second = Choose(left, right, false);
            left.spoke = second >= 0 && Height(wheel.TransformPoint(HandlePoint(second, left.slot))) >= GrabLow ? second : right.spoke;
            left.local = HandlePoint(left.spoke, left.slot);
            right.height = left.height = 1.2f;

            Debug.Log($"[Helmsman] {name}: wheel radius {radius:F2} m, wheels {halfSpacing:F2} m either side of the axle's middle, " +
                      $"figure x{scale:F2}, arm {left.l1:F2} + {left.l2:F2} m, leg {leftLeg.l1:F2} + {leftLeg.l2:F2} m");
            return true;
        }

        Transform Bone(string n)
        {
            foreach (var t in bones)
            {
                string s = t.name; int c = s.LastIndexOf(':');
                if ((c >= 0 ? s.Substring(c + 1) : s) == n) return t;
            }
            return null;
        }

        bool Arm(Hand h, string side)
        {
            h.upper = Bone(side + "Arm"); h.fore = Bone(side + "ForeArm"); h.hand = Bone(side + "Hand");
            foreach (var finger in new[] { "Index", "Middle" })
            {
                h.f1 = Bone(side + "Hand" + finger + "1");
                if (h.f1 == null) continue;
                h.f2 = Bone(side + "Hand" + finger + "2"); h.f3 = Bone(side + "Hand" + finger + "3");
                break;
            }
            h.t1 = Bone(side + "HandThumb1"); h.t2 = Bone(side + "HandThumb2");
            return h.upper != null && h.fore != null && h.hand != null;
        }

        bool LegBones(Leg leg, string side)
        {
            leg.upper = Bone(side + "UpLeg"); leg.lower = Bone(side + "Leg"); leg.foot = Bone(side + "Foot");
            return leg.upper != null && leg.lower != null && leg.foot != null;
        }

        void OnDisable() { if (figure != null) figure.SetActive(false); }
        void OnDestroy() { if (figure != null) Destroy(figure); }
    }
}
