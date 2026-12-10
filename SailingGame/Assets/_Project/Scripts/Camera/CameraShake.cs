using System;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Camera shake from your own broadsides and from hits on your ship ("trauma": each event adds some, it fades
    /// steadily, the shake grows with its square). Only an extra turn on top of the finished pose — never fed back
    /// into the camera's smoothing.
    /// </summary>
    [Serializable]
    public class CameraShake
    {
        [Tooltip("Shake added by each of your guns firing (0..1 scale)")]
        public float perGun = 0.045f;
        [Tooltip("Shake added when a ball hits your ship")]
        public float perHit = 0.14f;
        [Tooltip("Hits on your ship never shake the camera more than this (a whole broadside hitting home included)")]
        public float maxHit = 0.45f;
        [Tooltip("Shake from your ship running into another (or being run into), per MJ of the blow")]
        public float perCollisionMJ = 0.06f;
        [Tooltip("Collisions never shake more than this")]
        public float maxCollision = 0.75f;
        [Tooltip("Shake never goes above this")]
        public float max = 0.75f;
        [Tooltip("Rotation at full shake, degrees")]
        public float angle = 1.4f;
        [Tooltip("How fast it shakes")]
        public float frequency = 16f;
        [Tooltip("Shake fades by this much per second")]
        public float decay = 1.1f;

        float trauma;

        public void OnGunFired() => trauma = Mathf.Min(max, trauma + perGun);

        public void OnCollision(float energyMJ) =>
            trauma = Mathf.Max(trauma, Mathf.Min(maxCollision, trauma + 0.2f + perCollisionMJ * energyMJ));

        /// <summary>A blast (a magazine blowing up): 0..1 by how near it was.</summary>
        public void OnBlast(float strength) => trauma = Mathf.Max(trauma, Mathf.Min(max, strength));

        public void OnShipHit() => trauma = Mathf.Max(trauma, Mathf.Min(maxHit, trauma + perHit));

        /// <summary>This frame's extra turn (scaled, e.g. stronger on deck) and the fade.</summary>
        public Quaternion Tick(float dt, float scale)
        {
            if (trauma <= 0f) return Quaternion.identity;
            float k = trauma * trauma * angle * scale;
            float time = Time.unscaledTime * frequency;
            float px = (Mathf.PerlinNoise(time, 0.3f) - 0.5f) * 2f;
            float py = (Mathf.PerlinNoise(1.7f, time) - 0.5f) * 2f;
            float pz = (Mathf.PerlinNoise(time, 5.1f) - 0.5f) * 2f;
            trauma = Mathf.Max(0f, trauma - decay * dt);
            return Quaternion.Euler(px * k, py * k, pz * k * 0.5f);
        }
    }
}
