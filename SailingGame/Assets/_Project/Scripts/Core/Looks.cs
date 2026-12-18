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

        public static float SplashDetail(UnityEngine.Vector3 position)
        {
            var camera = UnityEngine.Camera.main;
            if (camera == null) return 1f;
            float distance = UnityEngine.Vector3.Distance(camera.transform.position, position);
            return UnityEngine.Mathf.Lerp(1f, 0.25f, UnityEngine.Mathf.InverseLerp(45f, 220f, distance));
        }
    }
}
