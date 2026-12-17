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

        public static float SplashDetail(UnityEngine.Vector3 position)
        {
            var camera = UnityEngine.Camera.main;
            if (camera == null) return 1f;
            float distance = UnityEngine.Vector3.Distance(camera.transform.position, position);
            return UnityEngine.Mathf.Lerp(1f, 0.25f, UnityEngine.Mathf.InverseLerp(45f, 220f, distance));
        }
    }
}
