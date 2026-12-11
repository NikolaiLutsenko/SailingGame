using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>The dials' pictures (DialArt) painted ahead, for the build. Made by DialArtBaker before every build, not in git.</summary>
    [PreferBinarySerialization]
    public class DialArtBaked : ScriptableObject
    {
        public const string ResourceName = "DialArtBaked";
        /// <summary>What DialArt's code was when they were painted.</summary>
        public string stamp;
        public string[] keys = new string[0];
        public Texture2D[] pictures = new Texture2D[0];
    }
}
