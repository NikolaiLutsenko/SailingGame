using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// How she sails the plotted course while the wind changes (MECHANICS.md M22.7, #386): the planned track, her place on it, and
    /// what of it stays when it is planned anew. A tack begun is sailed to where it was meant to end while the wind allows it,
    /// so a change of the wind never makes it longer. The game's UI/CareerCourse and the check outside it (--shifts) use the same.
    /// </summary>
    public sealed class WorldTrack
    {
        /// <summary>The wind has changed this much since the plan, degrees and share of its speed: the plan is looked at again.</summary>
        const float Turned = 6f, Fresher = 0.2f;
        /// <summary>Waiting she tries again after less.</summary>
        const float TurnedWaiting = 2f, FresherWaiting = 0.05f;
        /// <summary>Into a strait she was stopped by she goes with this much room to spare, so that she does not turn back and forth.</summary>
        const float Spare = 1.05f;
        /// <summary>The next of the track is made when this is left of it, m along the course: more than half a day to windward.</summary>
        const float PlanBefore = 14000f;
        /// <summary>The old track stays while the new one is no quicker than this.</summary>
        const float Worth = 1.05f;
        /// <summary>Going about she has this share of her way, until the loss is made up.</summary>
        const float AboutWay = 0.5f;
        /// <summary>The least way she makes, m/s over the map.</summary>
        const float Least = 0.5f;

        public double x, z;
        public float along, heading;
        public readonly List<Tacks.Point> track = new List<Tacks.Point>();
        /// <summary>The point of the track ahead of her.</summary>
        public int leg;
        float slow;          // m still to be lost by going about
        public bool whole;
        /// <summary>The strait she cannot pass, if any.</summary>
        public Tacks shut;
        float madeFrom, madeWind = -1f;

        // what is being planned: from here on it takes the track's place, until then she goes no further than that
        int join = -1;
        Tacks.Point joint;
        ShipWind asked;
        bool byWind;
        float dropped;       // of the course since that was asked for, m

        /// <summary>She lies before the strait, waiting for another wind.</summary>
        public bool Waiting => shut != null && leg >= track.Count;
        public struct Ask
        {
            public float x, z, along, heading;
            public ShipWind wind;
            /// <summary>She was to go about there.</summary>
            public bool turn;
        }

        public void Drop()
        {
            track.Clear();
            leg = 0;
            slow = 0f;
            whole = false;
            shut = null;
            join = -1;
            madeWind = -1f;
        }

        /// <summary>The course goes on beyond its old end.</summary>
        public void Longer() { whole = false; }

        /// <summary>So much of the course is over and taken off its beginning, m.</summary>
        public void Passed(float length)
        {
            along = Math.Max(0f, along - length);
            for (int k = 0; k < track.Count; k++) { var p = track[k]; p.at -= length; track[k] = p; }
            joint.at -= length;
            if (shut != null) shut.gateAt -= length;
            dropped += length;
        }

        /// <summary>What was asked for is not wanted any more.</summary>
        public void Forget() { join = -1; }

        /// <summary>Whether a plan is needed now, and from where. Then <see cref="Take"/> or <see cref="Forget"/>.</summary>
        /// <param name="ahead">how far she goes while it is made, m</param>
        /// <param name="seconds">so much of the track there has to be at the least, at ×1</param>
        public bool Needs(ShipWind wind, float ahead, float seconds, out Ask ask)
        {
            ask = default;
            dropped = 0f;
            float turned = Math.Abs((float)Math.IEEERemainder(wind.from - madeFrom, 360.0)), fresher = Math.Abs(wind.wind / Math.Max(madeWind, 0.1f) - 1f);
            byWind = madeWind < 0f || turned > (Waiting ? TurnedWaiting : Turned) || fresher > (Waiting ? FresherWaiting : Fresher);
            bool ends = !Waiting && !whole && (leg >= track.Count || shut == null && track[track.Count - 1].at - along < PlanBefore || shut == null && Shorter(wind, seconds));
            if (!byWind && !ends) return false;

            asked = shut != null ? wind.Roomier(Spare) : wind;
            ask = new Ask { x = (float)x, z = (float)z, along = along, heading = heading, wind = asked };
            join = -1;
            if (leg >= track.Count) return true;
            int k = byWind ? leg : track.Count - 1;
            float px = (float)x, pz = (float)z, s = along;
            if (byWind)
                for (; ; k++)
                {
                    // to the end of the leg she will be on then, if this wind lets her sail it on; else about where she is then
                    float dx = track[k].x - px, dz = track[k].z - pz, d = Far(dx, dz);
                    if (d > ahead * 1.5f && !Fits(track[k], dx, dz, wind))
                    {
                        float t = ahead / d;
                        joint = track[k];
                        (joint.x, joint.z, joint.at) = (px + dx * t, pz + dz * t, s + (track[k].at - s) * t);
                        break;
                    }
                    joint = track[k];
                    if (d >= ahead || k == track.Count - 1) break;
                    ahead -= d;
                    (px, pz, s) = (track[k].x, track[k].z, track[k].at);
                }
            else
            {
                joint = track[k];
                if (k > leg) (px, pz) = (track[k - 1].x, track[k - 1].z);
            }
            join = k;
            if (Far(joint.x - px, joint.z - pz) > 1f) ask.heading = (float)(Math.Atan2(joint.x - px, joint.z - pz) * 180 / Math.PI);
            (ask.x, ask.z, ask.along) = (joint.x, joint.z, joint.at);
            if (k < track.Count - 1 && joint.x == track[k].x && joint.z == track[k].z)
            {
                float was = wind.Angle(joint.x - px, joint.z - pz), next = wind.Angle(track[k + 1].x - joint.x, track[k + 1].z - joint.z);
                ask.turn = was * next < 0f && Math.Abs(was) + Math.Abs(next) < 200f;
            }
            return true;
        }

        bool Shorter(ShipWind wind, float seconds)
        {
            float px = (float)x, pz = (float)z;
            for (int k = leg; k < track.Count && seconds > 0f; k++)
            {
                float dx = track[k].x - px, dz = track[k].z - pz;
                seconds -= Time(wind, dx, dz, Far(dx, dz), track[k].loss);
                (px, pz) = (track[k].x, track[k].z);
            }
            return seconds > 0f;
        }

        /// <summary>True: the track is another now; false: the old one is as good still and stays.</summary>
        public bool Take(Tacks plan)
        {
            if (dropped > 0f)
            {
                for (int k = 0; k < plan.track.Count; k++) { var p = plan.track[k]; p.at -= dropped; plan.track[k] = p; }
                plan.gateAt -= dropped;
                dropped = 0f;
            }
            (madeFrom, madeWind) = (asked.from, asked.wind);
            bool joined = join >= 0, open = shut == null && !plan.blocked;
            if (joined && byWind && open && track.Count > 0 && Good(plan)) { join = -1; return false; }
            if (joined)
            {
                track.RemoveRange(join, track.Count - join);
                track.Add(joint);
            }
            else
            {
                track.Clear();
                leg = 0;
                slow = plan.track.Count > 0 ? plan.track[0].loss : 0f;
            }
            join = -1;
            track.AddRange(plan.track);
            whole = plan.whole;
            shut = plan.blocked || plan.track.Count == 0 && !plan.whole ? plan : null;
            return true;
        }

        /// <summary>The planning failed: she stays till the wind is another.</summary>
        public void Fail()
        {
            Drop();
            shut = new Tacks { blocked = true };
            (madeFrom, madeWind) = (asked.from, asked.wind);
        }

        /// <summary>She can sail this leg on: not too near the wind, nor, in tacks, so far off it that they are to no purpose.</summary>
        static bool Fits(Tacks.Point p, float dx, float dz, ShipWind w)
        {
            float a = Math.Abs(w.Angle(dx, dz));
            return w.Speed(a) > 0f && (!w.Close(a) || a >= p.off - 2f) && (!p.tack || a <= Math.Max(p.off, w.beat) + 15f);
        }

        /// <summary>The rest of the track is still as good as the new plan.</summary>
        bool Good(Tacks plan)
        {
            float px = joint.x, pz = joint.z, time = 0f, end = track[track.Count - 1].at;
            if (!whole && end - joint.at < PlanBefore) return false;   // it has to be made longer anyway
            if (Far(track[join].x - joint.x, track[join].z - joint.z) > 1f) return false;   // the leg was cut
            for (int k = join + 1; k < track.Count; k++)
            {
                float dx = track[k].x - px, dz = track[k].z - pz, d = Far(dx, dz);
                if (d > 1f && !Fits(track[k], dx, dz, asked)) return false;
                time += Time(asked, dx, dz, d, track[k].loss);
                (px, pz) = (track[k].x, track[k].z);
            }
            float to = plan.track.Count > 0 ? plan.track[plan.track.Count - 1].at : joint.at;
            return time / Math.Max(end - joint.at, 1f) <= plan.time / Math.Max(to - joint.at, 1f) * Worth;
        }

        static float Time(ShipWind w, float dx, float dz, float d, float loss) =>
            d / Math.Max(w.Speed(w.Angle(dx, dz)), Least) + loss / Math.Max(w.Speed(w.beat), Least);

        static float Far(float dx, float dz) => (float)Math.Sqrt(dx * dx + dz * dz);

        /// <summary>Sails for so many seconds at ×1, <paramref name="least"/> m/s at the least. Returns those that went by; <paramref name="come"/> — she is at
        /// the course's end. While the next of the track is still being made she stops at the end of what is known.</summary>
        public double Sail(double go, ShipWind wind, float least, out bool come)
        {
            double all = go;
            come = false;
            if (Waiting) return go;
            while (go > 0 && leg < track.Count)
            {
                bool held = leg == join;
                var p = held ? joint : track[leg];
                double dx = p.x - x, dz = p.z - z, d = Math.Sqrt(dx * dx + dz * dz);
                if (d > 1.0) heading = (float)((Math.Atan2(dx, dz) * 180.0 / Math.PI + 360.0) % 360.0);
                double v = Math.Max(wind.Speed(wind.Angle((float)dx, (float)dz)), least);
                if (slow > 0f) v *= AboutWay;
                double step = Math.Min(go * v, slow > 0f ? Math.Min(d, slow + 0.01) : d);
                go -= step / v;
                if (step >= d)
                {
                    (x, z, along) = (p.x, p.z, p.at);
                    if (held) break;
                    leg++;
                    slow = leg < track.Count ? track[leg].loss : 0f;
                }
                else
                {
                    x += dx / d * step;
                    z += dz / d * step;
                    along += (p.at - along) * (float)(step / d);
                    if (slow > 0f) slow = Math.Max(0f, slow - (float)step);
                }
            }
            come = whole && leg >= track.Count;
            return all - go;
        }

        /// <summary>Her track from where she is (not included), as far as she comes in so many seconds at ×1: further the wind is
        /// not known. Returns the seconds left over when the track itself ends before.</summary>
        public float Line(ShipWind wind, float seconds, List<(float x, float z)> into)
        {
            into.Clear();
            float px = (float)x, pz = (float)z;
            for (int k = leg; k < track.Count; k++)
            {
                float dx = track[k].x - px, dz = track[k].z - pz, d = Far(dx, dz), t = Time(wind, dx, dz, d, k == leg ? slow : track[k].loss);
                if (t > seconds)
                {
                    float part = seconds / t;
                    into.Add((px + dx * part, pz + dz * part));
                    return 0f;
                }
                seconds -= t;
                (px, pz) = (track[k].x, track[k].z);
                into.Add((px, pz));
            }
            return seconds;
        }
    }
}
