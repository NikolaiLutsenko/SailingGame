using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// One ship type's two prefabs, in Resources by her ShipHull.shipClass: loaded only when she is needed. The game scene
    /// had four copies of every type, and with them all their textures lay in the card's memory in every battle and voyage (#379).
    /// Made by GraphicsTestSceneBuilder.
    /// </summary>
    public class ShipModel : ScriptableObject
    {
        public const string Folder = "ShipModels/";
        public GameObject player, bot;
    }
}
