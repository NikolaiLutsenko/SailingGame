using UnityEngine;

namespace SailingGame.Core
{
    /// <summary>
    /// The game always opens full screen at the display's own resolution (2026-12-09, the user: "for me it must be
    /// full screen"). Unity keeps the last screen mode in the registry, one entry for every build of the product, so a
    /// windowed run (Claude's -captureIslands screenshots with -screen-fullscreen 0) left the player's game windowed.
    /// A run that sets its own screen on the command line (-screen-fullscreen, -captureIslands) is left as it asks.
    /// </summary>
    public static class ScreenModeGuard
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Apply()
        {
            if (Application.isEditor) return;
            var args = System.Environment.GetCommandLineArgs();
            foreach (var a in args)
                if (a == "-captureIslands" || a == "-screen-fullscreen" || a == "-screen-width" || a == "-popupwindow") return;

            int w = Display.main.systemWidth, h = Display.main.systemHeight;
            if (Screen.fullScreenMode == FullScreenMode.FullScreenWindow && Screen.width == w && Screen.height == h) return;
            Screen.SetResolution(w, h, FullScreenMode.FullScreenWindow);
            Debug.Log($"[Screen] full screen {w}×{h} (was {Screen.fullScreenMode} {Screen.width}×{Screen.height})");
        }
    }
}
