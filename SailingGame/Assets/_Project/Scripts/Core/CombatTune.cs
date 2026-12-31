using System;
using System.Collections.Generic;
using System.IO;
using SailingGame.Combat;
using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>The combat knobs (#117). Names go into the presets' file: do not rename, new ones anywhere.</summary>
    public enum Knob
    {
        ArmourSide, ArmourBow, ArmourStern, Structure, Spars, Canvas, Guns, Rudder,
        Damage, CrewKills, Through, FireChance, Ram,
        RoundDamage, ChainDamage, GrapeDamage,
        RoundRange, ChainRange, GrapeRange,
        RoundFall, ChainFall, GrapeFall,
        RoundStretch, ChainStretch, GrapeStretch,
        RoundSpread, ChainSpread, GrapeSpread,
        RoundSpreadGrowth, ChainSpreadGrowth, GrapeSpreadGrowth,
        ConvergeTime, AimLoss, AimFreeRate, Unconverged,
        Reload, Repair, Pumps, FireFight, Refloat, SailWork, Helm,
        Speed, Acceleration, TurnRadius, TurnRate,
        Flood,
        HelmEase, HelmEaseWay,   // #386: the rudder home; how much by her way
        TurnInertia, Pivot,
        Pace,   // #386: how many times quicker than life she sails and manoeuvres (×1 = SailPolar.gameSpeedMultiplier)
        ForeAftAngle, SquareAngle, SpritAngle,   // #386: the nearest each kind of sail works to the wind (the player's ship)
        SternWay, LeeFall,   // the squares aback; the bow falling off the wind without way
        Harm, Magazine,   // switches: 1 = on (the game as it is), 0 = off
    }

    /// <summary>
    /// The combat's live knobs (#117; F11 → "Бій", UI/CombatOverlay): multipliers of today's balance, the same for every
    /// ship. Read where the number is used, never written into the assets or the ships' fields, so ×1 is exactly the game
    /// as it is. The arena and the capture runs never leave ×1. MECHANICS.md M17.18.
    /// </summary>
    public static class CombatTune
    {
        static readonly int Count = Enum.GetValues(typeof(Knob)).Length;
        static readonly float[] values = Ones();

        /// <summary>A knob moved.</summary>
        public static event Action Changed;
        /// <summary>Goes up with every change: for what is reckoned once and kept (the bot's range tables).</summary>
        public static int Version { get; private set; }
        static void Touch() { Version++; Changed?.Invoke(); }
        /// <summary>The name of the preset the knobs stand at; "" once one is moved by hand.</summary>
        public static string PresetName { get; private set; } = "";

        static float[] Ones()
        {
            var v = new float[Count];
            for (int i = 0; i < v.Length; i++) v[i] = 1f;
            return v;
        }

        /// <summary>The number to reckon with: a manoeuvre's rates go with <see cref="Knob.Pace"/> too (M7.3).</summary>
        public static float Get(Knob k) => k switch
        {
            Knob.Speed or Knob.TurnRate or Knob.Helm or Knob.HelmEase or Knob.SailWork or Knob.LeeFall => values[(int)k] * values[(int)Knob.Pace],
            _ => values[(int)k],
        };
        /// <summary>The knob itself, as its slider stands.</summary>
        public static float Raw(Knob k) => values[(int)k];
        /// <summary>A switch (<see cref="Knob.Harm"/>, <see cref="Knob.Magazine"/>).</summary>
        public static bool On(Knob k) => values[(int)k] > 0.5f;
        /// <summary>A knob each kind of shot has its own of; <paramref name="round"/> is the round shot's.</summary>
        public static float Get(Knob round, AmmoKind kind) => values[(int)round + (int)kind];

        public static void Set(Knob k, float value)
        {
            if (Locked || values[(int)k] == value) return;
            values[(int)k] = value;
            PresetName = "";
            Touch();
        }

        public static void Reset()
        {
            if (IsDefault) return;
            for (int i = 0; i < values.Length; i++) values[i] = 1f;
            PresetName = "";
            Touch();
        }

        public static bool IsDefault
        {
            get
            {
                foreach (float v in values) if (v != 1f) return false;
                return true;
            }
        }

        /// <summary>The knobs off ×1, for the log and the battle's record; "" = none.</summary>
        public static string Describe()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < values.Length; i++)
                if (values[i] != 1f)
                    sb.Append(sb.Length > 0 ? ", " : "").Append((Knob)i).Append(" x")
                      .Append(values[i].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        static bool? locked;
        /// <summary>The arena and the capture runs: always ×1. Not a voyage opened to be played (-voyagePlay).</summary>
        public static bool Locked
        {
            get
            {
                if (locked.HasValue) return locked.Value;
                bool on = Application.isBatchMode;
                foreach (var a in Environment.GetCommandLineArgs()) { on |= a.StartsWith("-arena") || a.StartsWith("-capture"); if (a == "-voyagePlay") return (locked = false).Value; }
                locked = on;
                return on;
            }
        }

        // ------------------------------------------------------------------ presets

        [Serializable] public class KnobValue { public string knob; public float value; }
        [Serializable] public class Preset { public string name; public KnobValue[] values = new KnobValue[0]; }
        [Serializable] class Store { public string startWith = ""; public List<Preset> presets = new List<Preset>(); }

        static Store store;
        static string FilePath => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "CombatPresets.json");

        static Store Data
        {
            get
            {
                if (store != null) return store;
                try { if (File.Exists(FilePath)) store = JsonUtility.FromJson<Store>(File.ReadAllText(FilePath)); }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Tune] {FilePath} not read: {e.Message}");
                    // The next save must not write over presets that only failed to parse
                    try { File.Copy(FilePath, FilePath + ".bad", true); } catch (Exception) { }
                }
                store ??= new Store();
                store.presets ??= new List<Preset>();
                return store;
            }
        }

        static void Write()
        {
            try { File.WriteAllText(FilePath, JsonUtility.ToJson(Data, true)); }
            catch (Exception e) { Debug.LogWarning($"[Tune] {FilePath} not written: {e.Message}"); }
        }

        public static IReadOnlyList<Preset> Presets => Data.presets;

        /// <summary>The preset the game starts with; "" = none, ×1.</summary>
        public static string StartWith
        {
            get => Data.startWith ?? "";
            set { Data.startWith = value ?? ""; Write(); }
        }

        /// <summary>The knobs as they stand, under this name (one of the same name is replaced).</summary>
        public static void Save(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return;
            var list = new List<KnobValue>();
            for (int i = 0; i < values.Length; i++)
                if (values[i] != 1f) list.Add(new KnobValue { knob = ((Knob)i).ToString(), value = values[i] });
            var p = Data.presets.Find(x => x.name == name);
            if (p == null) Data.presets.Add(p = new Preset { name = name });
            p.values = list.ToArray();
            PresetName = name;
            Write();
        }

        public static void Load(Preset p)
        {
            if (p == null || Locked) return;
            for (int i = 0; i < values.Length; i++) values[i] = 1f;
            if (p.values != null)
                foreach (var v in p.values)
                    if (Enum.TryParse(v.knob, out Knob k) && Enum.IsDefined(typeof(Knob), k) && float.IsFinite(v.value))
                        values[(int)k] = Mathf.Clamp(v.value, 0f, Max(k));
                    else Debug.LogWarning($"[Tune] preset \"{p.name}\": \"{v.knob}\" is no knob, left out");
            for (int i = 0; i < values.Length; i++) values[i] = Mathf.Max(values[i], Min((Knob)i));
            PresetName = p.name;
            Touch();
        }

        public static void Delete(Preset p)
        {
            if (!Data.presets.Remove(p)) return;
            if (Data.startWith == p.name) Data.startWith = "";
            if (PresetName == p.name) PresetName = "";
            Write();
        }

        /// <summary>The least a knob goes to: 0 for those that can be switched off, else a quarter (a shot's reach: a half).</summary>
        public static float Min(Knob k) => k switch
        {
            Knob.CrewKills or Knob.Through or Knob.FireChance or Knob.Ram or Knob.AimLoss or Knob.AimFreeRate => 0f,
            Knob.HelmEaseWay or Knob.SternWay or Knob.LeeFall => 0f,
            Knob.ForeAftAngle or Knob.SquareAngle or Knob.SpritAngle => 0.5f,
            Knob.Flood or Knob.Harm or Knob.Magazine => 0f,
            Knob.RoundFall or Knob.ChainFall or Knob.GrapeFall => 0f,
            Knob.RoundSpreadGrowth or Knob.ChainSpreadGrowth or Knob.GrapeSpreadGrowth => 0f,
            Knob.RoundRange or Knob.ChainRange or Knob.GrapeRange => 0.5f,
            _ => 0.25f,
        };

        /// <summary>The most: a shot's reach ×2 (past it the flight outlasts the aim's reckoning, 12 s).</summary>
        public static float Max(Knob k) => k switch
        {
            Knob.RoundRange or Knob.ChainRange or Knob.GrapeRange => 2f,
            Knob.Harm or Knob.Magazine => 1f,
            Knob.ForeAftAngle or Knob.SquareAngle or Knob.SpritAngle => 1.5f,
            _ => Min(k) == 0f ? 3f : 4f,
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void StartWithPreset()
        {
            if (Locked || StartWith.Length == 0) return;
            var p = Data.presets.Find(x => x.name == StartWith);
            if (p == null) return;
            Load(p);
            Debug.Log($"[Tune] started with preset \"{p.name}\": {Describe()}");
        }
    }
}
