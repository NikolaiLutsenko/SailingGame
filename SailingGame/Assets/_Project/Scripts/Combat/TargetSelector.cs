using System;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>
    /// The enemy the player has picked (the camera focuses on her, the aiming shows its range fans for her).
    /// Lives on the player's ship; knows nothing about cameras or input.
    /// </summary>
    public class TargetSelector : MonoBehaviour
    {
        ShipTeam current;

        /// <summary>The picked enemy, or null. Becomes null if her object is gone.</summary>
        public ShipTeam Current => current != null && current.isActiveAndEnabled ? current : null;

        /// <summary>The picked enemy changed (null = none).</summary>
        public event Action<ShipTeam> Changed;

        public void Set(ShipTeam ship)
        {
            if (ship == current) return;
            current = ship;
            Changed?.Invoke(ship);
        }
    }
}
