using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>
    /// Materials for ship fires, one per scene (the scene builder fills them in). Ships read them from here
    /// (<see cref="SailingGame.Ship.ShipFire"/>), so every ship, copies included, burns the same way.
    /// </summary>
    public class FireFx : MonoBehaviour
    {
        public static FireFx Instance { get; private set; }

        [Tooltip("SailingGame/ShipFire with the baked flipbook")]
        public Material flameMaterial;
        [Tooltip("SailingGame/GunSmoke, tinted dark: the smoke column over a fire")]
        public Material smokeMaterial;
        [Tooltip("The smoke material has the fire's own baked billow (plays all of it); else the gun smoke (skips its burst)")]
        public bool ownSmokeFlipbook;
        [Tooltip("SailingGame/MuzzleFlash: embers")]
        public Material emberMaterial;
        [Tooltip("Burn marks left where a fire burned (SailingGame/ScorchMark decal)")]
        public Material scorchMaterial;
        [Tooltip("Frames along each side of the flame flipbook")]
        public int flameGrid = 8;
        [Tooltip("Frames along each side of the smoke flipbook")]
        public int smokeGrid = 8;

        void OnEnable() => Instance = this;
        void OnDisable() { if (Instance == this) Instance = null; }
    }
}
