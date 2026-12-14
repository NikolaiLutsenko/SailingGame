using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>
    /// The player's aiming aids that can be turned off (#154, MECHANICS.md M10.8 "Налаштування прицілювання"): each a
    /// switch kept in PlayerPrefs, seen at once. The physical limits (the ceiling and floor), the spike over the mark, the
    /// gun ring and the blinks are always shown. Only looks: the arena never draws them.
    /// </summary>
    public static class AimAssist
    {
        public enum EnemyMarkMode { Off = 0, Centre = 1, Lead = 2 }

        public static bool Cone { get => Get(0); set => Set(0, value); }          // the broadside's cone (its surface)
        public static bool ConeLines { get => Get(1); set => Set(1, value); }     // the cone's lines on the water and the ship
        public static bool SingleArc { get => Get(2); set => Set(2, value); }     // the picked gun's flight arc
        public static bool Drift { get => Get(3); set => Set(3, value); }         // the cone / arc carried by the ship's way and the ripple
        public static bool Arrow { get => Get(4); set => Set(4, value); }         // the arrow to the enemy in focus off the screen
        public static bool CrossLines { get => Get(5); set => Set(5, value); }    // the crosshair's lines through the fan
        public static bool Labels { get => Get(6); set => Set(6, value); }        // the height and range by the mark
        public static bool DeckScale { get => Get(7); set => Set(7, value); }     // the range scale from the deck
        public static bool ZoneOutline { get => Get(8); set => Set(8, value); }   // the zone's outline / fill

        public static EnemyMarkMode EnemyMark
        {
            get { Load(); return enemyMark; }
            set { Load(); enemyMark = value; PlayerPrefs.SetInt(EnemyKey, (int)value); }
        }

        const int Count = 9;
        const string Key = "Settings.AimAssist.", EnemyKey = "Settings.AimAssist.EnemyMark";
        static readonly bool[] flags = new bool[Count];
        static EnemyMarkMode enemyMark = EnemyMarkMode.Lead;
        static bool loaded;

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            for (int i = 0; i < Count; i++) flags[i] = PlayerPrefs.GetInt(Key + i, 1) != 0;
            enemyMark = (EnemyMarkMode)Mathf.Clamp(PlayerPrefs.GetInt(EnemyKey, (int)EnemyMarkMode.Lead), 0, 2);
        }

        static bool Get(int i) { Load(); return flags[i]; }

        static void Set(int i, bool on)
        {
            Load();
            flags[i] = on;
            PlayerPrefs.SetInt(Key + i, on ? 1 : 0);
        }

        /// <summary>Everything on.</summary>
        public static void All()
        {
            for (int i = 0; i < Count; i++) Set(i, true);
            EnemyMark = EnemyMarkMode.Lead;
        }

        /// <summary>The minimum: the crosshair's lines, the height and range, the zone's outline; nothing else.</summary>
        public static void Minimum()
        {
            for (int i = 0; i < Count; i++) Set(i, false);
            CrossLines = Labels = ZoneOutline = true;
            EnemyMark = EnemyMarkMode.Off;
        }

        /// <summary>No lead hints: all on but the cone and arc not carried off, the enemy's spike on her centre.</summary>
        public static void NoLead()
        {
            All();
            Drift = false;
            EnemyMark = EnemyMarkMode.Centre;
        }

        public static bool IsAll() { Load(); foreach (var f in flags) if (!f) return false; return enemyMark == EnemyMarkMode.Lead; }

        public static bool IsMinimum()
        {
            Load();
            for (int i = 0; i < Count; i++) if (flags[i] != (i == 5 || i == 6 || i == 8)) return false;
            return enemyMark == EnemyMarkMode.Off;
        }

        public static bool IsNoLead()
        {
            Load();
            for (int i = 0; i < Count; i++) if (flags[i] != (i != 3)) return false;
            return enemyMark == EnemyMarkMode.Centre;
        }
    }
}
