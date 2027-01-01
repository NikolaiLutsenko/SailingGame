using System;
using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The seamen at the ropes of the sails (MECHANICS.md M3.19): one a side at every mast with square sails, two on a ship of
    /// the line. They work while the canvas of their mast is seen to go out or come in (ShipSails.CanvasMoves): the rope is
    /// taken off its pin; sail being set, it is hauled down with the body's weight, fleet after fleet; sail being taken in,
    /// hand over hand; a second man of a side pays out against the first; then it is made fast with turns round the pin. Else
    /// they stand by it, each his own way. Their places are found on the ship's model in the editor (SailRopeLeads.Hand).
    /// Looks only: nothing reads it, the arena (Looks.Off) never makes the figures. Added by ShipSails, any ship.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public class ShipSailCrews : MonoBehaviour
    {
        const float Loosen = 0.9f, Fasten = 2.2f;   // s to take the rope off its pin, and to make it fast
        const float Linger = 0.35f;                 // s after the canvas stops before he does
        const float RopeThick = 0.013f;

        /// <summary>Figures drawn now.</summary>
        public int MenShown { get { int n = 0; foreach (var m in men) if (m.rig.Shown) n++; return n; } }
        public int Count => men.Count;
        /// <summary>For the editor's CrewPreview: the place of man k.</summary>
        public CrewPlace PlaceOf(int k) => men[k].place;
        public float WorstGap { get; private set; }
        public string WorstWho { get; private set; }

        readonly List<Man> men = new List<Man>();
        readonly CrewShadows shadows = new CrewShadows();
        readonly CrewDeck deck = new CrewDeck();   // the men ride the ship on it between their poses
        float reach, missed, missedReal;           // m from the ship's middle to her farthest man and round him; s out of the view, the game's and the player's
        CrewGear gear;
        ShipSails sails;
        ShipMasts masts;
        ShipDamage damage;
        int[] mastOfSail, moves;
        bool made, tried;
        int level = Crew.Gone;
        bool away;   // nobody is shown, and they are hidden
        Func<int, int> fromSails;

        void LateUpdate()
        {
            if (Crew.Off) { if (level != Crew.Gone) HideAll(); return; }
            var cam = Camera.main;
            if (cam == null) return;
            using var _ = PerfTimer.Measure("SailCrews");
            if (made && !away && Crew.Sees(cam, transform.position, reach))
            {
                Array.Clear(moves, 0, moves.Length);
                for (int i = 0; i < mastOfSail.Length; i++)
                {
                    int d = mastOfSail[i] >= 0 ? sails.CanvasMoves(i) : 0;
                    if (d != 0 && moves[mastOfSail[i]] <= 0) moves[mastOfSail[i]] = d;
                }
            }
            fromSails ??= m => moves[m];
            Tick(Time.deltaTime, cam.transform.position, fromSails, Time.unscaledDeltaTime, cam);
        }

        /// <summary>One frame of all the men, seen from `eye`. source: is the canvas of this mast set (1), taken in (-1), still (0).</summary>
        public void Tick(float dt, Vector3 eye, Func<int, int> source, float real = -1f, Camera view = null)
        {
            if (real < 0f) real = dt;
            if (!made)
            {
                if (tried || !Spawn()) { tried = true; enabled = false; return; }
                made = true;
                reach = 0f;
                foreach (var m in men) { reach = Mathf.Max(reach, m.lead.at.magnitude); deck.Take(transform, m.rig.figure); }
                reach += 10f;
            }
            float shipFar = (eye - transform.position).magnitude;
            level = Crew.LevelAt(shipFar, level); Crew.Look(view);
            bool afloat = (damage == null || (!damage.Foundering && !damage.Exploded)) && Crew.SweepShow != Crew.Sweep.Nobody;
            gear.Clear(); shadows.Clear(); WorstGap = 0f;
            if (!afloat || level == Crew.Gone)
            {
                // too far, or she is lost: the men are hidden once, and nothing of them is gone through until that changes (#257)
                if (!away) { away = true; foreach (var m in men) m.Hide(); gear.Draw(default, Crew.AsObjects); shadows.Draw(default); }
                return;
            }
            away = false;
            deck.Ride(transform);
            // the whole ship out of the view: her men go with her and nothing else is done (#257); the time is owed to them
            if (view != null && !Crew.Sees(view, transform.position, reach)) { missed += dt; missedReal += real; return; }
            dt += missed; real += missedReal; missed = missedReal = 0f;
            Matrix4x4 toWorld = transform.localToWorldMatrix, toShip = transform.worldToLocalMatrix;
            float slow = sails != null ? Mathf.Clamp(sails.CrewTimeScale, 1f, 1.6f) : 1f;
            for (int i = 0; i < men.Count; i++)
            {
                var m = men[i];
                // the last hands left are at the wheel
                if (!afloat || level == Crew.Gone || (Application.isPlaying && damage != null && damage.Crew <= i + 4)) { m.Hide(); continue; }
                m.Frame(toWorld, transform.rotation);
                bool down = masts.IsDown(m.lead.mast);
                int go = Crew.SweepShow == Crew.Sweep.Fight ? 1 : down ? 0 : source(m.lead.mast);
                if (dt > 0f) m.Order(go, dt, down);
                float far = (eye - m.place.O).magnitude;
                bool pose = m.pace.Due(dt, real, far, Crew.Sees(view, m.place.O + m.place.up, 2.5f), m.Busy, false, out float step, out bool renew);
                if (renew) m.Renew();
                if (pose)
                {
                    m.Act(step, slow);
                    if (far < CrewShadow.Within * 1.2f) m.rig.Shadow(m.shadow, toShip, m.place.up); else m.shadow.made = false;
                    if (m.gap > WorstGap) { WorstGap = m.gap; WorstWho = m.rig.figure.name + " " + m.Doing; }
                }
                m.rig.Shown = true; m.rig.Detail(level, far);
                if (shipFar < Crew.GearWithin && !down) m.EmitRope(gear);
                if (far < CrewShadow.Within) shadows.Add(toWorld, m.shadow);
            }
            var bounds = new Bounds(transform.position + transform.up * 10f, Vector3.one * 70f);
            gear.Draw(bounds, Crew.AsObjects); shadows.Draw(bounds);
        }

        bool Spawn()
        {
            sails = GetComponent<ShipSails>(); masts = GetComponent<ShipMasts>(); damage = GetComponent<ShipDamage>();
            var leads = SailRopeLeads.Of(GetComponent<ShipHull>(), sails);
            if (masts == null || leads?.hands == null || leads.hands.Length == 0)
            {
                Debug.LogWarning($"[SailCrews] {name}: no places for men at the sails' ropes: run SailingGame → Find Sail Rope Leads");
                return false;
            }
            moves = new int[masts.masts.Length];
            mastOfSail = new int[sails.sails.Length];
            for (int i = 0; i < mastOfSail.Length; i++)
            {
                // as ShipDamage: a jib or a staysail belongs to the mast its head is at
                var s = sails.sails[i];
                Vector3 p = s.kind == ShipSails.SailKind.Square ? (s.p0 + s.p1) * 0.5f : s.p1;
                float z = transform.InverseTransformPoint(s.frame != null ? s.frame.TransformPoint(p) : transform.TransformPoint(p)).z, near = float.MaxValue;
                mastOfSail[i] = -1;
                foreach (var h in leads.hands)
                {
                    float d = Mathf.Abs(transform.InverseTransformPoint(masts.masts[h.mast].pivot.position).z - z);
                    if (d < near) { near = d; mastOfSail[i] = h.mast; }
                }
            }
            foreach (var h in leads.hands)
            {
                var m = Man.Make(h, men.Count, name);
                if (m == null) { Remove(); return false; }
                men.Add(m);
            }
            gear = new CrewGear();
            Debug.Log($"[SailCrews] {name}: {men.Count} men at the sails' ropes");
            return true;
        }

        void HideAll() { level = Crew.Gone; away = true; foreach (var m in men) m.Hide(); if (gear != null) gear.Hide(); }
        void OnDisable() => HideAll();
        void OnDestroy() => Remove();
        /// <summary>Takes the figures away (the editor's preview calls it: there is no OnDestroy there).</summary>
        public void Remove() { foreach (var m in men) m.rig.Destroy(); men.Clear(); if (gear != null) gear.Destroy(); shadows.Destroy(); deck.Destroy(); }

        // ============================================================================================ one man

        enum Job { Stand, Loosen, Work, Fasten }

        class Man : CrewBody
        {
            public SailRopeLeads.Hand lead;
            public readonly CrewPlace place = new CrewPlace();
            public CrewPace pace;
            Vector3 outLocal, rightLocal;       // the ship's space: to the pin, and to his right as he faces it
            Vector3 pin, up1, up2;              // his place's space: where the rope is made fast, the fairlead, the block
            Job job;
            float jobT, still, lag, waited;     // s in this job; s the canvas has stood still; his delay, and how much of it is over
            int way;                            // 1 the sail is being set, -1 taken in
            float cycle, period = 1.4f;         // the haul: 0..1, and its s

            // the rope of this pose: through his hands from the top down
            readonly Vector3[] held = new Vector3[2];
            int holds;
            bool onDeck;                        // its tail lies on the deck, not in a coil on the pin

            // nothing to do
            int act, stand;
            float actUntil, actStart, actA, idleYaw;

            public bool Busy => job != Job.Stand;
            public string Doing => job + (way > 0 ? " set" : " in");

            public static Man Make(SailRopeLeads.Hand lead, int number, string ship)
            {
                var m = new Man { lead = lead, side = 1f, rng = new System.Random(ship.GetHashCode() * 31 + number * 6133), pace = new CrewPace(number) };
                var who = CrewCast.Rope(number + (ship.GetHashCode() & 7)); m.armsOut = who.armsOut;
                m.rig = CrewCast.Make(who, $"sailhand {ship} {number} (mast {lead.mast}, side {lead.side})", m.rng);
                if (m.rig == null) return null;
                Vector3 ahead = lead.pin - lead.at; ahead.y = 0f;
                float d = ahead.magnitude;
                m.outLocal = ahead / d; m.rightLocal = Vector3.Cross(Vector3.up, m.outLocal);
                m.pin = new Vector3(0f, lead.pin.y - lead.at.y, d);
                m.up1 = m.Mine(lead.fairlead); m.up2 = m.Mine(lead.block);
                m.breath = m.Rand(0f, 6f); m.nextShift = m.Rand(2f, 9f); m.deep = m.Rand(0.85f, 1.2f); m.bend = m.Rand(0.85f, 1.2f);
                m.lag = m.Rand(0f, 0.4f); m.period = m.Rand(1.25f, 1.6f); m.stand = m.rng.Next(3); m.actUntil = m.Rand(0f, 6f);
                return m;
            }

            Vector3 Mine(Vector3 p) { p -= lead.at; return new Vector3(Vector3.Dot(p, rightLocal), p.y, Vector3.Dot(p, outLocal)); }

            public void Frame(in Matrix4x4 toWorld, Quaternion ship)
            {
                place.O = toWorld.MultiplyPoint3x4(lead.at); place.ShipRot = ship;
                place.up = ship * Vector3.up; place.outw = ship * outLocal; place.right = ship * rightLocal;
            }

            public void Hide() { rig.Shown = false; pace.Hidden(); }

            /// <summary>What the canvas of his mast does now: he starts, changes, makes fast.</summary>
            public void Order(int go, float dt, bool mastDown)
            {
                jobT += dt;
                still = go == 0 ? still + dt : 0f;
                if (mastDown) { if (job != Job.Stand) Turn(Job.Stand); return; }
                switch (job)
                {
                    case Job.Stand:
                        waited = go == 0 ? 0f : waited + dt;
                        if (waited > lag) { way = go; waited = 0f; Turn(Job.Loosen); }
                        break;
                    case Job.Loosen:
                        if (go != 0) way = go;
                        if (jobT > Loosen) { cycle = Rand(0f, 0.2f); Turn(Job.Work); }
                        break;
                    case Job.Work:
                        if (go != 0) way = go;
                        else if (still > Linger + lag) Turn(Job.Fasten);
                        break;
                    case Job.Fasten:
                        if (go != 0) { way = go; Turn(Job.Work); }
                        else if (jobT > Fasten)
                        {
                            Turn(Job.Stand);
                            act = 0; stand = rng.Next(3); actStart = now; actUntil = now + Rand(1.5f, 5f); idleYaw = Rand(-25f, 25f);
                            lag = Rand(0f, 0.4f); period = Rand(1.25f, 1.6f);
                        }
                        break;
                }
            }

            void Turn(Job to) { job = to; jobT = 0f; }

            static float Ease(float a, float b, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, x));

            public void Act(float dt, float slow)
            {
                var t = new CrewTarget { wide = 0.13f, gunHand = CrewHand.Hang, farHand = CrewHand.Hang, look = new Vector3(0f, 1.5f, 30f) };
                holds = 0;
                onDeck = job == Job.Work || (job == Job.Loosen && jobT > 0.5f * Loosen) || (job == Job.Fasten && jobT < 0.8f * Fasten);
                if (job == Job.Work)
                {
                    cycle += dt / (period * slow * (way > 0 ? 1f : 0.72f));
                    cycle -= Mathf.Floor(cycle);
                    if (lead.eases) PayOut(ref t); else if (way > 0) Haul(ref t); else HandOverHand(ref t);
                }
                else if (job == Job.Stand) Idle(ref t);
                else Turns(ref t);
                t.drop *= deep; t.lean *= bend;
                Pose(place, dt, ref t);
            }

            Vector3 RopeAt(float high) => new Vector3(0f, high, Mathf.Min(pin.z - 0.08f, 0.36f));

            /// <summary>A hand round the rope `high` m above the deck, before his chest.</summary>
            CrewHand On(float high, bool right, float snap = 0.05f) =>
                CrewHand.On(RopeAt(high), Vector3.up, new Vector3(right ? -1f : 1f, 0f, 0f), 1f, snap);

            void Holds(float high)
            {
                if (holds < 2) held[holds++] = RopeAt(high);
                if (holds == 2 && held[1].y > held[0].y) (held[0], held[1]) = (held[1], held[0]);
            }

            /// <summary>Sail being set: both hands high, down with all his weight; then one hand after the other up for a new hold.</summary>
            void Haul(ref CrewTarget t)
            {
                float top = rig.stature - 0.15f, down = 0.58f, apart = 0.25f;
                float pull = Ease(0f, 0.5f, cycle), first = Ease(0.54f, 0.74f, cycle), second = Ease(0.76f, 0.96f, cycle);
                float a = top - down * (pull - first), b = top - apart - down * (pull - second);
                float body = pull - Ease(0.6f, 0.95f, cycle);
                t.drop = 0.03f + 0.24f * body; t.lean = 1f + 15f * body; t.lunge = 0.22f; t.wide = 0.14f;
                t.spot = new Vector2(0f, -0.06f * body); t.work = "haul"; t.workAt = 0.45f * body;
                t.farHand = On(a, true); t.gunHand = On(b, false);
                // off the rope, on the way up
                if (cycle > 0.54f && cycle < 0.74f) { t.farHand.p.z -= 0.05f; t.farHand.curl = 0.4f; } else Holds(a);
                if (cycle > 0.76f && cycle < 0.96f) { t.gunHand.p.z -= 0.05f; t.gunHand.curl = 0.4f; } else Holds(b);
                t.look = new Vector3(0f, Mathf.Lerp(6f, 2.2f, body), 3f);   // up along the rope
            }

            /// <summary>Sail being taken in: light quick pulls, one hand and then the other; one of them always holds.</summary>
            void HandOverHand(ref CrewTarget t)
            {
                float top = rig.shoulderHeight + 0.14f, down = 0.5f;
                t.work = "haul"; t.workAt = 0.10f + 0.10f * Mathf.Sin(cycle * Mathf.PI * 4f);
                t.drop = 0.07f; t.lean = 7f; t.lunge = 0.18f; t.twist = 9f * Mathf.Sin(cycle * Mathf.PI * 2f); t.wide = 0.14f;
                for (int h = 0; h < 2; h++)
                {
                    float u = (cycle + 0.5f * h) % 1f;
                    bool off = u > 0.56f;
                    float high = top - down * (off ? 1f - Ease(0.56f, 1f, u) : u / 0.56f);
                    var hand = On(high, h == 0);
                    if (off) { hand.p.z -= 0.07f * Mathf.Sin(Mathf.PI * (u - 0.56f) / 0.44f); hand.curl = 0.4f; } else Holds(high);
                    if (h == 0) t.farHand = hand; else t.gunHand = hand;
                }
                t.look = new Vector3(0f, 5f, 3f);
            }

            /// <summary>The rope is let up slowly through his hands, a turn of it still on the pin, his weight back against it.</summary>
            void PayOut(ref CrewTarget t)
            {
                float rise = Ease(0f, 0.7f, cycle) - Ease(0.75f, 1f, cycle);
                float a = rig.shoulderHeight - 0.16f + 0.2f * rise, b = pin.y + 0.1f + 0.1f * (1f - rise);
                t.work = "heave"; t.workAt = 0.42f + 0.16f * rise;     // thrown back against it
                t.drop = 0.10f; t.lean = -4f + 4f * rise; t.lunge = 0.26f; t.wide = 0.15f; t.spot = new Vector2(0f, -0.05f);
                t.gunHand = On(a, false, 0.07f); t.farHand = On(b, true, 0.07f);
                Holds(a); Holds(b);
                t.look = new Vector3(0f, 7f, 4f);
            }

            /// <summary>At the pin: one hand keeps the strain, the other takes the turns off or lays them on, over and under.</summary>
            void Turns(ref CrewTarget t)
            {
                float w = jobT * (job == Job.Loosen ? -8.5f : 7f), hold = rig.shoulderHeight - 0.12f;
                t.drop = 0.05f; t.lean = 13f; t.lunge = 0.1f;
                t.gunHand = On(hold, false, 0.08f); Holds(hold);
                t.farHand = CrewHand.At(pin + new Vector3(0.10f * Mathf.Sin(w), 0.03f + 0.09f * Mathf.Sin(2f * w), -0.13f), 0.85f, 0.05f).Turned(new Vector3(0.35f, -0.25f, 1f), new Vector3(0.7f, -0.6f, 0f));
                t.look = pin;
            }

            // ------------------------------------------------------------ nothing to do

            static readonly int[] Acts = { 0, 0, 1, 2, 3, 4, 5, 6, 7 };
            static readonly float[] ActMin = { 5f, 3f, 2f, 5f, 5f, 5f, 4f, 5f }, ActMax = { 12f, 6f, 3f, 10f, 9f, 12f, 8f, 11f };

            void Idle(ref CrewTarget t)
            {
                if (now >= actUntil)
                {
                    int n = act;
                    for (int tries = 0; tries < 6 && n == act; tries++) n = Acts[rng.Next(Acts.Length)];
                    act = n; actStart = now; actUntil = now + Rand(ActMin[n], ActMax[n]); actA = Rand(-1f, 1f);
                    if (n == 0) { stand = rng.Next(3); idleYaw = Rand(-45f, 45f); }
                }
                float a = now - actStart;
                t.calm = true; t.wide = 0.12f; t.yaw = idleYaw; t.drop = 0.02f;
                t.look = Glance(place, By(t, this, 0f, 1.5f, 20f));
                switch (act)
                {
                    case 1:   // looks aloft, a hand over his eyes
                        t.lean = -4f; t.look = new Vector3(actA * 5f, 14f, 6f + 2f * Mathf.Sin(a * 0.4f));
                        t.farHand = CrewHand.At(By(t, this, 0.13f, rig.stature - 0.12f, 0.17f), 0.1f, 0.2f).Own().Turned(new Vector3(1f, 0.1f, 0.15f), new Vector3(0f, -1f, -0.4f));
                        break;
                    case 2:   // wipes his brow
                        t.lean = 4f;
                        t.farHand = CrewHand.At(By(t, this, 0.12f + 0.05f * Mathf.Sin(a * 4f), rig.stature - 0.14f, 0.16f), 0.25f, 0.12f).Own().Turned(new Vector3(1f, 0.25f, -0.1f), Vector3.back);
                        break;
                    case 3:   // arms folded
                        t.lean = -2f;
                        t.gunHand = CrewHand.At(By(t, this, 0.05f, rig.shoulderHeight - 0.23f, 0.22f), 0.6f, 0.3f).Own().Turned(new Vector3(1f, 0.2f, -0.25f), Vector3.back, true);
                        t.farHand = CrewHand.At(By(t, this, -0.05f, rig.shoulderHeight - 0.27f, 0.27f), 0.6f, 0.3f).Own().Turned(new Vector3(1f, 0.1f, -0.35f), Vector3.back, true);
                        break;
                    case 4:   // sees to the coil on the pin
                    {
                        t.yaw = 0f; t.lean = 12f; t.drop = 0.04f; t.look = pin;
                        float tug = Mathf.Sin(a * 2.2f);
                        t.gunHand = CrewHand.At(pin + new Vector3(-0.08f, -0.06f + 0.03f * tug, -0.12f), 0.6f, 0.15f).Turned(new Vector3(0.3f, -0.2f, 1f), new Vector3(0.8f, -0.5f, 0f));
                        t.farHand = CrewHand.At(pin + new Vector3(0.09f, -0.20f - 0.05f * tug, -0.12f), 0.6f, 0.15f).Turned(new Vector3(0.3f, -0.2f, 1f), new Vector3(0.8f, -0.5f, 0f));
                        break;
                    }
                    case 5:   // turns his back on it and looks along the deck
                        t.yaw = actA > 0f ? 70f + 70f * actA : -70f + 70f * actA;
                        t.look = Glance(place, By(t, this, 4f * Mathf.Sin(a * 0.3f), 1.5f, 15f));
                        Behind(this, ref t);
                        break;
                    case 6:   // a hand on the rope, feels its strain and looks up it
                        t.yaw = 0f; t.lean = 3f; t.look = new Vector3(0f, 8f, 4f);
                        t.gunHand = CrewHand.On(Standing(1.42f), Vector3.up, Vector3.right, 0.9f, 0.2f);
                        break;
                    case 7:   // hands on his hips
                        t.lean = 1f; t.yaw = idleYaw + 30f * actA;
                        t.gunHand = CrewHand.At(By(t, this, -0.21f, rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                        t.farHand = CrewHand.At(By(t, this, 0.21f, rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                        break;
                    default:
                        if (Lively && stand != 0) { }   // as the actor stands
                        else if (stand == 0) Behind(this, ref t);
                        else if (stand == 1)
                        {
                            // hands on his hips
                            t.drop = 0.04f; t.lean = 4f;
                            t.gunHand = CrewHand.At(By(t, this, -0.21f, rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                            t.farHand = CrewHand.At(By(t, this, 0.21f, rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                        }
                        else t.lean = 2f;
                        break;
                }
            }

            /// <summary>The rope made fast, so high above the deck.</summary>
            Vector3 Standing(float high) => Vector3.Lerp(pin, up1, Mathf.Clamp01((high - pin.y) / Mathf.Max(up1.y - pin.y, 0.1f)));

            // ------------------------------------------------------------ the rope

            public void EmitRope(CrewGear g)
            {
                void Line(Vector3 a, Vector3 b) => g.Rod(place.W(a), place.W(b), RopeThick, CrewGear.Hemp);
                Line(up2, up1);
                Vector3 from = up1;
                for (int i = 0; i < holds; i++) { Line(from, held[i]); from = held[i]; }
                if (job != Job.Work || lead.eases) { Line(from, pin); from = pin; }
                if (onDeck)
                {
                    // the tail runs down to a loose heap by his foot
                    var heap = new Vector3(0.30f, 0.03f, Mathf.Min(0.22f, pin.z - 0.2f));
                    Line(from, heap);
                    g.Rope(CrewGear.Shape.Heap, place, heap);
                    return;
                }
                g.Rope(CrewGear.Shape.Hank, place, pin);   // a coil hung on the pin
            }
        }
    }
}
