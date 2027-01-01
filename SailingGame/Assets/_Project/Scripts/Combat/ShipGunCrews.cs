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
        const float Usual = 9.3f;               // s of work in a usual reload, the flinch and the run-out aside
        const float Brace = 0.5f;               // s before the shot the men know it comes ("Fire!")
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
        /// <summary>The sponger of a station in figures, for the editor's films.</summary>
        public string SpongerNow(int k) => stations[k].told;
        public static bool Telling;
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
            int before = level; level = Crew.LevelAt(shipFar, level); Crew.Look(view);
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
            // past Crew.MiddleWithin they have no gear and no shadows and are posed a few times a second: their guns are gone through no
            // oftener than that asks (2027-01-01), the men ride the deck between
            if (level == Crew.Coarse && before == level && missedReal + real < Crew.CoarseEvery) { missed += dt; missedReal += real; return; }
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
            public float slow;                  // Work: times longer than usual it takes: every move keeps its own pace, and he waits between them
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
            public float gap; public int gapMan; public string told;
            System.Random rng;
            float lag, early, readyT = 100f, lastSince = float.PositiveInfinity;
            CrewPace pace;

            // the gun now
            float bz, mz;                       // where the breech and the muzzle are, m out from the breech's place
            GunCycle cycle;

            // the gear
            float staffK, staffKVel, staffLen, depth, bore, aside, asideVel;   // aside: 1 held beside the muzzle, the mouth free for the loader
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
                    Man.Make(st, 0, side, CrewCast.Captain(gun), who + " (captain)"),
                    Man.Make(st, 1, -side, CrewCast.Hand(gun, 0), who + " (sponger)"),
                    Man.Make(st, 2, side, CrewCast.Hand(gun, 1), who + " (loader)"),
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
                        lag = Rand(0f, 0.5f); early = Rand(0f, 0.05f);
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
                    m.rig.Detail(o.level, far);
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
#if UNITY_EDITOR
                    if (i == 1 && Telling) told = $"{k.phase} w {k.w:F3} staff {staffK:F2} at {m.Root.x:F2},{m.Root.y:F2} to {t.spot.x:F2},{t.spot.y:F2} yaw {t.yaw:F0} drop {t.drop:F2} lean {t.lean:F0} work {t.work} {t.workAt:F2} gun {t.gunHand.p} {t.gunHand.mode} far {t.farHand.p} {m.Figures} gap {m.gap * 100f:F0}";
#endif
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
                k.w = float.IsInfinity(whole) ? 0f : Mathf.Clamp01((since - Flinch) / Mathf.Max(whole, 2f) / (1f - early));
                k.slow = float.IsInfinity(whole) ? 1f : Mathf.Max(1f, whole * (1f - early) / Usual);
                return k;
            }

            // ---------------------------------------------------------------- small helpers of the roles


            /// <summary>How far through a pull on the tackles the men are, 0..1..0, for u = 0..1 of the run-out; out: they hold the rope.</summary>
            static float Pull(float u, out bool holds)
            {
                float x = Mathf.Clamp01(u) * ShipCannons.Heaves, f = x - Mathf.Min(Mathf.Floor(x), ShipCannons.Heaves - 1);
                holds = f < 0.72f;
                return holds ? Mathf.SmoothStep(0f, 1f, f / 0.7f) : 1f - Mathf.SmoothStep(0f, 1f, (f - 0.72f) / 0.28f);
            }

            void Ears(ref Target t) { t.gunHand = t.farHand = HandT.Ear; t.gunHand.snap = t.farHand.snap = 0.13f; }

            /// <summary>How far through a move he is, 0..1, that starts at `from` of the work and takes `part` of a usual one.</summary>
            static float Through(in Clock k, float from, float part) => Mathf.Clamp01((k.w - from) * k.slow / part);

            // ---------------------------------------------------------------- the captain

            void Captain(Man m, in Clock k, ref Target t)
            {
                float s = m.side, near = Mathf.Max(rb + 0.30f, wC * 0.55f + 0.20f), away = s * Place(m).x;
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
                // in the fight he knows two places: clear of the recoil with the lanyard, and by the breech with a hand on the vent
                // while she is loaded. He walks from one to the other, he neither crouches nor shoves (the user, 2027-01-01: calm men)
                t.calm = t.near = true;
                if (k.phase == Phase.Work && k.w < 0.86f)
                {
                    t.spot = new Vector2(s * near, bz + 0.02f); t.yaw = -s * 62f; t.lean = 12f + 16f * Mathf.Clamp01((m.rig.shoulderHeight - H - rb - 0.40f) / 0.3f);      // he bends his back to the vent, not his knees
                    if ((m.Root - t.spot).magnitude < 0.3f) t.gunHand = HandT.At(vent + new Vector3(s * 0.03f, 0.04f, -0.02f), 0.3f, 0.22f);
                    t.look = m.Glance(this, new Vector3(0f, H, mz));
                    return;
                }
                t.spot = clear; t.yaw = -s * 24f;
                t.look = new Vector3(0f, 1.4f, L + 40f);
                if (k.phase == Phase.Work || k.phase == Phase.RunOut && (m.Root - clear).magnitude > 0.3f) { t.look = new Vector3(0f, H, mz); return; }
                bool pulls = k.phase == Phase.Fire || k.pre < 0.12f;
                float held = Mathf.Min(H + rb + 0.14f, m.rig.hipHeight + 0.22f);
                lanyardEnd = new Vector3(s * (away - (pulls ? 0.10f : 0.26f)), held + (pulls ? 0.10f : 0f), clear.y + (pulls ? 0.04f : 0.30f)); lanyardW = 1f;
                t.gunHand = HandT.At(lanyardEnd, 0.95f, pulls ? 0.07f : 0.2f);
            }

            // ---------------------------------------------------------------- the sponger and his staff

            /// <summary>The staff: lying on the deck by the side (k = 0), upright in the sponger's hands by the muzzle (1), in line
            /// with the bore, its head `d` metres down it (2).</summary>
            void StaffAt(float k, float d)
            {
                float s = men[1].side;
                // it leans on the ship's side by his place, head up; he takes it with one hand and stands it before him. No bending to the deck
                Vector3 restU = new Vector3(0f, -1f, -0.13f).normalized, restA = new Vector3(s * (wC + 0.62f), 0.02f, zWall - 0.40f) - restU * staffLen;
                Vector3 heldU = Vector3.down, heldA = new Vector3(s * (wC + 0.50f), staffLen + 0.02f, zWall - 0.34f);
                // no room to stand it up under a gangway: drawn, it stays in line with the bore, its end out of the port
                // (on the deck it lies head inboard, and he holds it so at his hip: it goes out of the port and back without turning round)
                if (lowDeck) { heldU = restU = new Vector3(0f, 0f, 1f); heldA = new Vector3(s * (wC + 0.30f), 0.86f, zWall - 0.15f - staffLen); restA = new Vector3(s * (wC + 0.78f), 0.035f, zWall - 0.2f - staffLen); }
                Vector3 boreA = new Vector3(s * aside * (rm + 0.16f), H + 0.26f * aside, mz - d + 0.10f * aside), boreU = new Vector3(0f, -0.14f * aside, 1f).normalized;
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

            /// <summary>One long push down the bore, a moment at the bottom, one long pull out. `reach`: 1 his hands are at the muzzle, 0 drawn back.</summary>
            static float Stroke(float u, bool rams, out float reach)
            {
                if (u < 0.42f) return reach = Mathf.SmoothStep(0f, 1f, u / 0.42f);
                if (u < 0.56f) { reach = 1f; float v = (u - 0.42f) / 0.14f; return 1f - (rams ? 0.07f * Mathf.Sin(v * Mathf.PI) : 0f); }   // rammed home with one blow
                return reach = 1f - Mathf.SmoothStep(0f, 1f, (u - 0.56f) / 0.44f);
            }

            /// <summary>In the fight he stays by the muzzle with the staff upright beside him; of a reload he makes two moves, each once
            /// and at its own pace: sponges her, and rams the charge home.</summary>
            void Sponger(Man m, in Clock k, ref Target t, float dt)
            {
                float s = m.side;
                Vector2 stand = Place(m), work = new Vector2(s * (rm + 0.44f), Mathf.Min(mz + 0.22f, zWall - 0.46f));
                if (!k.engaged)
                {
                    // the fight is over, or not begun: the staff goes back against the side, he to his place
                    staffK = Damp(staffK, 0f, ref staffKVel, 0.3f, dt); aside = 0f; StaffAt(staffK, 0f);
                    if (staffK < 0.05f) { Hand(m, k, ref t); return; }
                }
                const float Sponge = 0.13f, Ram = 0.64f, Takes = 0.25f;      // of the work
                bool works = k.phase == Phase.Work && k.w > 0.05f && k.w < Ram + 0.03f + Takes / k.slow;
                bool there = staffK > 0.03f || (m.Root - stand).magnitude < 0.3f;
                float want = !k.engaged || !there ? 0f : works ? 2f : 1f;
                if (want > 1.5f && staffK > 0.9f && staffK < 1.2f && (m.Root - work).magnitude > 0.25f) want = 1f;     // not before he is at the muzzle
                staffK = Damp(staffK, want, ref staffKVel, want < staffK ? 0.27f : 0.2f, dt);
                float push = 0f, d = 0f, inBore = Mathf.InverseLerp(1.15f, 2f, staffK), in1 = Through(k, Sponge, Takes), in2 = Through(k, Ram, Takes);
                if (works) d = (in2 > 0f ? Stroke(in2, true, out push) : Stroke(in1, false, out push)) * bore;
                aside = Damp(aside, works && in1 >= 1f && k.w < Ram - 0.03f ? 1f : 0f, ref asideVel, 0.2f, dt);
                StaffAt(staffK, d * Mathf.InverseLerp(1.9f, 2f, staffK) * (1f - aside));

                t.calm = t.near = true; t.look = new Vector3(0f, H, mz);
                t.spot = works && staffK > 0.9f || staffK > 1.45f ? work : stand;
                t.yaw = Mathf.Lerp(-s * 78f, -s * 128f, inBore);             // he looks in along the barrel: a push of the staff goes ahead of him, not sideways
                if (!works) t.look = m.Glance(this, new Vector3(-s * 1f, 1.3f, k.phase == Phase.Ready ? L + 30f : 0f));
                if (inBore > 0.25f)
                {
                    float low = Mathf.Clamp01((m.rig.shoulderHeight - H - 0.3f) / 0.6f);
                    t.work = "push"; t.workAt = Mathf.Lerp(0.05f + 0.25f * low, 0.75f + 0.25f * low, push) * (1f - 0.7f * aside); t.deep = 0.5f; t.drop = 0.10f * low * (1f - aside); t.lean = 8f * low * (1f - aside);
                }
                else if (lowDeck && staffK < 0.8f && there && k.engaged) { float down = 1f - staffK / 0.8f; t.work = "haul"; t.workAt = 0.5f * down; t.deep = 0.8f * down; t.drop = 0.42f * down; t.lean = 55f * down; }
                if (!there || staffK < 0.02f && !k.engaged) return;
                if (!lowDeck && inBore < 0.05f)
                {
                    t.farHand = HandT.On(staffA + staffU * (staffLen - 1.18f * m.rig.stature / 1.7f), staffU, new Vector3(0f, 0f, 1f), 1f, 0.16f);   // upright, in one hand
                    return;
                }
                // two hands: they go with the staff from where he stands drawn back to the muzzle, and it slides a little through them
                float second = works ? 0.27f : 0.05f, upright = lowDeck ? staffLen - 0.85f : staffLen - 1.28f, h1 = depth + 0.08f + 0.30f * (1f - push) * (1f - 0.8f * aside), e = Mathf.SmoothStep(0f, 1f, staffK - 1f);
                Vector3 palm = new Vector3(-s, -0.4f, 0f);
                if (works || lowDeck || staffK > 1.85f) t.gunHand = HandT.On(staffA + staffU * Mathf.Lerp(upright, h1, e), staffU, palm, 1f, 0.09f);      // swung upright again it is in one hand
                t.farHand = HandT.On(staffA + staffU * Mathf.Lerp(upright + 0.30f, h1 + second, e), staffU, palm, 1f, 0.09f);
            }

            // ---------------------------------------------------------------- the loader

            void Loader(Man m, in Clock k, ref Target t)
            {
                float s = m.side;
                if (k.phase != Phase.Work || k.w > 0.66f) { Hand(m, k, ref t); return; }
                Vector2 by = new Vector2(s * (rm + 0.66f), zLoad - 0.42f), at = new Vector2(s * (rm + 0.42f), zLoad + 0.04f);
                Vector3 mouth = new Vector3(0f, H, mz + 0.10f);
                float low = Mathf.Clamp01((m.rig.shoulderHeight - H - 0.22f) / 0.6f);
                // stands by while she is sponged, the charge ready in his hands; then puts it into the muzzle, once
                t.calm = t.near = true; t.spot = by; t.yaw = -s * 66f; t.look = m.Glance(this, new Vector3(0f, H, mz));
                float takes = Through(k, 0.16f, 0.06f), put = Mathf.SmoothStep(0f, 1f, Through(k, 0.42f, 0.11f)), push = Through(k, 0.53f, 0.05f), done = Through(k, 0.59f, 0.05f);
                if (takes <= 0f) return;
                float near = Mathf.SmoothStep(0f, 1f, Through(k, 0.38f, 0.08f));
                t.spot = Vector2.Lerp(by, at, near * (1f - done));
                if (done >= 1f) return;
                Vector3 chest = By(t, m, 0f, m.rig.shoulderHeight - 0.26f, 0.27f), held = Vector3.Lerp(chest, mouth + new Vector3(0f, 0f, -0.24f * push), put);
                if (put > 0f) { t.work = "feed"; t.workAt = put * (1f - done); t.deep = 0.5f; t.drop = 0.18f * low * put * (1f - done); t.lean = 12f * low * put * (1f - done); }
                if (done <= 0f)
                {
                    t.farHand = HandT.At(held + new Vector3(0f, -0.02f, 0.07f), 0.6f, 0.13f);
                    t.gunHand = HandT.At(held + new Vector3(0f, -0.02f, -0.07f), 0.6f, 0.13f);
                }
                if (takes >= 1f && push < 1f) { carried = held; carriedR = Mathf.Min(0.06f, rm * 0.55f); carriedKind = 0; }
                t.look = put > 0.3f ? mouth : t.look;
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
                    if ((m.Root - stay).magnitude > (m.hauls ? 0.5f : 0.2f)) { m.hauls = false; t.calm = t.near = true; t.look = new Vector3(0f, H, mz); return; }      // on his way to the fall, his hands empty
                    m.hauls = true;
                    Vector3 ring = new Vector3(s * (wC + 0.36f), 0.56f, zWall - 0.04f);
                    t.yaw = -s * 5f; t.wide = 0.15f; t.lunge = 0.30f;
                    t.drop = 0.14f + 0.12f * p; t.lean = 9f - 19f * p; t.work = "heave"; t.workAt = 0.10f + 0.26f * p;   // forward along the rope, then back with all his weight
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
                if (k.phase == Phase.Fire) { t.calm = true; if (k.fireT < 0.6f) Ears(ref t); return; }
                // ready: each waits his own way
                if (k.pre < 1.5f) m.Settle();   // the order is given: back to his place
                if (k.engaged) { t.calm = true; m.doing = null; } else Idle(m, ref t, stay, false);      // in the fight he stands by, no pastimes
                if (k.pre < Brace) { t.spot = stay; t.calm = true; m.doing = null; Ears(ref t); }
            }

            // ---------------------------------------------------------------- nothing to do: every man finds something

            static readonly int[] HandActs = { 0, 0, 1, 4, 5, 5, 6, 7, 12, 13, 14 }, CaptainActs = { 0, 0, 4, 5, 5, 6, 7, 8, 9, 13, 14 };   // not to the side: the loader is between

            const float Pace = 1.3f;            // m the captain walks one way
            Vector2 RailSpot(float s) => new Vector2(s * (wC + 0.45f), zWall - 0.30f);
            Vector2 PortSpot(float s) => new Vector2(s * (wC + 0.28f), zWall - 0.50f);
            Vector2 GunSpot(float s) => new Vector2(s * (wC + 0.20f), zStay + 0.30f);
            /// <summary>Whom he talks with: the captain and the loader stand on one side, the sponger speaks across the gun.</summary>
            public Man MateOf(Man m) => men[m.role == 0 ? 2 : m.role == 1 ? 2 : 0];
            float PaceZ(Vector2 home) => Mathf.Min(home.y, -rear - 0.6f);

            /// <summary>Nobody of any gun stands, or has his place, where this would take him (the user, 2026-12-18: two men in one, #240).</summary>
            public bool Room(Man m, int act, Vector2 home)
            {
                if (act == 1) return Free(m, RailSpot(m.side));
                if (act == 2) return Free(m, PortSpot(m.side));
                if (act == 12) return Free(m, GunSpot(m.side));
                if (act == 13) return Free(m, home, 0.95f);         // his elbows are out
                if (act == 5) return MateOf(m).CanListen;
                if (act != 9) return true;
                for (int k = 0; k <= 3; k++) if (!Free(m, new Vector2(home.x - m.side * Pace * k / 3f, PaceZ(home)))) return false;
                return true;
            }

            bool Free(Man m, Vector2 spot, float round = Elbows)
            {
                Vector3 p = OnShip(spot);
                foreach (var st in o.stations)
                    foreach (var n in st.men)
                        if (n != m && ((n.claim - p).sqrMagnitude < round * round || (n.home - p).sqrMagnitude < round * round)) return false;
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
            public Vector2 Place(Man m) => new Vector2(m.side * (wC + 0.50f), m.role == 0 ? Mathf.Min(-0.55f, zStay - 0.85f) : m.role == 1 ? zWall - 0.66f : zStay) + m.nudge;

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
                t.calm = true; m.doing = null;
                float a = m.ActT, v = m.actA;
                int act = m.act;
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
                    case 5: case 15:   // a word with his mate: one begins, the other hears him and answers
                    {
                        Vector2 mate = Place(m.mate ?? MateOf(m)), to = mate - home;
                        t.yaw = Mathf.Atan2(to.x, to.y) * Mathf.Rad2Deg * 0.85f; t.look = new Vector3(mate.x, 1.5f, mate.y);
                        if (m.Lively) { if (act == 5 == a < m.ActLong * 0.5f) m.doing = m.actA > 0f ? "talk" : "talk_m"; }
                        else t.gunHand = HandT.At(By(t, m, -s * 0.18f, m.rig.shoulderHeight - 0.28f + 0.06f * Mathf.Sin(a * 3.1f), 0.30f + 0.05f * Mathf.Sin(a * 2.3f)), 0.4f, 0.15f).Turned(new Vector3(0.3f, 0.35f, 1f), new Vector3(1f, 0.35f, 0f));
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
                        t.spot = new Vector2(s * 0.18f, -rear - 0.42f); t.yaw = -s * 6f; t.lean = 26f; t.drop = 0.02f;   // from behind: the loader stands beside it
                        t.gunHand = HandT.At(new Vector3(s * rb * 0.3f, H + rb + 0.03f, 0.02f + 0.06f * Mathf.Sin(a * 1.3f)), 0.25f, 0.2f).Laid();
                        t.look = new Vector3(0f, H + rb, 0.2f);
                        break;
                    case 9:   // paces the deck behind his gun
                    {
                        float z = PaceZ(home);
                        if (m.Lively)
                        {
                            // from end to end at his own pace, and a moment at each before he turns back
                            bool there = ((int)(a / 4.5f) & 1) == 0;
                            t.spot = new Vector2(home.x - (there ? s * Pace : 0f), z); t.yaw = there ? -s * 90f : s * 90f; t.look = new Vector3(t.spot.x + (there ? -s : s) * 5f, 1.5f, z);
                            break;
                        }
                        float u = 0.5f - 0.5f * Mathf.Cos(a * 0.55f);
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
                    case 12:   // a hand on his gun
                        t.spot = GunSpot(s); t.yaw = -s * 32f + v * 12f; t.lean = 4f;
                        t.gunHand = HandT.At(new Vector3(s * rb * 0.45f, H + rb * 0.92f, zStay + 0.38f), 0.2f, 0.25f).Laid();
                        break;
                    case 13:   // hands on his hips
                        t.lean = 1f; t.yaw = -s * 30f + v * 40f;
                        t.gunHand = HandT.At(By(t, m, -s * 0.21f, m.rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                        t.farHand = HandT.At(By(t, m, s * 0.21f, m.rig.hipHeight + 0.07f, 0.02f), 0.5f, 0.25f).Own().Turned(new Vector3(0.35f, -0.6f, 0.7f), Vector3.right);
                        break;
                    case 14:   // hands behind his back
                        t.yaw = -s * 20f + v * 60f; Behind(m, ref t);
                        break;
                    default:   // stands his own way
                        if (m.Lively) { }   // as the actor stands
                        else if (captain) { if (m.ready == 1) Behind(m, ref t); }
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
            public bool stout;                  // folded arms do not go round him (the user, 2026-12-18)
            public Vector2 nudge;               // m his place is moved off his neighbours', the station's space
            public Vector3 home, claim;         // the ship's space: his place, and where he is wanted now
            public int role;                    // 0 captain, 1 sponger, 2 loader
            public float lag;                   // s he is behind the gun's clock
            public int ready;                   // how he waits
            public float idleYaw;
            public bool hauls;                  // he has got to the fall of the tackle
            public int act, more, more2;        // what he does with nothing to do (Idle); extra thumps of his rammer
            public float actA;
            float actUntil, actStart;
            public float ActT => now - actStart;
            static readonly float[] ActMin = { 4f, 6f, 4f, 4f, 2f, 4f, 5f, 3f, 4f, 9f, 4f, 2.5f, 7f, 5f, 7f, 9f }, ActMax = { 10f, 14f, 8f, 8f, 3f, 20f, 10f, 5f, 8f, 18f, 8f, 4f, 15f, 11f, 15f, 20f };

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
                if (n == 6 && stout) n = 10;
                if (n == 14 && stout) n = st.Room(this, 13, home) ? 13 : 0;
                act = n; actStart = now; actUntil = now + (n == 5 ? Rand(11f, 20f) : Rand(ActMin[n], ActMax[n])); actA = Rand(-1f, 1f); mate = null;
                if (n != 5 || ShowAct != null) return;
                mate = st.MateOf(this); mate.mate = this;
                mate.act = 15; mate.actStart = mate.now; mate.actUntil = mate.now + actUntil - now; mate.actA = -actA;
            }
            public Man mate;                    // whom he talks with
            /// <summary>He only stands about: he may be spoken to.</summary>
            public bool CanListen => act == 0 || act == 13 || act == 14;
            public float ActLong => actUntil - actStart;

            /// <summary>Back to his place for a while.</summary>
            public void Settle() { if (act != 0) { act = 0; actStart = now; } actUntil = Mathf.Max(actUntil, now + 2f); }
            public Vector3 GunWrist => (side > 0f ? rig.left : rig.right).hand.position;

            public static Man Make(Station st, int role, float side, CrewCast.Seaman figure, string label)
            {
                var m = new Man { role = role, side = side, stout = figure.stout, armsOut = figure.armsOut, rng = new System.Random(st.Pick(1 << 30)) };
                m.rig = CrewCast.Make(figure, label, m.rng, st.lowDeck ? Mathf.Min(figure.tall, Mathf.Clamp(st.room - 0.05f, 1.52f, 1.66f)) - m.Rand(0f, 0.04f) : 0f);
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
                ready = rng.Next(3); idleYaw = Rand(-12f, 12f);
                more = rng.Next(2); more2 = rng.Next(3); deep = Rand(0.8f, 1.25f); bend = Rand(0.8f, 1.2f);
                act = 0; actStart = now; actUntil = now + Rand(1.5f, 5f);
            }

        }

        // ============================================================================================ what they hold

    }
}
