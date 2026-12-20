using SailingGame.Combat;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Shot selector at the bottom centre of the screen: one square per shot type (round, chain, grape) with its icon
    /// and key number; the selected one is framed in gold. When a side's guns still hold another kind (the new one loads
    /// after the next broadside), a dot on that kind's square shows it — on the left corner for port, the right for starboard.
    /// </summary>
    [RequireComponent(typeof(ShipCannons))]
    public class AmmoHud : MonoBehaviour
    {
        public float size = 56f;
        public float spacing = 10f;
        public float bottomMargin = 26f;
        public Color frameColor = new Color(1f, 0.82f, 0.35f, 1f);

        static readonly Color Back = new Color(0f, 0f, 0f, 0.45f), BackSelected = new Color(0.28f, 0.22f, 0.1f, 0.75f);
        static readonly Color LoadedDot = new Color(1f, 0.82f, 0.35f, 1f);

        ShipCannons cannons;
        GUIStyle keyStyle;
        static readonly string[] Keys = { "1", "2", "3" };

        void Awake() => cannons = GetComponent<ShipCannons>();

        void OnGUI()
        {
            using var hud = SailingGame.UI.HudBatch.Scope();
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.AmmoHud");   // #250: IMGUI is drawn inside the render pipeline
            if (cannons == null || Event.current.type != EventType.Repaint) return;
            keyStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperLeft };
            int count = Mathf.Min(3, cannons.ammoTypes.Length);
            int selected = cannons.SelectedAmmoIndex;
            int port = cannons.LoadedAmmoIndex(Broadside.Port), starboard = cannons.LoadedAmmoIndex(Broadside.Starboard);
            float total = count * size + (count - 1) * spacing;
            float x0 = (Screen.width - total) * 0.5f, y = Screen.height - bottomMargin - size;
            var white = HudIcons.White;
            var old = GUI.color;
            for (int i = 0; i < count; i++)
            {
                bool on = i == selected;
                var r = new Rect(x0 + i * (size + spacing), y, size, size);
                GUI.color = on ? BackSelected : Back;
                SailingGame.UI.HudBatch.Texture(r, white);
                if (on)
                {
                    GUI.color = frameColor;
                    const float f = 2f;
                    SailingGame.UI.HudBatch.Texture(new Rect(r.x, r.y, r.width, f), white);
                    SailingGame.UI.HudBatch.Texture(new Rect(r.x, r.yMax - f, r.width, f), white);
                    SailingGame.UI.HudBatch.Texture(new Rect(r.x, r.y, f, r.height), white);
                    SailingGame.UI.HudBatch.Texture(new Rect(r.xMax - f, r.y, f, r.height), white);
                }
                GUI.color = new Color(1f, 1f, 1f, on ? 1f : 0.55f);
                float pad = size * 0.14f;
                SailingGame.UI.HudBatch.Texture(new Rect(r.x + pad, r.y + pad, r.width - pad * 2f, r.height - pad * 2f), HudIcons.Ammo((int)cannons.Ammo(i).kind));

                // Still in the guns although another kind is chosen: a dot per side
                float d = 7f;
                GUI.color = LoadedDot;
                if (port == i && port != selected) SailingGame.UI.HudBatch.Texture(new Rect(r.x + 4f, r.yMax - d - 4f, d, d), white);
                if (starboard == i && starboard != selected) SailingGame.UI.HudBatch.Texture(new Rect(r.xMax - d - 4f, r.yMax - d - 4f, d, d), white);

                GUI.color = Color.white;
                var key = HudText.Of(Keys[i]);
                keyStyle.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
                SailingGame.UI.HudBatch.Label(new Rect(r.x + 5f, r.y + 3f, 20f, 18f), key, keyStyle);
                keyStyle.normal.textColor = on ? frameColor : new Color(1f, 1f, 1f, 0.75f);
                SailingGame.UI.HudBatch.Label(new Rect(r.x + 4f, r.y + 2f, 20f, 18f), key, keyStyle);
            }
            GUI.color = old;
        }
    }
}
