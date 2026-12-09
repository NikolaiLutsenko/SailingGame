using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>Which side a ship fights for. Ships of one team don't shoot at each other (AI); any ship.</summary>
    public class ShipTeam : MonoBehaviour
    {
        public const int PlayerTeam = 0;

        [Tooltip("0 = the player's side")]
        public int team;

        [Tooltip("The country she sails for: her pennants are drawn from its designs (MECHANICS.md -> M18)")]
        public Nation nation = Nation.None;

        public static readonly List<ShipTeam> All = new List<ShipTeam>();

        public ShipDamage Damage { get; private set; }
        public ShipHelmControl Helm { get; private set; }
        public Rigidbody Body { get; private set; }
        public ShipHull Hull { get; private set; }

        /// <summary>Strikes her colours (gives up): out of the fight, no one fires at her. Set by her AI; cleared by a repair.</summary>
        public bool Struck { get; set; }

        /// <summary>Still in the fight: afloat, not sinking, not struck.</summary>
        public bool Fighting => isActiveAndEnabled && !Struck && (Damage == null || !Damage.Defeated);

        public Vector3 Velocity => Body != null ? Body.linearVelocity : Vector3.zero;

        void Awake()
        {
            Damage = GetComponent<ShipDamage>();
            Helm = GetComponent<ShipHelmControl>();
            Body = GetComponent<Rigidbody>();
            Hull = GetComponent<ShipHull>();
        }

        void OnEnable() { if (!All.Contains(this)) All.Add(this); }
        void OnDisable() => All.Remove(this);
    }
}
