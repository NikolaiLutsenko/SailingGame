#if SAILINGGAME_SHADER_DIAGNOSTICS
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace SailingGame.Core
{
    sealed class ShaderUsageCapture : MonoBehaviour
    {
        const string UploadPrefix = "Uploaded shader variant to the GPU driver: ";
        const string Header = "BuildGuid\tGraphicsApi\tLaunchPreset\tShader\tPass\tStage\tKeywords";
        const float WriteInterval = 15f;
        static readonly Regex Upload = new Regex(
            @"^(?<shader>.*?)(?: \(instance 0x[0-9a-fA-F]+\))?, pass: (?<pass>.*?), stage: (?<stage>.*?), keywords:?\s*(?<keywords>[^,\r\n]*)",
            RegexOptions.CultureInvariant);

        readonly object gate = new object();
        readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        string path;
        string rowPrefix;
        float nextWrite;
        int savedCount;

        internal static void StartCapture()
        {
            var capture = new GameObject("Shader usage capture").AddComponent<ShaderUsageCapture>();
            DontDestroyOnLoad(capture.gameObject);
        }

        void Awake()
        {
            string[] args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-graphicsPreset");
            string preset = at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int requested)
                ? requested.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "";
            rowPrefix = $"{Application.buildGUID}\t{SystemInfo.graphicsDeviceType}\t{preset}\t";
            try
            {
                string directory = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Logs", "ShaderUsage");
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, FormattableString.Invariant(
                    $"{DateTime.UtcNow:yyyyMMddTHHmmssZ}-{Guid.NewGuid():N}.tsv"));
                File.WriteAllLines(path, new[] { Header });
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Shader Diagnostics] Could not create usage capture: {e.Message}");
                enabled = false;
                return;
            }

            nextWrite = Time.realtimeSinceStartup + WriteInterval;
            Application.logMessageReceivedThreaded += RecordUpload;
            Debug.Log($"[Shader Diagnostics] Usage capture: {path}");
        }

        void RecordUpload(string message, string stackTrace, LogType type)
        {
            if (!message.StartsWith(UploadPrefix, StringComparison.Ordinal)) return;
            Match match = Upload.Match(message.Substring(UploadPrefix.Length));
            if (!match.Success) return;

            string keywords = match.Groups["keywords"].Value.Trim();
            if (keywords == "<no keywords>") keywords = "";
            string[] names = keywords.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            Array.Sort(names, StringComparer.Ordinal);
            string row = $"{rowPrefix}{match.Groups["shader"].Value}\t{match.Groups["pass"].Value}\t" +
                         $"{match.Groups["stage"].Value}\t{string.Join(" ", names)}";
            lock (gate)
            {
                seen.Add(row);
            }
        }

        void Update()
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextWrite) return;
            nextWrite = now + WriteInterval;
            Save();
        }

        void OnApplicationQuit()
        {
            Application.logMessageReceivedThreaded -= RecordUpload;
            if (enabled) Save();
        }

        void OnDestroy() => Application.logMessageReceivedThreaded -= RecordUpload;

        void Save()
        {
            string[] snapshot;
            lock (gate)
            {
                if (seen.Count == savedCount) return;
                snapshot = new string[seen.Count + 1];
                snapshot[0] = Header;
                seen.CopyTo(snapshot, 1);
            }

            try
            {
                string temporary = path + ".tmp";
                File.WriteAllLines(temporary, snapshot);
                File.Replace(temporary, path, null);
                savedCount = snapshot.Length - 1;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Shader Diagnostics] Could not save usage capture: {e.Message}");
            }
        }
    }
}
#endif
