using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// #293. The HUD's PanelSettings (UI Toolkit) as an asset in Resources, made by code before every build with data
    /// (PerfBuild), not kept in git (.gitignore, "Made by code"): the panel made in the game from code alone has no
    /// reference to UI Toolkit's shaders, and a build leaves out what nothing references — the HUD would not draw. The
    /// asset holds them; HudRoot loads it and sets the rest itself.
    /// </summary>
    public static class HudPanelBuilder
    {
        public const string Folder = "Assets/_Project/Generated/Resources";
        public const string Path = Folder + "/HudPanel.asset";

        public static void Ensure()
        {
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Generated")) AssetDatabase.CreateFolder("Assets/_Project", "Generated");
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/_Project/Generated", "Resources");
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(Path);
            if (panel == null)
            {
                panel = ScriptableObject.CreateInstance<PanelSettings>();
                AssetDatabase.CreateAsset(panel, Path);
            }
            panel.scaleMode = PanelScaleMode.ConstantPixelSize;
            panel.scale = 1f;
            panel.clearColor = false;
            panel.clearDepthStencil = false;
            EditorUtility.SetDirty(panel);
            AssetDatabase.SaveAssets();
            var shaders = new SerializedObject(panel);
            int found = 0, fields = 0;
            for (var p = shaders.GetIterator(); p.Next(true);)
                if (p.propertyType == SerializedPropertyType.ObjectReference && p.name.ToLowerInvariant().Contains("shader"))
                {
                    fields++;
                    if (p.objectReferenceValue != null) found++;
                }
            Debug.Log($"[HudPanel] {Path}: {found} of {fields} UI Toolkit shaders referenced");
        }
    }
}
