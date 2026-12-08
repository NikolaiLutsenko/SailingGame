using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// Ship choice at the start of the game (Battle scene: every ship of the game is built into it, inactive): your
    /// ship, the enemy's ship and the kind of battle. The game waits while it is open; F4 opens it again (a new battle).
    /// Swaps the player's ship for the camera, the battle, the wind streaks and the buoys; enemies and the ally come
    /// from the chosen type's AI copies. See MECHANICS.md → M11.3.
    /// </summary>
    public class ShipSelectWindow : MonoBehaviour
    {
        [System.Serializable]
        public class Entry
        {
            public string title, note;
            public ShipTeam player;
            public ShipAI enemy1, enemy2, ally;
        }

        public Entry[] ships = new Entry[0];
        public BattleManager battle;
        public ShipCamera shipCamera;
        public WindStreaks streaks;
        public TestBuoys buoys;
        public int playerIndex, enemyIndex;

        public static bool IsOpen { get; private set; }

        BattleManager.BattleMode mode = BattleManager.BattleMode.Duel;
        float pausedScale = 1f;
        bool chosenOnce;
        GUIStyle title, head, text, note, button, chosen, go;
        static readonly Color Back = new Color(0.06f, 0.07f, 0.09f, 0.96f);

        static readonly (BattleManager.BattleMode mode, string label)[] Modes =
        {
            (BattleManager.BattleMode.Duel, "Дуель 1 на 1"),
            (BattleManager.BattleMode.OneVsTwo, "1 проти 2"),
            (BattleManager.BattleMode.TwoVsTwo, "2 на 2 (союзник — як твій)"),
            (BattleManager.BattleMode.TargetPractice, "Стрільби по мішені"),
        };

        void Start()
        {
            if (battle != null) mode = battle.startMode;
            // only the chosen player's ship lives; the others wait switched off
            for (int i = 0; i < ships.Length; i++) SetPlayerActive(i, i == playerIndex);
            Open();
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (!IsOpen && kb.f4Key.wasPressedThisFrame && !StatsWindow.IsOpen) Open();
            else if (IsOpen && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)) Apply();
            else if (IsOpen && chosenOnce && kb.escapeKey.wasPressedThisFrame) Close();
        }

        void OnDisable()
        {
            if (IsOpen) Close();
        }

        /// <summary>Back to the ship choice (the game menu's "new battle"): the current battle goes on until a new one starts.</summary>
        public void OpenChoice()
        {
            if (!IsOpen) Open();
        }

        void Open()
        {
            IsOpen = true;
            pausedScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            Time.timeScale = 0f;
        }

        void Close()
        {
            IsOpen = false;
            Time.timeScale = pausedScale;
        }

        void SetPlayerActive(int i, bool on)
        {
            if (i < 0 || i >= ships.Length || ships[i].player == null) return;
            ships[i].player.gameObject.SetActive(on);
        }

        /// <summary>The chosen ships into the battle; a new battle starts.</summary>
        void Apply()
        {
            if (ships.Length == 0 || battle == null) { Close(); return; }
            playerIndex = Mathf.Clamp(playerIndex, 0, ships.Length - 1);
            enemyIndex = Mathf.Clamp(enemyIndex, 0, ships.Length - 1);
            var me = ships[playerIndex];
            var foe = ships[enemyIndex];

            // the previous battle's ships away (all types), the chosen player's ship in its place
            Transform old = battle.player != null ? battle.player.transform : null;
            foreach (var e in ships)
            {
                if (e.enemy1 != null) e.enemy1.gameObject.SetActive(false);
                if (e.enemy2 != null) e.enemy2.gameObject.SetActive(false);
                if (e.ally != null) e.ally.gameObject.SetActive(false);
            }
            for (int i = 0; i < ships.Length; i++)
                if (i != playerIndex) SetPlayerActive(i, false);
            var ship = me.player;
            if (old != null && old != ship.transform)
            {
                // the new ship takes the old one's place and heading on the water
                var hull = ship.GetComponent<ShipHull>();
                Vector3 p = old.position;
                p.y = hull != null ? -hull.waterlineY : ship.transform.position.y;
                ship.transform.SetPositionAndRotation(p, Quaternion.Euler(0f, old.eulerAngles.y, 0f));
            }
            ship.gameObject.SetActive(true);
            var body = ship.GetComponent<Rigidbody>();
            if (body != null && !body.isKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }

            battle.player = ship;
            battle.enemies = new[] { foe.enemy1, foe.enemy2 };
            battle.ally = me.ally;
            if (shipCamera != null) { shipCamera.target = ship.transform; shipCamera.SnapToConfigured(); }
            if (streaks != null) streaks.focus = ship.transform;
            if (buoys != null) buoys.target = ship.transform;

            Close();
            chosenOnce = true;
            Debug.Log($"[Ships] you: {me.title}, enemy: {foe.title}, {mode}");
            battle.Begin(mode);
        }

        void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            title.normal.textColor = new Color(0.95f, 0.9f, 0.78f);
            head = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };
            head.normal.textColor = new Color(0.9f, 0.85f, 0.7f);
            text = new GUIStyle(GUI.skin.label) { fontSize = 15, wordWrap = true };
            text.normal.textColor = new Color(0.85f, 0.85f, 0.85f);
            note = new GUIStyle(text) { fontSize = 13 };
            note.normal.textColor = new Color(0.65f, 0.65f, 0.62f);
            button = new GUIStyle(GUI.skin.button) { fontSize = 16, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(12, 8, 6, 6) };
            chosen = new GUIStyle(button) { fontStyle = FontStyle.Bold };
            chosen.normal.textColor = chosen.hover.textColor = new Color(1f, 0.85f, 0.4f);
            chosen.normal.background = chosen.hover.background = Tex(new Color(0.32f, 0.24f, 0.1f, 1f));
            go = new GUIStyle(GUI.skin.button) { fontSize = 20, fontStyle = FontStyle.Bold };
        }

        static Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c); t.Apply();
            return t;
        }

        string Stats(Entry e)
        {
            if (e.player == null) return "";
            var d = e.player.GetComponent<ShipDamage>();
            var c = e.player.GetComponent<ShipCannons>();
            int guns = c != null ? c.cannons.Length : 0;
            return $"{guns} гармат · екіпаж {(d != null ? d.crewMax : 0)} · корпус {(d != null ? d.hullHPMax : 0):F0} HP";
        }

        void Column(Rect r, string caption, ref int index)
        {
            GUI.Label(new Rect(r.x, r.y, r.width, 28), caption, head);
            float y = r.y + 34;
            for (int i = 0; i < ships.Length; i++)
            {
                var e = ships[i];
                if (GUI.Button(new Rect(r.x, y, r.width, 34), e.title, i == index ? chosen : button)) index = i;
                y += 36;
                GUI.Label(new Rect(r.x + 12, y, r.width - 12, 20), Stats(e), note);
                y += 20;
                if (!string.IsNullOrEmpty(e.note))
                {
                    float h = note.CalcHeight(new GUIContent(e.note), r.width - 12);
                    GUI.Label(new Rect(r.x + 12, y, r.width - 12, h), e.note, note);
                    y += h;
                }
                y += 10;
            }
        }

        void OnGUI()
        {
            if (!IsOpen) return;
            Styles();
            GUI.depth = -100;
            float w = Mathf.Min(980f, Screen.width - 40f), h = Mathf.Min(640f, Screen.height - 40f);
            var box = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
            var back = GUI.color; GUI.color = Back;
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            GUI.color = back;
            GUI.Label(new Rect(box.x, box.y + 14, w, 36), "Вибір кораблів", title);

            float colW = (w - 90f) / 2f, top = box.y + 70f;
            Column(new Rect(box.x + 30, top, colW, h - 200), "Твій корабель", ref playerIndex);
            Column(new Rect(box.x + 60 + colW, top, colW, h - 200), "Корабель ворога", ref enemyIndex);

            float my = box.yMax - 120;
            GUI.Label(new Rect(box.x + 30, my, 120, 30), "Бій:", head);
            float mx = box.x + 100, mw = (w - 130f) / Modes.Length;
            for (int i = 0; i < Modes.Length; i++)
                if (GUI.Button(new Rect(mx + i * mw, my, mw - 8, 32), Modes[i].label, Modes[i].mode == mode ? chosen : button))
                    mode = Modes[i].mode;

            if (GUI.Button(new Rect(box.x + w / 2 - 120, box.yMax - 64, 240, 44), "В бій!  (Enter)", go)) Apply();
            GUI.Label(new Rect(box.x + 30, box.yMax - 26, w - 60, 20),
                chosenOnce ? "F4 — знову це вікно · Esc — повернутись до бою" : "F4 — знову це вікно під час гри", note);
        }
    }
}
