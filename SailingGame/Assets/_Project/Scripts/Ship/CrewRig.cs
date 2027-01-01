using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// One figure of Art/Crew/Resources/Crew (MECHANICS.md M3.16) on its Mixamo skeleton, for code that poses it bone by
    /// bone every frame (the gun crews, Combat/ShipGunCrews, M3.17): the bones, their sizes in metres, the copy of the
    /// mesh that suits the distance, and the few moves every pose is made of: stand here, feet there, a wrist to a
    /// point, a hand round a staff. No clips. The bones are reckoned in CrewSkeleton: a pose is Begin, the moves, Write.
    /// The figure is not a child of the ship (the ship's scans of its renderers
    /// must not find it): Begin puts it in place each frame.
    /// </summary>
    public class CrewRig
    {
        public class Arm
        {
            public CrewJoint upper, fore, hand;
            public Transform f1, f2, f3, t1, t2;
            public Transform[] others;          // the joints of the other fingers, if the figure has them apart
            public Quaternion palmFrameInv;     // hand rotation = LookRotation(fingers, palm normal) * this
            public Vector3 dirLocal, palmLocal;
            public float l1, l2, side;          // side: +1 his left arm, -1 his right one
            public float Length => l1 + l2;
            public Transform[] Fingers()
            {
                var list = new System.Collections.Generic.List<Transform> { f1, f2, f3, t1, t2 };
                if (others != null) list.AddRange(others);
                return list.ToArray();
            }
            public Vector3 from, mid, end;      // where Reach put the shoulder, the elbow and the wrist, world
            public CrewFingers fingers;
        }

        public class Leg
        {
            public CrewJoint upper, lower, foot, toe;
            public float l1, l2, side;
            public float ball, ballDrop;        // m from the ankle to the toe joint: ahead and down
            public Quaternion toeBind, toeFacing;
            public Quaternion footBind, footFacing;   // the foot's rotation in the file, and as Begin left it: toes the way he faces
            public Vector3 from, mid, end;      // where Plant put the hip joint, the knee and the ankle, world
            public float Length => l1 + l2;
        }

        public GameObject figure;
        public readonly Arm left = new Arm { side = 1f }, right = new Arm { side = -1f };
        public readonly Leg leftLeg = new Leg { side = 1f }, rightLeg = new Leg { side = -1f };
        public CrewJoint hips, spine, spine1, spine2, neck, head;
        /// <summary>Metres, standing straight: crown, shoulders, hip joints and ankles above the soles; half the width between the hip joints.</summary>
        public float stature, shoulderHeight, hipHeight, ankleHeight, hipHalfWidth;
        public int Level { get; private set; } = -1;

        Transform[] bones;
        CrewSkeleton skeleton;                  // the bones a pose turns, the fingers aside
        Vector3 anchor;                         // the point under his hips at sole height, in the figure's space
        Quaternion modelRotInv, facing;         // facing: the way he stands in the pose being made
        float scale;
        SkinnedMeshRenderer[] levels;           // most triangles first
        int[] copyOf;                           // which of them is drawn at each step of Crew.StepAt
        int step = -1, drawn = -1;
        float legs;                             // m from hip to ankle
        readonly CrewJoint[] acted = new CrewJoint[CrewMoves.Joints];
        readonly Quaternion[] rests = new Quaternion[CrewMoves.Joints];   // of those bones, by the way he faces
        /// <summary>He can do what an actor did (CrewMoves): a figure of HumanBuilder.</summary>
        public bool Acts { get; private set; }

        /// <summary>Makes the figure Crew/name, `stature` metres from sole to crown (sole: m from the toe joint down to the sole). Null: no such figure, or not a Mixamo skeleton.</summary>
        public static CrewRig Make(string name, string label, float stature, float sole = 0.012f)
        {
            name = CrewCast.FileOf(name);
            var prefab = Resources.Load<GameObject>("Crew/" + name); var material = Resources.Load<Material>("Crew/" + name + "_Mat");
            if (prefab == null) { Debug.LogWarning($"[Crew] no figure at Resources/Crew/{name}"); return null; }
            var r = new CrewRig { figure = new GameObject(label) };
            var body = Object.Instantiate(prefab, r.figure.transform, false);
            foreach (var animator in body.GetComponentsInChildren<Animator>()) animator.enabled = false;
            r.levels = body.GetComponentsInChildren<SkinnedMeshRenderer>();
            System.Array.Sort(r.levels, (a, b) => b.sharedMesh.vertexCount.CompareTo(a.sharedMesh.vertexCount));
            var hair = Resources.Load<Material>("Crew/" + name + "_Hair_Mat");
            foreach (var m in r.levels)
            {
                if (material != null)
                {
                    if (hair != null && m.sharedMesh.subMeshCount > 1) m.sharedMaterials = new[] { material, hair };   // export_doll.py: the locks are the second
                    else m.sharedMaterial = material;
                }
                m.updateWhenOffscreen = false; m.skinnedMotionVectors = false;
                m.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;   // CrewShadow casts it
            }
            r.copyOf = Skin(r.levels);
            r.bones = body.GetComponentsInChildren<Transform>();
            r.skeleton = new CrewSkeleton(r.figure.transform);
            Transform crown = r.Bone("HeadTop_End");
            r.hips = r.Joint("Hips"); r.spine = r.Joint("Spine"); r.spine1 = r.Joint("Spine1"); r.spine2 = r.Joint("Spine2"); r.neck = r.Joint("Neck"); r.head = r.Joint("Head");
            bool doll = r.Bone("LeftHandPinky1") != null && r.Bone("LeftShoulder") != null;   // a figure of HumanBuilder: all its fingers, and shoulders a move turns
            CrewJoint ls = doll ? r.Joint("LeftShoulder") : null, rs = doll ? r.Joint("RightShoulder") : null;
            if (!r.ArmBones(r.left, "Left") || !r.ArmBones(r.right, "Right") || !r.LegBones(r.leftLeg, "Left") || !r.LegBones(r.rightLeg, "Right")
                || r.hips == null || crown == null)
            {
                Debug.LogWarning($"[Crew] {name} has no Mixamo skeleton (mixamorig:Hips, ...Arm, ...ForeArm, ...Hand, ...UpLeg, ...Leg, ...Foot)");
                r.Destroy();
                return null;
            }

            // the figure's own up, forward and size, measured from its bones as it stands in the file
            Vector3 toes = (r.leftLeg.toe.position + r.rightLeg.toe.position) * 0.5f;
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
                Palm(a.fore.position, a.hand.position, a.f1, a.others != null ? a.others[6] : null, forwardBind, a.side, out Vector3 fingers, out Vector3 palm);
                a.palmLocal = Quaternion.Inverse(a.hand.rotation) * palm;
                a.dirLocal = Quaternion.Inverse(a.hand.rotation) * fingers;
                a.palmFrameInv = Quaternion.Inverse(Quaternion.LookRotation(a.dirLocal, a.palmLocal));
                if (a.others != null) Together(a.hand.bone.rotation * a.palmLocal, a.f1, a.f2, a.others[0], a.others[1], a.others[3], a.others[4], a.others[6], a.others[7]);
                a.fingers = new CrewFingers(a.hand.bone, a.dirLocal, a.palmLocal, a.Fingers());
            }
            foreach (var leg in new[] { r.leftLeg, r.rightLeg })
            {
                leg.l1 = (leg.lower.position - leg.upper.position).magnitude * s;
                leg.l2 = (leg.foot.position - leg.lower.position).magnitude * s;
                leg.footBind = leg.foot.rotation;   // the figure stands unturned here
                leg.toeBind = leg.toe.rotation;
                Vector3 toToe = leg.toe.position - leg.foot.position;
                leg.ball = Vector3.Dot(toToe, forwardBind) * s; leg.ballDrop = -Vector3.Dot(toToe, upBind) * s;
            }
            r.legs = r.leftLeg.Length;
            if (doll)
            {
                var j = r.acted;
                j[0] = r.hips; j[1] = r.spine; j[2] = r.spine1; j[3] = r.spine2; j[4] = r.neck; j[5] = r.head;
                j[6] = ls; j[7] = r.left.upper; j[8] = r.left.fore; j[9] = r.left.hand; j[10] = r.leftLeg.upper; j[11] = r.leftLeg.lower; j[12] = r.leftLeg.foot; j[13] = r.leftLeg.toe;
                j[14] = rs; j[15] = r.right.upper; j[16] = r.right.fore; j[17] = r.right.hand; j[18] = r.rightLeg.upper; j[19] = r.rightLeg.lower; j[20] = r.rightLeg.foot; j[21] = r.rightLeg.toe;
                r.Acts = System.Array.IndexOf(j, null) < 0 && CrewMoves.Get("idle") != null;
                if (r.Acts) for (int i = 0; i < j.Length; i++) r.rests[i] = r.modelRotInv * j[i].rotation;
            }
            r.skeleton.Scale(s);
            r.Shown = false;   // in the file's pose at the world's origin: not seen before he is posed and shown (#235)
            return r;
        }

        /// <summary>Where the fingers of a hand point and its palm looks in the file. The figures rigged by Mixamo stand arms out,
        /// palms forward; those of HumanBuilder with the arms half down: their knuckles tell. side: +1 the left hand.</summary>
        public static void Palm(Vector3 elbow, Vector3 wrist, Transform index, Transform little, Vector3 forward, float side, out Vector3 fingers, out Vector3 palm)
        {
            fingers = index != null ? index.position - wrist : wrist - elbow; palm = forward;
            if (little != null)
            {
                fingers = (index.position + little.position) * 0.5f - wrist;
                palm = Vector3.Cross(fingers, little.position - index.position).normalized * side;
            }
            fingers = (fingers - palm * Vector3.Dot(fingers, palm)).normalized;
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

        /// <summary>The copies of a figure, most triangles first: the light ones follow fewer bones. Returns which of them is
        /// drawn at each step of Crew.StepAt: the lightest that is not poorer than the step asks.</summary>
        public static int[] Skin(SkinnedMeshRenderer[] levels)
        {
            var triangles = new long[levels.Length];
            for (int i = 0; i < levels.Length; i++)
            {
                var mesh = levels[i].sharedMesh;
                for (int k = 0; k < mesh.subMeshCount; k++) triangles[i] += mesh.GetIndexCount(k) / 3;
                levels[i].quality = triangles[i] > 6000 ? SkinQuality.Auto : triangles[i] > 1100 ? SkinQuality.Bone2 : SkinQuality.Bone1;
                levels[i].enabled = false;
            }
            var of = new int[Crew.Steps];
            for (int s = 0; s < of.Length; s++)
                for (int i = 1; i < levels.Length; i++) if (triangles[i] >= Crew.StepTriangles[s] * 0.75f) of[s] = i;
            return of;
        }

        /// <summary>How he is posed (Crew.LevelAt) and which copy of him is drawn, `far` metres from the camera (Crew.StepAt).</summary>
        public void Detail(int level, float far)
        {
            Level = level; step = Crew.StepAt(far, step);
            int copy = copyOf[step];
            if (copy == drawn) return;
            drawn = copy;
            for (int i = 0; i < levels.Length; i++) levels[i].enabled = i == copy;
        }

        /// <summary>Stands him straight with the point between his soles at `stand`, facing `face`: every pose starts from this.</summary>
        public void Begin(Vector3 stand, Vector3 face, Vector3 up)
        {
            var rot = Quaternion.LookRotation(face, up) * modelRotInv;
            skeleton.Begin(stand - rot * (anchor * scale), rot);
            facing = rot * Quaternion.Inverse(modelRotInv);
            leftLeg.footFacing = rot * leftLeg.footBind; rightLeg.footFacing = rot * rightLeg.footBind;
            leftLeg.toeFacing = rot * leftLeg.toeBind; rightLeg.toeFacing = rot * rightLeg.toeBind;
        }

        /// <summary>After Begin: he stands as the actor does, `weight` of the way from the rest. What a pose turns after that goes on top.</summary>
        public void Act(CrewActor actor, float weight)
        {
            hips.position += facing * actor.hips * (legs * weight);
            for (int i = 0; i < acted.Length; i++)
            {
                var full = facing * actor.turns[i] * rests[i];
                acted[i].rotation = weight >= 1f ? full : Quaternion.Slerp(facing * rests[i], full, weight);
            }
        }

        /// <summary>After Act: the way the thigh's and the foot's front looks, flat on the deck. Told by their own line from left to
        /// right, which stays level while the knee rises or the heel comes off the deck: the line from ankle to toes stands on
        /// end then, and its direction spins (the knee of the leg left behind shot aside).</summary>
        public void Ahead(Leg leg, Vector3 up, out Vector3 thigh, out Vector3 foot)
        {
            int at = leg == leftLeg ? 10 : 18; Vector3 right = facing * Vector3.right;
            thigh = Vector3.Cross(acted[at].rotation * Quaternion.Inverse(facing * rests[at]) * right, up).normalized;
            foot = Vector3.Cross(acted[at + 2].rotation * Quaternion.Inverse(facing * rests[at + 2]) * right, up).normalized;
        }

        /// <summary>Metres a second he goes in this move.</summary>
        public float PaceOf(CrewMove move) => move.pace * legs;

        /// <summary>The pose is made: the bones are put so (only now does Unity hear of it).</summary>
        public void Write() => skeleton.Write();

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
                Vector3 up = facing * Vector3.up, ahead = toes * (facing * Vector3.forward);
                leg.foot.rotation = Quaternion.AngleAxis(heel, Vector3.Cross(up, ahead)) * leg.foot.rotation;
                leg.toe.rotation = toes * leg.toeFacing;   // the toes stay flat on the deck
            }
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
            if (weight <= 0.001f || Level >= Crew.Middle) return;   // far off the hand goes on from the forearm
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

        /// <summary>The fingers of the file are spread wide, the little one most of all; nobody's are in a hand that hangs or holds.
        /// Each is laid beside the middle one, a few degrees off it. Before the fingers are bent at all.</summary>
        public static void Together(Vector3 palm, Transform index, Transform index2, Transform middle, Transform middle2, Transform ring, Transform ring2, Transform little, Transform little2)
        {
            if (middle == null || middle2 == null) return;
            Vector3 Way(Transform from, Transform to) => Vector3.ProjectOnPlane(to.position - from.position, palm);
            Vector3 straight = Way(middle, middle2);
            void Lay(Transform root, Transform next, float most)
            {
                if (root == null || next == null) return;
                float off = Vector3.SignedAngle(straight, Way(root, next), palm);
                root.rotation = Quaternion.AngleAxis(Mathf.Clamp(off, -most, most) - off, palm) * root.rotation;
            }
            Lay(index, index2, 4f); Lay(ring, ring2, 3f); Lay(little, little2, 7f);
        }

        /// <summary>Closes the fingers: 0 open, 1 round a staff. The four fingers bend as one.</summary>
        public void Grip(Arm a, float close) { if (Level < Crew.Middle) a.fingers.Close(close); }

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

        CrewJoint Joint(string n) => skeleton.Joint(Bone(n));

        bool ArmBones(Arm a, string which)
        {
            a.upper = Joint(which + "Arm"); a.fore = Joint(which + "ForeArm"); a.hand = Joint(which + "Hand");
            foreach (var finger in new[] { "Index", "Middle" })
            {
                a.f1 = Bone(which + "Hand" + finger + "1");
                if (a.f1 == null) continue;
                a.f2 = Bone(which + "Hand" + finger + "2"); a.f3 = Bone(which + "Hand" + finger + "3");
                break;
            }
            a.t1 = Bone(which + "HandThumb1"); a.t2 = Bone(which + "HandThumb2");
            if (Bone(which + "HandPinky1") != null)
            {
                var more = new System.Collections.Generic.List<Transform>();
                foreach (var finger in new[] { "Middle", "Ring", "Pinky" }) for (int k = 1; k <= 3; k++) more.Add(Bone(which + "Hand" + finger + k));
                a.others = more.ToArray();
            }
            return a.upper != null && a.fore != null && a.hand != null;
        }

        bool LegBones(Leg leg, string which)
        {
            leg.upper = Joint(which + "UpLeg"); leg.lower = Joint(which + "Leg"); leg.foot = Joint(which + "Foot"); leg.toe = Joint(which + "ToeBase");
            return leg.upper != null && leg.lower != null && leg.foot != null && leg.toe != null;
        }
    }
}
