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
        /// <summary>The two aims (#321): each keeps its own set of aids. Sim is the aim of 2026-12-14 as it was, until its own work.</summary>
        public enum AimMode { Arcade = 0, Sim = 1 }

        public static AimMode Mode
        {
            get { Load(); return mode; }
            set { Load(); if (mode == value) return; mode = value; PlayerPrefs.SetInt(ModeKey, (int)value); Read(); }
        }

        public static bool Arcade => Mode == AimMode.Arcade;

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
        public static bool HitFill { get => Get(9); set => Set(9, value); }       // what the cone hits, filled (#321)

        public static EnemyMarkMode EnemyMark
        {
            get { Load(); return enemyMark; }
            set { Load(); enemyMark = value; PlayerPrefs.SetInt(Key + "EnemyMark", (int)value); }
        }

        const int Count = 10;
        const string SimKey = "Settings.AimAssist.", ArcadeKey = "Settings.AimAssist.Arcade.", ModeKey = "Settings.AimAssist.Mode";
        static string Key => mode == AimMode.Arcade ? ArcadeKey : SimKey;
        // Few things on the screen (#321): the cone, its lines and fill, the drift, the arrow, the zone's outline
        static readonly bool[] arcadeDefaults = { true, true, false, true, true, false, false, false, true, true };
        static readonly bool[] simDefaults = { true, true, true, true, true, true, true, true, true, false };
        static bool[] DefaultFlags => mode == AimMode.Arcade ? arcadeDefaults : simDefaults;
        static readonly bool[] flags = new bool[Count];
        static EnemyMarkMode enemyMark = EnemyMarkMode.Lead;
        static AimMode mode;
        static bool loaded;

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            mode = (AimMode)Mathf.Clamp(PlayerPrefs.GetInt(ModeKey, (int)AimMode.Arcade), 0, 1);
            Read();
        }

        /// <summary>The mode's own set.</summary>
        static void Read()
        {
            for (int i = 0; i < Count; i++) flags[i] = PlayerPrefs.GetInt(Key + i, DefaultFlags[i] ? 1 : 0) != 0;
            enemyMark = (EnemyMarkMode)Mathf.Clamp(PlayerPrefs.GetInt(Key + "EnemyMark", (int)EnemyMarkMode.Lead), 0, 2);
        }

        static bool Get(int i) { Load(); return flags[i]; }

        static void Set(int i, bool on)
        {
            Load();
            flags[i] = on;
            PlayerPrefs.SetInt(Key + i, on ? 1 : 0);
        }

        /// <summary>The mode's own set as it comes.</summary>
        public static void Defaults()
        {
            for (int i = 0; i < Count; i++) Set(i, DefaultFlags[i]);
            EnemyMark = EnemyMarkMode.Lead;
        }

        public static bool IsDefaults()
        {
            Load();
            for (int i = 0; i < Count; i++) if (flags[i] != DefaultFlags[i]) return false;
            return enemyMark == EnemyMarkMode.Lead;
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
