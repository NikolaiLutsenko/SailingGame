using SailingGame.Combat;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// Shot selector at the bottom centre of the screen: one square per shot type (round, chain, grape) with its icon
    /// and key number; the selected one is framed in gold. When a side's guns still hold another kind (the new one loads
    /// after the next broadside), a dot on that kind's square shows it — on the left corner for port, the right for starboard.
    /// #293: elements of UI Toolkit, written only when the choice or what is loaded changes.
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
        static readonly string[] Keys = { "1", "2", "3" };

        ShipCannons cannons;
        static Rect shownAt;

        /// <summary>The squares are under this point (mouse px, y up): the aim leaves the cursor to the UI.</summary>
        public static bool Blocks(Vector2 mouseScreen) => shownAt.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y));

        sealed class Square { public VisualElement box, portDot, starDot; public Image icon; public Label key; }
        VisualElement root;
        readonly Square[] squares = new Square[3];

        void Awake() => cannons = GetComponent<ShipCannons>();

        void OnEnable() => HudRoot.Late(Tick);

        void OnDisable()
        {
            HudRoot.Unlate(Tick);
            root?.Show(false);
            shownAt = default;
        }

        void OnDestroy() => root?.RemoveFromHierarchy();

        void Make()
        {
            var layer = HudRoot.Layer(HudLayer.Bottom);
            if (layer == null) return;
            root = Ui.Box(layer, null, "Ammo");
            for (int i = 0; i < squares.Length; i++)
            {
                var q = new Square();
                q.box = Ui.Box(root);
                q.icon = Ui.Picture(q.box, null);
                q.portDot = Ui.Box(q.box, LoadedDot);
                q.starDot = Ui.Box(q.box, LoadedDot);
                q.key = Ui.Text(q.box, 12, true);
                q.key.Shadow(1f, new Color(0f, 0f, 0f, 0.8f));
                squares[i] = q;
            }
        }

        void Tick()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.AmmoHud");
            if (cannons == null) return;
            if (root == null) { Make(); if (root == null) return; }
            root.Show(true);
            int count = Mathf.Min(3, cannons.ammoTypes.Length);
            int selected = cannons.SelectedAmmoIndex;
            int port = cannons.LoadedAmmoIndex(Broadside.Port), starboard = cannons.LoadedAmmoIndex(Broadside.Starboard);
            float total = count * size + (count - 1) * spacing;
            float x0 = (Screen.width - total) * 0.5f, y = Screen.height - bottomMargin - size;
            shownAt = new Rect(x0, y, total, size);
            for (int i = 0; i < squares.Length; i++)
            {
                var q = squares[i];
                q.box.Show(i < count);
                if (i >= count) continue;
                bool on = i == selected;
                q.box.Place(new Rect(x0 + i * (size + spacing), y, size, size));
                q.box.Fill(on ? BackSelected : Back);
                q.box.Frame(on ? 2f : 0f, frameColor);
                // the icon and the rest are placed from the square's outer corner: the frame takes no room
                float f = on ? 2f : 0f, pad = size * 0.14f;
                q.icon.Place(new Rect(pad - f, pad - f, size - pad * 2f, size - pad * 2f));
                q.icon.Picture(HudIcons.Ammo((int)cannons.Ammo(i).kind));
                q.icon.Tint(new Color(1f, 1f, 1f, on ? 1f : 0.55f));

                // Still in the guns although another kind is chosen: a dot per side
                const float d = 7f;
                q.portDot.Show(port == i && port != selected);
                q.portDot.Place(new Rect(4f - f, size - d - 4f - f, d, d));
                q.starDot.Show(starboard == i && starboard != selected);
                q.starDot.Place(new Rect(size - d - 4f - f, size - d - 4f - f, d, d));

                q.key.Place(new Rect(4f - f, 2f - f, 20f, 18f));
                q.key.Set(Keys[i], on ? frameColor : new Color(1f, 1f, 1f, 0.75f));
            }
        }
    }
}
