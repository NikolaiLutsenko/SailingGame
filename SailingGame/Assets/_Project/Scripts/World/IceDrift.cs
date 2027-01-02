using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// A small iceberg or a middling floe that a ship has struck (MECHANICS.md M21.9, #403): it gives way, drifts, turns and
    /// leans, comes to rest in the ice round it, and then goes slowly back to its place. Made by <see cref="IceField.Loose"/> at the first touch; the rest stand.
    /// </summary>
    public sealed class IceDrift
    {
        public readonly bool berg;
        /// <summary>Its number in <see cref="IceField.Bergs"/> or <see cref="IceField.Floes"/>.</summary>
        public readonly int index;
        public readonly float radius, mass;
        /// <summary>0 — the smallest, 1 — the largest that gives way at all.</summary>
        public readonly float large;
        public readonly Vector2 rest;
        readonly Vector2[] home;        // the outline from its middle, as it stood
        readonly float inertia;

        public Vector2 centre, velocity;
        public float yaw, spin;         // rad, rad/s; + turns x toward z
        /// <summary>How its top leans: the way and the angle, rad.</summary>
        public Vector2 lean;
        Vector2 leaning;
        public Vector2 wasCentre, wasLean;      // a step ago: drawn between the two
        public float wasYaw;
        public bool Awake { get; private set; }
        /// <summary>Cells of the field's grid it is filed in.</summary>
        internal RectInt cells;
        float still, calm;

        /// <summary>Left alone this long it starts back to where it stood, s; no faster than this, m/s and rad/s. The bot's chart
        /// keeps it there (the user).</summary>
        const float BackAfter = 15f, BackSpeed = 0.3f, BackTurn = 0.02f;

        /// <summary>A ship feels less of the ice than there is: what weighs a hundred ships would stand like a rock. kg.</summary>
        static float Felt(float real) => 1.2e6f * Mathf.Pow(real / 6e6f, 0.45f);

        public IceDrift(bool berg, int index, Vector2 centre, float radius, float realMass, Vector2[] outline)
        {
            this.berg = berg; this.index = index; this.radius = radius;
            rest = this.centre = wasCentre = centre;
            mass = Felt(realMass);
            large = Mathf.InverseLerp(5e5f, 6e6f, mass);
            inertia = 0.5f * mass * radius * radius;
            home = new Vector2[outline.Length];
            for (int i = 0; i < home.Length; i++) home[i] = outline[i] - centre;
        }

        public Vector3 VelocityAt(Vector3 p) =>
            new Vector3(velocity.x - spin * (p.z - centre.y), 0f, velocity.y + spin * (p.x - centre.x));

        float Arm(Vector3 p, Vector3 dir) => (p.x - centre.x) * dir.z - (p.z - centre.y) * dir.x;

        /// <summary>How easily a push along dir at p moves the ice there, 1/kg.</summary>
        public float InvMass(Vector3 p, Vector3 dir)
        {
            float arm = Arm(p, dir);
            return 1f / mass + arm * arm / inertia;
        }

        public void Push(Vector3 impulse, Vector3 p)
        {
            var dv = new Vector2(impulse.x, impulse.z) / mass;
            velocity += dv;
            if (dv.sqrMagnitude > 0.01f) calm = 0f;
            spin += Arm(p, impulse) / inertia;
            // struck at the sea, above the middle of its weight: the top goes first
            leaning += dv * ((berg ? 0.3f : 0.15f) / Mathf.Max(radius, 6f));
            Wake();
        }

        public void Shift(Vector2 by)
        {
            centre += by;
            if (by.sqrMagnitude > 1e-6f) Wake();
        }

        /// <summary>At once back where it stood, and still (PerfSweep).</summary>
        internal void Home()
        {
            centre = wasCentre = rest;
            velocity = lean = leaning = wasLean = Vector2.zero;
            yaw = wasYaw = spin = 0f;
            Awake = false;
        }

        void Wake() { Awake = true; still = 0f; }

        /// <summary>One physics step: the water and the small ice round it stop it. thick: how thick that lies, 0 … 1.</summary>
        internal void Step(float dt, float thick)
        {
            wasCentre = centre; wasYaw = yaw; wasLean = lean;
            float keep = Mathf.Exp(-dt / (Mathf.Lerp(9f, 3.5f, large) * (1f - 0.4f * thick)));
            calm += dt;
            Vector2 home_ = rest - centre;
            bool back = calm > BackAfter;
            Vector2 drift = back ? Vector2.ClampMagnitude(home_ * 0.1f, BackSpeed) : Vector2.zero;
            float turning = back ? Mathf.Clamp(-yaw * 0.1f, -BackTurn, BackTurn) : 0f;
            velocity = drift + (velocity - drift) * keep;
            spin = Mathf.Clamp(turning + (spin - turning) * keep, -0.3f, 0.3f);
            centre += velocity * dt;
            yaw += spin * dt;
            float pace = 2f * Mathf.PI / (4f + 0.8f * Mathf.Sqrt(radius));
            leaning += (-lean * (pace * pace) - leaning * (0.5f * pace)) * dt;
            lean = Vector2.ClampMagnitude(lean + leaning * dt, 0.14f);
            bool there = home_.sqrMagnitude < 0.01f && Mathf.Abs(yaw) * radius < 0.1f;
            still = there && velocity.sqrMagnitude < 4e-4f && Mathf.Abs(spin) * radius < 0.02f && lean.sqrMagnitude < 4e-6f && leaning.sqrMagnitude < 4e-6f ? still + dt : 0f;
            if (still < 1f) return;
            Awake = false;
            centre = rest; yaw = 0f;
            velocity = Vector2.zero; spin = 0f; lean = leaning = Vector2.zero;
            wasCentre = centre; wasYaw = yaw; wasLean = lean;
        }

        internal void Outline(Vector2[] into)
        {
            float c = Mathf.Cos(yaw), s = Mathf.Sin(yaw);
            for (int i = 0; i < home.Length; i++)
                into[i] = new Vector2(centre.x + home[i].x * c - home[i].y * s, centre.y + home[i].x * s + home[i].y * c);
        }

        /// <summary>Where it is between the last two steps (t: 0 … 1).</summary>
        public void Drawn(float t, out Vector2 at, out float turned, out Vector2 leans)
        {
            at = Vector2.Lerp(wasCentre, centre, t);
            turned = Mathf.Lerp(wasYaw, yaw, t);
            leans = Vector2.Lerp(wasLean, lean, t);
        }
    }
}
