using SailingGame.Core;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The helmsmen at the steering wheel (MECHANICS.md M3.15): two on a frigate, abaft the after wheel, one on each side;
    /// four on a ship of the line (ShipHull.shipOfTheLine), the second pair before the forward wheel, facing aft. Each is half turned to it, with their hands on its handles. The movement is taken from a film of the helm watch on
    /// the barque Kruzenshtern: on the side where the handles go down a man takes one at the height of his head and hangs
    /// his weight on it, sinking into a lunge until it is at his belt, then straightens and takes the next; on the other
    /// side the man takes it low with bent knees and drives it up over his shoulders. Each man's body follows the height
    /// of the handle he holds, so the wheel itself decides who pulls and who pushes. With the wheel still both stand
    /// upright, turned more to the bow, hold a handle between belt and chin, shift from foot to foot and look about.
    /// No animation clips: the bones are posed here from where the handles are: every frame close by while the wheel turns,
    /// else so many times a second and only in the view (CrewPace, #236); between, the men ride the ship.
    /// Looks only: nothing reads it, the arena (Looks.Off) never makes the figures.
    /// Added by ShipHelmWheel on every ship that has a wheel of its own. The figures are not children of the ship (the
    /// ship's own scans of its renderers must not find them); they are put in place each frame.
    /// </summary>
    [DefaultExecutionOrder(200)]   // after ShipHelmWheel has turned the wheel
    public class ShipHelmsman : MonoBehaviour
    {
        /// <summary>A figure of Art/Crew/Resources/Crew (Tools/Blender/Crew/export_crew.py; its material: Editor/CrewImport).</summary>
        class Figure
        {
            public readonly string name;
            public readonly float height, sole;     // m, hips to crown and toe joint to sole (export_crew.py prints the first): they size the figure whatever the importer did with units
            public Figure(string name, float height, float sole) { this.name = name; this.height = height; this.sole = sole; }
            public string Prefab => "Crew/" + name;
            public string Material => "Crew/" + name + "_Mat";
        }

        /// <summary>Who steers: quartermasters and able seamen, the two kinds crosswise. In the order of `men`.</summary>
// the best hands take the wheel: the bosun, a tall seaman; in a ship of the line two more at the forward wheel (HumanBuilder's men, M3.20)
        static Figure[] watch;
        static Figure[] Watch => watch ??= CrewCast.FileOf("SailorBosun") == "SailorBosun"
            ? new[] { new Figure("SailorBosun", 0.871f, 0.012f), new Figure("SailorFreeman", 0.847f, 0.012f), new Figure("SailorTopman", 0.860f, 0.012f), new Figure("SailorOld", 0.810f, 0.012f) }
            : new[] { new Figure("Quartermaster", 0.9621f, 0.01f), new Figure("Topman", 0.7869f, 0.017f), new Figure("Topman", 0.7869f, 0.017f), new Figure("Quartermaster", 0.9621f, 0.01f) };

        // The wheel as build_ship.py makes it: radius of the rim R, axle R + 0.55 m above the deck, handles from the rim to
        // 0.24 m beyond it, spindle 0.25 m beyond each wheel, 10 spokes, the first 18 degrees from the wheel's local X
        const float AxleAboveRim = 0.55f, HandleBeyondRim = 0.24f, SpindleBeyondWheel = 0.25f;
        const float SpokeFirst = 18f, SpokeStep = 36f;
        const int Spokes = 10;
        const float DefaultRadius = 0.8f, DefaultHalfSpacing = 0.42f;

        const float StandBack = 0.36f;          // m from the after wheel's plane to the middle of a man's body
        const float StandOut = 0.20f;           // m outboard of the rim
        const float FaceRest = 28f, FaceRestFore = 45f, FaceWork = 52f;   // degrees a man is turned to the axle from straight ahead (the bow; aft for the forward pair)
        // m above the deck. At rest a handle is taken between GrabLow and GrabHigh and held from HoldLow to HoldHigh: belt
        // to chin, never in front of the eyes. Handles are 0.57 m apart, so one is always in the hold range
        const float HoldLow = 0.88f, HoldHigh = 1.52f, GrabLow = 0.93f, GrabHigh = 1.47f;
        // while the wheel goes over, a handle is worked through the whole reach: from the head to the belt, or the other way
        const float WorkLow = 0.86f, WorkHigh = 1.70f;
        const float HoldLate = 0.12f;           // m past the hold range a hand still hangs on while the other one is in the air
        const float WorkFrom = 18f, WorkTo = 8f, WorkLinger = 0.7f;      // degrees a second: the wheel goes over, it has stopped (for so many s)
        const float SlotInner = 0.095f, SlotOuter = 0.185f;   // m beyond the rim: the inboard hand's place on a handle and the outboard hand's
        const float GripAlong = 0.085f, GripOff = 0.035f;     // m: the handle from the wrist along the hand, and off the palm
        const float MoveFast = 0.12f, MoveSlow = 0.38f;       // s for a hand to change handles: fast wheel, slow wheel
        const float MoveLift = 0.08f, MoveLiftWork = 0.13f;   // m the hand comes off the wheel on its way
        const float ArmsDownTime = 0.45f;       // s to drop the arms when the wheel is shot away, and to take it again
        const float Balance = 0.3f;             // share of the ship's heel and pitch a man's body stands against
        const float KneesBent = 0.025f, KneesWork = 0.05f, Squat = 0.24f;   // m the hips are lowered: always, at work, and with the handle at the belt
        const float Lean = 3f, LeanPull = 9f, LeanPush = 12f; // degrees each of the two lower spine bones leans forward: always, more at the bottom of a pull, of a push
        const float PullAside = 0.15f, PullDown = 0.15f, PullUp = 0.04f;    // m the body goes after a hand that does not reach its handle: along the deck, down, up
        const float StepTime = 0.3f, StepLift = 0.07f;        // s and m of a step from one stance to the other
        const float WeightShift = 0.04f;        // m the hips go over one foot
        const float HandSlip = 0.3f;            // degrees the wheel turns from under the hands before the men are posed again close by: 5 mm

        class Hand
        {
            public CrewJoint upper, fore, hand;
            public Transform f1, f2, f3, t1, t2;
            public CrewFingers fingers;
            public Quaternion palmFrameInv;     // hand rotation = LookRotation(fingers, palm normal) * this
            public Vector3 dirLocal, palmLocal;
            public float l1, l2, side, slot;    // side: +1 his left hand, -1 his right one; slot: its place on a handle, m beyond the rim
            public int spoke;                   // whose handle it holds
            public Vector3 local, fromLocal;    // the held point in the wheel's space; where the hand came from
            public float moveT = -1f, moveDur, height, jitter, gap;
            public Vector3 miss;                // from the hand to its place on the handle
            public bool Moving => moveT >= 0f;
        }

        class Leg
        {
            public CrewJoint upper, lower, foot;
            public float l1, l2, side;
            public Vector3 at, from, to;        // where the foot stands (see Man.Stance); the step it is making
            public float stepT = -1f;
        }

        Transform wheel;
        ShipHull hull;
        ShipDamage damage;
        Man[] men = new Man[0];                 // abaft: port, starboard; a ship of the line also before the wheel: port, starboard
        bool made, tried;
        float radius, halfSpacing, wheelScale = 1f;
        Quaternion wheelWas;                    // when the men were posed last
        readonly CrewPace pace = new CrewPace(0);
        int level = Crew.Gone;                  // Crew.LevelAt
        readonly CrewShadows shadows = new CrewShadows();
        readonly CrewDeck deck = new CrewDeck();   // the men ride the ship on it between their poses

        /// <summary>Figures drawn now.</summary>
        public int MenShown { get { int n = 0; foreach (var m in men) if (m.figure.activeSelf) n++; return n; } }

        // the ship's directions this frame
        Vector3 bow, up, port;
        float axle;

        /// <summary>Metres between a hand that holds a handle and its place on it, the worst of all hands this frame:
        /// above a centimetre or two the arm does not reach (for checks).</summary>
        public float WorstGap { get; private set; }

        void LateUpdate()
        {
            if (Crew.Off) { if (level != Crew.Gone) HideAll(); return; }
            var cam = Camera.main;
            using var _ = PerfTimer.Measure("Helmsmen");
            Vector3 eye = cam != null ? cam.transform.position : transform.position;
            Tick(Time.deltaTime, cam != null && wheel != null ? (eye - wheel.position).magnitude : 0f, (eye - transform.position).magnitude,
                 Time.unscaledDeltaTime, wheel == null || Crew.Sees(cam, wheel.position, 4f));
        }

        /// <summary>One frame of all the men, seen from `far` metres, `shipFar` from the middle of the ship: that one decides how
        /// and whether they are shown, for all the crew alike (LateUpdate calls it; so does the editor's CrewPreview).
        /// `real`: s of the player's time, if the game's runs otherwise; `seen`: they are in the view.</summary>
        public void Tick(float dt, float far, float shipFar, float real = -1f, bool seen = true)
        {
            if (real < 0f) real = dt;
            if (!made)
            {
                if (tried || !Spawn()) { tried = true; enabled = false; return; }
                made = true;
                foreach (var m in men) deck.Take(transform, m.figure);
            }
            bool afloat = (damage == null || (!damage.Foundering && !damage.Exploded)) && Crew.SweepShow != Crew.Sweep.Nobody;
            shadows.Clear();
            level = Crew.LevelAt(shipFar, level);
            bool any = false, busy = Crew.SweepShow == Crew.Sweep.Fight;
            for (int i = 0; i < men.Length; i++)
            {
                var m = men[i];
                bool show = afloat && (damage == null || damage.Crew > i || !Application.isPlaying) && level != Crew.Gone;
                if (m.figure.activeSelf != show) { m.figure.SetActive(show); if (show) pace.Hidden(); }
                if (show) m.Detail(level, far);
                any |= show; busy |= m.Busy;
            }
            if (!any) { pace.Hidden(); WorstGap = 0f; shadows.Draw(default); return; }
            deck.Ride(transform);
            float slipped = Quaternion.Angle(wheel.localRotation, wheelWas);
            bool pose = pace.Due(dt, real, far, seen, busy || slipped > HandSlip, slipped > HandSlip, out float step, out bool renew);
            if (pose) Pose(step, renew);
            Matrix4x4 toWorld = transform.localToWorldMatrix, toShip = transform.worldToLocalMatrix;
            foreach (var m in men)
            {
                if (!m.figure.activeSelf) continue;
                if (pose) { if (far < CrewShadow.Within * 1.2f) m.CastShadow(toShip); else m.shadow.made = false; }   // not posed: he goes with the ship (CrewDeck)
                if (far < CrewShadow.Within) shadows.Add(toWorld, m.shadow);
            }
            shadows.Draw(new Bounds(wheel.position, Vector3.one * 10f));
        }

        void Pose(float dt, bool renew)
        {
            Frame();
            // how fast the port end of the wheel rises, degrees a second (the starboard end sinks as fast)
            Quaternion turned = wheel.localRotation * Quaternion.Inverse(wheelWas);
            wheelWas = wheel.localRotation;
            float rise = 0f;
            if (dt > 1e-5f && !renew)
            {
                var parent = wheel.parent != null ? wheel.parent.rotation : Quaternion.identity;
                Vector3 p = Quaternion.Inverse(parent) * port;
                rise = Vector3.Dot(parent * (turned * p - p), up) / dt * Mathf.Rad2Deg;
            }
            bool wheelGone = damage != null && damage.WheelDown;
            WorstGap = 0f;
            for (int i = 0; i < men.Length; i++)
            {
                var m = men[i];
                if (!m.figure.activeSelf) continue;
                if (renew) m.Renew();
                m.Pose(dt, rise * m.side * m.end, wheelGone);
                WorstGap = Mathf.Max(WorstGap, m.Gap);
            }
        }

        void Frame()
        {
            bow = transform.forward * (hull != null ? hull.bowSign : 1f); up = transform.up;
            port = -Vector3.Cross(up, bow).normalized;
            axle = radius + AxleAboveRim;
        }

        /// <summary>A point of spoke k's handle on the wheel with its middle at O, `beyond` metres past the rim, in HelmWheel's space.</summary>
        Vector3 HandlePoint(int k, float beyond, Vector3 O)
        {
            float b = (SpokeFirst + SpokeStep * k) * Mathf.Deg2Rad, r = (radius + beyond) / wheelScale;
            return new Vector3(Mathf.Cos(b) * r, Mathf.Sin(b) * r, wheel.InverseTransformPoint(O).z);
        }

        float Height(Vector3 world) => axle + Vector3.Dot(world - wheel.position, up);

        bool Spawn()
        {
            var helm = GetComponent<ShipHelmWheel>();
            wheel = helm != null ? helm.wheel : null;
            if (wheel == null) return false;
            hull = GetComponent<ShipHull>(); damage = GetComponent<ShipDamage>();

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
            wheelScale = Mathf.Max(Mathf.Abs(wheel.lossyScale.x), 1e-4f); wheelWas = wheel.localRotation;
            Frame();
            men = new Man[hull != null && hull.shipOfTheLine ? 4 : 2];
            for (int i = 0; i < men.Length; i++)
            {
                men[i] = new Man(this, i % 2 == 0 ? 1f : -1f, i < 2 ? 1f : -1f, Watch[i]);
                if (!men[i].Make()) { OnDestroy(); return false; }
            }
            Man first = men[0], second = men[1];
            string Build(Man m) => $"{m.who.name} x{m.scale:F2}, arm {m.left.l1:F2} + {m.left.l2:F2} m, leg {m.leftLeg.l1:F2} + {m.leftLeg.l2:F2} m";
            Debug.Log($"[Helmsman] {name}: wheel radius {radius:F2} m, wheels {halfSpacing:F2} m either side of the axle's middle, " +
                      $"{men.Length} men: {Build(first)}; {Build(second)}");
            return true;
        }

        void OnDisable() => HideAll();
        void HideAll() { level = Crew.Gone; foreach (var m in men) if (m != null && m.figure != null) m.figure.SetActive(false); pace.Hidden(); }
        void OnDestroy() { foreach (var m in men) if (m != null && m.figure != null) Destroy(m.figure); shadows.Destroy(); deck.Destroy(); }

        /// <summary>One of the men. He knows only his own wheel and the way to it: for the forward pair "bow" is the stern, the whole
        /// figure is that of the after pair turned about.</summary>
        class Man
        {
            readonly ShipHelmsman o;
            public readonly Figure who;
            public readonly float end;              // +1 he stands abaft the after wheel facing the bow, -1 before the forward one facing aft
            public readonly float side;             // +1 the wheel is on his right hand, -1 on his left (abaft: the port man, the starboard man)
            readonly float rest;                    // degrees he is turned to the axle when the wheel is still
            Vector3 O, bow, port;                   // the middle of his wheel; ahead and left as he faces it
            public GameObject figure;
            public float scale;
            public readonly Hand left = new Hand { side = 1f }, right = new Hand { side = -1f };
            public readonly Leg leftLeg = new Leg { side = 1f }, rightLeg = new Leg { side = -1f };
            public float Gap => Mathf.Max(left.gap, right.gap);

            Transform[] bones;
            CrewSkeleton skeleton;                  // the bones a pose turns, the fingers aside
            SkinnedMeshRenderer[] levels;           // most triangles first
            int[] copyOf; int step = -1, drawn = -1;   // which of them is drawn at each step of Crew.StepAt
            int level = -1;
            public readonly CrewShadow shadow = new CrewShadow();
            float ankleHeight;
            readonly Quaternion[] rest0 = new Quaternion[6];
            CrewJoint hips, spine, spine1, spine2, neck, head;
            CrewJoint[] trunk;                      // of these the first six of CrewMoves.Names
            CrewActor actor;                        // a live actor's trunk (MECHANICS.md M3.20): he stands idle at rest, goes up and down after the handle at work; null: an older figure
            Hand lastMoved;
            Quaternion modelRotInv;
            Vector3 anchor;                         // the point under his hips at sole height, in the figure's space

            // the work at the wheel
            float rate;                             // degrees a second the handles rise on his side
            bool working;
            float stillFor, effort, effortVel, onWheel = 1f;
            float reach = 1.2f, reachVel;           // m above the deck of the handle he holds, smoothed: his body goes with it
            float turn, turnVel, push, pushVel;
            Vector3 pull;                           // his body goes after his hands: m outboard, up, to the bow

            // looking about and shifting his weight: looks only, so a generator of its own, not the battle's
            readonly System.Random rng;
            float now, lookYaw, lookPitch, lookYawTo, lookPitchTo, lookYawVel, lookPitchVel, nextLook;
            float weight, weightTo, weightVel, nextShift, breath;

            Vector3 outb, face, lat;                // outboard on his side; where his body faces, and its left

            /// <summary>shipSide: +1 he stands to port, -1 to starboard.</summary>
            public Man(ShipHelmsman owner, float shipSide, float end, Figure who)
            {
                o = owner; this.who = who; this.end = end; side = shipSide * end;
                rest = end > 0f ? FaceRest : FaceRestFore; turn = rest;
                rng = new System.Random(owner.name.GetHashCode() + (shipSide > 0f ? 0 : 7919) + (end > 0f ? 0 : 3571));
                // the hand on the bow's side lies farther out on the handle
                left.slot = side > 0f ? SlotOuter : SlotInner; right.slot = side > 0f ? SlotInner : SlotOuter;
                breath = (float)rng.NextDouble() * 6f;
            }

            /// <summary>Where his wheel is this frame.</summary>
            public void Frame() { bow = o.bow * end; port = o.port * end; O = o.wheel.position - bow * o.halfSpacing; }

            float Rand(float a, float b) => Mathf.Lerp(a, b, (float)rng.NextDouble());

            public bool Busy => working || left.Moving || right.Moving || leftLeg.stepT >= 0f || rightLeg.stepT >= 0f;


            public void CastShadow(in Matrix4x4 toShip) => shadow.Shape(toShip, o.up, ankleHeight,
                Limb(leftLeg.upper, leftLeg.lower, leftLeg.foot), Limb(rightLeg.upper, rightLeg.lower, rightLeg.foot),
                Limb(left.upper, left.fore, left.hand), Limb(right.upper, right.fore, right.hand),
                head != null ? head.position : (left.upper.position + right.upper.position) * 0.5f + o.up * 0.12f);

            static CrewLimb Limb(CrewJoint from, CrewJoint mid, CrewJoint end) => new CrewLimb(from.position, mid.position, end.position);

            /// <summary>Long unseen: he takes the wheel as at the start, where its handles are now.</summary>
            public void Renew()
            {
                Frame();
                working = false; rate = 0f; stillFor = 0f; pull = Vector3.zero;
                left.miss = right.miss = Vector3.zero; left.moveT = right.moveT = -1f;
                leftLeg.at = Stance(leftLeg, false); rightLeg.at = Stance(rightLeg, false); leftLeg.stepT = rightLeg.stepT = -1f;
                FirstHold();
            }

            /// <summary>How he is posed (Crew.LevelAt) and which copy of him is drawn (Crew.StepAt). The shadow is not the figure's own: CrewShadow.</summary>
            public void Detail(int want, float far)
            {
                level = want; step = Crew.StepAt(far, step);
                int copy = copyOf[step];
                if (copy == drawn) return;
                drawn = copy;
                for (int i = 0; i < levels.Length; i++) levels[i].enabled = i == copy;
            }

            public void Pose(float dt, float rise, bool wheelGone)
            {
                Frame();
                now += dt;
                rate = Mathf.Lerp(rate, rise, 1f - Mathf.Exp(-dt / 0.08f));
                float speed = Mathf.Abs(rate);
                stillFor = speed < WorkTo ? stillFor + dt : 0f;
                if (wheelGone || stillFor > WorkLinger) working = false; else if (speed > WorkFrom) working = true;
                effort = Damp(effort, working ? 1f : 0f, ref effortVel, working ? 0.15f : 0.35f, dt);
                push = Damp(push, rate > 0f ? 1f : 0f, ref pushVel, 0.2f, dt);
                turn = Damp(turn, working ? FaceWork : rest, ref turnVel, 0.25f, dt);

                outb = port * side;
                float a = turn * Mathf.Deg2Rad;
                face = bow * Mathf.Cos(a) - outb * Mathf.Sin(a);
                lat = -Vector3.Cross(o.up, face).normalized;

                var rot = Quaternion.LookRotation(face, o.up) * modelRotInv;
                Vector3 stand = O - o.up * o.axle + outb * (o.radius + StandOut) - bow * StandBack;
                skeleton.Begin(stand - rot * (anchor * scale), rot);

                onWheel = Mathf.MoveTowards(onWheel, wheelGone ? 0f : 1f, dt / ArmsDownTime);
                float held = Mathf.Lerp(1.2f, (left.height + right.height) * 0.5f, onWheel);
                reach = Damp(reach, held, ref reachVel, Mathf.Lerp(0.25f, 0.09f, effort), dt);
                Vector3 miss = left.miss + right.miss;
                pull = pull * Mathf.Exp(-2f * dt) + new Vector3(Vector3.Dot(miss, outb), Vector3.Dot(miss, o.up), Vector3.Dot(miss, bow)) * (1f - Mathf.Exp(-30f * dt));
                var along = Vector2.ClampMagnitude(new Vector2(pull.x, pull.z), PullAside);
                pull = new Vector3(along.x, Mathf.Clamp(pull.y, -PullDown, PullUp), along.y);
                Walk(leftLeg, rightLeg, dt); Walk(rightLeg, leftLeg, dt);
                Body(dt, stand);
                Step(right, left, dt); Step(left, right, dt);
                skeleton.Write();
            }

            static float Damp(float v, float to, ref float vel, float time, float dt) =>
                dt > 1e-5f ? Mathf.SmoothDamp(v, to, ref vel, time, Mathf.Infinity, dt) : v;

            // -------------------------------------------------------------- the body: feet, hips, spine, head

            /// <summary>Where a foot belongs in a stance: x outboard, y to the bow from the middle of his body (m), z the way its
            /// toes point, degrees from the bow to the axle. At work the foot nearer the stern is forward and the other one back:
            /// a lunge to the wheel.</summary>
            Vector3 Stance(Leg leg, bool work)
            {
                bool lead = leg.side != side;       // the port man's right foot, the starboard man's left
                float f = work ? FaceWork : rest, a = f * Mathf.Deg2Rad, s = lead ? -1f : 1f;
                float fore = work ? (lead ? 0.20f : -0.24f) : (lead ? 0.03f : -0.03f), aside = (work && !lead ? 0.15f : 0.11f) * s;
                float toes = work ? (lead ? 4f : 32f) : 12f;
                return new Vector3(Mathf.Cos(a) * aside - Mathf.Sin(a) * fore, Mathf.Cos(a) * fore + Mathf.Sin(a) * aside, f - toes * s);
            }

            void Walk(Leg leg, Leg other, float dt)
            {
                Vector3 want = Stance(leg, working);
                if (leg.stepT < 0f && other.stepT < 0f && (want - leg.at).sqrMagnitude > 1e-4f) { leg.from = leg.at; leg.to = want; leg.stepT = 0f; }
                if (leg.stepT < 0f) return;
                leg.stepT += dt / StepTime;
                leg.at = Vector3.Lerp(leg.from, leg.to, Mathf.SmoothStep(0f, 1f, leg.stepT));
                if (leg.stepT >= 1f) leg.stepT = -1f;
            }

            void Plant(Leg leg, Vector3 stand, Vector3 ankleBind, Quaternion footBind)
            {
                float lift = leg.stepT < 0f ? 0f : StepLift * Mathf.Sin(Mathf.PI * Mathf.Clamp01(leg.stepT));
                Vector3 ankle = stand + outb * leg.at.x + bow * leg.at.y + o.up * (Vector3.Dot(ankleBind - stand, o.up) + lift);
                var toTheToes = Quaternion.AngleAxis((leg.at.z - turn) * side, o.up);       // from the way his body faces
                Vector3 hip = leg.upper.position;
                TwoBone(hip, ankle, leg.l1, leg.l2, toTheToes * face + lat * (leg.side * 0.2f), out Vector3 knee, out Vector3 end);
                leg.upper.rotation = Quaternion.FromToRotation(leg.lower.position - leg.upper.position, knee - hip) * leg.upper.rotation;
                leg.lower.rotation = Quaternion.FromToRotation(leg.foot.position - leg.lower.position, end - leg.lower.position) * leg.lower.rotation;
                leg.foot.rotation = toTheToes * footBind;
            }

            void Body(float dt, Vector3 stand)
            {
                // from foot to foot: every 6-14 s he puts his weight on the other leg, or stands square
                if (now >= nextShift)
                {
                    double r = rng.NextDouble();
                    weightTo = r < 0.4 ? -1f : r < 0.8 ? 1f : 0f;
                    if (Mathf.Approximately(weightTo, weight)) weightTo = -weightTo;
                    nextShift = now + Rand(6f, 14f);
                }
                weight = Damp(weight, working ? 0f : weightTo, ref weightVel, working ? 0.2f : 1.1f, dt);
                // looking about: over the bow most of the time, to a side of it with the shoulders following, down at the compass,
                // up at the sails, at his mate; at work his eyes are on the wheel
                float ahead = -side * turn;         // the bow, degrees to the right of the way his body faces
                if (now >= nextLook)
                {
                    double r = rng.NextDouble(); float sideways = rng.NextDouble() < 0.5 ? -1f : 1f;
                    if (r < 0.4) { lookYawTo = 0f; lookPitchTo = 0f; }
                    else if (r < 0.65) { lookYawTo = sideways * Rand(20f, 50f); lookPitchTo = 0f; }
                    else if (r < 0.8) { lookYawTo = side * 14f; lookPitchTo = -22f; }
                    else if (r < 0.9) { lookYawTo = 0f; lookPitchTo = 16f; }
                    else { lookYawTo = side * 80f; lookPitchTo = 0f; }
                    nextLook = now + Rand(2.5f, 7f);
                }
                lookYaw = Damp(lookYaw, working ? ahead * 0.3f : Mathf.Clamp(ahead + lookYawTo, -75f, 75f), ref lookYawVel, working ? 0.25f : 0.55f, dt);
                lookPitch = Damp(lookPitch, working ? -4f : lookPitchTo, ref lookPitchVel, 0.4f, dt);
                breath += dt * Mathf.Lerp(1.55f, 3f, effort);

                // the handle at his belt: he is down in the lunge; at his head: stretched after it
                float low = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.3f, 0.82f, reach)) * Mathf.Lerp(0.35f, 1f, effort);
                float high = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.35f, 1.7f, reach)) * effort;

                // the feet stand; the hips go down, over a foot, round; the legs follow
                Vector3 lAnkle = leftLeg.foot.position, rAnkle = rightLeg.foot.position;
                Quaternion lFoot = leftLeg.foot.rotation, rFoot = rightLeg.foot.rotation;
                float bend = 1f;                    // the share of the trunk's pose that is the code's own
                if (actor != null)
                {
                    actor.Play(CrewMoves.Get(working ? "haul" : "idle"));
                    if (working) actor.Lead(0.08f + 0.5f * low, dt); else actor.Tick(dt, dt);
                    var facing = Quaternion.LookRotation(face, o.up); var back = Quaternion.Inverse(facing);
                    // the smith at his bellows goes down further than a man at a wheel: a part of it, and the head stays up
                    float all = Mathf.Lerp(1f, 0.4f, effort), heads = Mathf.Lerp(1f, 0.1f, effort);
                    for (int i = 0; i < trunk.Length; i++) rest0[i] = trunk[i].rotation;
                    hips.position += facing * actor.hips * (all * ((leftLeg.l1 + leftLeg.l2) * 0.7f));
                    for (int i = 0; i < trunk.Length; i++) trunk[i].rotation = facing * Quaternion.Slerp(Quaternion.identity, actor.turns[i], i < 4 ? all : heads) * back * rest0[i];
                    bend = 0.5f * effort;
                }
                float sink = KneesBent + (KneesWork * effort + Squat * low) * bend + 0.012f * Mathf.Abs(weight);
                // a pull takes his seat back, against the handle; a push starts with the hips under it
                float fore = Mathf.Lerp(-0.07f, 0.03f, push) * low + 0.05f * high;
                hips.position += lat * (WeightShift * weight) - o.up * sink + face * fore + outb * pull.x + o.up * pull.y + bow * pull.z;
                hips.rotation = Quaternion.AngleAxis(3f * weight + lookYaw * 0.08f, o.up) * Quaternion.AngleAxis(-2.5f * weight, face) * hips.rotation;
                Plant(leftLeg, stand, lAnkle, lFoot); Plant(rightLeg, stand, rAnkle, rFoot);

                // spine: against the heel, to the wheel (more to a low handle), round with the look, breathing
                float lean = (Lean + Mathf.Lerp(LeanPull, LeanPush, push) * low - 1.5f * high) * bend;
                var upright = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(o.up, Vector3.up), Balance);
                var forward = Quaternion.AngleAxis(lean, -lat);
                var levelled = Quaternion.AngleAxis(2.5f * weight, face);             // the shoulders stay level over tilted hips
                if (spine != null) spine.rotation = Quaternion.AngleAxis(lookYaw * 0.1f, o.up) * forward * levelled * upright * spine.rotation;
                if (spine1 != null) spine1.rotation = forward * spine1.rotation;
                if (spine2 != null) spine2.rotation = Quaternion.AngleAxis(lookYaw * 0.17f, o.up) * Quaternion.AngleAxis(0.7f * Mathf.Sin(breath), lat) * spine2.rotation;
                if (level >= Crew.Coarse) return;                                      // a few pixels: the head goes with the back
                float chin = lookPitch + (bend > 0f ? (lean - Lean) * 1.1f : -14f * low * effort);                         // bent over, he keeps his head up
                if (neck != null) neck.rotation = Quaternion.AngleAxis(lookYaw * 0.25f, o.up) * Quaternion.AngleAxis(chin * 0.4f, lat) * neck.rotation;
                if (head != null)
                {
                    float drift = (Mathf.PerlinNoise(now * 0.13f, 20.3f + (o.GetInstanceID() & 255) + side * 11f + end * 5f) - 0.5f) * 10f;
                    head.rotation = Quaternion.AngleAxis(lookYaw * 0.4f + drift, o.up) * Quaternion.AngleAxis(chin * 0.6f, lat) * head.rotation;
                }
            }

            // -------------------------------------------------------------- the hands on the handles

            void Step(Hand h, Hand other, float dt)
            {
                Vector3 held = o.wheel.TransformPoint(h.local);
                Vector3 G = held; float grip = 1f;
                if (!h.Moving)
                {
                    float height = o.Height(held);
                    bool reachable = Vector3.Dot(held - O, outb) > 0f;
                    float lo = working ? WorkLow + h.jitter : HoldLow, hi = working ? WorkHigh - h.jitter : HoldHigh;
                    bool past = !reachable || height > hi || height < lo;
                    bool late = !reachable || height > hi + HoldLate || height < lo - HoldLate;
                    float dur = Mathf.Clamp(0.25f / Mathf.Max(Mathf.Abs(rate) * Mathf.Deg2Rad * o.radius, 0.3f), MoveFast, MoveSlow);
                    int next = -1;
                    if (late || (past && !other.Moving)) next = working ? ChooseWork(h, other, dur) : Choose(h, other, false);
                    // at rest, both on one handle and another in reach: one hand goes over to it, the hands taking turns
                    else if (!working && h.spoke == other.spoke && !other.Moving && lastMoved != h) next = Choose(h, other, true);
                    if (next >= 0)
                    {
                        h.fromLocal = h.local; h.spoke = next; h.local = o.HandlePoint(next, h.slot, O);
                        h.moveT = 0f; h.moveDur = dur; h.jitter = Rand(0f, 0.08f); lastMoved = h;
                    }
                }
                if (h.Moving)
                {
                    h.moveT += dt / h.moveDur;
                    G = o.wheel.TransformPoint(h.local);
                    if (h.moveT >= 1f) h.moveT = -1f;
                    else
                    {
                        float k = Mathf.SmoothStep(0f, 1f, h.moveT), arc = Mathf.Sin(Mathf.PI * k);
                        G = Vector3.Lerp(o.wheel.TransformPoint(h.fromLocal), G, k) - bow * (Mathf.Lerp(MoveLift, MoveLiftWork, effort) * arc);
                        grip = 1f - 0.85f * arc;
                    }
                }
                h.height = o.Height(G);
                Reach(h, G, grip);
            }

            /// <summary>The next handle while the wheel goes over, or -1: the one with the longest way to go through his reach when
            /// the hand gets to it (the highest if the handles go down on his side, the lowest if up); the other hand's if it is
            /// nearly as good.</summary>
            int ChooseWork(Hand h, Hand other, float dur)
            {
                int best = -1; float bestScore = float.NegativeInfinity;
                for (int k = 0; k < Spokes; k++)
                {
                    if (k == h.spoke) continue;
                    Vector3 p = o.wheel.TransformPoint(o.HandlePoint(k, h.slot, O)) - O;
                    float x = Vector3.Dot(p, outb), y = Vector3.Dot(p, o.up);
                    float then = Mathf.Atan2(y, x) + rate * dur * Mathf.Deg2Rad, r = Mathf.Sqrt(x * x + y * y);
                    if (Mathf.Cos(then) <= 0.3f) continue;
                    float height = o.axle + r * Mathf.Sin(then);
                    if (height < WorkLow - 0.04f || height > WorkHigh + 0.04f) continue;
                    float score = (rate < 0f ? height : -height) + (k == other.spoke ? 0.3f : 0f);
                    if (score > bestScore) { bestScore = score; best = k; }
                }
                return best;
            }

            /// <summary>Another handle for this hand at rest, or -1. freeOnly: only one the other hand does not hold, already well
            /// in reach. Otherwise any handle in the hold range, a free one first; the other hand's handle is shared.</summary>
            int Choose(Hand h, Hand other, bool freeOnly)
            {
                int best = -1; float bestScore = float.NegativeInfinity;
                for (int k = 0; k < Spokes; k++)
                {
                    if (k == h.spoke) continue;
                    Vector3 p = o.wheel.TransformPoint(o.HandlePoint(k, h.slot, O));
                    if (Vector3.Dot(p - O, outb) <= 0f) continue;
                    float height = o.Height(p);
                    bool grab = height >= GrabLow && height <= GrabHigh, free = k != other.spoke;
                    if (freeOnly ? !(grab && free) : height < HoldLow || height > HoldHigh) continue;
                    float score = (free ? 10f : 0f) + (grab ? 5f : 0f) - Mathf.Abs(height - (GrabLow + GrabHigh) * 0.5f) * 2f;
                    if (score > bestScore) { bestScore = score; best = k; }
                }
                return best;
            }

            /// <summary>Puts the arm of this hand on the handle at G (or hangs it by his side while the wheel is shot away).</summary>
            void Reach(Hand h, Vector3 G, float grip)
            {
                Vector3 up = o.up;
                Vector3 along = G - O; along = (along - bow * Vector3.Dot(along, bow)).normalized;   // the handle points out from the axle
                Vector3 S = h.upper.position;
                Vector3 d = (G - S).normalized * 0.5f + bow * 0.5f;                // the hand: forward, square to the handle
                d = (d - along * Vector3.Dot(d, along)).normalized;
                Vector3 N = Vector3.Cross(along, d).normalized;
                if (Vector3.Dot(N, up) > 0f) N = -N;                               // palm down on the handle
                Vector3 onHandle = G - d * GripAlong - N * GripOff;
                Vector3 hanging = S - up * ((h.l1 + h.l2) * 0.96f) + lat * (h.side * 0.07f) + face * 0.05f;
                Vector3 W = Vector3.Lerp(hanging, onHandle, onWheel);
                Vector3 pole = lat * (h.side * 0.9f) - face * 0.25f - up;          // elbows down and out, never into the body
                TwoBone(S, W, h.l1, h.l2, pole, out Vector3 E, out Vector3 end);
                h.miss = W - end; h.gap = h.Moving ? 0f : h.miss.magnitude;       // the body starts after a hand already on its way
                h.upper.rotation = Quaternion.FromToRotation(h.fore.position - h.upper.position, E - S) * h.upper.rotation;
                h.fore.rotation = Quaternion.FromToRotation(h.hand.position - h.fore.position, end - h.fore.position) * h.fore.rotation;

                if (level >= Crew.Middle) return;                                  // far off the hand goes on from the forearm, the fingers stay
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
                h.fingers.Close(close);
            }

            /// <summary>Two bones from a toward t, the middle joint on the pole's side: the joint and the end really reached.</summary>
            static void TwoBone(Vector3 a, Vector3 t, float l1, float l2, Vector3 pole, out Vector3 mid, out Vector3 end)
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

            // -------------------------------------------------------------- making the figure

            public bool Make()
            {
                var prefab = Resources.Load<GameObject>(who.Prefab); var material = Resources.Load<Material>(who.Material); var hair = Resources.Load<Material>(who.Prefab + "_Hair_Mat");
                if (prefab == null) { Debug.LogWarning($"[Helmsman] {o.name}: no figure at Resources/{who.Prefab}"); return false; }
                Frame();
                figure = new GameObject(o.name + " helmsman (" + (side * end > 0f ? "port" : "starboard") + (end > 0f ? ")" : ", fore)"));
                var body = Instantiate(prefab, figure.transform, false);
                foreach (var animator in body.GetComponentsInChildren<Animator>()) animator.enabled = false;
                levels = body.GetComponentsInChildren<SkinnedMeshRenderer>();
                System.Array.Sort(levels, (a, b) => b.sharedMesh.vertexCount.CompareTo(a.sharedMesh.vertexCount));
                foreach (var r in levels)
                {
                    if (material != null && hair != null && r.sharedMesh.subMeshCount > 1) r.sharedMaterials = new[] { material, hair };
                    else if (material != null) r.sharedMaterial = material;
                    r.updateWhenOffscreen = false; r.skinnedMotionVectors = false;
                    r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                }

                copyOf = CrewRig.Skin(levels);

                bones = body.GetComponentsInChildren<Transform>();
                Transform crown = Bone("HeadTop_End"), lToe = Bone("LeftToeBase"), rToe = Bone("RightToeBase");
                skeleton = new CrewSkeleton(figure.transform);
                hips = Joint("Hips"); spine = Joint("Spine"); spine1 = Joint("Spine1"); spine2 = Joint("Spine2"); neck = Joint("Neck"); head = Joint("Head");
                if (!ArmBones(left, "Left") || !ArmBones(right, "Right") || !LegBones(leftLeg, "Left") || !LegBones(rightLeg, "Right")
                    || hips == null || crown == null || lToe == null || rToe == null)
                {
                    Debug.LogWarning($"[Helmsman] {o.name}: {who.name} has no Mixamo skeleton (mixamorig:Hips, ...Arm, ...ForeArm, ...Hand, ...UpLeg, ...Leg, ...Foot)");
                    return false;
                }

                // the figure's own up, forward and size, measured from its bones as it stands in the file
                Vector3 upBind = crown.position - hips.position;
                scale = who.height / upBind.magnitude; upBind.Normalize();
                Vector3 rightBind = (right.upper.position - left.upper.position).normalized;
                Vector3 forwardBind = Vector3.Cross(rightBind, upBind).normalized;
                modelRotInv = Quaternion.Inverse(Quaternion.LookRotation(forwardBind, upBind));
                trunk = new[] { hips, spine, spine1, spine2, neck, head };
                if (Bone("LeftHandPinky1") != null && Bone("LeftShoulder") != null && System.Array.IndexOf(trunk, null) < 0 && CrewMoves.Get("idle") != null && CrewMoves.Get("haul") != null)
                { actor = new CrewActor(); actor.Play(CrewMoves.Get("idle"), Rand(0f, 9f)); }
                Vector3 toes = (lToe.position + rToe.position) * 0.5f;
                anchor = hips.position - upBind * (Vector3.Dot(hips.position - toes, upBind) + who.sole / scale);
                foreach (var h in new[] { left, right })
                {
                    h.l1 = (h.fore.position - h.upper.position).magnitude * scale;
                    h.l2 = (h.hand.position - h.fore.position).magnitude * scale;
                    string which = h == left ? "Left" : "Right";
                    CrewRig.Palm(h.fore.position, h.hand.position, h.f1, Bone(which + "HandPinky1"), forwardBind, h == left ? 1f : -1f, out Vector3 fingers, out Vector3 palm);
                    h.palmLocal = Quaternion.Inverse(h.hand.rotation) * palm;
                    h.dirLocal = Quaternion.Inverse(h.hand.rotation) * fingers;
                    h.palmFrameInv = Quaternion.Inverse(Quaternion.LookRotation(h.dirLocal, h.palmLocal));
                    CrewRig.Together(h.hand.rotation * h.palmLocal, h.f1, h.f2, Bone(which + "HandMiddle1"), Bone(which + "HandMiddle2"), Bone(which + "HandRing1"), Bone(which + "HandRing2"), Bone(which + "HandPinky1"), Bone(which + "HandPinky2"));
                    h.fingers = new CrewFingers(h.hand.bone, h.dirLocal, h.palmLocal, h.f1, h.f2, h.f3, h.t1, h.t2,
                        Bone(which + "HandMiddle1"), Bone(which + "HandMiddle2"), Bone(which + "HandMiddle3"), Bone(which + "HandRing1"), Bone(which + "HandRing2"), Bone(which + "HandRing3"),
                        Bone(which + "HandPinky1"), Bone(which + "HandPinky2"), Bone(which + "HandPinky3"));   // none of them on the older figures
                }
                foreach (var leg in new[] { leftLeg, rightLeg })
                {
                    leg.l1 = (leg.lower.position - leg.upper.position).magnitude * scale;
                    leg.l2 = (leg.foot.position - leg.lower.position).magnitude * scale;
                    leg.at = Stance(leg, false);
                }
                ankleHeight = Vector3.Dot((leftLeg.foot.position + rightLeg.foot.position) * 0.5f - toes, upBind) * scale + who.sole;
                skeleton.Scale(scale);
                nextLook = Rand(2f, 6f); nextShift = Rand(3f, 9f);

                FirstHold();
                return true;
            }

            /// <summary>A handle each if two are in reach, else both on the one.</summary>
            void FirstHold()
            {
                outb = port * side;
                right.spoke = -1; left.spoke = -1;
                right.spoke = Mathf.Max(Choose(right, left, false), 0); right.local = o.HandlePoint(right.spoke, right.slot, O);
                int second = Choose(left, right, false);
                left.spoke = second >= 0 && o.Height(o.wheel.TransformPoint(o.HandlePoint(second, left.slot, O))) >= GrabLow ? second : right.spoke;
                left.local = o.HandlePoint(left.spoke, left.slot, O);
                right.height = left.height = 1.2f;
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

            bool ArmBones(Hand h, string which)
            {
                h.upper = Joint(which + "Arm"); h.fore = Joint(which + "ForeArm"); h.hand = Joint(which + "Hand");
                foreach (var finger in new[] { "Index", "Middle" })
                {
                    h.f1 = Bone(which + "Hand" + finger + "1");
                    if (h.f1 == null) continue;
                    h.f2 = Bone(which + "Hand" + finger + "2"); h.f3 = Bone(which + "Hand" + finger + "3");
                    break;
                }
                h.t1 = Bone(which + "HandThumb1"); h.t2 = Bone(which + "HandThumb2");
                return h.upper != null && h.fore != null && h.hand != null;
            }

            bool LegBones(Leg leg, string which)
            {
                leg.upper = Joint(which + "UpLeg"); leg.lower = Joint(which + "Leg"); leg.foot = Joint(which + "Foot");
                return leg.upper != null && leg.lower != null && leg.foot != null;
            }
        }
    }
}
