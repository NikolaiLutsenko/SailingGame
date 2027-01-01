using UnityEngine;

namespace SailingGame.UI.Toolkit
{
    /// <summary>The main menu's presentation over the live sea and ship preview.</summary>
    internal sealed class UiKitMainMenu
    {
        static readonly Color Dark = new Color(0.01f, 0.015f, 0.025f);
        internal static readonly Color Text = new Color(0.95f, 0.91f, 0.8f);
        internal static readonly Color TitleShadow = new Color(0f, 0f, 0f, 0.75f);
        internal static readonly Color CardBackground = WithAlpha(Dark, 0.78f);
        internal static readonly Color CardAccent = WithAlpha(UiTheme.MenuSelectionEdge, 0.85f);
        internal static readonly Color CardDivider = WithAlpha(UiTheme.MenuSelectionEdge, 0.35f);
        internal static readonly Color StatTrack = WithAlpha(Color.white, 0.1f);

        internal static Color TileBackground(bool hot, bool selected) =>
            WithAlpha(Dark, hot ? 0.9f : selected ? 0.82f : 0.7f);

        internal static Color TileTint(bool emphasized) => WithAlpha(Color.white, emphasized ? 1f : 0.7f);
        internal static Color TileBorder(bool hot) => WithAlpha(Color.white, hot ? 0.5f : 0.14f);
        internal static Color TabBackground(bool hot) => WithAlpha(Dark, hot ? 0.85f : 0.6f);

        static Color WithAlpha(Color color, float alpha) => new Color(color.r, color.g, color.b, alpha);

        Texture2D clear;
        internal Texture2D Shade { get; private set; }
        internal GUIStyle Primary { get; private set; }
        internal GUIStyle Action { get; private set; }
        internal GUIStyle Loading { get; private set; }
        internal GUIStyle TileName { get; private set; }
        internal GUIStyle TileText { get; private set; }
        internal GUIStyle CardNation { get; private set; }
        internal GUIStyle CardName { get; private set; }
        internal GUIStyle CardYear { get; private set; }
        internal GUIStyle CardLabel { get; private set; }
        internal GUIStyle CardValue { get; private set; }
        internal GUIStyle CardNote { get; private set; }

        internal void UpdateScale(float u)
        {
            if (Primary != null && Mathf.Approximately(Primary.fontSize, Mathf.Round(46f * u))) return;
            Primary = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(46f * u), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
            Primary.normal.textColor = Text;
            Primary.hover.textColor = UiTheme.MenuSelectionEdge;
            Primary.active.textColor = UiTheme.MenuSelectionEdge;
            Action = new GUIStyle(Primary) { fontSize = Mathf.RoundToInt(30f * u), fontStyle = FontStyle.Normal };
            if (clear == null)
            {
                clear = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                clear.SetPixel(0, 0, Color.clear);
                clear.Apply();
            }
            foreach (var st in new[] { Primary, Action })
                st.normal.background = st.hover.background = st.active.background = st.focused.background = clear;   // (hover colours a label only with a background)
            Loading = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(18f * u), alignment = TextAnchor.LowerRight };
            Loading.normal.textColor = new Color(1f, 1f, 1f, 0.55f);
            var dim = new Color(1f, 1f, 1f, 0.6f);
            TileName = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(15f * u), alignment = TextAnchor.MiddleRight };
            TileName.normal.textColor = Text;
            TileText = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(11f * u), alignment = TextAnchor.MiddleCenter, wordWrap = true };
            TileText.normal.textColor = Text;
            CardNation = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(11.5f * u), alignment = TextAnchor.MiddleLeft };
            CardNation.normal.textColor = dim;
            CardName = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(25f * u), fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperLeft, wordWrap = true };
            CardName.normal.textColor = Text;
            CardYear = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(16f * u), alignment = TextAnchor.MiddleLeft };
            CardYear.normal.textColor = UiTheme.MenuSelectionEdge;
            CardLabel = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(14f * u), alignment = TextAnchor.MiddleLeft };
            CardLabel.normal.textColor = dim;
            CardValue = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(16f * u), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            CardValue.normal.textColor = Text;
            CardNote = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(12.5f * u), alignment = TextAnchor.UpperLeft, wordWrap = true };
            CardNote.normal.textColor = dim;
            if (Shade == null)
            {
                // dark on the left (0.9 over the buttons' half), clear by the panel's right side
                Shade = new Texture2D(256, 1, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                for (int x = 0; x < 256; x++)
                {
                    float t = Mathf.InverseLerp(0.4f, 1f, x / 255f);
                    Shade.SetPixel(x, 0, WithAlpha(Dark, 0.9f * (1f - Mathf.SmoothStep(0f, 1f, t))));
                }
                Shade.Apply();
            }
        }

        internal void Release()
        {
            if (clear != null) Object.Destroy(clear);
            if (Shade != null) Object.Destroy(Shade);
        }
    }
}
