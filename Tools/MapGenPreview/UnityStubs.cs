// Stand-ins for the two Unity types World/MapMinimap.cs uses, so that the preview tool draws the game's own minimap.
namespace UnityEngine
{
    public struct Color32
    {
        public byte r, g, b, a;
        public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }
    }

    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }
}

// FarLand asks the woods for the ridges: they only thin the trees out, and the preview draws none.
namespace SailingGame.World
{
    static class IslandFlora
    {
        internal static byte RidgeAt(System.Func<float, float, float> height, float x, float z) => 0;
    }
}

namespace SailingGame.Weather
{
    /// <summary>As in Weather/Precipitation.cs, which needs the game's weather about it.</summary>
    public enum Precipitation { HeavyFog, LightFog, None, LightRain, HeavyRain, Thunderstorm }
}
