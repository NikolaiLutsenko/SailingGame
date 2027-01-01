using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>One move of a live actor (MECHANICS.md M3.20): the turn of every bone from the figure's rest, in the figure's
    /// own space - x to his right, y up, z ahead - and where the hips are, in lengths of his legs. Made by
    /// Tools/Blender/Crew/bake_moves.py; fits every figure of HumanBuilder whatever his build.</summary>
    public class CrewMove
    {
        public string name;
        public float rate;                      // frames a second
        public int frames;
        public bool loops;
        public float pace;                      // lengths of his legs a second the actor himself walked; 0: he stays
        public Vector3[] hips;
        public Quaternion[] turns;              // frame by frame, CrewMoves.Joints of each
        public float Seconds => (loops ? frames : frames - 1) / rate;
    }

    /// <summary>The actor's moves, read once from Resources/Crew/Moves.</summary>
    public static class CrewMoves
    {
        /// <summary>The bones of a move in the order of the file, by Mixamo's names.</summary>
        public static readonly string[] Names =
        {
            "Hips", "Spine", "Spine1", "Spine2", "Neck", "Head",
            "LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand", "LeftUpLeg", "LeftLeg", "LeftFoot", "LeftToeBase",
            "RightShoulder", "RightArm", "RightForeArm", "RightHand", "RightUpLeg", "RightLeg", "RightFoot", "RightToeBase",
        };
        public const int Joints = 22;

        static Dictionary<string, CrewMove> moves;

        /// <summary>Null: no such move, or no file of moves at all.</summary>
        public static CrewMove Get(string name)
        {
            if (moves == null) Load();
            return moves.TryGetValue(name, out var m) ? m : null;
        }

        /// <summary>The same move of a left-handed man, name + "_m": two men side by side do not do the same with the same hand.</summary>
        static CrewMove Mirrored(CrewMove m)
        {
            var o = new CrewMove { name = m.name + "_m", rate = m.rate, frames = m.frames, loops = m.loops, pace = m.pace, hips = new Vector3[m.frames], turns = new Quaternion[m.turns.Length] };
            for (int f = 0; f < m.frames; f++)
            {
                o.hips[f] = new Vector3(-m.hips[f].x, m.hips[f].y, m.hips[f].z);
                for (int j = 0; j < Joints; j++)
                {
                    var q = m.turns[f * Joints + (j < 6 ? j : j < 14 ? j + 8 : j - 8)];     // the trunk its own, the left from the right
                    o.turns[f * Joints + j] = new Quaternion(q.x, -q.y, -q.z, q.w);
                }
            }
            return o;
        }

        static void Load()
        {
            moves = new Dictionary<string, CrewMove>();
            var file = Resources.Load<TextAsset>("Crew/Moves");
            if (file == null) { Debug.LogWarning("[Crew] no moves at Resources/Crew/Moves: the men are posed by code alone"); return; }
            using var r = new System.IO.BinaryReader(new System.IO.MemoryStream(file.bytes));
            if (Encoding.ASCII.GetString(r.ReadBytes(8)) != "CREWMOV1") { Debug.LogWarning("[Crew] Resources/Crew/Moves is of another make"); return; }
            int count = r.ReadInt32(), joints = r.ReadInt32();
            if (joints != Joints) { Debug.LogWarning($"[Crew] the moves have {joints} bones, not {Joints}"); return; }
            for (int i = 0; i < count; i++)
            {
                var m = new CrewMove { name = Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte())), rate = r.ReadSingle(), frames = r.ReadInt32(), loops = r.ReadByte() != 0, pace = r.ReadSingle() };
                m.hips = new Vector3[m.frames]; m.turns = new Quaternion[m.frames * Joints];
                for (int f = 0; f < m.frames; f++)
                {
                    m.hips[f] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    for (int j = 0; j < Joints; j++)
                        m.turns[f * Joints + j] = new Quaternion(r.ReadInt16(), r.ReadInt16(), r.ReadInt16(), r.ReadInt16()).normalized;
                }
                moves[m.name] = m;
            }
            foreach (string name in new[] { "idle", "idle2", "break1", "break2", "break3", "break4", "break5", "bandage", "talk", "show" })
                if (moves.TryGetValue(name, out var m)) { var other = Mirrored(m); moves[other.name] = other; }
            Resources.UnloadAsset(file);
        }
    }

    /// <summary>What an actor's man does this moment: one move, or one going over into another.</summary>
    public class CrewActor
    {
        const float Over = 0.45f;               // s one move takes to go over into the next

        public readonly Quaternion[] turns = new Quaternion[CrewMoves.Joints];
        public Vector3 hips;                    // in lengths of his legs
        public CrewMove Move => now;
        /// <summary>A move that does not loop has come to its end (nearly: the next one starts as it fades).</summary>
        public bool Ended => now != null && !now.loops && time > now.Seconds - Over;

        CrewMove now, was;
        float time, wasTime, mix = 1f;

        /// <summary>He goes over to this move, from its `at`-th second; the same move goes on.</summary>
        public void Play(CrewMove move, float at = 0f)
        {
            if (move == null || move == now) return;
            was = now; wasTime = time; now = move; time = at; mix = was == null ? 1f : 0f;
        }

        /// <summary>Led by his work: the move stands at `part` of its length, 0..1; `over`: as in Tick.</summary>
        public void Lead(float part, float over) { if (now != null) { time = Mathf.Clamp01(part) * (now.loops ? now.Seconds * 0.9999f : now.Seconds); Tick(0f, over); } }

        /// <summary>dt: s of the move; over: s of the man's own time, in which one move fades into the next.</summary>
        public void Tick(float dt, float over)
        {
            if (now == null) return;
            time += dt; if (now.loops) time = Mathf.Repeat(time, now.Seconds);
            if (mix < 1f) { mix = Mathf.Min(1f, mix + over / Over); wasTime += over; if (was.loops) wasTime = Mathf.Repeat(wasTime, was.Seconds); }
            Sample(now, time, 1f);
            if (mix < 1f) Sample(was, wasTime, 1f - Mathf.SmoothStep(0f, 1f, mix));
        }

        /// <summary>The move at second t laid over what is there, `weight` of the way.</summary>
        void Sample(CrewMove m, float t, float weight)
        {
            float x = Mathf.Max(t * m.rate, 0f); int a = (int)x, b; float u = x - a;
            if (m.loops) { a %= m.frames; b = (a + 1) % m.frames; }
            else { a = Mathf.Min(a, m.frames - 1); b = Mathf.Min(a + 1, m.frames - 1); }
            hips = Vector3.LerpUnclamped(hips, Vector3.LerpUnclamped(m.hips[a], m.hips[b], u), weight);
            a *= CrewMoves.Joints; b *= CrewMoves.Joints;
            for (int j = 0; j < CrewMoves.Joints; j++)
            {
                var q = Near(m.turns[a + j], m.turns[b + j], u);
                turns[j] = weight >= 1f ? q : Near(turns[j], q, weight);
            }
        }

        /// <summary>Between two turns, the short way.</summary>
        static Quaternion Near(in Quaternion a, in Quaternion b, float u)
        {
            float v = 1f - u, s = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0f ? -u : u;
            float x = a.x * v + b.x * s, y = a.y * v + b.y * s, z = a.z * v + b.z * s, w = a.w * v + b.w * s;
            float k = 1f / Mathf.Sqrt(x * x + y * y + z * z + w * w);
            return new Quaternion(x * k, y * k, z * k, w * k);
        }
    }
}
