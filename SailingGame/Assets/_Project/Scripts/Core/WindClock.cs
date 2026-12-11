using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// The clock of the wind and the sails: the game's own, but it can run on while the game stands (the sails' performance
    /// test: the same picture for every step, the canvas alive).
    /// </summary>
    public static class WindClock
    {
        /// <summary>Runs on while the game is paused.</summary>
        public static bool RunsPaused;
        static double ahead;        // how far it has run on, s (kept after: no jump in the gusts)
        static int frame = -1;

        static float Extra => RunsPaused && Time.deltaTime <= 0f ? Mathf.Min(Time.unscaledDeltaTime, 0.1f) : 0f;

        public static float DeltaTime => Time.deltaTime + Extra;

        public static float Now
        {
            get
            {
                if (frame != Time.frameCount) { frame = Time.frameCount; ahead += Extra; }
                return Time.time + (float)ahead;
            }
        }
    }
}
