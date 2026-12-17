namespace SailingGame.Ship
{
    /// <summary>
    /// The country a ship sails for (MECHANICS.md -> M18): her masthead pennants are drawn from that nation's designs.
    /// Set per ship type by the scene builder (GraphicsTestSceneBuilder: ShipProfile.nation); copies keep it.
    /// </summary>
    public enum Nation
    {
        /// <summary>No country: pennants from the "Other" designs.</summary>
        None = 0,
        Spain = 1,
        England = 2,
        France = 3,
        Russia = 4,
        /// <summary>Continental Navy (Bon Homme Richard, 1779).</summary>
        USA = 5,
        Netherlands = 6,
    }
}
