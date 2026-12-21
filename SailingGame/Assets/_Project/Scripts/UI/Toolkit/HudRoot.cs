using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace SailingGame.UI.Toolkit
{
    /// <summary>Where a HUD part stands among the others: later layers draw over earlier ones.</summary>
    public enum HudLayer { Ships, Aim, Minimap, Flags, Bottom, Center, Popups, Count }

    /// <summary>
    /// #293 (PLAN_UIToolkit.md, MECHANICS.md M15.9). The battle HUD on UI Toolkit: one UIDocument for the whole game, made
    /// from code (no UXML or USS assets), its panel in screen pixels (1 unit = 1 px, y down from the upper-left corner, as
    /// the GUI was), so the HUD's layout numbers carry over as they were. The tree is kept: a HUD part makes its elements
    /// once and writes into them only what changed (text, colour, place); what moves with a ship or the cursor moves by
    /// translate, without a new layout. The parts update in <see cref="Late"/>, after the camera has moved.
    /// Not made under <see cref="Looks.Off"/> (the arena).
    /// </summary>
    [DefaultExecutionOrder(30000)]
    public sealed class HudRoot : MonoBehaviour
    {
        static HudRoot instance;
        static readonly VisualElement[] layers = new VisualElement[(int)HudLayer.Count];
        static readonly List<Action> late = new List<Action>(32);
        static readonly List<Action> lateAdd = new List<Action>(8), lateRemove = new List<Action>(8);
        static bool ticking, failed;
        static StyleFontDefinition font;

        UIDocument document;
        PanelSettings settings;

        /// <summary>The HUD's font: the GUI's own (LegacyRuntime), as an SDF font so shadows and outlines are the text's own.</summary>
        public static StyleFontDefinition Font => font;

        /// <summary>The full-screen element of a layer, made with the HUD the first time it is asked for; null under Looks.Off.</summary>
        public static VisualElement Layer(HudLayer layer)
        {
            if (!Ensure()) return null;
            return layers[(int)layer];
        }

        /// <summary>Called every frame after the camera has moved (LateUpdate, last), until <see cref="Unlate"/>.</summary>
        public static void Late(Action update)
        {
            if (update == null || !Ensure()) return;
            if (ticking) { lateRemove.Remove(update); if (!late.Contains(update) && !lateAdd.Contains(update)) lateAdd.Add(update); return; }
            if (!late.Contains(update)) late.Add(update);
        }

        public static void Unlate(Action update)
        {
            if (update == null) return;
            if (ticking) { lateAdd.Remove(update); lateRemove.Add(update); return; }
            late.Remove(update);
        }

        static bool Ensure()
        {
            if (instance != null) return !failed;
            if (SailingGame.Core.Looks.Off || !Application.isPlaying) return false;
            var go = new GameObject("HUD (UI Toolkit)");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<HudRoot>();
            try { instance.Build(); }
            catch (Exception e)
            {
                Debug.LogException(e);
                Debug.LogError("[HUD] the UI Toolkit panel could not be made: no battle HUD");
                for (int i = 0; i < layers.Length; i++) layers[i] = null;
                failed = true;
                return false;
            }
            return true;
        }

        void Build()
        {
            // The asset made before the build (HudPanelBuilder) holds UI Toolkit's shaders; one made here has none in a build
            var asset = Resources.Load<PanelSettings>("HudPanel");
            settings = asset != null ? Instantiate(asset) : ScriptableObject.CreateInstance<PanelSettings>();
            if (asset == null) Debug.LogWarning("[HUD] no Resources/HudPanel (HudPanelBuilder): a panel from code, it may not draw in a build");
            settings.name = "HUD panel";
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            settings.scale = 1f;
            settings.sortingOrder = 0;
            settings.clearColor = false;
            settings.clearDepthStencil = false;
            settings.themeStyleSheet = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            settings.textSettings = ScriptableObject.CreateInstance<PanelTextSettings>();
            document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = settings;

            // the GUI's own font (its default skin's); GUI.skin itself may not be asked for outside an OnGUI
            var gui = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            FontAsset sdf = gui != null ? FontAsset.CreateFontAsset(gui) : null;
            if (sdf == null) sdf = FontAsset.CreateFontAsset("Arial", "Regular");
            font = sdf != null ? new StyleFontDefinition(FontDefinition.FromSDFFont(sdf)) : new StyleFontDefinition(FontDefinition.FromFont(gui));
            if (sdf != null) sdf.hideFlags = HideFlags.DontSave;
            Debug.Log($"[HUD] UI Toolkit panel made ({(asset != null ? "from Resources/HudPanel" : "from code")}); font {(sdf != null ? sdf.name + " (SDF)" : gui != null ? gui.name + " (legacy)" : "none")}");

            var root = document.rootVisualElement;
            root.pickingMode = PickingMode.Ignore;
            root.style.unityFontDefinition = font;
            root.style.color = Color.white;
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = new VisualElement { name = ((HudLayer)i).ToString(), pickingMode = PickingMode.Ignore };
                layer.style.position = Position.Absolute;
                layer.style.left = 0f; layer.style.top = 0f; layer.style.right = 0f; layer.style.bottom = 0f;
                layer.style.overflow = Overflow.Visible;
                root.Add(layer);
                layers[i] = layer;
            }
        }

        void LateUpdate()
        {
            ticking = true;
            try
            {
                for (int i = 0; i < late.Count; i++)
                {
                    try { late[i](); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally { ticking = false; }
            if (lateRemove.Count > 0) { foreach (var a in lateRemove) late.Remove(a); lateRemove.Clear(); }
            if (lateAdd.Count > 0) { foreach (var a in lateAdd) if (!late.Contains(a)) late.Add(a); lateAdd.Clear(); }
            if (Time.unscaledTime >= nextCount) Count();
        }

        // ------------------------------------------------------------------ the HUD's line in the log (#293)

        /// <summary>How often the HUD counts its elements into Player.log, s.</summary>
        const float CountEvery = 10f;
        float nextCount;
        int rebuiltBefore;

        /// <summary>
        /// "[HUD] elements N, shown M (texts T); meshes handed anew R in 10 s": what the HUD holds, so a part that keeps
        /// adding elements, or a shape drawn anew every frame for nothing, shows in the log.
        /// </summary>
        void Count()
        {
            nextCount = Time.unscaledTime + CountEvery;
            int all = 0, shown = 0, texts = 0;
            void Walk(VisualElement e, bool visible)
            {
                all++;
                bool v = visible && e.resolvedStyle.display != DisplayStyle.None;
                if (v) { shown++; if (e is UnityEngine.UIElements.TextElement) texts++; }
                for (int i = 0; i < e.childCount; i++) Walk(e[i], v);
            }
            foreach (var l in layers) if (l != null) Walk(l, true);
            int rebuilt = HudShape.Rebuilt - rebuiltBefore;
            rebuiltBefore = HudShape.Rebuilt;
            if (shown > 0 || all > layers.Length) Debug.Log($"[HUD] elements {all}, shown {shown} (texts {texts}); meshes handed anew {rebuilt} in {CountEvery:F0} s ({rebuilt / CountEvery:F0}/s)");
        }

        void OnDestroy()
        {
            if (instance != this) return;
            instance = null;
            for (int i = 0; i < layers.Length; i++) layers[i] = null;
            late.Clear(); lateAdd.Clear(); lateRemove.Clear();
            if (settings != null) Destroy(settings);
        }
    }
}
