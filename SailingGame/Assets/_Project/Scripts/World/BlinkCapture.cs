using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SailingGame.World
{
    /// <summary>
    /// #358, for the time of the search only (-blinkFrames): the last frames are kept; those round each change of the window over the world, and
    /// round a picture that was another for one or two frames, go to Screenshots/blink. No times are to be measured with it.
    /// </summary>
    sealed class BlinkCapture : MonoBehaviour
    {
        const int W = 960, H = 540, SmallW = 320, SmallH = 180, Kept = 24, Before = 4, After = 14, MostFound = 0;

        readonly RenderTexture[] ring = new RenderTexture[Kept];
        readonly int[] frames = new int[Kept];
        readonly List<(int frame, byte[] rgba)> small = new List<(int, byte[])>();
        readonly List<(int at, string name)> wanted = new List<(int, string)>();
        RenderTexture whole, little;
        string into;
        int seenWindow, windows, found, quietTill;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-blinkFrames") < 0 || FindFirstObjectByType<BlinkCapture>() != null) return;
            var go = new GameObject("~Blink");
            DontDestroyOnLoad(go);
            go.AddComponent<BlinkCapture>();
        }

        IEnumerator Start()
        {
            into = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "blink"));
            Directory.CreateDirectory(into);
            FloraImpostors.Tell = true;
            for (int k = 0; k < Kept; k++) { ring[k] = New(W, H); frames[k] = -1; }
            little = New(SmallW, SmallH);
            Debug.Log("[Blink] frames are kept: " + into);
            var end = new WaitForEndOfFrame();
            while (true)
            {
                yield return end;
                Keep();
            }
        }

        static RenderTexture New(int w, int h)
        {
            var t = new RenderTexture(w, h, 0, GraphicsFormat.R8G8B8A8_SRGB) { filterMode = FilterMode.Bilinear };
            t.Create();
            return t;
        }

        void Keep()
        {
            if (whole == null || whole.width != Screen.width || whole.height != Screen.height)
            {
                if (whole != null) { whole.Release(); Destroy(whole); }
                whole = New(Screen.width, Screen.height);
            }
            int now = Time.frameCount, slot = now % Kept;
            ScreenCapture.CaptureScreenshotIntoRenderTexture(whole);
            Graphics.Blit(whole, ring[slot]);
            frames[slot] = now;
            Graphics.Blit(ring[slot], little);
            AsyncGPUReadback.Request(little, 0, r => { if (!r.hasError && this != null) Compare(now, r.GetData<byte>().ToArray()); });

            if (IslandMap.WindowShownAt != seenWindow)
            {
                seenWindow = IslandMap.WindowShownAt;
                string name = $"window{windows++:00}";
                wanted.Add((seenWindow, name));
                foreach (int on in Later) later.Add((seenWindow + on, $"{name}_f{seenWindow}_l{on:000}"));
            }
            for (int k = later.Count - 1; k >= 0; k--)
                if (now >= later[k].at) { Write(slot, later[k].name); later.RemoveAt(k); }
            for (int k = wanted.Count - 1; k >= 0; k--)
                if (now >= wanted[k].at + After) { Save(wanted[k].at, wanted[k].name); wanted.RemoveAt(k); }
        }

        // when the old models have melted and the wood is up
        static readonly int[] Later = { 30, 60, 120, 200 };
        readonly List<(int at, string name)> later = new List<(int, string)>();

        void Save(int at, string name)
        {
            for (int f = at - Before; f <= at + After; f++)
            {
                int slot = ((f % Kept) + Kept) % Kept;
                if (frames[slot] != f) continue;
                Write(slot, FormattableString.Invariant($"{name}_f{at}_{f - at + Before:00}"));
            }
        }

        void Write(int slot, string name)
        {
            string file = Path.Combine(into, name + ".jpg");
            AsyncGPUReadback.Request(ring[slot], 0, r =>
            {
                if (r.hasError) return;
                var raw = r.GetData<byte>().ToArray();
                Task.Run(() => File.WriteAllBytes(file, ImageConversion.EncodeArrayToJPG(raw, GraphicsFormat.R8G8B8A8_SRGB, W, H, 0, 92)));
            });
        }

        /// <summary>Points another in one or two frames than both before and after them.</summary>
        void Compare(int frame, byte[] rgba)
        {
            small.Add((frame, rgba));
            if (small.Count < 4) return;
            var a = small[0].rgba; var b = small[1].rgba; var c = small[2].rgba; var d = small[3].rgba;
            small.RemoveAt(0);
            int one = 0, two = 0;
            for (int i = 0; i < a.Length; i += 4)
            {
                if (Off(a, b, i) < 30) continue;
                if (Off(a, c, i) < 9 && Off(a, d, i) < 12) one++;
                else if (Off(c, b, i) < 12 && Off(a, d, i) < 9) two++;
            }
            int most = Mathf.Max(one, two), at = small[0].frame;
            if (most < 60 || at < quietTill || found >= MostFound) return;   // 0: the sea's own sparkle was taken for it
            quietTill = at + 90;
            wanted.Add((at, $"blink{found++:00}"));
            Debug.Log(FormattableString.Invariant($"[Blink] frame {at}: {one} points of {SmallW * SmallH} another for one frame, {two} for two; {at - IslandMap.WindowShownAt} frames after the window; {DateTime.Now:HH:mm:ss.f}"));
        }

        static int Off(byte[] a, byte[] b, int i) => Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);

        void OnDestroy()
        {
            foreach (var t in ring) if (t != null) { t.Release(); Destroy(t); }
        }
    }
}
