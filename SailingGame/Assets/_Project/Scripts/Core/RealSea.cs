namespace SailingGame.Core
{
    /// <summary>
    /// The fix on trial RealSea (ShipAI.Fix.RealSea, battle level, MECHANICS.md M8.9, #134): a heavier ship on a lower,
    /// smoother sea — the user compared the game with Naval Action (2026-12-13: waves too big, the ship feels like a toy;
    /// her periods were those of a 1:6–1:9 model). Off — every system runs exactly as before; on (BattleManager at a
    /// battle's start, for every ship, the player's too, and the sea) — the numbers below. One place to tune them.
    /// </summary>
    public static class RealSea
    {
        /// <summary>On for this battle (BattleManager.SetBattleFixes).</summary>
        public static bool On { get; private set; }

        /// <summary>The flag changed (the sea re-makes its spectrum, the hulls their mass and inertia).</summary>
        public static event System.Action Changed;

        public static void Set(bool on)
        {
            if (on == On) return;
            On = on;
            Changed?.Invoke();
        }

        // ------------------------------------------------------------------ the hull in the water (ShipBuoyancy)

        /// <summary>Roll radius of gyration, × beam (off: 0.35).</summary>
        public const float RollGyration = 0.45f;
        /// <summary>Added mass of water: roll inertia × (1 + this).</summary>
        public const float AddedRoll = 0.2f;
        /// <summary>Added mass of water: heave mass and pitch inertia × (1 + this).</summary>
        public const float AddedHeavePitch = 0.8f;
        /// <summary>The centre of mass this share of its depth under the waterline (scene's centerOfMassBelowWaterline × this)…</summary>
        public const float CenterOfMassDepth = 0.5f;
        /// <summary>…but never so high that the metacentric height falls under this share of the beam.</summary>
        public const float MinMetacentricHeight = 0.1f;
        /// <summary>The added heave mass acts on the water's push off the weight she carries (her own, water in the hold, lost
        /// buoyancy, wrecks over the side — known each step) and off a slow mean, this many seconds, of what is left over:
        /// waves of 5–15 s, not water coming into the hold.</summary>
        public const float AddedMassMean = 20f;
        /// <summary>The hull feels the water averaged over this share of her length along her (waves shorter than it hardly rock her).</summary>
        public const float WaterSmoothing = 1f / 6f;
        /// <summary>× the broadside's roll kick (ShipCannons.heelKick, a set roll rate): with the roll period ~2× longer
        /// the same kick heeled her ~2× more (8.6° → 15.8° median a broadside, rs_on 2026-12-13); × 0.25 → ~4°.</summary>
        public const float HeelKick = 0.25f;

        // ------------------------------------------------------------------ the sea (OceanFFT, OceanCpu)

        /// <summary>Wave energy × this (height × 0.6), on the card and on the processor alike.</summary>
        public const float WaveEnergy = 0.36f;
        /// <summary>Horizontal displacement of the waves (off: the scene's choppiness, 1.1).</summary>
        public const float Choppiness = 0.8f;

        // ------------------------------------------------------------------ the helm (ShipHelmControl) and the bot's model of it

        /// <summary>Seconds to move the rudder from centre to hard over (off: the scene's rudderTime, 1.5).</summary>
        public const float RudderTime = 5.5f;
        /// <summary>The yaw rate closes on the asked one at this rate, 1/s, for a ship of YawLength (off: 1.5 + the angular drag fed forward).</summary>
        public const float YawGain = 0.6f;
        /// <summary>The yaw rate changes by at most this, rad/s², for a ship of YawLength (off: 0.08 on the whole push).</summary>
        public const float YawAccelMax = 0.015f;
        /// <summary>Hull length the two above are for (HMS Victory); a shorter ship × YawLength / length, up to YawShortMax.</summary>
        public const float YawLength = 59f;
        public const float YawShortMax = 1.5f;
        /// <summary>Way: gaining it this many times slower than the sails' push alone (off: ShipHelmControl.GainSlower 1.7).</summary>
        public const float GainSlower = 5f;
        /// <summary>Way: losing it this many times slower than the water's drag alone (off: ShipHelmControl.CoastSlower 2).</summary>
        public const float CoastSlower = 6f;
        /// <summary>The keel's resistance to sideways drift, 1/s (off: the scene's lateralDrag, 1.5).</summary>
        public const float LateralDrag = 0.7f;

        // ------------------------------------------------------------------ the camera (player only, FreeMode)

        /// <summary>Seconds the free camera's pivot takes to follow the ship up and down (the horizontal stays tight).</summary>
        public const float CameraHeave = 1.5f;
        /// <summary>The free camera's start height angle, degrees (off: the scene's startPitch, 14).</summary>
        public const float CameraStartPitch = 9f;

        /// <summary>× the yaw gain and limit for a hull of this length: 1 for Victory, up to YawShortMax for a short one.</summary>
        public static float YawScale(float length) =>
            UnityEngine.Mathf.Clamp(YawLength / UnityEngine.Mathf.Max(length, 1f), 1f, YawShortMax);
    }
}
