using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace SailingGame.Core
{
    /// <summary>
    /// Nothing of the scene is drawn while something covers the whole screen (the career's paper map, MECHANICS.md M22.7).
    /// Its camera is off and Camera.main is null meanwhile. A camera that sees nothing stands in for it: URP draws the UI
    /// with a camera, without any the map itself would not be seen.
    /// </summary>
    public static class SceneCover
    {
        static Camera covered, blank;

        /// <summary>The scene's camera, drawing or covered.</summary>
        public static Camera SceneCamera => covered != null ? covered : Camera.main;

        public static void Set(bool on)
        {
            if (!on)
            {
                if (blank != null) blank.enabled = false;
                if (covered != null) covered.enabled = true;
                covered = null;
                return;
            }
            var main = Camera.main;   // also one of a scene made under the cover
            if (main == null) return;
            if (blank == null) blank = Make();
            covered = main;
            main.enabled = false;
            blank.enabled = true;
        }

        static Camera Make()
        {
            var go = new GameObject("Nothing's camera");
            Object.DontDestroyOnLoad(go);
            var c = go.AddComponent<Camera>();
            c.cullingMask = 0;
            c.clearFlags = CameraClearFlags.SolidColor;
            c.backgroundColor = Color.black;
            c.nearClipPlane = 0.1f;
            c.farClipPlane = 1f;
            c.allowHDR = c.allowMSAA = c.useOcclusionCulling = false;
            var data = c.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = data.renderShadows = false;
            data.antialiasing = AntialiasingMode.None;
            data.requiresColorOption = data.requiresDepthOption = CameraOverrideOption.Off;
            data.volumeLayerMask = 0;
            return c;
        }
    }
}
