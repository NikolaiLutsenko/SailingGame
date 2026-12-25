using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// The one place the game's clock is stopped. Every window that pauses the game (menu, ship choice, statistics, the
    /// performance sweep) and the active pause hold it under their own key; the game runs again only when the last one
    /// lets go. Before this each window saved and restored Time.timeScale itself, so closing the menu during the active
    /// pause started the game again (MECHANICS.md M11.6). Also how fast it runs (<see cref="SetSpeed"/>, M11.12).
    /// </summary>
    public static class GameTime
    {
        static readonly HashSet<object> holds = new HashSet<object>();
        static float runScale = 1f;
        static float baseStep, baseParticleStep;   // the project's own physics and particle steps, at ×1

        /// <summary>How many times faster than the real clock the game runs when nothing holds it (1 = as usual).</summary>
        public static float Speed { get; private set; } = 1f;

        /// <summary>
        /// The game's speed (#332). The physics and particle steps grow with it, so a frame does as many of them at any
        /// speed; what steps on its own (ShipWake) reads <see cref="Speed"/>. A hold stays: the speed is taken as it ends.
        /// </summary>
        public static void SetSpeed(float speed)
        {
            if (baseStep <= 0f) { baseStep = Time.fixedDeltaTime; baseParticleStep = Time.maximumParticleDeltaTime; }
            Speed = runScale = speed;
            Time.fixedDeltaTime = baseStep * speed;
            Time.maximumParticleDeltaTime = baseParticleStep * speed;
            if (!Paused) Time.timeScale = speed;
        }

        /// <summary>Something holds the game stopped.</summary>
        public static bool Paused => holds.Count > 0;

        /// <summary>This key holds the game stopped.</summary>
        public static bool IsHeld(object key) => holds.Contains(key);

        /// <summary>Stops the game under <paramref name="key"/> (holding twice under one key is one hold).</summary>
        public static void Hold(object key)
        {
            if (key == null) return;
            if (holds.Count == 0 && Time.timeScale > 0f) runScale = Time.timeScale;
            holds.Add(key);
            Time.timeScale = 0f;
        }

        /// <summary>Lets go of the hold under <paramref name="key"/>; the game runs when no hold is left.</summary>
        public static void Release(object key)
        {
            if (key == null || !holds.Remove(key)) return;
            if (holds.Count == 0) Time.timeScale = runScale;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            holds.Clear();
            runScale = Speed = 1f;
            baseStep = 0f;
        }
    }
}
