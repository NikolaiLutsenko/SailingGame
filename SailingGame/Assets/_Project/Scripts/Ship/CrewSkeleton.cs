using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>One bone a pose turns, reckoned in our own numbers: reads and turns like a Transform (the world's position and
    /// rotation, what hangs on it follows), but Unity hears of it only once a pose, from CrewSkeleton.Write.</summary>
    public class CrewJoint
    {
        public readonly Transform bone;
        readonly CrewJoint parent;                  // the nearest bone above it that a pose turns
        readonly List<CrewJoint> below = new List<CrewJoint>();   // everything that hangs on it
        readonly Quaternion hang, bind;             // from the parent joint to the space the bone turns in (the still bones between); its own turn in the file
        Vector3 off;                                // m from the parent joint, in its space
        Quaternion frame, local, rot;
        Vector3 pos;
        bool stale, turned, wasTurned;

        /// <summary>The bone as it stands in the file, the figure at the world's origin; `above`: null for the hips.</summary>
        public CrewJoint(Transform bone, CrewJoint above)
        {
            this.bone = bone; parent = above;
            pos = bone.position; rot = bone.rotation; bind = local = bone.localRotation; frame = bone.parent.rotation;
            hang = above != null ? Conjugate(above.rot) * frame : frame;
            off = above != null ? Conjugate(above.rot) * (pos - above.pos) : pos;
            for (var j = above; j != null; j = j.parent) j.below.Add(this);
        }

        public Vector3 position
        {
            get { if (stale) Follow(); return pos; }
            set { if (stale) Follow(); pos = value; Moved(); }   // the hips only: the others stay on their bones
        }

        public Quaternion rotation
        {
            get { if (stale) Follow(); return rot; }
            set { if (stale) Follow(); rot = value; local = Conjugate(frame) * value; turned = true; Moved(); }
        }

        void Moved() { for (int i = 0; i < below.Count; i++) below[i].stale = true; }

        void Follow()
        {
            if (parent.stale) parent.Follow();
            frame = parent.rot * hang; rot = frame * local; pos = parent.pos + parent.rot * off;
            stale = false;
        }

        static Quaternion Conjugate(Quaternion q) => new Quaternion(-q.x, -q.y, -q.z, q.w);

        // ---- for CrewSkeleton

        internal void Scale(float s) => off *= s;

        /// <summary>As in the file again; the hips: on the figure at `at`, turned `turn`.</summary>
        internal void Reset(Vector3 at, Quaternion turn)
        {
            local = bind; turned = false; stale = parent != null;
            if (parent == null) { frame = turn * hang; rot = frame * bind; pos = at + turn * off; }
        }

        internal void Write()
        {
            if (stale) Follow();
            if (turned || wasTurned) bone.localRotation = local;
            wasTurned = turned;
        }

        /// <summary>The hips: m they were moved from where Reset put them, in the space of the bone's parent.</summary>
        internal Vector3 Moved(Vector3 at, Quaternion turn) => Conjugate(frame) * (pos - (at + turn * off));
        internal Quaternion Local { get { wasTurned = turned; return local; } }
    }

    /// <summary>The bones of one figure that a pose turns (#257: a pose asked Unity for some forty places and gave it twenty turns,
    /// each gone through the whole chain of bones). Joint: from the hips outward, then Scale; a pose is Begin, turning the
    /// joints, Write.</summary>
    public class CrewSkeleton
    {
        readonly Transform figure;
        readonly List<CrewJoint> joints = new List<CrewJoint>();
        Vector3 hipsLocal, at;
        Quaternion turn = Quaternion.identity;
        float metre = 1f;                           // of the hips' parent's space

        /// <summary>The figure stands unturned at the world's origin, its bones as in the file.</summary>
        public CrewSkeleton(Transform figure) { this.figure = figure; }

        /// <summary>This bone's joint; null: no such bone. What is above it must be taken first.</summary>
        public CrewJoint Joint(Transform bone)
        {
            if (bone == null) return null;
            CrewJoint above = null;
            for (var t = bone.parent; t != null && above == null; t = t.parent) above = joints.Find(j => j.bone == t);
            var joint = new CrewJoint(bone, above);
            joints.Add(joint);
            return joint;
        }

        /// <summary>Every joint is taken and the sizes are measured: the figure is `scale` times the file's from now on.</summary>
        public void Scale(float scale)
        {
            hipsLocal = joints[0].bone.localPosition; metre = 1f / (scale * joints[0].bone.parent.lossyScale.x);
            foreach (var j in joints) j.Scale(scale);
            figure.localScale = Vector3.one * scale;
        }

        public void Begin(Vector3 at, Quaternion turn)
        {
            this.at = at; this.turn = turn;
            for (int i = 0; i < joints.Count; i++) joints[i].Reset(at, turn);
        }

        /// <summary>The pose is made: the bones are put so.</summary>
        public void Write()
        {
            figure.SetPositionAndRotation(at, turn);
            var hips = joints[0];
            hips.bone.SetLocalPositionAndRotation(hipsLocal + hips.Moved(at, turn) * metre, hips.Local);
            for (int i = 1; i < joints.Count; i++) joints[i].Write();
        }
    }
}
