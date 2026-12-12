using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;
using Time = SailingGame.Core.BattleTime;   // UnityEngine.Time, but the battle clock with the arena's roll seed (M20.12)

namespace SailingGame.AI
{
    /// <summary>
    /// This battle's decisions of every AI captain, for the battle summary window: what he weighed (leaning,
    /// worth as he saw it, chance), what he did, and once its time is up how it went — the same score the journal of
    /// moves gives (her losses minus ours, BattleRecorder.MoveScored, MECHANICS.md M12) and its verdict against how
    /// the battle was going anyway. Cleared when a battle begins.
    /// </summary>
    public static class CaptainJournal
    {
        public class Entry
        {
            public float t;              // seconds into the battle
            public ShipAI ai;
            public string ship, text, move;
            public bool decision;        // a roll (yes / no); false: an event worth knowing (a trick sprung, a ram home)
            public bool go;
            public bool scored;
            public float score;          // + good for him
            public float usual;          // what the same time of this battle was costing him anyway
            public string verdict = "";  // "good" / "bad" / "even"
        }

        public static readonly List<Entry> Entries = new List<Entry>();
        static float battleStart;
        static bool hooked;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Init() { hooked = false; Entries.Clear(); Hook(); }

        static void Hook()
        {
            if (hooked) return;
            hooked = true;
            BattleManager.Began += _ => { Entries.Clear(); battleStart = Time.time; };
            BattleRecorder.MoveScored += OnScored;
        }

        public static void Add(ShipAI ai, string text, string move, bool decision, bool go)
        {
            Hook();
            Entries.Add(new Entry { t = Time.time - battleStart, ai = ai, ship = ai != null ? ai.name : "?", text = text, move = move, decision = decision, go = go });
        }

        /// <summary>A move scored: the oldest decision of that ship with that move still waiting gets it.</summary>
        static void OnScored(ShipTeam ship, bool player, string move, float dist, float score, float usual, string verdict)
        {
            if (player || ship == null) return;
            foreach (var e in Entries)
            {
                if (e.scored || e.move != move || e.ai == null || e.ai.Team != ship) continue;
                e.scored = true;
                e.score = score;
                e.usual = usual;
                e.verdict = verdict;
                return;
            }
        }
    }
}
