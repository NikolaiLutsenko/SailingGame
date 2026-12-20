using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailingGame.Core
{
    /// <summary>
    /// #250 (MECHANICS.md -> M15.9). Every behaviour with an OnGUI is called twice a frame: once to lay its controls out
    /// (GUILayout), once to draw. The game draws its HUD and windows with GUI.* at rects of its own and uses no
    /// GUILayout and no GUI.Window, so the first call does nothing but cost: a fleet battle has ~65 such behaviours
    /// (two a ship). Turned off for all of them when the scene is loaded and when a battle begins (the ships come
    /// then). A behaviour that starts to use GUILayout must set useGUILayout = true itself, after this. EventType.Layout
    /// never comes to them: what is to be done once a frame goes on EventType.Repaint.
    /// </summary>
    public static class GuiNoLayout
    {
        static readonly Dictionary<Type, bool> draws = new Dictionary<Type, bool>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded += (scene, mode) => Apply();
            SailingGame.AI.BattleManager.Began += mode => Apply();
            Apply();
        }

        /// <summary>The performance sweep (PerfSweep "guiLayoutPass"): the layout call back for a few seconds, to compare.</summary>
        public static void Apply(bool layout = false)
        {
            int n = 0;
            foreach (var b in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (b == null || !Draws(b.GetType())) continue;
                b.useGUILayout = layout;
                n++;
            }
            if (n != told && !layout) Debug.Log($"[GUI] {n} behaviours draw with OnGUI: no layout call for them");
            if (!layout) told = n;
        }

        static int told = -1;

        static bool Draws(Type type)
        {
            if (draws.TryGetValue(type, out bool yes)) return yes;
            for (var t = type; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                if (t.GetMethod("OnGUI", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) != null)
                {
                    yes = true;
                    break;
                }
            draws[type] = yes;
            return yes;
        }
    }
}
