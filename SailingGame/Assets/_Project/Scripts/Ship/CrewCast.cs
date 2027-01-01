using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>The seamen of the crew (MECHANICS.md M3.20): eight men of HumanBuilder, British seamen of 1774-1787, each of his
    /// own build, face and clothes (NapoleonGame/Art/Doll/sailor_people.py). Who stands where: no two alike side by side.</summary>
    public static class CrewCast
    {
        public class Seaman
        {
            public readonly string name;        // Resources/Crew/<name>
            public readonly float tall;         // m, sole to crown
            public readonly float armsOut;      // degrees his arms hang further off his sides than the actor's
            public readonly bool stout;         // folded arms do not go round him
            public Seaman(string name, float tall, float armsOut = 0f, bool stout = false) { this.name = name; this.tall = tall; this.armsOut = armsOut; this.stout = stout; }
        }

        static readonly Seaman
            Topman = new Seaman("SailorTopman", 1.78f, 5f), Gunner = new Seaman("SailorGunner", 1.70f, 8f, true), Bosun = new Seaman("SailorBosun", 1.80f, 8f, true),
            Lad = new Seaman("SailorLad", 1.58f, 4f), Old = new Seaman("SailorOld", 1.66f, 5f), Carpenter = new Seaman("SailorWaister", 1.71f, 6f),
            Freeman = new Seaman("SailorFreeman", 1.76f, 6f), Cook = new Seaman("SailorHauler", 1.62f, 10f, true);

        /// <summary>The file of a figure: his own, or - where the eight are not (their heads and moves may not lie in a public
        /// repository: .gitignore, M3.20) - one of the figures there were before, moved by code alone.</summary>
        public static string FileOf(string name)
        {
            if (!name.StartsWith("Sailor") || Resources.Load<GameObject>("Crew/" + name) != null) return name;
            if (!told) { told = true; Debug.Log("[Crew] no figures Resources/Crew/Sailor*: the crew of before stands in"); }
            return name switch { "SailorGunner" or "SailorHauler" => "Gunner", "SailorBosun" => "Boatswain", "SailorOld" or "SailorFreeman" => "Quartermaster", _ => "Topman" };
        }
        static bool told;

        static readonly Seaman[] Captains = { Gunner, Old, Bosun, Freeman }, Hands = { Topman, Carpenter, Freeman, Lad, Cook, Old, Gunner, Bosun }, Aloft = { Topman, Freeman, Lad, Bosun, Carpenter, Old };

        /// <summary>The captain of gun number n.</summary>
        public static Seaman Captain(int n) => At(Captains, n);
        /// <summary>The other men of that gun, 0 and 1: neither is the captain's double, nor the other's.</summary>
        public static Seaman Hand(int n, int which)
        {
            var captain = Captain(n); int at = n * 3;
            for (int k = 0; ; at++) { var s = At(Hands, at); if (s != captain && k++ == which) return s; }
        }
        /// <summary>A man at the ropes of the sails.</summary>
        public static Seaman Rope(int n) => At(Aloft, n);

        static Seaman At(Seaman[] of, int n) => of[((n % of.Length) + of.Length) % of.Length];

        /// <summary>His figure, `tall` m (not given: his own height, a little more or less); null: it cannot be made.</summary>
        public static CrewRig Make(Seaman who, string label, System.Random rng, float tall = 0f) =>
            CrewRig.Make(who.name, label, tall > 0f ? tall : who.tall + 0.02f * (float)(rng.NextDouble() * 2.0 - 1.0));
    }
}
