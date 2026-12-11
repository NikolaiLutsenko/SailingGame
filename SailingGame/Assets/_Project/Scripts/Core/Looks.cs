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
    }
}
