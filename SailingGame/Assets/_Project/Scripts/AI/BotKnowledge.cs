using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// What the AI knows from every battle played by anyone on the project, not only this session.
    ///
    /// Each battle leaves a short summary (BattleRecorder: Logs/battles/*.summary.json — next to the .exe, or the
    /// project's Logs in the editor). The editor gathers them into the project's BattleData folder (kept in git, so
    /// everyone's battles meet there) and folds them into one matrix, BattleData/BotKnowledge.json (made again, not kept
    /// in git): on every build (copied next to the .exe), when a test scene is created, when Play is pressed.
    ///
    /// The matrix (each cell a sum, so new battles just add):
    /// - accuracy: per difficulty, shot and 50 m of distance — balls the AI's model expected to hit and balls that did;
    /// - per hit: per shot and distance — hits, men killed, hull HP, guns dismounted (any ship's broadsides);
    /// - the player's broadsides: per shot, distance and angle off her bow (30° steps) — how many, hits, men, HP.
    /// Battles played under older mechanics (MechanicsVersion, raised whenever the balance changes, MECHANICS.md) count
    /// a quarter; those older than MinVersion not at all (M12).
    /// </summary>
    public static class BotKnowledge
    {
        /// <summary>Raise by one whenever damage, ammo, accuracy or other balance numbers change (MECHANICS.md).</summary>
        public const int MechanicsVersion = 61;   // 61 (#386): the player's sails draw by kind, no way made head to wind, sternway (M7.2, M7.4). 60 (#386): a real ship's radius (4 lengths), swing, pivot and way (M7.3, M7.7), the rudder comes home quicker. 59 (#362): every ship grounds by her own draught (M16.6). 58 (#227, #160): mast breaks 10/15/75, second break 80%, deck wrecks and bowsprit damage (M2.2, M2.10). 57 (#198): a raking ball's extra hull HP goes through the end's armour first (was straight into the structure), RakeHull 2.5 -> 1.8, a ball through armour 10% -> 8% into the structure, stern / bow penetration 0.4 / 0.7 -> 0.3 / 0.4. 56: the hull in parts — armour of the two sides, bow and stern (shares of hullHPMax) and a structure of 600 HP the same for every ship, she breaks up when it is gone; no zone fatigue, no hull repairs in battle (2026-12-15, #187, M3.8). 55: 55: the bot aims at the part of her hull in the arc, fires or waits by what waiting is worth (no bar of his level's), holds a turn up to 5 s for a broadside (2026-12-15, #175, M6.3). 54: the waves turn her a little — up to 2° off the helm's heading, at most 0.6°/s (2026-12-14, #164, M8.14). 53: the hull's drag and keel against her speed through the water — the waves' orbital flow carries and sets her (2026-12-14, #164, M8.13). 52: the long swell — 140-260 m, 9 s + 0.25 s per m/s, Hs 1.2 + 0.24 x wind m, 25° off the base wind; the hull rides it whole; added heave mass only of the wet hull, point damping half against the water, heave added mass 0.8 -> 0.4, heave damping 0.35 -> 0.45, roll from waves 0.4 -> 0.6, the swell x0.85 among the ice; the sea by the map — closed water x0.4, shoaling x1.5 over the shelf with foam (2026-12-14, #164, M8.11, M8.12). 51: all hands on a job slow the guns x2, not x3 (2026-12-14, #152, M4.1). 50: the bot draws a shot that does not reach her from a side toward her (10 s, range not closing); chain / grape wanted no further than 0.88 of their reach (2026-12-14, #152, M6.4). 49: the honest fan for both ships — guns train ±12° (was 6), a gun that can't bear holds its fire (2026-12-14, #114 #127, M5.9); the player aims at a point (M10.8); 48: the bot fights from where he is when the approach is not working, shows the side that fires soonest, lays the firing heading on her and not 10-20 s ahead (2026-12-14, #152, M6.3, M6.12.4); 47: LongGuns made the law (2026-12-14, #143, M1.1, M5.6): each shot's distance profile — reach round ~606 / chain ~420 / grape ~300 m, the hit by the distance flown, the spread growing faster past the effective range, the bot's grape near 175 -> 200 m; the bot's fixes on trial #133 accepted (#144): ReturnFire (M6.12.10), SettleOutgunned (M6.12.11), PlanClock (M6.3); HeadingCost accepted (#142): the heading choice turns all the way to the goal (M6.7); the knowledge starts again from v47 (MinVersion); 46: RealSea made the game's own (2026-12-13, #134, M8.9): waves x0.6 in height, heavier hulls (slower roll, heave, helm, way), broadside heel kick x0.25; 45: the user's balance (2026-12-13): every shot hit x1.2 (AmmoType.HitScale: hull, men, rig, guns, rudder, leak, fire; M1.1); broadside reload 10 -> 12.5 s (M5.1); the hull carries its way — gaining x1.7, losing x2 slower, the same top speed (M7.7); 44: the bot — 11 fixes on trial accepted (#104): a volley turn begun is kept (M6.3), grape ahead (M6.4), chain in time and the broken rig used (M6.12.8), running a held roll of character (M6.11.2), the way round the ground by either broadside, none held while the bow is clear, off a shoal two tiers only onto a clear way out (M6.13.1), turn model x1.23 -> x0.9 (M6.7.1), one 'not even considered' bar 0.2 for every level and the level's misjudging without a shift (M6.9.8), 'hit the repairer' from 2x her reload (M6.9.6) (2026-12-13); 43: the shore blow halved — 0.002 x v^2 of hull HP (was 0.004), at most 20% (was 40%), once in 3 s (was 1) (M16.5, 2026-12-12); 42: ocean waves ÷1.5 in height (spectrum energy x4/9, the sea was ~3x too high; M8.1, M8.2, M5.3, 2026-12-12); 41: the bot — a turn reckoned as it really goes, sail taken in for it only when clearly cheaper (M6.7.2); a turn begun is kept 8 s (M6.7); the dead arc only where he keeps up with her swing, the roll held 30 s (M6.12.8); the ground watch: one radius of room, no cutting into a turn onto a firing heading, a way round with a margin (M6.13.1, M6.13.4); feints rarer (M6.9.6); grape drawn after 20 s (M6.4); closing under her fire at 25° at most (M6.12.4); ram risk x1.7 + her fire after the blow (M16.4) (2026-12-12); 40: the turning radius grows with the speed (x0.75 at 3 m/s ... x1.6 at 12, the player too, M7.3); the bot takes in sail to turn tighter when way matters less (M6.7.2); the ground watch by the room to bear away in metres (M6.13.4); no shooting past her closing in, sail for the dead-arc station, one tier holding a station or a grape range (M6.12.4, M6.12.8, M6.12.9); the ram's bow gate for a helpless enemy too, ramTime 45 -> 35 s (M16.4); tactical repair: no 'her side reloading' window, none abeam of her, the 'she can't turn' window in her dead arc, risk x1.8 -> x1.4 (M6.9.6); grape kept to ~236 m and loaded on the way in (M6.4); running only with a speed edge 0.95-1.20 (M6.11.2); escape 700 m / 60 s -> 1050 m / 90 s (M20.1) (2026-12-12); 39: tactical repair only in a window and called off when dangerous (M6.9.6); 4 habits removed (M6.9.7); a dull mind slower (M6.9.5); close-in risk x1.5 (M6.10); turn model x1.23 (M6.7.1); grape near (175 m) a roll, chain +15%, grape full to ~175 m (M1.1, M6.4); ram 'will I make it' (M16.4); chase under all sail, back into a quiet fight, dead arc on a rig edge (M6.12.8); run only when really losing (M6.11.2); shore sight by speed (M6.13.4) (2026-12-11); 38: a mast breaks in one place only, drawn at random (top 35% / half way 35% / foot 30%) (M2.10, 2026-12-11; upstream numbered it 33, merged on top of 37); 37: the ambush trick removed (it gave her the first blow; M6.9.6, 2026-12-11); 36: round-shot range by the Range axis in metres, the same for every ship (130-450 m), he fires where he wants; far off, no volley turn leads away and the way round counts the ground lost; the turn model slower past 90°; neverThroughWind tacks when wearing takes over twice as long (M6.12.4, M6.7, M6.7.1, M6.9.7, 2026-12-11); 35: the bot's helm hard over to 10° off the heading (was 20), its turn model counts the easing at the end; an angry man's haste spreads his broadside at range (up to x2.5 for a hothead at 400 m) (M6.7.1, M6.11.3, 2026-12-11); 34: the risk of her fire in a decision — her side must bear first, 0.4 of the broadsides reckoned really come, men counted (M6.10); a move is scored with water and rig, over its own time, and judged against the battle's run (M12, 2026-12-11); 33: topmasts and topgallants shot away go back up in 30 / 20 s (was 4), masts fished not faster with a big crew (19 s / crew -> 40 s, M2.10, M4.2); yards braced short of the wind lose speed, the bot's crew braces by his Manoeuvre (M7.6); the far fighter further (sqrt of the axis), a runner chased straight, a stalled approach chains or settles (a roll, M6.12.11), fire discipline and repair delay wider, shore seen earlier (M6.9.5, M6.13.4, 2026-12-11); 32: grape by her side's state, men killed take her fire for good, a clever close fighter opens her side first (a Mind roll), M6.12.9; the far fighter out to 0.9 x his own worth-firing range, worth firing by his own threshold, a far approach not held broadside; the bot goes to its own range (approach and press from range x1.1 + 10 m, the broadside correction /90 x50), one who fights far opens the range, a runner within reach is fired at and chained (x2.5), any captain goes for the ends of a ship with less rig than his, a frigate keeps 2 m more water, running he looks 1.25x further (M6.12.4, M6.4, M6.13, 2026-12-11); 31: the upwind speed floor is a share of the best speed in this wind, after the hull-speed limit (M7.2): slower close to a strong wind (2026-12-11); 30: raking by the ball's flight (within 30° of the keel into her last quarter), men x(1 + 3 run/length) <= x4; grape x2.8 men within ~110 m falling to 0.91 at its reach; Victory hull 3000 -> 3400; rake leaning from manoeuvre + mind (M3.10, M1.1, M3, M6.11.1, 2026-12-11); 29: the bot holds its way round the ground, runs only as a coward or a quick head when losing, closes to its own range (M6.13.1, M6.11.2, M6.12.4, 2026-12-11); 28: shock — men lost in the last 30 s slow reload and sail work (+2.5% per 1% of the crew, <= +60%); raking hull x2.5; frigate stability (centre of mass 1.8 -> 2.6 m below the waterline, buoyancy follows the heel) (M4.4, M3.10, M8.6, 2026-12-11); 27: raking — the ball runs by the speed it kept (full from 90 m/s) and takes up to x2.5 hull HP along its run; round shot hull HP 0.75 -> 0.9 (M3.10, M1.1, 2026-12-11); 26: chain shot +10% against masts, yards and sails (3.3 / 4.4 / 11); grape and round by the Range axis, an enemy aground used by a seaman (M1.1, M6.4, M6.13, 2026-12-11); 25: round shot takes 25% less hull HP (hullHPScale 1 -> 0.75), chain reaches ~360 m (muzzle 125 -> 145 m/s, drag x3 -> x2.6, spread from 360 m), the bot values her rig as a share of her defeat and goes for her ends once a mast is down (M1.1, M6.4, 2026-12-11); 24: the northern biome — ice floes slow the ships (up to half), icebergs stop ships and balls (M21); 23: the bot's use of damage model 2.0 by his character axes — evade angle, noticing wear, first broadside, grape at handlers, a fire by the magazine, fleeing a blast, holed side to windward, ports under, rudder repair (M6.14, 2026-12-10); 22: damage model 2.0 package 7 — the wind heels her to leeward (frigate 5.5°, ships of the line 3.5° at 10 m/s on the beam, ≤ 8°), the bot keeps its holed side to windward and takes in sail when its ports go under (M7.5, 2026-12-10); 21: damage model 2.0 package 5 — masts lose the topgallant at 45, the topmast at 75 of section damage, each falling on its own hinge (M2.2, 2026-12-10); 20: damage model 2.0 package 4 — the rudder (shot away: turns x0.45, jams 12 s), the wheel, pumps, galley, cartridges by wrecked guns (M3.12, M3.13, 2026-12-10); 19: damage model 2.0 package 3 — fires grow, spread and burn on; a big fire by a powder magazine for ~40 s blows it up (blast hurts ships within 80 m) (M3.3, M3.11, 2026-12-10); 18: damage model 2.0 package 2 — hits near reloading guns put the reload off (≤ +40%), the first broadside of a side spreads ×0.85, sail handlers and gunners counted apart (sail work, turning, reload) (M5.7, M5.8, M4.1, 2026-12-10); 17: damage model 2.0 package 1 — hull zones and fatigue, angle and ricochet, penetration by angle / stern / bow / fatigue (round 95 -> 86), raking fire, grape by the side's state, men lost on every gun deck (M3.4, M3.8–M3.10, 2026-12-10); 16: the bot lays its guns for its own way (was 20-25 m toward her bow), leads along her turn and braking, presses in when far outside its range, lessons against the battle's trend, no false cripple (M6.12, 2026-12-10); 15: the AI's decisions reworked — modes from the trade, tricks for every captain, retreat against her state, risk as a share of his own hull, the short memory of a battle, no reading her reload (M6.11, 2026-12-10); 14: islands in battle, a new map each battle, balls lost in land (M19, 2026-12-09); 13: round and chain converged spread wider (exponent 2.77 -> 1.5, 0.78 -> 0.86), grape cone 1.8 -> 1.55, masts +10% (sectionHP 220) (2026-12-09); 12: frigates +10% speed, ships of the line -10%, every reload +10%, grape cone 2.5 -> 1.8 deg (2026-12-09); 11: grape -7%, convergence spreads by the swing rate, the AI holds its heading to converge (2026-12-08); 10: gun spread by distance to the reach, convergence of a side (M5.6), the AI waits for it by his nerve (2026-12-08); 9: masts +33% (sectionHP 200), the AI weighs the fire it takes running in to ram (2026-12-08); 5: ships colliding do damage, the AI rams; 6: collision damage by weight, rams ÷1.6, the AI reads the wind; 7: weak-wind waves fully developed, lower and shorter (M8.1); 8: waves slow and push the ship (M8.2) (2026-12-08)

        /// <summary>Battles of older mechanics than this are not learnt from at all (the user, 2026-12-14, #143: the
        /// knowledge starts from scratch with LongGuns the law — another gunnery). Their files stay in BattleData: lower
        /// this to take them back (at a quarter).</summary>
        public const int MinVersion = 47;

        public const float Bin = 50f;
        public const int Bins = 14;
        public const int Aspects = 6;
        public const int Kinds = 3;
        public const int Levels = 3;
        public const string FileName = "BotKnowledge.json";

        [Serializable]
        public class VolleyRow
        {
            public bool player;
            public string difficulty;   // the AI's level in this battle
            public int ammo;
            public float dist, aspect, speed, foeSpeed, foeSideReload, loadedFor;
            public float expected = -1f;   // the AI's model (its own broadsides only)
            public float lay = 1f;         // the guns' spread x fully converged, when it was ordered (M5.6)
            public float spread;           // how much wider than its model this broadside of the AI went, against its target (0 = not known)
            public int hits, aimedHits, deck, crew, guns, masts;   // guns: dismounted on her (what it did)
            public int gunsFired;
            public float reload;                  // s this broadside's guns need to load again (its shot, its crew)
            public float foeCrewMax, foeHullMax;  // her full crew and hull (to weigh what it did)
            public float hp;

            // The picture at the moment of firing (from the record's "fire" event)
            public float t, x, z, heading, foeX, foeZ, foeHeading;   // positions, m; headings, degrees from north
            public float windFrom, wind, twa, heel, sail, helm, turnRate; // wind: from (deg), speed at the ship; twa = its angle off our bow
            public float bearing, closing, bearingRate, elevation, sinceOurLast;
            public float foeSail, foeHelm, foeHull, foeCrew, foeRig, hull, crewLeft, flood;
            // Where we aimed: the aim point on her (along her course + = toward her bow, across, height over the waterline)
            // and the lead mistake (aim point minus where she'd really be after the flight, at her speed then)
            public float aimRange, aimAlong, aimAcross, aimHeight, leadErrAlong, leadErrAcross, flightEst;
            // Where the balls fell: first touch of the water of each ball, relative to her at that moment, along our line
            // of fire (+ = over her, - = short) and across it (+ = to the right as we look), mean and spread, m
            public int splashes;
            public float missLong, missSide, spreadLong, spreadSide, flight;
            // ... and where they went in (after skipping on), and the whole strip of splashes from the first touch to the last
            public int wentIn;
            // Where on her the balls struck (her hull by height and length, rig, deck; "where" = every spot with its count)
            public int hullHits, belowWater, waterline, gunDeck1, gunDeck2, gunDeck3, upperWorks, bow, waist, stern, rudder,
                       sparHits, sailHits, raked, exits;
            public string where;
            public float endLong, endSide, stripNear, stripFar, stripLeft, stripRight;
        }

        // ------------------------------------------------------------------ reading a flat JSON line (the records)

        /// <summary>A value of a flat JSON line ("key":value or "key":"value"): the text, without quotes; null if absent.</summary>
        public static string JsonStr(string line, string key)
        {
            string k = "\"" + key + "\":";
            int i = line.IndexOf(k, StringComparison.Ordinal);
            if (i < 0) return null;
            i += k.Length;
            if (i < line.Length && line[i] == '"')
            {
                int j = line.IndexOf('"', i + 1);
                return j < 0 ? null : line.Substring(i + 1, j - i - 1);
            }
            int end = i;
            while (end < line.Length && line[end] != ',' && line[end] != '}') end++;
            return line.Substring(i, end - i);
        }

        public static float JsonNum(string line, string key, float fallback = 0f)
        {
            string v = JsonStr(line, key);
            return v != null && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f)
                ? f : fallback;
        }

        /// <summary>Fills a broadside row's picture from its "fire" line (and the battle's wind direction).</summary>
        public static void FillFromFire(VolleyRow v, string fire, float windFrom)
        {
            v.t = JsonNum(fire, "t"); v.x = JsonNum(fire, "x"); v.z = JsonNum(fire, "z"); v.heading = JsonNum(fire, "heading");
            v.foeHeading = JsonNum(fire, "foeHeading");
            v.windFrom = windFrom; v.wind = JsonNum(fire, "wind"); v.twa = JsonNum(fire, "twa"); v.heel = JsonNum(fire, "heel");
            v.sail = JsonNum(fire, "sail"); v.helm = JsonNum(fire, "helm"); v.turnRate = JsonNum(fire, "turnRate");
            v.bearing = JsonNum(fire, "bearing"); v.closing = JsonNum(fire, "closing"); v.bearingRate = JsonNum(fire, "bearingRate");
            v.elevation = JsonNum(fire, "elevation"); v.sinceOurLast = JsonNum(fire, "sinceOurLast", -1f);
            v.foeSail = JsonNum(fire, "foeSail"); v.foeHelm = JsonNum(fire, "foeHelm"); v.foeHull = JsonNum(fire, "foeHull");
            v.foeCrew = JsonNum(fire, "foeCrew"); v.foeRig = JsonNum(fire, "foeRig");
            v.hull = JsonNum(fire, "hull"); v.crewLeft = JsonNum(fire, "crew"); v.flood = JsonNum(fire, "flood");
            v.aimRange = JsonNum(fire, "aimRange"); v.aimAlong = JsonNum(fire, "aimAlong"); v.aimAcross = JsonNum(fire, "aimAcross");
            v.aimHeight = JsonNum(fire, "aimHeight"); v.leadErrAlong = JsonNum(fire, "leadErrAlong"); v.leadErrAcross = JsonNum(fire, "leadErrAcross");
            v.flightEst = JsonNum(fire, "flightEst");
            // Her position from ours, the distance and her bearing off our bow
            float brg = (v.heading + v.bearing) * Mathf.Deg2Rad, d = JsonNum(fire, "dist");
            v.foeX = v.x + Mathf.Sin(brg) * d;
            v.foeZ = v.z + Mathf.Cos(brg) * d;
        }

        /// <summary>Fills the "where the balls fell" numbers from its "result" line.</summary>
        public static void FillFromResult(VolleyRow v, string result)
        {
            v.splashes = (int)JsonNum(result, "splashes"); v.missLong = JsonNum(result, "missLong"); v.missSide = JsonNum(result, "missSide");
            v.spreadLong = JsonNum(result, "spreadLong"); v.spreadSide = JsonNum(result, "spreadSide"); v.flight = JsonNum(result, "flight");
            v.hullHits = (int)JsonNum(result, "hullHits"); v.belowWater = (int)JsonNum(result, "belowWater");
            v.waterline = (int)JsonNum(result, "waterline"); v.gunDeck1 = (int)JsonNum(result, "gunDeck1");
            v.gunDeck2 = (int)JsonNum(result, "gunDeck2"); v.gunDeck3 = (int)JsonNum(result, "gunDeck3");
            v.upperWorks = (int)JsonNum(result, "upperWorks"); v.bow = (int)JsonNum(result, "bow"); v.waist = (int)JsonNum(result, "waist");
            v.stern = (int)JsonNum(result, "stern"); v.rudder = (int)JsonNum(result, "rudder"); v.sparHits = (int)JsonNum(result, "sparHits");
            v.sailHits = (int)JsonNum(result, "sailHits"); v.raked = (int)JsonNum(result, "raked"); v.exits = (int)JsonNum(result, "exits");
            v.where = JsonStr(result, "where");
            v.wentIn = (int)JsonNum(result, "wentIn"); v.endLong = JsonNum(result, "endLong"); v.endSide = JsonNum(result, "endSide");
            v.stripNear = JsonNum(result, "stripNear"); v.stripFar = JsonNum(result, "stripFar");
            v.stripLeft = JsonNum(result, "stripLeft"); v.stripRight = JsonNum(result, "stripRight");
        }

        /// <summary>
        /// A move and how it turned out: the exchange over the next MoveWindow seconds — what she lost (men over her crew
        /// plus HP over her hull) minus what we lost, in shares. + = good for whoever made it.
        /// </summary>
        [Serializable]
        public class MoveRow
        {
            public bool player;
            public string move;     // e.g. "sail in", "hard over", "repairs", "load Grape", "volley Round", "AI: close in"
            public float dist, score;
            public float window;    // seconds it was judged over (0 in older battles: 20)
            public float usual;     // what the same time of that battle was costing him anyway (the verdict is score − usual)
        }

        [Serializable]
        public class BattleSummary
        {
            public int version;
            public string id, mode, difficulty, outcome;
            public string captains;   // the AI captains: "ShipName: name; ..." (MECHANICS.md M6.9; empty before 2026-12-08)
            public List<string> captainDetails = new List<string>();   // each in full: {"ship":…, "captain":{name, axes, tricks, habits}}
            public float windSpeed, windFrom, duration;
            public int seed;                                        // weather (from 2026-12-08; empty in older battles):
            public string biome, timeOfDay, weather, cloudiness;    // the battle's seed and the asset names it chose
            public string rain;                                     // the rain layer (from 2026-12-09; empty before = none)
            public bool weatherEdited;  // the weather was changed by hand in the battle (overlay F11): not learnt from
            public bool arena;          // bot against bot, nobody playing (MECHANICS.md M20): kept apart, in Logs/arena
            public string tune;         // the combat knobs off x1 in the battle (F11, #117), "" = none: not learnt from
            public string fixes;        // a game battle's bots had fixes on trial ("A, B": -botFix or the settings, M20.11): not learnt from
            public float topSpeed;      // the fastest the game's clock ran in the battle (#332; 0 = before it, ×1): for sorting out, learnt from as any
            public int converter;   // made from a full record by this version of the converter (0: written by the game)
            public List<VolleyRow> volleys = new List<VolleyRow>();
            public List<MoveRow> moves = new List<MoveRow>();
            public List<PosRow> positions = new List<PosRow>();
        }

        /// <summary>One move, everyone's (player or AI) and every battle's: how often, how it went on average, how many went well / badly.</summary>
        [Serializable]
        public class MoveStat
        {
            public string move;
            public bool player;
            public float count, sum, sumSq, good, bad;
            public float Mean => count > 0f ? sum / count : 0f;
        }

        /// <summary>A position (cell) held by a ship, scored like a move: n times seen, sum of the 20 s exchanges, good / bad.</summary>
        [Serializable]
        public class PosRow
        {
            public int cell;
            public float n, sum, good, bad;
        }

        // ------------------------------------------------------------------ positions
        // Where two ships stand to each other, in a few words (1050 cells):
        // distance (100 m steps to 600+) · her angle to us (bow on .. broadside .. stern on) · where she is off our bow
        // (ahead .. abeam .. astern) · our point of sailing (close-hauled, reaching, running) · who has the wind (us / her).

        public const int DistCells = 7, AngleCells = 5, WindCells = 3;
        public const int PositionCells = DistCells * AngleCells * AngleCells * WindCells * 2;
        public const float PositionInterval = 2f;

        static int AngleCell(float deg) => deg < 30f ? 0 : deg < 70f ? 1 : deg < 110f ? 2 : deg < 150f ? 3 : 4;

        /// <summary>The cell of a position: our place and bow, hers, and where the wind blows to (all flat, world).</summary>
        public static int PositionCell(Vector3 me, Vector3 myBow, Vector3 her, Vector3 herBow, Vector3 windTo)
        {
            Vector3 toHer = her - me; toHer.y = 0f;
            float d = toHer.magnitude;
            int dist = Mathf.Clamp(Mathf.FloorToInt(d / 100f), 0, DistCells - 1);
            Vector3 dir = d > 0.1f ? toHer / d : myBow;
            int aspect = AngleCell(Vector3.Angle(herBow, -dir));   // 0 her bow toward us .. 4 her stern
            int bearing = AngleCell(Vector3.Angle(myBow, dir));    // 0 she is ahead .. 4 astern
            float twa = Vector3.Angle(myBow, -windTo);             // 0 head to wind .. 180 dead before it
            int wind = twa < 60f ? 0 : twa < 120f ? 1 : 2;
            int gauge = Vector3.Dot(-dir, -windTo) > 0f ? 1 : 0;   // 1: we are upwind of her (we have the wind)
            return (((dist * AngleCells + aspect) * AngleCells + bearing) * WindCells + wind) * 2 + gauge;
        }

        static readonly string[] AspectName = { "enemy bow on", "enemy bow quarter", "enemy broadside on", "enemy stern quarter", "enemy stern on" };
        static readonly string[] BearingName = { "ahead", "fore quarter", "abeam", "aft quarter", "astern" };
        static readonly string[] WindName = { "close-hauled", "reaching", "running" };

        static readonly string[] AspectUa = { "ворог носом до нас", "ворог скулою до нас", "ворог бортом до нас", "ворог раковиною до нас", "ворог кормою до нас" };
        static readonly string[] BearingUa = { "попереду", "з носа збоку", "на траверзі", "з корми збоку", "за кормою" };
        static readonly string[] WindUa = { "ми в бейдевінд", "ми в галфвінд", "ми у фордевінд" };

        /// <summary>The cell of a position, in Ukrainian (the battle log window).</summary>
        public static string CellNameUa(int cell)
        {
            int gauge = cell % 2; cell /= 2;
            int wind = cell % WindCells; cell /= WindCells;
            int bearing = cell % AngleCells; cell /= AngleCells;
            int aspect = cell % AngleCells; cell /= AngleCells;
            int dist = cell;
            string d = dist >= DistCells - 1 ? $"{(DistCells - 1) * 100}+ м" : $"{dist * 100}–{dist * 100 + 100} м";
            return $"{d}, ворог {BearingUa[bearing]}, {AspectUa[aspect]}, {WindUa[wind]}, {(gauge == 1 ? "вітер у нас" : "вітер у ворога")}";
        }

        public static string CellName(int cell)
        {
            int gauge = cell % 2; cell /= 2;
            int wind = cell % WindCells; cell /= WindCells;
            int bearing = cell % AngleCells; cell /= AngleCells;
            int aspect = cell % AngleCells; cell /= AngleCells;
            int dist = cell;
            string d = dist >= DistCells - 1 ? $"{(DistCells - 1) * 100}+ m" : $"{dist * 100}-{dist * 100 + 100} m";
            return $"{d}, enemy {BearingName[bearing]}, {AspectName[aspect]}, we are {WindName[wind]}, {(gauge == 1 ? "we have the wind" : "enemy has the wind")}";
        }

        public const float MoveWindow = 20f;
        /// <summary>A move's score above this is "good", below minus this "bad" (shares of her men + hull over 20 s).</summary>
        public const float GoodScore = 0.02f;
        /// <summary>A move's verdict (2026-12-11): its score against the battle's own run over the same time — "good" is over GoodScore and better than the run by this, "bad" under −GoodScore and worse by this.</summary>
        public const float VerdictEdge = 0.03f;
        /// <summary>In a move's score: the water taken in (a share of what sinks her) counts in full, her rig (0..1) by a quarter —
        /// a chain broadside that takes 40% of her rig weighs like a round one that takes 10% of her hull and men.</summary>
        public const float MoveFlood = 1f, MoveRig = 0.25f;

        [Serializable]
        public class Data
        {
            public int version, battles, volleys;
            public float[] accExpected = new float[Levels * Kinds * Bins];
            // Size-aware accuracy (ShipAI.SpreadScale): sum of log(spread) and its weight, per level, shot and distance
            public float[] accSpreadLog = new float[Levels * Kinds * Bins], accSpreadW = new float[Levels * Kinds * Bins];
            public float[] accGot = new float[Levels * Kinds * Bins];
            public float[] hitSum = new float[Kinds * Bins * 4];                  // hits, crew, hp, guns
            public float[] playerSum = new float[Kinds * Bins * Aspects * 4];     // count, hits, crew, hp
            public List<MoveStat> moves = new List<MoveStat>();
            public float[] posN = new float[PositionCells], posSum = new float[PositionCells];
            public float[] posGood = new float[PositionCells], posBad = new float[PositionCells];

            /// <summary>What holding this position has been worth (mean 20 s exchange) and how often it was seen.</summary>
            public float Position(int cell, out float n)
            {
                n = posN != null && cell >= 0 && cell < posN.Length ? posN[cell] : 0f;
                return n > 0f ? posSum[cell] / n : 0f;
            }

            public MoveStat Move(string move, bool player)
            {
                foreach (var m in moves) if (m.move == move && m.player == player) return m;
                return null;
            }
        }

        static Data loaded;

        /// <summary>
        /// FNV-1a of the knowledge file as read ("none" if there is none). Two runs "with the same seeds" repeat only if the
        /// bots learnt from the same file: 2026-12-12, runs base3h and base3b parted in 18 of 400 battles because the two
        /// builds carried 73 and 74 battles of it (a game the user played between the builds). Logged at load; the arena can
        /// put it into its seeds line.
        /// </summary>
        public static string LoadedHash = "none";
        static bool tried;

        /// <summary>The matrix (null if there is none yet).</summary>
        public static Data Current
        {
            get
            {
                if (!tried)
                {
                    tried = true;
                    loaded = Load();
                }
                return loaded;
            }
        }

        public static int LevelIndex(string level) => level == "Easy" ? 0 : level == "Hard" ? 2 : 1;
        public static int BinOf(float dist) => Mathf.Clamp(Mathf.FloorToInt(dist / Bin), 0, Bins - 1);
        public static int AspectOf(float aspect) => Mathf.Clamp(Mathf.FloorToInt(aspect / 30f), 0, Aspects - 1);

        /// <summary>Where the matrix is read from: the project's BattleData in the editor, next to the .exe in a build.</summary>
        public static string KnowledgePath =>
            Application.isEditor
                ? Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "BattleData", FileName)
                : Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", FileName);

        static Data Load()
        {
            try
            {
                string path = KnowledgePath;
                if (!File.Exists(path)) { Debug.Log($"[Knowledge] none yet ({path})"); return null; }
                string text = File.ReadAllText(path);
                LoadedHash = ((uint)SailingGame.Core.BattleRng.Key(text)).ToString("x8");
                var d = JsonUtility.FromJson<Data>(text);
                if (d != null) Debug.Log($"[Knowledge] loaded: {d.battles} battles, {d.volleys} broadsides (mechanics v{d.version}), hash {LoadedHash}");
                return d;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Knowledge] cannot read: {e.Message}");
                return null;
            }
        }

        /// <summary>Folds battle summaries into a matrix (older mechanics count a quarter, older than MinVersion and weather
        /// changed by hand — not at all).</summary>
        public static Data Aggregate(IEnumerable<BattleSummary> battles)
        {
            var d = new Data { version = MechanicsVersion };
            foreach (var b in battles)
            {
                // Older than MinVersion: another gunnery (LongGuns the law, #143); any fix on trial: another bot (M20.11)
                if (b == null || b.volleys == null || b.version < MinVersion || b.weatherEdited || !string.IsNullOrEmpty(b.fixes) || !string.IsNullOrEmpty(b.tune)) continue;
                float w = b.version == MechanicsVersion ? 1f : 0.25f;
                d.battles++;
                if (b.positions != null)
                    foreach (var p in b.positions)
                    {
                        if (p == null || p.cell < 0 || p.cell >= PositionCells) continue;
                        d.posN[p.cell] += p.n * w;
                        d.posSum[p.cell] += p.sum * w;
                        d.posGood[p.cell] += p.good * w;
                        d.posBad[p.cell] += p.bad * w;
                    }
                if (b.moves != null)
                    foreach (var m in b.moves)
                    {
                        if (m == null || string.IsNullOrEmpty(m.move)) continue;
                        var st = d.Move(m.move, m.player);
                        if (st == null) d.moves.Add(st = new MoveStat { move = m.move, player = m.player });
                        st.count += w;
                        st.sum += m.score * w;
                        st.sumSq += m.score * m.score * w;
                        if (m.score > GoodScore) st.good += w;
                        else if (m.score < -GoodScore) st.bad += w;
                    }
                foreach (var v in b.volleys)
                {
                    if (v == null || v.ammo < 0 || v.ammo >= Kinds) continue;
                    d.volleys++;
                    int bin = BinOf(v.dist);
                    if (!v.player && v.expected >= 0f)
                    {
                        int i = (LevelIndex(v.difficulty) * Kinds + v.ammo) * Bins + bin;
                        d.accExpected[i] += v.expected * w;
                        // Records before 2026-12-08 counted a raking ball once per part it hit: never more balls than guns
                        int got = v.ammo != 2 && v.gunsFired > 0 ? Mathf.Min(v.aimedHits, v.gunsFired) : v.aimedHits;
                        d.accGot[i] += got * w;
                        if (v.spread > 0f)
                        {
                            d.accSpreadLog[i] += Mathf.Log(v.spread) * w;
                            d.accSpreadW[i] += w;
                        }
                    }
                    int h = (v.ammo * Bins + bin) * 4;
                    d.hitSum[h] += v.hits * w;
                    d.hitSum[h + 1] += v.crew * w;
                    d.hitSum[h + 2] += v.hp * w;
                    d.hitSum[h + 3] += v.guns * w;
                    if (v.player)
                    {
                        int p = ((v.ammo * Bins + bin) * Aspects + AspectOf(v.aspect)) * 4;
                        d.playerSum[p] += w;
                        d.playerSum[p + 1] += v.hits * w;
                        d.playerSum[p + 2] += v.crew * w;
                        d.playerSum[p + 3] += v.hp * w;
                    }
                }
            }
            return d;
        }
    }
}
