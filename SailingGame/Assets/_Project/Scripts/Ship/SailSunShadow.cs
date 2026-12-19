using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// #265: the sails take the sun's shadow from the global map (the local per-ship maps are gone). One switch for the lowest
    /// shadow setting: the canvas shader then skips the sampling (_SailNoGlobalShadow).
    /// </summary>
    public static class SailSunShadow
    {
        static readonly int NoGlobalShadowId = Shader.PropertyToID("_SailNoGlobalShadow");

        public static bool SailsTakeShadow
        {
            get => Shader.GetGlobalFloat(NoGlobalShadowId) < 0.5f;
            set => Shader.SetGlobalFloat(NoGlobalShadowId, value ? 0f : 1f);
        }
    }
}
