using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// #250 (MECHANICS.md -> M15.9). The OnGUI of a window, apart from the window: the engine sets the GUI up anew for
    /// every enabled behaviour that has an OnGUI, even if it returns at once, and a battle had about fifteen closed
    /// windows doing so every frame. The painter is a component beside its window, enabled only while the window has
    /// something to draw; the window's own Update and the rest go on as before.
    /// Checked after every LateUpdate, before the frame's repaint: a window opened in this frame is drawn in it. A window
    /// switched off (the main menu, a replay, the arena) takes its painter with it.
    /// </summary>
    public sealed class GuiPainter : MonoBehaviour
    {
        MonoBehaviour owner;
        Func<bool> wanted;
        Action draw;

        /// <summary>From <paramref name="owner"/>'s Awake: <paramref name="draw"/> is its OnGUI, called while <paramref name="wanted"/>.</summary>
        public static void Add(MonoBehaviour owner, Func<bool> wanted, Action draw)
        {
            var p = owner.gameObject.AddComponent<GuiPainter>();
            p.owner = owner; p.wanted = wanted; p.draw = draw;
            p.useGUILayout = false;   // as GuiNoLayout: GUI.* only
            p.enabled = false;
            Host.Ensure();
            Host.Painters.Add(p);
        }

        /// <summary>The performance sweep (PerfSweep "guiIdle"): every painter on, as before #250, to compare.</summary>
        public static bool SweepAll;

        void OnGUI() => draw?.Invoke();

        [DefaultExecutionOrder(32000)]   // after every window's Update and LateUpdate
        sealed class Host : MonoBehaviour
        {
            public static readonly List<GuiPainter> Painters = new List<GuiPainter>();
            static Host instance;

            public static void Ensure()
            {
                if (instance != null) return;
                var go = new GameObject("GUI Painters");
                DontDestroyOnLoad(go);
                instance = go.AddComponent<Host>();
            }

            void LateUpdate()
            {
                for (int i = Painters.Count - 1; i >= 0; i--)
                {
                    var p = Painters[i];
                    if (p == null) { Painters.RemoveAt(i); continue; }   // gone with its scene
                    bool on = p.owner != null && p.owner.isActiveAndEnabled && (SweepAll || p.wanted());
                    if (p.enabled != on) p.enabled = on;
                }
            }
        }
    }
}
