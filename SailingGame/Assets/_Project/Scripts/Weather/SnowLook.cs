namespace SailingGame.Weather
{
    /// <summary>Every number of the snow (RainEffect.snow). "×" — times the base in RainEffect.Flakes or Rain.shader
    /// (Snowflakes). MECHANICS.md M17.13.</summary>
    [System.Serializable]
    public class SnowLook
    {
        // The flakes: light snow's, a blizzard's
        public float calmCount = 2.4f, stormCount = 3.1f;      // ×
        public float calmFall = 1f, stormFall = 1.05f;        // × down
        public float calmBlow = 0.55f, stormBlow = 0.3f;        // × downwind
        public float calmSwirl = 1f, stormSwirl = 1f;      // × the sway; the eddies
        public float stormSwirlUp = 0.4f;                  // the eddies' upright part
        public float stormSmear = 0.08f;                    // of their way in a frame they are drawn along: 0 — none (the near
                                                           // fast ones blink: a frame here, the next far off), 1 — all of it
        public float stormGust = 0.35f;                    // the wind's unevenness, ±
        public float calmCarried = 0.95f, stormCarried = 0.6f;   // how much of the camera's way they go along: standing in
                                                                 // the world, a sailing ship met the slow ones as a stream
        public float size = 1.3f, nearSize = 1f;             // ×; × the greatest size in the picture, by the camera
        public float nearest = 0.31f;                      // none nearer than this, m
        public float spread = 1f;                          // × the cubes they fill: less — denser by the camera
        public float spin = 1.35f, opacity = 1f, bright = 1f; // ×

        // The air
        public float seeSnow = 5f, seeBlizzard = 1.5f;     // how far one sees, km
        public float snowShare = 0.5f;                     // of the map under light snow (only where there are clouds)
        public float blizzardShare = 0.7f;                 // of a blizzard that is the blizzard itself, the rest light snow
        public float region = 650f;                        // the size of its patches, m
        public float slant = 50f;                          // how far the snow falls behind its cloud in a strong wind, degrees
        public float cloudsSnow = 20f, cloudsBlizzard = 10f;   // no clouds drawn past this, km: the snow hides them
        public float gusts = 0.6f;                         // × the veils blown past the camera
        public float gustSpeed = 0.2f;                     // × their speed: the wind's, as seen 2 and 4 m away
    }
}
