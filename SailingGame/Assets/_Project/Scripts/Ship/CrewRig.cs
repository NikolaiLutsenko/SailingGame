using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// One figure of Art/Crew/Resources/Crew (MECHANICS.md M3.16) on its Mixamo skeleton, for code that poses it bone by
    /// bone every frame (the gun crews, Combat/ShipGunCrews, M3.17): the bones, their sizes in metres, the copy of the
    /// mesh that suits the distance, and the few moves every pose is made of: stand here, feet there, a wrist to a
    /// point, a hand round a staff. No clips. The figure is not a child of the ship (the ship's scans of its renderers
    /// must not find it): Begin puts it in place each frame.
    /// </summary>
    public class CrewRig
    {
        public class Arm
        {
            public Transform upper, fore, hand, f1, f2, f3, t1, t2;
            public Quaternion palmFrameInv;     // hand rotation = LookRotation(fingers, palm normal) * this
            public Vector3 dirLocal, palmLocal;
            public float l1, l2, side;          // side: +1 his left arm, -1 his right one
            public float Length => l1 + l2;
            public Vector3 from, mid, end;      // where Reach put the shoulder, the elbow and the wrist, world
            public CrewFingers fingers;
        }

        public class Leg
        {
            public Transform upper, lower, foot, toe;
            public float l1, l2, side;
            public float ball, ballDrop;        // m from the ankle to the toe joint: ahead and down
            public Quaternion toeBind, toeFacing, toeLocal; public bool heelUp;
            public Quaternion footBind, footFacing;   // the foot's rotation in the file, and as Begin left it: toes the way he faces
            public Vector3 from, mid, end;      // where Plant put the hip joint, the knee and the ankle, world
            public float Length => l1 + l2;
        }

        public GameObject figure;
        public readonly Arm left = new Arm { side = 1f }, right = new Arm { side = -1f };
        public readonly Leg leftLeg = new Leg { side = 1f }, rightLeg = new Leg { side = -1f };
        public Transform hips, spine, spine1, spine2, neck, head;
        /// <summary>Metres, standing straight: crown, shoulders, hip joints and ankles above the soles; half the width between the hip joints.</summary>
        public float stature, shoulderHeight, hipHeight, ankleHeight, hipHalfWidth;
        public int Level { get; private set; } = -1;

        Transform[] bones;
        Transform[] posed;                      // the bones a pose turns, the fingers aside: Begin puts only these back
        Quaternion[] bindLocal;
        Vector3 hipsBindLocal, anchor;          // anchor: the point under his hips at sole height, in the figure's space
        Quaternion modelRotInv;
        float scale;
        SkinnedMeshRenderer[] levels;           // most triangles first
        bool shadow = true;

        /// <summary>Makes the figure Crew/name, `stature` metres from sole to crown (sole: m from the toe joint down to the sole). Null: no such figure, or not a Mixamo skeleton.</summary>
        public static CrewRig Make(string name, string label, float stature, float sole = 0.012f)
        {
            var prefab = Resources.Load<GameObject>("Crew/" + name); var material = Resources.Load<Material>("Crew/" + name + "_Mat");
            if (prefab == null) { Debug.LogWarning($"[Crew] no figure at Resources/Crew/{name}"); return null; }
            var r = new CrewRig { figure = new GameObject(label) };
            var body = Object.Instantiate(prefab, r.figure.transform, false);
            foreach (var animator in body.GetComponentsInChildren<Animator>()) animator.enabled = false;
            r.levels = body.GetComponentsInChildren<SkinnedMeshRenderer>();
            System.Array.Sort(r.levels, (a, b) => b.sharedMesh.vertexCount.CompareTo(a.sharedMesh.vertexCount));
            foreach (var m in r.levels)
            {
                if (material != null) m.sharedMaterial = material;
                m.updateWhenOffscreen = false; m.skinnedMotionVectors = false;
            }
            r.bones = body.GetComponentsInChildren<Transform>();
            Transform crown = r.Bone("HeadTop_End"), lToe = r.Bone("LeftToeBase"), rToe = r.Bone("RightToeBase");
            r.hips = r.Bone("Hips"); r.spine = r.Bone("Spine"); r.spine1 = r.Bone("Spine1"); r.spine2 = r.Bone("Spine2"); r.neck = r.Bone("Neck"); r.head = r.Bone("Head");
            if (!r.ArmBones(r.left, "Left") || !r.ArmBones(r.right, "Right") || !r.LegBones(r.leftLeg, "Left") || !r.LegBones(r.rightLeg, "Right")
                || r.hips == null || crown == null || lToe == null || rToe == null)
            {
                Debug.LogWarning($"[Crew] {name} has no Mixamo skeleton (mixamorig:Hips, ...Arm, ...ForeArm, ...Hand, ...UpLeg, ...Leg, ...Foot)");
                r.Destroy();
                return null;
            }

            // the figure's own up, forward and size, measured from its bones as it stands in the file
            Vector3 toes = (lToe.position + rToe.position) * 0.5f;
            Vector3 upBind = (crown.position - toes); upBind -= Vector3.Project(upBind, r.right.upper.position - r.left.upper.position); upBind.Normalize();
            float tall = Vector3.Dot(crown.position - toes, upBind);
            float s = r.scale = (stature - sole) / tall;
            Vector3 rightBind = (r.right.upper.position - r.left.upper.position).normalized;
            Vector3 forwardBind = Vector3.Cross(rightBind, upBind).normalized;
            r.modelRotInv = Quaternion.Inverse(Quaternion.LookRotation(forwardBind, upBind));
            r.anchor = r.hips.position - upBind * (Vector3.Dot(r.hips.position - toes, upBind) + sole / s);
            r.stature = stature;
            r.shoulderHeight = Vector3.Dot((r.left.upper.position + r.right.upper.position) * 0.5f - toes, upBind) * s + sole;
            r.hipHeight = Vector3.Dot((r.leftLeg.upper.position + r.rightLeg.upper.position) * 0.5f - toes, upBind) * s + sole;
            r.ankleHeight = Vector3.Dot((r.leftLeg.foot.position + r.rightLeg.foot.position) * 0.5f - toes, upBind) * s + sole;
            r.hipHalfWidth = Mathf.Abs(Vector3.Dot(r.leftLeg.upper.position - r.rightLeg.upper.position, rightBind)) * 0.5f * s;
            foreach (var a in new[] { r.left, r.right })
            {
                a.l1 = (a.fore.position - a.upper.position).magnitude * s;
                a.l2 = (a.hand.position - a.fore.position).magnitude * s;
                // in the file he stands arms out, palms forward
                a.palmLocal = Quaternion.Inverse(a.hand.rotation) * forwardBind;
                Vector3 fingers = a.f1 != null ? a.f1.position - a.hand.position : a.hand.position - a.fore.position;
                fingers = (fingers - forwardBind * Vector3.Dot(fingers, forwardBind)).normalized;
                a.dirLocal = Quaternion.Inverse(a.hand.rotation) * fingers;
                a.palmFrameInv = Quaternion.Inverse(Quaternion.LookRotation(a.dirLocal, a.palmLocal));
                a.fingers = new CrewFingers(a.hand, a.dirLocal, a.palmLocal, a.f1, a.f2, a.f3, a.t1, a.t2);
            }
            foreach (var leg in new[] { r.leftLeg, r.rightLeg })
            {
                leg.l1 = (leg.lower.position - leg.upper.position).magnitude * s;
                leg.l2 = (leg.foot.position - leg.lower.position).magnitude * s;
                leg.footBind = leg.foot.rotation;   // the figure stands unturned here
                leg.toe = leg == r.leftLeg ? lToe : rToe;
                leg.toeBind = leg.toe.rotation; leg.toeLocal = leg.toe.localRotation;
                Vector3 toToe = leg.toe.position - leg.foot.position;
                leg.ball = Vector3.Dot(toToe, forwardBind) * s; leg.ballDrop = -Vector3.Dot(toToe, upBind) * s;
            }
            var posed = new System.Collections.Generic.List<Transform> { r.hips, r.spine, r.spine1, r.spine2, r.neck, r.head };
            foreach (var a in new[] { r.left, r.right }) { posed.Add(a.upper); posed.Add(a.fore); posed.Add(a.hand); }
            foreach (var leg in new[] { r.leftLeg, r.rightLeg }) { posed.Add(leg.upper); posed.Add(leg.lower); posed.Add(leg.foot); }
            posed.RemoveAll(b => b == null);
            r.posed = posed.ToArray();
            r.bindLocal = new Quaternion[r.posed.Length];
            for (int i = 0; i < r.posed.Length; i++) r.bindLocal[i] = r.posed[i].localRotation;
            r.hipsBindLocal = r.hips.localPosition;
            r.figure.transform.localScale = Vector3.one * s;
            r.Shown = false;   // in the file's pose at the world's origin: not seen before he is posed and shown (#235)
            return r;
        }

        public bool Shown
        {
            get => figure != null && figure.activeSelf;
            set { if (figure != null && figure.activeSelf != value) figure.SetActive(value); }
        }

        public void Destroy()
        {
            if (figure == null) return;
            if (Application.isPlaying) Object.Destroy(figure); else Object.DestroyImmediate(figure);
        }

        /// <summary>Draws the copy of the figure that suits the distance: copy i within within[i] metres (the last one beyond
        /// too), with a shadow only near. A level is left `hysteresis` times farther than it is entered.</summary>
        public void Detail(float far, float[] within, float shadowWithin, float hysteresis = 1.08f)
        {
            int want = levels.Length - 1;
            for (int i = 0; i < within.Length && i < levels.Length - 1; i++)
                if (far < within[i] * (Level >= 0 && Level <= i ? hysteresis : 1f)) { want = i; break; }
            bool wantShadow = far < shadowWithin * (shadow ? hysteresis : 1f);
            if (want == Level && wantShadow == shadow) return;
            Level = want; shadow = wantShadow;
            for (int i = 0; i < levels.Length; i++)
            {
                levels[i].enabled = i == Level;
                levels[i].shadowCastingMode = shadow ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        /// <summary>Stands him straight with the point between his soles at `stand`, facing `face`: every pose starts from this.</summary>
        public void Begin(Vector3 stand, Vector3 face, Vector3 up)
        {
            var rot = Quaternion.LookRotation(face, up) * modelRotInv;
            figure.transform.SetPositionAndRotation(stand - rot * (anchor * scale), rot);
            for (int i = 0; i < posed.Length; i++) posed[i].localRotation = bindLocal[i];
            hips.localPosition = hipsBindLocal;
            leftLeg.footFacing = rot * leftLeg.footBind; rightLeg.footFacing = rot * rightLeg.footBind;
            leftLeg.toeFacing = rot * leftLeg.toeBind; rightLeg.toeFacing = rot * rightLeg.toeBind;
        }

        /// <summary>The leg from where the hip is now to an ankle at `ankle`, the knee to kneeTo's side, the toes turned
        /// `toes` (a rotation from the way he faces). `heel`: degrees the heel is raised on the toes; the ankle is then
        /// HeelShift from where it is with the foot flat.</summary>
        public void Plant(Leg leg, Vector3 ankle, Vector3 kneeTo, Quaternion toes, float heel = 0f)
        {
            Vector3 hip = leg.upper.position;
            TwoBone(hip, ankle, leg.l1, leg.l2, kneeTo, out Vector3 knee, out Vector3 end);
            leg.upper.rotation = Quaternion.FromToRotation(leg.lower.position - leg.upper.position, knee - hip) * leg.upper.rotation;
            leg.lower.rotation = Quaternion.FromToRotation(leg.foot.position - leg.lower.position, end - leg.lower.position) * leg.lower.rotation;
            leg.foot.rotation = toes * leg.footFacing;
            if (heel > 0.5f)
            {
                Vector3 up = figure.transform.rotation * Quaternion.Inverse(modelRotInv) * Vector3.up, ahead = toes * (figure.transform.rotation * Quaternion.Inverse(modelRotInv) * Vector3.forward);
                leg.foot.rotation = Quaternion.AngleAxis(heel, Vector3.Cross(up, ahead)) * leg.foot.rotation;
                leg.toe.rotation = toes * leg.toeFacing;   // the toes stay flat on the deck
                leg.heelUp = true;
            }
            else if (leg.heelUp) { leg.toe.localRotation = leg.toeLocal; leg.heelUp = false; }
            leg.from = hip; leg.mid = knee; leg.end = end;
        }

        /// <summary>Where the ankle goes as the heel rises `heel` degrees with the toes in place.</summary>
        public static Vector3 HeelShift(Leg leg, float heel, Vector3 ahead, Vector3 up)
        {
            float sn = Mathf.Sin(heel * Mathf.Deg2Rad), cs = Mathf.Cos(heel * Mathf.Deg2Rad);
            return ahead * (leg.ball * (1f - cs) + leg.ballDrop * sn) + up * (leg.ball * sn - leg.ballDrop * (1f - cs));
        }

        /// <summary>The arm with its wrist at `wrist`, the elbow to the pole's side. Returns what it did not reach by.</summary>
        public Vector3 Reach(Arm a, Vector3 wrist, Vector3 pole)
        {
            Vector3 S = a.upper.position;
            TwoBone(S, wrist, a.l1, a.l2, pole, out Vector3 E, out Vector3 end);
            a.upper.rotation = Quaternion.FromToRotation(a.fore.position - a.upper.position, E - S) * a.upper.rotation;
            a.fore.rotation = Quaternion.FromToRotation(a.hand.position - a.fore.position, end - a.fore.position) * a.fore.rotation;
            a.from = S; a.mid = E; a.end = end;
            return wrist - end;
        }

        /// <summary>Turns the hand, `weight` of the way: fingers along `fingers`, the palm facing `palm`. The forearm takes
        /// most of the twist, or the wrist wrings like a rag.</summary>
        public void Turn(Arm a, Vector3 fingers, Vector3 palm, float weight)
        {
            if (weight <= 0.001f) return;
            Quaternion natural = a.hand.rotation;
            Quaternion target = Quaternion.Slerp(natural, Quaternion.LookRotation(fingers, palm) * a.palmFrameInv, weight);
            Quaternion delta = target * Quaternion.Inverse(natural);
            Vector3 axis = (a.hand.position - a.fore.position).normalized;
            Vector3 p = Vector3.Project(new Vector3(delta.x, delta.y, delta.z), axis);
            var twist = new Quaternion(p.x, p.y, p.z, delta.w);
            float mag = Mathf.Sqrt(Quaternion.Dot(twist, twist));
            if (mag > 1e-4f)
            {
                twist = new Quaternion(twist.x / mag, twist.y / mag, twist.z / mag, twist.w / mag);
                a.fore.rotation = Quaternion.Slerp(Quaternion.identity, twist, 0.75f) * a.fore.rotation;
            }
            a.hand.rotation = target;
        }

        /// <summary>Closes the fingers: 0 open, 1 round a staff. The four fingers bend as one.</summary>
        public void Grip(Arm a, float close) => a.fingers.Close(close);

        /// <summary>His shadow from the pose just made (after Plant and Reach of both legs and arms).</summary>
        public void Shadow(CrewShadow shadow, in Matrix4x4 toShip, Vector3 up) => shadow.Shape(toShip, up, ankleHeight,
            new CrewLimb(leftLeg.from, leftLeg.mid, leftLeg.end), new CrewLimb(rightLeg.from, rightLeg.mid, rightLeg.end),
            new CrewLimb(left.from, left.mid, left.end), new CrewLimb(right.from, right.mid, right.end),
            head != null ? head.position : (left.from + right.from) * 0.5f + up * 0.12f);

        /// <summary>Two bones from a toward t, the middle joint on the pole's side: the joint and the end really reached.</summary>
        public static void TwoBone(Vector3 a, Vector3 t, float l1, float l2, Vector3 pole, out Vector3 mid, out Vector3 end)
        {
            Vector3 d = t - a;
            float L = Mathf.Clamp(d.magnitude, Mathf.Abs(l1 - l2) * 1.001f + 1e-4f, (l1 + l2) * 0.999f);
            Vector3 n = d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.down;
            float cs = Mathf.Clamp((l1 * l1 + L * L - l2 * l2) / (2f * l1 * L), -1f, 1f);
            Vector3 off = pole - n * Vector3.Dot(pole, n);
            off = off.sqrMagnitude > 1e-8f ? off.normalized : Vector3.Cross(n, Vector3.right).normalized;
            mid = a + n * (l1 * cs) + off * (l1 * Mathf.Sqrt(1f - cs * cs));
            end = a + n * L;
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

        bool ArmBones(Arm a, string which)
        {
            a.upper = Bone(which + "Arm"); a.fore = Bone(which + "ForeArm"); a.hand = Bone(which + "Hand");
            foreach (var finger in new[] { "Index", "Middle" })
            {
                a.f1 = Bone(which + "Hand" + finger + "1");
                if (a.f1 == null) continue;
                a.f2 = Bone(which + "Hand" + finger + "2"); a.f3 = Bone(which + "Hand" + finger + "3");
                break;
            }
            a.t1 = Bone(which + "HandThumb1"); a.t2 = Bone(which + "HandThumb2");
            return a.upper != null && a.fore != null && a.hand != null;
        }

        bool LegBones(Leg leg, string which)
        {
            leg.upper = Bone(which + "UpLeg"); leg.lower = Bone(which + "Leg"); leg.foot = Bone(which + "Foot");
            return leg.upper != null && leg.lower != null && leg.foot != null;
        }
    }
}
