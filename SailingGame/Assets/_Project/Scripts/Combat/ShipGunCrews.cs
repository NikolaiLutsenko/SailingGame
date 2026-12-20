using System;
using System.Collections.Generic;
using SailingGame.Core;
using SailingGame.Ship;
using UnityEngine;
using static SailingGame.Ship.CrewBody;
using Gear = SailingGame.Ship.CrewGear;
using HandT = SailingGame.Ship.CrewHand;
using Target = SailingGame.Ship.CrewTarget;

namespace SailingGame.Combat
{
    /// <summary>Where a gun is in its cycle, for those who show its crew.</summary>
    public struct GunCycle
    {
        public float sinceShot;     // s since it went off (infinity: not yet)
        public float left;          // s until it is loaded again (0: loaded)
        public float firesIn;       // s until it goes off in the broadside ordered (NaN: no order)
        public float backMetres;    // m it stands in from its place in the port
        public bool served;         // whole and manned
        public bool engaged;        // its side fights: the whole crew is at it
    }

    /// <summary>
    /// The gun crews on the open decks (MECHANICS.md M3.17): a gun captain, a sponger and a loader at every gun the sky can
    /// see; nobody on the closed decks, where nobody would see them. What they do comes from the gun's own cycle
    /// (ShipCannons: shot, reload, run-out), so a slowed reload slows them: at the shot they flinch; the captain stops the
    /// vent, the sponger takes the staff off the deck and sponges, the loader puts in the cartridge, it is rammed, then the
    /// shot; in the last seconds of the reload two haul the side tackles pull by pull with the gun's own steps while the
    /// captain shoves the carriage; then they stand clear, the captain with the lanyard. Every man has his own lag, size
    /// and habits, so no two crews move alike; the pulls and the flinch are together because the gun makes them so.
    /// No animation clips: the bones are posed here (CrewRig), so many times a second and only in the camera's view (#236);
    /// between, a man keeps his pose and rides the ship. The feet step after the place a man is wanted at.
    /// Looks only: nothing reads it, the arena (Looks.Off) never makes the figures.
    /// Added by ShipCannons. Works for any ship: all sizes are measured from the gun.
    /// </summary>
    [DefaultExecutionOrder(150)]   // after ShipCannons has moved the guns
    public class ShipGunCrews : MonoBehaviour
    {
        const float EngagedLinger = 40f;        // s the captains of a side stay at their guns, lanyard in hand, after its last shot or reload
        const float Flinch = 0.9f;              // s after the shot before the work starts
        const float SightTime = 1.7f;           // s the captain sights along the barrel when the gun is out
        const float Brace = 0.3f;               // s before the shot the men know it comes ("Fire!")
        const float SameLevel = 1.0f;           // m: guns of one deck differ in height by the sheer, less than this

        /// <summary>What a man of this role (0 captain, 1 sponger, 2 loader) does with nothing to do, instead of his own choice
        /// (the editor's CrewPreview); null in the game.</summary>
        public static Func<int, int> ShowAct;

        /// <summary>Figures drawn now.</summary>
        public int MenShown { get { int n = 0; foreach (var st in stations) foreach (var m in st.men) if (m.rig.Shown) n++; return n; } }

        ShipCannons cannons;
        ShipDamage damage;
        Transform ship;
        readonly List<Station> stations = new List<Station>();
        readonly float[] engagedUntil = new float[2];
        Func<int, GunCycle> fromGuns;
        Gear gear;
        bool made, tried;
        int level = Crew.Gone;                  // Crew.LevelAt: how all of them are shown
        float runOut = 2.6f;

        /// <summary>Metres between a hand that holds something and its place on it, the worst of all hands this frame (for checks).</summary>
        public float WorstGap { get; private set; }
        /// <summary>Whose hand that is: the gun and the man (0 captain, 1 sponger, 2 loader).</summary>
        public string WorstWho => worstGun < 0 ? null : $"gun {worstGun} ({worstL:F1} m) man {worstMan}";   // written out only when asked (#250: was a string a frame)
        int worstGun = -1, worstMan; float worstL;
        public int StationCount => stations.Count;
        public int StationGun(int k) => stations[k].gun;
        public float StationLength(int k) => stations[k].L;
        public Vector3 StationPoint(int k, Vector3 local) => stations[k].W(local);
        public Vector3 StationDir(int k, Vector3 local) => stations[k].Dir(local);

        void LateUpdate()
        {
            if (Crew.Off) { if (level != Crew.Gone) HideAll(); return; }
            var cam = Camera.main;
            if (cam == null) return;
            using var _ = PerfTimer.Measure("GunCrews");
            fromGuns ??= FromGuns;
            // the same for every gun this frame: asked once, not gun by gun (#250)
            timeNow = Time.time; lost = damage != null && (damage.Foundering || damage.Exploded);
            Tick(Time.deltaTime, cam.transform.position, fromGuns, Time.unscaledDeltaTime, cam);
        }

        void HideAll() { level = Crew.Gone; away = true; foreach (var st in stations) st.Show(false); if (gear != null) gear.Hide(); }
        bool away;   // too far for any man to be shown, and they are hidden: nothing of them is gone through (#257)

        GunCycle FromGuns(int i)
        {
            var c = new GunCycle
            {
                sinceShot = cannons.SinceShot(i), left = cannons.CrewLeft(i), firesIn = cannons.FiresIn(i), backMetres = cannons.BackMetres(i),
                served = !cannons.IsDestroyed(i) && cannons.IsManned(i) && !lost,
            };
            var side = cannons.cannons[i].side;
            int s = (int)side;
            if (c.left > 0f || !float.IsNaN(c.firesIn)) engagedUntil[s] = timeNow + EngagedLinger;
            // a shot nobody saw (the ship was out of the view, no gun was asked): the side is in the fight at least so long after it
            else if (c.sinceShot < EngagedLinger) engagedUntil[s] = Mathf.Max(engagedUntil[s], timeNow + EngagedLinger - c.sinceShot);
            c.engaged = timeNow < engagedUntil[s];
            if (Crew.SweepShow == Crew.Sweep.Nobody) c.served = false;
            else if (Crew.SweepShow == Crew.Sweep.Fight) c.engaged = side == Broadside.Starboard;
            return c;
        }
        float timeNow; bool lost;   // this frame's Time.time; she founders or has blown up (LateUpdate, #250)

        readonly CrewShadows shadows = new CrewShadows();
        readonly CrewDeck deck = new CrewDeck();   // the men ride the ship on it between their poses
        float reach, missed, missedReal;           // m from the ship's middle to her farthest man and round him; s out of the view, the game's and the player's
        Matrix4x4 toWorld, toLocal; Quaternion shipRot;   // the ship this frame

        void ShipNow() { toWorld = ship.localToWorldMatrix; toLocal = ship.worldToLocalMatrix; shipRot = ship.rotation; }

        /// <summary>One frame of all the crews, seen from `eye` (LateUpdate calls it; so does the editor's CrewPreview).
        /// `real`: s of the player's time, if the game's runs otherwise; `view`: who is out of it is not posed.</summary>
        public void Tick(float dt, Vector3 eye, Func<int, GunCycle> source, float real = -1f, Camera view = null)
        {
            if (real < 0f) real = dt;
            if (!made)
            {
                if (tried || !Spawn()) { tried = true; enabled = false; return; }
                made = true;
                ShipNow(); reach = 0f;
                foreach (var st in stations)
                {
                    st.Frame(); reach = Mathf.Max(reach, (st.O - ship.position).magnitude);
                    foreach (var m in st.men) deck.Take(ship, m.rig.figure);
                }
                reach += 10f;
            }
            WorstGap = 0f;
            ShipNow();
            gear.Clear(); shadows.Clear();
            Bounds bounds = default; bool any = false;
            float shipFar = (eye - ship.position).magnitude;
            level = Crew.LevelAt(shipFar, level);
            if (level == Crew.Gone)
            {
                // a ship this far: her men are hidden once, and no gun is asked anything until she is near again
                if (!away) { away = true; foreach (var st in stations) st.Show(false); gear.Draw(default, Crew.AsObjects); shadows.Draw(default); }
                return;
            }
            away = false;
            deck.Ride(ship);
            // the whole ship out of the view: her men go with her and nothing else is done (#257); the time is owed to them
            if (view != null && !Crew.Sees(view, ship.position, reach)) { missed += dt; missedReal += real; return; }
            dt += missed; real += missedReal; missed = missedReal = 0f;
            foreach (var st in stations)
            {
                st.Frame();
                float far = (eye - st.O).magnitude;
                st.Tick(dt, real, far, Crew.Sees(view, st.O + st.up, 5f), source(st.gun), runOut);
                if (st.gap > WorstGap) { WorstGap = st.gap; worstGun = st.gun; worstL = st.L; worstMan = st.gapMan; }
                if (!st.shown) continue;
                if (shipFar < Crew.GearWithin) st.EmitGear(gear);
                if (far < CrewShadow.Within) foreach (var m in st.men) shadows.Add(toWorld, m.shadow);
                if (!any) { bounds = new Bounds(st.O, Vector3.zero); any = true; } else bounds.Encapsulate(st.O);
            }
            if (any) bounds.Expand(8f);
            gear.Draw(bounds, Crew.AsObjects); shadows.Draw(bounds);
        }

        bool Spawn()
        {
            cannons = GetComponent<ShipCannons>();
            if (cannons == null || cannons.cannons == null) return false;
            damage = GetComponentInParent<ShipDamage>();
            var hull = GetComponentInParent<ShipHull>();
            ship = hull != null ? hull.transform : transform;
            runOut = cannons.runOutTime;
            ShipNow();
            int closed = 0, odd = 0, under = 0;
            // build_ship.py: the full gun stands on the weather deck, the lite one on the closed decks. A gun of another make:
            // nobody knows what deck it is on, no crew
            FindRoofs();
            var open = new List<(int gun, MeshFilter mf, Vector3 at)>();
            var lite = new List<(int gun, MeshFilter mf, Vector3 at)>();
            for (int i = 0; i < cannons.cannons.Length; i++)
            {
                var c = cannons.cannons[i];
                if (c == null || c.pivot == null || c.gun == null || c.side == Broadside.Other) continue;
                var mf = c.gun.GetComponentInChildren<MeshFilter>(true);
                if (mf == null || mf.sharedMesh == null) continue;
                string mesh = mf.sharedMesh.name;
                if (mesh.Contains("Lite")) { lite.Add((i, mf, ship.InverseTransformPoint(c.pivot.position))); continue; }
                if (!mesh.Contains("Cannon")) { odd++; continue; }
                open.Add((i, mf, ship.InverseTransformPoint(c.pivot.position)));
            }
            // Every gun of the weather deck has its men (the user, 2026-12-18). Where something is close overhead - a gangway
            // over the waist's guns, the boats on their beams - they are a little shorter and keep the staff down: the room
            // over each gun is measured on the ship's own meshes.
            foreach (var g in open)
            {
                var st = Station.Make(this, g.gun, cannons.cannons[g.gun], g.mf);
                if (st == null) { odd++; continue; }
                stations.Add(st);
                if (st.lowDeck) under++;
            }
            // The lite gun stands on the closed decks - and on the gangways over a well, whose deck the generator took for
            // far below (the Trinidad's eight guns beside her boats; the user, 2026-12-18). Those are in the open: guns of
            // the same row as the weather deck's (the same length, the same level but for the sheer) with the sky over them.
            // (The decks inside the hull are not in the meshes, so the sky alone does not tell.)
            int full = stations.Count;
            foreach (var g in lite)
            {
                var c = cannons.cannons[g.gun];
                bool mate = false;
                for (int k = 0; k < full && !mate; k++)
                {
                    var o = stations[k]; var oc = cannons.cannons[o.gun];
                    mate = !o.lowDeck && oc.side == c.side && Mathf.Abs(o.L - c.length) < 0.06f && Mathf.Abs(ship.InverseTransformPoint(oc.pivot.position).y - g.at.y) < SameLevel;
                }
                if (!mate || !float.IsInfinity(Headroom(g.at - Vector3.up * 0.5f))) { closed++; continue; }
                var st = Station.Make(this, g.gun, c, g.mf);
                if (st == null) { odd++; continue; }
                if (st.lowDeck) { st.Destroy(); closed++; continue; }
                stations.Add(st);
            }
            SpreadOut();
            float least = float.PositiveInfinity; foreach (var st in stations) least = Mathf.Min(least, st.room);
            Debug.Log($"[GunCrews] {name}: room overhead measured on {roofs.Count / 3} flat faces, the least {least:F2} m");
            roofs = null;
            if (stations.Count == 0)
            {
                Debug.Log($"[GunCrews] {name}: no guns on open decks ({closed} on closed decks, {odd} of an unknown make): no crews");
                return false;
            }
            gear = new Gear();
            int men = 0; foreach (var st in stations) men += st.men.Length;
            var a = stations[0];
            Debug.Log($"[GunCrews] {name}: {stations.Count} guns on open decks get crews, {under} of them with little room overhead ({closed} on closed decks: nobody), {men} figures; " +
                      $"first gun {a.L:F2} m long, bore {a.H:F2} m above the deck, carriage {a.wC * 2f:F2} m wide, men {a.men[0].rig.stature:F2}-m tall");
            return true;
        }

        const float Elbows = 0.58f;             // m from man to man, so that they do not stand one in another

        /// <summary>The places of all the men, moved apart where the guns stand close or the two sides meet.</summary>
        void SpreadOut()
        {
            var men = new List<(Station st, Man m)>();
            foreach (var st in stations) foreach (var m in st.men) men.Add((st, m));
            for (int round = 0; round < 30; round++)
            {
                bool moved = false;
                for (int a = 0; a < men.Count; a++)
                    for (int b = a + 1; b < men.Count; b++)
                    {
                        Vector3 d = men[b].st.OnShip(men[b].st.Place(men[b].m)) - men[a].st.OnShip(men[a].st.Place(men[a].m));
                        float far = d.magnitude;
                        if (far >= Elbows) continue;
                        Vector3 by = (far > 0.01f ? d / far : Vector3.forward) * ((Elbows - far) * 0.5f + 0.005f);
                        men[a].st.Nudge(men[a].m, -by); men[b].st.Nudge(men[b].m, by);
                        moved = true;
                    }
                if (!moved) break;
            }
            foreach (var (st, m) in men) m.home = m.claim = st.OnShip(st.Place(m));
        }

        // ---------------------------------------------------------------- the room overhead

        List<Vector3> roofs;   // the ship's faces that lie flat, three corners each, the ship's space
        const float RoofFrom = 1.1f, RoofTo = 3f;   // m over the deck: lower is the gun and the deck's own things, higher nobody reaches
        const float StandTall = 1.95f;              // m of room a man of any size stands and stands the staff up in

        void FindRoofs()
        {
            roofs = new List<Vector3>();
            var verts = new List<Vector3>(); var tris = new List<int>();
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>(false))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null || !mesh.isReadable || mf.name.Contains("_LOD") || mf.GetComponentInParent<ShipCannons>() != null && mf.sharedMesh.name.Contains("Cannon")) continue;
                var r = mf.GetComponent<MeshRenderer>();
                if (r == null || !r.enabled) continue;
                mesh.GetVertices(verts);
                Matrix4x4 m = ship.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    mesh.GetTriangles(tris, sub);
                    for (int k = 0; k + 2 < tris.Count; k += 3)
                    {
                        Vector3 a = m.MultiplyPoint3x4(verts[tris[k]]), b = m.MultiplyPoint3x4(verts[tris[k + 1]]), c = m.MultiplyPoint3x4(verts[tris[k + 2]]);
                        Vector3 n = Vector3.Cross(b - a, c - a);
                        float len = n.magnitude;
                        if (len < 0.02f || Mathf.Abs(n.y) < 0.8f * len) continue;   // a sliver, or not flat
                        roofs.Add(a); roofs.Add(b); roofs.Add(c);
                    }
                }
            }
        }

        /// <summary>Metres of room over a point of the deck (the ship's space); infinity: the sky.</summary>
        float Headroom(Vector3 p)
        {
            float room = float.PositiveInfinity;
            if (roofs == null) return room;
            for (int k = 0; k + 2 < roofs.Count; k += 3)
            {
                Vector3 a = roofs[k], b = roofs[k + 1], c = roofs[k + 2];
                if ((a.x < p.x && b.x < p.x && c.x < p.x) || (a.x > p.x && b.x > p.x && c.x > p.x) || (a.z < p.z && b.z < p.z && c.z < p.z) || (a.z > p.z && b.z > p.z && c.z > p.z)) continue;
                float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
                if (Mathf.Abs(d) < 1e-6f) continue;
                float u = ((b.z - c.z) * (p.x - c.x) + (c.x - b.x) * (p.z - c.z)) / d, v = ((c.z - a.z) * (p.x - c.x) + (a.x - c.x) * (p.z - c.z)) / d;
                if (u < 0f || v < 0f || u + v > 1f) continue;
                float h = u * a.y + v * b.y + (1f - u - v) * c.y - p.y;
                if (h > RoofFrom && h < RoofTo && h < room) room = h;
            }
            return room;
        }

        /// <summary>Every place the men of the guns stand at or walk over, the ship's space: nobody else's place is there
        /// (Editor/SailRopeLeadsBuilder). Makes the crews if there are none yet; Clear takes them away again.</summary>
        public List<Vector3> Ground()
        {
            var list = new List<Vector3>();
            if (!made) { if (!Spawn()) return list; made = true; }
            foreach (var st in stations) st.AddGround(list, cannons.RunIn(st.gun));
            return list;
        }

        public void Clear() { OnDestroy(); stations.Clear(); made = false; }

        void OnDisable() => HideAll();
        void OnDestroy() { foreach (var st in stations) st.Destroy(); if (gear != null) gear.Destroy(); shadows.Destroy(); deck.Destroy(); }

        // ============================================================================================ what a man is told

        enum Phase { Ready, Fire, Work, RunOut }

        struct Clock
        {
            public Phase phase;
            public float w;                     // Work: 0..1 of the time between the flinch and the run-out
            public float runU;                  // RunOut: 0..1
            public float fireT;                 // Fire: s since the shot
            public float readyT;                // Ready: s the gun has been ready
            public float pre;                   // s until the shot that is ordered (infinity: none)
            public bool engaged;
        }

        // ============================================================================================ a gun and its men

        class Station : CrewPlace
        {
            ShipGunCrews o;
            public int gun;
            public float L, H, rb, rm, wC, rear;   // m: breech to muzzle, bore above the deck, breech and muzzle radius, half the carriage's width, the carriage abaft the breech
            float zWall, zLoad, zStay;          // m out from the breech's place: the side's inner face, where the muzzle men stand, where the tackle men do
            Vector3 deckLocal, outLocal, rightLocal;   // the ship's space
            public Man[] men;                   // captain, sponger, loader
            public bool shown;
            public bool lowDeck;                // something close overhead: shorter men, nothing held high
            public float room;                  // m of room over the deck here
            public float gap; public int gapMan;
            System.Random rng;
            float lag, early, warp = 1f, readyT = 100f, lastSince = float.PositiveInfinity;
            CrewPace pace;

            // the gun now
            float bz, mz;                       // where the breech and the muzzle are, m out from the breech's place
            GunCycle cycle;

            // the gear
            float staffK, staffKVel, staffLen, depth, bore;
            Vector3 staffA, staffU;             // the staff's head and the way to its other end
            Vector3 lanyardEnd, lanyardHand; float lanyardW;
            readonly Vector3[] fallA = new Vector3[2], fallB = new Vector3[2];
            readonly float[] fallW = new float[2];
            Vector3 carried; float carriedR; int carriedKind = -1;   // 0 the cartridge, 1 the shot

            public static Station Make(ShipGunCrews o, int gun, Cannon c, MeshFilter mf)
            {
                var ship = o.ship;
                Vector3 outL = ship.InverseTransformDirection(c.pivot.forward); outL.y = 0f;
                if (outL.sqrMagnitude < 0.25f) return null;
                outL.Normalize();
                float inboard = o.cannons.RestBack(gun);   // the gun run out stands this far in from the model's place
                Vector3 breech = ship.InverseTransformPoint(c.pivot.position) - outL * inboard;
                Vector3 rightL = Vector3.Cross(Vector3.up, outL);
                // the gun's mesh in the ship's space: the trucks stand on the deck, the cheeks are the carriage's width
                Bounds b = mf.sharedMesh.bounds;
                float low = float.PositiveInfinity, wide = 0f, rear = 0f;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((k & 1) == 0 ? -1f : 1f, (k & 2) == 0 ? -1f : 1f, (k & 4) == 0 ? -1f : 1f));
                    Vector3 p = ship.InverseTransformPoint(mf.transform.TransformPoint(corner)) - breech;
                    low = Mathf.Min(low, p.y); wide = Mathf.Max(wide, Mathf.Abs(Vector3.Dot(p, rightL))); rear = Mathf.Max(rear, -Vector3.Dot(p, outL));
                }
                float H = -low;
                if (H < 0.25f || H > 1.4f || c.length < 1f) return null;
                var st = new Station
                {
                    o = o, gun = gun, L = c.length, H = H, deckLocal = breech - Vector3.up * H, outLocal = outL, rightLocal = rightL,
                    rm = c.muzzleRadius > 0.03f ? c.muzzleRadius : 0.07f * c.length, rb = 0.105f * c.length, wC = Mathf.Clamp(wide, 0.28f, 0.75f), rear = Mathf.Clamp(rear, 0.1f, 0.9f),
                    rng = new System.Random(o.name.GetHashCode() * 31 + gun * 7919),
                };
                st.zWall = st.L - ShipCannons.GeneratedMuzzleOut + inboard - ShipCannons.SideThick;
                st.zLoad = Mathf.Min(st.L - o.cannons.RunIn(gun) - 0.12f, st.zWall - 0.42f);
                st.zStay = Mathf.Min(0.1f, st.zWall - 0.8f);
                st.bore = st.L - 0.3f; st.staffLen = st.bore + 0.75f;
                // the room over the places the men stand at: by the breech on both sides, by the muzzle run in
                float side0 = st.wC + 0.5f;
                st.room = Mathf.Min(o.Headroom(st.deckLocal + st.rightLocal * side0), o.Headroom(st.deckLocal - st.rightLocal * side0),
                                    Mathf.Min(o.Headroom(st.deckLocal + st.outLocal * st.zLoad + st.rightLocal * (st.rm + 0.4f)), o.Headroom(st.deckLocal + st.outLocal * st.zLoad - st.rightLocal * (st.rm + 0.4f))));
                st.lowDeck = st.room < StandTall;
                st.lag = (float)st.rng.NextDouble() * 0.45f; st.pace = new CrewPace(gun);
                // the captain and the loader on one side of the gun, the sponger on the other: which, by chance
                float side = st.rng.NextDouble() < 0.5 ? 1f : -1f;
                string who = "gunner " + (c.name ?? gun.ToString());
                st.men = new[]
                {
                    Man.Make(st, 0, side, "Gunner", who + " (captain)"),
                    Man.Make(st, 1, -side, st.rng.NextDouble() < 0.5 ? "Gunner" : "Topman", who + " (sponger)"),
                    Man.Make(st, 2, side, st.rng.NextDouble() < 0.5 ? "Gunner" : "Topman", who + " (loader)"),
                };
                foreach (var m in st.men) if (m == null) { st.Destroy(); return null; }
                st.Frame();
                st.StaffAt(0f, 0f);
                return st;
            }

            public float Rand(float a, float b) => Mathf.Lerp(a, b, (float)rng.NextDouble());
            public int Pick(int n) => rng.Next(n);

            public void Frame()
            {
                O = o.toWorld.MultiplyPoint3x4(deckLocal); up = o.shipRot * Vector3.up;
                ShipRot = o.shipRot; outw = o.shipRot * outLocal; right = o.shipRot * rightLocal;
            }


            public void Show(bool on) { shown = on; if (!on) { pace.Hidden(); menOn = false; } if (!on && men != null) foreach (var m in men) if (m != null) m.rig.Shown = false; }
            bool menOn;   // all three figures are switched on: Unity is not asked again every frame (#250)
            public void Destroy() { if (men != null) foreach (var m in men) if (m != null) m.rig.Destroy(); }

            public void Tick(float dt, float real, float far, bool seen, GunCycle c, float runOut)
            {
                bool show = c.served && o.level != Crew.Gone;
                if (!show) { if (shown) Show(false); gap = 0f; pace.Hidden(); return; }
                shown = true;
                cycle = c;
                bz = -c.backMetres; mz = bz + L;

                // close by every frame while the gun itself moves under their hands (CrewPace)
                bool busy = c.left > 0f || !float.IsNaN(c.firesIn) || c.sinceShot < 2f || (Crew.SweepShow == Crew.Sweep.Fight && c.engaged);
                bool moves = c.sinceShot < 1.5f || (c.left > 0f && c.left < runOut + 0.2f);
                bool pose = pace.Due(dt, real, far, seen, busy, moves, out float step, out bool renew);
                if (renew) foreach (var m in men) m.Renew();

                if (pose)
                {
                    if (c.left <= 0f) readyT += step; else readyT = 0f;
                    if (c.sinceShot < lastSince)
                    {
                        // every reload this crew has its own start, pace and rest at the end
                        foreach (var m in men) m.NewShot();
                        lag = Rand(0f, 1.1f); early = Rand(0f, 0.15f); warp = Rand(0.85f, 1.2f);
                    }
                    lastSince = c.sinceShot;
                    carriedKind = -1; fallW[0] = fallW[1] = 0f; lanyardW = 0f;
                    gap = 0f;
                }
                for (int i = 0; i < men.Length; i++)
                {
                    var m = men[i];
                    // all three at every gun, fight or not (#236); never before his first pose (#235): the pace poses them at once
                    if (!menOn) m.rig.Shown = true;
                    m.rig.Detail(o.level);
                    if (!pose) continue;   // he goes with the ship: CrewDeck
                    var k = ClockOf(c, m.lag + (i == 0 ? 0f : lag), runOut);
                    var t = new Target { wide = 0.12f, gunHand = HandT.Hang, farHand = HandT.Hang };
                    if (i == 0) Captain(m, k, ref t); else if (i == 1) Sponger(m, k, ref t, step); else Loader(m, k, ref t);
                    t.drop *= m.deep; t.lean *= m.bend;   // every man crouches and bends his own way
                    if (lowDeck) { t.drop = Mathf.Max(t.drop, Mathf.Max(0.06f, m.rig.stature - room + 0.10f)); t.lean = Mathf.Max(t.lean, 6f); }
                    m.claim = OnShip(t.spot);
                    m.Pose(this, step, ref t);
                    if (far < CrewShadow.Within * 1.2f) m.rig.Shadow(m.shadow, o.toLocal, up); else m.shadow.made = false;
                    if (i == 0 && lanyardW > 0.5f) lanyardHand = Loc(m.GunWrist);
                    if (m.gap > gap) { gap = m.gap; gapMan = i; }
                }
                menOn = true;
            }

            Clock ClockOf(GunCycle c, float manLag, float runOut)
            {
                var k = new Clock { engaged = c.engaged, readyT = readyT, pre = float.IsNaN(c.firesIn) ? float.PositiveInfinity : c.firesIn };
                float since = c.sinceShot - manLag;
                if (c.left <= 0f || since < 0f) { k.phase = Phase.Ready; if (c.left > 0f) k.pre = 0f; return k; }
                if (since < Flinch) { k.phase = Phase.Fire; k.fireT = since; return k; }
                if (c.left < runOut) { k.phase = Phase.RunOut; k.runU = 1f - c.left / Mathf.Max(runOut, 1e-3f); k.w = 1f; return k; }
                float whole = float.IsInfinity(c.left) ? float.PositiveInfinity : since + c.left - runOut - Flinch;
                k.phase = Phase.Work;
                k.w = float.IsInfinity(whole) ? 0f : Mathf.Pow(Mathf.Clamp01((since - Flinch) / Mathf.Max(whole, 2f) / (1f - early)), warp);
                return k;
            }

            // ---------------------------------------------------------------- small helpers of the roles

            static float Ramp(float a, float b, float x) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, x));
            /// <summary>1 inside a..b, with soft ends of `soft`.</summary>
            static float Span(float a, float b, float x, float soft = 0.015f) => Ramp(a - soft, a + soft, x) * (1f - Ramp(b - soft, b + soft, x));

            /// <summary>How far through a pull on the tackles the men are, 0..1..0, for u = 0..1 of the run-out; out: they hold the rope.</summary>
            static float Pull(float u, out bool holds)
            {
                float x = Mathf.Clamp01(u) * ShipCannons.Heaves, f = x - Mathf.Min(Mathf.Floor(x), ShipCannons.Heaves - 1);
                holds = f < 0.72f;
                return holds ? Mathf.SmoothStep(0f, 1f, f / 0.7f) : 1f - Mathf.SmoothStep(0f, 1f, (f - 0.72f) / 0.28f);
            }

            void Ears(Man m, ref Target t, float how)
            {
                float head = m.rig.stature - 0.13f;
                t.gunHand = HandT.At(By(t, m, -m.side * 0.10f, head, 0.03f), 0.15f, 0.07f).Turned(new Vector3(0.1f, 1f, -0.2f), Vector3.right);
                t.farHand = HandT.At(By(t, m, m.side * 0.10f, head, 0.03f), 0.15f, 0.07f).Turned(new Vector3(0.1f, 1f, -0.2f), Vector3.right);
                t.drop += 0.10f * how; t.lean += 8f * how;
            }

            /// <summary>The men at the shot: each his own way.</summary>
            void Flinched(Man m, ref Target t, float how)
            {
                if (m.flinch == 0) Ears(m, ref t, how);
                else if (m.flinch == 1)
                {
                    // turns away, a shoulder up, an arm before his face
                    t.yaw += m.side * 34f * how; t.drop += 0.08f * how; t.lean += 10f * how;
                    t.gunHand = HandT.At(By(t, m, m.side * -0.02f, m.rig.stature - 0.2f, 0.22f), 0.3f, 0.07f);
                }
                else { t.drop += 0.2f * how; t.lean += 22f * how; t.gunHand = HandT.At(By(t, m, -m.side * 0.16f, m.rig.stature - 0.12f, 0.1f), 0.2f, 0.07f); }
                t.look = new Vector3(m.side * 3f, 1.2f, -2f);
            }

            // ---------------------------------------------------------------- the captain

            void Captain(Man m, in Clock k, ref Target t)
            {
                float s = m.side, near = Mathf.Max(rb + 0.36f, wC * 0.55f + 0.24f), away = s * Place(m).x;
                Vector3 vent = new Vector3(0f, H + rb + 0.02f, bz + 0.12f);
                Vector2 clear = Place(m);
                t.look = new Vector3(0f, H, mz);
                if (!k.engaged)
                {
                    // his gun's side does not fight: he stands by it
                    t.spot = clear; t.yaw = -s * 30f + m.idleYaw; t.drop = 0.02f;
                    t.look = m.Glance(this, new Vector3(-s * 2f, 1.5f, 30f));
                    Idle(m, ref t, clear, true);
                    return;
                }
                switch (k.phase)
                {
                    case Phase.Ready:
                        if (k.readyT < SightTime)
                        {
                            // down behind the breech, an eye along the barrel
                            t.spot = new Vector2(s * 0.16f, bz - rear - 0.42f); t.yaw = -s * 6f; t.wide = 0.16f;
                            t.drop = Mathf.Clamp(m.rig.stature - 0.35f - (H + rb + 0.30f), 0.05f, 0.5f) * 0.75f; t.lean = 36f;
                            t.gunHand = HandT.At(vent + new Vector3(s * 0.06f, 0.03f, -0.2f), 0.25f, 0.14f);
                            t.farHand = HandT.At(By(t, m, s * 0.17f, 0.52f, 0.2f), 0.3f, 0.2f);
                            t.look = new Vector3(0f, H + rb + 0.1f, L + 30f);
                            break;
                        }
                        // clear of the recoil, the lanyard taut
                        t.spot = clear; t.yaw = -s * 24f; t.drop = 0.04f; t.lean = 4f; t.wide = 0.15f; t.lunge = -0.12f;
                        float held = Mathf.Min(H + rb + 0.14f, m.rig.hipHeight + 0.22f);
                        lanyardEnd = new Vector3(s * (away - 0.26f), held, clear.y + 0.30f); lanyardW = 1f;
                        t.look = new Vector3(0f, 1.4f, L + 40f);
                        if (k.pre < Brace)
                        {
                            lanyardEnd = new Vector3(s * (away + 0.04f), held + 0.16f, clear.y - 0.2f);
                            t.lean = -5f; t.look = new Vector3(s * 3f, 1.4f, -1f); t.twist = s * 14f;
                        }
                        t.gunHand = HandT.At(lanyardEnd, 0.95f, k.pre < Brace ? 0.045f : 0.16f);
                        break;
                    case Phase.Fire:
                        t.spot = clear; t.yaw = -s * 24f + s * 16f; t.drop = 0.1f; t.lean = -4f; t.wide = 0.15f; t.twist = s * 18f;
                        lanyardEnd = new Vector3(s * (away + 0.06f), Mathf.Min(H + rb + 0.14f, m.rig.hipHeight + 0.22f) + 0.12f, clear.y - 0.22f); lanyardW = 1f;
                        t.gunHand = HandT.At(lanyardEnd, 0.95f, 0.06f);
                        t.farHand = HandT.At(By(t, m, -s * 0.05f, m.rig.stature - 0.2f, 0.2f), 0.3f, 0.08f);
                        t.look = new Vector3(s * 3f, 1.3f, -2f);
                        break;
                    case Phase.Work:
                    {
                        // at the breech, a thumb on the vent while she is sponged and loaded; then he pricks the cartridge and primes
                        t.spot = new Vector2(s * near, bz + 0.02f); t.yaw = -s * 72f; t.wide = 0.14f;
                        t.drop = 0.06f + 0.5f * Mathf.Clamp(m.rig.shoulderHeight - (H + rb) - 0.55f, 0f, 0.5f); t.lean = 18f;
                        float prime = Ramp(0.84f, 0.88f, k.w);
                        float fuss = prime * 0.02f * Mathf.Sin(m.now * 9f);
                        t.gunHand = HandT.At(vent + new Vector3(s * 0.03f, 0.04f + fuss, -0.02f), 0.3f, 0.12f);
                        if (prime > 0.5f) t.farHand = HandT.At(vent + new Vector3(s * 0.05f, 0.12f - fuss, 0.10f), 0.6f, 0.14f);
                        else if (m.ready == 1) t.farHand = HandT.At(By(t, m, s * 0.2f, m.rig.hipHeight + 0.06f, 0.04f), 0.5f, 0.25f);
                        t.lean += prime * 10f; t.drop += prime * 0.05f;
                        t.look = prime > 0.5f ? vent : m.Glance(this, new Vector3(0f, H, mz));
                        break;
                    }
                    case Phase.RunOut:
                    {
                        // shoves the carriage with the men on the tackles
                        float p = Pull(k.runU, out _);
                        t.spot = new Vector2(s * 0.10f, bz - rear - 0.50f + 0.05f * p); t.yaw = -s * 5f; t.wide = 0.14f; t.lunge = 0.36f;
                        t.drop = Mathf.Clamp(m.rig.shoulderHeight - H - 0.25f, 0.1f, 0.45f) + 0.06f * p; t.lean = 30f + 10f * p;
                        t.gunHand = HandT.At(new Vector3(-s * 0.13f, H + 0.02f, bz - rear + 0.02f), 0.2f, 0.07f);
                        t.farHand = HandT.At(new Vector3(s * 0.17f, H + 0.02f, bz - rear + 0.02f), 0.2f, 0.07f);
                        break;
                    }
                }
            }

            // ---------------------------------------------------------------- the sponger and his staff

            /// <summary>The staff: lying on the deck by the side (k = 0), upright in the sponger's hands by the muzzle (1), in line
            /// with the bore, its head `d` metres down it (2).</summary>
            void StaffAt(float k, float d)
            {
                float s = men[1].side;
                Vector3 restA = new Vector3(s * (wC + 0.78f), 0.035f, zWall - 0.2f), restU = new Vector3(0f, 0f, -1f);
                Vector3 heldU = new Vector3(s * 0.06f, -1f, -0.05f).normalized, heldA = new Vector3(s * (rm + 0.20f), 0.02f, zLoad + 0.06f) - heldU * staffLen;
                // no room to stand it up under a gangway: drawn, it stays in line with the bore, its end out of the port
                // (and on the deck it lies head inboard, so that he feeds it out of the port hand over hand)
                if (lowDeck) { heldU = restU = new Vector3(0f, 0f, 1f); heldA = new Vector3(0f, H, mz + 0.04f); restA.z -= staffLen; }
                Vector3 boreA = new Vector3(0f, H, mz - d), boreU = new Vector3(0f, 0f, 1f);
                if (k <= 1f)
                {
                    float e = Mathf.SmoothStep(0f, 1f, k);
                    staffU = Vector3.Slerp(restU, heldU, e); staffA = Vector3.Lerp(restA, heldA, e);
                }
                else
                {
                    float e = Mathf.SmoothStep(0f, 1f, k - 1f);
                    staffU = Vector3.Slerp(heldU, boreU, e); staffA = Vector3.Lerp(heldA, boreA, e);
                }
                staffK = k; depth = d;
            }

            /// <summary>The staff's way down the bore and back for u = 0..1; `thumps`: blows at the bottom (ramming home).</summary>
            float Stroke(float u, int thumps, out float pump)
            {
                float d;
                if (u < 0.4f) { d = Mathf.SmoothStep(0f, 1f, u / 0.4f); pump = Mathf.Sin(u / 0.4f * Mathf.PI * 2f); }
                else if (u < 0.62f)
                {
                    float v = (u - 0.4f) / 0.22f;
                    pump = thumps > 0 ? Mathf.Abs(Mathf.Sin(v * Mathf.PI * thumps)) : 0.3f * Mathf.Sin(v * Mathf.PI * 4f);
                    d = 1f - (thumps > 0 ? 0.13f * pump : 0f);
                }
                else { float v = (u - 0.62f) / 0.38f; d = 1f - Mathf.SmoothStep(0f, 1f, v); pump = -Mathf.Sin(v * Mathf.PI * 2f); }
                return d * bore;
            }

            void Sponger(Man m, in Clock k, ref Target t, float dt)
            {
                float s = m.side;
                if (k.phase != Phase.Work) { staffK = Damp(staffK, 0f, ref staffKVel, 0.15f, dt); StaffAt(staffK, 0f); Hand(m, k, ref t); return; }
                float w = k.w;
                // sponge 0.09-0.27, ram the cartridge home 0.40-0.57, the shot 0.71-0.87; between, the staff is drawn and held
                float inBore = Mathf.Max(Span(0.085f, 0.275f, w), Mathf.Max(Span(0.395f, 0.575f, w), Span(0.705f, 0.875f, w)));
                float held = Span(0.02f, 0.93f, w, 0.012f);
                float want = held < 0.5f ? 0f : inBore > 0.5f ? 2f : 1f;
                float pump = 0f, d = 0f;
                if (w > 0.09f && w < 0.27f) d = Stroke((w - 0.09f) / 0.18f, 0, out pump);
                else if (w > 0.40f && w < 0.57f) d = Stroke((w - 0.40f) / 0.17f, 1 + m.more, out pump);
                else if (w > 0.71f && w < 0.87f) d = Stroke((w - 0.71f) / 0.16f, 2 + m.more2, out pump);
                staffK = Damp(staffK, want, ref staffKVel, 0.15f, dt);
                float inK = Mathf.InverseLerp(1.15f, 2f, staffK);
                StaffAt(staffK, d * Mathf.InverseLerp(1.9f, 2f, staffK));

                if (w > 0.94f) { Hand(m, k, ref t); return; }
                // he picks it off the deck bent double, stands it by the muzzle, works it down the bore on bent knees
                float up01 = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 0.9f, staffK));
                Vector2 pick = new Vector2(s * (wC + 0.42f), zWall - 0.95f), work = new Vector2(s * (rm + 0.38f), zLoad);
                t.spot = Vector2.Lerp(pick, work, up01);
                t.yaw = Mathf.Lerp(s * 62f, -s * 100f, up01); t.wide = 0.17f;
                float low = Mathf.Clamp01((m.rig.shoulderHeight - H - 0.25f) / 0.6f);
                t.drop = Mathf.Lerp(0.42f, 0.04f + (0.05f + 0.16f * low) * inK, up01);
                t.lean = Mathf.Lerp(62f, 4f + (14f + 26f * low + 6f * pump) * inK, up01);
                t.twist = s * 8f * inK; t.lunge = 0.12f * inK;
                if (held > 0.5f)
                {
                    // hands on the staff: a pace apart on the deck, at his chest upright, by the muzzle in the bore
                    float a1, a2;
                    float u1 = lowDeck ? 0.07f : staffLen - 1.28f, u2 = lowDeck ? 0.31f : staffLen - 0.95f;
                    if (staffK <= 1f) { a1 = Mathf.Lerp(lowDeck ? staffLen - 0.95f : 0.55f, u1, staffK); a2 = Mathf.Lerp(lowDeck ? staffLen - 0.6f : 1.0f, u2, staffK); }
                    else { float e = Mathf.SmoothStep(0f, 1f, staffK - 1f); a1 = Mathf.Lerp(u1, depth + 0.07f + 0.06f * pump, e); a2 = Mathf.Lerp(u2, depth + 0.31f + 0.06f * pump, e); }
                    Vector3 palm = staffK <= 1f ? Vector3.Lerp(Vector3.down, new Vector3(-s, 0f, 0f), staffK) : Vector3.Lerp(new Vector3(-s, 0f, 0f), new Vector3(-s, -0.5f, 0f), staffK - 1f);
                    t.gunHand = HandT.On(staffA + staffU * a1, staffU, palm);
                    t.farHand = HandT.On(staffA + staffU * a2, staffU, palm);
                }
                t.look = staffK > 0.5f ? new Vector3(0f, H, mz) : staffA + staffU * 0.7f;
            }

            // ---------------------------------------------------------------- the loader

            void Loader(Man m, in Clock k, ref Target t)
            {
                float s = m.side;
                if (k.phase != Phase.Work || k.w > 0.93f) { Hand(m, k, ref t); return; }
                float w = k.w;
                Vector2 by = new Vector2(s * (rm + 0.62f), zLoad - 0.42f), at = new Vector2(s * (rm + 0.38f), zLoad + 0.04f);
                Vector3 mouth = new Vector3(0f, H, mz + 0.10f);
                float low = Mathf.Clamp01((m.rig.shoulderHeight - H - 0.22f) / 0.6f);
                // stands by while she is sponged and rammed
                t.spot = by; t.yaw = -s * 66f; t.drop = 0.03f; t.lean = 3f; t.wide = 0.12f;
                t.look = m.Glance(this, new Vector3(0f, H, mz));

                // the cartridge: out of the box at his hip, carried in both hands, into the muzzle
                float c1 = Span(0.20f, 0.39f, w);
                if (c1 > 0.01f)
                {
                    float carry = Ramp(0.26f, 0.30f, w), put = Ramp(0.325f, 0.365f, w), push = Ramp(0.365f, 0.385f, w);
                    Vector3 hip = By(t, m, s * 0.19f, m.rig.hipHeight + 0.08f, 0.02f);
                    t.spot = Vector2.Lerp(by, at, carry); t.drop = Mathf.Lerp(0.10f, 0.14f + 0.34f * low, put); t.lean = Mathf.Lerp(8f, 12f + 12f * low, put); t.twist = -s * 16f * put;
                    Vector3 chest = By(t, m, 0f, m.rig.shoulderHeight - 0.22f, 0.26f);
                    Vector3 held = Vector3.Lerp(Vector3.Lerp(hip, chest, carry), mouth + new Vector3(0f, 0f, -0.2f * push), put);
                    t.farHand = HandT.At(held + new Vector3(0f, -0.02f, 0.07f), 0.6f, 0.11f);
                    if (carry > 0.3f) t.gunHand = HandT.At(held + new Vector3(0f, -0.02f, -0.07f), 0.6f, 0.11f);
                    if (w > 0.215f && w < 0.385f) { carried = held; carriedR = Mathf.Min(0.06f, rm * 0.55f); carriedKind = 0; }
                    t.look = put > 0.3f ? mouth : held;
                }
                // the shot: off the deck by the side, up to the muzzle
                float c2 = Span(0.55f, 0.705f, w);
                if (c2 > 0.01f)
                {
                    float down = Span(0.565f, 0.625f, w, 0.02f), put = Ramp(0.645f, 0.68f, w), push = Ramp(0.68f, 0.70f, w);
                    Vector3 deck = new Vector3(s * (rm + 1.02f), 0.11f, zLoad - 0.12f);
                    t.spot = Vector2.Lerp(Vector2.Lerp(by, new Vector2(s * (rm + 0.56f), zLoad - 0.2f), down), at, put); t.yaw = Mathf.Lerp(-s * 66f, s * 78f, down);
                    t.drop = Mathf.Max(0.52f * down, Mathf.Lerp(0.10f, 0.14f + 0.34f * low, put)); t.lean = Mathf.Max(56f * down, Mathf.Lerp(8f, 12f + 12f * low, put));
                    t.wide = 0.17f; t.twist = -s * 16f * put * (1f - down);
                    Vector3 belly = By(t, m, 0f, m.rig.hipHeight + 0.14f, 0.24f);
                    bool has = w > 0.60f;
                    Vector3 held = !has ? deck : Vector3.Lerp(Vector3.Lerp(deck, belly, 1f - down), mouth + new Vector3(0f, 0f, -0.2f * push), put);
                    t.gunHand = HandT.At(held + new Vector3(0f, -0.05f, -0.07f), 0.5f, 0.1f);
                    t.farHand = HandT.At(held + new Vector3(0f, -0.05f, 0.07f), 0.5f, 0.1f);
                    if (has && w < 0.70f) { carried = held; carriedR = Mathf.Min(0.075f, rm * 0.62f); carriedKind = 1; }
                    t.look = put > 0.3f ? mouth : deck;
                }
            }

            // ---------------------------------------------------------------- the sponger and the loader away from the muzzle

            /// <summary>At the shot, on the side tackles, standing clear with the gun ready.</summary>
            void Hand(Man m, in Clock k, ref Target t)
            {
                float s = m.side;
                int fall = s > 0f ? 0 : 1;
                Vector2 stay = Place(m);
                t.spot = stay; t.yaw = -s * 26f + m.idleYaw; t.wide = 0.14f;
                t.look = m.Glance(this, new Vector3(-s * 1f, 1.2f, L + 30f));
                if (k.phase == Phase.RunOut || k.phase == Phase.Work)
                {
                    // the fall of the side tackle: from the ring bolt in the side back to his hands; he hauls with his weight
                    bool grips = true;
                    float p = k.phase == Phase.RunOut ? Pull(k.runU, out grips) : 0f;
                    Vector3 ring = new Vector3(s * (wC + 0.36f), 0.56f, zWall - 0.04f);
                    t.yaw = -s * 5f; t.wide = 0.15f; t.lunge = 0.30f;
                    t.drop = 0.14f + 0.12f * p; t.lean = 9f - 19f * p;
                    t.spot = stay + new Vector2(0f, -0.10f * p);
                    Vector3 h1 = new Vector3(s * (wC + 0.37f), m.rig.hipHeight + 0.10f - t.drop * 0.6f, stay.y + 0.52f - 0.36f * p);
                    Vector3 axis = (ring - h1).normalized;
                    Vector3 h2 = h1 - axis * 0.26f + new Vector3(s * 0.03f, -0.03f, 0f);
                    t.gunHand = HandT.On(h1, axis, new Vector3(-s, 0f, 0f), grips ? 1f : 0.35f, grips ? 0.06f : 0.09f);
                    t.farHand = HandT.On(h2, axis, new Vector3(-s, 0f, 0f), grips ? 1f : 0.35f, grips ? 0.06f : 0.09f);
                    fallA[fall] = h1; fallB[fall] = h2; fallW[fall] = 1f;
                    t.look = new Vector3(0f, H, mz);
                    return;
                }
                if (k.phase == Phase.Fire) { t.drop = 0.12f; Flinched(m, ref t, 1f - Ramp(0.5f, Flinch, k.fireT)); return; }
                // ready: each waits his own way
                if (k.pre < 1.5f) m.Settle();   // the order is given: back to his place
                Idle(m, ref t, stay, false);
                if (k.pre < Brace) Flinched(m, ref t, 1f);
            }

            // ---------------------------------------------------------------- nothing to do: every man finds something

            static readonly int[] HandActs = { 0, 0, 1, 2, 3, 4, 5, 6 }, CaptainActs = { 0, 0, 4, 6, 7, 8, 9 };   // not to the side: the loader is between

            const float Pace = 1.3f;            // m the captain walks one way
            Vector2 RailSpot(float s) => new Vector2(s * (wC + 0.45f), zWall - 0.30f);
            Vector2 PortSpot(float s) => new Vector2(s * (wC + 0.28f), zWall - 0.50f);
            float PaceZ(Vector2 home) => Mathf.Min(home.y, -rear - 0.6f);

            /// <summary>Nobody of any gun stands, or has his place, where this would take him (the user, 2026-12-18: two men in one, #240).</summary>
            public bool Room(Man m, int act, Vector2 home)
            {
                if (act == 1) return Free(m, RailSpot(m.side));
                if (act == 2) return Free(m, PortSpot(m.side));
                if (act != 9) return true;
                for (int k = 0; k <= 3; k++) if (!Free(m, new Vector2(home.x - m.side * Pace * k / 3f, PaceZ(home)))) return false;
                return true;
            }

            bool Free(Man m, Vector2 spot)
            {
                Vector3 p = OnShip(spot);
                foreach (var st in o.stations)
                    foreach (var n in st.men)
                        if (n != m && ((n.claim - p).sqrMagnitude < Elbows * Elbows || (n.home - p).sqrMagnitude < Elbows * Elbows)) return false;
                return true;
            }

            public void AddGround(List<Vector3> list, float runIn)
            {
                foreach (var m in men) list.Add(m.home);
                for (int s = -1; s <= 1; s += 2)
                {
                    float x = s * (wC + 0.5f);
                    list.Add(OnShip(new Vector2(x, zStay))); list.Add(OnShip(new Vector2(s * (wC + 0.42f), zWall - 0.95f)));
                    list.Add(OnShip(new Vector2(s * (rm + 0.62f), zLoad - 0.42f)));
                    float back = Mathf.Min(Mathf.Min(-0.55f, zStay - 0.85f), -rear - 0.6f);   // the captain's beat
                    for (int k = 0; k <= 3; k++) list.Add(OnShip(new Vector2(x - s * Pace * k / 3f, back)));
                }
                // behind the breech, run in: the gun itself and the captain who shoves it
                for (float z = zWall; z > -runIn - rear - 0.5f; z -= 0.4f) list.Add(OnShip(new Vector2(0f, z)));
            }

            /// <summary>A place by this gun in the ship's space.</summary>
            public Vector3 OnShip(Vector2 spot) => deckLocal + rightLocal * spot.x + outLocal * spot.y;

            /// <summary>Where the man waits with the gun ready, before the neighbours are thought of.</summary>
            public Vector2 Place(Man m) => new Vector2(m.side * (wC + 0.50f), m.role == 0 ? Mathf.Min(-0.55f, zStay - 0.85f) : zStay) + m.nudge;

            /// <summary>Moves his place by `by` (the ship's space), not into his own gun nor far from it.</summary>
            public void Nudge(Man m, Vector3 by)
            {
                Vector2 free = Place(m) - m.nudge, at = free + Vector2.ClampMagnitude(m.nudge + new Vector2(Vector3.Dot(by, rightLocal), Vector3.Dot(by, outLocal)), 0.45f);
                at.x = m.side * Mathf.Max(m.side * at.x, wC + 0.28f); at.y = Mathf.Min(at.y, Mathf.Max(free.y, zWall - 0.45f));
                m.nudge = at - free;
            }

            /// <summary>The gun stands ready and nobody fires: he waits a while one way, then finds something else - looks over
            /// the side, out of the port along the gun, coils a fall down, has a word with his mate, paces (M3.17).</summary>
            void Idle(Man m, ref Target t, Vector2 home, bool captain)
            {
                float s = m.side;
                m.NextAct(captain ? CaptainActs : HandActs, this, home);
                t.calm = true;
                float a = m.ActT, v = m.actA;
                int act = m.act;
                if (act == 5 && captain) act = 7;
                switch (act)
                {
                    case 1:   // at the side, looking out over it
                        t.spot = RailSpot(s); t.yaw = v * 14f; t.lean = 7f; t.drop = 0.02f;
                        t.look = new Vector3(Mathf.Sin(a * 0.35f + v * 3f) * 40f, 1.0f, L + 60f);
                        if (m.ready != 2) Behind(m, ref t);
                        break;
                    case 2:   // bent by the port, a hand on the gun, looking out along it
                        t.spot = PortSpot(s); t.yaw = -s * 38f; t.drop = 0.22f; t.lean = 24f; t.wide = 0.12f;
                        t.gunHand = HandT.At(new Vector3(s * rb * 0.6f, H + rb * 0.85f, zWall - 0.40f), 0.2f, 0.2f).Laid();
                        t.look = new Vector3(-s * 0.3f + Mathf.Sin(a * 0.5f) * 8f, H + 0.1f, L + 50f);
                        break;
                    case 3:   // down over a fall on the deck, coiling it
                    {
                        Haunches(m, ref t, 50f);
                        Vector3 c = By(t, m, 0f, m.rig.hipHeight, 0.46f); c.y = 0.20f;
                        float ph = a * 2.4f;
                        t.gunHand = HandT.At(c + new Vector3(Mathf.Cos(ph) * 0.13f, 0.05f + 0.05f * Mathf.Sin(ph), Mathf.Sin(ph) * 0.13f), 0.7f, 0.1f);
                        t.farHand = HandT.At(c + new Vector3(s * 0.2f, 0.10f, -0.05f), 0.7f, 0.2f);
                        t.look = c;
                        break;
                    }
                    case 4:   // wipes his brow
                        t.lean = 4f;
                        t.farHand = HandT.At(By(t, m, s * 0.12f + Mathf.Sin(a * 4f) * 0.05f, m.rig.stature - 0.14f, 0.16f), 0.25f, 0.12f).Own().Turned(new Vector3(1f, 0.25f, -0.1f), Vector3.back);
                        break;
                    case 5:   // a word with his mate
                    {
                        bool withCaptain = s == men[0].side;
                        t.yaw = withCaptain ? s * 150f : -s * 95f; t.drop = 0.03f;
                        t.look = withCaptain ? new Vector3(s * (wC + 0.5f), 1.55f, Mathf.Min(-0.55f, zStay - 0.85f)) : new Vector3(-s * (wC + 0.5f), 1.55f, zStay);
                        t.gunHand = HandT.At(By(t, m, -s * 0.18f, m.rig.shoulderHeight - 0.28f + 0.06f * Mathf.Sin(a * 3.1f), 0.30f + 0.05f * Mathf.Sin(a * 2.3f)), 0.4f, 0.15f).Turned(new Vector3(0.3f, 0.35f, 1f), new Vector3(1f, 0.35f, 0f));
                        break;
                    }
                    case 6:   // arms folded
                        t.lean = -2f; t.yaw += v * 20f;
                        t.gunHand = HandT.At(By(t, m, s * 0.05f, m.rig.shoulderHeight - 0.23f, 0.22f), 0.6f, 0.3f).Own().Turned(new Vector3(1f, 0.2f, -0.25f), Vector3.back, true);
                        t.farHand = HandT.At(By(t, m, -s * 0.05f, m.rig.shoulderHeight - 0.27f, 0.27f), 0.6f, 0.3f).Own().Turned(new Vector3(1f, 0.1f, -0.35f), Vector3.back, true);
                        break;
                    case 7:   // looks aloft, a hand over his eyes
                        t.lean = -4f;
                        t.look = new Vector3(v * 5f, 14f, -4f + Mathf.Sin(a * 0.4f) * 3f);
                        t.farHand = HandT.At(By(t, m, s * 0.13f, m.rig.stature - 0.12f, 0.17f), 0.1f, 0.2f).Own().Turned(new Vector3(1f, 0.1f, 0.15f), new Vector3(0f, -1f, -0.4f));
                        break;
                    case 8:   // looks his gun over, a hand on the breech
                        t.spot = new Vector2(s * 0.18f, -rear - 0.42f); t.yaw = -s * 6f; t.lean = 28f; t.drop = 0.08f;   // from behind: the loader stands beside it
                        t.gunHand = HandT.At(new Vector3(s * rb * 0.3f, H + rb + 0.03f, 0.02f + 0.06f * Mathf.Sin(a * 1.3f)), 0.25f, 0.2f).Laid();
                        t.look = new Vector3(0f, H + rb, 0.2f);
                        break;
                    case 9:   // paces the deck behind his gun
                    {
                        float z = PaceZ(home), u = 0.5f - 0.5f * Mathf.Cos(a * 0.55f);
                        t.walk = Mathf.Abs(Mathf.Sin(a * 0.55f)); t.wide = 0.09f;
                        bool inward = Mathf.Sin(a * 0.55f) > 0f;
                        t.spot = new Vector2(home.x - s * Pace * u, z); t.yaw = inward ? -s * 90f : s * 90f; t.drop = 0.02f;
                        t.look = new Vector3(t.spot.x + (inward ? -s : s) * 5f, 1.5f, z);
                        Behind(m, ref t);
                        break;
                    }
                    case 10:   // strokes his beard
                    {
                        float down = 0.5f - 0.5f * Mathf.Cos(a * 2.6f);
                        t.lean = 2f; t.yaw += v * 15f;
                        RightHand(m, ref t, HandT.At(By(t, m, 0.08f, m.rig.stature - 0.355f - 0.05f * down, 0.20f + 0.02f * down), 0.55f, 0.18f).Own().Turned(new Vector3(0.45f, 1f, -0.15f), Vector3.back));
                        break;
                    }
                    case 11:   // brushes his breeches down
                    {
                        float stroke = 0.5f - 0.5f * Mathf.Cos(a * 6f);
                        t.drop = 0.10f; t.lean = 38f;
                        t.look = By(t, m, 0.12f, 0.45f, 0.35f);
                        RightHand(m, ref t, HandT.At(By(t, m, 0.20f, 0.84f - 0.15f * stroke, 0.27f + 0.04f * stroke), 0.2f, 0.08f).Own().Turned(new Vector3(0.1f, -1f, 0.25f), new Vector3(0f, -0.2f, -1f)));
                        break;
                    }
                    default:   // stands his own way
                        if (captain) { if (m.ready == 1) Behind(m, ref t); }
                        else if (m.ready == 0)
                        {
                            // down on his haunches, hands on his knees
                            Haunches(m, ref t, 24f);
                            t.gunHand = t.farHand = HandT.OnKnee;
                        }
                        else if (m.ready == 1)
                        {
                            // hands on his hips
                            t.drop = 0.05f; t.lean = 5f; t.yaw = -s * 40f + m.idleYaw;
                            t.gunHand = HandT.At(By(t, m, -s * 0.21f, m.rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                            t.farHand = HandT.At(By(t, m, s * 0.21f, m.rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                        }
                        else { t.drop = 0.03f; t.lean = 3f; }
                        break;
                }
            }

            static void RightHand(Man m, ref Target t, HandT h) { if (m.side > 0f) t.farHand = h; else t.gunHand = h; }

            // ---------------------------------------------------------------- the gear

            public void EmitGear(Gear g)
            {
                float head = Mathf.Min(0.055f, rm * 0.5f);
                g.Rod(W(staffA), W(staffA + staffU * staffLen), 0.02f, Gear.Wood);
                g.Rod(W(staffA), W(staffA + staffU * 0.22f), head, Gear.Hemp);
                g.Rod(W(staffA + staffU * (staffLen - 0.1f)), W(staffA + staffU * staffLen), head * 0.9f, Gear.Wood);
                // the lanyard: from the lock to the captain's hand, or hanging by the carriage
                Vector3 lockAt = new Vector3(0f, H + rb, bz + 0.12f);
                float cs = men[0].side;
                Vector3 end = lanyardW > 0.5f ? lanyardHand : new Vector3(cs * (rb + 0.05f), H - 0.25f, bz + 0.05f);
                g.Rod(W(lockAt), W(end), 0.006f, Gear.Hemp);
                for (int f = 0; f < 2; f++)
                {
                    if (fallW[f] < 0.5f) continue;
                    float s = f == 0 ? 1f : -1f;
                    Vector3 ring = new Vector3(s * (wC + 0.36f), 0.56f, zWall - 0.04f);
                    Vector3 tail = new Vector3(fallB[f].x + s * 0.1f, 0.02f, fallB[f].z - 0.7f);
                    g.Rod(W(ring), W(fallA[f]), 0.011f, Gear.Hemp); g.Rod(W(fallA[f]), W(fallB[f]), 0.011f, Gear.Hemp); g.Rod(W(fallB[f]), W(tail), 0.011f, Gear.Hemp);
                }
                if (carriedKind == 0) g.Rod(W(carried + new Vector3(0f, 0f, -0.11f)), W(carried + new Vector3(0f, 0f, 0.11f)), carriedR, Gear.Hemp);
                else if (carriedKind == 1) g.Ball(W(carried), carriedR);
            }
        }

        // ============================================================================================ one man

        class Man : CrewBody
        {
            public bool stout;                  // the bearded gunner: folded arms do not go round him (the user, 2026-12-18)
            public Vector2 nudge;               // m his place is moved off his neighbours', the station's space
            public Vector3 home, claim;         // the ship's space: his place, and where he is wanted now
            public int role;                    // 0 captain, 1 sponger, 2 loader
            public float lag;                   // s he is behind the gun's clock
            public int ready, flinch;           // how he waits, how he takes the shot
            public float idleYaw;
            public int act, more, more2;        // what he does with nothing to do (Idle); extra thumps of his rammer
            public float actA;
            float actUntil, actStart;
            public float ActT => now - actStart;
            static readonly float[] ActMin = { 4f, 6f, 4f, 4f, 2f, 4f, 5f, 3f, 4f, 7f, 4f, 2.5f }, ActMax = { 10f, 14f, 8f, 8f, 3f, 8f, 10f, 5f, 6f, 13f, 8f, 4f };

            /// <summary>When he has had enough of what he does, something else from `set`.</summary>
            public void NextAct(int[] set, Station st, Vector2 home)
            {
                if (ShowAct != null)
                {
                    int show = ShowAct(role);
                    ready = show >= 100 ? show - 100 : 0;   // 100, 101, 102: standing, each of his ways
                    if (show >= 100) show = 0;
                    if (act != show) { act = show; actStart = now; }
                    return;
                }
                if (now < actUntil) return;
                int n = act;
                for (int tries = 0; tries < 6 && n == act; tries++) { n = set[rng.Next(set.Length)]; if (!st.Room(this, n, home)) n = act; }
                if (!st.Room(this, n, home)) n = 0;
                if (n == 6 && stout) n = 10 + rng.Next(2);
                act = n; actStart = now; actUntil = now + Rand(ActMin[n], ActMax[n]); actA = Rand(-1f, 1f);
            }

            /// <summary>Back to his place for a while.</summary>
            public void Settle() { if (act != 0) { act = 0; actStart = now; } actUntil = Mathf.Max(actUntil, now + 2f); }
            public Vector3 GunWrist => (side > 0f ? rig.left : rig.right).hand.position;

            public static Man Make(Station st, int role, float side, string figure, string label)
            {
                var m = new Man { role = role, side = side, stout = figure == "Gunner", rng = new System.Random(st.Pick(1 << 30)) };
                m.rig = CrewRig.Make(figure, label, st.lowDeck ? Mathf.Clamp(st.room - 0.05f, 1.52f, 1.66f) - m.Rand(0f, 0.04f) : m.Rand(1.63f, 1.78f));
                if (m.rig == null) return null;
                m.lag = role == 0 ? 0f : m.Rand(0f, 0.3f);
                m.breath = m.Rand(0f, 6f); m.nextShift = m.Rand(2f, 9f);
                m.NewShot();
                m.actUntil = m.Rand(0f, 6f);   // at the start not everybody stands the same
                return m;
            }


            /// <summary>A new shot: he takes it and waits for the next one his own way.</summary>
            public void NewShot()
            {
                ready = rng.Next(3); flinch = rng.Next(3); idleYaw = Rand(-12f, 12f);
                more = rng.Next(2); more2 = rng.Next(3); deep = Rand(0.8f, 1.25f); bend = Rand(0.8f, 1.2f);
                act = 0; actStart = now; actUntil = now + Rand(1.5f, 5f);
            }

        }

        // ============================================================================================ what they hold

    }
}
