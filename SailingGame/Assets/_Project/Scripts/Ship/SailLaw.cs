using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.Wind;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// How a ship's canvas drives her by its kinds (MECHANICS.md M7.2, #386): one law for the player's ship at sea
    /// (ShipHelmControl) and for the career map (<see cref="In"/>), which sails her under all the canvas that helps.
    /// </summary>
    public sealed class SailLaw
    {
        readonly SailPolar polar;
        readonly float foreAft, square, sprit, classSpeed;
        /// <summary>Her hull, m.</summary>
        public readonly float length;

        /// <summary>From one tack to the next, in her lengths. By the law of M7.3 she needs 9 to have her way again,
        /// squares taken in for the turn.</summary>
        const float LegLengths = 9f;
        /// <summary>Clear water she wants round the place she goes about at, in her lengths: over the map no turn is a perfect one (the user, 2026-12-31).</summary>
        const float BerthLengths = 2f;
        /// <summary>Going about costs her so many lengths of close-hauled sailing, fewer the more of her canvas is fore-and-aft.</summary>
        const float TackLengths = 5f;
        /// <summary>On the map she handles that much worse than she can up close (the user, 2026-12-31): a strait too narrow for the
        /// map can still be sailed by a good hand.</summary>
        public const float Clumsy = 1.15f;

        public SailLaw(SailPolar polar, float foreAft, float square, float sprit, float classSpeed, float length)
        {
            this.polar = polar; this.foreAft = foreAft; this.square = square; this.sprit = sprit; this.classSpeed = classSpeed; this.length = length;
        }

        /// <summary>
        /// The speed this canvas would settle at, m/s before her class, negative = astern. Each kind pushes with its share × the square
        /// of the speed it would give alone; the squares lose by the yards' error, and with the wind ahead of them or on the
        /// wrong side they push her back.
        /// </summary>
        /// <param name="trimmed">what is left of the squares' push by how the yards stand, 0…1</param>
        /// <param name="against">how much the yards stand against the wind, 0…1</param>
        public static float Speed(SailPolar polar, float foreAft, float square, float sprit, float twa, float wind, float trimmed, float against)
        {
            static float Sq(float v) => v * v;
            float squareFrom = SailPolar.SquareFrom * CombatTune.Get(Knob.SquareAngle);
            float ahead = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(squareFrom * 0.55f, squareFrom, twa));
            float aback = Mathf.Max(ahead, against) * RealSea.AbackShare * CombatTune.Get(Knob.SternWay);
            float push =
                foreAft * Sq(polar.ForeAftSpeed(twa, wind, SailPolar.ForeAftFrom * CombatTune.Get(Knob.ForeAftAngle))) +
                square * (Sq(polar.SquareSpeed(twa, wind, squareFrom)) * trimmed - aback * Sq(polar.BestSpeed(wind))) +
                sprit * Sq(polar.SpritSpeed(twa, wind, SailPolar.SpritFrom * CombatTune.Get(Knob.SpritAngle)));
            return Mathf.Sign(push) * Mathf.Sqrt(Mathf.Abs(push));
        }

        /// <summary>Her sailing in this wind on the map, <paramref name="faster"/> times over: under all her sails, or without the squares
        /// where they only hold her back.</summary>
        public ShipWind In(float from, float wind, float faster)
        {
            var speed = new float[181];
            float k = classSpeed * CombatTune.Get(Knob.Speed) * faster;
            for (int a = 0; a <= 180; a++)
                speed[a] = Mathf.Max(0f, Speed(polar, foreAft, square, sprit, a, wind, 1f, 0f), Speed(polar, foreAft, 0f, sprit, a, wind, 1f, 0f)) * k;
            return new ShipWind(from, wind, speed, LegLengths * length * Clumsy, TackLengths * (1f - foreAft) * length * Clumsy, BerthLengths * length);
        }
    }
}
