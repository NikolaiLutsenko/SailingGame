using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    // What keeps the men on the decks cheap (MECHANICS.md M3.18, #236), shared by every kind of crew: the gun crews
    // (Combat/ShipGunCrews), the helmsmen (ShipHelmsman) and whoever comes next (.claude/rules/crew.md).

    /// <summary>The view the crews are drawn for, and the performance sweep's switch over all of them.</summary>
    public static class Crew
    {
        /// <summary>As in the game; no men at all; the men posed as often as in a fight (PerfSweep: the game stands paused).</summary>
        public enum Sweep { Game, Nobody, Fight }
        public static Sweep SweepShow = Sweep.Game;

        /// <summary>No figures are wanted: the arena, or the player's setting. Every kind of crew asks first: none are made then,
        /// those made are hidden.</summary>
        public static bool Off => SailingGame.Core.Looks.Off || !SailingGame.Core.GameSettings.ShowCrew;

        /// <summary>The editor's preview (CrewPreview) draws gear and shadows as objects: instanced draws do not reach its pictures.</summary>
        public static bool AsObjects;

        // m from the camera to the middle of the ship, one table for every man of every kind (#243; the user's numbers, after the
        // camera's steps 40 / 165 / 260 m): the full figure on the deck and at 40 m, the middle one, the coarse one, nobody
        public const float FullWithin = 60f, MiddleWithin = 250f, HideBeyond = 300f;
        public const float CoarseEvery = 0.03f;  // s of the player's time between the rounds of a ship's guns whose men are Coarse
        public const float GearWithin = 130f;    // m, the same way: staffs, ropes, shot
        const float Back = 1.05f;                // a finer level, or the men themselves, come back only so much inside the border: no flicker
        public const int Full = 0, Middle = 1, Coarse = 2, Gone = 3;

        /// <summary>How the men of a ship `far` metres off are shown; was: how they were the last time (Gone at first).</summary>
        public static int LevelAt(float far, int was)
        {
            int level = far <= FullWithin ? Full : far <= MiddleWithin ? Middle : far <= HideBeyond ? Coarse : Gone;
            if (level >= was) return level;
            float held = far * Back;             // nearer than it was
            return Mathf.Min(was, held <= FullWithin ? Full : held <= MiddleWithin ? Middle : held <= HideBeyond ? Coarse : Gone);
        }

        // ---- which copy of a figure is drawn: by how large the man himself is on the player's screen, so that each copy is
        // drawn only where nobody can tell it from the finer one (measured: Tools/Blender/Crew/lod_steps.py, M3.18). Whether he is
        // shown at all and how he is posed goes by LevelAt, as before.

        /// <summary>Pixels of a man 1.7 m tall under which the next copy is drawn.</summary>
        public static readonly float[] StepPixels = { 130f, 90f, 45f, 15f, 9f };
        /// <summary>Triangles of the copy of each step; a figure with other copies gives the lightest one that is not poorer.</summary>
        public static readonly int[] StepTriangles = { 17000, 9000, 4500, 2200, 1000, 600 };
        public static int Steps => StepTriangles.Length;
        const float StepBack = 1.08f;            // a finer copy comes back only so much inside its border: no flicker
        static float pixelsAt1m = 1.7f * 1080f / (2f * 0.5774f);   // of such a man 1 m off: 1080 lines, 60 degrees until a camera is known

        /// <summary>The camera of this frame: how large it shows a man (a spyglass brings the finer copies back).</summary>
        public static void Look(Camera cam)
        {
            if (cam != null) pixelsAt1m = 1.7f * cam.pixelHeight / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad));
        }

        /// <summary>The copy of a man `far` metres from the camera; was: the one drawn last (-1: none yet).</summary>
        public static int StepAt(float far, int was)
        {
            float high = pixelsAt1m / Mathf.Max(far, 0.5f); int step = 0;
            while (step < StepPixels.Length && high < StepPixels[step] * (was > step ? StepBack : 1f)) step++;
            return step;
        }

        static readonly Plane[] planes = new Plane[6];
        static int frame = -1;
        static Camera of;

        /// <summary>Is anything within `radius` metres of p in the camera's view?</summary>
        public static bool Sees(Camera cam, Vector3 p, float radius)
        {
            if (cam == null) return true;
            if (frame != Time.frameCount || of != cam) { GeometryUtility.CalculateFrustumPlanes(cam, planes); frame = Time.frameCount; of = cam; }
            for (int i = 0; i < 5; i++) if (planes[i].GetDistanceToPoint(p) < -radius) return false;   // [5]: the far plane
            return true;
        }
    }

    /// <summary>What a ship's men of one kind stand on: an empty object at the scene's root, put where the ship is once a frame,
    /// so a man who is not posed this frame goes with her untouched (#257; was: every man put in his place every frame).
    /// Not a child of the ship: what goes through her renderers (the rigging seen through, the damage, the sweeps) is not
    /// to find the men.</summary>
    public class CrewDeck
    {
        Transform at;

        /// <summary>The figure stands on it from now on, where and as large as it is.</summary>
        public void Take(Transform ship, GameObject figure)
        {
            if (at == null)
            {
                at = new GameObject("~crew " + ship.name).transform;
                at.SetPositionAndRotation(ship.position, ship.rotation); at.localScale = ship.lossyScale;
            }
            figure.transform.SetParent(at, true);
        }

        /// <summary>Before any man is posed this frame.</summary>
        public void Ride(Transform ship) { if (at != null) at.SetPositionAndRotation(ship.position, ship.rotation); }

        public void Destroy()
        {
            if (at == null) return;
            if (Application.isPlaying) Object.Destroy(at.gameObject); else Object.DestroyImmediate(at.gameObject);
            at = null;
        }
    }

    /// <summary>When a group of men is posed: so many times a second, not every frame; men at work oftener than those who stand
    /// by, the farther the more seldom (#243), out of the view not at all. Between the poses they ride the ship.</summary>
    public class CrewPace
    {
        public const float BusyEvery = 1f / 60f, IdleEvery = 1f / 30f;   // s between the poses of a man at work and of one who stands by
        public const float Near = 25f;                                   // m: nearer, what moves under their hands is followed every frame
        // m, and how many times longer between the poses beyond: at work 60 a second, then 30, 15 and 6
        const float Half = Crew.FullWithin, Quarter = 150f, Tenth = Crew.MiddleWithin;
        public const float LostSight = 1f;                               // s without a pose after which he is put where he is wanted, not walked there

        readonly float stagger;      // 0..1: this group's own place in the turn, or one frame would pose them all
        float owed, wait;            // s since the last pose; until the next one
        bool fresh = true;

        public CrewPace(int number) { stagger = (number * 0.618f) % 1f; }

        /// <summary>They are not shown: the next frame they are, they are posed whatever the turn.</summary>
        public void Hidden() => fresh = true;

        /// <summary>Is it time to pose them? dt: the game's s since the last frame, real: the player's. moves: what they hold
        /// moves now. step: the s the pose covers; renew: put them in place at once.</summary>
        public bool Due(float dt, float real, float far, bool seen, bool busy, bool moves, out float step, out bool renew)
        {
            owed += dt; wait -= real;
            float period = (busy ? BusyEvery : IdleEvery) * (far < Half ? 1f : far < Quarter ? 2f : far < Tenth ? 4f : 10f);
            bool turn = wait <= real * 0.5f, pose = fresh || (seen && (turn || (moves && far < Near)));
            step = 0f; renew = false;
            if (!pose) return false;
            if (turn) { wait += period; if (wait < -period) wait = period * stagger; }
            renew = fresh || owed > LostSight;
            step = owed; owed = 0f; fresh = false;
            return true;
        }
    }

    /// <summary>The finger bones of a hand. They all hinge about one line across the palm, fixed in each joint's parent whatever
    /// the arm does, so they are touched only when the hand opens or closes.</summary>
    public class CrewFingers
    {
        static readonly float[] Bend = { 58f, 66f, 42f, 20f, 30f };   // degrees closed: the four fingers' three joints, the thumb's two
        readonly Transform[] joints;
        readonly float[] bend;
        readonly Quaternion[] bind;
        readonly Vector3[] axis;
        float closed = -1f;

        /// <summary>The hand as it is in the file; fingers and palm: directions in its space. Joints in the order of Bend.</summary>
        public CrewFingers(Transform hand, Vector3 fingers, Vector3 palm, params Transform[] joints)
        {
            this.joints = joints; bind = new Quaternion[joints.Length]; axis = new Vector3[joints.Length]; bend = new float[joints.Length];
            for (int i = 0; i < joints.Length; i++) bend[i] = i < Bend.Length ? Bend[i] : Bend[(i - Bend.Length) % 3];   // the other fingers, three joints each
            Vector3 hinge = hand.rotation * Vector3.Cross(fingers, palm);
            for (int i = 0; i < joints.Length; i++)
                if (joints[i] != null) { bind[i] = joints[i].localRotation; axis[i] = Quaternion.Inverse(joints[i].parent.rotation) * hinge; }
        }

        /// <summary>0 open, 1 round a staff.</summary>
        public void Close(float close)
        {
            if (Mathf.Abs(close - closed) < 0.01f) return;
            closed = close;
            for (int i = 0; i < joints.Length; i++)
                if (joints[i] != null) joints[i].localRotation = Quaternion.AngleAxis(bend[i] * close, axis[i]) * bind[i];
        }
    }

    /// <summary>A leg or an arm: hip, knee, ankle or shoulder, elbow, wrist, world.</summary>
    public struct CrewLimb
    {
        public Vector3 from, mid, end;
        public CrewLimb(Vector3 from, Vector3 mid, Vector3 end) { this.from = from; this.mid = mid; this.end = end; }
    }

    /// <summary>What casts one man's shadow in place of his mesh, the ship's space: ten rods inside his body - thighs, shins,
    /// trunk with the coat's skirts, head, arms. Thinner than he is, or they would shade his own front.</summary>
    public class CrewShadow
    {
        public const float Within = 60f;   // m from the camera to the man himself: beyond, no man has any shadow (#243)
        public readonly Matrix4x4[] rods = new Matrix4x4[10];
        public bool made;

        /// <summary>From the pose just made. ankle: m from the ankle down to the sole.</summary>
        public void Shape(in Matrix4x4 toShip, Vector3 up, float ankle, in CrewLimb leftLeg, in CrewLimb rightLeg, in CrewLimb leftArm, in CrewLimb rightArm, Vector3 skull)
        {
            Vector3 hip = (leftLeg.from + rightLeg.from) * 0.5f, chest = (leftArm.from + rightArm.from) * 0.5f, across = rightArm.from - leftArm.from;
            Vector3 spine = (chest - hip).normalized, sole = up * (ankle * 0.8f);
            Rod(0, toShip, leftLeg.from, leftLeg.mid, 0.08f, 0.08f, across); Rod(1, toShip, rightLeg.from, rightLeg.mid, 0.08f, 0.08f, across);
            Rod(2, toShip, leftLeg.mid, leftLeg.end - sole, 0.055f, 0.055f, across); Rod(3, toShip, rightLeg.mid, rightLeg.end - sole, 0.055f, 0.055f, across);
            Rod(4, toShip, hip - spine * 0.16f, chest + spine * 0.05f, 0.19f, 0.10f, across);
            Rod(5, toShip, chest, skull + (skull - chest).normalized * 0.19f, 0.095f, 0.095f, across);
            Rod(6, toShip, leftArm.from, leftArm.mid, 0.05f, 0.05f, across); Rod(7, toShip, rightArm.from, rightArm.mid, 0.05f, 0.05f, across);
            Rod(8, toShip, leftArm.mid, leftArm.end + (leftArm.end - leftArm.mid).normalized * 0.12f, 0.042f, 0.042f, across);
            Rod(9, toShip, rightArm.mid, rightArm.end + (rightArm.end - rightArm.mid).normalized * 0.12f, 0.042f, 0.042f, across);
            made = true;
        }

        void Rod(int i, in Matrix4x4 toShip, Vector3 a, Vector3 b, float wide, float deep, Vector3 across)
        {
            Vector3 d = b - a, front = Vector3.Cross(across, d);
            float len = Mathf.Max(d.magnitude, 1e-3f);
            // the rod along d, its flat side to the front: the three axes as they are, no quaternion between
            if (front.sqrMagnitude > 1e-8f)
            {
                Vector3 y = d / len, z = front.normalized, x = Vector3.Cross(y, z);
                rods[i] = toShip * CrewGear.Axes(x * wide, d, z * deep, a);
            }
            else rods[i] = toShip * CrewGear.RodMatrix(a, d, len, wide);
        }
    }

    /// <summary>The shadows of a ship's men of one kind, one instanced draw a cascade; nothing of it is seen but the shadows.</summary>
    public class CrewShadows
    {
        const int Most = 1000;   // a call takes 1023 at most
        static Mesh rod;
        static Material material;
        readonly List<GameObject> objects = new List<GameObject>();
        Matrix4x4[] buffer = new Matrix4x4[64];   // what is drawn, written in place (#250: was a list copied out every frame)
        int count;

        public void Clear() => count = 0;

        public void Add(in Matrix4x4 toWorld, CrewShadow man)
        {
            if (!man.made) return;
            var rods = man.rods;
            if (buffer.Length < count + rods.Length) System.Array.Resize(ref buffer, Mathf.NextPowerOfTwo(count + rods.Length));
            for (int i = 0; i < rods.Length; i++) Times(toWorld, rods[i], out buffer[count++]);
        }

        /// <summary>a * b for two matrices of places (the last row 0 0 0 1): the same numbers, without the terms that are
        /// nought (#250).</summary>
        static void Times(in Matrix4x4 a, in Matrix4x4 b, out Matrix4x4 m)
        {
            m.m00 = a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20; m.m01 = a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21;
            m.m02 = a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22; m.m03 = a.m00 * b.m03 + a.m01 * b.m13 + a.m02 * b.m23 + a.m03;
            m.m10 = a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20; m.m11 = a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21;
            m.m12 = a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22; m.m13 = a.m10 * b.m03 + a.m11 * b.m13 + a.m12 * b.m23 + a.m13;
            m.m20 = a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20; m.m21 = a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21;
            m.m22 = a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22; m.m23 = a.m20 * b.m03 + a.m21 * b.m13 + a.m22 * b.m23 + a.m23;
            m.m30 = 0f; m.m31 = 0f; m.m32 = 0f; m.m33 = 1f;
        }

        public void Draw(Bounds bounds)
        {
            if (rod == null)
            {
                // no normals: the shadow pass moves a surface in along them against acne, and of a rod this thin nothing was left
                rod = RodMesh(8); rod.SetNormals(new Vector3[rod.vertexCount]);
            }
            if (material == null)
            {
                // the figures' own material: its shader is in the build for certain
                var like = Resources.Load<Material>("Crew/Gunner_Mat");
                material = like != null ? new Material(like) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
                material.name = "CrewShadow"; material.hideFlags = HideFlags.HideAndDontSave; material.enableInstancing = true;
            }
            if (Crew.AsObjects) { Objects(); return; }
            if (count == 0) return;
            var rp = new RenderParams(material) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.ShadowsOnly, receiveShadows = false, lightProbeUsage = LightProbeUsage.Off };
            for (int from = 0; from < count; from += Most) Graphics.RenderMeshInstanced(rp, rod, 0, buffer, Mathf.Min(Most, count - from), from);
        }

        void Objects()
        {
            while (objects.Count < count)
            {
                var go = new GameObject("~crewshadow") { hideFlags = HideFlags.HideAndDontSave };
                go.AddComponent<MeshFilter>().sharedMesh = rod;
                var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material; r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                objects.Add(go);
            }
            for (int i = 0; i < objects.Count; i++)
            {
                objects[i].SetActive(i < count);
                if (i >= count) continue;
                var m = buffer[i];
                objects[i].transform.SetPositionAndRotation(m.GetColumn(3), m.rotation); objects[i].transform.localScale = m.lossyScale;
            }
        }

        public void Destroy()
        {
            foreach (var o in objects) if (o != null) { if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o); }
            objects.Clear();
        }

        /// <summary>A rod along Y from 0 to 1, radius 1, closed at both ends.</summary>
        public static Mesh RodMesh(int sides)
        {
            var v = new List<Vector3>(); var nrm = new List<Vector3>(); var tri = new List<int>();
            for (int i = 0; i <= sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides; var r = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                v.Add(r); nrm.Add(r); v.Add(r + Vector3.up); nrm.Add(r);
            }
            for (int i = 0; i < sides; i++) { int k = i * 2; tri.AddRange(new[] { k, k + 1, k + 2, k + 2, k + 1, k + 3 }); }
            for (int end = 0; end < 2; end++)
            {
                int c = v.Count; Vector3 nn = end == 0 ? Vector3.down : Vector3.up;
                v.Add(nn * 0f + Vector3.up * end); nrm.Add(nn);
                for (int i = 0; i <= sides; i++) { float a = i * Mathf.PI * 2f / sides; v.Add(new Vector3(Mathf.Cos(a), end, Mathf.Sin(a))); nrm.Add(nn); }
                for (int i = 0; i < sides; i++) tri.AddRange(end == 0 ? new[] { c, c + 1 + i, c + 2 + i } : new[] { c, c + 2 + i, c + 1 + i });
            }
            var m = new Mesh { name = "CrewRod", hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(v); m.SetNormals(nrm); m.SetTriangles(tri, 0); m.RecalculateBounds();
            return m;
        }
    }
}
