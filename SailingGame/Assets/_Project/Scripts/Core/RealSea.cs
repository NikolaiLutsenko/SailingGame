namespace SailingGame.Core
{
    /// <summary>
    /// A heavier ship on a lower, smoother sea (MECHANICS.md M8.9, #134) — the user compared the game with Naval Action
    /// (2026-12-13: waves too big, the ship feels like a toy; her periods were those of a 1:6–1:9 model). On trial as
    /// ShipAI.Fix.RealSea, made the game's own the same day (the user's decision). The numbers for every ship, the player's
    /// too, the sea and the free camera; they override the scene's values where noted. One place to tune them.
    /// </summary>
    public static class RealSea
    {
        // ------------------------------------------------------------------ the hull in the water (ShipBuoyancy)

        /// <summary>Roll radius of gyration, × beam (before 2026-12-13: 0.35).</summary>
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
        /// <summary>Horizontal displacement of the waves (before 2026-12-13: the scene's choppiness, 1.1).</summary>
        public const float Choppiness = 0.8f;
        // ------------------------------------------------------------------ the swell (#164, MECHANICS.md M8.11)
        /// <summary>Swell significant height with no wind, m, and what each m/s of the battle's mean wind adds: long waves
        /// from far-off weather that carry the hull (the wind's own sea peaks at 48–86 m, shorter than a ship of the line,
        /// and her length cancels most of it).</summary>
        public const float SwellBase = 1.2f, SwellPerWind = 0.24f;   // × 2 of the first trial (0.6, 0.12): the user, 2026-12-14, "in the open sea ×2 looks right"
        /// <summary>Swell peak period, s, with no wind, and what each m/s of the battle's mean wind adds (7 m/s ≈ 10.8 s,
        /// 180 m; storm 12.5 m/s ≈ 12.1 s, 230 m). Was 11 s for any wind (2026-12-14, the first trial).</summary>
        public const float SwellPeriodBase = 9f, SwellPeriodPerWind = 0.25f;
        /// <summary>Degrees the swell runs off the battle's mean wind (it came from elsewhere), and its spread ± degrees.</summary>
        public const float SwellOffset = 25f, SwellSpread = 15f;
        /// <summary>Width of the swell's band of wave lengths: σ of ln k.</summary>
        public const float SwellBand = 0.2f;
        /// <summary>The career (M8.16, #328, the user: "in 10 km from the islands the waves 50% higher"): × the long and the shorter
        /// waves far from land, × all of them right behind a big island.</summary>
        public const float FarLong = 1.5f, FarShort = 1.2f, Lee = 0.4f;
        /// <summary>How much the hull rolls with the waves (ShipBuoyancy.waveRollResponse, over the scene's 0.4): each side
        /// feels this share of its own water height. 2026-12-14 (#164, the user: "0.6 looks right").</summary>
        public const float WaveRollResponse = 0.6f;
        /// <summary>Share of the water's rising speed the point damping takes as the water's own (#164): 1 lifted her off a
        /// rising crest too boldly, 0 (the world) hung her in the air off a falling one.</summary>
        public const float DampingWaterShare = 0.5f;
        /// <summary>The added heave mass stays whole while this share of her hull is wet, then fades to none out of the water.</summary>
        public const float AddedMassWetFull = 0.35f;
        /// <summary>Added mass of water in heave alone, × (1 + this) (#164; was AddedHeavePitch 0.8 for heave too: she rose and
        /// fell as in syrup, "pops up, then falls slowly"). Pitch keeps AddedHeavePitch.</summary>
        public const float AddedHeave = 0.4f;
        /// <summary>Heave damping, share of critical (#164; over the scene's ShipBuoyancy.damping 0.35): she overshot the
        /// waterline off a crest.</summary>
        public const float HeaveDamping = 0.45f;
        /// <summary>The swell among the ice (#164): × this — it comes from far over open water, the ice's short fetch is
        /// not its (was × √ of the fetch share, 0.6, like the wind's sea: "too small in the winter sea").</summary>
        public const float SwellInIce = 0.85f;
        // ------------------------------------------------------------------ the sea's zones by the map (#164, M8.12; IslandMap.Zones)
        /// <summary>Waves in closed water (a lagoon, an archipelago's inside): × lerp(this, 1, openness).</summary>
        public const float ZoneShelter = 0.4f;
        /// <summary>Over the shelf the long waves shoal: × this at most (on an open coast).</summary>
        public const float ShoalGain = 1.5f;
        /// <summary>…the shorter ones × (1 + this) more: they slow and steepen, the waves there look shorter.</summary>
        public const float ShoalShortBoost = 0.6f;
        /// <summary>Shoaling foam strength (the breaking band over the shelf).</summary>
        public const float ShoalFoam = 0.6f;

        // ------------------------------------------------------------------ the helm (ShipHelmControl) and the bot's model of it

        /// <summary>Seconds to move the rudder from centre to hard over (before 2026-12-13: the scene's rudderTime, 1.5).</summary>
        public const float RudderTime = 5.5f;
        /// <summary>#386 (M7.3): seconds from hard over back to centre at WaySpeed m/s: the water pushes the blade home, so
        /// × (WaySpeed / her way) ^ RudderEaseWay, never under RudderEaseMin nor over RudderTime.</summary>
        public const float RudderEase = 3.5f, RudderEaseWay = 0.5f, RudderEaseMin = 2f;
        /// <summary>The way RudderEase is given at, m/s.</summary>
        public const float WaySpeed = 8f;
        // #386 (M7.3), the user: start from real ships. Lengths and ratios to her way, so a path is a real ship's path, only
        // run SailPolar.gameSpeedMultiplier times quicker (Knob.Pace moves that)
        /// <summary>Turning radius under full sail, the helm hard over, hull lengths, at any speed.</summary>
        public const float TurnRadiusLengths = 4f;
        /// <summary>A swing builds and dies in the time she sails this many of her lengths.</summary>
        public const float SwingLengths = 1.5f;
        /// <summary>#386 (M7.2): the squares aback push her astern with this share of the push they give before the wind.</summary>
        public const float AbackShare = 0.24f;
        /// <summary>#386 (M7.3): without way the wind turns her bow off itself at this, degrees a second; none from LeeFallWay m/s.</summary>
        public const float LeeFall = 2f, LeeFallWay = 3f;
        /// <summary>The point she turns about, hull lengths ahead of her centre of mass: the keel holds her sideways by it.</summary>
        public const float PivotLengths = 0.3f;
        /// <summary>Her way: mass over the water's resistance, hull lengths — the change is (target² − way²) / this.</summary>
        public const float WayLengths = 7.5f;
        /// <summary>Hauled off the ground (M16.7): the yaw rate closes on the asked one at this rate, 1/s, for a ship of YawLength.</summary>
        public const float YawGain = 0.6f;
        /// <summary>…and changes by at most this, rad/s².</summary>
        public const float YawAccelMax = 0.015f;
        /// <summary>Hull length the two above are for (HMS Victory); a shorter ship × YawLength / length, up to YawShortMax.</summary>
        public const float YawLength = 59f;
        public const float YawShortMax = 1.5f;
        /// <summary>#164 (M8.13): the hull's drag along and the keel's across are against her speed through the water — her
        /// speed less this share of the water's own (orbital) velocity under her (before: against the world, 0).</summary>
        public const float WaterFlow = 1f;
        /// <summary>#164 (M8.14): the waves turn her — the water's flow across her differs bow to stern — but only a little,
        /// not to spoil the aim: her heading off the helm's at most this many degrees, swinging at most this many degrees
        /// a second (under the guns' bloomRateAllowed 1.5°/s), drifting back to the helm's over WaveYawBack s.</summary>
        public const float WaveYawMax = 2f, WaveYawRateMax = 0.6f, WaveYawBack = 8f;

        // ------------------------------------------------------------------ the camera (player only, FreeMode)

        /// <summary>Seconds the free camera's pivot takes to follow the ship up and down (the horizontal stays tight).</summary>
        public const float CameraHeave = 1.5f;
        /// <summary>The free camera's start height angle, degrees (before 2026-12-13: the scene's startPitch, 14).</summary>
        public const float CameraStartPitch = 9f;

        /// <summary>× the yaw gain and limit for a hull of this length: 1 for Victory, up to YawShortMax for a short one.</summary>
        public static float YawScale(float length) =>
            UnityEngine.Mathf.Clamp(YawLength / UnityEngine.Mathf.Max(length, 1f), 1f, YawShortMax);
    }
}
