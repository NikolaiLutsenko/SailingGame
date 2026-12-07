using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.Audio
{
    public enum SoundBus { Sfx, Ambience, Music, UI }

    /// <summary>
    /// Every sound of the game by id: its variations and how it plays. Built by the editor (SoundBankBuilder) from the
    /// WAVs in Assets/_Project/Audio/&lt;Group&gt;/&lt;id&gt;_NN.wav (picked in Tools/Audio/review.py); the builder keeps
    /// the settings tuned here when it refreshes the clip lists. Lives in a Resources folder so GameAudio finds it
    /// without any scene setup.
    /// </summary>
    public class SoundBank : ScriptableObject
    {
        public const string ResourcePath = "SoundBank";

        [Serializable]
        public class Entry
        {
            public string id;
            public SoundBus bus = SoundBus.Sfx;
            public AudioClip[] clips = Array.Empty<AudioClip>();
            [Range(0f, 2f)] public float volume = 1f;
            [Tooltip("Random pitch per play (min, max)")]
            public Vector2 pitch = new Vector2(0.94f, 1.06f);
            [Tooltip("0 = 2D (UI, ambience beds), 1 = fully 3D")]
            [Range(0f, 1f)] public float spatialBlend = 1f;
            [Tooltip("Full volume within this distance, m")]
            public float minDistance = 12f;
            [Tooltip("Inaudible beyond this distance, m")]
            public float maxDistance = 900f;
            [Tooltip("At most this many at once (the oldest one is cut)")]
            [Min(1)] public int maxVoices = 6;
            [Tooltip("Plays closer together than this are dropped, s")]
            public float minInterval = 0.02f;

            [NonSerialized] public int lastClip = -1;
            [NonSerialized] public float lastPlayed = -999f;

            public bool HasClips => clips != null && clips.Length > 0;

            /// <summary>A random variation, never the same one twice in a row.</summary>
            public AudioClip Pick()
            {
                if (!HasClips) return null;
                int n = clips.Length;
                int i = UnityEngine.Random.Range(0, n);
                if (n > 1 && i == lastClip) i = (i + 1 + UnityEngine.Random.Range(0, n - 1)) % n;
                lastClip = i;
                return clips[i];
            }
        }

        public List<Entry> entries = new List<Entry>();

        Dictionary<string, Entry> lookup;

        public Entry Get(string id)
        {
            if (lookup == null || lookup.Count != entries.Count)
            {
                lookup = new Dictionary<string, Entry>(entries.Count);
                foreach (var e in entries)
                    if (e != null && !string.IsNullOrEmpty(e.id)) lookup[e.id] = e;
            }
            return lookup.TryGetValue(id, out var r) ? r : null;
        }

        void OnValidate() => lookup = null;
    }
}
