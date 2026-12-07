using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.AI
{
    /// <summary>
    /// Test battles against the AI. The ships are already in the scene (built by the scene builder, inactive until a
    /// battle needs them); a battle places them around the player, by the wind, and lets the AI loose.
    /// F5 — target practice (the anchored dummy), F6 — duel 1 on 1, F7 — 1 against 2, F8 — 2 on 2 (an AI ally),
    /// F9 — difficulty (easy / normal / hard; starts a new battle). R still repairs every ship and puts the AI ships
    /// back where the battle started them.
    /// Won: every enemy sunk (water or hull HP 0), struck or without the men to work her. Lost: the same for your ship.
    /// </summary>
    public class BattleManager : MonoBehaviour
    {
        public enum BattleMode { TargetPractice, Duel, OneVsTwo, TwoVsTwo }

        public ShipTeam player;
        [Tooltip("The anchored target dummy (target practice only)")]
        public GameObject dummy;
        public ShipAI[] enemies = new ShipAI[2];
        public ShipAI ally;
        [Tooltip("Easy, Normal, Hard")]
        public AIDifficulty[] difficulties = new AIDifficulty[3];
        public int difficultyIndex = 1;
        public BattleMode startMode = BattleMode.Duel;

        [Header("Placement")]
        [Tooltip("Distance to the enemy at the start, m")]
        public float enemyDistance = 550f;
        [Tooltip("The ally starts this far to the player's side, m")]
        public float allyDistance = 160f;

        [Header("Wind")]
        [Tooltip("Every battle starts with a new wind: any direction, a speed in windSpeedRange")]
        public bool randomWind = true;
        [Tooltip("Mean wind speed of a battle, m/s (~4 light breeze .. ~11 fresh)")]
        public Vector2 windSpeedRange = new Vector2(4f, 11f);

        public BattleMode Mode { get; private set; }

        GUIStyle bigStyle, smallStyle;
        float startedAt;
        bool announced, begunOnce;

        void Start() => Begin(startMode);

        void Update()
        {
            var k = Keyboard.current;
            if (k == null) return;
            if (k.f5Key.wasPressedThisFrame) Begin(BattleMode.TargetPractice);
            if (k.f6Key.wasPressedThisFrame) Begin(BattleMode.Duel);
            if (k.f7Key.wasPressedThisFrame) Begin(BattleMode.OneVsTwo);
            if (k.f8Key.wasPressedThisFrame) Begin(BattleMode.TwoVsTwo);
            if (k.f9Key.wasPressedThisFrame)
            {
                difficultyIndex = (difficultyIndex + 1) % Mathf.Max(1, difficulties.Length);
                Begin(Mode);
            }
            if (!announced && Outcome != 0)
            {
                announced = true;
                Debug.Log($"[Battle] {(Outcome > 0 ? "VICTORY" : "DEFEAT")} after {Time.time - startedAt:F0} s");
            }
        }

        AIDifficulty Difficulty => difficulties != null && difficulties.Length > 0
            ? difficulties[Mathf.Clamp(difficultyIndex, 0, difficulties.Length - 1)] : null;

        /// <summary>A battle (or target practice) starts or restarts.</summary>
        public static event System.Action<BattleMode> Began;

        public void Begin(BattleMode mode)
        {
            Mode = mode;
            Began?.Invoke(mode);
            startedAt = Time.time;
            announced = false;
            if (player == null) return;
            // A new battle after the first: the player's ship is repaired (where she is; brought back if she sank)
            var playerDamage = player.GetComponent<ShipDamage>();
            if (begunOnce && playerDamage != null) playerDamage.Repair(!player.gameObject.activeSelf);
            begunOnce = true;

            foreach (var e in enemies) if (e != null) e.gameObject.SetActive(false);
            if (ally != null) ally.gameObject.SetActive(false);
            if (dummy != null) dummy.SetActive(mode == BattleMode.TargetPractice);

            Vector3 p = player.transform.position;
            var helm = player.GetComponent<ShipHelmControl>();
            Vector3 bow = helm != null ? helm.Bow : player.transform.forward;
            Vector3 right = Vector3.Cross(Vector3.up, bow);
            switch (mode)
            {
                case BattleMode.Duel:
                    Place(enemies[0], p + Rotate(bow, 45f) * enemyDistance, 225f + 30f, bow, 1);
                    break;
                case BattleMode.OneVsTwo:
                    Place(enemies[0], p + Rotate(bow, 40f) * enemyDistance, 225f + 30f, bow, 1);
                    Place(enemies[1], p + Rotate(bow, 15f) * (enemyDistance + 120f), 225f + 20f, bow, 1);
                    break;
                case BattleMode.TwoVsTwo:
                    Place(ally, p - right * allyDistance - bow * 40f, 0f, bow, ShipTeam.PlayerTeam);
                    Place(enemies[0], p + Rotate(bow, 40f) * enemyDistance, 225f + 30f, bow, 1);
                    Place(enemies[1], p + Rotate(bow, 10f) * (enemyDistance + 120f), 225f + 20f, bow, 1);
                    break;
            }
            string what = mode == BattleMode.TargetPractice ? "target practice" : $"{mode}, {(Difficulty != null ? Difficulty.name : "?")}";
            var wind = SailingGame.Wind.WindSystem.Instance;
            if (randomWind && wind != null && mode != BattleMode.TargetPractice)
                wind.SetBase(Random.Range(0f, 360f), Random.Range(windSpeedRange.x, windSpeedRange.y));
            if (wind != null)
            {
                // Where the wind comes from, seen from the player's bow (0 = right ahead)
                float from = Mathf.Repeat(wind.baseDirection + 180f, 360f);
                float rel = Vector3.SignedAngle(bow, Rotate(Vector3.forward, from), Vector3.up);
                what += $", wind {wind.baseSpeed:F1} m/s from {from:F0}° ({rel:+0;-0}° off the player's bow)";
            }
            Debug.Log($"[Battle] new battle: {what}");
            BattleRecorder.Instance?.BeginBattle(this, mode, Difficulty != null ? Difficulty.name : "?");
        }

        /// <summary>Puts an AI ship at a point, heading <paramref name="turn"/> degrees from the player's heading, and starts its AI.</summary>
        void Place(ShipAI ai, Vector3 position, float turn, Vector3 playerBow, int team)
        {
            if (ai == null) return;
            var go = ai.gameObject;
            var hull = go.GetComponent<ShipHull>();
            float bowSign = hull != null ? hull.bowSign : 1f;
            position.y = player.transform.position.y;
            Vector3 heading = Rotate(playerBow, turn);
            var rotation = Quaternion.LookRotation(heading * bowSign, Vector3.up);
            var d = go.GetComponent<ShipDamage>();
            bool wokeBefore = d != null && BattleState.Woke(d);
            go.transform.SetPositionAndRotation(position, rotation);
            go.SetActive(true);
            if (d != null)
            {
                d.SetHome(position, rotation);
                if (wokeBefore) d.Repair(true);
                BattleState.MarkWoke(d);
            }
            var t = go.GetComponent<ShipTeam>();
            if (t != null) t.team = team;
            ai.passive = false;
            ai.difficulty = Difficulty != null ? Difficulty : ai.difficulty;
            ai.ResetBrain();
        }

        static Vector3 Rotate(Vector3 dir, float degrees) => Quaternion.AngleAxis(degrees, Vector3.up) * dir;

        /// <summary>+1 won, -1 lost, 0 still fighting (or target practice).</summary>
        public int Outcome
        {
            get
            {
                if (Mode == BattleMode.TargetPractice || player == null) return 0;
                if (!player.Fighting) return -1;
                foreach (var e in enemies)
                    if (e != null && e.gameObject.activeInHierarchy && e.Team != null && e.Team.Fighting) return 0;
                return 1;
            }
        }

        void OnGUI()
        {
            smallStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 15, alignment = TextAnchor.UpperRight };
            smallStyle.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
            string diff = Difficulty != null ? Difficulty.name : "?";
            string mode = Mode switch
            {
                BattleMode.TargetPractice => "target practice",
                BattleMode.Duel => "duel 1 on 1",
                BattleMode.OneVsTwo => "1 against 2",
                _ => "2 on 2",
            };
            GUI.Label(new Rect(Screen.width - 620f, 40f, 600f, 22f), $"{mode} · AI {diff}", smallStyle);
            GUI.Label(new Rect(Screen.width - 620f, 62f, 600f, 22f), "F5 target · F6 1v1 · F7 1v2 · F8 2v2 · F9 difficulty", smallStyle);

            int outcome = Outcome;
            if (outcome == 0) return;
            bigStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 46, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            string text = outcome > 0 ? "VICTORY" : "DEFEAT";
            var r = new Rect(0f, Screen.height * 0.22f, Screen.width, 60f);
            bigStyle.normal.textColor = new Color(0f, 0f, 0f, 0.6f);
            GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, bigStyle);
            bigStyle.normal.textColor = outcome > 0 ? new Color(1f, 0.85f, 0.4f) : new Color(1f, 0.4f, 0.3f);
            GUI.Label(r, text, bigStyle);
        }

        /// <summary>Which ships have been switched on once (their components have woken up and can be repaired).</summary>
        static class BattleState
        {
            static readonly System.Collections.Generic.HashSet<ShipDamage> woke = new System.Collections.Generic.HashSet<ShipDamage>();
            public static bool Woke(ShipDamage d) => woke.Contains(d);
            public static void MarkWoke(ShipDamage d) => woke.Add(d);
        }
    }
}
