using System.Collections.Generic;
using System.Text.RegularExpressions;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// What the main menu shows of a ship (MECHANICS.md M11.8): her tile's picture and the card's numbers. Her name and
    /// year come from her title in the new battle window, her guns, crew, speed and turn from her own components (they
    /// are what the battle uses), so a new ship has them at once. Only her tonnage is history, not the game's:
    /// <see cref="Tons"/>, by ShipHull.shipClass — a ship without a line there shows no tonnage. Her picture is made by
    /// the game itself (-captureShipIcons, World/ShipIconCapture) into Resources/ShipIcons/&lt;shipClass&gt;.png; a ship
    /// without one shows her name on the tile.
    /// </summary>
    public class ShipCard
    {
        public string name, year, nation, note;
        public float tons, knots, turn;
        public bool tonsRough;
        public int guns, crew;
        public Texture2D icon;

        /// <summary>The wind the card's speed and turn are given for, m/s (a fresh breeze).</summary>
        public const float CardWind = 10f;

        /// <summary>Tonnage by ShipHull.shipClass, t (displacement); rough = an estimate, shown with «≈».</summary>
        static readonly Dictionary<string, (float tons, bool rough)> Tons = new Dictionary<string, (float, bool)>
        {
            { "HMSVictoryV2", (3500f, false) },        // ~3 500 t at load (2 142 tons burthen)
            { "SantisimaTrinidad2", (4950f, false) },  // 4 950 t after the 1795 rebuild
            { "HMSImplacable", (3000f, true) },        // a French-built 74 of the 1800s: ~2 900–3 100 t at load, estimate (#273)
            { "HMSAgamemnon", (2200f, true) },         // a 64 of 1 384 tons burthen: ~2 200 t at load by Victory's proportion, estimate (#276)
            { "AdmiraalDeRuyter", (2600f, true) },     // the model's own bottom holds ~2 400 t at 5.8 m; between Agamemnon and Implacable, estimate (#277)
            { "Bucentaure", (3300f, true) },           // the model's own bottom holds ~3 250 t at 6.5 m, estimate (#278)
            { "Pinnace", (900f, true) },               // the model's own bottom holds ~900 t at 4.29 m, estimate (#287)
            { "DutchShip", (820f, true) },             // the model's own bottom holds ~820 t at 4.06 m, estimate (#286)
            { "Ingermanland", (1650f, true) },         // the model's own bottom holds ~1 650 t at 5.6 m, estimate (#285)
            { "USSConstitution", (2200f, false) },     // her displacement (#284)
            { "HMSLeopard", (1600f, true) },           // between her class's ~1 050 tons bm and the model's bottom, ~1 390 t at 5.3 m, estimate (#283)
            { "HMSPandora", (600f, true) },            // the model's own bottom holds ~600 t at 4.1 m, estimate (#282)
            { "BonHommeRichard", (1000f, true) },      // Duc de Duras, ~900–1 000 tons burthen
            { "HMSAjax", (700f, true) },               // a 12-pdr frigate of the 1760s: ~680–720 tons burthen
            { "AleksandrFrigate", (650f, true) },      // estimate from her size: 39.6 m × ~10 m × 3.1 m
        };

        static readonly Regex YearInTitle = new Regex(@"\s*\((\d{4})\)\s*$");

        public static ShipCard Of(ShipSelectWindow.Entry e)
        {
            var card = new ShipCard { name = e.title ?? "", year = "", note = e.note ?? "" };
            var m = YearInTitle.Match(card.name);
            if (m.Success)
            {
                card.year = m.Groups[1].Value;
                card.name = card.name.Substring(0, m.Index);
            }
            if (e.player == null) return card;
            card.nation = NationName(e.player.nation);
            var hull = e.player.GetComponent<ShipHull>();
            var damage = e.player.GetComponent<ShipDamage>();
            var cannons = e.player.GetComponent<ShipCannons>();
            var helm = e.player.GetComponent<ShipHelmControl>();
            card.guns = cannons != null ? cannons.cannons.Length : 0;
            card.crew = damage != null ? damage.crewMax : 0;
            if (helm != null) helm.CardNumbers(CardWind, out card.knots, out card.turn);
            string cls = hull != null ? hull.shipClass : "";
            if (!string.IsNullOrEmpty(cls))
            {
                if (Tons.TryGetValue(cls, out var t)) { card.tons = t.tons; card.tonsRough = t.rough; }
                card.icon = Resources.Load<Texture2D>("ShipIcons/" + cls);
            }
            return card;
        }

        /// <summary>A ship's name as the new battle window gives her type, without the year («HMS Victory»): found by her
        /// ShipHull.shipClass among the window's ships (the player's and the bots' copies of a type share it). Not found —
        /// her object's name.</summary>
        public static string NameOf(GameObject ship)
        {
            var hull = ship.GetComponent<ShipHull>();
            var window = Object.FindAnyObjectByType<ShipSelectWindow>(FindObjectsInactive.Include);
            if (hull != null && !string.IsNullOrEmpty(hull.shipClass) && window != null)
                foreach (var e in window.ships)
                {
                    if (e == null || string.IsNullOrEmpty(e.title)) continue;
                    if (!SameClass(e.player, hull) && !SameClass(e.enemy1, hull) && !SameClass(e.enemy2, hull) && !SameClass(e.ally, hull)) continue;
                    var m = YearInTitle.Match(e.title);
                    return m.Success ? e.title.Substring(0, m.Index) : e.title;
                }
            return ship.name;
        }

        /// <summary>The same by ShipHull.shipClass; null — there is no such ship among the player's.</summary>
        public static string NameOf(string shipClass)
        {
            var e = Find(shipClass);
            return e != null ? YearInTitle.Replace(e.title ?? shipClass, "") : null;
        }

        /// <summary>The player's ship of this ShipHull.shipClass among the new battle window's; null — there is none.</summary>
        public static ShipSelectWindow.Entry Find(string shipClass)
        {
            var window = Object.FindAnyObjectByType<ShipSelectWindow>(FindObjectsInactive.Include);
            if (window != null)
                foreach (var e in window.ships)
                    if (e?.player != null && e.player.TryGetComponent(out ShipHull h) && h.shipClass == shipClass) return e;
            return null;
        }

        /// <summary>The new battle window's ships.</summary>
        internal static ShipSelectWindow.Entry[] All
        {
            get
            {
                var window = Object.FindAnyObjectByType<ShipSelectWindow>(FindObjectsInactive.Include);
                return window != null ? window.ships : new ShipSelectWindow.Entry[0];
            }
        }

        static bool SameClass(Component c, ShipHull hull) =>
            c != null && c.TryGetComponent(out ShipHull h) && h.shipClass == hull.shipClass;

        internal static string NationName(Nation n) => n switch
        {
            Nation.Spain => "Іспанія",
            Nation.England => "Велика Британія",
            Nation.France => "Франція",
            Nation.Russia => "Російська імперія",
            Nation.USA => "США",
            Nation.Netherlands => "Нідерланди",
            _ => "",
        };
    }
}
