namespace SailingGame.Core
{
    /// <summary>
    /// Looks.Off: nothing that is only seen or heard is worked out (smoke, splinters, shot holes, spouts, blasts,
    /// splashes, icebergs' meshes, minimaps).
    /// Set by the arena (ArenaRunner, MECHANICS.md M20.2), which draws nothing; false in the game.
    /// </summary>
    public static class Looks
    {
        public static bool Off;

        /// <summary>
        /// How far a place looks from the camera, m: the distance, less when the view is zoomed in (a field of view under
        /// 60°). What is worked out less often far off goes by this (#253). 0 without a camera.
        /// </summary>
        public static float ViewDistance(UnityEngine.Vector3 position)
        {
            var camera = UnityEngine.Camera.main;
            if (camera == null) return 0f;
            float zoom = UnityEngine.Mathf.Tan(camera.fieldOfView * 0.5f * UnityEngine.Mathf.Deg2Rad) / 0.57735f;
            return UnityEngine.Vector3.Distance(camera.transform.position, position) * UnityEngine.Mathf.Min(1f, zoom);
        }

        /// <summary>
        /// M15.9 (#250): small things of a ship that are only seen (the guns' recoil, the marks of hits) are worked out
        /// every frame nearer than FarNear m of view distance, every second frame to FarFar, every third beyond; between
        /// two turns they ride with the ship. One for each such thing of each ship; `number` (the ship's own, any) puts
        /// the ships in different frames. Coming nearer, the finer pace returns 5% inside the border: no flicker.
        /// </summary>
        public struct FarPace
        {
            public const float FarNear = 150f, FarFar = 400f;
            int every;

            public bool Due(UnityEngine.Vector3 position, int number)
            {
                float far = ViewDistance(position);
                int want = far < FarNear ? 1 : far < FarFar ? 2 : 3;
                if (want < every)
                {
                    float held = far * 1.05f;
                    want = UnityEngine.Mathf.Min(every, held < FarNear ? 1 : held < FarFar ? 2 : 3);
                }
                every = want;
                return every <= 1 || (UnityEngine.Time.frameCount + (number & 0xffff)) % every == 0;
            }
        }

        public static float SplashDetail(UnityEngine.Vector3 position)
        {
            var camera = UnityEngine.Camera.main;
            if (camera == null) return 1f;
            float distance = UnityEngine.Vector3.Distance(camera.transform.position, position);
            return UnityEngine.Mathf.Lerp(1f, 0.25f, UnityEngine.Mathf.InverseLerp(45f, 220f, distance));
        }
    }
}
