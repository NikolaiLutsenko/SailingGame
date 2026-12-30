using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// #358, for the time of the search only (-blinkFrames): every frame of the last minute lies in Screenshots/blink/rec_*, and in frames.txt a
    /// line for each of what the land was doing. The button in the check's chat (UI/CheckList) stops it when something has happened: that
    /// minute stays for good, and the next goes on in a folder of its own. No times are to be measured with it.
    /// </summary>
    sealed class BlinkCapture : MonoBehaviour
    {
        const int W = 960, H = 540, Slots = 24, MostBehind = 12;
        const float Last = 60f;   // s
        const string Kept = "kept.txt";   // in a folder that was stopped by the button

        static BlinkCapture instance;
        readonly RenderTexture[] ring = new RenderTexture[Slots];
        readonly Queue<(float at, string file)> files = new Queue<(float, string)>();
        RenderTexture whole;
        StreamWriter lines;
        string into, folder;
        int behind;

        /// <summary>The game was started with it.</summary>
        internal static bool On => instance != null;
        internal static bool Recording => instance != null && instance.folder != null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-blinkFrames") < 0 || instance != null) return;
            var go = new GameObject("~Blink");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<BlinkCapture>();
        }

        IEnumerator Start()
        {
            into = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "blink"));
            Directory.CreateDirectory(into);
            foreach (string old in Directory.GetDirectories(into, "rec_*"))   // the last runs', not stopped by the button
                if (!File.Exists(Path.Combine(old, Kept)))
                    try { Directory.Delete(old, true); } catch (IOException e) { Debug.LogWarning("[Blink] not deleted: " + e.Message); }
            FloraImpostors.Tell = true;
            for (int k = 0; k < Slots; k++) ring[k] = New(W, H);
            Begin();
            var end = new WaitForEndOfFrame();
            while (true)
            {
                yield return end;
                if (folder != null) Keep();
            }
        }

        static RenderTexture New(int w, int h)
        {
            var t = new RenderTexture(w, h, 0, GraphicsFormat.R8G8B8A8_SRGB) { filterMode = FilterMode.Bilinear };
            t.Create();
            return t;
        }

        void Begin()
        {
            string to = Path.Combine(into, $"rec_{DateTime.Now:yyyyMMdd_HHmmss}");
            Directory.CreateDirectory(to);
            lines = new StreamWriter(Path.Combine(to, "frames.txt")) { AutoFlush = true };
            files.Clear();
            folder = to;
            Debug.Log("[Blink] the last minute is kept: " + to);
        }

        /// <summary>Nothing is written or deleted from now on.</summary>
        /// <returns>the folder with the minute before this</returns>
        internal static string Stop()
        {
            if (!Recording) return null;
            string done = instance.folder;
            instance.folder = null;
            instance.lines.Dispose();
            instance.lines = null;
            File.WriteAllText(Path.Combine(done, Kept), $"{DateTime.Now:HH:mm:ss.fff} frame {Time.frameCount}\n");
            Debug.Log("[Blink] stopped, the minute stays: " + done);
            return done;
        }

        internal static void Resume() { if (On && !Recording) instance.Begin(); }

        void Keep()
        {
            string name = FormattableString.Invariant($"{DateTime.Now:HHmmss_fff}_{Time.frameCount}");
            bool late = Volatile.Read(ref behind) >= MostBehind;   // the cores or the disk are behind: this one is left out
            lines.WriteLine($"{name}{(late ? " no picture" : "")}; window shown {Time.frameCount - IslandMap.WindowShownAt} frames ago; {FarIslands.Telling}");
            while (files.Count > 0 && Time.unscaledTime - files.Peek().at > Last)
            {
                string old = files.Dequeue().file;
                Task.Run(() => File.Delete(old));
            }
            if (late) return;
            if (whole == null || whole.width != Screen.width || whole.height != Screen.height)
            {
                if (whole != null) { whole.Release(); Destroy(whole); }
                whole = New(Screen.width, Screen.height);
            }
            var slot = ring[Time.frameCount % Slots];
            ScreenCapture.CaptureScreenshotIntoRenderTexture(whole);
            Graphics.Blit(whole, slot);
            string file = Path.Combine(folder, name + ".jpg");
            files.Enqueue((Time.unscaledTime, file));
            Interlocked.Increment(ref behind);
            AsyncGPUReadback.Request(slot, 0, r =>
            {
                if (r.hasError) { Interlocked.Decrement(ref behind); return; }
                var raw = r.GetData<byte>().ToArray();
                Task.Run(() =>
                {
                    try { File.WriteAllBytes(file, ImageConversion.EncodeArrayToJPG(raw, GraphicsFormat.R8G8B8A8_SRGB, W, H, 0, 85)); }
                    finally { Interlocked.Decrement(ref behind); }
                });
            });
        }

        void OnDestroy()
        {
            lines?.Dispose();
            if (whole != null) { whole.Release(); Destroy(whole); }
            foreach (var t in ring) if (t != null) { t.Release(); Destroy(t); }
            if (instance == this) instance = null;
        }
    }
}
